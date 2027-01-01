using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Plugins;
using Stellar.Abstractions.Services;
using Stellar.ToolkitShared;

namespace Stellar.EliteTarget;

public sealed class Plugin : IStellarPlugin, IDisposable
{
	private sealed class MobRecord
	{
		public int ConfigId;

		public int Diff;

		public string Name = "";

		public string Rank = "";

		public long MaxHp;

		public int Seen;

		public int Runs;

		public string FirstPos = "";

		public string LastDate = "";
	}

	private sealed class Prio
	{
		public readonly Dictionary<int, int> ById = new Dictionary<int, int>();

		public readonly Dictionary<string, int> ByName = new Dictionary<string, int>();

		public int Count => ById.Count + ByName.Count;

		public int Get(int id, string name)
		{
			if (!ById.TryGetValue(id, out var value))
			{
				if (!ByName.TryGetValue(name, out value))
				{
					return int.MaxValue;
				}
				return value;
			}
			return value;
		}

		public int GetRow(IEnumerable<int> ids, string name)
		{
			int num = int.MaxValue;
			foreach (int id in ids)
			{
				if (ById.TryGetValue(id, out var value) && value < num)
				{
					num = value;
				}
			}
			if (num == int.MaxValue && ByName.TryGetValue(name, out var value2))
			{
				num = value2;
			}
			return num;
		}

		public void Clear()
		{
			ById.Clear();
			ByName.Clear();
		}
	}

	private const float ClearRange = 15f;

	private const float StartDist = 2.5f;

	private const float ArriveDist = 1f;

	private const float MaxReturnDist = 80f;

	private const long UserPauseMs = 2500L;

	private const long StuckMs = 4000L;

	private const int MaxStuck = 3;

	private bool _anchorOn;

	private float _returnWaitSec = 3f;

	private string _waitInput = "3";

	private const float WaitMin = 1f;

	private const float WaitMax = 600f;

	private bool _hasAnchor;

	private float _ax;

	private float _ay;

	private float _az;

	private string _anchorScene = "";

	private long _nextAnchor;

	private long _clearSince;

	private bool _returning;

	private float _bestDist = float.MaxValue;

	private long _bestAt;

	private int _stuckCount;

	private long _stuckUntil;

	private float _lastDist = -1f;

	private string _anchorState = "";

	private bool _eliteNear;

	private IHotkeyAction? _hkAnchor;

	private static readonly Dictionary<string, byte[]?> _png = new Dictionary<string, byte[]>();

	private static readonly ColorRgba StatusOn = new ColorRgba(19f / 51f, 0.827451f, 47f / 85f);

	private const string Version = "4.0.0";

	private const string Title = "극한 엘리트타겟";

	private const string FieldTitle = "필드 방치 위치고정";

	private const string HubTitle = "종합툴";

	private const int ListRows = 8;

	private const long TickMs = 250L;

	private const long MinSwitchMs = 500L;

	private const long ManualHoldMs = 3000L;

	private const long LogScanMs = 1000L;

	private const long DungeonInfoMs = 2000L;

	private const long LogSaveMs = 15000L;

	private const float BossPauseRange = 50f;

	private const float RangeMin = 1f;

	private const float RangeMax = 15f;

	private const float RangeDefault = 8f;

	private const string DungeonChunk = "\nrawset(_G, '__et_out', '')\npcall(function()\n  local did = Z.StageMgr.GetCurrentDungeonId() or 0\n  local name, diff = '', 0\n  if did ~= 0 then\n    pcall(function() local r = Z.TableMgr.GetTable('DungeonsTableMgr').GetRow(did, true); if r ~= nil then name = r.Name end end)\n    pcall(function() diff = Z.ContainerMgr.DungeonSyncData.dungeonSceneInfo.difficulty or 0 end)\n  end\n  name = tostring(name):gsub('[\\t\\r\\n]', ' ')\n  rawset(_G, '__et_out', tostring(did) .. '\\t' .. name .. '\\t' .. tostring(diff))\nend)\n";

	private readonly IPluginServices _s;

	private readonly GameApi _api;

	private IWindowControl? _window;

	private IDisposable? _launcher;

	private IWindowControl? _fieldWindow;

	private IWindowControl? _hub;

	private PatchNotes? _patch;

	private IConfigSection? _cfg;

	private Life? _life;

	private Guild? _guild;

	private Chest? _chest;

	private Chest? _bookc;

	private BossHunt? _boss;

	private PhotoSpot? _photo;

	private Garden? _garden;

	private BuffTracker? _buff;

	private Gimmick? _gimmick;

	// extreme dungeon helper window: elite target | gimmick guide
	private string _helperTab = "elite";

	private PassionTrace.InputHelper? _input;

	private bool _uiBuilt;

	private bool _loggedError;

	private bool _auto;

	private float _range = 8f;

	private bool _logMonsters;

	private string _uiLang = "";

	private static readonly Dictionary<string, Dictionary<string, string>?> _cat = new Dictionary<string, Dictionary<string, string>>();

	private static readonly (string Key, int[] Ids, int ShowId)[] SeasonDungeonIds = new(string, int[], int)[6]
	{
		("미망・거룡의 발톱", new int[3] { 1233, 1234, 1235 }, 1234),
		("미망・검은 안개 요새", new int[2] { 1343, 1344 }, 1343),
		("미망・빛이 흐르는 들판", new int[3] { 1721, 1722, 1723 }, 1722),
		("먼 하늘의 신단", new int[3] { 1901, 1931, 1932 }, 1901),
		("거울 속의 심판", new int[2] { 6593, 6594 }, 6593),
		("황폐한 정원", new int[4] { 6610, 6613, 6614, 6615 }, 6613)
	};

	private static readonly string[] OldKeys = new string[6] { "저주받은 무덤", "기계화 처리소", "안개 속 사냥터", "환해 암초 지대", "침식・거탑 유적", "침식・티나의 정신 세계" };

	private static readonly int[] OldIds = new int[20]
	{
		6511, 6512, 6513, 6514, 6515, 6523, 6524, 6525, 6543, 6544,
		6545, 6563, 6564, 6565, 1150, 1151, 1152, 1631, 1632, 1633
	};

	private readonly Dictionary<string, string> _dungeonDisplay = new Dictionary<string, string>();

	private bool _displayLoaded;

	private static readonly Dictionary<string, int[]> DefaultExcludedIds = new Dictionary<string, int[]>();

	private static readonly Dictionary<string, (int Tier, int[] Ids)[]> DefaultTierIds = new Dictionary<string, (int, int[])[]>
	{
		["황폐한 정원"] = new(int, int[])[2]
		{
			(1, new int[4] { 6611034, 6611039, 6611020, 6611021 }),
			(2, new int[1] { 6611024 })
		},
		["미망・빛이 흐르는 들판"] = new(int, int[])[1] { (1, new int[3] { 1955, 1956, 1957 }) }
	};

	// Normal mobs also targeted in these dungeons (after elites of the same priority)
	private static readonly Dictionary<string, int[]> ExtraTargets = new Dictionary<string, int[]>
	{
		["거울 속의 심판"] = new int[16]
		{
			34017, 34018, 34019, 34020, 34021, 34022, 34023, 34024, 34025, 34026,
			34027, 34028, 34029, 34032, 34033, 34034
		},
		["먼 하늘의 신단"] = new int[4] { 190102, 190103, 190104, 190108 }
	};

	private static bool IsExtra(string dungeon, int id)
	{
		if (ExtraTargets.TryGetValue(dungeon.Trim(), out int[] value))
		{
			return Array.IndexOf(value, id) >= 0;
		}
		return false;
	}

	private bool IsTarget(Mob m)
	{
		if (!m.IsElite)
		{
			if (_did != 0L)
			{
				return IsExtra(DungeonKey, m.ConfigId);
			}
			return false;
		}
		return true;
	}

	private static readonly Dictionary<string, int[]> BossOnlyDungeons = new Dictionary<string, int[]> { ["미망・빛이 흐르는 들판"] = new int[1] { 33420 } };

	private long _nextTick;

	private long _lastSwitch;

	private long _manualUntil;

	private long _lastSet;

	private long _locked;

	private int _switches;

	private bool _bossNear;

	private bool _bossOnlyActive;

	private IHotkeyAction? _hkAuto;

	private readonly List<Mob> _scan = new List<Mob>();

	private List<Mob> _list = new List<Mob>();

	private int _candidates;

	private long _nextInfo;

	private long _nextLogScan;

	private long _nextLogSave;

	private long _did;

	private string _dname = "";

	private int _diff;

	private readonly List<Mob> _logScan = new List<Mob>();

	private readonly Dictionary<string, MobRecord> _records = new Dictionary<string, MobRecord>();

	private readonly HashSet<long> _runSeen = new HashSet<long>();

	private readonly HashSet<string> _runKeys = new HashSet<string>();

	private string _logFile = "";

	private bool _logDirty;

	private const string LogHeader = "설정ID\t단계\t이름\t등급\t최대HP\t누적마릿수\t등장판수\t처음본위치\t마지막확인";

	private static byte[]? _iconCache;

	private const int PrioRows = 12;

	private readonly Dictionary<string, Dictionary<string, (long MaxHp, HashSet<int> Ids)>> _knownElites = new Dictionary<string, Dictionary<string, (long, HashSet<int>)>>();

	private readonly Dictionary<string, Prio> _prio = new Dictionary<string, Prio>();

	private const int MaxTier = 9;

	private const int Excluded = 99;

	private static readonly Dictionary<string, string[]> DefaultExcluded = new Dictionary<string, string[]>();

	private bool _knownLoaded;

	private int _setCat;

	private int _setDungeon;

	private List<(string Name, long MaxHp, int Ids, int Tier, int[] IdList)> _setRows = new List<(string, long, int, int, int[])>();

	private IWindowControl? _settings;

	private long _keyUpAt;

	private long _nextMotion;

	private const string Repo = "Atriel1999/bpsr_comprehensive-tool";

	private static readonly string[] AllowedHosts = new string[4] { "api.github.com", "github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com" };

	private string _updText = "";

	private string _updVer = "";

	private string _updBin = "";

	private string _updSig = "";

	private string _updNote = "";

	private volatile bool _updBusy;

	private volatile bool _updReady;

	private volatile bool _updChecked;

	private volatile int _updState;

	private bool _updApplied;

	private static readonly ColorRgba UpdAmber = new ColorRgba(1f, 0.75f, 0.3f);

	private static readonly ColorRgba UpdRed = new ColorRgba(0.95f, 0.45f, 0.45f);

	private long ClearWaitMs => (long)(_returnWaitSec * 1000f);

	private bool AnchorScanNeeded
	{
		get
		{
			if (_anchorOn)
			{
				return _hasAnchor;
			}
			return false;
		}
	}

	private bool InExtreme
	{
		get
		{
			if (_did != 0L)
			{
				return SeasonKey(_did, "") != null;
			}
			return false;
		}
	}

	private bool AutoActive
	{
		get
		{
			if (_auto)
			{
				return InExtreme;
			}
			return false;
		}
	}

	private string DungeonKey => SeasonKey(_did, _dname) ?? _dname.Trim();

	public string Name => "종합툴";

	private bool LogAllowed => SeasonKey(_did, "") != null;

	private (string Category, string[] Dungeons)[] Categories => new(string, string[])[1] { ("던전", SeasonDungeonIds.Select(((string Key, int[] Ids, int ShowId) d) => d.Key).ToArray()) };

	private static string CoreDir => (AppDomain.CurrentDomain.GetData("stellar.toolkit.dir") as string) ?? "";

	private static string CoreInfo => (AppDomain.CurrentDomain.GetData("stellar.toolkit.core") as string) ?? "4.0.0";

	private void ApplyWait()
	{
		if (!float.TryParse(_waitInput.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
		{
			Notify(L("복귀 대기 시간: 숫자를 입력해 주세요"), ok: false);
			_waitInput = WaitText();
			return;
		}
		_returnWaitSec = Math.Clamp((float)Math.Round(result, 1), 1f, 600f);
		_waitInput = WaitText();
		Save("return_wait_sec", _returnWaitSec);
		Notify(F("복귀 대기 시간: {0}초로 적용", WaitText()), ok: true);
	}

	private string WaitText()
	{
		return _returnWaitSec.ToString("0.#", CultureInfo.InvariantCulture);
	}

	private bool TryMyPos(out float x, out float y, out float z)
	{
		float yawDegrees = (x = (y = (z = 0f)));
		try
		{
			EntityId localEntityId = _s.CombatSnapshot.LocalEntityId;
			if (!localEntityId.IsNone && _s.EntityTransforms.TryGetTransform(localEntityId, out var position, out yawDegrees))
			{
				x = position.X;
				y = position.Y;
				z = position.Z;
				return true;
			}
		}
		catch
		{
		}
		try
		{
			if (_s.PlayerState.IsAvailable)
			{
				Position3D position2 = _s.PlayerState.Position;
				if (position2.X != 0f || position2.Y != 0f || position2.Z != 0f)
				{
					x = position2.X;
					y = position2.Y;
					z = position2.Z;
					return true;
				}
			}
		}
		catch
		{
		}
		return false;
	}

	private string Scene()
	{
		try
		{
			return _s.ClientState.CurrentSceneName ?? "";
		}
		catch
		{
			return "";
		}
	}

	private void SetAnchor()
	{
		if (!TryMyPos(out _ax, out _ay, out _az))
		{
			Notify(L("자리 고정: 내 위치를 못 읽었습니다"), ok: false);
			return;
		}
		_hasAnchor = true;
		_anchorScene = Scene();
		_stuckCount = 0;
		_stuckUntil = 0L;
		_returning = false;
		if (!_anchorOn)
		{
			_anchorOn = true;
			Save("anchor_on", true);
		}
		if (!Mover.Install(_s))
		{
			Notify(L("자리 고정: 이동 입력을 연결하지 못했습니다 (복귀 불가)"), ok: false);
		}
		else
		{
			Notify(L("자리 고정: 지금 자리를 기억했습니다"), ok: true);
		}
	}

	private void ClearAnchor()
	{
		_hasAnchor = false;
		_returning = false;
		Mover.Stop();
		Notify(L("자리 고정: 해제"), ok: true);
	}

	private void AnchorHotkey()
	{
		if (_hasAnchor)
		{
			ClearAnchor();
		}
		else
		{
			SetAnchor();
		}
	}

	private void Notify(string text, bool ok)
	{
		try
		{
			_s.Notifications.Notify(text, ok ? NotificationKind.Success : NotificationKind.Info, 1.5f);
		}
		catch
		{
		}
	}

	private void UpdateEliteNear(Prio? excl)
	{
		bool eliteNear = false;
		foreach (Mob item in _scan)
		{
			if (!(item.Distance < 0f) && !(item.Distance > 15f))
			{
				if (item.IsBoss)
				{
					eliteNear = true;
					break;
				}
				if (IsTarget(item) && Named(item) && Tier(excl, item) != 99)
				{
					eliteNear = true;
					break;
				}
			}
		}
		_eliteNear = eliteNear;
	}

	private void AnchorTick(long now, bool inWorld, bool loading)
	{
		if (now < _nextAnchor)
		{
			return;
		}
		_nextAnchor = now + 50;
		if (!_anchorOn || !_hasAnchor || !inWorld || loading)
		{
			StopReturn((!_hasAnchor) ? "" : (loading ? L("로딩 중") : ""));
			return;
		}
		if (Scene() != _anchorScene)
		{
			StopReturn(L("다른 맵 (고정한 맵에서만 작동)"));
			return;
		}
		if (!TryMyPos(out var x, out var _, out var z))
		{
			StopReturn(L("위치 읽는 중"));
			return;
		}
		float num = _ax - x;
		float num2 = _az - z;
		float num3 = (_lastDist = (float)Math.Sqrt(num * num + num2 * num2));
		if (num3 > 80f)
		{
			StopReturn(F("너무 멂 ({0:0}m) - 안 돌아감", num3));
			return;
		}
		if (_eliteNear)
		{
			_clearSince = 0L;
			StopReturn(L("주변에 엘리트 있음 - 대기"));
			return;
		}
		if (_clearSince == 0L)
		{
			_clearSince = now;
		}
		if (now - Mover.LastUserInput < 2500)
		{
			StopReturn(L("직접 이동 중 - 대기"));
			return;
		}
		if (_stuckCount >= 3)
		{
			StopReturn(L("막혀서 멈춤 (다시 고정하면 재시도)"));
			return;
		}
		if (now < _stuckUntil)
		{
			StopReturn(L("막힘 - 잠시 후 재시도"));
			return;
		}
		if (!_returning)
		{
			if (num3 <= 2.5f)
			{
				StopReturn(L("고정 자리에 있음"));
				_stuckCount = 0;
				return;
			}
			if (now - _clearSince < ClearWaitMs)
			{
				StopReturn(L("주변 엘리트 없음 - 곧 복귀"));
				return;
			}
			if (!Mover.Install(_s))
			{
				StopReturn(L("이동 입력 연결 실패"));
				return;
			}
			_returning = true;
			_bestDist = num3;
			_bestAt = now;
		}
		if (num3 <= 1f)
		{
			StopReturn(L("도착"));
			_stuckCount = 0;
			return;
		}
		if (num3 < _bestDist - 0.5f)
		{
			_bestDist = num3;
			_bestAt = now;
		}
		else if (now - _bestAt > 4000)
		{
			_stuckCount++;
			_stuckUntil = now + 8000;
			StopReturn(L("막힘 - 잠시 후 재시도"));
			return;
		}
		Mover.Drive(num, num2, (num3 < 3f) ? 0.5f : 1f);
		_anchorState = F("복귀 중 ({0:0.0}m)", num3);
	}

	private void StopReturn(string state)
	{
		if (_returning || Mover.Active)
		{
			Mover.Stop();
		}
		_returning = false;
		_anchorState = state;
	}

	private string AnchorText()
	{
		if (!_hasAnchor)
		{
			return L("자리 고정 안 됨 - '자리 고정'을 누르면 지금 자리를 기억합니다.");
		}
		CultureInfo invariantCulture = CultureInfo.InvariantCulture;
		string text = $"({_ax.ToString("0.0", invariantCulture)}, {_az.ToString("0.0", invariantCulture)})";
		string text2 = ((_lastDist >= 0f) ? F(" · 거리 {0:0.0}m", _lastDist) : "");
		string text3 = ((!_anchorOn) ? L("복귀 꺼짐") : _anchorState);
		return F("고정 자리 {0}{1}", text, text2) + ((text3.Length > 0) ? ("\n" + text3) : "");
	}

	private static byte[]? Png(string name)
	{
		if (_png.TryGetValue(name, out byte[] value))
		{
			return value;
		}
		try
		{
			using Stream stream = typeof(Plugin).Assembly.GetManifestResourceStream(name);
			if (stream != null)
			{
				using MemoryStream memoryStream = new MemoryStream();
				stream.CopyTo(memoryStream);
				value = memoryStream.ToArray();
			}
		}
		catch
		{
		}
		_png[name] = value;
		return value;
	}

	private ColorRgba MenuText()
	{
		return _s.Theme.Colors.MenuText;
	}

	private ColorRgba MenuMuted()
	{
		return _s.Theme.Colors.MenuMuted;
	}

	private ColorRgba CardColor()
	{
		IThemeColors colors = _s.Theme.Colors;
		return Over(colors.MenuAccent with
		{
			A = 0.08f
		}, Over(colors.MenuText with
		{
			A = 0.06f
		}, colors.MenuBackground));
	}

	private static ColorRgba Over(ColorRgba fg, ColorRgba bg)
	{
		return new ColorRgba(bg.R + (fg.R - bg.R) * fg.A, bg.G + (fg.G - bg.G) * fg.A, bg.B + (fg.B - bg.B) * fg.A, 1f);
	}

	private HudElement IconBox(string png, float size)
	{
		return new CellElement(new RowElement(new HudElement[1]
		{
			new ImageElement(() => Png(png), (int)size, (int)size)
		}, 0f, RowJustify.Center), size);
	}

	private HudElement HubCard(string icon, Func<string> title, Func<string> status, Func<bool> on, Action open)
	{
		return new BubbleElement(new SelectableElement(new RowElement(new HudElement[5]
		{
			IconBox(icon, 40f),
			new ColumnElement(new HudElement[2]
			{
				new TextElement(title, () => MenuText(), Emphasis: true, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
				new TextElement(status, () => on() ? StatusOn : MenuMuted(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true)
			}, 2f),
			new SpacerElement(),
			new TextElement(() => "›", () => MenuMuted(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 18, 1, NoWrap: true)
			{
				Bold = true
			},
			new SpacerElement(2f, 48f)
		}, 10f, RowJustify.Left), delegate
		{
			open();
		}))
		{
			FillColorFn = () => CardColor(),
			PaddingX = 0f,
			PaddingY = 0f
		};
	}

	// Half-width hub card (two in one row). Bubbles only take their content width and never stretch in a row
	// (WindowBuilder: Bubble flexibleWidth 0, rows do not force-expand), so a fixed-width spacer under the content sets the width.
	private HudElement HubCardHalf(string icon, Func<string> title, Func<string> status, Func<bool> on, Action open)
	{
		return new BubbleElement(new SelectableElement(new ColumnElement(new HudElement[2]
		{
			new RowElement(new HudElement[3]
			{
				IconBox(icon, 40f),
				new ColumnElement(new HudElement[2]
				{
					new TextElement(title, () => MenuText(), Emphasis: true, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
					new TextElement(status, () => on() ? StatusOn : MenuMuted(), Emphasis: false, 0f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true)
				}, 2f),
				new SpacerElement(2f, 48f)
			}, 10f, RowJustify.Left),
			new SpacerElement(HubHalfW, 0f)
		}, 0.01f), delegate
		{
			open();
		}))
		{
			FillColorFn = () => CardColor(),
			PaddingX = 0f,
			PaddingY = 0f
		};
	}

	// ColumnElement gap 0 means the default 12px (WindowBuilder.BuildColumn), so 0.01 keeps the card height.
	// Hub content is 440 - 2*12 = 416 wide; a Selectable adds 6+6 px, so (192 + 12) * 2 + 8 gap = 416 exactly.
	// Wider than that pushes the whole content past the window's right edge.
	private const float HubHalfW = 192f;

	private void BuildHub()
	{
		ColumnElement columnElement = new ColumnElement(new HudElement[8]
		{
			// Extreme elite target | buff tracker share the first row (user layout 12-08); half card status must fit ~130 px
			new RowElement(new HudElement[2]
			{
				HubCardHalf("icon_extreme.png", () => L("극한 도우미"), () => _auto ? ((!InExtreme) ? L("켜짐 · 던전 대기") : L("동작 중")) : ((_gimmick?.AnyOn ?? false) ? L("기믹 안내 켜짐") : L("꺼짐")), () => _auto || (_gimmick?.AnyOn ?? false), delegate
				{
					Show(_window);
				}),
				HubCardHalf("icon_buff.png", () => L("버프 트래커"), () => _buff?.CardStatus() ?? "", () => false, delegate
				{
					_buff?.Open();
				})
			}, 8f, RowJustify.Left),
			HubCard("icon_input.png", () => L("오토 도우미"), () => L(_input?.CardStatus() ?? ""), () => _input?.Running ?? false, delegate
			{
				_input?.Open();
			}),
			HubCard("icon_field.png", () => L("필드 방치 위치고정"), () => _hasAnchor ? (_anchorOn ? F("고정됨 · 엘리트 없으면 {0}초 뒤 복귀", WaitText()) : L("고정됨 · 복귀 꺼짐")) : L("자리 고정 안 됨"), () => _hasAnchor && _anchorOn, delegate
			{
				Show(_fieldWindow);
			}),
			HubCard("icon_boss.png", () => L("보스 사냥"), () => _boss?.CardStatus() ?? "", () => _boss?.Running ?? false, delegate
			{
				_boss?.Open();
			}),
			// Half cards (user layout 12-06): guild|garden, life|photo, chest|book. Status text must fit ~130 px.
			new RowElement(new HudElement[2]
			{
				HubCardHalf("icon_guild.png", () => L("길드 납품"), () => _guild?.CardStatus() ?? "", () => false, delegate
				{
					_guild?.Open();
				}),
				HubCardHalf("icon_garden.png", () => L("가든 납품"), () => _garden?.CardStatus() ?? "", () => _garden?.Running ?? false, delegate
				{
					_garden?.Open();
				})
			}, 8f, RowJustify.Left),
			new RowElement(new HudElement[2]
			{
				HubCardHalf("icon_life.png", () => L("생활 수익"), () => _life?.CardStatus() ?? "", () => false, delegate
				{
					_life?.Open();
				}),
				HubCardHalf("icon_photo.png", () => L("사진 명소"), () => _photo?.CardStatus() ?? "", () => _photo?.Running ?? false, delegate
				{
					_photo?.Open();
				})
			}, 8f, RowJustify.Left),
			new RowElement(new HudElement[2]
			{
				HubCardHalf("icon_chest.png", () => L("상자 수집"), () => _chest?.CardStatus() ?? "", () => false, delegate
				{
					_chest?.Open();
				}),
				HubCardHalf("icon_book.png", () => L("책 수집"), () => _bookc?.CardStatus() ?? "", () => false, delegate
				{
					_bookc?.Open();
				})
			}, 8f, RowJustify.Left),
			new ButtonElement(() => L("패치 정보"), delegate
			{
				_patch?.Open();
			}, () => true, null, null, 416f)
		}, 8f);
		HudElement root = new ColumnElement(new HudElement[4]
		{
			new RowElement(new HudElement[1]
			{
				new ImageElement(() => Png("banner.png"), 416, 64)
			}, 0f, RowJustify.Center),
			UpdateRow(),
			UpdateNoteRow(),
			columnElement
		}, 10f);
		_hub = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.hub", L("종합툴"), new WindowRect(MathF.Min(2100f, (float)_s.Framework.ScreenWidth - 460f), 20f, 440f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
		{
			Draggable = true,
			Closable = true,
			StartVisible = false,
			ShouldRender = () => _s.ClientState.Phase == GamePhase.World
		}, root, null, null, delegate
		{
			_hub?.SetVisible(visible: false);
		}));
		_launcher = _s.Launcher.Register(new LauncherEntry("종합툴", Png("icon_toolkit.png"), null, delegate
		{
			Show(_hub);
		})
		{
			Group = LauncherGroup.Plugin,
			TitleProvider = () => L("종합툴"),
			ShouldShow = () => _s.ClientState.Phase == GamePhase.World
		});
	}

	private static void Show(IWindowControl? w)
	{
		try
		{
			w?.SetVisible(visible: true);
			w?.BringToFront();
		}
		catch
		{
		}
	}

	private string CurLang()
	{
		try
		{
			return _s.Localization.Language ?? "";
		}
		catch
		{
			return "";
		}
	}

	private static Dictionary<string, string>? Catalog(string lang)
	{
		if (_cat.TryGetValue(lang, out Dictionary<string, string> value))
		{
			return value;
		}
		value = null;
		try
		{
			using Stream stream = typeof(Plugin).Assembly.GetManifestResourceStream("Lang." + lang + ".json");
			if (stream != null)
			{
				using StreamReader streamReader = new StreamReader(stream);
				value = MiniJson.FlatObject(streamReader.ReadToEnd());
			}
		}
		catch
		{
		}
		_cat[lang] = value;
		return value;
	}

	private string L(string ko)
	{
		try
		{
			string text = _s.Localization.Language ?? "";
			if (text == "ko" || text.Length == 0)
			{
				return ko;
			}
			Dictionary<string, string> dictionary = Catalog(text);
			if (dictionary != null && dictionary.TryGetValue(ko, out var value))
			{
				return value;
			}
			return _s.Localization.T(ko);
		}
		catch
		{
			return ko;
		}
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

	private static string? SeasonKey(long did, string name)
	{
		(string, int[], int)[] seasonDungeonIds = SeasonDungeonIds;
		for (int i = 0; i < seasonDungeonIds.Length; i++)
		{
			(string, int[], int) tuple = seasonDungeonIds[i];
			if (Array.IndexOf(tuple.Item2, (int)did) >= 0)
			{
				return tuple.Item1;
			}
		}
		return null;
	}

	private string DungeonDisplay(string key)
	{
		if (!_dungeonDisplay.TryGetValue(key, out string value) || value.Length <= 0)
		{
			return L(key);
		}
		return value;
	}

	private void LoadDungeonDisplay()
	{
		if (_displayLoaded)
		{
			return;
		}
		try
		{
			ILua lua = _s.Lua;
			if (!lua.Ready)
			{
				return;
			}
			StringBuilder stringBuilder = new StringBuilder("local t={} local T=Z.TableMgr.GetTable('DungeonsTableMgr') ");
			(string, int[], int)[] seasonDungeonIds = SeasonDungeonIds;
			for (int i = 0; i < seasonDungeonIds.Length; i++)
			{
				(string, int[], int) tuple = seasonDungeonIds[i];
				StringBuilder stringBuilder2 = stringBuilder;
				StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(75, 1, stringBuilder2);
				handler.AppendLiteral("pcall(function() local r=T.GetRow(");
				handler.AppendFormatted(tuple.Item3);
				handler.AppendLiteral(",true) t[#t+1]=(r and r.Name or '') end) ");
				stringBuilder2.Append(ref handler);
			}
			stringBuilder.Append("rawset(_G,'__et_dn',table.concat(t,'\\t'))");
			lua.DoString(stringBuilder.ToString());
			string[] array = (lua.ReadGlobalString("__et_dn") ?? "").Split('\t');
			for (int j = 0; j < SeasonDungeonIds.Length && j < array.Length; j++)
			{
				if (array[j].Trim().Length > 0)
				{
					_dungeonDisplay[SeasonDungeonIds[j].Key] = array[j].Trim();
				}
			}
			_displayLoaded = true;
		}
		catch
		{
		}
	}

	public Plugin(IPluginServices services)
	{
		_s = services;
		_api = new GameApi(services);
		_s.Framework.Update += OnUpdate;
		_s.Log.Info("[EliteTarget] v3.7.9.9 loaded");
	}

	public void Dispose()
	{
		try
		{
			SaveLog();
		}
		catch
		{
		}
		try
		{
			_life?.Dispose();
		}
		catch
		{
		}
		try
		{
			_guild?.Dispose();
		}
		catch
		{
		}
		try
		{
			_chest?.Dispose();
			_bookc?.Dispose();
			_photo?.Dispose();
			_garden?.Dispose();
			_buff?.Dispose();
			_gimmick?.Dispose();
		}
		catch
		{
		}
		try
		{
			_input?.Dispose();
		}
		catch
		{
		}
		try
		{
			_boss?.Dispose();
		}
		catch
		{
		}
		try
		{
			_hkAuto?.Dispose();
			_hkAnchor?.Dispose();
		}
		catch
		{
		}
		try
		{
			if (_keyUpAt != 0L)
			{
				Keys.Up();
			}
		}
		catch
		{
		}
		try
		{
			Mover.Uninstall();
		}
		catch
		{
		}
		try
		{
			_s.Framework.Update -= OnUpdate;
		}
		catch
		{
		}
		try
		{
			Guard.Uninstall();
		}
		catch
		{
		}
		try
		{
			_launcher?.Dispose();
		}
		catch
		{
		}
		try
		{
			_window?.Remove();
		}
		catch
		{
		}
		try
		{
			_fieldWindow?.Remove();
			_hub?.Remove();
			_patch?.Remove();
		}
		catch
		{
		}
	}

	private void OnUpdate(float dt)
	{
		try
		{
			long tickCount = Environment.TickCount64;
			if (_uiBuilt && (_hasAnchor || _keyUpAt != 0L))
			{
				MotionTick(tickCount);
			}
			if (_uiBuilt && _boss != null)
			{
				try
				{
					_boss.Motion(tickCount);
				}
				catch
				{
				}
			}
			if (_uiBuilt && _photo != null)
			{
				try
				{
					_photo.Motion(tickCount);
				}
				catch
				{
				}
			}
			if (tickCount < _nextTick)
			{
				return;
			}
			_nextTick = tickCount + 250;
			if (!_uiBuilt)
			{
				_uiBuilt = true;
				LoadConfig();
				try
				{
					_life = new Life(_s, L);
					_life.Init();
				}
				catch (Exception ex)
				{
					_s.Log.Warning("[종합툴] 생활 수익 창 실패: " + ex.Message);
				}
				try
				{
					_guild = new Guild(_s, L, () => _life?.Rate ?? 0);
					_guild.Init();
				}
				catch (Exception ex2)
				{
					_s.Log.Warning("[종합툴] 길드 납품 창 실패: " + ex2.Message);
				}
				try
				{
					_chest = new Chest(_s, L, () => (_api.TryMyModelPos(out var x, out var y, out var z), x, y, z));
					_chest.Init();
				}
				catch (Exception ex3)
				{
					_s.Log.Warning("[종합툴] 상자 수집 창 실패: " + ex3.Message);
				}
				try
				{
					_bookc = new Chest(_s, L, () => (_api.TryMyModelPos(out var x, out var y, out var z), x, y, z), book: true);
					_bookc.Init();
				}
				catch (Exception ex4)
				{
					_s.Log.Warning("[종합툴] 책 수집 창 실패: " + ex4.Message);
				}
				try
				{
					_boss = new BossHunt(_s, L, _api);
					_boss.Init();
				}
				catch (Exception exB)
				{
					_s.Log.Warning("[종합툴] 보스 사냥 창 실패: " + exB.Message);
				}
				try
				{
					_photo = new PhotoSpot(_s, L, () => (_api.TryMyModelPos(out var x, out var y, out var z), x, y, z));
					_photo.Init();
				}
				catch (Exception exP)
				{
					_s.Log.Warning("[종합툴] 사진 명소 창 실패: " + exP.Message);
				}
				try
				{
					_garden = new Garden(_s, L);
					_garden.Init();
				}
				catch (Exception exG)
				{
					_s.Log.Warning("[종합툴] 가든 납품 창 실패: " + exG.Message);
				}
				try
				{
					_buff = new BuffTracker(_s, L);
					_buff.Init();
				}
				catch (Exception exT)
				{
					_s.Log.Warning("[종합툴] 버프 트래커 창 실패: " + exT.Message);
				}
				try
				{
					_gimmick = new Gimmick(_s, L, () => _did, delegate(List<Mob> list)
					{
						_api.Scan(list, onlyEliteBoss: false, 0f, out _);
					});
					_gimmick.Init();
				}
				catch (Exception exK)
				{
					_s.Log.Warning("[종합툴] 기믹 안내 실패: " + exK.Message);
				}
				try
				{
					PassionTrace.Tr.Lookup = L;
					PassionTrace.Tr.Language = () => _s.Localization.Language;
					PassionTrace.InputHelper.PressAuto = _api.PressAutoBattle;
					_input = new PassionTrace.InputHelper(_s);
				}
				catch (Exception exI)
				{
					_s.Log.Warning("[종합툴] 오토 도우미 창 실패: " + exI.Message);
				}
				BuildUi();
				RegisterHotkeys();
				Guard.Install(_s);
				_uiLang = CurLang();
				try
				{
					CheckUpdate();
				}
				catch
				{
				}
			}
			bool flag = false;
			bool flag2 = false;
			try
			{
				flag = _s.ClientState.Phase == GamePhase.World;
			}
			catch
			{
			}
			try
			{
				flag2 = (_s.ClientState.UiState & GameUIState.Loading) != 0;
			}
			catch
			{
			}
			if (!flag || flag2)
			{
				_list = new List<Mob>();
				return;
			}
			try
			{
				_life?.Tick();
			}
			catch
			{
			}
			try
			{
				_guild?.Tick();
			}
			catch
			{
			}
			try
			{
				_chest?.Tick();
			}
			catch
			{
			}
			try
			{
				_bookc?.Tick();
			}
			catch
			{
			}
			try
			{
				_boss?.Tick();
			}
			catch
			{
			}
			try
			{
				_photo?.Tick();
			}
			catch
			{
			}
			try
			{
				_garden?.Tick();
			}
			catch
			{
			}
			try
			{
				_buff?.Tick();
			}
			catch
			{
			}
			try
			{
				_gimmick?.Tick();
			}
			catch
			{
			}
			string text = CurLang();
			if (text != _uiLang)
			{
				_uiLang = text;
				bool flag3 = false;
				bool flag4 = false;
				bool flag5 = false;
				bool flag6 = false;
				try
				{
					flag3 = _window?.IsShown ?? false;
					flag4 = _settings?.IsShown ?? false;
					flag5 = _fieldWindow?.IsShown ?? false;
					flag6 = _hub?.IsShown ?? false;
				}
				catch
				{
				}
				try
				{
					_window?.Remove();
				}
				catch
				{
				}
				try
				{
					_settings?.Remove();
				}
				catch
				{
				}
				try
				{
					_fieldWindow?.Remove();
				}
				catch
				{
				}
				try
				{
					_hub?.Remove();
				}
				catch
				{
				}
				try
				{
					_launcher?.Dispose();
				}
				catch
				{
				}
				_window = null;
				_settings = null;
				_fieldWindow = null;
				_hub = null;
				_launcher = null;
				BuildUi();
				try
				{
					if (flag3)
					{
						_window?.SetVisible(visible: true);
					}
					if (flag4)
					{
						_settings?.SetVisible(visible: true);
					}
					if (flag5)
					{
						_fieldWindow?.SetVisible(visible: true);
					}
					if (flag6)
					{
						_hub?.SetVisible(visible: true);
					}
				}
				catch
				{
				}
			}
			bool flag7 = false;
			try
			{
				flag7 = _window?.IsShown ?? false;
			}
			catch
			{
			}
			if (_auto || flag7 || AnchorScanNeeded)
			{
				TargetTick(tickCount);
			}
			else if (Guard.Excluded.Count > 0)
			{
				Guard.Excluded = new HashSet<long>();
			}
			if (tickCount >= _nextInfo)
			{
				_nextInfo = tickCount + 2000;
				ReadDungeon();
			}
			if (_logMonsters)
			{
				LogTick(tickCount);
			}
		}
		catch (Exception ex4)
		{
			if (!_loggedError)
			{
				_loggedError = true;
				_s.Log.Warning("[EliteTarget] " + (ex4.InnerException?.Message ?? ex4.Message));
			}
		}
	}

	private void TargetTick(long now)
	{
		_api.Scan(_scan, !(_did != 0L && ExtraTargets.ContainsKey(DungeonKey)), Math.Max(_range, 50f), out _candidates);
		_bossNear = false;
		Prio prio = CurrentPriority();
		List<Mob> list = new List<Mob>(_scan.Count);
		HashSet<long> hashSet = new HashSet<long>();
		if (prio != null)
		{
			foreach (Mob item in _scan)
			{
				if (!item.IsBoss && Tier(prio, item) == 99)
				{
					hashSet.Add(item.Uuid);
				}
			}
		}
		bool flag = false;
		Mob mob = default(Mob);
		if (_did != 0L && BossOnlyDungeons.TryGetValue(DungeonKey, out int[] value))
		{
			foreach (Mob item2 in _scan)
			{
				if (!item2.IsBoss || !Named(item2) || item2.Distance < 0f || item2.Distance > 50f || item2.Hp <= 0)
				{
					continue;
				}
				if (!flag)
				{
					mob = item2;
					flag = true;
					continue;
				}
				bool flag2 = Array.IndexOf(value, item2.ConfigId) >= 0;
				bool flag3 = Array.IndexOf(value, mob.ConfigId) >= 0;
				bool num;
				if (flag2 == flag3)
				{
					if (item2.Hp > mob.Hp)
					{
						goto IL_01b9;
					}
					if (item2.Hp != mob.Hp)
					{
						continue;
					}
					num = item2.Distance < mob.Distance;
				}
				else
				{
					num = flag2;
				}
				if (!num)
				{
					continue;
				}
				goto IL_01b9;
				IL_01b9:
				mob = item2;
			}
			if (flag)
			{
				foreach (Mob item3 in _scan)
				{
					if (item3.Uuid != mob.Uuid)
					{
						hashSet.Add(item3.Uuid);
					}
				}
			}
		}
		Guard.Excluded = hashSet;
		Guard.Enabled = AutoActive;
		UpdateEliteNear(prio);
		foreach (Mob item4 in _scan)
		{
			if (item4.Distance < 0f)
			{
				continue;
			}
			if (item4.IsBoss)
			{
				if (item4.Distance <= 50f)
				{
					_bossNear = true;
				}
			}
			else if (IsTarget(item4) && item4.Distance <= _range && Named(item4) && Tier(prio, item4) != 99)
			{
				list.Add(item4);
			}
		}
		Prio prio2 = CurrentPriority();
		list.Sort(delegate(Mob a, Mob b)
		{
			int num2 = Tier(prio2, a);
			int num3 = Tier(prio2, b);
			if (num2 != num3)
			{
				return num2.CompareTo(num3);
			}
			return (a.IsElite != b.IsElite) ? ((!a.IsElite) ? 1 : (-1)) : b.Hp.CompareTo(a.Hp);
		});
		_list = list;
		_locked = _api.LockedUuid();
		_bossOnlyActive = flag;
		if (flag)
		{
			if (AutoActive && _api.CanTarget && _locked != mob.Uuid && now - _lastSwitch >= 300 && _api.LockOn(mob.Uuid))
			{
				_lastSet = mob.Uuid;
				_lastSwitch = now;
				_switches++;
			}
		}
		else
		{
			if (!AutoActive || !_api.CanTarget || _bossNear)
			{
				return;
			}
			if (_locked != 0L && _locked != _lastSet)
			{
				if (list.Exists((Mob m) => m.Uuid == _locked))
				{
					_manualUntil = now + 3000;
				}
				else
				{
					_manualUntil = 0L;
				}
				_lastSet = _locked;
			}
			if (_manualUntil != 0L && !list.Exists((Mob m) => m.Uuid == _locked))
			{
				_manualUntil = 0L;
			}
			if (now < _manualUntil)
			{
				return;
			}
			if (_locked != 0L && hashSet.Contains(_locked))
			{
				if (list.Count > 0)
				{
					if (_api.LockOn(list[0].Uuid))
					{
						_lastSet = list[0].Uuid;
						_lastSwitch = now;
					}
				}
				else
				{
					_api.CancelLock();
				}
			}
			else if (list.Count != 0)
			{
				Mob mob2 = list[0];
				if (mob2.Uuid != _locked && now - _lastSwitch >= 500 && _api.LockOn(mob2.Uuid))
				{
					_lastSet = mob2.Uuid;
					_lastSwitch = now;
					_switches++;
				}
			}
		}
	}

	private void ToggleAutoHotkey()
	{
		_auto = !_auto;
		Save("auto", _auto);
		try
		{
			_s.Notifications.Notify(_auto ? L("엘리트타겟: 자동 타겟 켜짐") : L("엘리트타겟: 자동 타겟 꺼짐"), _auto ? NotificationKind.Success : NotificationKind.Info, 1.5f);
		}
		catch
		{
		}
	}

	private void PurgeNonExtreme()
	{
		try
		{
			HashSet<int> hashSet = new HashSet<int>(SeasonDungeonIds.SelectMany(((string Key, int[] Ids, int ShowId) d) => d.Ids));
			int num = 0;
			foreach (string item in _s.Data.List("monsters_"))
			{
				string text = item.Substring(item.IndexOf("monsters_", StringComparison.Ordinal) + "monsters_".Length);
				int num2 = text.IndexOf('_');
				if (num2 > 0 && int.TryParse(text.Substring(0, num2), out var result) && !hashSet.Contains(result))
				{
					_s.Data.Delete(item);
					num++;
				}
			}
			if (num > 0)
			{
				_s.Log.Info("[종합툴] 극한 던전 외 기록 " + num + "개 삭제");
			}
		}
		catch (Exception ex)
		{
			_s.Log.Warning("[종합툴] purge: " + ex.Message);
		}
	}

	private void PurgeOldSeason()
	{
		try
		{
			IConfigSection cfg = _cfg;
			if (cfg == null || cfg.Get("purged_s3", defaultValue: false))
			{
				return;
			}
			string[] oldKeys = OldKeys;
			foreach (string text in oldKeys)
			{
				string[] array = new string[5] { "prio3.", "prio2.", "prio.", "defex2.", "defex." };
				foreach (string text2 in array)
				{
					cfg.RemoveByPrefix(text2 + text);
				}
			}
			foreach (string item in _s.Data.List("monsters_"))
			{
				string text3 = item.Substring("monsters_".Length);
				int num = text3.IndexOf('_');
				if (num > 0 && int.TryParse(text3.Substring(0, num), out var result) && Array.IndexOf(OldIds, result) >= 0)
				{
					_s.Data.Delete(item);
				}
			}
			cfg.Set("purged_s3", value: true);
			cfg.RemoveByPrefix("log_only_target");
			cfg.Save();
			_s.Log.Info("[EliteTarget] season 3 data removed");
		}
		catch (Exception ex)
		{
			_s.Log.Warning("[EliteTarget] purge: " + ex.Message);
		}
	}

	private void RegisterHotkeys()
	{
	}

	private string KeyText(IHotkeyAction? a)
	{
		return a?.CurrentBinding?.ToString() ?? L("미지정");
	}

	private void ClickRow(int i)
	{
		List<Mob> list = _list;
		if (i >= 0 && i < list.Count)
		{
			long uuid = list[i].Uuid;
			if (_api.LockOn(uuid))
			{
				_lastSet = uuid;
				_manualUntil = Environment.TickCount64 + 3000;
			}
		}
	}

	private void LogTick(long now)
	{
		if (_did == 0L || !LogAllowed)
		{
			return;
		}
		if (now >= _nextLogScan)
		{
			_nextLogScan = now + 1000;
			_api.Scan(_logScan, onlyEliteBoss: false, 0f, out var _);
			string lastDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
			foreach (Mob item in _logScan)
			{
				if (item.ConfigId <= 0)
				{
					continue;
				}
				string text = item.ConfigId + "|" + _diff;
				if (!_records.TryGetValue(text, out MobRecord value))
				{
					value = new MobRecord
					{
						ConfigId = item.ConfigId,
						Diff = _diff
					};
					_records[text] = value;
				}
				if (value.Name.Length == 0 || value.Name.StartsWith("#"))
				{
					value.Name = item.Name;
				}
				value.Rank = item.Rank;
				if (item.MaxHp > value.MaxHp)
				{
					value.MaxHp = item.MaxHp;
				}
				if (_runSeen.Add(item.Uuid))
				{
					value.Seen++;
					if (value.FirstPos.Length == 0)
					{
						value.FirstPos = string.Format(CultureInfo.InvariantCulture, "{0:0.0},{1:0.0},{2:0.0}", item.X, item.Y, item.Z);
					}
				}
				if (_runKeys.Add(text))
				{
					value.Runs++;
				}
				value.LastDate = lastDate;
				_logDirty = true;
			}
		}
		if (now >= _nextLogSave && _logDirty)
		{
			_nextLogSave = now + 15000;
			SaveLog();
		}
	}

	private void ReadDungeon()
	{
		long result = 0L;
		string text = "";
		int result2 = 0;
		try
		{
			ILua lua = _s.Lua;
			if (lua.Ready)
			{
				lua.DoString("\nrawset(_G, '__et_out', '')\npcall(function()\n  local did = Z.StageMgr.GetCurrentDungeonId() or 0\n  local name, diff = '', 0\n  if did ~= 0 then\n    pcall(function() local r = Z.TableMgr.GetTable('DungeonsTableMgr').GetRow(did, true); if r ~= nil then name = r.Name end end)\n    pcall(function() diff = Z.ContainerMgr.DungeonSyncData.dungeonSceneInfo.difficulty or 0 end)\n  end\n  name = tostring(name):gsub('[\\t\\r\\n]', ' ')\n  rawset(_G, '__et_out', tostring(did) .. '\\t' .. name .. '\\t' .. tostring(diff))\nend)\n");
				string[] array = (lua.ReadGlobalString("__et_out") ?? "").Split('\t');
				if (array.Length >= 3)
				{
					long.TryParse(new string(array[0].TakeWhile((char c) => char.IsDigit(c) || c == '-').ToArray()), out result);
					text = array[1];
					int.TryParse(new string(array[2].TakeWhile(char.IsDigit).ToArray()), out result2);
				}
			}
		}
		catch
		{
		}
		if (result == 12000 || text.Contains("로비"))
		{
			result = 0L;
		}
		if (result != _did)
		{
			SaveLog();
			_records.Clear();
			_runSeen.Clear();
			_runKeys.Clear();
			_did = result;
			_dname = text;
			_diff = result2;
			_logFile = "";
			if (result != 0L)
			{
				string text2 = text.Replace(' ', '_');
				char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
				foreach (char oldChar in invalidFileNameChars)
				{
					text2 = text2.Replace(oldChar, '_');
				}
				_logFile = $"monsters_{result}_{text2}.tsv";
				LoadLog();
			}
		}
		else
		{
			_diff = result2;
		}
	}

	private void LoadLog()
	{
		try
		{
			byte[] array = _s.Data.Read(_logFile);
			if (array == null)
			{
				return;
			}
			string[] array2 = Encoding.UTF8.GetString(array).Split('\n');
			for (int i = 0; i < array2.Length; i++)
			{
				string[] array3 = array2[i].TrimEnd('\r').Split('\t');
				if (array3.Length >= 9 && int.TryParse(array3[0], out var result))
				{
					int.TryParse(array3[1], out var result2);
					long.TryParse(array3[4], out var result3);
					int.TryParse(array3[5], out var result4);
					int.TryParse(array3[6], out var result5);
					_records[result + "|" + result2] = new MobRecord
					{
						ConfigId = result,
						Diff = result2,
						Name = array3[2],
						Rank = array3[3],
						MaxHp = result3,
						Seen = result4,
						Runs = result5,
						FirstPos = array3[7],
						LastDate = array3[8]
					};
				}
			}
		}
		catch
		{
		}
	}

	private void SaveLog()
	{
		if (!_logDirty || _logFile.Length == 0)
		{
			return;
		}
		try
		{
			StringBuilder stringBuilder = new StringBuilder();
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(25, 2, stringBuilder2);
			handler.AppendLiteral("# 엘리트타겟 몬스터 기록  던전 ");
			handler.AppendFormatted(_dname);
			handler.AppendLiteral(" (id=");
			handler.AppendFormatted(_did);
			handler.AppendLiteral(")");
			stringBuilder2.AppendLine(ref handler);
			stringBuilder.AppendLine("설정ID\t단계\t이름\t등급\t최대HP\t누적마릿수\t등장판수\t처음본위치\t마지막확인");
			foreach (MobRecord item in from r in _records.Values
				orderby r.Diff, (!(r.Rank == "보스")) ? ((r.Rank == "엘리트" || r.Rank == "정예") ? 1 : 2) : 0, r.MaxHp descending
				select r)
			{
				stringBuilder.Append(item.ConfigId).Append('\t').Append(item.Diff)
					.Append('\t')
					.Append(item.Name)
					.Append('\t')
					.Append(item.Rank)
					.Append('\t')
					.Append(item.MaxHp)
					.Append('\t')
					.Append(item.Seen)
					.Append('\t')
					.Append(item.Runs)
					.Append('\t')
					.Append(item.FirstPos)
					.Append('\t')
					.Append(item.LastDate)
					.Append('\n');
			}
			_s.Data.Write(_logFile, Encoding.UTF8.GetBytes(stringBuilder.ToString()));
			_logDirty = false;
			foreach (MobRecord value in _records.Values)
			{
				RememberElite(DungeonKey, value.ConfigId, value.Name, value.Rank, value.MaxHp);
			}
		}
		catch (Exception ex)
		{
			_s.Log.Warning("[EliteTarget] save failed: " + ex.Message);
		}
	}

	private static string N(long v)
	{
		return v.ToString("N0", CultureInfo.InvariantCulture);
	}

	private string StatusText()
	{
		if (_api.Problem.Length > 0 && !_api.Ok)
		{
			return L("사용 불가: ") + L(_api.Problem);
		}
		string text = ((!_auto) ? L("꺼짐") : ((!InExtreme) ? L("대기 (극한 던전에서만 동작)") : (_bossOnlyActive ? L("보스전 - 보스만 타겟") : (_bossNear ? L("보스전 중 - 정지") : ((Environment.TickCount64 < _manualUntil) ? L("켜짐 (직접 선택 유지 중)") : L("켜짐"))))));
		string text2 = F("자동 타겟 {0}  ·  범위 {1:0}m  ·  엘리트 {2}", text, _range, _list.Count);
		if (!_api.CanTarget && _api.Ok)
		{
			text2 = text2 + "\n" + L(_api.Problem);
		}
		return text2 + "\n" + F("제외 차단 {0}", L(Guard.Status)) + ((Guard.Excluded.Count > 0) ? F(" · 주변 제외 몹 {0}", Guard.Excluded.Count) : "") + ((Guard.Blocked > 0) ? F(" · 막은 횟수 {0}", Guard.Blocked) : "");
	}

	private string RowText(int i)
	{
		List<Mob> list = _list;
		if (i >= list.Count)
		{
			return "";
		}
		Mob mob = list[i];
		string value = ((mob.Uuid == _locked) ? "▶ " : "   ");
		string value2 = ((mob.Distance >= 0f) ? $"{mob.Distance:0.0}m" : "?m");
		return $"{value}{mob.Name}   {N(mob.Hp)} / {N(mob.MaxHp)}   {value2}";
	}

	private string LogText()
	{
		if (!_logMonsters)
		{
			return L("몬스터 이름 기록 꺼짐");
		}
		if (_did == 0L)
		{
			return L("몬스터 이름 기록: 던전 밖");
		}
		if (!LogAllowed)
		{
			return F("몬스터 이름 기록: 극한 던전 아님 ({0})", _dname);
		}
		int num = _records.Values.Count((MobRecord r) => r.Diff == _diff);
		return F("몬스터 이름 기록: {0} {1}종", _dname, num) + "\n" + _logFile;
	}

	private void LoadConfig()
	{
		try
		{
			_cfg = _s.Config.GetSection("elitetarget");
			_auto = _cfg.Get("auto", defaultValue: false);
			_range = Math.Clamp(_cfg.Get("range_v2", 8f), 1f, 15f);
			_logMonsters = _cfg.Get("log_monsters", defaultValue: false);
			PurgeOldSeason();
			PurgeNonExtreme();
			_anchorOn = _cfg.Get("anchor_on", defaultValue: false);
			_returnWaitSec = Math.Clamp(_cfg.Get("return_wait_sec", 3f), 1f, 600f);
			_waitInput = WaitText();
		}
		catch
		{
		}
	}

	private void Save(string key, object value)
	{
		try
		{
			if (!(value is bool value2))
			{
				if (value is float value3)
				{
					_cfg?.Set(key, value3);
				}
			}
			else
			{
				_cfg?.Set(key, value2);
			}
			_cfg?.Save();
		}
		catch
		{
		}
	}

	private static byte[]? LoadIcon()
	{
		if (_iconCache != null)
		{
			return _iconCache;
		}
		try
		{
			using Stream stream = typeof(Plugin).Assembly.GetManifestResourceStream("icon_elite.png");
			if (stream == null)
			{
				return null;
			}
			using MemoryStream memoryStream = new MemoryStream();
			stream.CopyTo(memoryStream);
			return _iconCache = memoryStream.ToArray();
		}
		catch
		{
			return null;
		}
	}

	private static bool Named(Mob m)
	{
		if (m.Name.Length > 0 && !m.Name.StartsWith("#"))
		{
			return m.Name != "(이름 없음)";
		}
		return false;
	}

	private static int Tier(Prio? prio, Mob m)
	{
		return prio?.Get(m.ConfigId, m.Name) ?? int.MaxValue;
	}

	private Prio? CurrentPriority()
	{
		if (_did == 0L)
		{
			return null;
		}
		Prio prio = Priority(DungeonKey);
		if (prio.Count <= 0)
		{
			return null;
		}
		return prio;
	}

	private Prio Priority(string dungeon)
	{
		if (_prio.TryGetValue(dungeon, out Prio value))
		{
			return value;
		}
		value = new Prio();
		try
		{
			string text = _cfg?.Get("prio3." + dungeon, "");
			if (!string.IsNullOrEmpty(text))
			{
				string[] array = text.Split('\n');
				foreach (string text2 in array)
				{
					int num = text2.IndexOf('\t');
					if (num <= 0 || !int.TryParse(text2.Substring(0, num), out var result) || result < 1)
					{
						continue;
					}
					result = ((result == 99) ? 99 : Math.Min(result, 9));
					string[] array2 = text2.Substring(num + 1).Split(',');
					for (int j = 0; j < array2.Length; j++)
					{
						if (int.TryParse(array2[j].Trim(), out var result2) && result2 > 0)
						{
							value.ById[result2] = result;
						}
					}
				}
			}
			string text3 = _cfg?.Get("prio2." + dungeon, "");
			bool flag = false;
			if (!string.IsNullOrEmpty(text3))
			{
				LoadKnownElites();
				_knownElites.TryGetValue(dungeon, out Dictionary<string, (long, HashSet<int>)> value2);
				string[] array = text3.Split('\n');
				foreach (string text4 in array)
				{
					int num2 = text4.IndexOf('\t');
					if (num2 <= 0 || !int.TryParse(text4.Substring(0, num2), out var result3) || result3 < 1)
					{
						continue;
					}
					result3 = ((result3 == 99) ? 99 : Math.Min(result3, 9));
					string key = text4.Substring(num2 + 1);
					if (value2 != null && value2.TryGetValue(key, out var value3) && value3.Item2.Count > 0)
					{
						foreach (int item2 in value3.Item2)
						{
							if (!value.ById.ContainsKey(item2))
							{
								value.ById[item2] = result3;
							}
						}
						flag = true;
					}
					else
					{
						value.ByName[key] = result3;
					}
				}
			}
			if (DefaultExcludedIds.TryGetValue(dungeon, out int[] value4))
			{
				string key2 = "defex2." + dungeon;
				IConfigSection? cfg = _cfg;
				if (cfg == null || !cfg.Get(key2, defaultValue: false))
				{
					int[] array3 = value4;
					foreach (int key3 in array3)
					{
						if (!value.ById.ContainsKey(key3))
						{
							value.ById[key3] = 99;
						}
					}
					_prio[dungeon] = value;
					try
					{
						_cfg?.Set(key2, value: true);
					}
					catch
					{
					}
					flag = true;
				}
			}
			if (DefaultTierIds.TryGetValue(dungeon, out (int, int[])[] value5))
			{
				string key4 = "defprio2." + dungeon;
				IConfigSection? cfg2 = _cfg;
				if (cfg2 == null || !cfg2.Get(key4, defaultValue: false))
				{
					(int, int[])[] array4 = value5;
					for (int i = 0; i < array4.Length; i++)
					{
						(int, int[]) tuple = array4[i];
						int item = tuple.Item1;
						int[] array3 = tuple.Item2;
						foreach (int key5 in array3)
						{
							if (!value.ById.ContainsKey(key5))
							{
								value.ById[key5] = item;
							}
						}
					}
					try
					{
						_cfg?.Set(key4, value: true);
					}
					catch
					{
					}
					flag = true;
				}
			}
			_prio[dungeon] = value;
			if (flag)
			{
				SavePriority(dungeon);
			}
		}
		catch
		{
		}
		_prio[dungeon] = value;
		return value;
	}

	private void SavePriority(string dungeon)
	{
		Prio prio = Priority(dungeon);
		try
		{
			IEnumerable<string> values = from kv in prio.ById
				group kv by kv.Value into g
				select g.Key + "\t" + string.Join(",", g.Select((KeyValuePair<int, int> kv) => kv.Key));
			_cfg?.Set("prio3." + dungeon, string.Join("\n", values));
			_cfg?.Set("prio2." + dungeon, string.Join("\n", prio.ByName.Select<KeyValuePair<string, int>, string>((KeyValuePair<string, int> kv) => kv.Value + "\t" + kv.Key)));
			_cfg?.Save();
		}
		catch
		{
		}
	}

	private void RememberElite(string dungeon, int id, string name, string rank, long maxHp)
	{
		dungeon = dungeon.Trim();
		if ((!(rank != "엘리트") || !(rank != "정예") || IsExtra(dungeon, id)) && id > 0 && name.Length != 0 && !name.StartsWith("#") && dungeon.Length != 0)
		{
			if (!_knownElites.TryGetValue(dungeon, out Dictionary<string, (long, HashSet<int>)> value))
			{
				value = (_knownElites[dungeon] = new Dictionary<string, (long, HashSet<int>)>());
			}
			if (!value.TryGetValue(name, out var value2))
			{
				value2 = (0L, new HashSet<int>());
			}
			value2.Item2.Add(id);
			value[name] = (Math.Max(value2.Item1, maxHp), value2.Item2);
		}
	}

	private void LoadKnownElites()
	{
		if (_knownLoaded)
		{
			return;
		}
		_knownLoaded = true;
		try
		{
			foreach (string item in _s.Data.List("monsters_"))
			{
				byte[] array = _s.Data.Read(item);
				if (array == null)
				{
					continue;
				}
				string[] array2 = Encoding.UTF8.GetString(array).Split('\n');
				if (array2.Length == 0)
				{
					continue;
				}
				string text = array2[0];
				int num = text.IndexOf("던전 ", StringComparison.Ordinal);
				int num2 = text.LastIndexOf(" (id=", StringComparison.Ordinal);
				if (num < 0 || num2 <= num)
				{
					continue;
				}
				string text2 = text.Substring(num + 3, num2 - num - 3).Trim();
				int num3 = text.IndexOf(')', num2);
				if (num3 > num2 && long.TryParse(text.Substring(num2 + 5, num3 - num2 - 5), out var result))
				{
					text2 = SeasonKey(result, text2) ?? text2;
				}
				string[] array3 = array2;
				for (int i = 0; i < array3.Length; i++)
				{
					string[] array4 = array3[i].TrimEnd('\r').Split('\t');
					if (array4.Length >= 9 && int.TryParse(array4[0], out var result2))
					{
						long.TryParse(array4[4], out var result3);
						RememberElite(text2, result2, array4[2], array4[3], result3);
					}
				}
			}
		}
		catch (Exception ex)
		{
			_s.Log.Warning("[EliteTarget] load elites: " + ex.Message);
		}
	}

	private string SelectedDungeon()
	{
		string[] item = Categories[Math.Clamp(_setCat, 0, Categories.Length - 1)].Dungeons;
		return item[Math.Clamp(_setDungeon, 0, item.Length - 1)];
	}

	private void RefreshSettingRows()
	{
		LoadKnownElites();
		foreach (MobRecord value2 in _records.Values)
		{
			RememberElite(DungeonKey, value2.ConfigId, value2.Name, value2.Rank, value2.MaxHp);
		}
		string text = SelectedDungeon();
		_knownElites.TryGetValue(text, out Dictionary<string, (long, HashSet<int>)> value);
		if (value == null)
		{
			value = new Dictionary<string, (long, HashSet<int>)>();
		}
		Prio prio = Priority(text);
		List<(string, long, int, int, int[])> list = new List<(string, long, int, int, int[])>();
		HashSet<int> hashSet = new HashSet<int>();
		foreach (KeyValuePair<string, (long, HashSet<int>)> item in value)
		{
			list.Add((item.Key, item.Value.Item1, item.Value.Item2.Count, prio.GetRow(item.Value.Item2, item.Key), item.Value.Item2.ToArray()));
			hashSet.UnionWith(item.Value.Item2);
		}
		foreach (KeyValuePair<int, int> item2 in prio.ById)
		{
			if (!hashSet.Contains(item2.Key))
			{
				list.Add(("#" + item2.Key, 0L, 1, item2.Value, new int[1] { item2.Key }));
			}
		}
		foreach (KeyValuePair<string, int> item3 in prio.ByName)
		{
			if (!value.ContainsKey(item3.Key))
			{
				list.Add((item3.Key, 0L, 0, item3.Value, Array.Empty<int>()));
			}
		}
		_setRows = (from r in list
			orderby r.Item4, r.Item2 descending
			select r).ToList();
	}

	private void SetTier(int i, int delta, bool clear = false)
	{
		List<(string, long, int, int, int[])> setRows = _setRows;
		if (i < 0 || i >= setRows.Count)
		{
			return;
		}
		string dungeon = SelectedDungeon();
		Prio prio = Priority(dungeon);
		(string, long, int, int, int[]) tuple = setRows[i];
		int item = tuple.Item4;
		int num;
		if (clear)
		{
			num = 0;
		}
		else if (delta == 99)
		{
			num = 99;
		}
		else
		{
			int num2 = ((item != int.MaxValue && item != 99) ? item : 0);
			num = ((num2 == 0) ? 1 : Math.Clamp(num2 + delta, 1, 9));
		}
		prio.ByName.Remove(tuple.Item1);
		if (tuple.Item5.Length == 0)
		{
			if (num != 0)
			{
				prio.ByName[tuple.Item1] = num;
			}
		}
		else
		{
			int[] item2 = tuple.Item5;
			foreach (int key in item2)
			{
				if (num == 0)
				{
					prio.ById.Remove(key);
				}
				else
				{
					prio.ById[key] = num;
				}
			}
		}
		SavePriority(dungeon);
		RefreshSettingRows();
	}

	private void ResetPriority()
	{
		Priority(SelectedDungeon()).Clear();
		SavePriority(SelectedDungeon());
		RefreshSettingRows();
	}

	private string SettingRowText(int i)
	{
		List<(string, long, int, int, int[])> setRows = _setRows;
		if (i >= setRows.Count)
		{
			return "";
		}
		(string, long, int, int, int[]) tuple = setRows[i];
		string value = ((tuple.Item4 == int.MaxValue) ? " - " : ((tuple.Item4 == 99) ? L("제외") : F("{0}순위", tuple.Item4)));
		string text = ((tuple.Item2 > 0) ? N(tuple.Item2) : L("아직 수집 안 됨"));
		string text2 = ((tuple.Item3 > 1) ? F("  (같은 이름 {0}종)", tuple.Item3) : "");
		return $"[{value}] {tuple.Item1}   " + F("최대HP {0}", text) + text2;
	}

	private string SettingHeader()
	{
		string text = SelectedDungeon();
		string text2 = DungeonDisplay(text);
		if (_setRows.Count == 0)
		{
			return text2 + ": " + L("수집된 엘리트 없음 (이 던전을 돌면 자동으로 추가돼요)");
		}
		return text2 + ": " + ((Priority(text).Count > 0) ? L("순위 숫자가 작을수록 먼저 · 같은 숫자는 현재 HP 큰 쪽 · '-'는 맨 뒤") : L("아직 순위 없음 → 현재 HP 큰 순으로 타겟"));
	}

	private void BuildSettings()
	{
		Func<ColorRgba?> color = () => _s.Theme.Colors.TextMuted;
		HudElement[] array = new HudElement[12];
		for (int num = 0; num < 12; num++)
		{
			int i = num;
			array[num] = new RowElement(new HudElement[5]
			{
				new TextElement(() => SettingRowText(i), null, Emphasis: false, 300f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
				new ButtonElement(() => "−", delegate
				{
					SetTier(i, -1);
				}, () => i < _setRows.Count, null, null, 28f),
				new ButtonElement(() => "+", delegate
				{
					SetTier(i, 1);
				}, () => i < _setRows.Count, null, null, 28f),
				new ButtonElement(() => "×", delegate
				{
					SetTier(i, 0, clear: true);
				}, () => i < _setRows.Count && _setRows[i].Tier != int.MaxValue, null, null, 28f),
				new ButtonElement(() => L("제외"), delegate
				{
					SetTier(i, 99);
				}, () => i < _setRows.Count && _setRows[i].Tier != 99, null, null, 44f)
			}, 6f, RowJustify.Left);
		}
		HudElement root = new ColumnElement(new HudElement[6]
		{
			new RowElement(new HudElement[2]
			{
				new ButtonElement(() => L(Categories[_setCat].Category) + " ⇄", delegate
				{
					_setCat = (_setCat + 1) % Categories.Length;
					_setDungeon = 0;
					RefreshSettingRows();
				}, () => true, null, null, 80f),
				new DropdownElement(() => _setDungeon, delegate
				{
					LoadDungeonDisplay();
					return Categories[_setCat].Dungeons.Select(DungeonDisplay).ToArray();
				}, delegate(int setDungeon)
				{
					_setDungeon = setDungeon;
					RefreshSettingRows();
				}, 240f)
			}, 8f, RowJustify.Left),
			new TextElement(SettingHeader, null, Emphasis: false, 460f),
			new ListElement(() => Math.Min(_setRows.Count, 12), array),
			new SeparatorElement(),
			new RowElement(new HudElement[2]
			{
				new ButtonElement(() => L("HP순으로 초기화"), ResetPriority, () => Priority(SelectedDungeon()).Count > 0, null, null, 130f),
				new ButtonElement(() => L("새로고침"), RefreshSettingRows, null, null, null, 90f)
			}, 8f, RowJustify.Left),
			new TextElement(() => L("− 는 순위를 올리고(숫자↓) + 는 내림(숫자↑), × 는 해제, 제외는 절대 타겟 안 함(× 로 풀기). 같은 이름은 한 줄로 묶여 같은 순위. 이름 없는 개체(#숫자)는 타겟하지 않아요."), color, Emphasis: false, 460f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: false)
		}, 6f);
		_settings = _s.Windows.Register(new WindowRegistration(new WindowSpec("elitetarget.settings", L("극한 엘리트타겟") + " · " + L("던전 설정"), new WindowRect((float)_s.Framework.ScreenWidth - 900f, 320f, 480f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
		{
			Draggable = true,
			Closable = true,
			StartVisible = false,
			ShouldRender = () => _s.ClientState.Phase == GamePhase.World
		}, root, null, null, delegate
		{
			_settings?.SetVisible(visible: false);
		}));
	}

	private void OpenSettings()
	{
		for (int i = 0; i < Categories.Length; i++)
		{
			int num = Array.IndexOf(Categories[i].Dungeons, DungeonKey);
			if (num >= 0)
			{
				_setCat = i;
				_setDungeon = num;
				break;
			}
		}
		RefreshSettingRows();
		_settings?.SetVisible(visible: true);
	}

	private HudElement Switch(string label, Func<bool> get, Action<bool> set)
	{
		return Switch(() => L(label), get, set);
	}

	private static HudElement Switch(Func<string> labelFn, Func<bool> get, Action<bool> set)
	{
		return new RowElement(new HudElement[2]
		{
			new ToggleElement(() => "", get, set),
			new TextElement(() => labelFn())
		}, 8f, RowJustify.Left);
	}

	private void BuildUi()
	{
		try
		{
			Func<ColorRgba?> color = () => _s.Theme.Colors.TextMuted;
			HudElement[] array = new HudElement[8];
			for (int num = 0; num < 8; num++)
			{
				int i = num;
				array[num] = new SelectableElement(new TextElement(() => RowText(i), null, Emphasis: false, 360f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true), delegate
				{
					ClickRow(i);
				}, () => i < _list.Count && _list[i].Uuid == _locked);
			}
			HudElement elite = new ColumnElement(new HudElement[11]
			{
				new TextElement(StatusText, null, Emphasis: true, 360f),
				Switch("자동 타겟 (극한 던전에서만 · 범위 안 엘리트 중 HP 가장 큰 대상, 보스 근처에선 정지)", () => _auto, delegate(bool v)
				{
					_auto = v;
					Save("auto", v);
				}),
				new RowElement(new HudElement[2]
				{
					new TextElement(() => F("범위 {0:0}m", _range), null, Emphasis: false, 70f),
					new SliderElement(() => _range, delegate(float v)
					{
						_range = (float)Math.Round(v);
						Save("range_v2", _range);
					}, 1f, 15f)
					{
						Width = 260f
					}
				}, 8f),
				new RowElement(new HudElement[2]
				{
					new ButtonElement(() => L("던전 설정 (엘리트 우선순위)"), OpenSettings, null, null, null, 200f),
					new TextElement(() => (CurrentPriority() == null) ? "" : L("이 던전: 우선순위 적용 중"), color, Emphasis: false, 150f)
				}, 8f, RowJustify.Left),
				new SeparatorElement(),
				new TextElement(() => (_list.Count != 0) ? ((CurrentPriority() == null) ? L("엘리트 · 현재 HP 큰 순 (클릭하면 고정)") : L("엘리트 · 우선순위 → HP 순 (클릭하면 고정)")) : L("범위 안에 엘리트 없음 (타겟을 건드리지 않음)"), color, Emphasis: false, 360f),
				new ListElement(() => Math.Min(_list.Count, 8), array),
				new SeparatorElement(),
				Switch("극한 던전 몬스터 이름 기록", () => _logMonsters, delegate(bool v)
				{
					_logMonsters = v;
					Save("log_monsters", v);
				}),
				new TextElement(LogText, color, Emphasis: false, 360f),
				new TextElement(() => L("저장 위치: ") + "stellar\\plugindata\\stellar.toolkit.data\\", color, Emphasis: false, 360f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: false)
			}, 6f);
			HudElement root = new ColumnElement(new HudElement[3]
			{
				new RowElement(new HudElement[2]
				{
					new ButtonElement(() => L("엘리트 타겟"), delegate
					{
						_helperTab = "elite";
					}, null, MenuButtonStyle.Outline, () => _helperTab == "elite", 120f),
					new ButtonElement(() => L("기믹 안내"), delegate
					{
						_helperTab = "gimmick";
					}, null, MenuButtonStyle.Outline, () => _helperTab == "gimmick", 120f)
				}, 8f, RowJustify.Left),
				new ConditionalElement(() => _helperTab == "elite", elite),
				new ConditionalElement(() => _helperTab == "gimmick", _gimmick?.Panel() ?? new TextElement(() => ""))
			}, 8f);
			_window = _s.Windows.Register(new WindowRegistration(new WindowSpec("elitetarget.main", L("극한 도우미"), new WindowRect((float)_s.Framework.ScreenWidth - 400f, 320f, 380f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
			{
				Draggable = true,
				Closable = true,
				StartVisible = false,
				ShouldRender = () => _s.ClientState.Phase == GamePhase.World
			}, root, null, null, delegate
			{
				_window?.SetVisible(visible: false);
			}));
			HudElement root2 = new ColumnElement(new HudElement[5]
			{
				new RowElement(new HudElement[2]
				{
					new ButtonElement(() => (!_hasAnchor) ? L("자리 고정") : L("다시 고정"), SetAnchor, null, null, null, 110f),
					new ButtonElement(() => L("고정 해제"), ClearAnchor, () => _hasAnchor, null, null, 90f)
				}, 8f, RowJustify.Left),
				Switch("주변에 엘리트가 없으면 고정 자리로 돌아가기", () => _anchorOn, delegate(bool v)
				{
					_anchorOn = v;
					Save("anchor_on", v);
					if (!v)
					{
						StopReturn("");
					}
				}),
				new RowElement(new HudElement[4]
				{
					new TextElement(() => L("복귀 대기 (초)"), null, Emphasis: false, 110f),
					new InputElement(() => _waitInput, delegate(string v)
					{
						_waitInput = v ?? "";
						ApplyWait();
					}, 70f, delegate(string v)
					{
						_waitInput = v ?? "";
					})
					{
						SingleLine = true
					},
					new ButtonElement(() => L("적용"), ApplyWait, null, null, null, 60f),
					new TextElement(() => F("현재 {0}초", WaitText()), color, Emphasis: false, 90f)
				}, 8f, RowJustify.Left),
				new TextElement(AnchorText, color, Emphasis: false, 360f),
				new TextElement(() => F("15m 안 엘리트·보스가 {0}초간 없으면 출발, 길찾기 없이 직진 (막히면 멈춤)", WaitText()), color, Emphasis: false, 360f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: false)
			}, 6f);
			_fieldWindow = _s.Windows.Register(new WindowRegistration(new WindowSpec("toolkit.field", L("필드 방치 위치고정"), new WindowRect((float)_s.Framework.ScreenWidth - 400f, 220f, 380f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
			{
				Draggable = true,
				Closable = true,
				StartVisible = false,
				ShouldRender = () => _s.ClientState.Phase == GamePhase.World
			}, root2, null, null, delegate
			{
				_fieldWindow?.SetVisible(visible: false);
			}));
			BuildSettings();
			BuildHub();
			_patch ??= new PatchNotes(_s, L, CurLang);
			_patch.Build();
		}
		catch (Exception ex)
		{
			_s.Log.Warning("[EliteTarget] panel unavailable: " + (ex.InnerException?.Message ?? ex.Message));
		}
	}

	private void MotionTick(long now)
	{
		if (_keyUpAt != 0L && now >= _keyUpAt)
		{
			Keys.Up();
			_keyUpAt = 0L;
		}
		if (now >= _nextMotion)
		{
			_nextMotion = now + 50;
			bool flag = false;
			bool flag2 = false;
			try
			{
				flag = _s.ClientState.Phase == GamePhase.World;
			}
			catch
			{
			}
			try
			{
				flag2 = (_s.ClientState.UiState & GameUIState.Loading) != 0;
			}
			catch
			{
			}
			if (_hasAnchor)
			{
				AnchorTick(now, flag, flag2);
			}
		}
	}

	private static HttpClient NewClient()
	{
		HttpClient httpClient = new HttpClient();
		httpClient.Timeout = TimeSpan.FromSeconds(30.0);
		httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("BPSR-Toolkit/3.7.9.9");
		return httpClient;
	}

	private static bool Allowed(Uri? u)
	{
		if (u != null && u.Scheme == "https")
		{
			return AllowedHosts.Contains(u.Host.ToLowerInvariant());
		}
		return false;
	}

	private void CheckUpdate()
	{
		if (_updChecked)
		{
			return;
		}
		_updChecked = true;
		try
		{
			byte[] lv = _s.Data.Read("last_version.txt");
			string last = (lv != null) ? Encoding.UTF8.GetString(lv).Trim() : "";
			_updApplied = last.Length > 0 && CoreSig.Compare("4.0.0", last) > 0;
			if (last != "4.0.0")
			{
				_s.Data.Write("last_version.txt", Encoding.UTF8.GetBytes("4.0.0"));
			}
		}
		catch
		{
		}
		if (_updApplied)
		{
			_updState = 2;
		}
		if (CoreDir.Length == 0)
		{
			_updText = "v3.7.0";
			return;
		}
		_updText = _updApplied ? F("v{0} 업데이트 적용됨 · 새 버전 확인 중…", "4.0.0") : F("v{0} · 업데이트 확인 중…", "4.0.0");
		Task.Run(async delegate
		{
			_ = 1;
			try
			{
				using HttpClient h = NewClient();
				HttpResponseMessage httpResponseMessage = await h.GetAsync("https://api.github.com/repos/Atriel1999/bpsr_comprehensive-tool/releases/latest");
				if (!httpResponseMessage.IsSuccessStatusCode)
				{
					_updText = F("v{0} · 업데이트 확인 실패 ({1})", "4.0.0", (int)httpResponseMessage.StatusCode);
					return;
				}
				string json = await httpResponseMessage.Content.ReadAsStringAsync();
				string text = (MiniJson.Str(json, "tag_name") ?? "").TrimStart('v');
				List<string> source = MiniJson.All(json, "browser_download_url");
				string text2 = source.FirstOrDefault((string u) => u.EndsWith("/core.bin")) ?? "";
				string text3 = source.FirstOrDefault((string u) => u.EndsWith("/core.sig")) ?? "";
				string text4 = (MiniJson.Str(json, "body") ?? "").Replace("\r", "");
				if (text.Length == 0 || text2.Length == 0 || text3.Length == 0)
				{
					_updText = _updApplied ? F("v{0} 업데이트 적용됨 · 최신", "4.0.0") : F("v{0} · 최신", "4.0.0");
					return;
				}
				if (CoreSig.Compare(text, "4.0.0") <= 0)
				{
					_updText = _updApplied ? F("v{0} 업데이트 적용됨 · 최신", "4.0.0") : F("v{0} · 최신", "4.0.0");
					return;
				}
				_updVer = text;
				_updBin = text2;
				_updSig = text3;
				_updNote = string.Join(" · ", (from x in text4.Split('\n')
					select x.Trim().TrimStart('-', '*', ' ') into x
					where x.Length > 0
					select x).Take(3));
				_updText = F("새 버전 v{0} 있음 (지금 v{1}) · 업데이트를 누르세요", text, "4.0.0");
				_updState = 1;
			}
			catch (Exception ex)
			{
				_updText = F("v{0} · 업데이트 확인 실패", "4.0.0");
				try
				{
					_s.Log.Warning("[종합툴] update check: " + ex.Message);
				}
				catch
				{
				}
			}
		});
	}

	private void DoUpdate()
	{
		if (_updBusy || _updReady || _updVer.Length == 0)
		{
			return;
		}
		_updBusy = true;
		_updText = F("v{0} 받는 중…", _updVer);
		string ver = _updVer;
		string binUrl = _updBin;
		string sigUrl = _updSig;
		Task.Run((Func<Task?>)async delegate
		{
			_ = 1;
			try
			{
				HttpClient h = NewClient();
				try
				{
					byte[] bin = await Get(binUrl);
					Encoding uTF = Encoding.UTF8;
					string text = uTF.GetString(await Get(sigUrl));
					string text2 = CoreSig.Verify(bin, text);
					if (text2 == null)
					{
						_updText = L("서명이 맞지 않아 업데이트하지 않았어요");
						_updState = 3;
						return;
					}
					if (CoreSig.Compare(text2, ver) != 0)
					{
						_updText = L("버전이 맞지 않아 업데이트하지 않았어요");
						_updState = 3;
						return;
					}
					string coreDir = CoreDir;
					string text3 = Path.Combine(coreDir, "core.bin.tmp");
					string text4 = Path.Combine(coreDir, "core.sig.tmp");
					File.WriteAllBytes(text3, bin);
					File.WriteAllText(text4, text);
					File.Copy(text3, Path.Combine(coreDir, "core.bin"), overwrite: true);
					File.Copy(text4, Path.Combine(coreDir, "core.sig"), overwrite: true);
					try
					{
						File.Delete(text3);
						File.Delete(text4);
					}
					catch
					{
					}
					_updReady = true;
					_updText = F("v{0} 받음 · 게임을 껐다 켜면 적용돼요", text2);
					_updState = 1;
				}
				finally
				{
					if (h != null)
					{
						((IDisposable)h).Dispose();
					}
				}
				async Task<byte[]> Get(string url)
				{
					Uri uri = new Uri(url);
					if (!Allowed(uri))
					{
						throw new Exception("허용되지 않은 주소 " + uri.Host);
					}
					HttpResponseMessage obj2 = await h.GetAsync(uri);
					if (!Allowed(obj2.RequestMessage?.RequestUri))
					{
						throw new Exception("허용되지 않은 주소로 이동됨");
					}
					obj2.EnsureSuccessStatusCode();
					return await obj2.Content.ReadAsByteArrayAsync();
				}
			}
			catch (Exception ex)
			{
				_updText = F("업데이트 실패: {0}", ex.Message);
				_updState = 3;
			}
			finally
			{
				_updBusy = false;
			}
		});
	}

	private HudElement UpdateRow()
	{
		return new RowElement(new HudElement[2]
		{
			new TextElement(() => _updText, () => _updState switch
			{
				1 => UpdAmber,
				2 => StatusOn,
				3 => UpdRed,
				_ => MenuMuted(),
			}, Emphasis: false, 316f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: false),
			new ConditionalElement(() => _updVer.Length > 0 && !_updReady, new ButtonElement(() => (!_updBusy) ? L("업데이트") : L("받는 중…"), DoUpdate, () => !_updBusy, null, null, 90f))
		}, 8f, RowJustify.Left);
	}

	private HudElement UpdateNoteRow()
	{
		return new TextElement(() => (_updVer.Length <= 0 || _updReady || _updNote.Length <= 0) ? "" : _updNote, () => MenuMuted(), Emphasis: false, 416f, TextAlign.Left, Shadow: false, 11, 1, NoWrap: false);
	}
}
