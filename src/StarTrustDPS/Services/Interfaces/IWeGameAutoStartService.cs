namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 「同时启动星痕共鸣」WeGame 阶段：把 WeGame 启动页临时调到基准尺寸并置前，OCR 识别「启动」按钮后点击，随后恢复窗口原状态并释放前台。
    /// </summary>
    public interface IWeGameAutoStartService
    {
        bool IsRunning { get; }

        /// <summary>
        /// 等待 WeGame 启动页窗口，OCR 识别并点击「启动」按钮；无论成功、超时还是取消都会恢复 WeGame 原窗口状态。
        /// </summary>
        Task<bool> ClickStartButtonAsync(CancellationToken ct);
    }
}