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
        private volatile int _intervalMs = 50;
        private const int PreviewFrameIntervalMs = 80;
        private volatile bool _previewDemand;
        private volatile bool _triggerDemand;
        // 多个业务共用抓帧需求：按来源分别登记，避免后写的一方把别人的需求冲掉
        private readonly object _triggerDemandLock = new();
        private readonly HashSet<string> _triggerDemandOwners = new(StringComparer.Ordinal);
        private bool _legacyTriggerDemand;
        private long _lastPreviewFrameMs;
        private volatile bool _isRunning;
        private volatile bool _isStopping;
        private IntPtr _gameWindowHandle;
        private long _lastWindowCheckMs;
        private int _lastViewportWidth;
        private int _lastViewportHeight;
        private long _lastResizeLogMs;
        private bool _disposed;

        public bool IsRunning => _isRunning;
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

            lock (_stateLock)
            {
                if (_isRunning) return true;
                // 停止流程还没收尾时不允许重新启动，避免停止到一半又被业务模块拉起
                if (_isStopping) return false;

                _gameWindowHandle = hwnd;
                _lastWindowCheckMs = Environment.TickCount64;
                _lastViewportWidth = 0;
                _lastViewportHeight = 0;
                _cts = new CancellationTokenSource();
                _isRunning = true;
                _windowKeepAlive.Start(hwnd);
                _loopTask = Task.Run(() => CaptureLoopAsync(_cts.Token));
            }
            _log.LogInfo($"[截图引擎] 启动：{ScreenCapturer.DescribeEngine(_mode)}");
            _log.LogDebug($"[截图引擎] 启动参数：抓帧间隔 {_intervalMs}ms，窗口=0x{hwnd:X}，窗口保活已启用");
            try { StateChanged?.Invoke(); } catch { }
            return true;
        }

        public void Stop() => StopCore(notifyBusiness: true);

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
            }

            // 手动/业务停止时先通知所有业务模块立即终止：避免停止等待期间又被业务自动拉起
            if (notifyBusiness)
            {
                try { Stopping?.Invoke(); } catch (Exception ex) { _log.LogDebug($"[截图引擎] 停止业务通知异常：{ex.Message}"); }
            }

            // 释放窗口保活任务，停止后不再强制还原游戏窗口，也不再占用保活线程
            _windowKeepAlive.Stop();
            try { cts?.Cancel(); } catch { }

            // 等抓帧循环真正结束再释放 WGC/DWM/BitBlt 会话；等待超时则让循环退出时自行收尾，
            // 绝不能在旧循环仍可能调用 Capture 时并发 Release 并允许重新 Start，否则两代循环会重叠使用同一会话。
            bool loopCompleted = true;
            if (loopTask is not null)
            {
                try { loopCompleted = loopTask.Wait(TimeSpan.FromMilliseconds(1500)); }
                catch { loopCompleted = true; }
            }

            if (loopCompleted)
            {
                CompleteStop(cts, notifyBusiness);
            }
            else
            {
                _ = loopTask!.ContinueWith(
                    _ => CompleteStop(cts, notifyBusiness),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }

        private void CompleteStop(CancellationTokenSource? cts, bool notifyBusiness)
        {
            lock (_captureLock)
            {
                _capturer.Release();
            }
            try { cts?.Dispose(); } catch { }

            lock (_stateLock)
            {
                _cts = null;
                _loopTask = null;
                _gameWindowHandle = IntPtr.Zero;
                _isStopping = false;
            }

            if (!notifyBusiness) return;
            _log.LogInfo("[截图引擎] 已停止，窗口保活与业务模块均已释放");
            try { StateChanged?.Invoke(); } catch { }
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