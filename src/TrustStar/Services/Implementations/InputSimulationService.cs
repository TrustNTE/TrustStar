using System.Runtime.InteropServices;
using TrustStar.Helpers.Input;
using TrustStar.Models.Input;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 游戏输入模拟：按界面选择的键鼠驱动执行物理键鼠、通用键鼠、后台键鼠三种通道。
    /// 物理键鼠走系统 SendInput，要求游戏在前台；通用键鼠移动光标并发送窗口消息；
    /// 后台键鼠只发窗口消息，不移动光标、不抢焦点。
    /// </summary>
    public sealed class InputSimulationService : IInputSimulationService
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        private const uint WM_KEYDOWN = 0x0100;
        private const uint WM_KEYUP = 0x0101;
        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_RBUTTONDOWN = 0x0204;
        private const uint WM_RBUTTONUP = 0x0205;
        private static readonly IntPtr MK_LBUTTON = (IntPtr)1;

        private const int SW_RESTORE = 9;
        private const int CursorSettleMs = 35;
        private const int PressHoldMs = 20;
        private const int UserIdleWaitMs = 800;
        private const int KeyHoldMs = 25;

        private readonly IConfigService _config;
        private readonly ILogService _log;
        private bool _screenClickFaulted;

        public InputSimulationService(IConfigService config, ILogService log)
        {
            _config = config;
            _log = log;
        }

        public InputDriveType CurrentDrive => InputDriveTypeExtensions.Parse(_config.Current.MouseDriveType);
        public bool RequiresForeground => CurrentDrive == InputDriveType.Physical;

        // ───────────── 旧流程接口（系统级物理输入） ─────────────

        public void PressKey(ushort virtualKey)
        {
            Win32Input.KeyDown(virtualKey);
            Thread.Sleep(KeyHoldMs);
            Win32Input.KeyUp(virtualKey);
        }

        public void ClickScreen(int screenX, int screenY)
        {
            if (_screenClickFaulted)
            {
                _log.LogWarning("[输入故障] 屏幕点击存在未恢复的抬起故障，已跳过本次自动点击");
                return;
            }
            const int SmXVirtualScreen = 76;
            const int SmYVirtualScreen = 77;
            const int SmCxVirtualScreen = 78;
            const int SmCyVirtualScreen = 79;

            int vx = Win32Input.GetSystemMetrics(SmXVirtualScreen);
            int vy = Win32Input.GetSystemMetrics(SmYVirtualScreen);
            int vw = Math.Max(1, Win32Input.GetSystemMetrics(SmCxVirtualScreen));
            int vh = Math.Max(1, Win32Input.GetSystemMetrics(SmCyVirtualScreen));
            if (screenX < vx || screenY < vy || screenX >= vx + vw || screenY >= vy + vh)
            {
                _log.LogWarning($"[屏幕点击] 坐标 ({screenX},{screenY}) 超出虚拟屏幕范围，已跳过本次点击");
                return;
            }
            int nx = (int)Math.Round((screenX - vx) * 65535.0 / Math.Max(1, vw - 1));
            int ny = (int)Math.Round((screenY - vy) * 65535.0 / Math.Max(1, vh - 1));

            uint moveFlags = Win32Input.MOUSEEVENTF_MOVE | Win32Input.MOUSEEVENTF_ABSOLUTE | Win32Input.MOUSEEVENTF_VIRTUALDESK;
            SendSingleMouseInput(nx, ny, moveFlags);
            Thread.Sleep(25);

            bool downMayHaveInjected = true;
            InputInjectOutcome downOutcome = InputInjectOutcome.Failed;
            try
            {
                downOutcome = SendSingleMouseInput(0, 0, Win32Input.MOUSEEVENTF_LEFTDOWN);
                if (downOutcome == InputInjectOutcome.Failed)
                {
                    downMayHaveInjected = false;
                    _log.LogWarning("[屏幕点击] 左键按下注入失败，本次点击未执行");
                    return;
                }
                Thread.Sleep(PressHoldMs);
            }
            finally
            {
                if (downMayHaveInjected)
                {
                    bool upOk = false;
                    for (int attempt = 0; attempt < 2 && !upOk; attempt++)
                        upOk = SendSingleMouseInput(0, 0, Win32Input.MOUSEEVENTF_LEFTUP) == InputInjectOutcome.Success;
                    if (!upOk)
                    {
                        _screenClickFaulted = true;
                        _log.LogError("[输入故障] 屏幕点击左键抬起注入失败，可能遗留按下状态；已禁止后续自动点击，请检查游戏窗口与输入权限后重启程序");
                    }
                }
            }

            if (downOutcome == InputInjectOutcome.Unknown)
                _log.LogWarning("[屏幕点击] 左键按下注入结果未知，已补发抬起");
        }

        private static InputInjectOutcome SendSingleMouseInput(int dx, int dy, uint flags)
        {
            try
            {
                var inputs = new Win32Input.INPUT[1];
                inputs[0].type = Win32Input.INPUT_MOUSE;
                inputs[0].U.mi.dx = dx;
                inputs[0].U.mi.dy = dy;
                inputs[0].U.mi.dwFlags = flags;
                uint sent = Win32Input.SendInput(1, inputs, Marshal.SizeOf(typeof(Win32Input.INPUT)));
                if (sent == 1) return InputInjectOutcome.Success;
                return sent == 0 ? InputInjectOutcome.Failed : InputInjectOutcome.Unknown;
            }
            catch
            {
                return InputInjectOutcome.Unknown;
            }
        }

        // ───────────── 按当前选择的驱动执行窗口输入 ─────────────

        public void PressKey(IntPtr hwnd, ushort virtualKey)
        {
            if (hwnd == IntPtr.Zero) return;

            switch (CurrentDrive)
            {
                case InputDriveType.Physical:
                    if (!ForceForeground(hwnd)) return;
                    Win32Input.KeyDown(virtualKey);
                    Thread.Sleep(KeyHoldMs);
                    Win32Input.KeyUp(virtualKey);
                    break;

                case InputDriveType.Background:
                    SendBackgroundKeyPress(hwnd, virtualKey);
                    break;

                default:
                    SendTrickKeyPress(hwnd, virtualKey);
                    break;
            }
        }

        public void ClickWindow(IntPtr hwnd, int clientX, int clientY)
        {
            if (hwnd == IntPtr.Zero) return;

            switch (CurrentDrive)
            {
                case InputDriveType.Physical:
                    SendPhysicalClickWithRestore(hwnd, clientX, clientY);
                    break;

                case InputDriveType.Background:
                    SendBackgroundMouseClick(hwnd, clientX, clientY);
                    break;

                default:
                    SendTrickMouseClick(hwnd, clientX, clientY);
                    break;
            }
        }

        // ───────────── 物理键鼠 ─────────────

        private bool ForceForeground(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return false;
            if (GetForegroundWindow() == hWnd) return true;

            if (IsIconic(hWnd)) ShowWindow(hWnd, SW_RESTORE);

            uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
            uint myThread = GetCurrentThreadId();
            bool attached = false;
            bool switched = false;
            try
            {
                if (fgThread != 0 && fgThread != myThread)
                    attached = AttachThreadInput(myThread, fgThread, true);
                switched = SetForegroundWindow(hWnd);
            }
            finally
            {
                if (attached) AttachThreadInput(myThread, fgThread, false);
            }

            bool ok = GetForegroundWindow() == hWnd;
            if (ok)
            {
                if (switched) Thread.Sleep(80);
            }
            else
            {
                _log.LogWarning("[物理键鼠] 置顶失败（前台锁或句柄失效），本次动作已跳过，防止误点其他窗口");
            }
            return ok;
        }

        private void SendPhysicalClickWithRestore(IntPtr hwnd, int clientX, int clientY)
        {
            if (!ClickGuard.TryCreate(hwnd, out var guard, out string reason)
                || !ClickGuard.IsInsideClient(in guard, clientX, clientY, out reason))
            {
                _log.LogWarning($"[物理键鼠] 安全校验未通过，已跳过本次点击：{reason}");
                return;
            }
            if (!ForceForeground(hwnd)) return;
            if (!ClickGuard.IsAlive(in guard, out reason))
            {
                _log.LogWarning($"[物理键鼠] 安全校验未通过，已跳过本次点击：{reason}");
                return;
            }

            var pt = new Win32Input.POINT { X = clientX, Y = clientY };
            if (!Win32Input.ClientToScreen(hwnd, ref pt)) return;

            bool hasOld = Win32Input.GetCursorPos(out var oldPoint);
            bool downMayHaveInjected = false;
            try
            {
                if (!TryPlaceCursor(pt.X, pt.Y, out reason))
                {
                    _log.LogWarning($"[物理键鼠] 安全校验未通过，已跳过本次点击：{reason}");
                    return;
                }
                if (!ForceForeground(hwnd)) return;

                try
                {
                    downMayHaveInjected = true;
                    var down = Win32Input.MouseClick("Left", true);
                    if (down == InputInjectOutcome.Failed)
                    {
                        downMayHaveInjected = false;
                        _log.LogWarning("[物理键鼠] 左键按下注入失败，本次点击未执行");
                        return;
                    }
                    Thread.Sleep(PressHoldMs);
                    if (down == InputInjectOutcome.Unknown)
                        _log.LogWarning("[物理键鼠] 左键按下注入结果未知，已补发抬起");
                }
                finally
                {
                    if (downMayHaveInjected)
                    {
                        bool upOk = false;
                        for (int attempt = 0; attempt < 2 && !upOk; attempt++)
                            upOk = Win32Input.MouseClick("Left", false) == InputInjectOutcome.Success;
                        if (!upOk)
                            _log.LogError("[输入故障] 物理键鼠左键抬起注入失败，可能遗留按下状态，请检查游戏窗口与输入权限后重启程序");
                    }
                }
                Thread.Sleep(50);
            }
            finally
            {
                if (hasOld) Win32Input.SetCursorPos(oldPoint.X, oldPoint.Y);
            }
        }

        private static bool TryPlaceCursor(int screenX, int screenY, out string reason)
        {
            reason = string.Empty;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Win32Input.SetCursorPos(screenX, screenY);
                Thread.Sleep(35);
                if (ClickGuard.IsCursorAt(screenX, screenY, out reason)) return true;
            }
            return false;
        }

        // ───────────── 通用键鼠 ─────────────

        private void SendTrickKeyPress(IntPtr hwnd, int virtualKey)
        {
            Win32Input.FakeForeground(hwnd);
            IntPtr downLParam = QwertyKeyMapper.BuildKeyLParam(virtualKey, false);
            IntPtr upLParam = QwertyKeyMapper.BuildKeyLParam(virtualKey, true);
            PostMessage(hwnd, WM_KEYDOWN, (IntPtr)virtualKey, downLParam);
            Thread.Sleep(KeyHoldMs);
            PostMessage(hwnd, WM_KEYUP, (IntPtr)virtualKey, upLParam);
        }

        private void SendTrickMouseClick(IntPtr hwnd, int clientX, int clientY)
        {
            if (!ClickGuard.TryCreate(hwnd, out var guard, out string reason)
                || !ClickGuard.IsInsideClient(in guard, clientX, clientY, out reason))
            {
                _log.LogWarning($"[通用键鼠] 安全校验未通过，已跳过本次点击：{reason}");
                return;
            }

            if (!ClickGuard.WaitUserIdle(UserIdleWaitMs, out reason))
            {
                _log.LogWarning($"[通用键鼠] 安全校验未通过，已跳过本次点击：{reason}");
                return;
            }

            var target = new Win32Input.POINT { X = clientX, Y = clientY };
            if (!Win32Input.ClientToScreen(hwnd, ref target))
            {
                _log.LogWarning("[通用键鼠] 安全校验未通过，已跳过本次点击：ClientToScreen 失败（窗口句柄可能已失效）");
                return;
            }

            Win32Input.GetCursorPos(out var oldPoint);
            IntPtr lParam = (IntPtr)((clientY << 16) | (clientX & 0xFFFF));
            bool downSent = false;
            try
            {
                Win32Input.FakeForeground(hwnd);
                Win32Input.SetCursorPos(target.X, target.Y);
                Thread.Sleep(CursorSettleMs);

                if (!ClickGuard.IsAlive(in guard, out reason)
                    || !ClickGuard.IsCursorAt(target.X, target.Y, out reason))
                {
                    _log.LogWarning($"[通用键鼠] 安全校验未通过，已跳过本次点击：{reason}");
                    return;
                }

                PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, lParam);

                if (!ClickGuard.IsAlive(in guard, out reason)
                    || !ClickGuard.IsCursorAt(target.X, target.Y, out reason))
                {
                    _log.LogWarning($"[通用键鼠] 安全校验未通过，已跳过本次点击：{reason}");
                    return;
                }

                PostMessage(hwnd, WM_LBUTTONDOWN, MK_LBUTTON, lParam);
                downSent = true;
                Thread.Sleep(PressHoldMs);
            }
            finally
            {
                if (downSent && ClickGuard.TargetExists(in guard))
                    PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, lParam);

                if (ClickGuard.IsCursorAt(target.X, target.Y, out _))
                {
                    Thread.Sleep(CursorSettleMs);
                    Win32Input.SetCursorPos(oldPoint.X, oldPoint.Y);
                }
            }
        }

        // ───────────── 后台键鼠 ─────────────

        private static void SendBackgroundKeyPress(IntPtr hwnd, int virtualKey)
        {
            Win32Input.FakeForeground(hwnd);
            uint scanCode = MapVirtualKey((uint)virtualKey, 0);
            uint downLParam = 1u | (scanCode << 16);
            Win32Input.PostMessage(hwnd, WM_KEYDOWN, (IntPtr)virtualKey, (IntPtr)downLParam);
            Thread.Sleep(KeyHoldMs);
            uint upLParam = 1u | (scanCode << 16) | 0xC0000000;
            Win32Input.PostMessage(hwnd, WM_KEYUP, (IntPtr)virtualKey, (IntPtr)upLParam);
        }

        private void SendBackgroundMouseClick(IntPtr hwnd, int clientX, int clientY)
        {
            if (!ClickGuard.TryCreate(hwnd, out var guard, out string reason)
                || !ClickGuard.IsInsideClient(in guard, clientX, clientY, out reason))
            {
                _log.LogWarning($"[后台键鼠] 安全校验未通过，已跳过本次点击：{reason}");
                return;
            }

            const uint SWP_NOMOVE = 0x0002;
            const uint SWP_NOSIZE = 0x0001;
            const uint SWP_NOACTIVATE = 0x0010;
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

            IntPtr lParam = (IntPtr)((clientY << 16) | (clientX & 0xFFFF));
            Win32Input.FakeForeground(hwnd);
            PostMessage(hwnd, WM_MOUSEMOVE, IntPtr.Zero, lParam);
            Thread.Sleep(20);

            if (!ClickGuard.IsAlive(in guard, out reason))
            {
                _log.LogWarning($"[后台键鼠] 安全校验未通过，已跳过本次点击：{reason}");
                return;
            }

            bool downSent = false;
            try
            {
                PostMessage(hwnd, WM_LBUTTONDOWN, MK_LBUTTON, lParam);
                downSent = true;
                Thread.Sleep(50);
            }
            finally
            {
                if (downSent && ClickGuard.TargetExists(in guard))
                    PostMessage(hwnd, WM_LBUTTONUP, IntPtr.Zero, lParam);
            }
        }
    }
}