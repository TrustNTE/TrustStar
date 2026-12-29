namespace TrustStar.Services.ClickVerification
{
    /// <summary>
    /// 一次点击业务层的最终状态：与输入注入结果（DispatchOk）分开，
    /// 用于区分“不需要效果校验”“已确认生效”“超时”“拿不到新帧”“已取消”“注入失败跳过”。
    /// </summary>
    public enum ClickEffectStatus
    {
        NotRequested,
        Confirmed,
        AlreadySatisfied,
        TimedOut,
        NoNewFrame,
        Cancelled,
        Skipped
    }

    /// <summary>点击效果轮询中的单次结算状态。</summary>
    public enum ClickEffectPollResult
    {
        Pending,
        Confirmed,
        TimedOut,
        NoNewFrame,
        Cancelled
    }

    /// <summary>点击结果：注入是否成功 + 业务效果校验状态。</summary>
    public sealed record ClickResult(bool DispatchOk, ClickEffectStatus Effect);
}