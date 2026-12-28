using TrustStar.Models.SelfRescue;

namespace TrustStar.Services.SelfRescue
{
    /// <summary>
    /// 游戏自救：自动尝试从非主界面状态脱困回到主界面。
    /// 流程：全模板匹配（连续 12 次未找到模板且未进入主界面）→ 按 1 次 ESC 后匹配 ×12 →
    /// 按 2 次 ESC 后匹配 ×12 → 按 P 后匹配（每次等待游戏加载）×12 → 仍失败则保存整窗截图与 OCR 文本，
    /// 杀死游戏窗口、等待 3 秒（异步不阻塞 UI）、调用已封装的启动 WeGame 重新启动游戏；
    /// 最多杀死游戏窗口 2 次，仍未进入主界面则记录「游戏自救失败，程序已停止」并关闭程序。
    /// 其他功能注入本接口后直接调用 <see cref="RescueAsync(CancellationToken)"/> 即可。
    /// </summary>
    public interface ISelfRescueService
    {
        /// <summary>是否正在执行自救流程（同一时间只允许一个自救流程）。</summary>
        bool IsRunning { get; }

        /// <summary>
        /// 执行自救流程（异步，不阻塞 UI）。
        /// 返回 true 表示已进入主界面；返回 false 表示流程被取消、截图引擎未就绪或自救失败
        /// （失败且已杀死游戏窗口 2 次时会在记录日志后关闭程序）。
        /// </summary>
        Task<bool> RescueAsync(CancellationToken ct = default);
    }
}