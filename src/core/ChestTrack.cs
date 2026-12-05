using System;
using System.Collections.Generic;
using System.Globalization;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

// No-path chest tracker (3.6.1): marks the nearest unopened no-path chest of the current map with the
// game's own guide marker (goal_guide SetGuideGoals, PositionShare). No auto move. When the player opens it
// (interaction reply) or it is gone while near (already opened), it is recorded like the collector does
// and the next nearest one is marked.
internal sealed partial class Chest
{
	private const string TrackLua = @"
rawset(_G, '__tk_trk_set', function(sid, x, y, z)
  local ok, e = pcall(function()
    local info = Panda.ZGame.GoalPosInfo.New(E.GoalGuideSource.PositionShare, sid, -1, Z.GoalPosType.Position, Vector3.New(x, y, z))
    Z.VMMgr.GetVM('goal_guide').SetGuideGoals(E.GoalGuideSource.PositionShare, { info })
  end)
  rawset(_G, '__tk_ch_out', ok and 'ok' or ('err ' .. tostring(e)))
end)
rawset(_G, '__tk_ev_spark', function(x, y, z, rr)
  local o = {}
  pcall(function()
    for _, r in pairs(Z.TableMgr.GetTable('CollectionEntityTableMgr').GetDatas()) do
      local id, p = r.Id, r.Position
      if type(id) == 'number' and id >= 9000103 and id <= 9000110 and type(p) == 'table' then
        local dx, dy, dz = (p[1] or 0) - x, (p[2] or 0) - y, (p[3] or 0) - z
        if dx * dx + dy * dy + dz * dz <= rr * rr then
          local e = false
          pcall(function() e = Z.EntityMgr:GetEntity(r.UId * 65536 + 1024) ~= nil end)
          if e then o[#o + 1] = string.format('%d,%d,%.3f,%.3f,%.3f', r.UId, id, p[1] or 0, p[2] or 0, p[3] or 0) end
        end
      end
    end
  end)
  rawset(_G, '__tk_ch_out', table.concat(o, ';'))
end)
rawset(_G, '__tk_trk_clear', function()
  local vm = Z.VMMgr.GetVM('goal_guide')
  local ok = pcall(function() vm.SetGuideGoals(E.GoalGuideSource.PositionShare, {}) end)
  if not ok then pcall(function() vm.RemoveGuideGoalBySrcId(E.GoalGuideSource.PositionShare) end) end
  rawset(_G, '__tk_ch_out', ok and 'ok' or 'rm')
end)
rawset(_G, '__tk_trk_qoff', function()
  local r = 'none'
  pcall(function()
    local l = Z.DataMgr.Get('goal_guide_data'):GetGuideGoalsBySource(E.GoalGuideSource.Quest)
    if type(l) == 'table' and next(l) ~= nil then
      Z.VMMgr.GetVM('goal_guide').SetGuideGoals(E.GoalGuideSource.Quest, {})
      r = 'off'
    end
  end)
  rawset(_G, '__tk_ch_out', r)
end)
rawset(_G, '__tk_trk_qon', function()
  local ok = pcall(function() Z.VMMgr.GetVM('quest_goal_guide').UpdateSceneGuideGoal() end)
  rawset(_G, '__tk_ch_out', ok and 'ok' or 'err')
end)";

	private const long TrackTickMs = 500L;

	// The game drops the marker when we reach it; re-mark once we walk away again without opening.
	private const double TrackNearM = 12.0;

	private const double TrackRemarkM = 20.0;

	private bool _trkOn;

	private long _trkAt;

	private int _trkScene;

	private List<Box> _trkList = new List<Box>();

	private Box? _trkBox;

	private bool _trkNear;

	private long _trkAbsent;

	private long _trkOkAt;

	private int _trkLeft;

	private string _trkMsg = "";

	// Event books of the S4 event "Night of Stars and Fireworks" (Asterleeds, collection 55380-55409, IsStatic=false).
	// They come out day by day: unread ones (codex) are tracked; one not there yet is skipped for today only.
	private bool _trkEvent;

	private readonly HashSet<long> _trkSkip = new HashSet<long>();

	private const int EventLo = 55380;

	private const int EventHi = 55409;

	private static bool IsEventBook(int cfg)
	{
		return cfg >= EventLo && cfg <= EventHi;
	}

	// Star lights (S4 event sparkles, 9000103-9000110): only ones the game has loaded within 50m are tracked,
	// so every one shown can be picked (picked / not-out-yet ones are simply not loaded).
	private const double SparkM = 50.0;

	private long _trkSparkAt;

	private static bool IsSpark(int cfg)
	{
		return cfg >= 9000103 && cfg <= 9000110;
	}

	private List<Box> SparksNear()
	{
		List<Box> list = new List<Box>();
		var (ok, x, y, z) = _myPos();
		if (!ok || _scene != 8)
		{
			return list;
		}
		string r = TrackCall(string.Format(CultureInfo.InvariantCulture, "__tk_ev_spark({0},{1},{2},{3})", D(x), D(y), D(z), D(SparkM)));
		foreach (string row in r.Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] p = row.Split(',');
			Box b = new Box();
			if (p.Length >= 5 && long.TryParse(p[0], out b.Uid) && int.TryParse(p[1], out b.Cfg))
			{
				float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out b.X);
				float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out b.Y);
				float.TryParse(p[4], NumberStyles.Float, CultureInfo.InvariantCulture, out b.Z);
				list.Add(b);
			}
		}
		return list;
	}

	private string SkipFile => Pfx + "_evskip_" + _charId + "_" + DateTime.Now.ToString("yyyyMMdd") + ".txt";

	private void AddSkip(long uid)
	{
		if (!_trkSkip.Add(uid))
		{
			return;
		}
		try
		{
			System.Text.StringBuilder sb = new System.Text.StringBuilder();
			foreach (long u in _trkSkip)
			{
				sb.Append(u).Append('\n');
			}
			_s.Data.Write(SkipFile, System.Text.Encoding.UTF8.GetBytes(sb.ToString()));
		}
		catch
		{
		}
	}

	private void TrackToggleEvent()
	{
		TrackToggleMode(ev: true);
	}

	private string TrackCall(string chunk)
	{
		if (!_s.Lua.Ready)
		{
			return "err Lua 준비 안 됨";
		}
		_s.Lua.DoString("rawset(_G,'__tk_ch_out','') if rawget(_G,'__tk_trk_qoff') == nil then rawset(_G,'__tk_ch_out','nohelper') end");
		if ((_s.Lua.ReadGlobalString("__tk_ch_out") ?? "") == "nohelper")
		{
			_s.Lua.DoString(TrackLua);
		}
		return Call(chunk);
	}

	private void TrackToggle()
	{
		TrackToggleMode(ev: false);
	}

	private void TrackToggleMode(bool ev)
	{
		if (_trkOn)
		{
			bool same = _trkEvent == ev;
			TrackOff(L("추적 끔"));
			if (same)
			{
				return;
			}
		}
		if (Running)
		{
			return;
		}
		if (OtherBusy)
		{
			_trkMsg = L("다른 수집 창(상자/책)이 돌고 있어요. 그쪽을 멈춘 뒤 켜세요");
			return;
		}
		_trkOn = true;
		_trkEvent = ev;
		_trkScene = 0;
		_trkBox = null;
		_trkMsg = L("추적 준비 중");
		Call("__tk_ch_hook(true)");
		Event(ev ? L("이벤트 수집물 추적 켬") : L("길안내 불가 상자 추적 켬"));
	}

	private void TrackOff(string why)
	{
		if (!_trkOn)
		{
			return;
		}
		_trkOn = false;
		_trkBox = null;
		try
		{
			TrackCall("__tk_trk_clear()");
			// give the quest guide back (it was hidden while tracking)
			TrackCall("__tk_trk_qon()");
			if (_s.Lua.Ready)
			{
				_s.Lua.DoString("if rawget(_G,'__tk_ch_hook') then __tk_ch_hook(false) end if rawget(_G,'__tk_ch_endcount') then __tk_ch_endcount() end");
			}
		}
		catch
		{
		}
		if (why != "")
		{
			Event(L("길안내 불가 상자 추적: ") + why);
		}
	}

	// Load the current map's chests, no-path and opened lists (the collector is idle, so its fields are free).
	private bool TrackLoad()
	{
		string text = Call(ListCall);
		int bar = text.IndexOf('|');
		if (text.StartsWith("err") || bar < 0)
		{
			_trkMsg = L("상자 목록을 못 읽었어요");
			return false;
		}
		string head = text.Substring(0, bar);
		int hash = head.IndexOf('#');
		int.TryParse((hash < 0) ? head : head.Substring(0, hash), out _scene);
		_charId = (hash < 0) ? "0" : head.Substring(hash + 1).Trim();
		EnsureStatsChar();
		BookSync();
		LoadBlack();
		LoadDone();
		_trkSkip.Clear();
		_trkSkip.UnionWith(ReadIds(SkipFile));
		_trkList = new List<Box>();
		foreach (string row in text.Substring(bar + 1).Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] p = row.Split(',');
			Box b = new Box();
			if (p.Length >= 5 && long.TryParse(p[0], out b.Uid) && int.TryParse(p[1], out b.Cfg) && (_trkEvent ? IsEventBook(b.Cfg) : (_black.Contains(b.Uid) && !(_book && IsEventBook(b.Cfg)))))
			{
				float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out b.X);
				float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out b.Y);
				float.TryParse(p[4], NumberStyles.Float, CultureInfo.InvariantCulture, out b.Z);
				_trkList.Add(b);
			}
		}
		_trkScene = _scene;
		return true;
	}

	private void TrackPick()
	{
		_trkBox = null;
		_trkNear = false;
		_trkAbsent = 0L;
		_trkOkAt = 0L;
		var (ok, x, y, z) = _myPos();
		double best = double.MaxValue;
		_trkLeft = 0;
		foreach (Box b in _trkList)
		{
			if (_done.Contains(b.Uid) || (_trkEvent && _trkSkip.Contains(b.Uid)))
			{
				continue;
			}
			_trkLeft++;
			double d = ok ? ((b.X - x) * (b.X - x) + (b.Y - y) * (b.Y - y) + (b.Z - z) * (b.Z - z)) : b.Uid;
			if (d < best)
			{
				best = d;
				_trkBox = b;
			}
		}
		if (_trkEvent)
		{
			foreach (Box b in SparksNear())
			{
				double d = ok ? ((b.X - x) * (b.X - x) + (b.Y - y) * (b.Y - y) + (b.Z - z) * (b.Z - z)) : double.MaxValue;
				if (d < best)
				{
					best = d;
					_trkBox = b;
				}
			}
		}
		if (_trkBox == null)
		{
			TrackCall("__tk_trk_clear()");
			_trkMsg = !_trkEvent ? L("이 맵의 길안내 불가 상자는 다 열었어요 (다른 맵으로 가면 다시 찾아요)") : ((_trkList.Count == 0) ? L("이벤트 책은 아스텔리즈에만 있어요") : L("오늘 나온 이벤트 책은 다 읽었어요 · 50m 안에 별밤의 빛 없음 (돌아다니면 가까운 반짝이를 찾아 표시해요)"));
			return;
		}
		Call("__tk_ch_begincount()");
		TrackMark();
	}

	private void TrackMark()
	{
		Box b = _trkBox;
		if (b == null)
		{
			return;
		}
		string r = TrackCall(string.Format(CultureInfo.InvariantCulture, "__tk_trk_set({0},{1},{2},{3})", _scene, D(b.X), D(b.Y), D(b.Z)));
		if (r.StartsWith("err"))
		{
			_trkMsg = L("위치 표시 오류: ") + r.Substring(3).Trim();
		}
	}

	private void TrackTick(long now)
	{
		if (now - _trkAt < TrackTickMs)
		{
			return;
		}
		_trkAt = now;
		if (!_s.Lua.Ready)
		{
			return;
		}
		// The quest guide is shown together with our marker; hide it while tracking (the game may add it back).
		TrackCall("__tk_trk_qoff()");
		Box b = _trkBox;
		string[] a = Call("__tk_ch_poll(" + ((b == null) ? "0" : b.Uuid.ToString(CultureInfo.InvariantCulture)) + "," + Tmpl.ToString(CultureInfo.InvariantCulture) + ")").Split('|');
		if (a.Length < 8)
		{
			return;
		}
		int.TryParse(a[0], out var scene);
		if (scene <= 0)
		{
			return;
		}
		if (scene != _trkScene)
		{
			// new map (or first tick): reload lists and mark the nearest
			if (TrackLoad())
			{
				TrackPick();
			}
			return;
		}
		if (_trkEvent && b == null && now - _trkSparkAt >= 1000)
		{
			// nothing to track: look for a loaded sparkle again. A target, once picked, is kept until it is picked up (user request).
			_trkSparkAt = now;
			Box? near = null;
			double nd = double.MaxValue;
			foreach (Box s in SparksNear())
			{
				double d = DistTo(s);
				if (d >= 0.0 && d < nd)
				{
					nd = d;
					near = s;
				}
			}
			if (near != null && (b == null || (near.Uid != b.Uid && nd + 1.0 < DistTo(b))))
			{
				_trkBox = near;
				_trkNear = false;
				_trkAbsent = 0L;
				_trkOkAt = 0L;
				TrackMark();
				_trkMsg = F("추적 중: 별밤의 빛 · {0}m · 남은 이벤트 책 {1}권", N0(nd), _trkLeft);
				return;
			}
		}
		if (b == null)
		{
			return;
		}
		if (IsSpark(b.Cfg))
		{
			// sparkle: gone (picked) -> next; nothing is recorded
			if (a[7] != "true")
			{
				if (_trkAbsent == 0L)
				{
					_trkAbsent = now;
				}
				else if (now - _trkAbsent >= 800)
				{
					TrackPick();
				}
				return;
			}
			_trkAbsent = 0L;
			double sd = DistTo(b);
			// the game drops the marker when we get close; show it again if we walk away without picking
			if (sd >= 0.0 && sd <= TrackNearM)
			{
				_trkNear = true;
			}
			else if (_trkNear && sd > TrackRemarkM)
			{
				_trkNear = false;
				TrackMark();
			}
			_trkMsg = F("추적 중: 별밤의 빛 · {0}m · 남은 이벤트 책 {1}권", N0(sd), _trkLeft);
			return;
		}
		string res = a[4];
		double.TryParse(a[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var rose);
		double.TryParse(a[6], NumberStyles.Float, CultureInfo.InvariantCulture, out var luno);
		bool exists = a[7] == "true";
		string key = b.Uuid.ToString(CultureInfo.InvariantCulture) + ":";
		double dist = DistTo(b);
		if (res.StartsWith(key) && res.EndsWith("true"))
		{
			// opened by the player: wait a moment for the reward notice, then count it like the collector
			if (_trkOkAt == 0L)
			{
				_trkOkAt = now;
			}
			else if (now - _trkOkAt >= 1000)
			{
				Call("__tk_ch_endcount()");
				_st[Grade(b.Cfg)]++;
				_st["rose"] += (long)rose;
				_st["luno"] += (long)luno;
				SaveStats();
				AddDone(b.Uid);
				Event(_book ? F("추적: {0} 직접 읽기 성공", BoxText(b)) : F("추적: {0} 직접 열기 성공 · 장미석 {1} · 루노 {2}", BoxText(b), N0(rose), N0(luno)));
				TrackPick();
			}
			return;
		}
		if (res != "" && !res.StartsWith(key))
		{
			// another chest was opened: drop its reply and rewards so they are not counted for this one
			Call("__tk_ch_begincount()");
		}
		if (!exists && dist >= 0.0 && dist <= AbsentM)
		{
			if (_trkAbsent == 0L)
			{
				_trkAbsent = now;
			}
			else if (now - _trkAbsent >= AbsentMs)
			{
				if (_trkEvent)
				{
					// not out yet today (read ones were already removed by the codex)
					AddSkip(b.Uid);
					Event(F("이벤트 책 추적: {0} {1}m 안에 없음 → 아직 안 나온 책, 오늘은 건너뜀", BoxText(b), N0(dist)));
				}
				else
				{
					AddDone(b.Uid);
					Event(F("추적: {0} {1}m 안에 상자가 없음(이미 연 상자) → 기억하고 다음", BoxText(b), N0(dist)));
				}
				TrackPick();
			}
			return;
		}
		_trkAbsent = 0L;
		if (dist >= 0.0 && dist <= TrackNearM)
		{
			_trkNear = true;
		}
		else if (_trkNear && dist > TrackRemarkM)
		{
			_trkNear = false;
			TrackMark();
		}
		_trkMsg = F("추적 중: {0} · {1}m · 남은 {2}개", BoxText(b), N0(dist), _trkLeft);
	}

	private string TrackText()
	{
		if (!_trkOn)
		{
			return L("켜면 지금 맵에서 길안내가 안 되는 상자 중 가장 가까운 상자 위치를 게임 안내 표시로 보여줘요(자동 이동 없음). 직접 열면 기록하고 다음 상자를 표시해요");
		}
		return _trkMsg;
	}

	private string EventText()
	{
		if (_trkOn && _trkEvent)
		{
			return _trkMsg;
		}
		return L("아스텔리즈 이벤트 책(모험가들의 발자취·○○가 보낸 편지) 중 안 읽은 책과 50m 안에 보이는 별밤의 빛을 가까운 순서로 위치만 표시해요. 아직 안 나온 책은 가 보면 없어서 오늘만 건너뛰어요");
	}
}
