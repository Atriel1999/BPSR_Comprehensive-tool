using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Plugins;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget
{
    /// <summary>생활 수익: 거래소 가격(추천가 × 서버 배율 / 500) + 생활 트리 최대 기준, 집중력 400당 순이익.</summary>
    internal sealed class Life : IDisposable
    {
        private readonly IPluginServices _s;
        private readonly Func<string, string> L;
        private IConfigSection? _cfg;
        private IWindowControl? _main, _detail;
        private IDisposable? _launcher;

        private const int Season = 4;
        // 시즌 공통인데 매 시즌 쓰는 제작법 (슈퍼 에너지 디저트, 변환 포션 4종, 주조 심곡 기술, 직조 염료)
        private static readonly int[] CommonRecipes = {
            2010032, 2010069, 2020025, 2020026, 2020094, 2020095,
            2030030, 2030031, 2030032, 2030033, 2030034, 2030035,
            2060001, 2060002, 2060003, 2060004, 2060005, 2060006, 2060007 };
        private static readonly int[] ProIds = { 101, 102, 103, 201, 202, 203, 204, 205, 206 };
        private static readonly string[] ProKo = { "식물학", "광물학", "결정학", "요리", "연금술", "주조", "공예", "목공", "직조" };
        private readonly string[] _proName = (string[])ProKo.Clone();

        private sealed class Row
        {
            public int ProId; public string Name = ""; public double Avg; public int Price;
            public double Gross, Mat, Net; public string Dist = "", PriceText = ""; public double? HiNet;
        }
        private List<Row> _rows = new();
        private int _rate; private string _rateDate = "";
        private string _status = "";
        private int _filter = -1;      // -1 = 전체
        private int _detailFilter = 0; // 식물학
        private List<Row> _top = new(), _det = new();
        private const int TopN = 10, DetailRows = 80;

        public Life(IPluginServices s, Func<string, string> l) { _s = s; L = l; }

        public void Init()
        {
            try { _cfg = _s.Config.GetSection("life"); _rate = (int)_cfg.Get("rate", 0f); _rateDate = _cfg.Get("rate_date", ""); } catch { }
            _status = _rate > 0 ? Fmt("저장된 배율 {0} ({1})", _rate, _rateDate) : L("[시세 읽기]를 눌러 주세요");
            BuildMain(); BuildDetail();
        }

        public void Open() { try { _main?.SetVisible(true); _main?.BringToFront(); } catch { } }
        public string CardStatus() => _rows.Count > 0 ? Fmt("배율 {0} · 1위 {1} ({2}/400)", _rate, _top.Count > 0 ? _rows[0].Name : "", N0(_rows[0].Net))
                                     : _rate > 0 ? Fmt("배율 {0} ({1}) · 계산 전", _rate, _rateDate) : L("계산 전 · [시세 읽기]를 눌러 주세요");

        public void Dispose()
        {
            try { _launcher?.Dispose(); } catch { }
            try { _main?.Remove(); _detail?.Remove(); } catch { }
        }

        private string Fmt(string ko, params object[] a) { try { return string.Format(CultureInfo.InvariantCulture, L(ko), a); } catch { return ko; } }
        private static string Today() => DateTime.Now.ToString("yyyy-MM-dd");

        // ---------------------------------------------------------------- 읽기·계산
        private void ReadAndCompute()
        {
            try
            {
                if (!_s.Lua.Ready) { _status = L("게임 준비 중"); return; }
                if (_rateDate != Today() || _rate <= 0)
                {
                    int r = ReadRate();
                    if (r <= 0)
                    {
                        // 게임이 아직 배율을 안 받았으면 거래소 판매 목록 요청(읽기)을 보내서 받아 온다 → Tick 에서 이어서 계산
                        RequestRate();
                        _rateWaitUntil = Environment.TickCount64 + 10000;
                        _status = L("서버 배율 받는 중…");
                        return;
                    }
                    SetRate(r);
                }
                Compute();
                _status = Fmt("배율 {0} ({1}) · {2}개 계산", _rate, _rateDate, _rows.Count);
            }
            catch (Exception ex) { _status = "오류: " + (ex.InnerException?.Message ?? ex.Message); }
        }

        private long _rateWaitUntil;
        private long _nextPoll;

        /// <summary>배율 요청을 보낸 뒤 들어올 때까지 0.5초마다 확인.</summary>
        public void Tick()
        {
            if (_rateWaitUntil == 0) return;
            long now = Environment.TickCount64;
            if (now < _nextPoll) return;
            _nextPoll = now + 500;
            try
            {
                int r = ReadRate();
                if (r > 0)
                {
                    _rateWaitUntil = 0; SetRate(r); Compute();
                    _status = Fmt("배율 {0} ({1}) · {2}개 계산", _rate, _rateDate, _rows.Count);
                }
                else if (now > _rateWaitUntil)
                {
                    _rateWaitUntil = 0;
                    _status = L("서버 배율을 못 받았어요. 거래소를 한 번 열고 다시 눌러 주세요");
                }
            }
            catch (Exception ex) { _rateWaitUntil = 0; _status = "오류: " + ex.Message; }
        }

        private int ReadRate()
        {
            _s.Lua.DoString("rawset(_G,'__lp_rate','') pcall(function() local t=Z.DataMgr.Get('trade_data') local r=t and t.ServerRate or 0 if r <= 0 then r = tonumber(rawget(_G,'__tk_rate') or 0) or 0 end rawset(_G,'__lp_rate',tostring(r)) end)");
            int.TryParse(_s.Lua.ReadGlobalString("__lp_rate") ?? "", out int r);
            return r;
        }

        /// <summary>
        /// 배율 받기: ① 거래소 판매 목록 요청(거래소 열 때 게임이 보내는 것) → ② 그래도 0이면 빛의 프리즘(추천가 18,000) 매물 가격으로 거꾸로 계산.
        /// 결과는 __tk_rate 에 둔다 (게임 데이터는 건드리지 않음). 길드 납품도 같은 값을 쓴다.
        /// </summary>
        internal const string RateLua = @"
pcall(function()
  if rawget(_G, '__tk_rate_busy') then return end
  rawset(_G, '__tk_rate_busy', true)
  local td, tvm = Z.DataMgr.Get('trade_data'), Z.VMMgr.GetVM('trade')
  local cs = Z.CancelSource.Rent()
  Z.CoroUtil.create_coro_xpcall(function()
    pcall(function()
      if (td.ServerRate or 0) <= 0 then tvm:AsyncExchangeSellItem(cs:CreateToken()) end
      if (td.ServerRate or 0) > 0 then rawset(_G, '__tk_rate', tostring(td.ServerRate)) rawset(_G, '__tk_rate_src', 'server') return end
      local REF = 1220411
      local sd = Z.TableMgr.GetTable('StallDetailTableMgr').GetRow(REF, true)
      local rec = sd and tonumber(tostring(sd.RecommendedPrice)) or 0
      tvm:AsyncExchangeItem(REF, {}, false, cs:CreateToken())
      local l = td.ExchangePriceItemList and td.ExchangePriceItemList[REF]
      if rec > 0 and l and l[1] and (l[1].price or 0) > 0 then
        rawset(_G, '__tk_rate', tostring(math.floor(l[1].price * 500 / rec + 0.5))) rawset(_G, '__tk_rate_src', 'prism')
      end
    end)
    rawset(_G, '__tk_rate_busy', nil)
  end)()
end)";

        private void RequestRate()
        {
            _s.Lua.DoString(RateLua);
        }

        private void SetRate(int r)
        {
            _rate = r; _rateDate = Today();
            try { _cfg?.Set("rate", (float)r); _cfg?.Set("rate_date", _rateDate); _cfg?.Save(); } catch { }
        }

        /// <summary>다른 기능(길드 납품)이 쓰는 배율. 0 이면 아직 모름.</summary>
        public int Rate => _rateDate == Today() ? _rate : 0;

        private void Compute()
        {
            string lua = Script.Replace("__RATE__", _rate.ToString(CultureInfo.InvariantCulture))
                               .Replace("__SEASON__", Season.ToString(CultureInfo.InvariantCulture))
                               .Replace("__COMMON__", string.Join(",", CommonRecipes.Select(i => "[" + i + "]=true")));
            _s.Lua.DoString(lua);
            string err = _s.Lua.ReadGlobalString("__lp_err") ?? "";
            if (err.Length > 0) throw new Exception(err);
            string pro = _s.Lua.ReadGlobalString("__lp_pro") ?? "";
            foreach (var kv in pro.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = kv.Split('\t'); if (p.Length < 2) continue;
                int i = Array.IndexOf(ProIds, int.Parse(p[0])); if (i >= 0 && p[1].Length > 0) _proName[i] = p[1];
            }
            var rows = new List<Row>();
            foreach (var line in (_s.Lua.ReadGlobalString("__lp_out") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = line.Split('\t'); if (f.Length < 8) continue;
                double D(string x) => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
                rows.Add(new Row { ProId = int.Parse(f[0]), Name = f[1], Avg = D(f[2]), Price = (int)D(f[3]), Gross = D(f[4]), Mat = D(f[5]), Net = D(f[6]),
                    Dist = f[7].Replace("U(", L("개") + "("), PriceText = f.Length > 8 ? PrettyPrices(f[8]) : N0(D(f[3])), HiNet = f.Length > 9 && f[9].Length > 0 ? D(f[9]) : (double?)null });
            }
            _rows = rows.OrderByDescending(r => r.Net).ToList();
            Refilter();
        }

        private void Refilter()
        {
            _top = (_filter < 0 ? _rows : _rows.Where(r => r.ProId == ProIds[_filter])).Take(TopN).ToList();
            _det = _rows.Where(r => r.ProId == ProIds[_detailFilter]).OrderByDescending(r => r.Price).ThenByDescending(r => r.Net).Take(DetailRows).ToList();
        }

        private static string N0(double v) => v.ToString("#,0", CultureInfo.InvariantCulture);
        private static string PrettyPrices(string s) => string.Join(" / ", s.Split(" / ").Select(x => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? N0(v) : x));

        // ---------------------------------------------------------------- 화면
        private void BuildMain()
        {
            const float W = 430f;
            Func<ColorRgba?> muted = () => _s.Theme.Colors.TextMuted;
            var slots = new HudElement[TopN];
            for (int k = 0; k < TopN; k++)
            {
                int i = k;
                slots[k] = new RowElement(new HudElement[]
                {
                    new TextElement(() => i < _top.Count ? (i + 1) + ". " + _top[i].Name : "", null, false, 230f, TextAlign.Left, false, 0, 1, NoWrap: true),
                    new TextElement(() => i < _top.Count ? N0(_top[i].Price) : "", null, false, 80f, TextAlign.Right, false, 0, 1, NoWrap: true),
                    new TextElement(() => i < _top.Count ? N0(_top[i].Net) : "", null, true, 100f, TextAlign.Right, false, 0, 1, NoWrap: true),
                }, 6f, RowJustify.Left);
            }
            var radios = new HudElement[ProIds.Length + 1];
            radios[0] = new ButtonElement(() => L("전체"), () => { _filter = -1; Refilter(); }, null, null, () => _filter < 0, 78f);
            for (int k = 0; k < ProIds.Length; k++)
            {
                int i = k;
                radios[k + 1] = new ButtonElement(() => _proName[i], () => { _filter = i; Refilter(); }, null, null, () => _filter == i, 78f);
            }
            HudElement root = new ColumnElement(new HudElement[]
            {
                new RowElement(new HudElement[]
                {
                    new ButtonElement(() => L("시세 읽기 · 계산"), ReadAndCompute, null, null, null, 140f),
                    new ButtonElement(() => L("상세보기"), () => { Refilter(); _detail?.SetVisible(true); }, () => _rows.Count > 0, null, null, 90f),
                }, 8f, RowJustify.Left),
                new TextElement(() => _status, muted, false, W),
                new TextElement(() => L("가격 계산: 거래소 추천가 × 서버 배율 ÷ 500 (반올림)"), muted, false, W, TextAlign.Left, false, 11),
                new SeparatorElement(),
                new RowElement(new HudElement[]
                {
                    new TextElement(() => L("결과물"), muted, false, 230f),
                    new TextElement(() => L("개당 가격"), muted, false, 80f, TextAlign.Right),
                    new TextElement(() => L("400당 순이익"), muted, false, 100f, TextAlign.Right),
                }, 6f, RowJustify.Left),
                new ListElement(() => Math.Min(_top.Count, TopN), slots),
                new TextElement(() => _rows.Count == 0 ? L("아직 계산 전") : "", muted, false, W),
                new SeparatorElement(),
                new ListElement(() => radios.Length, radios, 5, 82f, 0f),
                new TextElement(() => L("집중력 400 기준 · 생활 트리 최대 · 거래소에 없는 재료는 무료"), muted, false, W, TextAlign.Left, false, 11),
            }, 6f);
            _main = _s.Windows.Register(new WindowRegistration(
                new WindowSpec("toolkit.life", L("생활 수익"),
                    new WindowRect((float)_s.Framework.ScreenWidth - 470f, 200f, 450f, 0f),
                    WindowCategory.Tools, WindowPanelStyle.GlassMenu)
                { Draggable = true, Closable = true, StartVisible = false, ShouldRender = () => _s.ClientState.Phase == GamePhase.World },
                root, null, null, () => _main?.SetVisible(false)));
        }

        private void BuildDetail()
        {
            Func<ColorRgba?> muted = () => _s.Theme.Colors.TextMuted;
            float[] w = { 230f, 70f, 110f, 100f, 90f, 100f, 110f, 420f };
            HudElement Cell(Func<string> t, float width, bool right, bool em = false) =>
                new TextElement(t, null, em, width, right ? TextAlign.Right : TextAlign.Left, false, 0, 1, NoWrap: true);
            var slots = new HudElement[DetailRows];
            for (int k = 0; k < DetailRows; k++)
            {
                int i = k;
                Func<Row?> R = () => i < _det.Count ? _det[i] : null;
                slots[k] = new RowElement(new HudElement[]
                {
                    Cell(() => R()?.Name ?? "", w[0], false),
                    Cell(() => R() is Row r ? r.Avg.ToString("0.##", CultureInfo.InvariantCulture) : "", w[1], true),
                    Cell(() => R()?.PriceText ?? "", w[2], true),
                    Cell(() => R() is Row r ? N0(r.Gross) : "", w[3], true),
                    Cell(() => R() is Row r ? N0(r.Mat) : "", w[4], true),
                    Cell(() => R() is Row r ? N0(r.Net) : "", w[5], true, true),
                    Cell(() => R() is Row r && r.HiNet is double h ? N0(h) : "", w[6], true),
                    Cell(() => R()?.Dist ?? "", w[7], false),
                }, 8f, RowJustify.Left);
            }
            var radios = new HudElement[ProIds.Length];
            for (int k = 0; k < ProIds.Length; k++)
            {
                int i = k;
                radios[k] = new ButtonElement(() => _proName[i], () => { _detailFilter = i; Refilter(); }, null, null, () => _detailFilter == i, 90f);
            }
            HudElement header = new RowElement(new HudElement[]
            {
                new TextElement(() => L("결과물"), muted, false, w[0]),
                new TextElement(() => L("평균 개수"), muted, false, w[1], TextAlign.Right),
                new TextElement(() => L("개당 가격"), muted, false, w[2], TextAlign.Right),
                new TextElement(() => L("400당 총이익"), muted, false, w[3], TextAlign.Right),
                new TextElement(() => L("400당 재료비"), muted, false, w[4], TextAlign.Right),
                new TextElement(() => L("400당 순이익"), muted, false, w[5], TextAlign.Right),
                new TextElement(() => L("높은 레벨만 판매"), muted, false, w[6], TextAlign.Right),
                new TextElement(() => L("결과 상세 (1회, 레벨 합산)"), muted, false, w[7]),
            }, 8f, RowJustify.Left);
            HudElement root = new ColumnElement(new HudElement[]
            {
                new RowElement(radios, 4f, RowJustify.Left),
                new TextElement(() => _status, muted, false, 1200f),
                new TextElement(() => L("가격 계산: 거래소 추천가 × 서버 배율 ÷ 500 (반올림) · 개당 가격 높은 순 · 순이익 = 나온 결과물 전부 판매 · 높은 레벨만 판매 = 낮은 레벨은 팔지 않은 경우"), muted, false, 1200f, TextAlign.Left, false, 11),
                new SeparatorElement(),
                header,
                new ScrollElement(new ListElement(() => Math.Min(_det.Count, DetailRows), slots), 520f),
            }, 6f);
            _detail = _s.Windows.Register(new WindowRegistration(
                new WindowSpec("toolkit.life.detail", L("생활 수익 · 상세"),
                    new WindowRect(40f, 140f, 1330f, 0f),
                    WindowCategory.Tools, WindowPanelStyle.GlassMenu)
                { Draggable = true, Closable = true, StartVisible = false, ShouldRender = () => _s.ClientState.Phase == GamePhase.World },
                root, null, null, () => _detail?.SetVisible(false)));
        }

        // ---------------------------------------------------------------- 게임 표 읽어서 계산 (Lua)
        private const string Script = @"
rawset(_G,'__lp_err','') rawset(_G,'__lp_out','') rawset(_G,'__lp_pro','')
local ok, e = pcall(function()
local RATE, SEASON, COMMON = __RATE__, __SEASON__, {__COMMON__}
local function num(x) return tonumber(tostring(x)) or 0 end
local function T(n) return Z.TableMgr.GetTable(n) end
local IT, PK, AW = T('ItemTableMgr'), T('AwardPackageTableMgr'), T('AwardTableMgr')
local function row(t, id) local ok, r = pcall(function() return t.GetRow(id, true) end) if ok then return r end end
local function list(v) local o = {} if type(v) == 'table' then for i = 1, #v do o[i] = v[i] end elseif v ~= nil then o[1] = v end return o end
local price = {}
local SD = T('StallDetailTableMgr')
for k in pairs(SD.GetDatas()) do local r = row(SD, k) if r then local rp = num(r.RecommendedPrice) if rp > 0 then price[num(r.ItemID)] = math.floor(rp * RATE / 500 + 0.5) end end end
local function iname(id) local r = row(IT, id) return r and tostring(r.Name) or ('#' .. id) end
-- 보상 꾸러미 → { {rate, rule, ents={{item,min,max}}, w={...}} }
local function groups(pid)
  local g = {}
  local p = row(PK, pid)
  local ids, rates = {}, {}
  if p then
    for i, c in ipairs(list(p.PackContent)) do ids[#ids+1] = num(list(c)[1]) end
    for i, x in ipairs(list(p.GroupRates)) do rates[i] = num(x) end
  else ids = { pid } end
  for i, aid in ipairs(ids) do
    local a = row(AW, aid)
    if a then
      local ents = {}
      for _, c in ipairs(list(a.GroupContent)) do local l = list(c) ents[#ents+1] = { num(l[1]), num(l[2]), num(l[3]) } end
      local w = {} for j, x in ipairs(list(a.GroupWeight)) do w[j] = num(x) end
      g[#g+1] = { rate = (#rates == #ids and rates[i] or 10000) / 10000, rule = num(a.RandomRule), ents = ents, w = w }
    end
  end
  return g
end
-- 그룹 하나에서 item 개수 분포 {qty=prob} (rate 포함, 0개 포함)
local function gdist(gr, item)
  local function has(x) if type(item) == 'table' then return item[x] == true end return x == item end
  local d = {}
  local function add(q, p) d[q] = (d[q] or 0) + p end
  local tot = 0 for _, x in ipairs(gr.w) do tot = tot + x end
  if gr.rule == 4 and #gr.w == #gr.ents and tot > 0 then
    local pnone = 1
    for j, e in ipairs(gr.ents) do
      local pe = gr.w[j] / tot
      if has(e[1]) then
        local n = e[3] - e[2] + 1
        for q = e[2], e[3] do add(q, gr.rate * pe / n) end
        pnone = pnone - pe
      end
    end
    add(0, 1 - gr.rate + gr.rate * pnone)
  else
    local base = { [0] = 1 }
    for _, e in ipairs(gr.ents) do
      if has(e[1]) then
        local nd = {}
        local n = e[3] - e[2] + 1
        for q0, p0 in pairs(base) do for q = e[2], e[3] do nd[q0 + q] = (nd[q0 + q] or 0) + p0 / n end end
        base = nd
      end
    end
    for q, p in pairs(base) do add(q, p * gr.rate) end
    add(0, 1 - gr.rate)
  end
  return d
end
local function conv(a, b) local o = {} for qa, pa in pairs(a) do for qb, pb in pairs(b) do o[qa + qb] = (o[qa + qb] or 0) + pa * pb end end return o end
local function evaluate(awards)
  local gs = {}
  for _, pid in ipairs(awards) do for _, g in ipairs(groups(pid)) do gs[#gs+1] = g end end
  local main = gs[1] and gs[1].ents[1] and gs[1].ents[1][1] or 0
  local value, items, exp = 0, {}, {}
  for _, g in ipairs(gs) do for _, e in ipairs(g.ents) do items[e[1]] = true end end
  for item in pairs(items) do
    local x = 0
    for _, g in ipairs(gs) do for q, p in pairs(gdist(g, item)) do x = x + q * p end end
    exp[item] = x
    value = value + x * (price[item] or 0)
  end
  -- 같은 결과물의 레벨 묶음 (아이템 번호 끝자리만 다른 것: 1015211 Lv.1 / 1015212 Lv.2 …)
  local fam, famList, mb = {}, {}, math.floor(main / 10)
  for item in pairs(items) do if math.floor(item / 10) == mb then fam[item] = true famList[#famList+1] = item end end
  table.sort(famList)
  local dist = { [0] = 1 }
  for _, g in ipairs(gs) do dist = conv(dist, gdist(g, fam)) end
  local avg = 0 for q, p in pairs(dist) do avg = avg + q * p end
  local parts, keys = {}, {}
  for q, p in pairs(dist) do if p > 0.0005 then keys[#keys+1] = q end end
  table.sort(keys, function(x, y) return dist[x] > dist[y] end)
  for i, q in ipairs(keys) do if i > 5 then parts[#parts+1] = '…' break end parts[#parts+1] = q .. 'U(' .. string.format('%.3g', dist[q] * 100) .. '%)' end
  local detail, ptxt, hiVal = table.concat(parts, ', '), tostring(price[main] or 0), nil
  if #famList > 1 and avg > 0 then
    local sh, pr = {}, {}
    for _, id in ipairs(famList) do
      sh[#sh+1] = 'Lv.' .. (id % 10) .. ' ' .. string.format('%.3g', exp[id] / avg * 100) .. '%'
      pr[#pr+1] = tostring(price[id] or 0)
    end
    detail = detail .. '  ·  ' .. table.concat(sh, ' / ')
    ptxt = table.concat(pr, ' / ')
    local hi = famList[#famList]
    hiVal = exp[hi] * (price[hi] or 0)
  end
  return main, avg, value, detail, ptxt, hiVal
end
local function lastSpecial(r) local s = list(r.SpecialAward) if #s > 0 then return num(list(s[#s])[1]) end end
local function cost(r) local c = list(r.Cost) if #c >= 2 and num(c[1]) == 20003 then return num(c[2]) end return 0 end
local out = {}
local function emit(pro, r, awards, mat)
  local fc = cost(r)
  local sp = lastSpecial(r) if sp then awards[#awards+1] = sp end
  local main, avg, value, d, ptxt, hiVal = evaluate(awards)
  local n = 400 / fc
  out[#out+1] = table.concat({ pro, (tostring(r.Name):gsub('[\t\n]', ' ')), string.format('%.4f', avg), price[main] or 0,
    string.format('%.1f', value * n), string.format('%.1f', mat * n), string.format('%.1f', (value - mat) * n), d,
    ptxt, hiVal and string.format('%.1f', (hiVal - mat) * n) or '' }, '\t')
end
local CL = T('LifeCollectListTableMgr')
for k in pairs(CL.GetDatas()) do
  local r = row(CL, k)
  if r and num(r.SeasonId) == SEASON and cost(r) > 0 then emit(num(r.LifeProId), r, { num(r.Award) }, 0) end
end
local PL = T('LifeProductionListTableMgr')
for k in pairs(PL.GetDatas()) do
  local r = row(PL, k)
  if r and cost(r) > 0 and (num(r.SeasonId) == SEASON or COMMON[num(r.Id)]) then
    local mat = 0
    for _, m in ipairs(list(r.NeedMaterial)) do local l = list(m) local id = num(l[1]) if id > 0 then mat = mat + (price[id] or 0) * num(l[2]) end end
    local aw = {} for _, a in ipairs(list(r.Award)) do aw[#aw+1] = num(a) end
    emit(num(r.LifeProId), r, aw, mat)
  end
end
rawset(_G, '__lp_out', table.concat(out, '\n'))
local LPT = T('LifeProfessionTableMgr') local pn = {}
for k in pairs(LPT.GetDatas()) do local r = row(LPT, k) if r then pn[#pn+1] = num(r.ProId) .. '\t' .. tostring(r.Name) end end
rawset(_G, '__lp_pro', table.concat(pn, '\n'))
end)
if not ok then rawset(_G, '__lp_err', tostring(e)) end
";
    }
}
