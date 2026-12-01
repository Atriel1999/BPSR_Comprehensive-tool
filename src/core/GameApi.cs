using System;
using System.Collections.Generic;
using System.Reflection;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Plugins;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget
{
    /// <summary>한 마리 몬스터의 스냅샷.</summary>
    internal readonly struct Mob
    {
        public readonly long Uuid;
        public readonly int ConfigId;
        public readonly string Name;
        public readonly string Rank;     // "보스" / "엘리트" / "일반"
        public readonly long Hp;
        public readonly long MaxHp;
        public readonly float Distance;  // 내 캐릭터와의 거리 (m), 위치를 못 읽으면 -1
        public readonly float X, Y, Z;

        public Mob(long uuid, int configId, string name, string rank, long hp, long maxHp, float distance, float x, float y, float z)
        {
            Uuid = uuid; ConfigId = configId; Name = name; Rank = rank; Hp = hp; MaxHp = maxHp;
            Distance = distance; X = x; Y = y; Z = z;
        }

        public bool IsBoss => Rank == "보스";
        public bool IsElite => Rank == "엘리트";
    }

    /// <summary>
    /// 게임 내부(IL2CPP) 객체를 리플렉션으로 읽는 부분.
    /// 쓰는 게임 이름: Panda.ZGame.ZEntityMgr(MonsterDict/BossDict/GetEntity), Panda.ZGame.ZEntity(GetAttr/IsBoss/IsElite/entRow_),
    /// Zproto.EAttrType(10=설정ID, 11310=HP, 11320=최대HP), Bokura.MonsterTableBase(이름), Panda.ZGame.EntityAttrExtensions.GetCampWithPlayer(적대 여부),
    /// Panda.ZGame.ZWorld.LockTargetUuid, Panda.ZGame.TargetComp(ForceSetTarget/LockTargetOrCancel/CancelLock).
    /// </summary>
    internal sealed class GameApi
    {
        private const int AttrId = 10;
        private const int AttrHp = 11310;
        private const int AttrMaxHp = 11320;
        private const int CampHostile = 1;
        private const int CampNeutral = 2;

        private readonly IPluginServices _s;
        private bool _resolved;
        public bool Ok { get; private set; }
        public bool CanTarget { get; private set; }
        public string Problem { get; private set; } = "";

        private PropertyInfo? _mgrInstance;
        private MethodInfo? _getEntity;
        private Func<object, object?>? _monsterDict, _bossDict;
        private MethodInfo? _getAttrLong;
        private object? _attrId, _attrHp, _attrMaxHp;
        private PropertyInfo? _isBoss, _isElite, _baseId, _model, _goComp, _goPos;
        private bool _goPosResolved;
        private FieldInfo? _entRow;
        private Type? _entRowType;
        private PropertyInfo? _entRowId;
        private FieldInfo? _entRowBase;
        private MethodInfo? _monGetTable, _monTryGet;
        private PropertyInfo? _monName;
        private object? _monTable;
        private MethodInfo? _camp;
        private Type? _zworld;
        private PropertyInfo? _zworldInstance, _lockUuid;
        private Type? _targetCompType;
        private MethodInfo? _getComponentGeneric, _getTargetComp, _forceSetTarget, _lockOrCancel, _cancelLock;

        private readonly Dictionary<int, string> _nameCache = new();
        private readonly HashSet<long> _seen = new();

        public GameApi(IPluginServices services) { _s = services; }

        // ------------------------------------------------------------------
        public bool Ensure()
        {
            if (_resolved) return Ok;
            _resolved = true;
            try
            {
                Type? mgr = StellarInterop.FindType("Panda.ZGame.ZEntityMgr");
                Type? ent = StellarInterop.FindType("Panda.ZGame.ZEntity");
                Type? attr = StellarInterop.FindType("Zproto.EAttrType");
                if (mgr == null || ent == null || attr == null) { Problem = "게임 타입을 찾지 못함"; return false; }

                _mgrInstance = mgr.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
                foreach (var m in mgr.GetMethods(BindingFlags.Instance | BindingFlags.Public))
                {
                    var ps = m.GetParameters();
                    if (m.Name == "GetEntity" && ps.Length == 1 && ps[0].ParameterType == typeof(long)) { _getEntity = m; break; }
                }
                _monsterDict = Member(mgr, "MonsterDict", "monsterDict_");
                _bossDict = Member(mgr, "BossDict", "bossDict_");

                foreach (var m in ent.GetMethods(BindingFlags.Instance | BindingFlags.Public))
                {
                    if (m.Name != "GetAttr" || !m.IsGenericMethodDefinition) continue;
                    var ps = m.GetParameters();
                    if (ps.Length == 2 && ps[0].ParameterType == attr && ps[1].ParameterType == typeof(bool))
                    {
                        _getAttrLong = m.MakeGenericMethod(typeof(long));
                        break;
                    }
                }
                _attrId = Enum.ToObject(attr, AttrId);
                _attrHp = Enum.ToObject(attr, AttrHp);
                _attrMaxHp = Enum.ToObject(attr, AttrMaxHp);
                _isBoss = ent.GetProperty("IsBoss", BindingFlags.Instance | BindingFlags.Public);
                _isElite = ent.GetProperty("IsElite", BindingFlags.Instance | BindingFlags.Public);
                _baseId = ent.GetProperty("BaseId", BindingFlags.Instance | BindingFlags.Public);
                _entRow = ent.GetField("entRow_", BindingFlags.Instance | BindingFlags.NonPublic);
                _model = ent.GetProperty("Model", BindingFlags.Instance | BindingFlags.Public);
                Type? model = StellarInterop.FindType("Panda.ZGame.ZModel");
                if (model != null) _goComp = model.GetProperty("ModelGoComp", BindingFlags.Instance | BindingFlags.Public);

                Type? mon = StellarInterop.FindType("Bokura.MonsterTableBase");
                if (mon != null)
                {
                    foreach (var m in mon.GetMethods(BindingFlags.Static | BindingFlags.Public))
                    {
                        var ps = m.GetParameters();
                        if (m.Name == "GetTable" && ps.Length == 1 && ps[0].ParameterType == typeof(bool)) { _monGetTable = m; break; }
                    }
                    _monName = mon.GetProperty("Name", BindingFlags.Instance | BindingFlags.Public);
                }

                Type? ext = StellarInterop.FindType("Panda.ZGame.EntityAttrExtensions");
                if (ext != null)
                    foreach (var m in ext.GetMethods(BindingFlags.Static | BindingFlags.Public))
                        if (m.Name == "GetCampWithPlayer" && m.GetParameters().Length == 1) { _camp = m; break; }

                _zworld = StellarInterop.FindType("Panda.ZGame.ZWorld");
                if (_zworld != null)
                {
                    _zworldInstance = _zworld.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
                    _lockUuid = _zworld.GetProperty("LockTargetUuid", BindingFlags.Instance | BindingFlags.Public);
                }

                _targetCompType = StellarInterop.FindType("Panda.ZGame.TargetComp");
                if (_targetCompType != null)
                {
                    foreach (var m in _targetCompType.GetMethods(BindingFlags.Instance | BindingFlags.Public))
                    {
                        var ps = m.GetParameters();
                        if (m.Name == "ForceSetTarget" && ps.Length == 1 && ps[0].ParameterType == typeof(long)) _forceSetTarget = m;
                        else if (m.Name == "LockTargetOrCancel" && ps.Length == 0) _lockOrCancel = m;
                        else if (m.Name == "CancelLock" && ps.Length == 0) _cancelLock = m;
                    }
                }
                for (Type? t = ent; t != null && _getComponentGeneric == null; t = t.BaseType)
                    foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                        if (m.Name == "GetComponent" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0) { _getComponentGeneric = m; break; }
                if (_getComponentGeneric != null && _targetCompType != null)
                    _getTargetComp = _getComponentGeneric.MakeGenericMethod(_targetCompType);

                Ok = _mgrInstance != null && _getEntity != null && _getAttrLong != null && _monsterDict != null;
                CanTarget = _getTargetComp != null && _forceSetTarget != null && _lockOrCancel != null && _cancelLock != null;
                if (!Ok) Problem = $"몬스터 목록 API 없음 (getEntity={_getEntity != null} getAttr={_getAttrLong != null} dict={_monsterDict != null})";
                else if (!CanTarget) Problem = "타겟 지정 API를 찾지 못함 (목록만 동작)";
                _s.Log.Info($"[EliteTarget] api ok={Ok} target={CanTarget} camp={_camp != null} names={_monGetTable != null}");
                return Ok;
            }
            catch (Exception ex)
            {
                Problem = "API 확인 중 오류: " + ex.Message;
                _s.Log.Warning("[EliteTarget] " + Problem);
                return false;
            }
        }

        private static Func<object, object?>? Member(Type t, string prop, string field)
        {
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            MethodInfo? g = t.GetProperty(prop, F)?.GetGetMethod(true) ?? t.GetMethod("get_" + prop, F);
            if (g != null) return o => g.Invoke(o, null);
            FieldInfo? f = t.GetField(field, F);
            if (f != null) return o => f.GetValue(o);
            return null;
        }

        private object? Manager() { try { return _mgrInstance?.GetValue(null) ?? StellarInterop.GetSingleton(_mgrInstance?.DeclaringType); } catch { return null; } }
        private object? Entity(object mgr, long uuid) { try { return _getEntity!.Invoke(mgr, new object[] { uuid }); } catch { return null; } }
        private long Attr(object ent, object? box)
        {
            if (box == null || _getAttrLong == null) return 0;
            try { return Convert.ToInt64(_getAttrLong.Invoke(ent, new object[] { box, true })); } catch { return 0; }
        }
        private static bool Bool(object ent, PropertyInfo? p) { try { return p != null && p.GetValue(ent) is bool b && b; } catch { return false; } }

        // ------------------------------------------------------------------
        /// <summary>
        /// 주변 몬스터를 읽는다. onlyEliteBoss 면 엘리트/보스만 HP·이름을 읽는다 (일반 몹은 등급만 보고 건너뜀 → 가볍다).
        /// maxDistance &lt;= 0 이면 거리 제한 없음.
        /// </summary>
        public void Scan(List<Mob> output, bool onlyEliteBoss, float maxDistance, out int candidates)
        {
            output.Clear();
            candidates = 0;
            if (!Ensure()) return;
            object? mgr = Manager();
            if (mgr == null) return;

            EntityId me = _s.CombatSnapshot.LocalEntityId;
            if (me.IsNone) return;
            // 내 위치를 두 가지 방식으로 따로 구해 두고, 몬스터도 "같은 방식"으로 읽은 값끼리만 거리를 잰다.
            // (Stellar 좌표와 게임 모델 좌표를 섞어 비교하면 거리가 엉뚱하게 나올 수 있다)
            var my = new MyPos();
            my.HasT = _s.EntityTransforms.TryGetTransform(me, out my.T, out _);
            object? myEnt = Entity(mgr, me.Value);
            if (myEnt != null && TryReflectPos(myEnt, out var rx, out var ry, out var rz))
            {
                my.R = new Position3D(rx, ry, rz);
                my.HasR = true;
            }

            _seen.Clear();
            candidates += Walk(mgr, _bossDict, me.Value, my, onlyEliteBoss, maxDistance, output);
            candidates += Walk(mgr, _monsterDict, me.Value, my, onlyEliteBoss, maxDistance, output);
        }

        private sealed class MyPos
        {
            public bool HasT, HasR;
            public Position3D T, R;
        }

        private static float Dist(Position3D a, float x, float y, float z)
        {
            float dx = x - a.X, dy = y - a.Y, dz = z - a.Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private int Walk(object mgr, Func<object, object?>? reader, long myUuid, MyPos my,
                         bool onlyEliteBoss, float maxDistance, List<Mob> output)
        {
            if (reader == null) return 0;
            object? dict;
            try { dict = reader(mgr); } catch { return 0; }
            if (dict == null) return 0;
            object? keys;
            try { keys = dict.GetType().GetProperty("Keys", BindingFlags.Instance | BindingFlags.Public)?.GetValue(dict); } catch { return 0; }
            if (keys == null) return 0;

            int n = 0;
            foreach (object? k in Enumerate(keys))
            {
                n++;
                long uuid;
                try { uuid = Convert.ToInt64(k); } catch { continue; }
                if (uuid == 0 || uuid == myUuid || ((uuid >> 6) & 0x1F) != 1 || !_seen.Add(uuid)) continue;
                object? ent = Entity(mgr, uuid);
                if (ent == null) continue;

                string rank = Bool(ent, _isBoss) ? "보스" : Bool(ent, _isElite) ? "엘리트" : "일반";
                if (onlyEliteBoss && rank == "일반") continue;
                if (!Hostile(ent)) continue;

                // 위치/거리 먼저 (범위 밖이면 HP·이름 읽기 생략). 거리를 확실히 못 재면 범위 검사에서 탈락.
                float x = 0, y = 0, z = 0, dist = -1;
                bool done = false;
                if (my.HasT)
                {
                    try
                    {
                        if (_s.EntityTransforms.TryGetTransform(new EntityId(uuid), out var p, out _))
                        {
                            x = p.X; y = p.Y; z = p.Z; dist = Dist(my.T, x, y, z); done = true;
                        }
                    }
                    catch { }
                }
                if (!done && my.HasR && TryReflectPos(ent, out x, out y, out z))
                {
                    dist = Dist(my.R, x, y, z); done = true;
                }
                if (maxDistance > 0 && (dist < 0 || dist > maxDistance)) continue;

                long hp = Attr(ent, _attrHp), maxHp = Attr(ent, _attrMaxHp);
                if (hp <= 0 || maxHp <= 0) continue;
                int cfg = ConfigId(ent);
                output.Add(new Mob(uuid, cfg, Name(ent, cfg), rank, hp, maxHp, dist, x, y, z));
            }
            return n;
        }

        private bool Hostile(object ent)
        {
            if (_camp == null) return true;   // 판정 함수를 못 찾으면 거르지 않는다
            try
            {
                object? r = _camp.Invoke(null, new object[] { ent });
                int c = r != null ? Convert.ToInt32(r) : 0;
                return c == 0 || c == CampHostile || c == CampNeutral;
            }
            catch { return true; }
        }

        private int ConfigId(object ent)
        {
            try
            {
                object? row = _entRow?.GetValue(ent);
                if (row != null)
                {
                    EnsureRow(row.GetType());
                    if (_entRowId?.GetValue(row) is int id && id > 0) return id;
                }
            }
            catch { }
            try { if (_baseId?.GetValue(ent) is int b && b > 0) return b; } catch { }
            return (int)Attr(ent, _attrId);
        }

        private void EnsureRow(Type t)
        {
            if (t == _entRowType) return;
            _entRowType = t;
            _entRowId = t.GetProperty("Id", BindingFlags.Instance | BindingFlags.Public);
            _entRowBase = t.GetField("_base", BindingFlags.Instance | BindingFlags.NonPublic);
        }

        private string Name(object ent, int cfg)
        {
            if (cfg > 0 && _nameCache.TryGetValue(cfg, out var cached)) return cached;
            string name = "";
            try
            {
                object? row = _entRow?.GetValue(ent);
                if (row != null)
                {
                    EnsureRow(row.GetType());
                    object? b = _entRowBase?.GetValue(row);
                    if (b != null && _monName?.GetValue(b) is string s) name = s;
                }
            }
            catch { }
            if (string.IsNullOrEmpty(name) && cfg > 0) name = TableName(cfg);
            if (string.IsNullOrEmpty(name)) name = cfg > 0 ? $"#{cfg}" : "(이름 없음)";
            if (cfg > 0) _nameCache[cfg] = name;
            return name;
        }

        private string TableName(int cfg)
        {
            if (_monGetTable == null || _monName == null) return "";
            try
            {
                _monTable ??= _monGetTable.Invoke(null, new object[] { false });
                if (_monTable == null) return "";
                if (_monTryGet == null)
                    foreach (var m in _monTable.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public))
                        if (m.Name == "TryGetValue" && m.GetParameters().Length == 3) { _monTryGet = m; break; }
                if (_monTryGet == null) return "";
                var args = new object?[] { cfg, null, false };
                if (_monTryGet.Invoke(_monTable, args) is bool ok && ok && args[1] != null && _monName.GetValue(args[1]) is string s) return s;
            }
            catch { }
            return "";
        }

        /// <summary>UnityEngine.Vector3 를 참조하지 않고 x/y/z 필드를 리플렉션으로 읽는다.</summary>
        private bool TryReflectPos(object ent, out float x, out float y, out float z)
        {
            x = y = z = 0;
            if (_model == null || _goComp == null) return false;
            try
            {
                object? m = _model.GetValue(ent);
                object? go = m == null ? null : _goComp.GetValue(m);
                if (go == null) return false;
                if (!_goPosResolved) { _goPos = go.GetType().GetProperty("Position", BindingFlags.Instance | BindingFlags.Public); _goPosResolved = true; }
                object? v = _goPos?.GetValue(go);
                if (v == null) return false;
                Type vt = v.GetType();
                x = Convert.ToSingle(vt.GetField("x")?.GetValue(v) ?? 0f);
                y = Convert.ToSingle(vt.GetField("y")?.GetValue(v) ?? 0f);
                z = Convert.ToSingle(vt.GetField("z")?.GetValue(v) ?? 0f);
                return true;
            }
            catch { return false; }
        }

        private static IEnumerable<object?> Enumerate(object collection)
        {
            object? e; MethodInfo? next; PropertyInfo? cur;
            try
            {
                e = collection.GetType().GetMethod("GetEnumerator", BindingFlags.Instance | BindingFlags.Public)?.Invoke(collection, null);
                if (e == null) yield break;
                next = e.GetType().GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public);
                cur = e.GetType().GetProperty("Current", BindingFlags.Instance | BindingFlags.Public);
            }
            catch { yield break; }
            if (next == null || cur == null) yield break;
            while (true)
            {
                object? v;
                try
                {
                    if (!(next.Invoke(e, null) is bool more && more)) break;
                    v = cur.GetValue(e);
                }
                catch { break; }
                yield return v;
            }
        }

        // ------------------------------------------------------------------
        // 타겟
        // ------------------------------------------------------------------
        /// <summary>현재 고정(락온)된 대상 uuid. 없으면 0.</summary>
        public long LockedUuid()
        {
            try
            {
                object? w = _zworldInstance?.GetValue(null) ?? StellarInterop.GetSingleton(_zworld);
                if (w == null || _lockUuid == null) return 0;
                return Convert.ToInt64(_lockUuid.GetValue(w) ?? 0L);
            }
            catch { return 0; }
        }

        /// <summary>uuid 를 타겟으로 잡고 고정한다. 이미 그 대상이 고정돼 있으면 아무것도 안 한다.</summary>
        public void CancelLock()
        {
            if (!Ensure() || !CanTarget) return;
            try
            {
                object? mgr = Manager();
                EntityId me = _s.CombatSnapshot.LocalEntityId;
                if (mgr == null || me.IsNone) return;
                object? myEnt = Entity(mgr, me.Value);
                object? comp = myEnt == null ? null : _getTargetComp!.Invoke(myEnt, null);
                if (comp != null) _cancelLock!.Invoke(comp, null);
            }
            catch { }
        }

        public bool LockOn(long uuid)
        {
            if (uuid == 0 || !Ensure() || !CanTarget) return false;
            try
            {
                long cur = LockedUuid();
                if (cur == uuid) return true;
                object? mgr = Manager();
                EntityId me = _s.CombatSnapshot.LocalEntityId;
                if (mgr == null || me.IsNone) return false;
                object? myEnt = Entity(mgr, me.Value);
                object? comp = myEnt == null ? null : _getTargetComp!.Invoke(myEnt, null);
                if (comp == null) return false;
                if (cur != 0) _cancelLock!.Invoke(comp, null);
                _forceSetTarget!.Invoke(comp, new object[] { uuid });
                _lockOrCancel!.Invoke(comp, null);
                return true;
            }
            catch (Exception ex)
            {
                _s.Log.Warning("[EliteTarget] lock failed: " + (ex.InnerException?.Message ?? ex.Message));
                return false;
            }
        }
    }
}
