using System.ComponentModel;
using System.Windows;
using StarTrustDPS.Services;
using StarTrustDPS.ViewModels;
using StarTrustDPS.Views.Pages;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;

namespace StarTrustDPS.Views
{
    public partial class MainWindow : FluentWindow, INavigationWindow
    {
        private readonly INavigationService _navigationService;
        private readonly CaptureEngineViewModel _captureEngine;
        private Type _currentPageType = typeof(StartPage);
        private bool _isExitRequested;
        private WindowState _lastNonMinimizedState = WindowState.Normal;
        private WindowState _restoreWindowState = WindowState.Normal;

        public MainWindow(INavigationService navigationService, INavigationViewPageProvider pageProvider,
            MainWindowViewModel viewModel, CaptureEngineViewModel captureEngine)
        {
            InitializeComponent();
            DataContext = viewModel;

            _navigationService = navigationService;
            _captureEngine = captureEngine;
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
            if (DataContext is MainWindowViewModel vm)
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

        /// <summary>取消跳转或打开排行弹窗后恢复当前页面对应菜单项的高亮。</summary>
        private void RestoreActiveNavigationItem()
        {
            RankingNavItem.IsActive = false;
            var items = RootNavigation.MenuItems.OfType<NavigationViewItem>()
                .Concat(RootNavigation.FooterMenuItems.OfType<NavigationViewItem>());
            foreach (var item in items)
            {
                if (item != RankingNavItem && item.TargetPageType == _currentPageType)
                {
                    item.IsActive = true;
                    break;
                }
            }
        }

        /// <summary>点击左侧「伤害排行」直接打开独立弹窗，不改变主窗口当前页面与导航高亮。</summary>
        private void RankingNavItem_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainWindowViewModel vm)
                vm.OpenRankingCommand.Execute(null);

            // NavigationView 点击菜单项后会自行把该项设为 IsActive，这里恢复主页面高亮
            Dispatcher.BeginInvoke(new Action(RestoreActiveNavigationItem),
                System.Windows.Threading.DispatcherPriority.Background);
        }

        private void MainWindow_StateChanged(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Maximized)
                _lastNonMinimizedState = WindowState.Maximized;
            else if (WindowState == WindowState.Normal)
                _lastNonMinimizedState = WindowState.Normal;

            MaxIcon.Symbol = WindowState == WindowState.Maximized
                ? SymbolRegular.SquareMultiple24
                : SymbolRegular.Square24;

            // 最小化时隐藏主窗口并保留托盘图标，由托盘双击或右键菜单恢复
            if (WindowState == WindowState.Minimized && IsVisible && !_isExitRequested)
            {
                _restoreWindowState = _lastNonMinimizedState;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (IsVisible && WindowState == WindowState.Minimized) HideToTray();
                }), System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
        {
            _restoreWindowState = WindowState == WindowState.Maximized
                ? WindowState.Maximized
                : WindowState.Normal;
            HideToTray();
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
            _isExitRequested = true;
            Application.Current.Shutdown();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_isExitRequested)
            {
                _isExitRequested = true;
                Application.Current.Shutdown();
            }
            base.OnClosing(e);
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

        private void OnExitClick(object sender, RoutedEventArgs e)
        {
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