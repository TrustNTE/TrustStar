using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using TrustStar.Models;
using TrustStar.Services.Interfaces;
using TrustStar.ViewModels;
using TrustStar.Views;
using TrustStar.Views.Controls;
using TrustStar.Views.Pages;
using TrustStar.Views.Windows;
using Wpf.Ui;

namespace TrustStar.Services.Implementations
{
    public sealed class WindowService : IWindowService
    {
        private readonly IServiceProvider _services;
        private readonly INavigationService _navigationService;
        private LogWindow? _logWindow;
        private Action? _onLogWindowClosed;
        private RankingWindow? _rankingWindow;
        private BattleHistoryWindow? _battleHistoryWindow;
        private ModuleCalculatorWindow? _moduleCalculatorWindow;
        private PersonalPanelWindow? _personalPanelWindow;
        private CapturePreviewWindow? _capturePreviewWindow;
        private CapturePipWindow? _capturePipWindow;
        private OverlayHostWindow? _quizOverlayHost;
        private OverlayAnchor _quizOverlayAnchor = OverlayAnchor.Center;
        private readonly Dictionary<string, PlayerDetailWindow> _playerDetailWindows = new();

        public WindowService(IServiceProvider services, INavigationService navigationService)
        {
            _services = services;
            _navigationService = navigationService;
        }

        public void ShowLogWindow(Action? onClosed = null)
        {
            if (_logWindow is { IsLoaded: true })
            {
                // 从仪表盘等其他入口打开时窗口已存在：补登记回调，保证 StartPage 的按钮状态能随窗口关闭复位
                _onLogWindowClosed = onClosed ?? _onLogWindowClosed;
                _logWindow.Activate();
                return;
            }
            var window = _services.GetRequiredService<LogWindow>();
            _logWindow = window;
            _onLogWindowClosed = onClosed;
            var owner = Application.Current?.MainWindow;
            if (owner != null && owner != window && owner.IsLoaded)
                window.Owner = owner;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_logWindow, window)) _logWindow = null;
                var callback = _onLogWindowClosed;
                _onLogWindowClosed = null;
                callback?.Invoke();
            };
            window.Show();
            window.Activate();
        }

        public void CloseLogWindow()
        {
            if (_logWindow is { IsLoaded: true })
                _logWindow.Close();
            _logWindow = null;
        }

        public bool? ShowUpdateWindow(UpdateWindowViewModel viewModel)
        {
            var dialog = new UpdateWindow(viewModel);
            if (Application.Current?.MainWindow is { IsVisible: true } owner && owner.IsLoaded)
            {
                dialog.Owner = owner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            return dialog.ShowDialog();
        }

        public bool ShowMirrorDisclaimerDialog()
        {
            var dialog = new MirrorDisclaimerWindow();
            if (Application.Current?.MainWindow is { IsVisible: true } owner && owner.IsLoaded)
                dialog.Owner = owner;
            return dialog.ShowDialog() == true;
        }

        public string? ShowMirrorCdkInputDialog()
        {
            var dialog = new MirrorCdkInputDialog();
            if (Application.Current?.MainWindow is { IsVisible: true } owner && owner.IsLoaded)
                dialog.Owner = owner;
            return dialog.ShowDialog() == true ? dialog.Cdk : null;
        }

        public void ShowMainWindow()
        {
            if (Application.Current?.MainWindow is MainWindow main)
                main.ShowWindow();
        }

        public void HideMainWindow()
        {
            if (Application.Current?.MainWindow is MainWindow main)
                main.HideToTray();
        }

        public void ExitApplication()
        {
            if (Application.Current?.MainWindow is MainWindow main)
                main.ExitApplication();
        }

        public void ShowAboutWindow()
        {
            string? version = _services.GetService<IUpdateService>()?.CurrentMainVersion;
            var dialog = new AboutWindow(version);
            if (Application.Current?.MainWindow is { IsVisible: true } owner)
            {
                dialog.Owner = owner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            dialog.ShowDialog();
        }

        public void ShowDocViewerDialog(string title, string markdown, Window? owner = null)
        {
            var navigator = _services.GetService<IStartPageNavigator>();
            var dialog = new DocViewerWindow(title, markdown, navigator);
            // 优先使用调用方指定的宿主窗口；桌面分身可能置顶，若仍挂到主窗口，阅读器会被挡在后面。
            var activeOwner = owner is { IsVisible: true, IsLoaded: true }
                ? owner
                : Application.Current?.MainWindow is { IsVisible: true, IsLoaded: true } mainWindow
                    ? mainWindow
                    : null;
            if (activeOwner is not null)
            {
                dialog.Owner = activeOwner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            dialog.ShowDialog();
        }

        public void ShowFontDownloadDialog(FontDownloadWindowViewModel viewModel)
        {
            var log = _services.GetService<ILogService>();
            var dialog = new FontDownloadWindow(viewModel, log);
            if (Application.Current?.MainWindow is { IsVisible: true } owner && owner.IsLoaded)
                dialog.Owner = owner;
            dialog.ShowDialog();
        }

        /// <summary>点击伤害排行中的玩家名打开独立详细窗口；同一玩家重复点击时复用并激活已有窗口，同时切换到当前页签口径。</summary>
        public void ShowPlayerDetailWindow(PlayerStatData player, RankingMetric metric, int rank)
        {
            if (string.IsNullOrEmpty(player.Uid)) return;
            if (_playerDetailWindows.TryGetValue(player.Uid, out var existing) && existing.IsLoaded)
            {
                if (existing.DataContext is PlayerDetailViewModel existingVm)
                    existingVm.SetMetric(metric, rank);
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }

            var vm = _services.GetRequiredService<PlayerDetailViewModel>();
            vm.Load(player, metric, rank);
            var window = new PlayerDetailWindow(vm);
            // 不设置 Owner：作为独立的顶层新窗口打开（拥有自己的任务栏按钮），不与主窗口页面耦合
            window.Closed += (_, _) => _playerDetailWindows.Remove(player.Uid);
            _playerDetailWindows[player.Uid] = window;
            window.Show();
            window.Activate();
        }

        /// <summary>打开独立伤害排行窗口；不设 Owner，作为顶层窗口存在，不改变主窗口当前页面。</summary>
        public void ShowRankingWindow()
        {
            // 功能入口统一要求截图引擎已启动，未启动时弹引导窗并拦住本次打开
            if (!EngineGuard.EnsureReady()) return;

            if (_rankingWindow is { IsLoaded: true })
            {
                if (_rankingWindow.WindowState == WindowState.Minimized)
                    _rankingWindow.WindowState = WindowState.Normal;
                _rankingWindow.Activate();
                return;
            }

            var vm = _services.GetRequiredService<RankingViewModel>();
            var config = _services.GetRequiredService<IConfigService>();
            _rankingWindow = new RankingWindow(vm, config);
            _rankingWindow.Closed += (_, _) => _rankingWindow = null;
            _rankingWindow.Show();
            _rankingWindow.Activate();
        }

        /// <summary>打开独立战斗历史窗口；复用已打开窗口，不改变主窗口当前页面。</summary>
        public void ShowBattleHistoryWindow()
        {
            if (!EngineGuard.EnsureReady()) return;

            if (_battleHistoryWindow is { IsLoaded: true })
            {
                if (_battleHistoryWindow.WindowState == WindowState.Minimized)
                    _battleHistoryWindow.WindowState = WindowState.Normal;
                _battleHistoryWindow.Activate();
                return;
            }

            var vm = _services.GetRequiredService<BattleHistoryViewModel>();
            var window = new BattleHistoryWindow(vm);
            _battleHistoryWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_battleHistoryWindow, window)) _battleHistoryWindow = null;
            };
            window.Show();
            window.Activate();
        }

        /// <summary>打开独立模组计算器窗口；不设置 Owner，关闭主窗口不影响使用，任务栏可单独切换。</summary>
        public void ShowModuleCalculatorWindow()
        {
            // 功能入口前置判断只看截图引擎（EngineGuard）；抓包只提供模组库存数据，不作为打开窗口的门槛
            if (!EngineGuard.EnsureReady()) return;

            if (_moduleCalculatorWindow is { IsLoaded: true })
            {
                if (_moduleCalculatorWindow.WindowState == WindowState.Minimized)
                    _moduleCalculatorWindow.WindowState = WindowState.Normal;
                _moduleCalculatorWindow.Activate();
                return;
            }

            var window = _services.GetRequiredService<ModuleCalculatorWindow>();
            _moduleCalculatorWindow = window;
            window.Closed += (_, _) => _moduleCalculatorWindow = null;
            window.Show();
            window.Activate();
        }

        /// <summary>
        /// 打开「战斗监控台」独立窗口（工具箱「战斗监控台」卡片直接进入）：
        /// 信息面板（人物属性 / 职业流派）、Buff 监控、技能监控、赛季因子监控、副本监控（队友列表 / 敌人技能倒计时）。
        /// 不设 Owner（顶层窗口，任务栏可单独切换、可拖到任意显示器）；每次打开新建一份 VM，关闭时 Dispose。
        /// </summary>
        public void ShowPersonalPanelWindow()
        {
            // 功能入口前置判断只看截图引擎（EngineGuard）
            if (!EngineGuard.EnsureReady()) return;

            if (_personalPanelWindow is { IsLoaded: true })
            {
                if (_personalPanelWindow.WindowState == WindowState.Minimized)
                    _personalPanelWindow.WindowState = WindowState.Normal;
                _personalPanelWindow.Activate();
                return;
            }

            var window = _services.GetRequiredService<PersonalPanelWindow>();
            _personalPanelWindow = window;
            window.Closed += (_, _) => _personalPanelWindow = null;
            window.Show();
            window.Activate();
        }

        public void ShowCapturePreviewWindow(CaptureEngineViewModel viewModel)
        {
            if (_capturePreviewWindow is { IsLoaded: true })
            {
                _capturePreviewWindow.Activate();
                return;
            }
            _capturePreviewWindow = new CapturePreviewWindow(viewModel, viewModel.NotifyPreviewWindowClosed);
            _capturePreviewWindow.Closed += (_, _) => _capturePreviewWindow = null;
            _capturePreviewWindow.Show();
        }

        public void CloseCapturePreviewWindow()
        {
            if (_capturePreviewWindow is { IsLoaded: true }) _capturePreviewWindow.Close();
            _capturePreviewWindow = null;
        }

        public void ShowCapturePipWindow(CaptureEngineViewModel viewModel, int corner, IntPtr gameHwnd)
        {
            if (_capturePipWindow == null)
            {
                _capturePipWindow = new CapturePipWindow { DataContext = viewModel };
                _capturePipWindow.Show();
            }
            _capturePipWindow.PlaceAtCorner(corner, gameHwnd);
        }

        public void HideCapturePipWindow()
        {
            if (_capturePipWindow == null) return;
            _capturePipWindow.Hide();
        }

        /// <summary>
        /// 软弹弹问答遮罩：首次按需创建通用遮罩宿主（OverlayHostWindow）并注入问答遮罩视图；
        /// 宿主窗口只覆盖卡片区域，位置按 Anchor 相对游戏客户区计算，并监听 IGameWindowBindingService 自动跟随窗口移动/缩放。
        /// </summary>
        public void ShowSoftballQuizOverlay()
        {
            if (_quizOverlayHost == null)
            {
                _quizOverlayHost = _services.GetRequiredService<OverlayHostWindow>();
                _quizOverlayHost.Attach(_services.GetRequiredService<SoftballQuizOverlayView>());
                _quizOverlayHost.SetAnchor(_quizOverlayAnchor);
                _quizOverlayHost.Closed += (_, _) => _quizOverlayHost = null;
            }
            _quizOverlayHost.ShowOverlay();
        }

        public void HideSoftballQuizOverlay() => _quizOverlayHost?.HideOverlay();

        public void SetSoftballQuizOverlayAnchor(OverlayAnchor anchor)
        {
            _quizOverlayAnchor = anchor;
            _quizOverlayHost?.SetAnchor(anchor);
        }

        public void RefreshSoftballQuizOverlay() => _quizOverlayHost?.RefreshPlacement();

        public Task ShowPageAsync(Type pageType)
        {
            // 功能入口统一要求截图引擎已启动，未启动时弹引导窗并拦住本次跳转
            if (pageType == typeof(DungeonMonitorPage) && !EngineGuard.EnsureReady())
                return Task.CompletedTask;

            _navigationService.Navigate(pageType);
            return Task.CompletedTask;
        }
    }
}