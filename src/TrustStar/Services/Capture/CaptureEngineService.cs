using System.Windows.Media.Imaging;
using OpenCvSharp;
using TrustStar.Helpers;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Capture
{
    /// <summary>
    /// 《星痕共鸣》截图引擎调度：复用 TrustNTE 的 WGC/PrintWindow/DXGI/BitBlt/DWM 五档抓帧实现。
    /// 抓帧和 Mat→BitmapSource 都在后台线程完成；预览/画中画只接收已 Freeze 的帧。
    /// </summary>
    public sealed class CaptureEngineService : ICaptureEngineService
    {
        private readonly ILogService _log;
        private readonly IRenderContextManager _renderCtx;
        private readonly ScreenCapturer _capturer = new();
        private readonly GameWindowKeepAlive _windowKeepAlive;
        private readonly object _captureLock = new();
        private readonly object _stateLock = new();
        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private volatile string _mode = ScreenCapturer.DefaultMode;
        // 抓帧循环最近一次已按模式释放过会话的引擎；运行中切换模式时据此立即停掉旧引擎，不等下一次抓帧
        private volatile string _lastAppliedMode = ScreenCapturer.DefaultMode;
        private volatile int _intervalMs = 50;
        private const int PreviewFrameIntervalMs = 80;
        // 停止收尾兜底：等待抓帧循环退出的上限，以及释放会话前等待抓帧锁的上限。
        // 超时只记录 ERROR 并恢复可启动状态，绝不让引擎永久停在“停止中”。
        private const int StopWatchdogMs = 5000;
        private const int StopReleaseLockWaitMs = 1000;
        private volatile bool _previewDemand;
        private volatile bool _triggerDemand;
        // 多个业务共用抓帧需求：按来源分别登记，避免后写的一方把别人的需求冲掉
        private readonly object _triggerDemandLock = new();
        private readonly HashSet<string> _triggerDemandOwners = new(StringComparer.Ordinal);
        private bool _legacyTriggerDemand;
        private long _lastPreviewFrameMs;
        private volatile bool _isRunning;
        private volatile bool _isStopping;
        // 停止收尾完成信号：收尾期间点了启动时，界面可以等待它结束后自动补一次启动
        private TaskCompletionSource<bool>? _stopCompletedTcs;
        private IntPtr _gameWindowHandle;
        private long _lastWindowCheckMs;
        private int _lastViewportWidth;
        private int _lastViewportHeight;
        private long _lastResizeLogMs;
        private bool _disposed;

        public bool IsRunning => _isRunning;
        public bool IsStopping => _isStopping;
        public IntPtr GameWindowHandle => _gameWindowHandle;
        public bool PreviewDemand
        {
            get => _previewDemand;
            set
            {
                if (value && !_previewDemand) _lastPreviewFrameMs = 0;
                _previewDemand = value;
            }
        }
        public bool TriggerDemand
        {
            get => _triggerDemand;
            set
            {
                lock (_triggerDemandLock)
                {
                    _legacyTriggerDemand = value;
                    RefreshTriggerDemandLocked();
                }
            }
        }

        public void SetTriggerDemand(string owner, bool on)
        {
            if (string.IsNullOrWhiteSpace(owner)) return;
            lock (_triggerDemandLock)
            {
                if (on) _triggerDemandOwners.Add(owner);
                else _triggerDemandOwners.Remove(owner);
                RefreshTriggerDemandLocked();
            }
        }

        private void RefreshTriggerDemandLocked() =>
            _triggerDemand = _legacyTriggerDemand || _triggerDemandOwners.Count > 0;

        public event Action<BitmapSource, long>? FrameCaptured;
        public event Action<Mat, long>? FrameMatCaptured;
        public event Action? StateChanged;
        public event Action? Stopping;

        public CaptureEngineService(ILogService log, IRenderContextManager renderCtx)
        {
            _log = log;
            _renderCtx = renderCtx;
            _windowKeepAlive = new GameWindowKeepAlive(log);
        }

        public bool Start()
        {
            if (_isRunning) return true;

            IntPtr hwnd = GameWindowFinder.FindGameWindow();
            if (hwnd == IntPtr.Zero)
            {
                _log.LogWarning("[截图引擎] 未找到《星痕共鸣》游戏窗口：请先打开游戏（进程 Star，窗口类 UnityWndClass）");
                return false;
            }

            bool rejectedStopping = false;
            lock (_stateLock)
            {
                if (_isRunning) return true;
                // 停止流程还没收尾时不允许重新启动，避免停止到一半又被业务模块拉起
                if (_isStopping)
                {
                    rejectedStopping = true;
                }
                else
                {
                    _gameWindowHandle = hwnd;
                    _lastWindowCheckMs = Environment.TickCount64;
                    _lastViewportWidth = 0;
                    _lastViewportHeight = 0;
                    _cts = new CancellationTokenSource();
                    _isRunning = true;
                    _lastAppliedMode = _mode;
                    _windowKeepAlive.Start(hwnd);
                    _loopTask = Task.Run(() => CaptureLoopAsync(_cts.Token));
                }
            }
            if (rejectedStopping)
            {
                // 旧实现这里静默返回 false，界面会误报“未找到游戏窗口”，日志里也看不到被拒绝的原因
                _log.LogWarning("[截图引擎] 上一次停止仍在收尾，暂时无法启动");
                return false;
            }
            _log.LogInfo($"[截图引擎] 启动：{ScreenCapturer.DescribeEngine(_mode)}");
            _log.LogDebug($"[截图引擎] 启动参数：抓帧间隔 {_intervalMs}ms，窗口=0x{hwnd:X}，窗口保活已启用");
            try { StateChanged?.Invoke(); }
            catch (Exception ex) { _log.LogDebug($"[截图引擎] 启动状态回调异常：{ex.Message}"); }
            return true;
        }

        public void Stop() => StopCore(notifyBusiness: true);

        /// <summary>
        /// 等待进行中的停止收尾结束；未在停止中或收尾完成返回 true，超过 timeoutMs 仍未完成返回 false。
        /// </summary>
        public async Task<bool> WaitForStopCompletedAsync(int timeoutMs)
        {
            if (timeoutMs < 0) throw new ArgumentOutOfRangeException(nameof(timeoutMs));

            Task<bool>? waitTask;
            lock (_stateLock)
            {
                if (!_isStopping) return true;
                waitTask = _stopCompletedTcs?.Task;
            }
            if (waitTask == null) return !_isStopping;
            if (timeoutMs == 0) return waitTask.IsCompleted;

            Task finished = await Task.WhenAny(waitTask, Task.Delay(timeoutMs)).ConfigureAwait(false);
            return ReferenceEquals(finished, waitTask);
        }

        private void StopCore(bool notifyBusiness)
        {
            CancellationTokenSource? cts;
            Task? loopTask;
            lock (_stateLock)
            {
                if (!_isRunning) return;
                _isRunning = false;
                _isStopping = true;
                cts = _cts;
                loopTask = _loopTask;
                _stopCompletedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            // 手动/业务停止时先通知所有业务模块立即终止：避免停止等待期间又被业务自动拉起
            if (notifyBusiness)
            {
                try { Stopping?.Invoke(); } catch (Exception ex) { _log.LogDebug($"[截图引擎] 停止业务通知异常：{ex.Message}"); }
            }

            // 释放窗口保活任务，停止后不再强制还原游戏窗口，也不再占用保活线程
            _windowKeepAlive.Stop();
            try { cts?.Cancel(); } catch (Exception ex) { _log.LogDebug($"[截图引擎] 取消抓帧令牌异常：{ex.Message}"); }

            // 抓帧循环已经退出就同步收尾；否则交给后台等循环退出后再释放会话，绝不在调用线程（通常是 UI 线程）上阻塞等待。
            // 旧实现在 UI 线程 Wait(1500ms)：既卡界面，超时后的收尾又挂在无人观察的 ContinueWith 上，一旦卡住就永久停在“停止中”。
            if (loopTask is null || loopTask.IsCompleted)
            {
                CompleteStop(cts, notifyBusiness);
                return;
            }
            _ = CompleteStopAfterLoopAsync(loopTask, cts, notifyBusiness);
        }

        /// <summary>后台等待抓帧循环退出后完成停止收尾；带看门狗，超时强制恢复可启动状态并记录 ERROR，防止永久卡在“停止中”。</summary>
        private async Task CompleteStopAfterLoopAsync(Task loopTask, CancellationTokenSource? cts, bool notifyBusiness)
        {
            try
            {
                Task finished = await Task.WhenAny(loopTask, Task.Delay(StopWatchdogMs)).ConfigureAwait(false);
                if (ReferenceEquals(finished, loopTask))
                {
                    try { await loopTask.ConfigureAwait(false); }
                    catch (Exception ex) { _log.LogDebug($"[截图引擎] 抓帧循环结束异常：{ex.Message}"); }
                }
                else
                {
                    _log.LogError($"[截图引擎] 停止收尾超时（{StopWatchdogMs}ms）：抓帧循环仍未退出，已强制恢复可启动状态");
                }
            }
            catch (Exception ex)
            {
                _log.LogError($"[截图引擎] 等待抓帧循环退出异常：{ex.Message}");
            }

            try { CompleteStop(cts, notifyBusiness); }
            catch (Exception ex) { _log.LogError($"[截图引擎] 停止收尾异常：{ex.Message}"); }
        }

        private void CompleteStop(CancellationTokenSource? cts, bool notifyBusiness)
        {
            try
            {
                bool lockTaken = false;
                try
                {
                    lockTaken = Monitor.TryEnter(_captureLock, StopReleaseLockWaitMs);
                    if (lockTaken)
                    {
                        try { _capturer.Release(); }
                        catch (Exception ex) { _log.LogError($"[截图引擎] 释放截图会话异常：{ex.Message}"); }
                    }
                    else
                    {
                        // 抓帧循环卡在 Capture 里占着抓帧锁时不再无限等待：跳过释放并恢复可启动状态，避免整个引擎永久报废
                        _log.LogError($"[截图引擎] 等待抓帧锁超时（{StopReleaseLockWaitMs}ms），已跳过本次截图会话释放");
                    }
                }
                finally
                {
                    if (lockTaken) Monitor.Exit(_captureLock);
                }
            }
            finally
            {
                // 无论释放成功、抛异常还是超时，停止中标志都必须复位，否则之后所有 Start 都会被拒绝（表现为点击启动无响应）
                try { cts?.Dispose(); }
                catch (Exception ex) { _log.LogDebug($"[截图引擎] 释放取消令牌异常：{ex.Message}"); }

                TaskCompletionSource<bool>? completedTcs;
                lock (_stateLock)
                {
                    _cts = null;
                    _loopTask = null;
                    _gameWindowHandle = IntPtr.Zero;
                    _isStopping = false;
                    completedTcs = _stopCompletedTcs;
                    _stopCompletedTcs = null;
                }
                completedTcs?.TrySetResult(true);
            }

            if (!notifyBusiness) return;
            _log.LogInfo("[截图引擎] 已停止，窗口保活与业务模块均已释放");
            try { StateChanged?.Invoke(); }
            catch (Exception ex) { _log.LogDebug($"[截图引擎] 停止状态回调异常：{ex.Message}"); }
        }

        /// <summary>
        /// 主动抓取一帧：只取当前一帧，不依赖预览/实时触发订阅；返回三通道 BGR Mat，所有权归调用方。
        /// </summary>
        public Mat? CaptureOneFrame()
        {
            if (!_isRunning) return null;
            IntPtr hwnd = _gameWindowHandle;
            if (hwnd == IntPtr.Zero || !GameWindowFinder.IsWindowAlive(hwnd)) return null;
            Mat? mat;
            lock (_captureLock)
            {
                if (!_isRunning) return null;
                mat = _capturer.Capture(hwnd, _mode);
            }
            if (mat == null || mat.Empty())
            {
                mat?.Dispose();
                return null;
            }
            return mat;
        }

        public void UpdateCaptureMode(string mode)
        {
            _mode = ScreenCapturer.NormalizeMode(mode);
            _log.LogInfo($"[设置] {ScreenCapturer.DescribeEngine(mode)} 截图引擎{(IsRunning ? "已生效" : "已切换（下次启动生效）")}");
        }

        public void UpdateInterval(int ms)
        {
            _intervalMs = Math.Clamp(ms, 10, 5000);
        }

        private async Task CaptureLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    // 运行中切换抓帧引擎：即使当前没有预览/实时触发需求，也要立刻释放旧引擎常驻会话，
                    // 避免 WGC 帧池或 DWM 表面在切走后继续后台空转；调用方与抓帧共用抓帧锁串行访问。
                    string mode = _mode;
                    if (!string.Equals(mode, _lastAppliedMode, StringComparison.Ordinal))
                    {
                        lock (_captureLock)
                        {
                            _capturer.ReleaseInactiveEngines(mode);
                            _lastAppliedMode = mode;
                        }
                        _log.LogDebug($"[截图引擎] 运行中热切换抓帧引擎：{ScreenCapturer.DescribeEngine(mode)}");
                    }

                    long now = Environment.TickCount64;
                    if (_gameWindowHandle == IntPtr.Zero || now - _lastWindowCheckMs >= 1000)
                    {
                        _lastWindowCheckMs = now;
                        IntPtr oldHandle = _gameWindowHandle;
                        if (!GameWindowFinder.IsWindowAlive(oldHandle))
                        {
                            IntPtr newHandle = GameWindowFinder.FindGameWindow();
                            _gameWindowHandle = newHandle;
                            if (newHandle != IntPtr.Zero && newHandle != oldHandle)
                            {
                                _windowKeepAlive.UpdateTarget(newHandle);
                                _log.LogDebug("[截图引擎] 游戏窗口句柄已更新，窗口保活已跟随");
                                _log.LogDebug($"[截图引擎] 新窗口句柄=0x{newHandle.ToInt64():X}");
                            }
                        }
                    }

                    if (_gameWindowHandle != IntPtr.Zero && (_previewDemand || _triggerDemand))
                    {
                        Mat? mat;
                        lock (_captureLock)
                        {
                            mat = _capturer.Capture(_gameWindowHandle, _mode);
                        }
                        if (mat != null)
                        {
                            Mat? standard = null;
                            try
                            {
                                if (token.IsCancellationRequested) break;
                                if (!mat.Empty())
                                {
                                    UpdateViewportContext(_gameWindowHandle, mat);

                                    // 已是 1080P 标准帧时直接接管所有权，避免整帧克隆；否则缩放到标准帧
                                    if (mat.Width == RenderContextManager.BaseWidth && mat.Height == RenderContextManager.BaseHeight)
                                    {
                                        standard = mat;
                                        mat = null;
                                    }
                                    else
                                    {
                                        standard = _renderCtx.SyncRenderFrame(mat);
                                    }

                                    long shotAtMs = Environment.TickCount64;
                                    // 实时触发直接消费 BGR Mat：订阅方在回调内复制到复用缓冲，彻底省掉每帧 Mat→BitmapSource→BGR 的往返和 LOH 分配。
                                    if (_triggerDemand)
                                    {
                                        try { FrameMatCaptured?.Invoke(standard, shotAtMs); }
                                        catch (Exception ex) { _log.LogDebug($"[截图引擎] 实时触发帧回调异常：{ex.Message}"); }
                                    }

                                    // 只有预览/画中画可见时才转 WPF 位图，并限制到约 12.5 FPS，避免后台挂机持续分配整帧像素数组。
                                    if (_previewDemand && shotAtMs - _lastPreviewFrameMs >= PreviewFrameIntervalMs)
                                    {
                                        _lastPreviewFrameMs = shotAtMs;
                                        var bmp = ImageHelper.MatToBitmapSource(standard);
                                        if (bmp != null)
                                        {
                                            try { FrameCaptured?.Invoke(bmp, shotAtMs); }
                                            catch (Exception ex) { _log.LogDebug($"[截图引擎] 预览帧回调异常：{ex.Message}"); }
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                mat?.Dispose();
                                standard?.Dispose();
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _log.LogCapture($"[截图引擎] 抓帧异常：{ex.Message}");
                }

                try { await Task.Delay(Math.Clamp(_intervalMs, 10, 5000), token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        /// <summary>
        /// 每帧同步一次当前视口尺寸，供帧归一化与逻辑坐标还原使用：
        /// 优先取游戏客户区物理尺寸（与鼠标点击坐标系一致），取不到时退回截图帧尺寸。
        /// 视口变化时记录日志；宽高比明显偏离 16:9 时提示模板匹配可能失准。
        /// </summary>
        private void UpdateViewportContext(IntPtr hwnd, Mat frame)
        {
            var client = GameWindowGeometry.GetClientArea(hwnd);
            int width = !client.IsEmpty ? client.Width : frame.Width;
            int height = !client.IsEmpty ? client.Height : frame.Height;
            _renderCtx.UpdateContext(width, height);

            if (width == _lastViewportWidth && height == _lastViewportHeight) return;

            long now = Environment.TickCount64;
            if (_lastViewportWidth > 0 && now - _lastResizeLogMs >= 1000)
            {
                _lastResizeLogMs = now;
                _log.LogDebug($"[分辨率归一化] 检测到窗口变化: 视口 {_lastViewportWidth}x{_lastViewportHeight} → {width}x{height} | 归一化系数已实时同步");
                if (_renderCtx.IsAbnormalAspectRatio)
                    _log.LogWarning($"[分辨率归一化] 当前视口宽高比偏离 16:9，模板匹配可能失准，建议恢复 16:9 分辨率");
            }
            _lastViewportWidth = width;
            _lastViewportHeight = height;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            // 应用退出时只释放引擎与保活资源，不触发业务停止回调，避免退出时改写用户保存的实时触发开关。
            // 抓帧会话由停止流程在循环真正退出后统一 Release；这里不再额外释放，避免与仍在收尾的旧循环并发操作。
            StopCore(notifyBusiness: false);
            _windowKeepAlive.Dispose();
        }
    }
}