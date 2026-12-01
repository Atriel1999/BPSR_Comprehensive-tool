using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Stellar.Abstractions.Plugins;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget
{
    /// <summary>
    /// 제외한 몹에게 게임이 타겟/락온을 아예 주지 못하게 막는다.
    /// 플러그인이 나중에 옮기는 방식은 이미 시작한 스킬이 그 몹을 계속 때리므로,
    /// 게임의 타겟 선택(TargetComp) 단계에서 제외 몹을 후보에서 지운다.
    ///  - calculateWeight: 제외 몹 가중치를 최저로 → 다른 후보가 있으면 절대 안 고름
    ///  - selectNewTarget / processTarget: 제외 몹이면 실행 안 함 → 단독 후보여도 안 잡힘
    ///  - ForceSetTarget: 제외 몹이면 실행 안 함
    /// 게임 기능 자체는 그대로이고, 제외 목록이 비면 아무 영향 없음.
    /// </summary>
    internal static class Guard
    {
        // 플러그인이 0.25초마다 갱신 (현재 주변의 제외 몹 uuid)
        internal static volatile HashSet<long> Excluded = new();
        internal static volatile bool Enabled = true;
        internal static long Blocked;            // 막은 횟수 (창 표시용)

        private static PropertyInfo? _uuidProp;   // ZEntitySelectData.entityUuid_
        private static Harmony? _h;
        internal static string Status = "준비 안 됨";

        public static void Install(IPluginServices s)
        {
            try
            {
                Type? tc = StellarInterop.FindType("Panda.ZGame.TargetComp");
                if (tc == null) { Status = "TargetComp 없음"; return; }
                Type? sel = tc.GetNestedType("ZEntitySelectData", BindingFlags.Public | BindingFlags.NonPublic);
                _uuidProp = sel?.GetProperty("entityUuid_", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (_uuidProp == null) { Status = "선택 데이터 구조 못 찾음"; return; }

                _h = s.Harmony.Create("elitetarget.guard");
                int n = 0;
                const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                MethodInfo? Find(string name, int argc)
                {
                    foreach (var m in tc.GetMethods(all))
                        if (m.Name == name && m.GetParameters().Length == argc) return m;
                    return null;
                }
                var me = typeof(Guard);
                void Patch(MethodInfo? target, string? prefix, string? postfix)
                {
                    if (target == null) return;
                    try
                    {
                        _h!.Patch(target,
                            prefix == null ? null : new HarmonyMethod(me.GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic)),
                            postfix == null ? null : new HarmonyMethod(me.GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic)));
                        n++;
                    }
                    catch (Exception ex) { s.Log.Warning($"[EliteTarget] guard patch {target.Name}: {ex.InnerException?.Message ?? ex.Message}"); }
                }
                Patch(Find("calculateWeight", 1), null, nameof(WeightPost));
                Patch(Find("selectNewTarget", 2), nameof(SelectPre), null);
                Patch(Find("processTarget", 2), nameof(SelectPre), null);
                Patch(Find("ForceSetTarget", 1), nameof(ForcePre), null);
                Status = n == 4 ? "작동 중" : "일부만 작동";
                s.Log.Info("[EliteTarget] guard: " + Status);
            }
            catch (Exception ex)
            {
                Status = "설치 실패";
                s.Log.Warning("[EliteTarget] guard install: " + (ex.InnerException?.Message ?? ex.Message));
            }
        }

        public static void Uninstall()
        {
            try { _h?.UnpatchSelf(); } catch { }
            _h = null;
        }

        private static bool IsExcluded(object? esd)
        {
            if (!Enabled || esd == null || _uuidProp == null) return false;
            var set = Excluded;
            if (set.Count == 0) return false;
            try { return set.Contains((long)_uuidProp.GetValue(esd)!); }
            catch { return false; }
        }

        // 가중치 최저 → 다른 후보가 하나라도 있으면 그쪽이 선택됨
        private static void WeightPost(object a, ref float __result)
        {
            if (IsExcluded(a)) __result = -1e9f;
        }

        // 새 타겟으로 고르기/적용 자체를 건너뜀
        private static bool SelectPre(object esd)
        {
            if (!IsExcluded(esd)) return true;
            Blocked++;
            return false;
        }

        private static bool ForcePre(long targetId)
        {
            if (!Enabled) return true;
            var set = Excluded;
            if (set.Count == 0 || !set.Contains(targetId)) return true;
            Blocked++;
            return false;
        }
    }
}
