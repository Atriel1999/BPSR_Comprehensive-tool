using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget
{
    /// <summary>
    /// 파티원 살리기: 주변(20m)에 쓰러진 파티원이 있으면 걸어가서 상호작용 키(F)를 한 번 누른다.
    /// 살아나면 끝 (자리 고정이 켜져 있으면 그다음 고정 자리로 돌아감).
    /// </summary>
    public sealed partial class Plugin
    {
        private const float ReviveRange = 20f;     // 이 안의 쓰러진 파티원만
        private const float ReviveReach = 1.8f;    // 이 안까지 다가가서 F
        private const long ReviveWaitMs = 9000;    // F 누른 뒤 살아날 때까지 기다리는 시간
        private const int RevivePresses = 2;       // 안 살아나면 한 번 더, 그래도 안 되면 잠시 포기
        private const long ReviveGiveUpMs = 30000;

        private bool _reviveOn = true;
        private bool _reviveFirst = true;          // 주변에 엘리트가 있어도 부활 먼저
        private long _reviveChar;                  // 지금 살리러 가는 파티원
        private int _revivePhase;                  // 0 없음, 1 이동, 2 F 누름 대기
        private long _revivePressedAt, _reviveArrivedAt, _keyUpAt;
        private int _revivePressCount;
        private float _reviveBest = float.MaxValue;
        private long _reviveBestAt;
        private readonly Dictionary<long, long> _reviveSkipUntil = new();
        private string _reviveState = "";
        private long _nextMotion, _nextReviveScan;

        private bool Reviving => _revivePhase != 0;

        /// <summary>매 프레임 (최대 20회/초). 부활이 우선, 아니면 자리 고정.</summary>
        private void MotionTick(long now)
        {
            if (_keyUpAt != 0 && now >= _keyUpAt) { Keys.Up(); _keyUpAt = 0; }
            if (now < _nextMotion) return;
            _nextMotion = now + 50;

            bool inWorld = false, loading = false;
            try { inWorld = _s.ClientState.Phase == GamePhase.World; } catch { }
            try { loading = (_s.ClientState.UiState & GameUIState.Loading) != GameUIState.None; } catch { }

            if (_reviveOn && inWorld && !loading && ReviveTick(now)) return;
            if (_hasAnchor) AnchorTick(now, inWorld, loading);
        }

        private bool TryMember(long charId, out PartyMember m)
        {
            m = default;
            try
            {
                foreach (var x in _s.PartyRoster.Members)
                    if (x.CharId == charId) { m = x; return true; }
            }
            catch { }
            return false;
        }

        private static bool Down(PartyMember m) => m.IsOnline && !m.IsSelf && m.MaxHp > 0 && m.Hp <= 0;

        /// <returns>부활 중이라 이동을 차지하고 있으면 true</returns>
        private bool ReviveTick(long now)
        {
            if (_revivePhase == 0 && now < _nextReviveScan) return false;
            _nextReviveScan = now + 250;
            // 내가 쓰러져 있으면 아무것도 안 함
            PartyMember self = default;
            bool inParty = false;
            try
            {
                foreach (var m in _s.PartyRoster.Members)
                {
                    inParty = true;
                    if (m.IsSelf) self = m;
                }
            }
            catch { }
            if (!inParty) return EndRevive(L("파티 없음"));
            if (self.MaxHp > 0 && self.Hp <= 0) return EndRevive(L("내가 쓰러짐"));
            if (!TryMyPos(out float x, out _, out float z)) return EndRevive("");

            if (_revivePhase == 0)
            {
                if (_eliteNear && !_reviveFirst) { _reviveState = ""; return false; }
                if (now - Mover.LastUserInput < UserPauseMs) return false;
                // 가장 가까운 쓰러진 파티원
                long best = 0; float bestD = float.MaxValue;
                try
                {
                    foreach (var m in _s.PartyRoster.Members)
                    {
                        if (!Down(m)) continue;
                        if (self.SceneId != 0 && m.SceneId != 0 && m.SceneId != self.SceneId) continue;
                        if (_reviveSkipUntil.TryGetValue(m.CharId, out long until) && now < until) continue;
                        float d = Dist(x, z, m.Position);
                        if (d <= ReviveRange && d < bestD) { bestD = d; best = m.CharId; }
                    }
                }
                catch { }
                if (best == 0) { _reviveState = ""; return false; }
                if (!Mover.Install(_s)) { _reviveState = L("이동 입력 연결 실패"); return false; }
                _reviveChar = best;
                _revivePhase = 1;
                _revivePressCount = 0;
                _reviveBest = bestD; _reviveBestAt = now;
                _reviveArrivedAt = 0;
            }

            if (!TryMember(_reviveChar, out var t)) return EndRevive("");
            if (!Down(t)) { Notify(F("파티원 살림: {0}", t.Name ?? ""), true); return EndRevive(F("살아남: {0}", t.Name ?? "")); }

            float dx = t.Position.X - x, dz = t.Position.Z - z;
            float dist = (float)Math.Sqrt(dx * dx + dz * dz);
            if (dist > ReviveRange + 10f) return GiveUp(now, L("너무 멀어짐"));

            if (_revivePhase == 1)
            {
                if (now - Mover.LastUserInput < UserPauseMs) { Mover.Stop(); _reviveState = L("직접 이동 중 - 대기"); return true; }
                if (dist > ReviveReach)
                {
                    if (dist < _reviveBest - 0.5f) { _reviveBest = dist; _reviveBestAt = now; }
                    else if (now - _reviveBestAt > StuckMs) return GiveUp(now, L("막혀서 못 감"));
                    Mover.Drive(dx, dz, dist < 3f ? 0.5f : 1f);
                    _reviveState = F("{0} 살리러 가는 중 ({1:0.0}m)", t.Name ?? "", dist);
                    return true;
                }
                Mover.Stop();
                if (_reviveArrivedAt == 0) _reviveArrivedAt = now;
                if (now - _reviveArrivedAt < 300) return true;     // 멈춘 뒤 잠깐
                if (!Keys.GameFocused()) { _reviveState = L("게임 창이 앞에 없어 F를 못 누름"); return true; }
                Keys.Down();
                _keyUpAt = now + 80;
                _revivePressCount++;
                _revivePressedAt = now;
                _revivePhase = 2;
                _reviveState = F("{0} 부활 중", t.Name ?? "");
                return true;
            }

            // phase 2: 살아나길 기다림 (움직이면 끊기므로 가만히)
            Mover.Stop();
            if (dist > ReviveReach + 1.5f) { _revivePhase = 1; _reviveArrivedAt = 0; _reviveBest = dist; _reviveBestAt = now; return true; }
            if (now - _revivePressedAt < ReviveWaitMs) { _reviveState = F("{0} 부활 중", t.Name ?? ""); return true; }
            if (_revivePressCount < RevivePresses) { _revivePhase = 1; _reviveArrivedAt = now - 300; return true; }
            return GiveUp(now, L("F를 눌러도 안 살아남"));
        }

        private bool GiveUp(long now, string why)
        {
            if (_reviveChar != 0) _reviveSkipUntil[_reviveChar] = now + ReviveGiveUpMs;
            Notify(L("파티원 살리기 실패: ") + why, false);
            return EndRevive(L("실패: ") + why);
        }

        private bool EndRevive(string state)
        {
            if (_revivePhase != 0) Mover.Stop();
            _revivePhase = 0;
            _reviveChar = 0;
            _reviveState = state;
            return false;
        }

        private static float Dist(float x, float z, Position3D p)
        {
            float dx = p.X - x, dz = p.Z - z;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        private string ReviveText() => !_reviveOn ? L("파티원 살리기 꺼짐") : (_reviveState.Length > 0 ? _reviveState : L("파티원 살리기 대기 중"));
    }

    /// <summary>F 키 입력 (게임 창이 앞에 있을 때만).</summary>
    internal static class Keys
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        private const ushort VK_F = 0x46, SC_F = 0x21;
        private const uint KEYEVENTF_KEYUP = 0x2, KEYEVENTF_SCANCODE = 0x8;

        public static bool GameFocused()
        {
            try
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
                return pid == (uint)Environment.ProcessId;
            }
            catch { return false; }
        }

        private static void Send(uint flags)
        {
            try
            {
                var inp = new INPUT[1];
                inp[0].type = 1;
                inp[0].u.ki = new KEYBDINPUT { wVk = VK_F, wScan = SC_F, dwFlags = KEYEVENTF_SCANCODE | flags };
                SendInput(1, inp, Marshal.SizeOf<INPUT>());
            }
            catch { }
        }

        public static void Down() => Send(0);
        public static void Up() => Send(KEYEVENTF_KEYUP);
    }
}
