using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Panda.ZGame;
using Panda.ZInput;
using RimuruPlan;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;
using UnityEngine;
using Zproto;
using ZUtil;

namespace PassionTrace;

// Rimuru mode (user 2026-12-27): a switch of its own. While transformed and in auto battle the preset rules rest and
// RimuruBrain picks every skill. Auto battle only swings the normals; the other slots are switched off in the game's
// own auto battle settings, which does not stop our presses (checked 12-27).
internal sealed partial class InputHelper
{
	private const int FormBuff = 2110188, LanceBuff = 2110189, ResonanceBuff = 2110190, ProgressBuff = 2110193, FastBuff = 2110034, IgoreusBuff = 2110138;

	private const string RimuruLogFile = "rimuru_mode_log.txt";

	// While one of these is held I am dodging by hand; skills go on the moment it is let go (user 12-27).
	private static readonly KeyCode[] moveKeys = { KeyCode.W, KeyCode.A, KeyCode.S, KeyCode.D, KeyCode.Space };

	// Leaving waits until the movement keys and Shift have been up for this long: moving can cut off the transformation.
	private const double StillFor = 300.0;

	private double movedAt = -1e9;

	// A skill pressed in the very moment the form appears is cut off and still uses up its cooldown (clone, game 12-28 21:45:
	// pressed after 18 ms, gone after 0.2 s). From 237 ms on it always came out in the logs.
	private const double FormSettle = 500.0;
	// The transformation was cut off when pressed 30 ms after a movement key came up (raid 12-28, cause not proven).
	private const double KeySettle = 200.0;

	private double formAt = -1.0;

	// Transform cooldown the game itself has shown for this cast. Once that is gone it is over, whatever the server list says
	// (the list does not know that cooldowns run faster with Tina).
	private long transformGameBegin;

	private bool formNow, focusSeen = true;

	private double traceX, traceZ;

	// Auto battle while waiting after a cut off transformation: switched on at most three times, never again once it was on.
	private bool cutAutoDone;
	private int cutAutoTries;
	private double cutAutoNext;

	private string traceKeys = "";

	private int traceSkill = -1;

	private long transformBegin = -1L;

	private readonly RimuruBrain brain = new RimuruBrain();

	private readonly RimuruCycle cycle = new RimuruCycle();

	// Igoreus was in an imagine slot the last time I was not transformed; the slot is empty while transformed.
	private bool igoreusOn;

	private double nextSlotLook;

	// H key of the game (GameApi.PressAutoBattle, a toggle). Set by the plugin.
	public static Func<string>? PressAuto;

	// Changing form switches auto battle off for a moment (game 12-28). It was on when the cycle began, so if it does not
	// come back by itself it is switched on again.
	private double autoWatchUntil = -1.0, autoOffAt = -1.0, nextAutoPress;

	private int autoTries;

	private bool leaveSoon;

	private bool autoSeen;

	// Own count of the Igoreus charges (2, one back every 60 s), in case the game gives no cooldown for it while transformed.
	private double igoreusCount = 2.0, igoreusCountAt = -1.0, igoreusMs = 60000.0;

	private long igoreusBegin = -1L;

	private readonly Queue<string> rimuruLog = new Queue<string>();

	private string lastPressNote = "";

	private bool rimuruLogDirty, rimuruActive, rimuruLua, rimuruStats, rimuruWarm;

	private double nextRimuruLog, nextRimuruStats, fastSeen = -1.0, fastSpeed = 1.0, serverOffset, nextFastNote;

	private bool WantsAi => (cfg.BattleRules && battleMask != 0) || cfg.Rimuru || ModesOn;

	private void SetRimuru(bool on)
	{
		cfg.Rimuru = on;
		cycle.Reset();
		autoWatchUntil = -1.0;
		LeaveRimuru();
		ForgetAi();
		ClearHeld();
		SyncRate();
		ListenAi();
		State(on ? "리무루 모드 · 변신 대기" : Running ? "대기" : "꺼짐");
		RimuruNote(on ? "ON" : "OFF");
		WarmRimuru();
	}

	// The first plan compiles the planner, which would be a visible hitch in the middle of a fight.
	private void WarmRimuru()
	{
		if (!cfg.Rimuru || rimuruWarm) return;
		rimuruWarm = true;
		System.Threading.Tasks.Task.Run(delegate
		{
			for (int i = 0; i < 40; i++) Planner.Decide(new Setup { AllowWait = false, Width = 30 }, Planner.Fresh());
		});
	}

	private void LeaveRimuru()
	{
		if (rimuruActive) RimuruNote("LEAVE");
		rimuruActive = false;
		brain.Reset();
		fastSeen = -1.0;
	}

	private void RimuruNote(string text)
	{
		rimuruLog.Enqueue(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + "\t" + text);
		while (rimuruLog.Count > 6000) rimuruLog.Dequeue();
		rimuruLogDirty = true;
	}

	private void FlushRimuru(bool force = false)
	{
		if (!rimuruLogDirty || (!force && Now < nextRimuruLog)) return;
		nextRimuruLog = Now + 5000.0;
		rimuruLogDirty = false;
		try { api.Data.Write(RimuruLogFile, Encoding.UTF8.GetBytes(string.Join("\n", rimuruLog) + "\n")); }
		catch { }
	}

	// True while Rimuru mode owns the fight, so the preset rules must not run this frame.
	private bool RimuruStep()
	{
		try
		{
			FlushRimuru();
			WarmRimuru();
			IReadOnlyList<ActiveBuff>? buffs = service.IsAvailable ? service.LocalBuffs : null;
			if (buffs == null || service.LocalEntityId.IsNone) return rimuruActive;
			int progress = 0, fastMs = 0;
			long fastEnd = 0L, igoreusEnd = 0L;
			bool igoreusBuff = false, form = false, lance = false, resonance = false, fastOn = false;
			for (int i = 0; i < buffs.Count; i++)
			{
				ActiveBuff b = buffs[i];
				switch (b.BaseId)
				{
				case FormBuff: form = true; break;
				case IgoreusBuff: igoreusBuff = true; igoreusEnd = Math.Max(igoreusEnd, b.CreateTimeMs + b.DurationMs); break;
				case LanceBuff: lance = true; break;
				case ResonanceBuff: resonance = true; break;
				case ProgressBuff: progress = Math.Max(progress, BuffCount(b.Stacks, b.Layer)); break;
				case FastBuff: fastOn = true; if (b.CreateTimeMs + b.DurationMs > fastEnd) { fastEnd = b.CreateTimeMs + b.DurationMs; fastMs = b.DurationMs; } break;
				}
			}
			formNow = form;
			if (Application.isFocused != focusSeen) { focusSeen = Application.isFocused; if (form || cycle.Active) RimuruNote(focusSeen ? "FOCUS back" : "FOCUS lost"); }
			if (!form) formAt = -1.0;
			else if (formAt < 0.0) { formAt = Now; RimuruNote("FORM"); }
			ZEntityMgr mgr = ZSingleton<ZEntityMgr>.Instance;
			ZEntity player = mgr?.MainEntity;
			CountIgoreus(fastOn);
			if (!form && player != null && !cycle.Active && Now >= nextSlotLook)
			{
				nextSlotLook = Now + 500.0;
				bool on = ImagineSlot(player, RimuruCycle.Igoreus) > 0;
				if (on != igoreusOn) RimuruNote("IGOREUS " + (on ? "equipped" : "not equipped"));
				igoreusOn = on;
			}
			bool auto = player != null && player.GetIsAutoBattle();
			if (auto != autoSeen) RimuruNote("AUTO " + (auto ? "on" : "off") + (form ? "" : " (not transformed)"));
			bool autoWas = autoSeen;
			autoSeen = auto;
			// After a cut off transformation H to switch auto battle on is no stop, H to switch it off is.
			if (Application.isFocused && Input.GetKeyDown(KeyCode.H) && (!cycle.Cut || autoWas) && (cycle.Active || autoWatchUntil >= 0.0))
			{
				RimuruNote("CYCLE stopped by H");
				cycle.Reset();
				autoWatchUntil = -1.0;
			}
			if (player == null || !cfg.RimuruIgoreus) { cycle.Reset(); autoWatchUntil = -1.0; }
			KeepAuto(auto, form);
			if (player == null || (!cycle.Active && (!form || !auto)))
			{
				if (rimuruActive) LeaveRimuru();
				if (!cfg.Repeat && !cfg.BattleRules && !(ModesOn && modeHere != null)) State(form ? "리무루 모드 · 자동전투 대기" : "리무루 모드 · 변신 대기");
				return false;
			}
			if (!form && rimuruActive) LeaveRimuru();
			if (form && !rimuruActive)
			{
				rimuruActive = true;
				brain.Reset();
				brain.Log = RimuruNote;
				nextRimuruStats = 0.0;
				RimuruNote("ENTER");
			}
			bool moving = Application.isFocused && Array.Exists(moveKeys, (KeyCode k) => Input.GetKey(k));
			// Shift only matters for the form change; in the fight itself the skills go on.
			bool shift = Application.isFocused && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift));
			if (moving || shift) movedAt = Now;
			TraceCycle(player);
			if (cycle.Cut)
			{
				// Out of the form until the cooldown is over: my own keys and preset rules work as without this mode.
				CutAuto(player, auto);
				RimuruCycleStep(player, form, igoreusBuff, clean: false, paused: false);
				if (cycle.Cut)
				{
					if (!cfg.Repeat && !cfg.BattleRules) State("리무루 모드 · 변신 쿨타임 대기");
					return false;
				}
			}
			else { cutAutoDone = false; cutAutoTries = 0; cutAutoNext = 0.0; }
			if (heldMask != 0) ClearHeld();
			if (editOpen) { State("조건 편집 중 · 저장 후 재개"); return true; }
			if (!listening) { State("AI 감지 연결 실패"); return true; }
			ZInputManager input = ZSingleton<ZInputManager>.Instance;
			if (input == null || input.GetActiveFirstSchemeId() != 1) { State("전투 입력 대기"); return true; }
			if (Application.isFocused)
			{
				for (int i = 1; i < physicalKeys.Length; i++)
				{
					if (Input.GetKey(physicalKeys[i])) { State("리무루 모드 · 직접 누르는 중"); return true; }
				}
			}
			if (cycle.Active)
			{
				// Casting turns into Returning and presses in the same frame, so the buff alone counts too.
				bool keySettle = Now - movedAt < KeySettle && (cycle.Now == RimuruCycle.Phase.Returning || (cycle.Now == RimuruCycle.Phase.Casting && igoreusBuff));
				RimuruCycleStep(player, form, igoreusBuff, clean: false, paused: moving || shift || keySettle, noTarget: LiveTarget(mgr, player, out _) == 0L);
				return true;
			}
			if (!TargetReady(mgr, player)) return true;
			if (!ReadRimuruStats()) { State("리무루 모드 · 능력치 조회 대기"); return true; }

			int blue = ReadEnergy(player, 28011);
			if (blue < 0) { State("리무루 모드 · 코어 조회 불가"); return true; }
			int skill = player.GetSkillId();
			RimuruBrain.Sense s = new RimuruBrain.Sense
			{
				Now = Now,
				Skill = skill > 99999 ? skill / 100 : skill,
				Blue = blue,
				Progress = progress,
				Lance = lance,
				Resonance = resonance,
				Moving = moving,
				Charge = 2.0
			};
			CDData dash = RimuruCd(2704), clone = RimuruCd(2705), megiddo = RimuruCd(2706);
			if (dash != null)
			{
				// Progress runs over all charges together (0.5 = one of two), checked in the game log 12-27.
				int max = Math.Max(1, dash.CdMaxLayer);
				s.Charge = Math.Clamp(dash.Progress * max, (double)dash.CdCurLayer, Math.Min(max, dash.CdCurLayer + 0.999));
			}
			if (clone != null) s.CloneLeft = CdLeft(clone);
			if (megiddo != null)
			{
				s.MegiddoLeft = CdLeft(megiddo);
				// Megiddo at 0 cores gives part of its cooldown back; the share depends on dupes.
				if (megiddo.InitProgress > 0.05f && megiddo.InitProgress < 0.95f) brain.Stats.MegiddoRefund = megiddo.InitProgress;
			}
			if (fastOn != (fastSeen >= 0.0))
			{
				fastSeen = fastOn ? Now : -1.0;
				nextRimuruStats = 0.0;
				RimuruNote(fastOn ? "FAST ON" : "FAST OFF");
			}
			if (fastOn && fastSpeed > 1.0 && fastMs > 0)
			{
				// By the server clock, so it is also right when the mode starts in the middle of it.
				double left = serverOffset > 0.0 ? fastEnd - (Now + serverOffset) : fastMs - (Now - fastSeen);
				s.TinaLeft = Math.Clamp(left, 0.0, fastMs) / 1000.0;
				brain.Stats.TinaSpeed = fastSpeed;
			}
			// Raw values once a second while cooldowns run faster: to check in the log that they are read right.
			if (fastOn && Now >= nextFastNote)
			{
				nextFastNote = Now + 1000.0;
				RimuruNote(string.Format(CultureInfo.InvariantCulture, "FAST speed={0:0.00} left={1:0.0} charge={2:0.00} clone={3:0.0} meg={4:0.0} acc={5:0.00}/{6:0.00}", fastSpeed, s.TinaLeft, s.Charge, s.CloneLeft, s.MegiddoLeft, dash?.CdAccelerateRate ?? -1f, clone?.CdAccelerateRate ?? -1f));
			}

			if (cfg.RimuruIgoreus && igoreusOn)
			{
				double wait = Math.Max(RimuruCycle.ChargeIn(IgoreusCharges(RimuruCd(RimuruCycle.Igoreus)), igoreusMs / 1000.0, s.TinaLeft, fastOn ? fastSpeed : 1.0), TransformLeft());
				if (igoreusBuff) wait = Math.Max(wait, serverOffset > 0.0 ? (igoreusEnd - (Now + serverOffset)) / 1000.0 : 20.0);
				s.LeaveSoon = wait <= 10.0;
				s.LeaveIn = wait;
				if (s.LeaveSoon != leaveSoon) RimuruNote(string.Format(CultureInfo.InvariantCulture, "SOON {0} wait={1:0.0} own={2:0.00} tina={3:0.0}", s.LeaveSoon ? "on" : "off", wait, igoreusCount, s.TinaLeft));
				leaveSoon = s.LeaveSoon;
			}
			if (Now - formAt < FormSettle) { State("리무루 모드 · 변신 직후 대기"); return true; }
			Act act = brain.Tick(s);
			if (cfg.RimuruIgoreus && igoreusOn && Now - movedAt >= StillFor && brain.Clean(s, out bool soon) && RimuruCycleStep(player, form, igoreusBuff, clean: true, paused: false, soon)) return true;
			State("리무루 모드 · " + (s.Moving ? "이동 중 멈춤" : brain.Choice == Act.None ? "스킬 쓰는 중" : "다음: " + RimuruName(brain.Choice)));
			if (act == Act.None) return true;
			int slot = act switch { Act.Normal => 1, Act.Dash => 2, Act.Clone => 3, Act.Lance => 4, Act.Megiddo => 6, _ => 0 };
			if (slot == 0) return true;
			PressRimuru(player, slot, RimuruBrain.SkillOf(act));
			return true;
		}
		catch (Exception ex)
		{
			cfg.Rimuru = false;
			cycle.Reset();
			LeaveRimuru();
			SyncRate();
			State("리무루 모드 오류 · " + ex.GetType().Name);
			RimuruNote("ERROR " + ex);
			FlushRimuru(force: true);
			api.Log.Error("InputHelper Rimuru " + ex);
			return true;
		}
	}

	// Auto battle goes off about 50 ms after the form is back and stays off (game 12-28), so it is pressed as soon as that shows.
	private void KeepAuto(bool auto, bool form)
	{
		if (autoWatchUntil < 0.0 || cycle.Active) return;
		if (Now > autoWatchUntil || autoTries >= 3) { autoWatchUntil = -1.0; return; }
		if (auto || !form) { autoOffAt = -1.0; return; }
		if (autoOffAt < 0.0) autoOffAt = Now;
		if (Now - autoOffAt < 150.0 || Now < nextAutoPress) return;
		autoTries++;
		nextAutoPress = Now + 700.0;
		RimuruNote("AUTO pressed: " + (PressAuto?.Invoke() ?? "no function"));
	}

	private void CutAuto(ZEntity player, bool auto)
	{
		if (auto) { cutAutoDone = true; return; }
		if (cutAutoDone || cutAutoTries >= 3 || Now < cutAutoNext || player.GetAttrState() == EActorState.ActorStateDead) return;
		cutAutoTries++;
		cutAutoNext = Now + 700.0;
		RimuruNote("AUTO pressed while waiting: " + (PressAuto?.Invoke() ?? "no function"));
	}

	// A new begin time in the server's cooldown list is a cast.
	private void CountIgoreus(bool fast)
	{
		if (igoreusCountAt >= 0.0) igoreusCount = Math.Min(2.0, igoreusCount + (Now - igoreusCountAt) / igoreusMs * (fast ? Math.Max(1.0, fastSpeed) : 1.0));
		igoreusCountAt = Now;
		IReadOnlyList<SkillCooldown> list = service.LocalCooldowns;
		if (list == null) return;
		for (int i = 0; i < list.Count; i++)
		{
			SkillCooldown c = list[i];
			if (BaseSkill(c.SkillId) != RimuruCycle.Igoreus || c.BeginTimeMs <= 0 || c.BeginTimeMs == igoreusBegin) continue;
			bool first = igoreusBegin < 0L;
			igoreusBegin = c.BeginTimeMs;
			if (c.DurationMs > 1000) igoreusMs = c.DurationMs;
			// An old entry seen at the start is not a cast of now.
			double age = serverOffset > 0.0 ? Now + serverOffset - c.BeginTimeMs : 0.0;
			if (first && age > 3000.0) continue;
			igoreusCount = Math.Max(0.0, igoreusCount - 1.0);
			RimuruNote(string.Format(CultureInfo.InvariantCulture, "IGOREUS cast, own={0:0.00} cd={1} charge={2}", igoreusCount, c.DurationMs, c.ChargeCount));
		}
	}

	// The game's own cooldown when it gives one, else the server's list. That list does not know about faster cooldowns, so
	// it can only be too long, never too short.
	private double TransformLeft()
	{
		CDData cd = RimuruCd(RimuruCycle.Transform);
		bool cast = TransformCast(out long begin, out int length);
		if (cd != null) { if (cast) transformGameBegin = begin; return CdLeft(cd); }
		if (cast && !formNow && begin == transformGameBegin) return 0.0;
		return cast && serverOffset > 0.0 ? Math.Max(0.0, begin + length - (Now + serverOffset)) / 1000.0 : 0.0;
	}

	private bool TransformCast(out long begin, out int length)
	{
		begin = 0L; length = 0;
		IReadOnlyList<SkillCooldown> list = service.LocalCooldowns;
		if (list == null) return false;
		for (int i = 0; i < list.Count; i++)
		{
			SkillCooldown c = list[i];
			if (BaseSkill(c.SkillId) != RimuruCycle.Transform || c.BeginTimeMs <= begin) continue;
			begin = c.BeginTimeMs; length = c.DurationMs;
		}
		return begin > 0L;
	}

	// What happens between leaving and being transformed again, to find out why the transformation sometimes does not come
	// although its cooldown starts (raid 12-28).
	private void TraceCycle(ZEntity player)
	{
		if (TransformCast(out long begin, out int length) && begin != transformBegin)
		{
			transformBegin = begin;
			RimuruNote("TRANSFORM cooldown started, cd=" + length + (serverOffset > 0.0 ? " age=" + (Now + serverOffset - begin).ToString("0", CultureInfo.InvariantCulture) + "ms" : ""));
		}
		if (!cycle.Active) { traceKeys = ""; traceSkill = -1; return; }
		string keys = "";
		if (Application.isFocused)
		{
			foreach (KeyCode k in moveKeys) if (Input.GetKey(k)) keys += " " + k;
			if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) keys += " Shift";
			for (int i = 1; i < physicalKeys.Length; i++) if (Input.GetKey(physicalKeys[i])) keys += " " + physicalKeys[i];
		}
		int skill = player.GetSkillId();
		if (keys == traceKeys && skill == traceSkill) return;
		traceKeys = keys; traceSkill = skill;
		double px = api.PlayerState.Position.X, pz = api.PlayerState.Position.Z;
		double moved = Math.Sqrt((px - traceX) * (px - traceX) + (pz - traceZ) * (pz - traceZ));
		traceX = px; traceZ = pz;
		RimuruNote(string.Format(CultureInfo.InvariantCulture, "TRACE {0} skill={1} transform={2:0.0} keys={3} moved={4:0.00}{5}", cycle.Now, skill, TransformLeft(), keys == "" ? "none" : keys.Trim(), moved, Application.isFocused ? "" : " unfocused"));
	}

	private static int BaseSkill(int id) => id > 99999 ? id / 100 : id;

	// Imagine slots are 7 and 8, in the order I equipped them.
	private int ImagineSlot(ZEntity player, int want)
	{
		for (int slot = 7; slot <= 8; slot++)
		{
			if (BaseSkill(ZBattleUtils.GetSkillIdBySlot(player, slot)) == want || BaseSkill(ResolveId(0, slot)) == want) return slot;
		}
		return 0;
	}

	// The game's own number when it gives one, else my count.
	private double IgoreusCharges(CDData? cd)
	{
		if (cd == null) return igoreusCount;
		int max = Math.Max(1, cd.CdMaxLayer);
		return igoreusCount = Math.Clamp(cd.Progress * max, (double)cd.CdCurLayer, Math.Min(max, cd.CdCurLayer + 0.999));
	}

	private const string CycleFile = "rimuru_cycle.lua";
	private string cycleText = "";
	private double nextCycleLook;

	// Looks once a second for a changed script in the data folder, so the rules can be changed without a restart.
	private void LoadCycleScript()
	{
		if (Now < nextCycleLook || !api.Lua.Ready) return;
		nextCycleLook = Now + 1000.0;
		string text;
		try { text = Encoding.UTF8.GetString(api.Data.Read(CycleFile) ?? Array.Empty<byte>()).TrimStart('\uFEFF'); }
		catch { text = ""; }
		if (text == cycleText) return;
		cycleText = text;
		cycle.Script = null;
		if (cycle.Active) cycle.Reset();
		if (text.Trim() == "") { RimuruNote("LUA none, built-in rules"); return; }
		try
		{
			api.Lua.DoString("rawset(_G, '__rim_c', nil) rawset(_G, '__rim_cyc', nil)");
			api.Lua.DoString(text);
			api.Lua.DoString("rawset(_G, '__rim_cyc_out', type(rawget(_G, '__rim_cyc')))");
			if (api.Lua.ReadGlobalString("__rim_cyc_out") != "function") { RimuruNote("LUA not loaded, built-in rules"); return; }
			cycle.Script = RunCycleScript;
			RimuruNote("LUA loaded, " + text.Length + " characters");
		}
		catch (Exception ex) { RimuruNote("LUA error, built-in rules: " + ex.Message); }
	}

	private string? RunCycleScript(string args)
	{
		try
		{
			api.Lua.DoString("rawset(_G, '__rim_cyc_out', '') local ok, r = pcall(rawget(_G, '__rim_cyc'), {" + args + "}) rawset(_G, '__rim_cyc_out', (ok and '' or 'ERROR ') .. tostring(r))");
			string r = api.Lua.ReadGlobalString("__rim_cyc_out") ?? "";
			if (r != "" && !r.StartsWith("ERROR ")) return r;
			RimuruNote("LUA failed, built-in rules: " + r);
		}
		catch (Exception ex) { RimuruNote("LUA failed, built-in rules: " + ex.Message); }
		return null;
	}

	// True while the Igoreus cycle owns the frame.
	private bool RimuruCycleStep(ZEntity player, bool form, bool buff, bool clean, bool paused, bool soon = false, bool noTarget = false)
	{
		CDData igoreus = RimuruCd(RimuruCycle.Igoreus);
		double transformLeft = TransformLeft();
		cycle.Log = RimuruNote;
		LoadCycleScript();
		double charges = IgoreusCharges(igoreus);
		bool was = cycle.Active;
		int want = cycle.Tick(new RimuruCycle.Sense
		{
			Now = Now, Form = form, Buff = buff, Clean = clean, Paused = paused, Soon = soon, NoTarget = noTarget,
			Skill = BaseSkill(player.GetSkillId()),
			Charges = charges,
			TransformLeft = transformLeft
		});
		if (cycle.Active) { autoWatchUntil = Now + 3000.0; autoOffAt = -1.0; nextAutoPress = 0.0; autoTries = 0; }
		if (!was && cycle.Active)
		{
			RimuruNote(string.Format(CultureInfo.InvariantCulture, "IGOREUS game={0} own={1:0.00} transform={2}", igoreus == null ? "none" : igoreus.CdCurLayer + "/" + igoreus.CdMaxLayer + " " + igoreus.Progress.ToString("0.00", CultureInfo.InvariantCulture), igoreusCount, transformLeft.ToString("0.0", CultureInfo.InvariantCulture) + (RimuruCd(RimuruCycle.Transform) == null ? " (no game data)" : "")));
		}
		if (cycle.Active) State("리무루 모드 · " + (paused ? "이동 중 멈춤" : "이그레우스 쓰고 다시 변신"));
		if (want == 0) return cycle.Active || cycle.Waiting;
		int slot = ImagineSlot(player, want);
		if (slot > 0)
		{
			if (PressRimuru(player, slot, want) && want == RimuruCycle.Igoreus) cycle.IgoreusPressed();
		}
		else if (lastPressNote != "NO SLOT " + want) RimuruNote(lastPressNote = "NO SLOT " + want);
		return cycle.Active;
	}

	// Same way of pressing as the preset rules (RepeatStep): the id of the slot if the game gives one, else the slot alone.
	// While transformed the id by slot can be missing although the slot data has the skill, so both are looked at.
	private bool PressRimuru(ZEntity player, int slot, int want)
	{
		int raw = ZBattleUtils.GetSkillIdBySlot(player, slot);
		int data = ResolveId(0, slot);
		bool match = raw == want || raw / 100 == want || data == want || data / 100 == want;
		string note = $"PRESS slot={slot} want={want} raw={raw} data={data}" + (match ? "" : " REFUSED");
		if (note != lastPressNote) RimuruNote(lastPressNote = note);
		// Only ever press the skill that was planned, whatever else the slot may hold at that moment.
		if (!match) return false;
		if (raw > 0) ZBattleUtils.InputSkillBySlot(player, slot, raw);
		else RequestCurrent(player, slot, data);
		return true;
	}

	private static string RimuruName(Act a) => a switch { Act.Dash => "돌진참", Act.Clone => "분신", Act.Lance => "염광 관류", Act.Megiddo => "메기도", _ => "평타" };

	// Null = not on cooldown (a full dash has no data either).
	private static CDData? RimuruCd(int skill)
	{
		return ZBattleUtils.TryGetCDData(skill + "_skill_cd_key", out CDData d) ? d : null;
	}

	private static double CdLeft(CDData d) => Math.Clamp(1.0 - d.Progress, 0.0, 1.0) * d.CdOriginLen;

	// Attack speed 11720, haste 11930, mastery 11940, cooldown speed 11960; ten-thousandths, once a second.
	private bool ReadRimuruStats()
	{
		if (Now < nextRimuruStats) return rimuruStats;
		nextRimuruStats = Now + 1000.0;
		if (!api.Lua.Ready) return rimuruStats;
		if (!rimuruLua)
		{
			api.Lua.DoString(@"rawset(_G, '__rim_rd', function()
  local o = {}
  for _, id in ipairs({ 11720, 11930, 11940, 11960 }) do
    local v = -1
    pcall(function() v = tonumber(Z.EntityMgr.PlayerEnt:GetLuaAttr(id).Value) or -1 end)
    o[#o + 1] = string.format('%d', math.floor(v))
  end
  local now = 0
  pcall(function() now = tonumber(tostring(Z.TimeTools.Now())) or 0 end)
  o[#o + 1] = string.format('%.0f', now)
  rawset(_G, '__rim_out', table.concat(o, ','))
end)");
			rimuruLua = true;
		}
		api.Lua.DoString("if rawget(_G, '__rim_rd') then __rim_rd() else rawset(_G, '__rim_out', 'gone') end");
		string text = api.Lua.ReadGlobalString("__rim_out") ?? "";
		if (text == "gone") { rimuruLua = false; nextRimuruStats = 0.0; return rimuruStats; }
		string[] p = text.Split(',');
		if (p.Length != 5 || !int.TryParse(p[0], out int speed) || !int.TryParse(p[1], out int haste) || !int.TryParse(p[2], out int mastery) || !int.TryParse(p[3], out int fastAttr)) return rimuruStats;
		if (double.TryParse(p[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double server) && server > 0.0) serverOffset = server - Now;
		if (speed < 0 || haste < 0 || mastery < 0) return rimuruStats;
		Setup u = brain.Stats;
		double a = speed / 10000.0, h = haste / 10000.0, m = mastery / 10000.0;
		if (!rimuruStats || u.AttackSpeed != a || u.Haste != h || u.Mastery != m) RimuruNote("STATS speed=" + speed + " haste=" + haste + " mastery=" + mastery);
		u.AttackSpeed = a; u.Haste = h; u.Mastery = m;
		u.Prepare();
		if (fastAttr > 0) fastSpeed = 1.0 + fastAttr / 10000.0;
		return rimuruStats = true;
	}
}
