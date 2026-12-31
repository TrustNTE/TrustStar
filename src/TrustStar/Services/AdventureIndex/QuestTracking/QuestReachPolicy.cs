using System;

namespace TrustStar.Services.AdventureIndex
{
    /// <summary>一次长按 V 后对“是否向任务目标靠近”的判定结果。</summary>
    public enum QuestReachCheckResult
    {
        Unknown,
        Progress,
        Arrived,
        NotReached,
    }

    /// <summary>
    /// 任务追踪 · 长按 V 到达判定策略（纯函数，便于单测）：
    /// 按住 V 前记录到目标点的水平距离，观察窗口内若明显靠近（或已到到达阈值）视为到达；
    /// 连续 2 次没有靠近则判定无法自动到达，触发语音提醒并停止继续自动追踪该任务。
    /// </summary>
    public static class QuestReachPolicy
    {
        public const int RequiredConsecutiveFailures = 2;
        public const double ArriveThresholdMeters = 2.0;
        public const double MinProgressMeters = 1.0;

        public static QuestReachCheckResult EvaluateVAttempt(double? beforeMeters, double? afterMeters)
        {
            if (!beforeMeters.HasValue || !afterMeters.HasValue) return QuestReachCheckResult.Unknown;
            double before = beforeMeters.Value;
            double after = afterMeters.Value;
            if (!IsValidDistance(before) || !IsValidDistance(after)) return QuestReachCheckResult.Unknown;

            if (after <= ArriveThresholdMeters) return QuestReachCheckResult.Arrived;
            if (before - after >= MinProgressMeters) return QuestReachCheckResult.Progress;
            return QuestReachCheckResult.NotReached;
        }

        public static bool ShouldAnnounceUnreachable(int consecutiveFailures) =>
            consecutiveFailures >= RequiredConsecutiveFailures;

        private static bool IsValidDistance(double value) =>
            !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0;
    }
}
