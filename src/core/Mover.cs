using System;
using System.Reflection;
using HarmonyLib;
using Stellar.Abstractions.Plugins;
using Stellar.Abstractions.Services;
using UnityEngine;

namespace Stellar.EliteTarget
{
    /// <summary>
    /// 이동 입력을 대신 넣는다 (AutoDungeon 봇브리지와 같은 방식: 게임이 읽는 이동 스틱 값을 바꿔치기).
    /// 길찾기 없이 목표 쪽으로 곧장 걷는다. 사용자가 직접 이동키를 누르면 그쪽이 우선.
    /// </summary>
    internal static class Mover
    {
        private static Vector2 _stick;
        private static Vector3 _worldDir;
        private static volatile bool _active;
        internal static long LastUserInput;      // 사용자가 직접 이동한 마지막 시각 (TickCount64)

        private static Harmony? _h;
        private static bool _installed;
        internal static string Path = "none";
        private static PropertyInfo? _piHud, _piPic;
        private static MethodInfo? _miCam, _miMove;
        private static bool _hudResolved;

        private static void PostPrimitive(ref Vector2 __result)
        {
            if (__result.sqrMagnitude > 0.04f) { LastUserInput = Environment.TickCount64; return; }
            if (_active) __result = _stick;
        }

        private static void PostInputDir(ref Vector2 __result)
        {
            if (__result.sqrMagnitude > 0.04f) { LastUserInput = Environment.TickCount64; return; }
            if (_active) __result = _stick;
        }

        private static void PostGetInputDir(ref Vector3 __result)
        {
            if (!_active && __result.sqrMagnitude > 0.04f) { LastUserInput = Environment.TickCount64; return; }
            if (_active) __result = _worldDir;
        }

        public static bool Install(IPluginServices s)
        {
            if (_installed) return Path != "none";
            _installed = true;
            try
            {
                _h = s.Harmony.Create("elitetarget.mover");
                const BindingFlags inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                Type? pic = StellarInterop.FindType("Panda.ZInput.PlayerInputController");
                if (pic != null)
                {
                    MethodInfo? m = NoArg(pic, "getPrimitiveInputDir", inst);
                    if (m != null && Patch(s, m, nameof(PostPrimitive))) Path = "getPrimitiveInputDir";
                    else
                    {
                        m = pic.GetMethod("get_InputDir", BindingFlags.Instance | BindingFlags.Public);
                        if (m != null && Patch(s, m, nameof(PostInputDir))) Path = "InputDir";
                    }
                }
                if (Path == "none")
                {
                    Type? cc = StellarInterop.FindType("Panda.ZGame.CharCtrlCompBase");
                    MethodInfo? m = cc == null ? null : NoArg(cc, "GetInputDir", BindingFlags.Instance | BindingFlags.Public);
                    if (m != null && Patch(s, m, nameof(PostGetInputDir)))
                    {
                        Path = "GetInputDir";
                        _piPic = pic?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
                        _miMove = pic?.GetMethod("Move", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(Vector2) }, null);
                    }
                }
                s.Log.Info("[EliteTarget] mover: " + Path);
            }
            catch (Exception ex) { s.Log.Warning("[EliteTarget] mover install: " + (ex.InnerException?.Message ?? ex.Message)); }
            return Path != "none";
        }

        public static void Uninstall()
        {
            Stop();
            try { _h?.UnpatchSelf(); } catch { }
            _installed = false;
            Path = "none";
        }

        private static bool Patch(IPluginServices s, MethodInfo target, string postfix)
        {
            try
            {
                _h!.Patch(target, null, new HarmonyMethod(typeof(Mover).GetMethod(postfix, BindingFlags.Static | BindingFlags.NonPublic)));
                return true;
            }
            catch (Exception ex) { s.Log.Warning("[EliteTarget] mover patch " + target.Name + ": " + ex.Message); return false; }
        }

        private static MethodInfo? NoArg(Type t, string name, BindingFlags f)
        {
            foreach (var m in t.GetMethods(f)) if (m.Name == name && m.GetParameters().Length == 0) return m;
            return null;
        }

        /// <summary>월드 좌표 기준 방향(dx, dz)으로 걷는다. scale 0~1.</summary>
        public static void Drive(float dx, float dz, float scale)
        {
            var dir = new Vector3(dx, 0f, dz);
            if (dir.sqrMagnitude < 1e-6f) { Stop(); return; }
            dir.Normalize();
            float sx = dir.x, sy = dir.z;
            Camera? cam = HudCamera();
            if (cam != null)
            {
                try
                {
                    Transform t = cam.transform;
                    Vector3 f = t.forward; f.y = 0f;
                    Vector3 r = t.right; r.y = 0f;
                    if (f.sqrMagnitude > 1e-6f && r.sqrMagnitude > 1e-6f)
                    {
                        f.Normalize(); r.Normalize();
                        sx = Vector3.Dot(dir, r);
                        sy = Vector3.Dot(dir, f);
                    }
                }
                catch { }
            }
            _stick = new Vector2(sx * scale, sy * scale);
            _worldDir = dir * scale;
            _active = true;
            if (Path == "GetInputDir") CallMove(_stick);
        }

        public static void Stop()
        {
            if (!_active) return;
            _active = false;
            if (Path == "GetInputDir") CallMove(Vector2.zero);
        }

        public static bool Active => _active;

        private static void CallMove(Vector2 v)
        {
            try
            {
                object? pic = _piPic?.GetValue(null);
                if (pic != null) _miMove?.Invoke(pic, new object[] { v });
            }
            catch { }
        }

        private static Camera? HudCamera()
        {
            try
            {
                if (!_hudResolved)
                {
                    _hudResolved = true;
                    Type? t = StellarInterop.FindType("Panda.Hud.HudMgr");
                    _piHud = t?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy);
                    _miCam = t?.GetMethod("GetHudMainCamera", BindingFlags.Instance | BindingFlags.Public);
                }
                object? hud = _piHud?.GetValue(null);
                return hud == null ? null : _miCam?.Invoke(hud, null) as Camera;
            }
            catch { return null; }
        }
    }
}
