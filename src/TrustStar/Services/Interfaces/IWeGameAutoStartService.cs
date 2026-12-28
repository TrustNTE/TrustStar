namespace TrustStar.Services.Interfaces
{
    /// <summary>
    /// 「同时启动星痕共鸣」WeGame 阶段：唤醒并置前 WeGame，等待登录与启动页稳定后 OCR 识别「启动」按钮并点击，
    /// 随后释放置顶并恢复窗口状态。
    /// </summary>
    public interface IWeGameAutoStartService
    {
        bool IsRunning { get; }

        /// <summary>
        /// 等待 WeGame 启动页窗口并等待登录/启动页就绪，OCR 识别并点击「启动」按钮；无论成功、超时还是取消都会释放置顶并恢复 WeGame 原窗口状态。
        /// </summary>
        Task<bool> ClickStartButtonAsync(CancellationToken ct);
    }
}