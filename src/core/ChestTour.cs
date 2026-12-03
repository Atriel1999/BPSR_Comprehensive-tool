using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

// Map tour for the chest collector (3.4.35).
// Bundled data: chest_maps.txt (collected 12-03 by teleport script) = "#ROWS <map> <name> <count>" then "uid,cfg,x,y,z,wall;..." per map.
// Flow: pick maps -> for each map in list order: teleport to its first unlocked portal (map_vm.AsyncUserTp, same as 3.4.9)
// -> wait until the scene id changes -> wait random 5~10s -> run the normal chest collection -> when the map is done, next map.
internal sealed partial class Chest
{
	private sealed class MapInfo
	{
		public int Id;

		public string Name = "";

		public HashSet<long> Uids = new HashSet<long>();
	}

	private readonly List<MapInfo> _maps = new List<MapInfo>();

	private readonly HashSet<int> _sel = new HashSet<int>();

	private readonly Dictionary<int, (int done, int black)> _cnt = new Dictionary<int, (int, int)>();

	private long _cntAt;

	private bool _tourPending;

	private bool _tourOn;

	private bool _tourContinue;

	private readonly List<int> _tourMaps = new List<int>();

	private int _tourIdx;

	private int _tourMap;

	private const long TourTpMaxMs = 60000L;

	private const string TourLua = "\nlocal function S(v) local ok, s = pcall(tostring, v); return ok and s or ('<' .. type(v) .. '>') end\nrawset(_G, '__tk_ch_scene', function()\n  local sid = 0\n  pcall(function() sid = Z.StageMgr.GetCurrentSceneId() end)\n  rawset(_G, '__tk_ch_out', S(sid))\nend)\nrawset(_G, '__tk_ch_charid', function()\n  local cid = 0\n  pcall(function() cid = Z.ContainerMgr.CharSerialize.charId end)\n  rawset(_G, '__tk_ch_out', S(cid))\nend)\nrawset(_G, '__tk_ch_portal_of', function(m)\n  local best = 0\n  pcall(function()\n    local vm = Z.VMMgr.GetVM('map')\n    for _, r in pairs(Z.TableMgr.GetTable('TransferTableMgr').GetDatas()) do\n      if r.MapId == m then\n        local u = false\n        pcall(function() u = vm.CheckTransferPointUnlock(r.Id) and true or false end)\n        if u and (best == 0 or r.Id < best) then best = r.Id end\n      end\n    end\n  end)\n  rawset(_G, '__tk_ch_out', S(best))\nend)";

	// Call() installs HelperLua only once; the tour helpers are installed separately so an old helper set does not block them.
	private string TourCall(string chunk)
	{
		if (!_s.Lua.Ready)
		{
			return "err Lua 준비 안 됨";
		}
		_s.Lua.DoString("rawset(_G,'__tk_ch_out','') if rawget(_G,'__tk_ch_scene') == nil then rawset(_G,'__tk_ch_out','nohelper') end");
		if ((_s.Lua.ReadGlobalString("__tk_ch_out") ?? "") == "nohelper")
		{
			_s.Lua.DoString(TourLua);
		}
		return Call(chunk);
	}

	private void LoadMaps()
	{
		_maps.Clear();
		try
		{
			using Stream? stream = typeof(Chest).Assembly.GetManifestResourceStream("chest_maps.txt");
			if (stream == null)
			{
				return;
			}
			using StreamReader reader = new StreamReader(stream, Encoding.UTF8);
			MapInfo? cur = null;
			string? line;
			while ((line = reader.ReadLine()) != null)
			{
				line = line.Trim();
				if (line.StartsWith("#ROWS "))
				{
					// "#ROWS <id> <name words...> <count>"
					string[] p = line.Substring(6).Split(' ', StringSplitOptions.RemoveEmptyEntries);
					cur = null;
					if (p.Length >= 2 && int.TryParse(p[0], out var id))
					{
						cur = new MapInfo
						{
							Id = id,
							Name = string.Join(" ", p, 1, Math.Max(0, p.Length - 2))
						};
						_maps.RemoveAll((MapInfo x) => x.Id == id);
						_maps.Add(cur);
					}
				}
				else if (cur != null && line.Length > 0)
				{
					foreach (string row in line.Split(';', StringSplitOptions.RemoveEmptyEntries))
					{
						int c = row.IndexOf(',');
						if (c > 0 && long.TryParse(row.Substring(0, c), out var uid))
						{
							cur.Uids.Add(uid);
						}
					}
				}
			}
			_maps.Sort((MapInfo a, MapInfo b) => a.Id.CompareTo(b.Id));
		}
		catch
		{
		}
	}

	private HashSet<long> ReadIds(string file)
	{
		HashSet<long> set = new HashSet<long>();
		try
		{
			byte[] array = _s.Data.Read(file);
			if (array != null)
			{
				foreach (string text in Encoding.UTF8.GetString(array).Split('\n'))
				{
					if (long.TryParse(text.Trim(), out var v))
					{
						set.Add(v);
					}
				}
			}
		}
		catch
		{
		}
		return set;
	}

	// Counts are read from the per-map files at most every 3s (the window asks every frame).
	private void RefreshCounts()
	{
		long now = Environment.TickCount64;
		if (now - _cntAt < 3000 && _cnt.Count > 0)
		{
			return;
		}
		_cntAt = now;
		if (_charId == "0" && _s.Lua.Ready)
		{
			string cid = TourCall("__tk_ch_charid()");
			if (cid != "" && cid != "0" && !cid.StartsWith("err"))
			{
				_charId = cid;
			}
		}
		_cnt.Clear();
		foreach (MapInfo m in _maps)
		{
			HashSet<long> done = ReadIds("chest_done_" + _charId + "_" + m.Id + ".txt");
			HashSet<long> black = ReadIds("chest_black_" + m.Id + ".txt");
			done.IntersectWith(m.Uids);
			black.IntersectWith(m.Uids);
			black.ExceptWith(done);
			_cnt[m.Id] = (done.Count, black.Count);
		}
	}

	private string MapLine(MapInfo m)
	{
		RefreshCounts();
		(int done, int black) c = _cnt.TryGetValue(m.Id, out var v) ? v : (0, 0);
		int left = Math.Max(0, m.Uids.Count - c.done - c.black);
		string mark = (_tourOn && m.Id == _tourMap) ? "▶ " : "";
		return mark + F("{0}  열기 성공 {1} · 남은 {2} · 길안내 불가 {3} / 전체 {4}", m.Name, c.done, left, c.black, m.Uids.Count);
	}

	private string MapName(int id)
	{
		foreach (MapInfo m in _maps)
		{
			if (m.Id == id)
			{
				return m.Name;
			}
		}
		return id.ToString(CultureInfo.InvariantCulture);
	}

	private void AskTour()
	{
		if (_state == "" && _sel.Count > 0)
		{
			_tourPending = true;
			_state = "confirm";
			_stopReason = "";
		}
	}

	private void StartTour()
	{
		_tourMaps.Clear();
		foreach (MapInfo m in _maps)
		{
			if (_sel.Contains(m.Id))
			{
				_tourMaps.Add(m.Id);
			}
		}
		if (_tourMaps.Count == 0)
		{
			return;
		}
		_tourOn = true;
		_tourIdx = -1;
		Event(F("맵 돌기 시작: {0}", string.Join(", ", _tourMaps.ConvertAll(MapName))));
		TourNext();
	}

	private int CurScene()
	{
		int.TryParse(TourCall("__tk_ch_scene()"), out var v);
		return v;
	}

	private void TourNext()
	{
		long now = Environment.TickCount64;
		while (++_tourIdx < _tourMaps.Count)
		{
			int m = _tourMaps[_tourIdx];
			_tourMap = m;
			if (CurScene() == m)
			{
				_state = "tourwait";
				_gapUntil = now + 1000;
				Event(F("[맵 {0}/{1}] {2}: 이미 이 맵 → 바로 상자 수집", _tourIdx + 1, _tourMaps.Count, MapName(m)));
				return;
			}
			int.TryParse(TourCall("__tk_ch_portal_of(" + m.ToString(CultureInfo.InvariantCulture) + ")"), out var portal);
			if (portal <= 0)
			{
				Event(F("[맵 {0}/{1}] {2}: 해금된 포탈이 없어 건너뜀", _tourIdx + 1, _tourMaps.Count, MapName(m)));
				continue;
			}
			string r = Call(string.Format(CultureInfo.InvariantCulture, "__tk_ch_tp({0},{1})", m, portal));
			if (r.StartsWith("err"))
			{
				Event(F("[맵 {0}/{1}] {2}: 순간이동 요청 오류 ({3}) → 건너뜀", _tourIdx + 1, _tourMaps.Count, MapName(m), r.Substring(3).Trim()));
				continue;
			}
			_state = "tourtp";
			_t0 = now;
			Event(F("[맵 {0}/{1}] {2}: 포탈 {3}로 순간이동", _tourIdx + 1, _tourMaps.Count, MapName(m), portal));
			return;
		}
		_tourOn = false;
		_state = "";
		_stopReason = L("선택한 맵을 모두 돌았어요");
		Event(L("맵 돌기 끝: 선택한 맵을 모두 돌았어요"));
	}

	private void TourTick(long now)
	{
		if (_state == "tourtp")
		{
			if (CurScene() == _tourMap)
			{
				int wait = 5000 + _rnd.Next(5001);
				_state = "tourwait";
				_gapUntil = now + wait;
				Event(F("{0} 도착 → {1}초 뒤 상자 수집", MapName(_tourMap), (wait / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)));
			}
			else if (now - _t0 > TourTpMaxMs)
			{
				Event(F("{0}: 60초 안에 도착 안 함 → 다음 맵", MapName(_tourMap)));
				TourNext();
			}
		}
		else if (_state == "tourwait" && now >= _gapUntil)
		{
			_state = "";
			Begin();
			if (!Running && _tourOn)
			{
				Event(F("{0}: 상자 수집을 시작 못 함 ({1}) → 다음 맵", MapName(_tourMap), _stopReason));
				TourNext();
			}
		}
	}

	// Called by NextBox when every chest of the current map was tried.
	private void TourMapDone(string msg)
	{
		_tourContinue = true;
		Stop(msg);
		_tourContinue = false;
		TourNext();
	}

	private string TourStateText()
	{
		return _state switch
		{
			"tourtp" => F("맵 돌기 {0}/{1} · {2}(으)로 순간이동 중", _tourIdx + 1, _tourMaps.Count, MapName(_tourMap)),
			"tourwait" => F("맵 돌기 {0}/{1} · {2} 도착 · 곧 상자 수집", _tourIdx + 1, _tourMaps.Count, MapName(_tourMap)),
			_ => "",
		};
	}

	private List<HudElement> TourElements(Func<ColorRgba?> color)
	{
		List<HudElement> list = new List<HudElement>
		{
			new SeparatorElement(),
			new TextElement(() => L("맵 선택 (위에서 아래 순서로 돌아요)"), null, Emphasis: false, 480f)
		};
		foreach (MapInfo map in _maps)
		{
			MapInfo m = map;
			list.Add(new RowElement(new HudElement[2]
			{
				new ToggleElement(() => "", () => _sel.Contains(m.Id), delegate(bool v)
				{
					if (!Running)
					{
						if (v)
						{
							_sel.Add(m.Id);
						}
						else
						{
							_sel.Remove(m.Id);
						}
					}
				}),
				new TextElement(() => MapLine(m), null, Emphasis: false, 450f)
			}, 8f, RowJustify.Left));
		}
		list.Add(new RowElement(new HudElement[3]
		{
			new ButtonElement(() => F("선택한 맵 돌기 ({0}개)", _sel.Count), AskTour, () => _state == "" && _sel.Count > 0, null, null, 170f),
			new ButtonElement(() => L("모두 선택"), delegate
			{
				if (!Running)
				{
					foreach (MapInfo m in _maps)
					{
						_sel.Add(m.Id);
					}
				}
			}, () => !Running, null, null, 90f),
			new ButtonElement(() => L("선택 해제"), delegate
			{
				if (!Running)
				{
					_sel.Clear();
				}
			}, () => !Running, null, null, 90f)
		}, 8f, RowJustify.Left));
		list.Add(new TextElement(() => L("맵마다 첫 번째 해금 포탈로 순간이동(서버 요청) → 도착 확인 → 5~10초 뒤 상자 수집 → 다 끝나면 다음 맵. 전체 상자 수는 내장 데이터, 열기 성공·길안내 불가는 이 PC 기록"), color, emphasis: false, 480f, TextAlign.Left, shadow: false, 11));
		return list;
	}
}
