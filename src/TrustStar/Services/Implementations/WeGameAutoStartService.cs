using System.Diagnostics;
using System.Text;
using OpenCvSharp;
using TrustStar.Models.Ocr;
using TrustStar.Services.Capture;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 「同时启动星痕共鸣」WeGame 阶段：不绑定 WeGame 窗口句柄，只按屏幕坐标换算。
    /// 唤醒 WeGame 并临时置顶到前台，等待登录与《星痕共鸣》启动页稳定后 OCR 识别右下角「启动」按钮；
    /// 点击瞬间强制把实际承载该按钮的 WeGame 窗口置顶并置前，再发送 SendInput 物理点击，随后释放置顶并还原窗口状态。
    /// </summary>
    public sealed class WeGameAutoStartService : IWeGameAutoStartService
    {
        private const int WeGameRefWidth = 1280;
        private const int WeGameRefHeight = 720;

        // 启动按钮本体（1280×720 基准）：实测整按钮框识别「启动」置信度 1.00，外围大框反而读不出文字
        private static readonly OcrRegion WeGameStartRoi = OcrRegion.From(932, 643, 1191, 692);

        private static readonly TimeSpan WaitWeGameWindowTimeout = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan LaunchPageReadyTimeout = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan ClickReactionTimeout = TimeSpan.FromSeconds(2.5);
        // 唤醒/切换目标后先等待页面过渡，避免 WeGame 还没登录完成或还停留在旧页面就误点
        private static readonly TimeSpan PageSwitchGrace = TimeSpan.FromSeconds(4);
        private const int RequiredStableStartHits = 2;
        private const int ReadyStableIntervalMs = 300;
        private const int PollIntervalMs = 500;
        private const int ClickReactionPollMs = 200;
        private const int MaxClickAttempts = 3;
        private const int MaxTargetRedirects = 5;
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
                _log.LogDebug("[自动启动] WeGame 阶段开始");
                _log.LogDebug($"[自动启动] WeGame 阶段参数：OCR已就绪={_ocr.IsInitialized}，等待窗口超时={WaitWeGameWindowTimeout.TotalSeconds:0}s，等待启动页超时={LaunchPageReadyTimeout.TotalSeconds:0}s");

                if (!_ocr.IsInitialized)
                {
                    _log.LogDebug("[自动启动] 正在加载 OCR 模型…");
                    bool warmed = await _ocr.WarmupAsync(ct).ConfigureAwait(false);
                    if (!warmed)
                    {
                        _log.LogWarning("[自动启动] OCR 模型加载失败，无法自动点击，请检查 Assets\\Models\\Ocr_Models。");
                        return false;
                    }
                    _log.LogDebug("[自动启动] WeGame 阶段 OCR 模型加载完成。");
                }

                _log.LogDebug("[自动启动] 正在查找 WeGame 窗口…");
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

                if (content == IntPtr.Zero || top == IntPtr.Zero)
                {
                    _log.LogWarning($"[自动启动] 等待 WeGame 窗口超时（{WaitWeGameWindowTimeout.TotalSeconds:0} 秒），未找到 WeGame 启动页。");
                    return false;
                }

                var contentInit = WeGameWindowLocator.GetClientArea(content);
                double dpiInit = WeGameWindowLocator.GetDpiScale(top);
                _log.LogDebug("[自动启动] 已找到 WeGame 窗口");
                _log.LogDebug($"[自动启动] WeGame 窗口详情：top=0x{top.ToInt64():X} class=CefTopWindow，content=0x{content.ToInt64():X}，内容区=({contentInit.Left},{contentInit.Top},{contentInit.Width}×{contentInit.Height})，DPI={dpiInit:0.##}x，前台=0x{WeGameWindowLocator.GetForegroundWindowHandle().ToInt64():X}");

                var tracked = new Dictionary<IntPtr, WeGameWindowLocator.PlacementSnapshot>();
                IntPtr restoreForegroundTarget = IntPtr.Zero;

                WeGameWindowLocator.PlacementSnapshot TrackWindow(IntPtr hwnd)
                {
                    if (!tracked.TryGetValue(hwnd, out var snap))
                    {
                        snap = WeGameWindowLocator.CapturePlacement(hwnd);
                        tracked[hwnd] = snap;
                        if (tracked.Count == 1) restoreForegroundTarget = snap.PreviousForeground;
                    }
                    return snap;
                }

                DateTime targetWakeUtc = DateTime.UtcNow;
                string lastNormalized = string.Empty;
                string stableNorm = string.Empty;
                DateTime lastReadyUtc = DateTime.MinValue;
                int readyHits = 0;
                int ocrLoops = 0;
                int clickAttempts = 0;
                int targetRedirects = 0;
                bool resizeAttempted = false;

                void ResetReady(bool resetResize)
                {
                    readyHits = 0;
                    stableNorm = string.Empty;
                    if (resetResize) resizeAttempted = false;
                }

                void SwitchTarget(IntPtr newTop, IntPtr newContent, string reason)
                {
                    if (newTop == IntPtr.Zero) return;
                    if (newContent == IntPtr.Zero) newContent = WeGameWindowLocator.FindContentWindow(newTop);
                    if (newTop == top && newContent == content) return;

                    if (top != IntPtr.Zero && (!tracked.TryGetValue(top, out var oldSnap) || !oldSnap.WasTopMost))
                        WeGameWindowLocator.ReleaseTopMost(top);

                    top = newTop;
                    content = newContent;
                    TrackWindow(top);
                    targetWakeUtc = DateTime.UtcNow;
                    lastNormalized = string.Empty;
                    ResetReady(resetResize: true);
                    bool forced = WeGameWindowLocator.BringToFrontForCapture(top);
                    var rect = WeGameWindowLocator.GetClientArea(content);
                    _log.LogDebug($"[自动启动] {reason}：已切换 WeGame 窗口目标");
                    _log.LogDebug($"[自动启动] 切换目标详情：top=0x{top.ToInt64():X} content=0x{content.ToInt64():X} 内容区=({rect.Left},{rect.Top},{rect.Width}×{rect.Height}) 置前={forced}");
                }

                try
                {
                    var firstSnap = TrackWindow(top);
                    _log.LogDebug($"[自动启动] WeGame 原窗口状态：Visible={firstSnap.WasVisible} TopMost={firstSnap.WasTopMost} ShowCmd={firstSnap.Placement.ShowCmd} 原前台=0x{firstSnap.PreviousForeground.ToInt64():X}");

                    bool front = WeGameWindowLocator.BringToFrontForCapture(top);
                    if (front) _log.LogInfo("[自动启动] WeGame 唤醒并置前成功");
                    else _log.LogWarning("[自动启动] WeGame 唤醒并置前失败");
                    _log.LogDebug($"[自动启动] WeGame 置前详情：当前前台=0x{WeGameWindowLocator.GetForegroundWindowHandle().ToInt64():X}");
                    await Task.Delay(400, ct).ConfigureAwait(false);

                    // 从托盘/最小化唤出或刚切到启动页时，实际处于前台的可能是另一个 CefTopWindow，需要重新选择目标
                    if (WeGameWindowLocator.TryFindWeGameWindows(out IntPtr activeTop, out IntPtr activeContent))
                    {
                        if (activeTop != top || activeContent != content)
                        {
                            SwitchTarget(activeTop, activeContent, "唤醒后实际 WeGame 窗口变化");
                            await Task.Delay(250, ct).ConfigureAwait(false);
                        }
                    }
                    else if (!WeGameWindowLocator.IsAlive(top) || !WeGameWindowLocator.IsAlive(content))
                    {
                        _log.LogWarning("[自动启动] 唤醒后未找到 WeGame 页面内容窗口，无法 OCR。");
                        return false;
                    }

                    _log.LogDebug("[自动启动] 已唤醒 WeGame，等待登录并切换到《星痕共鸣》启动页…");

                    DateTime clickDeadline = DateTime.UtcNow + LaunchPageReadyTimeout;
                    while (DateTime.UtcNow < clickDeadline)
                    {
                        ct.ThrowIfCancellationRequested();
                        ocrLoops++;

                        // WeGame 登录完成/页面切换时可能重建内容子窗口，或出现新的 CefTopWindow 盖住旧窗口：
                        // 每轮都确认当前目标仍是屏幕中心真正可见的 WeGame 窗口，不是就重新定位。
                        bool targetNeedsRelocate = !WeGameWindowLocator.IsAlive(top) || !WeGameWindowLocator.IsAlive(content);
                        if (!targetNeedsRelocate)
                        {
                            var probeRect = WeGameWindowLocator.GetClientArea(content);
                            if (probeRect.IsEmpty)
                            {
                                targetNeedsRelocate = true;
                            }
                            else
                            {
                                int centerX = probeRect.Left + probeRect.Width / 2;
                                int centerY = probeRect.Top + probeRect.Height / 2;
                                if (!WeGameWindowLocator.IsPointOnWindow(top, centerX, centerY))
                                    targetNeedsRelocate = true;
                            }
                        }

                        if (targetNeedsRelocate)
                        {
                            if (!WeGameWindowLocator.TryFindWeGameWindows(out IntPtr newTop, out IntPtr newContent))
                            {
                                if (!WeGameWindowLocator.IsAlive(top) && !WeGameWindowLocator.IsAlive(content))
                                {
                                    _log.LogWarning("[自动启动] WeGame 窗口已关闭，停止自动点击。");
                                    break;
                                }
                                await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                                continue;
                            }

                            if (newTop != top || newContent != content)
                            {
                                SwitchTarget(newTop, newContent, "WeGame 窗口已重建或切换");
                                await Task.Delay(250, ct).ConfigureAwait(false);
                                continue;
                            }

                            // 同一目标被其他程序挡住：重新置顶后继续 OCR
                            WeGameWindowLocator.BringToFrontForCapture(top);
                            ResetReady(resetResize: false);
                            await Task.Delay(150, ct).ConfigureAwait(false);
                            continue;
                        }

                        var contentRect = WeGameWindowLocator.GetClientArea(content);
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
                            if (now - _lastFrameFailLogMs >= 5000)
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

                        if (normalized != lastNormalized || ocrLoops == 1)
                            _log.LogDebug($"[自动启动] WeGame OCR 第 {ocrLoops} 次：帧 {frame.Width}×{frame.Height}，ROI=({roi.X1},{roi.Y1},{roi.X2},{roi.Y2})，文本=\"{result.Text}\"，置信度={result.Score:F2}");
                        lastNormalized = normalized;

                        if (!IsWeGameStartText(normalized))
                        {
                            // 登录页、更新页、其他页面或过渡动画：继续等待真正进入星痕共鸣启动页
                            ResetReady(resetResize: false);
                            await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                            continue;
                        }

                        DateTime nowUtc = DateTime.UtcNow;
                        TimeSpan sinceWake = nowUtc - targetWakeUtc;
                        if (sinceWake < PageSwitchGrace)
                        {
                            ResetReady(resetResize: false);
                            if (ocrLoops == 1 || ocrLoops % 4 == 0)
                                _log.LogDebug($"[自动启动] WeGame 启动页过渡等待中（{sinceWake.TotalSeconds:F1}/{PageSwitchGrace.TotalSeconds:F1}s），暂不点击。");
                            await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                            continue;
                        }

                        // 连续稳定识别「启动」后才点击，避免页面切换或登录弹窗过渡期误点导致游戏黑屏
                        if (normalized == stableNorm && (nowUtc - lastReadyUtc).TotalMilliseconds >= ReadyStableIntervalMs)
                            readyHits++;
                        else
                        {
                            readyHits = 1;
                            stableNorm = normalized;
                        }
                        lastReadyUtc = nowUtc;
                        if (readyHits < RequiredStableStartHits)
                        {
                            _log.LogDebug($"[自动启动] WeGame「启动」按钮稳定确认中（{readyHits}/{RequiredStableStartHits}）：\"{result.Text}\"");
                            await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                            continue;
                        }

                        // 页面稳定后再调整到基准尺寸，并重新截帧/识别一次，避免在登录阶段改窗口大小干扰登录流程
                        if (!resizeAttempted)
                        {
                            resizeAttempted = true;
                            double dpiScale = WeGameWindowLocator.GetDpiScale(top);
                            int targetWidth = (int)Math.Round(WeGameRefWidth * dpiScale);
                            int targetHeight = (int)Math.Round(WeGameRefHeight * dpiScale);
                            bool resized = WeGameWindowLocator.TryResizeContent(top, content, targetWidth, targetHeight);
                            if (resized)
                            {
                                var resizedRect = WeGameWindowLocator.GetClientArea(content);
                                _log.LogDebug("[自动启动] WeGame 启动页已就绪，内容窗口已调整");
                                _log.LogDebug($"[自动启动] WeGame 内容窗口调整详情：{WeGameRefWidth}×{WeGameRefHeight}（物理 {resizedRect.Width}×{resizedRect.Height}，DPI {dpiScale:0.##}x）");
                                ResetReady(resetResize: false);
                                lastNormalized = string.Empty;
                                await Task.Delay(350, ct).ConfigureAwait(false);
                                continue;
                            }

                            var keepRect = WeGameWindowLocator.GetClientArea(content);
                            _log.LogDebug("[自动启动] WeGame 启动页已就绪，窗口保持当前大小");
                            _log.LogDebug($"[自动启动] WeGame 当前内容区 {keepRect.Width}×{keepRect.Height}，按当前尺寸比例换算 OCR 区域。");
                        }

                        // 点击坐标取 OCR 实际识别区域中心，再按帧→客户区→屏幕换算
                        OcrRegion actual = result.ActualRegion.IsEmpty ? roi : result.ActualRegion;
                        int frameCenterX = (actual.X1 + actual.X2) / 2;
                        int frameCenterY = (actual.Y1 + actual.Y2) / 2;
                        int screenX = contentRect.Left + (int)Math.Round(frameCenterX * contentRect.Width / (double)frame.Width);
                        int screenY = contentRect.Top + (int)Math.Round(frameCenterY * contentRect.Height / (double)frame.Height);
                        _log.LogDebug($"[自动启动] WeGame OCR 命中：文本=\"{result.Text}\" 置信度={result.Score:F2} → 屏幕坐标=({screenX},{screenY})");
                        _log.LogDebug($"[自动启动] WeGame OCR 定位详情：实际区域=({actual.X1},{actual.Y1},{actual.X2},{actual.Y2}) 帧中心=({frameCenterX},{frameCenterY}) 帧={frame.Width}×{frame.Height} 客户区=({contentRect.Left},{contentRect.Top},{contentRect.Width}×{contentRect.Height})");

                        // 点击瞬间强制置顶并屏蔽物理鼠标输入（防止用户移动鼠标把光标抢走），点击后等待 WeGame 页面响应再还原窗口
                        bool clickSent = TryClickStartButtonSafely(top, screenX, screenY, out string clickDetail);
                        if (!clickSent)
                        {
                            // 多 CefTopWindow 同时存在时，落点可能属于另一个 WeGame 窗口：切换目标重试，不消耗点击次数
                            if (targetRedirects < MaxTargetRedirects
                                && WeGameWindowLocator.TryGetWeGameRootAtPoint(screenX, screenY, out IntPtr hitRoot, out IntPtr hitContent)
                                && hitRoot != top)
                            {
                                targetRedirects++;
                                SwitchTarget(hitRoot, hitContent, "点击落点属于另一个 WeGame 窗口");
                                await Task.Delay(250, ct).ConfigureAwait(false);
                                continue;
                            }

                            clickAttempts++;
                            _log.LogWarning($"[自动启动] WeGame「启动」第 {clickAttempts} 次点击未发送（未通过点击前校验）。");
                            _log.LogDebug($"[自动启动] WeGame「启动」点击未发送详情：{clickDetail}");
                            if (clickAttempts >= MaxClickAttempts)
                            {
                                _log.LogWarning($"[自动启动] WeGame「启动」点击连续 {clickAttempts} 次未通过点击前校验，请手动点击启动。");
                                return false;
                            }
                            ResetReady(resetResize: false);
                            await Task.Delay(PostClickSettleMs, ct).ConfigureAwait(false);
                            continue;
                        }

                        clickAttempts++;
                        _log.LogInfo($"[自动启动] 已物理点击 WeGame「{result.Text}」启动按钮");
                        _log.LogDebug($"[自动启动] WeGame「启动」第 {clickAttempts} 次物理点击详情：屏幕=({screenX},{screenY})，{clickDetail}");

                        var reaction = await WaitForStartReactionAsync(top, content, ct).ConfigureAwait(false);
                        bool reacted = reaction.Reacted;
                        string reactionDetail = reaction.Detail;
                        if (reacted)
                        {
                            _log.LogInfo("[自动启动] WeGame「启动」点击已生效");
                            _log.LogDebug($"[自动启动] WeGame「启动」点击生效详情：{reactionDetail}；等待 {PostClickSettleMs}ms 后释放置顶并还原 WeGame 窗口。");
                            await Task.Delay(PostClickSettleMs, ct).ConfigureAwait(false);
                            return true;
                        }

                        _log.LogWarning($"[自动启动] 第 {clickAttempts} 次物理点击后未观察到 WeGame 响应。");
                        _log.LogDebug($"[自动启动] 第 {clickAttempts} 次物理点击响应详情：{reactionDetail}");
                        if (clickAttempts >= MaxClickAttempts)
                        {
                            _log.LogWarning($"[自动启动] 已对 WeGame「启动」发送 {clickAttempts} 次物理点击但页面仍显示「启动」，请手动点击启动。");
                            return false;
                        }

                        _log.LogDebug($"[自动启动] 准备重新 OCR 并重试 WeGame「启动」物理点击（第 {clickAttempts + 1}/{MaxClickAttempts} 次）");
                        lastNormalized = string.Empty;
                        ResetReady(resetResize: false);
                        await Task.Delay(PostClickSettleMs, ct).ConfigureAwait(false);
                    }

                    _log.LogWarning($"[自动启动] 在 {LaunchPageReadyTimeout.TotalSeconds:0} 秒内未等到 WeGame 登录并进入《星痕共鸣》启动页，请手动点击启动。");
                    if (lastNormalized.Length > 0)
                        _log.LogDebug($"[自动启动] WeGame 启动页等待超时，最后 OCR：\"{lastNormalized}\"");
                    return false;
                }
                finally
                {
                    try
                    {
                        // 还原所有操作过的 WeGame 窗口（取消置顶、恢复尺寸/位置/可见性），再统一归还前台
                        foreach (var kv in tracked)
                            WeGameWindowLocator.RestoreAfterCapture(kv.Key, kv.Value, restoreForeground: false);
                        WeGameWindowLocator.RestoreForeground(restoreForegroundTarget, tracked.Keys);
                        if (tracked.Count > 0)
                        {
                            _log.LogInfo($"[自动启动] 已释放 WeGame 置顶并还原窗口（共 {tracked.Count} 个）");
                            _log.LogDebug($"[自动启动] WeGame 还原窗口详情：当前前台=0x{WeGameWindowLocator.GetForegroundWindowHandle().ToInt64():X}（原前台=0x{restoreForegroundTarget.ToInt64():X}）");
                        }
                    }
                    catch (Exception ex)
                    {
                        _log.LogWarning($"[自动启动] 还原 WeGame 窗口异常：{ex.Message}");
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
                detail = $"点击前校验失败：({screenX},{screenY}) 最上层窗口不是当前 WeGame 目标（{hitDesc}），原前台=0x{fgBefore.ToInt64():X}，强制置前={forced}，当前前台=0x{WeGameWindowLocator.GetForegroundWindowHandle().ToInt64():X}";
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