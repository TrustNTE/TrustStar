namespace TrustStar.Services.Interfaces
{
    /// <summary>
    /// 「同时启动星痕共鸣」游戏阶段自动助手：等待/捕获游戏窗口后，结合 IPlayerStateService 的玩家数据与 OCR 界面识别，
    /// 按「已抓包到玩家数据 / 进入游戏界面 / 连接开始界面 / 已在主界面」分支决定是否点击「连接开始」「进入游戏」。
    /// </summary>
    public interface IGameAutoStartService
    {
        bool IsRunning { get; }

        /// <summary>
        /// 最近一次 RunAsync 是否因上一轮流程仍占用（正常运行或收尾超时）而被跳过。
        /// 界面用它区分“被重复触发跳过”和“超时/主动取消”等失败原因，给出准确提示。
        /// </summary>
        bool LastRunSkippedBusy { get; }

        /// <summary>
        /// 检测游戏窗口并处理连接/进入游戏界面，直到可继续启动截图引擎。
        /// </summary>
        /// <param name="freshlyLaunched">本次是否刚通过 WeGame 拉起游戏（游戏窗口尚未出现），用于决定无 OCR 结果时的等待时长。</param>
        /// <param name="ct">取消令牌。</param>
        /// <returns>true 表示可以继续启动截图引擎；false 表示超时、取消或失败。</returns>
        Task<bool> RunAsync(bool freshlyLaunched, CancellationToken ct);
    }
}