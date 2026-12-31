namespace TrustStar.Services.Interfaces
{
    /// <summary>
    /// 自动 C 本：抓包识别副本读秒与开场通知，在开场瞬间自动按人物面板键打开并关闭人物页。
    /// 开关/面板键/首按延迟保存在 AppConfig.RealtimeDungeonOpening*。
    /// </summary>
    public interface IDungeonOpeningService
    {
        /// <summary>当前运行状态文案（未启用 / 等待读秒 / 读秒中 / 处理结果等）。</summary>
        string StatusText { get; }

        /// <summary>状态文案变化（可能在抓包线程或工作线程触发，订阅方自行切回 UI 线程）。</summary>
        event Action? StatusChanged;

        /// <summary>只识别画面判断当前界面（人物页 / 主界面 / 无法确认），不发送任何按键或点击。</summary>
        string CheckGameInterface();
    }
}
