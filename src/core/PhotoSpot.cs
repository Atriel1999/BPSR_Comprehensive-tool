using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

// Photo spots (3.6.1): take the open map-book photos of the current map automatically.
// The photo is started by clicking the '촬영' option itself (was F; F hit NPC talk at some spots) (user request: opening the camera
// directly left some spots incomplete, e.g. 영웅초). Stand point = the zone that adds the "enter_photo_mode_<id>" option (level.scene_<sid> EventItems
// -> entity.tableUid -> ZoneEntityTableMgr.Position). Photo = camerasys_vm.OpenCameraView(id) (same as
// the option) -> camerasys_main_pc_view:takePhoto() -> close. Checked in game on 70103 (completed).
// Some stand points are enclosed (70105: rocks), so a spot may have a recorded route:
// point 1 by auto-move, later points walked straight (anchor mover), then auto-move to the stand point.
internal sealed class PhotoSpot : IDisposable
{
	private const string HelperLua = @"
local function S(v) local ok, s = pcall(tostring, v); return ok and s or '' end
local function C(v) return (S(v):gsub('[,;|]', ' ')) end
-- Static data, built once: photo ids per scene (id / 10000 = scene), and flame stand points of scenes
-- 9/10/11 from SceneObjectEntityGlobalTableMgr (Id 1000, UId = scene * 1e7 + uid). Flames sorted by uid
-- match the scene's photo ids sorted (checked in game: 10:1046 -> 100001, 9:3734 -> 90107).
local function static()
  -- Names are in the game language at build time: rebuild when the language changes (scene 9 name differs).
  local probe = ''
  pcall(function() probe = S(Z.TableMgr.GetTable('SceneTableMgr').GetRow(9, true).Name) end)
  local st = rawget(_G, '__tk_ph_static')
  if st and st.probe == probe then return st end
  st = { ids = {}, flame = {}, name = {}, probe = probe }
  for _, r in pairs(Z.TableMgr.GetTable('PhotoParamTableMgr').GetDatas()) do
    if type(r.Id) == 'number' then
      local s = math.floor(r.Id / 10000)
      st.ids[s] = st.ids[s] or {}
      -- map book sticker name (PhotoParam Des is only '명소 방문N' in scenes 10/11)
      local nm = ''
      pcall(function() nm = S(Z.TableMgr.GetTable('MapStickerTableMgr').GetRow(r.Id, true).Name) end)
      if nm == '' or nm == 'nil' then nm = S(r.Des) end
      table.insert(st.ids[s], { id = r.Id, des = C(nm) })
    end
  end
  local fl = {}
  for _, r in pairs(Z.TableMgr.GetTable('SceneObjectEntityGlobalTableMgr').GetDatas()) do
    local q = r.Position
    if r.Id == 1000 and type(r.UId) == 'number' and type(q) == 'table' and q[1] and q[2] and q[3] then
      local s = math.floor(r.UId / 10000000)
      fl[s] = fl[s] or {}
      table.insert(fl[s], { u = r.UId % 10000000, x = q[1], y = q[2], z = q[3] })
    end
  end
  for s, l in pairs(st.ids) do
    table.sort(l, function(a, b) return a.id < b.id end)
    local f = fl[s]
    if f and #f == #l then
      table.sort(f, function(a, b) return a.u < b.u end)
      for i, x in ipairs(l) do st.flame[x.id] = f[i] end
    end
    st.name[s] = tostring(s)
    pcall(function() st.name[s] = C(Z.TableMgr.GetTable('SceneTableMgr').GetRow(s, true).Name) end)
  end
  rawset(_G, '__tk_ph_static', st)
  return st
end
-- Rows: scene,id,x,y,z,des,open,flameUid,mapName (all maps). Open state of another map: GetPhotoTask
-- filters by Z.StageMgr.GetCurrentSceneId(), so that is swapped for the call and restored right after.
rawset(_G, '__tk_ph_list', function()
  local o = {}
  local ok, e = pcall(function()
    local sid = Z.StageMgr.GetCurrentSceneId()
    local st = static()
    local zoneOf = {}
    local lv = package.loaded['level.scene_' .. sid]
    for _, ev in pairs(lv and lv.EventItems or {}) do
      if type(ev) == 'table' and type(ev.action) == 'function' and type(ev.entity) == 'table' then
        local ok2, code = pcall(string.dump, ev.action)
        local id = ok2 and code:match('=enter_photo_mode_(%d+)')
        if id then zoneOf[tonumber(id)] = ev.entity.tableUid end
      end
    end
    -- GetPhotoTask lists every accepted photo task, finished or not. Taken = the sticker's photo task
    -- (target TargetType 321 = GoalType.TakePhoto, Param[1] = photo id) is in that sticker's finishMap.
    -- Other tasks of the sticker (quests etc.) and the map book reward are ignored.
    -- 'taken' must be declared first: in 'local a, b = {}, f()' the closure would not see the new local
    local taken = {}
    local okF = pcall(function()
      local TT = Z.TableMgr.GetTable('MapStickerTaskTableMgr')
      local TG = Z.TableMgr.GetTable('MapStickerTargetTableMgr')
      for _, b in pairs(Z.ContainerMgr.CharSerialize.mapBookList.mapBookMap) do
        for _, sk in pairs(b.mapStickerMap) do
          for _, tid in pairs(sk.finishMap) do
            local tr = TT.GetRow(tid, true)
            for _, gid in pairs(tr and tr.TargetId or {}) do
              local g = TG.GetRow(gid, true)
              if g and g.TargetType == 321 and g.Param and g.Param[1] then taken[g.Param[1]] = true end
            end
          end
        end
      end
    end)
    local SM = Z.StageMgr
    local orig = SM.GetCurrentSceneId
    local vm = Z.VMMgr.GetVM('map_clock')
    for s, l in pairs(st.ids) do
      local okT, t
      if s == sid then
        okT, t = pcall(vm.GetPhotoTask)
      else
        SM.GetCurrentSceneId = function() return s end
        okT, t = pcall(vm.GetPhotoTask)
        SM.GetCurrentSceneId = orig
      end
      local open = {}
      if okT and type(t) == 'table' then for _, id in pairs(t) do open[id] = true end end
      for _, x in ipairs(l) do
        local q, uid = nil, 0
        if s == sid and zoneOf[x.id] then
          pcall(function() local r = Z.TableMgr.GetTable('ZoneEntityTableMgr').GetRow(zoneOf[x.id], true); if r and r.Position then q = { x = r.Position[1], y = r.Position[2], z = r.Position[3] } end end)
        end
        local f = st.flame[x.id]
        if not q and f then q, uid = f, f.u end
        local pos = q and string.format('%.3f,%.3f,%.3f', q.x, q.y, q.z) or ',,'
        o[#o + 1] = string.format('%d,%d,%s,%s,%d,%d,%s', s, x.id, pos, x.des, ((not okT) or open[x.id]) and not (okF and taken[x.id]) and 1 or 0, uid, st.name[s] or '')
      end
    end
    SM.GetCurrentSceneId = orig
    o = { S(sid) .. '|' .. table.concat(o, ';') }
  end)
  rawset(_G, '__tk_ph_out', ok and o[1] or ('err ' .. S(e)))
end)
rawset(_G, '__tk_ph_go', function(sid, x, y, z)
  local ok, r = pcall(function()
    local info = Panda.ZGame.GoalPosInfo.New(E.GoalGuideSource.PositionShare, sid, -1, Z.GoalPosType.Position, Vector3.New(x, y, z))
    return Z.VMMgr.GetVM('path_finding'):StartPathFindingByGoalPosInfo(info)
  end)
  rawset(_G, '__tk_ph_out', ok and (r and 'yes' or 'no') or ('err ' .. S(r)))
end)
rawset(_G, '__tk_ph_pf', function()
  local pf = false
  pcall(function() pf = Z.ZPathFindingMgr.IsPathFinding and true or false end)
  rawset(_G, '__tk_ph_out', pf and 'true' or 'false')
end)
rawset(_G, '__tk_ph_stop', function()
  pcall(function() Z.ZPathFindingMgr:StopPathFinding(false) end)
  rawset(_G, '__tk_ph_out', 'ok')
end)
rawset(_G, '__tk_ph_mark', function(sid, x, y, z)
  local ok, e = pcall(function()
    local vm = Z.VMMgr.GetVM('goal_guide')
    if x == nil then
      vm.SetGuideGoals(E.GoalGuideSource.PositionShare, {})
    else
      local info = Panda.ZGame.GoalPosInfo.New(E.GoalGuideSource.PositionShare, sid, -1, Z.GoalPosType.Position, Vector3.New(x, y, z))
      vm.SetGuideGoals(E.GoalGuideSource.PositionShare, { info })
    end
  end)
  rawset(_G, '__tk_ph_out', ok and 'ok' or ('err ' .. S(e)))
end)
-- Index of the photo option in the shown option list (interaction_data:GetData()), 0 = not shown.
-- Scene 7 style: params 'enter_photo_mode_<id>'. Flame style (9/10/11): templateId 5000 on the flame
-- entity (EntId = flame uid; params empty).
local function optIdx(id, uid)
  local idx = 0
  pcall(function()
    for i, d in ipairs(Z.DataMgr.Get('interaction_data'):GetData()) do
      if d.params_ == 'enter_photo_mode_' .. id then idx = i break end
      if (uid or 0) > 0 and d.templateId_ == 5000 then
        local eid
        pcall(function() eid = Z.EntityMgr:GetEntity(d.uuid_).EntId end)
        if eid == nil or eid == uid then idx = i break end
      end
    end
  end)
  return idx
end
rawset(_G, '__tk_ph_opt', function(id, uid)
  rawset(_G, '__tk_ph_out', optIdx(id, uid) > 0 and 'yes' or 'no')
end)
-- Click the photo option itself with the game's option click handler (not F: F takes the top option,
-- which is an NPC talk when an NPC stands at the spot). Checked in game 12-05 (flame 3744 next to an NPC).
rawset(_G, '__tk_ph_click', function(id, uid)
  local i = optIdx(id, uid)
  if i == 0 then rawset(_G, '__tk_ph_out', 'no') return end
  local ok, e = pcall(function() Z.VMMgr.GetVM('interaction').OnPointClickListener(i) end)
  rawset(_G, '__tk_ph_out', ok and 'ok' or ('err ' .. S(e)))
end)
-- Route recorder: every frame, when the player state turns into jump (3), keep the position.
-- A jump that starts in the air (from fall 14 etc.) is a double jump: flag a = 1.
local AIR = { [3] = true, [14] = true, [17] = true, [18] = true }
rawset(_G, '__tk_ph_rec_start', function()
  rawset(_G, '__tk_ph_recq', {})
  pcall(function() Z.GlobalTimerMgr:StopFrameTimer('__tk_ph_rec') end)
  local last = -1
  local ok, e = pcall(function()
    Z.GlobalTimerMgr:StartFrameTimer('__tk_ph_rec', function()
      pcall(function()
        local ent = Z.EntityMgr.PlayerEnt
        if ent == nil then return end
        local st = ent:GetLuaLocalAttrState()
        if st == 3 and last ~= 3 then
          local q = ent:GetLocalAttrVirtualPos()
          local t = rawget(_G, '__tk_ph_recq')
          if t and #t < 200 then t[#t + 1] = string.format('%.3f,%.3f,%.3f,%d', q.x or q[1], q.y or q[2], q.z or q[3], AIR[last] and 1 or 0) end
        end
        last = st
      end)
    end, 1, -1)
  end)
  rawset(_G, '__tk_ph_out', ok and 'ok' or ('err ' .. S(e)))
end)
rawset(_G, '__tk_ph_rec_take', function()
  local t = rawget(_G, '__tk_ph_recq') or {}
  rawset(_G, '__tk_ph_recq', {})
  rawset(_G, '__tk_ph_out', table.concat(t, ';'))
end)
rawset(_G, '__tk_ph_rec_stop', function()
  pcall(function() Z.GlobalTimerMgr:StopFrameTimer('__tk_ph_rec') end)
  rawset(_G, '__tk_ph_out', 'ok')
end)
-- Jump at a recorded point: every frame, when within r of (x, z) or passing it (came within 1.5 m and
-- moving away), press the game's jump button and release it 5 frames later (held = keeps rising).
-- Ground jump only on the ground; air jump (double jump) only in the air. Gives up after ttl frames.
rawset(_G, '__tk_ph_jump_at', function(x, z, air, ttl)
  pcall(function() Z.GlobalTimerMgr:StopFrameTimer('__tk_ph_jump') end)
  rawset(_G, '__tk_ph_jump_st', 'armed')
  local best, frames, rel = 1e9, 0, nil
  local r = (air == 1) and 1.5 or 0.8
  local ok, e = pcall(function()
    Z.GlobalTimerMgr:StartFrameTimer('__tk_ph_jump', function()
      local ok2 = pcall(function()
        frames = frames + 1
        if rel then
          rel = rel - 1
          if rel <= 0 then
            rel = nil
            Z.PlayerInputController:Jump(false)
            rawset(_G, '__tk_ph_jump_st', 'done')
            Z.GlobalTimerMgr:StopFrameTimer('__tk_ph_jump')
          end
          return
        end
        if frames > (ttl or 900) then
          rawset(_G, '__tk_ph_jump_st', 'expired')
          Z.GlobalTimerMgr:StopFrameTimer('__tk_ph_jump')
          return
        end
        local ent = Z.EntityMgr.PlayerEnt
        local q = ent:GetLocalAttrVirtualPos()
        local dx, dz = (q.x or q[1]) - x, (q.z or q[3]) - z
        local d = math.sqrt(dx * dx + dz * dz)
        local inAir = AIR[ent:GetLuaLocalAttrState()] == true
        if inAir == (air == 1) and (d <= r or (best <= 1.5 and d > best + 0.15)) then
          Z.PlayerInputController:Jump(true)
          rel = 5
        end
        if d < best then best = d end
      end)
      if not ok2 and rel then pcall(function() Z.PlayerInputController:Jump(false) end) rel = nil end
    end, 1, -1)
  end)
  rawset(_G, '__tk_ph_out', ok and 'ok' or ('err ' .. S(e)))
end)
rawset(_G, '__tk_ph_jump_cancel', function()
  pcall(function() Z.GlobalTimerMgr:StopFrameTimer('__tk_ph_jump') end)
  pcall(function() Z.PlayerInputController:Jump(false) end)
  rawset(_G, '__tk_ph_out', 'ok')
end)
-- Map tour: current scene, first unlocked portal of a map, teleport (map_vm.AsyncUserTp, same as ChestTour).
rawset(_G, '__tk_ph_scene', function()
  local sid = 0
  pcall(function() sid = Z.StageMgr.GetCurrentSceneId() end)
  rawset(_G, '__tk_ph_out', S(sid))
end)
rawset(_G, '__tk_ph_portal', function(m)
  local best = 0
  pcall(function()
    local vm = Z.VMMgr.GetVM('map')
    for _, r in pairs(Z.TableMgr.GetTable('TransferTableMgr').GetDatas()) do
      if r.MapId == m then
        local u = false
        pcall(function() u = vm.CheckTransferPointUnlock(r.Id) and true or false end)
        if u and (best == 0 or r.Id < best) then best = r.Id end
      end
    end
  end)
  rawset(_G, '__tk_ph_out', S(best))
end)
rawset(_G, '__tk_ph_tp', function(sid, id)
  rawset(_G, '__tk_ph_tpres', 'busy')
  local ok, e = pcall(function()
    local vm = Z.VMMgr.GetVM('map')
    local cs = Z.CancelSource.Rent()
    vm.CheckTeleport(function()
      Z.CoroUtil.create_coro_xpcall(function()
        local ok2, r = pcall(function() return vm.AsyncUserTp(sid, id, cs:CreateToken()) end)
        rawset(_G, '__tk_ph_tpres', ok2 and ('ok ' .. S(r)) or ('err ' .. S(r)))
      end)()
    end)
  end)
  rawset(_G, '__tk_ph_out', ok and 'ok' or ('err ' .. S(e)))
end)
-- Riding id (> 0 = on a mount) and dismount (same as the chest wall code: vehicle StopRide).
rawset(_G, '__tk_ph_riding', function()
  local id = 0
  pcall(function() id = Z.EntityMgr.PlayerEnt:GetLuaRidingId() or 0 end)
  rawset(_G, '__tk_ph_out', S(id))
end)
rawset(_G, '__tk_ph_dismount', function()
  local ok, r = pcall(function() return Z.VMMgr.GetVM('vehicle').StopRide() end)
  rawset(_G, '__tk_ph_out', ok and 'ok' or ('err ' .. S(r)))
end)
rawset(_G, '__tk_ph_cam', function(id)
  local ok, e = pcall(function()
    local m = require('ui.view.camerasys_main_pc_view')
    if not rawget(_G, '__tk_ph_orig') then
      local orig = {}
      for _, fn in ipairs({ 'OnActive', 'OnRefresh' }) do
        local o = m[fn]
        if type(o) == 'function' then
          orig[fn] = o
          m[fn] = function(self, ...) rawset(_G, '__tk_ph_view', self) return o(self, ...) end
        end
      end
      rawset(_G, '__tk_ph_orig', orig)
    end
    rawset(_G, '__tk_ph_view', nil)
  end)
  rawset(_G, '__tk_ph_out', ok and 'ok' or ('err ' .. S(e)))
end)
rawset(_G, '__tk_ph_shot', function()
  local v = rawget(_G, '__tk_ph_view')
  if not v then rawset(_G, '__tk_ph_out', 'noview') return end
  local ok, e = pcall(function() v:takePhoto() end)
  rawset(_G, '__tk_ph_out', ok and 'ok' or ('err ' .. S(e)))
end)
rawset(_G, '__tk_ph_close', function(n)
  if n == 1 then
    pcall(function() Z.UIMgr:CloseView('camera_photo_main') end)
  else
    pcall(function() Z.UIMgr:CloseView('camera_photo_main') end)
    pcall(function() Z.UIMgr:CloseView('camerasys_main_pc') end)
    local orig = rawget(_G, '__tk_ph_orig')
    if orig then
      pcall(function() local m = require('ui.view.camerasys_main_pc_view') for fn, o in pairs(orig) do m[fn] = o end end)
      rawset(_G, '__tk_ph_orig', nil)
    end
    rawset(_G, '__tk_ph_view', nil)
  end
  rawset(_G, '__tk_ph_out', 'ok')
end)";

	private sealed class Spot
	{
		public int Id;

		public float X;

		public float Y;

		public float Z;

		public bool HasPos;

		// not photographed yet (taken spots are listed too, for route recording)
		public bool Open;

		public string Name = "";

		public int Scene;

		// flame entity uid (scenes 9/10/11), 0 = zone stand point (scene 7)
		public int Uid;

		public string Map = "";
	}

	private sealed class Leg
	{
		public float X;

		public float Y;

		public float Z;

		public bool Walk;

		public bool Final;

		// get off the mount when this point is reached (to climb walls on foot)
		public bool Dismount;

		// recorded jump here (on the ground) / double jump here (in the air)
		public bool Jump;

		public bool AirJump;
	}

	private const string RouteFile = "photo_routes.txt";

	// Zone stand points (scene 7) are readable only inside that map: remembered here for the all-maps list.
	private const string PosCacheFile = "photo_pos_cache.txt";

	private readonly Dictionary<int, float[]> _posCache = new Dictionary<int, float[]>();

	// 70105 (Andra landing battlefield) stand point is enclosed by rocks: route recorded in game 12-05.
	private const string DefaultRoutes = "70105 -398.73 170.39 -1.96\n70105 -408.16 172.46 -11.36\n";

	// If auto-move stops short of the stand point, walk the rest when it is this close.
	private const float WalkMaxM = 60f;

	private readonly IPluginServices _s;

	private readonly Func<string, string> L;

	private readonly Func<(bool ok, float x, float y, float z)> _myPos;

	private IWindowControl? _win;

	private List<Spot> _spots = new List<Spot>();

	private int _scene;

	private readonly Dictionary<int, List<float[]>> _routes = new Dictionary<int, List<float[]>>();

	// map picked in the left dropdown (0 = follow the current map) and spot picked in the right one
	private int _viewScene;

	private int _loadedScene;

	private int _selId;

	// "" idle, pick, nav, walk, cam, shot, close, verify
	private string _st = "";

	private int _runScene;

	private Spot? _cur;

	private List<Leg> _legs = new List<Leg>();

	private int _leg;

	private long _stAt;

	private float _best;

	private long _bestAt;

	private bool _waitInput;

	private long _keyUpAt;

	private int _marked;

	// run just this spot (route test, taken spots too); 0 = all open spots of the map
	private int _only;

	private int _fTries;

	// auto-move retries for the current leg (key = spot id * 100 + leg)
	private int _navLegKey;

	private int _navTries;

	private float _navBest;

	private long _navBestAt;

	// "test all" mode: taken spots too
	private bool _all;

	private int _reached;

	private readonly HashSet<int> _done = new HashSet<int>();

	private readonly List<string> _failNames = new List<string>();

	private bool _dismounted;

	private long _offAt;

	private long _dmAt;

	private int _dmTries;

	private int _shots;

	private int _fails;

	private readonly HashSet<int> _skip = new HashSet<int>();

	private string _msg = "";

	private string _last = "";

	public bool Running => _st != "";

	// running a run or a map tour
	private bool Busy => Running || _tourOn;

	// ---- map tour (like the chest map tour): checked maps in list order, teleport -> wait -> shoot the map ----

	private readonly HashSet<int> _tourSel = new HashSet<int>();

	private bool _tourOn;

	private readonly List<int> _tourMaps = new List<int>();

	private int _tourIdx;

	private int _tourMap;

	// "tp" teleporting, "wait" arrived (short wait), "run" shooting the map
	private string _tourSt = "";

	private long _tourT0;

	private long _tourUntil;

	private int _tourShots;

	private int _tourFails;

	private readonly List<string> _tourFailNames = new List<string>();

	private readonly Random _rnd = new Random();

	private string MapName(int scene)
	{
		Spot? sp = _spots.FirstOrDefault((Spot s) => s.Scene == scene);
		return (sp != null) ? sp.Map : scene.ToString(CultureInfo.InvariantCulture);
	}

	private int OpenCount(int scene)
	{
		return _spots.Count((Spot s) => s.Scene == scene && s.Open);
	}

	private string TourLine(int scene)
	{
		List<Spot> l = _spots.Where((Spot s) => s.Scene == scene).ToList();
		string mark = (_tourOn && scene == _tourMap) ? "▶ " : "";
		return mark + F("{0}  안 찍음 {1} / 전체 {2}", MapName(scene), l.Count((Spot s) => s.Open), l.Count);
	}

	private void StartTour()
	{
		if (Busy)
		{
			return;
		}
		Load();
		_tourMaps.Clear();
		foreach (int m in MapIds().OrderBy((int m) => m))
		{
			if (_tourSel.Contains(m))
			{
				_tourMaps.Add(m);
			}
		}
		if (_tourMaps.Count == 0)
		{
			_msg = L("맵을 체크하세요");
			return;
		}
		Unmark();
		_tourOn = true;
		_tourIdx = -1;
		_tourShots = 0;
		_tourFails = 0;
		_tourFailNames.Clear();
		_msg = "";
		Event(F("맵 돌기 시작: {0}", string.Join(", ", _tourMaps.Select(MapName))));
		TourNext();
	}

	private void StopAll(string why)
	{
		_tourOn = false;
		_tourSt = "";
		if (Running)
		{
			Stop(why);
		}
		else
		{
			_msg = why;
			Event(why);
		}
	}

	private int CurScene()
	{
		int.TryParse(Call("__tk_ph_scene()"), out var v);
		return v;
	}

	private void TourNext()
	{
		long now = Environment.TickCount64;
		while (++_tourIdx < _tourMaps.Count)
		{
			int m = _tourMaps[_tourIdx];
			_tourMap = m;
			Load();
			if (OpenCount(m) == 0)
			{
				Event(F("[맵 {0}/{1}] {2}: 안 찍은 명소 없음 → 건너뜀", _tourIdx + 1, _tourMaps.Count, MapName(m)));
				continue;
			}
			if (CurScene() == m)
			{
				_tourSt = "wait";
				_tourUntil = now + 1000;
				Event(F("[맵 {0}/{1}] {2}: 이미 이 맵 → 바로 촬영", _tourIdx + 1, _tourMaps.Count, MapName(m)));
				return;
			}
			int.TryParse(Call("__tk_ph_portal(" + m.ToString(CultureInfo.InvariantCulture) + ")"), out var portal);
			if (portal <= 0)
			{
				Event(F("[맵 {0}/{1}] {2}: 해금된 포탈이 없어 건너뜀", _tourIdx + 1, _tourMaps.Count, MapName(m)));
				continue;
			}
			string r = Call(string.Format(CultureInfo.InvariantCulture, "__tk_ph_tp({0},{1})", m, portal));
			if (r.StartsWith("err"))
			{
				Event(F("[맵 {0}/{1}] {2}: 순간이동 요청 오류 ({3}) → 건너뜀", _tourIdx + 1, _tourMaps.Count, MapName(m), r.Substring(3).Trim()));
				continue;
			}
			_tourSt = "tp";
			_tourT0 = now;
			Event(F("[맵 {0}/{1}] {2}: 포탈 {3}로 순간이동", _tourIdx + 1, _tourMaps.Count, MapName(m), portal));
			return;
		}
		_tourOn = false;
		_tourSt = "";
		_msg = F("고른 맵 다 돌았어요 · 찍음 {0} · 못 찍음 {1}", _tourShots, _tourFails) + ((_tourFailNames.Count > 0) ? (L(" · 못 찍은 곳: ") + string.Join(", ", _tourFailNames)) : "");
		Event(_msg);
	}

	private void TourTick(long now)
	{
		switch (_tourSt)
		{
		case "tp":
			if (CurScene() == _tourMap)
			{
				int wait = 5000 + _rnd.Next(5001);
				_tourSt = "wait";
				_tourUntil = now + wait;
				Event(F("{0} 도착 → {1}초 뒤 촬영", MapName(_tourMap), (wait / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)));
			}
			else if (now - _tourT0 > 60000)
			{
				Event(F("{0}: 60초 안에 도착 안 함 → 다음 맵", MapName(_tourMap)));
				TourNext();
			}
			break;
		case "wait":
			if (now >= _tourUntil)
			{
				_all = false;
				StartRun(0);
				if (Running)
				{
					_tourSt = "run";
				}
				else
				{
					Event(F("{0}: 촬영을 시작 못 함 ({1}) → 다음 맵", MapName(_tourMap), _msg));
					TourNext();
				}
			}
			break;
		case "run":
			if (!Running)
			{
				// the map run ended (all done or stopped by an error): next map
				_tourShots += _shots;
				_tourFails += _fails;
				_tourFailNames.AddRange(_failNames);
				TourNext();
			}
			break;
		}
	}

	public PhotoSpot(IPluginServices s, Func<string, string> l, Func<(bool, float, float, float)> myPos)
	{
		_s = s;
		L = l;
		_myPos = myPos;
	}

	public void Init()
	{
		LoadRoutes();
		LoadPosCache();
		Build();
	}

	public void Open()
	{
		try
		{
			if (!Running)
			{
				Load();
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
		_tourOn = false;
		if (_keyUpAt != 0L)
		{
			Keys.Up();
			_keyUpAt = 0L;
		}
		Stop("");
		try
		{
			RecStop();
		}
		catch
		{
		}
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
		// Half hub card: keep it short (a long NoWrap status widens the card and pushes the hub)
		if (_tourOn)
		{
			return F("맵 {0}/{1} · 찍음 {2}", _tourIdx + 1, _tourMaps.Count, _tourShots + _shots);
		}
		if (!Running)
		{
			return F("안 찍음 {0}곳", _spots.Count((Spot s) => s.Open));
		}
		return F("진행 중 · 찍음 {0}", _shots);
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

	private static string D(double v)
	{
		return v.ToString("0.###", CultureInfo.InvariantCulture);
	}

	private void Event(string s)
	{
		_last = DateTime.Now.ToString("HH:mm:ss ") + s;
		try
		{
			_s.Log.Info("[Toolkit] photo: " + s);
		}
		catch
		{
		}
	}

	private string Call(string chunk)
	{
		if (!_s.Lua.Ready)
		{
			return "err Lua";
		}
		_s.Lua.DoString("rawset(_G,'__tk_ph_out','') if rawget(_G,'__tk_ph_list') == nil then rawset(_G,'__tk_ph_out','nohelper') end");
		if ((_s.Lua.ReadGlobalString("__tk_ph_out") ?? "") == "nohelper")
		{
			_s.Lua.DoString(HelperLua);
		}
		_s.Lua.DoString("rawset(_G,'__tk_ph_out','') " + chunk);
		return _s.Lua.ReadGlobalString("__tk_ph_out") ?? "";
	}

	// ---- spot list / routes ----

	private bool Load()
	{
		string text = Call("__tk_ph_list()");
		int bar = text.IndexOf('|');
		if (text.StartsWith("err") || bar < 0)
		{
			_msg = L("명소 목록을 못 읽었어요");
			return false;
		}
		int.TryParse(text.Substring(0, bar), out _scene);
		List<Spot> list = new List<Spot>();
		HashSet<int> seen = new HashSet<int>();
		bool cacheChanged = false;
		foreach (string row in text.Substring(bar + 1).Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] p = row.Split(',');
			if (p.Length < 9 || !int.TryParse(p[0], out var scene) || !int.TryParse(p[1], out var id) || !seen.Add(id))
			{
				continue;
			}
			Spot sp = new Spot
			{
				Scene = scene,
				Id = id,
				Name = p[5].Trim(),
				Open = p[6].Trim() != "0",
				Map = p[8].Trim()
			};
			int.TryParse(p[7], out sp.Uid);
			sp.HasPos = float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out sp.X) & float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out sp.Y) & float.TryParse(p[4], NumberStyles.Float, CultureInfo.InvariantCulture, out sp.Z);
			if (sp.HasPos && sp.Uid == 0 && scene == _scene)
			{
				if (!_posCache.TryGetValue(id, out var c) || Math.Abs(c[0] - sp.X) > 0.01f || Math.Abs(c[2] - sp.Z) > 0.01f)
				{
					_posCache[id] = new float[3] { sp.X, sp.Y, sp.Z };
					cacheChanged = true;
				}
			}
			else if (!sp.HasPos && _posCache.TryGetValue(id, out var c2))
			{
				sp.X = c2[0];
				sp.Y = c2[1];
				sp.Z = c2[2];
				sp.HasPos = true;
			}
			if (sp.Name == "")
			{
				sp.Name = id.ToString(CultureInfo.InvariantCulture);
			}
			if (sp.Map == "")
			{
				sp.Map = scene.ToString(CultureInfo.InvariantCulture);
			}
			list.Add(sp);
		}
		if (cacheChanged)
		{
			SavePosCache();
		}
		var (ok, x, y, z) = _myPos();
		int cur = _scene;
		list = list.OrderBy((Spot s) => s.Scene != cur).ThenBy((Spot s) => s.Scene).ThenBy((Spot s) => (s.Scene == cur && ok && s.HasPos) ? Dist2(s, x, y, z) : (double.MaxValue / 2 + s.Id)).ToList();
		_spots = list;
		if (_viewScene == 0 || _loadedScene != _scene || _spots.All((Spot s) => s.Scene != _viewScene))
		{
			_viewScene = _scene;
		}
		_loadedScene = _scene;
		if (Selected == null)
		{
			_selId = MapSpots().FirstOrDefault()?.Id ?? 0;
		}
		return true;
	}

	private void LoadPosCache()
	{
		_posCache.Clear();
		try
		{
			byte[] b = _s.Data.Read(PosCacheFile);
			if (b == null)
			{
				return;
			}
			foreach (string line in Encoding.UTF8.GetString(b).Split((char)10))
			{
				string[] p = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
				if (p.Length >= 4 && int.TryParse(p[0], out var id) && float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
				{
					_posCache[id] = new float[3] { x, y, z };
				}
			}
		}
		catch
		{
		}
	}

	private void SavePosCache()
	{
		StringBuilder sb = new StringBuilder();
		foreach (KeyValuePair<int, float[]> kv in _posCache)
		{
			sb.Append(kv.Key).Append(' ').Append(D(kv.Value[0])).Append(' ').Append(D(kv.Value[1])).Append(' ').Append(D(kv.Value[2])).Append((char)10);
		}
		try
		{
			_s.Data.Write(PosCacheFile, Encoding.UTF8.GetBytes(sb.ToString()));
		}
		catch
		{
		}
	}

	private static double Dist2(Spot s, float x, float y, float z)
	{
		return (s.X - x) * (s.X - x) + (s.Y - y) * (s.Y - y) + (s.Z - z) * (s.Z - z);
	}

	// Bundled routes (photo_routes_default.txt, recorded in game 12-05) for everyone; a route of the same spot
	// in this PC's photo_routes.txt replaces the bundled one.
	private void LoadRoutes()
	{
		_routes.Clear();
		try
		{
			using System.IO.Stream? stream = typeof(PhotoSpot).Assembly.GetManifestResourceStream("photo_routes_default.txt");
			if (stream != null)
			{
				using System.IO.StreamReader reader = new System.IO.StreamReader(stream, Encoding.UTF8);
				foreach (KeyValuePair<int, List<float[]>> kv in ParseRoutes(reader.ReadToEnd()))
				{
					_routes[kv.Key] = kv.Value;
				}
			}
		}
		catch
		{
		}
		try
		{
			byte[] b = _s.Data.Read(RouteFile);
			if (b != null)
			{
				foreach (KeyValuePair<int, List<float[]>> kv in ParseRoutes(Encoding.UTF8.GetString(b)))
				{
					_routes[kv.Key] = kv.Value;
				}
			}
		}
		catch
		{
		}
	}

	private static Dictionary<int, List<float[]>> ParseRoutes(string text)
	{
		Dictionary<int, List<float[]>> r = new Dictionary<int, List<float[]>>();
		foreach (string line in text.Split((char)10))
		{
			string[] p = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
			if (p.Length >= 4 && int.TryParse(p[0], out var id) && float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
			{
				if (!r.TryGetValue(id, out var l))
				{
					l = (r[id] = new List<float[]>());
				}
				l.Add(new float[4] { x, y, z, (p.Length < 5) ? 0f : ((p[4] == "d") ? 1f : ((p[4] == "j") ? 2f : ((p[4] == "ja") ? 3f : 0f))) });
			}
		}
		return r;
	}

	private void SaveRoutes()
	{
		StringBuilder sb = new StringBuilder();
		foreach (KeyValuePair<int, List<float[]>> kv in _routes)
		{
			foreach (float[] p in kv.Value)
			{
				sb.Append(kv.Key).Append(' ').Append(D(p[0])).Append(' ')
					.Append(D(p[1]))
					.Append(' ')
					.Append(D(p[2]))
					.Append(FlagText(p))
					.Append('\n');
			}
		}
		try
		{
			_s.Data.Write(RouteFile, Encoding.UTF8.GetBytes(sb.ToString()));
		}
		catch
		{
		}
	}

	private int RouteCount(int id)
	{
		if (!_routes.TryGetValue(id, out var l))
		{
			return 0;
		}
		return l.Count;
	}

	private Spot? Selected => _spots.FirstOrDefault((Spot s) => s.Id == _selId && s.Scene == _viewScene);

	private List<Spot> MapSpots()
	{
		return _spots.Where((Spot s) => s.Scene == _viewScene).ToList();
	}

	private List<int> MapIds()
	{
		return _spots.Select((Spot s) => s.Scene).Distinct().ToList();
	}

	private string MapItem(int scene)
	{
		List<Spot> l = _spots.Where((Spot s) => s.Scene == scene).ToList();
		string name = (l.Count > 0) ? l[0].Map : scene.ToString(CultureInfo.InvariantCulture);
		return F("{0} ({1}/{2})", name, l.Count((Spot s) => s.Open), l.Count);
	}

	private void PickMap(int i)
	{
		List<int> maps = MapIds();
		if (i >= 0 && i < maps.Count)
		{
			_viewScene = maps[i];
			_selId = MapSpots().FirstOrDefault()?.Id ?? 0;
		}
	}

	private void AddPoint()
	{
		AddPoint(dismount: false);
	}

	private void AddDismountPoint()
	{
		AddPoint(dismount: true);
	}

	private static int Flag(float[] p)
	{
		return (p.Length >= 4) ? (int)p[3] : 0;
	}

	private static string FlagText(float[] p)
	{
		return Flag(p) switch
		{
			1 => " d",
			2 => " j",
			3 => " ja",
			_ => ""
		};
	}

	private int DismountCount(int id)
	{
		return FlagCount(id, 1);
	}

	private int FlagCount(int id, int flag)
	{
		if (!_routes.TryGetValue(id, out var l))
		{
			return 0;
		}
		return l.Count((float[] p) => Flag(p) == flag);
	}

	private string RouteInfo(Spot sp)
	{
		string s = F("{0} · 경로 점 {1}개", sp.Name, RouteCount(sp.Id));
		int d = FlagCount(sp.Id, 1);
		int j = FlagCount(sp.Id, 2) + FlagCount(sp.Id, 3);
		if (d > 0)
		{
			s += F(" · 내리기 {0}", d);
		}
		if (j > 0)
		{
			s += F(" · 점프 {0}", j);
		}
		return s;
	}

	// ---- route recording: points every RecStepM while moving, jumps (game state) and dismounts ----

	private const float RecStepM = 2.5f;

	private bool _rec;

	private int _recSpot;

	private string _recName = "";

	private float[]? _recLast;

	private int _recRide;

	private int _recJumps;

	private int _recDismounts;

	private void RecToggle()
	{
		if (_rec)
		{
			RecStop();
		}
		else
		{
			RecStart();
		}
	}

	private void RecStart()
	{
		Spot sp = Selected;
		var (ok, x, y, z) = _myPos();
		if (sp == null || !ok || Running)
		{
			_msg = L("명소를 고르고 자동 이동으로 갈 수 있는 곳에 서서 누르세요");
			return;
		}
		string r = Call("__tk_ph_rec_start()");
		if (r != "ok")
		{
			_msg = L("녹화 시작 오류: ") + r;
			return;
		}
		Unmark();
		_routes[sp.Id] = new List<float[]> { new float[4] { x, y, z, 0f } };
		_rec = true;
		_recSpot = sp.Id;
		_recName = sp.Name;
		_recLast = new float[3] { x, y, z };
		int.TryParse(Call("__tk_ph_riding()"), out _recRide);
		_recJumps = 0;
		_recDismounts = 0;
		_msg = "";
		Event(F("{0}: 경로 녹화 시작 (예전 경로는 지움)", sp.Name));
	}

	private void RecStop()
	{
		if (!_rec)
		{
			return;
		}
		RecTick();
		Call("__tk_ph_rec_stop()");
		_rec = false;
		SaveRoutes();
		Event(F("{0}: 경로 녹화 끝 · 점 {1}개 · 점프 {2} · 내리기 {3}", _recName, RouteCount(_recSpot), _recJumps, _recDismounts));
	}

	private void RecAdd(float x, float y, float z, int flag)
	{
		if (!_routes.TryGetValue(_recSpot, out var l))
		{
			l = (_routes[_recSpot] = new List<float[]>());
		}
		l.Add(new float[4] { x, y, z, flag });
		_recLast = new float[3] { x, y, z };
	}

	private void RecTick()
	{
		// jumps seen by the per-frame recorder since the last tick (in order)
		foreach (string row in Call("__tk_ph_rec_take()").Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] p = row.Split(',');
			if (p.Length >= 4 && float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var jx) && float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var jy) && float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var jz))
			{
				RecAdd(jx, jy, jz, (p[3].Trim() == "1") ? 3 : 2);
				_recJumps++;
			}
		}
		var (ok, x, y, z) = _myPos();
		if (!ok)
		{
			return;
		}
		int.TryParse(Call("__tk_ph_riding()"), out var ride);
		if (_recRide > 0 && ride <= 0)
		{
			RecAdd(x, y, z, 1);
			_recDismounts++;
		}
		_recRide = ride;
		if (_recLast == null || Math.Sqrt((x - _recLast[0]) * (x - _recLast[0]) + (z - _recLast[2]) * (z - _recLast[2])) >= RecStepM || Math.Abs(y - _recLast[1]) >= RecStepM)
		{
			RecAdd(x, y, z, 0);
		}
	}

	private void AddPoint(bool dismount)
	{
		Spot sp = Selected;
		var (ok, x, y, z) = _myPos();
		if (sp == null || !ok)
		{
			_msg = L("명소를 고르고 그 경로 위에 서서 누르세요");
			return;
		}
		if (!_routes.TryGetValue(sp.Id, out var l))
		{
			l = (_routes[sp.Id] = new List<float[]>());
		}
		l.Add(new float[4] { x, y, z, dismount ? 1f : 0f });
		SaveRoutes();
		Event(F("{0}: 경로 {1}번 점 기록 ({2}, {3}, {4})", sp.Name, l.Count, D(x), D(y), D(z)) + (dismount ? L(" · 여기서 내리기") : ""));
	}

	// Show the selected spot's photo point with the game's guide marker (screen + map), to walk there and record a route.
	private void Mark()
	{
		Spot sp = Selected;
		if (sp == null || !sp.HasPos)
		{
			_msg = L("위치를 모르는 명소예요");
			return;
		}
		string r = Call(string.Format(CultureInfo.InvariantCulture, "__tk_ph_mark({0},{1},{2},{3})", sp.Scene, D(sp.X), D(sp.Y), D(sp.Z)));
		if (r != "ok")
		{
			_msg = L("위치 표시 오류: ") + r;
			return;
		}
		_marked = sp.Id;
		Event(F("{0}: 위치 표시", sp.Name));
	}

	private void Unmark()
	{
		if (_marked != 0)
		{
			Call("__tk_ph_mark()");
			_marked = 0;
		}
	}

	private void ClearRoute()
	{
		Spot sp = Selected;
		if (sp != null && _routes.Remove(sp.Id))
		{
			SaveRoutes();
			Event(F("{0}: 경로 지움", sp.Name));
		}
	}

	private string SpotItem(Spot sp)
	{
		string s = sp.Open ? sp.Name : (sp.Name + L(" (찍음)"));
		var (ok, x, y, z) = _myPos();
		if (sp.HasPos && ok && sp.Scene == _scene)
		{
			s += F(" · {0}m", Math.Round(Math.Sqrt(Dist2(sp, x, y, z))));
		}
		else if (!sp.HasPos)
		{
			s += L(" · 위치 모름");
		}
		int n = RouteCount(sp.Id);
		if (n > 0)
		{
			s += F(" · 경로 {0}점", n);
		}
		return s;
	}

	// ---- run ----

	private void Start()
	{
		_all = false;
		StartRun(0);
	}

	// Test run: every spot of the map with a known position, taken ones too (arrival only, no photo).
	// Result at the end: reached / shot / failed (with names) for route recording.
	private void StartAll()
	{
		_all = true;
		StartRun(0);
	}

	private void StartOne()
	{
		Spot sp = Selected;
		if (sp == null || !sp.HasPos)
		{
			_msg = L("위치를 모르는 명소예요");
			return;
		}
		if (sp.Scene != _scene)
		{
			_msg = L("다른 맵 명소예요 · 그 맵에 가서 실행하세요");
			return;
		}
		_all = false;
		StartRun(sp.Id);
	}

	private void StartRun(int only)
	{
		if (Running)
		{
			return;
		}
		if (!Load())
		{
			return;
		}
		_only = only;
		Unmark();
		Mover.Install(_s);
		_runScene = _scene;
		_shots = 0;
		_fails = 0;
		_reached = 0;
		_skip.Clear();
		_done.Clear();
		_failNames.Clear();
		_st = "pick";
		Event(_all ? L("전부 이동 시험 시작 (찍은 곳 포함)") : L("자동 촬영 시작"));
	}

	private void Stop(string why)
	{
		if (!Running)
		{
			return;
		}
		string st = _st;
		_st = "";
		Mover.Stop();
		try
		{
			Call("__tk_ph_jump_cancel()");
			Call("__tk_ph_stop()");
			if (st == "opt" || st == "cam" || st == "shot" || st == "close")
			{
				Call("__tk_ph_close(2)");
			}
		}
		catch
		{
		}
		_cur = null;
		_msg = why;
		if (why != "")
		{
			Event(why);
		}
	}

	private void Go(string st, long now)
	{
		_st = st;
		_stAt = now;
	}

	private void Fail(string why, long now)
	{
		Spot sp = _cur;
		Mover.Stop();
		Call("__tk_ph_jump_cancel()");
		Call("__tk_ph_stop()");
		if (_st == "opt" || _st == "cam" || _st == "shot" || _st == "close" || _st == "verify")
		{
			Call("__tk_ph_close(2)");
		}
		if (sp != null)
		{
			_skip.Add(sp.Id);
			_fails++;
			_failNames.Add(sp.Name);
			Event(F("{0}: {1} → 건너뜀", sp.Name, why));
		}
		_cur = null;
		Go("pick", now);
	}

	public void Tick()
	{
		if (_rec && _s.Lua.Ready)
		{
			RecTick();
		}
		if (_tourOn && _tourSt != "run" && _s.Lua.Ready)
		{
			TourTick(Environment.TickCount64);
			return;
		}
		if (_tourOn && _tourSt == "run" && !Running && _s.Lua.Ready)
		{
			TourTick(Environment.TickCount64);
			return;
		}
		if (!Running || !_s.Lua.Ready)
		{
			return;
		}
		long now = Environment.TickCount64;
		switch (_st)
		{
		case "pick":
			Pick(now);
			break;
		case "nav":
			NavTick(now);
			break;
		case "dismount":
			DismountTick(now);
			break;
		case "opt":
			OptTick(now);
			break;
		case "cam":
			if (now - _stAt >= 2000)
			{
				string r = Call("__tk_ph_shot()");
				if (r == "noview" && _fTries < 2)
				{
					// F did not open the camera: try again
					Go("opt", now);
				}
				else if (r != "ok")
				{
					Fail(L("카메라를 못 열었어요") + " (" + r + ")", now);
				}
				else
				{
					_msg = F("{0}: 찍는 중", _cur?.Name ?? "");
					Go("shot", now);
				}
			}
			break;
		case "shot":
			if (now - _stAt >= 2500)
			{
				Call("__tk_ph_close(1)");
				Go("close", now);
			}
			break;
		case "close":
			if (now - _stAt >= 600)
			{
				Call("__tk_ph_close(2)");
				Go("verify", now);
			}
			break;
		case "verify":
			if (now - _stAt >= 1500)
			{
				Spot sp = _cur;
				Load();
				if (sp != null && _spots.Any((Spot s) => s.Id == sp.Id && s.Open))
				{
					Fail(L("찍었는데 완료가 안 됐어요"), now);
				}
				else
				{
					_shots++;
					if (sp != null)
					{
						_done.Add(sp.Id);
					}
					Event(F("{0}: 촬영 완료", sp?.Name ?? ""));
					_cur = null;
					Go("pick", now);
				}
			}
			break;
		}
	}

	private void Pick(long now)
	{
		if (!Load())
		{
			Stop(L("명소 목록을 못 읽어서 멈췄어요"));
			return;
		}
		if (_scene != _runScene)
		{
			Stop(L("맵이 바뀌어서 멈췄어요"));
			return;
		}
		Spot best = null;
		double bd = double.MaxValue;
		var (ok, x, y, z) = _myPos();
		if (_only != 0 && (_skip.Contains(_only) || _shots > 0 || _spots.All((Spot s) => s.Id != _only)))
		{
			Stop(L("고른 명소 실행 끝"));
			return;
		}
		foreach (Spot sp in _spots)
		{
			if (sp.Scene != _runScene)
			{
				continue;
			}
			if ((_only != 0) ? (sp.Id == _only) : ((sp.Open || _all) && sp.HasPos && !_skip.Contains(sp.Id) && !_done.Contains(sp.Id)))
			{
				double d = ok ? Dist2(sp, x, y, z) : sp.Id;
				if (d < bd)
				{
					bd = d;
					best = sp;
				}
			}
		}
		if (best == null)
		{
			int noPos = _spots.Count((Spot s) => s.Scene == _runScene && (s.Open || _all) && !s.HasPos);
			if (_all)
			{
				Stop(F("전부 시험 끝 · 성공 {0} (도착 {1} · 촬영 {2}) · 실패 {3} · 위치 모름 {4}", _reached + _shots, _reached, _shots, _fails, noPos)
					+ ((_failNames.Count > 0) ? (L(" · 실패: ") + string.Join(", ", _failNames)) : ""));
			}
			else
			{
				Stop(F("이 맵 끝 · 찍음 {0} · 못 찍음 {1} · 위치 모름 {2}", _shots, _fails, noPos));
			}
			return;
		}
		_cur = best;
		_legs = new List<Leg>();
		if (_routes.TryGetValue(best.Id, out var route))
		{
			for (int i = 0; i < route.Count; i++)
			{
				_legs.Add(new Leg
				{
					X = route[i][0],
					Y = route[i][1],
					Z = route[i][2],
					Walk = (i > 0),
					Dismount = (Flag(route[i]) == 1),
					Jump = (Flag(route[i]) == 2),
					AirJump = (Flag(route[i]) == 3)
				});
			}
		}
		_legs.Add(new Leg
		{
			X = best.X,
			Y = best.Y,
			Z = best.Z,
			Final = true,
			Walk = (_legs.Count > 0)
		});
		Event(F("{0}: 출발 ({1}m{2})", best.Name, Math.Round(Math.Sqrt(bd)), (_legs.Count > 1) ? F(" · 경로 {0}점", _legs.Count - 1) : ""));
		StartLeg(0, now);
	}

	private void StartLeg(int i, long now)
	{
		if (i > 0 && i - 1 < _legs.Count && _legs[i - 1].Dismount && !_dismounted)
		{
			// reached a "get off here" point: dismount first, then go on
			Mover.Stop();
			_dismounted = true;
			_leg = i;
			_offAt = 0L;
			_dmTries = 0;
			_dmAt = 0L;
			Go("dismount", now);
			return;
		}
		_dismounted = false;
		_leg = i;
		_waitInput = false;
		if (i >= _legs.Count)
		{
			Arrived(now);
			return;
		}
		Leg leg = _legs[i];
		if (leg.Walk)
		{
			if (leg.Jump || leg.AirJump)
			{
				Call(string.Format(CultureInfo.InvariantCulture, "__tk_ph_jump_at({0},{1},{2},900)", D(leg.X), D(leg.Z), leg.AirJump ? 1 : 0));
			}
			StartWalk(now);
			return;
		}
		string r = Call(string.Format(CultureInfo.InvariantCulture, "__tk_ph_go({0},{1},{2},{3})", _scene, D(leg.X), D(leg.Y), D(leg.Z)));
		if (r.StartsWith("err"))
		{
			Fail(L("자동 이동 오류: ") + r.Substring(3).Trim(), now);
			return;
		}
		Event(F("{0}: {1}번째 구간 자동 이동 {2}", _cur?.Name ?? "", i + 1, (r == "yes") ? L("시작") : L("거부됨")));
		if (_navLegKey != (_cur?.Id ?? 0) * 100 + i)
		{
			_navLegKey = (_cur?.Id ?? 0) * 100 + i;
			_navTries = 0;
		}
		_navBest = float.MaxValue;
		_navBestAt = now;
		Go("nav", now);
	}

	private void StartWalk(long now)
	{
		if (!Mover.Install(_s))
		{
			Fail(L("이동 입력 연결 실패"), now);
			return;
		}
		_best = float.MaxValue;
		_bestAt = now;
		Go("walk", now);
	}

	private float LegDist(Leg leg)
	{
		var (ok, x, _, z) = _myPos();
		if (!ok)
		{
			return -1f;
		}
		return (float)Math.Sqrt((leg.X - x) * (leg.X - x) + (leg.Z - z) * (leg.Z - z));
	}

	private void NavTick(long now)
	{
		Leg leg = _legs[_leg];
		float d = LegDist(leg);
		if (d < 0f)
		{
			return;
		}
		if (d <= (leg.Final ? 1.5f : 3f))
		{
			Call("__tk_ph_stop()");
			StartLeg(_leg + 1, now);
			return;
		}
		if (now - Mover.LastUserInput < 2500)
		{
			// the player is moving by hand: wait, then start the auto-move again
			_waitInput = true;
			_stAt = now;
			_msg = L("직접 이동 중 - 손을 떼면 다시 출발");
			return;
		}
		if (_waitInput)
		{
			StartLeg(_leg, now);
			return;
		}
		_msg = F("{0}: 자동 이동 중 ({1}m)", _cur?.Name ?? "", Math.Round(d));
		if (now - _stAt > 180000)
		{
			Fail(L("자동 이동이 너무 오래 걸려요"), now);
			return;
		}
		if (d < _navBest - 1f)
		{
			_navBest = d;
			_navBestAt = now;
		}
		if (now - _stAt < 3000 || Call("__tk_ph_pf()") == "true")
		{
			return;
		}
		// the game may report no path-finding while it is still moving (mount, jump): wait while getting closer
		if (now - _navBestAt < 4000)
		{
			return;
		}
		if (d > WalkMaxM && _navTries < 2)
		{
			_navTries++;
			Event(F("{0}: 자동 이동이 멈춤 ({1}m 남음) → 다시 시도 {2}번째", _cur?.Name ?? "", Math.Round(d), _navTries));
			StartLeg(_leg, now);
			return;
		}
		if (d <= WalkMaxM)
		{
			// auto-move refused or ended short: walk the rest straight
			Event(F("{0}: 자동 이동이 멈춤 ({1}m 남음) → 걸어감", _cur?.Name ?? "", Math.Round(d)));
			leg.Walk = true;
			StartWalk(now);
			return;
		}
		Fail(F("자동 이동이 안 되는 곳 ({0}m 남음) · 경로를 기록해 주세요", Math.Round(d)), now);
	}

	// StopRide every 0.8 s until off the mount for 1 s (same as the chest wall code), max 10 s.
	private void DismountTick(long now)
	{
		int.TryParse(Call("__tk_ph_riding()"), out var ride);
		if (ride <= 0)
		{
			if (_offAt == 0L)
			{
				_offAt = now;
			}
			else if (now - _offAt >= 1000)
			{
				Event(F("{0}: 탈것에서 내림 ({1}번 시도)", _cur?.Name ?? "", _dmTries));
				StartLeg(_leg, now);
			}
			return;
		}
		_offAt = 0L;
		if (now - _stAt > 20000)
		{
			Fail(L("탈것에서 못 내렸어요"), now);
			return;
		}
		if (now - _dmAt >= 800)
		{
			Call("__tk_ph_dismount()");
			_dmTries++;
			_dmAt = now;
			_msg = F("{0}: 탈것에서 내리는 중", _cur?.Name ?? "");
		}
	}

	// At the stand point: click the game's own '촬영' option.
	private void OptTick(long now)
	{
		Spot sp = _cur;
		if (sp == null)
		{
			Go("pick", now);
			return;
		}
		if (Call("__tk_ph_opt(" + sp.Id.ToString(CultureInfo.InvariantCulture) + "," + sp.Uid.ToString(CultureInfo.InvariantCulture) + ")") != "yes")
		{
			if (now - _stAt > 10000)
			{
				Fail(L("촬영 버튼이 안 떠요"), now);
			}
			return;
		}
		string r = Call("__tk_ph_cam(" + sp.Id.ToString(CultureInfo.InvariantCulture) + ")");
		if (r != "ok")
		{
			Fail(L("카메라를 못 열었어요") + " (" + r + ")", now);
			return;
		}
		_fTries++;
		r = Call("__tk_ph_click(" + sp.Id.ToString(CultureInfo.InvariantCulture) + "," + sp.Uid.ToString(CultureInfo.InvariantCulture) + ")");
		if (r != "ok")
		{
			Fail(L("촬영 버튼을 못 눌렀어요") + " (" + r + ")", now);
			return;
		}
		_msg = F("{0}: 촬영 버튼 눌러 촬영 모드", sp.Name);
		Go("cam", now);
	}

	// Every frame: release the F key; while walking, steer the anchor mover toward the current leg.
	public void Motion(long now)
	{
		if (_keyUpAt != 0L && now >= _keyUpAt)
		{
			Keys.Up();
			_keyUpAt = 0L;
		}
		if (_st != "walk")
		{
			return;
		}
		Leg leg = _legs[_leg];
		var (ok, x, y, z) = _myPos();
		if (!ok)
		{
			return;
		}
		float dx = leg.X - x;
		float dz = leg.Z - z;
		float dy = leg.Y - y;
		float d = (float)Math.Sqrt(dx * dx + dz * dz);
		if (d <= (leg.Final ? 0.8f : ((leg.Jump || leg.AirJump) ? 1.2f : 1.8f)))
		{
			if (leg.Final)
			{
				Mover.Stop();
			}
			StartLeg(_leg + 1, now);
			return;
		}
		if (now - Mover.LastUserInput < 2500)
		{
			Mover.Stop();
			_bestAt = now;
			_msg = L("직접 이동 중 - 손을 떼면 다시 걸어요");
			return;
		}
		// progress in 3D: climbing a wall changes height while the flat distance stays the same
		float d3 = (float)Math.Sqrt(d * d + dy * dy);
		if (d3 < _best - 0.3f)
		{
			_best = d3;
			_bestAt = now;
		}
		else if (now - _bestAt > 12000)
		{
			Mover.Stop();
			if (!leg.Final && d <= 5f)
			{
				// close enough to a middle point (railing, step edge): take it as reached
				Event(F("{0}: {1}번 점 근처에서 막힘 ({2}m) → 다음 점으로", _cur?.Name ?? "", _leg + 1, Math.Round(d, 1)));
				StartLeg(_leg + 1, now);
				return;
			}
			if (leg.Final && d <= 3f)
			{
				// near the stand point: the photo button may already show, try it
				Event(F("{0}: 촬영 지점 근처에서 막힘 ({1}m) → 버튼 확인", _cur?.Name ?? "", Math.Round(d, 1)));
				StartLeg(_leg + 1, now);
				return;
			}
			Fail(leg.Final ? F("촬영 지점으로 걷다 막힘 (가로 {0}m · 높이 차 {1}m)", Math.Round(d, 1), Math.Round(dy, 1)) : F("{0}번 점으로 걷다 막힘 (가로 {1}m · 높이 차 {2}m)", _leg + 1, Math.Round(d, 1), Math.Round(dy, 1)), now);
			return;
		}
		Mover.Drive(dx, dz, (d < 3f) ? 0.5f : 1f);
		_msg = F("{0}: 걸어가는 중 ({1}m)", _cur?.Name ?? "", Math.Round(d, 1));
	}

	private void Arrived(long now)
	{
		Spot sp = _cur;
		if (sp == null)
		{
			Go("pick", now);
			return;
		}
		if (!sp.Open)
		{
			if (_only != 0)
			{
				Stop(F("{0}: 도착 (이미 찍은 명소라 촬영 안 함)", sp.Name));
				return;
			}
			_reached++;
			_done.Add(sp.Id);
			Event(F("{0}: 도착 확인 (찍은 곳)", sp.Name));
			_cur = null;
			Go("pick", now);
			return;
		}
		_fTries = 0;
		_msg = F("{0}: 촬영 버튼(F) 기다리는 중", sp.Name);
		Go("opt", now);
	}

	// ---- UI ----

	private string StateText()
	{
		if (_tourOn && _tourSt == "tp")
		{
			return F("맵 돌기 {0}/{1} · {2}(으)로 순간이동 중", _tourIdx + 1, _tourMaps.Count, MapName(_tourMap));
		}
		if (_tourOn && _tourSt == "wait")
		{
			return F("맵 돌기 {0}/{1} · {2} · 곧 촬영", _tourIdx + 1, _tourMaps.Count, MapName(_tourMap));
		}
		if (Running)
		{
			if (_all)
			{
				return F("시험 중 · 도착 {0} · 촬영 {1} · 실패 {2} · {3}", _reached, _shots, _fails, _msg);
			}
			return F("진행 중 · 찍음 {0} · 못 찍음 {1} · {2}", _shots, _fails, _msg);
		}
		if (_msg != "")
		{
			return L("멈춤 · ") + _msg;
		}
		int cur = _scene;
		return F("이 맵 명소 {0}곳 · 안 찍음 {1}곳 · 전체 {2}곳 · 안 찍음 {3}곳", _spots.Count((Spot s) => s.Scene == cur), _spots.Count((Spot s) => s.Scene == cur && s.Open), _spots.Count, _spots.Count((Spot s) => s.Open));
	}

	private void Build()
	{
		Func<ColorRgba?> color = () => _s.Theme.Colors.TextMuted;
		List<HudElement> rows = new List<HudElement>
		{
			new RowElement(new HudElement[2]
			{
				new ButtonElement(() => L("고른 맵 자동 촬영"), StartTour, () => !Busy && _tourSel.Count > 0, null, null, 200f),
				new ButtonElement(() => L("중지"), delegate
				{
					StopAll(L("중지했어요"));
				}, () => Busy, null, null, 80f)
			}, 8f, RowJustify.Left),
			new TextElement(StateText, null, Emphasis: false, 480f),
			new TextElement(() => _last, color, Emphasis: false, 480f, TextAlign.Left, Shadow: false, 11),
			new SeparatorElement(),
			new TextElement(() => L("맵 선택 (위에서 아래 순서로 돌아요)"), null, Emphasis: false, 480f)
		};
		foreach (int scene in new int[4] { 7, 9, 10, 11 })
		{
			int m = scene;
			rows.Add(new RowElement(new HudElement[2]
			{
				new ToggleElement(() => "", () => _tourSel.Contains(m), delegate(bool v)
				{
					if (!Busy)
					{
						if (v)
						{
							_tourSel.Add(m);
						}
						else
						{
							_tourSel.Remove(m);
						}
					}
				}),
				new TextElement(() => TourLine(m), null, Emphasis: false, 450f)
			}, 8f, RowJustify.Left));
		}
		rows.Add(new RowElement(new HudElement[3]
		{
			new ButtonElement(() => L("모두 선택"), delegate
			{
				if (!Busy)
				{
					_tourSel.UnionWith(new int[4] { 7, 9, 10, 11 });
				}
			}, () => !Busy, null, null, 90f),
			new ButtonElement(() => L("선택 해제"), delegate
			{
				if (!Busy)
				{
					_tourSel.Clear();
				}
			}, () => !Busy, null, null, 90f),
			new ButtonElement(() => L("목록 새로"), delegate
			{
				Load();
			}, () => !Busy, null, null, 90f)
		}, 8f, RowJustify.Left));
		rows.Add(new TextElement(() => L("맵마다 첫 번째 해금 포탈로 순간이동 → 도착 5~10초 뒤 → 안 찍은 명소를 가까운 순서로 자동 이동 → 촬영 버튼 눌러 찍고 닫기 → 다 끝나면 다음 맵. 못 가는 명소는 건너뜀"), color, Emphasis: false, 480f, TextAlign.Left, Shadow: false, 11));
		rows.Add(new SeparatorElement());
		rows.Add(new TextElement(() => L("명소 하나만 (못 찍은 곳 다시 해 보기 · 위치 확인)"), null, Emphasis: false, 480f));
		rows.Add(new RowElement(new HudElement[2]
		{
			new DropdownElement(() => MapIds().IndexOf(_viewScene), () => MapIds().Select(MapItem).ToArray(), PickMap, 170f),
			new DropdownElement(() => MapSpots().FindIndex((Spot s) => s.Id == _selId), () => MapSpots().Select(SpotItem).ToArray(), delegate(int v)
			{
				List<Spot> l = MapSpots();
				if (v >= 0 && v < l.Count)
				{
					_selId = l[v].Id;
				}
			}, 300f)
		}, 8f, RowJustify.Left));
		rows.Add(new RowElement(new HudElement[3]
		{
			new ButtonElement(() => L("이 명소 실행"), StartOne, () => !Busy && Selected != null, null, null, 120f),
			new ButtonElement(() => L("위치 표시"), Mark, () => !Busy && Selected != null, null, () => _marked != 0 && Selected != null && _marked == Selected.Id, 110f),
			new ButtonElement(() => L("표시 끄기"), Unmark, () => _marked != 0, null, null, 100f)
		}, 8f, RowJustify.Left));
		rows.Add(new TextElement(() => L("[이 명소 실행]은 지금 있는 맵 명소만 돼요. 다른 맵이면 그 맵으로 가서 누르세요"), color, Emphasis: false, 480f, TextAlign.Left, Shadow: false, 11));
		HudElement root = new ColumnElement(rows.ToArray(), 6f);
		_win = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.photo", L("사진 명소"), new WindowRect((float)_s.Framework.ScreenWidth - 540f, 220f, 520f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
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
