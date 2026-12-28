using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TrustStar.Services.Capture
{
    /// <summary>查找《星痕共鸣》游戏窗口：进程 Star，窗口类 UnityWndClass，标题「星痕共鸣」。</summary>
    public static class GameWindowFinder
    {
        private const string GameProcessName = "Star";
        private const string GameWindowClass = "UnityWndClass";
        private const string GameTitle = "星痕共鸣";

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        public static bool IsWindowAlive(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd);

        /// <summary>取窗口所属进程 PID；窗口句柄无效或获取失败时返回 0。</summary>
        public static int GetWindowProcessId(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return 0;
            try
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                return pid == 0 || pid > int.MaxValue ? 0 : (int)pid;
            }
            catch
            {
                return 0;
            }
        }

        public static bool IsForeground(IntPtr hwnd) => hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

        /// <summary>判断窗口是否属于《星痕共鸣》：进程名 Star，或窗口类 UnityWndClass 且标题含「星痕共鸣」（兼容改过进程名的客户端）。</summary>
        public static bool IsGameWindow(IntPtr hwnd)
        {
            if (!IsWindowAlive(hwnd)) return false;

            int pid = GetWindowProcessId(hwnd);
            if (pid > 0)
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    if (string.Equals(proc.ProcessName, GameProcessName, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch
                {
                    // 进程已退出或无权查询：继续按窗口类与标题判断
                }
            }

            var cls = new StringBuilder(256);
            GetClassName(hwnd, cls, cls.Capacity);
            if (!string.Equals(cls.ToString(), GameWindowClass, StringComparison.Ordinal)) return false;
            var title = new StringBuilder(256);
            GetWindowText(hwnd, title, title.Capacity);
            return title.ToString().Contains(GameTitle);
        }

        public static IntPtr FindGameWindow()
        {
            try
            {
                foreach (var proc in Process.GetProcessesByName(GameProcessName))
                {
                    using (proc)
                    {
                        IntPtr hwnd = FindWindowForProcess(proc.Id, GameWindowClass);
                        if (hwnd == IntPtr.Zero) hwnd = FindWindowForProcess(proc.Id, null);
                        if (hwnd != IntPtr.Zero) return hwnd;
                    }
                }

                // 兜底：按窗口标题找（玩家可能改过进程名）
                IntPtr byTitle = IntPtr.Zero;
                EnumWindows((h, _) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    var title = new StringBuilder(256);
                    GetWindowText(h, title, title.Capacity);
                    if (!title.ToString().Contains(GameTitle)) return true;
                    var cls = new StringBuilder(256);
                    GetClassName(h, cls, cls.Capacity);
                    if (cls.ToString() == GameWindowClass)
                    {
                        byTitle = h;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
                return byTitle;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        private static IntPtr FindWindowForProcess(int pid, string? className)
        {
            IntPtr result = IntPtr.Zero;
            int maxArea = 0;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint windowPid);
                if (windowPid != pid) return true;
                if (!string.IsNullOrEmpty(className))
                {
                    var cls = new StringBuilder(256);
                    GetClassName(h, cls, cls.Capacity);
                    if (cls.ToString() != className) return true;
                }
                if (!IsWindowVisible(h)) return true;
                if (!GetWindowRect(h, out var rect)) return true;
                int w = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
                int area = w * height;
                if (area > maxArea && w > 200 && height > 200)
                {
                    maxArea = area;
                    result = h;
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }
    }
}