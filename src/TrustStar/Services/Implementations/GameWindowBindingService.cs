using System.Runtime.InteropServices;
using System.Text;
using TrustStar.Services.Capture;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 游戏窗口句柄绑定服务（可被任意功能复用）：
    /// 绑定《星痕共鸣》窗口句柄后，以 100ms 轮询持续跟踪客户区在屏幕上的物理像素矩形、DPI 缩放、最小化/可见性与前台状态；
    /// 窗口被关闭时自动解除绑定。事件在后台线程触发，订阅方需自行 Dispatcher 切回 UI 线程。
    /// </summary>
    public sealed class GameWindowBindingService : IGameWindowBindingService
    {
        private const int PollIntervalMs = 100;

        private readonly ILogService _log;
        private readonly object _gate = new();
        private Timer? _timer;
        private IntPtr _handle = IntPtr.Zero;
        private IntPtr _tempTopMostHwnd = IntPtr.Zero;
        private string _title = string.Empty;
        private WindowClientBounds _bounds = WindowClientBounds.Empty;
        private int _polling;

        public GameWindowBindingService(ILogService log)
        {
            _log = log;
        }

        public IntPtr Handle
        {
            get { lock (_gate) return _handle; }
        }

        public bool IsBound
        {
            get { lock (_gate) return _handle != IntPtr.Zero; }
        }

        public bool IsGameVisible
        {
            get { lock (_gate) return _handle != IntPtr.Zero && _bounds.IsVisible; }
        }

        public bool IsGameForeground
        {
            get
            {
                IntPtr hwnd;
                lock (_gate) hwnd = _handle;
                return hwnd != IntPtr.Zero && GameWindowFinder.IsForeground(hwnd);
            }
        }

        public string WindowTitle
        {
            get { lock (_gate) return _title; }
        }

        public WindowClientBounds ClientBounds
        {
            get { lock (_gate) return _bounds; }
        }

        public int ClientWidth
        {
            get { lock (_gate) return _bounds.Width; }
        }

        public int ClientHeight
        {
            get { lock (_gate) return _bounds.Height; }
        }

        public event Action? BindingChanged;
        public event Action? BoundsChanged;

        public bool BindToGameWindow(bool quiet = false)
        {
            IntPtr hwnd = GameWindowFinder.FindGameWindow();
            if (hwnd == IntPtr.Zero)
            {
                if (!quiet)
                    _log.LogWarning("[WINDOW] 未找到《星痕共鸣》游戏窗口（进程 Star / 类名 UnityWndClass / 标题「星痕共鸣」）");
                return false;
            }
            return Bind(hwnd);
        }

        public bool Bind(IntPtr hwnd)
        {
            if (!GameWindowFinder.IsWindowAlive(hwnd))
            {
                _log.LogWarning("[WINDOW] 绑定失败：窗口句柄无效或窗口已关闭");
                return false;
            }

            string title = ReadTitle(hwnd);
            WindowClientBounds bounds = QueryBounds(hwnd);
            lock (_gate)
            {
                _handle = hwnd;
                _title = title;
                _bounds = bounds;
                _timer ??= new Timer(_ => PollOnce(), null, Timeout.Infinite, Timeout.Infinite);
                _timer.Change(0, PollIntervalMs);
            }

            _log.LogInfo($"[WINDOW] 已绑定游戏窗口：{title}");
            _log.LogDebug($"[WINDOW] 绑定详情：句柄=0x{hwnd.ToInt64():X}，客户区 {bounds.Width}x{bounds.Height} @({bounds.Left},{bounds.Top})，DPI {bounds.DpiScale:0.##}x");
            BindingChanged?.Invoke();
            BoundsChanged?.Invoke();
            return true;
        }

        public void Unbind()
        {
            bool hadHandle;
            lock (_gate)
            {
                hadHandle = _handle != IntPtr.Zero;
                _handle = IntPtr.Zero;
                _tempTopMostHwnd = IntPtr.Zero;
                _title = string.Empty;
                _bounds = WindowClientBounds.Empty;
                _timer?.Dispose();
                _timer = null;
            }
            if (!hadHandle) return;

            _log.LogInfo("[WINDOW] 已解除游戏窗口绑定");
            BindingChanged?.Invoke();
            BoundsChanged?.Invoke();
        }

        public void Refresh() => PollOnce();

        public bool ActivateGameWindow()
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero || !GameWindowFinder.IsWindowAlive(hwnd)) return false;
            if (GameWindowFinder.IsForeground(hwnd)) return true;
            return ActivateWindowCore(hwnd);
        }

        public bool ForceTopMostForeground()
        {
            IntPtr hwnd = Handle;
            if (hwnd == IntPtr.Zero || !GameWindowFinder.IsWindowAlive(hwnd)) return false;

            if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
            else ShowWindow(hwnd, SwShow);

            // 记录窗口原本是否已置顶：原本就置顶的窗口释放时不取消用户自己的置顶
            bool wasTopMost = (GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() & WsExTopMost) != 0;
            if (wasTopMost)
            {
                lock (_gate) _tempTopMostHwnd = IntPtr.Zero;
            }
            else
            {
                lock (_gate) _tempTopMostHwnd = hwnd;
            }

            // 先强制置顶，再切前台：避免被其他窗口压住导致物理按键 / 点击失效
            SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
            bool foreground = GameWindowFinder.IsForeground(hwnd) || ActivateWindowCore(hwnd);
            if (foreground)
            {
                // 激活后再确认一次置顶，避免切换前台过程中被其他窗口抢到上面
                SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
            }
            Refresh();
            return foreground;
        }

        public void ReleaseTopMost()
        {
            IntPtr hwnd;
            lock (_gate)
            {
                hwnd = _tempTopMostHwnd;
                _tempTopMostHwnd = IntPtr.Zero;
            }
            if (hwnd == IntPtr.Zero) return;
            try
            {
                if (GameWindowFinder.IsWindowAlive(hwnd))
                    SetWindowPos(hwnd, HwndNotTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            catch
            {
                // 释放失败不影响主流程
            }
        }

        /// <summary>把已置顶/可见的窗口激活到前台（AttachThreadInput + SetForegroundWindow），返回最终是否前台。</summary>
        private bool ActivateWindowCore(IntPtr hwnd)
        {
            if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
            else ShowWindow(hwnd, SwShow);

            IntPtr foreground = GameWindowFinder.GetForegroundWindow();
            uint foregroundThread = foreground != IntPtr.Zero ? GetWindowThreadProcessId(foreground, out _) : 0;
            uint currentThread = GetCurrentThreadId();
            bool attached = foregroundThread != 0 && foregroundThread != currentThread
                && AttachThreadInput(currentThread, foregroundThread, true);
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                SetActiveWindow(hwnd);
                SetFocus(hwnd);
            }
            finally
            {
                if (attached) AttachThreadInput(currentThread, foregroundThread, false);
            }

            for (int i = 0; i < 15 && !GameWindowFinder.IsForeground(hwnd); i++)
                Thread.Sleep(20);

            return GameWindowFinder.IsForeground(hwnd);
        }

        private void PollOnce()
        {
            if (Interlocked.Exchange(ref _polling, 1) == 1) return;
            try
            {
                IntPtr hwnd;
                lock (_gate) hwnd = _handle;
                if (hwnd == IntPtr.Zero) return;

                if (!GameWindowFinder.IsWindowAlive(hwnd))
                {
                    bool removed = false;
                    lock (_gate)
                    {
                        if (_handle == hwnd)
                        {
                            _handle = IntPtr.Zero;
                            _title = string.Empty;
                            _bounds = WindowClientBounds.Empty;
                            _timer?.Dispose();
                            _timer = null;
                            removed = true;
                        }
                    }
                    if (removed)
                    {
                        _log.LogWarning("[WINDOW] 游戏窗口已关闭，自动解除绑定");
                        BindingChanged?.Invoke();
                        BoundsChanged?.Invoke();
                    }
                    return;
                }

                WindowClientBounds bounds = QueryBounds(hwnd);
                bool changed;
                lock (_gate)
                {
                    if (_handle != hwnd) return;
                    changed = !_bounds.Equals(bounds);
                    if (changed) _bounds = bounds;
                }
                if (changed) BoundsChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[WINDOW] 轮询游戏窗口状态异常：{ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _polling, 0);
            }
        }

        private static WindowClientBounds QueryBounds(IntPtr hwnd)
        {
            if (!GetClientRect(hwnd, out RECT rc)) return WindowClientBounds.Empty;
            var origin = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(hwnd, ref origin)) return WindowClientBounds.Empty;

            int width = Math.Max(0, rc.Right - rc.Left);
            int height = Math.Max(0, rc.Bottom - rc.Top);
            uint dpi = GetDpiForWindow(hwnd);
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;
            bool visible = IsWindowVisible(hwnd) && !IsIconic(hwnd) && width > 0 && height > 0;
            bool foreground = GameWindowFinder.IsForeground(hwnd);
            return new WindowClientBounds(origin.X, origin.Y, width, height, scale, visible, foreground);
        }

        private static string ReadTitle(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public void Dispose() => Unbind();

        // ───────────── Win32 ─────────────

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int maxCount);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr SetActiveWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hWnd);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        private static readonly IntPtr HwndTopMost = new(-1);
        private static readonly IntPtr HwndNotTopMost = new(-2);
        private const int GwlExStyle = -20;
        private const long WsExTopMost = 0x00000008L;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;

        private const int SwShow = 5;
        private const int SwRestore = 9;
    }
}