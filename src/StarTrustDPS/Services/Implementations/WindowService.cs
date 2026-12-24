using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.ViewModels;
using StarTrustDPS.Views.Controls;
using StarTrustDPS.Views.Windows;
using Wpf.Ui;

namespace StarTrustDPS.Services.Implementations
{
    public sealed class WindowService : IWindowService
    {
        private readonly IServiceProvider _services;
        private readonly INavigationService _navigationService;
        private LogWindow? _logWindow;
        private UpdateWindow? _updateWindow;
        private RankingWindow? _rankingWindow;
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

        public void ShowLogWindow()
        {
            if (_logWindow is { IsLoaded: true })
            {
                _logWindow.Activate();
                return;
            }
            _logWindow = _services.GetRequiredService<LogWindow>();
            _logWindow.Closed += (_, _) => _logWindow = null;
            _logWindow.Show();
        }

        public void ShowUpdateWindow()
        {
            if (_updateWindow is { IsLoaded: true })
            {
                _updateWindow.Activate();
                return;
            }
            _updateWindow = _services.GetRequiredService<UpdateWindow>();
            _updateWindow.Closed += (_, _) => _updateWindow = null;
            _updateWindow.Show();
        }

        public void ShowMainWindow()
        {
            if (Application.Current.MainWindow == null) return;
            Application.Current.MainWindow.Show();
            if (Application.Current.MainWindow.WindowState == WindowState.Minimized)
                Application.Current.MainWindow.WindowState = WindowState.Normal;
            Application.Current.MainWindow.Activate();
        }

        /// <summary>点击统计表玩家名打开独立详细窗口；同一玩家重复点击时复用并激活已有窗口。</summary>
        public void ShowPlayerDetailWindow(PlayerStatData player)
        {
            if (string.IsNullOrEmpty(player.Uid)) return;
            if (_playerDetailWindows.TryGetValue(player.Uid, out var existing) && existing.IsLoaded)
            {
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }

            var vm = _services.GetRequiredService<PlayerDetailViewModel>();
            vm.Load(player);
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
            if (_rankingWindow is { IsLoaded: true })
            {
                if (_rankingWindow.WindowState == WindowState.Minimized)
                    _rankingWindow.WindowState = WindowState.Normal;
                _rankingWindow.Activate();
                return;
            }

            var vm = _services.GetRequiredService<RankingViewModel>();
            _rankingWindow = new RankingWindow(vm);
            _rankingWindow.Closed += (_, _) => _rankingWindow = null;
            _rankingWindow.Show();
            _rankingWindow.Activate();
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
            _navigationService.Navigate(pageType);
            return Task.CompletedTask;
        }
    }
}