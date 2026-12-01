using System;
using System.Globalization;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Services;

namespace Stellar.EliteTarget
{
    /// <summary>
    /// 자리 고정: 지금 자리를 기억해 두고, 주변(15m)에 엘리트·보스가 없으면 그 자리로 걸어서 돌아간다.
    /// 길찾기 없이 곧장 걷는다 — 막히면 멈춘다. 직접 이동키를 누르면 잠시 쉰다.
    /// </summary>
    public sealed partial class Plugin
    {
        private const float ClearRange = 15f;      // 이 안에 엘리트/보스가 없으면 "주변에 없음"
        private const float StartDist = 2.5f;      // 이보다 멀면 돌아감
        private const float ArriveDist = 1.0f;     // 이 안이면 도착
        private const float MaxReturnDist = 80f;   // 이보다 멀면 (순간이동 등) 안 돌아감
        private const long UserPauseMs = 2500;     // 직접 이동한 뒤 쉬는 시간
        private const long StuckMs = 4000;         // 이 시간 동안 0.5m도 못 가까워지면 막힌 것
        private const int MaxStuck = 3;

        private bool _anchorOn;                    // 복귀 기능 켜짐
        private float _returnWaitSec = 3f;         // 주변에 엘리트가 없는 상태가 이만큼 이어지면 복귀 (설정 가능)
        private string _waitInput = "3";
        private long ClearWaitMs => (long)(_returnWaitSec * 1000f);
        private const float WaitMin = 1f, WaitMax = 600f;

        private void ApplyWait()
        {
            if (!float.TryParse(_waitInput.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) { Notify(L("복귀 대기 시간: 숫자를 입력해 주세요"), false); _waitInput = WaitText(); return; }
            _returnWaitSec = Math.Clamp((float)Math.Round(v, 1), WaitMin, WaitMax);
            _waitInput = WaitText();
            Save("return_wait_sec", _returnWaitSec);
            Notify(F("복귀 대기 시간: {0}초로 적용", WaitText()), true);
        }
        private string WaitText() => _returnWaitSec.ToString("0.#", CultureInfo.InvariantCulture);
        private bool _hasAnchor;
        private float _ax, _ay, _az;
        private string _anchorScene = "";
        private long _nextAnchor, _clearSince;
        private bool _returning;
        private float _bestDist = float.MaxValue;
        private long _bestAt;
        private int _stuckCount;
        private long _stuckUntil;
        private float _lastDist = -1;
        private string _anchorState = "";
        private bool _eliteNear;
        private IHotkeyAction? _hkAnchor;

        private bool AnchorScanNeeded => _anchorOn && _hasAnchor;

        private bool TryMyPos(out float x, out float y, out float z)
        {
            x = y = z = 0;
            try
            {
                EntityId me = _s.CombatSnapshot.LocalEntityId;
                if (!me.IsNone && _s.EntityTransforms.TryGetTransform(me, out var p, out _)) { x = p.X; y = p.Y; z = p.Z; return true; }
            }
            catch { }
            try
            {
                if (_s.PlayerState.IsAvailable)
                {
                    Position3D p = _s.PlayerState.Position;
                    if (p.X != 0f || p.Y != 0f || p.Z != 0f) { x = p.X; y = p.Y; z = p.Z; return true; }
                }
            }
            catch { }
            return false;
        }

        private string Scene() { try { return _s.ClientState.CurrentSceneName ?? ""; } catch { return ""; } }

        private void SetAnchor()
        {
            if (!TryMyPos(out _ax, out _ay, out _az)) { Notify(L("자리 고정: 내 위치를 못 읽었습니다"), false); return; }
            _hasAnchor = true;
            _anchorScene = Scene();
            _stuckCount = 0; _stuckUntil = 0; _returning = false;
            if (!_anchorOn) { _anchorOn = true; Save("anchor_on", true); }
            if (!Mover.Install(_s)) Notify(L("자리 고정: 이동 입력을 연결하지 못했습니다 (복귀 불가)"), false);
            else Notify(L("자리 고정: 지금 자리를 기억했습니다"), true);
        }

        private void ClearAnchor()
        {
            _hasAnchor = false;
            _returning = false;
            Mover.Stop();
            Notify(L("자리 고정: 해제"), true);
        }

        private void AnchorHotkey()
        {
            if (_hasAnchor) ClearAnchor(); else SetAnchor();
        }

        private void Notify(string text, bool ok)
        {
            try { _s.Notifications.Notify(text, ok ? NotificationKind.Success : NotificationKind.Info, 1.5f); } catch { }
        }

        /// <summary>엘리트 스캔(0.25초) 결과를 받아 주변에 엘리트/보스가 있는지 갱신.</summary>
        private void UpdateEliteNear(Prio? excl)
        {
            bool near = false;
            foreach (var m in _scan)
            {
                if (m.Distance < 0 || m.Distance > ClearRange) continue;
                if (m.IsBoss) { near = true; break; }
                if (m.IsElite && Named(m) && Tier(excl, m) != Excluded) { near = true; break; }
            }
            _eliteNear = near;
        }

        /// <summary>매 프레임(최대 20회/초) 불림.</summary>
        private void AnchorTick(long now, bool inWorld, bool loading)
        {
            if (now < _nextAnchor) return;
            _nextAnchor = now + 50;

            if (!_anchorOn || !_hasAnchor || !inWorld || loading) { StopReturn(_hasAnchor ? (loading ? L("로딩 중") : "") : ""); return; }
            if (Scene() != _anchorScene) { StopReturn(L("다른 맵 (고정한 맵에서만 작동)")); return; }
            if (!TryMyPos(out float x, out float y, out float z)) { StopReturn(L("위치 읽는 중")); return; }

            float dx = _ax - x, dz = _az - z;
            float dist = (float)Math.Sqrt(dx * dx + dz * dz);
            _lastDist = dist;

            if (dist > MaxReturnDist) { StopReturn(F("너무 멂 ({0:0}m) - 안 돌아감", dist)); return; }
            if (_eliteNear) { _clearSince = 0; StopReturn(L("주변에 엘리트 있음 - 대기")); return; }
            if (_clearSince == 0) _clearSince = now;
            if (now - Mover.LastUserInput < UserPauseMs) { StopReturn(L("직접 이동 중 - 대기")); return; }
            if (_stuckCount >= MaxStuck) { StopReturn(L("막혀서 멈춤 (다시 고정하면 재시도)")); return; }
            if (now < _stuckUntil) { StopReturn(L("막힘 - 잠시 후 재시도")); return; }

            if (!_returning)
            {
                if (dist <= StartDist) { StopReturn(L("고정 자리에 있음")); _stuckCount = 0; return; }
                if (now - _clearSince < ClearWaitMs) { StopReturn(L("주변 엘리트 없음 - 곧 복귀")); return; }
                if (!Mover.Install(_s)) { StopReturn(L("이동 입력 연결 실패")); return; }
                _returning = true;
                _bestDist = dist; _bestAt = now;
            }

            if (dist <= ArriveDist) { StopReturn(L("도착")); _stuckCount = 0; return; }

            if (dist < _bestDist - 0.5f) { _bestDist = dist; _bestAt = now; }
            else if (now - _bestAt > StuckMs)
            {
                _stuckCount++;
                _stuckUntil = now + 8000;
                StopReturn(L("막힘 - 잠시 후 재시도"));
                return;
            }

            Mover.Drive(dx, dz, dist < 3f ? 0.5f : 1f);
            _anchorState = F("복귀 중 ({0:0.0}m)", dist);
        }

        private void StopReturn(string state)
        {
            if (_returning || Mover.Active) Mover.Stop();
            _returning = false;
            _anchorState = state;
        }

        private string AnchorText()
        {
            if (!_hasAnchor) return L("자리 고정 안 됨 - '자리 고정'을 누르면 지금 자리를 기억합니다.");
            var ic = CultureInfo.InvariantCulture;
            string where = $"({_ax.ToString("0.0", ic)}, {_az.ToString("0.0", ic)})";
            string dist = _lastDist >= 0 ? F(" · 거리 {0:0.0}m", _lastDist) : "";
            string st = !_anchorOn ? L("복귀 꺼짐") : _anchorState;
            return F("고정 자리 {0}{1}", where, dist) + (st.Length > 0 ? "\n" + st : "");
        }
    }
}
