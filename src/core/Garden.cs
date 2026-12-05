using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

// Garden window, everything done remotely without entering the garden (verified 12-06 on the official client):
// 1. Corner's garden quests (HomeTaskTableMgr): highest rank first, up to curLeftTimes. Missing materials are bought in
//    the house shop with garden coins (shop_vm.AsyncShopBuyItemList) -> house_vm.AsyncCommitHouseQuest.
//    Only purple (Quality >= 3) rewards matter to the user: shown per quest and recorded per character when received.
// 2. Delphin's garden shop: house_vm.OpenHouseShopView() (UI only).
// 3. Sophia's gathering entrust (life_entrust_vm): pay 10 garden coins per item, 100 s each, claim when done.
internal sealed class Garden : IDisposable
{
	private sealed class Need
	{
		public int ItemId;

		public int Count;

		public int Have;

		// House shop MallItem id and garden coin price (0 = not sold in the materials tab)
		public int Mall;

		public int Price;

		public int Buy;

		public string Name = "";
	}

	private sealed class Quest
	{
		public int Id;

		public int Rank;

		public bool Finished;

		public List<Need> Needs = new List<Need>();

		// Purple rewards (name x count)
		public List<string> Purple = new List<string>();

		public bool CanBuy => Needs.All((Need n) => n.Buy == 0 || n.Mall > 0);

		public long Cost => Needs.Sum((Need n) => (long)n.Buy * (long)n.Price);
	}

	private sealed class Pro
	{
		public int Id;

		public string Name = "";

		public List<(int Id, string Name, int Price)> Items = new List<(int, string, int)>();
	}

	private const int MaxRows = 10;

	private const int MaxRecords = 6;

	private readonly IPluginServices _s;

	private readonly Func<string, string> L;

	private IWindowControl? _win;

	private List<Quest> _all = new List<Quest>();

	// Quests to do this run, in order (rank 1 = purple first)
	private List<Quest> _plan = new List<Quest>();

	private int _left = -1;

	private long _coin;

	private string _cid = "";

	private bool _read;

	private string _phase = "";

	private string _status = "";

	private string _log = "";

	private bool _armed;

	private long _waitUntil;

	private long _nextPoll;

	// Purple record lines of this character ("yyyy-MM-dd HH:mm\tname\tcount")
	private List<string> _records = new List<string>();

	// Entrust state: 1 not started, 2 working, 3 done (E.EntrustCompleteType)
	private int _eState;

	private int _ePro;

	private int _eBase;

	private int _eCount;

	private string _eName = "";

	private long _eEndAt;

	private int _eMax;

	private List<Pro> _pros = new List<Pro>();

	private int _selPro = -1;

	private int _selItem = -1;

	private bool _eArmed;

	private long Total => _plan.Sum((Quest q) => q.Cost);

	private string RecordFile => "garden_purple_" + _cid + ".txt";

	public Garden(IPluginServices s, Func<string, string> l)
	{
		_s = s;
		L = l;
	}

	public void Init()
	{
		_status = L("[의뢰 확인]을 눌러 주세요");
		Build();
	}

	public void Open()
	{
		try
		{
			_win?.SetVisible(visible: true);
			_win?.BringToFront();
		}
		catch
		{
		}
		if (!_read && _phase == "")
		{
			StartRead();
		}
	}

	public void Dispose()
	{
		try
		{
			_win?.Remove();
		}
		catch
		{
		}
	}

	public bool Running => _phase == "run";

	public string CardStatus()
	{
		if (_phase == "run")
		{
			return L("납품 진행 중…");
		}
		if (!_read)
		{
			return L("의뢰 확인 전");
		}
		if (_left <= 0)
		{
			return L("남은 횟수 없음");
		}
		return Fmt("남은 {0}회", _left);
	}

	private string Fmt(string ko, params object[] a)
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

	private static string N0(double v)
	{
		return v.ToString("#,0", CultureInfo.InvariantCulture);
	}

	private string RankText(int r)
	{
		return r switch
		{
			1 => L("보라"),
			_ => Fmt("등급 {0}", r),
		};
	}

	private const string ReadLua = @"
rawset(_G, '__gn_phase', 'busy') rawset(_G, '__gn_out', '')
pcall(function()
  local cs = Z.CancelSource.Rent()
  Z.CoroUtil.create_coro_xpcall(function()
    local ok, e = pcall(function()
      local hd, items = Z.DataMgr.Get('house_data'), Z.VMMgr.GetVM('items')
      local function cl(s) return (tostring(s):gsub('|', '/'):gsub('\n', ' ')) end
      local function nm(id) local n = tostring(id) pcall(function() n = items.GetItemName(id) end) return cl(n) end
      local cid = '' pcall(function() cid = tostring(Z.ContainerMgr.CharSerialize.charId) end)
      local o = {}
      if (hd:GetSelfHomeId() or 0) == 0 then
        o[1] = 'NOHOME|' .. cid
      else
        -- same request the game sends when Corner's quest window opens; the data arrives by notify
        pcall(function() Z.VMMgr.GetVM('house').AsyncGetHomeLandQuestInfo(cs:CreateToken()) end)
        Z.Delay(0.5, cs:CreateToken())
        local ti = hd:GetTaskInfo()
        if not ti or not ti.curTaskMap then
          o[1] = 'NOTASK|' .. cid
        else
          local shop = {}
          for id, r in pairs(Z.TableMgr.GetTable('MallItemTableMgr').GetDatas()) do
            local f = r.FunctionId
            if type(f) == 'number' and f >= 800971 and f <= 800980 then
              local p = 0 pcall(function() p = r.Cost[10010] or 0 end)
              if p > 0 then shop[r.ItemId] = { id, p } end
            end
          end
          local tt, IT, ap = Z.TableMgr.GetTable('HomeTaskTableMgr'), Z.TableMgr.GetTable('ItemTableMgr'), Z.VMMgr.GetVM('awardpreview')
          o[1] = 'H|' .. tostring(ti.curLeftTimes or 0) .. '|' .. tostring(items.GetItemTotalCount(10010) or 0) .. '|' .. cid
          for tid, t in pairs(ti.curTaskMap) do
            local r = tt.GetRow(tid, true)
            if r then
              o[#o + 1] = 'T|' .. tid .. '|' .. tostring(r.Rank or 9) .. '|' .. (t.finished and 1 or 0)
              for _, c in pairs(r.ConsumeParams or {}) do
                local s = shop[c[1]] or { 0, 0 }
                o[#o + 1] = 'C|' .. tid .. '|' .. c[1] .. '|' .. c[2] .. '|' .. tostring(items.GetItemTotalCount(c[1]) or 0) .. '|' .. s[1] .. '|' .. s[2] .. '|' .. nm(c[1])
              end
              pcall(function()
                for _, a in ipairs(ap.GetAllAwardPreListByIds({ r.AwardId })) do
                  local ir = IT.GetRow(a.awardId, true)
                  if ir and (ir.Quality or 0) >= 3 then o[#o + 1] = 'A|' .. tid .. '|' .. a.awardId .. '|' .. tostring(a.awardNum) .. '|' .. nm(a.awardId) end
                end
              end)
            end
          end
        end
      end
      -- Sophia's gathering entrust
      pcall(function()
        local ev = Z.VMMgr.GetVM('life_entrust')
        local en = Z.ContainerMgr.CharSerialize.LifeProfessionEntrust
        local CL = Z.TableMgr.GetTable('LifeCollectListTableMgr')
        local st = 0 pcall(function() st = ev.EntrustCompleteType() end)
        local mx = 0 pcall(function() mx = Z.Global.LifeCommissionMaxCount or 0 end)
        local bn = '' pcall(function() bn = cl(CL.GetRow(en.baseId, true).Name) end)
        local now = math.floor(Z.TimeTools.Now() / 1000)
        o[#o + 1] = 'E|' .. tostring(en.lifeProfessionId or 0) .. '|' .. tostring(en.baseId or 0) .. '|' .. tostring(en.count or 0) .. '|' .. tostring(math.floor((en.endTime or 0) - now)) .. '|' .. tostring(st) .. '|' .. tostring(mx) .. '|' .. bn
        for _, p in pairs(ev.GetCollectProfessions()) do
          local pid = p.ProId or p.Id or p.id
          o[#o + 1] = 'P|' .. tostring(pid) .. '|' .. cl(p.Name)
          for _, r in ipairs(ev.GetLifeCollectList(pid) or {}) do
            local price = 0 pcall(function() price = r.CommissionCost[2] or 0 end)
            o[#o + 1] = 'L|' .. tostring(pid) .. '|' .. tostring(r.Id) .. '|' .. tostring(price) .. '|' .. cl(r.Name)
          end
        end
      end)
      rawset(_G, '__gn_out', table.concat(o, '\n'))
    end)
    rawset(_G, '__gn_phase', ok and 'done' or ('err ' .. tostring(e)))
  end)()
end)";

	private void StartRead()
	{
		if (_phase != "" || !_s.Lua.Ready)
		{
			return;
		}
		_phase = "read";
		_armed = false;
		_eArmed = false;
		_status = L("의뢰 읽는 중…");
		_s.Lua.DoString(ReadLua);
		_waitUntil = Environment.TickCount64 + 10000;
	}

	private void ParseRead()
	{
		string text = _s.Lua.ReadGlobalString("__gn_out") ?? "";
		Dictionary<int, Quest> dict = new Dictionary<int, Quest>();
		List<Pro> pros = new List<Pro>();
		string head = "";
		foreach (string line in text.Split('\n'))
		{
			string[] f = line.Split('|');
			switch (f[0])
			{
			case "NOHOME":
			case "NOTASK":
				head = f[0];
				SetChar((f.Length > 1) ? f[1] : "");
				break;
			case "H":
				if (f.Length >= 4)
				{
					head = "H";
					_left = Int(f[1]);
					_coin = Long(f[2]);
					SetChar(f[3]);
				}
				break;
			case "T":
				if (f.Length >= 4)
				{
					int id = Int(f[1]);
					dict[id] = new Quest
					{
						Id = id,
						Rank = Int(f[2]),
						Finished = f[3] == "1"
					};
				}
				break;
			case "C":
				if (f.Length >= 8 && dict.TryGetValue(Int(f[1]), out var q))
				{
					q.Needs.Add(new Need
					{
						ItemId = Int(f[2]),
						Count = Int(f[3]),
						Have = Int(f[4]),
						Mall = Int(f[5]),
						Price = Int(f[6]),
						Name = string.Join("|", f.Skip(7))
					});
				}
				break;
			case "A":
				if (f.Length >= 5 && dict.TryGetValue(Int(f[1]), out var qa))
				{
					qa.Purple.Add(f[4] + " " + f[3]);
				}
				break;
			case "E":
				if (f.Length >= 8)
				{
					_ePro = Int(f[1]);
					_eBase = Int(f[2]);
					_eCount = Int(f[3]);
					_eEndAt = Environment.TickCount64 + Long(f[4]) * 1000;
					_eState = Int(f[5]);
					_eMax = Int(f[6]);
					_eName = f[7];
				}
				break;
			case "P":
				if (f.Length >= 3)
				{
					pros.Add(new Pro
					{
						Id = Int(f[1]),
						Name = f[2]
					});
				}
				break;
			case "L":
				if (f.Length >= 5)
				{
					Pro p = pros.FirstOrDefault((Pro x) => x.Id == Int(f[1]));
					p?.Items.Add((Int(f[2]), f[4], Int(f[3])));
				}
				break;
			}
		}
		if (pros.Count > 0)
		{
			_pros = pros;
			PickDefaultEntrust();
		}
		if (head == "NOHOME")
		{
			_status = L("가든이 없어요");
			_read = false;
			return;
		}
		if (head != "H")
		{
			_status = L("가든 의뢰 정보를 못 받았어요. 잠시 뒤 다시 눌러 주세요");
			_read = false;
			return;
		}
		_all = dict.Values.OrderBy((Quest q) => q.Finished).ThenBy((Quest q) => q.Rank).ThenBy((Quest q) => q.Id).ToList();
		Recalc();
		_read = true;
		_status = Fmt("남은 횟수 {0} · 안 끝난 의뢰 {1}개 · 가든 코인 {2}", _left, _all.Count((Quest q) => !q.Finished), N0(_coin));
	}

	// Entrust selection: what is entrusted now (or was last, if the game still has it), else keep the user's pick
	private void PickDefaultEntrust()
	{
		int pi = _pros.FindIndex((Pro p) => p.Id == _ePro);
		if (_eBase != 0 && pi >= 0)
		{
			int ii = _pros[pi].Items.FindIndex(((int Id, string Name, int Price) x) => x.Id == _eBase);
			if (ii >= 0 && (_selPro < 0 || _eState == 2))
			{
				_selPro = pi;
				_selItem = ii;
				return;
			}
		}
		if (_selPro < 0 || _selPro >= _pros.Count)
		{
			_selPro = 0;
			_selItem = 0;
		}
	}

	private void SetChar(string cid)
	{
		if (cid == "" || cid == _cid)
		{
			return;
		}
		_cid = cid;
		_records = new List<string>();
		try
		{
			byte[]? b = _s.Data.Read(RecordFile);
			if (b != null)
			{
				_records = Encoding.UTF8.GetString(b).Split('\n').Where((string l) => l.Trim() != "").ToList();
			}
		}
		catch
		{
		}
	}

	// got: lines "itemId|count|name" from the run
	private void AddRecords(string got)
	{
		if (_cid == "" || got.Trim() == "")
		{
			return;
		}
		string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
		foreach (string line in got.Split('\n'))
		{
			string[] f = line.Split('|');
			if (f.Length >= 3)
			{
				_records.Add(stamp + "\t" + f[2] + "\t" + f[1]);
			}
		}
		try
		{
			_s.Data.Write(RecordFile, Encoding.UTF8.GetBytes(string.Join("\n", _records)));
		}
		catch
		{
		}
	}

	private string RecordSummary()
	{
		if (_records.Count == 0)
		{
			return L("받은 보라 재료 기록 없음");
		}
		IEnumerable<string> totals = from r in _records
			select r.Split('\t') into f
			where f.Length >= 3
			group f by f[1] into g
			select g.Key + " " + g.Sum((string[] f) => Int(f[2]));
		return L("받은 보라 재료 합계: ") + string.Join(", ", totals);
	}

	private string RecordLine(int i)
	{
		int idx = _records.Count - 1 - i;
		if (idx < 0)
		{
			return "";
		}
		string[] f = _records[idx].Split('\t');
		return (f.Length >= 3) ? (f[0] + "  " + f[1] + " ×" + f[2]) : _records[idx];
	}

	// Highest rank first, up to the remaining count. Bag items are used first (shared across quests in order).
	private void Recalc()
	{
		_plan = new List<Quest>();
		Dictionary<int, int> bag = new Dictionary<int, int>();
		foreach (Quest q in _all)
		{
			foreach (Need n in q.Needs)
			{
				bag[n.ItemId] = n.Have;
			}
		}
		foreach (Quest q in _all)
		{
			if (q.Finished || _plan.Count >= _left)
			{
				continue;
			}
			foreach (Need n in q.Needs)
			{
				int have = bag[n.ItemId];
				int use = Math.Min(have, n.Count);
				n.Buy = n.Count - use;
				bag[n.ItemId] = have - use;
			}
			if (q.CanBuy)
			{
				_plan.Add(q);
			}
		}
	}

	private static int Int(string s)
	{
		int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r);
		return r;
	}

	private static long Long(string s)
	{
		long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r);
		return r;
	}

	private string QuestText(Quest q)
	{
		string needs = string.Join(", ", q.Needs.Select((Need n) => (n.Buy > 0) ? Fmt("{0} {1} (구매 {2})", n.Name, n.Count, n.Buy) : $"{n.Name} {n.Count}"));
		string purple = (q.Purple.Count > 0) ? (" → " + string.Join(", ", q.Purple)) : "";
		string tail = q.Finished ? L(" · 완료") : (!q.CanBuy ? L(" · 상점에 없음, 건너뜀") : (_plan.Contains(q) ? "" : L(" · 이번엔 안 함")));
		return RankText(q.Rank) + " · " + needs + purple + tail;
	}

	private bool CanRun(out string why)
	{
		why = "";
		if (_phase != "")
		{
			why = L("진행 중");
			return false;
		}
		if (!_read)
		{
			why = L("먼저 [의뢰 확인]");
			return false;
		}
		if (_plan.Count == 0)
		{
			why = L("할 의뢰 없음");
			return false;
		}
		if (_coin < Total)
		{
			why = Fmt("가든 코인 부족 (보유 {0} / 필요 {1})", N0(_coin), N0(Total));
			return false;
		}
		return true;
	}

	private const string RunLua = @"
rawset(_G, '__gn_phase', 'busy') rawset(_G, '__gn_log', '') rawset(_G, '__gn_got', '')
pcall(function()
  local PLAN = __PLAN__
  local items, shop, house, hd = Z.VMMgr.GetVM('items'), Z.VMMgr.GetVM('shop'), Z.VMMgr.GetVM('house'), Z.DataMgr.Get('house_data')
  local IT, TT, ap = Z.TableMgr.GetTable('ItemTableMgr'), Z.TableMgr.GetTable('HomeTaskTableMgr'), Z.VMMgr.GetVM('awardpreview')
  local cs = Z.CancelSource.Rent()
  local lg, got = {}, {}
  local function log(s) lg[#lg + 1] = s rawset(_G, '__gn_log', table.concat(lg, '\n')) end
  local function cnt(id) return items.GetItemTotalCount(id) or 0 end
  local function nm(id) local n = tostring(id) pcall(function() n = items.GetItemName(id) end) return (tostring(n):gsub('|', '/')) end
  local function wait(fn) for _ = 1, 10 do if fn() then return true end Z.Delay(0.3, cs:CreateToken()) end return fn() end
  local function task(tid) local ti = hd:GetTaskInfo() return ti and ti.curTaskMap and ti.curTaskMap[tid], ti end
  -- purple (Quality >= 3) reward item ids of a quest -> bag count now
  local function purple(tid)
    local p = {}
    pcall(function()
      for _, a in ipairs(ap.GetAllAwardPreListByIds({ TT.GetRow(tid, true).AwardId })) do
        local ir = IT.GetRow(a.awardId, true)
        if ir and (ir.Quality or 0) >= 3 then p[a.awardId] = cnt(a.awardId) end
      end
    end)
    return p
  end
  -- one quest; returns nil to go on, or a stop reason
  local function one(f)
    local tid, rank = tonumber(f[1]), f[2]
    local t, ti = task(tid)
    if not ti or (ti.curLeftTimes or 0) <= 0 then return 'left0' end
    if not t then log('notlisted|' .. tid) return nil end
    if t.finished then log('already|' .. tid) return nil end
    for i = 3, #f, 4 do
      local id, need, mall, price = tonumber(f[i]), tonumber(f[i + 1]), tonumber(f[i + 2]), tonumber(f[i + 3])
      local buy = need - cnt(id)
      if buy > 0 then
        if mall == 0 then return 'noshop|' .. nm(id) end
        if cnt(10010) < buy * price then return 'coin' end
        local ok = pcall(function() shop.AsyncShopBuyItemList({ [mall] = { buyNum = buy } }, cs:CreateToken()) end)
        if not ok or not wait(function() return cnt(id) >= need end) then return 'buyfail|' .. nm(id) .. '|' .. buy end
        log('buy|' .. nm(id) .. '|' .. buy .. '|' .. (buy * price))
      end
    end
    local before = purple(tid)
    pcall(function() house.AsyncCommitHouseQuest(tid, cs:CreateToken()) end)
    if not wait(function() local x = task(tid) return x and x.finished end) then return 'commitfail|' .. tid end
    local pg = {}
    for id, n0 in pairs(before) do
      wait(function() return cnt(id) > n0 end)
      local d = cnt(id) - n0
      if d > 0 then
        got[#got + 1] = id .. '|' .. d .. '|' .. nm(id)
        pg[#pg + 1] = nm(id) .. ' ' .. d
        rawset(_G, '__gn_got', table.concat(got, '\n'))
      end
    end
    local _, ti2 = task(tid)
    log('done|' .. tid .. '|' .. rank .. '|' .. table.concat(pg, ', ') .. '|' .. tostring(ti2 and ti2.curLeftTimes))
    return nil
  end
  Z.CoroUtil.create_coro_xpcall(function()
    local ok, e = pcall(function()
      for part in string.gmatch(PLAN, '[^;]+') do
        local f = {} for x in string.gmatch(part, '[^,]+') do f[#f + 1] = x end
        local why = one(f)
        if why then log('stop|' .. why) rawset(_G, '__gn_phase', 'stop ' .. why) return end
      end
      rawset(_G, '__gn_phase', 'done')
    end)
    if not ok then log('error|' .. tostring(e)) rawset(_G, '__gn_phase', 'err ' .. tostring(e)) end
  end)()
end)";

	private void OnRunClick()
	{
		if (!CanRun(out string _))
		{
			return;
		}
		if (!_armed)
		{
			_armed = true;
			return;
		}
		_armed = false;
		// quest,rank,item,need,mall,price,item,need,mall,price...; (amounts are rechecked against the bag in Lua)
		string plan = string.Join(";", _plan.Select((Quest q) => q.Id + "," + q.Rank + string.Concat(q.Needs.Select((Need n) => $",{n.ItemId},{n.Count},{n.Mall},{n.Price}"))));
		_phase = "run";
		_log = "";
		_status = L("납품 진행 중…");
		_s.Lua.DoString(RunLua.Replace("__PLAN__", "'" + plan + "'"));
		_waitUntil = Environment.TickCount64 + 120000;
		_s.Log.Info("[Toolkit] garden run: " + plan);
	}

	private void OpenShop()
	{
		if (!_s.Lua.Ready)
		{
			return;
		}
		_s.Lua.DoString("pcall(function() require('ui.view_model.home.house_vm').OpenHouseShopView() end)");
	}

	// ---- Sophia's gathering entrust ----

	private (int Id, string Name, int Price)? SelItem
	{
		get
		{
			if (_selPro < 0 || _selPro >= _pros.Count)
			{
				return null;
			}
			List<(int, string, int)> items = _pros[_selPro].Items;
			if (_selItem < 0 || _selItem >= items.Count)
			{
				return null;
			}
			return items[_selItem];
		}
	}

	// Count the game window offers at most: min(coins / price, LifeCommissionMaxCount)
	private int EntrustCount
	{
		get
		{
			(int, string, int)? sel = SelItem;
			if (!sel.HasValue || sel.Value.Item3 <= 0)
			{
				return 0;
			}
			long n = _coin / sel.Value.Item3;
			if (_eMax > 0)
			{
				n = Math.Min(n, _eMax);
			}
			return (int)n;
		}
	}

	private string EntrustStatus()
	{
		if (_pros.Count == 0)
		{
			return L("채집 의뢰: [의뢰 확인] 후 표시");
		}
		if (_eState == 2)
		{
			long sec = Math.Max(0L, (_eEndAt - Environment.TickCount64) / 1000);
			return Fmt("채집 의뢰 진행 중: {0} {1}개 · 남은 {2}시간 {3}분", _eName, _eCount, sec / 3600, sec / 60 % 60);
		}
		if (_eState == 3 && _eBase != 0)
		{
			return Fmt("채집 의뢰 완료: {0} {1}개 · [받기]를 눌러 주세요", _eName, _eCount);
		}
		return L("채집 의뢰: 맡긴 것 없음");
	}

	private bool CanEntrust(out string why)
	{
		why = "";
		if (_phase != "")
		{
			why = L("진행 중");
			return false;
		}
		if (_pros.Count == 0)
		{
			why = L("먼저 [의뢰 확인]");
			return false;
		}
		if (_eState == 2)
		{
			why = L("맡긴 채집이 진행 중");
			return false;
		}
		if (!SelItem.HasValue)
		{
			why = L("품목을 골라 주세요");
			return false;
		}
		if (EntrustCount <= 0)
		{
			why = L("가든 코인 부족");
			return false;
		}
		return true;
	}

	private const string ClaimLua = @"
local function claim(ev, cs)
  if ev.EntrustCompleteType() ~= 3 then return true end
  pcall(function() ev.AsyncEntrustRewardReply(cs:CreateToken()) end)
  for _ = 1, 10 do if ev.EntrustCompleteType() ~= 3 then return true end Z.Delay(0.3, cs:CreateToken()) end
  return ev.EntrustCompleteType() ~= 3
end";

	private void OnClaimClick()
	{
		if (_phase != "" || _eState != 3)
		{
			return;
		}
		_phase = "claim";
		_status = L("채집 의뢰 받는 중…");
		_s.Lua.DoString(ClaimLua + @"
rawset(_G, '__gn_phase', 'busy') rawset(_G, '__gn_log', '')
pcall(function()
  local ev, cs = Z.VMMgr.GetVM('life_entrust'), Z.CancelSource.Rent()
  Z.CoroUtil.create_coro_xpcall(function()
    local ok, r = pcall(claim, ev, cs)
    rawset(_G, '__gn_phase', (ok and r) and 'done' or ('stop claimfail'))
  end)()
end)");
		_waitUntil = Environment.TickCount64 + 15000;
	}

	private void OnEntrustClick()
	{
		if (!CanEntrust(out string _))
		{
			return;
		}
		if (!_eArmed)
		{
			_eArmed = true;
			return;
		}
		_eArmed = false;
		Pro p = _pros[_selPro];
		(int Id, string Name, int Price) it = SelItem.Value;
		int n = EntrustCount;
		_phase = "entrust";
		_status = L("채집 의뢰 맡기는 중…");
		string lua = ClaimLua + @"
rawset(_G, '__gn_phase', 'busy') rawset(_G, '__gn_log', '')
pcall(function()
  local ev, cs = Z.VMMgr.GetVM('life_entrust'), Z.CancelSource.Rent()
  Z.CoroUtil.create_coro_xpcall(function()
    local ok, e = pcall(function()
      if not claim(ev, cs) then rawset(_G, '__gn_phase', 'stop claimfail') return end
      if ev.EntrustCompleteType() == 2 then rawset(_G, '__gn_phase', 'stop working') return end
      local items = Z.VMMgr.GetVM('items')
      if (items.GetItemTotalCount(10010) or 0) < __N__ * __PRICE__ then rawset(_G, '__gn_phase', 'stop coin') return end
      pcall(function() ev.AsyncStartEntrust(__PRO__, __BASE__, __N__, cs:CreateToken()) end)
      for _ = 1, 10 do if ev.EntrustCompleteType() == 2 then break end Z.Delay(0.3, cs:CreateToken()) end
      rawset(_G, '__gn_phase', ev.EntrustCompleteType() == 2 and 'done' or 'stop entrustfail')
    end)
    if not ok then rawset(_G, '__gn_phase', 'err ' .. tostring(e)) end
  end)()
end)";
		_s.Lua.DoString(lua.Replace("__PRO__", p.Id.ToString(CultureInfo.InvariantCulture)).Replace("__BASE__", it.Id.ToString(CultureInfo.InvariantCulture)).Replace("__N__", n.ToString(CultureInfo.InvariantCulture))
			.Replace("__PRICE__", it.Price.ToString(CultureInfo.InvariantCulture)));
		_waitUntil = Environment.TickCount64 + 20000;
		_s.Log.Info($"[Toolkit] garden entrust: pro {p.Id} base {it.Id} x{n}");
	}

	public void Tick()
	{
		if (_phase == "")
		{
			return;
		}
		long now = Environment.TickCount64;
		if (now < _nextPoll)
		{
			return;
		}
		_nextPoll = now + 400;
		string text = _s.Lua.ReadGlobalString("__gn_phase") ?? "";
		if (text == "busy" && now < _waitUntil)
		{
			return;
		}
		string phase = _phase;
		_phase = "";
		if (text == "busy")
		{
			_status = L("응답이 없어요. 잠시 뒤 다시 눌러 주세요");
			return;
		}
		if (phase == "read")
		{
			if (text.StartsWith("err"))
			{
				_status = L("오류: ") + text;
				return;
			}
			try
			{
				ParseRead();
			}
			catch (Exception ex)
			{
				_status = L("오류: ") + ex.Message;
			}
			return;
		}
		string done;
		if (phase == "run")
		{
			_log = _s.Lua.ReadGlobalString("__gn_log") ?? "";
			AddRecords(_s.Lua.ReadGlobalString("__gn_got") ?? "");
			_s.Log.Info("[Toolkit] garden result: " + text + " | " + _log.Replace("\n", " / "));
			done = L("납품 완료!");
		}
		else
		{
			_s.Log.Info("[Toolkit] garden " + phase + ": " + text);
			done = (phase == "claim") ? L("채집 의뢰를 받았어요") : L("채집 의뢰를 맡겼어요");
		}
		StartRead();
		_status = (text == "done") ? done : ((text.StartsWith("stop ") ? (L("멈춤: ") + StopText(text.Substring(5))) : (L("오류: ") + text)) + L(" · 다시 읽는 중…"));
	}

	// Lua returns "code|arg|arg"; turn it into localized text here.
	private string StopText(string code)
	{
		string[] p = code.Split('|');
		string A(int i) => (i < p.Length) ? p[i] : "";
		switch (p[0])
		{
		case "left0": return L("남은 횟수 없음");
		case "noshop": return Fmt("{0} 상점에 없음", A(1));
		case "coin": return L("가든 코인 부족");
		case "buyfail": return Fmt("{0} {1}개 구매가 확인 안 됨", A(1), A(2));
		case "commitfail": return Fmt("의뢰 {0} 제출이 확인 안 됨", A(1));
		case "claimfail": return L("채집 받기가 확인 안 됨");
		case "working": return L("이미 진행 중");
		case "entrustfail": return L("맡기기가 확인 안 됨");
		default: return code;
		}
	}

	private void Build()
	{
		Func<ColorRgba?> color = () => _s.Theme.Colors.TextMuted;
		HudElement[] rows = new HudElement[MaxRows];
		for (int k = 0; k < MaxRows; k++)
		{
			int i = k;
			rows[k] = new RowElement(new HudElement[2]
			{
				new TextElement(() => (i < _all.Count) ? QuestText(_all[i]) : "", () => (i < _all.Count && (_all[i].Finished || !_plan.Contains(_all[i]))) ? color() : null, Emphasis: false, 480f),
				new TextElement(() => (i < _all.Count && _plan.Contains(_all[i]) && _all[i].Cost > 0) ? N0(_all[i].Cost) : "", null, Emphasis: true, 70f, TextAlign.Right, Shadow: false, 0, 1, NoWrap: true)
			}, 6f, RowJustify.Left);
		}
		HudElement[] recRows = new HudElement[MaxRecords];
		for (int k = 0; k < MaxRecords; k++)
		{
			int i = k;
			recRows[k] = new TextElement(() => RecordLine(i), color, emphasis: false, 560f, TextAlign.Left, shadow: false, 11);
		}
		string why;
		string ewhy;
		HudElement root = new ColumnElement(new HudElement[15]
		{
			new RowElement(new HudElement[2]
			{
				new ButtonElement(() => (_phase == "read") ? L("읽는 중…") : L("의뢰 확인"), StartRead, () => _phase == "", null, null, 140f),
				new ButtonElement(() => L("가든 상점"), OpenShop, () => _s.Lua.Ready, null, null, 140f)
			}, 8f, RowJustify.Left),
			new TextElement(() => _status, color, Emphasis: false, 560f),
			new SeparatorElement(),
			new RowElement(new HudElement[2]
			{
				new TextElement(() => L("의뢰 (높은 등급부터 · 회색 = 이번엔 안 함)"), color, Emphasis: false, 480f),
				new TextElement(() => L("코인"), color, Emphasis: false, 70f, TextAlign.Right)
			}, 6f, RowJustify.Left),
			new ListElement(() => Math.Min(_all.Count, MaxRows), rows),
			new ButtonElement(() => CanRun(out why) ? ((!_armed) ? Fmt("구매 후 납품 ({0}건 · {1} 코인)", _plan.Count, N0(Total)) : Fmt("한 번 더 누르면 진행 ({0} 코인)", N0(Total))) : why, OnRunClick, () => CanRun(out why), null, () => _armed, 320f),
			new TextElement(() => L("가방 재료 먼저 사용 · 모자란 만큼 가든 상점 [재료]에서 구매 · 확인 안 되면 멈춤"), color, emphasis: false, 560f, TextAlign.Left, shadow: false, 11),
			new SeparatorElement(),
			new TextElement(RecordSummary, null, Emphasis: false, 560f),
			new ListElement(() => Math.Min(_records.Count, MaxRecords), recRows),
			new SeparatorElement(),
			new TextElement(EntrustStatus, null, Emphasis: false, 560f),
			new RowElement(new HudElement[3]
			{
				new DropdownElement(() => _selPro, () => _pros.Select((Pro p) => p.Name).ToArray(), delegate(int v)
				{
					if (v >= 0 && v < _pros.Count && v != _selPro)
					{
						_selPro = v;
						_selItem = 0;
						_eArmed = false;
					}
				}, 120f),
				new DropdownElement(() => _selItem, () => (_selPro >= 0 && _selPro < _pros.Count) ? _pros[_selPro].Items.Select(((int Id, string Name, int Price) x) => x.Name).ToArray() : Array.Empty<string>(), delegate(int v)
				{
					_selItem = v;
					_eArmed = false;
				}, 220f),
				new ButtonElement(() => L("받기"), OnClaimClick, () => _phase == "" && _eState == 3 && _eBase != 0, null, null, 80f)
			}, 8f, RowJustify.Left),
			new ButtonElement(delegate
			{
				if (!CanEntrust(out ewhy))
				{
					return ewhy;
				}
				int n = EntrustCount;
				int price = SelItem?.Price ?? 0;
				return (!_eArmed) ? Fmt("맡기기 ({0}개 · {1} 코인 · {2:0.#}시간)", n, N0((long)n * price), n * 100 / 3600.0) : Fmt("한 번 더 누르면 맡기기 ({0} 코인)", N0((long)n * price));
			}, OnEntrustClick, () => CanEntrust(out ewhy), null, () => _eArmed, 320f),
			new TextElement(() => L("채집 의뢰는 소피아(창고 관리)의 생활 클래스 채집 의뢰와 같아요 · 개수는 창의 최대값(코인·상한 중 작은 쪽) · 완료된 게 있으면 먼저 받고 맡김"), color, emphasis: false, 560f, TextAlign.Left, shadow: false, 11)
		}, 6f);
		_win = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.garden", L("가든 납품"), new WindowRect((float)_s.Framework.ScreenWidth - 620f, 200f, 600f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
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
