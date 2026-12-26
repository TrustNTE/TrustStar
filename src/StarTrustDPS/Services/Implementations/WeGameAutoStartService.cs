using System.Diagnostics;
using System.Text;
using OpenCvSharp;
using StarTrustDPS.Models.Ocr;
using StarTrustDPS.Services.Capture;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 「同时启动星痕共鸣」WeGame 阶段：不绑定 WeGame 窗口句柄，只按屏幕坐标换算。
    /// 临时把页面内容窗口调到 1280×720 并置前，OCR 识别右下角「启动」按钮后，
    /// 点击瞬间强制把 WeGame 置顶并置前，再发送 SendInput 物理点击，随后释放置顶并恢复原窗口位置/大小/前台。
    /// </summary>
    public sealed class WeGameAutoStartService : IWeGameAutoStartService
    {
        private const int WeGameRefWidth = 1280;
        private const int WeGameRefHeight = 720;

        // 启动按钮本体（1280×720 基准）：实测整按钮框识别「启动」置信度 1.00，外围大框反而读不出文字
        private static readonly OcrRegion WeGameStartRoi = OcrRegion.From(932, 643, 1191, 692);

        private static readonly TimeSpan WaitWeGameWindowTimeout = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan ClickTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan ClickReactionTimeout = TimeSpan.FromSeconds(2.5);
        private const int PollIntervalMs = 500;
        private const int ClickReactionPollMs = 200;
        private const int MaxClickAttempts = 3;
        private const int PostClickSettleMs = 250;

        private static readonly string[] StartExcludeWords = { "启动中", "正在", "更新", "暂停", "下载", "安装" };

        private readonly ILogService _log;
        private readonly IOcrService _ocr;
        private readonly IInputSimulationService _input;
        private readonly ScreenCapturer _screen = new();
        private int _running;
        private long _lastFrameFailLogMs;

        public WeGameAutoStartService(ILogService log, IOcrService ocr, IInputSimulationService input)
        {
            _log = log;
            _ocr = ocr;
            _input = input;
        }

        public bool IsRunning => Volatile.Read(ref _running) == 1;

        public async Task<bool> ClickStartButtonAsync(CancellationToken ct)
        {
            if (Interlocked.Exchange(ref _running, 1) == 1)
            {
                _log.LogWarning("[自动启动] WeGame 自动点击流程已在运行，跳过重复触发。");
                return false;
            }

            try
            {
                _log.LogDebug($"[自动启动][路径5] WeGame 阶段开始：OCR已就绪={_ocr.IsInitialized}，等待窗口超时={WaitWeGameWindowTimeout.TotalSeconds:0}s，识别超时={ClickTimeout.TotalSeconds:0}s");

                if (!_ocr.IsInitialized)
                {
                    _log.LogInfo("[自动启动] 正在加载 OCR 模型…");
                    bool warmed = await _ocr.WarmupAsync(ct).ConfigureAwait(false);
                    if (!warmed)
                    {
                        _log.LogWarning("[自动启动] OCR 模型加载失败，无法自动点击，请检查 Assets\\Models\\Ocr_Models。");
                        return false;
                    }
                    _log.LogDebug("[自动启动] WeGame 阶段 OCR 模型加载完成。");
                }

                _log.LogDebug("[自动启动] 等待 WeGame 窗口…");
                IntPtr top = IntPtr.Zero, content = IntPtr.Zero;
                DateTime waitDeadline = DateTime.UtcNow + WaitWeGameWindowTimeout;
                int waitTries = 0;
                while (DateTime.UtcNow < waitDeadline)
                {
                    ct.ThrowIfCancellationRequested();
                    waitTries++;
                    if (WeGameWindowLocator.TryFindWeGameWindows(out top, out content)) break;

                    // 最小化到任务栏/隐藏到托盘时内容子窗口可能暂时枚举不到：先按顶层 CefTopWindow 恢复显示，再等内容窗口出现
                    if (WeGameWindowLocator.TryFindWeGameTopWindow(out IntPtr topOnly)
                        && WeGameWindowLocator.RestoreWindowVisibility(topOnly))
                    {
                        if (waitTries == 1 || waitTries % 10 == 0)
                            _log.LogDebug($"[自动启动] 检测到 WeGame 顶窗 0x{topOnly.ToInt64():X}（最小化/托盘隐藏），已恢复显示并等待页面内容窗口（第 {waitTries} 次尝试）…");
                    }
                    else if (waitTries == 1 || waitTries % 10 == 0)
                    {
                        _log.LogDebug($"[自动启动] 尚未找到 WeGame 页面窗口（第 {waitTries} 次尝试）…");
                    }
                    await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                }

                if (content == IntPtr.Zero)
                {
                    _log.LogWarning($"[自动启动] 等待 WeGame 窗口超时（{WaitWeGameWindowTimeout.TotalSeconds:0} 秒），未找到 WeGame 启动页。");
                    return false;
                }

                var contentInit = WeGameWindowLocator.GetClientArea(content);
                double dpiInit = WeGameWindowLocator.GetDpiScale(top);
                _log.LogDebug($"[自动启动] 已找到 WeGame 窗口：top=0x{top.ToInt64():X} class=CefTopWindow，content=0x{content.ToInt64():X}，内容区=({contentInit.Left},{contentInit.Top},{contentInit.Width}×{contentInit.Height})，DPI={dpiInit:0.##}x，前台=0x{WeGameWindowLocator.GetForegroundWindowHandle().ToInt64():X}");

                var snapshot = WeGameWindowLocator.CapturePlacement(top);
                _log.LogDebug($"[自动启动] WeGame 原窗口状态：Visible={snapshot.WasVisible} TopMost={snapshot.WasTopMost} ShowCmd={snapshot.Placement.ShowCmd} 原前台=0x{snapshot.PreviousForeground.ToInt64():X}");
                try
                {
                    bool front = WeGameWindowLocator.BringToFrontForCapture(top);
                    _log.LogDebug($"[自动启动] WeGame 唤出并置前：成功={front}，当前前台=0x{WeGameWindowLocator.GetForegroundWindowHandle().ToInt64():X}");
                    await Task.Delay(400, ct).ConfigureAwait(false);

                    // 从托盘/最小化唤出后子窗口可能重建，重新定位一次
                    if (!WeGameWindowLocator.TryFindWeGameWindows(out top, out content))
                    {
                        _log.LogWarning("[自动启动] 唤醒后未找到 WeGame 页面内容窗口，无法 OCR。");
                        return false;
                    }

                    double dpiScale = WeGameWindowLocator.GetDpiScale(top);
                    int targetWidth = (int)Math.Round(WeGameRefWidth * dpiScale);
                    int targetHeight = (int)Math.Round(WeGameRefHeight * dpiScale);
                    bool resized = WeGameWindowLocator.TryResizeContent(top, content, targetWidth, targetHeight);
                    var contentRect = WeGameWindowLocator.GetClientArea(content);
                    if (resized)
                    {
                        _log.LogDebug($"[自动启动] WeGame 内容窗口已调整为 {WeGameRefWidth}×{WeGameRefHeight}（物理 {contentRect.Width}×{contentRect.Height}，DPI {dpiScale:0.##}x）");
                    }
                    else
                    {
                        _log.LogWarning($"[自动启动] WeGame 窗口未能调到 {WeGameRefWidth}×{WeGameRefHeight}（当前 {contentRect.Width}×{contentRect.Height}），按当前尺寸比例换算 OCR 区域。");
                    }
                    _log.LogDebug($"[自动启动] WeGame 内容窗口当前矩形=({contentRect.Left},{contentRect.Top},{contentRect.Width}×{contentRect.Height})，OCR 基准 ROI=({WeGameStartRoi.X1},{WeGameStartRoi.Y1},{WeGameStartRoi.X2},{WeGameStartRoi.Y2})");
                    await Task.Delay(300, ct).ConfigureAwait(false);

                    DateTime clickDeadline = DateTime.UtcNow + ClickTimeout;
                    string lastNormalized = string.Empty;
                    int loggedTexts = 0;
                    int ocrLoops = 0;
                    int clickAttempts = 0;
                    while (DateTime.UtcNow < clickDeadline)
                    {
                        ct.ThrowIfCancellationRequested();
                        ocrLoops++;

                        if (!WeGameWindowLocator.IsAlive(top) || !WeGameWindowLocator.IsAlive(content))
                        {
                            if (!WeGameWindowLocator.TryFindWeGameWindows(out top, out content))
                            {
                                _log.LogWarning("[自动启动] WeGame 窗口已关闭，停止自动点击。");
                                break;
                            }
                            _log.LogDebug($"[自动启动] WeGame 子窗口重建，重新定位：top=0x{top.ToInt64():X} content=0x{content.ToInt64():X}");
                        }

                        contentRect = WeGameWindowLocator.GetClientArea(content);
                        if (contentRect.IsEmpty)
                        {
                            _log.LogDebug($"[自动启动] WeGame 内容区为空，等待下一轮（第 {ocrLoops} 次）");
                            await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                            continue;
                        }

                        using Mat? frame = _screen.Capture(content, "Screen");
                        if (frame == null || frame.Empty())
                        {
                            long now = Environment.TickCount64;
                            if (now - _lastFrameFailLogMs >= 3000)
                            {
                                _lastFrameFailLogMs = now;
                                _log.LogDebug($"[自动启动] WeGame 屏幕区域截图为空（可能被遮挡或窗口最小化），第 {ocrLoops} 次重试…");
                            }
                            await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                            continue;
                        }

                        double scaleX = frame.Width / (double)WeGameRefWidth;
                        double scaleY = frame.Height / (double)WeGameRefHeight;
                        OcrRegion roi = ScaleRoi(WeGameStartRoi, scaleX, scaleY, frame.Width, frame.Height);
                        OcrResult result = _ocr.RecognizeRegion(frame, roi);
                        string normalized = Normalize(result.Text);

                        if (normalized.Length > 0 && normalized != lastNormalized && loggedTexts < 12)
                        {
                            loggedTexts++;
                            _log.LogDebug($"[自动启动] WeGame OCR：\"{result.Text}\"（{result.Score:F2}）");
                        }
                        if (normalized != lastNormalized || ocrLoops == 1)
                            _log.LogDebug($"[自动启动] WeGame OCR 第 {ocrLoops} 次：帧 {frame.Width}×{frame.Height}，ROI=({roi.X1},{roi.Y1},{roi.X2},{roi.Y2})，文本=\"{result.Text}\"，置信度={result.Score:F2}");
                        lastNormalized = normalized;

                        if (IsWeGameStartText(normalized))
                        {
                            // 点击坐标取 OCR 实际识别区域中心，再按帧→客户区→屏幕换算
                            OcrRegion actual = result.ActualRegion.IsEmpty ? roi : result.ActualRegion;
                            int frameCenterX = (actual.X1 + actual.X2) / 2;
                            int frameCenterY = (actual.Y1 + actual.Y2) / 2;
                            int screenX = contentRect.Left + (int)Math.Round(frameCenterX * contentRect.Width / (double)frame.Width);
                            int screenY = contentRect.Top + (int)Math.Round(frameCenterY * contentRect.Height / (double)frame.Height);
                            _log.LogDebug($"[自动启动] WeGame OCR 命中：文本=\"{result.Text}\" 置信度={result.Score:F2} 实际区域=({actual.X1},{actual.Y1},{actual.X2},{actual.Y2}) 帧中心=({frameCenterX},{frameCenterY}) 帧={frame.Width}×{frame.Height} 客户区=({contentRect.Left},{contentRect.Top},{contentRect.Width}×{contentRect.Height}) → 屏幕坐标=({screenX},{screenY})");

                            clickAttempts++;
                            // 点击瞬间强制置顶并屏蔽物理鼠标输入（防止用户移动鼠标把光标抢走），点击后等待 WeGame 页面响应再还原窗口
                            bool clickSent = TryClickStartButtonSafely(top, screenX, screenY, out string clickDetail);
                            if (!clickSent)
                            {
                                _log.LogWarning($"[自动启动] 第 {clickAttempts} 次点击未发送：{clickDetail}");
                                if (clickAttempts >= MaxClickAttempts)
                                {
                                    _log.LogWarning($"[自动启动] WeGame「启动」点击连续 {clickAttempts} 次未通过点击前校验，请手动点击启动。");
                                    return false;
                                }
                                await Task.Delay(PostClickSettleMs, ct).ConfigureAwait(false);
                                continue;
                            }

                            _log.LogInfo($"[自动启动] 识别到 WeGame「{result.Text}」，已物理点击启动按钮（屏幕 {screenX},{screenY}，第 {clickAttempts} 次尝试）。");
                            _log.LogDebug($"[自动启动] WeGame「启动」第 {clickAttempts} 次物理点击详情：{clickDetail}");

                            var reaction = await WaitForStartReactionAsync(top, content, ct).ConfigureAwait(false);
                            bool reacted = reaction.Reacted;
                            string reactionDetail = reaction.Detail;
                            if (reacted)
                            {
                                _log.LogDebug($"[自动启动] WeGame「启动」点击已生效：{reactionDetail}；等待 {PostClickSettleMs}ms 后释放置顶并还原 WeGame 窗口。");
                                await Task.Delay(PostClickSettleMs, ct).ConfigureAwait(false);
                                return true;
                            }

                            _log.LogWarning($"[自动启动] 第 {clickAttempts} 次物理点击后未观察到 WeGame 响应：{reactionDetail}");
                            if (clickAttempts >= MaxClickAttempts)
                            {
                                _log.LogWarning($"[自动启动] 已对 WeGame「启动」发送 {clickAttempts} 次物理点击但页面仍显示「启动」，请手动点击启动。");
                                return false;
                            }

                            _log.LogDebug($"[自动启动] 准备重新 OCR 并重试 WeGame「启动」物理点击（第 {clickAttempts + 1}/{MaxClickAttempts} 次）");
                            lastNormalized = string.Empty;
                            await Task.Delay(PostClickSettleMs, ct).ConfigureAwait(false);
                            continue;
                        }

                        await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                    }

                    string suffix = lastNormalized.Length > 0 ? $"（最后 OCR：\"{lastNormalized}\"）" : string.Empty;
                    _log.LogWarning($"[自动启动] 在 {ClickTimeout.TotalSeconds:0} 秒内未识别到 WeGame「启动」按钮{suffix}，请手动点击启动。");
                    return false;
                }
                finally
                {
                    try
                    {
                        WeGameWindowLocator.RestoreAfterCapture(top, snapshot);
                        if (top != IntPtr.Zero)
                        {
                            _log.LogDebug($"[自动启动] 已释放 WeGame 置顶并还原窗口：Visible={WeGameWindowLocator.IsVisible(top)} TopMost={WeGameWindowLocator.IsTopMost(top)} 当前前台=0x{WeGameWindowLocator.GetForegroundWindowHandle().ToInt64():X}（原前台=0x{snapshot.PreviousForeground.ToInt64():X}）");
                        }
                    }
                    catch (Exception ex)
                    {
                        _log.LogDebug($"[自动启动] 还原 WeGame 窗口异常（忽略）：{ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _log.LogInfo("[自动启动] 已取消自动启动。");
                return false;
            }
            catch (Exception ex)
            {
                _log.LogError($"[自动启动] WeGame 阶段异常：{ex.Message}");
                return false;
            }
            finally
            {
                try { _screen.Release(); } catch { }
                Volatile.Write(ref _running, 0);
            }
        }

        /// <summary>
        /// 在屏蔽用户真实物理鼠标键盘输入的瞬间发送物理点击：先把 WeGame 强行置顶置前，
        /// 校验屏幕落点最上层确实是 WeGame，点击结束后把光标恢复原位再解除屏蔽。
        /// 整个屏蔽区间不跨线程/不 await，保证同一线程完成 BlockInput(false)。
        /// </summary>
        private bool TryClickStartButtonSafely(IntPtr top, int screenX, int screenY, out string detail)
        {
            detail = string.Empty;
            IntPtr fgBefore = WeGameWindowLocator.GetForegroundWindowHandle();
            bool forced = WeGameWindowLocator.ForceTopMostForeground(top);
            if (!forced || WeGameWindowLocator.GetForegroundWindowHandle() != top)
            {
                Thread.Sleep(80);
                forced = WeGameWindowLocator.ForceTopMostForeground(top);
            }

            bool pointOnWeGame = WeGameWindowLocator.IsPointOnWindow(top, screenX, screenY);
            if (!pointOnWeGame)
            {
                Thread.Sleep(120);
                forced = WeGameWindowLocator.ForceTopMostForeground(top);
                Thread.Sleep(80);
                pointOnWeGame = WeGameWindowLocator.IsPointOnWindow(top, screenX, screenY);
            }

            string hitDesc = WeGameWindowLocator.DescribeWindowAtPoint(screenX, screenY);
            if (!pointOnWeGame)
            {
                detail = $"点击前校验失败：({screenX},{screenY}) 最上层窗口不是 WeGame（{hitDesc}），原前台=0x{fgBefore.ToInt64():X}，强制置前={forced}，当前前台=0x{WeGameWindowLocator.GetForegroundWindowHandle().ToInt64():X}";
                return false;
            }

            bool hasCursor = WeGameWindowLocator.GetCursorPosition(out int oldX, out int oldY);
            bool blocked = WeGameWindowLocator.BlockUserInput(true);
            bool cursorRestored = false;
            try
            {
                // 物理点击（SendInput 绝对移动 + 左键按下/抬起）；屏蔽期间用户的真实鼠标移动/点击不会生效
                _input.ClickScreen(screenX, screenY);
                // 保持光标停在按钮上多等一会儿，确保 WeGame/CEF 先收到并处理抬起消息
                Thread.Sleep(35);
            }
            finally
            {
                if (hasCursor) cursorRestored = WeGameWindowLocator.SetCursorPosition(oldX, oldY);
                if (blocked) WeGameWindowLocator.BlockUserInput(false);
            }

            IntPtr fgAfter = WeGameWindowLocator.GetForegroundWindowHandle();
            detail = $"强制置前={forced}，落点最上层命中=WeGame（{hitDesc}），屏蔽用户输入={(blocked ? "成功" : "失败")}，光标原位置=({oldX},{oldY})，光标已恢复={cursorRestored}，TopMost={WeGameWindowLocator.IsTopMost(top)}，点击前前台=0x{fgBefore.ToInt64():X}，点击后前台=0x{fgAfter.ToInt64():X}";
            return true;
        }

        /// <summary>点击后等待 WeGame 页面响应（「启动」按钮文字变化/消失，或游戏进程/窗口出现）。</summary>
        private async Task<(bool Reacted, string Detail)> WaitForStartReactionAsync(IntPtr top, IntPtr content, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow + ClickReactionTimeout;
            int emptyReads = 0;
            string lastText = string.Empty;

            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();

                if (IsGameLaunching())
                {
                    return (true, "检测到《星痕共鸣》游戏进程/窗口已出现");
                }

                if (!WeGameWindowLocator.IsAlive(top) || !WeGameWindowLocator.IsAlive(content))
                {
                    return (true, "WeGame 窗口已关闭或页面已切换");
                }

                var contentRect = WeGameWindowLocator.GetClientArea(content);
                if (!contentRect.IsEmpty)
                {
                    using Mat? frame = _screen.Capture(content, "Screen");
                    if (frame != null && !frame.Empty())
                    {
                        double scaleX = frame.Width / (double)WeGameRefWidth;
                        double scaleY = frame.Height / (double)WeGameRefHeight;
                        OcrRegion roi = ScaleRoi(WeGameStartRoi, scaleX, scaleY, frame.Width, frame.Height);
                        OcrResult result = _ocr.RecognizeRegion(frame, roi);
                        string text = Normalize(result.Text);
                        lastText = text;

                        if (text.Length > 0 && !IsWeGameStartText(text))
                        {
                            return (true, $"WeGame 页面 OCR 变为 \"{result.Text}\"（{result.Score:F2}），「启动」按钮已响应点击");
                        }
                        if (text.Length == 0)
                        {
                            emptyReads++;
                            if (emptyReads >= 2)
                            {
                                return (true, "WeGame 页面连续 2 次 OCR 未再识别到「启动」按钮，判定点击已响应");
                            }
                        }
                        else
                        {
                            emptyReads = 0;
                        }
                    }
                }

                await Task.Delay(ClickReactionPollMs, ct).ConfigureAwait(false);
            }

            string detail = lastText.Length > 0
                ? $"等待 {ClickReactionTimeout.TotalSeconds:F1}s 后 WeGame 页面仍显示「{lastText}」"
                : $"等待 {ClickReactionTimeout.TotalSeconds:F1}s 后 WeGame 页面仍未出现响应";
            return (false, detail);
        }

        private static bool IsGameLaunching()
        {
            try
            {
                if (GameWindowFinder.FindGameWindow() != IntPtr.Zero) return true;
                foreach (var process in Process.GetProcessesByName("Star"))
                {
                    using (process)
                    {
                        if (!process.HasExited) return true;
                    }
                }
            }
            catch
            {
                // 查询进程失败不影响 OCR 响应判定
            }
            return false;
        }

        private static OcrRegion ScaleRoi(OcrRegion reference, double scaleX, double scaleY, int frameWidth, int frameHeight)
        {
            int x1 = (int)Math.Round(reference.X1 * scaleX);
            int y1 = (int)Math.Round(reference.Y1 * scaleY);
            int x2 = (int)Math.Round(reference.X2 * scaleX);
            int y2 = (int)Math.Round(reference.Y2 * scaleY);
            x1 = Math.Clamp(x1, 0, Math.Max(0, frameWidth - 1));
            y1 = Math.Clamp(y1, 0, Math.Max(0, frameHeight - 1));
            x2 = Math.Clamp(x2, x1 + 1, frameWidth);
            y2 = Math.Clamp(y2, y1 + 1, frameHeight);
            return OcrRegion.From(x1, y1, x2, y2);
        }

        private static string Normalize(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (!char.IsWhiteSpace(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        private static bool IsWeGameStartText(string normalized)
        {
            if (normalized.Length == 0 || !normalized.Contains("启动")) return false;
            foreach (string word in StartExcludeWords)
            {
                if (normalized.Contains(word)) return false;
            }
            return true;
        }
    }
}