using System;
using OpenCvSharp;
using TrustStar.Services.Capture;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Automation
{
    /// <summary>
    /// 自动化宿主上下文：向调度器、JS 脚本与录制回放提供当前游戏窗口、客户区几何与最新 1080P 标准帧。
    /// 依赖截图引擎；截图引擎未启动时 CurrentHwnd 为空、GetLatestFrame 返回 null。
    /// </summary>
    public sealed class AutomationService : IDisposable
    {
        private readonly ICaptureEngineService _capture;
        private readonly IRenderContextManager _render;
        private readonly ILogService _log;

        public AutomationService(ICaptureEngineService capture, IRenderContextManager render, ILogService log)
        {
            _capture = capture;
            _render = render;
            _log = log;
            _capture.StateChanged += OnCaptureStateChanged;
        }

        /// <summary>截图引擎是否运行中。</summary>
        public bool IsRunning => _capture.IsRunning;

        /// <summary>当前绑定的游戏窗口句柄；未绑定时为 Zero。</summary>
        public IntPtr CurrentHwnd => _capture.GameWindowHandle;

        /// <summary>截图引擎启停状态变化，参数为当前是否运行。</summary>
        public event Action<bool>? OnRunningStateChanged;

        private void OnCaptureStateChanged()
        {
            bool running = _capture.IsRunning;
            try { OnRunningStateChanged?.Invoke(running); } catch (Exception ex) { _log.LogDebug($"[自动化] 状态事件广播异常：{ex.Message}"); }
        }

        /// <summary>
        /// 截取当前游戏画面并归一化为 1920×1080 标准帧；截图引擎未运行或瞬时失败返回 null。
        /// 返回的 Mat 由调用方负责 Dispose。
        /// </summary>
        public Mat? GetLatestFrame()
        {
            var raw = _capture.CaptureOneFrame();
            if (raw == null || raw.Empty())
            {
                raw?.Dispose();
                return null;
            }
            try
            {
                return _render.SyncRenderFrame(raw);
            }
            finally
            {
                raw.Dispose();
            }
        }

        /// <summary>
        /// 获取游戏窗口客户区在屏幕上的位置与尺寸（物理像素）；dpiScale 恒为 1（进程已开启 PerMonitorV2 感知）。
        /// </summary>
        public bool TryGetClientRegion(out int x, out int y, out int w, out int h, out double dpiScale)
        {
            dpiScale = 1.0;
            x = y = w = h = 0;
            var hwnd = CurrentHwnd;
            if (hwnd == IntPtr.Zero || !GameWindowGeometry.IsAlive(hwnd)) return false;
            var area = GameWindowGeometry.GetClientArea(hwnd);
            if (area.IsEmpty) return false;
            x = area.Left;
            y = area.Top;
            w = area.Width;
            h = area.Height;
            return true;
        }

        public void Dispose()
        {
            _capture.StateChanged -= OnCaptureStateChanged;
        }
    }
}