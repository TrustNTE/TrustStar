using System.Windows.Media.Imaging;
using OpenCvSharp;
using StarTrustDPS.Helpers;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Capture
{
    /// <summary>
    /// 《星痕共鸣》截图引擎调度：复用 TrustNTE 的 WGC/PrintWindow/DXGI/BitBlt/DWM 五档抓帧实现。
    /// 抓帧和 Mat→BitmapSource 都在后台线程完成；预览/画中画只接收已 Freeze 的帧。
    /// </summary>
    public sealed class CaptureEngineService : ICaptureEngineService
    {
        private readonly ILogService _log;
        private readonly ScreenCapturer _capturer = new();
        private readonly object _captureLock = new();
        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private volatile string _mode = ScreenCapturer.DefaultMode;
        private volatile int _intervalMs = 50;
        private volatile bool _previewDemand;
        private IntPtr _gameWindowHandle;
        private long _lastWindowCheckMs;
        private bool _disposed;

        public bool IsRunning { get; private set; }
        public IntPtr GameWindowHandle => _gameWindowHandle;
        public bool PreviewDemand { get => _previewDemand; set => _previewDemand = value; }

        public event Action<BitmapSource, long>? FrameCaptured;

        public CaptureEngineService(ILogService log)
        {
            _log = log;
        }

        public bool Start()
        {
            if (IsRunning) return true;
            IntPtr hwnd = GameWindowFinder.FindGameWindow();
            if (hwnd == IntPtr.Zero)
            {
                _log.LogWarning("[截图引擎] 未找到《星痕共鸣》游戏窗口：请先打开游戏（进程 Star，窗口类 UnityWndClass）");
                return false;
            }

            _gameWindowHandle = hwnd;
            _lastWindowCheckMs = Environment.TickCount64;
            _cts = new CancellationTokenSource();
            IsRunning = true;
            _loopTask = Task.Run(() => CaptureLoopAsync(_cts.Token));
            _log.LogInfo($"[截图引擎] 启动：{ScreenCapturer.DescribeEngine(_mode)}，抓帧间隔 {_intervalMs}ms，窗口=0x{hwnd:X}");
            return true;
        }

        public void Stop()
        {
            if (!IsRunning) return;
            IsRunning = false;
            try { _cts?.Cancel(); } catch { }
            // 等抓帧循环结束，避免线程仍在使用会话时释放 WGC/DWM 资源
            try { _loopTask?.Wait(500); } catch { }
            lock (_captureLock)
            {
                _capturer.Release();
            }
            _cts?.Dispose();
            _cts = null;
            _loopTask = null;
            _gameWindowHandle = IntPtr.Zero;
            _log.LogInfo("[截图引擎] 已停止");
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
                        if (!GameWindowFinder.IsWindowAlive(_gameWindowHandle))
                            _gameWindowHandle = GameWindowFinder.FindGameWindow();
                    }

                    if (_gameWindowHandle != IntPtr.Zero && _previewDemand)
                    {
                        Mat? mat;
                        lock (_captureLock)
                        {
                            mat = _capturer.Capture(_gameWindowHandle, _mode);
                        }
                        if (mat != null)
                        {
                            try
                            {
                                if (!mat.Empty())
                                {
                                    var bmp = ImageHelper.MatToBitmapSource(mat);
                                    if (bmp != null) FrameCaptured?.Invoke(bmp, Environment.TickCount64);
                                }
                            }
                            finally
                            {
                                mat.Dispose();
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _log.LogDebug($"[截图引擎] 抓帧异常：{ex.Message}");
                }

                try { await Task.Delay(Math.Clamp(_intervalMs, 10, 5000), token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            lock (_captureLock) { _capturer.Release(); }
        }
    }
}