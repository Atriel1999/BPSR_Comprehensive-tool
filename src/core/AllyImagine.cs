using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using HarmonyLib;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Domain.GameData;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

/// <summary>
/// Ally imagine cooldowns (buff tracker tab "아군 이매진"): for each party member except me, in the game's party order (group, slot),
/// two round icons for the two equipped imagines with a cooldown ring, seconds and charges left, in one window the user puts left of
/// the game's party list. Members that are not nearby get no circles (user 12-08). Role-slot imagines are left out (user 12-08: the
/// game sends no equipped role slots for others; the skill list holds every learned role skill).
/// Equipped = CombatLookup.GetSkillLevels(member) filtered by ResonanceData.GetImagineForSkill, SkillLevel.Tier = breakthrough 0..5.
/// A use = the server's "current skill" attr 100 set to an imagine skill on that member (Harmony postfix on
/// Panda.ZGame.AttrSkillIdFilter.SetValue(entity, value), checked 12-08 with MemProbe skillhook: arrives for party members, summon
/// imagines included). If the hook can not be put in, combat events are used instead (old way).
/// Cooldown = table value, cut by breakthrough when over 60 s (3·4 = ×5/6, 5 = ×2/3, rounded up to whole seconds; SRD and
/// resonance-logs tables, server sent 80 s for 120 s at 5). While a member has buff 2110034 (cooldown speed up, Tina or Wilda) it
/// runs at 1 + my own attr 11960 / 10000: the buff is the same for everyone who gets it, others' 11960 reads 0, and the buff list
/// shows who got it (dead = not given, died = gone) (user 12-08; Tina and Wilda both come from entity 1343552). Reset buffs
/// 510072 (after 3.6 s), 900122, 999962 on any member end the whole party's cooldowns. Read only, no server calls.
/// </summary>
internal sealed class AllyImagine : IDisposable
{
	private sealed class Use
	{
		// cooldown work left (table ms) for each spent charge, in order; only the first one runs
		public readonly List<double> Left = new List<double>();

		public long Upd;

		public long LastSeen;

		// no progress before this time (a cast whose server begin time is still ahead)
		public long Hold;

		// cooldown of one charge in ms when it came from the server (my own) or a teammate's share; 0 = table with breakthrough cut
		public int Recharge;
	}

	private sealed class Member
	{
		public long Ent;

		public string Name = "";

		public bool Self;

		public bool Near;

		public readonly List<ImagineInfo> Imagines = new List<ImagineInfo>();

		// SkillLevel.Tier of each imagine (breakthrough count)
		public readonly List<int> Tiers = new List<int>();
	}

	private const int MaxRows = 5;

	private const int SpeedBuff = 2110034;

	private static readonly int[] ResetBuffs = new int[3] { 510072, 900122, 999962 };

	private const string InitLua = @"
local W = { [2110034] = true, [510072] = true, [900122] = true, [999962] = true }
local function N(x) return string.format('%d', math.floor(tonumber(x) or 0)) end
rawset(_G, '__ai_rd', function(...)
  local o = {}
  for _, u in ipairs({...}) do
    local e = nil
    if u == 0 then pcall(function() e = Z.EntityMgr.PlayerEnt end) else pcall(function() e = Z.EntityMgr:GetEntity(u) end) end
    if not e and u ~= 0 then pcall(function() e = Z.EntityMgr.GetEntity(u) end) end
    local acc, bl = -1, {}
    if e then
      pcall(function() acc = tonumber(e:GetLuaAttr(11960).Value) or -1 end)
      local ok, l = pcall(function() return e:GetLuaAttr(Z.LocalAttr.ENowBuffList).Value end)
      if ok and l then
        for i = 0, (tonumber(l.count) or 0) - 1 do
          local it = l[i]
          if it then
            local id = math.floor(tonumber(it.BuffBaseId) or 0)
            if W[id] then bl[#bl + 1] = N(id) .. ',' .. N(it.FireUuid) .. ',' .. N(it.BuffUuid) end
          end
        end
      end
    end
    o[#o + 1] = N(u) .. '|' .. (e and '1' or '0') .. '|' .. N(acc) .. '|' .. table.concat(bl, ';')
  end
  rawset(_G, '__ai_out', table.concat(o, '\n'))
end)
";

	private static AllyImagine? _inst;

	private static readonly Dictionary<Type, PropertyInfo?> UuidProps = new Dictionary<Type, PropertyInfo?>();

	private readonly IPluginServices _s;

	private readonly Func<IConfigSection?> _cfg;

	private readonly Func<bool> _gate;

	private readonly Dictionary<(long, int), Use> _uses = new Dictionary<(long, int), Use>();

	// summon entity -> the player who summoned it (fallback path only)
	private readonly Dictionary<long, long> _owner = new Dictionary<long, long>();

	// diagnostics: the last distinct signs seen per caster ("H" hook, "S" skill used, "D" damage, "M" summon monster)
	private readonly Dictionary<long, List<string>> _signs = new Dictionary<long, List<string>>();

	// cooldown speed per member and why (for the report); guarded by _uses
	private readonly Dictionary<long, double> _speed = new Dictionary<long, double>();

	private readonly Dictionary<long, string> _why = new Dictionary<long, string>();

	// reset buff instances already handled, and resets waiting for their delay
	private readonly Dictionary<long, HashSet<long>> _resetSeen = new Dictionary<long, HashSet<long>>();

	private readonly Dictionary<long, long> _resetAt = new Dictionary<long, long>();

	// my own cooldown acceleration (attr 11960, ten-thousandths): now, and the last value above 0
	private long _myAcc;

	private long _lastAcc;

	// (member, imagine skill) -> breakthrough; replaced whole each tick
	private volatile Dictionary<(long, int), int> _tier = new Dictionary<(long, int), int>();

	// party members other than me
	private volatile HashSet<long> _party = new HashSet<long>();

	// ---- sharing with other toolkit users through the relay (user 12-08)
	private readonly AllyShare _share = new AllyShare();

	// my own imagine cooldowns, built from the server's LocalCooldowns (begin time + duration), keyed by imagine skill id
	private readonly Dictionary<int, Use> _selfUses = new Dictionary<int, Use>();

	private readonly Dictionary<int, long> _selfBegin = new Dictionary<int, long>();

	private readonly Dictionary<int, int> _selfCharges = new Dictionary<int, int>();

	private string _lastSig = "";

	private long _nextSend;

	// member -> local ms of the last share received
	private readonly Dictionary<long, long> _sharedAt = new Dictionary<long, long>();

	private const int ShareFreshMs = 15000;

	public bool ShareOn => _cfg()?.Get("ally_share", true) ?? true;

	private bool IsShared(long ent)
	{
		lock (_uses)
		{
			return _sharedAt.TryGetValue(ent, out var t) && Now - t < ShareFreshMs;
		}
	}

	private void Sign(long ent, string kind, int id)
	{
		ImagineInfo? img = _s.ResonanceData.GetImagineForSkill(kind == "M" ? id * 100 : id);
		string t = kind + id.ToString(CultureInfo.InvariantCulture) + (img.HasValue ? ("=" + img.Value.Name) : "");
		lock (_signs)
		{
			if (!_signs.TryGetValue(ent, out List<string>? l))
			{
				l = new List<string>();
				_signs[ent] = l;
			}
			l.Remove(t);
			l.Add(t);
			if (l.Count > 12)
			{
				l.RemoveAt(0);
			}
		}
	}

	private List<Member> _members = new List<Member>();

	// true while the party has 6 or more members, me included (raid): tracking is off
	private bool _raid;

	// own record of what was seen and done, written to ally_imagine_log.txt every 2 s, so a missed cooldown can be traced without a test
	private readonly List<string> _log = new List<string>();

	private bool _logDirty;

	private long _nextLogWrite;

	private string NameOf(long ent)
	{
		foreach (Member m in _members)
		{
			if (m.Ent == ent)
			{
				return m.Name;
			}
		}
		return ent.ToString(CultureInfo.InvariantCulture);
	}

	private void Log(long ent, string what)
	{
		string line = DateTime.Now.ToString("HH:mm:ss.f", CultureInfo.InvariantCulture) + " " + NameOf(ent) + " " + what;
		lock (_log)
		{
			_log.Add(line);
			if (_log.Count > 400)
			{
				_log.RemoveRange(0, 100);
			}
			_logDirty = true;
		}
	}

	private void FlushLog(long now)
	{
		if (now < _nextLogWrite)
		{
			return;
		}
		_nextLogWrite = now + 2000;
		string text;
		lock (_log)
		{
			if (!_logDirty)
			{
				return;
			}
			_logDirty = false;
			text = string.Join("\n", _log) + "\n";
		}
		try
		{
			_s.Data.Write("ally_imagine_log.txt", Encoding.UTF8.GetBytes(text));
		}
		catch
		{
		}
	}

	private long _nextRows;

	private bool _hooked;

	private Harmony? _h;

	private bool _hookOk;

	private string _hookStatus = "준비 전";

	private long _hookHits;

	private long _hookMiss;

	// per entity: current skill (attr 100) as last set, last counted cast instance (attr 111), and members whose attr 111 was ever seen
	private readonly Dictionary<long, int> _curSkill = new Dictionary<long, int>();

	private readonly Dictionary<long, long> _lastCast = new Dictionary<long, long>();

	private readonly HashSet<long> _castSeen = new HashSet<long>();

	// attr 111 changes waiting one frame, so attr 100 of the same server update is in first (their order is not known)
	private readonly List<(long ent, long cast, object obj)> _pendingCasts = new List<(long, long, object)>();

	// ZEntity.GetAttr<long>(EAttrType, bool) and the key of attr 106 (server begin time of the cast, server ms)
	private MethodInfo? _getAttrLong;

	private object? _beginKey;

	private long _beginUsed;

	private long _beginMiss;

	private long _beginLastLag = -1;

	private int _uuidHook;

	private bool _luaReady;

	private string _luaStatus = "";

	private IWindowControl? _win;

	private (int size, int gap, int space) _built;

	private readonly UvRect[] _uv = new UvRect[MaxRows * 2];

	public AllyImagine(IPluginServices s, Func<IConfigSection?> cfg, Func<bool> gate)
	{
		_s = s;
		_cfg = cfg;
		_gate = gate;
	}

	private static long Now => Environment.TickCount64;

	public bool On => _cfg()?.Get("ally_on", true) ?? true;

	public int Size => Math.Clamp(_cfg()?.Get("ally_size", 36) ?? 36, 20, 80);

	public int Gap => Math.Clamp(_cfg()?.Get("ally_gap", 52) ?? 52, 20, 120);

	public int Space => Math.Clamp(_cfg()?.Get("ally_space", 4) ?? 4, 0, 40);

	public void Init()
	{
		Hook();
		if (!_hookOk)
		{
			try
			{
				_s.CombatEvents.CombatEventOccurred += OnEvent;
				_hooked = true;
			}
			catch
			{
			}
		}
		Rebuild();
	}

	public void Dispose()
	{
		_share.Dispose();
		if (_hooked)
		{
			try
			{
				_s.CombatEvents.CombatEventOccurred -= OnEvent;
			}
			catch
			{
			}
		}
		try
		{
			_h?.UnpatchSelf();
		}
		catch
		{
		}
		_h = null;
		if (_inst == this)
		{
			_inst = null;
		}
		try
		{
			_win?.Remove();
		}
		catch
		{
		}
		_win = null;
	}

	// ------------------------------------------------------------------ use hook

	private void Hook()
	{
		try
		{
			Type? t = StellarInterop.FindType("Panda.ZGame.AttrSkillIdFilter");
			if (t == null)
			{
				_hookStatus = "AttrSkillIdFilter 없음";
				return;
			}
			MethodInfo? m = t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).FirstOrDefault((MethodInfo x) => x.Name == "SetValue" && x.GetParameters().Length == 2);
			if (m == null)
			{
				_hookStatus = "SetValue 없음";
				return;
			}
			_inst = this;
			_h = _s.Harmony.Create("toolkit.allyimagine");
			_h.Patch(m, null, new HarmonyMethod(typeof(AllyImagine).GetMethod("SkillPost", BindingFlags.Static | BindingFlags.NonPublic)));
			_hookOk = true;
			_hookStatus = "작동 중";
			// attr 111 = id of each cast; a new one is a new cast even when attr 100 keeps the same skill (resonance-logs-cn team_cd/observed.rs)
			try
			{
				Type? tu = StellarInterop.FindType("Panda.ZGame.AttrSkillUuidFilter");
				MethodInfo? mu = tu?.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).FirstOrDefault((MethodInfo x) => x.Name == "SetValue" && x.GetParameters().Length == 2);
				if (mu != null)
				{
					_h.Patch(mu, null, new HarmonyMethod(typeof(AllyImagine).GetMethod("CastPost", BindingFlags.Static | BindingFlags.NonPublic)));
					_uuidHook = 1;
					try
					{
						Type? ze = StellarInterop.FindType("Panda.ZGame.ZEntity");
						Type? at = StellarInterop.FindType("Zproto.EAttrType");
						MethodInfo? g = ze?.GetMethods(BindingFlags.Instance | BindingFlags.Public).FirstOrDefault((MethodInfo x) => x.Name == "GetAttr" && x.IsGenericMethodDefinition && x.GetParameters().Length == 2 && x.GetParameters()[0].ParameterType == at && x.GetParameters()[1].ParameterType == typeof(bool));
						if (g != null && at != null)
						{
							_getAttrLong = g.MakeGenericMethod(typeof(long));
							_beginKey = Enum.ToObject(at, 106);
						}
					}
					catch
					{
					}
				}
				else
				{
					_uuidHook = -1;
				}
			}
			catch (Exception ex2)
			{
				_uuidHook = -2;
				_s.Log.Warning("[종합툴] 아군 이매진 사용 번호 후킹 실패: " + (ex2.InnerException?.Message ?? ex2.Message));
			}
		}
		catch (Exception ex)
		{
			_hookStatus = "실패: " + (ex.InnerException?.Message ?? ex.Message);
			_s.Log.Warning("[종합툴] 아군 이매진 후킹 실패: " + _hookStatus);
		}
	}

	/// <summary>Server attr 100 (skill being cast) was set on an entity. Runs on the game thread for every entity: keep it cheap.</summary>
	private static void SkillPost(object[] __args)
	{
		try
		{
			AllyImagine? me = _inst;
			if (me == null || __args.Length < 2 || !(__args[1] is int v) || __args[0] == null)
			{
				return;
			}
			long uuid = UuidOf(__args[0]);
			if (uuid == 0 || (uuid & 0xFFFF) != 640)
			{
				return;
			}
			lock (me._pendingCasts)
			{
				me._curSkill[uuid] = v;
				if (me._castSeen.Contains(uuid))
				{
					// casts of this member are counted from attr 111
					return;
				}
			}
			if (v <= 0 || !me._s.ResonanceData.GetImagineForSkill(v).HasValue)
			{
				return;
			}
			if (me._raid)
			{
				return;
			}
			if (!me._party.Contains(uuid))
			{
				me._hookMiss++;
				me.Log(uuid, "파티 밖 사용 " + v.ToString(CultureInfo.InvariantCulture));
				return;
			}
			me._hookHits++;
			me.Sign(uuid, "H", v);
			me.Cast(uuid, v, 1500);
		}
		catch
		{
		}
	}

	/// <summary>Server attr 111 (id of the cast) was set on an entity: queue it for the next frame.</summary>
	private static void CastPost(object[] __args)
	{
		try
		{
			AllyImagine? me = _inst;
			if (me == null || __args.Length < 2 || __args[1] == null || __args[0] == null)
			{
				return;
			}
			long cast = Convert.ToInt64(__args[1], CultureInfo.InvariantCulture);
			if (cast == 0)
			{
				return;
			}
			long uuid = UuidOf(__args[0]);
			if (uuid == 0 || !me._party.Contains(uuid))
			{
				return;
			}
			lock (me._pendingCasts)
			{
				me._castSeen.Add(uuid);
				me._pendingCasts.Add((uuid, cast, __args[0]));
			}
		}
		catch
		{
		}
	}

	/// <summary>Counts queued casts whose current skill is an imagine; one count per cast id.</summary>
	private void DrainCasts()
	{
		List<(long ent, long cast, int skill, object obj)> todo;
		lock (_pendingCasts)
		{
			if (_pendingCasts.Count == 0)
			{
				return;
			}
			todo = new List<(long, long, int, object)>();
			foreach ((long ent, long cast, object obj) pc in _pendingCasts)
			{
				if (_lastCast.TryGetValue(pc.ent, out var last) && last == pc.cast)
				{
					continue;
				}
				_lastCast[pc.ent] = pc.cast;
				todo.Add((pc.ent, pc.cast, _curSkill.TryGetValue(pc.ent, out var sk) ? sk : 0, pc.obj));
			}
			_pendingCasts.Clear();
		}
		foreach ((long ent, long cast, int skill, object obj) t in todo)
		{
			if (t.skill > 0 && _s.ResonanceData.GetImagineForSkill(t.skill).HasValue)
			{
				_hookHits++;
				Sign(t.ent, "C", t.skill);
				Cast(t.ent, t.skill, 1500, StartFromServer(t.obj));
			}
		}
	}

	/// <summary>Local ms at which the cast began, from attr 106 (server begin time) like resonance-logs-cn; 0 = unknown (then: now).</summary>
	private long StartFromServer(object ent)
	{
		try
		{
			if (_getAttrLong == null || _beginKey == null)
			{
				_beginMiss++;
				return 0L;
			}
			long begin = Convert.ToInt64(_getAttrLong.Invoke(ent, new object[2] { _beginKey, false }), CultureInfo.InvariantCulture);
			long srv = _s.CombatSnapshot.ServerNowMs;
			long lag = srv - begin;
			// same skew limit idea as resonance-logs: a far-off value is not this cast
			if (begin <= 0 || srv <= 0 || lag < -3000 || lag > 3000)
			{
				_beginMiss++;
				return 0L;
			}
			_beginUsed++;
			_beginLastLag = lag;
			return Now - lag;
		}
		catch
		{
			_beginMiss++;
			return 0L;
		}
	}

	private static long UuidOf(object ent)
	{
		Type et = ent.GetType();
		PropertyInfo? p;
		lock (UuidProps)
		{
			if (!UuidProps.TryGetValue(et, out p))
			{
				p = et.GetProperty("Uuid", BindingFlags.Instance | BindingFlags.Public);
				UuidProps[et] = p;
			}
		}
		if (p == null)
		{
			return 0L;
		}
		object? v = p.GetValue(ent);
		return (v is long l) ? l : 0L;
	}

	// ------------------------------------------------------------------ party / equipped imagines

	public void Tick()
	{
		long now = Now;
		DrainCasts();
		DrainShared();
		if (now < _nextRows)
		{
			return;
		}
		_nextRows = now + 500;
		List<Member> list = new List<Member>();
		Dictionary<(long, int), int> tiers = new Dictionary<(long, int), int>();
		try
		{
			foreach (PartyMember m in _s.PartyRoster.Members.OrderBy((PartyMember x) => x.GroupId).ThenBy((PartyMember x) => x.Slot))
			{
				Member r = new Member
				{
					Ent = m.EntityId.Value,
					Name = m.Name ?? "",
					Self = m.IsSelf
				};
				IReadOnlyList<SkillLevel> skills = Array.Empty<SkillLevel>();
				try
				{
					skills = _s.CombatLookup.GetSkillLevels(m.EntityId);
				}
				catch
				{
				}
				r.Near = skills.Count > 0;
				foreach (SkillLevel sk in skills)
				{
					ImagineInfo? img = _s.ResonanceData.GetImagineForSkill(sk.SkillId);
					if (img.HasValue)
					{
						tiers[(r.Ent, img.Value.SkillId)] = sk.Tier;
						tiers[(r.Ent, sk.SkillId)] = sk.Tier;
						if (!m.IsSelf && r.Imagines.Count < 2)
						{
							r.Imagines.Add(img.Value);
							r.Tiers.Add(sk.Tier);
						}
					}
				}
				list.Add(r);
			}
		}
		catch
		{
		}
		// 6 or more members, me included (a full party of 5 stays on): ally imagine tracking is off (user 12-09), no rings, no buff reads, no sharing
		bool raid = list.Count > 5;
		if (raid != _raid)
		{
			_raid = raid;
			_s.Log.Info("[종합툴] 아군 이매진: " + (raid ? ("6인 이상 레이드(" + list.Count.ToString(CultureInfo.InvariantCulture) + "명) → 끔") : "다시 켬"));
		}
		if (raid)
		{
			_members = new List<Member>();
			_party = new HashSet<long>();
			FlushLog(now);
			return;
		}
		_members = PartyListOrder(list);
		_tier = tiers;
		_party = new HashSet<long>(from m in list
			where !m.Self
			select m.Ent);
		ReadBuffs(list, now);
		ShareTick(now);
		lock (_uses)
		{
			// a reset buff (wipe, dungeon start, boss-room entry) hits the whole party at once, but polling every 0.5 s can miss it on
			// some members: one member seen is enough to clear everyone's cooldowns (user 12-09). Pending ones due within 2 s are the
			// same event seen on other members and are dropped, so a use right after the reset is not wiped twice.
			long first = 0;
			foreach (KeyValuePair<long, long> kv in _resetAt)
			{
				if (now >= kv.Value && first == 0)
				{
					first = kv.Key;
				}
			}
			if (first != 0)
			{
				foreach (KeyValuePair<long, long> kv in _resetAt.ToList())
				{
					if (kv.Value <= now + 2000)
					{
						_resetAt.Remove(kv.Key);
					}
				}
				int n = 0;
				foreach (KeyValuePair<(long, int), Use> u in _uses)
				{
					if (u.Value.Left.Count > 0)
					{
						u.Value.Left.Clear();
						n++;
					}
				}
				Log(first, "초기화 적용(파티 전원): 쿨 " + n.ToString(CultureInfo.InvariantCulture) + "개 지움");
			}
		}
		FlushLog(now);
	}

	// char ids in the order of the game's party list. team_view fills its rows from team_vm.GetTeamMemData(): enterTime, then charId
	// (bytecode checked 01-01). PartyRoster's slots put me first, so they do not match that list. Local data only, no server call.
	private const string OrderLua = @"
local o = {}
pcall(function()
  for _, m in ipairs(Z.VMMgr.GetVM('team').GetTeamMemData()) do o[#o + 1] = string.format('%d', math.floor(tonumber(m.charId) or 0)) end
end)
rawset(_G, '__ai_order', table.concat(o, ','))
";

	/// <summary>The members in the order of the game's party list; the last known order is kept while it cannot be read.</summary>
	private List<Member> PartyListOrder(List<Member> list)
	{
		if (list.Count < 2)
		{
			return list;
		}
		try
		{
			if (_s.Lua.Ready && _s.ClientState.Phase == GamePhase.World)
			{
				_s.Lua.DoString(OrderLua);
				List<long> ids = new List<long>();
				foreach (string id in (_s.Lua.ReadGlobalString("__ai_order") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
				{
					if (long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v))
					{
						ids.Add(v);
					}
				}
				if (ids.Count > 0)
				{
					_order = ids;
				}
			}
		}
		catch
		{
		}
		List<long> order = _order;
		// entity id = char id << 16 | kind; OrderBy is stable, so unknown members keep the roster order at the end
		return list.OrderBy(delegate(Member m)
		{
			int k = order.IndexOf(m.Ent >> 16);
			return (k < 0) ? int.MaxValue : k;
		}).ToList();
	}

	private List<long> _order = new List<long>();

	/// <summary>Each nearby member's cooldown speed buffs, reset buffs and attr 11960 through Lua (read only).</summary>
	private void ReadBuffs(List<Member> list, long now)
	{
		List<Member> near = list.Where((Member m) => !m.Self && m.Near).ToList();
		if (near.Count == 0 && !(ShareOn && _share.Connected))
		{
			return;
		}
		string text;
		try
		{
			if (!_s.Lua.Ready || _s.ClientState.Phase != GamePhase.World)
			{
				return;
			}
			if (!_luaReady)
			{
				_s.Lua.DoString(InitLua);
				_luaReady = true;
			}
			// 0 = me (PlayerEnt), then each nearby member
			_s.Lua.DoString("__ai_rd(" + string.Join(",", new string[1] { "0" }.Concat(near.Select((Member m) => m.Ent.ToString(CultureInfo.InvariantCulture)))) + ")");
			text = _s.Lua.ReadGlobalString("__ai_out") ?? "";
			_luaStatus = "";
		}
		catch (Exception ex)
		{
			_luaReady = false;
			_luaStatus = "버프 읽기 실패: " + ex.Message;
			return;
		}
		Dictionary<long, string[]> rows = new Dictionary<long, string[]>();
		long myAcc = 0L;
		foreach (string line in text.Split('\n'))
		{
			string[] f = line.Split('|');
			if (f.Length < 4 || !long.TryParse(f[0], out var ent) || f[1] != "1")
			{
				continue;
			}
			if (ent == 0)
			{
				long.TryParse(f[2], out myAcc);
				continue;
			}
			rows[ent] = f[3].Split(';', StringSplitOptions.RemoveEmptyEntries);
		}
		if (myAcc > 0)
		{
			_lastAcc = myAcc;
		}
		_myAcc = myAcc;
		foreach (KeyValuePair<long, string[]> r in rows)
		{
			long ent = r.Key;
			if (IsShared(ent))
			{
				// that member's own toolkit sends its real cooldowns and speed
				continue;
			}
			bool speedUp = false;
			foreach (string it in r.Value)
			{
				string[] b = it.Split(',');
				if (b.Length < 3 || !int.TryParse(b[0], out var id))
				{
					continue;
				}
				long.TryParse(b[2], out var buid);
				if (id == SpeedBuff)
				{
					speedUp = true;
				}
				else if (Array.IndexOf(ResetBuffs, id) >= 0)
				{
					lock (_uses)
					{
						if (!_resetSeen.TryGetValue(ent, out var seen))
						{
							seen = new HashSet<long>();
							_resetSeen[ent] = seen;
						}
						if (seen.Add(buid))
						{
							if (seen.Count > 64)
							{
								seen.Clear();
								seen.Add(buid);
							}
							_resetAt[ent] = now + ((id == 510072) ? 3600 : 0);
							Log(ent, "초기화 버프 " + id.ToString(CultureInfo.InvariantCulture) + " 봄");
						}
					}
				}
			}
			// the member has the speed buff: same buff as mine, so my own acceleration value applies (user 12-08).
			// Dead when it was given = no buff; died with it = buff gone. If I do not have it now, the last value I had.
			double sp = 1.0;
			string why = "";
			if (speedUp)
			{
				long acc = (myAcc > 0) ? myAcc : ((_lastAcc > 0) ? _lastAcc : 10000);
				sp = 1.0 + acc / 10000.0;
				why = ((myAcc > 0) ? "내 가속 " : "내 마지막 가속 ") + (acc / 100.0).ToString("0.#", CultureInfo.InvariantCulture) + "% 적용";
			}
			lock (_uses)
			{
				// run every cooldown up to now at the old speed before switching
				foreach (KeyValuePair<(long, int), Use> u in _uses)
				{
					if (u.Key.Item1 == ent)
					{
						Advance(u.Value, now, SpeedOf(ent));
					}
				}
				if (Math.Abs(SpeedOf(ent) - sp) > 0.001)
				{
					Log(ent, "쿨 속도 ×" + sp.ToString("0.##", CultureInfo.InvariantCulture) + ((why.Length > 0) ? (" (" + why + ")") : ""));
				}
				_speed[ent] = sp;
				_why[ent] = why;
			}
		}
	}

	/// <summary>Rows as shown: the party order. The game's party list always has my row too, so that row stays empty (user 01-01).</summary>
	private Member? RowMember(int row)
	{
		List<Member> list = _members;
		int k = 0;
		foreach (Member m in list)
		{
			if (k == row)
			{
				return m.Self ? null : m;
			}
			k++;
		}
		return null;
	}

	// ------------------------------------------------------------------ uses

	/// <summary>Fallback when the hook could not be put in: combat events.</summary>
	private void OnEvent(CombatEvent e)
	{
		try
		{
			long me = _s.CombatSnapshot.LocalEntityId.Value;
			switch (e)
			{
			case CombatEvent.SkillUsed su when su.CasterId.IsPlayer && su.CasterId.Value != me && su.Phase == SkillEventPhase.Begin:
				Sign(su.CasterId.Value, "S", su.SkillId);
				Cast(su.CasterId.Value, su.SkillId, 1500);
				break;
			case CombatEvent.DamageDealt d when d.SourceId.IsPlayer && d.SourceId.Value != me:
				Sign(d.SourceId.Value, "D", d.SkillId);
				Cast(d.SourceId.Value, d.SkillId, 10000);
				break;
			case CombatEvent.DamageDealt d when !d.SourceId.IsPlayer:
			{
				long owner;
				lock (_owner)
				{
					if (!_owner.TryGetValue(d.SourceId.Value, out owner))
					{
						break;
					}
				}
				if (owner != me)
				{
					Sign(owner, "d", d.SkillId);
					Cast(owner, d.SkillId, 10000);
				}
				break;
			}
			case CombatEvent.EntitySummonAppeared sa when sa.SummonerId.IsPlayer && sa.SummonerId.Value != me:
			{
				lock (_owner)
				{
					if (_owner.Count > 500)
					{
						_owner.Clear();
					}
					_owner[sa.SummonId.Value] = sa.SummonerId.Value;
				}
				int mon = _s.GameData.World.GetMonsterByEntity(sa.SummonId)?.Id ?? 0;
				Sign(sa.SummonerId.Value, "M", mon);
				if (mon > 0 && mon <= 21474836)
				{
					Cast(sa.SummonerId.Value, mon * 100, 10000);
				}
				break;
			}
			}
		}
		catch
		{
		}
	}

	/// <summary>Table cooldown (one charge) cut by breakthrough: over 60 s, 3·4 = ×5/6, 5 = ×2/3, rounded up to whole seconds.</summary>
	private static int Cut(int baseMs, int tier)
	{
		if (baseMs <= 60000 || tier < 3)
		{
			return baseMs;
		}
		double f = (tier >= 5) ? (2.0 / 3.0) : (5.0 / 6.0);
		return (int)Math.Ceiling(baseMs / 1000.0 * f - 1e-6) * 1000;
	}

	private static int TableMs(ImagineInfo i)
	{
		return (Math.Max(1, i.ChargeCount) > 1) ? i.RechargeMs : i.CooldownMs;
	}

	private int Recharge(long ent, ImagineInfo i)
	{
		int tier = _tier.TryGetValue((ent, i.SkillId), out var t) ? t : 0;
		return Cut(TableMs(i), tier);
	}

	private double SpeedOf(long ent)
	{
		return _speed.TryGetValue(ent, out var v) ? v : 1.0;
	}

	/// <summary>Runs the charges of one use record up to now at the given speed (call under _uses).</summary>
	private static void Advance(Use u, long now, double speed)
	{
		if (u.Upd == 0)
		{
			u.Upd = now;
		}
		if (now <= u.Hold)
		{
			u.Upd = now;
			return;
		}
		if (u.Upd < u.Hold)
		{
			u.Upd = u.Hold;
		}
		double work = (now - u.Upd) * speed;
		u.Upd = now;
		while (work > 0.0 && u.Left.Count > 0)
		{
			if (u.Left[0] <= work)
			{
				work -= u.Left[0];
				u.Left.RemoveAt(0);
			}
			else
			{
				u.Left[0] -= work;
				work = 0.0;
			}
		}
	}

	/// <summary>A use seen. A second sign within the window is the same use.</summary>
	private void Cast(long ent, int skillId, int sameUseMs, long startAt = 0L)
	{
		ImagineInfo? img = _s.ResonanceData.GetImagineForSkill(skillId);
		if (!img.HasValue)
		{
			return;
		}
		ImagineInfo i = img.Value;
		long now = Now;
		int charges = Math.Max(1, i.ChargeCount);
		int recharge = Recharge(ent, i);
		if (recharge <= 0)
		{
			return;
		}
		if (IsShared(ent))
		{
			Log(ent, i.Name + " 사용 봄 (공유 받는 중이라 예측은 안 함)");
			return;
		}
		lock (_uses)
		{
			if (!_uses.TryGetValue((ent, i.SkillId), out Use? u))
			{
				u = new Use
				{
					Upd = now
				};
				_uses[(ent, i.SkillId)] = u;
			}
			if (now - u.LastSeen < sameUseMs)
			{
				u.LastSeen = now;
				Log(ent, i.Name + " " + skillId.ToString(CultureInfo.InvariantCulture) + " 같은 사용으로 봄(무시)");
				return;
			}
			u.LastSeen = now;
			Advance(u, now, SpeedOf(ent));
			string note = "";
			if (u.Left.Count >= charges)
			{
				// a use we thought impossible: our timing was off, start this charge from now
				u.Left.RemoveAt(0);
				note = " (아직 쿨 중으로 계산돼 있었음 → 새로 시작)";
			}
			bool first = u.Left.Count == 0;
			u.Left.Add(recharge);
			if (first && startAt > 0)
			{
				// the cooldown began at the server's begin time: run it from there
				if (startAt > now)
				{
					u.Hold = startAt;
				}
				else
				{
					u.Hold = 0L;
					u.Upd = startAt;
				}
				note += " (서버 시작 시각 " + ((now - startAt) / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + "초 전)";
			}
			Log(ent, i.Name + " " + skillId.ToString(CultureInfo.InvariantCulture) + " 사용 → 쿨 " + (recharge / 1000).ToString(CultureInfo.InvariantCulture) + "초 시작, 충전 중 " + u.Left.Count.ToString(CultureInfo.InvariantCulture) + "/" + charges.ToString(CultureInfo.InvariantCulture) + note);
		}
	}

	// ------------------------------------------------------------------ sharing

	/// <summary>Room link, my own cooldowns and sending them (every 0.5 s from Tick).</summary>
	private void ShareTick(long now)
	{
		long party = 0L;
		try
		{
			if (_s.PartySnapshot.IsInParty)
			{
				party = _s.PartySnapshot.PartyId;
			}
		}
		catch
		{
		}
		if (!ShareOn || party == 0L)
		{
			if (_share.Room.Length > 0)
			{
				_share.Stop();
			}
			return;
		}
		_share.Run(RoomOf(party));
		TrackSelf(now);
		if (!_share.Connected)
		{
			return;
		}
		long me = _s.CombatSnapshot.LocalEntityId.Value;
		long srv = _s.CombatSnapshot.ServerNowMs;
		if (me == 0L || srv <= 0L)
		{
			return;
		}
		double sp = 1.0 + Math.Max(0L, _myAcc) / 10000.0;
		string sps = sp.ToString("0.####", CultureInfo.InvariantCulture);
		StringBuilder sig = new StringBuilder(sps);
		StringBuilder js = new StringBuilder();
		js.Append("{\"v\":1,\"u\":").Append(me.ToString(CultureInfo.InvariantCulture));
		js.Append(",\"s\":").Append(srv.ToString(CultureInfo.InvariantCulture));
		js.Append(",\"p\":").Append(sps);
		js.Append(",\"i\":[");
		lock (_uses)
		{
			bool firstItem = true;
			foreach (KeyValuePair<int, Use> kv in _selfUses)
			{
				Use u = kv.Value;
				Advance(u, now, sp);
				if (!firstItem)
				{
					js.Append(',');
				}
				firstItem = false;
				int ch = _selfCharges.TryGetValue(kv.Key, out var c) ? c : 1;
				js.Append("{\"k\":").Append(kv.Key.ToString(CultureInfo.InvariantCulture));
				js.Append(",\"r\":").Append(u.Recharge.ToString(CultureInfo.InvariantCulture));
				js.Append(",\"c\":").Append(ch.ToString(CultureInfo.InvariantCulture));
				js.Append(",\"h\":").Append(Math.Max(0L, u.Hold - now).ToString(CultureInfo.InvariantCulture));
				js.Append(",\"l\":[");
				for (int k = 0; k < u.Left.Count; k++)
				{
					if (k > 0)
					{
						js.Append(',');
					}
					js.Append(((long)u.Left[k]).ToString(CultureInfo.InvariantCulture));
				}
				js.Append("]}");
				sig.Append('|').Append(kv.Key).Append(':').Append(u.Left.Count).Append(':').Append(_selfBegin.TryGetValue(kv.Key, out var b) ? b : 0L);
			}
		}
		js.Append("]}");
		string sg = sig.ToString();
		if (sg != _lastSig || now >= _nextSend)
		{
			_lastSig = sg;
			_nextSend = now + 5000;
			_share.Send(js.ToString());
		}
	}

	private static string RoomOf(long party)
	{
		byte[] h = SHA256.HashData(Encoding.UTF8.GetBytes("bpsr-toolkit-room:" + party.ToString(CultureInfo.InvariantCulture)));
		return Convert.ToHexString(h, 0, 16).ToLowerInvariant();
	}

	/// <summary>My own imagine cooldowns from the server: a new begin time of an imagine skill = a use, its duration = the real cooldown.</summary>
	private void TrackSelf(long now)
	{
		IReadOnlyList<SkillCooldown> cds;
		long srv;
		try
		{
			cds = _s.CombatSnapshot.LocalCooldowns;
			srv = _s.CombatSnapshot.ServerNowMs;
		}
		catch
		{
			return;
		}
		if (srv <= 0L)
		{
			return;
		}
		double sp = 1.0 + Math.Max(0L, _myAcc) / 10000.0;
		HashSet<int> present = new HashSet<int>();
		lock (_uses)
		{
			foreach (SkillCooldown cd in cds)
			{
				// cooldown ids are skill level ids (skill x 100 + level), e.g. 396901
				ImagineInfo? img = _s.ResonanceData.GetImagineForSkill(cd.SkillId / 100) ?? _s.ResonanceData.GetImagineForSkill(cd.SkillId);
				if (!img.HasValue || cd.DurationMs <= 0)
				{
					continue;
				}
				int key = img.Value.SkillId;
				present.Add(key);
				_selfCharges[key] = Math.Max(1, img.Value.ChargeCount);
				if (!_selfUses.TryGetValue(key, out Use? u))
				{
					u = new Use
					{
						Upd = now
					};
					_selfUses[key] = u;
				}
				u.Recharge = cd.DurationMs;
				Advance(u, now, sp);
				if (_selfBegin.TryGetValue(key, out var last) && last == cd.BeginTimeMs)
				{
					continue;
				}
				_selfBegin[key] = cd.BeginTimeMs;
				long startAt = now - (srv - cd.BeginTimeMs);
				int charges = Math.Max(1, img.Value.ChargeCount);
				if (u.Left.Count >= charges)
				{
					u.Left.RemoveAt(0);
				}
				bool first = u.Left.Count == 0;
				u.Left.Add(cd.DurationMs);
				if (first)
				{
					if (startAt > now)
					{
						u.Hold = startAt;
					}
					else
					{
						u.Hold = 0L;
						u.Upd = startAt;
						Advance(u, now, sp);
					}
				}
			}
			// a cooldown the server no longer lists is over (reset or done)
			foreach (KeyValuePair<int, Use> kv in _selfUses)
			{
				if (!present.Contains(kv.Key))
				{
					kv.Value.Left.Clear();
				}
			}
		}
	}

	/// <summary>Teammates' shares: their real cooldowns replace the estimate for 15 s each time.</summary>
	private void DrainShared()
	{
		int guard = 0;
		while (guard++ < 50 && _share.TryReceive(out string msg))
		{
			try
			{
				using JsonDocument doc = JsonDocument.Parse(msg);
				JsonElement r = doc.RootElement;
				long u = r.GetProperty("u").GetInt64();
				if (!_party.Contains(u))
				{
					continue;
				}
				long sentSrv = r.GetProperty("s").GetInt64();
				double sp = r.GetProperty("p").GetDouble();
				long srv = _s.CombatSnapshot.ServerNowMs;
				long lag = Math.Clamp(srv - sentSrv, 0L, 60000L);
				long now = Now;
				bool was = IsShared(u);
				lock (_uses)
				{
					foreach (JsonElement it in r.GetProperty("i").EnumerateArray())
					{
						int k = it.GetProperty("k").GetInt32();
						Use su = new Use
						{
							Recharge = it.GetProperty("r").GetInt32(),
							Upd = now - lag,
							LastSeen = now
						};
						long hold = it.GetProperty("h").GetInt64();
						if (hold > lag)
						{
							su.Hold = now + (hold - lag);
							su.Upd = now;
						}
						foreach (JsonElement l in it.GetProperty("l").EnumerateArray())
						{
							su.Left.Add(l.GetDouble());
						}
						_uses[(u, k)] = su;
					}
					_speed[u] = Math.Clamp(sp, 1.0, 100.0);
					_why[u] = "공유 받은 값";
					_sharedAt[u] = now;
				}
				if (!was)
				{
					Log(u, "쿨 공유 받기 시작");
				}
			}
			catch
			{
			}
		}
	}

	/// <summary>Seconds to the next charge at the current speed (0 = ready), ring fraction left, charges ready.</summary>
	private (float secs, float frac, int ready) State(long ent, ImagineInfo i)
	{
		int charges = Math.Max(1, i.ChargeCount);
		int recharge = Recharge(ent, i);
		long now = Now;
		lock (_uses)
		{
			if (!_uses.TryGetValue((ent, i.SkillId), out Use? u))
			{
				return (0, 0f, charges);
			}
			double sp = SpeedOf(ent);
			Advance(u, now, sp);
			if (u.Recharge > 0)
			{
				recharge = u.Recharge;
			}
			if (u.Left.Count == 0 || recharge <= 0)
			{
				return (0, 0f, charges);
			}
			double left = u.Left[0];
			long hold = Math.Max(0L, u.Hold - now);
			// shown time counts down faster while accelerated instead of jumping (user 12-08)
			return ((float)((left + hold) / 1000.0), Math.Clamp((float)(left / recharge), 0f, 1f), Math.Max(0, charges - u.Left.Count));
		}
	}

	// ------------------------------------------------------------------ window

	/// <summary>Builds (again) the circle window; element sizes are fixed at build.</summary>
	public void Rebuild()
	{
		(int, int, int) want = (Size, Gap, Space);
		if (_win != null && _built == want)
		{
			return;
		}
		try
		{
			_win?.Remove();
		}
		catch
		{
		}
		_win = null;
		_built = want;
		int size = Size;
		int gap = Gap;
		int space = Space;
		HudElement[] rows = new HudElement[MaxRows];
		for (int r = 0; r < MaxRows; r++)
		{
			HudElement a = Circle(r, 0, size);
			HudElement b = Circle(r, 1, size);
			rows[r] = new LayerStackElement(new SpacerElement(size * 2 + space, gap), new StackLayer(a)
			{
				Rect = new LayerRect
				{
					Left = 0f,
					Top = (gap - size) / 2f,
					Width = size,
					Height = size
				}
			}, new StackLayer(b)
			{
				Rect = new LayerRect
				{
					Left = size + space,
					Top = (gap - size) / 2f,
					Width = size,
					Height = size
				}
			});
		}
		HudElement root = new ColumnElement(rows, 0f);
		float ch = (_s.Framework.CanvasHeight > 1) ? ((float)_s.Framework.CanvasHeight) : 1080f;
		try
		{
			_win = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.allyimagine", "아군 이매진", new WindowRect(40f, ch * 0.3f, size * 2 + space + 8f, 0f), WindowCategory.HUD, WindowPanelStyle.Borderless)
			{
				StartVisible = true,
				Draggable = true,
				EditModeDragOnly = true,
				AutoSizeWidth = true,
				ShouldRender = () => On && _gate() && (_s.Windows.IsLayoutEditing || _members.Any((Member m) => !m.Self && m.Near))
			}, root));
		}
		catch (Exception ex)
		{
			_s.Log.Warning("[종합툴] 아군 이매진 창 실패: " + ex.Message);
		}
	}

	/// <summary>The breakthrough digit, small, bottom right; four black copies shifted by a pixel make its outline.</summary>
	private static StackLayer TierLayer(Func<string> text, Func<bool> has, int size, float dx, float dy, bool black)
	{
		ColorRgba c = black ? new ColorRgba(0f, 0f, 0f, 1f) : new ColorRgba(1f, 0.88f, 0.2f, 1f);
		float w = size * 0.45f;
		float h = size * 0.44f;
		return new StackLayer(new TextElement(text, () => c, Emphasis: true, w, TextAlign.Right, Shadow: false, Math.Max(10, (int)(size * 0.32f)), 1, NoWrap: true)
		{
			Bold = true
		})
		{
			Visible = has,
			Rect = new LayerRect
			{
				Right = -dx,
				Bottom = -dy,
				Width = w,
				Height = h
			}
		};
	}

	private HudElement Circle(int row, int k, int size)
	{
		int idx = row * 2 + k;
		float t = RingArt.Thickness(size);
		int inset = (int)MathF.Ceiling(t + 2f);
		int iconPx = Math.Max(8, size - 2 * inset);
		ImagineInfo? Img()
		{
			Member? m = RowMember(row);
			if (m == null || !m.Near || k >= m.Imagines.Count)
			{
				return null;
			}
			return m.Imagines[k];
		}
		bool Has()
		{
			return Img().HasValue;
		}
		string Tier()
		{
			Member? m = RowMember(row);
			if (m == null || !m.Near || k >= m.Tiers.Count || m.Tiers[k] < 0)
			{
				return "";
			}
			return m.Tiers[k].ToString(CultureInfo.InvariantCulture);
		}
		bool Editing()
		{
			return _s.Windows.IsLayoutEditing;
		}
		(float secs, float frac, int ready) St()
		{
			ImagineInfo? i = Img();
			Member? m = RowMember(row);
			if (!i.HasValue || m == null)
			{
				return (0, 0f, 0);
			}
			return State(m.Ent, i.Value);
		}
		HudElement tex = new GameTextureElement(delegate
		{
			ImagineInfo? i = Img();
			return i.HasValue ? _s.GameAssets.LoadImagineIcon(i.Value.SkillId, out _uv[idx]) : null;
		}, iconPx, iconPx, () => _uv[idx])
		{
			CornerRadius = iconPx / 2,
			Fill = true
		};
		ColorRgba blue = new ColorRgba(0.31f, 0.76f, 0.97f, 1f);
		return new LayerStackElement(new SpacerElement(size, size), new StackLayer(tex)
		{
			Visible = Has,
			Rect = new LayerRect
			{
				Left = inset,
				Top = inset,
				Width = iconPx,
				Height = iconPx
			}
		}, new StackLayer(new ImageElement(() => RingArt.Disc(iconPx), iconPx, iconPx)
		{
			// icon goes darker while a charge is coming back (user 12-08)
			Tint = () => new ColorRgba(0f, 0f, 0f, 0.5f)
		})
		{
			Visible = () => Has() && St().secs > 0,
			Rect = new LayerRect
			{
				Left = inset,
				Top = inset,
				Width = iconPx,
				Height = iconPx
			}
		}, new StackLayer(new ImageElement(() => RingArt.Get(size, outer: true, 1f), size, size)
		{
			// dark full ring under the gauge; also marks the slot while moving the window in layout edit
			Tint = () => new ColorRgba(0f, 0f, 0f, 0.55f)
		})
		{
			Visible = () => Has() || Editing(),
			Rect = new LayerRect
			{
				Left = 0f,
				Top = 0f,
				Width = size,
				Height = size
			}
		}, new StackLayer(new ImageElement(() => RingArt.Get(size, outer: true, St().frac), size, size)
		{
			Live = true,
			Tint = () => blue
		})
		{
			Visible = () => Has() && St().secs > 0,
			Rect = new LayerRect
			{
				Left = 0f,
				Top = 0f,
				Width = size,
				Height = size
			}
		}, new StackLayer(new TextElement(() => (St().secs > 0f) ? St().secs.ToString("0.0", CultureInfo.InvariantCulture) : "", () => new ColorRgba(1f, 1f, 1f, 1f), Emphasis: true, size, TextAlign.Center, Shadow: true, Math.Max(12, (int)(size * 0.44f)), 1, NoWrap: true)
		{
			Bold = true
		})
		{
			Visible = Has,
			Center = true
		}, new StackLayer(new TextElement(delegate
		{
			ImagineInfo? i = Img();
			return (i.HasValue && i.Value.ChargeCount > 1) ? St().ready.ToString(CultureInfo.InvariantCulture) : "";
		}, () => new ColorRgba(1f, 1f, 1f, 1f), Emphasis: true, size * 0.6f, TextAlign.Left, Shadow: true, Math.Max(10, (int)(size * 0.34f)), 1, NoWrap: true)
		{
			Bold = true
		})
		{
			Visible = Has,
			Rect = new LayerRect
			{
				Left = 0f,
				Bottom = 0f,
				Width = size * 0.6f,
				Height = size * 0.44f
			}
		}, TierLayer(Tier, Has, size, -1f, 0f, black: true), TierLayer(Tier, Has, size, 1f, 0f, black: true), TierLayer(Tier, Has, size, 0f, -1f, black: true), TierLayer(Tier, Has, size, 0f, 1f, black: true), TierLayer(Tier, Has, size, 0f, 0f, black: false));
	}

	// ------------------------------------------------------------------ editor text

	/// <summary>Short status for the editor tab: who is in which row and what is seen.</summary>
	public string Report()
	{
		StringBuilder sb = new StringBuilder();
		sb.AppendLine("사용 번호(attr 111) 후킹: " + ((_uuidHook == 1) ? "작동 중" : ((_uuidHook == 0) ? "없음" : ("실패 " + _uuidHook.ToString(CultureInfo.InvariantCulture)))) + " · 서버 시작 시각 씀 " + _beginUsed.ToString(CultureInfo.InvariantCulture) + " / 못 씀 " + _beginMiss.ToString(CultureInfo.InvariantCulture) + ((_beginLastLag >= 0) ? (" (마지막 " + (_beginLastLag / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + "초 전)") : ""));
		sb.AppendLine("사용 감지: " + (_hookOk ? ("서버 스킬 번호 " + _hookStatus + " (잡음 " + _hookHits.ToString(CultureInfo.InvariantCulture) + " / 파티 밖 " + _hookMiss.ToString(CultureInfo.InvariantCulture) + ")") : ("전투 기록 (후킹 " + _hookStatus + ")")) + ((_luaStatus.Length > 0) ? ("  " + _luaStatus) : ""));
		sb.AppendLine("쿨 공유: " + (ShareOn ? (_share.Status + " · 보냄 " + _share.Sent.ToString(CultureInfo.InvariantCulture) + " / 받음 " + _share.Received.ToString(CultureInfo.InvariantCulture)) : "꺼짐"));
		sb.AppendLine("내 쿨 가속: " + (_myAcc / 100.0).ToString("0.#", CultureInfo.InvariantCulture) + "% (가속 버프 받은 파티원에게 이 값 적용)");
		int row = 0;
		foreach (Member m in _members)
		{
			row++;
			sb.Append(row.ToString(CultureInfo.InvariantCulture) + "줄  " + m.Name);
			if (m.Self)
			{
				sb.AppendLine("  (나, 빈 줄)");
				continue;
			}
			if (!m.Near)
			{
				sb.AppendLine("  · 근처 아님");
				continue;
			}
			sb.AppendLine("  · " + string.Join(", ", m.Imagines.Select(delegate(ImagineInfo i)
			{
				(float secs, float _, int ready) st = State(m.Ent, i);
				int ti = m.Imagines.IndexOf(i);
				int tab = TableMs(i) / 1000;
				int cut = Recharge(m.Ent, i) / 1000;
				string s = i.Name + ((ti >= 0 && ti < m.Tiers.Count) ? (" [" + m.Tiers[ti].ToString(CultureInfo.InvariantCulture) + "돌]") : "") + " 쿨 " + cut.ToString(CultureInfo.InvariantCulture) + "초" + ((cut != tab) ? ("(표 " + tab.ToString(CultureInfo.InvariantCulture) + ")") : "") + ((st.secs > 0) ? (" · 남음 " + st.secs.ToString("0.0", CultureInfo.InvariantCulture) + "초") : " · 준비");
				return (i.ChargeCount > 1) ? (s + " (" + st.ready.ToString(CultureInfo.InvariantCulture) + "/" + i.ChargeCount.ToString(CultureInfo.InvariantCulture) + ")") : s;
			})));
			string why;
			double spd;
			lock (_uses)
			{
				spd = SpeedOf(m.Ent);
				why = _why.TryGetValue(m.Ent, out string? w) ? w : "";
			}
			if (IsShared(m.Ent))
			{
				sb.AppendLine("    공유 받는 중 (그 사람 종합툴의 실제 쿨)");
			}
			if (spd > 1.0)
			{
				sb.AppendLine("    쿨 속도 ×" + spd.ToString("0.##", CultureInfo.InvariantCulture) + " (" + why + ")");
			}
			lock (_signs)
			{
				if (_signs.TryGetValue(m.Ent, out List<string>? sl) && sl.Count > 0)
				{
					sb.AppendLine("    최근 잡힌 번호: " + string.Join(" ", sl));
				}
			}
		}
		if (row == 0)
		{
			sb.AppendLine("파티원 없음");
		}
		return sb.ToString();
	}
}
