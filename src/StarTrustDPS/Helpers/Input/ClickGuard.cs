using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace StarTrustDPS.Helpers.Input
{
    /// <summary>
    /// 点击安全守卫：窗口存活、未最小化、客户区尺寸未变、光标仍在目标点、用户没有占用鼠标/键盘。
    /// 只读判断与有限等待，不移动光标、不发消息，失败时由调用方跳过本次点击。
    /// </summary>
    public static class ClickGuard
    {
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out Win32Input.RECT lpRect);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Win32Input.POINT lpPoint);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

        private const int CursorTolerancePx = 2;
        private const int IdleQuietMs = 100;
        private const int IdlePollMs = 30;

        private static readonly int[] UserBusyKeys = { 0x01, 0x02, 0x04, 0x05, 0x06, 0x10, 0x11, 0x12, 0x5B, 0x5C };

        public readonly struct TargetGuard
        {
            public IntPtr Hwnd { get; init; }
            public uint Pid { get; init; }
            public int Width { get; init; }
            public int Height { get; init; }
        }

        public static bool TryCreate(IntPtr hwnd, out TargetGuard guard, out string reason)
        {
            guard = default;
            reason = string.Empty;

            if (hwnd == IntPtr.Zero) { reason = "窗口句柄为空"; return false; }
            if (!IsWindow(hwnd)) { reason = "目标窗口已关闭"; return false; }
            if (IsIconic(hwnd)) { reason = "目标窗口已最小化"; return false; }
            if (!GetClientRect(hwnd, out var rc)) { reason = "读不到目标窗口客户区尺寸"; return false; }

            int width = rc.Right - rc.Left;
            int height = rc.Bottom - rc.Top;
            if (width <= 0 || height <= 0) { reason = $"目标窗口客户区尺寸无效（{width}x{height}）"; return false; }

            GetWindowThreadProcessId(hwnd, out uint pid);
            guard = new TargetGuard { Hwnd = hwnd, Pid = pid, Width = width, Height = height };
            return true;
        }

        public static bool TargetExists(in TargetGuard guard)
        {
            if (!IsWindow(guard.Hwnd)) return false;
            GetWindowThreadProcessId(guard.Hwnd, out uint pid);
            return pid == guard.Pid;
        }

        public static bool IsWindowAlive(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd);

        public static bool IsAlive(in TargetGuard guard, out string reason)
        {
            reason = string.Empty;

            if (!IsWindow(guard.Hwnd)) { reason = "目标窗口已关闭"; return false; }
            GetWindowThreadProcessId(guard.Hwnd, out uint pid);
            if (pid != guard.Pid) { reason = "窗口句柄已被其他进程复用"; return false; }
            if (IsIconic(guard.Hwnd)) { reason = "目标窗口已最小化"; return false; }
            if (!GetClientRect(guard.Hwnd, out var rc)) { reason = "读不到目标窗口客户区尺寸"; return false; }

            int width = rc.Right - rc.Left;
            int height = rc.Bottom - rc.Top;
            if (width != guard.Width || height != guard.Height)
            {
                reason = $"客户区尺寸已变化（{guard.Width}x{guard.Height} → {width}x{height}）";
                return false;
            }
            return true;
        }

        public static bool IsInsideClient(in TargetGuard guard, int clientX, int clientY, out string reason)
        {
            if (clientX < 0 || clientY < 0 || clientX >= guard.Width || clientY >= guard.Height)
            {
                reason = $"点击坐标 ({clientX},{clientY}) 超出客户区 {guard.Width}x{guard.Height}";
                return false;
            }
            reason = string.Empty;
            return true;
        }

        public static bool IsCursorAt(int screenX, int screenY, out string reason)
        {
            reason = string.Empty;
            if (!GetCursorPos(out var now))
            {
                reason = "读不到当前光标位置";
                return false;
            }
            int dx = Math.Abs(now.X - screenX);
            int dy = Math.Abs(now.Y - screenY);
            if (dx > CursorTolerancePx || dy > CursorTolerancePx)
            {
                reason = $"光标不在目标点（期望 {screenX},{screenY}，实际 {now.X},{now.Y}）";
                return false;
            }
            return true;
        }

        public static bool IsUserBusy()
        {
            foreach (int vk in UserBusyKeys)
            {
                if ((GetAsyncKeyState(vk) & 0x8000) != 0) return true;
            }
            return false;
        }

        /// <summary>用户正在操作鼠标/键盘时最多让路一小段时间，停手后才允许通用键鼠移动光标。</summary>
        public static bool WaitUserIdle(int maxWaitMs, out string reason)
        {
            reason = string.Empty;
            if (!IsUserBusy()) return true;

            int waited = 0;
            int quiet = 0;
            GetCursorPos(out var last);
            while (waited < maxWaitMs)
            {
                Thread.Sleep(IdlePollMs);
                waited += IdlePollMs;

                bool busy = IsUserBusy();
                bool cursorValid = GetCursorPos(out var now);
                bool moved = !cursorValid || Math.Abs(now.X - last.X) + Math.Abs(now.Y - last.Y) >= CursorTolerancePx;
                if (cursorValid) last = now;

                if (busy || moved)
                {
                    quiet = 0;
                }
                else
                {
                    quiet += IdlePollMs;
                    if (quiet >= IdleQuietMs) return true;
                }
            }

            reason = $"用户正在操作鼠标/键盘（等待 {maxWaitMs}ms 仍未停手）";
            return false;
        }
    }
}