using System;
using System.Windows;
using TrustStar.Services.Interfaces;
using TrustStar.Views.Windows;

namespace TrustStar.Services
{
    /// <summary>
    /// 截图引擎就绪守卫：引擎没启动时弹出「截图引擎未启动」引导窗并返回 false。
    /// 启动前闸门：if (!EngineGuard.EnsureReady()) return;
    /// 运行中联动（不弹窗）：if (!EngineGuard.IsReady) return;
    /// 所有功能入口/启停/预览判断统一只走这里，只认 ICaptureEngineService.IsRunning；
    /// 禁止用抓包状态、玩家状态、界面检测或 ViewModel 乐观状态作为门槛（见项目硬性规范）。
    /// 引导窗全局单例：已存在则置顶激活，不重复新建；非模态 Show，避免阻塞调用线程。
    /// </summary>
    public static class EngineGuard
    {
        private static ICaptureEngineService? _capture;
        private static ILogService? _log;
        private static IStartPageNavigator? _startPageNavigator;

        /// <summary>当前显示中的引导窗（全局唯一）。</summary>
        private static Window? _guideWindow;

        /// <summary>由 App 启动时在容器建好后调用一次，登记守卫依赖的单例。</summary>
        public static void Initialize(ICaptureEngineService capture, ILogService log, IStartPageNavigator startPageNavigator)
        {
            _capture = capture;
            _log = log;
            _startPageNavigator = startPageNavigator;
        }

        /// <summary>就绪返回 true；未就绪弹窗引导并返回 false。</summary>
        public static bool EnsureReady()
        {
            if (_capture?.IsRunning == true) return true;
            ShowGuide();
            return false;
        }

        /// <summary>只探测不弹窗：截图引擎运行中返回 true。</summary>
        public static bool IsReady => _capture?.IsRunning == true;

        /// <summary>弹「启动错误」引导窗（全局单例）。</summary>
        private static void ShowGuide()
        {
            var app = Application.Current;
            if (app == null) return;

            // 快捷键回调可能在输入线程，统一切到 UI 线程
            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(ShowGuide));
                return;
            }

            try
            {
                // 已存在：置顶激活，不重复创建
                if (_guideWindow != null && _guideWindow.IsVisible)
                {
                    if (_guideWindow.WindowState == WindowState.Minimized)
                        _guideWindow.WindowState = WindowState.Normal;

                    _guideWindow.Topmost = true;
                    _guideWindow.Activate();
                    _guideWindow.Focus();
                    // 稍后取消 topmost，避免长期压住其他窗口
                    var w = _guideWindow;
                    app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try { if (w != null) { w.Topmost = false; w.Activate(); } } catch { }
                    }), System.Windows.Threading.DispatcherPriority.Background);
                    return;
                }

                // 跳转服务未登记（未经过 App 启动流程）时退回消息框兜底
                if (_startPageNavigator == null)
                {
                    ShowFallbackMessageBox();
                    return;
                }

                var win = new StartErrorWindow(_startPageNavigator);
                if (app.MainWindow != null && !ReferenceEquals(app.MainWindow, win))
                {
                    win.Owner = app.MainWindow;
                }
                win.Topmost = true;
                win.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_guideWindow, win)) _guideWindow = null;
                };
                _guideWindow = win;
                win.Show();
                win.Activate();

                // 首次显示后取消 topmost
                app.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { win.Topmost = false; } catch { }
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                _log?.LogWarning($"[截图引擎] 显示未启动引导窗失败：{ex.Message}");
                // 兜底：单例同样约束，避免 MessageBox 重复轰炸
                ShowFallbackMessageBox();
            }
        }

        /// <summary>引导窗口建不出来时的最低保障：只保留一个系统消息框，文案与引导窗一致。</summary>
        private static void ShowFallbackMessageBox()
        {
            if (_guideWindow != null && _guideWindow.IsVisible) return;

            MessageBox.Show(
                "截图引擎未启动，请先到「启动」页开启截图引擎。",
                "启动错误",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        /// <summary>程序退出或显式关闭时清理单例引用。</summary>
        public static void CloseGuide()
        {
            var w = _guideWindow;
            _guideWindow = null;
            try { w?.Close(); } catch { }
        }

        /// <summary>外部强制显示引导窗，走同一套单例去重逻辑。</summary>
        public static void ForceShowGuide() => ShowGuide();
    }
}