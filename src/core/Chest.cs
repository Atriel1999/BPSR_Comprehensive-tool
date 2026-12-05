using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

internal sealed partial class Chest : IDisposable
{
	private sealed class Box
	{
		public long Uid;

		public int Cfg;

		public float X;

		public float Y;

		public float Z;

		// 바람의 장벽 오브젝트(SceneObject Id 54001)가 2m 안에 있는 상자
		public bool Wall;

		public long Uuid => Uid * 65536 + 1024;
	}

	private readonly IPluginServices _s;

	private readonly Func<string, string> L;

	private IWindowControl? _win;

	private string StatsFile => (_charId == "0") ? (Pfx + "_stats.txt") : (Pfx + "_stats_" + _charId + ".txt");

	private string _statsChar = "";

	// Reload stats when the character becomes known or changes.
	private void EnsureStatsChar()
	{
		if (_charId != "0" && _statsChar != _charId)
		{
			_statsChar = _charId;
			foreach (string k in new List<string>(_st.Keys))
			{
				_st[k] = 0L;
			}
			LoadStats();
		}
	}

	private const long GapMs = 1000L;

	private const long NavFailWaitMs = 1500L;

	private const long ArriveWaitMs = 4000L;

	private const long OpenWaitMs = 6000L;

	private const long NavMaxMs = 240000L;

	private List<Box> _list = new List<Box>();

	private int _idx = -1;

	private int _scene;

	private int _navTry;

	private int _openTry;

	private string _state = "";

	private long _t0;

	private long _openAt;

	private long _gapUntil;

	private string _stopReason = "";

	private readonly Random _rnd = new Random();

	private readonly Dictionary<string, long> _st = new Dictionary<string, long>
	{
		["common"] = 0L,
		["epic"] = 0L,
		["lux"] = 0L,
		["other"] = 0L,
		["rose"] = 0L,
		["luno"] = 0L,
		["nopath"] = 0L,
		["skip"] = 0L,
		["fail"] = 0L
	};

	private readonly Func<(bool ok, float x, float y, float z)> _myPos;

	private readonly HashSet<long> _tried = new HashSet<long>();

	private readonly HashSet<long> _black = new HashSet<long>();

	private Box? _box;

	private bool _remoteOn = true; // default on (user request 12-03)

	private const float RemoteMaxM = 5f;

	private const float AbsentM = 40f;

	private const long AbsentMs = 2000L;

	private long _absentSince;

	private const long StuckMs = 10000L;

	private long _moveAt;

	private float _mvX;

	private float _mvY;

	private float _mvZ;

	private bool _mvHas;

	private bool _remoteTried;

	private static Harmony? _harmony;

	private static volatile bool _forceRange;

	private static bool _patched;

	private string _last = "";

	private string _charId = "0";

	private readonly HashSet<long> _done = new HashSet<long>();

	// 바람의 장벽 처리 (안내 16003000): 내리기(G) → 상자 쪽으로 걸으며 환영 돌진(E) → F 버튼 뜨면 열기
	private const string WallTip = "16003000";

	private const string RideNoSpaceTip = "1000905";

	// 1000905가 뜨면 상자에 가장 가까운 해금 포탈로 순간이동(서버 요청 map_vm.AsyncUserTp, 상자당 1번) → 다시 길안내
	private const long TpMaxMs = 15000L;

	private const long TpSettleMs = 3000L;

	private bool _tpTried;

	private long _tpOkAt;

	private string _tpName = "";

	private const long WallDismountMs = 1500L;

	// 내린 뒤 바로 누르면 내리는 동작 중이라 씹힘 (3.4.6 실측) → 2초 뒤
	private const long WallDashDelayMs = 2000L;

	// 3.4.13: E를 최대 5번(3초 간격), E 뒤 0.7초 동안 멈춰 서서 2.5m 이상 움직였으면 대시가 먹힌 것으로 봄 (쿨타임은 Lua로 못 읽음)
	private const long WallMaxMs = 20000L;

	private const int WallEMax = 5;

	private const long WallEGapMs = 3000L;

	private const long WallECheckMs = 700L;

	private const double WallDashMoved = 2.5;

	private int _wallE;

	private long _wallEAt;

	private bool _wallECheck;

	private float _wallEX;

	private float _wallEZ;

	private bool _wallTried;

	private int _wallStep;

	private long _wallT;

	private bool _wallDashed;

	private int _wallG;

	private long _wallGAt;

	private string WallFile => Pfx + "_wall_" + _scene + ".txt";

	private const string HelperLua = "\nlocal function S(v) local ok, s = pcall(tostring, v); return ok and s or ('<' .. type(v) .. '>') end\nrawset(_G, '__tk_ch_list', function(kind)\n  local ok, e = pcall(function()\n    local sid = Z.StageMgr.GetCurrentSceneId()\n    local CT, bc = Z.TableMgr.GetTable('CollectionTableMgr'), {}\n    local function book(id) if bc[id] == nil then local b = false; pcall(function() local t = CT.GetRow(id).InteractionTemplate[1]; b = (t[2] == 1006) end); bc[id] = b end return bc[id] end\n    local function chest(id) return (id >= 52001 and id <= 52018) or (id >= 120101 and id <= 120203) or (id >= 130001 and id <= 130007) or id == 40001 end\n    local out = {}\n    for _, row in pairs(Z.TableMgr.GetTable('CollectionEntityTableMgr').GetDatas()) do\n      local id, uid, p = row.Id, row.UId, row.Position\n      if type(id) == 'number' and ((kind == 'book' and book(id)) or (kind ~= 'book' and chest(id))) and uid and p then\n        out[#out + 1] = string.format('%d,%d,%.3f,%.3f,%.3f', uid, id, p[1] or 0, p[2] or 0, p[3] or 0)\n      end\n    end\n    local cid = 0; pcall(function() cid = Z.ContainerMgr.CharSerialize.charId end)\n    rawset(_G, '__tk_ch_out', S(sid) .. '#' .. S(cid) .. '|' .. table.concat(out, ';'))\n  end)\n  if not ok then rawset(_G, '__tk_ch_out', 'err ' .. S(e)) end\nend)\nrawset(_G, '__tk_ch_hook', function(on)\n  local st = rawget(_G, '__tk_ch_orig')\n  if st then for _, o in ipairs(st) do o[1][o[2]] = o[3] end rawset(_G, '__tk_ch_orig', nil) end\n  if not on then return end\n  local orig = {}\n  local tips = package.loaded['ui.view_model.all_tips_vm']\n  for _, fn in ipairs({ 'ShowTips', 'ShowTipsLang' }) do\n    if tips and type(tips[fn]) == 'function' then\n      local f = tips[fn]; orig[#orig + 1] = { tips, fn, f }\n      tips[fn] = function(...) local a = { ... }; rawset(_G, '__tk_ch_tip', S(a[1])); return f(...) end\n    end\n  end\n  local ivm = package.loaded['ui.view_model.interaction_vm']\n  if ivm and type(ivm.DoInteractionActionBack) == 'function' then\n    local f = ivm.DoInteractionActionBack; orig[#orig + 1] = { ivm, 'DoInteractionActionBack', f }\n    ivm.DoInteractionActionBack = function(ok, uuid, ...) rawset(_G, '__tk_ch_res', S(uuid) .. ':' .. S(ok)); return f(ok, uuid, ...) end\n  end\n  local ntf = package.loaded['zservice.world_ntf_impl']\n  if ntf and type(ntf.NotifyShowItems) == 'function' then\n    local f = ntf.NotifyShowItems; orig[#orig + 1] = { ntf, 'NotifyShowItems', f }\n    ntf.NotifyShowItems = function(...)\n      local a = { ... }\n      pcall(function()\n        local d = a[3]\n        if rawget(_G, '__tk_ch_count') and d and d.type == 4 and type(d.items) == 'table' then\n          local r, l = rawget(_G, '__tk_ch_rose') or 0, rawget(_G, '__tk_ch_luno') or 0\n          for _, it in pairs(d.items) do\n            if type(it) == 'table' then\n              if it.configId == 10005 then r = r + (it.count or 0) elseif it.configId == 10008 then l = l + (it.count or 0) end\n            end\n          end\n          rawset(_G, '__tk_ch_rose', r) rawset(_G, '__tk_ch_luno', l)\n        end\n      end)\n      return f(...)\n    end\n  end\n  rawset(_G, '__tk_ch_orig', orig)\nend)\nrawset(_G, '__tk_ch_go', function(sid, x, y, z)\n  rawset(_G, '__tk_ch_tip', '')\n  local ok, e = pcall(function()\n    local info = Panda.ZGame.GoalPosInfo.New(E.GoalGuideSource.PositionShare, sid, -1, Z.GoalPosType.Position, Vector3.New(x, y, z))\n    local vm = Z.VMMgr.GetVM('path_finding')\n    local r = vm:StartPathFindingByGoalPosInfo(info)\n    rawset(_G, '__tk_ch_out', r and 'ok' or 'no')\n  end)\n  if not ok then rawset(_G, '__tk_ch_out', 'err ' .. S(e)) end\nend)\nrawset(_G, '__tk_ch_poll', function(uuid, tmpl)\n  local sid, pf, idx, ex = 0, false, 0, false\n  pcall(function() sid = Z.StageMgr.GetCurrentSceneId() end)\n  pcall(function() pf = Z.ZPathFindingMgr.IsPathFinding and true or false end)\n  pcall(function()\n    for i, d in ipairs(Z.DataMgr.Get('interaction_data'):GetData()) do\n      if d.templateId_ == (tmpl or 1001) and d.uuid_ == uuid then idx = i break end\n    end\n  end)\n  pcall(function() ex = Z.EntityMgr:GetEntity(uuid) ~= nil end)\n  rawset(_G, '__tk_ch_out', string.format('%s|%s|%d|%s|%s|%s|%s|%s', S(sid), S(pf), idx,\n    S(rawget(_G, '__tk_ch_tip') or ''), S(rawget(_G, '__tk_ch_res') or ''), S(rawget(_G, '__tk_ch_rose') or 0), S(rawget(_G, '__tk_ch_luno') or 0), S(ex)))\nend)\nrawset(_G, '__tk_ch_open', function(idx)\n  rawset(_G, '__tk_ch_res', '') rawset(_G, '__tk_ch_rose', 0) rawset(_G, '__tk_ch_luno', 0) rawset(_G, '__tk_ch_count', true)\n  local ok, e = pcall(function() Z.VMMgr.GetVM('interaction').OnPointClickListener(idx) end)\n  rawset(_G, '__tk_ch_out', ok and 'ok' or ('err ' .. S(e)))\nend)\nrawset(_G, '__tk_ch_begincount', function() rawset(_G, '__tk_ch_res', '') rawset(_G, '__tk_ch_rose', 0) rawset(_G, '__tk_ch_luno', 0) rawset(_G, '__tk_ch_count', true) rawset(_G, '__tk_ch_tip', '') end)\nrawset(_G, '__tk_ch_endcount', function() rawset(_G, '__tk_ch_count', nil) end)\nrawset(_G, '__tk_ch_stopnav', function()\n  pcall(function() Z.ZPathFindingMgr:StopPathFinding(false) end)\nend)\nrawset(_G, '__tk_ch_riding', function()\n  local e = Z.EntityMgr.PlayerEnt\n  local id, isr, st, up, dn = 0, 'na', 'na', 'na', 'na'\n  pcall(function() id = e:GetLuaRidingId() or 0 end)\n  pcall(function() isr = S(e:IsRiding()) end)\n  if isr == 'na' then pcall(function() local v = e.IsRiding; if type(v) == 'boolean' then isr = S(v) end end) end\n  pcall(function() st = S(e:GetLuaRideStage()) end)\n  pcall(function() up = S(E.ERideStage.ERideUp); dn = S(E.ERideStage.ERideDown) end)\n  local on = (tonumber(id) or 0) > 0 or isr == 'true'\n  rawset(_G, '__tk_ch_out', (on and '1' or '0') .. '|id ' .. S(id) .. ' IsRiding ' .. isr .. ' stage ' .. st .. ' (up ' .. up .. ' down ' .. dn .. ')')\nend)\nrawset(_G, '__tk_ch_portals', function()\n  local ok, e = pcall(function()\n    local sid = Z.StageMgr.GetCurrentSceneId()\n    local sp = {}\n    for _, r in pairs(Z.TableMgr.GetTable('ScenePointInfoTableMgr').GetDatas()) do sp[r.UId] = r.Position end\n    local vm = Z.VMMgr.GetVM('map')\n    local o = {}\n    for _, r in pairs(Z.TableMgr.GetTable('TransferTableMgr').GetDatas()) do\n      if r.MapId == sid then\n        local p = sp[r.ScenePoint]\n        local un = false\n        pcall(function() un = vm.CheckTransferPointUnlock(r.Id) and true or false end)\n        if p and un then\n          local nm = (S(r.Name):gsub('[,;|]', ' '))\n          o[#o + 1] = string.format('%d,%.3f,%.3f,%.3f,%s', r.Id, p[1] or 0, p[2] or 0, p[3] or 0, nm)\n        end\n      end\n    end\n    rawset(_G, '__tk_ch_out', table.concat(o, ';'))\n  end)\n  if not ok then rawset(_G, '__tk_ch_out', 'err ' .. S(e)) end\nend)\nrawset(_G, '__tk_ch_tp', function(sid, id)\n  rawset(_G, '__tk_ch_tpres', 'busy')\n  local ok, e = pcall(function()\n    local vm = Z.VMMgr.GetVM('map')\n    local cs = Z.CancelSource.Rent()\n    vm.CheckTeleport(function()\n      Z.CoroUtil.create_coro_xpcall(function()\n        local ok2, r = pcall(function() return vm.AsyncUserTp(sid, id, cs:CreateToken()) end)\n        rawset(_G, '__tk_ch_tpres', ok2 and ('ok ' .. S(r)) or ('err ' .. S(r)))\n      end)()\n    end)\n  end)\n  rawset(_G, '__tk_ch_out', ok and 'ok' or ('err ' .. S(e)))\nend)\nrawset(_G, '__tk_ch_tpstate', function() rawset(_G, '__tk_ch_out', S(rawget(_G, '__tk_ch_tpres') or '')) end)\nrawset(_G, '__tk_ch_walls', function()\n  local ok, e = pcall(function()\n    local w = {}\n    for _, r in pairs(Z.TableMgr.GetTable('SceneObjectEntityGlobalTableMgr').GetDatas()) do\n      local p = r.Position\n      if r.Id == 54001 and type(p) == 'table' then w[#w + 1] = p end\n    end\n    local o = {}\n    for _, r in pairs(Z.TableMgr.GetTable('CollectionEntityTableMgr').GetDatas()) do\n      local p = r.Position\n      if type(p) == 'table' and r.UId then\n        for _, q in ipairs(w) do\n          local dx, dy, dz = (p[1] or 0) - (q[1] or 0), (p[2] or 0) - (q[2] or 0), (p[3] or 0) - (q[3] or 0)\n          if dx * dx + dy * dy + dz * dz <= 4 then o[#o + 1] = S(r.UId) break end\n        end\n      end\n    end\n    rawset(_G, '__tk_ch_out', table.concat(o, ','))\n  end)\n  if not ok then rawset(_G, '__tk_ch_out', 'err ' .. S(e)) end\nend)\nrawset(_G, '__tk_ch_dismount', function()\n  local tip = S(rawget(_G, '__tk_ch_tip') or '')\n  rawset(_G, '__tk_ch_tip', '')\n  local ok, r = pcall(function() return Z.VMMgr.GetVM('vehicle').StopRide() end)\n  rawset(_G, '__tk_ch_out', (ok and ('ok ' .. S(r)) or ('err ' .. S(r))) .. ', tip ' .. (tip == '' and '-' or tip))\nend)";

	private bool Running
	{
		get
		{
			if (_state != "")
			{
				return _state != "confirm";
			}
			return false;
		}
	}

	private long Opened => _st["common"] + _st["epic"] + _st["lux"] + _st["other"];

	private string DoneFile => Pfx + "_done_" + _charId + "_" + _scene + ".txt";

	private string BlackFile => Pfx + "_black_" + _scene + ".txt";

	private double DistTo(Box b)
	{
		var (flag, num, num2, num3) = _myPos();
		if (!flag)
		{
			return -1.0;
		}
		return Math.Sqrt((b.X - num) * (b.X - num) + (b.Y - num2) * (b.Y - num2) + (b.Z - num3) * (b.Z - num3));
	}

	private double HDistTo(Box b)
	{
		var (flag, num, _, num2) = _myPos();
		if (!flag)
		{
			return -1.0;
		}
		return Math.Sqrt((b.X - num) * (b.X - num) + (b.Z - num2) * (b.Z - num2));
	}

	private static bool RangePrefix(ref bool __result)
	{
		if (!_forceRange)
		{
			return true;
		}
		__result = true;
		return false;
	}

	private string RemoteOpen(long uuid)
	{
		try
		{
			Type type = StellarInterop.FindType("Panda.ZGame.ZInteractionMgr") ?? throw new Exception("ZInteractionMgr 없음");
			object obj = type.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy)?.GetValue(null) ?? throw new Exception("Instance 없음");
			if (!_patched)
			{
				MethodInfo original = (StellarInterop.FindType("Panda.ZGame.InteractionCheck") ?? throw new Exception("InteractionCheck 없음")).GetMethod("checkRange", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new Exception("checkRange 없음");
				if (_harmony == null)
				{
					_harmony = new Harmony("stellar.toolkit.chest");
				}
				_harmony.Patch(original, new HarmonyMethod(typeof(Chest).GetMethod("RangePrefix", BindingFlags.Static | BindingFlags.NonPublic)));
				_patched = true;
			}
			type.GetMethod("AddInteractionUI", BindingFlags.Instance | BindingFlags.Public).Invoke(obj, new object[3] { uuid, Tmpl, -1 });
			_forceRange = true;
			try
			{
				type.GetMethod("BeginInteraction", BindingFlags.Instance | BindingFlags.Public).Invoke(obj, new object[4] { uuid, Tmpl, Tmpl, -1 });
			}
			finally
			{
				_forceRange = false;
			}
			return "ok";
		}
		catch (Exception ex)
		{
			_forceRange = false;
			return "err " + (ex.InnerException ?? ex).Message;
		}
	}

	// 3.6.1: the same collector also runs for books (reading, interaction template 1006) in its own window.
	private readonly bool _book;

	private string Pfx => _book ? "book" : "chest";

	private int Tmpl => _book ? 1006 : 1001;

	private string ListCall => _book ? "__tk_ch_list('book')" : "__tk_ch_list()";

	private static readonly List<Chest> _all = new List<Chest>();

	// Both windows share the same Lua hooks, so only one may collect or track at a time.
	private bool OtherBusy
	{
		get
		{
			foreach (Chest c in _all)
			{
				if (c != this && (c.Running || c._trkOn))
				{
					return true;
				}
			}
			return false;
		}
	}

	private static string BookText(string ko)
	{
		return ko.Replace("이미 연 상자", "이미 읽은 책").Replace("상자를", "책을").Replace("상자가", "책이").Replace("상자는", "책은").Replace("상자와", "책과").Replace("상자로", "책으로").Replace("상자", "책");
	}

	public Chest(IPluginServices s, Func<string, string> l, Func<(bool, float, float, float)> myPos, bool book = false)
	{
		_s = s;
		_book = book;
		L = book ? ((string k) => l(BookText(k))) : l;
		_myPos = myPos;
		_all.Add(this);
	}

	public void Init()
	{
		LoadStats();
		LoadMaps();
		Build();
	}

	public void Open()
	{
		try
		{
			LocalizeMapNames();
			_win?.SetVisible(visible: true);
			_win?.BringToFront();
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		_all.Remove(this);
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
			return F("열기 성공 {0}개", Opened);
		}
		return F("진행 중 {0}개째", _tried.Count);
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

	private static string N0(double v)
	{
		return v.ToString("#,0", CultureInfo.InvariantCulture);
	}

	private static string D(double v)
	{
		return v.ToString("0.###", CultureInfo.InvariantCulture);
	}

	private static string Grade(int cfg)
	{
		switch (cfg)
		{
		case 52001:
		case 52006:
		case 52016:
			return "common";
		case 52002:
		case 52007:
		case 52017:
			return "epic";
		case 52003:
		case 52008:
		case 52011:
		case 52012:
		case 52013:
		case 52014:
		case 52018:
			return "lux";
		default:
			return "other";
		}
	}

	private string GradeName(int cfg)
	{
		return Grade(cfg) switch
		{
			"common" => L("일반"), 
			"epic" => L("고급"), 
			"lux" => L("호화"), 
			_ => L("기타"), 
		};
	}

	private string BoxText(Box b)
	{
		return _book ? F("책 (번호 {0})", b.Uid) : F("{0} 상자 (번호 {1})", GradeName(b.Cfg), b.Uid);
	}

	private void Event(string s)
	{
		_last = s;
		try
		{
			string name = Pfx + "_log_" + DateTime.Now.ToString("yyyyMMdd") + ".txt";
			byte[] array = _s.Data.Read(name);
			string s2 = DateTime.Now.ToString("HH:mm:ss ") + s + "\n";
			byte[] bytes = Encoding.UTF8.GetBytes(s2);
			if (array == null)
			{
				_s.Data.Write(name, bytes);
				return;
			}
			byte[] array2 = new byte[array.Length + bytes.Length];
			Buffer.BlockCopy(array, 0, array2, 0, array.Length);
			Buffer.BlockCopy(bytes, 0, array2, array.Length, bytes.Length);
			_s.Data.Write(name, array2);
		}
		catch
		{
		}
	}

	private void LoadDone()
	{
		_done.Clear();
		try
		{
			byte[] array = _s.Data.Read(DoneFile);
			if (array == null)
			{
				return;
			}
			string[] array2 = Encoding.UTF8.GetString(array).Split('\n');
			for (int i = 0; i < array2.Length; i++)
			{
				if (long.TryParse(array2[i].Trim(), out var result))
				{
					_done.Add(result);
				}
			}
		}
		catch
		{
		}
	}

	private void AddDone(long uid)
	{
		if (!_done.Add(uid))
		{
			return;
		}
		try
		{
			StringBuilder stringBuilder = new StringBuilder();
			foreach (long item in _done)
			{
				stringBuilder.Append(item).Append('\n');
			}
			_s.Data.Write(DoneFile, Encoding.UTF8.GetBytes(stringBuilder.ToString()));
		}
		catch
		{
		}
	}

	private void LoadBlack()
	{
		_black.Clear();
		if (_bundledBlack.TryGetValue(_scene, out var bundled))
		{
			_black.UnionWith(bundled);
		}
		try
		{
			byte[] array = _s.Data.Read(BlackFile);
			if (array == null)
			{
				return;
			}
			string[] array2 = Encoding.UTF8.GetString(array).Split('\n');
			for (int i = 0; i < array2.Length; i++)
			{
				if (long.TryParse(array2[i].Trim(), out var result))
				{
					_black.Add(result);
				}
			}
		}
		catch
		{
		}
	}

	private void AddBlack(long uid)
	{
		if (!_black.Add(uid))
		{
			return;
		}
		try
		{
			StringBuilder stringBuilder = new StringBuilder();
			foreach (long item in _black)
			{
				stringBuilder.Append(item).Append('\n');
			}
			_s.Data.Write(BlackFile, Encoding.UTF8.GetBytes(stringBuilder.ToString()));
		}
		catch
		{
		}
	}

	// 장벽 뒤 상자: 나중에 직접 열 수 있게 번호·종류·좌표·이유를 한 줄씩 쌓음
	private void AddWall(Box b, string why)
	{
		try
		{
			string text = Encoding.UTF8.GetString(_s.Data.Read(WallFile) ?? Array.Empty<byte>());
			string key = b.Uid.ToString(CultureInfo.InvariantCulture) + "\t";
			if (text.StartsWith(key) || text.Contains("\n" + key))
			{
				return;
			}
			text += string.Format(CultureInfo.InvariantCulture, "{0}\t{1}\t{2},{3},{4}\t{5}\n", b.Uid, GradeName(b.Cfg), D(b.X), D(b.Y), D(b.Z), why);
			_s.Data.Write(WallFile, Encoding.UTF8.GetBytes(text));
		}
		catch
		{
		}
	}

	// 3.4.15: GetLuaRidingId만으로는 탄 상태를 놓침(사용자 실측) → GetLuaRidingId>0 또는 IsRiding()==true면 탄 것. 단계(GetLuaRideStage)는 로그용
	private string _rideRaw = "";

	private long _wallOffAt;

	private int RidingId()
	{
		string text = Call("__tk_ch_riding()");
		int num = text.IndexOf('|');
		_rideRaw = (num >= 0) ? text.Substring(num + 1) : text;
		return (num > 0 && text.Substring(0, num) == "1") ? 1 : 0;
	}

	private void StartWall(Box box, long now)
	{
		_wallTried = true;
		Call("__tk_ch_stopnav()");
		if (!Mover.Install(_s))
		{
			_st["skip"]++;
			SaveStats();
			AddWall(box, L("이동 기능 없음"));
			Event(F("{0}: 바람의 장벽 안내 → 이동 기능을 못 켜서 → 장벽 목록에 적고 다음", BoxText(box)));
			NextBox(1000L);
			return;
		}
		_state = "wall";
		_wallT = now;
		_wallDashed = false;
		_wallE = 0;
		_wallAbsent = 0L;
		_wallEAt = 0L;
		_wallECheck = false;
		int num = RidingId();
		_wallG = 0;
		_wallGAt = 0L;
		_wallOffAt = 0L;
		_wallStep = 0;
		string res = "";
		if (num > 0)
		{
			res = Dismount();
			_wallG = 1;
			_wallGAt = now;
		}
		Event(F("{0}: 바람의 장벽 안내 → {1}환영 돌진 시도 (거리 {2}m, 탈것 {3}{4})", BoxText(box), (num > 0) ? L("내려서 ") : "", N0(DistTo(box)), _rideRaw, (res != "") ? (" · StopRide " + res) : ""));
	}

	// 3.4.14: 장벽 처리 중 상자 엔티티가 2초 이상 없으면 이미 연 상자로 기억 (표의 54001은 고정 배치라 열린 상자도 장벽 상자로 잡힘)
	private long _wallAbsent;

	private void WallTick(Box box, long now, int fIdx, bool exists)
	{
		if (exists)
		{
			_wallAbsent = 0L;
		}
		else if (_wallAbsent == 0L)
		{
			_wallAbsent = now;
		}
		else if (now - _wallAbsent >= 2000)
		{
			Mover.Stop();
			AddDone(box.Uid);
			Event(F("{0}: 장벽 처리 중 상자가 없음(이미 연 상자, 거리 {1}m) → 기억하고 다음", BoxText(box), N0(DistTo(box))));
			NextBox(1000L);
			return;
		}
		if (_wallStep == 0)
		{
			// 내린 게 확인될 때까지 0.8초마다 다시 내리기 (횟수 제한 없음, 사용자 지정). StopRide() + 창이 앞이면 짝수 번째에 G 키도
			// 내린 상태가 1초 동안 유지돼야 확인
			if (RidingId() <= 0)
			{
				if (_wallOffAt == 0L)
				{
					_wallOffAt = now;
				}
				else if (now - _wallOffAt >= 1000)
				{
					_wallStep = 1;
					_wallT = now;
					Event(F("{0}: 내리기 확인 ({1}번 시도, 1초 유지, 탈것 {2})", BoxText(box), _wallG, _rideRaw));
				}
			}
			else
			{
				_wallOffAt = 0L;
			}
			if (_wallStep == 0 && _wallOffAt == 0L && now - _wallGAt >= 800)
			{
				string res = Dismount();
				_wallG++;
				_wallGAt = now;
				bool g = false;
				if (_wallG % 2 == 0 && Keys.GameFocused())
				{
					Keys.Tap(Keys.VK_G, Keys.SC_G);
					g = true;
				}
				if (_wallG <= 3 || _wallG % 10 == 0)
				{
					Event(F("{0}: 내리기 {1}번째 시도 (탈것 {2} · StopRide {3}{4})", BoxText(box), _wallG, _rideRaw, res, g ? L(", G 키도 보냄") : ""));
				}
			}
			return;
		}
		// 장벽 처리 내내 탈것 감시: 다시 탔으면 멈추고 내리기 단계로
		int ride = RidingId();
		if (ride > 0)
		{
			Mover.Stop();
			_wallStep = 0;
			_wallGAt = 0L;
			_wallOffAt = 0L;
			_wallECheck = false;
			Event(F("{0}: 다시 탄 상태 발견 (탈것 {1}) → 멈추고 내리기", BoxText(box), _rideRaw));
			return;
		}
		if (fIdx > 0)
		{
			Mover.Stop();
			Event(F("{0}: 장벽 너머 F 버튼 보임 → 열기 (E {1}번)", BoxText(box), _wallE));
			_state = "wait";
			_openAt = now + 300;
			return;
		}
		// 3.4.16: 장벽 처리를 다 해도 안 되면(E 5번 다 안 먹히고 3초 더 / 20초 초과) 마지막으로 원거리 열기 (장벽 상자는 7m까지, 사용자 지정)
		bool giveUp = now - _wallT > WallMaxMs || (!_wallDashed && _wallE >= WallEMax && !_wallECheck && now - _wallEAt >= WallEGapMs);
		if (giveUp)
		{
			Mover.Stop();
			if (TryRemote(box, now, 7.0))
			{
				Event(F("{0}: 장벽을 못 넘음 (E {1}번, 대시 {2}) → 마지막으로 원거리 열기", BoxText(box), _wallE, _wallDashed ? L("됨") : L("안 됨")));
				return;
			}
		}
		if (now - _wallT > WallMaxMs || giveUp)
		{
			Mover.Stop();
			_st["skip"]++;
			SaveStats();
			AddWall(box, F("F 버튼 없음 (E {0}번, 대시 {1})", _wallE, _wallDashed ? "됨" : "안 됨"));
			Event(F("{0}: 장벽을 못 넘음 (E {1}번, 대시 {2}, 거리 {3}m, 원거리 열기 못 함) → 장벽 목록에 적고 다음", BoxText(box), _wallE, _wallDashed ? L("됨") : L("안 됨"), N0(DistTo(box))));
			NextBox(1000L);
			return;
		}
		var (ok, x, _, z) = _myPos();
		if (_wallECheck)
		{
			// E 뒤에는 걷지 않고 서서 이동 거리로 대시 여부 판단
			Mover.Stop();
			if (now - _wallEAt < WallECheckMs)
			{
				return;
			}
			_wallECheck = false;
			double moved = ok ? Math.Sqrt((x - _wallEX) * (x - _wallEX) + (z - _wallEZ) * (z - _wallEZ)) : 0.0;
			if (moved >= WallDashMoved)
			{
				_wallDashed = true;
			}
			Event(F("{0}: E {1}번째 결과: {2}m 이동 → {3}", BoxText(box), _wallE, moved.ToString("0.0", CultureInfo.InvariantCulture), (moved >= WallDashMoved) ? L("대시 먹힘") : ((_wallE < WallEMax) ? L("안 먹힘, 3초 뒤 다시") : L("안 먹힘, 더 안 누름"))));
		}
		if (ok && HDistTo(box) > 1.0)
		{
			Mover.Drive(box.X - x, box.Z - z, 1f);
		}
		else
		{
			Mover.Stop();
		}
		if (!_wallDashed && _wallE < WallEMax && now - _wallT >= WallDashDelayMs && (_wallE == 0 || now - _wallEAt >= WallEGapMs))
		{
			_wallE++;
			_wallEAt = now;
			_wallECheck = true;
			_wallEX = x;
			_wallEZ = z;
			string how = Keys.TapAny(Keys.VK_E, Keys.SC_E);
			Event(F("{0}: 환영 돌진 E {1}번째 ({2})", BoxText(box), _wallE, (how == "key") ? L("키 입력") : ((how == "post") ? L("창 메시지, 창이 뒤에 있음") : L("보내기 실패"))));
		}
	}

	// 장벽 상자 정지 판단용 위치 기록 (nav·arrive 공통, 길안내 여부와 상관없이)
	private bool _wsHas;

	private float _wsX;

	private float _wsY;

	private float _wsZ;

	private long _wsAt;

	private const long WallStillMs = 3000L;

	private bool WallStill(long now)
	{
		var (ok, x, y, z) = _myPos();
		if (!ok)
		{
			return false;
		}
		if (!_wsHas || (x - _wsX) * (x - _wsX) + (y - _wsY) * (y - _wsY) + (z - _wsZ) * (z - _wsZ) > 1f)
		{
			_wsHas = true;
			_wsX = x;
			_wsY = y;
			_wsZ = z;
			_wsAt = now;
			return false;
		}
		return now - _wsAt >= WallStillMs;
	}

	// G 키와 같은 경로의 마지막 함수 (녹화: TakeRide → StartOrStopRide → StopRide). 서버 요청 아님(추정)
	private string Dismount()
	{
		return Call("__tk_ch_dismount()");
	}

	private bool StartTp(Box box, long now)
	{
		_tpTried = true;
		string text = Call("__tk_ch_portals()");
		if (text.StartsWith("err"))
		{
			Event(F("{0}: 포탈 목록을 못 읽음 ({1})", BoxText(box), text.Substring(3).Trim()));
			return false;
		}
		int num = 0;
		string name = "";
		double best = double.MaxValue;
		foreach (string item in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] array = item.Split(',');
			if (array.Length >= 5 && int.TryParse(array[0], out var id) && float.TryParse(array[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && float.TryParse(array[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && float.TryParse(array[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
			{
				double d = (x - box.X) * (x - box.X) + (y - box.Y) * (y - box.Y) + (z - box.Z) * (z - box.Z);
				if (d < best)
				{
					best = d;
					num = id;
					name = array[4];
				}
			}
		}
		if (num == 0)
		{
			Event(F("{0}: 해금된 포탈이 없음", BoxText(box)));
			return false;
		}
		string text2 = Call(string.Format(CultureInfo.InvariantCulture, "__tk_ch_tp({0},{1})", _scene, num));
		if (text2.StartsWith("err"))
		{
			Event(F("{0}: 순간이동 요청 오류 ({1})", BoxText(box), text2.Substring(3).Trim()));
			return false;
		}
		_tpName = name;
		_tpOkAt = 0L;
		_state = "tp";
		_t0 = now;
		Event(F("{0}: 탈것 소환 공간 부족 → 상자에서 가장 가까운 포탈 {1} ({2}, 상자까지 {3}m)로 순간이동", BoxText(box), num, name, N0(Math.Sqrt(best))));
		return true;
	}

	private void TpTick(Box box, long now, int scene)
	{
		if (_tpOkAt == 0L)
		{
			string text = Call("__tk_ch_tpstate()");
			if (text.StartsWith("ok"))
			{
				_tpOkAt = now;
				Event(F("{0}: 순간이동 응답 {1}", BoxText(box), text));
			}
			else if (text.StartsWith("err") || now - _t0 > TpMaxMs)
			{
				_st["skip"]++;
				SaveStats();
				Event(F("{0}: 순간이동 실패 ({1}) → 이번 실행만 건너뜀", BoxText(box), (text == "busy") ? L("응답 없음") : text));
				NextBox(1000L);
			}
			return;
		}
		if (now - _tpOkAt >= TpSettleMs && scene == _scene)
		{
			_navTry = 0;
			Event(F("{0}: {1} 도착 → 다시 길안내 (거리 {2}m)", BoxText(box), _tpName, N0(DistTo(box))));
			StartNav();
		}
		else if (now - _tpOkAt > TpMaxMs)
		{
			Stop(L("순간이동 뒤 맵이 바뀌어 멈췄어요"));
		}
	}

	private void ClearBlack()
	{
		_black.Clear();
		try
		{
			_s.Data.Delete(BlackFile);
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
		_s.Lua.DoString("rawset(_G,'__tk_ch_out','') if rawget(_G,'__tk_ch_poll') == nil then rawset(_G,'__tk_ch_out','nohelper') end");
		if ((_s.Lua.ReadGlobalString("__tk_ch_out") ?? "") == "nohelper")
		{
				_s.Lua.DoString(HelperLua);
		}
		_s.Lua.DoString("rawset(_G,'__tk_ch_out','') " + chunk);
		return _s.Lua.ReadGlobalString("__tk_ch_out") ?? "";
	}

	private void AskStart()
	{
		if (OtherBusy)
		{
			_stopReason = L("다른 수집 창(상자/책)이 돌고 있어요. 그쪽을 멈춘 뒤 시작하세요");
			return;
		}
		if (_state == "")
		{
			_tourPending = false;
			_state = "confirm";
			_stopReason = "";
		}
	}

	private void CancelStart()
	{
		if (_state == "confirm")
		{
			_state = "";
		}
	}

	private void Start()
	{
		if (_state != "confirm")
		{
			return;
		}
		_state = "";
		TrackOff(L("자동 수집을 시작해서 끔"));
		if (_tourPending)
		{
			_tourPending = false;
			StartTour();
			return;
		}
		Begin();
	}

	// Collect chests of the current map (split out of Start so the map tour can call it).
	private void Begin()
	{
		string text = Call(ListCall);
		if (text.StartsWith("err"))
		{
			_stopReason = L("상자 목록을 못 읽었어요: ") + text.Substring(3).Trim();
			return;
		}
		int num = text.IndexOf('|');
		if (num < 0)
		{
			_stopReason = L("상자 목록을 못 읽었어요");
			return;
		}
		string text2 = text.Substring(0, num);
		int num2 = text2.IndexOf('#');
		int.TryParse((num2 < 0) ? text2 : text2.Substring(0, num2), out _scene);
		_charId = ((num2 < 0) ? "0" : text2.Substring(num2 + 1).Trim());
		EnsureStatsChar();
		BookSync();
		_list = new List<Box>();
		string[] array = text.Substring(num + 1).Split(';', StringSplitOptions.RemoveEmptyEntries);
		for (int i = 0; i < array.Length; i++)
		{
			string[] array2 = array[i].Split(',');
			if (array2.Length >= 5)
			{
				Box box = new Box();
				if (long.TryParse(array2[0], out box.Uid) && int.TryParse(array2[1], out box.Cfg))
				{
					float.TryParse(array2[2], NumberStyles.Float, CultureInfo.InvariantCulture, out box.X);
					float.TryParse(array2[3], NumberStyles.Float, CultureInfo.InvariantCulture, out box.Y);
					float.TryParse(array2[4], NumberStyles.Float, CultureInfo.InvariantCulture, out box.Z);
					_list.Add(box);
				}
			}
		}
		_list.Sort((Box a, Box b) => a.Uid.CompareTo(b.Uid));
		if (_book)
		{
			// event books are tracking only (bottom of the window)
			_list.RemoveAll((Box b) => IsEventBook(b.Cfg));
		}
		if (_list.Count == 0)
		{
			_stopReason = L("이 맵에는 상자가 없어요");
			return;
		}
		int wallCount = 0;
		string walls = _book ? "" : Call("__tk_ch_walls()");
		if (!walls.StartsWith("err"))
		{
			HashSet<long> hashSet = new HashSet<long>();
			foreach (string item in walls.Split(',', StringSplitOptions.RemoveEmptyEntries))
			{
				if (long.TryParse(item, out var w))
				{
					hashSet.Add(w);
				}
			}
			foreach (Box item2 in _list)
			{
				item2.Wall = hashSet.Contains(item2.Uid);
				if (item2.Wall)
				{
					wallCount++;
				}
			}
		}
		else
		{
			Event(L("장벽 오브젝트 표를 못 읽음: ") + walls.Substring(3).Trim());
		}
		LoadBlack();
		LoadDone();
		_tried.Clear();
		Call("__tk_ch_hook(true)");
		Event(F("시작: 캐릭터 {3} · 맵 {0} · 상자 {1}개(장벽 상자 {5}개) · 이미 연 상자 {4}개·길안내 불가 {2}개 제외", _scene, _list.Count, _black.Count, _charId, _done.Count, wallCount));
		_idx = -1;
		NextBox(0L);
	}

	private void Stop(string why)
	{
		bool running = Running;
		if (_state == "wall")
		{
			Mover.Stop();
		}
		if (!_tourContinue)
		{
			_tourOn = false;
		}
		_state = "";
		if (running)
		{
			try
			{
				Call("__tk_ch_stopnav()");
			}
			catch
			{
			}
		}
		try
		{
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
			_stopReason = why;
			Event(L("멈춤: ") + why);
		}
	}

	private void NextBox(long gap)
	{
		_navTry = 0;
		_openTry = 0;
		_absentSince = 0L;
		_remoteTried = false;
		_mvHas = false;
		_wallTried = false;
		_tpTried = false;
		_wsHas = false;
		(bool, float, float, float) tuple = _myPos();
		bool item = tuple.Item1;
		float item2 = tuple.Item2;
		float item3 = tuple.Item3;
		float item4 = tuple.Item4;
		Box box = null;
		double num = double.MaxValue;
		foreach (Box item5 in _list)
		{
			if (!_tried.Contains(item5.Uid) && !_black.Contains(item5.Uid) && !_done.Contains(item5.Uid))
			{
				double num2 = (item ? ((item5.X - item2) * (item5.X - item2) + (item5.Y - item3) * (item5.Y - item3) + (item5.Z - item4) * (item5.Z - item4)) : ((float)item5.Uid));
				if (num2 < num)
				{
					num = num2;
					box = item5;
				}
			}
		}
		if (box == null)
		{
			string msg = F("이 맵의 상자를 모두 시도했어요 (이미 연 상자 {1}개·길안내 불가 {0}개 제외)", _black.Count, _done.Count);
			if (_tourOn)
			{
				TourMapDone(msg);
			}
			else
			{
				Stop(msg);
			}
		}
		else
		{
			_box = box;
			_tried.Add(box.Uid);
			_idx = _tried.Count - 1;
			_state = "gap";
			_gapUntil = Environment.TickCount64 + gap;
		}
	}

	private void StartNav()
	{
		Box box = _box;
		_navTry++;
		_wsHas = false;
		string text = Call(string.Format(CultureInfo.InvariantCulture, "__tk_ch_go({0},{1},{2},{3})", _scene, D(box.X), D(box.Y), D(box.Z)));
		if (text.StartsWith("err"))
		{
			Stop(L("길안내 시작 중 오류: ") + text.Substring(3).Trim());
			return;
		}
		_state = "nav";
		_t0 = Environment.TickCount64;
		if (text == "no")
		{
			_t0 -= 750L;
		}
	}

	public void Tick()
	{
		if (!Running)
		{
			if (_trkOn)
			{
				TrackTick(Environment.TickCount64);
			}
			return;
		}
		long tickCount = Environment.TickCount64;
		if (_state == "tourtp" || _state == "tourwait")
		{
			TourTick(tickCount);
			return;
		}
		if (_state == "gap")
		{
			if (tickCount >= _gapUntil)
			{
				StartNav();
			}
			return;
		}
		Box box = _box;
		string[] array = Call("__tk_ch_poll(" + box.Uuid.ToString(CultureInfo.InvariantCulture) + "," + Tmpl.ToString(CultureInfo.InvariantCulture) + ")").Split('|');
		if (array.Length < 8)
		{
			return;
		}
		int.TryParse(array[0], out var result);
		bool flag = array[1] == "true";
		int.TryParse(array[2], out var result2);
		string text = array[3];
		string text2 = array[4];
		double.TryParse(array[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var result3);
		double.TryParse(array[6], NumberStyles.Float, CultureInfo.InvariantCulture, out var result4);
		bool flag2 = array[7] == "true";
		if (_state == "tp")
		{
			TpTick(box, tickCount, result);
			return;
		}
		if (result != _scene)
		{
			Stop(L("맵이 바뀌어 멈췄어요"));
			return;
		}
		if ((_state == "nav" || _state == "arrive") && text == WallTip && !_wallTried && result2 <= 0 && flag2)
		{
			StartWall(box, tickCount);
			return;
		}
		if ((_state == "nav" || _state == "arrive") && box.Wall && !_wallTried && result2 <= 0 && flag2 && WallStill(tickCount))
		{
			// 장벽 상자 + 3초 동안 위치가 1m 이상 안 바뀜 (길안내가 장벽에 머리 박고 계속 도는 경우, 사용자 지정)
			Event(F("{0}: 장벽 상자에서 3초 동안 위치 변화 없음 (거리 {1}m, 상자 있음) → 장벽 처리", BoxText(box), N0(DistTo(box))));
			StartWall(box, tickCount);
			return;
		}
		switch (_state)
		{
		case "wall":
			WallTick(box, tickCount, result2, flag2);
			break;
		case "nav":
		{
			if (result2 > 0)
			{
				_state = "wait";
				_openAt = tickCount + 500 + _rnd.Next(1000);
				break;
			}
			double num = HDistTo(box);
			if (num >= 0.0 && num <= 40.0 && !flag2)
			{
				if (_absentSince == 0L)
				{
					_absentSince = tickCount;
				}
				else if (tickCount - _absentSince >= 2000)
				{
					Call("__tk_ch_stopnav()");
					AddDone(box.Uid);
					Event(F("{0}: {1}m 안에 상자가 없음(이미 연 상자) → 기억하고 다음", BoxText(box), N0(num)));
					NextBox(1000L);
					break;
				}
			}
			else
			{
				_absentSince = 0L;
			}
			// 1000905 = 탈것 소환 공간 부족 (보통 몹에게 맞고 넘어져 벽에 붙은 상태) → 길안내 불가 아님, 잠시 뒤 다시
			if (text == RideNoSpaceTip && tickCount - _t0 < 2000)
			{
				Call("__tk_ch_stopnav()");
				if (!_tpTried && StartTp(box, tickCount))
				{
					break;
				}
				if (_navTry < 3)
				{
					Event(F("{0}: 탈것 소환 공간 부족 (안내 {1}) → 3초 뒤 다시 길안내", BoxText(box), text));
					_state = "gap";
					_gapUntil = tickCount + 3000;
				}
				else
				{
					_st["skip"]++;
					SaveStats();
					Event(F("{0}: 탈것 소환 공간 부족이 계속됨 → 이번 실행만 건너뜀", BoxText(box)));
					NextBox(1000L);
				}
				break;
			}
			if (!flag && tickCount - _t0 >= 750 && text != "" && tickCount - _t0 < 2000)
			{
				_st["nopath"]++;
				SaveStats();
				AddBlack(box.Uid);
				Event(F("{0}: 길안내 불가 (안내 {1}) → 블랙리스트, 다음", BoxText(box), text));
				NextBox(1000L);
				break;
			}
			if (!flag && tickCount - _t0 > 1500)
			{
				_state = "arrive";
				_t0 = tickCount;
				break;
			}
			if (flag)
			{
				var (flag3, num2, num3, num4) = _myPos();
				if (flag3)
				{
					if (!_mvHas || (num2 - _mvX) * (num2 - _mvX) + (num3 - _mvY) * (num3 - _mvY) + (num4 - _mvZ) * (num4 - _mvZ) > 1f)
					{
						_mvHas = true;
						_mvX = num2;
						_mvY = num3;
						_mvZ = num4;
						_moveAt = tickCount;
					}
					else if (tickCount - _moveAt > 10000)
					{
						_mvHas = false;
						Call("__tk_ch_stopnav()");
						if (TryRemote(box, tickCount))
						{
							Event(F("{0}: 10초 동안 못 움직임(막힘) → 원거리 열기", BoxText(box)));
							break;
						}
						_st["skip"]++;
						SaveStats();
						Event(F("{0}: 10초 동안 못 움직임(막힘, 거리 {1}m) → 다음", BoxText(box), N0(DistTo(box))));
						NextBox(1000L);
						break;
					}
				}
			}
			if (tickCount - _t0 > 240000)
			{
				_st["skip"]++;
				SaveStats();
				Event(F("{0}: 4분 안에 도착 못 함 → 다음", BoxText(box)));
				Call("__tk_ch_stopnav()");
				NextBox(1000L);
			}
			break;
		}
		case "arrive":
			// 3.4.37: the absent check used to run only while navigating; a short hop to a nearby chest skipped it
			if (result2 <= 0 && !flag2)
			{
				if (_absentSince == 0L)
				{
					_absentSince = tickCount;
				}
				else if (tickCount - _absentSince >= 2000)
				{
					Call("__tk_ch_stopnav()");
					AddDone(box.Uid);
					Event(F("{0}: 도착했는데 상자가 없음(이미 연 상자, 거리 {1}m) → 기억하고 다음", BoxText(box), N0(DistTo(box))));
					NextBox(1000L);
				}
				break;
			}
			_absentSince = 0L;
			if (result2 > 0)
			{
				_state = "wait";
				_openAt = tickCount + 500 + _rnd.Next(1000);
			}
			else if (tickCount - _t0 >= 4000 && !TryRemote(box, tickCount))
			{
				if (_navTry < 2)
				{
					Event(F("{0}: 멈췄는데 F 버튼 없음 → 길안내 한 번 더", BoxText(box)));
					StartNav();
				}
				else
				{
					_st["skip"]++;
					SaveStats();
					Event(F("{0}: F 버튼 없음 (이미 열렸거나 닿지 않는 곳) → 다음", BoxText(box)));
					NextBox(1000L);
				}
			}
			break;
		case "wait":
		{
			if (tickCount < _openAt)
			{
				break;
			}
			if (result2 <= 0)
			{
				_state = "arrive";
				_t0 = tickCount;
				break;
			}
			Call("__tk_ch_stopnav()");
			string text3 = Call("__tk_ch_open(" + result2 + ")");
			if (text3.StartsWith("err"))
			{
				Stop(L("열기 중 오류: ") + text3.Substring(3).Trim());
				break;
			}
			_openTry++;
			_state = "open";
			_t0 = tickCount;
			break;
		}
		case "ropen":
			if (text2.StartsWith(box.Uuid.ToString(CultureInfo.InvariantCulture) + ":") && text2.EndsWith("true"))
			{
				_state = "open";
			}
			else if (tickCount - _t0 > 6000 || text2.StartsWith(box.Uuid.ToString(CultureInfo.InvariantCulture) + ":") || text == "4952")
			{
				Call("__tk_ch_endcount()");
				_st["fail"]++;
				SaveStats();
				if (!flag2)
				{
					AddDone(box.Uid);
				}
				Event(F("{0}: 원거리 열기 실패{1}{2} → 다음", BoxText(box), (text == "4952") ? L(" (너무 멀다고 거절)") : "", flag2 ? L(" · 상자 있음") : L(" · 상자 없음 → 이미 연 상자로 기억")));
				NextBox(1000L);
			}
			break;
		case "open":
		{
			string value = box.Uuid.ToString(CultureInfo.InvariantCulture) + ":";
			if (text2.StartsWith(value))
			{
				if (text2.EndsWith("true"))
				{
					if (tickCount - _t0 >= 800)
					{
						Call("__tk_ch_endcount()");
						_st[Grade(box.Cfg)]++;
						_st["rose"] += (long)result3;
						_st["luno"] += (long)result4;
						SaveStats();
						AddDone(box.Uid);
						Event(_book ? F("{0}: 읽기 성공", BoxText(box)) : F("{0}: 열기 성공 · 장미석 {1} · 루노 {2}", BoxText(box), N0(result3), N0(result4)));
						NextBox(1000L);
					}
				}
				else
				{
					Call("__tk_ch_endcount()");
					if (_openTry < 2)
					{
						Event(F("{0}: 열기 실패 → 한 번 더", BoxText(box)));
						_state = "arrive";
						_t0 = tickCount;
					}
					else if (!TryRemote(box, tickCount))
					{
						_st["fail"]++;
						SaveStats();
						Event(F("{0}: 열기 실패 → 다음", BoxText(box)));
						NextBox(1000L);
					}
				}
			}
			else if (tickCount - _t0 > 6000)
			{
				Call("__tk_ch_endcount()");
				if (_openTry < 2)
				{
					Event(F("{0}: 열기 응답 없음 → 한 번 더", BoxText(box)));
					_state = "arrive";
					_t0 = tickCount;
				}
				else if (!TryRemote(box, tickCount))
				{
					_st["fail"]++;
					SaveStats();
					Event(F("{0}: 열기 응답 없음 → 다음", BoxText(box)));
					NextBox(1000L);
				}
			}
			break;
		}
		}
	}

	private bool TryRemote(Box b, long now, double maxDist = 5.0)
	{
		if (!_remoteOn || _remoteTried)
		{
			return false;
		}
		double num = DistTo(b);
		if (num < 0.0 || num > maxDist)
		{
			return false;
		}
		_remoteTried = true;
		Call("__tk_ch_stopnav()");
		Call("__tk_ch_begincount()");
		string text = RemoteOpen(b.Uuid);
		if (text.StartsWith("err"))
		{
			Call("__tk_ch_endcount()");
			Event(F("{0}: 원거리 열기 오류 {1}", BoxText(b), text.Substring(3).Trim()));
			return false;
		}
		Event(F("{0}: F 로 못 열어서 원거리 열기 ({1}m)", BoxText(b), D(num)));
		_state = "ropen";
		_t0 = now;
		_openTry = 99;
		return true;
	}

	private void LoadStats()
	{
		try
		{
			byte[] array = _s.Data.Read(StatsFile) ?? ((_charId != "0") ? _s.Data.Read(Pfx + "_stats.txt") : null);
			if (array == null)
			{
				return;
			}
			string[] array2 = Encoding.UTF8.GetString(array).Split('\n');
			foreach (string text in array2)
			{
				int num = text.IndexOf('=');
				if (num > 0 && long.TryParse(text.Substring(num + 1).Trim(), out var result))
				{
					_st[text.Substring(0, num).Trim()] = result;
				}
			}
		}
		catch
		{
		}
	}

	private void SaveStats()
	{
		try
		{
			StringBuilder stringBuilder = new StringBuilder();
			foreach (KeyValuePair<string, long> item in _st)
			{
				stringBuilder.Append(item.Key).Append('=').Append(item.Value)
					.Append('\n');
			}
			_s.Data.Write(StatsFile, Encoding.UTF8.GetBytes(stringBuilder.ToString()));
		}
		catch
		{
		}
	}

	private void ResetStats()
	{
		foreach (string item in new List<string>(_st.Keys))
		{
			_st[item] = 0L;
		}
		SaveStats();
	}

	private string StateText()
	{
		string state = _state;
		if (state == null || state.Length != 0)
		{
			if (state == "confirm")
			{
				return _tourPending ? F("아직 시작 안 함 · 선택한 맵 {0}개를 순간이동하며 돌아요(서버 요청). [확인]을 누르면 시작", _sel.Count) : L("아직 시작 안 함 · 상자를 자동으로 열어요(서버 요청). [확인]을 누르면 시작");
			}
			if (state == "tourtp" || state == "tourwait")
			{
				return TourStateText();
			}
			if (_idx < 0 || _idx >= _list.Count)
			{
				return "";
			}
			Box box = _box;
			string text = _state switch
			{
				"gap" => L("다음 상자 준비 중"), 
				"nav" => L("길안내로 이동 중"), 
				"arrive" => L("멈춤 · F 버튼 기다리는 중"), 
				"wait" => L("F 버튼 뜸 · 곧 열기"), 
				"open" => L("여는 중 · 응답 기다림"), 
				"ropen" => L("원거리 열기 응답 기다림"), 
				_ => _state, 
			};
			return F("진행 중 {0}/{1} · {2} · {3}", _tried.Count, _list.Count - _black.Count + (_black.Contains(box.Uid) ? 1 : 0), BoxText(box), text);
		}
		if (!(_stopReason != ""))
		{
			return L("멈춤 · 아래 목록에서 맵을 고르고 [선택한 맵 돌기]를 누르면 확인 후 시작해요");
		}
		return L("멈춤 · ") + _stopReason;
	}

	private void Build()
	{
		Func<ColorRgba?> color = () => _s.Theme.Colors.TextMuted;
		List<HudElement> items = new List<HudElement>
		{
			new RowElement(new HudElement[4]
			{
				// 3.6.x: start only from the map list (pick the current map to collect just this map)
				new ButtonElement(() => F("선택한 맵 돌기 ({0}개)", _sel.Count), AskTour, () => _state == "" && _sel.Count > 0, null, null, 170f),
				new ButtonElement(() => L("확인"), Start, () => _state == "confirm", null, () => _state == "confirm", 80f),
				new ButtonElement(() => L("취소"), CancelStart, () => _state == "confirm", null, null, 80f),
				new ButtonElement(() => L("중지"), delegate
				{
					Stop(L("중지했어요"));
				}, () => Running, null, null, 80f)
			}, 8f, RowJustify.Left),
			new TextElement(StateText, null, Emphasis: false, 480f),
			new TextElement(() => _last, color, emphasis: false, 480f, TextAlign.Left, shadow: false, 11),
			new SeparatorElement(),
			new TextElement(() => _book ? F("읽기 성공 {0}개", Opened) : F("열기 성공 {0}개: 일반 {1} · 고급 {2} · 호화 {3} · 기타 {4}", Opened, _st["common"], _st["epic"], _st["lux"], _st["other"]), null, Emphasis: false, 480f),
			new TextElement(() => _book ? "" : F("얻은 장미석(귀속) {0} · 루노(귀속) {1}", N0(_st["rose"]), N0(_st["luno"])), null, Emphasis: false, 480f),
			new TextElement(() => F("길안내 불가 {0} · F 버튼 없음 {1} · 열기 실패 {2}", _st["nopath"], _st["skip"], _st["fail"]), color, Emphasis: false, 480f),
			new ButtonElement(() => (!_remoteOn) ? L("벽에 막히면 원거리 열기(5m 이내): 꺼짐") : L("벽에 막히면 원거리 열기(5m 이내): 켜짐"), delegate
			{
				_remoteOn = !_remoteOn;
			}, () => true, null, () => _remoteOn, 300f),
			new ButtonElement(() => L("기록 초기화"), ResetStats, () => !Running, null, null, 120f),
			new ButtonElement(() => L("길안내 불가 목록 비우기 (이 맵)"), ClearBlack, () => !Running && _scene != 0, null, null, 220f),
			new TextElement(() => L("지금 맵 상자를 가까운 순서로 게임 길안내 → F 버튼이 뜨면 열기. 길안내가 안 되는 상자는 맵별로 기억해서 다음부터 뺌. F 버튼이 안 뜨는 상자는 이번 실행에서만 건너뜀. 자세한 기록: plugindata 의 chest_log_날짜.txt. 맵을 바꾸면 멈춤. 장미석·루노는 상자를 연 직후 받은 보상 알림에서만 셈"), color, emphasis: false, 480f, TextAlign.Left, shadow: false, 11)
		};
		items.AddRange(TourElements(color));
		// No-path chest tracker at the very bottom (user request)
		items.Add(new SeparatorElement());
		items.Add(new ButtonElement(() => (_trkOn && !_trkEvent) ? L("길안내 불가 상자 추적: 켜짐") : L("길안내 불가 상자 추적: 꺼짐"), TrackToggle, () => _trkOn || !Running, null, () => _trkOn && !_trkEvent, 260f));
		items.Add(new TextElement(() => (_trkOn && _trkEvent) ? "" : TrackText(), null, Emphasis: false, 480f));
		if (_book)
		{
			// S4 event books, tracking only (user request)
			items.Add(new SeparatorElement());
			items.Add(new ButtonElement(() => (_trkOn && _trkEvent) ? L("이벤트 수집물 추적 (별과 불꽃의 밤): 켜짐") : L("이벤트 수집물 추적 (별과 불꽃의 밤): 꺼짐"), TrackToggleEvent, () => _trkOn || !Running, null, () => _trkOn && _trkEvent, 300f));
			items.Add(new TextElement(EventText, null, Emphasis: false, 480f));
		}
		HudElement root = new ColumnElement(items.ToArray(), 6f);
		_win = _s.Windows.Register(new WindowRegistration(new WindowSpec(_book ? "toolkit.book" : "toolkit.chest", L("상자 수집"), new WindowRect((float)_s.Framework.ScreenWidth - (_book ? 560f : 540f), _book ? 230f : 200f, 520f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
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
