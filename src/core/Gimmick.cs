using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

/// <summary>
/// Gimmick guide of the extreme dungeon helper (user design 12-30). Works only inside the three dungeons, nothing is read elsewhere.
///  Nabo (172x): numbered marks on the hidden footprints, for the party when I lead it, else on my screen only (gimmick.lua).
///  Wilda (661x): who swaps with whom so everybody ends with one colour, and on request the same line in the local chat (gimmick.lua).
///  Dragon Claw (123x): a gauge per living core from its appearance until the boss absorbs it (14 s), and the energy shield (value and 90 s).
/// </summary>
internal sealed class Gimmick : IDisposable
{
	private sealed class Core
	{
		public string Name = "";

		public long Born;

		public long GoneAt;

		public bool Absorbed;
	}

	// monster config ids (same in extreme 1234 and master 1235). The #1985 / #110468 of the dungeon log are entity numbers, not these.
	private const int BossId = 1399;

	private const int WindCore = 1398;

	private const int ThunderCore = 1397;

	// a living core is absorbed 14.0 s (+-0.1, 75 records) after it appeared; the boss heals 1.0 to 1.5 s later
	private const long AbsorbMs = 14000;

	private const long CureMs = 1000;

	private const long AfterMs = 1500;

	private const long ShieldMs = 90000;

	private static readonly string[] MarkWords = new string[3] { "xuhen_white_dianming", "xuhen_black_dianming", "xuhen_lock" };

	private static readonly ColorRgba Amber = new ColorRgba(1f, 0.72f, 0.2f, 0.9f);

	private static readonly ColorRgba Red = new ColorRgba(0.95f, 0.22f, 0.2f, 0.95f);

	private static readonly ColorRgba Blue = new ColorRgba(0.31f, 0.76f, 0.97f, 0.9f);

	private readonly IPluginServices _s;

	private readonly Func<string, string> L;

	private readonly Func<long> _dungeon;

	private readonly Action<List<Mob>> _scan;

	private IConfigSection? _cfg;

	private readonly List<IWindowControl> _wins = new List<IWindowControl>();

	private bool _luaReady;

	private long _tickAt;

	private string _mode = "";

	private readonly HashSet<string> _warned = new HashSet<string>();

	private readonly List<Mob> _mobs = new List<Mob>();

	private readonly Dictionary<long, Core> _cores = new Dictionary<long, Core>();

	private List<Core> _show = new List<Core>();

	private long _nextScan;

	private long _boss;

	private long _shield;

	private long _shieldMax;

	private long _shieldAt;

	private string _wilda = "";

	private long _marksAt;

	private string _how = "";

	public Gimmick(IPluginServices s, Func<string, string> l, Func<long> dungeon, Action<List<Mob>> scan)
	{
		_s = s;
		L = l;
		_dungeon = dungeon;
		_scan = scan;
	}

	private static long Now => Environment.TickCount64;

	private bool On(string key, bool def = true)
	{
		return _cfg?.Get(key, def) ?? def;
	}

	private void Set(string key, bool v)
	{
		try
		{
			_cfg?.Set(key, v);
			_cfg?.Save();
		}
		catch
		{
		}
	}

	// 1 = local chat, 2 = party chat, 3 = both
	private int ChatTo => (On("wilda_chat", def: false) ? 1 : 0) + (On("wilda_party", def: false) ? 2 : 0);

	public bool AnyOn => On("nabo") || On("wilda") || On("core") || On("shield");

	public void Init()
	{
		_cfg = _s.Config.GetSection("gimmick");
		float mid = _s.Framework.ScreenWidth / 2f;
		_wins.Add(Hud("toolkit.gimmick.core", L("거룡 코어 게이지"), mid - 160f, 230f, new ColumnElement(new HudElement[2]
		{
			new ConditionalElement(() => Editing || _show.Count > 0, CoreBar(0)),
			new ConditionalElement(() => Editing || _show.Count > 1, CoreBar(1))
		}, 4f), () => On("core") && (Editing || _show.Count > 0)));
		_wins.Add(Hud("toolkit.gimmick.shield", L("거룡 에너지 실드"), mid - 160f, 180f, new BarElement(ShieldPart, Blue, ShieldText)
		{
			Width = 320f,
			Height = 24f,
			LabelInside = true,
			LabelFontSize = 14,
			TrackColorFn = () => new ColorRgba(0f, 0f, 0f, 0.5f)
		}, () => On("shield") && (Editing || (_mode == "claw" && _shield > 0))));
		_wins.Add(Hud("toolkit.gimmick.wilda", L("윌다 흰검 정답"), mid - 160f, 290f, new TextElement(WildaText, () => new ColorRgba(1f, 0.92f, 0.45f, 1f), Emphasis: true, 420f, TextAlign.Left, Shadow: true, 22, 6, NoWrap: false)
		{
			Bold = true
		}, () => On("wilda") && (Editing || (_mode == "wilda" && _wilda.Length > 0))));
	}

	private bool Editing => _s.Windows.IsLayoutEditing;

	private IWindowControl Hud(string id, string title, float x, float y, HudElement root, Func<bool> show)
	{
		return _s.Windows.Register(new WindowRegistration(new WindowSpec(id, title, new WindowRect(x, y, 320f, 0f), WindowCategory.HUD, WindowPanelStyle.Borderless)
		{
			StartVisible = true,
			Draggable = true,
			EditModeDragOnly = true,
			AutoSizeWidth = true,
			// no tick for a second (loading, other screen): nothing old stays on the screen
			ShouldRender = () => _s.ClientState.Phase == GamePhase.World && (Editing || Now - _tickAt < 1000) && show()
		}, root));
	}

	// ------------------------------------------------------------------ Dragon Claw

	private HudElement CoreBar(int i)
	{
		return new BarElement(() => CorePart(i), Amber, () => CoreText(i))
		{
			Width = 320f,
			Height = 28f,
			LabelInside = true,
			LabelFontSize = 15,
			FillColorFn = () => (Left(i) <= CureMs) ? Red : Amber,
			TrackColorFn = () => (Left(i) <= CureMs) ? new ColorRgba(0.45f, 0.05f, 0.05f, 0.75f) : new ColorRgba(0f, 0f, 0f, 0.5f)
		};
	}

	private Core? At(int i)
	{
		List<Core> l = _show;
		return (i < l.Count) ? l[i] : null;
	}

	private long Left(int i)
	{
		Core? c = At(i);
		if (c == null)
		{
			return (i == 0) ? 9000 : 700; // sample while the layout is edited
		}
		return c.Absorbed ? 0 : Math.Max(0L, AbsorbMs - (Now - c.Born));
	}

	private float CorePart(int i)
	{
		return Math.Clamp(Left(i) / (float)AbsorbMs, 0f, 1f);
	}

	private string CoreText(int i)
	{
		Core? c = At(i);
		long left = Left(i);
		string name = c?.Name ?? L((i == 0) ? "바람의 코어" : "번개의 코어");
		string time = (c != null && c.Absorbed) ? L("흡수됨") : (left / 1000f).ToString("0.0", CultureInfo.InvariantCulture);
		return name + "  " + time + ((left <= CureMs) ? ("  " + L("치유 감소!")) : "");
	}

	private float ShieldPart()
	{
		return (_shield > 0 && _shieldMax > 0) ? Math.Clamp(_shield / (float)_shieldMax, 0f, 1f) : (Editing ? 0.6f : 0f);
	}

	private string ShieldText()
	{
		long sec = (_shield > 0) ? Math.Max(0L, ShieldMs - (Now - _shieldAt) + 999) / 1000 : 60;
		return L("에너지 실드") + "  " + ((int)MathF.Ceiling(ShieldPart() * 100f)).ToString(CultureInfo.InvariantCulture) + "%  " + string.Format(CultureInfo.InvariantCulture, L("{0}초"), sec);
	}

	private void ClawTick(long now)
	{
		if (now >= _nextScan)
		{
			// four times a second while the boss is near, else once a second
			_scan(_mobs);
			_boss = 0;
			HashSet<long> here = new HashSet<long>();
			foreach (Mob m in _mobs)
			{
				if (m.ConfigId == BossId && m.IsBoss)
				{
					_boss = m.Uuid;
				}
				if (m.ConfigId != WindCore && m.ConfigId != ThunderCore)
				{
					continue;
				}
				here.Add(m.Uuid);
				if (!_cores.TryGetValue(m.Uuid, out Core? c))
				{
					_cores[m.Uuid] = c = new Core
					{
						Born = now
					};
					Say("core " + m.ConfigId.ToString(CultureInfo.InvariantCulture) + " " + m.Name);
				}
				c.Name = L((m.ConfigId == WindCore) ? "바람의 코어" : "번개의 코어");
				if (!c.Absorbed)
				{
					c.GoneAt = 0;
				}
			}
			foreach (KeyValuePair<long, Core> p in _cores)
			{
				Core c = p.Value;
				// an absorbed core stays in the list for about 1 s more (seen 12-31), so the time decides
				if (c.GoneAt == 0 && (!here.Contains(p.Key) || now - c.Born >= AbsorbMs + 100))
				{
					c.GoneAt = now;
					c.Absorbed = now - c.Born >= AbsorbMs - 100;
					Say("core gone " + c.Name + " " + ((now - c.Born) / 1000f).ToString("0.0", CultureInfo.InvariantCulture) + " s" + (c.Absorbed ? " absorbed" : ""));
				}
			}
			foreach (long k in _cores.Where((KeyValuePair<long, Core> x) => x.Value.GoneAt > 0 && now - x.Value.GoneAt > 5000 && !here.Contains(x.Key)).Select((KeyValuePair<long, Core> x) => x.Key).ToList())
			{
				_cores.Remove(k);
			}
			_nextScan = now + ((_boss != 0 || _cores.Count > 0) ? 200 : 1000);
		}
		_show = _cores.Values.Where((Core c) => (c.GoneAt == 0) || (c.Absorbed && now - c.GoneAt < AfterMs)).OrderBy((Core c) => c.Born).ThenBy((Core c) => c.Name, StringComparer.Ordinal).Take(2).ToList();
		long shield = 0;
		if (_boss != 0)
		{
			EntityVitals v = _s.CombatLookup.GetVitals(new EntityId(_boss));
			shield = (v.IsKnown && !v.LeftAoi) ? v.Shield : 0;
		}
		if (shield > 0 && (_shield <= 0 || shield > _shieldMax))
		{
			if (_shield <= 0)
			{
				_shieldAt = now;
				_shieldMax = 0;
				Say("shield " + shield.ToString(CultureInfo.InvariantCulture));
			}
			_shieldMax = Math.Max(_shieldMax, shield);
		}
		_shield = shield;
	}

	// ------------------------------------------------------------------ Wilda, Nabo (gimmick.lua)

	private string WildaText()
	{
		if (_wilda.Length == 0)
		{
			return L("나") + " ↔ AAA\nBBB ↔ CCC"; // sample while the layout is edited
		}
		return (_wilda == "\u0002") ? L("완성") : _wilda.Replace("\u0001", L("나"));
	}

	private string[] Call(string code)
	{
		_s.Lua.DoString("rawset(_G,'__gg_out','') " + code);
		return (_s.Lua.ReadGlobalString("__gg_out") ?? "").Split('\t');
	}

	private bool LuaUp()
	{
		if (_luaReady)
		{
			return true;
		}
		if (!_s.Lua.Ready)
		{
			return false;
		}
		using Stream? st = typeof(Gimmick).Assembly.GetManifestResourceStream("gimmick.lua");
		if (st == null)
		{
			throw new Exception("gimmick.lua missing");
		}
		using StreamReader r = new StreamReader(st);
		_s.Lua.DoString(r.ReadToEnd());
		_luaReady = true;
		return true;
	}

	private void WildaTick(long now)
	{
		string fx = FxMarks.Read(MarkWords);
		if (fx.Length > 0)
		{
			_marksAt = now;
		}
		// a little longer than the marks: the chat part has to see that they are gone
		if (_marksAt == 0 || now - _marksAt > 8000 || !LuaUp())
		{
			_wilda = "";
			return;
		}
		string[] o = Call("__gg.wilda('" + fx.Replace('\\', '/').Replace('\'', ' ') + "'," + ChatTo.ToString(CultureInfo.InvariantCulture) + ")");
		if (o[0] != _wilda && o[0].Length > 0)
		{
			Say("wilda " + o[0].Replace('\n', '/').Replace("\u0001", "me").Replace("\u0002", "done"));
		}
		_wilda = o[0];
		if (o.Length > 1 && o[1].Length > 0)
		{
			WarnOnce("wilda lua: " + o[1]);
		}
		if (o.Length > 2 && o[2].Length > 0)
		{
			Say("wilda chat " + o[2]);
		}
	}

	private void NaboTick()
	{
		if (!LuaUp())
		{
			return;
		}
		string[] o = Call("__gg.nabo()");
		if (o[0] != _how)
		{
			_how = o[0];
			Say("nabo marks: " + ((_how.Length > 0) ? _how : "cleared"));
		}
		if (o.Length > 1 && o[1].Length > 0)
		{
			WarnOnce("nabo lua: " + o[1]);
		}
	}

	// ------------------------------------------------------------------ frame

	private static string ModeOf(long did)
	{
		return (did >= 1232 && did <= 1235) ? "claw" : ((did >= 1720 && did <= 1729) ? "nabo" : ((did >= 6610 && did <= 6619) ? "wilda" : ""));
	}

	public void Tick()
	{
		long now = Now;
		_tickAt = now;
		string mode = ModeOf(_dungeon());
		if ((mode == "nabo" && !On("nabo")) || (mode == "wilda" && !On("wilda") && ChatTo == 0) || (mode == "claw" && !On("core") && !On("shield")))
		{
			mode = "";
		}
		if (mode != _mode)
		{
			Leave();
			_mode = mode;
			if (mode.Length > 0)
			{
				Say("start " + mode);
			}
		}
		try
		{
			switch (mode)
			{
			case "claw":
				ClawTick(now);
				break;
			case "wilda":
				WildaTick(now);
				break;
			case "nabo":
				NaboTick();
				break;
			}
		}
		catch (Exception ex)
		{
			WarnOnce(mode + ": " + (ex.InnerException?.Message ?? ex.Message));
		}
	}

	private void Leave()
	{
		if (_luaReady && _s.Lua.Ready)
		{
			try
			{
				_s.Lua.DoString("__gg.wildaReset() __gg.naboReset()");
			}
			catch
			{
			}
		}
		FxMarks.Clear();
		_cores.Clear();
		_show = new List<Core>();
		_boss = _shield = _shieldMax = _nextScan = _marksAt = 0;
		_wilda = _how = "";
	}

	private void Say(string t)
	{
		try
		{
			_s.Log.Info("[Toolkit] gimmick: " + t);
		}
		catch
		{
		}
	}

	private void WarnOnce(string t)
	{
		if (_warned.Add(t))
		{
			_s.Log.Warning("[Toolkit] gimmick: " + t);
		}
	}

	public void Dispose()
	{
		Leave();
		foreach (IWindowControl w in _wins)
		{
			try
			{
				w.Remove();
			}
			catch
			{
			}
		}
		_wins.Clear();
	}

	// ------------------------------------------------------------------ the tab in the extreme dungeon helper window

	private HudElement Title(string t)
	{
		return new TextElement(() => L(t), null, Emphasis: true, 360f);
	}

	private HudElement Note(string t)
	{
		return new TextElement(() => L(t), () => _s.Theme.Colors.TextMuted, Emphasis: false, 360f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: false);
	}

	private HudElement Sw(string label, string key, bool def = true)
	{
		return new RowElement(new HudElement[2]
		{
			new ToggleElement(() => "", () => On(key, def), delegate(bool v)
			{
				Set(key, v);
			}),
			new TextElement(() => L(label))
		}, 8f, RowJustify.Left);
	}

	public HudElement Panel()
	{
		return new ColumnElement(new HudElement[16]
		{
			Title("미망・빛이 흐르는 들판"),
			Sw("숨은 발자국 위치에 번호 핑 찍기", "nabo"),
			Note("파티장이면 파티 전체에 보이고, 아니면 내 화면에만 보여요."),
			new SeparatorElement(),
			Title("황폐한 정원"),
			Sw("흰검 교환 정답 보기", "wilda"),
			Sw("정답을 로컬 채팅으로도 보내기", "wilda_chat", def: false),
			Sw("정답을 파티 채팅으로도 보내기", "wilda_party", def: false),
			Note("흰검이 뜨고 1초 뒤에 보내요. 다르게 교환하면 새 정답을 한 번 더 보내요."),
			new SeparatorElement(),
			Title("미망・거룡의 발톱"),
			Sw("코어 흡수 게이지 (등장부터 14초)", "core"),
			Sw("에너지 실드 게이지 (남은 양과 시간)", "shield"),
			Note("코어 흡수 1초 전에 빨간색으로 바뀌고 \"치유 감소!\"가 떠요."),
			new SeparatorElement(),
			Note("해당 던전에 들어가면 자동으로 켜져요. 게이지와 정답 위치는 스텔라 레이아웃 편집에서 옮겨요.")
		}, 6f);
	}
}
