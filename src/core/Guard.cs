using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget;

internal static class Guard
{
	internal static volatile HashSet<long> Excluded = new HashSet<long>();

	internal static volatile bool Enabled = true;

	internal static long Blocked;

	private static PropertyInfo? _uuidProp;

	private static Harmony? _h;

	internal static string Status = "준비 안 됨";

	public static void Install(IPluginServices s)
	{
		try
		{
			Type tc = StellarInterop.FindType("Panda.ZGame.TargetComp");
			if (tc == null)
			{
				Status = "TargetComp 없음";
				return;
			}
			_uuidProp = tc.GetNestedType("ZEntitySelectData", BindingFlags.Public | BindingFlags.NonPublic)?.GetProperty("entityUuid_", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			if (_uuidProp == null)
			{
				Status = "선택 데이터 구조 못 찾음";
				return;
			}
			_h = s.Harmony.Create("elitetarget.guard");
			int n = 0;
			Type me = typeof(Guard);
			Patch(Find("calculateWeight", 1), null, "WeightPost");
			Patch(Find("selectNewTarget", 2), "SelectPre", null);
			Patch(Find("processTarget", 2), "SelectPre", null);
			Patch(Find("ForceSetTarget", 1), "ForcePre", null);
			Status = ((n == 4) ? "작동 중" : "일부만 작동");
			s.Log.Info("[EliteTarget] guard: " + Status);
			MethodInfo? Find(string name, int argc)
			{
				MethodInfo[] methods = tc.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				foreach (MethodInfo methodInfo in methods)
				{
					if (methodInfo.Name == name && methodInfo.GetParameters().Length == argc)
					{
						return methodInfo;
					}
				}
				return null;
			}
			void Patch(MethodInfo? target, string? prefix, string? postfix)
			{
				if (target == null)
				{
					return;
				}
				try
				{
					_h.Patch(target, (prefix == null) ? null : new HarmonyMethod(me.GetMethod(prefix, BindingFlags.Static | BindingFlags.NonPublic)), (postfix == null) ? null : new HarmonyMethod(me.GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic)));
					n++;
				}
				catch (Exception ex2)
				{
					s.Log.Warning("[EliteTarget] guard patch " + target.Name + ": " + (ex2.InnerException?.Message ?? ex2.Message));
				}
			}
		}
		catch (Exception ex)
		{
			Status = "설치 실패";
			s.Log.Warning("[EliteTarget] guard install: " + (ex.InnerException?.Message ?? ex.Message));
		}
	}

	public static void Uninstall()
	{
		try
		{
			_h?.UnpatchSelf();
		}
		catch
		{
		}
		_h = null;
	}

	private static bool IsExcluded(object? esd)
	{
		if (!Enabled || esd == null || _uuidProp == null)
		{
			return false;
		}
		HashSet<long> excluded = Excluded;
		if (excluded.Count == 0)
		{
			return false;
		}
		try
		{
			return excluded.Contains((long)_uuidProp.GetValue(esd));
		}
		catch
		{
			return false;
		}
	}

	private static void WeightPost(object a, ref float __result)
	{
		if (IsExcluded(a))
		{
			__result = -1E+09f;
		}
	}

	private static bool SelectPre(object esd)
	{
		if (!IsExcluded(esd))
		{
			return true;
		}
		Blocked++;
		return false;
	}

	private static bool ForcePre(long targetId)
	{
		if (!Enabled)
		{
			return true;
		}
		HashSet<long> excluded = Excluded;
		if (excluded.Count == 0 || !excluded.Contains(targetId))
		{
			return true;
		}
		Blocked++;
		return false;
	}
}
