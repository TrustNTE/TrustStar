using OpenCvSharp;

namespace TrustStar.Services.ClickVerification
{
    /// <summary>点击效果校验入口：点击前预检 + 点击后按新帧轮询。</summary>
    public interface IClickEffectVerifier
    {
        /// <summary>点击前预检：预期效果在点击前已经成立时返回 true，调用方应跳过点击并恢复状态。</summary>
        bool IsAlreadySatisfied(ClickEffectSpec? spec, Mat frame);

        /// <summary>创建一次点击后的效果校验监视器，baselineFrameSeq 为点击前最后一帧序号。</summary>
        ClickEffectWatch Begin(ClickEffectSpec spec, long baselineFrameSeq, long clickCompletedAtMs);
    }
}