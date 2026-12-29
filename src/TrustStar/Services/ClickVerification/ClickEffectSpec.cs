using System;
using OpenCvSharp;

namespace TrustStar.Services.ClickVerification
{
    /// <summary>
    /// 一次点击后需要确认的界面效果：在同一张标准 1080P 帧上判断是否满足；
    /// TimeoutMs 控制“有新帧但条件一直不满足”的超时，FrameTimeoutMs 控制“帧流停滞”的独立超时。
    /// </summary>
    public sealed class ClickEffectSpec
    {
        public string Name { get; }
        public Func<Mat, bool> IsSatisfied { get; }
        public int TimeoutMs { get; }
        public int FrameTimeoutMs { get; }
        public int ConfirmFrames { get; }

        public ClickEffectSpec(
            string name,
            Func<Mat, bool> isSatisfied,
            int timeoutMs = 2000,
            int frameTimeoutMs = 1000,
            int confirmFrames = 2)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("效果描述不能为空", nameof(name));
            Name = name;
            IsSatisfied = isSatisfied ?? throw new ArgumentNullException(nameof(isSatisfied));
            TimeoutMs = Math.Clamp(timeoutMs, 100, 30000);
            FrameTimeoutMs = Math.Clamp(frameTimeoutMs, 100, 30000);
            ConfirmFrames = Math.Clamp(confirmFrames, 1, 10);
        }
    }

    /// <summary>
    /// 标准帧快照：Mat 只在本次回调/轮询调用期间有效，调用方不得跨线程持有或释放它。
    /// Sequence 单调递增，CapturedAtMs 为截图时间，用来过滤点击前产生的旧帧。
    /// </summary>
    public readonly record struct ClickFrameSnapshot(Mat Frame, long Sequence, long CapturedAtMs);
}