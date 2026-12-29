using System.Threading;
using System.Threading.Tasks;
using TrustStar.Models.DriverTest;
using TrustStar.Models.Ocr;

namespace TrustStar.Services.DriverTest
{
    /// <summary>启动页「键鼠驱动测试」业务：点击测试 / OCR 测试 / 模板测试，统一走截图引擎与前台输入保护。</summary>
    public interface IDriverTestService
    {
        /// <summary>按 1920×1080 逻辑坐标向游戏窗口发送一次鼠标左键点击。</summary>
        DriverTestResult ClickLogical(int logicalX, int logicalY);

        /// <summary>截取当前画面并对指定 1920×1080 逻辑区域做 OCR；region 为 null 时整屏识别。</summary>
        Task<DriverTestResult> OcrAsync(OcrRegion? region, CancellationToken ct = default);

        /// <summary>截取当前画面在 ROI 内匹配模板，命中后按动作执行左/右键点击或按键；roi 为 null 时整屏搜索。</summary>
        Task<DriverTestResult> TemplateAsync(string templatePath, OcrRegion? roi, DriverTestAction action,
            DriverTestMouseButton button, string? customKeyText, CancellationToken ct = default);
    }
}