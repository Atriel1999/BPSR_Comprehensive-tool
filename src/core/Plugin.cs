using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Plugins;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget
{
    /// <summary>
    /// 엘리트타겟
    ///  - 범위(기본 8m) 안 엘리트 중 "현재 HP 숫자"가 가장 큰 대상으로 타겟을 자동 고정한다. 엘리트가 없으면 관여하지 않고, 50m 안에 보스가 있으면 멈춘다.
    ///  - 범위 안 엘리트 목록을 보여주고, 클릭하면 그 대상으로 고정한다.
    ///  - 던전 안에서 본 몬스터(설정ID, 이름, 등급, 최대HP)를 던전별 파일로 모은다.
    ///  - (선택) 자리 고정: 주변에 엘리트가 없으면 고정한 자리로 걸어서 돌아간다.
    ///  - (선택) 파티원 살리기: 주변에 쓰러진 파티원이 있으면 걸어가서 F를 한 번 누른다. 공격/스킬 입력은 하지 않는다.
    /// </summary>
    public sealed partial class Plugin : IStellarPlugin, IDisposable
    {
        private const string Version = "3.3.0";
        private const string Title = "극한 엘리트타겟";
        private const string FieldTitle = "필드 방치 위치고정";
        private const string HubTitle = "종합툴";
        private const int ListRows = 8;
        private const long TickMs = 250;           // 타겟 판단 주기
        private const long MinSwitchMs = 500;      // 자동 전환 최소 간격
        private const long ManualHoldMs = 3000;    // 직접 타겟을 바꾸면 이 시간 동안 자동 전환을 쉰다
        private const long LogScanMs = 1000;       // 몬스터 이름 기록 주기 (던전 안에서만)
        private const long DungeonInfoMs = 2000;
        private const long LogSaveMs = 15000;
        private const float BossPauseRange = 50f;   // 이 거리 안에 살아 있는 보스가 있으면 자동 타겟을 멈춘다
        // 최대 15m: 게임이 고정을 자동으로 푸는 거리(직업별 약 18m)보다 안쪽으로 둔다.
        private const float RangeMin = 1f, RangeMax = 15f, RangeDefault = 8f;

        private const string DungeonChunk = @"
rawset(_G, '__et_out', '')
pcall(function()
  local did = Z.StageMgr.GetCurrentDungeonId() or 0
  local name, diff = '', 0
  if did ~= 0 then
    pcall(function() local r = Z.TableMgr.GetTable('DungeonsTableMgr').GetRow(did, true); if r ~= nil then name = r.Name end end)
    pcall(function() diff = Z.ContainerMgr.DungeonSyncData.dungeonSceneInfo.difficulty or 0 end)
  end
  name = tostring(name):gsub('[\t\r\n]', ' ')
  rawset(_G, '__et_out', tostring(did) .. '\t' .. name .. '\t' .. tostring(diff))
end)
";

        private readonly IPluginServices _s;
        private readonly GameApi _api;
        private IWindowControl? _window;
        private IDisposable? _launcher;
        private IWindowControl? _fieldWindow, _hub;
        private IConfigSection? _cfg;
        private Life? _life;
        private Guild? _guild;
        private bool _uiBuilt;
        private bool _loggedError;

        // 설정
        private bool _auto = false;
        private float _range = RangeDefault;
        private bool _logMonsters = false;


        // ---- 언어: Stellar 언어 설정(기본 '게임 따라감')을 따른다. 한국어는 원문, 그 외는 Lang.*.json ----
        private string _uiLang = "";
        private string CurLang() { try { return _s.Localization.Language ?? ""; } catch { return ""; } }
        // 번역은 코어 안의 Lang.*.json 을 직접 읽는다 (코어만 업데이트해도 번역이 같이 바뀌게)
        private static readonly Dictionary<string, Dictionary<string, string>?> _cat = new();
        private static Dictionary<string, string>? Catalog(string lang)
        {
            if (_cat.TryGetValue(lang, out var d)) return d;
            d = null;
            try
            {
                using var st = typeof(Plugin).Assembly.GetManifestResourceStream("Lang." + lang + ".json");
                if (st != null) { using var r = new StreamReader(st); d = MiniJson.FlatObject(r.ReadToEnd()); }
            }
            catch { }
            _cat[lang] = d;
            return d;
        }
        private string L(string ko)
        {
            try
            {
                string lang = _s.Localization.Language ?? "";
                if (lang == "ko" || lang.Length == 0) return ko;
                var c = Catalog(lang);
                if (c != null && c.TryGetValue(ko, out var v)) return v;
                return _s.Localization.T(ko);
            }
            catch { return ko; }
        }
        private string F(string ko, params object[] a)
        {
            try { return string.Format(CultureInfo.InvariantCulture, L(ko), a); }
            catch { return ko; }
        }

        // ---- 던전 구분은 게임 언어와 무관하게 던전 ID로 (설정 저장 키는 기존 한국어 이름 그대로) ----
        // 극한 던전 6종만 (불안정 공간·개척국·기타 던전은 기록/설정 대상 아님)
        private static readonly (string Key, int[] Ids, int ShowId)[] SeasonDungeonIds =
        {
            ("미망・거룡의 발톱", new[] { 1233, 1234, 1235 }, 1234),
            ("미망・검은 안개 요새", new[] { 1343, 1344 }, 1343),
            ("미망・빛이 흐르는 들판", new[] { 1721, 1722, 1723 }, 1722),
            ("먼 하늘의 신단", new[] { 1901, 1931, 1932 }, 1901),
            ("거울 속의 심판", new[] { 6593, 6594 }, 6593),
            ("황폐한 정원", new[] { 6610, 6613, 6614, 6615 }, 6613),
        };
        // 지난 시즌 기록 정리용 (한 번만 지움)
        private static readonly string[] OldKeys = { "저주받은 무덤", "기계화 처리소", "안개 속 사냥터", "환해 암초 지대", "침식・거탑 유적", "침식・티나의 정신 세계" };
        private static readonly int[] OldIds = { 6511, 6512, 6513, 6514, 6515, 6523, 6524, 6525, 6543, 6544, 6545, 6563, 6564, 6565, 1150, 1151, 1152, 1631, 1632, 1633 };
        private static string? SeasonKey(long did, string name)
        {
            foreach (var d in SeasonDungeonIds)
                if (Array.IndexOf(d.Ids, (int)did) >= 0) return d.Key;
            return null;
        }
        private bool InExtreme => _did != 0 && SeasonKey(_did, "") != null;
        private bool AutoActive => _auto && InExtreme;   // 자동 타겟은 극한 던전 6종에서만
        private string DungeonKey => SeasonKey(_did, _dname) ?? _dname.Trim();
        // 게임 언어로 된 던전 이름 (던전 표에서 읽어 둠)
        private readonly Dictionary<string, string> _dungeonDisplay = new();
        private bool _displayLoaded;
        private string DungeonDisplay(string key) => _dungeonDisplay.TryGetValue(key, out var v) && v.Length > 0 ? v : L(key);
        private void LoadDungeonDisplay()
        {
            if (_displayLoaded) return;
            try
            {
                ILua lua = _s.Lua;
                if (!lua.Ready) return;
                var sb = new StringBuilder("local t={} local T=Z.TableMgr.GetTable('DungeonsTableMgr') ");
                foreach (var d in SeasonDungeonIds)
                    sb.Append($"pcall(function() local r=T.GetRow({d.ShowId},true) t[#t+1]=(r and r.Name or '') end) ");
                sb.Append("rawset(_G,'__et_dn',table.concat(t,'\\t'))");
                lua.DoString(sb.ToString());
                string[] names = (lua.ReadGlobalString("__et_dn") ?? "").Split('\t');
                for (int i = 0; i < SeasonDungeonIds.Length && i < names.Length; i++)
                    if (names[i].Trim().Length > 0) _dungeonDisplay[SeasonDungeonIds[i].Key] = names[i].Trim();
                _displayLoaded = true;
            }
            catch { }
        }

        // 기본 제외 엘리트 (던전 → 설정 ID). 채팅에서 정한 목록을 여기에 넣는다.
        private static readonly Dictionary<string, int[]> DefaultExcludedIds = new();
        // 기본 우선순위 (던전 → (순위, 설정 ID)). 처음 한 번만 넣는다. 나머지는 순위 없음 = HP 큰 순.
        private static readonly Dictionary<string, (int Tier, int[] Ids)[]> DefaultTierIds = new()
        {
            // 황폐한 정원: 1순위 환상꽃(아직 자라지 않은 환상꽃 포함), 2순위 시련・엘리트
            ["황폐한 정원"] = new[] { (1, new[] { 6611034, 6611039, 6611020, 6611021 }), (2, new[] { 6611024 }) },
            // 빛이 흐르는 들판(나뽀): 잡몹 구간은 나뽀 영혼 3종(태도·활·기타) 최우선
            ["미망・빛이 흐르는 들판"] = new[] { (1, new[] { 1955, 1956, 1957 }) },
        };
        // 보스전에서 무조건 보스만 (던전 → 먼저 고를 보스 설정 ID). 보스가 50m 안에 있으면 다른 몹은 락온 자체를 막는다.
        private static readonly Dictionary<string, int[]> BossOnlyDungeons = new()
        {
            ["미망・빛이 흐르는 들판"] = new[] { 33420 },
        };

        // 상태
        private long _nextTick, _lastSwitch, _manualUntil, _lastSet;
        private long _locked;
        private int _switches;
        private bool _bossNear, _bossOnlyActive;

        // 단축키
        private IHotkeyAction? _hkAuto;

        private readonly List<Mob> _scan = new();
        private List<Mob> _list = new();
        private int _candidates;

        // 몬스터 기록
        private long _nextInfo, _nextLogScan, _nextLogSave;
        private long _did;
        private string _dname = "";
        private int _diff;
        private readonly List<Mob> _logScan = new();
        private readonly Dictionary<string, MobRecord> _records = new();   // key = 설정ID|단계
        private readonly HashSet<long> _runSeen = new();
        private readonly HashSet<string> _runKeys = new();
        private string _logFile = "";
        private bool _logDirty;

        private sealed class MobRecord
        {
            public int ConfigId;
            public int Diff;
            public string Name = "";
            public string Rank = "";
            public long MaxHp;
            public int Seen;          // 누적 마릿수 (판마다 서로 다른 개체 수)
            public int Runs;          // 등장한 판 수
            public string FirstPos = "";
            public string LastDate = "";
        }

        public string Name => "종합툴";

        public Plugin(IPluginServices services)
        {
            _s = services;
            _api = new GameApi(services);
            _s.Framework.Update += OnUpdate;
            _s.Log.Info("[EliteTarget] v" + Version + " loaded");
        }

        public void Dispose()
        {
            try { SaveLog(); } catch { }
            try { _life?.Dispose(); } catch { }
            try { _guild?.Dispose(); } catch { }
            try { _hkAuto?.Dispose(); _hkAnchor?.Dispose(); } catch { }
            try { if (_keyUpAt != 0) Keys.Up(); } catch { }
            try { Mover.Uninstall(); } catch { }
            try { _s.Framework.Update -= OnUpdate; } catch { }
            try { Guard.Uninstall(); } catch { }
            try { _launcher?.Dispose(); } catch { }
            try { _window?.Remove(); } catch { }
            try { _fieldWindow?.Remove(); _hub?.Remove(); } catch { }
        }

        // ------------------------------------------------------------------
        private void OnUpdate(float dt)
        {
            try
            {
                long now = Environment.TickCount64;
                if (_uiBuilt && (_hasAnchor || _reviveOn || _keyUpAt != 0)) MotionTick(now);
                if (now < _nextTick) return;
                _nextTick = now + TickMs;

                if (!_uiBuilt) { _uiBuilt = true; LoadConfig(); try { _life = new Life(_s, L); _life.Init(); } catch (Exception ex) { _s.Log.Warning("[종합툴] 생활 수익 창 실패: " + ex.Message); } try { _guild = new Guild(_s, L, () => _life?.Rate ?? 0); _guild.Init(); } catch (Exception ex) { _s.Log.Warning("[종합툴] 길드 납품 창 실패: " + ex.Message); } BuildUi(); RegisterHotkeys(); Guard.Install(_s); _uiLang = CurLang(); try { CheckUpdate(); } catch { } }

                bool inWorld = false, loading = false;
                try { inWorld = _s.ClientState.Phase == GamePhase.World; } catch { }
                try { loading = (_s.ClientState.UiState & GameUIState.Loading) != GameUIState.None; } catch { }
                if (!inWorld || loading) { _list = new List<Mob>(); return; }
                try { _life?.Tick(); } catch { }
                try { _guild?.Tick(); } catch { }
                // 창 제목은 등록할 때 정해져서, 언어가 정해지거나 바뀌면 창을 다시 만든다 (게임 접속 직후 한 번)
                string lang = CurLang();
                if (lang != _uiLang)
                {
                    _uiLang = lang;
                    bool wasMain = false, wasSet = false, wasField = false, wasHub = false;
                    try { wasMain = _window?.IsShown ?? false; wasSet = _settings?.IsShown ?? false; wasField = _fieldWindow?.IsShown ?? false; wasHub = _hub?.IsShown ?? false; } catch { }
                    try { _window?.Remove(); } catch { }
                    try { _settings?.Remove(); } catch { }
                    try { _fieldWindow?.Remove(); } catch { }
                    try { _hub?.Remove(); } catch { }
                    try { _launcher?.Dispose(); } catch { }
                    _window = null; _settings = null; _fieldWindow = null; _hub = null; _launcher = null;
                    BuildUi();
                    try { if (wasMain) _window?.SetVisible(true); if (wasSet) _settings?.SetVisible(true); if (wasField) _fieldWindow?.SetVisible(true); if (wasHub) _hub?.SetVisible(true); } catch { }
                }

                bool windowOpen = false;
                try { windowOpen = _window?.IsShown ?? false; } catch { }

                // 자동 타겟이 꺼져 있고 창도 닫혀 있으면 주변을 훑지 않는다 (부담 0).
                if (_auto || windowOpen || AnchorScanNeeded || (_reviveOn && !_reviveFirst)) TargetTick(now);
                else if (Guard.Excluded.Count > 0) Guard.Excluded = new HashSet<long>();
                if (now >= _nextInfo) { _nextInfo = now + DungeonInfoMs; ReadDungeon(); }
                if (_logMonsters) LogTick(now);
            }
            catch (Exception ex)
            {
                if (!_loggedError)
                {
                    _loggedError = true;
                    _s.Log.Warning("[EliteTarget] " + (ex.InnerException?.Message ?? ex.Message));
                }
            }
        }

        private void TargetTick(long now)
        {
            // 엘리트는 설정 범위, 보스는 50m 안까지 본다.
            _api.Scan(_scan, onlyEliteBoss: true, maxDistance: Math.Max(_range, BossPauseRange), out _candidates);
            _bossNear = false;
            Prio? excl = CurrentPriority();
            var list = new List<Mob>(_scan.Count);
            // 제외 몹은 게임 타겟 선택 단계에서 막는다 (Guard) — 주변의 제외 몹 uuid 를 넘겨 줌
            var exSet = new HashSet<long>();
            if (excl != null)
                foreach (var m in _scan)
                    if (!m.IsBoss && Tier(excl, m) == Excluded) exSet.Add(m.Uuid);
            // 보스만 잡는 던전: 이름 있는 보스가 50m 안이면 보스 말고는 전부 락온 금지
            bool hasBoss = false;
            Mob onlyBoss = default;
            if (_did != 0 && BossOnlyDungeons.TryGetValue(DungeonKey, out var preferBoss))
            {
                foreach (var m in _scan)
                {
                    if (!m.IsBoss || !Named(m) || m.Distance < 0 || m.Distance > BossPauseRange || m.Hp <= 0) continue;
                    if (!hasBoss) { onlyBoss = m; hasBoss = true; continue; }
                    bool mp = Array.IndexOf(preferBoss, m.ConfigId) >= 0, bp = Array.IndexOf(preferBoss, onlyBoss.ConfigId) >= 0;
                    if (mp != bp ? mp : (m.Hp > onlyBoss.Hp || (m.Hp == onlyBoss.Hp && m.Distance < onlyBoss.Distance))) onlyBoss = m;
                }
                if (hasBoss)
                    foreach (var m in _scan)
                        if (m.Uuid != onlyBoss.Uuid) exSet.Add(m.Uuid);
            }
            Guard.Excluded = exSet;
            Guard.Enabled = AutoActive;
            UpdateEliteNear(excl);
            foreach (var m in _scan)
            {
                if (m.Distance < 0) continue;
                if (m.IsBoss) { if (m.Distance <= BossPauseRange) _bossNear = true; continue; }
                if (m.IsElite && m.Distance <= _range && Named(m) && Tier(excl, m) != Excluded) list.Add(m);
            }
            // 이 던전에 정해 둔 우선순위가 먼저, 그다음 현재 HP 숫자가 큰 순
            Prio? prio = CurrentPriority();
            list.Sort((a, b) =>
            {
                int pa = Tier(prio, a), pb = Tier(prio, b);
                return pa != pb ? pa.CompareTo(pb) : b.Hp.CompareTo(a.Hp);   // 같은 순위면 현재 HP 큰 쪽
            });
            _list = list;
            _locked = _api.LockedUuid();

            _bossOnlyActive = hasBoss;
            if (hasBoss)
            {
                if (AutoActive && _api.CanTarget && _locked != onlyBoss.Uuid && now - _lastSwitch >= 300)
                    if (_api.LockOn(onlyBoss.Uuid)) { _lastSet = onlyBoss.Uuid; _lastSwitch = now; _switches++; }
                return;
            }
            if (!AutoActive || !_api.CanTarget || _bossNear) return;

            // 타겟이 다른 대상으로 바뀌었을 때:
            //  - 범위 안 엘리트로 바뀌었으면 직접 고른 것으로 보고 잠시 유지
            //  - 일반 몹/범위 밖/풀림이면 게임이 멋대로 바꾼 것으로 보고 바로 다시 잡는다
            if (_locked != 0 && _locked != _lastSet)
            {
                bool toEliteInRange = list.Exists(m => m.Uuid == _locked);
                if (toEliteInRange) _manualUntil = now + ManualHoldMs;
                else _manualUntil = 0;
                _lastSet = _locked;
            }
            // 직접 고른 엘리트가 죽거나 범위를 벗어나면 유지를 끝낸다
            if (_manualUntil != 0 && !list.Exists(m => m.Uuid == _locked)) _manualUntil = 0;
            if (now < _manualUntil) return;

            // 혹시라도 제외 몹이 잡혀 있으면 바로 다른 엘리트로, 없으면 락온 해제
            if (_locked != 0 && exSet.Contains(_locked))
            {
                if (list.Count > 0) { if (_api.LockOn(list[0].Uuid)) { _lastSet = list[0].Uuid; _lastSwitch = now; } }
                else _api.CancelLock();
                return;
            }
            // 범위 안에 엘리트가 없으면 아무것도 하지 않는다 (일반 몹만 있을 때 관여 X).
            if (list.Count == 0) return;

            Mob b = list[0];
            if (b.Uuid == _locked) return;
            if (now - _lastSwitch < MinSwitchMs) return;
            if (_api.LockOn(b.Uuid))
            {
                _lastSet = b.Uuid;
                _lastSwitch = now;
                _switches++;
            }
        }

        private void ToggleAutoHotkey()
        {
            _auto = !_auto;
            Save("auto", _auto);
            try { _s.Notifications.Notify(_auto ? L("엘리트타겟: 자동 타겟 켜짐") : L("엘리트타겟: 자동 타겟 꺼짐"),
                _auto ? NotificationKind.Success : NotificationKind.Info, 1.5f); } catch { }
        }

        /// <summary>지난 시즌(시즌3) 우선순위·제외 설정과 몬스터 기록을 한 번 지운다.</summary>
        /// <summary>극한 던전 6종이 아닌 몬스터 기록(불안정 공간, 개척국 등)을 지운다.</summary>
        private void PurgeNonExtreme()
        {
            try
            {
                var keep = new HashSet<int>(SeasonDungeonIds.SelectMany(d => d.Ids));
                int n = 0;
                foreach (string f in _s.Data.List("monsters_"))
                {
                    string rest = f.Substring(f.IndexOf("monsters_", StringComparison.Ordinal) + "monsters_".Length);
                    int us = rest.IndexOf('_');
                    if (us > 0 && int.TryParse(rest.Substring(0, us), out int id) && !keep.Contains(id)) { _s.Data.Delete(f); n++; }
                }
                if (n > 0) _s.Log.Info("[종합툴] 극한 던전 외 기록 " + n + "개 삭제");
            }
            catch (Exception ex) { _s.Log.Warning("[종합툴] purge: " + ex.Message); }
        }

        private void PurgeOldSeason()
        {
            try
            {
                IConfigSection? c = _cfg;
                if (c == null || c.Get("purged_s3", false)) return;
                foreach (string k in OldKeys)
                    foreach (string pre in new[] { "prio3.", "prio2.", "prio.", "defex2.", "defex." })
                        c.RemoveByPrefix(pre + k);
                foreach (string f in _s.Data.List("monsters_"))
                {
                    string rest = f.Substring("monsters_".Length);
                    int us = rest.IndexOf('_');
                    if (us > 0 && int.TryParse(rest.Substring(0, us), out int id) && Array.IndexOf(OldIds, id) >= 0)
                        _s.Data.Delete(f);
                }
                c.Set("purged_s3", true);
                c.RemoveByPrefix("log_only_target");
                c.Save();
                _s.Log.Info("[EliteTarget] season 3 data removed");
            }
            catch (Exception ex) { _s.Log.Warning("[EliteTarget] purge: " + ex.Message); }
        }

        private void RegisterHotkeys()
        {
            return; // 단축키 없음
#pragma warning disable CS0162
            try
            {
                _hkAuto = _s.Hotkeys.DeclareAction(new HotkeyAction("elitetarget.toggleauto", L("엘리트타겟: 자동 타겟 켜기/끄기"),
                    new KeyBinding(StellarKeyCode.F9)), ToggleAutoHotkey);
                _hkAnchor = _s.Hotkeys.DeclareAction(new HotkeyAction("elitetarget.anchor", L("엘리트타겟: 자리 고정 / 해제"),
                    new KeyBinding(StellarKeyCode.F10)), AnchorHotkey);
            }
            catch (Exception ex) { _s.Log.Warning("[EliteTarget] hotkeys: " + ex.Message); }
#pragma warning restore CS0162
        }

        private string KeyText(IHotkeyAction? a) => a?.CurrentBinding?.ToString() ?? L("미지정");

        private void ClickRow(int i)
        {
            var list = _list;
            if (i < 0 || i >= list.Count) return;
            long uuid = list[i].Uuid;
            if (_api.LockOn(uuid))
            {
                _lastSet = uuid;
                _manualUntil = Environment.TickCount64 + ManualHoldMs;   // 클릭한 대상을 잠시 유지
            }
        }

        // ------------------------------------------------------------------
        // 몬스터 이름 기록
        // ------------------------------------------------------------------
        private void LogTick(long now)
        {
            if (_did == 0 || !LogAllowed) return;

            if (now >= _nextLogScan)
            {
                _nextLogScan = now + LogScanMs;
                _api.Scan(_logScan, onlyEliteBoss: false, maxDistance: 0, out _);
                string date = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                foreach (var m in _logScan)
                {
                    if (m.ConfigId <= 0) continue;
                    string key = m.ConfigId + "|" + _diff;
                    if (!_records.TryGetValue(key, out var r))
                    {
                        r = new MobRecord { ConfigId = m.ConfigId, Diff = _diff };
                        _records[key] = r;
                    }
                    if (r.Name.Length == 0 || r.Name.StartsWith("#")) r.Name = m.Name;
                    r.Rank = m.Rank;
                    if (m.MaxHp > r.MaxHp) r.MaxHp = m.MaxHp;
                    if (_runSeen.Add(m.Uuid))
                    {
                        r.Seen++;
                        if (r.FirstPos.Length == 0)
                            r.FirstPos = string.Format(CultureInfo.InvariantCulture, "{0:0.0},{1:0.0},{2:0.0}", m.X, m.Y, m.Z);
                    }
                    if (_runKeys.Add(key)) r.Runs++;
                    r.LastDate = date;
                    _logDirty = true;
                }
            }
            if (now >= _nextLogSave && _logDirty)
            {
                _nextLogSave = now + LogSaveMs;
                SaveLog();
            }
        }

        private void ReadDungeon()
        {
            long did = 0; string name = ""; int diff = 0;
            try
            {
                ILua lua = _s.Lua;
                if (lua.Ready)
                {
                    lua.DoString(DungeonChunk);
                    string[] p = (lua.ReadGlobalString("__et_out") ?? "").Split('\t');
                    if (p.Length >= 3)
                    {
                        long.TryParse(new string(p[0].TakeWhile(c => char.IsDigit(c) || c == '-').ToArray()), out did);
                        name = p[1];
                        int.TryParse(new string(p[2].TakeWhile(char.IsDigit).ToArray()), out diff);
                    }
                }
            }
            catch { }
            // 길드 로비 같은 던전 아닌 곳은 기록하지 않는다.
            if (did == 12000 || name.Contains("로비")) did = 0;

            if (did != _did)
            {
                SaveLog();
                _records.Clear();
                _runSeen.Clear();
                _runKeys.Clear();
                _did = did; _dname = name; _diff = diff;
                _logFile = "";
                if (did != 0)
                {
                    string safe = name.Replace(' ', '_');
                    foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
                    _logFile = $"monsters_{did}_{safe}.tsv";
                    LoadLog();
                }
            }
            else
            {
                _diff = diff;
            }
        }

        private bool LogAllowed
        {
            get
            {
                return SeasonKey(_did, "") != null;   // 극한 던전 6종만 기록
            }
        }

        private const string LogHeader = "설정ID\t단계\t이름\t등급\t최대HP\t누적마릿수\t등장판수\t처음본위치\t마지막확인";

        private void LoadLog()
        {
            try
            {
                byte[]? data = _s.Data.Read(_logFile);
                if (data == null) return;
                foreach (string line in Encoding.UTF8.GetString(data).Split('\n'))
                {
                    string[] c = line.TrimEnd('\r').Split('\t');
                    if (c.Length < 9 || !int.TryParse(c[0], out int cfg)) continue;
                    int.TryParse(c[1], out int diff);
                    long.TryParse(c[4], out long maxHp);
                    int.TryParse(c[5], out int seen);
                    int.TryParse(c[6], out int runs);
                    _records[cfg + "|" + diff] = new MobRecord
                    {
                        ConfigId = cfg, Diff = diff, Name = c[2], Rank = c[3], MaxHp = maxHp,
                        Seen = seen, Runs = runs, FirstPos = c[7], LastDate = c[8]
                    };
                }
            }
            catch { }
        }

        private void SaveLog()
        {
            if (!_logDirty || _logFile.Length == 0) return;
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine($"# 엘리트타겟 몬스터 기록  던전 {_dname} (id={_did})");
                sb.AppendLine(LogHeader);
                foreach (var r in _records.Values
                             .OrderBy(r => r.Diff)
                             .ThenBy(r => r.Rank == "보스" ? 0 : (r.Rank == "엘리트" || r.Rank == "정예") ? 1 : 2)
                             .ThenByDescending(r => r.MaxHp))
                {
                    sb.Append(r.ConfigId).Append('\t').Append(r.Diff).Append('\t').Append(r.Name).Append('\t')
                      .Append(r.Rank).Append('\t').Append(r.MaxHp).Append('\t').Append(r.Seen).Append('\t')
                      .Append(r.Runs).Append('\t').Append(r.FirstPos).Append('\t').Append(r.LastDate).Append('\n');
                }
                _s.Data.Write(_logFile, Encoding.UTF8.GetBytes(sb.ToString()));
                _logDirty = false;
                foreach (var r in _records.Values) RememberElite(DungeonKey, r.ConfigId, r.Name, r.Rank, r.MaxHp);
            }
            catch (Exception ex)
            {
                _s.Log.Warning("[EliteTarget] save failed: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        // 화면
        // ------------------------------------------------------------------
        private static string N(long v) => v.ToString("N0", CultureInfo.InvariantCulture);

        private string StatusText()
        {
            if (_api.Problem.Length > 0 && !_api.Ok) return L("사용 불가: ") + L(_api.Problem);
            string auto = !_auto ? L("꺼짐")
                : !InExtreme ? L("대기 (극한 던전에서만 동작)")
                : _bossOnlyActive ? L("보스전 - 보스만 타겟")
                : _bossNear ? L("보스전 중 - 정지")
                : Environment.TickCount64 < _manualUntil ? L("켜짐 (직접 선택 유지 중)") : L("켜짐");
            string s = F("자동 타겟 {0}  ·  범위 {1:0}m  ·  엘리트 {2}", auto, _range, _list.Count);
            if (!_api.CanTarget && _api.Ok) s += "\n" + L(_api.Problem);
            s += "\n" + F("제외 차단 {0}", L(Guard.Status)) + (Guard.Excluded.Count > 0 ? F(" · 주변 제외 몹 {0}", Guard.Excluded.Count) : "") + (Guard.Blocked > 0 ? F(" · 막은 횟수 {0}", Guard.Blocked) : "");
            return s;
        }

        private string RowText(int i)
        {
            var list = _list;
            if (i >= list.Count) return "";
            var m = list[i];
            string mark = m.Uuid == _locked ? "▶ " : "   ";
            string dist = m.Distance >= 0 ? $"{m.Distance:0.0}m" : "?m";
            return $"{mark}{m.Name}   {N(m.Hp)} / {N(m.MaxHp)}   {dist}";
        }

        private string LogText()
        {
            if (!_logMonsters) return L("몬스터 이름 기록 꺼짐");
            if (_did == 0) return L("몬스터 이름 기록: 던전 밖");
            if (!LogAllowed) return F("몬스터 이름 기록: 극한 던전 아님 ({0})", _dname);
            int kinds = _records.Values.Count(r => r.Diff == _diff);
            return F("몬스터 이름 기록: {0} {1}종", _dname, kinds) + "\n" + _logFile;
        }

        private void LoadConfig()
        {
            try
            {
                _cfg = _s.Config.GetSection("elitetarget");
                _auto = _cfg.Get("auto", false);
                _range = Math.Clamp(_cfg.Get("range_v2", RangeDefault), RangeMin, RangeMax);
                _logMonsters = _cfg.Get("log_monsters", false);
                PurgeOldSeason();
                PurgeNonExtreme();
                _anchorOn = _cfg.Get("anchor_on", false);
                _returnWaitSec = Math.Clamp(_cfg.Get("return_wait_sec", 3f), WaitMin, WaitMax); _waitInput = WaitText();
                _reviveOn = _cfg.Get("revive_on", false);
                _reviveFirst = _cfg.Get("revive_first", true);
            }
            catch { }
        }

        private void Save(string key, object value)
        {
            try
            {
                switch (value)
                {
                    case bool b: _cfg?.Set(key, b); break;
                    case float f: _cfg?.Set(key, f); break;
                }
                _cfg?.Save();
            }
            catch { }
        }

        private static byte[]? _iconCache;
        private static byte[]? LoadIcon()
        {
            if (_iconCache != null) return _iconCache;
            try
            {
                using Stream? s = typeof(Plugin).Assembly.GetManifestResourceStream("icon_elite.png");
                if (s == null) return null;
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                return _iconCache = ms.ToArray();
            }
            catch { return null; }
        }

        // ------------------------------------------------------------------
        // 던전별 엘리트 우선순위
        // ------------------------------------------------------------------
        // 설정 창 던전 목록: 알려진 시즌 던전 + 기록이 있는 던전 전부
        private (string Category, string[] Dungeons)[] Categories
        {
            get
            {
                return new[] { ("던전", SeasonDungeonIds.Select(d => d.Key).ToArray()) };
            }
        }
        private const int PrioRows = 12;

        // 던전 이름 → (엘리트 이름 → (최대HP, 설정ID들)). 같은 이름은 한 줄로 묶는다.
        private readonly Dictionary<string, Dictionary<string, (long MaxHp, HashSet<int> Ids)>> _knownElites = new();
        // 던전 이름 → (엘리트 이름 → 순위 1..9). 같은 숫자 = 같은 순위.
        private readonly Dictionary<string, Prio> _prio = new();
        private const int MaxTier = 9;
        private const int Excluded = 99;   // 이 이름은 절대 타겟하지 않음
        // 처음 설정할 때 기본으로 제외해 두는 엘리트 (던전 → 이름들)
        private static readonly Dictionary<string, string[]> DefaultExcluded = new();
        private bool _knownLoaded;
        private int _setCat, _setDungeon;
        private List<(string Name, long MaxHp, int Ids, int Tier, int[] IdList)> _setRows = new();
        private IWindowControl? _settings;

        /// <summary>엘리트 순위: 몬스터 설정 ID 기준으로 저장 (게임 언어와 무관). ByName 은 옛 설정 중 아직 ID로 못 바꾼 이름만.</summary>
        private sealed class Prio
        {
            public readonly Dictionary<int, int> ById = new();
            public readonly Dictionary<string, int> ByName = new();
            public int Count => ById.Count + ByName.Count;
            public int Get(int id, string name)
                => ById.TryGetValue(id, out int t) ? t : ByName.TryGetValue(name, out t) ? t : int.MaxValue;
            public int GetRow(IEnumerable<int> ids, string name)
            {
                int best = int.MaxValue;
                foreach (int id in ids) if (ById.TryGetValue(id, out int t) && t < best) best = t;
                if (best == int.MaxValue && ByName.TryGetValue(name, out int n)) best = n;
                return best;
            }
            public void Clear() { ById.Clear(); ByName.Clear(); }
        }

        private static bool Named(Mob m) => m.Name.Length > 0 && !m.Name.StartsWith("#") && m.Name != "(이름 없음)";

        private static int Tier(Prio? prio, Mob m) => prio == null ? int.MaxValue : prio.Get(m.ConfigId, m.Name);

        private Prio? CurrentPriority()
        {
            if (_did == 0) return null;
            var p = Priority(DungeonKey);
            return p.Count > 0 ? p : null;
        }

        /// <summary>
        /// 저장 형식 (prio3.던전): 줄마다 "순위\tID,ID,...". 옛 형식(prio2.던전, "순위\t이름")은
        /// 수집 기록의 이름→ID 로 자동으로 옮기고, 못 옮긴 이름만 남겨 둔다.
        /// </summary>
        private Prio Priority(string dungeon)
        {
            if (_prio.TryGetValue(dungeon, out var d)) return d;
            d = new Prio();
            try
            {
                string? raw3 = _cfg?.Get<string>("prio3." + dungeon, "");
                if (!string.IsNullOrEmpty(raw3))
                    foreach (string line in raw3.Split('\n'))
                    {
                        int tab = line.IndexOf('\t');
                        if (tab <= 0 || !int.TryParse(line.Substring(0, tab), out int t) || t < 1) continue;
                        t = t == Excluded ? Excluded : Math.Min(t, MaxTier);
                        foreach (string ids in line.Substring(tab + 1).Split(','))
                            if (int.TryParse(ids.Trim(), out int id) && id > 0) d.ById[id] = t;
                    }
                string? raw2 = _cfg?.Get<string>("prio2." + dungeon, "");
                bool migrated = false;
                if (!string.IsNullOrEmpty(raw2))
                {
                    LoadKnownElites();
                    _knownElites.TryGetValue(dungeon, out var known);
                    foreach (string line in raw2.Split('\n'))
                    {
                        int tab = line.IndexOf('\t');
                        if (tab <= 0 || !int.TryParse(line.Substring(0, tab), out int t) || t < 1) continue;
                        t = t == Excluded ? Excluded : Math.Min(t, MaxTier);
                        string name = line.Substring(tab + 1);
                        if (known != null && known.TryGetValue(name, out var e) && e.Ids.Count > 0)
                        {
                            foreach (int id in e.Ids) if (!d.ById.ContainsKey(id)) d.ById[id] = t;
                            migrated = true;
                        }
                        else d.ByName[name] = t;
                    }
                }
                // 기본 제외 (ID) — 처음 한 번만 넣는다. 이후 × 로 풀면 다시 안 들어감.
                if (DefaultExcludedIds.TryGetValue(dungeon, out var defIds))
                {
                    string flag = "defex2." + dungeon;
                    if (!(_cfg?.Get(flag, false) ?? false))
                    {
                        foreach (int id in defIds) if (!d.ById.ContainsKey(id)) d.ById[id] = Excluded;
                        _prio[dungeon] = d;
                        try { _cfg?.Set(flag, true); } catch { }
                        migrated = true;
                    }
                }
                if (DefaultTierIds.TryGetValue(dungeon, out var defTiers))
                {
                    string flag = "defprio2." + dungeon;
                    if (!(_cfg?.Get(flag, false) ?? false))
                    {
                        foreach (var (tier, ids) in defTiers)
                            foreach (int id in ids) if (!d.ById.ContainsKey(id)) d.ById[id] = tier;
                        try { _cfg?.Set(flag, true); } catch { }
                        migrated = true;
                    }
                }
                _prio[dungeon] = d;
                if (migrated) SavePriority(dungeon);
            }
            catch { }
            _prio[dungeon] = d;
            return d;
        }

        private void SavePriority(string dungeon)
        {
            var d = Priority(dungeon);
            try
            {
                var lines = d.ById.GroupBy(kv => kv.Value).Select(g => g.Key + "\t" + string.Join(",", g.Select(kv => kv.Key)));
                _cfg?.Set("prio3." + dungeon, string.Join("\n", lines));
                _cfg?.Set("prio2." + dungeon, string.Join("\n", d.ByName.Select(kv => kv.Value + "\t" + kv.Key)));
                _cfg?.Save();
            }
            catch { }
        }

        private void RememberElite(string dungeon, int id, string name, string rank, long maxHp)
        {
            dungeon = dungeon.Trim();
            if ((rank != "엘리트" && rank != "정예") || id <= 0 || name.Length == 0 || name.StartsWith("#") || dungeon.Length == 0) return;
            if (!_knownElites.TryGetValue(dungeon, out var d)) _knownElites[dungeon] = d = new();
            if (!d.TryGetValue(name, out var e)) e = (0, new HashSet<int>());
            e.Ids.Add(id);
            d[name] = (Math.Max(e.MaxHp, maxHp), e.Ids);
        }

        /// <summary>저장된 수집 파일(monsters_*.tsv)에서 던전별 엘리트 목록을 읽는다.</summary>
        private void LoadKnownElites()
        {
            if (_knownLoaded) return;
            _knownLoaded = true;
            try
            {
                foreach (string file in _s.Data.List("monsters_"))
                {
                    byte[]? data = _s.Data.Read(file);
                    if (data == null) continue;
                    string[] lines = Encoding.UTF8.GetString(data).Split('\n');
                    if (lines.Length == 0) continue;
                    // 첫 줄: "# 엘리트타겟 몬스터 기록  던전 {이름} (id={id})"
                    string head = lines[0];
                    int a = head.IndexOf("던전 ", StringComparison.Ordinal), b = head.LastIndexOf(" (id=", StringComparison.Ordinal);
                    if (a < 0 || b <= a) continue;
                    string dungeon = head.Substring(a + 3, b - a - 3).Trim();
                    int ie = head.IndexOf(')', b);
                    if (ie > b && long.TryParse(head.Substring(b + 5, ie - b - 5), out long hid)) dungeon = SeasonKey(hid, dungeon) ?? dungeon;
                    foreach (string line in lines)
                    {
                        string[] c = line.TrimEnd('\r').Split('\t');
                        if (c.Length < 9 || !int.TryParse(c[0], out int id)) continue;
                        long.TryParse(c[4], out long maxHp);
                        RememberElite(dungeon, id, c[2], c[3], maxHp);
                    }
                }
            }
            catch (Exception ex) { _s.Log.Warning("[EliteTarget] load elites: " + ex.Message); }
        }

        private string SelectedDungeon()
        {
            var ds = Categories[Math.Clamp(_setCat, 0, Categories.Length - 1)].Dungeons;
            return ds[Math.Clamp(_setDungeon, 0, ds.Length - 1)];
        }

        /// <summary>설정 창 줄: 순위 숫자 작은 순 → (순위 없음) / 같은 순위 안에서는 최대HP 큰 순.</summary>
        private void RefreshSettingRows()
        {
            LoadKnownElites();
            foreach (var r in _records.Values) RememberElite(DungeonKey, r.ConfigId, r.Name, r.Rank, r.MaxHp);
            string dn = SelectedDungeon();
            _knownElites.TryGetValue(dn, out var known);
            known ??= new();
            var prio = Priority(dn);
            var rows = new List<(string Name, long MaxHp, int Ids, int Tier, int[] IdList)>();
            var shownIds = new HashSet<int>();
            foreach (var kv in known)
            {
                rows.Add((kv.Key, kv.Value.MaxHp, kv.Value.Ids.Count, prio.GetRow(kv.Value.Ids, kv.Key), kv.Value.Ids.ToArray()));
                shownIds.UnionWith(kv.Value.Ids);
            }
            // 순위만 있고 수집 기록엔 없는 것 (ID → 이름을 아직 모름)
            foreach (var kv in prio.ById) if (!shownIds.Contains(kv.Key)) rows.Add(("#" + kv.Key, 0, 1, kv.Value, new[] { kv.Key }));
            foreach (var kv in prio.ByName) if (!known.ContainsKey(kv.Key)) rows.Add((kv.Key, 0, 0, kv.Value, Array.Empty<int>()));
            _setRows = rows.OrderBy(r => r.Tier).ThenByDescending(r => r.MaxHp).ToList();
        }

        private void SetTier(int i, int delta, bool clear = false)
        {
            var rows = _setRows;
            if (i < 0 || i >= rows.Count) return;
            string dn = SelectedDungeon();
            var prio = Priority(dn);
            var row = rows[i];
            int cur0 = row.Tier;
            int newTier;
            if (clear) newTier = 0;
            else if (delta == Excluded) newTier = Excluded;
            else
            {
                int cur = cur0 == int.MaxValue || cur0 == Excluded ? 0 : cur0;
                newTier = cur == 0 ? 1 : Math.Clamp(cur + delta, 1, MaxTier);   // 순위 없는 줄은 어느 버튼이든 1부터
            }
            // 이름 기준 옛 설정은 이 줄을 건드리는 순간 ID 로 옮긴다
            prio.ByName.Remove(row.Name);
            if (row.IdList.Length == 0)
            {
                if (newTier != 0) prio.ByName[row.Name] = newTier;
            }
            else
                foreach (int id in row.IdList)
                {
                    if (newTier == 0) prio.ById.Remove(id);
                    else prio.ById[id] = newTier;
                }
            SavePriority(dn);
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
            var rows = _setRows;
            if (i >= rows.Count) return "";
            var r = rows[i];
            string tier = r.Tier == int.MaxValue ? " - " : r.Tier == Excluded ? L("제외") : F("{0}순위", r.Tier);
            string hp = r.MaxHp > 0 ? N(r.MaxHp) : L("아직 수집 안 됨");
            string ids = r.Ids > 1 ? F("  (같은 이름 {0}종)", r.Ids) : "";
            return $"[{tier}] {r.Name}   " + F("최대HP {0}", hp) + ids;
        }

        private string SettingHeader()
        {
            string d = SelectedDungeon();
            string dn = DungeonDisplay(d);
            if (_setRows.Count == 0) return dn + ": " + L("수집된 엘리트 없음 (이 던전을 돌면 자동으로 추가돼요)");
            return dn + ": " + (Priority(d).Count > 0
                ? L("순위 숫자가 작을수록 먼저 · 같은 숫자는 현재 HP 큰 쪽 · '-'는 맨 뒤")
                : L("아직 순위 없음 → 현재 HP 큰 순으로 타겟"));
        }

        private void BuildSettings()
        {
            const float W = 460f;
            Func<ColorRgba?> muted = () => _s.Theme.Colors.TextMuted;
            var slots = new HudElement[PrioRows];
            for (int k = 0; k < PrioRows; k++)
            {
                int i = k;
                slots[k] = new RowElement(new HudElement[]
                {
                    new TextElement(() => SettingRowText(i), null, Emphasis: false, 300f, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
                    new ButtonElement(() => "−", () => SetTier(i, -1), () => i < _setRows.Count, null, null, 28f),
                    new ButtonElement(() => "+", () => SetTier(i, +1), () => i < _setRows.Count, null, null, 28f),
                    new ButtonElement(() => "×", () => SetTier(i, 0, clear: true), () => i < _setRows.Count && _setRows[i].Tier != int.MaxValue, null, null, 28f),
                    new ButtonElement(() => L("제외"), () => SetTier(i, Excluded), () => i < _setRows.Count && _setRows[i].Tier != Excluded, null, null, 44f),
                }, 6f, RowJustify.Left);
            }
            HudElement root = new ColumnElement(new HudElement[]
            {
                new RowElement(new HudElement[]
                {
                    new ButtonElement(() => L(Categories[_setCat].Category) + " ⇄", () => { _setCat = (_setCat + 1) % Categories.Length; _setDungeon = 0; RefreshSettingRows(); }, () => true, null, null, 80f),
                    new DropdownElement(() => _setDungeon, () => { LoadDungeonDisplay(); return Categories[_setCat].Dungeons.Select(DungeonDisplay).ToArray(); },
                        i => { _setDungeon = i; RefreshSettingRows(); }, 240f),
                }, 8f, RowJustify.Left),
                new TextElement(SettingHeader, null, Emphasis: false, W),
                new ListElement(() => Math.Min(_setRows.Count, PrioRows), slots),
                new SeparatorElement(),
                new RowElement(new HudElement[]
                {
                    new ButtonElement(() => L("HP순으로 초기화"), ResetPriority, () => Priority(SelectedDungeon()).Count > 0, null, null, 130f),
                    new ButtonElement(() => L("새로고침"), RefreshSettingRows, null, null, null, 90f),
                }, 8f, RowJustify.Left),
                new TextElement(() => L("− 는 순위를 올리고(숫자↓) + 는 내림(숫자↑), × 는 해제, 제외는 절대 타겟 안 함(× 로 풀기). 같은 이름은 한 줄로 묶여 같은 순위. 이름 없는 개체(#숫자)는 타겟하지 않아요."), muted, Emphasis: false, W,
                    TextAlign.Left, Shadow: false, 11),
            }, 6f);

            _settings = _s.Windows.Register(new WindowRegistration(
                new WindowSpec("elitetarget.settings", L(Title) + " · " + L("던전 설정"),
                    new WindowRect((float)_s.Framework.ScreenWidth - 900f, 320f, 480f, 0f),
                    WindowCategory.Tools, WindowPanelStyle.GlassMenu)
                {
                    Draggable = true,
                    Closable = true,
                    StartVisible = false,
                    ShouldRender = () => _s.ClientState.Phase == GamePhase.World
                },
                root, null, null, () => _settings?.SetVisible(visible: false)));
        }

        private void OpenSettings()
        {
            // 지금 들어가 있는 던전이 목록에 있으면 그 던전을 먼저 보여 준다
            for (int c = 0; c < Categories.Length; c++)
            {
                int d = Array.IndexOf(Categories[c].Dungeons, DungeonKey);
                if (d >= 0) { _setCat = c; _setDungeon = d; break; }
            }
            RefreshSettingRows();
            _settings?.SetVisible(visible: true);
        }

        /// <summary>스위치 + 설명 글자를 한 줄로 (스위치만 단독으로 두면 가로로 끝까지 늘어나고 글자가 안 나온다).</summary>
        private HudElement Switch(string label, Func<bool> get, Action<bool> set) => Switch(() => L(label), get, set);
        private static HudElement Switch(Func<string> labelFn, Func<bool> get, Action<bool> set) =>
            new RowElement(new HudElement[]
            {
                new ToggleElement(() => "", get, set),
                new TextElement(() => labelFn()),
            }, 8f, RowJustify.Left);

        private void BuildUi()
        {
            try
            {
                const float W = 360f;
                Func<ColorRgba?> muted = () => _s.Theme.Colors.TextMuted;

                var slots = new HudElement[ListRows];
                for (int k = 0; k < ListRows; k++)
                {
                    int i = k;
                    slots[k] = new SelectableElement(
                        new TextElement(() => RowText(i), null, Emphasis: false, W, TextAlign.Left, Shadow: false, 0, 1, NoWrap: true),
                        () => ClickRow(i),
                        () => i < _list.Count && _list[i].Uuid == _locked);
                }

                HudElement root = new ColumnElement(new HudElement[]
                {
                    new TextElement(StatusText, null, Emphasis: true, W),
                    Switch("자동 타겟 (극한 던전에서만 · 범위 안 엘리트 중 HP 가장 큰 대상, 보스 근처에선 정지)", () => _auto, v => { _auto = v; Save("auto", v); }),
                    new RowElement(new HudElement[]
                    {
                        new TextElement(() => F("범위 {0:0}m", _range), null, Emphasis: false, 70f),
                        new SliderElement(() => _range, v => { _range = (float)Math.Round(v); Save("range_v2", _range); }, RangeMin, RangeMax) { Width = 260f },
                    }, 8f),
                    new RowElement(new HudElement[]
                    {
                        new ButtonElement(() => L("던전 설정 (엘리트 우선순위)"), OpenSettings, null, null, null, 200f),
                        new TextElement(() => CurrentPriority() != null ? L("이 던전: 우선순위 적용 중") : "", muted, Emphasis: false, 150f),
                    }, 8f, RowJustify.Left),
                    new SeparatorElement(),
                    Switch("주변(20m)에 쓰러진 파티원이 있으면 가서 살리기 (F 한 번)", () => _reviveOn, v => { _reviveOn = v; Save("revive_on", v); if (!v) EndRevive(""); }),
                    Switch("주변에 엘리트가 있어도 부활 먼저", () => _reviveFirst, v => { _reviveFirst = v; Save("revive_first", v); }),
                    new TextElement(ReviveText, muted, Emphasis: false, W),
                    new SeparatorElement(),
                    new TextElement(() => _list.Count == 0 ? L("범위 안에 엘리트 없음 (타겟을 건드리지 않음)") : (CurrentPriority() != null ? L("엘리트 · 우선순위 → HP 순 (클릭하면 고정)") : L("엘리트 · 현재 HP 큰 순 (클릭하면 고정)")), muted, Emphasis: false, W),
                    new ListElement(() => Math.Min(_list.Count, ListRows), slots),
                    new SeparatorElement(),
                    Switch("극한 던전 몬스터 이름 기록", () => _logMonsters, v => { _logMonsters = v; Save("log_monsters", v); }),
                    new TextElement(LogText, muted, Emphasis: false, W),
                    new TextElement(() => L("저장 위치: ") + "stellar\\plugindata\\stellar.toolkit.data\\", muted, Emphasis: false, W,
                        TextAlign.Left, Shadow: false, 11),
                }, 6f);

                _window = _s.Windows.Register(new WindowRegistration(
                    new WindowSpec("elitetarget.main", L(Title),
                        new WindowRect((float)_s.Framework.ScreenWidth - 400f, 320f, 380f, 0f),
                        WindowCategory.Tools, WindowPanelStyle.GlassMenu)
                    {
                        Draggable = true,
                        Closable = true,
                        StartVisible = false,
                        ShouldRender = () => _s.ClientState.Phase == GamePhase.World
                    },
                    root, null, null, () => _window?.SetVisible(visible: false)));

                // ---- 필드 방치 위치고정 ----
                HudElement field = new ColumnElement(new HudElement[]
                {
                    new RowElement(new HudElement[]
                    {
                        new ButtonElement(() => _hasAnchor ? L("다시 고정") : L("자리 고정"), SetAnchor, null, null, null, 110f),
                        new ButtonElement(() => L("고정 해제"), ClearAnchor, () => _hasAnchor, null, null, 90f),
                    }, 8f, RowJustify.Left),
                    Switch("주변에 엘리트가 없으면 고정 자리로 돌아가기", () => _anchorOn, v => { _anchorOn = v; Save("anchor_on", v); if (!v) StopReturn(""); }),
                    new RowElement(new HudElement[]
                    {
                        new TextElement(() => L("복귀 대기 (초)"), null, Emphasis: false, 110f),
                        new InputElement(() => _waitInput, v => { _waitInput = v ?? ""; ApplyWait(); }, 70f, v => _waitInput = v ?? "") { SingleLine = true },
                        new ButtonElement(() => L("적용"), ApplyWait, null, null, null, 60f),
                        new TextElement(() => F("현재 {0}초", WaitText()), muted, Emphasis: false, 90f),
                    }, 8f, RowJustify.Left),
                    new TextElement(AnchorText, muted, Emphasis: false, W),
                    new TextElement(() => F("15m 안 엘리트·보스가 {0}초간 없으면 출발, 길찾기 없이 직진 (막히면 멈춤)", WaitText()),
                        muted, Emphasis: false, W, TextAlign.Left, Shadow: false, 11),
                }, 6f);
                _fieldWindow = _s.Windows.Register(new WindowRegistration(
                    new WindowSpec("toolkit.field", L(FieldTitle),
                        new WindowRect((float)_s.Framework.ScreenWidth - 400f, 220f, 380f, 0f),
                        WindowCategory.Tools, WindowPanelStyle.GlassMenu)
                    { Draggable = true, Closable = true, StartVisible = false, ShouldRender = () => _s.ClientState.Phase == GamePhase.World },
                    field, null, null, () => _fieldWindow?.SetVisible(visible: false)));

                BuildSettings();
                BuildHub();
            }
            catch (Exception ex)
            {
                _s.Log.Warning("[EliteTarget] panel unavailable: " + (ex.InnerException?.Message ?? ex.Message));
            }
        }
    }
}
