using System;

namespace TrustStar.Services.InputGuard
{
    /// <summary>游戏窗口不在前台时的处理策略。</summary>
    public enum ForegroundInputStrategy
    {
        /// <summary>暂停等待：轮询等待游戏窗口回到前台后再执行；等待超时或取消则本次不执行。</summary>
        WaitForForeground,

        /// <summary>临时置顶：临时置顶并激活游戏窗口，执行完动作立即释放置顶（不归还焦点，避免切前台闪烁导致点击失效）。</summary>
        ForceTopMost
    }
}