using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using Il2CppSystem.Collections.Generic;
using Panda.ZGame;
using Panda.ZInput;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Plugins;
using Stellar.Abstractions.Services;
using UnityEngine;
using Zproto;
using ZUtil;
using ZUtil.Pool.Collections;

namespace PassionTrace;

// Input helper made by a guild member (PassionTrace v1.0), added to the toolkit at their request (2026-12-27).
// Same behavior as the standalone plugin; the launcher entry, window ids, hub card hooks and presets (InputHelper.Presets.cs) differ.
internal sealed partial class InputHelper : IDisposable
{
	private enum CdState : byte
	{
		Unread,
		Ready,
		Cooling,
		Unknown
	}

	private bool listening;

	private bool listenFailed;

	[ThreadStatic]
	private static int helperDepth;

	private static InputHelper? receiver;

	private Harmony? listener;

	private MethodInfo? fire;

	private MethodInfo? observer;

	private double nextIdleCheck;

	private int priorityIndex = -1;

	private int lastPriority = -1;

	private int lastSource = -1;

	private int lastTarget = -1;

	private string? routeText;

	private string buffPreview = "버프 ID를 입력하세요";

	private double nextBuffPreview;

	private static readonly string[] keys = new string[7] { "평타 (왼클릭)", "1번 스킬", "2번 스킬", "3번 스킬", "4번 스킬", "5번 스킬", "메기도 (리무루)" };

	private static readonly string[] kinds = new string[11] { "버프 보유", "버프 미보유", "슬롯 스킬 ID 일치", "슬롯 쿨타임 중", "디바인 아처 (게이지)", "스톰블레이드 (번개의 인장)", "스톰블레이드 (전하 씨앗)", "스톰블레이드 (도의)", "윈드 나이트 (용기)", "윈드 나이트 (예리함)", "리무루 (코어)" };

	private IWindowControl? editor;

	private bool editOpen;

	private int key;

	private int kind;

	private int source;

	private int minimum = 1;

	private string from = "";

	private string hint = "";

	private Rule draft = new Rule();

	private static readonly string[] comparisons = new string[4] { "이상 (≥)", "이하 (≤)", "초과 (>)", "미만 (<)" };

	private static readonly string[] symbols = new string[4] { "≥", "≤", ">", "<" };

	private string threshold = "100";

	private string gaugeText = "조회 대기";

	private const int LightEnergy = 22001;

	private int comparison;

	private int currentEnergy = -1;

	private bool sampled;

	private bool reported;

	private double nextPreview;

	private bool scanEnergy;

	private int previousPreview = int.MinValue;

	private static readonly string[][] topics = new string[5][]
	{
		new string[6] { "열정발산 자동종료", "비트 퍼포머의 일반·격앙 열정 발산에 적용됩니다.", "시전을 감지하면 같은 스킬을 다시 눌러", "풀차징 전에 종료 동작을 요청합니다.", "수동 시전과 자동전투 시전 모두 감지합니다.", "직접 4번을 다시 누르면 자동 요청을 멈춥니다." },
		new string[6] { "스킬 반복 입력", "반복할 번호를 켜고 해당 숫자 키를 길게 누르세요.", "게임 창이 활성화된 동안 설정 간격으로 반복합니다.", "간격은 25~100ms 사이에서 5ms씩 조절합니다.", "번호 아래 buff에서 조건과 대체 키를 설정합니다.", "조건 편집 중에는 반복 입력이 잠시 멈춥니다." },
		new string[6] { "자동전투 조건부 입력", "번호 아래 buff에서 규칙을 켜고 저장하세요.", "H를 켠 뒤 적대 몬스터를 타겟팅하고 AI가", "스킬을 쓰면 같은 대상에 조건부 입력을 유지합니다.", "사망·해제·대상 변경 시 멈추고 다음 대상에서", "새 AI 스킬 신호를 기다립니다. 수동 반복은 별도입니다." },
		new string[6] { "리무루 모드", "변신 중 자동전투에서 스킬 순서를 대신 정합니다.", "켜져 있으면 변신 중에는 프리셋 규칙이 쉽니다.", "게임 자동전투 설정은 평타만 켜 두세요.", "H를 켜고 몬스터를 타겟으로 잡으면 시작합니다.", "숫자 키, WASD, 점프를 누르는 동안에는 멈춥니다." },
		new string[6] { "이그레우스 다시 쓰기", "이그레우스를 끼고 있을 때만 작동합니다.", "염광 관류를 쓰고 분신이 사라지면", "변신을 풀고 이그레우스를 쓴 뒤 다시 변신합니다.", "이그레우스와 변신이 준비됐을 때만 풉니다.", "끄면 변신을 풀지 않습니다." }
	};

	private IWindowControl? menuHelp;

	private int topic = -1;

	private readonly IPluginServices api;

	private readonly ICombatSnapshot service;

	private IWindowControl? panel;

	private bool visible;

	private bool normalSent;

	private readonly Enhanced tap = new Enhanced();

	private readonly Game game = new Game();

	private string lastAction = "대기 중";

	private IUpdateRateScope? rate;

	private IUpdateRateScope? fast;

	private bool enabled;

	private bool disposed;

	private readonly Stopwatch clock = new Stopwatch();

	private readonly System.Collections.Generic.Dictionary<int, long> seen = new System.Collections.Generic.Dictionary<int, long>();

	private readonly Burst burst = new Burst();

	private long previous;

	private bool ready;

	private bool focused;

	private bool baseline = true;

	private readonly Func<double> getTime;

	private readonly Func<bool> canPress;

	private readonly Action<string> message;

	private readonly Action<int> onPress;

	private bool enhancedUnavailable;

	private System.Collections.Generic.List<Rule> rows = new System.Collections.Generic.List<Rule>();

	private int rowIndex;

	private bool editingRule;

	private bool groupEnabled;

	private bool showHelp;

	private IWindowControl? helpPanel;

	private long profileId = -1L;

	private string prefs = "";

	private double nextProfileCheck;

	private bool invalidProfile;

	private Settings cfg = new Settings();

	private static readonly string legacyPrefs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PassionTrace", "InputHelper.json");

	private string repeatState = "대기";

	private string saveError = "";

	private readonly double[] due = new double[6];

	private readonly int[] originalSkill = new int[6];

	private readonly int[] matched = new int[6];

	private readonly int[] ids = new int[7];

	private int heldMask;

	private readonly System.Collections.Generic.Dictionary<int, int> stackIndex = new System.Collections.Generic.Dictionary<int, int>(64);

	private bool indexed;

	private bool unavailable;

	private static readonly KeyCode[] physicalKeys = new KeyCode[6]
	{
		KeyCode.Mouse0,
		KeyCode.Alpha1,
		KeyCode.Alpha2,
		KeyCode.Alpha3,
		KeyCode.Alpha4,
		KeyCode.Alpha5
	};

	private static readonly string[] activeLabels = (from mask in Enumerable.Range(0, 64)
		select string.Join(", ", from i in Enumerable.Range(0, 6)
			where (mask & (1 << i)) != 0
			select (i != 0) ? i.ToString() : "평타") + " 누르는 중").ToArray();

	private bool unavailableOverload;

	private readonly CdState[] watchedCooldowns = new CdState[7];

	private System.Collections.Generic.IReadOnlyList<SkillCooldown>? frameCooldowns;

	private bool cooldownWarning;

	private bool automaticSource;

	private int battleMask;

	private readonly int[] observed = new int[7];

	private static readonly int[] kindOrder = new int[11] { 0, 1, 2, 4, 3, 5, 6, 7, 8, 9, 10 };

	private static readonly string[] stormNames = new string[6] { "번개의 인장", "전하 씨앗", "도의", "용기", "예리함", "코어" };

	private static readonly int[] stormIds = new int[6] { 12041, 2200182, 12051, 14011, 14001, 28011 };

	private static readonly int[] limits = new int[6] { 6, 20, 250, 130, 6, 6 };

	private int windMax = -1;

	private double nextStorm;

	private string stormText = "조회 대기";

	private System.Collections.Generic.Dictionary<int, int>? stormCache;

	private long aiTarget;

	private long activeTarget;

	private bool targetWarning;

	private const string NoLock = "타겟 대기";

	private string lastRoute
	{
		get
		{
			if (lastSource < 0)
			{
				return "기록 없음";
			}
			if (routeText != null)
			{
				return routeText;
			}
			string text = ((lastTarget == 0) ? "평타 요청" : ((lastTarget < 0) ? "요청 불가" : ((lastTarget == 6) ? "메기도 요청" : (lastTarget + "번 요청"))));
			return routeText = ((lastPriority >= 0) ? $"{lastSource}번 규칙 {lastPriority + 1}" : $"{lastSource}번") + " → " + text;
		}
	}

	public bool Running => enabled || cfg.Repeat || cfg.BattleRules || cfg.Rimuru || ModesOn;

	public string CardStatus()
	{
		if (ModesOn)
		{
			return "직업 모드 켜짐";
		}
		if (cfg.Rimuru)
		{
			return "리무루 모드 켜짐";
		}
		if (cfg.BattleRules)
		{
			return "자동전투 규칙 켜짐";
		}
		if (cfg.Repeat)
		{
			return "반복 입력 켜짐";
		}
		return enabled ? "자동종료 켜짐" : "꺼짐";
	}

	private double Now => clock.Elapsed.TotalMilliseconds;

	private int StormLimit
	{
		get
		{
			if (kind < 8 || windMax <= 0)
			{
				int num = kind;
				if (num < 5 || num > 10)
				{
					return 300;
				}
				return limits[kind - 5];
			}
			return windMax / Scale(kind);
		}
	}

	private void ForgetAi()
	{
		aiTarget = (activeTarget = 0L);
	}

	private void AcceptAi(ZSkillInputMgr manager, bool ai, bool accepted)
	{
		if (!ai || !accepted || helperDepth != 0 || disposed || !listening || editOpen || profileId <= 0 || invalidProfile || !WantsAi)
		{
			return;
		}
		try
		{
			ZEntityMgr instance = ZSingleton<ZEntityMgr>.Instance;
			ZEntity zEntity = instance?.MainEntity;
			ZSkillInputMgr zSkillInputMgr = zEntity?.GetComponent<PlayerSkillInputComp>()?.SkillInputMgr;
			if (zSkillInputMgr != null && manager != null && !(zSkillInputMgr.Pointer != manager.Pointer) && zEntity.GetIsAutoBattle())
			{
				aiTarget = LiveTarget(instance, zEntity, out string _);
				nextIdleCheck = 0.0;
			}
		}
		catch
		{
			ForgetAi();
		}
	}

	private static void AfterFire(ZSkillInputMgr __instance, bool __3, bool __result)
	{
		if (__3 && __result)
		{
			receiver?.AcceptAi(__instance, ai: true, accepted: true);
		}
	}

	private void ListenAi()
	{
		if (listening || listenFailed || !WantsAi)
		{
			return;
		}
		try
		{
			fire = typeof(ZSkillInputMgr).GetMethod("FirePlaySkillEvent", new Type[4]
			{
				typeof(SkillControlData),
				typeof(bool),
				typeof(bool),
				typeof(bool)
			});
			observer = typeof(InputHelper).GetMethod("AfterFire", BindingFlags.Static | BindingFlags.NonPublic);
			if (fire == null || observer == null || fire.ReturnType != typeof(bool))
			{
				throw new MissingMethodException("FirePlaySkillEvent");
			}
			listener = api.Harmony.Create("toolkit.input");
			listener.Patch(fire, null, new HarmonyMethod(observer));
			receiver = this;
		}
		catch (Exception ex)
		{
			listenFailed = true;
			api.Log.Warning("InputHelper AI detection unavailable: " + ex.Message);
			return;
		}
		listening = true;
	}

	private void StopAi()
	{
		listening = false;
		ForgetAi();
		if (receiver == this)
		{
			receiver = null;
		}
		try
		{
			if (listener != null && fire != null && observer != null)
			{
				listener.Unpatch(fire, observer);
			}
		}
		catch (Exception ex)
		{
			api.Log.Warning("InputHelper AI cleanup: " + ex.Message);
		}
		listener = null;
	}

	private void SyncRate()
	{
		bool flag = Running;
		if (flag == (rate != null))
		{
			return;
		}
		try
		{
			if (flag)
			{
				rate = api.Framework.RequestUpdateRate(60);
				return;
			}
			IUpdateRateScope? updateRateScope = rate;
			rate = null;
			updateRateScope?.Dispose();
		}
		catch (Exception ex)
		{
			api.Log.Warning("InputHelper rate " + ex.Message);
		}
	}

	private bool Waiting(int mask, double now)
	{
		for (uint num = (uint)mask; num != 0; num &= num - 1)
		{
			int num2 = BitOperations.TrailingZeroCount(num);
			if (matched[num2] != 0 || now >= due[num2])
			{
				return false;
			}
		}
		return true;
	}

	private string Summary()
	{
		if (lastAction.StartsWith("자동 종료 중지", StringComparison.Ordinal))
		{
			return lastAction;
		}
		if (enabled && enhancedUnavailable)
		{
			return "격앙 중지 · 일반 사용 가능";
		}
		if (enabled && burst.Pending)
		{
			return lastAction;
		}
		if (cfg.Repeat || cfg.BattleRules || cfg.Rimuru || ModesOn)
		{
			return repeatState;
		}
		if (!enabled)
		{
			return "꺼짐";
		}
		return lastAction;
	}

	private void ResetRoute()
	{
		lastPriority = (lastSource = (lastTarget = -1));
		routeText = null;
	}

	private void Route(int sourceKey, int output)
	{
		if (lastPriority != priorityIndex || lastSource != sourceKey || lastTarget != output)
		{
			lastPriority = priorityIndex;
			lastSource = sourceKey;
			lastTarget = output;
			routeText = null;
			if (visible)
			{
				panel?.MarkDirty();
			}
		}
	}

	private static int BuffCount(int stacks, int layer)
	{
		if (layer <= 0)
		{
			return Math.Max(1, stacks);
		}
		return layer;
	}

	private void PreviewBuff()
	{
		if (Now < nextBuffPreview)
		{
			return;
		}
		nextBuffPreview = Now + 200.0;
		string text;
		if (!int.TryParse(from, out var result) || result <= 0)
		{
			text = "버프 ID를 입력하세요";
		}
		else
		{
			try
			{
				System.Collections.Generic.IReadOnlyList<ActiveBuff> readOnlyList = (service.IsAvailable ? service.LocalBuffs : null);
				if (readOnlyList == null)
				{
					text = "버프 목록 조회 불가";
				}
				else
				{
					int num = 0;
					int i = 0;
					for (int count = readOnlyList.Count; i < count; i++)
					{
						ActiveBuff activeBuff = readOnlyList[i];
						if (activeBuff.BaseId == result)
						{
							num = Math.Max(num, BuffCount(activeBuff.Stacks, activeBuff.Layer));
						}
					}
					string value = (((kind == 0) ? (num >= minimum) : (num < minimum)) ? "충족" : "미충족");
					text = $"현재 {num}중첩 · {value}";
				}
			}
			catch (Exception)
			{
				text = "버프 목록 조회 불가";
			}
		}
		if (!(text == buffPreview))
		{
			buffPreview = text;
			Dirty();
		}
	}

	private static TextElement Txt(Func<string> text, int width = 0, bool strong = false)
	{
		float width2 = width;
		return new TextElement(() => Tr.T(text()), null, strong, width2);
	}

	private static ButtonElement Btn(string label, Action act, int width = 0)
	{
		string label2 = label;
		Func<string> label3 = () => Tr.T(label2);
		float width2 = width;
		return new ButtonElement(label3, act, null, null, null, width2);
	}

	private static RowElement Row(params HudElement[] items)
	{
		return new RowElement(items, 6f);
	}

	private static ColumnElement Col(params HudElement[] items)
	{
		return new ColumnElement(items, 6f);
	}

	private static DropdownElement Drop(Func<int> get, string[] opts, Action<int> set, int w = 184)
	{
		string[] opts2 = opts;
		return new DropdownElement(get, () => Tr.List(opts2), set, w);
	}

	private void Dirty()
	{
		editor?.MarkDirty();
	}

	private void Interval(int delta)
	{
		cfg.Ms = Math.Clamp(cfg.Ms + delta, 25, 100);
		for (int i = 1; i <= 5; i++)
		{
			if ((heldMask & (1 << i)) != 0)
			{
				due[i] = Now + (double)cfg.Ms;
			}
		}
		Save();
	}

	private ColumnElement MainUI()
	{
		HudElement[] items = Enumerable.Range(1, 5).Select((Func<int, HudElement>)((int i) => Col(Txt(() => i + "번", 64, strong: true), new ToggleElement(() => "", () => (cfg.Mask & (1 << i)) != 0, delegate(bool on)
		{
			cfg.Mask = (on ? (cfg.Mask | (1 << i)) : (cfg.Mask & ~(1 << i)));
			ResetKey(i);
			heldMask &= ~(1 << i);
			Save();
		}), new ButtonElement(() => "buff", delegate
		{
			Edit(i);
		}, null, null, () => cfg.GroupOn[i] && ((cfg.Rules[i].On && cfg.Rules[i].Items.Count > 0) || cfg.Extra[i].Exists((Rule r) => r.On)), 68f)))).ToArray();
		return Col(PresetUI(), Row(Txt(() => (!enabled) ? "열정발산 자동종료     OFF" : "열정발산 자동종료     ON", 225, strong: true), new ToggleElement(() => "", () => enabled, delegate(bool v)
		{
			SetEnabled(v);
			cfg.Auto = enabled;
			Save();
		}), Btn("?", delegate
		{
			ShowTopic(0);
		}, 34)), Row(Txt(() => (!cfg.Repeat) ? "스킬 반복 입력          OFF" : "스킬 반복 입력          ON", 225, strong: true), new ToggleElement(() => "", () => cfg.Repeat, delegate(bool v)
		{
			StartRepeat(v);
			Save();
		}), Btn("?", delegate
		{
			ShowTopic(1);
		}, 34)), Row(Txt(() => "자동전투 조건부 입력", 225, strong: true), new ToggleElement(() => "", () => cfg.BattleRules, delegate(bool v)
		{
			cfg.BattleRules = v;
			StartRepeat(cfg.Repeat);
			Save();
		}), Btn("?", delegate
		{
			ShowTopic(2);
		}, 34)), ModesUI(Col(Row(Txt(() => "리무루 모드", 225, strong: true), new ToggleElement(() => "", () => cfg.Rimuru, delegate(bool v)
		{
			SetRimuru(v);
			Save();
		}), Btn("?", delegate
		{
			ShowTopic(3);
		}, 34)), Row(Txt(() => "└ 이그레우스 다시 쓰기", 225), new ToggleElement(() => "", () => cfg.RimuruIgoreus, delegate(bool v)
		{
			cfg.RimuruIgoreus = v;
			Save();
		}), Btn("?", delegate
		{
			ShowTopic(4);
		}, 34)))), Txt(() => "반복 입력 설정", 0, strong: true), Row(items), Row(Txt(() => "입력 간격", 120), Btn("−", delegate
		{
			Interval(-5);
		}, 48), Txt(() => cfg.Ms + " ms", 78, strong: true), Btn("+", delegate
		{
			Interval(5);
		}, 48)), Txt(() => (!(saveError != "")) ? ("작동 상태   " + Summary()) : saveError, 0, strong: true), Txt(() => "최근 입력   " + lastRoute), Btn("닫기", Close));
	}

	private void Edit(int k)
	{
		HideTopic();
		if (editOpen)
		{
			return;
		}
		if (editor == null)
		{
			WindowSpec spec = new WindowSpec("toolkit.input.rules", Tr.T("오토 도우미 · 조건부 입력"), new WindowRect(465f, 30f, 510f, 660f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
			{
				ShouldRender = () => editOpen && !disposed,
				StartVisible = false,
				Draggable = true,
				Closable = true,
				EditModeDragOnly = false,
				DismissOnOutsideClick = false
			};
			editor = api.Windows.Register(new WindowRegistration(spec, EditUI(), null, null, Cancel));
		}
		key = (source = k);
		rows = new System.Collections.Generic.List<Rule>();
		if (cfg.Rules[k].Items.Count != 0 || cfg.Extra[k].Count != 0)
		{
			rows.Add(Clone(cfg.Rules[k]));
		}
		foreach (Rule item in cfg.Extra[k])
		{
			rows.Add(Clone(item));
		}
		groupEnabled = rows.Count > 0 && cfg.GroupOn[k];
		editingRule = false;
		draft = new Rule
		{
			Target = k
		};
		kind = 0;
		comparison = 0;
		threshold = "100";
		minimum = 1;
		from = (hint = "");
		editOpen = true;
		ClearHeld();
		editor.SetVisible(visible: true);
		editor.BringToFront();
		Dirty();
	}

	private void Cancel()
	{
		CloseHelp();
		editingRule = false;
		editOpen = false;
		editor?.SetVisible(visible: false);
	}

	private void Commit()
	{
		cfg.GroupOn[key] = groupEnabled;
		cfg.Rules[key] = ((rows.Count == 0) ? new Rule
		{
			Target = key
		} : rows[0]);
		cfg.Extra[key] = rows.Skip(1).ToList();
		RefreshBattleMask();
		ClearHeld();
		Save();
		Cancel();
	}

	private void Add()
	{
		int result2;
		if (draft.Items.Count >= 32)
		{
			hint = "조건은 키마다 최대 32개입니다.";
			Dirty();
		}
		else if (kind >= 5)
		{
			AddStorm();
		}
		else if (kind == 4)
		{
			draft.Items.Add(new Condition
			{
				Kind = 4,
				Slot = source
			});
			hint = "목록에 추가됨 · 목록에 적용 후 저장하세요.";
			Dirty();
		}
		else if (kind == 3)
		{
			if (!int.TryParse(threshold, out var result) || result < 0 || result > 300)
			{
				hint = "0~300 사이 정수를 입력하세요.";
				Dirty();
				return;
			}
			draft.Items.Add(new Condition
			{
				Kind = 3,
				Id = result,
				Op = comparison,
				Resource = 22001
			});
			hint = "목록에 추가됨 · 저장을 눌러 적용하세요.";
			Dirty();
		}
		else if (!int.TryParse(from, out result2) || result2 <= 0)
		{
			hint = "ID에 양의 정수를 입력하세요.";
			Dirty();
		}
		else
		{
			draft.Items.Add(new Condition
			{
				Kind = kind,
				Slot = source,
				Id = result2,
				Min = ((kind != 0) ? 1 : minimum),
				Below = ((kind != 1) ? 1 : minimum)
			});
			hint = "목록에 추가됨 · 저장을 눌러 적용하세요.";
			Dirty();
		}
	}

	private void ReadSlot()
	{
		try
		{
			ZEntity zEntity = ZSingleton<ZEntityMgr>.Instance?.MainEntity;
			int num = ((zEntity != null) ? ResolveId(ZBattleUtils.GetSkillIdBySlot(zEntity, SlotOf(source)), SlotOf(source)) : 0);
			if (num > 0)
			{
				from = num.ToString();
				hint = $"{keys[source]} · 현재 ID {num}";
			}
			else
			{
				hint = "현재 스킬 ID를 찾지 못했어요.";
			}
		}
		catch (Exception ex)
		{
			hint = ex.GetType().Name;
		}
		Dirty();
	}

	private Condition? Item(int i)
	{
		if (i >= draft.Items.Count)
		{
			return null;
		}
		return draft.Items[i];
	}

	private string Caption(int i)
	{
		Condition condition = Item(i);
		if (condition == null)
		{
			return "";
		}
		return Describe(condition);
	}

	private static string Describe(Condition c)
	{
		if (c.Kind >= 5)
		{
			return $"{stormNames[c.Kind - 5]} {symbols[c.Op]} {c.Id}" + (StandardStorm(c) ? "" : $" · 기존 {(c.BuffSource ? "버프" : "자원")} {c.Resource}");
		}
		if (c.Kind == 4)
		{
			return keys[c.Slot] + " 쿨타임 중";
		}
		if (c.Kind == 3)
		{
			return $"디바인 아처 게이지 {symbols[c.Op]} {c.Id}";
		}
		if (c.Kind == 1)
		{
			return $"버프 미보유  {c.Id} · {c.Below}중첩 미만";
		}
		if (c.Kind != 2)
		{
			return kinds[c.Kind] + "  " + c.Id + ((c.Kind == 0) ? ("  ·  " + c.Min + "중첩 이상") : "");
		}
		return $"{keys[c.Slot]} = {c.Id}";
	}

	private ColumnElement RuleForm()
	{
		HudElement[] slots = Enumerable.Range(0, 32).Select((Func<int, HudElement>)((int i) => Row(new ToggleElement(() => "", () => Item(i)?.On ?? false, delegate(bool v)
		{
			Condition condition = Item(i);
			if (condition != null)
			{
				condition.On = v;
			}
			Dirty();
		}), Txt(() => Caption(i), 286), Btn("×", delegate
		{
			if (Item(i) != null)
			{
				draft.Items.RemoveAt(i);
			}
			Dirty();
		}, 36)))).ToArray();
		ColumnElement child = Col(Row(Txt(() => "감지 조건", 110, strong: true), Drop(() => Array.IndexOf(kindOrder, kind), kinds, PickKind, 310)), new ConditionalElement(() => kind >= 5, StormForm(), new ConditionalElement(() => kind == 3, Col(Row(Txt(() => "현재 게이지", 110), Txt(() => gaugeText, 310, strong: true)), Row(Txt(() => "비교 조건", 110), Drop(() => comparison, comparisons, delegate(int v)
		{
			comparison = v;
			Dirty();
		})), Row(Txt(() => "기준 수치", 110), Btn("−", delegate
		{
			Adjust(-1);
		}, 40), new InputElement(() => threshold, delegate(string v)
		{
			threshold = v;
		}, 85f, delegate(string v)
		{
			threshold = v;
		}), Btn("+", delegate
		{
			Adjust(1);
		}, 40), Txt(() => "0~300", 70))), new ConditionalElement(() => kind == 2 || kind == 4, Col(Row(Txt(() => "감지 슬롯", 110), Drop(() => source, keys, delegate(int v)
		{
			source = v;
			Dirty();
		}, 145), Txt(() => "슬롯 " + SlotOf(source), 115)), new ConditionalElement(() => kind == 2, Row(Txt(() => "스킬 ID", 110), new InputElement(() => from, delegate(string v)
		{
			from = v;
		}, 140f, delegate(string v)
		{
			from = v;
		}), Btn("현재 슬롯 불러오기", ReadSlot, 150)), Txt(() => "감지 슬롯이 쿨타임일 때만 조건을 충족합니다."))), Col(Row(Txt(() => "버프 ID", 110), new InputElement(() => from, delegate(string v)
		{
			from = v;
		}, 185f, delegate(string v)
		{
			from = v;
		})), Row(Txt(() => (kind != 1) ? "최소 중첩" : "기준 중첩", 110), Btn("−", delegate
		{
			minimum = Math.Max(1, minimum - 1);
			Dirty();
		}, 40), Txt(() => minimum.ToString(), 50), Btn("+", delegate
		{
			minimum = Math.Min(999, minimum + 1);
			Dirty();
		}, 40), Txt(() => (kind != 1) ? "중첩 이상" : "중첩 미만", 110)), Txt(() => buffPreview, 450))))), Row(Btn("+ 목록 추가", Add, 120), Txt(() => hint, 290)), Txt(() => $"조건 목록   {draft.Items.Count} / 32", 0, strong: true), new ScrollElement(new ListElement(() => draft.Items.Count, slots, 1, 0f, 36f), 120f), Row(Txt(() => "충족 방식", 110), Drop(() => draft.All ? 1 : 0, new string[2] { "하나라도 충족 (OR)", "모두 충족 (AND)" }, delegate(int v)
		{
			draft.All = v == 1;
			Dirty();
		}, 230)), Txt(() => "실행 설정", 0, strong: true), Row(Txt(() => "입력할 키", 110), Drop(() => draft.Target, keys, delegate(int v)
		{
			draft.Target = v;
			Dirty();
		})), Row(Txt(() => "기존 입력", 110), Drop(() => (!draft.KeepOnCooldown) ? (draft.Also ? 1 : 0) : 2, new string[3] { "기존 반복 대신 사용", "기존 반복과 함께 사용", "쿨타임인 경우 기존 입력 유지" }, delegate(int v)
		{
			draft.Also = v == 1;
			draft.KeepOnCooldown = v == 2;
			Dirty();
		}, 310)), Row(Txt(() => "실행 횟수", 110), Drop(() => draft.Once ? 1 : 0, new string[2] { "조건 유지 중 반복", "조건 충족 시 1회" }, delegate(int v)
		{
			draft.Once = v == 1;
			Dirty();
		}, 230)));
		return Col(Row(Txt(() => $"{key}번 키 · 규칙 {rowIndex + 1} 활성화", 270, strong: true), new ToggleElement(() => "", () => draft.On, delegate(bool v)
		{
			draft.On = v;
			Dirty();
		})), new ScrollElement(child, 500f), Row(Btn("초기화", delegate
		{
			draft = new Rule
			{
				Target = key,
				On = true
			};
			source = key;
			kind = 0;
			comparison = 0;
			threshold = "100";
			from = (hint = "");
			minimum = 1;
			Dirty();
		}, 115), Btn("취소", Back, 115), Btn("목록에 적용", ApplyRule, 145)));
	}

	private static bool CompareGauge(int value, int op, int n)
	{
		bool flag = value >= 0;
		if (flag)
		{
			flag = op switch
			{
				0 => value >= n, 
				1 => value <= n, 
				2 => value > n, 
				3 => value < n, 
				_ => false, 
			};
		}
		return flag;
	}

	private int ReadEnergy(ZEntity player, int resource = 22001)
	{
		try
		{
			ZDictionary<int, int> zDictionary = player.GetComponent<BattleResComp>()?.battleResList_;
			if (zDictionary == null)
			{
				return -1;
			}
			int value = 0;
			if (!scanEnergy)
			{
				try
				{
					if (!zDictionary.TryGetValue(resource, out value))
					{
						return -1;
					}
				}
				catch (Exception)
				{
					scanEnergy = true;
				}
			}
			if (scanEnergy)
			{
				bool flag = false;
				ZDictionary<int, int>.Enumerator enumerator = zDictionary.GetEnumerator();
				while (enumerator.MoveNext())
				{
					Il2CppSystem.Collections.Generic.KeyValuePair<int, int> current = enumerator.Current;
					if (current.Key == resource)
					{
						value = current.Value;
						flag = true;
						break;
					}
				}
				if (!flag)
				{
					return -1;
				}
			}
			int fightResource = ZBattleUtils.GetFightResource(player, resource);
			return (fightResource == 0 && value != 0) ? (-1) : fightResource;
		}
		catch (Exception ex2)
		{
			if (!reported)
			{
				reported = true;
				api.Log.Warning("PassionTrace Gauge " + ex2.Message);
			}
			return -1;
		}
	}

	private bool GaugeMatch(ZEntity player, Condition c)
	{
		if (!sampled)
		{
			currentEnergy = ReadEnergy(player);
			sampled = true;
		}
		return CompareGauge(currentEnergy, c.Op, c.Id);
	}

	private void Preview()
	{
		if (Now < nextPreview)
		{
			return;
		}
		nextPreview = Now + 250.0;
		int num = -1;
		try
		{
			ZEntity zEntity = ZSingleton<ZEntityMgr>.Instance?.MainEntity;
			if (zEntity != null)
			{
				num = ReadEnergy(zEntity);
			}
		}
		catch
		{
			num = -1;
		}
		if (previousPreview != num)
		{
			previousPreview = num;
			int num2 = Math.Clamp(num / 10, 0, 10);
			string text = ((num < 0) ? "라이트 에너지 조회 불가" : (new string('■', num2) + new string('□', 10 - num2) + $"  {num} pt"));
			if (gaugeText != text)
			{
				gaugeText = text;
				Dirty();
			}
		}
	}

	private void Adjust(int delta)
	{
		if (int.TryParse(threshold, out var result))
		{
			threshold = Math.Clamp(Math.Clamp(result, 0, StormLimit) + delta, 0, StormLimit).ToString();
		}
		else
		{
			threshold = ((kind >= 5) ? "1" : "100");
		}
		Dirty();
	}

	private void HideTopic()
	{
		topic = -1;
		menuHelp?.SetVisible(visible: false);
	}

	private void ShowTopic(int i)
	{
		if (menuHelp == null)
		{
			WindowSpec spec = new WindowSpec("toolkit.input.menuhelp", Tr.T("오토 도우미 · 도움말"), new WindowRect(455f, 100f, 456f, 270f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
			{
				ShouldRender = () => topic >= 0 && visible && !disposed,
				StartVisible = false,
				Draggable = true,
				Closable = true,
				EditModeDragOnly = false,
				DismissOnOutsideClick = false
			};
			HudElement[] items = Enumerable.Range(0, 6).Select((Func<int, HudElement>)((int n) => new TextElement(() => TopicLine(n), null, n == 0, 0f))).Append(Btn("닫기", HideTopic))
				.ToArray();
			menuHelp = api.Windows.Register(new WindowRegistration(spec, Col(items), null, null, HideTopic));
		}
		topic = i;
		menuHelp.SetVisible(visible: true);
		menuHelp.MarkDirty();
		menuHelp.BringToFront();
	}

	private void OnTap(int slot)
	{
		Show("격앙 종료 요청");
	}

	private void Close()
	{
		if (visible)
		{
			visible = false;
			HideTopic();
			panel?.SetVisible(visible: false);
		}
	}

	private void Show(string msg)
	{
		if (!(lastAction == msg))
		{
			lastAction = msg;
			if (visible)
			{
				panel?.MarkDirty();
			}
		}
	}

	public void Open()
	{
		if (disposed)
		{
			return;
		}
		try
		{
			visible = true;
			panel?.SetVisible(visible: true);
			panel?.BringToFront();
			panel?.MarkDirty();
		}
		catch (Exception ex)
		{
			api.Log.Error("PassionTrace: open failed " + ex);
		}
	}

	private void StartFast()
	{
		if (fast != null)
		{
			return;
		}
		try
		{
			fast = api.Framework.RequestUpdateRate(120);
		}
		catch (Exception ex)
		{
			api.Log.Warning("PassionTrace 120Hz: " + ex.Message);
		}
	}

	private void EndFast()
	{
		IUpdateRateScope updateRateScope = fast;
		fast = null;
		try
		{
			updateRateScope?.Dispose();
		}
		catch (Exception ex)
		{
			api.Log.Warning("PassionTrace rate: " + ex.Message);
		}
	}

	private void Report(string kind)
	{
		string text;
		switch (kind)
		{
		case "scheme":
			text = "전투 입력 모드 아님";
			break;
		case "service_missing":
			text = "입력 서비스 없음";
			break;
		case "binding_missing":
			text = "4키 연결 확인 실패";
			break;
		case "left":
			text = "격앙 상태 종료";
			break;
		case "expired":
			text = "입력 시간 초과";
			break;
		case "held_skill_ctrl3":
			text = "다른 스킬 눌림";
			break;
		case "other":
			text = "다른 입력 유지";
			break;
		case "physical_4":
			text = "4키 눌림";
			break;
		case "missing_input":
		case "missing_action10":
		case "missing_skill3":
			text = "입력 장치 없음";
			break;
		case "no":
			text = "슬롯 미확인";
			break;
		default:
			text = "";
			break;
		}
		string text2 = text;
		if (text2 != "")
		{
			Show(text2);
		}
	}

	public InputHelper(IPluginServices services)
	{
		api = services;
		getTime = () => Now;
		canPress = () => Now - burst.Start <= 500.0 && enabled;
		message = Report;
		onPress = OnTap;
		service = api.CombatSnapshot;
		try
		{
			WindowSpec spec = new WindowSpec("toolkit.input.panel", Tr.T("오토 도우미"), new WindowRect(24f, 100f, 420f, 0f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
			{
				ShouldRender = () => visible && !disposed,
				StartVisible = false,
				Draggable = true,
				Closable = true,
				EditModeDragOnly = false,
				DismissOnOutsideClick = false
			};
			ColumnElement root = MainUI();
			panel = api.Windows.Register(new WindowRegistration(spec, root, null, null, Close));
			clock.Start();
			api.Framework.Update += Sample;
			SyncProfile();
		}
		catch (Exception ex)
		{
			api.Log.Error("PassionTrace: startup failed " + ex);
			Dispose();
			throw;
		}
	}

	private void SetEnabled(bool value)
	{
		if (disposed || enabled == value)
		{
			return;
		}
		try
		{
			tap.Release();
			game.Release();
			enabled = value;
			burst.Reset();
			baseline = true;
			if (value)
			{
				enhancedUnavailable = false;
			}
			else
			{
				EndFast();
			}
			SyncRate();
			lastAction = (value ? "감지 대기" : "꺼짐");
			panel?.MarkDirty();
		}
		catch (Exception e)
		{
			Fail(e);
		}
	}

	private void Sample(float dt)
	{
		if (disposed)
		{
			return;
		}
		if (Now >= nextProfileCheck)
		{
			SyncProfile();
		}
		if (profileId <= 0 || invalidProfile)
		{
			return;
		}
		ScanModes();
		if (editOpen && editingRule && kind >= 5)
		{
			StormTick();
		}
		if (editOpen && editingRule && kind == 3)
		{
			Preview();
		}
		if (editOpen && editingRule && (kind == 0 || kind == 1))
		{
			PreviewBuff();
		}
		frameCooldowns = null;
		helperDepth++;
		try
		{
			if (enabled)
			{
				AutoStep();
			}
			bool rimuru = cfg.Rimuru && RimuruStep();
			bool mode = !rimuru && ModesOn && ModeStep();
			if (!rimuru && !mode && (cfg.Repeat || cfg.BattleRules))
			{
				RepeatStep();
			}
		}
		finally
		{
			helperDepth--;
		}
	}

	private void AutoStep()
	{
		try
		{
			game.Release();
			long num = (long)Now;
			bool flag = service != null && service.IsAvailable && !service.LocalEntityId.IsNone;
			bool isFocused = Application.isFocused;
			if (flag != ready || isFocused != focused)
			{
				if (flag != ready)
				{
					baseline = true;
				}
				if (isFocused != focused)
				{
					burst.ForgetKeys();
				}
				ready = flag;
				focused = isFocused;
			}
			if (!flag || baseline || num - previous > 500)
			{
				tap.Release();
				burst.Reset();
			}
			if (flag && enabled)
			{
				if (isFocused && Input.GetKeyDown(KeyCode.Alpha4))
				{
					if (burst.Pending)
					{
						Show("수동 입력으로 취소");
					}
					tap.Release();
					burst.Press(Now);
				}
				System.Collections.Generic.IReadOnlyList<SkillCooldown> readOnlyList = (frameCooldowns = service.LocalCooldowns);
				int i = 0;
				for (int count = readOnlyList.Count; i < count; i++)
				{
					SkillCooldown skillCooldown = readOnlyList[i];
					int skillId = skillCooldown.SkillId;
					if ((skillId != 231330 && skillId != 233230) || (seen.TryGetValue(skillId, out var value) && value >= skillCooldown.BeginTimeMs))
					{
						continue;
					}
					seen[skillId] = skillCooldown.BeginTimeMs;
					if (baseline || !enabled || skillCooldown.BeginTimeMs <= 0 || (skillId == 233230 && enhancedUnavailable) || (burst.Pending && burst.Id == 233230 && skillId == 233230))
					{
						continue;
					}
					if (burst.Pending && burst.Id == 233230)
					{
						tap.Release();
						burst.Reset();
					}
					normalSent = false;
					if (burst.Arm(skillId, Now))
					{
						if (skillId == 233230)
						{
							tap.Begin(Now);
							StartFast();
						}
						Show((skillId == 231330) ? "일반 감지" : "격앙 감지");
					}
					else
					{
						Show("중복 입력 제외");
					}
				}
				baseline = false;
				if (burst.Pending)
				{
					if (burst.Id == 233230)
					{
						try
						{
							tap.Tick(burst, getTime, message, onPress);
						}
						catch (Exception e)
						{
							PauseEnhanced(e);
						}
					}
					else if (burst.Due(Now))
					{
						int active;
						bool result;
						int num2 = game.TryPress(burst.Id, canPress, out active, out result);
						if (num2 == -3)
						{
							if (normalSent)
							{
								burst.Reset();
							}
							Show(normalSent ? "종료 요청 완료" : "시전 확인 중");
						}
						else if (num2 < 0)
						{
							Show(num2 switch
							{
								-5 => "슬롯 불일치", 
								-2 => "시간 초과", 
								_ => "입력 관리자 없음", 
							});
							burst.Reset();
						}
						else
						{
							normalSent = true;
							Show("일반 종료 요청");
						}
					}
					else if (!burst.Pending && !normalSent)
					{
						Show("입력 시간 초과");
					}
				}
			}
			if (fast != null && (!burst.Pending || burst.Id != 233230))
			{
				EndFast();
			}
			previous = num;
		}
		catch (Exception e2)
		{
			Fail(e2);
		}
	}

	private void PauseEnhanced(Exception e)
	{
		enhancedUnavailable = true;
		burst.Reset();
		try
		{
			tap.Release();
		}
		catch (Exception ex)
		{
			e = new AggregateException(e, ex);
		}
		Show("격앙만 중지");
		try
		{
			api.Log.Error("PassionTrace enhanced " + e);
		}
		catch
		{
		}
	}

	private void Fail(Exception e)
	{
		enabled = false;
		baseline = true;
		burst.Reset();
		lastAction = "자동 종료 중지 · " + e.GetType().Name;
		try
		{
			tap.Release();
			game.Release();
		}
		catch
		{
		}
		EndFast();
		SyncRate();
		try
		{
			api.Log.Error("PassionTrace " + e);
		}
		catch
		{
		}
		try
		{
			panel?.MarkDirty();
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		if (disposed)
		{
			return;
		}
		disposed = true;
		enabled = false;
		burst.Reset();
		StopAi();
		FlushRimuru(force: true);
		SyncHooks();
		FlushMode(force: true);
		try
		{
			tap.Release();
			game.Release();
		}
		catch (Exception ex)
		{
			api.Log.Error(ex.Message);
		}
		try
		{
			api.Framework.Update -= Sample;
		}
		catch
		{
		}
		EndFast();
		try
		{
			rate?.Dispose();
		}
		catch
		{
		}
		try
		{
			menuHelp?.Remove();
		}
		catch
		{
		}
		try
		{
			helpPanel?.Remove();
			editor?.Remove();
		}
		catch
		{
		}
		try
		{
			panel?.Remove();
		}
		catch
		{
		}
	}

	private static Rule Clone(Rule r)
	{
		return JsonSerializer.Deserialize<Rule>(JsonSerializer.Serialize(r));
	}

	private Rule? At(int i)
	{
		if (i < 0 || i >= rows.Count)
		{
			return null;
		}
		return rows[i];
	}

	private void BeginRule(int i)
	{
		if (i >= 0 && i <= rows.Count && i < 10)
		{
			rowIndex = i;
			editingRule = true;
			Rule rule = At(i);
			draft = ((rule != null) ? Clone(rule) : new Rule
			{
				Target = key,
				On = true,
				KeepOnCooldown = true
			});
			source = key;
			kind = (comparison = 0);
			minimum = 1;
			from = (hint = "");
			threshold = "100";
			Dirty();
		}
	}

	private void Back()
	{
		editingRule = false;
		kind = 0;
		Dirty();
	}

	private void ApplyRule()
	{
		if (!editingRule)
		{
			return;
		}
		if (draft.Items.Count == 0)
		{
			hint = "먼저 조건을 목록에 추가하세요.";
			Dirty();
			return;
		}
		if (rowIndex == rows.Count)
		{
			if (rows.Count == 0)
			{
				groupEnabled = true;
			}
			rows.Add(draft);
		}
		else
		{
			rows[rowIndex] = draft;
		}
		Back();
	}

	private void MoveRow(int i, int by)
	{
		int num = i + by;
		if (At(i) != null && At(num) != null)
		{
			System.Collections.Generic.List<Rule> list = rows;
			int index = num;
			System.Collections.Generic.List<Rule> list2 = rows;
			Rule rule = rows[i];
			Rule rule2 = rows[num];
			Rule rule4 = (list[index] = rule);
			rule4 = (list2[i] = rule2);
			Dirty();
		}
	}

	private void RemoveRow(int i)
	{
		if (At(i) != null)
		{
			rows.RemoveAt(i);
			if (rows.Count == 0)
			{
				groupEnabled = false;
			}
			Dirty();
		}
	}

	private string Summary(int i)
	{
		Rule rule = At(i);
		if (rule == null)
		{
			return "";
		}
		Condition condition = rule.Items.FirstOrDefault((Condition x) => x.On);
		if (condition == null)
		{
			return "활성 조건 없음";
		}
		int num = rule.Items.Count((Condition x) => x.On) - 1;
		return Describe(condition) + ((num > 0) ? ($" 외 {num}개 · " + (rule.All ? "AND" : "OR")) : "");
	}

	private ColumnElement EditUI()
	{
		HudElement[] slots = Enumerable.Range(0, 10).Select((Func<int, HudElement>)((int i) => Col(Row(new ToggleElement(() => "", () => At(i)?.On ?? false, delegate(bool v)
		{
			Rule rule2 = At(i);
			if (rule2 != null)
			{
				rule2.On = v;
			}
			Dirty();
		}), Txt(delegate
		{
			Rule rule = At(i);
			return (rule == null) ? "" : ($"{i + 1}. {keys[rule.Target]}" + (rule.Once ? " · 1회" : ""));
		}, 156, strong: true), Btn("▲", delegate
		{
			MoveRow(i, -1);
		}, 36), Btn("▼", delegate
		{
			MoveRow(i, 1);
		}, 36), Btn("편집", delegate
		{
			BeginRule(i);
		}, 58), Btn("×", delegate
		{
			RemoveRow(i);
		}, 36)), Txt(() => Summary(i), 410)))).ToArray();
		ColumnElement @else = Col(Row(Txt(() => $"{key}번 키 · 조건부 입력 활성화", 270, strong: true), new ToggleElement(() => "", () => groupEnabled, delegate(bool v)
		{
			groupEnabled = v;
			Dirty();
		})), Row(Txt(() => "실행 규칙 목록", 150, strong: true), Btn("?", OpenHelp, 38), Txt(() => $"{rows.Count} / 10", 90)), new ScrollElement(new ListElement(() => rows.Count, slots, 1, 0f, 68f), 368f), new ButtonElement(() => Tr.T((rows.Count >= 10) ? "최대 10개" : "＋ 실행 규칙 추가"), delegate
		{
			BeginRule(rows.Count);
		}), Txt(() => "규칙 편집 후 아래 저장을 눌러 적용하세요."), Row(Btn("초기화", delegate
		{
			rows.Clear();
			groupEnabled = false;
			Dirty();
		}, 115), Btn("취소", Cancel, 115), Btn("저장", Commit, 145)));
		return Col(new ConditionalElement(() => editingRule, RuleForm(), @else));
	}

	private void CloseHelp()
	{
		if (showHelp)
		{
			showHelp = false;
			helpPanel?.SetVisible(visible: false);
		}
	}

	private void OpenHelp()
	{
		if (helpPanel == null)
		{
			WindowSpec spec = new WindowSpec("toolkit.input.help", Tr.T("오토 도우미 · 작동 규칙"), new WindowRect(520f, 80f, 460f, 420f), WindowCategory.Tools, WindowPanelStyle.GlassMenu)
			{
				ShouldRender = () => showHelp && editOpen && !disposed,
				StartVisible = false,
				Draggable = true,
				Closable = true,
				EditModeDragOnly = false,
				DismissOnOutsideClick = false
			};
			ColumnElement root = Col(Txt(() => "위에서 아래로 첫 번째 실행 가능한 규칙을 씁니다.", 0, strong: true), Txt(() => "▲ ▼로 순서를 바꾸고 스위치로 규칙을 켜거나 끕니다."), Txt(() => "꺼진 규칙과 조건이 맞지 않는 규칙은 건너뜁니다."), Txt(() => "쿨타임 중에는 다음 규칙을 확인합니다."), Txt(() => "충전이 1회 이상 남았다면 해당 스킬을 요청합니다."), Txt(() => "상위 규칙이 다시 가능해지면 우선 실행합니다."), Txt(() => "실행할 규칙이 없으면 누른 키를 계속 반복합니다."), Txt(() => "1회 규칙은 조건이 풀리거나 키를 놓으면 초기화됩니다."), Txt(() => "‘함께 사용’은 원래 키도 동시에 요청합니다."), Txt(() => "‘쿨타임인 경우 기존 입력 유지’는 조회 실패도 건너뜁니다."), Btn("확인", CloseHelp));
			helpPanel = api.Windows.Register(new WindowRegistration(spec, root, null, null, CloseHelp));
		}
		showHelp = true;
		helpPanel.SetVisible(visible: true);
		helpPanel.BringToFront();
	}

	private long ReadCharacter()
	{
		try
		{
			IPlayerState playerState = api.PlayerState;
			if (playerState != null && playerState.IsAvailable)
			{
				long charId = playerState.CharId;
				if (charId > 0)
				{
					return charId;
				}
			}
		}
		catch (Exception ex)
		{
			if (profileId != 0L)
			{
				api.Log.Warning("PassionTrace identity: " + ex.Message);
			}
		}
		return 0L;
	}

	private bool CanWriteProfile()
	{
		if (invalidProfile)
		{
			return false;
		}
		if (profileId > 0 && ReadCharacter() == profileId)
		{
			return true;
		}
		saveError = "캐릭터 확인 중 · 저장 보류";
		nextProfileCheck = 0.0;
		profileId = -1L;
		panel?.MarkDirty();
		return false;
	}

	private void SyncProfile()
	{
		nextProfileCheck = Now + 400.0;
		long num = ReadCharacter();
		if (num == profileId)
		{
			return;
		}
		ForgetAi();
		LeaveRimuru();
		LeaveMode();
		if (editOpen)
		{
			Cancel();
		}
		SetEnabled(value: false);
		ClearHeld();
		cfg = new Settings();
		SyncHooks();
		SyncRate();
		nextIdleCheck = 0.0;
		ResetRoute();
		seen.Clear();
		RefreshBattleMask();
		profileId = num;
		invalidProfile = false;
		saveError = "";
		prefs = "";
		if (num == 0L)
		{
			saveError = "캐릭터 확인 중 · 저장 보류";
			panel?.MarkDirty();
			return;
		}
		string directoryName = Path.GetDirectoryName(legacyPrefs);
		prefs = Path.Combine(directoryName, $"InputHelper_{num}.json");
		try
		{
			Directory.CreateDirectory(directoryName);
			if (!File.Exists(prefs))
			{
				string text = prefs + "." + Environment.ProcessId + ".seed";
				try
				{
					if (File.Exists(legacyPrefs))
					{
						File.Copy(legacyPrefs, text, overwrite: true);
					}
					else
					{
						File.WriteAllText(text, JsonSerializer.Serialize(cfg));
					}
					try
					{
						File.Move(text, prefs, overwrite: false);
					}
					catch (IOException) when (File.Exists(prefs))
					{
					}
				}
				finally
				{
					File.Delete(text);
				}
			}
			Load();
			cfg.MoveOldModes();
			invalidProfile = saveError != "";
			if (!invalidProfile)
			{
				BindPreset();
			}
		}
		catch (Exception ex2)
		{
			invalidProfile = true;
			saveError = "캐릭터 설정 생성 실패";
			api.Log.Warning("PassionTrace profile: " + ex2.Message);
		}
		if (!invalidProfile && profileId == num)
		{
			if (cfg.Auto)
			{
				SetEnabled(value: true);
			}
			if (cfg.Repeat || cfg.BattleRules || cfg.Rimuru || ModesOn)
			{
				StartRepeat(cfg.Repeat);
			}
			SyncHooks();
		}
		panel?.MarkDirty();
	}

	private void Load()
	{
		try
		{
			if (!File.Exists(prefs))
			{
				return;
			}
			string text = File.ReadAllText(prefs);
			Settings settings = JsonSerializer.Deserialize<Settings>(text);
			if (settings == null || !settings.Valid())
			{
				saveError = "설정 파일 확인 필요";
				return;
			}
			if (!text.Contains("\"Extra\"") && !File.Exists(prefs + ".pre55.bak"))
			{
				File.Copy(prefs, prefs + ".pre55.bak", overwrite: false);
			}
			cfg = settings;
			int[] slots = new Settings().Slots;
			bool flag = !cfg.Slots.SequenceEqual(slots);
			if (flag)
			{
				cfg.Slots = slots;
			}
			bool flag2 = false;
			bool flag3 = false;
			foreach (Rule item in cfg.Rules.Concat(cfg.Extra.SelectMany((System.Collections.Generic.List<Rule> x) => x)))
			{
				foreach (Condition item2 in item.Items)
				{
					if (item2.Kind == 2 && item2.LegacyTarget > 0)
					{
						item2.Id = item2.LegacyTarget;
						flag2 = true;
					}
					if (item2.Kind == 3 && item2.Resource != 22001)
					{
						item2.Resource = 22001;
						flag3 = true;
					}
					item2.LegacyTarget = 0;
				}
			}
			if (flag2 || flag || flag3)
			{
				string text2 = prefs + (flag3 ? ".pre54.bak" : (flag ? ".pre53.bak" : ".pre49.bak"));
				if (!File.Exists(text2))
				{
					File.Copy(prefs, text2, overwrite: false);
				}
				Save();
			}
		}
		catch (Exception ex)
		{
			saveError = "설정 읽기 실패";
			api.Log.Warning(ex.Message);
		}
	}

	private void Save()
	{
		if (CanWriteProfile())
		{
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(prefs));
				string text = prefs + "." + Environment.ProcessId + ".tmp";
				File.WriteAllText(text, JsonSerializer.Serialize(cfg));
				File.Move(text, prefs, overwrite: true);
				saveError = "";
			}
			catch (Exception ex)
			{
				saveError = "설정 저장 실패";
				api.Log.Warning(ex.Message);
			}
			SyncPreset();
			panel?.MarkDirty();
		}
	}

	private void StartRepeat(bool on)
	{
		ForgetAi();
		ClearHeld();
		cfg.Repeat = on;
		RefreshBattleMask();
		SyncRate();
		nextIdleCheck = 0.0;
		State((on || cfg.BattleRules || cfg.Rimuru || ModesOn) ? "대기" : "꺼짐");
	}

	private void State(string text)
	{
		if (!(repeatState == text))
		{
			repeatState = text;
			if (visible)
			{
				panel?.MarkDirty();
			}
		}
	}

	private void ResetKey(int key)
	{
		matched[key] = 0;
		due[key] = 0.0;
		originalSkill[key] = 0;
	}

	private void ClearHeld()
	{
		for (int i = 0; i < 6; i++)
		{
			if ((heldMask & (1 << i)) != 0)
			{
				ResetKey(i);
			}
		}
		heldMask = 0;
	}

	private void PauseRepeat(string msg)
	{
		if (heldMask != 0)
		{
			ClearHeld();
		}
		State(msg);
	}

	// 0-5 are the keys of the original helper. 6 is a target only: Megiddo sits in game slot 6 while transformed.
	private int SlotOf(int k)
	{
		return (k == 6) ? 6 : cfg.Slots[k];
	}

	private int Skill(ZEntity player, int k)
	{
		if (ids[k] != -1)
		{
			return ids[k];
		}
		return ids[k] = ZBattleUtils.GetSkillIdBySlot(player, SlotOf(k));
	}

	private bool HasBuffCondition(Condition c, bool single)
	{
		if (unavailable)
		{
			return false;
		}
		int value = 0;
		if (!indexed)
		{
			System.Collections.Generic.IReadOnlyList<ActiveBuff> readOnlyList = (service.IsAvailable ? service.LocalBuffs : null);
			if (readOnlyList == null)
			{
				unavailable = true;
				return false;
			}
			int count = readOnlyList.Count;
			if (single)
			{
				for (int i = 0; i < count; i++)
				{
					ActiveBuff activeBuff = readOnlyList[i];
					if (activeBuff.BaseId == c.Id && BuffCount(activeBuff.Stacks, activeBuff.Layer) >= ((c.Kind == 1) ? c.Below : c.Min))
					{
						return c.Kind == 0;
					}
				}
				return c.Kind == 1;
			}
			stackIndex.Clear();
			for (int j = 0; j < count; j++)
			{
				ActiveBuff activeBuff2 = readOnlyList[j];
				int num = BuffCount(activeBuff2.Stacks, activeBuff2.Layer);
				if (!stackIndex.TryGetValue(activeBuff2.BaseId, out var value2) || value2 < num)
				{
					stackIndex[activeBuff2.BaseId] = num;
				}
			}
			indexed = true;
		}
		stackIndex.TryGetValue(c.Id, out value);
		if (c.Kind != 0)
		{
			return value < c.Below;
		}
		return value >= c.Min;
	}

	private bool Check(Rule r, ZEntity player, bool oneKey)
	{
		if (!r.On)
		{
			return false;
		}
		bool flag = false;
		foreach (Condition item in r.Items)
		{
			if (item.On)
			{
				flag = true;
				bool flag2 = ((item.Kind >= 5) ? StormMatch(player, item) : ((item.Kind == 4) ? WatchCooldown(player, item.Slot) : ((item.Kind == 3) ? GaugeMatch(player, item) : ((item.Kind == 2) ? (ObservedId(player, item.Slot) == item.Id) : HasBuffCondition(item, oneKey && r.Items.Count == 1)))));
				if (flag2 != r.All)
				{
					return flag2;
				}
			}
		}
		if (flag)
		{
			return r.All;
		}
		return false;
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private static void BySlot(ZEntity player, int slot)
	{
		ZBattleUtils.InputSkillBySlot(player, slot);
	}

	private void RequestCurrent(ZEntity player, int slot, int id)
	{
		if (!unavailableOverload)
		{
			try
			{
				BySlot(player, slot);
				return;
			}
			catch (MissingMethodException)
			{
				unavailableOverload = true;
			}
		}
		if (id > 0)
		{
			ZBattleUtils.InputSkillBySlot(player, slot, id);
		}
	}

	private bool WatchCooldown(ZEntity player, int k)
	{
		return TargetOnCooldown(player, k);
	}

	private bool TargetOnCooldown(ZEntity player, int target, bool unknownBlocked = false)
	{
		CdState cdState = watchedCooldowns[target];
		if (cdState == CdState.Unread)
		{
			try
			{
				cdState = ReadCooldown(player, target);
			}
			catch (Exception ex)
			{
				if (!cooldownWarning)
				{
					cooldownWarning = true;
					api.Log.Warning("PassionTrace cooldown " + ex.Message);
				}
				cdState = CdState.Unknown;
			}
			watchedCooldowns[target] = cdState;
		}
		if (cdState != CdState.Cooling)
		{
			if (unknownBlocked)
			{
				return cdState == CdState.Unknown;
			}
			return false;
		}
		return true;
	}

	private CdState ReadCooldown(ZEntity player, int k)
	{
		int slotId = SlotOf(k);
		try
		{
			SkillControlDataMgr instance = ZSingleton<SkillControlDataMgr>.Instance;
			if (instance != null && instance.TryGetSkillDataBySlotId(slotId, out var data) && data != null)
			{
				return (!data.SlotIsInCD()) ? CdState.Ready : CdState.Cooling;
			}
		}
		catch (Exception ex)
		{
			if (!cooldownWarning)
			{
				cooldownWarning = true;
				api.Log.Warning("InputHelper slot CD fallback " + ex.Message);
			}
		}
		int num = ObservedId(player, k);
		if (num <= 0)
		{
			return CdState.Unknown;
		}
		if (!ZBattleUtils.CheckSkillInCd(player, num))
		{
			return CdState.Ready;
		}
		System.Collections.Generic.IReadOnlyList<SkillCooldown> readOnlyList = frameCooldowns ?? (frameCooldowns = service.LocalCooldowns);
		if (readOnlyList != null)
		{
			for (int i = 0; i < readOnlyList.Count; i++)
			{
				SkillCooldown skillCooldown = readOnlyList[i];
				if (skillCooldown.SkillId == num && skillCooldown.ChargeCount > 0)
				{
					return CdState.Ready;
				}
			}
		}
		return CdState.Cooling;
	}

	private void RefreshBattleMask()
	{
		battleMask = (cfg.BattleRules ? BattleMask() : 0);
		ListenAi();
	}

	private static bool EnabledRule(Rule r)
	{
		if (r.On)
		{
			foreach (Condition item in r.Items)
			{
				if (item.On)
				{
					return true;
				}
			}
		}
		return false;
	}

	private int BattleMask()
	{
		int num = 0;
		for (int i = 1; i <= 5; i++)
		{
			if (!cfg.GroupOn[i])
			{
				continue;
			}
			if (EnabledRule(cfg.Rules[i]))
			{
				num |= 1 << i;
				continue;
			}
			foreach (Rule item in cfg.Extra[i])
			{
				if (EnabledRule(item))
				{
					num |= 1 << i;
					break;
				}
			}
		}
		return num;
	}

	private void RepeatStep()
	{
		try
		{
			if (editOpen)
			{
				ForgetAi();
				PauseRepeat("조건 편집 중 · 저장 후 재개");
				return;
			}
			bool flag = cfg.BattleRules && battleMask != 0;
			if (!flag && (!cfg.Repeat || cfg.Mask == 0))
			{
				PauseRepeat(cfg.BattleRules ? "자동전투 · 조건부 입력 꺼짐" : "대기");
				return;
			}
			int num = 0;
			bool flag2 = false;
			if (Application.isFocused)
			{
				for (int i = ((!flag) ? 1 : 0); i < 6; i++)
				{
					int num2 = 1 << i;
					if ((flag || (cfg.Mask & num2) != 0) && Input.GetKey(physicalKeys[i]))
					{
						flag2 = true;
						if (i > 0 && cfg.Repeat && (cfg.Mask & num2) != 0)
						{
							num |= num2;
						}
					}
				}
			}
			bool flag3 = flag && !flag2;
			double now = Now;
			if (flag3 && now < nextIdleCheck)
			{
				return;
			}
			if (!flag3 && aiTarget != 0L)
			{
				ForgetAi();
			}
			nextIdleCheck = 0.0;
			if ((!flag3 && num == 0) || !service.IsAvailable || service.LocalEntityId.IsNone)
			{
				ForgetAi();
				PauseRepeat("대기");
				return;
			}
			ZInputManager instance = ZSingleton<ZInputManager>.Instance;
			if (instance == null || instance.GetActiveFirstSchemeId() != 1)
			{
				ForgetAi();
				PauseRepeat("전투 입력 대기");
				return;
			}
			ZEntityMgr instance2 = ZSingleton<ZEntityMgr>.Instance;
			ZEntity zEntity = instance2?.MainEntity;
			if (zEntity == null)
			{
				ForgetAi();
				PauseRepeat("대기");
				return;
			}
			if (flag3)
			{
				if (!zEntity.GetIsAutoBattle())
				{
					ForgetAi();
					PauseRepeat("자동전투 대기");
					nextIdleCheck = now + 40.0;
					return;
				}
				if (!listening)
				{
					PauseRepeat("AI 감지 연결 실패");
					return;
				}
				if (!TargetReady(instance2, zEntity))
				{
					nextIdleCheck = now + 100.0;
					return;
				}
				num = battleMask;
			}
			if (automaticSource != flag3)
			{
				ClearHeld();
				automaticSource = flag3;
			}
			int num3 = ((enabled && !burst.Pending) ? zEntity.GetSkillId() : 0);
			bool flag4 = enabled && (burst.Pending || num3 == 2313 || num3 == 231330 || num3 == 2332 || num3 == 233230);
			if (!flag4 && num == heldMask && Waiting(num, now))
			{
				State(flag3 ? "자동전투 · 조건 확인 중" : activeLabels[num]);
				return;
			}
			sampled = (indexed = (unavailable = false));
			stormCache?.Clear();
			bool flag5 = (num & (num - 1)) == 0;
			Array.Fill(ids, -1);
			Array.Fill(observed, -1);
			Array.Clear(watchedCooldowns, 0, 7);
			int num4 = 0;
			int num5 = -1;
			int num6 = -1;
			for (int j = 0; j < 6; j++)
			{
				int num7 = 1 << j;
				if ((num & num7) == 0)
				{
					if ((heldMask & num7) != 0)
					{
						ResetKey(j);
					}
					continue;
				}
				if ((heldMask & num7) == 0)
				{
					ResetKey(j);
					due[j] = now + (double)cfg.Ms;
					if (!flag3)
					{
						originalSkill[j] = Skill(zEntity, j);
					}
				}
				if (flag4)
				{
					due[j] = now + (double)cfg.Ms;
					continue;
				}
				bool flag6 = now >= due[j];
				if (!flag6 && matched[j] == 0)
				{
					continue;
				}
				System.Collections.Generic.List<Rule> list = cfg.Extra[j];
				Rule rule = null;
				int num8 = -1;
				if (cfg.GroupOn[j] && (list.Count > 0 || cfg.Rules[j].On))
				{
					for (int k = 0; k <= list.Count; k++)
					{
						int num9 = 1 << k;
						Rule rule2 = ((k == 0) ? cfg.Rules[j] : list[k - 1]);
						if (!flag6 || rule != null)
						{
							if (matched[j] >> k == 0)
							{
								break;
							}
							if ((matched[j] & num9) == 0)
							{
								continue;
							}
						}
						if (!Check(rule2, zEntity, flag5 && list.Count == 0))
						{
							matched[j] &= ~num9;
						}
						else if (flag6 && rule == null && (matched[j] & num9) == 0 && ((!flag3 && rule2.Target == j && !rule2.KeepOnCooldown) || !TargetOnCooldown(zEntity, rule2.Target, flag3 || rule2.KeepOnCooldown)))
						{
							rule = rule2;
							num8 = k;
							if (rule2.Once)
							{
								matched[j] |= num9;
							}
						}
					}
				}
				if (!flag6)
				{
					continue;
				}
				due[j] += cfg.Ms;
				if (due[j] <= now)
				{
					due[j] = now + (double)cfg.Ms;
				}
				if (!(rule == null && flag3))
				{
					if (rule == null || rule.Also)
					{
						num4 |= num7;
					}
					if (rule != null)
					{
						num4 |= 1 << rule.Target;
					}
					if (num5 < 0 || (rule != null && rule.Target == 0))
					{
						num5 = j;
						num6 = rule?.Target ?? j;
						priorityIndex = num8;
					}
				}
			}
			heldMask = num;
			State(flag4 ? "열정발산 우선" : (flag3 ? "자동전투 · 조건 확인 중" : activeLabels[num]));
			if (num4 == 0)
			{
				return;
			}
			for (int l = 0; l < 7; l++)
			{
				if ((num4 & (1 << l)) == 0)
				{
					continue;
				}
				int num10 = Skill(zEntity, l);
				if (num10 == 0)
				{
					int num11 = ObservedId(zEntity, l);
					RequestCurrent(zEntity, SlotOf(l), num11);
					if (unavailableOverload && num11 <= 0 && num6 == l)
					{
						num6 = -2;
					}
				}
				else if (num10 < 0)
				{
					if (num6 == l)
					{
						num6 = -2;
					}
				}
				else
				{
					if (enabled && (num10 == 2313 || num10 == 231330 || num10 == 2332 || num10 == 233230) && burst.Pending)
					{
						continue;
					}
					int num12;
					if (!flag3)
					{
						num12 = (((num & (1 << l)) != 0) ? 1 : 0);
						if (num12 != 0 && originalSkill[l] <= 0)
						{
							originalSkill[l] = num10;
						}
					}
					else
					{
						num12 = 0;
					}
					if (num12 != 0 && originalSkill[l] != num10)
					{
						RequestCurrent(zEntity, SlotOf(l), num10);
					}
					else
					{
						ZBattleUtils.InputSkillBySlot(zEntity, SlotOf(l), num10);
					}
				}
			}
			if (num5 >= 0)
			{
				Route(num5, num6);
			}
		}
		catch (Exception ex)
		{
			cfg.BattleRules = false;
			StartRepeat(on: false);
			State("반복 오류 · " + ex.GetType().Name);
			api.Log.Error("InputHelper " + ex);
		}
	}

	private int ResolveId(int raw, int slot, int key = -1)
	{
		if (raw > 0)
		{
			return raw;
		}
		try
		{
			SkillControlDataMgr instance = ZSingleton<SkillControlDataMgr>.Instance;
			if (instance == null)
			{
				return 0;
			}
			try
			{
				if (instance.TryGetSkillDataBySlotId(slot, out var data) && data != null)
				{
					int skillId = data.SkillId;
					if (key >= 0 && watchedCooldowns[key] == CdState.Unread)
					{
						try
						{
							watchedCooldowns[key] = ((!data.SlotIsInCD()) ? CdState.Ready : CdState.Cooling);
						}
						catch (Exception)
						{
						}
					}
					if (skillId > 0)
					{
						return skillId;
					}
				}
			}
			catch (Exception)
			{
			}
			return Math.Max(0, instance.TryGetSkillIdBySlotId(slot));
		}
		catch (Exception)
		{
			return 0;
		}
	}

	private int ObservedId(ZEntity player, int k)
	{
		if (observed[k] < 0)
		{
			observed[k] = ResolveId(Skill(player, k), SlotOf(k), k);
		}
		return observed[k];
	}

	private static bool StandardStorm(Condition c)
	{
		if (c.Resource == stormIds[c.Kind - 5])
		{
			return c.BuffSource == (c.Kind == 6);
		}
		return false;
	}

	private static int Scale(int k)
	{
		if (k != 8)
		{
			return 1;
		}
		return 100;
	}

	private static string DisplayValue(int v, int k)
	{
		return ((decimal)v / (decimal)Scale(k)).ToString("0.##", CultureInfo.InvariantCulture);
	}

	private void PickKind(int index)
	{
		if ((uint)index < kindOrder.Length)
		{
			windMax = -1;
			kind = kindOrder[index];
			minimum = 1;
			from = (hint = "");
			threshold = ((kind >= 5) ? "1" : "100");
			comparison = 0;
			if (kind == 3)
			{
				nextPreview = 0.0;
				Preview();
			}
			if (kind >= 5)
			{
				nextStorm = 0.0;
				StormTick();
			}
			Dirty();
		}
	}

	private void AddStorm()
	{
		if (!int.TryParse(threshold, out var result) || result < 0 || result > StormLimit)
		{
			hint = $"0~{StormLimit} 사이 정수를 입력하세요.";
			Dirty();
		}
		else
		{
			draft.Items.Add(new Condition
			{
				Kind = kind,
				Resource = stormIds[kind - 5],
				BuffSource = (kind == 6),
				Op = comparison,
				Id = result
			});
			hint = "목록에 적용 후 저장하세요.";
			Dirty();
		}
	}

	private int ResourceValue(ZEntity player, int id)
	{
		if (stormCache == null)
		{
			stormCache = new System.Collections.Generic.Dictionary<int, int>();
		}
		if (!stormCache.TryGetValue(id, out var value))
		{
			value = (stormCache[id] = ReadEnergy(player, id));
		}
		return value;
	}

	private int StormValue(ZEntity player, Condition c)
	{
		if (!c.BuffSource)
		{
			return ResourceValue(player, c.Resource);
		}
		if (c.Kind == 6 && StandardStorm(c) && ResourceValue(player, 12041) < 0 && ResourceValue(player, 12051) < 0)
		{
			return -1;
		}
		if (!indexed && !unavailable)
		{
			HasBuffCondition(c, single: false);
		}
		if (indexed && !unavailable)
		{
			return stackIndex.GetValueOrDefault(c.Resource);
		}
		return -1;
	}

	private bool StormMatch(ZEntity player, Condition c)
	{
		return CompareGauge(StormValue(player, c), c.Op, c.Id * Scale(c.Kind));
	}

	private void StormTick()
	{
		if (Now < nextStorm)
		{
			return;
		}
		nextStorm = Now + 200.0;
		int num = -1;
		windMax = -1;
		try
		{
			ZEntity zEntity = ZSingleton<ZEntityMgr>.Instance?.MainEntity;
			indexed = (unavailable = false);
			stormCache?.Clear();
			if (zEntity != null && kind >= 8)
			{
				windMax = ResourceValue(zEntity, (kind == 8) ? 14017 : ((kind == 10) ? 28017 : 14007));
			}
			if (zEntity != null)
			{
				num = StormValue(zEntity, new Condition
				{
					Kind = kind,
					Resource = stormIds[kind - 5],
					BuffSource = (kind == 6)
				});
			}
		}
		catch
		{
			num = -1;
		}
		object obj3;
		if (num >= 0)
		{
			string text = DisplayValue(num, kind);
			string obj2 = ((windMax > 0) ? ("/" + DisplayValue(windMax, kind)) : "");
			int num2 = kind;
			obj3 = text + obj2 + ((num2 == 7 || num2 == 8) ? " pt" : "개");
		}
		else
		{
			obj3 = "조회 불가";
		}
		string text2 = (string)obj3;
		if (num >= 0 && int.TryParse(threshold, out var result) && result >= 0 && result <= StormLimit)
		{
			text2 += (CompareGauge(num, comparison, result * Scale(kind)) ? " · 충족" : " · 미충족");
		}
		if (stormText != text2)
		{
			stormText = text2;
			Dirty();
		}
	}

	private ColumnElement StormForm()
	{
		return Col(Row(Txt(() => "현재 수치", 110), Txt(() => stormText, 310, strong: true)), Row(Txt(() => "비교 조건", 110), Drop(() => comparison, comparisons, delegate(int v)
		{
			comparison = v;
			Dirty();
		})), Row(Txt(() => "기준 수치", 110), Btn("−", delegate
		{
			Adjust(-1);
		}, 40), new InputElement(() => threshold, delegate(string v)
		{
			threshold = v;
		}, 85f, delegate(string v)
		{
			threshold = v;
		}), Btn("+", delegate
		{
			Adjust(1);
		}, 40), Txt(() => $"0~{StormLimit}", 70)));
	}

	private long LiveTarget(ZEntityMgr mgr, ZEntity player, out string status)
	{
		status = "타겟 대기";
		try
		{
			ZEntity zEntity = player.GetTarget();
			long num;
			if (zEntity != null)
			{
				num = zEntity.Uuid;
				if (num == 0L)
				{
					status = "전투 대상 ID 대기";
					return 0L;
				}
			}
			else
			{
				num = player.AsPureEntity().GetAttrTargetId();
				if (num == 0L)
				{
					ZWorld instance = ZSingleton<ZWorld>.Instance;
					if (instance == null)
					{
						status = "월드 정보 대기";
						return 0L;
					}
					if (instance.IsDestroying)
					{
						status = "지역 전환 중";
						return 0L;
					}
					num = instance.LockTargetUuid;
				}
				if (num == 0L)
				{
					return 0L;
				}
				zEntity = mgr.GetEntity(num);
			}
			if (zEntity == null || zEntity.IsDestroying || zEntity.EntityState != EEntityState.ERunning)
			{
				status = "타겟 정보 대기";
				return 0L;
			}
			if (zEntity.EntType != EEntityType.EntMonster)
			{
				status = "몬스터 아님";
				return 0L;
			}
			if (zEntity.GetAttrState() == EActorState.ActorStateDead)
			{
				status = "타겟 사망";
				return 0L;
			}
			if (zEntity.AsPureEntity().GetCampWithPlayer() != ECampRelation.Hostile)
			{
				status = "적대 몬스터 대기";
				return 0L;
			}
			status = "AI 스킬 대기";
			return num;
		}
		catch (Exception ex)
		{
			if (!targetWarning)
			{
				targetWarning = true;
				api.Log.Warning("InputHelper target " + ex);
			}
			status = "타겟 조회 실패";
			return 0L;
		}
	}

	private bool TargetReady(ZEntityMgr mgr, ZEntity player)
	{
		string status;
		long num = LiveTarget(mgr, player, out status);
		if (num == 0L || num != aiTarget)
		{
			ForgetAi();
			PauseRepeat(status);
			return false;
		}
		if (activeTarget != num)
		{
			ClearHeld();
			activeTarget = num;
		}
		return true;
	}
}
