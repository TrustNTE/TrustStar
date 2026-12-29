using System.ComponentModel;
using System.Windows;
using TrustStar.Helpers.Presentation;
using TrustStar.Services;
using TrustStar.Services.ChildSession;
using TrustStar.ViewModels;
using TrustStar.Views.Pages;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;

namespace TrustStar.Views
{
    public partial class MainWindow : FluentWindow, INavigationWindow
    {
        private readonly INavigationService _navigationService;
        private readonly CaptureEngineViewModel _captureEngine;
        private readonly IChildSessionService _childSession;
        private Type _currentPageType = typeof(StartPage);
        private bool _isExitRequested;
        private WindowState _restoreWindowState = WindowState.Normal;

        public MainWindow(INavigationService navigationService, INavigationViewPageProvider pageProvider,
            MainWindowViewModel viewModel, CaptureEngineViewModel captureEngine, IChildSessionService childSession)
        {
            InitializeComponent();
            DataContext = viewModel;

            _navigationService = navigationService;
            _captureEngine = captureEngine;
            _childSession = childSession;
            // 子实例运行在桌面分身内部，不再提供第二层桌面分身入口，避免递归创建会话。
            TrayChildSessionMenuItem.Visibility = App.IsChildSessionInstance
                ? Visibility.Collapsed
                : Visibility.Visible;
            _captureEngine.PropertyChanged += OnCaptureEnginePropertyChanged;
            UpdateTrayToggleCaptureMenuItem();
            RootNavigation.SetPageProviderService(pageProvider);
            _navigationService.SetNavigationControl(RootNavigation);
            RootNavigation.Navigating += OnNavigationNavigating;
            RootNavigation.Navigated += (_, args) =>
            {
                if (args.Page is Type pageType) _currentPageType = pageType;
                else if (args.Page != null) _currentPageType = args.Page.GetType();
            };

            Loaded += MainWindow_Loaded;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= MainWindow_Loaded;
            _navigationService.Navigate(typeof(StartPage));
            // 子实例和主实例共用更新通道，启动时只需主实例检查一次，避免重复下载/弹更新窗。
            if (!App.IsChildSessionInstance && DataContext is MainWindowViewModel vm)
                await vm.RunStartupTasksAsync();
        }

        /// <summary>侧边栏跳转前检查：进入副本监控页要求截图引擎已启动，否则弹引导窗并取消跳转。</summary>
        private void OnNavigationNavigating(NavigationView sender, NavigatingCancelEventArgs args)
        {
            Type? targetType = args.Page as Type ?? args.Page?.GetType();
            if (targetType != typeof(DungeonMonitorPage)) return;
            if (EngineGuard.EnsureReady()) return;

            args.Cancel = true;
            Dispatcher.BeginInvoke(new Action(RestoreActiveNavigationItem),
                System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>取消跳转后恢复当前页面对应菜单项的高亮。</summary>
        private void RestoreActiveNavigationItem()
        {
            var items = RootNavigation.MenuItems.OfType<NavigationViewItem>()
                .Concat(RootNavigation.FooterMenuItems.OfType<NavigationViewItem>());
            foreach (var item in items)
            {
                if (item.TargetPageType == _currentPageType)
                {
                    item.IsActive = true;
                    break;
                }
            }
        }

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            MaxIcon.Symbol = WindowState == WindowState.Maximized
                ? SymbolRegular.SquareMultiple24
                : SymbolRegular.Square24;
        }

        private void MinimizeToTray_Click(object sender, RoutedEventArgs e)
        {
            _restoreWindowState = WindowState == WindowState.Maximized
                ? WindowState.Maximized
                : WindowState.Normal;
            HideToTray();
        }

        private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void HideToTray()
        {
            if (!IsVisible) return;
            Hide();
            WindowState = WindowState.Normal;
        }

        private void MaximizeWindow_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void CloseWindow_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureChildSessionClosedBeforeExit()) return;
            _isExitRequested = true;
            Application.Current.Shutdown();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // 退出前阻止主程序与仍在运行的桌面分身同时退出，提示用户先停止桌面分身。
            if (!_isExitRequested
                && !Dispatcher.HasShutdownStarted
                && !EnsureChildSessionClosedBeforeExit())
            {
                e.Cancel = true;
                base.OnClosing(e);
                return;
            }

            if (!_isExitRequested)
            {
                _isExitRequested = true;
                Application.Current.Shutdown();
            }
            base.OnClosing(e);
        }

        /// <summary>退出前保护：桌面分身仍在运行时阻止退出并提示先停止，避免连带注销正在运行的分身。</summary>
        private bool EnsureChildSessionClosedBeforeExit()
        {
            if (App.IsChildSessionInstance || !_childSession.HasActiveChildSession())
                return true;

            if (!IsVisible) ShowWindow();
            UiMessageBox.Info(
                "无法退出 TrustStar",
                "桌面分身还在运行，请先停止桌面分身。",
                "知道了",
                this);
            return false;
        }

        protected override void OnClosed(EventArgs e)
        {
            _captureEngine.PropertyChanged -= OnCaptureEnginePropertyChanged;
            (DataContext as IDisposable)?.Dispose();
            base.OnClosed(e);
        }

        private void OnCaptureEnginePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(CaptureEngineViewModel.IsRunning)
                or nameof(CaptureEngineViewModel.StartButtonText))
                UpdateTrayToggleCaptureMenuItem();
        }

        private void UpdateTrayToggleCaptureMenuItem()
        {
            if (TrayToggleCaptureMenuItem == null) return;
            TrayToggleCaptureMenuItem.Header = _captureEngine.IsRunning ? "停止截图" : "启动截图";
        }

        private void OnToggleCaptureClick(object sender, RoutedEventArgs e)
        {
            if (_captureEngine.ToggleCaptureCommand.CanExecute(null))
                _captureEngine.ToggleCaptureCommand.Execute(null);
        }

        private void OnNotifyIconLeftDoubleClick(object sender, RoutedEventArgs e) => ShowWindow();

        private void OnShowWindowClick(object sender, RoutedEventArgs e) => ShowWindow();

        private void OnOpenLogClick(object sender, RoutedEventArgs e)
        {
            (App.Services.GetService(typeof(StartPageViewModel)) as StartPageViewModel)
                ?.OpenLogWindowCommand.Execute(null);
        }

        private void OnCheckUpdateClick(object sender, RoutedEventArgs e)
        {
            (DataContext as MainWindowViewModel)?.CheckUpdateFromTrayCommand.Execute(null);
        }

        private void OnOpenChildSessionClick(object sender, RoutedEventArgs e)
        {
            if (App.IsChildSessionInstance) return;
            _childSession.ShowWindow();
        }

        private void OnExitClick(object sender, RoutedEventArgs e)
        {
            if (!EnsureChildSessionClosedBeforeExit()) return;
            _isExitRequested = true;
            Application.Current.Shutdown();
        }

        public void ShowWindow()
        {
            Show();
            WindowState = _restoreWindowState == WindowState.Maximized
                ? WindowState.Maximized
                : WindowState.Normal;
            Activate();
        }

        public INavigationView GetNavigation() => RootNavigation;
        public bool Navigate(Type pageType) => _navigationService.Navigate(pageType);
        public void SetPageService(INavigationViewPageProvider pageProvider) => RootNavigation.SetPageProviderService(pageProvider);
        public void SetServiceProvider(IServiceProvider serviceProvider) { }
        public void CloseWindow() => Close();
    }
}