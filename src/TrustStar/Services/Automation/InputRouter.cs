using System;
using System.Collections.Generic;
using System.Threading;
using TrustStar.Helpers.Input;
using TrustStar.Models.Input;
using TrustStar.Services.Capture;
using TrustStar.Services.InputGuard;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Automation
{
    /// <summary>键鼠输入路由：脚本与宏回放统一入口，逻辑坐标按 1080P 换算到当前客户区后注入物理键鼠。</summary>
    public interface IInputRouter
    {
        InputDriveType CurrentDrive { get; }
        void KeyPressWith(InputDriveType drive, IntPtr hwnd, int vk, int holdMs = 50);
        void KeyDown(IntPtr hwnd, int vk);
        void KeyUp(IntPtr hwnd, int vk);
        void ClickLogicalWith(InputDriveType drive, IntPtr hwnd, int logicalX, int logicalY, bool isLeft = true);
        void MiddleClickLogicalWith(InputDriveType drive, IntPtr hwnd, int logicalX, int logicalY);
        void MouseDownWith(InputDriveType drive, IntPtr hwnd, int logicalX, int logicalY);
        void MouseUp(IntPtr hwnd);
        void ReleaseAllHeldKeys(IntPtr hwnd);
    }

    /// <summary>
    /// 键鼠输入路由实现。星痕共鸣只支持物理键鼠，drive 参数为兼容调用方保留，实际统一走物理注入。
    /// 记录所有按下未抬起的键与鼠标键，脚本停止或异常时可一次性释放，避免卡键。
    /// </summary>
    public sealed class InputRouter : IInputRouter
    {
        private readonly IRenderContextManager _render;
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IForegroundInputGuard _guard;
        private readonly object _sync = new();
        private readonly HashSet<int> _heldKeys = new();
        private string? _heldMouseButton;

        public InputRouter(IRenderContextManager render, IConfigService config, ILogService log, IForegroundInputGuard guard)
        {
            _render = render;
            _config = config;
            _log = log;
            _guard = guard;
        }

        public InputDriveType CurrentDrive => InputDriveTypeExtensions.Parse(_config.Current.MouseDriveType);

        public void KeyPressWith(InputDriveType drive, IntPtr hwnd, int vk, int holdMs = 50)
        {
            if (hwnd == IntPtr.Zero) return;
            KeyDown(hwnd, vk);
            if (holdMs > 0) Thread.Sleep(holdMs);
            KeyUp(hwnd, vk);
        }

        public void KeyDown(IntPtr hwnd, int vk)
        {
            if (hwnd == IntPtr.Zero) return;
            Win32Input.KeyDown(vk);
            lock (_sync) _heldKeys.Add(vk);
        }

        public void KeyUp(IntPtr hwnd, int vk)
        {
            Win32Input.KeyUp(vk);
            lock (_sync) _heldKeys.Remove(vk);
        }

        public void ClickLogicalWith(InputDriveType drive, IntPtr hwnd, int logicalX, int logicalY, bool isLeft = true)
        {
            if (!TryResolveClientPoint(hwnd, logicalX, logicalY, out int clientX, out int clientY, out _, out _)) return;
            string button = isLeft ? "Left" : "Right";
            // 统一走前台保护与注入校验入口，避免脚本点击绕过窗口归属/坐标/注入结果检查
            _guard.TryClickWindowButton(hwnd, clientX, clientY, button, CancellationToken.None);
        }

        public void MiddleClickLogicalWith(InputDriveType drive, IntPtr hwnd, int logicalX, int logicalY)
        {
            if (!TryResolveClientPoint(hwnd, logicalX, logicalY, out int clientX, out int clientY, out _, out _)) return;
            _guard.TryClickWindowButton(hwnd, clientX, clientY, "Middle", CancellationToken.None);
        }

        public void MouseDownWith(InputDriveType drive, IntPtr hwnd, int logicalX, int logicalY)
        {
            if (_guard.IsInputFaulted)
            {
                _log.LogWarning("[输入路由] 输入故障状态未解除，已禁止鼠标按下");
                return;
            }
            if (!TryResolveClientPoint(hwnd, logicalX, logicalY, out int clientX, out int clientY, out int screenX, out int screenY)) return;
            if (!ClickGuard.TryCreate(hwnd, out var guard, out string reason)
                || !ClickGuard.IsInsideClient(in guard, clientX, clientY, out reason))
            {
                _log.LogWarning($"[输入路由] 鼠标按下安全校验未通过，已跳过：{reason}");
                return;
            }
            using ForegroundInputLease? lease = _guard.Acquire(hwnd, CancellationToken.None);
            if (lease == null) return;

            if (!TryMoveCursorToTarget(screenX, screenY, out reason))
            {
                _log.LogWarning($"[输入路由] 鼠标按下安全校验未通过，已跳过：{reason}");
                return;
            }

            var outcome = Win32Input.MouseClick("Left", true);
            if (outcome == InputInjectOutcome.Failed)
            {
                _log.LogWarning("[输入路由] 左键按下注入失败，已跳过本次按下");
                return;
            }
            lock (_sync) _heldMouseButton = "Left";
        }

        public void MouseUp(IntPtr hwnd)
        {
            string button;
            lock (_sync)
            {
                button = _heldMouseButton ?? "Left";
                _heldMouseButton = null;
            }
            SendMouseUpChecked(button);
        }

        private void SendMouseUpChecked(string button)
        {
            // 复用前台保护的故障锁：up 失败会记录 ERROR 并阻断后续自动点击
            _guard.TryReleaseMouseButton(button);
        }

        private static bool TryMoveCursorToTarget(int screenX, int screenY, out string reason)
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

        public void ReleaseAllHeldKeys(IntPtr hwnd)
        {
            int[] keys;
            string? button;
            lock (_sync)
            {
                keys = new int[_heldKeys.Count];
                _heldKeys.CopyTo(keys);
                _heldKeys.Clear();
                button = _heldMouseButton;
                _heldMouseButton = null;
            }
            foreach (int vk in keys)
            {
                try { Win32Input.KeyUp(vk); } catch { }
            }
            if (button != null)
            {
                try { SendMouseUpChecked(button); } catch { }
            }
        }

        /// <summary>把 1080P 逻辑坐标换算成客户区物理坐标与屏幕坐标；窗口失效时返回 false。</summary>
        private bool TryResolveClientPoint(IntPtr hwnd, int logicalX, int logicalY,
            out int clientX, out int clientY, out int screenX, out int screenY)
        {
            clientX = clientY = screenX = screenY = 0;
            if (hwnd == IntPtr.Zero || !GameWindowGeometry.IsAlive(hwnd)) return false;

            var area = GameWindowGeometry.GetClientArea(hwnd);
            if (area.Width > 0 && area.Height > 0)
                _render.UpdateContext(area.Width, area.Height);

            (clientX, clientY) = _render.CurrentWidth > 0 && _render.CurrentHeight > 0
                ? _render.TranslatePointer(logicalX, logicalY)
                : (logicalX, logicalY);

            var pt = new Win32Input.POINT { X = clientX, Y = clientY };
            Win32Input.ClientToScreen(hwnd, ref pt);
            screenX = pt.X;
            screenY = pt.Y;
            return true;
        }
    }
}