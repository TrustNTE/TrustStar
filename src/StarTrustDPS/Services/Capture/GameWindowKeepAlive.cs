using System.Runtime.InteropServices;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Capture
{
    /// <summary>
    /// 截图引擎运行期间的窗口保活：定时检查游戏窗口是否被最小化到任务栏，发现被最小化就立即还原。
    /// 停止时取消后台任务并释放资源，避免引擎停止后保活任务继续占内存或干扰用户操作。
    /// </summary>
    public sealed class GameWindowKeepAlive : IDisposable
    {
        private const int SwRestore = 9;
        private const int KeepAliveIntervalMs = 250;
        private const uint WmActivateApp = 0x001C;
        private const uint WmActivate = 0x0006;
        private const uint WmSetFocus = 0x0007;

        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private readonly ILogService _log;
        private readonly object _gate = new();
        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private IntPtr _targetHwnd;
        private volatile bool _restoreLogged;

        public GameWindowKeepAlive(ILogService log)
        {
            _log = log;
        }

        public void Start(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return;

            Stop();

            CancellationToken token;
            lock (_gate)
            {
                _targetHwnd = hWnd;
                _restoreLogged = false;
                _cts = new CancellationTokenSource();
                token = _cts.Token;
            }

            TryRestoreIfMinimized(hWnd);
            SendActivateMessages(hWnd);
            lock (_gate)
            {
                if (_cts == null) return;
                _loopTask = Task.Run(() => KeepAliveLoopAsync(token));
            }
        }

        /// <summary>游戏窗口句柄失效并重新找到新句柄后，切换保活目标。</summary>
        public void UpdateTarget(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return;
            lock (_gate)
            {
                if (_cts == null) return;
                _targetHwnd = hWnd;
                _restoreLogged = false;
            }
            TryRestoreIfMinimized(hWnd);
            SendActivateMessages(hWnd);
        }

        private async Task KeepAliveLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                IntPtr hwnd;
                lock (_gate) hwnd = _targetHwnd;
                if (hwnd != IntPtr.Zero) TryRestoreIfMinimized(hwnd);

                try { await Task.Delay(KeepAliveIntervalMs, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        private void TryRestoreIfMinimized(IntPtr hwnd)
        {
            try
            {
                if (!IsWindow(hwnd)) return;
                if (IsIconic(hwnd))
                {
                    ShowWindow(hwnd, SwRestore);
                    if (!_restoreLogged)
                    {
                        _restoreLogged = true;
                        _log.LogInfo("[截图引擎] 检测到游戏窗口被缩小到任务栏，已强制唤醒并保持窗口显示");
                    }
                }
                else
                {
                    _restoreLogged = false;
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[截图引擎] 窗口保活检查失败：{ex.Message}");
            }
        }

        private static void SendActivateMessages(IntPtr hWnd)
        {
            try
            {
                PostMessage(hWnd, WmActivateApp, (IntPtr)1, IntPtr.Zero);
                PostMessage(hWnd, WmActivate, (IntPtr)1, IntPtr.Zero);
                PostMessage(hWnd, WmSetFocus, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        /// <summary>截图引擎停止时调用：取消并释放保活任务，不留下后台线程与定时对象。</summary>
        public void Stop()
        {
            CancellationTokenSource? cts;
            Task? task;
            lock (_gate)
            {
                cts = _cts;
                task = _loopTask;
                _cts = null;
                _loopTask = null;
                _targetHwnd = IntPtr.Zero;
                _restoreLogged = false;
            }
            if (cts == null) return;

            try { cts.Cancel(); } catch { }
            try { task?.Wait(150); } catch { }
            try { cts.Dispose(); } catch { }
            _log.LogDebug("[截图引擎] 窗口保活任务已释放");
        }

        public void Dispose() => Stop();
    }
}