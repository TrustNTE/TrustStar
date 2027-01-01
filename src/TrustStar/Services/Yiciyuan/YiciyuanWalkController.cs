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
    /// 一次连续行走共用一个前台租约（首步 Acquire，到达 / 停走 / 状态切换时释放）；窗口失焦丢租约时只释放租约，不清已标定的方向。
    /// 键位含义：W 前进、S 后退、A 左转、D 右转（S 只用于后退，不能当停止键）；不写死世界方向、也不用 attr 53 推导：
    /// 落地稳定后分别实测 W、D 按住期间的净位移求方向，S 取 -W、A 取 -D；
    /// 行走时用固定方向基按目标投影选键，每步等位移结算后再走下一步，只有连续多步未靠近目标才丢弃标定重新探测。
    /// </summary>
    internal sealed class YiciyuanWalkController
    {
        private const int ProbeHoldMs = 240;           // 标定探测按住时长：走约 0.7~1.0m，远大于坐标包抖动
        private const int StepHoldMs = 220;            // 每步按住时长：约走 0.6~0.9m，方便按到达半径收步
        private const int PositionPollMs = 20;
        private const int PreProbeQuietMs = 200;       // 探测前要求角色连续静止这么久，排掉上一步延迟位移
        private const int PreProbeQuietTimeoutMs = 900;
        private const int StepSettleQuietMs = 200;     // 松键后等位移包停这么久，再取最终坐标
        private const int StepSettleTimeoutMs = 800;
        private const int ProbeMaxAttempts = 2;
        private const long SessionIdleResetMs = 500;
        private const double MinCalibrateMoveMeters = 0.20;
        private const double MinStepMoveMeters = 0.04;
        private const double PositionChangeEpsilonMeters = 0.03;
        private const double OrthogonalMaxAbsDot = 0.5;
        private const double DiagonalThreshold = 0.35; // 两个轴分量都够大时同时按两个键走斜线
        private const double StepProgressMinMeters = 0.05;
        private const int NoProgressBurstLimit = 3;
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

        // 世界 XZ 平面上的两个单位方向向量：W 前进方向、D 右转方向（S=-W 后退，A=-D 左转；S 不是停止键）
        private bool _hasBasis;
        private double _wX, _wZ = 1;
        private double _dX = 1, _dZ;

        private int _stuckBursts;
        private int _noProgressBursts;
        private long _lastStuckWarnMs;
        private long _lastCalibrateFailLogMs;

        public YiciyuanWalkController(IForegroundInputGuard guard, IPlayerStateService playerState, ILogService log)
        {
            _guard = guard;
            _playerState = playerState;
            _log = log;
        }

        /// <summary>
        /// 朝目标点走一小步（按住一次 WASD 约 220ms，等位移稳定后返回）。
        /// 返回 false 表示这一步没有发出/没有前进（拿到租约失败、按键被取消、连续无法移动）；调用方保持原状态下一 tick 再试或按超时处理。
        /// </summary>
        public bool TryStepToward(string targetName, WorldPoint target, IntPtr hwnd, CancellationToken ct)
        {
            lock (_sync)
            {
                if (hwnd == IntPtr.Zero) return false;
                long now = Environment.TickCount64;

                // 目标变了 / 太久没走 / 窗口变了：只释放上一段行走的租约，保留已标定方向，避免失焦后每次随机重标定
                if (_lease != null
                    && (_leaseHwnd != hwnd
                        || !string.Equals(_sessionTarget, targetName, StringComparison.Ordinal)
                        || now - _lastStepAtMs > SessionIdleResetMs))
                {
                    ReleaseLeaseInternal();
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
                    _stuckBursts = 0;
                    _noProgressBursts = 0;

                    st = _playerState.Current;
                    if (!st.HasPosition) return false;
                    dx = target.X - st.X;
                    dz = target.Z - st.Z;
                    dist = Math.Sqrt(dx * dx + dz * dz);
                    if (dist <= 0.05) return false;
                }

                if (!_hasBasis)
                {
                    if (!TryCalibrateByProbe(targetName, ct))
                    {
                        return false;
                    }
                    st = _playerState.Current;
                    if (!st.HasPosition) return false;
                    dx = target.X - st.X;
                    dz = target.Z - st.Z;
                    dist = Math.Sqrt(dx * dx + dz * dz);
                    if (dist <= 0.05) return false;
                }

                double ux = dx / dist;
                double uz = dz / dist;
                double fwd = ux * _wX + uz * _wZ;
                double right = ux * _dX + uz * _dZ;

                var keys = new List<ushort>(2);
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

                if (useFwd) keys.Add(YiciyuanFacts.WalkForwardKeyVirtualKey);
                else if (useBack) keys.Add(YiciyuanFacts.WalkBackKeyVirtualKey);
                if (useRight) keys.Add(YiciyuanFacts.WalkRightKeyVirtualKey);
                else if (useLeft) keys.Add(YiciyuanFacts.WalkLeftKeyVirtualKey);

                float beforeX = st.X;
                float beforeZ = st.Z;

                if (!_guard.TryHoldKeys(_lease, keys, StepHoldMs, ct))
                {
                    _log.LogDebug($"[异次元惩戒] 走位按键未发出（目标={targetName}），释放前台租约");
                    ReleaseLeaseInternal();
                    return false;
                }

                var after = WaitForStepSettled(beforeX, beforeZ, ct);
                if (!after.HasPosition)
                {
                    _stuckBursts++;
                    LogStuckIfNeeded(targetName, dist, "等待坐标刷新失败");
                    if (_stuckBursts >= StuckBurstLimit)
                    {
                        ReleaseLeaseInternal();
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
                    double ndx = target.X - after.X;
                    double ndz = target.Z - after.Z;
                    double newDist = Math.Sqrt(ndx * ndx + ndz * ndz);
                    double progress = dist - newDist;
                    if (progress < StepProgressMinMeters) _noProgressBursts++;
                    else _noProgressBursts = 0;

                    _log.LogDebug($"[异次元惩戒] 走位 {targetName}：按键=[{DescribeKeys(keys)}] 本次位移 {moved:F2}m 剩余 {newDist:F1}m");

                    if (_noProgressBursts >= NoProgressBurstLimit)
                    {
                        _log.LogDebug($"[异次元惩戒] 连续 {_noProgressBursts} 步未靠近{targetName}，丢弃方向标定重新探测");
                        _hasBasis = false;
                        _noProgressBursts = 0;
                    }
                }
                else
                {
                    _stuckBursts++;
                    _log.LogDebug($"[异次元惩戒] 走位 {targetName}：按键=[{DescribeKeys(keys)}] 本次位移 {moved:F2}m（未移动 {_stuckBursts}/{StuckBurstLimit}）");
                    if (_stuckBursts >= StuckBurstLimit)
                    {
                        LogStuckIfNeeded(targetName, dist, "连续多次方向键没有产生位移");
                        ReleaseLeaseInternal();
                        return false;
                    }
                }

                _lastStepAtMs = Environment.TickCount64;
                return true;
            }
        }

        /// <summary>结束当前行走：释放用于按键的临时置顶与原始焦点，并清空方向标定（下次行走重新标定）。</summary>
        public void EndWalk()
        {
            lock (_sync)
            {
                ReleaseLeaseInternal();
                _hasBasis = false;
            }
        }

        /// <summary>
        /// 用已知镜头朝向直接设定方向基准（0° = +Z，90° = +X），跳过按键探测标定：
        /// 角色站在平台边缘等需要精细走位的位置时，探测按键的位移可能把角色带下平台。
        /// </summary>
        public void SetBasisFromCameraYaw(double yawDegrees)
        {
            lock (_sync)
            {
                double rad = yawDegrees * Math.PI / 180.0;
                _wX = Math.Sin(rad);
                _wZ = Math.Cos(rad);
                _dX = Math.Cos(rad);
                _dZ = -Math.Sin(rad);
                _hasBasis = true;
                _stuckBursts = 0;
                _noProgressBursts = 0;
            }
        }

        private void ReleaseLeaseInternal()
        {
            if (_lease != null)
            {
                try { _lease.Dispose(); } catch { }
                _lease = null;
            }
            _leaseHwnd = IntPtr.Zero;
            _sessionTarget = string.Empty;
            _lastStepAtMs = 0;
            _stuckBursts = 0;
            _noProgressBursts = 0;
        }

        /// <summary>落地稳定后实测 W、D 两个键的净位移方向；不再用 attr 53 推导，也不假设 A/D 在手性公式里谁左谁右。</summary>
        private bool TryCalibrateByProbe(string targetName, CancellationToken ct)
        {
            if (!TryProbeDirection(
                    YiciyuanFacts.WalkForwardKeyVirtualKey, "W", targetName, ct,
                    out double wx, out double wz, out double wMoved))
            {
                if (_lease != null) LogCalibrateFailIfNeeded(targetName, "W 探测未取得有效位移");
                return false;
            }
            if (_lease == null) return false;

            if (!TryProbeDirection(
                    YiciyuanFacts.WalkRightKeyVirtualKey, "D", targetName, ct,
                    out double dx, out double dz, out double dMoved))
            {
                if (_lease != null) LogCalibrateFailIfNeeded(targetName, "D 探测未取得有效位移");
                return false;
            }

            double dot = Math.Abs(wx * dx + wz * dz);
            if (dot > OrthogonalMaxAbsDot)
            {
                LogCalibrateFailIfNeeded(targetName, $"W 与 D 方向不垂直（|dot|={dot:F2}）");
                return false;
            }

            _wX = wx;
            _wZ = wz;
            _dX = dx;
            _dZ = dz;
            _hasBasis = true;
            _stuckBursts = 0;
            _noProgressBursts = 0;
            _log.LogDebug(
                $"[异次元惩戒] 走位方向标定完成（目标={targetName}）：" +
                $"W=({wx:F2},{wz:F2}) 位移 {wMoved:F2}m，D=({dx:F2},{dz:F2}) 位移 {dMoved:F2}m");
            return true;
        }

        /// <summary>探测单个方向键：先等角色停稳，再按住 240ms，等位移包停稳后取净位移；不足阈值重试一次。</summary>
        private bool TryProbeDirection(
            ushort key, string keyName, string targetName, CancellationToken ct,
            out double ux, out double uz, out double movedMeters)
        {
            ux = 0;
            uz = 0;
            movedMeters = 0;
            if (key == 0) return false;

            for (int attempt = 1; attempt <= ProbeMaxAttempts; attempt++)
            {
                if (ct.IsCancellationRequested || _lease == null) return false;
                if (!WaitPositionQuiet(PreProbeQuietMs, PreProbeQuietTimeoutMs, ct))
                {
                    _log.LogDebug($"[异次元惩戒] 走位标定探测 {keyName} 前等待角色停稳超时（目标={targetName}）");
                    return false;
                }

                var before = _playerState.Current;
                if (!before.HasPosition) return false;

                if (!_guard.TryHoldKeys(_lease, new[] { key }, ProbeHoldMs, ct))
                {
                    _log.LogDebug($"[异次元惩戒] 走位标定按键 {keyName} 未发出（目标={targetName}），释放前台租约");
                    ReleaseLeaseInternal();
                    return false;
                }

                var after = WaitForStepSettled(before.X, before.Z, ct);
                if (!after.HasPosition) continue;

                double mx = after.X - before.X;
                double mz = after.Z - before.Z;
                double len = Math.Sqrt(mx * mx + mz * mz);
                if (len < MinCalibrateMoveMeters)
                {
                    _log.LogDebug($"[异次元惩戒] 走位标定探测 {keyName} 第 {attempt} 次位移不足：{len:F2}m（目标={targetName}）");
                    continue;
                }

                movedMeters = len;
                ux = mx / len;
                uz = mz / len;
                return true;
            }

            return false;
        }

        /// <summary>等角色位置连续静止 quietMs（超时返回 false），避免把上一步的延迟坐标算进下一次探测。</summary>
        private bool WaitPositionQuiet(int quietMs, int timeoutMs, CancellationToken ct)
        {
            long start = Environment.TickCount64;
            long lastMoveAtMs = start;
            bool hasLast = false;
            float lastX = 0, lastZ = 0;

            while (!ct.IsCancellationRequested)
            {
                long now = Environment.TickCount64;
                var st = _playerState.Current;
                if (st.HasPosition)
                {
                    if (!hasLast)
                    {
                        hasLast = true;
                        lastX = st.X;
                        lastZ = st.Z;
                        lastMoveAtMs = now;
                    }
                    else
                    {
                        double mx = st.X - lastX;
                        double mz = st.Z - lastZ;
                        if (Math.Sqrt(mx * mx + mz * mz) >= PositionChangeEpsilonMeters)
                        {
                            lastX = st.X;
                            lastZ = st.Z;
                            lastMoveAtMs = now;
                        }
                    }
                }

                if (now - start >= quietMs && now - lastMoveAtMs >= quietMs) return true;
                if (now - start >= timeoutMs) return false;
                Thread.Sleep(PositionPollMs);
            }

            return false;
        }

        /// <summary>按完方向键后等坐标包把这次位移走完并静止 quietMs，返回最终坐标（超时返回当前坐标）。</summary>
        private PlayerStateSnapshot WaitForStepSettled(float baseX, float baseZ, CancellationToken ct)
        {
            long start = Environment.TickCount64;
            long deadline = start + StepSettleTimeoutMs;
            long lastMoveAtMs = 0;
            float lastX = baseX;
            float lastZ = baseZ;
            var st = _playerState.Current;

            while (!ct.IsCancellationRequested)
            {
                st = _playerState.Current;
                long now = Environment.TickCount64;
                if (st.HasPosition)
                {
                    double mx = st.X - lastX;
                    double mz = st.Z - lastZ;
                    if (Math.Sqrt(mx * mx + mz * mz) >= PositionChangeEpsilonMeters)
                    {
                        lastX = st.X;
                        lastZ = st.Z;
                        lastMoveAtMs = now;
                    }
                }

                if (lastMoveAtMs > 0 && now - lastMoveAtMs >= StepSettleQuietMs) break;
                if (now >= deadline) break;
                Thread.Sleep(PositionPollMs);
            }

            return st;
        }

        private void LogCalibrateFailIfNeeded(string targetName, string detail)
        {
            long now = Environment.TickCount64;
            if (now - _lastCalibrateFailLogMs >= StuckWarnIntervalMs)
            {
                _lastCalibrateFailLogMs = now;
                _log.LogWarning($"[异次元惩戒] WASD 走位方向标定失败（{detail}，目标={targetName}），可能游戏窗口未接收按键或被阻挡");
            }
            else
            {
                _log.LogDebug($"[异次元惩戒] WASD 走位方向标定失败（{detail}，目标={targetName}）");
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