using System.Diagnostics;
using System.Threading;
using OpenCvSharp;
using TrustStar.Helpers.Input;
using TrustStar.Models;
using TrustStar.Services.Capture;
using TrustStar.Services.Implementations;
using TrustStar.Services.InputGuard;
using TrustStar.Services.Interfaces;
using TrustStar.Services.MainInterface;

namespace TrustStar.Services.RealtimeTriggers
{
    /// <summary>
    /// 自动 C 本后台服务（独立于实时触发的模板/坐标状态机）：
    /// 抓包线程只做 0x17/0x18 校验与投递（不阻塞），独立工作线程在开场会话期间以约 4ms 间隔主动抓帧，
    /// 结合像素级人物页检测 + 主界面模板判断 + 光标回中/手动按键检测推进状态机，
    /// 通过 IForegroundInputGuard 发送物理面板键（按下后自动抬起，不修改游戏键位）。
    /// 只在 DEBUG 记录识别/动作细节（不新增 INFO），需要用户处理的失败写 WARN。
    /// </summary>
    public sealed class DungeonOpeningService : IDungeonOpeningService, ICaptureBusinessModule, IDisposable
    {
        private const string TriggerDemandOwner = "DungeonOpening";
        private const string LogPrefix = "[自动C本]";
        private const double PollIntervalMs = 4.0;
        private const int PressTimeoutMs = 150;
        private const double ManualKeyIgnoreMs = 10.0;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();

        private sealed class ActiveSession
        {
            public ActiveSession(DungeonOpeningSessionSpec spec, DungeonOpeningStateMachine machine, ushort virtualKey, int firstDelayMs)
            {
                Spec = spec;
                Machine = machine;
                VirtualKey = virtualKey;
                FirstDelayMs = firstDelayMs;
            }

            public DungeonOpeningSessionSpec Spec { get; }
            public DungeonOpeningStateMachine Machine { get; }
            public ushort VirtualKey { get; }
            public int FirstDelayMs { get; }
        }

        private readonly IConfigService _config;
        private readonly IDpsEngine _dps;
        private readonly ICaptureEngineService _capture;
        private readonly IGameWindowBindingService _window;
        private readonly IForegroundInputGuard _guard;
        private readonly IRenderContextManager _renderCtx;
        private readonly IMainInterfaceService _mainInterface;
        private readonly CaptureBusinessLifecycleService _lifecycle;
        private readonly ILogService _log;

        private readonly object _gate = new();
        private readonly AutoResetEvent _wake = new(false);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loopTask;
        private readonly DungeonOpeningTracker _tracker = new();

        private ActiveSession? _activeSession;
        private bool _enabled;
        private bool _disposed;
        private string _statusText = "未启用";
        private ushort _latchedVirtualKey = DungeonOpeningKeyCatalog.GetVirtualKey(DungeonOpeningKeyCatalog.DefaultKey);
        private int _latchedFirstDelayMs;
        private double _ignoreManualUntilMs;

        public DungeonOpeningService(
            IConfigService config,
            IDpsEngine dps,
            ICaptureEngineService capture,
            IGameWindowBindingService window,
            IForegroundInputGuard guard,
            IRenderContextManager renderCtx,
            IMainInterfaceService mainInterface,
            CaptureBusinessLifecycleService lifecycle,
            ILogService log)
        {
            _config = config;
            _dps = dps;
            _capture = capture;
            _window = window;
            _guard = guard;
            _renderCtx = renderCtx;
            _mainInterface = mainInterface;
            _lifecycle = lifecycle;
            _log = log;

            _enabled = _config.Current.RealtimeDungeonOpeningEnabled;
            _statusText = _enabled ? "等待抓包启动" : "未启用";
            if (_enabled)
            {
                _capture.SetTriggerDemand(TriggerDemandOwner, true);
                _statusText = BuildIdleStatusLocked();
            }

            _dps.DungeonFlowUpdated += OnDungeonFlowUpdated;
            _dps.SceneContextReset += OnSceneContextReset;
            _dps.StateChanged += OnDpsStateChanged;
            _window.BindingChanged += OnWindowBindingChanged;
            _config.Changed += OnConfigChanged;
            _lifecycle.Register(this);
            _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
        }

        public string BusinessName => "自动 C 本";

        public string StatusText
        {
            get
            {
                lock (_gate) return _statusText;
            }
        }

        public event Action? StatusChanged;

        public string CheckGameInterface()
        {
            if (!_capture.IsRunning) return "截图引擎未运行";
            Mat? raw = null;
            Mat? normalized = null;
            try
            {
                raw = _capture.CaptureOneFrame();
                if (raw == null || raw.Empty()) return "未能抓取游戏画面";
                Mat frame = raw;
                if (raw.Width != DungeonOpeningPanelDetector.BaseWidth || raw.Height != DungeonOpeningPanelDetector.BaseHeight)
                {
                    normalized = _renderCtx.SyncRenderFrame(raw);
                    if (normalized == null || normalized.Empty()) return "画面尺寸异常，无法确认";
                    frame = normalized;
                }
                if (DungeonOpeningPanelDetector.IsPanelOpen(frame)) return "人物页已打开";
                if (_mainInterface.IsMainInterface(frame)) return "主界面";
                return "无法确认界面（自定义布局、掉帧或遮挡）";
            }
            finally
            {
                normalized?.Dispose();
                raw?.Dispose();
            }
        }

        private static double NowMs() => Clock.Elapsed.TotalMilliseconds;

        /// <summary>抓包线程回调：只做校验、投递与状态更新，不抓帧、不按键、不阻塞。</summary>
        private void OnDungeonFlowUpdated(DungeonFlowEvent evt)
        {
            if (evt == null) return;
            double now = NowMs();
            string? statusToSet = null;
            string? debugMessage = null;
            bool signalWorker = false;

            lock (_gate)
            {
                if (_disposed || !_enabled) return;
                var cfg = _config.Current;

                // 场景全量/场景切换：旧场次仍在处理时立即中止，交给后面的 tracker 重新判断
                if (_activeSession != null
                    && (evt.Kind == DungeonFlowKind.SceneReset
                        || evt.Kind == DungeonFlowKind.CaptureReset
                        || (evt.Kind == DungeonFlowKind.FullSync && evt.SceneId > 0 && evt.SceneId != _activeSession.Spec.SceneId)))
                {
                    string abortStatus = evt.Kind == DungeonFlowKind.FullSync ? "副本场景已切换，已中止操作" : "切场，已中止操作";
                    _activeSession = null;
                    statusToSet = abortStatus;
                    debugMessage = $"{LogPrefix} 场景变化，已中止当前场次（event={evt.Kind} scene={evt.SceneId}）";
                }

                var decision = _tracker.Accept(evt, now);
                switch (decision.Kind)
                {
                    case DungeonOpeningDecisionKind.ReadyLatched:
                        _latchedVirtualKey = DungeonOpeningKeyCatalog.GetVirtualKey(cfg.RealtimeDungeonOpeningKey);
                        _latchedFirstDelayMs = DungeonOpeningKeyCatalog.NormalizeFirstDelay(cfg.RealtimeDungeonOpeningFirstDelayMs);
                        if (_activeSession == null)
                        {
                            statusToSet = "读秒中，等待开场";
                            string keyLabel = DungeonOpeningKeyCatalog.GetLabel(_latchedVirtualKey);
                            debugMessage = $"{LogPrefix} 已读秒 scene={evt.SceneId} ready_s={evt.ReadySeconds?.ToString() ?? "-"} 面板键={keyLabel} 首按延迟={_latchedFirstDelayMs}ms";
                        }
                        break;

                    case DungeonOpeningDecisionKind.StartOpening:
                        if (decision.Session is { } spec)
                        {
                            var machine = new DungeonOpeningStateMachine(spec, _latchedFirstDelayMs);
                            _activeSession = new ActiveSession(spec, machine, _latchedVirtualKey, _latchedFirstDelayMs);
                            statusToSet = "已开场，处理中";
                            signalWorker = true;
                            string keyLabel = DungeonOpeningKeyCatalog.GetLabel(_latchedVirtualKey);
                            debugMessage = $"{LogPrefix} 有效开场 scene={spec.SceneId} 读秒间隔={spec.GapMs:F0}ms ready_s={spec.ReadySeconds} play_s={spec.PlaySeconds} 面板键={keyLabel} 首按延迟={_latchedFirstDelayMs}ms";
                        }
                        break;

                    case DungeonOpeningDecisionKind.Cancelled:
                        if (!string.IsNullOrEmpty(decision.Reason))
                            debugMessage = $"{LogPrefix} {decision.Reason}（event={evt.Kind} scene={evt.SceneId} phase={evt.Phase?.ToString() ?? "-"}）";
                        if (_activeSession == null && statusToSet == null)
                            statusToSet = BuildIdleStatusLocked();
                        break;
                }
            }

            if (debugMessage != null) _log.LogDebug(debugMessage);
            if (statusToSet != null) SetStatus(statusToSet);
            if (signalWorker) _wake.Set();
        }

        private void OnSceneContextReset()
        {
            if (_disposed) return;
            string? status = null;
            bool hadActive;
            lock (_gate)
            {
                hadActive = _activeSession != null;
                _activeSession = null;
                _tracker.ResetAll();
                if (hadActive)
                    status = "切场或抓包状态重置，已中止操作";
                else if (_enabled)
                    status = BuildIdleStatusLocked();
            }
            if (hadActive) _log.LogDebug($"{LogPrefix} 场景上下文重置，已中止当前场次");
            if (status != null) SetStatus(status);
            _wake.Set();
        }

        private void OnDpsStateChanged()
        {
            if (_disposed) return;
            bool hadActive;
            lock (_gate)
            {
                hadActive = _activeSession != null && !_dps.IsCapturing;
                if (hadActive)
                {
                    _activeSession = null;
                    _tracker.ResetAll();
                }
            }
            if (hadActive) _log.LogDebug($"{LogPrefix} 抓包已停止，已中止当前场次");
            RefreshIdleStatus(forceStatus: hadActive ? "抓包已停止，已中止操作" : null);
        }

        private void OnWindowBindingChanged()
        {
            if (_disposed) return;
            bool hadActive;
            lock (_gate)
            {
                if (!_enabled || _activeSession == null) return;
                hadActive = true;
                _activeSession = null;
                _tracker.MarkSessionEnded();
            }
            if (hadActive)
            {
                _log.LogDebug($"{LogPrefix} 游戏窗口绑定变化，已中止当前场次");
                SetStatus("游戏窗口已变化，已中止操作");
                _wake.Set();
            }
        }

        private void OnConfigChanged()
        {
            if (_disposed) return;
            bool enabled = _config.Current.RealtimeDungeonOpeningEnabled;
            bool changed;
            lock (_gate)
            {
                changed = _enabled != enabled;
                if (changed)
                {
                    _enabled = enabled;
                    if (!enabled)
                    {
                        _activeSession = null;
                        _tracker.ResetAll();
                    }
                }
            }
            if (!changed) return;

            if (enabled)
            {
                _capture.SetTriggerDemand(TriggerDemandOwner, true);
                RefreshIdleStatus();
                _log.LogDebug($"{LogPrefix} 已开启，等待进本读秒");
            }
            else
            {
                _capture.SetTriggerDemand(TriggerDemandOwner, false);
                SetStatus("未启用");
                _log.LogDebug($"{LogPrefix} 已关闭");
            }
            _wake.Set();
        }

        private void RefreshIdleStatus(string? forceStatus = null)
        {
            string status;
            lock (_gate)
            {
                if (forceStatus != null) status = forceStatus;
                else if (!_enabled) status = "未启用";
                else if (_activeSession != null) return;
                else status = BuildIdleStatusLocked();
            }
            SetStatus(status);
        }

        private string BuildIdleStatusLocked()
        {
            if (!_enabled) return "未启用";
            if (_activeSession != null) return "已开场，处理中";
            if (!_dps.IsCapturing) return "等待抓包启动";
            return _tracker.HasPendingReady ? "读秒中，等待开场" : "等待读秒";
        }

        private void SetStatus(string text)
        {
            bool changed;
            lock (_gate)
            {
                if (_statusText == text) return;
                _statusText = text;
                changed = true;
            }
            if (!changed) return;
            try
            {
                StatusChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _log.LogError($"{LogPrefix} 状态通知订阅方异常：{ex.GetType().Name}: {ex.Message}");
                _log.LogDebug($"{LogPrefix} 状态通知异常堆栈：{ex}");
            }
        }

        private async Task RunLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                ActiveSession? session;
                lock (_gate) session = _activeSession;
                if (session == null)
                {
                    try
                    {
                        _wake.WaitOne(200);
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    continue;
                }

                try
                {
                    double tickStart = NowMs();
                    var observation = BuildObservation(session, tickStart, out bool windowUnavailable, out string windowError);
                    if (windowUnavailable)
                    {
                        AbortSession(session, windowError);
                        continue;
                    }

                    DungeonOpeningAction action;
                    bool finished = false;
                    lock (_gate)
                    {
                        if (_activeSession != session) continue;
                        action = session.Machine.Tick(tickStart, observation);
                        if (action.Kind == DungeonOpeningActionKind.Finish)
                        {
                            finished = true;
                            if (_activeSession == session)
                            {
                                _activeSession = null;
                                _tracker.MarkSessionEnded();
                            }
                        }
                    }

                    if (finished)
                    {
                        PublishResult(session);
                        continue;
                    }
                    if (action.Kind is DungeonOpeningActionKind.PressOpen or DungeonOpeningActionKind.PressReopen
                        or DungeonOpeningActionKind.PressClose or DungeonOpeningActionKind.PressCloseRetry)
                    {
                        ExecutePress(session, action.Kind, ct);
                        continue;
                    }

                    SpinUntilNextPoll(tickStart, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // 独立后台任务最外层兜底：记录错误、清理本场状态，不伪造成功
                    _log.LogError($"{LogPrefix} 本场处理异常：{ex.GetType().Name}: {ex.Message}");
                    _log.LogDebug($"{LogPrefix} 本场处理异常堆栈：{ex}");
                    AbortSession(session, "本场操作异常，已停止");
                    // 避免异常后立即以毫秒级频率重试同一故障：短暂退避
                    try { ct.WaitHandle.WaitOne(50); }
                    catch (ObjectDisposedException) { break; }
                }
            }
        }

        private static void SpinUntilNextPoll(double tickStartMs, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && NowMs() - tickStartMs < PollIntervalMs)
                Thread.SpinWait(64);
        }

        private DungeonOpeningObservation BuildObservation(
            ActiveSession session,
            double nowMs,
            out bool windowUnavailable,
            out string windowError)
        {
            windowUnavailable = false;
            windowError = string.Empty;

            IntPtr hwnd = _window.Handle;
            WindowClientBounds bounds = _window.ClientBounds;
            bool visible = _window.IsBound && _window.IsGameVisible && hwnd != IntPtr.Zero
                           && bounds.Width > 0 && bounds.Height > 0;
            if (!visible)
            {
                windowUnavailable = true;
                windowError = "游戏窗口不可用，已停止";
                return default;
            }

            bool foreground = _window.IsGameForeground;
            bool geometryOk = bounds.Width >= 960 && bounds.Height >= 540
                              && Math.Abs(bounds.Width / (double)bounds.Height - 16.0 / 9.0) <= 0.025;

            bool cursorLocked = false;
            if (geometryOk && Win32Input.GetCursorPos(out Win32Input.POINT cursor))
            {
                double centerX = bounds.Left + bounds.Width / 2.0;
                double centerY = bounds.Top + bounds.Height / 2.0;
                cursorLocked = Math.Abs(cursor.X - centerX) <= 3.0 && Math.Abs(cursor.Y - centerY) <= 3.0;
            }

            bool manualKeyDown;
            ushort vk = session.VirtualKey;
            if (nowMs >= _ignoreManualUntilMs)
            {
                short state = Win32Input.GetAsyncKeyState(vk);
                manualKeyDown = (state & 0x8000) != 0 || (state & 0x0001) != 0;
            }
            else
            {
                // 自己注入的按键：只消费按下沿，不算玩家手动按键
                _ = Win32Input.GetAsyncKeyState(vk);
                manualKeyDown = false;
            }

            bool needMainCheck;
            lock (_gate)
            {
                needMainCheck = _activeSession == session && session.Machine.NeedsMainInterfaceCheck(nowMs);
            }

            bool captureValid = false;
            var screen = DungeonOpeningScreenObservation.Unclear;
            Mat? raw = null;
            Mat? normalized = null;
            try
            {
                raw = _capture.CaptureOneFrame();
                if (raw != null && !raw.Empty())
                {
                    Mat frame = raw;
                    if (raw.Width != DungeonOpeningPanelDetector.BaseWidth || raw.Height != DungeonOpeningPanelDetector.BaseHeight)
                    {
                        normalized = _renderCtx.SyncRenderFrame(raw);
                        if (normalized != null && !normalized.Empty()) frame = normalized;
                        else frame = raw;
                    }

                    if (!frame.Empty() && frame.Width >= DungeonOpeningPanelDetector.MinFrameWidth
                        && frame.Height >= DungeonOpeningPanelDetector.MinFrameHeight)
                    {
                        captureValid = true;
                        if (DungeonOpeningPanelDetector.IsPanelOpen(frame))
                        {
                            screen = DungeonOpeningScreenObservation.PanelOpen;
                        }
                        else if (needMainCheck)
                        {
                            screen = _mainInterface.IsMainInterface(frame)
                                ? DungeonOpeningScreenObservation.MainInterface
                                : DungeonOpeningScreenObservation.Unclear;
                        }
                        else
                        {
                            screen = DungeonOpeningScreenObservation.NotPanel;
                        }
                    }
                }
            }
            finally
            {
                normalized?.Dispose();
                raw?.Dispose();
            }

            return new DungeonOpeningObservation(foreground, geometryOk, captureValid, cursorLocked, manualKeyDown, screen);
        }

        private void ExecutePress(ActiveSession session, DungeonOpeningActionKind kind, CancellationToken ct)
        {
            string actionName = kind switch
            {
                DungeonOpeningActionKind.PressOpen => "打开人物页",
                DungeonOpeningActionKind.PressReopen => "补开人物页",
                DungeonOpeningActionKind.PressClose => "关闭人物页",
                _ => "补关人物页"
            };

            IntPtr hwnd = _window.Handle;
            ushort vk = session.VirtualKey;
            bool sent = false;
            // 先消费上一次残留的按下沿，避免把脚本自己的按键误判成手动抢按
            _ = Win32Input.GetAsyncKeyState(vk);
            try
            {
                using var pressCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                pressCts.CancelAfter(PressTimeoutMs);
                sent = hwnd != IntPtr.Zero && _guard.TryPressKey(hwnd, vk, pressCts.Token);
            }
            catch (OperationCanceledException)
            {
                sent = false;
            }

            // 按键内部已同步按下并抬起；再次消费按下沿并在极短窗口内忽略自己的按键
            _ = Win32Input.GetAsyncKeyState(vk);
            double afterMs = NowMs();
            _ignoreManualUntilMs = afterMs + ManualKeyIgnoreMs;

            bool finished;
            lock (_gate)
            {
                if (_activeSession != session) return;
                session.Machine.OnPressResult(sent, afterMs);
                finished = session.Machine.IsFinished;
                if (finished)
                {
                    _activeSession = null;
                    _tracker.MarkSessionEnded();
                }
            }

            string keyLabel = DungeonOpeningKeyCatalog.GetLabel(session.VirtualKey);
            _log.LogDebug($"{LogPrefix} 面板键 {actionName} {(sent ? "已发送" : "发送失败")}（{keyLabel}，累计请求 {session.Machine.Presses} 次）");

            if (finished) PublishResult(session);
        }

        private void AbortSession(ActiveSession session, string status)
        {
            bool removed;
            lock (_gate)
            {
                removed = _activeSession == session;
                if (removed)
                {
                    _activeSession = null;
                    _tracker.MarkSessionEnded();
                }
            }
            if (!removed) return;
            _log.LogDebug($"{LogPrefix} 中止：{status}");
            SetStatus(status);
        }

        private void PublishResult(ActiveSession session)
        {
            var result = session.Machine.Result;
            if (result == null) return;
            string detail = $"{LogPrefix} 场次结束：{result.Status}（按键 {result.Presses} 次，补开={result.ReopenUsed}，共用机会已用={result.ReopenAndCloseShareSpent}，手动按键={result.ManualKeyDetected}）";
            _log.LogDebug(detail);
            if (result.StillOpenAtEnd)
                _log.LogWarning($"{LogPrefix} {result.Status}");
            SetStatus(result.Status);
        }

        public bool StopForCaptureEngineStopped()
        {
            bool wasEnabled;
            bool hadActive;
            lock (_gate)
            {
                if (_disposed) return false;
                wasEnabled = _enabled;
                hadActive = _activeSession != null;
                _enabled = false;
                _activeSession = null;
                _tracker.ResetAll();
            }

            bool changedConfig = false;
            var cfg = _config.Current;
            if (cfg.RealtimeDungeonOpeningEnabled)
            {
                cfg.RealtimeDungeonOpeningEnabled = false;
                changedConfig = true;
            }
            if (changedConfig)
            {
                try
                {
                    _config.Save();
                }
                catch (Exception ex)
                {
                    _log.LogError($"{LogPrefix} 截图引擎停止时保存配置失败：{ex.GetType().Name}: {ex.Message}");
                    _log.LogDebug($"{LogPrefix} 保存配置异常堆栈：{ex}");
                }
            }
            _capture.SetTriggerDemand(TriggerDemandOwner, false);
            if (wasEnabled || hadActive)
            {
                _log.LogDebug($"{LogPrefix} 截图引擎已停止，自动 C 本已停用");
                SetStatus("已停止（截图引擎已停止）");
            }
            _wake.Set();
            return wasEnabled || hadActive;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _activeSession = null;
            }
            try { _lifecycle.Unregister(this); }
            catch (Exception ex) { _log.LogError($"{LogPrefix} 注销截图业务模块失败：{ex.GetType().Name}: {ex.Message}"); }
            try { _dps.DungeonFlowUpdated -= OnDungeonFlowUpdated; } catch (Exception ex) { _log.LogError($"{LogPrefix} 退订副本流程事件失败：{ex.GetType().Name}: {ex.Message}"); }
            try { _dps.SceneContextReset -= OnSceneContextReset; } catch (Exception ex) { _log.LogError($"{LogPrefix} 退订场景重置事件失败：{ex.GetType().Name}: {ex.Message}"); }
            try { _dps.StateChanged -= OnDpsStateChanged; } catch (Exception ex) { _log.LogError($"{LogPrefix} 退订抓包状态事件失败：{ex.GetType().Name}: {ex.Message}"); }
            try { _window.BindingChanged -= OnWindowBindingChanged; } catch (Exception ex) { _log.LogError($"{LogPrefix} 退订窗口绑定事件失败：{ex.GetType().Name}: {ex.Message}"); }
            try { _config.Changed -= OnConfigChanged; } catch (Exception ex) { _log.LogError($"{LogPrefix} 退订配置变化事件失败：{ex.GetType().Name}: {ex.Message}"); }
            try { _capture.SetTriggerDemand(TriggerDemandOwner, false); } catch (Exception ex) { _log.LogError($"{LogPrefix} 释放抓帧需求失败：{ex.GetType().Name}: {ex.Message}"); }
            _cts.Cancel();
            _wake.Set();
            try
            {
                if (!_loopTask.Wait(TimeSpan.FromSeconds(1)))
                    _log.LogDebug($"{LogPrefix} 工作线程未在 1 秒内退出");
            }
            catch (AggregateException ex)
            {
                _log.LogError($"{LogPrefix} 工作线程退出异常：{ex.GetBaseException().GetType().Name}: {ex.GetBaseException().Message}");
            }
            _cts.Dispose();
            _wake.Dispose();
        }
    }
}
