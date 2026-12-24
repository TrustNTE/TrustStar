using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace StarTrustDPS.Services.Capture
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

        public static bool IsForeground(IntPtr hwnd) => hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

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