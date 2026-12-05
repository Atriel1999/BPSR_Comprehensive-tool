using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

internal sealed class Life : IDisposable
{
	private sealed class Row
	{
		public int ProId;

		public string Name = "";

		public double Avg;

		public int Price;

		public double Gross;

		public double Mat;

		public double Net;

		public string Dist = "";

		public string PriceText = "";

		public double? HiNet;
	}

	private readonly IPluginServices _s;

	private readonly Func<string, string> L;

	private IConfigSection? _cfg;

	private IWindowControl? _main;

	private IWindowControl? _detail;

	private IDisposable? _launcher;

	private const int Season = 4;

	private static readonly int[] CommonRecipes = new int[19]
	{
		2010032, 2010069, 2020025, 2020026, 2020094, 2020095, 2030030, 2030031, 2030032, 2030033,
		2030034, 2030035, 2060001, 2060002, 2060003, 2060004, 2060005, 2060006, 2060007
	};

	private static readonly int[] ProIds = new int[9] { 101, 102, 103, 201, 202, 203, 204, 205, 206 };

	private static readonly string[] ProKo = new string[9] { "식물학", "광물학", "결정학", "요리", "연금술", "주조", "공예", "목공", "직조" };

	private readonly string[] _proName = (string[])ProKo.Clone();

	private List<Row> _rows = new List<Row>();

	private int _rate;

	private string _rateDate = "";

	private string _status = "";

	private int _filter = -1;

	private int _detailFilter;

	private List<Row> _top = new List<Row>();

	private List<Row> _det = new List<Row>();

	private const int TopN = 10;

	private const int DetailRows = 80;

	private long _rateWaitUntil;

	private long _nextPoll;

	internal const string RateLua = "\npcall(function()\n  if rawget(_G, '__tk_rate_busy') then return end\n  rawset(_G, '__tk_rate_busy', true)\n  local td, tvm = Z.DataMgr.Get('trade_data'), Z.VMMgr.GetVM('trade')\n  local cs = Z.CancelSource.Rent()\n  Z.CoroUtil.create_coro_xpcall(function()\n    pcall(function()\n      if (td.ServerRate or 0) <= 0 then tvm:AsyncExchangeSellItem(cs:CreateToken()) end\n      if (td.ServerRate or 0) > 0 then rawset(_G, '__tk_rate', tostring(td.ServerRate)) rawset(_G, '__tk_rate_src', 'server') return end\n      local REF = 1220411\n      local sd = Z.TableMgr.GetTable('StallDetailTableMgr').GetRow(REF, true)\n      local rec = sd and tonumber(tostring(sd.RecommendedPrice)) or 0\n      tvm:AsyncExchangeItem(REF, {}, false, cs:CreateToken())\n      local l = td.ExchangePriceItemList and td.ExchangePriceItemList[REF]\n      if rec > 0 and l and l[1] and (l[1].price or 0) > 0 then\n        rawset(_G, '__tk_rate', tostring(math.floor(l[1].price * 500 / rec + 0.5))) rawset(_G, '__tk_rate_src', 'prism')\n      end\n    end)\n    rawset(_G, '__tk_rate_busy', nil)\n  end)()\nend)";

	private const string Script = "\nrawset(_G,'__lp_err','') rawset(_G,'__lp_out','') rawset(_G,'__lp_pro','')\nlocal ok, e = pcall(function()\nlocal RATE, SEASON, COMMON = __RATE__, __SEASON__, {__COMMON__}\nlocal function num(x) return tonumber(tostring(x)) or 0 end\nlocal function T(n) return Z.TableMgr.GetTable(n) end\nlocal IT, PK, AW = T('ItemTableMgr'), T('AwardPackageTableMgr'), T('AwardTableMgr')\nlocal function row(t, id) local ok, r = pcall(function() return t.GetRow(id, true) end) if ok then return r end end\nlocal function list(v) local o = {} if type(v) == 'table' then for i = 1, #v do o[i] = v[i] end elseif v ~= nil then o[1] = v end return o end\nlocal price = {}\nlocal SD = T('StallDetailTableMgr')\nfor k in pairs(SD.GetDatas()) do local r = row(SD, k) if r then local rp = num(r.RecommendedPrice) if rp > 0 then price[num(r.ItemID)] = math.floor(rp * RATE / 500 + 0.5) end end end\nlocal function iname(id) local r = row(IT, id) return r and tostring(r.Name) or ('#' .. id) end\n-- 보상 꾸러미 → { {rate, rule, ents={{item,min,max}}, w={...}} }\nlocal function groups(pid)\n  local g = {}\n  local p = row(PK, pid)\n  local ids, rates = {}, {}\n  if p then\n    for i, c in ipairs(list(p.PackContent)) do ids[#ids+1] = num(list(c)[1]) end\n    for i, x in ipairs(list(p.GroupRates)) do rates[i] = num(x) end\n  else ids = { pid } end\n  for i, aid in ipairs(ids) do\n    local a = row(AW, aid)\n    if a then\n      local ents = {}\n      for _, c in ipairs(list(a.GroupContent)) do local l = list(c) ents[#ents+1] = { num(l[1]), num(l[2]), num(l[3]) } end\n      local w = {} for j, x in ipairs(list(a.GroupWeight)) do w[j] = num(x) end\n      g[#g+1] = { rate = (#rates == #ids and rates[i] or 10000) / 10000, rule = num(a.RandomRule), ents = ents, w = w }\n    end\n  end\n  return g\nend\n-- 그룹 하나에서 item 개수 분포 {qty=prob} (rate 포함, 0개 포함)\nlocal function gdist(gr, item)\n  local function has(x) if type(item) == 'table' then return item[x] == true end return x == item end\n  local d = {}\n  local function add(q, p) d[q] = (d[q] or 0) + p end\n  local tot = 0 for _, x in ipairs(gr.w) do tot = tot + x end\n  if gr.rule == 4 and #gr.w == #gr.ents and tot > 0 then\n    local pnone = 1\n    for j, e in ipairs(gr.ents) do\n      local pe = gr.w[j] / tot\n      if has(e[1]) then\n        local n = e[3] - e[2] + 1\n        for q = e[2], e[3] do add(q, gr.rate * pe / n) end\n        pnone = pnone - pe\n      end\n    end\n    add(0, 1 - gr.rate + gr.rate * pnone)\n  else\n    local base = { [0] = 1 }\n    for _, e in ipairs(gr.ents) do\n      if has(e[1]) then\n        local nd = {}\n        local n = e[3] - e[2] + 1\n        for q0, p0 in pairs(base) do for q = e[2], e[3] do nd[q0 + q] = (nd[q0 + q] or 0) + p0 / n end end\n        base = nd\n      end\n    end\n    for q, p in pairs(base) do add(q, p * gr.rate) end\n    add(0, 1 - gr.rate)\n  end\n  return d\nend\nlocal function conv(a, b) local o = {} for qa, pa in pairs(a) do for qb, pb in pairs(b) do o[qa + qb] = (o[qa + qb] or 0) + pa * pb end end return o end\nlocal function evaluate(awards)\n  local gs = {}\n  for _, pid in ipairs(awards) do for _, g in ipairs(groups(pid)) do gs[#gs+1] = g end end\n  local main = gs[1] and gs[1].ents[1] and gs[1].ents[1][1] or 0\n  local value, items, exp = 0, {}, {}\n  for _, g in ipairs(gs) do for _, e in ipairs(g.ents) do items[e[1]] = true end end\n  for item in pairs(items) do\n    local x = 0\n    for _, g in ipairs(gs) do for q, p in pairs(gdist(g, item)) do x = x + q * p end end\n    exp[item] = x\n    value = value + x * (price[item] or 0)\n  end\n  -- 같은 결과물의 레벨 묶음 (아이템 번호 끝자리만 다른 것: 1015211 Lv.1 / 1015212 Lv.2 …)\n  local fam, famList, mb = {}, {}, math.floor(main / 10)\n  for item in pairs(items) do if math.floor(item / 10) == mb then fam[item] = true famList[#famList+1] = item end end\n  table.sort(famList)\n  local dist = { [0] = 1 }\n  for _, g in ipairs(gs) do dist = conv(dist, gdist(g, fam)) end\n  local avg = 0 for q, p in pairs(dist) do avg = avg + q * p end\n  local parts, keys = {}, {}\n  for q, p in pairs(dist) do if p > 0.0005 then keys[#keys+1] = q end end\n  table.sort(keys, function(x, y) return dist[x] > dist[y] end)\n  for i, q in ipairs(keys) do if i > 5 then parts[#parts+1] = '…' break end parts[#parts+1] = q .. 'U(' .. string.format('%.3g', dist[q] * 100) .. '%)' end\n  local detail, ptxt, hiVal = table.concat(parts, ', '), tostring(price[main] or 0), nil\n  if #famList > 1 and avg > 0 then\n    local sh, pr = {}, {}\n    for _, id in ipairs(famList) do\n      sh[#sh+1] = 'Lv.' .. (id % 10) .. ' ' .. string.format('%.3g', exp[id] / avg * 100) .. '%'\n      pr[#pr+1] = tostring(price[id] or 0)\n    end\n    detail = detail .. '  ·  ' .. table.concat(sh, ' / ')\n    ptxt = table.concat(pr, ' / ')\n    local hi = famList[#famList]\n    hiVal = exp[hi] * (price[hi] or 0)\n  end\n  return main, avg, value, detail, ptxt, hiVal\nend\nlocal function lastSpecial(r) local s = list(r.SpecialAward) if #s > 0 then return num(list(s[#s])[1]) end end\nlocal function cost(r) local c = list(r.Cost) if #c >= 2 and num(c[1]) == 20003 then return num(c[2]) end return 0 end\nlocal out = {}\nlocal function emit(pro, r, awards, mat)\n  local fc = cost(r)\n  local sp = lastSpecial(r) if sp then awards[#awards+1] = sp end\n  local main, avg, value, d, ptxt, hiVal = evaluate(awards)\n  local n = 400 / fc\n  out[#out+1] = table.concat({ pro, (tostring(r.Name):gsub('[\\t\\n]', ' ')), string.format('%.4f', avg), price[main] or 0,\n    string.format('%.1f', value * n), string.format('%.1f', mat * n), string.format('%.1f', (value - mat) * n), d,\n    ptxt, hiVal and string.format('%.1f', (hiVal - mat) * n) or '' }, '\\t')\nend\nlocal CL = T('LifeCollectListTableMgr')\nfor k in pairs(CL.GetDatas()) do\n  local r = row(CL, k)\n  if r and num(r.SeasonId) == SEASON and cost(r) > 0 then emit(num(r.LifeProId), r, { num(r.Award) }, 0) end\nend\nlocal PL = T('LifeProductionListTableMgr')\nfor k in pairs(PL.GetDatas()) do\n  local r = row(PL, k)\n  if r and cost(r) > 0 and (num(r.SeasonId) == SEASON or COMMON[num(r.Id)]) then\n    local mat = 0\n    for _, m in ipairs(list(r.NeedMaterial)) do local l = list(m) local id = num(l[1]) if id > 0 then mat = mat + (price[id] or 0) * num(l[2]) end end\n    local aw = {} for _, a in ipairs(list(r.Award)) do aw[#aw+1] = num(a) end\n    emit(num(r.LifeProId), r, aw, mat)\n  end\nend\nrawset(_G, '__lp_out', table.concat(out, '\\n'))\nlocal LPT = T('LifeProfessionTableMgr') local pn = {}\nfor k in pairs(LPT.GetDatas()) do local r = row(LPT, k) if r then pn[#pn+1] = num(r.ProId) .. '\\t' .. tostring(r.Name) end end\nrawset(_G, '__lp_pro', table.concat(pn, '\\n'))\nend)\nif not ok then rawset(_G, '__lp_err', tostring(e)) end\n";

	public int Rate
	{
		get
		{
			if (!(_rateDate == Today()))
			{
				return 0;
			}
			return _rate;
		}
	}

	public Life(IPluginServices s, Func<string, string> l)
	{
		_s = s;
		L = l;
	}

	public void Init()
	{
		try
		{
			_cfg = _s.Config.GetSection("life");
			_rate = (int)_cfg.Get("rate", 0f);
			_rateDate = _cfg.Get("rate_date", "");
		}
		catch
		{
		}
		_status = ((_rate > 0) ? Fmt("저장된 배율 {0} ({1})", _rate, _rateDate) : L("[시세 읽기]를 눌러 주세요"));
		BuildMain();
		BuildDetail();
	}

	private string _probe = "";

	// Scene 9 name in the current game language; changes when the player switches language.
	private string LangProbe()
	{
		try
		{
			_s.Lua.DoString("rawset(_G,'__lf_probe','') pcall(function() rawset(_G,'__lf_probe', tostring(Z.TableMgr.GetTable('SceneTableMgr').GetRow(9, true).Name)) end)");
			return _s.Lua.ReadGlobalString("__lf_probe") ?? "";
		}
		catch
		{
			return "";
		}
	}

	public void Open()
	{
		try
		{
			// Item and profession names come from game tables: recompute (no server request, rate is kept) after a language change.
			if (_s.Lua.Ready)
			{
				string probe = LangProbe();
				if (_rows.Count > 0 && _probe != "" && probe != _probe && _rate > 0)
				{
					ReadAndCompute();
				}
				_probe = probe;
			}
			_main?.SetVisible(visible: true);
			_main?.BringToFront();
		}
		catch
		{
		}
	}

	public string CardStatus()
	{
		if (_rows.Count <= 0)
		{
			// Half-width hub card: keep it short
			if (_rate <= 0)
			{
				return L("계산 전");
			}
			return Fmt("배율 {0} · 계산 전", _rate);
		}
		return Fmt("1위 {0}/400", N0(_rows[0].Net));
	}

	public void Dispose()
	{
		try
		{
			_launcher?.Dispose();
		}
		catch
		{
		}
		try
		{
			_main?.Remove();
			_detail?.Remove();
		}
		catch
		{
		}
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

	private static string Today()
	{
		return DateTime.Now.ToString("yyyy-MM-dd");
	}

	private void ReadAndCompute()
	{
		try
		{
			if (!_s.Lua.Ready)
			{
				_status = L("게임 준비 중");
				return;
			}
			if (_rateDate != Today() || _rate <= 0)
			{
				int num = ReadRate();
				if (num <= 0)
				{
					RequestRate();
					_rateWaitUntil = Environment.TickCount64 + 10000;
					_status = L("서버 배율 받는 중…");
					return;
				}
				SetRate(num);
			}
			Compute();
			_status = Fmt("배율 {0} ({1}) · {2}개 계산", _rate, _rateDate, _rows.Count);
		}
		catch (Exception ex)
		{
			_status = L("오류: ") + (ex.InnerException?.Message ?? ex.Message);
		}
	}

	public void Tick()
	{
		if (_rateWaitUntil == 0L)
		{
			return;
		}
		long tickCount = Environment.TickCount64;
		if (tickCount < _nextPoll)
		{
			return;
		}
		_nextPoll = tickCount + 500;
		try
		{
			int num = ReadRate();
			if (num > 0)
			{
				_rateWaitUntil = 0L;
				SetRate(num);
				Compute();
				_status = Fmt("배율 {0} ({1}) · {2}개 계산", _rate, _rateDate, _rows.Count);
			}
			else if (tickCount > _rateWaitUntil)
			{
				_rateWaitUntil = 0L;
				_status = L("서버 배율을 못 받았어요. 거래소를 한 번 열고 다시 눌러 주세요");
			}
		}
		catch (Exception ex)
		{
			_rateWaitUntil = 0L;
			_status = "오류: " + ex.Message;
		}
	}

	private int ReadRate()
	{
		_s.Lua.DoString("rawset(_G,'__lp_rate','') pcall(function() local t=Z.DataMgr.Get('trade_data') local r=t and t.ServerRate or 0 if r <= 0 then r = tonumber(rawget(_G,'__tk_rate') or 0) or 0 end rawset(_G,'__lp_rate',tostring(r)) end)");
		int.TryParse(_s.Lua.ReadGlobalString("__lp_rate") ?? "", out var result);
		return result;
	}

	private void RequestRate()
	{
		_s.Lua.DoString("\npcall(function()\n  if rawget(_G, '__tk_rate_busy') then return end\n  rawset(_G, '__tk_rate_busy', true)\n  local td, tvm = Z.DataMgr.Get('trade_data'), Z.VMMgr.GetVM('trade')\n  local cs = Z.CancelSource.Rent()\n  Z.CoroUtil.create_coro_xpcall(function()\n    pcall(function()\n      if (td.ServerRate or 0) <= 0 then tvm:AsyncExchangeSellItem(cs:CreateToken()) end\n      if (td.ServerRate or 0) > 0 then rawset(_G, '__tk_rate', tostring(td.ServerRate)) rawset(_G, '__tk_rate_src', 'server') return end\n      local REF = 1220411\n      local sd = Z.TableMgr.GetTable('StallDetailTableMgr').GetRow(REF, true)\n      local rec = sd and tonumber(tostring(sd.RecommendedPrice)) or 0\n      tvm:AsyncExchangeItem(REF, {}, false, cs:CreateToken())\n      local l = td.ExchangePriceItemList and td.ExchangePriceItemList[REF]\n      if rec > 0 and l and l[1] and (l[1].price or 0) > 0 then\n        rawset(_G, '__tk_rate', tostring(math.floor(l[1].price * 500 / rec + 0.5))) rawset(_G, '__tk_rate_src', 'prism')\n      end\n    end)\n    rawset(_G, '__tk_rate_busy', nil)\n  end)()\nend)");
	}

	private void SetRate(int r)
	{
		_rate = r;
		_rateDate = Today();
		try
		{
			_cfg?.Set("rate", (float)r);
			_cfg?.Set("rate_date", _rateDate);
			_cfg?.Save();
		}
		catch
		{
		}
	}

	private void Compute()
	{
		string chunk = "\nrawset(_G,'__lp_err','') rawset(_G,'__lp_out','') rawset(_G,'__lp_pro','')\nlocal ok, e = pcall(function()\nlocal RATE, SEASON, COMMON = __RATE__, __SEASON__, {__COMMON__}\nlocal function num(x) return tonumber(tostring(x)) or 0 end\nlocal function T(n) return Z.TableMgr.GetTable(n) end\nlocal IT, PK, AW = T('ItemTableMgr'), T('AwardPackageTableMgr'), T('AwardTableMgr')\nlocal function row(t, id) local ok, r = pcall(function() return t.GetRow(id, true) end) if ok then return r end end\nlocal function list(v) local o = {} if type(v) == 'table' then for i = 1, #v do o[i] = v[i] end elseif v ~= nil then o[1] = v end return o end\nlocal price = {}\nlocal SD = T('StallDetailTableMgr')\nfor k in pairs(SD.GetDatas()) do local r = row(SD, k) if r then local rp = num(r.RecommendedPrice) if rp > 0 then price[num(r.ItemID)] = math.floor(rp * RATE / 500 + 0.5) end end end\nlocal function iname(id) local r = row(IT, id) return r and tostring(r.Name) or ('#' .. id) end\n-- 보상 꾸러미 → { {rate, rule, ents={{item,min,max}}, w={...}} }\nlocal function groups(pid)\n  local g = {}\n  local p = row(PK, pid)\n  local ids, rates = {}, {}\n  if p then\n    for i, c in ipairs(list(p.PackContent)) do ids[#ids+1] = num(list(c)[1]) end\n    for i, x in ipairs(list(p.GroupRates)) do rates[i] = num(x) end\n  else ids = { pid } end\n  for i, aid in ipairs(ids) do\n    local a = row(AW, aid)\n    if a then\n      local ents = {}\n      for _, c in ipairs(list(a.GroupContent)) do local l = list(c) ents[#ents+1] = { num(l[1]), num(l[2]), num(l[3]) } end\n      local w = {} for j, x in ipairs(list(a.GroupWeight)) do w[j] = num(x) end\n      g[#g+1] = { rate = (#rates == #ids and rates[i] or 10000) / 10000, rule = num(a.RandomRule), ents = ents, w = w }\n    end\n  end\n  return g\nend\n-- 그룹 하나에서 item 개수 분포 {qty=prob} (rate 포함, 0개 포함)\nlocal function gdist(gr, item)\n  local function has(x) if type(item) == 'table' then return item[x] == true end return x == item end\n  local d = {}\n  local function add(q, p) d[q] = (d[q] or 0) + p end\n  local tot = 0 for _, x in ipairs(gr.w) do tot = tot + x end\n  if gr.rule == 4 and #gr.w == #gr.ents and tot > 0 then\n    local pnone = 1\n    for j, e in ipairs(gr.ents) do\n      local pe = gr.w[j] / tot\n      if has(e[1]) then\n        local n = e[3] - e[2] + 1\n        for q = e[2], e[3] do add(q, gr.rate * pe / n) end\n        pnone = pnone - pe\n      end\n    end\n    add(0, 1 - gr.rate + gr.rate * pnone)\n  else\n    local base = { [0] = 1 }\n    for _, e in ipairs(gr.ents) do\n      if has(e[1]) then\n        local nd = {}\n        local n = e[3] - e[2] + 1\n        for q0, p0 in pairs(base) do for q = e[2], e[3] do nd[q0 + q] = (nd[q0 + q] or 0) + p0 / n end end\n        base = nd\n      end\n    end\n    for q, p in pairs(base) do add(q, p * gr.rate) end\n    add(0, 1 - gr.rate)\n  end\n  return d\nend\nlocal function conv(a, b) local o = {} for qa, pa in pairs(a) do for qb, pb in pairs(b) do o[qa + qb] = (o[qa + qb] or 0) + pa * pb end end return o end\nlocal function evaluate(awards)\n  local gs = {}\n  for _, pid in ipairs(awards) do for _, g in ipairs(groups(pid)) do gs[#gs+1] = g end end\n  local main = gs[1] and gs[1].ents[1] and gs[1].ents[1][1] or 0\n  local value, items, exp = 0, {}, {}\n  for _, g in ipairs(gs) do for _, e in ipairs(g.ents) do items[e[1]] = true end end\n  for item in pairs(items) do\n    local x = 0\n    for _, g in ipairs(gs) do for q, p in pairs(gdist(g, item)) do x = x + q * p end end\n    exp[item] = x\n    value = value + x * (price[item] or 0)\n  end\n  -- 같은 결과물의 레벨 묶음 (아이템 번호 끝자리만 다른 것: 1015211 Lv.1 / 1015212 Lv.2 …)\n  local fam, famList, mb = {}, {}, math.floor(main / 10)\n  for item in pairs(items) do if math.floor(item / 10) == mb then fam[item] = true famList[#famList+1] = item end end\n  table.sort(famList)\n  local dist = { [0] = 1 }\n  for _, g in ipairs(gs) do dist = conv(dist, gdist(g, fam)) end\n  local avg = 0 for q, p in pairs(dist) do avg = avg + q * p end\n  local parts, keys = {}, {}\n  for q, p in pairs(dist) do if p > 0.0005 then keys[#keys+1] = q end end\n  table.sort(keys, function(x, y) return dist[x] > dist[y] end)\n  for i, q in ipairs(keys) do if i > 5 then parts[#parts+1] = '…' break end parts[#parts+1] = q .. 'U(' .. string.format('%.3g', dist[q] * 100) .. '%)' end\n  local detail, ptxt, hiVal = table.concat(parts, ', '), tostring(price[main] or 0), nil\n  if #famList > 1 and avg > 0 then\n    local sh, pr = {}, {}\n    for _, id in ipairs(famList) do\n      sh[#sh+1] = 'Lv.' .. (id % 10) .. ' ' .. string.format('%.3g', exp[id] / avg * 100) .. '%'\n      pr[#pr+1] = tostring(price[id] or 0)\n    end\n    detail = detail .. '  ·  ' .. table.concat(sh, ' / ')\n    ptxt = table.concat(pr, ' / ')\n    local hi = famList[#famList]\n    hiVal = exp[hi] * (price[hi] or 0)\n  end\n  return main, avg, value, detail, ptxt, hiVal\nend\nlocal function lastSpecial(r) local s = list(r.SpecialAward) if #s > 0 then return num(list(s[#s])[1]) end end\nlocal function cost(r) local c = list(r.Cost) if #c >= 2 and num(c[1]) == 20003 then return num(c[2]) end return 0 end\nlocal out = {}\nlocal function emit(pro, r, awards, mat)\n  local fc = cost(r)\n  local sp = lastSpecial(r) if sp then awards[#awards+1] = sp end\n  local main, avg, value, d, ptxt, hiVal = evaluate(awards)\n  local n = 400 / fc\n  out[#out+1] = table.concat({ pro, (tostring(r.Name):gsub('[\\t\\n]', ' ')), string.format('%.4f', avg), price[main] or 0,\n    string.format('%.1f', value * n), string.format('%.1f', mat * n), string.format('%.1f', (value - mat) * n), d,\n    ptxt, hiVal and string.format('%.1f', (hiVal - mat) * n) or '' }, '\\t')\nend\nlocal CL = T('LifeCollectListTableMgr')\nfor k in pairs(CL.GetDatas()) do\n  local r = row(CL, k)\n  if r and num(r.SeasonId) == SEASON and cost(r) > 0 then emit(num(r.LifeProId), r, { num(r.Award) }, 0) end\nend\nlocal PL = T('LifeProductionListTableMgr')\nfor k in pairs(PL.GetDatas()) do\n  local r = row(PL, k)\n  if r and cost(r) > 0 and (num(r.SeasonId) == SEASON or COMMON[num(r.Id)]) then\n    local mat = 0\n    for _, m in ipairs(list(r.NeedMaterial)) do local l = list(m) local id = num(l[1]) if id > 0 then mat = mat + (price[id] or 0) * num(l[2]) end end\n    local aw = {} for _, a in ipairs(list(r.Award)) do aw[#aw+1] = num(a) end\n    emit(num(r.LifeProId), r, aw, mat)\n  end\nend\nrawset(_G, '__lp_out', table.concat(out, '\\n'))\nlocal LPT = T('LifeProfessionTableMgr') local pn = {}\nfor k in pairs(LPT.GetDatas()) do local r = row(LPT, k) if r then pn[#pn+1] = num(r.ProId) .. '\\t' .. tostring(r.Name) end end\nrawset(_G, '__lp_pro', table.concat(pn, '\\n'))\nend)\nif not ok then rawset(_G, '__lp_err', tostring(e)) end\n".Replace("__RATE__", _rate.ToString(CultureInfo.InvariantCulture)).Replace("__SEASON__", 4.ToString(CultureInfo.InvariantCulture)).Replace("__COMMON__", string.Join(",", CommonRecipes.Select((int i) => "[" + i + "]=true")));
		_s.Lua.DoString(chunk);
		string text = _s.Lua.ReadGlobalString("__lp_err") ?? "";
		if (text.Length > 0)
		{
			throw new Exception(text);
		}
		string[] array = (_s.Lua.ReadGlobalString("__lp_pro") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
		for (int num = 0; num < array.Length; num++)
		{
			string[] array2 = array[num].Split('\t');
			if (array2.Length >= 2)
			{
				int num2 = Array.IndexOf(ProIds, int.Parse(array2[0]));
				if (num2 >= 0 && array2[1].Length > 0)
				{
					_proName[num2] = array2[1];
				}
			}
		}
		List<Row> list = new List<Row>();
		array = (_s.Lua.ReadGlobalString("__lp_out") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
		for (int num = 0; num < array.Length; num++)
		{
			string[] array3 = array[num].Split('\t');
			if (array3.Length >= 8)
			{
				list.Add(new Row
				{
					ProId = int.Parse(array3[0]),
					Name = array3[1],
					Avg = D(array3[2]),
					Price = (int)D(array3[3]),
					Gross = D(array3[4]),
					Mat = D(array3[5]),
					Net = D(array3[6]),
					Dist = array3[7].Replace("U(", L("개") + "("),
					PriceText = ((array3.Length > 8) ? PrettyPrices(array3[8]) : N0(D(array3[3]))),
					HiNet = ((array3.Length > 9 && array3[9].Length > 0) ? new double?(D(array3[9])) : ((double?)null))
				});
			}
		}
		_rows = list.OrderByDescending((Row r) => r.Net).ToList();
		Refilter();
		static double D(string x)
		{
			if (!double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
			{
				return 0.0;
			}
			return result;
		}
	}

	private void Refilter()
	{
		IEnumerable<Row> source;
		if (_filter >= 0)
		{
			source = _rows.Where((Row r) => r.ProId == ProIds[_filter]);
		}
		else
		{
			IEnumerable<Row> rows = _rows;
			source = rows;
		}
		_top = source.Take(10).ToList();
		_det = (from r in _rows
			where r.ProId == ProIds[_detailFilter]
			orderby r.Price descending, r.Net descending
			select r).Take(80).ToList();
	}

	private static string N0(double v)
	{
		return v.ToString("#,0", CultureInfo.InvariantCulture);
	}

	private static string PrettyPrices(string s)
	{
		double result;
		return string.Join(" / ", from x in s.Split(" / ")
			select (!double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out result)) ? x : N0(result));
	}

	private void BuildMain()
	{
		Func<ColorRgba?> color = () => _s.Theme.Colors.TextMuted;
		HudElement[] array = new HudElement[10];
		for (int num = 0; num < 10; num++)
		{
			int i = num;
			array[num] = new RowElement(new HudElement[3]
			{
				new TextElement(() => (i >= _top.Count) ? "" : (i + 1 + ". " + _top[i].Name), null, Emphasis: false, 230f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
				new TextElement(() => (i >= _top.Count) ? "" : N0(_top[i].Price), null, Emphasis: false, 80f, TextAlign.Right, Shadow: false, 0, 1, NoWrap: true),
				new TextElement(() => (i >= _top.Count) ? "" : N0(_top[i].Net), null, Emphasis: true, 100f, TextAlign.Right, Shadow: false, 0, 1, NoWrap: true)
			}, 6f, RowJustify.Left);
		}
		HudElement[] radios = new HudElement[ProIds.Length + 1];
		radios[0] = new ButtonElement(() => L("전체"), delegate
		{
			_filter = -1;
			Refilter();
		}, null, null, () => _filter < 0, 78f);
		for (int num2 = 0; num2 < ProIds.Length; num2++)
		{
			int i2 = num2;
			radios[num2 + 1] = new ButtonElement(() => _proName[i2], delegate
			{
				_filter = i2;
				Refilter();
			}, null, null, () => _filter == i2, 78f);
		}
		HudElement root = new ColumnElement(new HudElement[10]
		{
			new RowElement(new HudElement[2]
			{
				new ButtonElement(() => L("시세 읽기 · 계산"), ReadAndCompute, null, null, null, 140f),
				new ButtonElement(() => L("상세보기"), delegate
				{
					Refilter();
					_detail?.SetVisible(visible: true);
				}, () => _rows.Count > 0, null, null, 90f)
			}, 8f, RowJustify.Left),
			new TextElement(() => _status, color, Emphasis: false, 430f),
			new TextElement(() => L("가격 계산: 거래소 추천가 × 서버 배율 ÷ 500 (반올림)"), color, emphasis: false, 430f, TextAlign.Left, shadow: false, 11),
			new SeparatorElement(),
			new RowElement(new HudElement[3]
			{
				new TextElement(() => L("결과물"), color, Emphasis: false, 230f),
				new TextElement(() => L("개당 가격"), color, Emphasis: false, 80f, TextAlign.Right),
				new TextElement(() => L("400당 순이익"), color, Emphasis: false, 100f, TextAlign.Right)
			}, 6f, RowJustify.Left),
			new ListElement(() => Math.Min(_top.Count, 10), array),
			new TextElement(() => (_rows.Count != 0) ? "" : L("아직 계산 전"), color, Emphasis: false, 430f),
			new SeparatorElement(),
			new ListElement(() => radios.Length, radios, 5, 82f),
			new TextElement(() => L("집중력 400 기준 · 생활 트리 최대 · 거래소에 없는 재료는 무료"), color, emphasis: false, 430f, TextAlign.Left, shadow: false, 11)
		}, 6f);
		_main = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.life", L("생활 수익"), new WindowRect((float)_s.Framework.ScreenWidth - 470f, 200f, 450f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
		{
			Draggable = true,
			Closable = true,
			StartVisible = false,
			ShouldRender = () => _s.ClientState.Phase == GamePhase.World
		}, root, null, null, delegate
		{
			_main?.SetVisible(visible: false);
		}));
	}

	private void BuildDetail()
	{
		Func<ColorRgba?> color = () => _s.Theme.Colors.TextMuted;
		float[] array = new float[8] { 230f, 70f, 110f, 100f, 90f, 100f, 110f, 420f };
		HudElement[] array2 = new HudElement[80];
		for (int num = 0; num < 80; num++)
		{
			int i = num;
			Func<Row?> R = () => (i >= _det.Count) ? null : _det[i];
			array2[num] = new RowElement(new HudElement[8]
			{
				Cell(() => R()?.Name ?? "", array[0], right: false),
				Cell(delegate
				{
					Row row = R();
					return (row == null) ? "" : row.Avg.ToString("0.##", CultureInfo.InvariantCulture);
				}, array[1], right: true),
				Cell(() => R()?.PriceText ?? "", array[2], right: true),
				Cell(delegate
				{
					Row row = R();
					return (row == null) ? "" : N0(row.Gross);
				}, array[3], right: true),
				Cell(delegate
				{
					Row row = R();
					return (row == null) ? "" : N0(row.Mat);
				}, array[4], right: true),
				Cell(delegate
				{
					Row row = R();
					return (row == null) ? "" : N0(row.Net);
				}, array[5], right: true, em: true),
				Cell(delegate
				{
					Row row = R();
					if (row != null)
					{
						double? hiNet = row.HiNet;
						if (hiNet.HasValue)
						{
							double valueOrDefault = hiNet.GetValueOrDefault();
							return N0(valueOrDefault);
						}
					}
					return "";
				}, array[6], right: true),
				Cell(() => R()?.Dist ?? "", array[7], right: false)
			}, 8f, RowJustify.Left);
		}
		HudElement[] array3 = new HudElement[ProIds.Length];
		for (int num2 = 0; num2 < ProIds.Length; num2++)
		{
			int i2 = num2;
			array3[num2] = new ButtonElement(() => _proName[i2], delegate
			{
				_detailFilter = i2;
				Refilter();
			}, null, null, () => _detailFilter == i2, 90f);
		}
		HudElement hudElement = new RowElement(new HudElement[8]
		{
			new TextElement(() => L("결과물"), color, Emphasis: false, array[0]),
			new TextElement(() => L("평균 개수"), color, Emphasis: false, array[1], TextAlign.Right),
			new TextElement(() => L("개당 가격"), color, Emphasis: false, array[2], TextAlign.Right),
			new TextElement(() => L("400당 총이익"), color, Emphasis: false, array[3], TextAlign.Right),
			new TextElement(() => L("400당 재료비"), color, Emphasis: false, array[4], TextAlign.Right),
			new TextElement(() => L("400당 순이익"), color, Emphasis: false, array[5], TextAlign.Right),
			new TextElement(() => L("높은 레벨만 판매"), color, Emphasis: false, array[6], TextAlign.Right),
			new TextElement(() => L("결과 상세 (1회, 레벨 합산)"), color, Emphasis: false, array[7])
		}, 8f, RowJustify.Left);
		HudElement root = new ColumnElement(new HudElement[6]
		{
			new RowElement(array3, 4f, RowJustify.Left),
			new TextElement(() => _status, color, Emphasis: false, 1200f),
			new TextElement(() => L("가격 계산: 거래소 추천가 × 서버 배율 ÷ 500 (반올림) · 개당 가격 높은 순 · 순이익 = 나온 결과물 전부 판매 · 높은 레벨만 판매 = 낮은 레벨은 팔지 않은 경우"), color, emphasis: false, 1200f, TextAlign.Left, shadow: false, 11),
			new SeparatorElement(),
			hudElement,
			new ScrollElement(new ListElement(() => Math.Min(_det.Count, 80), array2), 520f)
		}, 6f);
		_detail = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.life.detail", L("생활 수익 · 상세"), new WindowRect(40f, 140f, 1330f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
		{
			Draggable = true,
			Closable = true,
			StartVisible = false,
			ShouldRender = () => _s.ClientState.Phase == GamePhase.World
		}, root, null, null, delegate
		{
			_detail?.SetVisible(visible: false);
		}));
		static HudElement Cell(Func<string> t, float width, bool right, bool em = false)
		{
			return new TextElement(t, null, em, width, right ? TextAlign.Right : TextAlign.Left, Shadow: false, 0, 1, NoWrap: true);
		}
	}
}
