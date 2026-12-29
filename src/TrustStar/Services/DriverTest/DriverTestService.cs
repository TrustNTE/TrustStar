using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using TrustStar.Models.DriverTest;
using TrustStar.Models.Ocr;
using TrustStar.Services.Capture;
using TrustStar.Services.Implementations;
using TrustStar.Services.InputGuard;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.DriverTest
{
    /// <summary>
    /// 键鼠驱动测试实现：截图帧统一归一化为 1920×1080 标准帧再识别，坐标一律按 1080P 逻辑坐标书写；
    /// 点击/按键统一走 IForegroundInputGuard，窗口归属、坐标越界、前台保护与注入校验都在那一层完成。
    /// 测试结果统一写入项目日志（前缀【键鼠驱动测试】）：识别内容与动作结果用 INFO，坐标/ROI 细节放 DEBUG，失败用 WARN/ERROR。
    /// </summary>
    public sealed class DriverTestService : IDriverTestService
    {
        private const double TemplateThreshold = 0.85;
        private const string LogTag = "【键鼠驱动测试】";

        private readonly ICaptureEngineService _capture;
        private readonly IRenderContextManager _render;
        private readonly IOcrService _ocr;
        private readonly IForegroundInputGuard _guard;
        private readonly ILogService _log;

        public DriverTestService(ICaptureEngineService capture, IRenderContextManager render, IOcrService ocr,
            IForegroundInputGuard guard, ILogService log)
        {
            _capture = capture;
            _render = render;
            _ocr = ocr;
            _guard = guard;
            _log = log;
        }

        public DriverTestResult ClickLogical(int logicalX, int logicalY)
        {
            if (logicalX < 0 || logicalX >= RenderContextManager.BaseWidth
                || logicalY < 0 || logicalY >= RenderContextManager.BaseHeight)
            {
                string rangeError = $"点击坐标 ({logicalX},{logicalY}) 超出 1920×1080 逻辑坐标范围";
                _log.LogWarning($"{LogTag}{rangeError}");
                return DriverTestResult.Fail(rangeError);
            }

            if (!TryResolveClientPoint(logicalX, logicalY, out IntPtr hwnd, out int clientX, out int clientY, out string error))
            {
                _log.LogWarning($"{LogTag}{error}");
                return DriverTestResult.Fail(error);
            }

            bool ok = _guard.TryClickWindowButton(hwnd, clientX, clientY, "Left", CancellationToken.None);
            _log.LogDebug($"{LogTag}点击测试：逻辑坐标=({logicalX},{logicalY})，客户区=({clientX},{clientY})，视口={_render.CurrentWidth}×{_render.CurrentHeight}，结果={(ok ? "已注入" : "未执行")}");
            if (ok)
            {
                _log.LogInfo($"{LogTag}点击已发，请观察目标有无变化");
                return DriverTestResult.Ok("点击已发，请观察目标有无变化");
            }

            const string clickFail = "点击未发送：窗口尚未就绪、坐标越界或前台保护未通过";
            _log.LogWarning($"{LogTag}{clickFail}");
            return DriverTestResult.Fail(clickFail);
        }

        public async Task<DriverTestResult> OcrAsync(OcrRegion? region, CancellationToken ct = default)
        {
            if (!TryGrabStandardFrame(out Mat? frame, out string frameError) || frame == null)
            {
                _log.LogWarning($"{LogTag}{frameError}");
                return DriverTestResult.Fail(frameError);
            }

            using Mat captured = frame;
            try
            {
                if (!_ocr.IsInitialized)
                {
                    bool warmed = await _ocr.WarmupAsync(ct).ConfigureAwait(false);
                    if (!warmed)
                    {
                        const string modelError = "OCR 模型加载失败，请检查 Assets\\Models\\Ocr_Models";
                        _log.LogWarning($"{LogTag}{modelError}");
                        return DriverTestResult.Fail(modelError);
                    }
                }

                OcrRegion target = region ?? OcrRegion.From(0, 0, captured.Width, captured.Height);
                OcrResult result = _ocr.RecognizeRegion(captured, target);
                _log.LogDebug($"{LogTag}OCR 测试：区域={target}，帧={captured.Width}×{captured.Height}，成功={result.Succeeded}，文本=\"{result.Text}\"，置信度={result.Score:F2}，耗时={result.ElapsedMs}ms，错误={result.ErrorCode}:{result.ErrorMessage}");

                if (!result.Succeeded)
                {
                    string ocrError = $"OCR 识别失败[{result.ErrorCode}]：{result.ErrorMessage}";
                    _log.LogWarning($"{LogTag}{ocrError}");
                    return DriverTestResult.Fail(ocrError);
                }

                if (result.HasText)
                {
                    _log.LogInfo($"{LogTag}OCR 识别内容：“{result.Text}”（置信度 {result.Score:F2}，耗时 {result.ElapsedMs}ms）");
                    return DriverTestResult.Ok($"OCR 识别内容：“{result.Text}”");
                }

                _log.LogInfo($"{LogTag}OCR 识别完成，未识别到文字（耗时 {result.ElapsedMs}ms）");
                return DriverTestResult.Ok("OCR 识别完成，未识别到文字");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogError($"{LogTag}OCR 测试异常：{ex.Message}");
                return DriverTestResult.Fail($"OCR 测试异常：{ex.Message}");
            }
        }

        public async Task<DriverTestResult> TemplateAsync(string templatePath, OcrRegion? roi, DriverTestAction action,
            DriverTestMouseButton button, string? customKeyText, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(templatePath))
            {
                const string noTemplate = "请先点击「导入模板」选择模板图片";
                _log.LogWarning($"{LogTag}{noTemplate}");
                return DriverTestResult.Fail(noTemplate);
            }
            if (!File.Exists(templatePath))
            {
                string missing = $"模板文件不存在：{templatePath}";
                _log.LogWarning($"{LogTag}{missing}");
                return DriverTestResult.Fail(missing);
            }

            ushort virtualKey = 0;
            string keyName = string.Empty;
            if (action == DriverTestAction.Key
                && !DriverTestKeyParser.TryParse(customKeyText, out virtualKey, out keyName, out string keyError))
            {
                _log.LogWarning($"{LogTag}{keyError}");
                return DriverTestResult.Fail(keyError);
            }

            byte[] templateBytes;
            try
            {
                // 读完即关闭文件句柄，方便用户随时替换模板文件
                templateBytes = await File.ReadAllBytesAsync(templatePath, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                string readError = $"读取模板失败：{ex.Message}";
                _log.LogWarning($"{LogTag}{readError}");
                return DriverTestResult.Fail(readError);
            }

            using Mat? templateColor = Cv2.ImDecode(templateBytes, ImreadModes.Color);
            if (templateColor == null || templateColor.Empty())
            {
                string decodeError = $"模板图片无法解码：{Path.GetFileName(templatePath)}";
                _log.LogWarning($"{LogTag}{decodeError}");
                return DriverTestResult.Fail(decodeError);
            }
            using var templateGray = new Mat();
            Cv2.CvtColor(templateColor, templateGray, ColorConversionCodes.BGR2GRAY);

            if (!TryGrabStandardFrame(out Mat? frame, out string frameError) || frame == null)
            {
                _log.LogWarning($"{LogTag}{frameError}");
                return DriverTestResult.Fail(frameError);
            }

            using Mat captured = frame;
            using var frameGray = new Mat();
            Cv2.CvtColor(captured, frameGray, ColorConversionCodes.BGR2GRAY);

            OcrRegion requested = roi ?? OcrRegion.From(0, 0, captured.Width, captured.Height);
            if (!requested.TryIntersect(captured.Width, captured.Height, out OcrRegion searchRegion))
            {
                string roiError = $"ROI 区域无效或完全在画面外：{requested}";
                _log.LogWarning($"{LogTag}{roiError}");
                return DriverTestResult.Fail(roiError);
            }

            if (templateGray.Width > searchRegion.Width || templateGray.Height > searchRegion.Height)
            {
                string sizeError = $"模板尺寸 {templateGray.Width}×{templateGray.Height} 大于 ROI 区域 {searchRegion.Width}×{searchRegion.Height}，无法匹配";
                _log.LogWarning($"{LogTag}{sizeError}");
                return DriverTestResult.Fail(sizeError);
            }

            var searchRect = new Rect(searchRegion.X1, searchRegion.Y1, searchRegion.Width, searchRegion.Height);
            double score;
            Point maxLoc;
            try
            {
                using var roiView = new Mat(frameGray, searchRect);
                using var matchResult = new Mat();
                Cv2.MatchTemplate(roiView, templateGray, matchResult, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(matchResult, out _, out double maxVal, out _, out maxLoc);
                score = double.IsNaN(maxVal) || maxVal < 0 ? 0 : maxVal;
            }
            catch (Exception ex)
            {
                _log.LogError($"{LogTag}模板匹配异常：{ex.Message}");
                return DriverTestResult.Fail($"模板匹配异常：{ex.Message}");
            }

            var matchRect = new Rect(searchRect.X + maxLoc.X, searchRect.Y + maxLoc.Y, templateGray.Width, templateGray.Height);
            int centerX = matchRect.X + matchRect.Width / 2;
            int centerY = matchRect.Y + matchRect.Height / 2;
            bool matched = score >= TemplateThreshold;
            _log.LogDebug($"{LogTag}模板测试：模板={Path.GetFileName(templatePath)}({templateGray.Width}×{templateGray.Height})，ROI={searchRegion}，最高相似度={score:F3}，阈值={TemplateThreshold:F2}，命中={matched}，命中区域=({matchRect.X},{matchRect.Y},{matchRect.Width},{matchRect.Height})，中心=({centerX},{centerY})");

            if (!matched)
            {
                _log.LogInfo($"{LogTag}模板匹配：未命中，最高相似度 {score:F3}（阈值 {TemplateThreshold:F2}）");
                return DriverTestResult.Fail($"未命中模板：最高相似度 {score:F3} < 阈值 {TemplateThreshold:F2}");
            }

            if (action == DriverTestAction.Click)
            {
                if (!TryResolveClientPoint(centerX, centerY, out IntPtr hwnd, out int clientX, out int clientY, out string error))
                {
                    _log.LogWarning($"{LogTag}模板匹配：命中 相似度 {score:F3}，但{error}");
                    return DriverTestResult.Fail($"命中模板（相似度 {score:F3}），但{error}");
                }

                bool isRight = button == DriverTestMouseButton.Right;
                string buttonName = isRight ? "Right" : "Left";
                string buttonLabel = isRight ? "右键" : "左键";
                bool ok = _guard.TryClickWindowButton(hwnd, clientX, clientY, buttonName, CancellationToken.None);
                _log.LogDebug($"{LogTag}模板命中点击：{buttonLabel}，逻辑坐标=({centerX},{centerY})，客户区=({clientX},{clientY})，结果={(ok ? "已注入" : "未执行")}");
                if (ok)
                {
                    _log.LogInfo($"{LogTag}模板匹配：命中 相似度 {score:F3}，{buttonLabel}点击已发，请观察目标有无变化");
                    return DriverTestResult.Ok($"模板匹配：命中 相似度 {score:F3}，{buttonLabel}点击已发");
                }

                string clickFail = $"{buttonLabel}点击未发送（窗口未就绪、坐标越界或前台保护未通过）";
                _log.LogWarning($"{LogTag}模板匹配：命中 相似度 {score:F3}，但{clickFail}");
                return DriverTestResult.Fail($"模板命中（相似度 {score:F3}），但{clickFail}");
            }
            else
            {
                IntPtr hwnd = _capture.GameWindowHandle;
                if (hwnd == IntPtr.Zero)
                {
                    const string noWindow = "游戏窗口未绑定，无法按键";
                    _log.LogWarning($"{LogTag}模板匹配：命中 相似度 {score:F3}，但{noWindow}");
                    return DriverTestResult.Fail($"模板命中（相似度 {score:F3}），但{noWindow}");
                }

                bool ok = _guard.TryPressKey(hwnd, virtualKey, CancellationToken.None);
                _log.LogDebug($"{LogTag}模板命中按键：按键={keyName}(0x{virtualKey:X2})，结果={(ok ? "已注入" : "未执行")}");
                if (ok)
                {
                    _log.LogInfo($"{LogTag}模板匹配：命中 相似度 {score:F3}，已按键 {keyName}，请观察目标有无变化");
                    return DriverTestResult.Ok($"模板匹配：命中 相似度 {score:F3}，已按键 {keyName}");
                }

                string keyFail = $"按键 {keyName} 未发送（窗口未就绪或前台保护未通过）";
                _log.LogWarning($"{LogTag}模板匹配：命中 相似度 {score:F3}，但{keyFail}");
                return DriverTestResult.Fail($"模板命中（相似度 {score:F3}），但{keyFail}");
            }
        }

        /// <summary>抓取一帧并归一化为 1920×1080 标准帧；返回的 Mat 由调用方 Dispose。</summary>
        private bool TryGrabStandardFrame(out Mat? frame, out string error)
        {
            frame = null;
            error = string.Empty;
            if (!_capture.IsRunning)
            {
                error = "截图引擎未启动";
                return false;
            }

            Mat? raw = _capture.CaptureOneFrame();
            if (raw == null || raw.Empty())
            {
                raw?.Dispose();
                error = "截取游戏画面失败：请确认游戏窗口存在且画面可正常抓取";
                return false;
            }

            try
            {
                frame = _render.SyncRenderFrame(raw);
            }
            finally
            {
                raw.Dispose();
            }

            if (frame == null || frame.Empty())
            {
                frame?.Dispose();
                frame = null;
                error = "游戏画面归一化失败";
                return false;
            }
            return true;
        }

        /// <summary>1920×1080 逻辑坐标 → 目标窗口客户区物理坐标（按客户区尺寸同步视口比例）。</summary>
        private bool TryResolveClientPoint(int logicalX, int logicalY, out IntPtr hwnd,
            out int clientX, out int clientY, out string error)
        {
            hwnd = _capture.GameWindowHandle;
            clientX = clientY = 0;
            error = string.Empty;
            if (hwnd == IntPtr.Zero)
            {
                error = "游戏窗口未绑定，请先启动截图引擎并打开游戏";
                return false;
            }

            var area = GameWindowGeometry.GetClientArea(hwnd);
            if (area.IsEmpty)
            {
                error = "游戏窗口无效或已关闭";
                return false;
            }

            _render.UpdateContext(area.Width, area.Height);
            (clientX, clientY) = _render.TranslatePointer(logicalX, logicalY);
            return true;
        }
    }
}