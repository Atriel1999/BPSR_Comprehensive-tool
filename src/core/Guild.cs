using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

internal sealed class Guild : IDisposable
{
	private sealed class Item
	{
		public int Rid;

		public int ItemId;

		public int Price;

		public double Value;

		public string Name = "";
	}

	private sealed class Fish
	{
		public int Rid;

		public int ItemId;

		public int Have;

		public int Use;

		public double Value;

		public string Name = "";
	}

	private sealed class Combo
	{
		public Item? A;

		public int Na;

		public Item? B;

		public int Nb;

		public long Cost => ((A != null) ? ((long)A.Price * (long)Na) : 0) + ((B != null) ? ((long)B.Price * (long)Nb) : 0);

		public double Total => ((A != null) ? (A.Value * (double)Na) : 0.0) + ((B != null) ? (B.Value * (double)Nb) : 0.0);
	}

	private readonly IPluginServices _s;

	private readonly Func<string, string> L;

	private readonly Func<int> _lifeRate;

	private IWindowControl? _win;

	private const int Target = 20000;

	private const int Reward = 18000;

	private const int FuncId = 500122;

	private const int Luno = 10002;

	private const int ShowCombos = 8;

	private List<Fish> _fish = new List<Fish>();

	private int _rate;

	private long _luno;

	private double _filled;

	private bool _sent;

	private long _refresh;

	private List<Item> _up = new List<Item>();

	private List<Combo> _combos = new List<Combo>();

	private int _sel = -1;

	private bool _armed;

	private string _status = "";

	private string _log = "";

	private string _phase = "";

	private long _waitUntil;

	private long _nextPoll;

	private const string ReadLua = "\nrawset(_G, '__gd_phase', 'busy') rawset(_G, '__gd_out', '') rawset(_G, '__gd_log', '')\npcall(function()\n  local vm, td, tvm = Z.VMMgr.GetVM('union_task'), Z.DataMgr.Get('trade_data'), Z.VMMgr.GetVM('trade')\n  local cs = Z.CancelSource.Rent()\n  local lg = {}\n  Z.CoroUtil.create_coro_xpcall(function()\n    local ok, e = pcall(function()\n      local fd = vm.GetFreightData()\n      local now = Z.TimeTools.Now() / 1000\n      local has = false pcall(function() has = vm.GetHasFreightAward() end)\n      if has or (fd.setOff and (fd.refreshTime or 0) > 0 and now >= fd.refreshTime) then\n        local r = vm:AsyncGetFreightAward(cs:CreateToken())\n        lg[#lg+1] = 'reward ' .. tostring(r)\n      end\n      local r2 = vm:AsyncCheckFreightData(function() end, cs:CreateToken())\n      lg[#lg+1] = 'check ' .. tostring(r2)\n      if (td.ServerRate or 0) <= 0 and not rawget(_G, '__tk_rate') then\n        tvm:AsyncExchangeSellItem(cs:CreateToken()) lg[#lg+1] = 'rate req'\n        if (td.ServerRate or 0) <= 0 then\n          local REF = 1220411\n          local sd = Z.TableMgr.GetTable('StallDetailTableMgr').GetRow(REF, true)\n          local rec = sd and tonumber(tostring(sd.RecommendedPrice)) or 0\n          tvm:AsyncExchangeItem(REF, {}, false, cs:CreateToken())\n          local l = td.ExchangePriceItemList and td.ExchangePriceItemList[REF]\n          if rec > 0 and l and l[1] and (l[1].price or 0) > 0 then rawset(_G, '__tk_rate', tostring(math.floor(l[1].price * 500 / rec + 0.5))) lg[#lg+1] = 'rate prism' end\n        end\n      end\n      fd = vm.GetFreightData()\n      local UR, IT, SD = Z.TableMgr.GetTable('UnionResolveTableMgr'), Z.TableMgr.GetTable('ItemTableMgr'), Z.TableMgr.GetTable('StallDetailTableMgr')\n      local luno = 0 pcall(function() luno = Z.VMMgr.GetVM('items').GetItemTotalCount(10002) end)\n      local rate = (td.ServerRate or 0) > 0 and td.ServerRate or (tonumber(rawget(_G, '__tk_rate') or 0) or 0)\n      local o = { table.concat({ 'S', tostring(rate), tostring(luno), tostring(fd.goodsValue or 0), tostring(fd.setOff and 1 or 0), tostring(fd.refreshTime or 0) }, '\\t') }\n      for _, rid in ipairs(fd.upGoodsList or {}) do\n        local r = UR.GetRow(rid, true)\n        if r then\n          local it = IT.GetRow(r.ItemID, true)\n          local sd = SD.GetRow(r.ItemID, true)\n          o[#o+1] = table.concat({ 'U', tostring(rid), tostring(r.ItemID), tostring(r.SingleValue or 0), tostring(sd and sd.RecommendedPrice or 0),\n            ((it and tostring(it.Name) or ('#' .. tostring(r.ItemID))):gsub('[\\t\\n]', ' ')) }, '\\t')\n        end\n      end\n      local ivm = Z.VMMgr.GetVM('items')\n      for _, pair in ipairs({ { fd.upGoodsList, 1.5 }, { fd.keepGoodsList, 1.0 }, { fd.downGoodsList, 0.8 } }) do\n        for _, rid in ipairs(pair[1] or {}) do\n          local r = UR.GetRow(rid, true)\n          if r and math.floor((tonumber(tostring(r.ItemID)) or 0) / 1000) == 1094 then\n            local have = 0 pcall(function() have = ivm.GetItemTotalCount(r.ItemID) or 0 end)\n            if have > 0 then\n              local it = IT.GetRow(r.ItemID, true)\n              o[#o+1] = table.concat({ 'F', tostring(rid), tostring(r.ItemID), tostring(r.SingleValue or 0), tostring(pair[2]), tostring(have),\n                ((it and tostring(it.Name) or ('#' .. tostring(r.ItemID))):gsub('[\\t\\n]', ' ')) }, '\\t')\n            end\n          end\n        end\n      end\n      rawset(_G, '__gd_out', table.concat(o, '\\n'))\n    end)\n    rawset(_G, '__gd_log', table.concat(lg, ' / '))\n    rawset(_G, '__gd_phase', ok and 'done' or ('err ' .. tostring(e)))\n  end)()\nend)";

	private const string RunLua = "\nrawset(_G, '__gd_phase', 'busy') rawset(_G, '__gd_log', '')\npcall(function()\n  local PLAN = __PLAN__\n  local vm, td, tvm, ivm = Z.VMMgr.GetVM('union_task'), Z.DataMgr.Get('trade_data'), Z.VMMgr.GetVM('trade'), Z.VMMgr.GetVM('items')\n  local IT = Z.TableMgr.GetTable('ItemTableMgr')\n  local cs = Z.CancelSource.Rent()\n  local lg = {}\n  local function log(s) lg[#lg+1] = s rawset(_G, '__gd_log', table.concat(lg, '\\n')) end\n  Z.CoroUtil.create_coro_xpcall(function()\n    local ok, e = pcall(function()\n      for part in string.gmatch(PLAN, '[^;]+') do\n        local rid, iid, cnt, price = part:match('(%d+),(%d+),(%d+),(%d+)')\n        rid, iid, cnt, price = tonumber(rid), tonumber(iid), tonumber(cnt), tonumber(price)\n        local it = IT.GetRow(iid, true)\n        local nm = it and tostring(it.Name) or tostring(iid)\n        local have = ivm.GetItemTotalCount(iid) or 0\n        local need = cnt - have\n        if need > 0 then\n          tvm:AsyncExchangeItem(iid, {}, false, cs:CreateToken())\n          local lst = td.ExchangePriceItemList and td.ExchangePriceItemList[iid]\n          local first = lst and lst[1]\n          if not first then error(nm .. ': 거래소 매물 없음') end\n          local stock = 0 for _, x in ipairs(lst) do if x.price == first.price then stock = stock + (x.num or 0) end end\n          if first.price > price then error(nm .. ': 거래소 가격 ' .. tostring(first.price) .. ' > 계산 ' .. price .. ' → 중단') end\n          if stock < need then error(nm .. ': 매물 부족 ' .. stock .. ' / ' .. need) end\n          tvm:AsyncExchangeBuyItem(first.guid or '', iid, need, first.price, cs:CreateToken())\n          have = ivm.GetItemTotalCount(iid) or 0\n          log(nm .. ' 구매 ' .. need .. '개 × ' .. first.price .. ' → 가방 ' .. have)\n          if have < cnt then error(nm .. ': 구매 후 가방 ' .. have .. ' < ' .. cnt) end\n        else\n          log(nm .. ' 가방에 ' .. have .. '개 있음 → 구매 생략')\n        end\n        local r = vm:AsyncSubmitItem(rid, cnt, cs:CreateToken())\n        log(nm .. ' 넣기 ' .. cnt .. '개 → ' .. tostring(r))\n        if r ~= 0 then error(nm .. ': 넣기 실패 (' .. tostring(r) .. ')') end\n      end\n      local fd = vm.GetFreightData()\n      log('채운 납품가 ' .. tostring(fd.goodsValue))\n      if (fd.goodsValue or 0) < 20000 then error('2만 미만이라 출발 안 함') end\n      local r = vm:AsyncSendGo(cs:CreateToken())\n      log('출발 → ' .. tostring(r))\n      if r ~= 0 then error('출발 실패 (' .. tostring(r) .. ')') end\n    end)\n    if not ok then log('중단: ' .. tostring(e)) end\n    rawset(_G, '__gd_phase', ok and 'done' or 'err')\n  end)()\nend)";

	// 길드 상점 NPC 킨(1200004)의 기능 버튼 — 던전허브와 같은 방법: NPC 표의 상호작용(ActionStage 4 / 21+건물5)·NpcFunctionID에서 기능 번호를 모아 GoToFunc
	private const string KienListLua = "\nrawset(_G, '__gd_kien', '')\npcall(function()\n  local TM = Z.TableMgr\n  local FT, NPT, IT = TM.GetTable('FunctionTableMgr'), TM.GetTable('NpcTableMgr'), TM.GetTable('InteractiveTableMgr')\n  local n = NPT.GetRow(1200004, true)\n  if not n then return end\n  local gv = Z.VMMgr.GetVM('gotofunc')\n  local function flat(c)\n    local out = {}\n    for _, v in ipairs(c or {}) do\n      local k = type(v[1])\n      if k ~= 'number' and k ~= 'string' then for _, w in ipairs(v) do out[#out + 1] = w end else out[#out + 1] = v end\n    end\n    return out\n  end\n  local o, seen = {}, {}\n  local function add(fid)\n    fid = tonumber(fid)\n    if not fid or fid <= 0 or seen[fid] then return end\n    seen[fid] = true\n    local fr = FT.GetRow(fid, true)\n    local on = false pcall(function() on = gv.FuncIsOn(fid, true) and true or false end)\n    o[#o + 1] = tostring(fid) .. '\\t' .. ((fr and tostring(fr.Name) or ('#' .. fid)):gsub('[\\t\\n]', ' ')) .. '\\t' .. (on and '0' or '1')\n  end\n  for _, t in ipairs(n.InteractionTemplate or {}) do\n    local ir = IT.GetRow(tonumber(t[#t]) or 0, true)\n    local fid\n    if ir then for _, stage in ipairs(ir.ActionStage or {}) do\n      for _, s in ipairs(stage) do\n        local ty = tostring(s[1])\n        if ty == '4' then fid = tonumber(s[2]) break end\n        if ty == '21' and tonumber(s[2]) == 5 then fid = tonumber(s[3]) break end\n      end\n      if fid then break end\n    end end\n    if fid then add(fid) end\n  end\n  for _, p in ipairs(flat(n.NpcFunctionID)) do add(p[2]) end\n  rawset(_G, '__gd_kien', table.concat(o, '\\n'))\nend)";

	private const string KienOpenLua = "\nrawset(_G, '__gd_kopen', '')\npcall(function()\n  local fid = __FID__\n  local gv = Z.VMMgr.GetVM('gotofunc')\n  local on = gv.FuncIsOn(fid, true)\n  local can = on and gv.CheckFuncCanUse(fid, true)\n  local went = gv.GoToFunc(fid)\n  if went then rawset(_G, '__gd_kopen', 'OK') return end\n  if not on then rawset(_G, '__gd_kopen', 'NO locked') return end\n  if not can then rawset(_G, '__gd_kopen', 'NO here') return end\n  rawset(_G, '__gd_kopen', 'NO failed')\nend)";

	private sealed class Svc
	{
		public int Fid;

		public string Name = "";

		public bool Locked;
	}

	private List<Svc> _kien = new List<Svc>();

	private long _kienNextTry;

	private const int KienMax = 4;

	private void LoadKien()
	{
		if (_kien.Count > 0 || !_s.Lua.Ready)
		{
			return;
		}
		long now = Environment.TickCount64;
		if (now < _kienNextTry)
		{
			return;
		}
		_kienNextTry = now + 5000;
		try
		{
			_s.Lua.DoString(KienListLua);
			string text = _s.Lua.ReadGlobalString("__gd_kien") ?? "";
			List<Svc> list = new List<Svc>();
			foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
			{
				string[] f = line.Split('\t');
				if (f.Length >= 3 && int.TryParse(f[0], out var fid))
				{
					list.Add(new Svc
					{
						Fid = fid,
						Name = f[1],
						Locked = (f[2] == "1")
					});
				}
			}
			_kien = list.Take(KienMax).ToList();
			if (_kien.Count > 0)
			{
				_s.Log.Info("[Toolkit] 길드 상점(킨) 기능: " + string.Join(", ", _kien.Select((Svc k) => k.Fid + " " + k.Name + (k.Locked ? " (잠김)" : ""))));
			}
		}
		catch (Exception ex)
		{
			_s.Log.Warning("[Toolkit] 킨 기능 읽기 실패: " + ex.Message);
		}
	}

	private void OpenKien(int i)
	{
		if (i >= _kien.Count || !_s.Lua.Ready)
		{
			return;
		}
		Svc svc = _kien[i];
		_s.Lua.DoString(KienOpenLua.Replace("__FID__", svc.Fid.ToString(CultureInfo.InvariantCulture)));
		string text = _s.Lua.ReadGlobalString("__gd_kopen") ?? "(결과 없음)";
		if (text.StartsWith("OK", StringComparison.Ordinal))
		{
			_s.Log.Info($"[Toolkit] 킨 {svc.Fid} ({svc.Name}) 열기: {text}");
			_status = Fmt("{0} 열었어요", svc.Name);
			return;
		}
		_s.Log.Warning($"[Toolkit] 킨 {svc.Fid} ({svc.Name}) 열기 실패: {text}");
		_status = text.StartsWith("NO locked", StringComparison.Ordinal) ? Fmt("{0}: 잠겨 있어요 (길드 미가입 등)", svc.Name) : (text.StartsWith("NO here", StringComparison.Ordinal) ? Fmt("{0}: 여기서는 열 수 없어요", svc.Name) : Fmt("{0}: 못 열었어요 ({1})", svc.Name, text));
	}

	// 길드 출석: 길드 맵(12000)에서 롤라(NPC 1200001, uuid 409728 — 공식·Steam 두 계정 모두 같은 값)에게 멀리서 말 걸기.
	// F 와 같은 경로: C# 상호작용 목록에 넣고(AddInteractionUI) + Lua F 버튼 목록에 넣고(AddInteractionOption) → OnPointClickListener.
	// 거리 검사(InteractionCheck.checkRange)는 상자 원거리 열기처럼 잠깐 통과시킴. 대화는 게임이 그대로 진행(출석 대화 23900101).
	// (FlowPlayEnd(23900101)만 직접 보내는 방법은 3.4.18에서 시험 → 서버가 무시함)
	private const long LolaUuid = 409728L;

	private const int LolaTpl = 3002;

	private const int GuildScene = 12000;

	private static Harmony? _rangeHarmony;

	private static long _forceRangeUntil;

	private string _signLog = "";

	private const string LolaLua = "\nrawset(_G, '__gd_lola', '')\nlocal function S(v) local ok, s = pcall(tostring, v) return ok and s or '?' end\nlocal ok, e = pcall(function()\n  local uuid, tpl = __UUID__, __TPL__\n  local sid = 0 pcall(function() sid = Z.StageMgr.GetCurrentSceneId() end)\n  if sid ~= __SCENE__ then rawset(_G, '__gd_lola', 'NO scene ' .. S(sid)) return end\n  if Z.EntityMgr:GetEntity(uuid) == nil then rawset(_G, '__gd_lola', 'NO entity') return end\n  local vm, dm = Z.VMMgr.GetVM('interaction'), Z.DataMgr.Get('interaction_data')\n  local function find()\n    for i, d in ipairs(dm:GetData()) do if d.templateId_ == tpl and d.uuid_ == uuid then return i end end\n    return 0\n  end\n  local idx = find()\n  local how = 'near'\n  if idx == 0 then\n    local bt = nil\n    pcall(function() bt = E.InteractionBtnType.EBase end)\n    if bt == nil then pcall(function() bt = Panda.ZGame.EInteractionBtnType.EBase end) end\n    vm.AddInteractionOption({ uuid = uuid, interactionCfgId = tpl, templateId = tpl, btnId = 1103, btnType = bt, seatGroupIndex = -1 })\n    idx = find()\n    how = 'added btnType=' .. S(bt)\n  end\n  if idx == 0 then rawset(_G, '__gd_lola', 'NO option ' .. how) return end\n  vm.OnPointClickListener(idx)\n  rawset(_G, '__gd_lola', 'OK idx ' .. idx .. ' ' .. how)\nend)\nif not ok then rawset(_G, '__gd_lola', 'ERR ' .. S(e)) end";

	// [길드 출석] 순서: (길드 맵 아니면) 길드 맵 입장 → 롤라 원격 말걸기 → 대화 중이면 ESC(실제 키, 창이 뒤면 창 메시지)로 넘기기
	private const string SignPollLua = "\nlocal sid, ex, tk = 0, false, false\npcall(function() sid = Z.StageMgr.GetCurrentSceneId() end)\npcall(function() ex = Z.EntityMgr:GetEntity(__UUID__) ~= nil end)\npcall(function() tk = Z.VMMgr.GetVM('talk').IsTalking() and true or false end)\nrawset(_G, '__gd_sp', tostring(sid) .. '|' .. tostring(ex) .. '|' .. tostring(tk))";

	private const string EnterLua = "\nrawset(_G, '__gd_enter', 'busy')\npcall(function()\n  local cs = Z.CancelSource.Rent()\n  Z.CoroUtil.create_coro_xpcall(function()\n    local ok, r = pcall(function() return Z.VMMgr.GetVM('union'):AsyncEnterUnionScene(cs:CreateToken()) end)\n    rawset(_G, '__gd_enter', (ok and 'ok ' or 'err ') .. tostring(r))\n  end)()\nend)";

	// 대화 한 줄 넘기기 = 대화창 클릭과 같은 함수 (talk_dialog_window_view.autoPlayNext → EPFlowBridge.OnTalkDialogClick). 창이 뒤여도 됨
	private const string TalkNextLua = "\nrawset(_G, '__gd_next', '')\nlocal ok, e = pcall(function()\n  local b = rawget(_G, 'EPFlowBridge')\n  local from = 'G'\n  if b == nil then pcall(function() b = Z.EPFlowBridge end) from = 'Z' end\n  if b == nil then rawset(_G, '__gd_next', 'NO bridge') return end\n  b.OnTalkDialogClick()\n  rawset(_G, '__gd_next', 'OK ' .. from)\nend)\nif not ok then rawset(_G, '__gd_next', 'ERR ' .. tostring(e)) end";

	private const ushort VK_ESC = 0x1B;

	private const ushort SC_ESC = 0x01;

	private string _sg = "";

	private bool _sgArmed;

	private long _sgT0;

	private long _sgNext;

	private int _sgEsc;

	private bool _sgSawTalk;

	private (int sid, bool ent, bool talk) SignPoll()
	{
		_s.Lua.DoString(SignPollLua.Replace("__UUID__", LolaUuid.ToString(CultureInfo.InvariantCulture)));
		string[] f = (_s.Lua.ReadGlobalString("__gd_sp") ?? "").Split('|');
		int sid = 0;
		if (f.Length >= 3)
		{
			int.TryParse(f[0], out sid);
		}
		return (sid, f.Length >= 3 && f[1] == "true", f.Length >= 3 && f[2] == "true");
	}

	private bool SignNeedsEnter()
	{
		try
		{
			return _s.Lua.Ready && SignPoll().sid != GuildScene;
		}
		catch
		{
			return true;
		}
	}

	private void OnSignClick()
	{
		if (!_s.Lua.Ready)
		{
			return;
		}
		if (_sg != "")
		{
			_sg = "";
			_sgArmed = false;
			_signLog = L("길드 출석 중단");
			return;
		}
		bool enter = SignNeedsEnter();
		if (enter && !_sgArmed)
		{
			_sgArmed = true;
			return;
		}
		_sgArmed = false;
		long now = Environment.TickCount64;
		_sgT0 = now;
		_sgNext = now;
		_sgEsc = 0;
		_sgSawTalk = false;
		if (enter)
		{
			_s.Lua.DoString(EnterLua);
			_sg = "enter";
			_signLog = L("길드 맵으로 가는 중…");
			_s.Log.Info("[Toolkit] 길드 출석: 길드 맵 입장 요청");
		}
		else
		{
			_sg = "talk";
		}
	}

	private void SignTick()
	{
		if (_sg == "" || !_s.Lua.Ready)
		{
			return;
		}
		long now = Environment.TickCount64;
		if (now < _sgNext)
		{
			return;
		}
		_sgNext = now + 300;
		(int sid, bool ent, bool talk) p;
		try
		{
			p = SignPoll();
		}
		catch
		{
			return;
		}
		switch (_sg)
		{
		case "enter":
		{
			string r = _s.Lua.ReadGlobalString("__gd_enter") ?? "";
			if (r.StartsWith("err", StringComparison.Ordinal))
			{
				_sg = "";
				_signLog = L("길드 맵 입장 실패: ") + r;
				_s.Log.Warning("[Toolkit] 길드 출석: 입장 실패 " + r);
			}
			else if (p.sid == GuildScene && p.ent)
			{
				_sg = "talk";
				_sgT0 = now;
				_sgNext = now + 1500;
				_s.Log.Info("[Toolkit] 길드 출석: 길드 맵 도착 (" + r + ")");
			}
			else if (now - _sgT0 > 40000)
			{
				_sg = "";
				_signLog = Fmt("길드 맵에 못 들어갔어요 (맵 {0}, 응답 {1})", p.sid, r);
			}
			break;
		}
		case "talk":
			if (p.sid != GuildScene || !p.ent)
			{
				if (now - _sgT0 > 10000)
				{
					_sg = "";
					_signLog = Fmt("롤라를 못 찾았어요 (맵 {0})", p.sid);
				}
				break;
			}
			OnLolaClick();
			if (!(_signLog ?? "").StartsWith(L("롤라에게 말 걸었어요"), StringComparison.Ordinal))
			{
				_sg = "";
				break;
			}
			_sg = "skip";
			_sgT0 = now;
			_sgNext = now + 1200;
			break;
		case "skip":
			if (p.talk)
			{
				_sgSawTalk = true;
				if (_sgEsc >= 15)
				{
					_sg = "";
					_signLog = L("대화가 안 넘어가요 · ESC를 직접 눌러 주세요");
					break;
				}
				_sgEsc++;
				string how;
				if (Keys.GameFocused())
				{
					Keys.Tap(VK_ESC, SC_ESC);
					how = "ESC 키";
				}
				else
				{
					_s.Lua.DoString(TalkNextLua);
					how = "대화 클릭 " + (_s.Lua.ReadGlobalString("__gd_next") ?? "?");
				}
				_s.Log.Info($"[Toolkit] 길드 출석: 넘기기 {_sgEsc}번째 ({how})");
				_sgNext = now + 900;
			}
			else if (_sgSawTalk)
			{
				_sg = "";
				_signLog = Fmt("출석 대화 끝 (넘기기 {0}번) · {1}", _sgEsc, DateTime.Now.ToString("HH:mm:ss"));
				_s.Log.Info("[Toolkit] 길드 출석: 대화 끝, ESC " + _sgEsc + "번");
			}
			else if (now - _sgT0 > 6000)
			{
				_sg = "";
				_signLog = L("대화가 안 열렸어요");
			}
			break;
		}
	}

	private static bool LolaRangePrefix(ref bool __result)
	{
		if (Environment.TickCount64 > _forceRangeUntil)
		{
			return true;
		}
		__result = true;
		return false;
	}

	private void OnLolaClick()
	{
		if (!_s.Lua.Ready)
		{
			return;
		}
		try
		{
			Type mgrT = StellarInterop.FindType("Panda.ZGame.ZInteractionMgr") ?? throw new Exception("ZInteractionMgr 없음");
			object mgr = mgrT.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy)?.GetValue(null) ?? throw new Exception("Instance 없음");
			if (_rangeHarmony == null)
			{
				MethodInfo original = (StellarInterop.FindType("Panda.ZGame.InteractionCheck") ?? throw new Exception("InteractionCheck 없음")).GetMethod("checkRange", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new Exception("checkRange 없음");
				_rangeHarmony = new Harmony("stellar.toolkit.guild.lola");
				_rangeHarmony.Patch(original, new HarmonyMethod(typeof(Guild).GetMethod("LolaRangePrefix", BindingFlags.Static | BindingFlags.NonPublic)));
			}
			_forceRangeUntil = Environment.TickCount64 + 3000;
			mgrT.GetMethod("AddInteractionUI", BindingFlags.Instance | BindingFlags.Public).Invoke(mgr, new object[3] { LolaUuid, LolaTpl, -1 });
			_s.Lua.DoString(LolaLua.Replace("__UUID__", LolaUuid.ToString(CultureInfo.InvariantCulture)).Replace("__TPL__", LolaTpl.ToString(CultureInfo.InvariantCulture)).Replace("__SCENE__", GuildScene.ToString(CultureInfo.InvariantCulture)));
			string text = _s.Lua.ReadGlobalString("__gd_lola") ?? "(결과 없음)";
			_s.Log.Info("[Toolkit] 롤라 원격 말걸기: " + text);
			if (text.StartsWith("OK", StringComparison.Ordinal))
			{
				_signLog = L("롤라에게 말 걸었어요 · 대화를 끝까지 넘겨 주세요") + " (" + text + ")";
			}
			else if (text.StartsWith("NO scene", StringComparison.Ordinal))
			{
				_signLog = L("길드 맵에서만 돼요");
				_forceRangeUntil = 0L;
			}
			else
			{
				_signLog = L("말 걸기 실패: ") + text;
				_forceRangeUntil = 0L;
			}
		}
		catch (Exception ex)
		{
			_forceRangeUntil = 0L;
			Exception e = ex.InnerException ?? ex;
			_signLog = "말 걸기 실패: " + e.GetType().Name + " " + e.Message;
			_s.Log.Warning("[Toolkit] 롤라 원격 말걸기 실패: " + e);
		}
	}

	private double FishValue => _fish.Sum((Fish f) => f.Value * (double)f.Use);

	private Combo? Sel
	{
		get
		{
			if (_sel < 0 || _sel >= _combos.Count)
			{
				return null;
			}
			return _combos[_sel];
		}
	}

	public Guild(IPluginServices s, Func<string, string> l, Func<int> lifeRate)
	{
		_s = s;
		L = l;
		_lifeRate = lifeRate;
	}

	public void Init()
	{
		_status = L("[오늘 확인]을 눌러 주세요");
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

	public string CardStatus()
	{
		if (_phase == "run")
		{
			return L("구매·납품 진행 중…");
		}
		if (_up.Count == 0)
		{
			return L("확인 전 · 오늘 고가 품목 읽기");
		}
		if (_sent)
		{
			return L("오늘 납품 완료");
		}
		if (_combos.Count <= 0)
		{
			return L("조합 없음");
		}
		return Fmt("최저 {0}루노 · 남는 돈 {1}", N0(_combos[0].Cost), Signed(18000 - _combos[0].Cost));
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

	private static string Signed(double v)
	{
		if (!(v > 0.0))
		{
			return N0(v);
		}
		return "+" + N0(v);
	}

	private static string Q(string s)
	{
		return "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
	}

	private void StartRead()
	{
		if (!(_phase != "") && _s.Lua.Ready)
		{
			_phase = "read";
			_armed = false;
			_sel = -1;
			_log = "";
			_status = L("오늘 정보 받는 중…");
			_s.Lua.DoString("\nrawset(_G, '__gd_phase', 'busy') rawset(_G, '__gd_out', '') rawset(_G, '__gd_log', '')\npcall(function()\n  local vm, td, tvm = Z.VMMgr.GetVM('union_task'), Z.DataMgr.Get('trade_data'), Z.VMMgr.GetVM('trade')\n  local cs = Z.CancelSource.Rent()\n  local lg = {}\n  Z.CoroUtil.create_coro_xpcall(function()\n    local ok, e = pcall(function()\n      local fd = vm.GetFreightData()\n      local now = Z.TimeTools.Now() / 1000\n      local has = false pcall(function() has = vm.GetHasFreightAward() end)\n      if has or (fd.setOff and (fd.refreshTime or 0) > 0 and now >= fd.refreshTime) then\n        local r = vm:AsyncGetFreightAward(cs:CreateToken())\n        lg[#lg+1] = 'reward ' .. tostring(r)\n      end\n      local r2 = vm:AsyncCheckFreightData(function() end, cs:CreateToken())\n      lg[#lg+1] = 'check ' .. tostring(r2)\n      if (td.ServerRate or 0) <= 0 and not rawget(_G, '__tk_rate') then\n        tvm:AsyncExchangeSellItem(cs:CreateToken()) lg[#lg+1] = 'rate req'\n        if (td.ServerRate or 0) <= 0 then\n          local REF = 1220411\n          local sd = Z.TableMgr.GetTable('StallDetailTableMgr').GetRow(REF, true)\n          local rec = sd and tonumber(tostring(sd.RecommendedPrice)) or 0\n          tvm:AsyncExchangeItem(REF, {}, false, cs:CreateToken())\n          local l = td.ExchangePriceItemList and td.ExchangePriceItemList[REF]\n          if rec > 0 and l and l[1] and (l[1].price or 0) > 0 then rawset(_G, '__tk_rate', tostring(math.floor(l[1].price * 500 / rec + 0.5))) lg[#lg+1] = 'rate prism' end\n        end\n      end\n      fd = vm.GetFreightData()\n      local UR, IT, SD = Z.TableMgr.GetTable('UnionResolveTableMgr'), Z.TableMgr.GetTable('ItemTableMgr'), Z.TableMgr.GetTable('StallDetailTableMgr')\n      local luno = 0 pcall(function() luno = Z.VMMgr.GetVM('items').GetItemTotalCount(10002) end)\n      local rate = (td.ServerRate or 0) > 0 and td.ServerRate or (tonumber(rawget(_G, '__tk_rate') or 0) or 0)\n      local o = { table.concat({ 'S', tostring(rate), tostring(luno), tostring(fd.goodsValue or 0), tostring(fd.setOff and 1 or 0), tostring(fd.refreshTime or 0) }, '\\t') }\n      for _, rid in ipairs(fd.upGoodsList or {}) do\n        local r = UR.GetRow(rid, true)\n        if r then\n          local it = IT.GetRow(r.ItemID, true)\n          local sd = SD.GetRow(r.ItemID, true)\n          o[#o+1] = table.concat({ 'U', tostring(rid), tostring(r.ItemID), tostring(r.SingleValue or 0), tostring(sd and sd.RecommendedPrice or 0),\n            ((it and tostring(it.Name) or ('#' .. tostring(r.ItemID))):gsub('[\\t\\n]', ' ')) }, '\\t')\n        end\n      end\n      local ivm = Z.VMMgr.GetVM('items')\n      for _, pair in ipairs({ { fd.upGoodsList, 1.5 }, { fd.keepGoodsList, 1.0 }, { fd.downGoodsList, 0.8 } }) do\n        for _, rid in ipairs(pair[1] or {}) do\n          local r = UR.GetRow(rid, true)\n          if r and math.floor((tonumber(tostring(r.ItemID)) or 0) / 1000) == 1094 then\n            local have = 0 pcall(function() have = ivm.GetItemTotalCount(r.ItemID) or 0 end)\n            if have > 0 then\n              local it = IT.GetRow(r.ItemID, true)\n              o[#o+1] = table.concat({ 'F', tostring(rid), tostring(r.ItemID), tostring(r.SingleValue or 0), tostring(pair[2]), tostring(have),\n                ((it and tostring(it.Name) or ('#' .. tostring(r.ItemID))):gsub('[\\t\\n]', ' ')) }, '\\t')\n            end\n          end\n        end\n      end\n      rawset(_G, '__gd_out', table.concat(o, '\\n'))\n    end)\n    rawset(_G, '__gd_log', table.concat(lg, ' / '))\n    rawset(_G, '__gd_phase', ok and 'done' or ('err ' .. tostring(e)))\n  end)()\nend)");
			_waitUntil = Environment.TickCount64 + 10000;
		}
	}

	private void ParseRead()
	{
		string? obj = _s.Lua.ReadGlobalString("__gd_out") ?? "";
		_up = new List<Item>();
		List<Fish> list = new List<Fish>();
		int result = 0;
		string[] array = obj.Split('\n', StringSplitOptions.RemoveEmptyEntries);
		for (int i = 0; i < array.Length; i++)
		{
			string[] array2 = array[i].Split('\t');
			if (array2[0] == "S" && array2.Length >= 6)
			{
				int.TryParse(array2[1], out result);
				long.TryParse(array2[2], out _luno);
				double.TryParse(array2[3], NumberStyles.Float, CultureInfo.InvariantCulture, out _filled);
				_sent = array2[4] == "1";
				long.TryParse(array2[5], out _refresh);
			}
			else if (array2[0] == "U" && array2.Length >= 6)
			{
				int.TryParse(array2[1], out var result2);
				int.TryParse(array2[2], out var result3);
				double.TryParse(array2[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var result4);
				double.TryParse(array2[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var result5);
				_up.Add(new Item
				{
					Rid = result2,
					ItemId = result3,
					Value = result4 * 1.5,
					Name = array2[5],
					Price = (int)Math.Round(result5, MidpointRounding.AwayFromZero)
				});
			}
			else if (array2[0] == "F" && array2.Length >= 7)
			{
				int.TryParse(array2[1], out var rid);
				int.TryParse(array2[2], out var result6);
				int.TryParse(array2[5], out var result7);
				double.TryParse(array2[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var result8);
				double.TryParse(array2[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var result9);
				if (list.All((Fish x) => x.Rid != rid))
				{
					list.Add(new Fish
					{
						Rid = rid,
						ItemId = result6,
						Have = result7,
						Value = result8 * result9,
						Name = array2[6]
					});
				}
			}
		}
		_rate = ((result > 0) ? result : _lifeRate());
		PickFish(list);
		if (_rate > 0)
		{
			foreach (Item item in _up)
			{
				item.Price = (int)Math.Floor((double)item.Price * (double)_rate / 500.0 + 0.5);
			}
		}
		BuildCombos();
		if (_up.Count == 0)
		{
			_status = L("오늘 고가 품목을 못 읽었어요. 납품 상인을 한 번 열고 다시 눌러 주세요");
		}
		else if (_rate <= 0)
		{
			_status = L("서버 배율을 못 받았어요. 거래소를 한 번 열고 다시 눌러 주세요");
		}
		else if (_sent)
		{
			_status = Fmt("오늘 납품 완료 (납품가 {0}) · 다음 갱신 {1}", N0(_filled), RefreshText());
		}
		else
		{
			_status = Fmt("배율 {0} · 보유 {1}루노 · 채운 납품가 {2} · 갱신 {3}", _rate, N0(_luno), N0(_filled), RefreshText());
		}
	}

	private string RefreshText()
	{
		try
		{
			return (_refresh > 0) ? DateTimeOffset.FromUnixTimeSeconds(_refresh).ToLocalTime().ToString("MM-dd HH:mm") : "-";
		}
		catch
		{
			return "-";
		}
	}

	private void PickFish(List<Fish> fish)
	{
		double num = Math.Max(0.0, 20000.0 - _filled);
		foreach (Fish item in from x in fish
			where x.Value > 0.0
			orderby x.Value descending
			select x)
		{
			if (num <= 0.0)
			{
				item.Use = 0;
				continue;
			}
			item.Use = Math.Min(item.Have, (int)Math.Ceiling(num / item.Value));
			num -= (double)item.Use * item.Value;
		}
		_fish = fish.Where((Fish x) => x.Use > 0).ToList();
	}

	private string FishText()
	{
		return string.Join(", ", _fish.Select((Fish f) => f.Name + " ×" + f.Use));
	}

	private void BuildCombos()
	{
		_combos = new List<Combo>();
		if (_rate <= 0)
		{
			return;
		}
		double num = Math.Max(0.0, 20000.0 - _filled - FishValue);
		if (20000.0 - _filled <= 0.0)
		{
			return;
		}
		if (num <= 0.0)
		{
			_combos.Add(new Combo());
			return;
		}
		List<Item> list = _up.Where((Item i) => i.Price > 0 && i.Value > 0.0).ToList();
		Dictionary<string, Combo> best = new Dictionary<string, Combo>();
		foreach (Item item in list)
		{
			int num2 = (int)Math.Ceiling(num / item.Value);
			Put(item.Rid + "|", new Combo
			{
				A = item,
				Na = num2
			});
			foreach (Item item2 in list)
			{
				if (item2 == item)
				{
					continue;
				}
				for (int num3 = Math.Max(1, num2 - 3); num3 < num2; num3++)
				{
					int num4 = (int)Math.Ceiling((num - (double)num3 * item.Value) / item2.Value);
					if (num4 > 0)
					{
						string key = ((item.Rid < item2.Rid) ? (item.Rid + "|" + item2.Rid) : (item2.Rid + "|" + item.Rid));
						Put(key, new Combo
						{
							A = item,
							Na = num3,
							B = item2,
							Nb = num4
						});
					}
				}
			}
		}
		Dictionary<int, long> singles = best.Where<KeyValuePair<string, Combo>>((KeyValuePair<string, Combo> kv) => kv.Value.B == null).ToDictionary((KeyValuePair<string, Combo> kv) => kv.Value.A.Rid, (KeyValuePair<string, Combo> kv) => kv.Value.Cost);
		_combos = (from c in best.Values
			where c.B == null || c.Cost < Math.Min(singles.GetValueOrDefault(c.A.Rid, long.MaxValue), singles.GetValueOrDefault(c.B.Rid, long.MaxValue))
			orderby c.Cost, c.Total
			select c).Take(8).ToList();
		void Put(string key2, Combo c)
		{
			if (!best.TryGetValue(key2, out Combo value) || c.Cost < value.Cost)
			{
				best[key2] = c;
			}
		}
	}

	private string ComboText(Combo c)
	{
		List<string> list = new List<string>();
		if (_fish.Count > 0)
		{
			list.Add(L("물고기") + " " + _fish.Sum((Fish f) => f.Use));
		}
		if (c.A != null)
		{
			list.Add(c.A.Name + " ×" + c.Na);
		}
		if (c.B != null)
		{
			list.Add(c.B.Name + " ×" + c.Nb);
		}
		if (list.Count != 0)
		{
			return string.Join("  +  ", list);
		}
		return "-";
	}

	private bool CanRun(out string why)
	{
		why = "";
		Combo sel = Sel;
		if (_phase != "")
		{
			why = L("진행 중");
			return false;
		}
		if (sel == null)
		{
			why = L("조합을 골라 주세요");
			return false;
		}
		if (_sent)
		{
			why = L("오늘은 이미 납품했어요");
			return false;
		}
		if (_rate <= 0)
		{
			why = L("배율 없음");
			return false;
		}
		if (_luno < sel.Cost)
		{
			why = Fmt("루노 부족 (보유 {0} / 필요 {1})", N0(_luno), N0(sel.Cost));
			return false;
		}
		return true;
	}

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
		Combo sel = Sel;
		List<string> list = new List<string>();
		foreach (Fish item in _fish)
		{
			list.Add($"{item.Rid},{item.ItemId},{item.Use},0");
		}
		if (sel.A != null)
		{
			list.Add($"{sel.A.Rid},{sel.A.ItemId},{sel.Na},{sel.A.Price}");
		}
		if (sel.B != null)
		{
			list.Add($"{sel.B.Rid},{sel.B.ItemId},{sel.Nb},{sel.B.Price}");
		}
		_phase = "run";
		_log = "";
		_status = L("구매·납품 진행 중…");
		_s.Lua.DoString("\nrawset(_G, '__gd_phase', 'busy') rawset(_G, '__gd_log', '')\npcall(function()\n  local PLAN = __PLAN__\n  local vm, td, tvm, ivm = Z.VMMgr.GetVM('union_task'), Z.DataMgr.Get('trade_data'), Z.VMMgr.GetVM('trade'), Z.VMMgr.GetVM('items')\n  local IT = Z.TableMgr.GetTable('ItemTableMgr')\n  local cs = Z.CancelSource.Rent()\n  local lg = {}\n  local function log(s) lg[#lg+1] = s rawset(_G, '__gd_log', table.concat(lg, '\\n')) end\n  Z.CoroUtil.create_coro_xpcall(function()\n    local ok, e = pcall(function()\n      for part in string.gmatch(PLAN, '[^;]+') do\n        local rid, iid, cnt, price = part:match('(%d+),(%d+),(%d+),(%d+)')\n        rid, iid, cnt, price = tonumber(rid), tonumber(iid), tonumber(cnt), tonumber(price)\n        local it = IT.GetRow(iid, true)\n        local nm = it and tostring(it.Name) or tostring(iid)\n        local have = ivm.GetItemTotalCount(iid) or 0\n        local need = cnt - have\n        if need > 0 then\n          tvm:AsyncExchangeItem(iid, {}, false, cs:CreateToken())\n          local lst = td.ExchangePriceItemList and td.ExchangePriceItemList[iid]\n          local first = lst and lst[1]\n          if not first then error(nm .. ': 거래소 매물 없음') end\n          local stock = 0 for _, x in ipairs(lst) do if x.price == first.price then stock = stock + (x.num or 0) end end\n          if first.price > price then error(nm .. ': 거래소 가격 ' .. tostring(first.price) .. ' > 계산 ' .. price .. ' → 중단') end\n          if stock < need then error(nm .. ': 매물 부족 ' .. stock .. ' / ' .. need) end\n          tvm:AsyncExchangeBuyItem(first.guid or '', iid, need, first.price, cs:CreateToken())\n          have = ivm.GetItemTotalCount(iid) or 0\n          log(nm .. ' 구매 ' .. need .. '개 × ' .. first.price .. ' → 가방 ' .. have)\n          if have < cnt then error(nm .. ': 구매 후 가방 ' .. have .. ' < ' .. cnt) end\n        else\n          log(nm .. ' 가방에 ' .. have .. '개 있음 → 구매 생략')\n        end\n        local r = vm:AsyncSubmitItem(rid, cnt, cs:CreateToken())\n        log(nm .. ' 넣기 ' .. cnt .. '개 → ' .. tostring(r))\n        if r ~= 0 then error(nm .. ': 넣기 실패 (' .. tostring(r) .. ')') end\n      end\n      local fd = vm.GetFreightData()\n      log('채운 납품가 ' .. tostring(fd.goodsValue))\n      if (fd.goodsValue or 0) < 20000 then error('2만 미만이라 출발 안 함') end\n      local r = vm:AsyncSendGo(cs:CreateToken())\n      log('출발 → ' .. tostring(r))\n      if r ~= 0 then error('출발 실패 (' .. tostring(r) .. ')') end\n    end)\n    if not ok then log('중단: ' .. tostring(e)) end\n    rawset(_G, '__gd_phase', ok and 'done' or 'err')\n  end)()\nend)".Replace("__PLAN__", Q(string.Join(";", list))));
		_waitUntil = Environment.TickCount64 + 60000;
	}

	public void Tick()
	{
		if (_kien.Count == 0)
		{
			LoadKien();
		}
		SignTick();
		if (_phase == "")
		{
			return;
		}
		long tickCount = Environment.TickCount64;
		if (tickCount < _nextPoll)
		{
			return;
		}
		_nextPoll = tickCount + 400;
		string text = _s.Lua.ReadGlobalString("__gd_phase") ?? "";
		if (_phase == "run")
		{
			_log = _s.Lua.ReadGlobalString("__gd_log") ?? "";
		}
		if (text == "busy" && tickCount < _waitUntil)
		{
			return;
		}
		string phase = _phase;
		_phase = "";
		if (text == "busy")
		{
			_status = L("응답이 없어요. 잠시 뒤 [오늘 확인]을 다시 눌러 주세요");
		}
		else if (phase == "read")
		{
			if (!text.StartsWith("err"))
			{
				try
				{
					ParseRead();
					return;
				}
				catch (Exception ex)
				{
					_status = "오류: " + ex.Message;
					return;
				}
			}
			_status = "오류: " + text;
		}
		else
		{
			_status = ((text == "done") ? L("납품 완료!") : L("중단됨 · 아래 기록 확인"));
			StartRead();
		}
	}

	private HudElement KienBtn(int i)
	{
		return new ConditionalElement(() => i < _kien.Count, new ButtonElement(() => (i < _kien.Count) ? _kien[i].Name : "", delegate
		{
			OpenKien(i);
		}, () => i < _kien.Count && !_kien[i].Locked, null, null, 120f));
	}

	private void Build()
	{
		Func<ColorRgba?> color = () => _s.Theme.Colors.TextMuted;
		HudElement[] array = new HudElement[8];
		for (int num = 0; num < 8; num++)
		{
			int i = num;
			array[num] = new RowElement(new HudElement[3]
			{
				new ButtonElement(() => (i >= _combos.Count) ? "" : (i + 1 + ". " + ComboText(_combos[i])), delegate
				{
					if (i < _combos.Count)
					{
						_sel = i;
						_armed = false;
					}
				}, () => _phase == "", null, () => _sel == i, 400f),
				new TextElement(() => (i >= _combos.Count) ? "" : N0(_combos[i].Cost), null, Emphasis: true, 70f, TextAlign.Right, Shadow: false, 0, 1, NoWrap: true),
				new TextElement(() => (i >= _combos.Count) ? "" : Signed(18000 - _combos[i].Cost), color, Emphasis: false, 70f, TextAlign.Right, Shadow: false, 0, 1, NoWrap: true)
			}, 6f, RowJustify.Left);
		}
		string why;
		HudElement root = new ColumnElement(new HudElement[13]
		{
			new RowElement(new HudElement[2 + KienMax]
			{
				new ButtonElement(() => (_sg != "") ? L("출석 중… (누르면 중단)") : (_sgArmed ? L("한 번 더 누르면 길드 맵 이동") : L("길드 출석")), OnSignClick, () => _s.Lua.Ready, null, () => _sgArmed || _sg != "", 170f),
				new ButtonElement(() => (!(_phase == "read")) ? L("오늘 확인") : L("받는 중…"), StartRead, () => _phase == "", null, null, 120f),
				KienBtn(0),
				KienBtn(1),
				KienBtn(2),
				KienBtn(3)
			}, 8f, RowJustify.Left),
			new TextElement(() => _status, color, Emphasis: false, 560f),
			new TextElement(() => _signLog, color, emphasis: false, 560f, TextAlign.Left, shadow: false, 11),
			new SeparatorElement(),
			new TextElement(() => (_up.Count != 0) ? (L("오늘 고가(+50%): ") + string.Join(", ", _up.Select((Item u) => u.Name))) : "", color, emphasis: false, 560f, TextAlign.Left, shadow: false, 11),
			new TextElement(() => (_fish.Count != 0) ? Fmt("가방의 물고기 먼저 사용 (무료, 납품가 {0}): {1}", N0(FishValue), FishText()) : "", null, emphasis: false, 560f, TextAlign.Left, shadow: false, 11),
			new RowElement(new HudElement[3]
			{
				new TextElement(() => L("추천 조합 (메인 + 서브)"), color, Emphasis: false, 400f),
				new TextElement(() => L("비용"), color, Emphasis: false, 70f, TextAlign.Right),
				new TextElement(() => L("남는 돈"), color, Emphasis: false, 70f, TextAlign.Right)
			}, 6f, RowJustify.Left),
			new ListElement(() => Math.Min(_combos.Count, 8), array),
			new SeparatorElement(),
			new TextElement(delegate
			{
				Combo sel = Sel;
				return (sel == null) ? L("조합을 고르면 여기에 표시돼요") : Fmt("선택: {0} · 비용 {1} · 납품가 {2} · 남는 돈 {3}", ComboText(sel), N0(sel.Cost), N0(sel.Total + _filled + FishValue), Signed(18000 - sel.Cost));
			}, null, Emphasis: false, 560f),
			new ButtonElement(() => CanRun(out why) ? ((!_armed) ? L("구매 후 납품") : Fmt("한 번 더 누르면 진행 ({0}루노)", N0(Sel.Cost))) : why, OnRunClick, () => CanRun(out why), null, () => _armed, 300f),
			new TextElement(() => _log, null, emphasis: false, 560f, TextAlign.Left, shadow: false, 11),
			new TextElement(() => L("고가 품목만 사용 · 가격 = 추천가 × 배율 ÷ 500 · 거래소 가격이 계산보다 비싸거나 매물이 모자라면 멈춤 · 다 넣은 뒤에만 출발"), color, emphasis: false, 560f, TextAlign.Left, shadow: false, 11)
		}, 6f);
		_win = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.guild", L("길드 납품"), new WindowRect((float)_s.Framework.ScreenWidth - 620f, 160f, 600f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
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
