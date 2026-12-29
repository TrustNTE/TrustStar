using System;

namespace TrustStar.Services.ClickVerification
{
    /// <summary>
    /// 单次点击的效果校验器（非阻塞，由状态机每 tick 轮询）：
    /// 只接受帧序号大于基准序号且截帧时间不早于点击完成时刻的新帧，避免拿点击前旧帧误判成功；
    /// 条件需要连续 ConfirmFrames 张新帧都满足才算确认，避免过渡帧误判。
    /// </summary>
    public sealed class ClickEffectWatch
    {
        private readonly ClickEffectSpec _spec;
        private long _lastAcceptedSeq;
        private long _lastNewFrameAtMs;
        private int _consecutiveSatisfied;
        private bool _cancelled;

        public ClickEffectSpec Spec => _spec;
        public long BaselineFrameSeq { get; }
        public long ClickCompletedAtMs { get; }

        internal ClickEffectWatch(ClickEffectSpec spec, long baselineFrameSeq, long clickCompletedAtMs)
        {
            _spec = spec;
            BaselineFrameSeq = baselineFrameSeq;
            ClickCompletedAtMs = clickCompletedAtMs;
            _lastAcceptedSeq = baselineFrameSeq;
            _lastNewFrameAtMs = clickCompletedAtMs;
        }

        public void Cancel() => _cancelled = true;

        /// <summary>每 tick 调用一次；没有可用的新帧时传 null，由 FrameTimeoutMs 判定帧流停滞。</summary>
        public ClickEffectPollResult Poll(ClickFrameSnapshot? snapshot, long nowMs)
        {
            if (_cancelled) return ClickEffectPollResult.Cancelled;

            if (snapshot is ClickFrameSnapshot s
                && s.Frame != null
                && !s.Frame.Empty()
                && s.Sequence > _lastAcceptedSeq
                && s.CapturedAtMs >= ClickCompletedAtMs)
            {
                _lastAcceptedSeq = s.Sequence;
                _lastNewFrameAtMs = nowMs;

                bool satisfied;
                try { satisfied = _spec.IsSatisfied(s.Frame); }
                catch { satisfied = false; }

                _consecutiveSatisfied = satisfied ? _consecutiveSatisfied + 1 : 0;
                if (_consecutiveSatisfied >= _spec.ConfirmFrames) return ClickEffectPollResult.Confirmed;
            }

            // 帧流停滞优先于整体超时：区分“一直有新帧但效果没出现”和“截图根本没新帧”
            if (nowMs - _lastNewFrameAtMs >= _spec.FrameTimeoutMs) return ClickEffectPollResult.NoNewFrame;
            if (nowMs - ClickCompletedAtMs >= _spec.TimeoutMs) return ClickEffectPollResult.TimedOut;
            return ClickEffectPollResult.Pending;
        }
    }
}