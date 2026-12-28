using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Domain.GameData;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

/// <summary>
/// Buff tracker (hub "버프 트래커"): picked buffs of the player ("me") and picked debuffs/buffs on the current target ("target")
/// as round icons with a time ring and stacks, StarOverlay style. Every icon is its own small window (moved in Stellar's layout edit).
/// Data: Lua ent:GetLuaAttr(Z.LocalAttr.ENowBuffList) (checked 12-08 with run.lua, also works on monsters);
/// target uuid: PureEntityAttrPlayerTargetExtensions.GetAttrTargetId(PlayerEnt), the way TargetLens reads it. Read only, no server calls.
/// </summary>
internal sealed class BuffTracker : IDisposable
{
	public sealed class Item
	{
		public int Uid { get; set; }

		public string Src { get; set; } = "me";

		public bool Time { get; set; } = true;

		public bool Stacks { get; set; } = true;

		public bool Hide { get; set; }

		/// <summary>"ring" (empties with the time), "ring-reverse" (fills), "bar" (icon and a bar that shrinks right to left) or "none".</summary>
		public string Gauge { get; set; } = "ring";

		public string Color { get; set; } = "#4FC3F7";

		/// <summary>Combination: the time comes from this buff (0 none); stacks stay the item's own.</summary>
		public int TimeUid { get; set; }

		/// <summary>Outer ring: the time of this buff; when it is gone the stacks count as reset (0 none).</summary>
		public int ResetUid { get; set; }

		/// <summary>"auto", "text", "buff", "skill", "imagine", "prof".</summary>
		public string ImgMode { get; set; } = "auto";

		public string ImgVal { get; set; } = "";

		/// <summary>This icon's own size (0 = the common size setting).</summary>
		public int Size { get; set; }
	}

	private sealed class Live
	{
		public int Stacks;

		public long EndsAt;

		public long Total;
	}

	private sealed class Meta
	{
		public string Name = "";

		public string Design = "";

		public string Icon = "";

		public int Type = -1;
	}

	private sealed class Seen
	{
		public Live L = new Live();

		public long At;

		public int StateStacks;

		public long StateEnds;
	}

	private sealed class Tex
	{
		public object? T;

		public UvRect Uv;

		public string Key = "";

		public bool Fallback;

		/// <summary>An imagine buff showing another picture until the imagine picture loads (asked again every 1 s, 10 times).</summary>
		public bool WaitImagine;

		public long Born;

		public long NextTry;
	}

	private const string InitLua = @"
local function N(x) return string.format('%d', math.floor(tonumber(x) or 0)) end
local function C(s) return (tostring(s or ''):gsub('[\t\n\r|;]', ' ')) end
rawset(_G, '__bt_read', function(tgt)
  local function rd(e)
    local o = {}
    local ok, l = pcall(function() return e:GetLuaAttr(Z.LocalAttr.ENowBuffList).Value end)
    if ok and l then
      local n = tonumber(l.count) or 0
      for i = 0, n - 1 do
        local it = l[i]
        if it then o[#o + 1] = N(it.BuffBaseId) .. ',' .. N(it.Layer) .. ',' .. N(it.CreateTime) .. ',' .. N(it.Duration) end
      end
    end
    return table.concat(o, ';')
  end
  local now = 0
  pcall(function() now = Z.TimeTools.Now() end)
  local me, t = nil, nil
  pcall(function() me = Z.EntityMgr.PlayerEnt end)
  if tgt and tgt ~= 0 then
    pcall(function() t = Z.EntityMgr:GetEntity(tgt) end)
    if not t then pcall(function() t = Z.EntityMgr.GetEntity(tgt) end) end
  end
  rawset(_G, '__bt_out', N(now) .. '|' .. (me and rd(me) or '') .. '|' .. (t and rd(t) or '') .. '|' .. (t and '1' or '0'))
end)
rawset(_G, '__bt_names', function(ids)
  local B = Z.TableMgr.GetTable('BuffTableMgr')
  local o = {}
  for _, id in ipairs(ids) do
    local nm, ds, ic, ty = '', '', '', -1
    local ok, r = pcall(function() return B.GetRow(id, true) end)
    if ok and r then
      pcall(function() nm = C(r.Name) end)
      pcall(function() ds = C(r.NameDesign) end)
      pcall(function() ic = C(r.Icon) end)
      pcall(function() ty = tonumber(r.BuffType) or -1 end)
    end
    o[#o + 1] = N(id) .. '\t' .. nm .. '\t' .. ds .. '\t' .. ic .. '\t' .. N(ty)
  end
  rawset(_G, '__bt_names_out', table.concat(o, '\n'))
end)
rawset(_G, '__bt_psy', function()
  local o = {}
  pcall(function()
    local B = Z.TableMgr.GetTable('BuffTableMgr')
    for _, r in pairs(Z.TableMgr.GetTable('SeasonTalentEffectOrdinaryTableMgr').GetDatas()) do
      local eff = r.Effect
      if type(eff) == 'table' then
        local list = (type(eff[1]) == 'table') and eff or { eff }
        for _, x in ipairs(list) do
          if type(x) == 'table' and x[1] == 3 and tonumber(x[2]) then
            local base = tonumber(x[2])
            local icon, icon2, nm = '', '', ''
            pcall(function() icon = C(r.IconActive) end)
            pcall(function() icon2 = C(r.IconNormal) end)
            pcall(function() nm = C(r.Name) end)
            for k = 0, 9 do
              local okb, rb = pcall(function() return B.GetRow(base + k, true) end)
              if okb and rb then o[#o + 1] = N(base + k) .. '\t' .. nm .. '\t' .. icon .. '\t' .. icon2 end
            end
          end
        end
      end
    end
  end)
  rawset(_G, '__bt_psy_out', table.concat(o, '\n'))
end)
rawset(_G, '__bt_all', function()
  local o = {}
  pcall(function()
    for id, r in pairs(Z.TableMgr.GetTable('BuffTableMgr').GetDatas()) do
      local nm, ds, rid = '', '', id
      pcall(function() nm = C(r.Name) end)
      pcall(function() ds = C(r.NameDesign) end)
      pcall(function() rid = r.Id or id end)
      if nm == 'nil' then nm = '' end
      if ds == 'nil' then ds = '' end
      if nm ~= '' or ds ~= '' then o[#o + 1] = N(rid) .. '\t' .. nm .. '\t' .. ds end
    end
  end)
  rawset(_G, '__bt_all_out', table.concat(o, '\n'))
end)
rawset(_G, '__bt_spec', function(id)
  local nm = ''
  pcall(function() nm = C(Z.TableMgr.GetTable('TalentSchoolTableMgr').GetRow(id, true).Name) end)
  rawset(_G, '__bt_spec_out', nm)
end)
";

	private static readonly string[] Gauges = new string[4] { "ring", "ring-reverse", "bar", "none" };

	private static readonly string[] ColorHex = new string[6] { "#4FC3F7", "#66BB6A", "#FFB74D", "#EF5350", "#BA68C8", "#FFFFFF" };

	private static readonly string[] ColorNames = new string[6] { "파랑", "초록", "주황", "빨강", "보라", "흰색" };

	private static readonly string[] ImgModes = new string[6] { "auto", "text", "buff", "skill", "imagine", "prof" };

	private static readonly string[] ImgModeNames = new string[6] { "자동", "글자", "버프 번호", "스킬 번호", "이매진(스킬 번호)", "직업 번호" };

	private const int MaxItems = 30;

	private const int PoolRows = 30;

	private const long RecentMs = 60000L;

	private const string BuffBarPath = "UILayerMain/main_main_pc(Clone)/anim/node_main/node_fight_canvas_node/group_lower_left/anim_fighter/node_fighter/battle_main_node_window_pc(Clone)/anim_battle/node_bufftime_list";

	private readonly IPluginServices _s;

	private readonly Func<string, string> L;

	private IConfigSection? _cfg;

	private IWindowControl? _editor;

	private readonly Dictionary<string, IWindowControl> _icons = new Dictionary<string, IWindowControl>();

	private List<Item> _items = new List<Item>();

	private string _specKey = "";

	private int _sub;

	private string _specName = "";

	private readonly Dictionary<int, Live> _me = new Dictionary<int, Live>();

	private readonly Dictionary<int, Live> _tgt = new Dictionary<int, Live>();

	private readonly Dictionary<(string, int), (int stacks, long at)> _lastStacks = new Dictionary<(string, int), (int, long)>();

	private readonly Dictionary<(string, int), Seen> _seen = new Dictionary<(string, int), Seen>();

	private readonly Dictionary<int, Meta> _meta = new Dictionary<int, Meta>();

	private readonly HashSet<int> _metaWant = new HashSet<int>();

	private readonly Dictionary<int, (string name, string icon, string icon2)> _psy = new Dictionary<int, (string, string, string)>();

	private readonly Dictionary<string, Tex> _tex = new Dictionary<string, Tex>();

	private bool _luaReady;

	private bool _psyDone;

	private long _nextRead;

	// when the own imagine cooldowns were read (the shown time runs on from there)
	private long _selfAt;

	private long _nextSpec;

	private long _target;

	private bool _hasTarget;

	private string _tab = "me";

	private string _addText = "";

	private string _note = "";

	private List<Item> _rowItems = new List<Item>();

	private List<(int id, Live l)> _cands = new List<(int, Live)>();

	// name search: every BuffTable row (id, game name, developer name), read once on the first search
	private List<(int id, string name, string design)>? _index;

	private List<(int id, string shown, string design)> _found = new List<(int, string, string)>();

	// target reflection
	private bool _tResolved;

	private MethodInfo? _getTargetId;

	private PropertyInfo? _mgrInst;

	private Type? _mgrType;

	private PropertyInfo? _playerEnt;

	private Type? _worldType;

	private PropertyInfo? _lockUuid;

	// game buff bar
	private object? _barNode;

	private object? _barScale;

	private PropertyInfo? _piScale;

	private long _nextBar;

	private long _nextBarFind;

	private bool _barHidden;

	private readonly AllyImagine _ally;

	// my own imagines (user 12-28): items with Src "imagine", Uid 1 or 2 = the first or second imagine slot
	private const string Mine = "imagine";

	private readonly SelfImagine _self;

	private string _allyText = "";

	private long _allyNext;

	public BuffTracker(IPluginServices s, Func<string, string> l)
	{
		_s = s;
		L = l;
		_ally = new AllyImagine(s, () => _cfg, Gate);
		_self = new SelfImagine(s);
	}

	private static long Now => Environment.TickCount64;

	private string Fmt(string ko, params object[] a)
	{
		return string.Format(CultureInfo.InvariantCulture, L(ko), a);
	}

	// ------------------------------------------------------------------ settings

	private const int MinSize = 16;

	private const int MaxSize = 200;

	private int IconSize => Math.Clamp(_cfg?.Get("size", 48) ?? 48, MinSize, MaxSize);

	private int SizeOf(Item it)
	{
		return (it.Size > 0) ? Math.Clamp(it.Size, MinSize, MaxSize) : IconSize;
	}

	private int Pct(string key, int def)
	{
		return Math.Clamp(_cfg?.Get(key, def) ?? def, 0, 100);
	}

	private bool HideGameBar => _cfg?.Get("hide_game_bar", true) ?? true;

	private string AllyReport()
	{
		long now = Now;
		if (now >= _allyNext)
		{
			_allyNext = now + 500;
			_allyText = _ally.Report();
		}
		return _allyText;
	}

	public void Init()
	{
		_cfg = _s.Config.GetSection("bufftracker");
		_ally.Init();
		BuildEditor();
	}

	public void Open()
	{
		try
		{
			_editor?.SetVisible(visible: true);
			_editor?.BringToFront();
		}
		catch
		{
		}
	}

	public string CardStatus()
	{
		int n = _items.Count((Item i) => !i.Hide);
		if (n == 0)
		{
			return L("고른 버프 없음");
		}
		return Fmt("{0}개 표시 중", n);
	}

	public void Dispose()
	{
		_ally.Dispose();
		RestoreBar();
		foreach (IWindowControl w in _icons.Values)
		{
			try
			{
				w.Remove();
			}
			catch
			{
			}
		}
		_icons.Clear();
		try
		{
			_editor?.Remove();
		}
		catch
		{
		}
	}

	// ------------------------------------------------------------------ spec presets

	private void CheckSpec()
	{
		int sub = 0;
		try
		{
			EntityId me = _s.CombatSnapshot.LocalEntityId;
			if (!me.IsNone)
			{
				sub = _s.CombatSpec.GetSubProfession(me);
			}
		}
		catch
		{
		}
		string key = sub.ToString(CultureInfo.InvariantCulture);
		if (key == _specKey)
		{
			return;
		}
		_specKey = key;
		_sub = sub;
		_specName = "";
		if (sub > 0 && _luaReady)
		{
			try
			{
				_s.Lua.DoString("__bt_spec(" + ProfessionSpecs.TalentSchool(sub).ToString(CultureInfo.InvariantCulture) + ")");
				_specName = _s.Lua.ReadGlobalString("__bt_spec_out") ?? "";
			}
			catch
			{
			}
		}
		LoadItems();
	}

	private void LoadItems()
	{
		List<Item> list = new List<Item>();
		try
		{
			string json = _cfg?.Get("items." + _specKey, "") ?? "";
			if (json.Length > 0)
			{
				list = JsonSerializer.Deserialize<List<Item>>(json) ?? new List<Item>();
			}
		}
		catch
		{
		}
		_items = list;
		SyncWindows();
	}

	private void SaveItems()
	{
		try
		{
			_cfg?.Set("items." + _specKey, JsonSerializer.Serialize(_items));
			_cfg?.Save();
		}
		catch
		{
		}
		SyncWindows();
	}

	// ------------------------------------------------------------------ tick

	public void Tick()
	{
		long now = Now;
		if (!_s.Lua.Ready || _s.ClientState.Phase != GamePhase.World)
		{
			return;
		}
		if (!_luaReady)
		{
			try
			{
				_s.Lua.DoString(InitLua);
				_luaReady = true;
			}
			catch
			{
				return;
			}
		}
		if (!_psyDone)
		{
			_psyDone = true;
			ReadPsy();
		}
		if (now >= _nextSpec)
		{
			_nextSpec = now + 1000;
			CheckSpec();
		}
		_ally.Tick();
		bool editorOpen = _editor?.IsShown ?? false;
		if (now >= _nextRead && (_items.Count > 0 || editorOpen))
		{
			_nextRead = now + 100;
			ReadBuffs(now);
			if (editorOpen || _items.Any((Item i) => i.Src == Mine && !i.Hide))
			{
				_self.Tick(now);
				_selfAt = now;
			}
		}
		if (now >= _nextBar)
		{
			_nextBar = now + 100;
			UpdateBar(now);
		}
	}

	private void ReadBuffs(long now)
	{
		_target = TargetUuid();
		string text;
		try
		{
			_s.Lua.DoString("__bt_read(" + _target.ToString(CultureInfo.InvariantCulture) + ")");
			text = _s.Lua.ReadGlobalString("__bt_out") ?? "";
		}
		catch
		{
			return;
		}
		string[] parts = text.Split('|');
		if (parts.Length < 4)
		{
			return;
		}
		long serverNow = ParseL(parts[0]);
		Parse(parts[1], _me, serverNow, now);
		Parse(parts[2], _tgt, serverNow, now);
		_hasTarget = parts[3] == "1";
		Observe("me", _me, now);
		Observe("target", _tgt, now);
		ResolveMeta();
		CollectCn(now);
	}

	// ------------------------------------------------------------------ Chinese-only names seen in play (user 12-08)

	private const string CnFile = "buff_cn_seen.txt";

	// id -> (developer name, where seen, times seen, first seen)
	private Dictionary<int, (string design, string src, int n, string first)>? _cn;

	private readonly HashSet<(string, int)> _cnDone = new HashSet<(string, int)>();

	private bool _cnDirty;

	private long _nextCnSave;

	/// <summary>
	/// Buffs on me or my target that have no game name and no psychoscope name, so the tracker would show the Chinese developer name.
	/// Each one goes to buff_cn_seen.txt once per session per side, kept across sessions, to pick which ones need Korean names.
	/// </summary>
	private void CollectCn(long now)
	{
		if (_cn == null)
		{
			_cn = new Dictionary<int, (string, string, int, string)>();
			try
			{
				byte[]? b = _s.Data.Read(CnFile);
				if (b != null)
				{
					foreach (string line in Encoding.UTF8.GetString(b).Split('\n'))
					{
						string[] f = line.TrimEnd('\r').Split('\t');
						if (f.Length >= 5 && int.TryParse(f[0], out int id))
						{
							_cn[id] = (f[1], f[2], int.TryParse(f[3], out int n) ? n : 1, f[4]);
						}
					}
				}
			}
			catch
			{
			}
		}
		foreach ((string src, int id) in _seen.Keys)
		{
			if (_cnDone.Contains((src, id)) || !_meta.TryGetValue(id, out Meta? m))
			{
				continue;
			}
			_cnDone.Add((src, id));
			if (m.Name.Length > 0 || m.Design.Length == 0 || (_psy.TryGetValue(id, out var p) && p.name.Length > 0) || BuffNamesKo.Of(m.Design) != null)
			{
				continue;
			}
			string side = src == "me" ? "나" : "대상";
			if (_cn.TryGetValue(id, out var e))
			{
				_cn[id] = (m.Design, e.src.Contains(side) ? e.src : e.src + "," + side, e.n + 1, e.first);
			}
			else
			{
				_cn[id] = (m.Design, side, 1, DateTime.Now.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture));
			}
			_cnDirty = true;
		}
		if (_cnDirty && now >= _nextCnSave)
		{
			_nextCnSave = now + 10000;
			_cnDirty = false;
			try
			{
				StringBuilder sb = new StringBuilder();
				sb.Append("# 번호\t중국어 이름\t어디서\t본 횟수(접속마다 1번)\t처음 본 때\n");
				foreach (KeyValuePair<int, (string design, string src, int n, string first)> kv in _cn.OrderByDescending((KeyValuePair<int, (string design, string src, int n, string first)> x) => x.Value.n).ThenBy((KeyValuePair<int, (string design, string src, int n, string first)> x) => x.Key))
				{
					sb.Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(kv.Value.design.Replace('\t', ' ').Replace('\n', ' '))
						.Append('\t').Append(kv.Value.src).Append('\t').Append(kv.Value.n.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(kv.Value.first).Append('\n');
				}
				_s.Data.Write(CnFile, Encoding.UTF8.GetBytes(sb.ToString()));
			}
			catch
			{
			}
		}
	}

	private static long ParseL(string s)
	{
		long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v);
		return v;
	}

	private static void Parse(string s, Dictionary<int, Live> into, long serverNow, long now)
	{
		into.Clear();
		if (s.Length == 0)
		{
			return;
		}
		foreach (string e in s.Split(';'))
		{
			string[] f = e.Split(',');
			if (f.Length < 4)
			{
				continue;
			}
			int id = (int)ParseL(f[0]);
			int layer = (int)ParseL(f[1]);
			long create = ParseL(f[2]);
			long dur = ParseL(f[3]);
			if (id <= 0)
			{
				continue;
			}
			long ends = 0L;
			long total = 0L;
			if (dur > 0)
			{
				long left = create + dur - serverNow;
				if (left <= 0)
				{
					continue;
				}
				ends = now + Math.Min(left, dur);
				total = dur;
			}
			if (into.TryGetValue(id, out Live? old))
			{
				// same buff twice: the most stacks, then the latest end
				if (layer < old.Stacks || (layer == old.Stacks && ends <= old.EndsAt))
				{
					continue;
				}
			}
			into[id] = new Live
			{
				Stacks = Math.Max(1, layer),
				EndsAt = ends,
				Total = total
			};
		}
	}

	private void Observe(string src, Dictionary<int, Live> live, long now)
	{
		foreach ((string, int) k in _seen.Where((KeyValuePair<(string, int), Seen> p) => now - p.Value.At > RecentMs).Select((KeyValuePair<(string, int), Seen> p) => p.Key).ToList())
		{
			_seen.Remove(k);
		}
		foreach (KeyValuePair<int, Live> p in live)
		{
			_lastStacks[(src, p.Key)] = (p.Value.Stacks, now);
			if (p.Value.Stacks <= 1 && p.Value.Total <= 0)
			{
				continue; // permanent single-stack buffs (markers, set effects) are not candidates
			}
			if (!_seen.TryGetValue((src, p.Key), out Seen? s))
			{
				s = new Seen();
				_seen[(src, p.Key)] = s;
				s.At = now;
				_metaWant.Add(p.Key);
			}
			else if (s.StateStacks != p.Value.Stacks || Math.Abs(s.StateEnds - p.Value.EndsAt) > 300)
			{
				s.At = now; // came again, stacks changed or refreshed
			}
			s.L = p.Value;
			s.StateStacks = p.Value.Stacks;
			s.StateEnds = p.Value.EndsAt;
		}
	}

	// ------------------------------------------------------------------ names / psychoscope

	private void ReadPsy()
	{
		try
		{
			_s.Lua.DoString("__bt_psy()");
			string text = _s.Lua.ReadGlobalString("__bt_psy_out") ?? "";
			foreach (string line in text.Split('\n'))
			{
				string[] f = line.Split('\t');
				if (f.Length >= 3 && int.TryParse(f[0], out int id) && !_psy.ContainsKey(id))
				{
					_psy[id] = (f[1], f[2] == "nil" ? "" : f[2], (f.Length < 4 || f[3] == "nil") ? "" : f[3]);
				}
			}
		}
		catch
		{
		}
	}

	private void ResolveMeta()
	{
		foreach (Item it in _items)
		{
			if (it.Src == Mine)
			{
				continue;
			}
			foreach (int u in new int[3] { it.Uid, it.TimeUid, it.ResetUid })
			{
				if (u > 0 && !_meta.ContainsKey(u))
				{
					_metaWant.Add(u);
				}
			}
		}
		_metaWant.RemoveWhere((int id) => _meta.ContainsKey(id));
		if (_metaWant.Count == 0)
		{
			return;
		}
		List<int> ids = _metaWant.Take(60).ToList();
		try
		{
			_s.Lua.DoString("__bt_names({" + string.Join(",", ids.Select((int i) => i.ToString(CultureInfo.InvariantCulture))) + "})");
			string text = _s.Lua.ReadGlobalString("__bt_names_out") ?? "";
			foreach (string line in text.Split('\n'))
			{
				string[] f = line.Split('\t');
				if (f.Length >= 5 && int.TryParse(f[0], out int id))
				{
					_meta[id] = new Meta
					{
						Name = (f[1] == "nil") ? "" : f[1],
						Design = (f[2] == "nil") ? "" : f[2],
						Icon = (f[3] == "nil") ? "" : f[3],
						Type = (int)ParseL(f[4])
					};
				}
			}
		}
		catch
		{
		}
		foreach (int id in ids)
		{
			_metaWant.Remove(id);
			if (!_meta.ContainsKey(id))
			{
				_meta[id] = new Meta();
			}
		}
	}

	private SelfImagine.Cd MineCd(int slot)
	{
		return (slot >= 1 && slot <= 2) ? _self.Now[slot - 1] : default(SelfImagine.Cd);
	}

	/// <summary>Shown name of an item: a buff's name, or the imagine now in that slot.</summary>
	private string NameOf(Item it)
	{
		if (it.Src != Mine)
		{
			return NameOf(it.Uid);
		}
		SelfImagine.Cd c = MineCd(it.Uid);
		return (c.Known && c.Info.Name.Length > 0) ? c.Info.Name : Fmt("{0}번 이매진", it.Uid);
	}

	/// <summary>Shown name: the game name, else the psychoscope node name, else the developers' name, else the number.</summary>
	private string NameOf(int uid)
	{
		_meta.TryGetValue(uid, out Meta? m);
		if (m != null && m.Name.Length > 0)
		{
			return m.Name;
		}
		if (_psy.TryGetValue(uid, out var p) && p.name.Length > 0)
		{
			return p.name;
		}
		if (m != null && m.Design.Length > 0)
		{
			return "(" + (BuffNamesKo.Of(m.Design, L) ?? m.Design) + ")";
		}
		return Fmt("버프 {0}", uid);
	}

	// ------------------------------------------------------------------ name search

	private void EnsureIndex()
	{
		if (_index != null || !_luaReady)
		{
			return;
		}
		List<(int, string, string)> list = new List<(int, string, string)>();
		try
		{
			_s.Lua.DoString("__bt_all()");
			string text = _s.Lua.ReadGlobalString("__bt_all_out") ?? "";
			_s.Lua.DoString("rawset(_G, '__bt_all_out', nil)");
			foreach (string line in text.Split('\n'))
			{
				string[] f = line.Split('\t');
				if (f.Length >= 3 && int.TryParse(f[0], out int id) && id > 0)
				{
					list.Add((id, f[1], f[2]));
				}
			}
		}
		catch
		{
		}
		if (list.Count > 0)
		{
			_index = list;
		}
	}

	/// <summary>Finds buffs whose number, game name, psychoscope node name, Korean name or developer name contains the text.</summary>
	private void Search(string q)
	{
		q = q.Trim();
		_found.Clear();
		if (q.Length == 0)
		{
			return;
		}
		EnsureIndex();
		if (_index == null)
		{
			_note = L("게임 표를 아직 못 읽었어요");
			return;
		}
		_note = "";
		bool Has(string s)
		{
			return s.Length > 0 && s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
		}
		foreach ((int id, string name, string design) r in _index)
		{
			string psy = _psy.TryGetValue(r.id, out var p) ? p.name : "";
			if (Has(r.name) || Has(psy) || Has(r.design) || Has(BuffNamesKo.Of(r.design) ?? "") || Has(BuffNamesKo.Of(r.design, L) ?? "") || r.id.ToString(CultureInfo.InvariantCulture).StartsWith(q, StringComparison.Ordinal))
			{
				string shown = r.name.Length > 0 ? r.name : psy.Length > 0 ? psy : "(" + (BuffNamesKo.Of(r.design, L) ?? r.design) + ")";
				_found.Add((r.id, shown, r.design));
				if (_found.Count >= PoolRows)
				{
					break;
				}
			}
		}
		if (_found.Count == 0)
		{
			_note = L("찾은 버프 없음");
		}
	}

	// ------------------------------------------------------------------ target

	private long TargetUuid()
	{
		try
		{
			if (!_tResolved)
			{
				_tResolved = true;
				Type? ext = StellarInterop.FindType("Panda.ZGame.PureEntityAttrPlayerTargetExtensions");
				_getTargetId = ext?.GetMethods(BindingFlags.Static | BindingFlags.Public).FirstOrDefault((MethodInfo m) => m.Name == "GetAttrTargetId" && m.GetParameters().Length == 1);
				_mgrType = StellarInterop.FindType("Panda.ZGame.ZEntityMgr");
				_mgrInst = _mgrType?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
				_playerEnt = _mgrType?.GetProperty("PlayerEnt", BindingFlags.Instance | BindingFlags.Public);
				_worldType = StellarInterop.FindType("Panda.ZGame.ZWorld");
				_lockUuid = _worldType?.GetProperty("LockTargetUuid", BindingFlags.Instance | BindingFlags.Public);
			}
			long me = _s.CombatSnapshot.LocalEntityId.Value;
			if (_getTargetId != null && _playerEnt != null)
			{
				object? mgr = _mgrInst?.GetValue(null) ?? StellarInterop.GetSingleton(_mgrType);
				object? pe = (mgr == null) ? null : _playerEnt.GetValue(mgr);
				if (pe != null)
				{
					long t = Convert.ToInt64(_getTargetId.Invoke(null, new object[1] { pe }) ?? ((object)0L));
					if (t != 0L && t != me)
					{
						return t;
					}
				}
			}
			if (_lockUuid != null)
			{
				object? w = StellarInterop.GetSingleton(_worldType);
				long t2 = (w == null) ? 0 : Convert.ToInt64(_lockUuid.GetValue(w) ?? ((object)0L));
				if (t2 != 0L && t2 != me)
				{
					return t2;
				}
			}
		}
		catch
		{
		}
		return 0L;
	}

	// ------------------------------------------------------------------ game buff bar

	private void UpdateBar(long now)
	{
		bool want = HideGameBar && _items.Any((Item i) => !i.Hide);
		if (!want)
		{
			RestoreBar();
			return;
		}
		try
		{
			if (_barNode == null || now >= _nextBarFind)
			{
				_nextBarFind = now + 1000;
				object? node = FindBarNode();
				if (node == null)
				{
					return;
				}
				if (_barNode == null || !node.Equals(_barNode))
				{
					RestoreBar();
					_barNode = node;
					_piScale = node.GetType().GetProperty("localScale");
					_barScale = _piScale?.GetValue(node);
				}
			}
			if (_barNode != null && _piScale != null)
			{
				object zero = Activator.CreateInstance(_piScale.PropertyType)!;
				object? cur = _piScale.GetValue(_barNode);
				if (cur == null || !cur.Equals(zero))
				{
					_piScale.SetValue(_barNode, zero);
				}
				_barHidden = true;
			}
		}
		catch
		{
			_barNode = null;
		}
	}

	private static object? FindBarNode()
	{
		Type? go = StellarInterop.FindType("UnityEngine.GameObject");
		MethodInfo? find = go?.GetMethod("Find", BindingFlags.Static | BindingFlags.Public, null, new Type[1] { typeof(string) }, null);
		object? root = find?.Invoke(null, new object[1] { "zuiroot" });
		if (root == null)
		{
			return null;
		}
		object? tr = root.GetType().GetProperty("transform")?.GetValue(root);
		if (tr == null)
		{
			return null;
		}
		MethodInfo? tfind = tr.GetType().GetMethod("Find", new Type[1] { typeof(string) });
		return tfind?.Invoke(tr, new object[1] { BuffBarPath });
	}

	private void RestoreBar()
	{
		if (!_barHidden)
		{
			_barNode = null;
			return;
		}
		try
		{
			if (_barNode != null && _piScale != null && _barScale != null)
			{
				_piScale.SetValue(_barNode, _barScale);
			}
		}
		catch
		{
		}
		_barNode = null;
		_barHidden = false;
	}

	// ------------------------------------------------------------------ icon windows

	private static string WinId(Item it)
	{
		return "toolkit.buff." + it.Src + "." + it.Uid.ToString(CultureInfo.InvariantCulture);
	}

	/// <summary>Buffs used as another item's combination or outer ring have no icon of their own.</summary>
	private HashSet<(string, int)> PartOfAnother()
	{
		HashSet<(string, int)> set = new HashSet<(string, int)>();
		foreach (Item i in _items)
		{
			if (i.TimeUid > 0 && i.TimeUid != i.Uid)
			{
				set.Add((i.Src, i.TimeUid));
			}
			if (i.ResetUid > 0 && i.ResetUid != i.Uid)
			{
				set.Add((i.Src, i.ResetUid));
			}
		}
		return set;
	}

	// what each icon window was built with (element sizes and the layout are fixed at build)
	private readonly Dictionary<string, (int size, bool bar)> _built = new Dictionary<string, (int, bool)>();

	private void SyncWindows()
	{
		HashSet<(string, int)> parts = PartOfAnother();
		HashSet<string> want = new HashSet<string>();
		int slot = 0;
		foreach (Item it in _items)
		{
			if (parts.Contains((it.Src, it.Uid)))
			{
				continue;
			}
			string id = WinId(it);
			want.Add(id);
			(int, bool) sig = (SizeOf(it), it.Gauge == "bar");
			if (_icons.TryGetValue(id, out IWindowControl? old) && (!_built.TryGetValue(id, out var was) || was != sig))
			{
				try
				{
					old.Remove();
				}
				catch
				{
				}
				_icons.Remove(id);
			}
			if (!_icons.ContainsKey(id))
			{
				try
				{
					_icons[id] = RegisterIcon(it, slot, sig.Item1);
					_built[id] = sig;
				}
				catch (Exception ex)
				{
					_s.Log.Warning("[종합툴] 버프 아이콘 창 실패: " + ex.Message);
				}
			}
			slot++;
		}
		foreach (string id in _icons.Keys.Where((string k) => !want.Contains(k)).ToList())
		{
			try
			{
				_icons[id].Remove();
			}
			catch
			{
			}
			_icons.Remove(id);
			_built.Remove(id);
		}
	}

	private Item? Find(string src, int uid)
	{
		return _items.FirstOrDefault((Item i) => i.Src == src && i.Uid == uid);
	}

	private bool Gate()
	{
		if (_s.ClientState.Phase != GamePhase.World)
		{
			return false;
		}
		return ((int)_s.ClientState.UiState & 0x1FE) == 0;
	}

	private IWindowControl RegisterIcon(Item key, int slot, int size)
	{
		string src = key.Src;
		int uid = key.Uid;
		Func<Item?> item = () => Find(src, uid);
		float cw = (_s.Framework.CanvasWidth > 1) ? ((float)_s.Framework.CanvasWidth) : 1920f;
		float ch = (_s.Framework.CanvasHeight > 1) ? ((float)_s.Framework.CanvasHeight) : 1080f;
		int col = slot % 10;
		int row = slot / 10;
		WindowRect rect = new WindowRect(cw / 2f - 5f * (size + 12f) + col * (size + 12f), ch * 0.62f + row * (size + 12f), ((key.Gauge == "bar") ? (size * 4f) : size) + 8f, 0f);
		float t = RingArt.Thickness(size);
		int inset = (int)MathF.Ceiling(2f * t + 3f);
		int iconPx = Math.Max(8, size - 2 * inset);
		Func<View> view = () => ViewOf(item());
		HudElement tex = new GameTextureElement(() => view().Tex?.T, iconPx, iconPx, () => view().Tex?.Uv ?? new UvRect(0f, 0f, 1f, 1f))
		{
			CornerRadius = iconPx / 2,
			Fill = true
		};
		HudElement label = new TextElement(() => view().Label, () => new ColorRgba(1f, 1f, 1f, 1f), Emphasis: true, iconPx, TextAlign.Center, Shadow: true, Math.Max(9, iconPx / 3), 1, NoWrap: true)
		{
			Bold = true
		};
		HudElement face = new ConditionalElement(() => view().Tex?.T != null, tex, label, Fill: true);
		HudElement ring = new LayerStackElement(new SpacerElement(size, size), new StackLayer(face)
		{
			Rect = new LayerRect
			{
				Left = inset,
				Top = inset,
				Width = iconPx,
				Height = iconPx
			}
		}, new StackLayer(new ImageElement(() => RingArt.Disc(iconPx), iconPx, iconPx)
		{
			Tint = () => new ColorRgba(0f, 0f, 0f, 0.5f)
		})
		{
			Visible = () => view().Dark,
			Rect = new LayerRect
			{
				Left = inset,
				Top = inset,
				Width = iconPx,
				Height = iconPx
			}
		}, new StackLayer(new ImageElement(() => RingArt.Get(size, outer: false, 1f), size, size)
		{
			Tint = () => view().InnerColor with
			{
				A = 0.22f
			}
		})
		{
			Visible = () => view().Gauge != "none" && view().Gauge != "bar",
			Rect = new LayerRect
			{
				Left = 0f,
				Top = 0f,
				Width = size,
				Height = size
			}
		}, new StackLayer(new ImageElement(() => RingArt.Get(size, outer: false, view().Inner), size, size)
		{
			Live = true,
			Tint = () => view().InnerColor
		})
		{
			Visible = () => view().Gauge != "none" && view().Gauge != "bar" && view().Present,
			Rect = new LayerRect
			{
				Left = 0f,
				Top = 0f,
				Width = size,
				Height = size
			}
		}, new StackLayer(new ImageElement(() => RingArt.Get(size, outer: true, view().Outer), size, size)
		{
			Live = true,
			Tint = () => view().OuterColor
		})
		{
			Visible = () => view().HasOuter && view().OuterOn,
			Rect = new LayerRect
			{
				Left = 0f,
				Top = 0f,
				Width = size,
				Height = size
			}
		}, new StackLayer(new TextElement(() => view().TimeText, () => new ColorRgba(1f, 1f, 1f, Pct("time_opacity", 100) / 100f), Emphasis: true, size, TextAlign.Center, Shadow: true, Math.Max(10, (int)(size * 0.3f)), 1, NoWrap: true)
		{
			Bold = true
		})
		{
			Center = true
		}, new StackLayer(new TextElement(() => view().StackText, () => new ColorRgba(1f, 0.92f, 0.45f, Pct("stacks_opacity", 100) / 100f), Emphasis: true, size * 0.6f, TextAlign.Right, Shadow: true, Math.Max(9, (int)(size * 0.26f)), 1, NoWrap: true)
		{
			Bold = true
		})
		{
			Rect = new LayerRect
			{
				Right = 0f,
				Bottom = 0f,
				Width = size * 0.6f,
				Height = size * 0.36f
			}
		});
		// bar gauge (user 12-09/10): only a bar (no picture), its fill shrinks from the right end to the left as the time runs out
		Item? first = item();
		Func<float> barA = () => Pct("bar_opacity", 100) / 100f;
		HudElement bar = new BarElement(() => view().Present ? view().Bar : 0f, Rgb((first != null) ? ColorOf(first, first.TimeUid) : "#4FC3F7"), () => view().BarText)
		{
			Width = size * 4f,
			Height = Math.Max(12f, size * 0.5f),
			LabelInside = true,
			LabelFontSize = Math.Max(10, (int)(size * 0.28f)),
			FillColorFn = () => view().InnerColor with
			{
				A = barA()
			},
			TrackColorFn = () => new ColorRgba(0f, 0f, 0f, 0.45f * barA())
		};
		HudElement root = (key.Gauge == "bar") ? bar : ring;
		return _s.Windows.Register(new WindowRegistration(new WindowSpec(WinId(key), (src == Mine) ? Fmt("{0}번 이매진", uid) : NameOf(uid), rect, WindowCategory.HUD, WindowPanelStyle.Borderless)
		{
			StartVisible = true,
			Draggable = true,
			EditModeDragOnly = true,
			AutoSizeWidth = true,
			ContentOpacity = () => view().Alpha,
			ShouldRender = delegate
			{
				Item? i = item();
				if (i == null || i.Hide || !Gate())
				{
					return false;
				}
				return _s.Windows.IsLayoutEditing || i.Src == "me" || i.Src == Mine || (_target != 0L && _hasTarget);
			}
		}, root));
	}

	// ------------------------------------------------------------------ icon view

	private sealed class View
	{
		public Tex? Tex;

		public string Label = "";

		public string TimeText = "";

		public string StackText = "";

		public bool Present;

		// own imagine with no charge ready: the picture is shaded
		public bool Dark;

		public float Inner;

		public float Outer;

		public bool HasOuter;

		public bool OuterOn;

		public string Gauge = "ring";

		// bar gauge: time left as 0..1 and the text inside the bar (name, seconds)
		public float Bar;

		public string BarText = "";

		public ColorRgba InnerColor;

		public ColorRgba OuterColor;

		public float Alpha = 1f;
	}

	private readonly Dictionary<(string, int), (int frame, View v)> _views = new Dictionary<(string, int), (int, View)>();

	private int _frame;

	private long _frameAt;

	private View ViewOf(Item? it)
	{
		if (it == null)
		{
			return new View();
		}
		long now = Now;
		if (now - _frameAt >= 30)
		{
			_frame++;
			_frameAt = now;
		}
		if (_views.TryGetValue((it.Src, it.Uid), out var hit) && hit.frame == _frame)
		{
			return hit.v;
		}
		View v = Compute(it, now);
		_views[(it.Src, it.Uid)] = (_frame, v);
		return v;
	}

	private static ColorRgba Rgb(string hex)
	{
		if (!int.TryParse(hex.TrimStart('#'), NumberStyles.HexNumber, null, out int v))
		{
			v = 0x4FC3F7;
		}
		return new ColorRgba(((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f, 1f);
	}

	private string ColorOf(Item it, int uid)
	{
		Item? src = (uid > 0) ? Find(it.Src, uid) : null;
		return (src ?? it).Color;
	}

	private static string Secs(long ms)
	{
		float sec = ms / 1000f;
		return (sec >= 10f) ? ((int)sec).ToString(CultureInfo.InvariantCulture) : sec.ToString("0.0", CultureInfo.InvariantCulture);
	}

	/// <summary>My own imagine: the ring and the time run to the next charge, the number is the charges ready.</summary>
	private View ComputeMine(Item it, long now)
	{
		SelfImagine.Cd c = MineCd(it.Uid);
		long left = Math.Max(0L, c.Left - (now - _selfAt));
		View v = new View
		{
			Tex = TexOf(it),
			Label = LabelOf(it),
			Gauge = Gauges.Contains(it.Gauge) ? it.Gauge : "ring",
			InnerColor = Rgb(it.Color),
			OuterColor = Rgb(it.Color),
			Alpha = Pct(c.Known ? "present_opacity" : "absent_opacity", c.Known ? 100 : 40) / 100f
		};
		if (v.Gauge == "bar")
		{
			v.BarText = NameOf(it);
		}
		if (!c.Known)
		{
			return v;
		}
		if (c.Left > 0 && c.Total > 0)
		{
			float frac = Math.Clamp(left / (float)c.Total, 0f, 1f);
			v.Present = true;
			v.Dark = c.Ready <= 0;
			v.Inner = (v.Gauge == "ring-reverse") ? (1f - frac) : frac;
			v.Bar = frac;
			if (it.Time)
			{
				v.TimeText = Secs(left);
			}
		}
		if (it.Stacks && c.Max > 1)
		{
			v.StackText = c.Ready.ToString(CultureInfo.InvariantCulture);
		}
		if (v.Gauge == "bar")
		{
			v.BarText += ((v.StackText.Length > 0) ? (" x" + v.StackText) : "") + ((v.TimeText.Length > 0) ? ("  " + v.TimeText) : "");
		}
		return v;
	}

	private View Compute(Item it, long now)
	{
		if (it.Src == Mine)
		{
			return ComputeMine(it, now);
		}
		Dictionary<int, Live> live = (it.Src == "me") ? _me : _tgt;
		live.TryGetValue(it.Uid, out Live? own);
		Live? time = (it.TimeUid > 0) ? (live.TryGetValue(it.TimeUid, out Live? a) ? a : null) : own;
		Live? reset = (it.ResetUid > 0 && live.TryGetValue(it.ResetUid, out Live? b)) ? b : null;
		View v = new View
		{
			Tex = TexOf(it),
			Label = LabelOf(it),
			Gauge = Gauges.Contains(it.Gauge) ? it.Gauge : "ring",
			InnerColor = Rgb(ColorOf(it, it.TimeUid)),
			OuterColor = Rgb(ColorOf(it, it.ResetUid)),
			HasOuter = it.ResetUid > 0
		};
		if (v.Gauge == "bar")
		{
			v.BarText = NameOf(it.Uid);
		}
		bool present = own != null || (it.TimeUid > 0 && time != null) || reset != null;
		v.Present = present && time != null && time.Total > 0;
		v.Alpha = (present ? Pct("present_opacity", 100) : Pct("absent_opacity", 40)) / 100f;
		if (!present)
		{
			return v;
		}
		if (time != null && time.Total > 0)
		{
			long left = Math.Max(0L, time.EndsAt - now);
			float frac = Math.Clamp(left / (float)time.Total, 0f, 1f);
			v.Inner = (v.Gauge == "ring-reverse") ? (1f - frac) : frac;
			v.Bar = frac;
			if (it.Time)
			{
				float sec = left / 1000f;
				v.TimeText = (sec >= 10f) ? ((int)sec).ToString(CultureInfo.InvariantCulture) : sec.ToString("0.0", CultureInfo.InvariantCulture);
			}
		}
		if (reset != null && reset.Total > 0)
		{
			long left2 = Math.Max(0L, reset.EndsAt - now);
			v.Outer = Math.Clamp(left2 / (float)reset.Total, 0f, 1f);
			v.OuterOn = true;
		}
		int stacks = own?.Stacks ?? 0;
		bool wasReset = it.ResetUid > 0 && reset == null;
		if (stacks <= 0 && !wasReset && _lastStacks.TryGetValue((it.Src, it.Uid), out var last))
		{
			// combination: the stack buff may be gone while its time buff runs; keep the stacks it showed last (StarOverlay rule)
			long start = long.MaxValue;
			if (time != null && time.Total > 0)
			{
				start = Math.Min(start, time.EndsAt - time.Total);
			}
			if (reset != null && reset.Total > 0)
			{
				start = Math.Min(start, reset.EndsAt - reset.Total);
			}
			if (start == long.MaxValue || last.at >= start - 1000)
			{
				stacks = last.stacks;
			}
		}
		if (it.Stacks && stacks > 1)
		{
			v.StackText = stacks.ToString(CultureInfo.InvariantCulture);
		}
		if (v.Gauge == "bar")
		{
			if (v.StackText.Length > 0)
			{
				v.BarText = v.BarText + " x" + v.StackText;
			}
			if (v.TimeText.Length > 0)
			{
				v.BarText = v.BarText + "  " + v.TimeText;
			}
		}
		return v;
	}

	private string LabelOf(Item it)
	{
		if (it.ImgMode == "text" && it.ImgVal.Length > 0)
		{
			return it.ImgVal;
		}
		string n = NameOf(it).Trim('(', ')');
		return (n.Length > 2) ? n.Substring(0, 2) : n;
	}

	/// <summary>
	/// Icon picture. Auto: the buff's own game icon; a psychoscope child buff without one takes its node's picture; anything else
	/// without one takes the class icon (user rule 12-08). Other modes pick a buff / skill / imagine / class picture by number.
	/// </summary>
	private Tex? TexOf(Item it)
	{
		string key = it.ImgMode + ":" + it.ImgVal + ":" + it.Uid.ToString(CultureInfo.InvariantCulture) + ":" + _sub.ToString(CultureInfo.InvariantCulture);
		int mine = (it.Src == Mine) ? (MineCd(it.Uid).Known ? MineCd(it.Uid).Info.SkillId : 0) : -1;
		if (mine >= 0)
		{
			key = key + ":" + mine.ToString(CultureInfo.InvariantCulture); // another imagine put in the slot = another picture
		}
		string cacheKey = it.Src + "." + it.Uid.ToString(CultureInfo.InvariantCulture);
		long now = Now;
		bool same = _tex.TryGetValue(cacheKey, out Tex? hit) && hit.Key == key;
		if (same)
		{
			// game art loads asynchronously (first calls return null): a missing or fallback picture is asked again every 0.5 s for 20 s
			if ((hit!.T != null && !hit.Fallback) || now - hit.Born > (hit.WaitImagine ? 10000 : 20000) || now < hit.NextTry)
			{
				return hit;
			}
		}
		Tex t = new Tex
		{
			Key = key,
			Born = same ? hit!.Born : now,
			NextTry = now + 500
		};
		_tex[cacheKey] = t;
		if (it.ImgMode == "text")
		{
			return t;
		}
		IGameAssets ga = _s.GameAssets;
		UvRect uv = new UvRect(0f, 0f, 1f, 1f);
		int.TryParse(it.ImgVal, out int num);
		try
		{
			switch (it.ImgMode)
			{
			case "buff":
				t.T = (num > 0) ? ga.LoadBuffIcon(num, out uv) : null;
				break;
			case "skill":
				t.T = (num > 0) ? ga.LoadSkillIcon(num, out uv) : null;
				break;
			case "imagine":
				t.T = (num > 0) ? ga.LoadImagineIcon(num, out uv) : null;
				break;
			case "prof":
				t.T = (num > 0) ? ga.LoadProfessionIcon(num, out uv) : null;
				break;
			default:
			{
				if (mine >= 0)
				{
					t.T = (mine > 0) ? ga.LoadImagineIcon(mine, out uv) : null;
					break;
				}
				// imagine buffs: the round imagine picture first (user 12-09)
				if (ImagineBuffs.SkillOf.TryGetValue(it.Uid, out int imagine))
				{
					t.T = ga.LoadImagineIcon(imagine, out uv);
					if (t.T != null)
					{
						break;
					}
					uv = new UvRect(0f, 0f, 1f, 1f);
					// not loaded yet: show the buff picture for now and keep asking for the imagine picture (user 12-10: every 1 s, 10 times)
					t.Fallback = true;
					t.WaitImagine = true;
					t.NextTry = now + 1000;
				}
				if (!_meta.TryGetValue(it.Uid, out Meta? m))
				{
					_tex.Remove(cacheKey); // name/icon not read yet: try again later
					return null;
				}
				if (m.Icon.Length > 0)
				{
					t.T = ga.LoadBuffIcon(it.Uid, out uv) ?? ga.LoadByPath(m.Icon, out uv);
				}
				if (t.T == null && _psy.TryGetValue(it.Uid, out var p))
				{
					// the active art ("...sel") came back null even as a Sprite in the 12-08 log, so the normal art is tried too
					if (p.icon.Length > 0)
					{
						t.T = ga.LoadByPath(p.icon, out uv);
					}
					if (t.T == null && p.icon2.Length > 0)
					{
						t.T = ga.LoadByPath(p.icon2, out uv);
					}
				}
				if (t.T == null && _sub > 0)
				{
					t.Fallback = true;
					t.T = ga.LoadProfessionIcon(_sub / 10000, out uv);
				}
				break;
			}
			}
		}
		catch
		{
			t.T = null;
		}
		t.Uv = uv;
		return t;
	}

	// ------------------------------------------------------------------ editor

	private void Rows()
	{
		_rowItems = _items.Where((Item i) => i.Src == _tab || (_tab == "me" && i.Src == Mine)).OrderBy((Item i) => (i.Src == Mine) ? 0 : 1).ToList();
		HashSet<int> tracked = _rowItems.Where((Item i) => i.Src == _tab).Select((Item i) => i.Uid).ToHashSet();
		long now = Now;
		_cands = _seen.Where((KeyValuePair<(string, int), Seen> p) => p.Key.Item1 == _tab && !tracked.Contains(p.Key.Item2) && now - p.Value.At <= RecentMs).OrderByDescending((KeyValuePair<(string, int), Seen> p) => p.Value.At).Take(PoolRows)
			.Select((KeyValuePair<(string, int), Seen> p) => (p.Key.Item2, p.Value.L))
			.ToList();
	}

	private Item? RowAt(int i)
	{
		return (i < _rowItems.Count) ? _rowItems[i] : null;
	}

	private void Add(string src, int uid)
	{
		if (uid <= 0 || Find(src, uid) != null)
		{
			return;
		}
		if (_items.Count >= MaxItems)
		{
			_note = Fmt("최대 {0}개까지 고를 수 있어요", MaxItems);
			return;
		}
		_items.Add(new Item
		{
			Uid = uid,
			Src = src
		});
		if (src != Mine)
		{
			_metaWant.Add(uid);
		}
		_note = "";
		SaveItems();
	}

	private bool MineOn(int slot)
	{
		return !(Find(Mine, slot)?.Hide ?? true);
	}

	/// <summary>Switch of one of my two imagines. Off keeps the item, so its colour and size are still there when it comes back on.</summary>
	private void SetMine(int slot, bool on)
	{
		Item? it = Find(Mine, slot);
		if (it != null)
		{
			it.Hide = !on;
			SaveItems();
		}
		else if (on)
		{
			Add(Mine, slot);
		}
	}

	private HudElement MineSwitch(int slot)
	{
		return Sw(delegate
		{
			SelfImagine.Cd c = MineCd(slot);
			return Fmt("{0}번 이매진", slot) + (c.Known ? (": " + c.Info.Name) : "");
		}, () => MineOn(slot), delegate(bool v)
		{
			SetMine(slot, v);
		});
	}

	private void Remove(Item it)
	{
		_items.Remove(it);
		foreach (Item o in _items.Where((Item o) => o.Src == it.Src))
		{
			if (o.TimeUid == it.Uid)
			{
				o.TimeUid = 0;
			}
			if (o.ResetUid == it.Uid)
			{
				o.ResetUid = 0;
			}
		}
		SaveItems();
	}

	private string ShortName(int uid)
	{
		return Short(NameOf(uid));
	}

	private static string Short(string n)
	{
		if (n.Length > 14)
		{
			n = n.Substring(0, 13) + "…";
		}
		return n;
	}

	private ColorRgba Muted()
	{
		return _s.Theme.Colors.MenuMuted;
	}

	private ColorRgba TextC()
	{
		return _s.Theme.Colors.MenuText;
	}

	/// <summary>A small switch with its label beside it (a ToggleElement with a label stretches across the whole panel).</summary>
	private static HudElement Sw(Func<string> label, Func<bool> get, Action<bool> set)
	{
		return new RowElement(new HudElement[2]
		{
			new ToggleElement(() => "", get, set),
			new TextElement(label)
		}, 8f, RowJustify.Left);
	}

	private HudElement Slider(string label, string key, int def, int min, int max, Action? changed = null)
	{
		return new RowElement(new HudElement[3]
		{
			new TextElement(() => L(label), () => TextC(), Emphasis: false, 150f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
			new SliderElement(() => ((_cfg?.Get(key, def) ?? def) - min) / (float)(max - min), delegate(float f)
			{
				int v = (int)MathF.Round(min + f * (max - min));
				if ((_cfg?.Get(key, def) ?? def) != v)
				{
					_cfg?.Set(key, v);
					_cfg?.SaveQuiet();
					changed?.Invoke();
				}
			})
			{
				Width = 260f
			},
			new TextElement(() => (_cfg?.Get(key, def) ?? def).ToString(CultureInfo.InvariantCulture), () => Muted(), Emphasis: false, 40f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true)
		}, 8f);
	}

	private List<string> PartnerOptions(Item it, out List<int> ids)
	{
		ids = new List<int> { 0 };
		List<string> names = new List<string> { L("없음") };
		foreach (Item o in _items.Where((Item o) => it.Src != Mine && o.Src == it.Src && o.Uid != it.Uid))
		{
			ids.Add(o.Uid);
			names.Add(ShortName(o.Uid) + " (" + o.Uid.ToString(CultureInfo.InvariantCulture) + ")");
		}
		return names;
	}

	private HudElement TrackedRow(int i)
	{
		Func<Item?> it = () => RowAt(i);
		Func<bool> isPart = delegate
		{
			Item? x = it();
			return x != null && PartOfAnother().Contains((x.Src, x.Uid));
		};
		HudElement line1 = new RowElement(new HudElement[6]
		{
			new TextElement(delegate
			{
				Item? x = it();
				return (x == null) ? "" : ((x.Src == Mine) ? (Short(NameOf(x)) + "  " + Fmt("{0}번 이매진", x.Uid)) : (ShortName(x.Uid) + "  " + x.Uid.ToString(CultureInfo.InvariantCulture)));
			}, () => TextC(), Emphasis: true, 250f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
			new TextElement(() => isPart() ? L("(다른 아이콘의 조합/바깥링에 쓰임 · 링 색만 적용)") : "", () => Muted(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: true),
			new SpacerElement(),
			new ButtonElement(() => (it()?.Hide ?? false) ? L("꺼짐") : L("켜짐"), delegate
			{
				Item? x = it();
				if (x != null)
				{
					x.Hide = !x.Hide;
					SaveItems();
				}
			}, null, MenuButtonStyle.Outline, () => !(it()?.Hide ?? true), 60f),
			new ButtonElement(() => L("삭제"), delegate
			{
				Item? x = it();
				if (x != null)
				{
					Remove(x);
				}
			}, null, MenuButtonStyle.Outline, null, 50f),
			new SpacerElement(2f, 0f)
		}, 6f);
		HudElement line2 = new RowElement(new HudElement[7]
		{
			new ButtonElement(() => (it()?.Time ?? false) ? L("시간 ✓") : L("시간 ✗"), delegate
			{
				Item? x = it();
				if (x != null)
				{
					x.Time = !x.Time;
					SaveItems();
				}
			}, null, MenuButtonStyle.Outline, null, 62f),
			new ButtonElement(() => (it()?.Src == Mine) ? ((it()?.Stacks ?? false) ? L("횟수 ✓") : L("횟수 ✗")) : ((it()?.Stacks ?? false) ? L("중첩 ✓") : L("중첩 ✗")), delegate
			{
				Item? x = it();
				if (x != null)
				{
					x.Stacks = !x.Stacks;
					SaveItems();
				}
			}, null, MenuButtonStyle.Outline, null, 62f),
			new ButtonElement(delegate
			{
				string g = it()?.Gauge ?? "ring";
				return (g == "ring-reverse") ? L("링: 차오름") : ((g == "none") ? L("링: 없음") : ((g == "bar") ? L("막대") : L("링: 줄어듦")));
			}, delegate
			{
				Item? x = it();
				if (x != null)
				{
					x.Gauge = Gauges[(Array.IndexOf(Gauges, x.Gauge) + 1) % Gauges.Length];
					SaveItems();
				}
			}, null, MenuButtonStyle.Outline, null, 86f),
			new ButtonElement(delegate
			{
				int k = Array.IndexOf(ColorHex, it()?.Color ?? "");
				return L("색: ") + ((k >= 0) ? L(ColorNames[k]) : (it()?.Color ?? ""));
			}, delegate
			{
				Item? x = it();
				if (x != null)
				{
					x.Color = ColorHex[(Array.IndexOf(ColorHex, x.Color) + 1) % ColorHex.Length];
					SaveItems();
				}
			}, null, MenuButtonStyle.Outline, null, 74f),
			new TextElement(() => (it()?.Src == Mine) ? "" : L("조합"), () => Muted(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: true),
			new ConditionalElement(() => it()?.Src != Mine, new DropdownElement(delegate
			{
				Item? x = it();
				if (x == null)
				{
					return 0;
				}
				PartnerOptions(x, out List<int> ids);
				return Math.Max(0, ids.IndexOf(x.TimeUid));
			}, delegate
			{
				Item? x = it();
				return (x == null) ? new List<string>() : PartnerOptions(x, out List<int> _);
			}, delegate(int k)
			{
				Item? x = it();
				if (x != null)
				{
					PartnerOptions(x, out List<int> ids);
					x.TimeUid = (k >= 0 && k < ids.Count) ? ids[k] : 0;
					if (x.TimeUid == 0)
					{
						x.ResetUid = 0; // the outer ring comes after a combination (StarOverlay rule)
					}
					SaveItems();
				}
			}, 150f)),
			new SpacerElement()
		}, 6f);
		HudElement line3 = new RowElement(new HudElement[6]
		{
			new TextElement(() => (it()?.Src == Mine) ? "" : L("바깥링"), () => Muted(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: true),
			new ConditionalElement(() => (it()?.TimeUid ?? 0) > 0, new DropdownElement(delegate
			{
				Item? x = it();
				if (x == null)
				{
					return 0;
				}
				PartnerOptions(x, out List<int> ids);
				return Math.Max(0, ids.IndexOf(x.ResetUid));
			}, delegate
			{
				Item? x = it();
				return (x == null) ? new List<string>() : PartnerOptions(x, out List<int> _);
			}, delegate(int k)
			{
				Item? x = it();
				if (x != null)
				{
					PartnerOptions(x, out List<int> ids);
					x.ResetUid = (k >= 0 && k < ids.Count) ? ids[k] : 0;
					SaveItems();
				}
			}, 150f), new TextElement(() => (it()?.Src == Mine) ? "" : L("조합을 먼저 고르세요"), () => Muted(), Emphasis: false, 150f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: true)),
			new TextElement(() => L("그림"), () => Muted(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: true),
			new DropdownElement(() => Math.Max(0, Array.IndexOf(ImgModes, it()?.ImgMode ?? "auto")), () => ImgModeNames.Select((string n) => L(n)).ToList(), delegate(int k)
			{
				Item? x = it();
				if (x != null && k >= 0 && k < ImgModes.Length)
				{
					x.ImgMode = ImgModes[k];
					SaveItems();
				}
			}, 140f),
			new ConditionalElement(() => (it()?.ImgMode ?? "auto") != "auto", new InputElement(() => it()?.ImgVal ?? "", delegate(string v)
			{
				Item? x = it();
				if (x != null)
				{
					x.ImgVal = v.Trim();
					SaveItems();
				}
			}, 110f)
			{
				SingleLine = true,
				Placeholder = () => ((it()?.ImgMode ?? "") == "text") ? L("글자") : L("번호")
			}),
			new SpacerElement()
		}, 6f);
		// this icon's own size (user 12-10); "공통" goes back to the common size setting
		HudElement line4 = new RowElement(new HudElement[5]
		{
			new TextElement(() => L("크기"), () => Muted(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: true),
			new SliderElement(delegate
			{
				Item? x = it();
				return (x == null) ? 0f : ((SizeOf(x) - MinSize) / (float)(MaxSize - MinSize));
			}, delegate(float f)
			{
				Item? x = it();
				int v = (int)MathF.Round(MinSize + f * (MaxSize - MinSize));
				if (x != null && x.Size != v)
				{
					x.Size = v;
					SaveItems();
				}
			})
			{
				Width = 220f
			},
			new TextElement(delegate
			{
				Item? x = it();
				return (x == null) ? "" : (SizeOf(x).ToString(CultureInfo.InvariantCulture) + ((x.Size > 0) ? "" : (" " + L("(공통)"))));
			}, () => Muted(), Emphasis: false, 70f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: true),
			new ButtonElement(() => L("공통"), delegate
			{
				Item? x = it();
				if (x != null && x.Size != 0)
				{
					x.Size = 0;
					SaveItems();
				}
			}, null, MenuButtonStyle.Outline, null, 50f),
			new SpacerElement()
		}, 6f);
		return new BubbleElement(new ColumnElement(new HudElement[4] { line1, line2, line3, line4 }, 4f))
		{
			FillColorFn = () => _s.Theme.Colors.MenuText with
			{
				A = 0.05f
			},
			PaddingX = 8f,
			PaddingY = 6f
		};
	}

	private HudElement CandRow(int i)
	{
		return new RowElement(new HudElement[4]
		{
			new TextElement(delegate
			{
				if (i >= _cands.Count)
				{
					return "";
				}
				(int id, Live l) c = _cands[i];
				return ShortName(c.id) + "  " + c.id.ToString(CultureInfo.InvariantCulture);
			}, () => TextC(), Emphasis: false, 260f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
			new TextElement(delegate
			{
				if (i >= _cands.Count)
				{
					return "";
				}
				Live l = _cands[i].l;
				string d = (l.Total > 0) ? Fmt("{0:0.#}초", l.Total / 1000.0) : L("시간 없음");
				return Fmt("중첩 {0} · {1}", l.Stacks, d);
			}, () => Muted(), Emphasis: false, 160f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: true),
			new SpacerElement(),
			new ButtonElement(() => L("추가"), delegate
			{
				if (i < _cands.Count)
				{
					Add(_tab, _cands[i].id);
				}
			}, null, MenuButtonStyle.Outline, null, 56f)
		}, 6f);
	}

	private HudElement FoundRow(int i)
	{
		return new RowElement(new HudElement[4]
		{
			new TextElement(delegate
			{
				if (i >= _found.Count)
				{
					return "";
				}
				string n = _found[i].shown;
				if (n.Length > 18)
				{
					n = n.Substring(0, 17) + "…";
				}
				return n + "  " + _found[i].id.ToString(CultureInfo.InvariantCulture);
			}, () => TextC(), Emphasis: false, 300f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
			new TextElement(delegate
			{
				if (i >= _found.Count)
				{
					return "";
				}
				string d = _found[i].design;
				return (d.Length > 16) ? (d.Substring(0, 15) + "…") : d;
			}, () => Muted(), Emphasis: false, 160f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: true),
			new SpacerElement(),
			new ButtonElement(() => L("추가"), delegate
			{
				if (i < _found.Count)
				{
					Add(_tab, _found[i].id);
				}
			}, null, MenuButtonStyle.Outline, null, 56f)
		}, 6f);
	}

	private void BuildEditor()
	{
		HudElement[] tracked = new HudElement[PoolRows];
		HudElement[] cands = new HudElement[PoolRows];
		HudElement[] found = new HudElement[PoolRows];
		for (int i = 0; i < PoolRows; i++)
		{
			tracked[i] = TrackedRow(i);
			cands[i] = CandRow(i);
			found[i] = FoundRow(i);
		}
		HudElement tabs = new RowElement(new HudElement[5]
		{
			new ButtonElement(() => L("내 캐릭터"), delegate
			{
				_tab = "me";
			}, null, MenuButtonStyle.Outline, () => _tab == "me", 110f),
			new ButtonElement(() => L("타겟"), delegate
			{
				_tab = "target";
			}, null, MenuButtonStyle.Outline, () => _tab == "target", 110f),
			new ButtonElement(() => L("아군 이매진"), delegate
			{
				_tab = "ally";
			}, null, MenuButtonStyle.Outline, () => _tab == "ally", 110f),
			new SpacerElement(),
			new TextElement(delegate
			{
				if (_sub <= 0)
				{
					return L("세부직업 확인 전");
				}
				string n = (_specName.Length > 0) ? _specName : (ProfessionSpecs.Name(_sub) ?? _sub.ToString(CultureInfo.InvariantCulture));
				return Fmt("프리셋: {0}", n);
			}, () => Muted(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true)
		}, 8f);
		HudElement settings = new BubbleElement(new ColumnElement(new HudElement[8]
		{
			Slider("아이콘 크기", "size", 48, MinSize, MaxSize, SyncWindows),
			Slider("있을 때 투명도", "present_opacity", 100, 0, 100),
			Slider("없을 때 투명도", "absent_opacity", 40, 0, 100),
			Slider("시간 투명도", "time_opacity", 100, 0, 100),
			Slider("중첩 투명도", "stacks_opacity", 100, 0, 100),
			Slider("막대 투명도", "bar_opacity", 100, 0, 100),
			Sw(() => L("게임 기존 버프 표시 숨기기"), () => HideGameBar, delegate(bool v)
			{
				_cfg?.Set("hide_game_bar", v);
				_cfg?.SaveQuiet();
			}),
			new TextElement(() => L("아이콘 위치는 스텔라 레이아웃 편집에서 하나씩 옮겨요 · 세부직업을 바꾸면 목록이 따라 바뀌어요"), () => Muted(), Emphasis: false, 560f, TextAlign.Left, Shadow: false, 11)
		}, 6f))
		{
			FillColorFn = () => _s.Theme.Colors.MenuText with
			{
				A = 0.04f
			},
			PaddingX = 10f,
			PaddingY = 8f
		};
		HudElement addRow = new RowElement(new HudElement[4]
		{
			new TextElement(() => L("찾아서 추가"), () => TextC(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
			new InputElement(() => _addText, delegate(string v)
			{
				_addText = v;
				Search(v);
			}, 200f, delegate(string v)
			{
				_addText = v;
				Search(v);
			})
			{
				SingleLine = true,
				Placeholder = () => L("버프 이름 또는 번호")
			},
			new ButtonElement(() => L("검색"), delegate
			{
				Search(_addText);
			}, null, MenuButtonStyle.Outline, null, 56f),
			new TextElement(() => _note, () => new ColorRgba(1f, 0.6f, 0.4f, 1f), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: true)
		}, 8f);
		HudElement main = new ColumnElement(new HudElement[9]
		{
			settings,
			new ConditionalElement(() => _tab == "me", new ColumnElement(new HudElement[3]
			{
				new TextElement(() => L("내 이매진 쿨타임 (변신 중에도 보임)"), () => TextC(), Emphasis: true, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
				MineSwitch(1),
				MineSwitch(2)
			}, 4f)),
			new TextElement(() => Fmt("고른 것 ({0})", _rowItems.Count), () => TextC(), Emphasis: true, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
			new ScrollElement(new ListElement(delegate
			{
				Rows();
				return _rowItems.Count;
			}, tracked)
			{
				Gap = 6f
			}, 300f),
			new TextElement(() => (_tab == "target") ? L("최근 1분 동안 타겟에 붙었던 것") : L("최근 1분 동안 내 캐릭터에 붙었던 것"), () => TextC(), Emphasis: true, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
			new ScrollElement(new ListElement(() => _cands.Count, cands)
			{
				Gap = 2f
			}, 200f),
			addRow,
			new ConditionalElement(() => _found.Count > 0, new ScrollElement(new ListElement(() => _found.Count, found)
			{
				Gap = 2f
			}, 200f)),
			new TextElement(() => L("시간·중첩이 없는 영구 표식은 후보에 안 나와요(검색으로는 추가 가능)"), () => Muted(), Emphasis: false, 560f, TextAlign.Left, Shadow: false, 11)
		}, 8f);
		// ally imagines: test view for now (party order, equipped imagines, uses seen)
		HudElement ally = new ColumnElement(new HudElement[3]
		{
			new BubbleElement(new ColumnElement(new HudElement[8]
			{
				Sw(() => L("파티원 이매진 쿨타임 표시"), () => _ally.On, delegate(bool v)
				{
					_cfg?.Set("ally_on", v);
					_cfg?.SaveQuiet();
				}),
				Sw(() => L("종합툴 쓰는 파티원끼리 이매진 쿨 공유 (중계 서버로 파티 번호 해시·내 이매진 쿨만 보냄)"), () => _ally.ShareOn, delegate(bool v)
				{
					_cfg?.Set("ally_share", v);
					_cfg?.SaveQuiet();
				}),
				Slider("원 크기", "ally_size", 36, 20, 80, _ally.Rebuild),
				Slider("줄 간격", "ally_gap", 52, 20, 120, _ally.Rebuild),
				Slider("원 사이 간격", "ally_space", 4, 0, 40, _ally.Rebuild),
				Sw(() => L("게임 파티창에 내 줄도 있음 (그 줄은 비워 둠)"), () => _ally.SelfRow, delegate(bool v)
				{
					_cfg?.Set("ally_self_row", v);
					_cfg?.SaveQuiet();
				}),
				new TextElement(() => L("스텔라 레이아웃 편집에서 원 창을 게임 파티창 이름 왼쪽으로 옮기고, 줄 간격을 파티창 줄에 맞춰요"), () => Muted(), Emphasis: false, 560f, TextAlign.Left, Shadow: false, 11),
				new TextElement(() => L("기본 이매진 2개만 · 근처에 없는 파티원은 원 없음 · 쿨타임은 쓰는 걸 본 순간부터 게임 표 값으로 세요(남의 쿨감은 모름)"), () => Muted(), Emphasis: false, 560f, TextAlign.Left, Shadow: false, 11)
			}, 6f))
			{
				FillColorFn = () => _s.Theme.Colors.MenuText with
				{
					A = 0.04f
				},
				PaddingX = 10f,
				PaddingY = 8f
			},
			new TextElement(() => L("지금 보이는 것"), () => TextC(), Emphasis: true, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
			new TextElement(AllyReport, () => TextC(), Emphasis: false, 600f, TextAlign.Left, Shadow: false, 12)
		}, 8f);
		HudElement root = new ColumnElement(new HudElement[3]
		{
			tabs,
			new ConditionalElement(() => _tab != "ally", main),
			new ConditionalElement(() => _tab == "ally", ally)
		}, 8f);
		_editor = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.bufftracker", L("버프 트래커"), new WindowRect((float)_s.Framework.ScreenWidth - 680f, 140f, 640f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
		{
			Draggable = true,
			Closable = true,
			StartVisible = false,
			ShouldRender = () => _s.ClientState.Phase == GamePhase.World
		}, root, null, null, delegate
		{
			_editor?.SetVisible(visible: false);
		}));
	}
}
