using System.Collections.Generic;
using System.Threading;
using TrustStar.Models.PlayerState;
using TrustStar.Models.Yiciyuan;
using TrustStar.Services.InputGuard;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Yiciyuan
{
    /// <summary>
    /// 异次元惩戒的 WASD 走位控制器：按自身世界坐标（抓包 attr 52）闭环，用短按 WASD 逐步靠近目标点。
    /// 一次连续行走共用一个前台租约（首步 Acquire，到达 / 停走 / 状态切换时释放），避免每步反复置顶、抢焦点。
    /// 键位对应的世界方向不写死：优先用自身朝向做初值，再按实际位移与预期方向的夹角自校准，
    /// 传送后或镜头方向变化时下一个按键周期内就能修正回来。
    /// </summary>
    internal sealed class YiciyuanWalkController
    {
        private const int BurstHoldMs = 160;          // 每步按住时长：约走 0.4~0.6m，方便小步修正方向
        private const int ReleaseSettleMs = 45;       // 松键后先等游戏结算这一小段位移
        private const int PositionWaitTimeoutMs = 220; // 再等抓包坐标刷新（0x2e 只在移动时下发）
        private const int PositionPollMs = 20;
        private const int SessionIdleResetMs = 500;   // 超过这个时间没有走位调用就视为新一次行走，释放租约会重新标定
        private const double MinCalibrateMoveMeters = 0.10;
        private const double MinStepMoveMeters = 0.04;
        private const double ForwardInitMinLengthMeters = 0.25;
        private const double DiagonalThreshold = 0.35; // 两个轴分量都够大时同时按两个键走斜线
        private const double RotateCorrectThresholdRadians = 0.31;
        private const double MaxRotatePerStepRadians = Math.PI / 3;
        private const int StuckBurstLimit = 4;
        private const long StuckWarnIntervalMs = 5000;

        private readonly IForegroundInputGuard _guard;
        private readonly IPlayerStateService _playerState;
        private readonly ILogService _log;
        private readonly object _sync = new();

        private ForegroundInputLease? _lease;
        private IntPtr _leaseHwnd;
        private string _sessionTarget = string.Empty;
        private long _lastStepAtMs;

        // 世界 XZ 平面上的两个单位方向向量：按 W 实际移动的方向、按 D 实际移动的方向
        private bool _hasBasis;
        private double _wX, _wZ = 1;
        private double _dX = 1, _dZ;

        private int _stuckBursts;
        private long _lastStuckWarnMs;
        private long _lastCalibrateFailLogMs;

        public YiciyuanWalkController(IForegroundInputGuard guard, IPlayerStateService playerState, ILogService log)
        {
            _guard = guard;
            _playerState = playerState;
            _log = log;
        }

        /// <summary>
        /// 朝目标点走一小步（按住一次 WASD 约 160ms，然后等坐标刷新）。
        /// 返回 false 表示这一步没有发出/没有前进（拿到租约失败、按键被取消、连续无法移动）；调用方保持原状态下一 tick 再试或按超时处理。
        /// </summary>
        public bool TryStepToward(string targetName, WorldPoint target, IntPtr hwnd, CancellationToken ct)
        {
            lock (_sync)
            {
                if (hwnd == IntPtr.Zero) return false;
                long now = Environment.TickCount64;

                // 目标变了 / 太久没走 / 窗口变了：结束上一段行走，释放临时置顶与焦点再重新开始
                if (_lease != null
                    && (_leaseHwnd != hwnd
                        || !string.Equals(_sessionTarget, targetName, StringComparison.Ordinal)
                        || now - _lastStepAtMs > SessionIdleResetMs))
                {
                    EndWalkInternal();
                }

                var st = _playerState.Current;
                if (!st.HasPosition) return false;

                double dx = target.X - st.X;
                double dz = target.Z - st.Z;
                double dist = Math.Sqrt(dx * dx + dz * dz);
                if (dist <= 0.05) return false; // 到达判定由调用方按各自半径处理

                if (_lease == null)
                {
                    _lease = _guard.Acquire(hwnd, ct);
                    if (_lease == null) return false;
                    _leaseHwnd = hwnd;
                    _sessionTarget = targetName;
                    _hasBasis = false;
                    _stuckBursts = 0;
                }

                if (!_hasBasis)
                {
                    if (TryInitBasisFromForward(st))
                    {
                        _log.LogDebug($"[异次元惩戒] 走位方向初值取自自身朝向：W=({_wX:F2},{_wZ:F2}) D=({_dX:F2},{_dZ:F2})");
                    }
                    else if (!TryCalibrateByProbe(targetName, hwnd, ct))
                    {
                        return false;
                    }
                    else
                    {
                        st = _playerState.Current;
                        if (!st.HasPosition) return false;
                        dx = target.X - st.X;
                        dz = target.Z - st.Z;
                        dist = Math.Sqrt(dx * dx + dz * dz);
                        if (dist <= 0.05) return false;
                    }
                }

                double ux = dx / dist;
                double uz = dz / dist;
                double fwd = ux * _wX + uz * _wZ;
                double right = ux * _dX + uz * _dZ;

                var keys = new List<ushort>(2);
                double ix = 0, iz = 0;
                bool useFwd = fwd > DiagonalThreshold;
                bool useBack = fwd < -DiagonalThreshold;
                bool useRight = right > DiagonalThreshold;
                bool useLeft = right < -DiagonalThreshold;
                if (!useFwd && !useBack && !useRight && !useLeft)
                {
                    // 目标方向总有一个轴分量占优，保证每步至少按一个方向键
                    if (Math.Abs(fwd) >= Math.Abs(right))
                    {
                        if (fwd >= 0) useFwd = true;
                        else useBack = true;
                    }
                    else
                    {
                        if (right >= 0) useRight = true;
                        else useLeft = true;
                    }
                }

                if (useFwd) { keys.Add(YiciyuanFacts.WalkForwardKeyVirtualKey); ix += _wX; iz += _wZ; }
                else if (useBack) { keys.Add(YiciyuanFacts.WalkBackKeyVirtualKey); ix -= _wX; iz -= _wZ; }
                if (useRight) { keys.Add(YiciyuanFacts.WalkRightKeyVirtualKey); ix += _dX; iz += _dZ; }
                else if (useLeft) { keys.Add(YiciyuanFacts.WalkLeftKeyVirtualKey); ix -= _dX; iz -= _dZ; }

                double intendedLen = Math.Sqrt(ix * ix + iz * iz);
                if (intendedLen < 1e-6) return false;
                ix /= intendedLen;
                iz /= intendedLen;

                DateTimeOffset beforeUpdatedAt = st.UpdatedAt;
                float beforeX = st.X;
                float beforeZ = st.Z;

                if (!_guard.TryHoldKeys(_lease, keys, BurstHoldMs, ct))
                {
                    _log.LogDebug($"[异次元惩戒] 走位按键未发出（目标={targetName}），释放前台租约");
                    EndWalkInternal();
                    return false;
                }

                var after = WaitPositionAfter(beforeUpdatedAt, ct);
                if (!after.HasPosition)
                {
                    _stuckBursts++;
                    LogStuckIfNeeded(targetName, dist, "等待坐标刷新失败");
                    if (_stuckBursts >= StuckBurstLimit)
                    {
                        EndWalkInternal();
                        return false;
                    }
                    _lastStepAtMs = Environment.TickCount64;
                    return true;
                }

                double mx = after.X - beforeX;
                double mz = after.Z - beforeZ;
                double moved = Math.Sqrt(mx * mx + mz * mz);
                if (moved >= MinStepMoveMeters)
                {
                    _stuckBursts = 0;
                    double moveX = mx / moved;
                    double moveZ = mz / moved;
                    double dot = ix * moveX + iz * moveZ;
                    double cross = ix * moveZ - iz * moveX;
                    double angle = Math.Atan2(cross, dot);
                    if (Math.Abs(angle) >= RotateCorrectThresholdRadians)
                    {
                        double correction = Math.Clamp(angle, -MaxRotatePerStepRadians, MaxRotatePerStepRadians);
                        RotateBasis(correction);
                        _log.LogDebug($"[异次元惩戒] 走位方向修正 {correction * 180 / Math.PI:+0.0;-0.0}°（实际位移与预期夹角 {angle * 180 / Math.PI:+0.0;-0.0}°）");
                    }
                    double ndx = target.X - after.X;
                    double ndz = target.Z - after.Z;
                    double newDist = Math.Sqrt(ndx * ndx + ndz * ndz);
                    _log.LogDebug($"[异次元惩戒] 走位 {targetName}：按键=[{DescribeKeys(keys)}] 本次位移 {moved:F2}m 剩余 {newDist:F1}m");
                }
                else
                {
                    _stuckBursts++;
                    _log.LogDebug($"[异次元惩戒] 走位 {targetName}：按键=[{DescribeKeys(keys)}] 本次位移 {moved:F2}m（未移动 {_stuckBursts}/{StuckBurstLimit}）");
                    if (_stuckBursts >= StuckBurstLimit)
                    {
                        LogStuckIfNeeded(targetName, dist, "连续多次方向键没有产生位移");
                        EndWalkInternal();
                        return false;
                    }
                }

                _lastStepAtMs = Environment.TickCount64;
                return true;
            }
        }

        /// <summary>结束当前行走：释放用于按键的临时置顶与原始焦点，并清空方向标定（下次行走重新取朝向/探测）。</summary>
        public void EndWalk()
        {
            lock (_sync) EndWalkInternal();
        }

        private void EndWalkInternal()
        {
            if (_lease != null)
            {
                try { _lease.Dispose(); } catch { }
                _lease = null;
            }
            _leaseHwnd = IntPtr.Zero;
            _sessionTarget = string.Empty;
            _lastStepAtMs = 0;
            _hasBasis = false;
            _stuckBursts = 0;
        }

        /// <summary>先用角色当前朝向（attr 53 前方点 - attr 52 坐标）当 W 方向初值，避免每次都要先试探一步。</summary>
        private bool TryInitBasisFromForward(PlayerStateSnapshot st)
        {
            if (!st.HasForward) return false;
            double fx = st.ForwardX - st.X;
            double fz = st.ForwardZ - st.Z;
            double len = Math.Sqrt(fx * fx + fz * fz);
            if (len < ForwardInitMinLengthMeters) return false;
            _wX = fx / len;
            _wZ = fz / len;
            DeriveRightFromForward();
            _hasBasis = true;
            return true;
        }

        /// <summary>没有朝向数据（刚传送落地时为 0）时，逐个试按 W/S/D/A 看哪一脚真的移动了，用实际位移标定方向。</summary>
        private bool TryCalibrateByProbe(string targetName, IntPtr hwnd, CancellationToken ct)
        {
            ushort[] probes =
            {
                YiciyuanFacts.WalkForwardKeyVirtualKey,
                YiciyuanFacts.WalkBackKeyVirtualKey,
                YiciyuanFacts.WalkRightKeyVirtualKey,
                YiciyuanFacts.WalkLeftKeyVirtualKey,
            };

            foreach (ushort key in probes)
            {
                var before = _playerState.Current;
                if (!before.HasPosition) break;
                if (!_guard.TryHoldKeys(_lease!, new[] { key }, BurstHoldMs, ct))
                {
                    EndWalkInternal();
                    return false;
                }
                var after = WaitPositionAfter(before.UpdatedAt, ct);
                if (!after.HasPosition) continue;
                double mx = after.X - before.X;
                double mz = after.Z - before.Z;
                double len = Math.Sqrt(mx * mx + mz * mz);
                if (len < MinCalibrateMoveMeters) continue;

                double ux = mx / len;
                double uz = mz / len;
                if (key == YiciyuanFacts.WalkForwardKeyVirtualKey)
                {
                    _wX = ux; _wZ = uz;
                    DeriveRightFromForward();
                }
                else if (key == YiciyuanFacts.WalkBackKeyVirtualKey)
                {
                    _wX = -ux; _wZ = -uz;
                    DeriveRightFromForward();
                }
                else if (key == YiciyuanFacts.WalkRightKeyVirtualKey)
                {
                    _dX = ux; _dZ = uz;
                    DeriveForwardFromRight();
                }
                else
                {
                    _dX = -ux; _dZ = -uz;
                    DeriveForwardFromRight();
                }
                _hasBasis = true;
                _stuckBursts = 0;
                _log.LogDebug($"[异次元惩戒] 走位方向标定完成（探测键={DescribeKey(key)}，位移 {len:F2}m）：W=({_wX:F2},{_wZ:F2}) D=({_dX:F2},{_dZ:F2})");
                return true;
            }

            long now = Environment.TickCount64;
            if (now - _lastCalibrateFailLogMs >= StuckWarnIntervalMs)
            {
                _lastCalibrateFailLogMs = now;
                _log.LogWarning($"[异次元惩戒] WASD 按键未产生任何位移，无法走向{targetName}（可能游戏窗口未接收按键或被阻挡）");
            }
            else
            {
                _log.LogDebug($"[异次元惩戒] WASD 标定探测未产生位移（目标={targetName}）");
            }
            EndWalkInternal();
            return false;
        }

        private PlayerStateSnapshot WaitPositionAfter(DateTimeOffset beforeUpdatedAt, CancellationToken ct)
        {
            long deadline = Environment.TickCount64 + PositionWaitTimeoutMs;
            Thread.Sleep(ReleaseSettleMs);
            var st = _playerState.Current;
            while (st.UpdatedAt <= beforeUpdatedAt && !ct.IsCancellationRequested && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(PositionPollMs);
                st = _playerState.Current;
            }
            return st;
        }

        private void DeriveRightFromForward()
        {
            // 0° = -Z 正北、90° = +X 正东：面向 f 时右手方向 = (-fz, fx)
            _dX = -_wZ;
            _dZ = _wX;
        }

        private void DeriveForwardFromRight()
        {
            _wX = _dZ;
            _wZ = -_dX;
        }

        private void RotateBasis(double theta)
        {
            double c = Math.Cos(theta);
            double s = Math.Sin(theta);
            double wx = _wX * c - _wZ * s;
            double wz = _wX * s + _wZ * c;
            double dx = _dX * c - _dZ * s;
            double dz = _dX * s + _dZ * c;
            double wl = Math.Sqrt(wx * wx + wz * wz);
            double dl = Math.Sqrt(dx * dx + dz * dz);
            if (wl > 1e-6)
            {
                _wX = wx / wl;
                _wZ = wz / wl;
            }
            if (dl > 1e-6)
            {
                _dX = dx / dl;
                _dZ = dz / dl;
            }
        }

        private void LogStuckIfNeeded(string targetName, double dist, string detail)
        {
            long now = Environment.TickCount64;
            if (now - _lastStuckWarnMs >= StuckWarnIntervalMs)
            {
                _lastStuckWarnMs = now;
                _log.LogWarning($"[异次元惩戒] WASD 走位受阻（{detail}，目标={targetName}，剩余 {dist:F1}m）");
            }
            else
            {
                _log.LogDebug($"[异次元惩戒] WASD 走位受阻（{detail}，目标={targetName}，剩余 {dist:F1}m）");
            }
        }

        private static string DescribeKeys(List<ushort> keys)
        {
            var parts = new string[keys.Count];
            for (int i = 0; i < keys.Count; i++) parts[i] = DescribeKey(keys[i]);
            return string.Join("+", parts);
        }

        private static string DescribeKey(ushort vk) => vk switch
        {
            YiciyuanFacts.WalkForwardKeyVirtualKey => "W",
            YiciyuanFacts.WalkLeftKeyVirtualKey => "A",
            YiciyuanFacts.WalkBackKeyVirtualKey => "S",
            YiciyuanFacts.WalkRightKeyVirtualKey => "D",
            _ => $"0x{vk:X2}",
        };
    }
}