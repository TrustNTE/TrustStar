using System.Text;
using OpenCvSharp;
using TrustStar.Models.Ocr;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Capture;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 「同时启动星痕共鸣」游戏阶段自动助手（纯 OCR，不碰 WeGame 窗口）：
    /// - 路径 1：已捕获游戏窗口且抓包已识别到玩家数据（IPlayerStateService）→ 不执行点击，直接继续；
    /// - 路径 2：还在「进入游戏」界面 → 点击其 OCR 区域中心；
    /// - 路径 3：还在「连接开始」界面 → 点击其 OCR 区域中心，再等「进入游戏」并点击；
    /// - 路径 4：已在主界面且没有登录界面 → 不执行点击，直接继续；
    /// 玩家数据统一取自 IPlayerStateService 当前快照；OCR 区域固定按 1920×1080 基准，
    /// 抓帧后先归一化为 1080P 标准帧再识别，点击时把 1080P 逻辑坐标经坐标映射还原成屏幕物理坐标。
    /// </summary>
    public sealed class GameAutoStartService : IGameAutoStartService
    {
        // 游戏窗口内 OCR 区域（1920×1080 基准，窗口内坐标）
        private static readonly OcrRegion ConnectStartRoi = OcrRegion.From(877, 872, 1044, 933);
        private static readonly OcrRegion EnterGameRoi = OcrRegion.From(1562, 903, 1770, 996);

        private static readonly TimeSpan WaitGameWindowTimeout = TimeSpan.FromSeconds(180);
        private static readonly TimeSpan GamePhaseTimeout = TimeSpan.FromSeconds(180);
        private static readonly TimeSpan ConnectClickRepeatInterval = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan EnterClickRepeatInterval = TimeSpan.FromSeconds(4);
        // 点击「进入游戏」后按钮消失一段时间，认为已经离开该界面、正在进入游戏
        private static readonly TimeSpan EnterGoneConfirm = TimeSpan.FromSeconds(2.5);
        // 两种界面文字都没出现时，多久判定「已在主界面，不执行点击」
        private static readonly TimeSpan NoUiGraceFreshLaunch = TimeSpan.FromSeconds(45);
        private static readonly TimeSpan NoUiGraceRunning = TimeSpan.FromSeconds(3);
        private const int PollIntervalMs = 500;

        private readonly ILogService _log;
        private readonly IOcrService _ocr;
        private readonly IInputSimulationService _input;
        private readonly IPlayerStateService _playerState;
        private readonly IRenderContextManager _renderCtx;
        private readonly ICoordinateMapper _coordMapper;
        private readonly ScreenCapturer _screen = new();
        // 单飞闸门：同一时刻只允许一轮自动启动流程占用；上一轮被取消后新点击可等待其收尾并接管
        private readonly AutoStartFlowGate _flowGate = new();
        // 上一轮被取消后等待接管的上限，避免旧流程卡死时新点击被无限拖住
        private const int TakeoverWaitMs = 1500;
        private volatile bool _lastRunSkippedBusy;
        private long _lastFrameFailLogMs;
        private string _lastViewportLog = string.Empty;

        public GameAutoStartService(ILogService log, IOcrService ocr, IInputSimulationService input,
            IPlayerStateService playerState, IRenderContextManager renderCtx, ICoordinateMapper coordMapper)
        {
            _log = log;
            _ocr = ocr;
            _input = input;
            _playerState = playerState;
            _renderCtx = renderCtx;
            _coordMapper = coordMapper;
        }

        public bool IsRunning => _flowGate.IsRunning;

        public bool LastRunSkippedBusy => _lastRunSkippedBusy;

        public async Task<bool> RunAsync(bool freshlyLaunched, CancellationToken ct)
        {
            AutoStartEnterResult enter = await _flowGate.TryEnterAsync(ct, TakeoverWaitMs).ConfigureAwait(false);
            if (enter.Outcome == AutoStartEnterOutcome.RejectedRunning)
            {
                _lastRunSkippedBusy = true;
                _log.LogWarning("[自动启动] 游戏自动启动流程已在运行，跳过重复触发。");
                return false;
            }
            if (enter.Outcome == AutoStartEnterOutcome.RejectedTakeoverTimeout)
            {
                _lastRunSkippedBusy = true;
                _log.LogWarning($"[自动启动] 上一轮自动启动流程已取消但未在 {TakeoverWaitMs}ms 内收尾，跳过本次自动启动。");
                return false;
            }

            _lastRunSkippedBusy = false;
            if (enter.WaitedForPrevious)
                _log.LogWarning("[自动启动] 上一轮已取消的自动启动流程已结束，本次点击接管执行。");
            // 后续流程统一使用闸门签发的令牌（已关联调用方传入的 ct），流程退出时由闸门统一释放
            ct = enter.Token;

            try
            {
                IntPtr initialHwnd = GameWindowFinder.FindGameWindow();
                _log.LogDebug($"[自动启动] 游戏阶段开始：freshlyLaunched={freshlyLaunched}，游戏窗口={(initialHwnd == IntPtr.Zero ? "未捕获" : $"0x{initialHwnd.ToInt64():X}")}，玩家状态={_playerState.GetCurrent().FormatSummary()}");

                // 路径 1 / 4：已经抓包到玩家数据 → 已在主界面，不执行点击，直接继续
                if (TryGetPlayerData(out PlayerStateSnapshot initial))
                {
                    LogPlayerDataAcquired(initial, "流程开始");
                    return true;
                }

                IntPtr gameHwnd = IntPtr.Zero;
                DateTime waitDeadline = DateTime.UtcNow + WaitGameWindowTimeout;
                bool loggedWait = false;
                while (DateTime.UtcNow < waitDeadline)
                {
                    ct.ThrowIfCancellationRequested();

                    if (TryGetPlayerData(out PlayerStateSnapshot state))
                    {
                        LogPlayerDataAcquired(state, "等待游戏窗口");
                        return true;
                    }

                    gameHwnd = GameWindowFinder.FindGameWindow();
                    if (gameHwnd != IntPtr.Zero) break;

                    if (!loggedWait)
                    {
                        loggedWait = true;
                        _log.LogDebug("[自动启动] 未捕获到《星痕共鸣》游戏窗口，等待游戏窗口出现…");
                    }
                    await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                }

                if (gameHwnd == IntPtr.Zero)
                {
                    _log.LogWarning($"[自动启动] 等待《星痕共鸣》游戏窗口超时（{WaitGameWindowTimeout.TotalSeconds:0} 秒），请手动进入游戏后再点启动。");
                    return false;
                }

                var client = GameWindowGeometry.GetClientArea(gameHwnd);
                _log.LogDebug($"[自动启动] 已捕获游戏窗口 0x{gameHwnd.ToInt64():X}（客户区 {client.Left},{client.Top} {client.Width}×{client.Height}），开始检测游戏界面状态…");

                if (!_ocr.IsInitialized)
                {
                    _log.LogDebug("[自动启动] 正在加载 OCR 模型…");
                    bool warmed = await _ocr.WarmupAsync(ct).ConfigureAwait(false);
                    if (!warmed)
                    {
                        _log.LogWarning("[自动启动] OCR 模型加载失败，无法自动点击，请检查 Assets\\Models\\Ocr_Models。");
                        return false;
                    }
                    _log.LogDebug("[自动启动] OCR 模型加载完成。");
                }

                return await MonitorGameStateAsync(gameHwnd, freshlyLaunched, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _log.LogInfo("[自动启动] 已取消自动启动流程。");
                return false;
            }
            catch (Exception ex)
            {
                _log.LogError($"[自动启动] 流程异常：{ex.Message}");
                return false;
            }
            finally
            {
                // 先标记进入收尾，再释放自动启动自己的截图会话；即使释放抛异常也要走到 CompleteExit 释放闸门占用，
                // 否则后续所有自动启动都会被当作“已在运行”而永远跳过
                _flowGate.MarkStopping();
                try { _screen.Release(); }
                catch (Exception ex) { _log.LogDebug($"[自动启动] 释放自动启动截图会话异常：{ex.Message}"); }
                _flowGate.CompleteExit();
            }
        }

        private async Task<bool> MonitorGameStateAsync(IntPtr hwnd, bool freshlyLaunched, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow + GamePhaseTimeout;
            DateTime? noUiSince = null;
            DateTime lastConnectClick = DateTime.MinValue;
            DateTime lastEnterClick = DateTime.MinValue;
            bool clickedConnect = false;
            bool clickedEnter = false;
            bool loggedWindowLost = false;
            string lastLoggedText = string.Empty;
            TimeSpan noUiGrace = freshlyLaunched ? NoUiGraceFreshLaunch : NoUiGraceRunning;
            _log.LogDebug($"[自动启动] 进入界面监测：窗口=0x{hwnd.ToInt64():X} freshlyLaunched={freshlyLaunched} 无界面宽限={noUiGrace.TotalSeconds:0}s 超时={GamePhaseTimeout.TotalSeconds:0}s");

            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();

                // 路径 1 / 4：已抓包到玩家数据 → 已在主界面，不再点击
                if (TryGetPlayerData(out PlayerStateSnapshot state))
                {
                    LogPlayerDataAcquired(state, "界面监测");
                    return true;
                }

                if (!GameWindowGeometry.IsAlive(hwnd))
                {
                    IntPtr found = GameWindowFinder.FindGameWindow();
                    if (found == IntPtr.Zero)
                    {
                        if (!loggedWindowLost)
                        {
                            loggedWindowLost = true;
                            _log.LogDebug($"[自动启动] 游戏窗口 0x{hwnd.ToInt64():X} 已失效，等待新窗口出现…");
                        }
                        await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                        continue;
                    }
                    loggedWindowLost = false;
                    hwnd = found;
                    noUiSince = null;
                    var newClient = GameWindowGeometry.GetClientArea(hwnd);
                    _log.LogDebug($"[自动启动] 重新捕获游戏窗口 0x{hwnd.ToInt64():X}（客户区 {newClient.Left},{newClient.Top} {newClient.Width}×{newClient.Height}）");
                }

                Mat? standardFrame = CaptureStandardFrame(hwnd);
                if (standardFrame == null)
                {
                    await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                    continue;
                }

                // 帧已归一化为 1920×1080 标准帧，ROI 直接按 1080P 基准使用，不再逐帧换算
                using Mat frame = standardFrame;
                OcrResult connectResult = _ocr.RecognizeRegion(frame, ConnectStartRoi);
                OcrResult enterResult = _ocr.RecognizeRegion(frame, EnterGameRoi);
                string connectText = Normalize(connectResult.Text);
                string enterText = Normalize(enterResult.Text);
                bool connectHit = IsConnectStartText(connectText);
                bool enterHit = IsEnterGameText(enterText);

                string ocrSnapshot = $"{connectText}|{enterText}";
                if (ocrSnapshot != lastLoggedText && (connectText.Length > 0 || enterText.Length > 0))
                {
                    lastLoggedText = ocrSnapshot;
                    _log.LogDebug($"[自动启动] 游戏 OCR：连接区 \"{connectResult.Text}\"（{connectResult.Score:F2}），进入游戏区 \"{enterResult.Text}\"（{enterResult.Score:F2}） | 判定：连接开始={connectHit}，进入游戏={enterHit}，标准帧 {frame.Width}×{frame.Height}");
                }

                // 路径 3：还在「连接开始」界面 → 点击 OCR 区域中心
                if (connectHit)
                {
                    noUiSince = null;
                    bool shouldClick = !clickedConnect || (DateTime.UtcNow - lastConnectClick) >= ConnectClickRepeatInterval;
                    _log.LogDebug($"[自动启动][路径3] 识别到「连接开始」：shouldClick={shouldClick}（已点过={clickedConnect}，距上次={(clickedConnect ? (DateTime.UtcNow - lastConnectClick).TotalSeconds.ToString("F1") + "s" : "—")}）");
                    if (shouldClick)
                    {
                        clickedConnect = true;
                        lastConnectClick = DateTime.UtcNow;
                        TryClickRoiCenter(hwnd, ConnectStartRoi, connectResult.Text, "连接开始");
                    }
                    await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                    continue;
                }

                // 路径 2 / 3 第二步：还在「进入游戏」界面 → 点击 OCR 区域中心
                if (enterHit)
                {
                    noUiSince = null;
                    bool shouldClick = !clickedEnter || (DateTime.UtcNow - lastEnterClick) >= EnterClickRepeatInterval;
                    _log.LogDebug($"[自动启动][路径2/3] 识别到「进入游戏」：shouldClick={shouldClick}（已点过={clickedEnter}，距上次={(clickedEnter ? (DateTime.UtcNow - lastEnterClick).TotalSeconds.ToString("F1") + "s" : "—")}）");
                    if (shouldClick)
                    {
                        clickedEnter = true;
                        lastEnterClick = DateTime.UtcNow;
                        TryClickRoiCenter(hwnd, EnterGameRoi, enterResult.Text, "进入游戏");
                    }
                    await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
                    continue;
                }

                // 两种登录界面文字都没出现
                noUiSince ??= DateTime.UtcNow;
                TimeSpan noUiElapsed = DateTime.UtcNow - noUiSince.Value;

                if (clickedEnter && noUiElapsed >= EnterGoneConfirm)
                {
                    _log.LogDebug($"[自动启动] 已点击「进入游戏」且该界面已消失（持续 {noUiElapsed.TotalSeconds:F1}s），继续启动截图。玩家状态={_playerState.GetCurrent().FormatSummary()}");
                    return true;
                }

                // 路径 4：没有连接/进入游戏界面 → 已在主界面，不执行点击，直接继续
                if (!clickedConnect && !clickedEnter && noUiElapsed >= noUiGrace)
                {
                    PlayerStateSnapshot current = _playerState.GetCurrent();
                    _log.LogDebug($"[自动启动] 路径4：未检测到「连接开始」「进入游戏」界面（持续 {noUiElapsed.TotalSeconds:F1}s），不点击直接继续。当前玩家状态：{current.FormatSummary()} | UID={current.PlayerUid} HasSceneInfo={current.HasSceneInfo} HasPosition={current.HasPosition}");
                    return true;
                }

                await Task.Delay(PollIntervalMs, ct).ConfigureAwait(false);
            }

            PlayerStateSnapshot lastState = _playerState.GetCurrent();
            _log.LogWarning($"[自动启动] 等待进入游戏超时（{GamePhaseTimeout.TotalSeconds:0} 秒），请手动进入游戏后再点启动。");
            _log.LogDebug($"[自动启动] 超时现场：已点连接开始={clickedConnect} 已点进入游戏={clickedEnter} 玩家状态={lastState.FormatSummary()} UID={lastState.PlayerUid}");
            return false;
        }

        /// <summary>获取到玩家信息后仅输出不含坐标的 INFO，坐标与内部标识只写 DEBUG。</summary>
        private void LogPlayerDataAcquired(PlayerStateSnapshot state, string source)
        {
            _log.LogInfo($"[自动启动] 已获取到玩家信息（当前场景={state.DisplayLocation}）");
            _log.LogDebug($"[自动启动] 玩家信息（{source}）：UID={state.PlayerUid} | {state.FormatSummary()} | SceneId={state.SceneId} Channel={state.Channel} SceneUuid={state.SceneUuid}");
        }

        /// <summary>直接读取 IPlayerStateService 当前快照：场景信息或世界坐标任一已识别即视为抓包到玩家数据。</summary>
        private bool TryGetPlayerData(out PlayerStateSnapshot state)
        {
            try
            {
                state = _playerState.GetCurrent();
                return state.HasSceneInfo || state.HasPosition;
            }
            catch
            {
                state = new PlayerStateSnapshot();
                return false;
            }
        }

        /// <summary>
        /// 抓一帧并归一化为 1920×1080 标准帧，同时把当前客户区尺寸同步给渲染上下文。
        /// 截图失败（窗口最小化 / 句柄失效 / 空帧）返回 null。
        /// </summary>
        private Mat? CaptureStandardFrame(IntPtr hwnd)
        {
            Mat? raw = _screen.Capture(hwnd, "WGC");
            if (raw == null || raw.Empty())
            {
                raw?.Dispose();
                long now = Environment.TickCount64;
                if (now - _lastFrameFailLogMs >= 5000)
                {
                    _lastFrameFailLogMs = now;
                    _log.LogDebug($"[自动启动] 抓帧失败（WGC 无帧，窗口可能最小化或句柄失效）：窗口=0x{hwnd.ToInt64():X}，继续等待…");
                }
                return null;
            }

            var client = GameWindowGeometry.GetClientArea(hwnd);
            if (!client.IsEmpty) _renderCtx.UpdateContext(client.Width, client.Height);
            else _renderCtx.UpdateContext(raw.Width, raw.Height);

            string viewport = $"{_renderCtx.CurrentWidth}x{_renderCtx.CurrentHeight}";
            if (viewport != _lastViewportLog)
            {
                _lastViewportLog = viewport;
                _log.LogDebug($"[自动启动] 抓帧成功：原始 {raw.Width}×{raw.Height}，游戏客户区 {(client.IsEmpty ? "未知" : $"{client.Width}×{client.Height}")}，当前视口 {viewport}");
            }

            // 已是标准帧时直接接管所有权，避免多余克隆
            if (raw.Width == RenderContextManager.BaseWidth && raw.Height == RenderContextManager.BaseHeight)
                return raw;

            var standard = _renderCtx.SyncRenderFrame(raw);
            raw.Dispose();
            return standard;
        }

        /// <summary>把 1080P 基准 ROI 中心经坐标映射换算成屏幕物理坐标并点击。</summary>
        private void TryClickRoiCenter(IntPtr hwnd, OcrRegion referenceRoi, string recognizedText, string actionName)
        {
            var client = GameWindowGeometry.GetClientArea(hwnd);
            if (client.IsEmpty)
            {
                _log.LogWarning($"[自动启动] 识别到「{recognizedText}」，但取不到游戏客户区矩形，无法点击。");
                return;
            }

            int logicalX = (int)Math.Round((referenceRoi.X1 + referenceRoi.X2) / 2.0);
            int logicalY = (int)Math.Round((referenceRoi.Y1 + referenceRoi.Y2) / 2.0);
            var (screenX, screenY) = _coordMapper.LogicalToScreen(hwnd, logicalX, logicalY);
            IntPtr fgBefore = GameWindowFinder.GetForegroundWindow();
            _log.LogDebug($"[自动启动] 准备点击「{actionName}」：OCR=\"{recognizedText}\" 逻辑 ROI=({referenceRoi.X1},{referenceRoi.Y1},{referenceRoi.X2},{referenceRoi.Y2}) 中心=({logicalX},{logicalY}) → 屏幕=({screenX},{screenY})，客户区=({client.Left},{client.Top},{client.Width}×{client.Height})，点击前前台=0x{fgBefore.ToInt64():X}");

            // 点击前把游戏拉回前台，避免被其他窗口挡住后点到别处
            GameWindowGeometry.BringToFront(hwnd);
            Thread.Sleep(150);
            _input.ClickScreen(screenX, screenY);
            IntPtr fgAfter = GameWindowFinder.GetForegroundWindow();
            _log.LogDebug($"[自动启动] 识别到「{recognizedText}」，已点击{actionName}（屏幕 {screenX},{screenY}）。");
            _log.LogDebug($"[自动启动] 「{actionName}」物理点击已发送，点击后前台=0x{fgAfter.ToInt64():X}");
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

        private static bool IsConnectStartText(string normalized)
        {
            if (normalized.Length == 0) return false;
            return normalized.Contains("连接开始") || (normalized.Contains("连接") && normalized.Contains("开始"));
        }

        private static bool IsEnterGameText(string normalized)
        {
            if (normalized.Length == 0) return false;
            return normalized.Contains("进入游戏") || (normalized.Contains("进入") && normalized.Contains("游戏"));
        }
    }
}