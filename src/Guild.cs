using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Plugins;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget
{
    /// <summary>
    /// 길드 납품(더글라스): 오늘 고가(+50%) 품목으로 2만을 가장 싸게 채우는 조합 추천 → 확인 2번 → 거래소 구매 → 넣기 → 출발.
    /// 서버 요청은 게임이 납품 화면/거래소에서 쓰는 것과 같은 함수만 쓴다:
    ///   union_task: AsyncGetFreightAward, AsyncCheckFreightData, AsyncSubmitItem(줄번호, 개수), AsyncSendGo
    ///   trade:      AsyncExchangeSellItem(배율 받기), AsyncExchangeItem(매물 목록), AsyncExchangeBuyItem(guid, 품목, 개수, 가격)
    /// </summary>
    internal sealed class Guild : IDisposable
    {
        private readonly IPluginServices _s;
        private readonly Func<string, string> L;
        private readonly Func<int> _lifeRate;
        private IWindowControl? _win;

        private const int Target = 20000, Reward = 18000, FuncId = 500122, Luno = 10002, ShowCombos = 8;

        private sealed class Item { public int Rid, ItemId, Price; public double Value; public string Name = ""; }
        private sealed class Fish { public int Rid, ItemId, Have, Use; public double Value; public string Name = ""; }
        private List<Fish> _fish = new();      // 가방에 있는 물고기(무료) 중 이번 납품에 쓰는 것
        private double FishValue => _fish.Sum(f => f.Value * f.Use);
        private sealed class Combo
        {
            public Item? A; public int Na; public Item? B; public int Nb;
            public long Cost => (A != null ? (long)A.Price * Na : 0) + (B != null ? (long)B.Price * Nb : 0);
            public double Total => (A != null ? A.Value * Na : 0) + (B != null ? B.Value * Nb : 0);
        }

        // 읽은 상태
        private int _rate; private long _luno; private double _filled; private bool _sent; private long _refresh;
        private List<Item> _up = new();
        private List<Combo> _combos = new();
        private int _sel = -1; private bool _armed;
        private string _status = "", _log = "";
        private string _phase = "";            // "" | read | run
        private long _waitUntil, _nextPoll;

        public Guild(IPluginServices s, Func<string, string> l, Func<int> lifeRate) { _s = s; L = l; _lifeRate = lifeRate; }

        public void Init() { _status = L("[오늘 확인]을 눌러 주세요"); Build(); }
        public void Open() { try { _win?.SetVisible(true); _win?.BringToFront(); } catch { } }
        public void Dispose() { try { _win?.Remove(); } catch { } }

        public string CardStatus()
        {
            if (_phase == "run") return L("구매·납품 진행 중…");
            if (_up.Count == 0) return L("확인 전 · 오늘 고가 품목 읽기");
            if (_sent) return L("오늘 납품 완료");
            return _combos.Count > 0 ? Fmt("최저 {0}루노 · 남는 돈 {1}", N0(_combos[0].Cost), Signed(Reward - _combos[0].Cost)) : L("조합 없음");
        }

        private string Fmt(string ko, params object[] a) { try { return string.Format(CultureInfo.InvariantCulture, L(ko), a); } catch { return ko; } }
        private static string N0(double v) => v.ToString("#,0", CultureInfo.InvariantCulture);
        private static string Signed(double v) => v > 0 ? "+" + N0(v) : N0(v);   // 적자면 -1,234 (+- 안 붙게)
        private static string Q(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

        // ------------------------------------------------------------------ 오늘 확인
        private void StartRead()
        {
            if (_phase != "" || !_s.Lua.Ready) return;
            _phase = "read"; _armed = false; _sel = -1; _log = "";
            _status = L("오늘 정보 받는 중…");
            _s.Lua.DoString(ReadLua);
            _waitUntil = Environment.TickCount64 + 10000;
        }

        // 전날 보상 받기(있으면) → 납품 정보 새로 받기 → 배율이 없으면 받기 → 표/가격/보유 루노 읽기
        private const string ReadLua = @"
rawset(_G, '__gd_phase', 'busy') rawset(_G, '__gd_out', '') rawset(_G, '__gd_log', '')
pcall(function()
  local vm, td, tvm = Z.VMMgr.GetVM('union_task'), Z.DataMgr.Get('trade_data'), Z.VMMgr.GetVM('trade')
  local cs = Z.CancelSource.Rent()
  local lg = {}
  Z.CoroUtil.create_coro_xpcall(function()
    local ok, e = pcall(function()
      local fd = vm.GetFreightData()
      local now = Z.TimeTools.Now() / 1000
      local has = false pcall(function() has = vm.GetHasFreightAward() end)
      if has or (fd.setOff and (fd.refreshTime or 0) > 0 and now >= fd.refreshTime) then
        local r = vm:AsyncGetFreightAward(cs:CreateToken())
        lg[#lg+1] = 'reward ' .. tostring(r)
      end
      local r2 = vm:AsyncCheckFreightData(function() end, cs:CreateToken())
      lg[#lg+1] = 'check ' .. tostring(r2)
      if (td.ServerRate or 0) <= 0 and not rawget(_G, '__tk_rate') then
        tvm:AsyncExchangeSellItem(cs:CreateToken()) lg[#lg+1] = 'rate req'
        if (td.ServerRate or 0) <= 0 then
          local REF = 1220411
          local sd = Z.TableMgr.GetTable('StallDetailTableMgr').GetRow(REF, true)
          local rec = sd and tonumber(tostring(sd.RecommendedPrice)) or 0
          tvm:AsyncExchangeItem(REF, {}, false, cs:CreateToken())
          local l = td.ExchangePriceItemList and td.ExchangePriceItemList[REF]
          if rec > 0 and l and l[1] and (l[1].price or 0) > 0 then rawset(_G, '__tk_rate', tostring(math.floor(l[1].price * 500 / rec + 0.5))) lg[#lg+1] = 'rate prism' end
        end
      end
      fd = vm.GetFreightData()
      local UR, IT, SD = Z.TableMgr.GetTable('UnionResolveTableMgr'), Z.TableMgr.GetTable('ItemTableMgr'), Z.TableMgr.GetTable('StallDetailTableMgr')
      local luno = 0 pcall(function() luno = Z.VMMgr.GetVM('items').GetItemTotalCount(10002) end)
      local rate = (td.ServerRate or 0) > 0 and td.ServerRate or (tonumber(rawget(_G, '__tk_rate') or 0) or 0)
      local o = { table.concat({ 'S', tostring(rate), tostring(luno), tostring(fd.goodsValue or 0), tostring(fd.setOff and 1 or 0), tostring(fd.refreshTime or 0) }, '\t') }
      for _, rid in ipairs(fd.upGoodsList or {}) do
        local r = UR.GetRow(rid, true)
        if r then
          local it = IT.GetRow(r.ItemID, true)
          local sd = SD.GetRow(r.ItemID, true)
          o[#o+1] = table.concat({ 'U', tostring(rid), tostring(r.ItemID), tostring(r.SingleValue or 0), tostring(sd and sd.RecommendedPrice or 0),
            ((it and tostring(it.Name) or ('#' .. tostring(r.ItemID))):gsub('[\t\n]', ' ')) }, '\t')
        end
      end
      local ivm = Z.VMMgr.GetVM('items')
      for _, pair in ipairs({ { fd.upGoodsList, 1.5 }, { fd.keepGoodsList, 1.0 }, { fd.downGoodsList, 0.8 } }) do
        for _, rid in ipairs(pair[1] or {}) do
          local r = UR.GetRow(rid, true)
          if r and math.floor((tonumber(tostring(r.ItemID)) or 0) / 1000) == 1094 then
            local have = 0 pcall(function() have = ivm.GetItemTotalCount(r.ItemID) or 0 end)
            if have > 0 then
              local it = IT.GetRow(r.ItemID, true)
              o[#o+1] = table.concat({ 'F', tostring(rid), tostring(r.ItemID), tostring(r.SingleValue or 0), tostring(pair[2]), tostring(have),
                ((it and tostring(it.Name) or ('#' .. tostring(r.ItemID))):gsub('[\t\n]', ' ')) }, '\t')
            end
          end
        end
      end
      rawset(_G, '__gd_out', table.concat(o, '\n'))
    end)
    rawset(_G, '__gd_log', table.concat(lg, ' / '))
    rawset(_G, '__gd_phase', ok and 'done' or ('err ' .. tostring(e)))
  end)()
end)";

        private void ParseRead()
        {
            string outS = _s.Lua.ReadGlobalString("__gd_out") ?? "";
            _up = new List<Item>();
            var fish = new List<Fish>();
            int rawRate = 0;
            foreach (var line in outS.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = line.Split('\t');
                if (f[0] == "S" && f.Length >= 6)
                {
                    int.TryParse(f[1], out rawRate); long.TryParse(f[2], out _luno);
                    double.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out _filled);
                    _sent = f[4] == "1"; long.TryParse(f[5], out _refresh);
                }
                else if (f[0] == "U" && f.Length >= 6)
                {
                    int.TryParse(f[1], out int rid); int.TryParse(f[2], out int iid);
                    double.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double sv);
                    double.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double rec);
                    _up.Add(new Item { Rid = rid, ItemId = iid, Value = sv * 1.5, Name = f[5], Price = (int)Math.Round(rec, MidpointRounding.AwayFromZero) /* 배율 적용 전 */ });
                }
                else if (f[0] == "F" && f.Length >= 7)
                {
                    int.TryParse(f[1], out int rid); int.TryParse(f[2], out int iid); int.TryParse(f[5], out int have);
                    double.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double sv);
                    double.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double mul);
                    if (fish.All(x => x.Rid != rid)) fish.Add(new Fish { Rid = rid, ItemId = iid, Have = have, Value = sv * mul, Name = f[6] });
                }
            }
            _rate = rawRate > 0 ? rawRate : _lifeRate();
            PickFish(fish);
            if (_rate > 0) foreach (var it in _up) it.Price = (int)Math.Floor(it.Price * (double)_rate / 500.0 + 0.5);
            BuildCombos();
            if (_up.Count == 0) _status = L("오늘 고가 품목을 못 읽었어요. 납품 상인을 한 번 열고 다시 눌러 주세요");
            else if (_rate <= 0) _status = L("서버 배율을 못 받았어요. 거래소를 한 번 열고 다시 눌러 주세요");
            else if (_sent) _status = Fmt("오늘 납품 완료 (납품가 {0}) · 다음 갱신 {1}", N0(_filled), RefreshText());
            else _status = Fmt("배율 {0} · 보유 {1}루노 · 채운 납품가 {2} · 갱신 {3}", _rate, N0(_luno), N0(_filled), RefreshText());
        }

        private string RefreshText()
        {
            try { return _refresh > 0 ? DateTimeOffset.FromUnixTimeSeconds(_refresh).ToLocalTime().ToString("MM-dd HH:mm") : "-"; } catch { return "-"; }
        }

        // 메인 1종 + 서브 1종(또는 메인만)으로 남은 납품가를 채우는 가장 싼 조합들
        private void PickFish(List<Fish> fish)
        {
            double need = Math.Max(0, Target - _filled);
            foreach (var f in fish.Where(x => x.Value > 0).OrderByDescending(x => x.Value))
            {
                if (need <= 0) { f.Use = 0; continue; }
                f.Use = Math.Min(f.Have, (int)Math.Ceiling(need / f.Value));
                need -= f.Use * f.Value;
            }
            _fish = fish.Where(x => x.Use > 0).ToList();
        }

        private string FishText() => string.Join(", ", _fish.Select(f => f.Name + " ×" + f.Use));

        private void BuildCombos()
        {
            _combos = new List<Combo>();
            if (_rate <= 0) return;
            double need = Math.Max(0, Target - _filled - FishValue);
            if (Target - _filled <= 0) return;
            if (need <= 0) { _combos.Add(new Combo()); return; }   // 물고기만으로 충분
            var items = _up.Where(i => i.Price > 0 && i.Value > 0).ToList();
            var best = new Dictionary<string, Combo>();
            void Put(string key, Combo c) { if (!best.TryGetValue(key, out var o) || c.Cost < o.Cost) best[key] = c; }
            foreach (var a in items)
            {
                int full = (int)Math.Ceiling(need / a.Value);
                Put(a.Rid + "|", new Combo { A = a, Na = full });
                foreach (var b in items)
                {
                    if (b == a) continue;
                    for (int na = Math.Max(1, full - 3); na < full; na++)
                    {
                        double rem = need - na * a.Value;
                        int nb = (int)Math.Ceiling(rem / b.Value);
                        if (nb <= 0) continue;
                        string key = a.Rid < b.Rid ? a.Rid + "|" + b.Rid : b.Rid + "|" + a.Rid;
                        Put(key, new Combo { A = a, Na = na, B = b, Nb = nb });
                    }
                }
            }
            // 2종 조합이 메인만 쓰는 것보다 안 싸면 뺀다
            var singles = best.Where(kv => kv.Value.B == null).ToDictionary(kv => kv.Value.A.Rid, kv => kv.Value.Cost);
            _combos = best.Values
                .Where(c => c.B == null || c.Cost < Math.Min(singles.GetValueOrDefault(c.A.Rid, long.MaxValue), singles.GetValueOrDefault(c.B.Rid, long.MaxValue)))
                .OrderBy(c => c.Cost).ThenBy(c => c.Total).Take(ShowCombos).ToList();
        }

        private string ComboText(Combo c)
        {
            var parts = new List<string>();
            if (_fish.Count > 0) parts.Add(L("물고기") + " " + _fish.Sum(f => f.Use));
            if (c.A != null) parts.Add(c.A.Name + " ×" + c.Na);
            if (c.B != null) parts.Add(c.B.Name + " ×" + c.Nb);
            return parts.Count == 0 ? "-" : string.Join("  +  ", parts);
        }

        // ------------------------------------------------------------------ 구매 → 넣기 → 출발
        private Combo? Sel => _sel >= 0 && _sel < _combos.Count ? _combos[_sel] : null;

        private bool CanRun(out string why)
        {
            why = "";
            var c = Sel;
            if (_phase != "") { why = L("진행 중"); return false; }
            if (c == null) { why = L("조합을 골라 주세요"); return false; }
            if (_sent) { why = L("오늘은 이미 납품했어요"); return false; }
            if (_rate <= 0) { why = L("배율 없음"); return false; }
            if (_luno < c.Cost) { why = Fmt("루노 부족 (보유 {0} / 필요 {1})", N0(_luno), N0(c.Cost)); return false; }
            return true;
        }

        private void OnRunClick()
        {
            if (!CanRun(out _)) return;
            if (!_armed) { _armed = true; return; }   // 첫 번째 누름 = 확인 대기, 두 번째 = 진행
            _armed = false;
            var c = Sel!;
            var plan = new List<string>();
            foreach (var f in _fish) plan.Add($"{f.Rid},{f.ItemId},{f.Use},0");   // 가방에 있는 물고기 먼저 (구매 없음)
            if (c.A != null) plan.Add($"{c.A.Rid},{c.A.ItemId},{c.Na},{c.A.Price}");
            if (c.B != null) plan.Add($"{c.B.Rid},{c.B.ItemId},{c.Nb},{c.B.Price}");
            _phase = "run"; _log = ""; _status = L("구매·납품 진행 중…");
            _s.Lua.DoString(RunLua.Replace("__PLAN__", Q(string.Join(";", plan))));
            _waitUntil = Environment.TickCount64 + 60000;
        }

        // 품목마다: 매물 목록 받기 → 가격·수량 확인 → (가방에 모자란 만큼) 구매 → 가방 수량 확인 → 넣기. 전부 넣었고 2만 이상이면 출발.
        private const string RunLua = @"
rawset(_G, '__gd_phase', 'busy') rawset(_G, '__gd_log', '')
pcall(function()
  local PLAN = __PLAN__
  local vm, td, tvm, ivm = Z.VMMgr.GetVM('union_task'), Z.DataMgr.Get('trade_data'), Z.VMMgr.GetVM('trade'), Z.VMMgr.GetVM('items')
  local IT = Z.TableMgr.GetTable('ItemTableMgr')
  local cs = Z.CancelSource.Rent()
  local lg = {}
  local function log(s) lg[#lg+1] = s rawset(_G, '__gd_log', table.concat(lg, '\n')) end
  Z.CoroUtil.create_coro_xpcall(function()
    local ok, e = pcall(function()
      for part in string.gmatch(PLAN, '[^;]+') do
        local rid, iid, cnt, price = part:match('(%d+),(%d+),(%d+),(%d+)')
        rid, iid, cnt, price = tonumber(rid), tonumber(iid), tonumber(cnt), tonumber(price)
        local it = IT.GetRow(iid, true)
        local nm = it and tostring(it.Name) or tostring(iid)
        local have = ivm.GetItemTotalCount(iid) or 0
        local need = cnt - have
        if need > 0 then
          tvm:AsyncExchangeItem(iid, {}, false, cs:CreateToken())
          local lst = td.ExchangePriceItemList and td.ExchangePriceItemList[iid]
          local first = lst and lst[1]
          if not first then error(nm .. ': 거래소 매물 없음') end
          local stock = 0 for _, x in ipairs(lst) do if x.price == first.price then stock = stock + (x.num or 0) end end
          if first.price > price then error(nm .. ': 거래소 가격 ' .. tostring(first.price) .. ' > 계산 ' .. price .. ' → 중단') end
          if stock < need then error(nm .. ': 매물 부족 ' .. stock .. ' / ' .. need) end
          tvm:AsyncExchangeBuyItem(first.guid or '', iid, need, first.price, cs:CreateToken())
          have = ivm.GetItemTotalCount(iid) or 0
          log(nm .. ' 구매 ' .. need .. '개 × ' .. first.price .. ' → 가방 ' .. have)
          if have < cnt then error(nm .. ': 구매 후 가방 ' .. have .. ' < ' .. cnt) end
        else
          log(nm .. ' 가방에 ' .. have .. '개 있음 → 구매 생략')
        end
        local r = vm:AsyncSubmitItem(rid, cnt, cs:CreateToken())
        log(nm .. ' 넣기 ' .. cnt .. '개 → ' .. tostring(r))
        if r ~= 0 then error(nm .. ': 넣기 실패 (' .. tostring(r) .. ')') end
      end
      local fd = vm.GetFreightData()
      log('채운 납품가 ' .. tostring(fd.goodsValue))
      if (fd.goodsValue or 0) < 20000 then error('2만 미만이라 출발 안 함') end
      local r = vm:AsyncSendGo(cs:CreateToken())
      log('출발 → ' .. tostring(r))
      if r ~= 0 then error('출발 실패 (' .. tostring(r) .. ')') end
    end)
    if not ok then log('중단: ' .. tostring(e)) end
    rawset(_G, '__gd_phase', ok and 'done' or 'err')
  end)()
end)";

        // ------------------------------------------------------------------ 진행 확인
        public void Tick()
        {
            if (_phase == "") return;
            long now = Environment.TickCount64;
            if (now < _nextPoll) return;
            _nextPoll = now + 400;
            string ph = _s.Lua.ReadGlobalString("__gd_phase") ?? "";
            if (_phase == "run") _log = _s.Lua.ReadGlobalString("__gd_log") ?? "";
            if (ph == "busy" && now < _waitUntil) return;
            string was = _phase; _phase = "";
            if (ph == "busy") { _status = L("응답이 없어요. 잠시 뒤 [오늘 확인]을 다시 눌러 주세요"); return; }
            if (was == "read")
            {
                if (ph.StartsWith("err")) { _status = "오류: " + ph; return; }
                try { ParseRead(); } catch (Exception ex) { _status = "오류: " + ex.Message; }
            }
            else
            {
                _status = ph == "done" ? L("납품 완료!") : L("중단됨 · 아래 기록 확인");
                // 결과 반영 (보유 루노·채운 납품가)
                StartRead();
            }
        }

        // ------------------------------------------------------------------ 화면
        private void Build()
        {
            const float W = 560f;
            Func<ColorRgba?> muted = () => _s.Theme.Colors.TextMuted;
            var rows = new HudElement[ShowCombos];
            for (int k = 0; k < ShowCombos; k++)
            {
                int i = k;
                rows[k] = new RowElement(new HudElement[]
                {
                    new ButtonElement(() => i < _combos.Count ? (i + 1) + ". " + ComboText(_combos[i]) : "",
                        () => { if (i < _combos.Count) { _sel = i; _armed = false; } }, () => _phase == "", null, () => _sel == i, 400f),
                    new TextElement(() => i < _combos.Count ? N0(_combos[i].Cost) : "", null, true, 70f, TextAlign.Right, false, 0, 1, NoWrap: true),
                    new TextElement(() => i < _combos.Count ? Signed(Reward - _combos[i].Cost) : "", muted, false, 70f, TextAlign.Right, false, 0, 1, NoWrap: true),
                }, 6f, RowJustify.Left);
            }
            HudElement root = new ColumnElement(new HudElement[]
            {
                new RowElement(new HudElement[]
                {
                    new ButtonElement(() => _phase == "read" ? L("받는 중…") : L("오늘 확인"), StartRead, () => _phase == "", null, null, 120f),
                }, 8f, RowJustify.Left),
                new TextElement(() => _status, muted, false, W),
                new SeparatorElement(),
                new TextElement(() => _up.Count == 0 ? "" : L("오늘 고가(+50%): ") + string.Join(", ", _up.Select(u => u.Name)), muted, false, W, TextAlign.Left, false, 11),
                new TextElement(() => _fish.Count == 0 ? "" : Fmt("가방의 물고기 먼저 사용 (무료, 납품가 {0}): {1}", N0(FishValue), FishText()), null, false, W, TextAlign.Left, false, 11),
                new RowElement(new HudElement[]
                {
                    new TextElement(() => L("추천 조합 (메인 + 서브)"), muted, false, 400f),
                    new TextElement(() => L("비용"), muted, false, 70f, TextAlign.Right),
                    new TextElement(() => L("남는 돈"), muted, false, 70f, TextAlign.Right),
                }, 6f, RowJustify.Left),
                new ListElement(() => Math.Min(_combos.Count, ShowCombos), rows),
                new SeparatorElement(),
                new TextElement(() => Sel is Combo c
                    ? Fmt("선택: {0} · 비용 {1} · 납품가 {2} · 남는 돈 {3}", ComboText(c), N0(c.Cost), N0(c.Total + _filled + FishValue), Signed(Reward - c.Cost))
                    : L("조합을 고르면 여기에 표시돼요"), null, false, W),
                new ButtonElement(() => !CanRun(out string why) ? why : _armed ? Fmt("한 번 더 누르면 진행 ({0}루노)", N0(Sel!.Cost)) : L("구매 후 납품"),
                    OnRunClick, () => CanRun(out _), null, () => _armed, 300f),
                new TextElement(() => _log, null, false, W, TextAlign.Left, false, 11),
                new TextElement(() => L("고가 품목만 사용 · 가격 = 추천가 × 배율 ÷ 500 · 거래소 가격이 계산보다 비싸거나 매물이 모자라면 멈춤 · 다 넣은 뒤에만 출발"),
                    muted, false, W, TextAlign.Left, false, 11),
            }, 6f);
            _win = _s.Windows.Register(new WindowRegistration(
                new WindowSpec("toolkit.guild", L("길드 납품"),
                    new WindowRect((float)_s.Framework.ScreenWidth - 620f, 160f, 600f, 0f),
                    WindowCategory.Tools, WindowPanelStyle.GlassMenu)
                { Draggable = true, Closable = true, StartVisible = false, ShouldRender = () => _s.ClientState.Phase == GamePhase.World },
                root, null, null, () => _win?.SetVisible(false)));
        }
    }
}
