using System;
using System.Reflection;
using HarmonyLib;
using Stellar.Abstractions.Services;
using UnityEngine;

namespace Stellar.EliteTarget;

internal static class Mover
{
	private static Vector2 _stick;

	private static Vector3 _worldDir;

	private static volatile bool _active;

	internal static long LastUserInput;

	private static Harmony? _h;

	private static bool _installed;

	internal static string Path = "none";

	private static PropertyInfo? _piHud;

	private static PropertyInfo? _piPic;

	private static MethodInfo? _miCam;

	private static MethodInfo? _miMove;

	private static bool _hudResolved;

	public static bool Active => _active;

	private static void PostPrimitive(ref Vector2 __result)
	{
		if (__result.sqrMagnitude > 0.04f)
		{
			LastUserInput = Environment.TickCount64;
		}
		else if (_active)
		{
			__result = _stick;
		}
	}

	private static void PostInputDir(ref Vector2 __result)
	{
		if (__result.sqrMagnitude > 0.04f)
		{
			LastUserInput = Environment.TickCount64;
		}
		else if (_active)
		{
			__result = _stick;
		}
	}

	private static void PostGetInputDir(ref Vector3 __result)
	{
		if (!_active && __result.sqrMagnitude > 0.04f)
		{
			LastUserInput = Environment.TickCount64;
		}
		else if (_active)
		{
			__result = _worldDir;
		}
	}

	public static bool Install(IPluginServices s)
	{
		if (_installed)
		{
			return Path != "none";
		}
		_installed = true;
		try
		{
			_h = s.Harmony.Create("elitetarget.mover");
			Type type = StellarInterop.FindType("Panda.ZInput.PlayerInputController");
			if (type != null)
			{
				MethodInfo methodInfo = NoArg(type, "getPrimitiveInputDir", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (methodInfo != null && Patch(s, methodInfo, "PostPrimitive"))
				{
					Path = "getPrimitiveInputDir";
				}
				else
				{
					methodInfo = type.GetMethod("get_InputDir", BindingFlags.Instance | BindingFlags.Public);
					if (methodInfo != null && Patch(s, methodInfo, "PostInputDir"))
					{
						Path = "InputDir";
					}
				}
			}
			if (Path == "none")
			{
				Type type2 = StellarInterop.FindType("Panda.ZGame.CharCtrlCompBase");
				MethodInfo methodInfo2 = ((type2 == null) ? null : NoArg(type2, "GetInputDir", BindingFlags.Instance | BindingFlags.Public));
				if (methodInfo2 != null && Patch(s, methodInfo2, "PostGetInputDir"))
				{
					Path = "GetInputDir";
					_piPic = type?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
					_miMove = type?.GetMethod("Move", BindingFlags.Instance | BindingFlags.Public, null, new Type[1] { typeof(Vector2) }, null);
				}
			}
			s.Log.Info("[EliteTarget] mover: " + Path);
		}
		catch (Exception ex)
		{
			s.Log.Warning("[EliteTarget] mover install: " + (ex.InnerException?.Message ?? ex.Message));
		}
		return Path != "none";
	}

	public static void Uninstall()
	{
		Stop();
		try
		{
			_h?.UnpatchSelf();
		}
		catch
		{
		}
		_installed = false;
		Path = "none";
	}

	private static bool Patch(IPluginServices s, MethodInfo target, string postfix)
	{
		try
		{
			_h.Patch(target, null, new HarmonyMethod(typeof(Mover).GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic)));
			return true;
		}
		catch (Exception ex)
		{
			s.Log.Warning("[EliteTarget] mover patch " + target.Name + ": " + ex.Message);
			return false;
		}
	}

	private static MethodInfo? NoArg(Type t, string name, BindingFlags f)
	{
		MethodInfo[] methods = t.GetMethods(f);
		foreach (MethodInfo methodInfo in methods)
		{
			if (methodInfo.Name == name && methodInfo.GetParameters().Length == 0)
			{
				return methodInfo;
			}
		}
		return null;
	}

	public static void Drive(float dx, float dz, float scale)
	{
		Vector3 vector = new Vector3(dx, 0f, dz);
		if (vector.sqrMagnitude < 1E-06f)
		{
			Stop();
			return;
		}
		vector.Normalize();
		float num = vector.x;
		float num2 = vector.z;
		Camera camera = HudCamera();
		if (camera != null)
		{
			try
			{
				Transform transform = camera.transform;
				Vector3 forward = transform.forward;
				forward.y = 0f;
				Vector3 right = transform.right;
				right.y = 0f;
				if (forward.sqrMagnitude > 1E-06f && right.sqrMagnitude > 1E-06f)
				{
					forward.Normalize();
					right.Normalize();
					num = Vector3.Dot(vector, right);
					num2 = Vector3.Dot(vector, forward);
				}
			}
			catch
			{
			}
		}
		_stick = new Vector2(num * scale, num2 * scale);
		_worldDir = vector * scale;
		_active = true;
		if (Path == "GetInputDir")
		{
			CallMove(_stick);
		}
	}

	public static void Stop()
	{
		if (_active)
		{
			_active = false;
			if (Path == "GetInputDir")
			{
				CallMove(Vector2.zero);
			}
		}
	}

	private static void CallMove(Vector2 v)
	{
		try
		{
			object obj = _piPic?.GetValue(null);
			if (obj != null)
			{
				_miMove?.Invoke(obj, new object[1] { v });
			}
		}
		catch
		{
		}
	}

	private static Camera? HudCamera()
	{
		try
		{
			if (!_hudResolved)
			{
				_hudResolved = true;
				Type? type = StellarInterop.FindType("Panda.Hud.HudMgr");
				_piHud = type?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
				_miCam = type?.GetMethod("GetHudMainCamera", BindingFlags.Instance | BindingFlags.Public);
			}
			object obj = _piHud?.GetValue(null);
			return (obj == null) ? null : (_miCam?.Invoke(obj, null) as Camera);
		}
		catch
		{
			return null;
		}
	}
}
