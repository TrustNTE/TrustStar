using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TrustStar.Services.Capture
{
    /// <summary>
    /// WeGame 窗口定位、尺寸调整与状态还原。
    /// WeGame 启动页渲染在 CEF 顶层窗口（CefTopWindow / 标题 WeGame / 进程 browser.exe）里，
    /// 页面内容是它的子窗口 Chrome_RenderWidgetHostHWND（标题 Chrome Legacy Window）。
    /// 自动启动流程只按屏幕坐标读取/调整这个内容窗口，不通过游戏窗口绑定服务绑定 WeGame 句柄。
    /// </summary>
    internal static class WeGameWindowLocator
    {
        private const string ContentWindowClass = "Chrome_RenderWidgetHostHWND";
        private const string CefTopWindowClass = "CefTopWindow";
        private const string BrowserProcessName = "browser";
        private const string WeGameProcessName = "wegame";

        private const int GwlExStyle = -20;
        private const long WsExTopMost = 0x00000008L;

        private const int SwHide = 0;
        private const int SwShow = 5;
        private const int SwRestore = 9;

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;

        private const uint MonitorDefaultToNearest = 2;

        private static readonly IntPtr HwndTopMost = new(-1);
        private static readonly IntPtr HwndNotTopMost = new(-2);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct WINDOWPLACEMENT
        {
            public int Length;
            public int Flags;
            public int ShowCmd;
            public POINT PtMinPosition;
            public POINT PtMaxPosition;
            public RECT RcNormalPosition;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int Size;
            public RECT Monitor;
            public RECT Work;
            public uint Flags;
        }

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int maxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int maxCount);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);
        [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT placement);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool BlockInput(bool fBlockIt);
        [DllImport("user32.dll", EntryPoint = "GetCursorPos")] private static extern bool GetCursorPosNative(out POINT point);
        [DllImport("user32.dll", EntryPoint = "SetCursorPos")] private static extern bool SetCursorPosNative(int x, int y);
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern void SwitchToThisWindow(IntPtr hWnd, bool fAltTab);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        private const uint GaRoot = 2;
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);

        internal sealed class PlacementSnapshot
        {
            internal WINDOWPLACEMENT Placement { get; init; }
            public bool WasVisible { get; init; }
            public bool WasTopMost { get; init; }
            public IntPtr PreviousForeground { get; init; }
        }

        /// <summary>一个 WeGame 顶层窗口及其 CEF 页面内容子窗口的候选信息。</summary>
        internal sealed class WindowCandidate
        {
            public IntPtr Top { get; init; }
            public IntPtr Content { get; init; }
            public ScreenRect ContentRect { get; init; }
            public bool Visible { get; init; }
            public bool Iconic { get; init; }
            public bool IsCefTop { get; init; }
            public bool HitsSelf { get; init; }
            public bool IsForeground { get; init; }
            public long Area { get; init; }
        }

        public static bool IsAlive(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd);

        public static bool IsVisible(IntPtr hwnd) => IsAlive(hwnd) && IsWindowVisible(hwnd);

        public static bool IsTopMost(IntPtr hwnd) => IsAlive(hwnd) && (GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() & WsExTopMost) != 0;

        public static IntPtr GetForegroundWindowHandle() => GetForegroundWindow();

        /// <summary>窗口客户区在屏幕上的矩形（物理像素）。</summary>
        public static ScreenRect GetClientArea(IntPtr hwnd)
        {
            if (!IsAlive(hwnd)) return default;
            if (!GetClientRect(hwnd, out RECT rc)) return default;
            var origin = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(hwnd, ref origin)) return default;
            return new ScreenRect(origin.X, origin.Y, rc.Right - rc.Left, rc.Bottom - rc.Top);
        }

        public static double GetDpiScale(IntPtr hwnd)
        {
            try
            {
                uint dpi = GetDpiForWindow(hwnd);
                return dpi > 0 ? dpi / 96.0 : 1.0;
            }
            catch
            {
                return 1.0;
            }
        }

        /// <summary>
        /// 枚举 WeGame 的顶层窗口与页面内容子窗口。EnumWindows 按 z-order 从上到下回调，
        /// 同一进程可能同时存在多个 CefTopWindow（主窗口、启动页弹窗等），这里把每个候选都带上
        /// 是否前台、内容区中心是否真正命中自己等信息，供调用方选出用户当前实际看到的那个窗口。
        /// </summary>
        public static List<WindowCandidate> EnumerateWeGameWindows()
        {
            var candidates = new List<WindowCandidate>();
            var browserPaths = new Dictionary<uint, string>();
            IntPtr foreground = GetForegroundWindow();
            IntPtr foregroundRoot = foreground != IntPtr.Zero ? GetAncestorOrSelfRoot(foreground) : IntPtr.Zero;

            EnumWindows((top, _) =>
            {
                GetWindowThreadProcessId(top, out uint pid);
                if (!IsWeGameRelatedProcess(pid, browserPaths)) return true;

                IntPtr content = FindContentWindow(top);
                if (content == IntPtr.Zero) return true;
                var rect = GetClientArea(content);
                if (rect.IsEmpty || rect.Width < 200 || rect.Height < 200) return true;

                string cls = ReadClassName(top);
                string title = ReadWindowTitle(top);
                bool isCefTop = cls == CefTopWindowClass || title.Contains("Wegame", StringComparison.OrdinalIgnoreCase);
                bool visible = IsWindowVisible(top);
                bool iconic = IsIconic(top);

                bool hitsSelf = false;
                if (visible && !iconic)
                {
                    int centerX = rect.Left + rect.Width / 2;
                    int centerY = rect.Top + rect.Height / 2;
                    IntPtr hit = WindowFromPoint(new POINT { X = centerX, Y = centerY });
                    if (hit != IntPtr.Zero) hitsSelf = GetAncestorOrSelfRoot(hit) == top;
                }

                candidates.Add(new WindowCandidate
                {
                    Top = top,
                    Content = content,
                    ContentRect = rect,
                    Visible = visible,
                    Iconic = iconic,
                    IsCefTop = isCefTop,
                    HitsSelf = hitsSelf,
                    IsForeground = foregroundRoot == top || foreground == top,
                    Area = (long)rect.Width * rect.Height
                });
                return true;
            }, IntPtr.Zero);

            return candidates;
        }

        private static bool IsBetterCandidate(WindowCandidate c, WindowCandidate best)
        {
            // 1) 内容区中心真正命中自己的窗口优先，避免选到被压在后面的另一个 CEF 窗口
            if (c.HitsSelf != best.HitsSelf) return c.HitsSelf;
            // 2) 用户当前正在看的 WeGame 窗口优先（多 CefTopWindow 同时存在时最关键）
            if (c.IsForeground != best.IsForeground) return c.IsForeground;
            bool cUsable = c.Visible && !c.Iconic;
            bool bestUsable = best.Visible && !best.Iconic;
            if (cUsable != bestUsable) return cUsable;
            if (c.Visible != best.Visible) return c.Visible;
            if (c.IsCefTop != best.IsCefTop) return c.IsCefTop;
            return c.Area > best.Area;
        }

        /// <summary>
        /// 查找 WeGame 的顶层窗口与页面内容子窗口。优先前台窗口，其次内容区中心可见的窗口，再次可见且面积最大的 CefTopWindow。
        /// </summary>
        public static bool TryFindWeGameWindows(out IntPtr topWindow, out IntPtr contentWindow)
        {
            topWindow = IntPtr.Zero;
            contentWindow = IntPtr.Zero;

            var candidates = EnumerateWeGameWindows();
            if (candidates.Count == 0) return false;

            WindowCandidate best = candidates[0];
            for (int i = 1; i < candidates.Count; i++)
            {
                if (IsBetterCandidate(candidates[i], best)) best = candidates[i];
            }

            topWindow = best.Top;
            contentWindow = best.Content;
            return true;
        }

        /// <summary>
        /// 只按顶层窗口查找 WeGame（不要求 Chrome 内容子窗口存在或尺寸有效），
        /// 用于 WeGame 最小化到任务栏/隐藏到托盘时先把顶层窗口唤出来，再由后续轮询等待内容子窗口。
        /// </summary>
        public static bool TryFindWeGameTopWindow(out IntPtr topWindow)
        {
            topWindow = IntPtr.Zero;
            var browserPaths = new Dictionary<uint, string>();
            IntPtr foreground = GetForegroundWindow();
            IntPtr foregroundRoot = foreground != IntPtr.Zero ? GetAncestorOrSelfRoot(foreground) : IntPtr.Zero;
            var candidates = new List<(IntPtr Top, bool Visible, bool Iconic, bool IsMainCef, bool IsForeground, long Area)>();

            EnumWindows((top, _) =>
            {
                GetWindowThreadProcessId(top, out uint pid);
                if (!IsWeGameRelatedProcess(pid, browserPaths)) return true;

                string cls = ReadClassName(top);
                string title = ReadWindowTitle(top);
                bool isMainCef = cls == CefTopWindowClass
                    && (title.Contains("Wegame", StringComparison.OrdinalIgnoreCase) || title.Length == 0);
                if (!isMainCef && !title.Contains("Wegame", StringComparison.OrdinalIgnoreCase)) return true;

                GetWindowRect(top, out RECT rect);
                long width = Math.Max(0, rect.Right - rect.Left);
                long height = Math.Max(0, rect.Bottom - rect.Top);
                candidates.Add((top, IsWindowVisible(top), IsIconic(top), isMainCef,
                    foregroundRoot == top || foreground == top, width * height));
                return true;
            }, IntPtr.Zero);

            if (candidates.Count == 0) return false;

            var best = candidates[0];
            for (int i = 1; i < candidates.Count; i++)
            {
                var c = candidates[i];
                bool better = c.IsForeground != best.IsForeground ? c.IsForeground
                    : (c.Visible && !c.Iconic) != (best.Visible && !best.Iconic) ? (c.Visible && !c.Iconic)
                    : c.IsMainCef != best.IsMainCef ? c.IsMainCef
                    : c.Area > best.Area;
                if (better) best = c;
            }

            topWindow = best.Top;
            return true;
        }

        /// <summary>
        /// 唤醒 WeGame：优先按完整窗口找，找不到内容子窗口时退回只找顶层窗口。
        /// 只恢复可见性/最小化状态，不改变置顶，因此不会破坏调用方后续的还原快照。
        /// </summary>
        public static bool TryWakeWeGame(out IntPtr topWindow, out IntPtr contentWindow, out bool wasVisible)
        {
            topWindow = IntPtr.Zero;
            contentWindow = IntPtr.Zero;
            wasVisible = false;

            if (TryFindWeGameWindows(out IntPtr top, out IntPtr content))
            {
                topWindow = top;
                contentWindow = content;
                wasVisible = IsWindowVisible(top) && !IsIconic(top);
                RestoreWindowVisibility(top);
                return true;
            }

            if (TryFindWeGameTopWindow(out IntPtr topOnly))
            {
                topWindow = topOnly;
                wasVisible = IsWindowVisible(topOnly) && !IsIconic(topOnly);
                RestoreWindowVisibility(topOnly);
                return true;
            }

            return false;
        }

        /// <summary>在指定顶层窗口内找面积最大的页面内容子窗口。</summary>
        public static IntPtr FindContentWindow(IntPtr topWindow)
        {
            if (!IsAlive(topWindow)) return IntPtr.Zero;
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            EnumChildWindows(topWindow, (child, _) =>
            {
                if (ReadClassName(child) != ContentWindowClass) return true;
                var rect = GetClientArea(child);
                if (rect.IsEmpty) return true;
                long area = (long)rect.Width * rect.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = child;
                }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        public static PlacementSnapshot CapturePlacement(IntPtr topWindow)
        {
            var placement = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>() };
            GetWindowPlacement(topWindow, ref placement);
            bool topMost = (GetWindowLongPtr(topWindow, GwlExStyle).ToInt64() & WsExTopMost) != 0;
            return new PlacementSnapshot
            {
                Placement = placement,
                WasVisible = IsWindowVisible(topWindow),
                WasTopMost = topMost,
                PreviousForeground = GetForegroundWindow(),
            };
        }

        /// <summary>强制把 WeGame 顶层窗口置顶并激活（含最小化/托盘唤出、离屏窗口拉回），返回当前是否已处于前台。</summary>
        public static bool ForceTopMostForeground(IntPtr topWindow)
        {
            if (!IsAlive(topWindow)) return false;
            if (IsIconic(topWindow)) ShowWindow(topWindow, SwRestore);
            else if (!IsWindowVisible(topWindow)) ShowWindow(topWindow, SwShow);
            EnsureWindowOnScreen(topWindow);
            SetWindowPos(topWindow, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);

            if (GetForegroundWindow() != topWindow)
            {
                IntPtr fg = GetForegroundWindow();
                uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);
                uint targetThread = GetWindowThreadProcessId(topWindow, out _);
                uint curThread = GetCurrentThreadId();
                bool attachedFg = false;
                bool attachedTarget = false;
                try
                {
                    if (fgThread != 0 && fgThread != curThread)
                        attachedFg = AttachThreadInput(curThread, fgThread, true);
                    if (targetThread != 0 && targetThread != curThread)
                        attachedTarget = AttachThreadInput(curThread, targetThread, true);
                    ShowWindow(topWindow, SwShow);
                    BringWindowToTop(topWindow);
                    SetForegroundWindow(topWindow);
                }
                finally
                {
                    if (attachedTarget) AttachThreadInput(curThread, targetThread, false);
                    if (attachedFg) AttachThreadInput(curThread, fgThread, false);
                }
            }

            if (GetForegroundWindow() != topWindow)
                SwitchToThisWindow(topWindow, true);

            // 激活后再确认一次置顶，避免切换前台时被其他窗口抢到上面
            SetWindowPos(topWindow, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
            return GetForegroundWindow() == topWindow;
        }

        /// <summary>取消窗口置顶（多窗口切换时先释放旧目标，避免旧窗口压在游戏上方）。</summary>
        public static void ReleaseTopMost(IntPtr topWindow)
        {
            if (!IsAlive(topWindow)) return;
            try
            {
                SetWindowPos(topWindow, HwndNotTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            catch
            {
                // 释放失败不影响主流程
            }
        }

        /// <summary>仅把最小化/隐藏的 WeGame 窗口恢复可见（不置顶、不抢前台，前台释放交给后续流程统一还原）。</summary>
        public static bool RestoreWindowVisibility(IntPtr topWindow)
        {
            if (!IsAlive(topWindow)) return false;
            try
            {
                if (IsIconic(topWindow)) ShowWindow(topWindow, SwRestore);
                else if (!IsWindowVisible(topWindow)) ShowWindow(topWindow, SwShow);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>屏幕物理坐标处的窗口是否属于指定顶层窗口（含其子窗口）。</summary>
        public static bool IsPointOnWindow(IntPtr topWindow, int screenX, int screenY)
        {
            if (!IsAlive(topWindow)) return false;
            IntPtr hit = WindowFromPoint(new POINT { X = screenX, Y = screenY });
            if (hit == IntPtr.Zero) return false;
            if (hit == topWindow || IsChild(topWindow, hit)) return true;
            return GetAncestorOrSelfRoot(hit) == topWindow;
        }

        /// <summary>屏幕物理坐标处最上层窗口的根窗口是否属于 WeGame（用于多 CefTopWindow 落点校验）。</summary>
        public static bool TryGetWeGameRootAtPoint(int screenX, int screenY, out IntPtr rootWindow, out IntPtr contentWindow)
        {
            rootWindow = IntPtr.Zero;
            contentWindow = IntPtr.Zero;
            IntPtr hit = WindowFromPoint(new POINT { X = screenX, Y = screenY });
            if (hit == IntPtr.Zero) return false;
            IntPtr root = GetAncestorOrSelfRoot(hit);
            if (!IsWeGameWindowRoot(root)) return false;
            rootWindow = root;
            contentWindow = FindContentWindow(root);
            return true;
        }

        /// <summary>该顶层窗口是否属于 WeGame（按进程与窗口类型判断，不绑定具体句柄）。</summary>
        public static bool IsWeGameWindowRoot(IntPtr hwnd)
        {
            if (!IsAlive(hwnd)) return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (!IsWeGameRelatedProcess(pid, new Dictionary<uint, string>())) return false;
            string cls = ReadClassName(hwnd);
            string title = ReadWindowTitle(hwnd);
            return cls == CefTopWindowClass
                || title.Contains("Wegame", StringComparison.OrdinalIgnoreCase)
                || FindContentWindow(hwnd) != IntPtr.Zero;
        }

        /// <summary>描述屏幕坐标处实际命中的窗口，点击前置校验失败时用于日志排查。</summary>
        public static string DescribeWindowAtPoint(int screenX, int screenY)
        {
            IntPtr hit = WindowFromPoint(new POINT { X = screenX, Y = screenY });
            if (hit == IntPtr.Zero) return "无窗口";
            IntPtr root = GetAncestorOrSelfRoot(hit);
            return $"hit=0x{hit.ToInt64():X} class={ReadClassName(hit)} title=\"{ReadWindowTitle(hit)}\" root=0x{root.ToInt64():X} rootClass={ReadClassName(root)} rootTitle=\"{ReadWindowTitle(root)}\"";
        }

        /// <summary>屏蔽/恢复用户真实键盘鼠标输入（仅屏蔽输入的线程可解除，且该线程仍可用 SendInput）。</summary>
        public static bool BlockUserInput(bool block) => BlockInput(block);

        public static bool GetCursorPosition(out int x, out int y)
        {
            if (GetCursorPosNative(out POINT pt))
            {
                x = pt.X;
                y = pt.Y;
                return true;
            }
            x = y = 0;
            return false;
        }

        public static bool SetCursorPosition(int x, int y) => SetCursorPosNative(x, y);

        /// <summary>从最小化/托盘状态唤出并临时置顶到前台，保证屏幕区域截图不被遮挡。</summary>
        public static bool BringToFrontForCapture(IntPtr topWindow) => ForceTopMostForeground(topWindow);

        /// <summary>
        /// 调整外层窗口尺寸，使页面内容子窗口的客户区达到目标物理尺寸。
        /// 保持左上角不变并夹到当前显示器工作区；失败时返回 false（调用方可按实际比例换算 ROI）。
        /// </summary>
        public static bool TryResizeContent(IntPtr topWindow, IntPtr contentWindow, int targetWidth, int targetHeight)
        {
            if (!IsAlive(topWindow) || !IsAlive(contentWindow) || targetWidth <= 0 || targetHeight <= 0)
                return false;

            // 最大化窗口直接 SetWindowPos 不会改变实际大小，先还原为普通窗口再调整
            if (IsZoomed(topWindow))
            {
                ShowWindow(topWindow, SwRestore);
                Thread.Sleep(180);
            }

            for (int attempt = 0; attempt < 2; attempt++)
            {
                var content = GetClientArea(contentWindow);
                if (content.IsEmpty) return false;
                if (Math.Abs(content.Width - targetWidth) <= 2 && Math.Abs(content.Height - targetHeight) <= 2)
                    return true;

                if (!GetWindowRect(topWindow, out RECT topRect)) return false;
                int newWidth = (topRect.Right - topRect.Left) + (targetWidth - content.Width);
                int newHeight = (topRect.Bottom - topRect.Top) + (targetHeight - content.Height);
                if (newWidth <= 0 || newHeight <= 0) return false;

                ClampToWorkArea(topWindow, ref newWidth, ref newHeight, out int x, out int y, topRect.Left, topRect.Top);
                SetWindowPos(topWindow, IntPtr.Zero, x, y, newWidth, newHeight, SwpNoZOrder | SwpNoActivate);
                Thread.Sleep(350);
            }

            var final = GetClientArea(contentWindow);
            return !final.IsEmpty
                && Math.Abs(final.Width - targetWidth) <= 2
                && Math.Abs(final.Height - targetHeight) <= 2;
        }

        /// <summary>
        /// 恢复窗口原位置/大小/最小化/托盘状态并取消置顶；restoreForeground=false 时只还原窗口本身，
        /// 由调用方在所有被操作窗口都还原完成后统一归还前台。
        /// </summary>
        public static void RestoreAfterCapture(IntPtr topWindow, PlacementSnapshot snapshot, bool restoreForeground = true)
        {
            if (!IsAlive(topWindow)) return;
            try
            {
                if (!snapshot.WasTopMost)
                    SetWindowPos(topWindow, HwndNotTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

                var placement = snapshot.Placement;
                SetWindowPlacement(topWindow, ref placement);
                if (!snapshot.WasVisible) ShowWindow(topWindow, SwHide);

                if (restoreForeground)
                {
                    // 仅在当前前台仍是 WeGame（或没有前台）时归还，避免把用户正在使用的新窗口或刚启动的游戏抢走
                    IntPtr foreground = GetForegroundWindow();
                    if ((foreground == topWindow || foreground == IntPtr.Zero)
                        && snapshot.PreviousForeground != IntPtr.Zero
                        && snapshot.PreviousForeground != topWindow
                        && IsWindow(snapshot.PreviousForeground))
                    {
                        SetForegroundWindow(snapshot.PreviousForeground);
                    }
                }
            }
            catch
            {
                // 恢复失败不影响主流程
            }
        }

        /// <summary>
        /// 所有被操作窗口都还原后归还前台：仅当当前前台仍是 WeGame（或为空）时，
        /// 且启动前的前台不是 WeGame 自己，才恢复到启动前的窗口，避免把即将进入前台的游戏抢走。
        /// </summary>
        public static void RestoreForeground(IntPtr previousForeground, ICollection<IntPtr> weGameWindows)
        {
            try
            {
                IntPtr foreground = GetForegroundWindow();
                bool foregroundIsWeGame = foreground == IntPtr.Zero
                    || weGameWindows.Contains(foreground)
                    || IsWeGameWindowRoot(foreground);
                if (!foregroundIsWeGame) return;
                if (previousForeground == IntPtr.Zero
                    || previousForeground == foreground
                    || weGameWindows.Contains(previousForeground)
                    || IsWeGameWindowRoot(previousForeground)
                    || !IsWindow(previousForeground))
                    return;
                SetForegroundWindow(previousForeground);
            }
            catch
            {
                // 归还前台失败不影响主流程
            }
        }

        private static IntPtr GetAncestorOrSelfRoot(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return IntPtr.Zero;
            IntPtr root = GetAncestor(hwnd, GaRoot);
            return root != IntPtr.Zero ? root : hwnd;
        }

        private static void EnsureWindowOnScreen(IntPtr topWindow)
        {
            if (!GetWindowRect(topWindow, out RECT rc)) return;
            int width = rc.Right - rc.Left;
            int height = rc.Bottom - rc.Top;
            if (width <= 0 || height <= 0) return;

            IntPtr monitor = MonitorFromWindow(topWindow, MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero) return;
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref info)) return;

            bool intersects = rc.Right > info.Work.Left && rc.Left < info.Work.Right
                && rc.Bottom > info.Work.Top && rc.Top < info.Work.Bottom;
            if (intersects) return;

            // 托盘隐藏有时会把窗口挪到屏幕外，显示时拉回当前显示器工作区中央
            int workWidth = info.Work.Right - info.Work.Left;
            int workHeight = info.Work.Bottom - info.Work.Top;
            int x = info.Work.Left + Math.Max(0, (workWidth - width) / 2);
            int y = info.Work.Top + Math.Max(0, (workHeight - height) / 2);
            SetWindowPos(topWindow, IntPtr.Zero, x, y, width, height, SwpNoZOrder | SwpNoActivate);
        }

        private static bool IsWeGameRelatedProcess(uint pid, Dictionary<uint, string> browserPaths)
        {
            try
            {
                using var process = Process.GetProcessById((int)pid);
                string name = process.ProcessName;
                if (name.Equals(WeGameProcessName, StringComparison.OrdinalIgnoreCase)) return true;
                if (!name.Equals(BrowserProcessName, StringComparison.OrdinalIgnoreCase)) return false;

                if (!browserPaths.TryGetValue(pid, out string? path))
                {
                    try { path = process.MainModule?.FileName ?? string.Empty; }
                    catch { path = string.Empty; }
                    browserPaths[pid] = path;
                }
                return path.Contains("wegame", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string ReadClassName(IntPtr hwnd)
        {
            var sb = new StringBuilder(128);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string ReadWindowTitle(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static void ClampToWorkArea(IntPtr hwnd, ref int width, ref int height, out int x, out int y, int desiredX, int desiredY)
        {
            x = desiredX;
            y = desiredY;
            IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero) return;
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref info)) return;

            int workWidth = info.Work.Right - info.Work.Left;
            int workHeight = info.Work.Bottom - info.Work.Top;
            if (width > workWidth) width = workWidth;
            if (height > workHeight) height = workHeight;
            x = Math.Clamp(x, info.Work.Left, info.Work.Right - width);
            y = Math.Clamp(y, info.Work.Top, info.Work.Bottom - height);
        }
    }
}