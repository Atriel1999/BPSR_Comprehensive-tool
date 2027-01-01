using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Panda.ZGame;
using Panda.ZInput;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;
using UnityEngine;
using Zproto;
using ZUtil;

namespace PassionTrace;

// Class modes of the auto helper, user 2027-01-01. A mode is one Lua file that picks the next skill from the resources and
// names its own switches; this file finds the files, reads the game for them, presses, and holds the two hooks they can ask
// for. What a file looks like is written in auto_modes/host.lua. The Rimuru mode is older, in C#, and only listed here.
internal sealed partial class InputHelper
{
	private const string ModeLogFile = "auto_mode_log.txt", ModeFolder = "auto_modes/", RimuruId = "rimuru";
	private const int ModeSwitches = 12;
	// Every frame up to 240 FPS. With 25 ms each skill waited four frames at 120 FPS (log of 2027-01-01).
	private const double ModeTick = 4.0;

	private sealed class ModeSwitch
	{
		public string Key = "";
		public bool On;
		public string[] Name = Array.Empty<string>();
		public readonly List<string[]> About = new List<string[]>();
		public int[] Air = Array.Empty<int>();
		public readonly List<(int Stages, int Next)> Stop = new List<(int, int)>();
	}

	private sealed class ModeFile
	{
		public string Id = "", Text = "", Error = "";
		public bool BuiltIn;
		public string[] Name = Array.Empty<string>();
		public readonly List<string[]> Help = new List<string[]>();
		public int[] Needs = Array.Empty<int>();
		public readonly HashSet<int> Buffs = new HashSet<int>();
		public readonly List<(string Key, int Id)> Res = new List<(string, int)>();
		public readonly HashSet<string> Watch = new HashSet<string>();
		public readonly Dictionary<string, string[]> Words = new Dictionary<string, string[]>();
		public readonly List<ModeSwitch> Switches = new List<ModeSwitch>();
	}

	private readonly List<ModeFile> modes = new List<ModeFile>();
	private Dictionary<string, string>? builtInModes;
	private bool modeHost;
	private double nextModeScan;
	private string[] modeNames = Array.Empty<string>();
	private string modeNamesFor = "";

	private readonly Queue<string> modeLog = new Queue<string>();
	private bool modeLogDirty;

	// What one look costs, written to the log every 10 s.
	private readonly System.Diagnostics.Stopwatch modeWatch = new System.Diagnostics.Stopwatch();
	private int modeLooks;
	private double nextModeCost;

	private ModeFile? modeHere;
	private bool modeActive, modeReset = true;
	private double nextModeLook, nextModeTick, nextModeLog, nextModeClock;
	private int modeSkill = -1, modeSlot, modeWant;
	private string modeWatched = "", modeSlots = "";

	private bool ModesOn => cfg.Modes.Count > 0;

	private bool ModeOn(ModeFile m) => cfg.Modes.Contains(m.Id);

	private bool SwitchOn(ModeFile m, ModeSwitch w) => cfg.ModeSwitches.TryGetValue(m.Id + "." + w.Key, out bool on) ? on : w.On;

	// ko, en, ja of a file; what is missing falls back to Korean.
	private static string Say(string[] t)
	{
		if (t.Length == 0) return "";
		string lang;
		try { lang = Tr.Language() ?? ""; } catch { lang = ""; }
		int i = lang == "en" ? 1 : lang == "ja" ? 2 : 0;
		return i < t.Length && t[i] != "" ? t[i] : t[0];
	}

	private string ModeState(ModeFile m, string text) => Say(m.Name) + " · " + Tr.T(text);

	private void SetMode(ModeFile m, bool on)
	{
		cfg.Modes.Remove(m.Id);
		if (on) cfg.Modes.Add(m.Id);
		LeaveMode();
		modeHere = null;
		nextModeLook = 0.0;
		ForgetAi();
		ClearHeld();
		SyncRate();
		ListenAi();
		SyncHooks();
		State(on ? ModeState(m, "자동전투 대기") : Running ? "대기" : "꺼짐");
		ModeNote((on ? "ON " : "OFF ") + m.Id);
	}

	private void SetModeSwitch(ModeFile m, ModeSwitch w, bool on)
	{
		cfg.ModeSwitches[m.Id + "." + w.Key] = on;
		SyncHooks();
		ModeNote("SWITCH " + m.Id + "." + w.Key + " " + (on ? "on" : "off"));
	}

	private void LeaveMode()
	{
		if (modeActive) ModeNote("LEAVE");
		modeActive = false;
		modeReset = true;
		modeSkill = -1;
		modeWatched = "";
		modeSlot = modeWant = 0;
	}

	private void ModeNote(string text)
	{
		modeLog.Enqueue(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + "\t" + text);
		while (modeLog.Count > 8000) modeLog.Dequeue();
		modeLogDirty = true;
	}

	private void FlushMode(bool force = false)
	{
		if (!modeLogDirty || (!force && Now < nextModeLog)) return;
		nextModeLog = Now + 5000.0;
		modeLogDirty = false;
		try { api.Data.Write(ModeLogFile, Encoding.UTF8.GetBytes(string.Join("\n", modeLog) + "\n")); }
		catch { }
	}

	// The mode that is on and whose skills are all in my slots. Looked at twice a second.
	private ModeFile? LookMode(ZEntity player)
	{
		if (Now < nextModeLook) return modeHere;
		nextModeLook = Now + 500.0;
		HashSet<int> mine = new HashSet<int>();
		for (int slot = 1; slot <= 9; slot++) mine.Add(SlotSkill(player, slot));
		ModeFile? found = modes.Find((ModeFile m) => ModeOn(m) && m.Needs.Length > 0 && m.Needs.All(mine.Contains));
		if (found != modeHere)
		{
			LeaveMode();
			ModeNote("MODE " + (found?.Id ?? "none"));
		}
		return modeHere = found;
	}

	private int SlotSkill(ZEntity player, int slot) => BaseSkill(ResolveId(ZBattleUtils.GetSkillIdBySlot(player, slot), slot));

	// True while a mode owns the fight, so the preset rules must not run this frame.
	private bool ModeStep()
	{
		ModeFile? mode = null;
		try
		{
			FlushMode();
			IReadOnlyList<ActiveBuff>? buffs = service.IsAvailable ? service.LocalBuffs : null;
			ZEntityMgr mgr = ZSingleton<ZEntityMgr>.Instance;
			ZEntity? player = mgr?.MainEntity;
			if (followUpCuts != cutsSeen) { cutsSeen = followUpCuts; ModeNote("CUT " + cutsSeen); }
			if (airStarts != airsSeen) { airsSeen = airStarts; ModeNote("AIR " + airsSeen + " stages=" + airGroup); }
			if (buffs == null || service.LocalEntityId.IsNone || mgr == null || player == null || (mode = LookMode(player)) == null)
			{
				LeaveMode();
				return false;
			}
			if (!player.GetIsAutoBattle() || player.GetAttrState() == EActorState.ActorStateDead)
			{
				LeaveMode();
				if (!cfg.Repeat && !cfg.BattleRules) State(ModeState(mode, "자동전투 대기"));
				return false;
			}
			if (heldMask != 0) ClearHeld();
			if (editOpen) { LeaveMode(); State("조건 편집 중 · 저장 후 재개"); return true; }
			if (!listening) { State("AI 감지 연결 실패"); return true; }
			ZInputManager input = ZSingleton<ZInputManager>.Instance;
			if (input == null || input.GetActiveFirstSchemeId() != 1) { LeaveMode(); State("전투 입력 대기"); return true; }
			if (Application.isFocused)
			{
				for (int i = 1; i < physicalKeys.Length; i++)
				{
					if (Input.GetKey(physicalKeys[i])) { State(ModeState(mode, "직접 누르는 중")); return true; }
				}
				if (Array.Exists(moveKeys, (KeyCode k) => Input.GetKey(k))) { State(ModeState(mode, "이동 중 멈춤")); return true; }
			}
			if (!TargetReady(mgr, player)) { LeaveMode(); return true; }
			if (mode.Error != "") { State(ModeState(mode, "파일 오류")); return true; }
			if (Now < nextModeTick) return true;
			nextModeTick = Now + ModeTick;
			if (Now >= nextModeCost)
			{
				if (modeLooks > 0 && nextModeCost > 0.0) ModeNote(FormattableString.Invariant($"COST {modeWatch.Elapsed.TotalMilliseconds / modeLooks:0.000} ms x {modeLooks}"));
				nextModeCost = Now + 10000.0;
				modeLooks = 0;
				modeWatch.Reset();
			}
			modeLooks++;
			modeWatch.Start();
			if (!modeActive) { modeActive = true; ModeNote("ENTER " + mode.Id); }
			ModeClock();

			int skill = BaseSkill(player.GetSkillId());
			StringBuilder t = new StringBuilder(700), slots = new StringBuilder(96), res = new StringBuilder(48), watched = new StringBuilder(16);
			t.Append("now=").Append(Now.ToString("0", CultureInfo.InvariantCulture)).Append(",skill=").Append(skill).Append(",reset=").Append(modeReset ? "true" : "false").Append(",res={");
			foreach ((string key, int id) in mode.Res)
			{
				int v = ReadEnergy(player, id);
				t.Append("['").Append(key).Append("']=").Append(v).Append(',');
				res.Append(' ').Append(key).Append('=').Append(v);
				if (mode.Watch.Contains(key)) watched.Append(v).Append(',');
			}
			if (skill != modeSkill || watched.ToString() != modeWatched)
			{
				ModeNote($"SKILL {skill}{res} y={api.PlayerState.Position.Y.ToString("0.0", CultureInfo.InvariantCulture)} state={(int)player.GetAttrState()}");
				modeSkill = skill;
				modeWatched = watched.ToString();
			}
			t.Append("},on={");
			foreach (ModeSwitch w in mode.Switches) t.Append("['").Append(w.Key).Append("']=").Append(SwitchOn(mode, w) ? "true," : "false,");
			t.Append("},slots={");
			// 1 normals, 2-5 and 9 = keys 1-5, 6 ultimate, 7-8 imagines
			for (int slot = 1; slot <= 9; slot++)
			{
				int id = SlotSkill(player, slot);
				if (id <= 0) continue;
				CDData? cd = RimuruCd(id);
				int charges = cd == null ? 1 : cd.CdCurLayer;
				// A skill with charges is ready while one is left.
				bool cooling = SlotCooling(player, slot, id) && !(cd != null && cd.CdMaxLayer > 1 && charges > 0);
				slots.Append(' ').Append(slot).Append(':').Append(id).Append(cooling ? "-" : "+");
				t.Append('[').Append(slot).Append("]={id=").Append(id).Append(",cd=").Append(cooling ? "true" : "false").Append(",n=").Append(charges);
				t.Append(",left=").Append((cd == null ? 0.0 : CdLeft(cd)).ToString("0.##", CultureInfo.InvariantCulture)).Append("},");
			}
			if (slots.ToString() != modeSlots) ModeNote("SLOTS" + (modeSlots = slots.ToString()));
			t.Append("},buffs={");
			double server = Now + serverOffset;
			for (int i = 0; i < buffs.Count; i++)
			{
				ActiveBuff b = buffs[i];
				if (!mode.Buffs.Contains(b.BaseId)) continue;
				// Without the server clock a buff counts as just begun.
				double left = b.DurationMs <= 0 ? 999999.0 : serverOffset > 0.0 ? Math.Clamp(b.CreateTimeMs + b.DurationMs - server, 0.0, b.DurationMs) : b.DurationMs;
				t.Append('[').Append(b.BaseId).Append("]={n=").Append(BuffCount(b.Stacks, b.Layer)).Append(",left=").Append(left.ToString("0", CultureInfo.InvariantCulture)).Append("},");
			}
			t.Append('}');

			api.Lua.DoString("rawset(_G, '__am_out', '') rawget(_G, '__am_step')('" + mode.Id + "', {" + t + "})");
			string r = api.Lua.ReadGlobalString("__am_out") ?? "";
			modeReset = false;
			if (r == "")
			{
				// The game started a new Lua: everything is read again.
				ModeNote("LUA gone, reading the files again");
				ForgetModes();
				return true;
			}
			string[] p = r.Split(';', 4);
			if (p.Length != 4 || !int.TryParse(p[0], out int want) || !int.TryParse(p[1], out int wantId))
			{
				// Nothing is pressed until the file changes.
				mode.Error = r;
				ModeNote("LUA failed: " + r);
				State(ModeState(mode, "파일 오류"));
				panel?.MarkDirty();
				return true;
			}
			if (p[3] != "") foreach (string line in p[3].Split('\n')) ModeNote(line);
			State(Say(mode.Name) + " · " + (mode.Words.TryGetValue(p[2], out string[]? word) ? Say(word) : p[2]));
			if (want < 2 || want > 9 || wantId <= 0) { modeSlot = modeWant = 0; return true; }
			bool pressed = PressMode(player, want, wantId);
			if (want != modeSlot || wantId != modeWant) ModeNote($"PRESS slot={want} skill={wantId}" + (pressed ? "" : " REFUSED"));
			modeSlot = want; modeWant = wantId;
			return true;
		}
		catch (Exception ex)
		{
			if (mode != null) cfg.Modes.Remove(mode.Id);
			else cfg.Modes.Clear();
			LeaveMode();
			SyncHooks();
			SyncRate();
			State("직업 모드 · 오류");
			ModeNote("ERROR " + ex);
			FlushMode(force: true);
			api.Log.Error("InputHelper mode " + ex);
			return true;
		}
		finally { modeWatch.Stop(); }
	}

	private bool PressMode(ZEntity player, int slot, int want)
	{
		int raw = ZBattleUtils.GetSkillIdBySlot(player, slot);
		int data = ResolveId(0, slot);
		// Only the skill the rules saw in that slot.
		if (BaseSkill(raw) != want && BaseSkill(data) != want) return false;
		if (raw > 0) ZBattleUtils.InputSkillBySlot(player, slot, raw);
		else RequestCurrent(player, slot, data);
		return true;
	}

	private static bool SlotCooling(ZEntity player, int slot, int id)
	{
		SkillControlDataMgr m = ZSingleton<SkillControlDataMgr>.Instance;
		if (m != null && m.TryGetSkillDataBySlotId(slot, out var data) && data != null) return data.SlotIsInCD();
		return ZBattleUtils.CheckSkillInCd(player, id);
	}

	// The server clock, for how long buffs still run. Same value as in the Rimuru part.
	private void ModeClock()
	{
		if (Now < nextModeClock || !api.Lua.Ready) return;
		nextModeClock = Now + (serverOffset > 0.0 ? 10000.0 : 1000.0);
		api.Lua.DoString("local v = 0 pcall(function() v = tonumber(tostring(Z.TimeTools.Now())) or 0 end) rawset(_G, '__am_now', string.format('%.0f', v))");
		if (double.TryParse(api.Lua.ReadGlobalString("__am_now"), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0.0) serverOffset = v - Now;
	}

	// ---- the files ----

	private void ForgetModes()
	{
		modeHost = false;
		foreach (ModeFile m in modes) m.Text = "\0";
		nextModeScan = 0.0;
	}

	// Built-in files and those in the data folder, where the folder wins. Looked at once a second while a mode is on or the
	// panel is open.
	private void ScanModes()
	{
		if (Now < nextModeScan || (!ModesOn && !visible) || !api.Lua.Ready) return;
		nextModeScan = Now + 1000.0;
		try
		{
			if (builtInModes == null)
			{
				builtInModes = new Dictionary<string, string>();
				foreach (string name in typeof(InputHelper).Assembly.GetManifestResourceNames())
				{
					if (!name.StartsWith(ModeFolder, StringComparison.Ordinal)) continue;
					using Stream st = typeof(InputHelper).Assembly.GetManifestResourceStream(name)!;
					using StreamReader rd = new StreamReader(st, Encoding.UTF8);
					builtInModes[Path.GetFileNameWithoutExtension(name)] = rd.ReadToEnd();
				}
			}
			if (!modeHost)
			{
				api.Lua.DoString(builtInModes["host"]);
				api.Lua.DoString("rawset(_G, '__am_out', type(rawget(_G, '__am_load')))");
				if (api.Lua.ReadGlobalString("__am_out") != "function") return;
				modeHost = true;
			}
			Dictionary<string, string> now = new Dictionary<string, string>(builtInModes);
			now.Remove("host");
			HashSet<string> own = new HashSet<string>();
			foreach (string name in api.Data.List(ModeFolder))
			{
				string id = Path.GetFileNameWithoutExtension(name);
				if (!name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) || id == "host" || id == RimuruId || !id.All((char c) => c < 128 && (char.IsLetterOrDigit(c) || c == '_' || c == '-'))) continue;
				string text = Encoding.UTF8.GetString(api.Data.Read(name) ?? Array.Empty<byte>()).TrimStart('\uFEFF');
				if (text.Trim() == "") continue;   // just being written
				now[id] = text;
				own.Add(id);
			}
			bool changed = modes.RemoveAll((ModeFile m) => !now.ContainsKey(m.Id)) > 0;
			foreach (KeyValuePair<string, string> f in now.OrderBy((KeyValuePair<string, string> x) => x.Key, StringComparer.Ordinal))
			{
				int at = modes.FindIndex((ModeFile m) => m.Id == f.Key);
				if (at >= 0 && modes[at].Text == f.Value) continue;
				ModeFile made = ReadMode(f.Key, f.Value);
				made.BuiltIn = !own.Contains(f.Key);
				ModeNote($"FILE {f.Key} from {(made.BuiltIn ? "the toolkit" : "the data folder")}, {f.Value.Length} characters" + (made.Error == "" ? "" : ": " + made.Error));
				if (at >= 0)
				{
					// A file that broke keeps its name and switches on screen.
					if (made.Error != "" && modes[at].Name.Length > 0)
					{
						ModeFile old = modes[at];
						old.Text = made.Text; old.Error = made.Error; old.BuiltIn = made.BuiltIn;
					}
					else modes[at] = made;
				}
				else modes.Add(made);
				changed = true;
			}
			if (!changed) return;
			LeaveMode();
			modeHere = null;
			nextModeLook = 0.0;
			modeNamesFor = "";
			SyncHooks();
			FlushMode(force: true);
			panel?.MarkDirty();
		}
		catch (Exception ex)
		{
			nextModeScan = Now + 10000.0;
			ModeNote("SCAN failed: " + ex.Message);
			api.Log.Warning("InputHelper mode files: " + ex.Message);
		}
	}

	private ModeFile ReadMode(string id, string text)
	{
		ModeFile m = new ModeFile { Id = id, Text = text };
		string fence = "=";
		while (text.Contains("]" + fence)) fence += "=";
		// A first line break right after the bracket is dropped by Lua, so one is added.
		api.Lua.DoString("rawget(_G, '__am_load')('" + id + "', [" + fence + "[\n" + text.Replace("\r\n", "\n") + "\n]" + fence + "])");
		string r = api.Lua.ReadGlobalString("__am_out") ?? "";
		if (r == "" || r.StartsWith("ERROR", StringComparison.Ordinal))
		{
			m.Error = r == "" ? "no answer" : r.Substring(5).Trim();
			return m;
		}
		static int[] Numbers(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries).Select((string x) => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
		static bool Plain(string s) => s != "" && s.All((char c) => c < 128 && (char.IsLetterOrDigit(c) || c == '_'));
		try
		{
			foreach (string line in r.Split('\n'))
			{
				string[] p = line.Split('\t');
				switch (p[0])
				{
					case "name": m.Name = p[1..]; break;
					case "help": m.Help.Add(p[1..]); break;
					case "needs": m.Needs = Numbers(p[1]); break;
					case "buffs": m.Buffs.UnionWith(Numbers(p[1])); break;
					case "res": if (!Plain(p[1])) throw new FormatException("res name " + p[1]); m.Res.Add((p[1], int.Parse(p[2], CultureInfo.InvariantCulture))); break;
					case "watch": m.Watch.Add(p[1]); break;
					case "word": m.Words[p[1]] = p[1..]; break;
					case "switch":
						if (!Plain(p[1])) throw new FormatException("switch key " + p[1]);
						ModeSwitch w = new ModeSwitch { Key = p[1], On = p[2] == "1", Air = Numbers(p[3]), Name = p[5..] };
						foreach (string pair in p[4].Split(',', StringSplitOptions.RemoveEmptyEntries))
						{
							int[] v = pair.Split(':').Select((string x) => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
							w.Stop.Add((v[0], v[1]));
						}
						m.Switches.Add(w);
						break;
					case "about": m.Switches[^1].About.Add(p[1..]); break;
				}
			}
			m.Res.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
			if (m.Needs.Length == 0) m.Error = "needs is empty";
			else if (m.Switches.Count > ModeSwitches) m.Error = "more than " + ModeSwitches + " switches";
		}
		catch (Exception ex) { m.Error = ex.Message; }
		return m;
	}

	// ---- the panel ----

	// The entry picked in the list; its switches are drawn under it. "" and unknown ids show the first mode that is on.
	private string ShownMode()
	{
		string id = cfg.ShownMode ?? "";
		if (id == RimuruId || modes.Exists((ModeFile m) => m.Id == id)) return id;
		return modes.Find(ModeOn)?.Id ?? RimuruId;
	}

	private ModeFile? ShownFile()
	{
		string id = ShownMode();
		return id == RimuruId ? null : modes.Find((ModeFile m) => m.Id == id);
	}

	// The same array comes back until something changes, so the list does not see new options every frame.
	private string[] ModeNames()
	{
		string lang;
		try { lang = Tr.Language() ?? ""; } catch { lang = ""; }
		string key = lang + "|" + cfg.Rimuru + "|" + string.Join(",", cfg.Modes) + "|" + string.Join(",", modes.Select((ModeFile m) => m.Id));
		if (key == modeNamesFor) return modeNames;
		modeNamesFor = key;
		string on = " · " + Tr.T("켜짐");
		return modeNames = modes.Select((ModeFile m) => (m.Name.Length > 0 ? Say(m.Name) : m.Id) + (ModeOn(m) ? on : "")).Prepend(Tr.T("리무루 모드") + (cfg.Rimuru ? on : "")).ToArray();
	}

	private HudElement ModesUI(HudElement rimuru)
	{
		static TextElement Say0(Func<string> text, int width = 0, bool strong = false) => new TextElement(text, null, strong, width);
		List<HudElement> rows = new List<HudElement>
		{
			Row(Say0(() => ShownFile() is ModeFile m ? (m.Name.Length > 0 ? Say(m.Name) : m.Id) : "", 225, strong: true), new ToggleElement(() => "", () => ShownFile() is ModeFile m && ModeOn(m), delegate(bool v)
			{
				if (ShownFile() is not ModeFile m) return;
				SetMode(m, v);
				Save();
			}), Btn("?", delegate
			{
				if (ShownFile() is ModeFile m) ShowHelp(m.Name, m.Help);
			}, 34)),
			new ConditionalElement(() => ShownFile() is ModeFile m && m.Error != "", Say0(() => Tr.T("파일 오류") + " · " + (ShownFile()?.Error ?? ""), 380))
		};
		for (int n = 0; n < ModeSwitches; n++)
		{
			int i = n;
			ModeSwitch? At() => ShownFile() is ModeFile m && i < m.Switches.Count ? m.Switches[i] : null;
			rows.Add(new ConditionalElement(() => At() != null, Row(Say0(() => At() is ModeSwitch w ? "└ " + Say(w.Name) : "", 225), new ToggleElement(() => "", () => At() is ModeSwitch w && SwitchOn(ShownFile()!, w), delegate(bool v)
			{
				if (At() is not ModeSwitch w) return;
				SetModeSwitch(ShownFile()!, w, v);
				Save();
			}), Btn("?", delegate
			{
				if (At() is ModeSwitch w) ShowHelp(w.Name, w.About);
			}, 34))));
		}
		return Col(Row(Txt(() => "직업 모드", 110, strong: true), new DropdownElement(() => ShownMode() == RimuruId ? 0 : modes.FindIndex((ModeFile m) => m.Id == ShownMode()) + 1, ModeNames, delegate(int i)
		{
			if (i < 0 || i > modes.Count) return;
			cfg.ShownMode = i == 0 ? RimuruId : modes[i - 1].Id;
			HideTopic();
			Save();
		}, 235f)), new ConditionalElement(() => ShownFile() == null, rimuru, Col(rows.ToArray())));
	}

	// The help window with the texts of a mode file.
	private void ShowHelp(string[] title, List<string[]> lines)
	{
		fileHelp = lines.Prepend(title).Select(Say).ToArray();
		ShowTopic(topics.Length);
	}

	private string[] fileHelp = Array.Empty<string>();

	private string TopicLine(int n)
	{
		if (topic < 0) return "";
		if (topic < topics.Length) return Tr.T(topics[topic][n]);
		return n < fileHelp.Length ? fileHelp[n] : "";
	}

	// ---- the two hooks a switch can ask for ----

	private static Dictionary<int, int> stops = new Dictionary<int, int>();   // stage group -> next stage that is not taken
	private static HashSet<int> airs = new HashSet<int>();                    // skills played in their air form on the ground
	private static int followUpCuts;
	private int cutsSeen;
	private Harmony? counterHook;
	private MethodInfo? counterStep;
	private bool counterFailed;

	private const float AirWindow = 0.2f;
	private static int airSkill, airGroup;
	private static float airUntil;
	private static int airStarts;
	private int airsSeen;
	private Harmony? airHook;
	private MethodInfo? airUse, airGround;
	private bool airFailed;

	// Each hook is in only while a switch of a mode that is on wants it: the game calls these places for every entity.
	private void SyncHooks()
	{
		Dictionary<int, int> stop = new Dictionary<int, int>();
		HashSet<int> air = new HashSet<int>();
		if (!disposed)
		{
			foreach (ModeFile m in modes)
			{
				if (!ModeOn(m)) continue;
				foreach (ModeSwitch w in m.Switches)
				{
					if (!SwitchOn(m, w)) continue;
					foreach ((int stages, int next) in w.Stop) stop[stages] = next;
					air.UnionWith(w.Air);
				}
			}
		}
		stops = counterFailed ? new Dictionary<int, int>() : stop;
		airs = airFailed ? new HashSet<int>() : air;
		airUntil = 0f;
		SyncStop(stop.Count > 0);
		SyncAir(air.Count > 0);
	}

	private void SyncStop(bool on)
	{
		if (on == (counterHook != null) || (on && counterFailed)) return;
		try
		{
			if (!on)
			{
				counterHook!.Unpatch(counterStep, AccessTools.Method(typeof(InputHelper), nameof(AfterNextStage)));
				counterHook = null;
				ModeNote("STOP hook out");
				return;
			}
			counterStep = AccessTools.Method(typeof(LogicRuntimeBlock).Assembly.GetType("Panda.ZGame.BattleLogicHelper+StageBehaveFuncHelper") ?? AccessTools.TypeByName("StageBehaveFuncHelper"), "behaveSetNextStageIdx");
			if (counterStep == null) throw new MissingMethodException("behaveSetNextStageIdx");
			Harmony hook = api.Harmony.Create("toolkit.modes.stop");
			hook.Patch(counterStep, postfix: new HarmonyMethod(AccessTools.Method(typeof(InputHelper), nameof(AfterNextStage))));
			counterHook = hook;
			ModeNote("STOP hook in");
		}
		catch (Exception ex)
		{
			counterFailed = true;
			stops = new Dictionary<int, int>();
			ModeNote("STOP hook failed: " + ex.Message);
			api.Log.Warning("InputHelper stop hook: " + ex.Message);
		}
	}

	// Example Skyfall, 141901: the game sets stage 3 (jump back) when a resource is high enough and -1 (skill ends) when it is
	// not. Only that choice of my own skill is changed; damage, cost and every other skill stay as they are.
	// Same place as StarOverlay "공중 반격 후속 끄기".
	private static void AfterNextStage(ZEntity __0, LogicRuntimeBlock __2)
	{
		if (stops.Count == 0) return;
		try
		{
			var data = __2?.BlockData;
			if (data == null || data.NextStageIdx < 0 || !stops.TryGetValue(data.LogicDataId, out int next) || data.NextStageIdx != next) return;
			ZEntity? me = ZSingleton<ZEntityMgr>.Instance?.MainEntity;
			if (me == null || __0 == null || me.Pointer != __0.Pointer) return;
			data.NextStageIdx = -1;
			followUpCuts++;
		}
		catch { }
	}

	// Example Skyfall: on the ground it first leaps up (0.53 s against 0.33 s in the air, measured 2027-01-01). The skill asks once at its
	// start whether I stand on the ground; for that one question of my own skill the answer is no. Same way as StarOverlay.
	private void SyncAir(bool on)
	{
		if (on == (airHook != null) || (on && airFailed)) return;
		try
		{
			if (!on)
			{
				DropAir();
				ModeNote("AIR hook out");
				return;
			}
			airUse = AccessTools.Method(typeof(CharCtrlCompBase), "UseSkill");
			airGround = AccessTools.Method(typeof(LogicRuntimeBlock).Assembly.GetType("Panda.ZGame.BattleLogicHelper+StageConditionHelper") ?? AccessTools.TypeByName("StageConditionHelper"), "conditionIsInGround");
			if (airUse == null || airGround == null) throw new MissingMethodException(airUse == null ? "UseSkill" : "conditionIsInGround");
			airHook = api.Harmony.Create("toolkit.modes.air");
			airHook.Patch(airUse, prefix: new HarmonyMethod(AccessTools.Method(typeof(InputHelper), nameof(BeforeUseSkill))));
			airHook.Patch(airGround, postfix: new HarmonyMethod(AccessTools.Method(typeof(InputHelper), nameof(AfterInGround))));
			ModeNote("AIR hook in");
		}
		catch (Exception ex)
		{
			airFailed = true;
			airs = new HashSet<int>();
			try { DropAir(); } catch { }
			ModeNote("AIR hook failed: " + ex.Message);
			api.Log.Warning("InputHelper air hook: " + ex.Message);
		}
	}

	private void DropAir()
	{
		Harmony? hook = airHook;
		airHook = null;
		if (hook == null) return;
		if (airUse != null) hook.Unpatch(airUse, AccessTools.Method(typeof(InputHelper), nameof(BeforeUseSkill)));
		if (airGround != null) hook.Unpatch(airGround, AccessTools.Method(typeof(InputHelper), nameof(AfterInGround)));
	}

	private static bool IsMe(ZEntity? e)
	{
		ZEntity? me = e == null ? null : ZSingleton<ZEntityMgr>.Instance?.MainEntity;
		return me != null && me.Pointer == e!.Pointer;
	}

	private static void BeforeUseSkill(CharCtrlCompBase __instance, SkillControlData __1)
	{
		if (airs.Count == 0) return;
		try
		{
			if (__1 == null || !IsMe(__instance?.Host)) return;
			// Another skill of mine closes the question.
			int id = BaseSkill(__1.SkillId);
			bool wanted = airs.Contains(id);
			airSkill = wanted ? id : 0;
			airUntil = wanted ? Time.realtimeSinceStartup + AirWindow : 0f;
		}
		catch { }
	}

	// Called for every entity: nothing is read unless such a skill of mine has just begun.
	private static void AfterInGround(ZEntity __0, LogicRuntimeBlock __2, ref bool __result)
	{
		if (airUntil <= 0f) return;
		try
		{
			if (Time.realtimeSinceStartup > airUntil) { airUntil = 0f; return; }
			var data = __2?.BlockData;
			// The stages of a skill are its number and two more digits.
			if (data == null || data.LogicDataId / 100 != airSkill || !IsMe(__0)) return;
			// Once: later questions, such as the landing, get the game's own answer.
			airUntil = 0f;
			if (!__result) return;
			__result = false;
			airGroup = data.LogicDataId;
			airStarts++;
		}
		catch { }
	}
}
