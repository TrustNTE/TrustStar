using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using OpenCvSharp;
using TrustStar.Helpers;
using TrustStar.Models.Ocr;
using TrustStar.Models.SelfRescue;
using TrustStar.Services.Capture;
using TrustStar.Services.Implementations;
using TrustStar.Services.InputGuard;
using TrustStar.Services.Interfaces;
using TrustStar.Services.MainInterface;
using TrustStar.Services.RealtimeTriggers;

namespace TrustStar.Services.SelfRescue
{
    /// <summary>
    /// 游戏自救服务：
    /// 每次匹配全部自救模板并判断是否在主界面；连续 12 次未找到模板且未进入主界面 →
    /// 按 1 次 ESC 后匹配 ×12 → 按 2 次 ESC 后匹配 ×12 → 按 P 后匹配（每次等游戏加载）×12 →
    /// 仍失败则保存整窗截图与 OCR 文本到桌面 星痕共鸣自救失败\自救截图.png、自救OCR.txt（并额外保存带次数/时间戳副本），
    /// 只结束当前绑定的游戏窗口进程、异步等待 3 秒、调用已封装的启动 WeGame 重新启动游戏，直到进入主界面；
    /// 最多杀死游戏窗口 2 次，仍未进入主界面则记录「游戏自救失败，程序已停止」并关闭程序。
    /// fail-closed：无有效帧、模板不可用、重启失败或窗口进程无法定位时安全中止，不继续盲按、不杀进程、不关闭程序。
    /// 流程日志只写 DEBUG（最终失败关闭程序时写一条 INFO）。
    /// </summary>
    public sealed class SelfRescueService : ISelfRescueService, IDisposable
    {
        private const string LogPrefix = "[自救]";
        private const string TriggerDemandOwner = "SelfRescue";

        // 各阶段连续匹配/按键次数
        private const int MaxAttemptsPerStage = 12;
        // 最多杀死游戏窗口次数
        private const int MaxKillGameCount = 2;

        // 匹配节奏与等待（全部 Task.Delay，异步不阻塞 UI）
        private const int AttemptIntervalMs = 500;
        private const int ActionSettleMs = 400;
        private const int GameLoadWaitMs = 3000;
        private const int KeyPressSettleMs = 300;
        private const int DoubleEscapeGapMs = 120;
        private const int KillWaitMs = 3000;
        private const int FrameStaleMs = 3000;
        private const int FrameWaitTimeoutMs = 800;
        private const int FramePollIntervalMs = 100;
        // 连续取不到有效帧的最长等待时间；超过后安全中止，不累计未命中、不盲按、不杀进程
        private const int MaxFrameUnavailableWaitMs = 10_000;
        private const int PostRestartMainWaitMs = 60_000;
        // 防止某模板一直命中但点击无效导致死循环，单轮全模板阶段最多执行动作次数
        private const int MaxTemplateActionsPerPhase = 24;
        // 单轮自救流程的阶段切换上限（防止按键后反复命中模板导致死循环）
        private const int MaxPhaseTransitionsPerRun = 24;

        // 整窗 OCR 分块（PP-OCR rec 为单行识别模型，按横向条带网格分块识别整个窗口）
        private const int OcrTileWidth = 640;
        private const int OcrTileHeight = 72;
        private const int OcrTileStrideY = 60;
        private const double OcrTileMinScore = 0.5;

        private readonly ILogService _log;
        private readonly ICaptureEngineService _capture;
        private readonly IMainInterfaceService _mainInterface;
        private readonly IOcrService _ocr;
        private readonly IForegroundInputGuard _guard;
        private readonly ICoordinateMapper _coordMapper;
        private readonly IGameLauncherService _launcher;
        private readonly IWeGameAutoStartService _weGameAutoStart;
        private readonly IGameAutoStartService _gameAutoStart;
        private readonly IConfigService _config;
        private readonly IRenderContextManager _renderCtx;

        private readonly SelfRescueTemplateMatcher _matcher = new();

        // 截图引擎帧缓冲（回调内立即复制到复用缓冲，禁止跨回调保存 Mat 引用）
        private readonly object _frameGate = new();
        private Mat? _pendingFrameMat;
        private Mat? _readyFrameMat;
        private long _pendingFrameAtMs;
        private long _readyFrameAtMs;
        // 动作完成后只接受该时刻之后抓到的帧（Environment.TickCount64），避免重复消费动作前的旧帧
        private long _minAcceptFrameAtMs;
        private Mat _workFrame = new();

        // 模板「找到了 / 没找到」只在状态变化时记 DEBUG，避免每次匹配刷屏
        private readonly object _logGate = new();
        private readonly Dictionary<SelfRescueTemplateId, bool> _lastTemplateFound = new();

        private int _running;
        private bool _disposed;

        public SelfRescueService(
            ILogService log,
            ICaptureEngineService capture,
            IMainInterfaceService mainInterface,
            IOcrService ocr,
            IForegroundInputGuard guard,
            ICoordinateMapper coordMapper,
            IGameLauncherService launcher,
            IWeGameAutoStartService weGameAutoStart,
            IGameAutoStartService gameAutoStart,
            IConfigService config,
            IRenderContextManager renderCtx)
        {
            _log = log;
            _capture = capture;
            _mainInterface = mainInterface;
            _ocr = ocr;
            _guard = guard;
            _coordMapper = coordMapper;
            _launcher = launcher;
            _weGameAutoStart = weGameAutoStart;
            _gameAutoStart = gameAutoStart;
            _config = config;
            _renderCtx = renderCtx;

            _capture.FrameMatCaptured += OnFrameCaptured;
        }

        public bool IsRunning => Volatile.Read(ref _running) == 1;

        public Task<bool> RescueAsync(CancellationToken ct = default)
        {
            if (_disposed) return Task.FromResult(false);

            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            {
                _log.LogDebug($"{LogPrefix} 自救流程已在运行，跳过重复触发");
                return Task.FromResult(false);
            }

            if (ct.IsCancellationRequested)
            {
                Volatile.Write(ref _running, 0);
                return Task.FromResult(false);
            }

            if (!_capture.IsRunning)
            {
                Volatile.Write(ref _running, 0);
                _log.LogDebug($"{LogPrefix} 截图引擎未运行，无法开始自救");
                EngineGuard.EnsureReady();
                return Task.FromResult(false);
            }

            // 整个流程放到后台线程，避免模板匹配/OCR/输入阻塞 UI 线程
            return Task.Run(() => RescueCoreAsync(ct));
        }

        // ───────────── 主流程 ─────────────

        private async Task<bool> RescueCoreAsync(CancellationToken externalToken)
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            void OnCaptureStopping()
            {
                try { linkedCts.Cancel(); } catch { }
            }
            _capture.Stopping += OnCaptureStopping;

            try
            {
                var ct = linkedCts.Token;
                ResetLogState();
                _minAcceptFrameAtMs = 0;
                _log.LogDebug($"{LogPrefix} 开始自救：先预检模板，再每次匹配全部 {SelfRescueTemplateCatalog.All.Count} 个模板并判断是否在主界面");

                if (!ValidateTemplatesForRescue(out string preflightError))
                {
                    _log.LogDebug($"{LogPrefix} 模板预检失败：{preflightError}，终止自救（不按键、不杀进程、不关闭程序）");
                    return false;
                }

                // 按来源登记自救自己的抓帧需求，结束时只撤销这一份，不影响异次元惩戒等其他功能的需求
                _capture.SetTriggerDemand(TriggerDemandOwner, true);

                var initialOutcome = await RunRescueStagesAsync(ct).ConfigureAwait(false);
                if (initialOutcome == RescueFlowOutcome.EnteredMain)
                {
                    _log.LogDebug($"{LogPrefix} 找到了主界面，自救成功");
                    return true;
                }
                if (initialOutcome == RescueFlowOutcome.Aborted)
                {
                    _log.LogDebug($"{LogPrefix} 自救已安全中止（无有效帧、模板不可用或窗口不可用），未进入重启流程");
                    return false;
                }

                int killedCount = 0;
                while (killedCount < MaxKillGameCount)
                {
                    ct.ThrowIfCancellationRequested();

                    // 1) 保存失败现场：整窗截图 + 整窗 OCR 文字（固定文件名保留最新，同时按次数/时间保存副本）
                    await SaveFailureArtifactsAsync(ct, killedCount + 1).ConfigureAwait(false);

                    // 2) 只结束当前游戏窗口对应的进程 PID
                    int killedPid = KillGameWindowProcess();
                    if (killedPid <= 0)
                    {
                        _log.LogDebug($"{LogPrefix} 未定位到当前游戏窗口进程，终止自救（不关闭程序）");
                        return false;
                    }
                    killedCount++;
                    _log.LogDebug($"{LogPrefix} 第 {killedCount}/{MaxKillGameCount} 次杀死游戏窗口：已结束进程 PID {killedPid}");
                    InvalidateBufferedFrames();

                    // 3) 等待 3 秒（异步 Delay，不阻塞 UI）
                    await Task.Delay(KillWaitMs, ct).ConfigureAwait(false);

                    // 4) 调用已封装的启动 WeGame 重新启动游戏
                    bool relaunched = await RelaunchGameAsync(ct).ConfigureAwait(false);
                    if (!relaunched)
                    {
                        _log.LogDebug($"{LogPrefix} 第 {killedCount} 次重启游戏失败，终止自救（不关闭程序）");
                        return false;
                    }

                    // 重启后只接受重启完成之后抓到的新帧
                    _minAcceptFrameAtMs = Environment.TickCount64;

                    // 5) 等待游戏加载完成并进入主界面；未进入则再跑一轮自救流程
                    if (await WaitForMainInterfaceAsync(PostRestartMainWaitMs, ct).ConfigureAwait(false))
                    {
                        _log.LogDebug($"{LogPrefix} 重启后找到了主界面，自救成功");
                        return true;
                    }

                    var retryOutcome = await RunRescueStagesAsync(ct).ConfigureAwait(false);
                    if (retryOutcome == RescueFlowOutcome.EnteredMain)
                    {
                        _log.LogDebug($"{LogPrefix} 重启后自救成功，找到了主界面");
                        return true;
                    }
                    if (retryOutcome == RescueFlowOutcome.Aborted)
                    {
                        _log.LogDebug($"{LogPrefix} 重启后自救安全中止（无有效帧、模板不可用或窗口不可用），不再继续杀进程");
                        return false;
                    }
                }

                // 杀死游戏窗口 2 次仍未进入主界面：记录最终日志并停止程序
                LogFailureAndShutdown();
                return false;
            }
            catch (OperationCanceledException)
            {
                _log.LogDebug($"{LogPrefix} 自救已取消或截图引擎已停止");
                return false;
            }
            catch (Exception ex)
            {
                _log.LogDebug($"{LogPrefix} 自救流程异常：{ex.GetBaseException().Message}");
                return false;
            }
            finally
            {
                _capture.Stopping -= OnCaptureStopping;
                try { _capture.SetTriggerDemand(TriggerDemandOwner, false); } catch { }
                Volatile.Write(ref _running, 0);
            }
        }

        /// <summary>
        /// 自救开始前的模板预检：主界面可用模板必须不少于 3 个；自救模板必须全部存在、可解码且尺寸合法。
        /// 任一不满足则返回 false，调用方直接终止自救，不进入按键/杀进程/重启流程。
        /// </summary>
        private bool ValidateTemplatesForRescue(out string error)
        {
            error = string.Empty;

            if (!_mainInterface.ValidateTemplates(out int usableMain, out string mainError))
            {
                error = $"主界面模板不足，无法形成有效判定：{mainError}";
                return false;
            }
            if (!string.IsNullOrEmpty(mainError))
            {
                _log.LogDebug($"{LogPrefix} 主界面模板预检提示：{mainError}");
            }

            if (!_matcher.ValidateAll(out string selfError))
            {
                error = $"自救模板不可用：{selfError}";
                return false;
            }

            _log.LogDebug($"{LogPrefix} 模板预检通过：主界面可用 {usableMain}/{MainInterfaceTemplateCatalog.All.Count}，自救模板 {SelfRescueTemplateCatalog.All.Count}/{SelfRescueTemplateCatalog.All.Count}");
            return true;
        }

        /// <summary>
        /// 一轮完整自救：全模板阶段 → 1×ESC → 2×ESC → P；
        /// 任一阶段进入主界面返回 EnteredMain，所有尝试耗尽返回 Exhausted，
        /// 无有效帧 / 模板不可用 / 窗口不可用导致无法安全继续时返回 Aborted。
        /// </summary>
        private async Task<RescueFlowOutcome> RunRescueStagesAsync(CancellationToken ct)
        {
            // phase: 0 = 全模板匹配，1 = 按 1 次 ESC，2 = 按 2 次 ESC，3 = 按 P
            int phase = 0;
            int phaseTransitions = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (++phaseTransitions > MaxPhaseTransitionsPerRun)
                {
                    _log.LogDebug($"{LogPrefix} 自救阶段切换超过 {MaxPhaseTransitionsPerRun} 次仍未进入主界面，结束本轮自救");
                    return RescueFlowOutcome.Exhausted;
                }

                if (phase == 0)
                {
                    var templateOutcome = await RunTemplatePhaseAsync(ct).ConfigureAwait(false);
                    if (templateOutcome == PhaseOutcome.EnteredMain) return RescueFlowOutcome.EnteredMain;
                    if (templateOutcome == PhaseOutcome.Aborted) return RescueFlowOutcome.Aborted;

                    _log.LogDebug($"{LogPrefix} 全模板匹配连续 {MaxAttemptsPerStage} 次未找到模板且未进入主界面，开始执行按 1 次 ESC 后匹配（连续 {MaxAttemptsPerStage} 次）");
                    phase = 1;
                    continue;
                }

                bool pressP = phase == 3;
                int escCount = phase == 1 ? 1 : 2;
                var keyOutcome = await RunKeyPhaseAsync(escCount, pressP, ct).ConfigureAwait(false);
                if (keyOutcome == PhaseOutcome.EnteredMain) return RescueFlowOutcome.EnteredMain;
                if (keyOutcome == PhaseOutcome.Aborted) return RescueFlowOutcome.Aborted;
                if (keyOutcome == PhaseOutcome.TemplateHandled)
                {
                    // 按键后匹配到自救模板并执行了动作，界面已变化 → 回到全模板匹配阶段继续处理后续弹窗
                    phase = 0;
                    continue;
                }

                if (phase == 1)
                {
                    _log.LogDebug($"{LogPrefix} 按 1 次 ESC 后匹配连续 {MaxAttemptsPerStage} 次未进入主界面，开始执行按 2 次 ESC 后匹配（连续 {MaxAttemptsPerStage} 次）");
                    phase = 2;
                    continue;
                }
                if (phase == 2)
                {
                    _log.LogDebug($"{LogPrefix} 按 2 次 ESC 后匹配连续 {MaxAttemptsPerStage} 次未进入主界面，开始执行按 P 键后匹配（连续 {MaxAttemptsPerStage} 次，每次等待游戏加载）");
                    phase = 3;
                    continue;
                }

                _log.LogDebug($"{LogPrefix} 按 P 键后匹配连续 {MaxAttemptsPerStage} 次仍未进入主界面");
                return RescueFlowOutcome.Exhausted;
            }
        }

        /// <summary>
        /// 全模板匹配阶段：每次匹配全部 11 个模板并判断主界面；
        /// 找到模板则执行其动作并重置连续未找到计数，连续 12 次没找到模板且没进主界面则结束本阶段。
        /// 连续取不到有效帧时等待并最终安全中止，不累计未命中次数、不进入后续按键阶段。
        /// </summary>
        private async Task<PhaseOutcome> RunTemplatePhaseAsync(CancellationToken ct)
        {
            int noTemplateStreak = 0;
            int actionCount = 0;
            long frameUnavailableSinceMs = 0;

            while (noTemplateStreak < MaxAttemptsPerStage)
            {
                ct.ThrowIfCancellationRequested();

                if (actionCount >= MaxTemplateActionsPerPhase)
                {
                    _log.LogDebug($"{LogPrefix} 模板动作已执行 {actionCount} 次仍未进入主界面，结束全模板匹配阶段");
                    return PhaseOutcome.Exhausted;
                }

                var check = await CheckMainAndTemplatesAsync(ct).ConfigureAwait(false);
                if (check.Kind == RescueCheckKind.Main) return PhaseOutcome.EnteredMain;
                if (check.Kind == RescueCheckKind.TemplatesUnavailable)
                {
                    _log.LogDebug($"{LogPrefix} 模板不可用：{check.Message}，终止自救");
                    return PhaseOutcome.Aborted;
                }
                if (check.Kind == RescueCheckKind.FrameUnavailable)
                {
                    if (frameUnavailableSinceMs == 0) frameUnavailableSinceMs = Environment.TickCount64;
                    if (Environment.TickCount64 - frameUnavailableSinceMs >= MaxFrameUnavailableWaitMs)
                    {
                        _log.LogDebug($"{LogPrefix} 连续 {MaxFrameUnavailableWaitMs / 1000} 秒没有有效帧，终止自救（不累计未命中、不按键、不杀进程）");
                        return PhaseOutcome.Aborted;
                    }
                    await Task.Delay(FramePollIntervalMs, ct).ConfigureAwait(false);
                    continue;
                }
                frameUnavailableSinceMs = 0;

                if (check.Kind == RescueCheckKind.Matched && check.Template != null && check.Match != null)
                {
                    actionCount++;
                    noTemplateStreak = 0;
                    if (!await ExecuteTemplateActionAsync(check.Template, check.Match, ct).ConfigureAwait(false))
                    {
                        _log.LogDebug($"{LogPrefix} 模板 {check.Template.DisplayName} 动作未能执行（游戏窗口不可用），终止自救");
                        return PhaseOutcome.Aborted;
                    }
                    continue;
                }

                // NoMatch：有效帧但未命中主界面和任何自我模板
                noTemplateStreak++;
                if (noTemplateStreak < MaxAttemptsPerStage)
                    await Task.Delay(AttemptIntervalMs, ct).ConfigureAwait(false);
            }

            return PhaseOutcome.Exhausted;
        }

        /// <summary>
        /// 按键阶段：每轮先确认有有效帧，再按 1/2 次 ESC 或 1 次 P（P 后等待游戏加载），
        /// 按键后只接受动作完成之后的新帧，再匹配全部模板并判断主界面；
        /// 连续 12 轮未进入主界面结束；期间命中模板并执行动作则返回 TemplateHandled 交给全模板阶段。
        /// 按键前无有效帧不盲按；按键后取不到有效帧直接安全中止，不继续按 12 次。
        /// </summary>
        private async Task<PhaseOutcome> RunKeyPhaseAsync(int escCount, bool pressP, CancellationToken ct)
        {
            int attempt = 0;
            long frameUnavailableBeforeKeySinceMs = 0;

            while (attempt < MaxAttemptsPerStage)
            {
                ct.ThrowIfCancellationRequested();

                // 按键前先确认有可用帧，避免完全看不到画面时盲按
                if (!await WaitForFreshFrameAsync(FrameWaitTimeoutMs, ct).ConfigureAwait(false))
                {
                    if (frameUnavailableBeforeKeySinceMs == 0) frameUnavailableBeforeKeySinceMs = Environment.TickCount64;
                    if (Environment.TickCount64 - frameUnavailableBeforeKeySinceMs >= MaxFrameUnavailableWaitMs)
                    {
                        _log.LogDebug($"{LogPrefix} 按键前连续 {MaxFrameUnavailableWaitMs / 1000} 秒没有有效帧，终止自救（不再盲按）");
                        return PhaseOutcome.Aborted;
                    }
                    await Task.Delay(FramePollIntervalMs, ct).ConfigureAwait(false);
                    continue;
                }
                frameUnavailableBeforeKeySinceMs = 0;
                attempt++;

                if (pressP)
                {
                    _log.LogDebug($"{LogPrefix} 按 P 键后等待游戏加载 {GameLoadWaitMs}ms（第 {attempt}/{MaxAttemptsPerStage} 次）");
                    if (!TryPressKey(SelfRescueTemplateCatalog.VkP, ct)) return PhaseOutcome.Aborted;
                    await Task.Delay(GameLoadWaitMs, ct).ConfigureAwait(false);
                }
                else
                {
                    for (int n = 0; n < escCount; n++)
                    {
                        if (!TryPressKey(SelfRescueTemplateCatalog.VkEscape, ct)) return PhaseOutcome.Aborted;
                        if (n + 1 < escCount)
                            await Task.Delay(DoubleEscapeGapMs, ct).ConfigureAwait(false);
                    }
                    await Task.Delay(KeyPressSettleMs, ct).ConfigureAwait(false);
                }

                var check = await CheckMainAndTemplatesAsync(ct).ConfigureAwait(false);
                if (check.Kind == RescueCheckKind.Main)
                {
                    _log.LogDebug($"{LogPrefix} {(pressP ? "按 P 键" : $"按 {escCount} 次 ESC")}后找到了主界面（第 {attempt}/{MaxAttemptsPerStage} 次）");
                    return PhaseOutcome.EnteredMain;
                }
                if (check.Kind == RescueCheckKind.TemplatesUnavailable)
                {
                    _log.LogDebug($"{LogPrefix} 模板不可用：{check.Message}，终止自救");
                    return PhaseOutcome.Aborted;
                }
                if (check.Kind == RescueCheckKind.FrameUnavailable)
                {
                    _log.LogDebug($"{LogPrefix} {(pressP ? "按 P 键" : $"按 {escCount} 次 ESC")}后没有有效帧，终止自救（不继续盲按、不进入重启流程）");
                    return PhaseOutcome.Aborted;
                }
                if (check.Kind == RescueCheckKind.Matched && check.Template != null && check.Match != null)
                {
                    if (!await ExecuteTemplateActionAsync(check.Template, check.Match, ct).ConfigureAwait(false))
                    {
                        _log.LogDebug($"{LogPrefix} 模板 {check.Template.DisplayName} 动作未能执行（游戏窗口不可用），终止自救");
                        return PhaseOutcome.Aborted;
                    }
                    return PhaseOutcome.TemplateHandled;
                }

                if (attempt < MaxAttemptsPerStage)
                    await Task.Delay(AttemptIntervalMs, ct).ConfigureAwait(false);
            }

            return PhaseOutcome.Exhausted;
        }

        /// <summary>
        /// 取动作完成后（或当前允许时间之后）最新一帧标准 1920×1080 帧，判断主界面；
        /// 不在主界面时匹配全部 11 个自救模板并返回优先级最高的命中。
        /// 无有效帧返回 FrameUnavailable，模板不可用返回 TemplatesUnavailable，与普通 NoMatch 严格区分。
        /// </summary>
        private async Task<RescueCheckResult> CheckMainAndTemplatesAsync(CancellationToken ct)
        {
            if (!await WaitForFreshFrameAsync(FrameWaitTimeoutMs, ct).ConfigureAwait(false))
                return RescueCheckResult.FrameUnavailable;

            if (_mainInterface.IsMainInterface(_workFrame))
                return RescueCheckResult.Main;

            SelfRescueTemplateDef? firstDef = null;
            TemplateMatchResult? firstMatch = null;
            string firstUnavailable = string.Empty;

            foreach (var def in SelfRescueTemplateCatalog.All)
            {
                ct.ThrowIfCancellationRequested();

                var availability = _matcher.GetAvailability(def, out string unavailableReason);
                bool available = availability == SelfRescueTemplateMatcher.TemplateAvailability.Available;
                double bestScore = 0;
                TemplateMatchResult? match = available ? _matcher.Match(_workFrame, def, out bestScore) : null;
                bool found = match != null;
                LogTemplate(def, availability, found, bestScore, match, unavailableReason);

                if (!available)
                {
                    if (firstUnavailable.Length == 0)
                        firstUnavailable = $"{def.DisplayName} {def.FileName}（{unavailableReason}）";
                    continue;
                }

                // 每次匹配全部模板，但同帧命中多个时只执行声明顺序最靠前的一个
                if (found && firstDef == null)
                {
                    firstDef = def;
                    firstMatch = match;
                }
            }

            if (firstUnavailable.Length > 0)
                return RescueCheckResult.TemplatesUnavailable(firstUnavailable);
            if (firstDef != null && firstMatch != null)
                return RescueCheckResult.Matched(firstDef, firstMatch);
            return RescueCheckResult.NoMatch;
        }

        private async Task<bool> ExecuteTemplateActionAsync(SelfRescueTemplateDef def, TemplateMatchResult match, CancellationToken ct)
        {
            IntPtr hwnd = ResolveGameWindowHandle();
            if (hwnd == IntPtr.Zero)
            {
                _log.LogDebug($"{LogPrefix} 找到模板：{def.DisplayName}（相似度 {match.Score:F2}），但游戏窗口句柄不可用，无法执行 {(def.Action == SelfRescueActionKind.ClickLeft ? "左键点击" : $"按键 0x{def.VirtualKey:X2}")}");
                return false;
            }

            if (def.Action == SelfRescueActionKind.ClickLeft)
            {
                var (clientX, clientY) = _coordMapper.LogicalToClient(hwnd, match.Center.X, match.Center.Y);
                if (!_guard.TryClickWindow(hwnd, clientX, clientY, ct))
                {
                    _log.LogDebug($"{LogPrefix} 模板 {def.DisplayName} 左键点击未发出（前台保护拦截或窗口不可用），终止本轮动作");
                    return false;
                }
                _minAcceptFrameAtMs = Environment.TickCount64;
                _log.LogDebug($"{LogPrefix} 找到模板：{def.DisplayName}（相似度 {match.Score:F2}）→ 左键点击逻辑坐标 ({match.Center.X},{match.Center.Y})，窗口内坐标 ({clientX},{clientY})");
            }
            else
            {
                if (!_guard.TryPressKey(hwnd, def.VirtualKey, ct))
                {
                    _log.LogDebug($"{LogPrefix} 模板 {def.DisplayName} 按键 0x{def.VirtualKey:X2} 未发出（前台保护拦截或窗口不可用），终止本轮动作");
                    return false;
                }
                _minAcceptFrameAtMs = Environment.TickCount64;
                _log.LogDebug($"{LogPrefix} 找到模板：{def.DisplayName}（相似度 {match.Score:F2}）→ 按键 0x{def.VirtualKey:X2}");
            }

            if (def.WaitForGameLoad)
            {
                _log.LogDebug($"{LogPrefix} {def.DisplayName} 动作后等待游戏加载 {GameLoadWaitMs}ms（异步）");
                await Task.Delay(GameLoadWaitMs, ct).ConfigureAwait(false);
            }
            else
            {
                await Task.Delay(ActionSettleMs, ct).ConfigureAwait(false);
            }
            return true;
        }

        private bool TryPressKey(ushort virtualKey, CancellationToken ct)
        {
            IntPtr hwnd = ResolveGameWindowHandle();
            if (hwnd == IntPtr.Zero)
            {
                _log.LogDebug($"{LogPrefix} 按键 0x{virtualKey:X2} 失败：游戏窗口不可用");
                return false;
            }
            if (!_guard.TryPressKey(hwnd, virtualKey, ct))
            {
                _log.LogDebug($"{LogPrefix} 按键 0x{virtualKey:X2} 未发出（前台保护拦截或窗口不可用）");
                return false;
            }
            _minAcceptFrameAtMs = Environment.TickCount64;
            return true;
        }

        private IntPtr ResolveGameWindowHandle()
        {
            IntPtr hwnd = _capture.GameWindowHandle;
            if (GameWindowFinder.IsWindowAlive(hwnd)) return hwnd;
            hwnd = GameWindowFinder.FindGameWindow();
            return GameWindowFinder.IsWindowAlive(hwnd) ? hwnd : IntPtr.Zero;
        }

        // ───────────── 失败现场（截图 + OCR） ─────────────

        /// <summary>
        /// 桌面创建 星痕共鸣自救失败 文件夹，保存 自救截图.png（整窗截图）与 自救OCR.txt（整窗文字识别结果）；
        /// 同时额外保存带第几次失败与时间戳的副本，避免两次失败互相覆盖。
        /// </summary>
        private async Task SaveFailureArtifactsAsync(CancellationToken ct, int attemptNumber)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (string.IsNullOrWhiteSpace(desktop))
                desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop");
            string folder = Path.Combine(desktop, "星痕共鸣自救失败");
            string shotPath = Path.Combine(folder, "自救截图.png");
            string ocrPath = Path.Combine(folder, "自救OCR.txt");
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            string backupShotPath = Path.Combine(folder, $"自救截图_第{attemptNumber}次_{stamp}.png");
            string backupOcrPath = Path.Combine(folder, $"自救OCR_第{attemptNumber}次_{stamp}.txt");

            try
            {
                Directory.CreateDirectory(folder);

                using Mat? frame = CaptureFailureFrame();
                bool hasFrame = frame != null && !frame.Empty();

                if (hasFrame)
                {
                    Cv2.ImEncode(".png", frame!, out byte[] pngBytes);
                    await File.WriteAllBytesAsync(shotPath, pngBytes, ct).ConfigureAwait(false);
                    await File.WriteAllBytesAsync(backupShotPath, pngBytes, ct).ConfigureAwait(false);
                }

                var sb = new StringBuilder();
                sb.AppendLine("星痕共鸣自救失败 OCR");
                sb.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                sb.AppendLine($"失败次数：第 {attemptNumber} 次");
                sb.AppendLine($"截图：{(hasFrame ? shotPath : "未获取到游戏窗口画面")}");
                if (hasFrame) sb.AppendLine($"截图备份：{backupShotPath}");
                if (hasFrame) sb.AppendLine($"画面尺寸：{frame!.Width}×{frame.Height}");
                sb.AppendLine("------------------------------------------------------------");

                if (!hasFrame)
                {
                    sb.AppendLine("未获取到游戏窗口画面，无法识别文字。");
                    _log.LogDebug($"{LogPrefix} 保存失败现场：未获取到游戏窗口画面");
                }
                else
                {
                    bool ocrReady = _ocr.IsInitialized || await _ocr.WarmupAsync(ct).ConfigureAwait(false);
                    if (!ocrReady)
                    {
                        sb.AppendLine("OCR 模型未就绪，无法识别文字。");
                        _log.LogDebug($"{LogPrefix} 保存失败现场：OCR 模型未就绪");
                    }
                    else
                    {
                        var regions = BuildWholeWindowOcrRegions(frame!.Width, frame.Height);
                        var results = await Task.Run(() => _ocr.RecognizeRegions(frame, regions), ct).ConfigureAwait(false);
                        int textCount = 0;
                        var seen = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < results.Count && i < regions.Count; i++)
                        {
                            var result = results[i];
                            if (!result.Succeeded || string.IsNullOrWhiteSpace(result.Text) || result.Score < OcrTileMinScore) continue;

                            string text = result.Text.Trim();
                            if (!seen.Add(text)) continue;

                            var region = result.ActualRegion.Width > 0 && result.ActualRegion.Height > 0
                                ? result.ActualRegion
                                : regions[i];
                            sb.AppendLine($"[{region.X1},{region.Y1}] {text}（{result.Score:F2}）");
                            textCount++;
                        }

                        if (textCount == 0) sb.AppendLine("未识别到文字。");
                        _log.LogDebug($"{LogPrefix} 整窗 OCR 完成：{regions.Count} 个分块，识别到 {textCount} 条文字");
                    }
                }

                string ocrContent = sb.ToString();
                await File.WriteAllTextAsync(ocrPath, ocrContent, new UTF8Encoding(false), ct).ConfigureAwait(false);
                await File.WriteAllTextAsync(backupOcrPath, ocrContent, new UTF8Encoding(false), ct).ConfigureAwait(false);
                _log.LogDebug($"{LogPrefix} 已保存失败现场：{shotPath}、{ocrPath}（备份：{backupShotPath}、{backupOcrPath}）");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogDebug($"{LogPrefix} 保存失败现场异常：{ex.GetBaseException().Message}");
            }
        }

        /// <summary>
        /// 获取失败现场画面：优先用截图引擎最新一帧（3 秒内），否则用 ScreenCapturer 直接抓当前游戏窗口并归一化为 1920×1080。
        /// </summary>
        private Mat? CaptureFailureFrame()
        {
            PromotePendingFrame();
            lock (_frameGate)
            {
                if (_readyFrameMat != null && !_readyFrameMat.Empty()
                    && _readyFrameAtMs > 0
                    && Environment.TickCount64 - _readyFrameAtMs <= FrameStaleMs)
                {
                    return _readyFrameMat.Clone();
                }
            }

            IntPtr hwnd = ResolveGameWindowHandle();
            if (hwnd == IntPtr.Zero) return null;

            var screen = new ScreenCapturer();
            try
            {
                Mat? raw = screen.Capture(hwnd, "WGC");
                if (raw == null || raw.Empty())
                {
                    raw?.Dispose();
                    return null;
                }

                if (raw.Width == RenderContextManager.BaseWidth && raw.Height == RenderContextManager.BaseHeight)
                    return raw;

                var client = GameWindowGeometry.GetClientArea(hwnd);
                if (!client.IsEmpty) _renderCtx.UpdateContext(client.Width, client.Height);
                else _renderCtx.UpdateContext(raw.Width, raw.Height);

                var standard = _renderCtx.SyncRenderFrame(raw);
                raw.Dispose();
                return standard;
            }
            catch
            {
                return null;
            }
            finally
            {
                try { screen.Release(); } catch { }
            }
        }

        /// <summary>
        /// 整窗 OCR 分块：640×72 横向条带、纵向步进 60（重叠 12 像素），覆盖整个 1920×1080 窗口。
        /// </summary>
        private static IReadOnlyList<OcrRegion> BuildWholeWindowOcrRegions(int width, int height)
        {
            var list = new List<OcrRegion>();
            if (width <= 0 || height <= 0) return list;

            for (int y = 0; y < height; y += OcrTileStrideY)
            {
                int y1 = y;
                int y2 = Math.Min(height, y + OcrTileHeight);
                if (y2 - y1 < 24) break;

                for (int x = 0; x < width; x += OcrTileWidth)
                {
                    int x1 = x;
                    int x2 = Math.Min(width, x + OcrTileWidth);
                    if (x2 - x1 < 24) continue;
                    list.Add(OcrRegion.From(x1, y1, x2, y2));
                }

                if (y2 >= height) break;
            }

            return list;
        }

        // ───────────── 杀游戏窗口 / 重新启动 ─────────────

        /// <summary>
        /// 只结束当前绑定的游戏窗口对应 PID 的进程，不按进程名枚举结束全部同名进程，避免误杀多开/桌面分身/其他会话。
        /// 返回被结束的 PID；无法定位窗口/进程或进程不是游戏进程时返回 0，不执行任何结束操作。
        /// </summary>
        private int KillGameWindowProcess()
        {
            // 只使用截图引擎当前绑定的游戏窗口句柄，不重新 FindGameWindow，避免多开时定位到其他实例
            IntPtr hwnd = _capture.GameWindowHandle;
            if (!GameWindowFinder.IsWindowAlive(hwnd))
            {
                _log.LogDebug($"{LogPrefix} 当前绑定的游戏窗口句柄不可用（0x{hwnd:X}），跳过杀进程");
                return 0;
            }

            int pid = GameWindowFinder.GetWindowProcessId(hwnd);
            if (pid <= 0)
            {
                _log.LogDebug($"{LogPrefix} 无法从游戏窗口 0x{hwnd:X} 获取进程 PID，跳过杀进程");
                return 0;
            }

            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.HasExited)
                {
                    _log.LogDebug($"{LogPrefix} 当前游戏窗口对应进程已退出：PID {pid}");
                    return 0;
                }

                string processName = process.ProcessName;
                if (!string.Equals(processName, GameConstants.GameProcessName, StringComparison.OrdinalIgnoreCase))
                {
                    _log.LogDebug($"{LogPrefix} 当前窗口进程 {processName}（PID {pid}）不是 {GameConstants.GameProcessName}，拒绝结束进程");
                    return 0;
                }

                process.Kill(entireProcessTree: false);
                bool exited = process.WaitForExit(3000);
                _log.LogDebug($"{LogPrefix} 已结束当前游戏窗口进程：{processName}（PID {pid}），3 秒内退出={exited}");
                return pid;
            }
            catch (Exception ex)
            {
                _log.LogDebug($"{LogPrefix} 结束当前游戏窗口进程失败（PID {pid}）：{ex.GetBaseException().Message}");
                return 0;
            }
        }

        /// <summary>
        /// 复用「同时启动星痕共鸣」封装：启动 WeGame（/StartFor）→ OCR 点击 WeGame「启动」→ 游戏界面自动流程。
        /// </summary>
        private async Task<bool> RelaunchGameAsync(CancellationToken ct)
        {
            bool launchRequested;
            try
            {
                launchRequested = _launcher.TryLaunchGame(_config.Current.GamePath);
            }
            catch (Exception ex)
            {
                _log.LogDebug($"{LogPrefix} 调用启动 WeGame 异常：{ex.GetBaseException().Message}");
                return false;
            }

            _log.LogDebug($"{LogPrefix} 调用启动 WeGame 结果：{launchRequested}，游戏进程运行中={_launcher.IsGameRunning()}");
            if (!launchRequested) return false;

            if (_launcher.IsGameRunning())
            {
                _log.LogDebug($"{LogPrefix} 游戏进程已在运行，跳过 WeGame「启动」点击，直接进入游戏界面自动流程");
                bool ready = await _gameAutoStart.RunAsync(freshlyLaunched: true, ct).ConfigureAwait(false);
                _log.LogDebug($"{LogPrefix} 游戏界面自动流程结果：{ready}");
                return ready;
            }

            bool clicked = await _weGameAutoStart.ClickStartButtonAsync(ct).ConfigureAwait(false);
            _log.LogDebug($"{LogPrefix} WeGame OCR 点击「启动」结果：{clicked}");
            if (!clicked) return false;

            bool entered = await _gameAutoStart.RunAsync(freshlyLaunched: true, ct).ConfigureAwait(false);
            _log.LogDebug($"{LogPrefix} 游戏界面自动流程结果：{entered}");
            return entered;
        }

        /// <summary>等待主界面出现（用于重启游戏加载完成后确认；最多 timeoutMs）。</summary>
        private async Task<bool> WaitForMainInterfaceAsync(int timeoutMs, CancellationToken ct)
        {
            _log.LogDebug($"{LogPrefix} 等待游戏加载并进入主界面（最长 {timeoutMs / 1000} 秒）");
            long deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (CopyLatestFrameToWorkBuffer() && _mainInterface.IsMainInterface(_workFrame))
                    return true;
                await Task.Delay(AttemptIntervalMs, ct).ConfigureAwait(false);
            }
            return false;
        }

        /// <summary>
        /// 杀死游戏窗口 2 次仍未进入主界面：最终 ERROR 日志记录「游戏自救失败，程序已停止」并关闭程序。
        /// </summary>
        private void LogFailureAndShutdown()
        {
            // 先停止截图引擎，让它自身的停止日志排在最终失败日志之前
            try { if (_capture.IsRunning) _capture.Stop(); } catch { }

            try
            {
                _log.LogError("游戏自救失败，程序已停止");
                _log.Flush();
            }
            catch { }

            try
            {
                var app = Application.Current;
                if (app == null)
                {
                    _log.LogDebug($"{LogPrefix} 当前不是 WPF 宿主环境，未执行关闭程序");
                    return;
                }

                void Shutdown()
                {
                    try { app.Shutdown(); } catch { }
                }

                if (app.Dispatcher.CheckAccess()) Shutdown();
                else app.Dispatcher.BeginInvoke(new Action(Shutdown));
            }
            catch (Exception ex)
            {
                _log.LogDebug($"{LogPrefix} 关闭程序异常：{ex.GetBaseException().Message}");
            }
        }

        // ───────────── 截图引擎帧缓冲 ─────────────

        private void OnFrameCaptured(Mat frame, long timestampMs)
        {
            if (Volatile.Read(ref _running) == 0 || frame == null || frame.Empty()) return;

            lock (_frameGate)
            {
                if (_pendingFrameMat == null
                    || _pendingFrameMat.Rows != frame.Rows
                    || _pendingFrameMat.Cols != frame.Cols
                    || _pendingFrameMat.Type() != frame.Type())
                {
                    _pendingFrameMat?.Dispose();
                    _pendingFrameMat = new Mat(frame.Rows, frame.Cols, frame.Type());
                }
                frame.CopyTo(_pendingFrameMat);
                _pendingFrameAtMs = timestampMs;
            }
        }

        private void PromotePendingFrame()
        {
            lock (_frameGate)
            {
                if (_pendingFrameMat == null || _pendingFrameAtMs <= 0) return;
                (_pendingFrameMat, _readyFrameMat) = (_readyFrameMat, _pendingFrameMat);
                _readyFrameAtMs = _pendingFrameAtMs;
                _pendingFrameAtMs = 0;
            }
        }

        private async Task<bool> WaitForFreshFrameAsync(int timeoutMs, CancellationToken ct)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (CopyLatestFrameToWorkBuffer()) return true;
                if (Environment.TickCount64 >= deadline) return false;
                await Task.Delay(FramePollIntervalMs, ct).ConfigureAwait(false);
            }
        }

        /// <summary>丢弃缓冲里的旧帧时间戳（杀游戏窗口后调用），避免后续逻辑使用重启前的画面。</summary>
        private void InvalidateBufferedFrames()
        {
            lock (_frameGate)
            {
                _pendingFrameAtMs = 0;
                _readyFrameAtMs = 0;
            }
        }

        private bool CopyLatestFrameToWorkBuffer()
        {
            PromotePendingFrame();
            long minAccept = _minAcceptFrameAtMs;
            lock (_frameGate)
            {
                if (_readyFrameMat == null || _readyFrameMat.Empty() || _readyFrameAtMs <= 0) return false;
                // 只接受动作/重启完成后抓到的帧，避免重复消费动作前的旧帧
                if (_readyFrameAtMs < minAccept) return false;
                if (Environment.TickCount64 - _readyFrameAtMs > FrameStaleMs) return false;

                if (_workFrame == null
                    || _workFrame.IsDisposed
                    || _workFrame.Empty()
                    || _workFrame.Rows != _readyFrameMat.Rows
                    || _workFrame.Cols != _readyFrameMat.Cols
                    || _workFrame.Type() != _readyFrameMat.Type())
                {
                    try { _workFrame?.Dispose(); } catch { }
                    _workFrame = new Mat(_readyFrameMat.Rows, _readyFrameMat.Cols, _readyFrameMat.Type());
                }

                _readyFrameMat.CopyTo(_workFrame);
                return true;
            }
        }

        // ───────────── 日志 / 清理 ─────────────

        private void LogTemplate(
            SelfRescueTemplateDef def,
            SelfRescueTemplateMatcher.TemplateAvailability availability,
            bool found,
            double bestScore,
            TemplateMatchResult? match,
            string unavailableReason)
        {
            if (!_log.VerboseEnabled) return;

            lock (_logGate)
            {
                if (_lastTemplateFound.TryGetValue(def.Id, out bool last) && last == found) return;
                _lastTemplateFound[def.Id] = found;
            }

            if (found)
            {
                var center = match?.Center ?? new OpenCvSharp.Point(-1, -1);
                _log.LogDebug($"{LogPrefix} 找到了：{def.DisplayName} {def.FileName}（相似度 {bestScore:F2}，中心 ({center.X},{center.Y})）");
            }
            else if (availability == SelfRescueTemplateMatcher.TemplateAvailability.Missing)
            {
                _log.LogDebug($"{LogPrefix} 模板不可用：{def.DisplayName} {def.FileName}（模板文件不存在，应放到 {SelfRescueTemplateCatalog.FullPathOf(def)}）");
            }
            else if (availability == SelfRescueTemplateMatcher.TemplateAvailability.Invalid)
            {
                _log.LogDebug($"{LogPrefix} 模板不可用：{def.DisplayName} {def.FileName}（{unavailableReason}）");
            }
            else
            {
                _log.LogDebug($"{LogPrefix} 没找到：{def.DisplayName} {def.FileName}（最高相似度 {bestScore:F2}）");
            }
        }

        private void ResetLogState()
        {
            lock (_logGate) { _lastTemplateFound.Clear(); }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { _capture.FrameMatCaptured -= OnFrameCaptured; } catch { }
            _matcher.Dispose();

            lock (_frameGate)
            {
                _pendingFrameMat?.Dispose();
                _pendingFrameMat = null;
                _readyFrameMat?.Dispose();
                _readyFrameMat = null;
            }
            try { _workFrame?.Dispose(); } catch { }
        }

        private enum PhaseOutcome
        {
            Exhausted,
            EnteredMain,
            TemplateHandled,
            Aborted,
        }

        private enum RescueFlowOutcome
        {
            EnteredMain,
            Exhausted,
            Aborted,
        }

        private enum RescueCheckKind
        {
            FrameUnavailable,
            TemplatesUnavailable,
            NoMatch,
            Main,
            Matched,
        }

        private sealed record RescueCheckResult(
            RescueCheckKind Kind,
            SelfRescueTemplateDef? Template,
            TemplateMatchResult? Match,
            string Message = "")
        {
            public static readonly RescueCheckResult FrameUnavailable = new(RescueCheckKind.FrameUnavailable, null, null);
            public static readonly RescueCheckResult NoMatch = new(RescueCheckKind.NoMatch, null, null);
            public static readonly RescueCheckResult Main = new(RescueCheckKind.Main, null, null);

            public static RescueCheckResult Matched(SelfRescueTemplateDef def, TemplateMatchResult match)
                => new(RescueCheckKind.Matched, def, match);

            public static RescueCheckResult TemplatesUnavailable(string message)
                => new(RescueCheckKind.TemplatesUnavailable, null, null, message);
        }
    }
}