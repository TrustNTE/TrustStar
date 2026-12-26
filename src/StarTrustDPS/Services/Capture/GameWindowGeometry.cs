using System.Runtime.InteropServices;

namespace StarTrustDPS.Services.Capture
{
    /// <summary>屏幕物理像素坐标矩形（左上角 + 宽高）。</summary>
    internal readonly record struct ScreenRect(int Left, int Top, int Width, int Height)
    {
        public int Right => Left + Width;
        public int Bottom => Top + Height;
        public bool IsEmpty => Width <= 0 || Height <= 0;
    }

    /// <summary>
    /// 游戏窗口客户区几何换算：截图帧坐标 → 屏幕物理像素坐标。
    /// 顶层窗口为 PerMonitorV2 DPI 感知，Win32 返回的都是物理像素。
    /// </summary>
    internal static class GameWindowGeometry
    {
        private const int SwRestore = 9;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT point);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

        public static bool IsAlive(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd);

        /// <summary>窗口客户区在屏幕上的矩形（物理像素）。</summary>
        public static ScreenRect GetClientArea(IntPtr hwnd)
        {
            if (!IsAlive(hwnd)) return default;
            if (!GetClientRect(hwnd, out RECT rc)) return default;
            var origin = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(hwnd, ref origin)) return default;
            return new ScreenRect(origin.X, origin.Y, rc.Right - rc.Left, rc.Bottom - rc.Top);
        }

        /// <summary>点击前把游戏窗口拉到前台，避免模拟点击落在遮挡游戏窗口的其他窗口上。</summary>
        public static void BringToFront(IntPtr hwnd)
        {
            if (!IsAlive(hwnd)) return;
            if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
            SetForegroundWindow(hwnd);
        }
    }
}