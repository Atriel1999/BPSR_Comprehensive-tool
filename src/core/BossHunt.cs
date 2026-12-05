using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

// 보스 사냥: 도감 엘리트·보스 하나를 골라 채널을 돌며 잡기
// 이동 = 좌표형 깃발(채팅 좌표 공유와 같은 형식)에 LineId 를 넣어 길찾기 → 맵+채널 한 번에
// 자동전투 = mainui_vm.GotoMainUIFunc(102501) (켜기/끄기 전환), 상태는 GameApi.AutoBattle()
// 파티원 살리기 = 엘리트타겟에서 옮겨 옴 (사냥 중에만, F 키라 게임 창이 앞이어야 함)
internal sealed class BossHunt : IDisposable
{
	private sealed class Target
	{
		public int MonsterId;
		public int Type; // 2 엘리트, 3 보스
		public int Scene;
		public long Uid;
		public float X, Y, Z;
		public string Name = "";
		public string Map = "";
		public bool IsBoss => Type == 3;
	}

	private readonly IPluginServices _s;
	private readonly Func<string, string> L;
	private readonly GameApi _api;
	private IWindowControl? _win;

	private List<Target> _all = new List<Target>();
	private List<int> _maps = new List<int>();
	private int _mapSel;
	private int _tgtSel;
	private string _loadErr = "";

	private string _startInput = "1";
	private string _countInput = "1";
	private bool _armed;
	private long _armedAt;

	// 진행 상태: "" 대기, go 이동, look 찾는 중, fight 전투, chestgo 상자로, chestopen 상자 열기, manual 수동 이동 대기
	private string _st = "";
	private Target? _t;
	private int _goal;
	private int _kills;
	private int _startLine;
	private int _line;          // 이번에 가려는 채널
	private int _curLine;       // 실제 채널
	private int _maxLine;
	private readonly HashSet<int> _visited = new HashSet<int>();
	private long _stAt;
	private bool _switchTried;
	private int _sceneBefore;
	private int _lineBefore;
	private long _nextPoll;
	private bool _navSeen;
	private bool _linesAsked;
	private long _linesAskedAt;

	// 전투
	private long _mobUuid;
	private long _mobLostAt;
	private float _lx, _ly, _lz;
	private bool _autoByMe;
	private long _nextChase;
	private long _fightAt;

	// 탈것 내리기 (자동 이동은 항상 탈것을 탐. 탄 채로는 자동전투가 안 됨)
	private long _rideCheckAt;
	private long _rideOffAt;
	private int _dmTries;
	private string _prepText = "";
	private HashSet<long> _interBefore = new HashSet<long>();

	// 상자
	private long _chestUuid;
	private float _cx, _cy, _cz;
	private int _chestClicks;
	private long _chestClickAt;

	private string _status = "";
	private readonly List<string> _log = new List<string>();
	private readonly List<Mob> _scan = new List<Mob>();

	// 파티원 살리기 (엘리트타겟에서 옮김)
	private bool _reviveOn = true;

	// 열쇠 사용 (기본 켜짐). 끄면 상자 단계를 건너뜀
	private bool _useKey = true;
	private long _reviveChar;
	private int _revivePhase;
	private long _revivePressedAt;
	private long _reviveArrivedAt;
	private int _revivePressCount;
	private float _reviveBest = float.MaxValue;
	private long _reviveBestAt;
	private readonly Dictionary<long, long> _reviveSkipUntil = new Dictionary<long, long>();
	private string _reviveState = "";
	private long _nextReviveScan;
	private long _keyUpAt;

	private const float ScanRange = 80f;
	private const long LookMs = 5000L;
	private const long LostMs = 3000L;
	private const long TravelMs = 240000L;
	private const long FightMaxMs = 900000L;

	public bool Running => _st != "";

	private const string HelperLua = @"
local function S(v) local ok, s = pcall(tostring, v); return ok and s or ('<' .. type(v) .. '>') end
local function C(s) return (S(s):gsub('[,;|]', ' ')) end
rawset(_G, '__bh_list', function()
  local ok, e = pcall(function()
    local TM = Z.TableMgr
    local HL, MT, ST = TM.GetTable('MonsterHuntListTableMgr'), TM.GetTable('MonsterTableMgr'), TM.GetTable('SceneTableMgr')
    local vm = Z.VMMgr.GetVM('map')
    local o = {}
    for id in pairs(HL.GetDatas()) do
      pcall(function()
        local r = HL.GetRow(id, true)
        if r and (r.Type == 2 or r.Type == 3) then
          local q = r.QuickJumpParam
          local sid, uid = q[1], q[3]
          local mn, sn = '', ''
          pcall(function() mn = MT.GetRow(r.MonsterId, true).Name end)
          pcall(function() sn = ST.GetRow(sid, true).Name end)
          local x, y, z = 0, 0, 0
          pcall(function() local g = vm.GetGlobalInfo(sid, Z.GoalPosType.Monster, uid); local p = g.Position; x, y, z = p[1], p[2], p[3] end)
          o[#o + 1] = string.format('%d,%d,%d,%d,%.2f,%.2f,%.2f,%s,%s', r.MonsterId, r.Type, sid, uid, x, y, z, C(mn), C(sn))
        end
      end)
    end
    rawset(_G, '__bh_out', table.concat(o, ';'))
  end)
  if not ok then rawset(_G, '__bh_out', 'err ' .. S(e)) end
end)
rawset(_G, '__bh_goline', function(sid, x, y, z, line, name)
  local ok, e = pcall(function()
    local flag = { Type = 0, TypeId = 303, Pos = Vector3.New(x, y, z), Name = name, Layer = 0, Uid = 1, FlagType = 6,
      Id = 5368709121, LineId = line, IconPath = 'ui/atlas/map/map_dynamic_icon' }
    -- 같은 맵 채널 변경은 SceneGuid 가 있어야 됨 (채팅 좌표 링크와 같게). 지금 맵 채널 목록에서 찾음
    pcall(function()
      if Z.StageMgr.GetCurrentSceneId() == sid then
        for _, e in ipairs(Z.DataMgr.Get('sceneline_data').LineDataList or {}) do
          if e.lineId == line then flag.SceneGuid = e.sceneGuid break end
        end
      end
    end)
    rawset(_G, '__bh_g', flag.SceneGuid and 'guid' or 'noguid')
    Z.VMMgr.GetVM('map').SetMapTraceByFlagData(6, sid, flag)
    Z.VMMgr.GetVM('path_finding'):StartPathFindingByFlagData(sid, flag)
  end)
  rawset(_G, '__bh_out', ok and ('ok ' .. S(rawget(_G, '__bh_g'))) or ('err ' .. S(e)))
end)
rawset(_G, '__bh_gohere', function(sid, x, y, z)
  local ok, e = pcall(function()
    local info = Panda.ZGame.GoalPosInfo.New(E.GoalGuideSource.PositionShare, sid, -1, Z.GoalPosType.Position, Vector3.New(x, y, z))
    Z.VMMgr.GetVM('path_finding'):StartPathFindingByGoalPosInfo(info)
  end)
  rawset(_G, '__bh_out', ok and 'ok' or ('err ' .. S(e)))
end)
rawset(_G, '__bh_stopnav', function() pcall(function() Z.ZPathFindingMgr:StopPathFinding(false) end) end)
rawset(_G, '__bh_poll', function()
  local sid, pf, line, mx = 0, false, 0, 0
  pcall(function() sid = Z.StageMgr.GetCurrentSceneId() end)
  pcall(function() pf = Z.ZPathFindingMgr.IsPathFinding and true or false end)
  pcall(function()
    local d = Z.DataMgr.Get('sceneline_data')
    line = d.PlayerLineId or 0
    local mine, m = false, 0
    for _, e in ipairs(d.LineDataList or {}) do
      if e.sceneGuid == d.PlayerSceneGuid then mine = true end
      if (e.lineId or 0) > m then m = e.lineId end
    end
    if mine then mx = m end
  end)
  rawset(_G, '__bh_out', S(sid) .. '|' .. S(pf) .. '|' .. S(line) .. '|' .. S(mx))
end)
rawset(_G, '__bh_lines', function()
  local vm = Z.VMMgr.GetVM('sceneline')
  Z.CoroUtil.create_coro_xpcall(function() pcall(vm.AsyncReqSceneLineInfo) end)()
  rawset(_G, '__bh_out', 'ok')
end)
rawset(_G, '__bh_switch', function(line)
  local vm = Z.VMMgr.GetVM('sceneline')
  Z.CoroUtil.create_coro_xpcall(function() pcall(vm.AsyncReqSwitchSceneLineByLineId, line) end)()
  rawset(_G, '__bh_out', 'ok')
end)
-- Channel switch exactly like the game's channel window, but keep the server error code:
-- 0 ok, 6357 channel full, 6358 retry later (cooldown). Verified 12-03.
rawset(_G, '__bh_sw', function(line)
  rawset(_G, '__bh_swres', 'wait')
  local vm = Z.VMMgr.GetVM('sceneline')
  local wp = nil
  local i = 1
  while true do
    local n, v = debug.getupvalue(vm.AsyncReqSwitchSceneLineByLineId, i)
    if not n then break end
    if n == 'worldProxy' then wp = v end
    i = i + 1
  end
  if not wp then rawset(_G, '__bh_swres', 'nowp') rawset(_G, '__bh_out', 'nowp') return end
  -- sceneline_data's cancel source gets cancelled on map change (ZCancelException), so use a never-cancel token
  Z.CoroUtil.create_coro_xpcall(function()
    local ok, r = pcall(wp.ReqSwitchSceneLine, { lineId = line }, ZUtil.ZCancelSource.NeverCancelToken)
    rawset(_G, '__bh_swres', ok and S(r) or ('err ' .. S(r)))
  end)()
  rawset(_G, '__bh_out', 'ok')
end)
rawset(_G, '__bh_swget', function() rawset(_G, '__bh_out', S(rawget(_G, '__bh_swres') or '')) end)
-- Loot chest confirm window (explore_monster_deplete_popup): 'none' or 'uuid|templateId|itemId|enough'
rawset(_G, '__bh_deplete', function()
  local V = Z.UIMgr.viewsDict_.explore_monster_deplete_popup
  if type(V) ~= 'table' or not V.IsVisible then rawset(_G, '__bh_out', 'none') return end
  rawset(_G, '__bh_out', S(V.uuid_) .. '|' .. S(V.templateId_) .. '|' .. S(V.itemId_) .. '|' .. S(V.itemIsEnough_))
end)
-- Same as the window's confirm button (decompiled): SendInteractionInfo(uuid, templateId) then close
rawset(_G, '__bh_open', function()
  local V = Z.UIMgr.viewsDict_.explore_monster_deplete_popup
  local ok, e = pcall(function()
    if V.itemIsEnough_ == false then error('nokey') end
    Z.InteractionMgr:SendInteractionInfo(V.uuid_, V.templateId_)
  end)
  pcall(function() V.exploreMonsterVM_:CloseExploreMonsterDepleteWindow() end)
  rawset(_G, '__bh_out', ok and 'ok' or ('err ' .. S(e)))
end)
rawset(_G, '__bh_riding', function()
  local e = Z.EntityMgr.PlayerEnt
  local id, isr = 0, false
  pcall(function() id = e:GetLuaRidingId() or 0 end)
  pcall(function() isr = e:IsRiding() and true or false end)
  rawset(_G, '__bh_out', ((tonumber(id) or 0) > 0 or isr) and '1' or '0')
end)
rawset(_G, '__bh_dismount', function()
  local ok, r = pcall(function() return Z.VMMgr.GetVM('vehicle').StopRide() end)
  rawset(_G, '__bh_out', ok and ('ok ' .. S(r)) or ('err ' .. S(r)))
end)
rawset(_G, '__bh_inter', function()
  local o = {}
  pcall(function()
    for i, d in ipairs(Z.DataMgr.Get('interaction_data'):GetData()) do o[#o + 1] = i .. ':' .. S(d.uuid_) .. ':' .. S(d.templateId_) end
  end)
  rawset(_G, '__bh_out', table.concat(o, ';'))
end)
rawset(_G, '__bh_click', function(idx)
  local ok, e = pcall(function() Z.VMMgr.GetVM('interaction').OnPointClickListener(idx) end)
  rawset(_G, '__bh_out', ok and 'ok' or ('err ' .. S(e)))
end)
rawset(_G, '__bh_keys', function()
  local v = Z.VMMgr.GetVM('items')
  local b, e = -1, -1
  pcall(function() b = v.GetItemTotalCount(1070004) end)
  pcall(function() e = v.GetItemTotalCount(1070003) end)
  rawset(_G, '__bh_out', S(b) .. '|' .. S(e))
end)";

	public BossHunt(IPluginServices s, Func<string, string> l, GameApi api)
	{
		_s = s;
		L = l;
		_api = api;
	}

	public void Init()
	{
		Build();
	}

	public void Open()
	{
		try
		{
			// Names come from game tables in the game language: reload when the language changed (scene 9 name differs).
			string probe = LangProbe();
			if (_all.Count == 0 || (!Running && probe != _listProbe))
			{
				LoadList();
				_listProbe = probe;
			}
			_win?.SetVisible(visible: true);
			_win?.BringToFront();
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		Stop("");
		try
		{
			_win?.Remove();
		}
		catch
		{
		}
	}

	public string CardStatus()
	{
		if (!Running)
		{
			return L("대기");
		}
		return F("{0} · {1}/{2}마리 · {3}채널", _t?.Name ?? "", _kills, _goal, _curLine);
	}

	private string F(string ko, params object[] a)
	{
		try
		{
			return string.Format(CultureInfo.InvariantCulture, L(ko), a);
		}
		catch
		{
			return ko;
		}
	}

	private static string D(float v)
	{
		return v.ToString("0.###", CultureInfo.InvariantCulture);
	}

	// Short user-facing line for the window (time + simple text, last 5 kept)
	private void U(string s)
	{
		_log.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + s);
		while (_log.Count > 5)
		{
			_log.RemoveAt(0);
		}
		Log("[화면] " + s);
	}

	private void Log(string s)
	{
		try
		{
			_s.Log.Info("[Toolkit] 보스 사냥: " + s);
		}
		catch
		{
		}
	}

	private string Call(string chunk)
	{
		if (!_s.Lua.Ready)
		{
			return "err Lua 준비 안 됨";
		}
		_s.Lua.DoString("rawset(_G,'__bh_out','') if rawget(_G,'__bh_click') == nil then rawset(_G,'__bh_out','nohelper') end");
		if ((_s.Lua.ReadGlobalString("__bh_out") ?? "") == "nohelper")
		{
			_s.Lua.DoString(HelperLua);
		}
		_s.Lua.DoString("rawset(_G,'__bh_out','') " + chunk);
		return _s.Lua.ReadGlobalString("__bh_out") ?? "";
	}

	private static string Q(string s)
	{
		return "'" + s.Replace("\\", "").Replace("'", "") + "'";
	}

	private string _listProbe = "";

	private string LangProbe()
	{
		return Call("pcall(function() rawset(_G,'__bh_out', tostring(Z.TableMgr.GetTable('SceneTableMgr').GetRow(9, true).Name)) end)");
	}

	// ── 목록 ──
	private void LoadList()
	{
		string text = Call("__bh_list()");
		if (text.StartsWith("err") || text.Length == 0)
		{
			_loadErr = L("도감 목록을 못 읽었어요: ") + (text.Length > 3 ? text.Substring(3).Trim() : L("비어 있음"));
			return;
		}
		List<Target> list = new List<Target>();
		foreach (string row in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] p = row.Split(',');
			if (p.Length < 9)
			{
				continue;
			}
			Target t = new Target();
			if (int.TryParse(p[0], out t.MonsterId) && int.TryParse(p[1], out t.Type) && int.TryParse(p[2], out t.Scene) && long.TryParse(p[3], out t.Uid))
			{
				float.TryParse(p[4], NumberStyles.Float, CultureInfo.InvariantCulture, out t.X);
				float.TryParse(p[5], NumberStyles.Float, CultureInfo.InvariantCulture, out t.Y);
				float.TryParse(p[6], NumberStyles.Float, CultureInfo.InvariantCulture, out t.Z);
				t.Name = p[7].Trim();
				t.Map = p[8].Trim();
				list.Add(t);
			}
		}
		list.Sort((a, b) => (a.Scene != b.Scene) ? a.Scene.CompareTo(b.Scene) : ((a.Type != b.Type) ? b.Type.CompareTo(a.Type) : a.MonsterId.CompareTo(b.MonsterId)));
		_all = list;
		_maps = list.Select((Target t) => t.Scene).Distinct().ToList();
		_loadErr = (list.Count == 0) ? L("도감 목록이 비어 있어요") : "";
		_mapSel = Math.Min(_mapSel, Math.Max(0, _maps.Count - 1));
		_tgtSel = 0;
		ApplyDefaultStart();
		Log(F("도감 목록 {0}마리 ({1}개 맵)", list.Count, _maps.Count));
	}

	private List<Target> InMap()
	{
		if (_mapSel < 0 || _mapSel >= _maps.Count)
		{
			return new List<Target>();
		}
		int sc = _maps[_mapSel];
		return _all.Where((Target t) => t.Scene == sc).ToList();
	}

	private Target? Selected
	{
		get
		{
			List<Target> l = InMap();
			return (_tgtSel >= 0 && _tgtSel < l.Count) ? l[_tgtSel] : null;
		}
	}

	private void ApplyDefaultStart()
	{
		Target? t = Selected;
		_startInput = (t != null && t.Scene == 10) ? "30" : "1";
	}

	private string MapName(int i)
	{
		if (i < 0 || i >= _maps.Count)
		{
			return "";
		}
		int sc = _maps[i];
		Target? t = _all.FirstOrDefault((Target x) => x.Scene == sc);
		return (t?.Map ?? sc.ToString()) + " (" + sc + ")";
	}

	private string TargetName(Target t)
	{
		return (t.IsBoss ? L("[보스] ") : L("[엘리트] ")) + t.Name;
	}

	// ── 시작/중지 ──
	private bool CanStart(out string why)
	{
		why = "";
		if (Selected == null)
		{
			why = (_loadErr != "") ? _loadErr : L("대상을 고르세요");
			return false;
		}
		if (!int.TryParse(_startInput.Trim(), out var a) || a < 1)
		{
			why = L("시작 채널: 1 이상 숫자");
			return false;
		}
		if (!int.TryParse(_countInput.Trim(), out var c) || c < 1)
		{
			why = L("마릿수: 1 이상 숫자");
			return false;
		}
		return true;
	}

	private void OnStartClick()
	{
		if (Running)
		{
			Stop(L("직접 중지"));
			return;
		}
		if (!CanStart(out var _))
		{
			return;
		}
		long now = Environment.TickCount64;
		if (!_armed || now - _armedAt > 5000)
		{
			_armed = true;
			_armedAt = now;
			return;
		}
		_armed = false;
		_t = Selected;
		int.TryParse(_startInput.Trim(), out _startLine);
		int.TryParse(_countInput.Trim(), out _goal);
		_kills = 0;
		_autoTries = 0;
		_lastSwAt = 0L;
		_maxLine = 0;
		_curLine = 0;
		_visited.Clear();
		_line = _startLine;
		_linesAsked = false;
		Log(F("시작: {0} · {1} · {2}채널부터 {3}마리", _t!.Map, TargetName(_t), _startLine, _goal));
		U(F("시작 · {0} {1}마리", _t!.Name, _goal));
		Go(_line);
	}

	private void Stop(string why)
	{
		bool was = Running;
		_st = "";
		_armed = false;
		EndRevive("");
		if (_keyUpAt != 0L)
		{
			Keys.Up();
			_keyUpAt = 0L;
		}
		if (was)
		{
			try
			{
				Call("__bh_stopnav()");
			}
			catch
			{
			}
			AutoOff();
		}
		if (why != "")
		{
			_status = why;
			U(L("멈춤 · ") + why);
		}
	}

	private void Finish(string why)
	{
		Stop("");
		_status = why;
		U(why);
		try
		{
			_s.Notifications.Notify(L("보스 사냥: ") + why, NotificationKind.Success, 3f);
		}
		catch
		{
		}
	}

	// ── 자동전투 ──
	private void AutoOn()
	{
		int a = _api.AutoBattle();
		if (a == 1)
		{
			return;
		}
		// 방금 눌렀으면 상태가 바뀔 때까지 3초 기다림 (두 번 눌러 꺼지는 것 방지)
		if (Environment.TickCount64 - _autoAt < 3000)
		{
			return;
		}
		if (a == 0 || !_autoByMe)
		{
			_api.PressAutoBattle();
			_autoByMe = true;
			_autoAt = Environment.TickCount64;
			Log(L("자동전투 켬 (H)"));
		}
	}

	private long _autoAt;
	private long _autoOffAt;

	private void AutoOff()
	{
		int a = _api.AutoBattle();
		if (a == 1 && Environment.TickCount64 - _autoOffAt > 3000)
		{
			_autoOffAt = Environment.TickCount64;
			Log(L("자동전투 끔: ") + _api.PressAutoBattle());
			_autoAt = Environment.TickCount64;
		}
		_autoByMe = false;
	}

	// ── 이동 ──
	private void Go(int line)
	{
		Target t = _t!;
		_line = line;
		_retargeted = false;
		var (s0, _, l0, _) = Poll();
		_sceneBefore = s0;
		_lineBefore = l0;
		AutoOff();
		if (s0 == t.Scene && l0 > 0)
		{
			// Same map: switch channel with the game's request (flag path does not switch here)
			_navSeen = false;
			if (l0 == line)
			{
				GoHere(Environment.TickCount64);
				return;
			}
			SwitchReq(line, Environment.TickCount64);
			return;
		}
		string r = Call(string.Format(CultureInfo.InvariantCulture, "__bh_goline({0},{1},{2},{3},{4},{5})", t.Scene, D(t.X), D(t.Y), D(t.Z), line, Q(t.Name)));
		if (r.StartsWith("err"))
		{
			Stop(L("이동 시작 오류: ") + r.Substring(3).Trim());
			return;
		}
		if (s0 == t.Scene)
		{
			Log(F("{0}채널로 이동 요청 ({1})", line, r));
		}
		_st = "go";
		_stAt = Environment.TickCount64;
		_navSeen = false;
		_switchTried = false;
		_status = F("{0}채널로 이동 중", line);
		U(L("이동 중"));
	}

	// Walk to the target in the current channel
	private void GoHere(long now)
	{
		Target t = _t!;
		Call(string.Format(CultureInfo.InvariantCulture, "__bh_gohere({0},{1},{2},{3})", t.Scene, D(t.X), D(t.Y), D(t.Z)));
		var (s1, _, l1, _) = Poll();
		_sceneBefore = s1;
		_lineBefore = l1;
		_line = l1;
		_st = "go";
		_stAt = now;
		_navSeen = false;
		_status = F("{0}채널 · {1}(으)로 이동 중", l1, t.Name);
		U(F("{0}채널 · 보스 위치로 이동 중", l1));
	}

	// One channel request per 10s (the game answers 6358 when too fast)
	private bool _retargeted;
	private int _swFromLine;
	private long _lastSwAt;
	private long _swSeenAt;

	private void SwitchReq(int line, long now)
	{
		_line = line;
		long wait = 10000 - (now - _lastSwAt);
		if (_lastSwAt != 0L && wait > 0)
		{
			_st = "swwait";
			_stAt = now;
			_status = F("{0}채널 변경 대기 ({1}초)", line, (wait + 999) / 1000);
			return;
		}
		_lastSwAt = now;
		_swFromLine = Poll().line;
		string r = Call("__bh_sw(" + line + ")");
		_st = "switch";
		_stAt = now;
		_swSeenAt = 0L;
		_status = F("{0}채널로 변경 요청", line);
		U(F("{0}채널로 변경", line));
		if (r != "ok")
		{
			Log(F("{0}채널 변경 요청 실패: {1}", line, r));
		}
	}

	private bool MyPos(out float x, out float y, out float z)
	{
		return _api.TryMyModelPos(out x, out y, out z);
	}

	private float HDist(float x, float z)
	{
		if (!MyPos(out var mx, out var _, out var mz))
		{
			return -1f;
		}
		return (float)Math.Sqrt((x - mx) * (x - mx) + (z - mz) * (z - mz));
	}

	private (int sid, bool pf, int line, int max) Poll()
	{
		string r = Call("__bh_poll()");
		string[] p = r.Split('|');
		int sid = 0, line = 0, mx = 0;
		bool pf = false;
		if (p.Length >= 4)
		{
			int.TryParse(p[0], out sid);
			pf = p[1] == "true";
			int.TryParse(p[2], out line);
			int.TryParse(p[3], out mx);
		}
		return (sid, pf, line, mx);
	}

	private void NextChannel()
	{
		Target t = _t!;
		if (_kills >= _goal)
		{
			Finish(F("완료: {0} {1}마리", t.Name, _kills));
			return;
		}
		int cur = (_curLine > 0) ? _curLine : _line;
		_visited.Add(cur);
		int max = (_maxLine > 0) ? _maxLine : 999;
		int next = cur + 1;
		if (t.IsBoss)
		{
			while (next <= max && _visited.Contains(next))
			{
				next++;
			}
			if (next > max)
			{
				Finish(F("끝 채널까지 다 돌았어요 ({0}마리)", _kills));
				return;
			}
		}
		else if (next > max)
		{
			next = _startLine;
			Log(F("끝 채널({0}) → {1}채널로 돌아감", max, next));
		}
		Go(next);
	}

	// ── 진행 (250ms 마다) ──
	public void Tick()
	{
		if (_armed && Environment.TickCount64 - _armedAt > 5000)
		{
			_armed = false;
		}
		if (!Running || !_s.Lua.Ready)
		{
			return;
		}
		long now = Environment.TickCount64;
		if (now < _nextPoll)
		{
			return;
		}
		_nextPoll = now + 500;
		try
		{
			Step(now);
		}
		catch (Exception ex)
		{
			Stop(L("오류: ") + ex.Message);
		}
	}

	private void Step(long now)
	{
		Target t = _t!;
		var (sid, pf, line, mx) = Poll();
		if (sid == t.Scene)
		{
			if (mx > 0)
			{
				_maxLine = mx;
			}
			// Serial: never ask for the channel list while a channel switch is pending
			// (both requests share the game's cancel source; one cancelled the other).
			bool switching = _st == "switch" || _st == "swwait" || _st == "swdone";
			if (!switching && now - _lastSwAt > 3000 && (!_linesAsked || (mx == 0 && now - _linesAskedAt > 5000)))
			{
				_linesAsked = true;
				_linesAskedAt = now;
				Call("__bh_lines()");
			}
		}
		switch (_st)
		{
		case "swwait":
			if (now - _lastSwAt >= 10000)
			{
				SwitchReq(_line, now);
			}
			else
			{
				_status = F("{0}채널 변경 대기 ({1}초)", _line, (10000 - (now - _lastSwAt) + 999) / 1000);
			}
			return;
		case "switch":
		{
			string res = Call("__bh_swget()");
			if (res == "wait" || res == "")
			{
				if (now - _stAt > 15000)
				{
					Log(F("{0}채널: 응답 없음 → 다시 요청", _line));
					SwitchReq(_line, now);
				}
				return;
			}
			if (res == "0")
			{
				Log(F("{0}채널로 변경됨", _line));
				_st = "swdone";
				_stAt = now;
				return;
			}
			if (res == "6357")
			{
				U(F("{0}채널 가득 참 → 다음 채널", _line));
				_curLine = _line;
				NextChannel();
				return;
			}
			if (res == "6358")
			{
				Log(F("{0}채널: 잠시 후 다시 시도 → 10초 뒤 재요청", _line));
				SwitchReq(_line, now);
				return;
			}
			// Any other answer (e.g. ZCancelException): the switch may still have happened
			// (scene reload cancels the pending request). Check the real channel instead of skipping.
			Log(F("{0}채널 응답: {1} → 실제 채널 확인", _line, res));
			_st = "swdone";
			_stAt = now;
			return;
		}
		case "swdone":
			// wait until the game reports the new channel (wanted one, or any change from where we were), then 2s for loading
			if (sid == t.Scene && line > 0 && (line == _line || (_swFromLine > 0 && line != _swFromLine)))
			{
				if (_swSeenAt == 0L)
				{
					_swSeenAt = now;
				}
				if (now - _swSeenAt >= 2000)
				{
					GoHere(now);
				}
				return;
			}
			if (now - _stAt > 30000)
			{
				Log(F("{0}채널 변경 확인 안 됨 → 다음 채널", _line));
				_curLine = _line;
				NextChannel();
			}
			return;
		case "go":
		case "manual":
		{
			if (pf)
			{
				_navSeen = true;
			}
			float d = (sid == t.Scene) ? HDist(t.X, t.Z) : -1f;
			bool lineOk = sid == t.Scene && line > 0;
			// 도착: 40m 안 + 길찾기가 끝났거나 3m 안 (길찾기 중에 멈추고 내렸다가 다시 타는 것 방지)
			if (lineOk && d >= 0f && d < 40f && (!pf || d < 3f))
			{
				_curLine = line;
				if (line != _line && !_retargeted)
				{
					// The map flag ignores the channel on map change; ask for the wanted channel once.
					// Only a 6357 answer means it is really full (then NextChannel moves on).
					_retargeted = true;
					Log(F("{0}채널로 들어옴 → {1}채널 변경 요청", line, _line));
					SwitchReq(_line, now);
					return;
				}
				if (line != _line && _visited.Contains(line) && t.IsBoss)
				{
					NextChannel();
					return;
				}
				try
				{
					Call("__bh_stopnav()");
				}
				catch
				{
				}
				_st = "look";
				_stAt = now;
				_rideOffAt = 0L;
				_rideCheckAt = 0L;
				_dmTries = 0;
				_status = F("{0}채널 · {1} 찾는 중", line, t.Name);
				return;
			}
			if (_st == "go")
			{
				if (!_navSeen && now - _stAt > 6000 && sid != t.Scene)
				{
					_st = "manual";
					_status = F("자동 이동이 안 돼요. {0}의 {1} 근처로 직접 이동해 주세요 (도착하면 이어서 진행)", t.Map, t.Name);
					U(L("자동 이동 안 됨 · 직접 이동해 주세요"));
					Log(_status);
					return;
				}
				if (_navSeen && !pf && sid == t.Scene && now - _stAt > 8000 && d > 40f)
				{
					// 길찾기가 끝났는데 멀다 → 같은 채널에서 다시 길찾기
					Call(string.Format(CultureInfo.InvariantCulture, "__bh_gohere({0},{1},{2},{3})", t.Scene, D(t.X), D(t.Y), D(t.Z)));
					_stAt = now - 4000;
				}
				if (now - _stAt > TravelMs)
				{
					_st = "manual";
					_status = F("이동이 너무 오래 걸려요. {0}의 {1} 근처로 직접 이동해 주세요", t.Map, t.Name);
					U(L("자동 이동 안 됨 · 직접 이동해 주세요"));
					Log(_status);
				}
			}
			return;
		}
		case "look":
		case "fight":
		{
			// 도착 후: 1초마다 [탔나? → 내리기] → 내린 상태 1초 뒤부터 1초마다 [자동전투 꺼졌나? → H]
			bool chasing = _st == "fight" && pf && now < _nextChase;
			if (!chasing && Prep(now))
			{
				AutoEnsure(now);
			}
			Mob? m = FindMob();
			if (_st == "look")
			{
				if (m.HasValue)
				{
					_mobUuid = m.Value.Uuid;
					_mobLostAt = 0L;
					SetLast(m.Value);
					_interBefore = InterUuids();
					_fightAt = now;
					_st = "fight";
					U(F("{0}채널 · 보스 토벌 중", _curLine));
					return;
				}
				if (now - _stAt > LookMs)
				{
					U(F("{0}채널 · 보스 없음", _curLine));
					NextChannel();
				}
				return;
			}
			if (m.HasValue)
			{
				_mobUuid = m.Value.Uuid;
				_mobLostAt = 0L;
				SetLast(m.Value);
				_status = F("{0}채널 · {1} 전투 중 (HP {2:0}%){3}", _curLine, t.Name, 100.0 * m.Value.Hp / Math.Max(1L, m.Value.MaxHp), _prepText);
				_api.LockOn(_mobUuid);
				if (m.Value.Distance > 35f && now >= _nextChase && _revivePhase == 0)
				{
					_nextChase = now + 5000;
					Call(string.Format(CultureInfo.InvariantCulture, "__bh_gohere({0},{1},{2},{3})", t.Scene, D(m.Value.X), D(m.Value.Y), D(m.Value.Z)));
				}
			}
			else
			{
				if (_mobLostAt == 0L)
				{
					_mobLostAt = now;
				}
				if (now - _mobLostAt > LostMs)
				{
					_kills++;
					U(F("{0}채널 · 토벌 완료 ({1}/{2})", _curLine, _kills, _goal));
					AutoOff();
					if (!_useKey)
					{
						NextChannel();
						return;
					}
					_chestUuid = 0L;
					_chestClicks = 0;
					_st = "chestfind";
					_stAt = now;
					Call(string.Format(CultureInfo.InvariantCulture, "__bh_gohere({0},{1},{2},{3})", t.Scene, D(_lx), D(_ly), D(_lz)));
					_status = L("상자 찾는 중");
				}
			}
			if (now - _fightAt > FightMaxMs)
			{
				Log(L("전투가 너무 길어 다음 채널로"));
				NextChannel();
			}
			return;
		}
		case "chestfind":
		{
			if (FindChest())
			{
				_st = "chestgo";
				_stAt = now;
				Call(string.Format(CultureInfo.InvariantCulture, "__bh_gohere({0},{1},{2},{3})", t.Scene, D(_cx), D(_cy), D(_cz)));
				_status = L("상자로 이동 중");
				return;
			}
			if (now - _stAt > 12000)
			{
				Log(L("상자를 못 찾음 → 다음 채널"));
				NextChannel();
			}
			return;
		}
		case "chestgo":
		{
			float d = HDist(_cx, _cz);
			int idx = InterIndex(_chestUuid);
			if ((d >= 0f && d < 2.5f) || (idx > 0 && !pf && now - _stAt > 3000))
			{
				Call("__bh_stopnav()");
				_chestClickAt = 0L;
				_openSent = 0L;
				_rideOffAt = 0L;
				_st = "chestopen";
				_stAt = now;
				return;
			}
			if (now - _stAt > 30000)
			{
				Log(L("상자까지 못 감 → 다음 채널"));
				NextChannel();
			}
			return;
		}
		case "chestopen":
		{
			if (!Prep(now))
			{
				_status = L("상자 앞 · ") + _prepText;
				return;
			}
			// F opens the confirm window; its confirm button = SendInteractionInfo(uuid, templateId) (verified 12-03)
			string dp = Call("__bh_deplete()");
			if (dp != "none" && dp != "")
			{
				if (_openSent == 0L)
				{
					string[] dpp = dp.Split('|');
					if (dpp.Length >= 4 && dpp[3] == "false")
					{
						Call("__bh_open()");
						U(L("열쇠 없음 → 다음 채널"));
						NextChannel();
						return;
					}
					string ro = Call("__bh_open()");
					_openSent = now;
					Log(F("상자 열기 요청 ({0})", ro));
				U(L("열쇠 사용"));
				}
				return;
			}
			if (_openSent != 0L)
			{
				int k = KeyCount(t.IsBoss);
				if (k >= 0 && _keyBefore > 0 && k < _keyBefore)
				{
					U(F("상자 열림 · 열쇠 {0}개 남음", k));
					NextChannel();
					return;
				}
				if (now - _openSent > 5000)
				{
					Log(F("열기 요청 후 열쇠 수 그대로 ({0}) → 다음 채널", k));
					NextChannel();
				}
				_status = L("상자 여는 중");
				return;
			}
			int keys = KeyCount(t.IsBoss);
			if (keys == 0)
			{
				U(L("열쇠 없음 → 다음 채널"));
				NextChannel();
				return;
			}
			if (_chestClickAt != 0L && now - _chestClickAt < 4000)
			{
				_status = L("상자 확인 창 기다리는 중");
				return;
			}
			int idx = InterIndex(_chestUuid);
			if (idx <= 0)
			{
				if (now - _stAt > 5000)
				{
					Log(L("상자 상호작용이 안 보임 → 다음 채널"));
					NextChannel();
				}
				return;
			}
			if (_chestClicks >= 2)
			{
				Log(L("확인 창이 안 뜸 → 다음 채널"));
				NextChannel();
				return;
			}
			_keyBefore = keys;
			string rc = Call("__bh_click(" + idx + ")");
			_chestClicks++;
			_chestClickAt = now;
			Log(F("상자 F 누름 {0} ({1}) · 열쇠 {2}개", _chestClicks, rc, keys));
			return;
		}
		}
	}

	private bool Riding()
	{
		return Call("__bh_riding()") == "1";
	}

	// 탈것: 1초마다 검사 → 타 있으면 내리기. 내린 상태가 1초 지나야 true
	private bool Prep(long now)
	{
		if (now - _rideCheckAt < 1000)
		{
			return _rideOffAt != 0L && now - _rideOffAt >= 1000;
		}
		_rideCheckAt = now;
		bool riding = Riding();
		if (riding != _lastRideLog)
		{
			_lastRideLog = riding;
			Log(riding ? L("탈것: 탄 상태 → 내리기") : L("탈것: 내린 상태"));
		}
		if (riding)
		{
			_rideOffAt = 0L;
			Call("__bh_dismount()");
			_dmTries++;
			_prepText = F(" · 탈것 내리는 중 ({0})", _dmTries);
			return false;
		}
		_dmTries = 0;
		if (_rideOffAt == 0L)
		{
			_rideOffAt = now;
		}
		bool ok = now - _rideOffAt >= 1000;
		_prepText = ok ? "" : L(" · 내림 확인, 1초 대기");
		return ok;
	}

	private int _keyBefore = -1;
	private long _openSent;
	private long _keysAt;
	private int _keyBoss = -1;
	private int _keyElite = -1;

	// 열쇠 개수 (2초마다 갱신): 보스 1070004, 엘리트 1070003
	private void RefreshKeys(bool force)
	{
		long now = Environment.TickCount64;
		if (!force && now - _keysAt < 2000)
		{
			return;
		}
		_keysAt = now;
		try
		{
			string[] p = Call("__bh_keys()").Split('|');
			if (p.Length == 2)
			{
				_keyBoss = int.TryParse(p[0], out var b) ? b : -1;
				_keyElite = int.TryParse(p[1], out var e) ? e : -1;
			}
		}
		catch
		{
		}
	}

	private int KeyCount(bool boss)
	{
		RefreshKeys(force: true);
		return boss ? _keyBoss : _keyElite;
	}

	private string KeyText()
	{
		if (_s.ClientState.Phase != GamePhase.World)
		{
			return "";
		}
		RefreshKeys(force: false);
		return F(" · 보유: 보스 열쇠 {0} · 엘리트 열쇠 {1}", (_keyBoss < 0) ? "?" : _keyBoss.ToString(), (_keyElite < 0) ? "?" : _keyElite.ToString());
	}

	private static readonly ColorRgba CurrentColor = new ColorRgba(0.37f, 0.83f, 0.55f);

	private bool _lastRideLog;
	private int _lastAutoLog = -9;
	private int _autoTries;

	// 자동전투: 1초마다 검사 → 꺼져 있으면 H
	private void AutoEnsure(long now)
	{
		if (now - _autoAt < 1000)
		{
			return;
		}
		int a = _api.AutoBattle();
		if (a != _lastAutoLog)
		{
			_lastAutoLog = a;
			Log(F("자동전투 상태 값: {0} (1 켜짐, 0 꺼짐, -1 못 읽음)", a));
		}
		if (a == 1)
		{
			_autoByMe = true;
			return;
		}
		if (a == -1 && _autoByMe)
		{
			return; // 상태를 못 읽으면 한 번만 누름
		}
		_autoTries++;
		string r = _api.PressAutoBattle();
		Log(F("H(자동전투 전환) {0}회: {1}", _autoTries, r));
		if (r == "ok")
		{
			U(L("자동전투 시작"));
		}
		_autoByMe = true;
		_autoAt = now + 1000; // 누른 뒤엔 2초 뒤 다시 검사
		_prepText = L(" · 자동전투 켜는 중");
	}

	private void SetLast(Mob m)
	{
		_lx = m.X;
		_ly = m.Y;
		_lz = m.Z;
	}

	private Mob? FindMob()
	{
		_api.Scan(_scan, onlyEliteBoss: true, ScanRange, out var _);
		Mob? best = null;
		foreach (Mob m in _scan)
		{
			if (m.ConfigId == _t!.MonsterId && m.Hp > 0 && (!best.HasValue || m.Distance < best.Value.Distance))
			{
				best = m;
			}
		}
		return best;
	}

	private List<(int idx, long uuid, int tpl)> Inter()
	{
		List<(int, long, int)> list = new List<(int, long, int)>();
		foreach (string s in Call("__bh_inter()").Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] p = s.Split(':');
			if (p.Length >= 3 && int.TryParse(p[0], out var i) && long.TryParse(p[1], out var u))
			{
				int.TryParse(p[2], out var tp);
				list.Add((i, u, tp));
			}
		}
		return list;
	}

	private HashSet<long> InterUuids()
	{
		return new HashSet<long>(Inter().Select(((int idx, long uuid, int tpl) x) => x.uuid));
	}

	private int InterIndex(long uuid)
	{
		foreach (var x in Inter())
		{
			if (x.uuid == uuid)
			{
				return x.idx;
			}
		}
		return 0;
	}

	// 보스가 죽은 자리 근처에 새로 생긴 상호작용 대상 = 상자
	private bool FindChest()
	{
		float bestD = 15f;
		long best = 0L;
		int bestTpl = 0;
		float bx = 0f, by = 0f, bz = 0f;
		foreach (var x in Inter())
		{
			if (_interBefore.Contains(x.uuid))
			{
				continue;
			}
			if (!_api.TryEntityPos(x.uuid, out var ex, out var ey, out var ez))
			{
				continue;
			}
			float d = (float)Math.Sqrt((ex - _lx) * (ex - _lx) + (ez - _lz) * (ez - _lz));
			if (d < bestD)
			{
				bestD = d;
				best = x.uuid;
				bestTpl = x.tpl;
				bx = ex;
				by = ey;
				bz = ez;
			}
		}
		if (best == 0L)
		{
			return false;
		}
		_chestUuid = best;
		_cx = bx;
		_cy = by;
		_cz = bz;
		Log(F("상자 발견: uuid {0} 상호작용 {1} (보스 자리에서 {2:0.0}m)", best, bestTpl, bestD));
		return true;
	}

	// ── 파티원 살리기 (50ms 마다, 사냥 중 전투/찾기 단계에서만) ──
	public void Motion(long now)
	{
		if (_keyUpAt != 0L && now >= _keyUpAt)
		{
			Keys.Up();
			_keyUpAt = 0L;
		}
		if (!Running || !_reviveOn || (_st != "fight" && _st != "look"))
		{
			if (_revivePhase != 0)
			{
				EndRevive("");
			}
			return;
		}
		ReviveTick(now);
	}

	private bool TryMember(long charId, out PartyMember m)
	{
		m = default(PartyMember);
		try
		{
			foreach (PartyMember member in _s.PartyRoster.Members)
			{
				if (member.CharId == charId)
				{
					m = member;
					return true;
				}
			}
		}
		catch
		{
		}
		return false;
	}

	private static bool Down(PartyMember m)
	{
		return m.IsOnline && !m.IsSelf && m.MaxHp > 0 && m.Hp <= 0;
	}

	private static float Dist(float x, float z, Position3D p)
	{
		float a = p.X - x;
		float b = p.Z - z;
		return (float)Math.Sqrt(a * a + b * b);
	}

	private bool ReviveTick(long now)
	{
		if (_revivePhase == 0 && now < _nextReviveScan)
		{
			return false;
		}
		_nextReviveScan = now + 250;
		PartyMember self = default(PartyMember);
		bool any = false;
		try
		{
			foreach (PartyMember member in _s.PartyRoster.Members)
			{
				any = true;
				if (member.IsSelf)
				{
					self = member;
				}
			}
		}
		catch
		{
		}
		if (!any)
		{
			return EndRevive("");
		}
		if (self.MaxHp > 0 && self.Hp <= 0)
		{
			return EndRevive(L("내가 쓰러짐"));
		}
		if (!MyPos(out var x, out var _, out var z))
		{
			return EndRevive("");
		}
		if (_revivePhase == 0)
		{
			if (now - Mover.LastUserInput < 2500)
			{
				return false;
			}
			long who = 0L;
			float best = float.MaxValue;
			try
			{
				foreach (PartyMember member2 in _s.PartyRoster.Members)
				{
					if (Down(member2) && (self.SceneId == 0 || member2.SceneId == 0 || member2.SceneId == self.SceneId) && (!_reviveSkipUntil.TryGetValue(member2.CharId, out var until) || now >= until))
					{
						float d = Dist(x, z, member2.Position);
						if (d <= 20f && d < best)
						{
							best = d;
							who = member2.CharId;
						}
					}
				}
			}
			catch
			{
			}
			if (who == 0L)
			{
				_reviveState = "";
				return false;
			}
			if (!Mover.Install(_s))
			{
				_reviveState = L("이동 입력 연결 실패");
				return false;
			}
			_reviveChar = who;
			_revivePhase = 1;
			_revivePressCount = 0;
			_reviveBest = best;
			_reviveBestAt = now;
			_reviveArrivedAt = 0L;
		}
		if (!TryMember(_reviveChar, out var m))
		{
			return EndRevive("");
		}
		if (!Down(m))
		{
			Log(F("파티원 살림: {0}", m.Name ?? ""));
			return EndRevive(F("살아남: {0}", m.Name ?? ""));
		}
		float dx = m.Position.X - x;
		float dz = m.Position.Z - z;
		float dist = (float)Math.Sqrt(dx * dx + dz * dz);
		if (dist > 30f)
		{
			return GiveUp(now, L("너무 멀어짐"));
		}
		if (_revivePhase == 1)
		{
			if (now - Mover.LastUserInput < 2500)
			{
				Mover.Stop();
				_reviveState = L("직접 이동 중 - 대기");
				return true;
			}
			if (dist > 1.8f)
			{
				if (dist < _reviveBest - 0.5f)
				{
					_reviveBest = dist;
					_reviveBestAt = now;
				}
				else if (now - _reviveBestAt > 4000)
				{
					return GiveUp(now, L("막혀서 못 감"));
				}
				Mover.Drive(dx, dz, (dist < 3f) ? 0.5f : 1f);
				_reviveState = F("{0} 살리러 가는 중 ({1:0.0}m)", m.Name ?? "", dist);
				return true;
			}
			Mover.Stop();
			if (_reviveArrivedAt == 0L)
			{
				_reviveArrivedAt = now;
			}
			if (now - _reviveArrivedAt < 300)
			{
				return true;
			}
			if (!Keys.GameFocused())
			{
				_reviveState = L("게임 창이 앞에 없어 F를 못 누름");
				return true;
			}
			Keys.Down();
			_keyUpAt = now + 80;
			_revivePressCount++;
			_revivePressedAt = now;
			_revivePhase = 2;
			_reviveState = F("{0} 부활 중", m.Name ?? "");
			return true;
		}
		Mover.Stop();
		if (dist > 3.3f)
		{
			_revivePhase = 1;
			_reviveArrivedAt = 0L;
			_reviveBest = dist;
			_reviveBestAt = now;
			return true;
		}
		if (now - _revivePressedAt < 9000)
		{
			_reviveState = F("{0} 부활 중", m.Name ?? "");
			return true;
		}
		if (_revivePressCount < 2)
		{
			_revivePhase = 1;
			_reviveArrivedAt = now - 300;
			return true;
		}
		return GiveUp(now, L("F를 눌러도 안 살아남"));
	}

	private bool GiveUp(long now, string why)
	{
		if (_reviveChar != 0L)
		{
			_reviveSkipUntil[_reviveChar] = now + 30000;
		}
		Log(L("파티원 살리기 실패: ") + why);
		return EndRevive(L("실패: ") + why);
	}

	private bool EndRevive(string state)
	{
		if (_revivePhase != 0)
		{
			Mover.Stop();
		}
		_revivePhase = 0;
		_reviveChar = 0L;
		_reviveState = state;
		return false;
	}

	// ── 창 ──
	private void Build()
	{
		Func<ColorRgba?> color = () => _s.Theme.Colors.TextMuted;
		HudElement[] logs = new HudElement[5];
		for (int n = 0; n < 5; n++)
		{
			int i = n;
			logs[n] = new TextElement(() => (i < _log.Count) ? _log[i] : "", () => (Running && i == _log.Count - 1) ? CurrentColor : color(), Emphasis: false, 520f, TextAlign.Left, Shadow: false, 12, 1, NoWrap: true);
		}
		HudElement root = new ColumnElement(new HudElement[11]
		{
			new RowElement(new HudElement[3]
			{
				new DropdownElement(() => _mapSel, () => Enumerable.Range(0, _maps.Count).Select(MapName).ToArray(), delegate(int v)
				{
					if (!Running)
					{
						_mapSel = v;
						_tgtSel = 0;
						ApplyDefaultStart();
					}
				}, 220f),
				new DropdownElement(() => _tgtSel, () => InMap().Select(TargetName).ToArray(), delegate(int v)
				{
					if (!Running)
					{
						_tgtSel = v;
						ApplyDefaultStart();
					}
				}, 220f),
				new ButtonElement(() => L("목록 새로"), LoadList, () => !Running, null, null, 80f)
			}, 8f, RowJustify.Left),
			new RowElement(new HudElement[4]
			{
				new TextElement(() => L("시작 채널"), null, Emphasis: false, 70f),
				new InputElement(() => _startInput, delegate(string v)
				{
					_startInput = v ?? "";
				}, 60f, delegate(string v)
				{
					_startInput = v ?? "";
				})
				{
					SingleLine = true
				},
				new TextElement(() => L("마릿수"), null, Emphasis: false, 50f),
				new InputElement(() => _countInput, delegate(string v)
				{
					_countInput = v ?? "";
				}, 60f, delegate(string v)
				{
					_countInput = v ?? "";
				})
				{
					SingleLine = true
				}
			}, 8f, RowJustify.Left),
			new RowElement(new HudElement[2]
			{
				new ButtonElement(() => Running ? L("중지") : (CanStart(out var why) ? (_armed ? L("한 번 더 누르면 출발") : L("사냥 시작")) : why), OnStartClick, () => Running || CanStart(out var _), null, () => _armed || Running, 200f),
				new TextElement(() => Running ? F("{0}/{1}마리 · {2}채널 (끝 {3})", _kills, _goal, _curLine, (_maxLine > 0) ? _maxLine.ToString() : "?") : "", null, Emphasis: true, 300f)
			}, 8f, RowJustify.Left),
			new TextElement(() => _status, null, Emphasis: false, 520f),
			new RowElement(new HudElement[2]
			{
				new ToggleElement(() => "", () => _reviveOn, delegate(bool v)
				{
					_reviveOn = v;
					if (!v)
					{
						EndRevive("");
					}
				}),
				new TextElement(() => L("주변(20m)에 쓰러진 파티원이 있으면 가서 살리기 (F 키 · 게임 창이 앞이어야 함)"))
			}, 8f, RowJustify.Left),
			new TextElement(() => (_reviveState != "") ? _reviveState : "", color, Emphasis: false, 520f),
			new RowElement(new HudElement[2]
			{
				new ToggleElement(() => "", () => _useKey, delegate(bool v)
				{
					_useKey = v;
				}),
				new TextElement(() => L("열쇠 써서 상자 열기 (끄면 처치 후 바로 다음 채널)") + KeyText())
			}, 8f, RowJustify.Left),
			new SeparatorElement(),
			new ListElement(() => _log.Count, logs),
			new SeparatorElement(),
			new TextElement(() => L("보스: 시작~끝 채널 한 바퀴 · 엘리트: 마릿수 채울 때까지 반복 · 포화 채널은 들어간 채널부터 이어서 · 대상이 없으면 바로 다음 채널 · 처치 후 그 자리 상자 열기 시도"), color, Emphasis: false, 520f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: false)
		}, 6f);
		_win = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.bosshunt", L("보스 사냥"), new WindowRect((float)_s.Framework.ScreenWidth - 580f, 200f, 560f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
		{
			Draggable = true,
			Closable = true,
			StartVisible = false,
			ShouldRender = () => _s.ClientState.Phase == GamePhase.World
		}, root, null, null, delegate
		{
			_win?.SetVisible(visible: false);
		}));
	}
}
