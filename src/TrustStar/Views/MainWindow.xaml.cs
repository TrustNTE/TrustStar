using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrustStar.Helpers.Presentation;
using TrustStar.Services;
using TrustStar.Services.ChildSession;
using TrustStar.Services.Interfaces;
using TrustStar.ViewModels;
using TrustStar.Views.Controls;
using TrustStar.Views.Pages;
using Wpf.Ui;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Controls;

namespace TrustStar.Views
{
    public partial class MainWindow : FluentWindow, INavigationWindow
    {
        private readonly INavigationService _navigationService;
        private readonly NotifyIconViewModel _notifyIconViewModel;
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IChildSessionService _childSession;
        private TrayIcon? _trayIcon;
        private Type _currentPageType = typeof(StartPage);
        private bool _isExitRequested;
        private WindowState _restoreWindowState = WindowState.Normal;

        public MainWindow(INavigationService navigationService, INavigationViewPageProvider pageProvider,
            MainWindowViewModel viewModel, NotifyIconViewModel notifyIconViewModel,
            IConfigService config, ILogService log, IChildSessionService childSession)
        {
            InitializeComponent();
            DataContext = viewModel;

            _navigationService = navigationService;
            _notifyIconViewModel = notifyIconViewModel;
            _config = config;
            _log = log;
            _childSession = childSession;
            ((ContextMenu)FindResource("TrayMenu")).DataContext = notifyIconViewModel;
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

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _trayIcon = new TrayIcon(
                (ContextMenu)FindResource("TrayMenu"),
                () => _notifyIconViewModel.ShowOrHideCommand.Execute(null),
                LoadTrayIcon(),
                "TrustStar - Trust与你同在！",
                _log);
        }

        private static ImageSource LoadTrayIcon()
        {
            var frame = BitmapFrame.Create(
                new Uri("pack://application:,,,/Assets/titlelogo.ico"),
                BitmapCreateOptions.None,
                BitmapCacheOption.OnLoad);
            frame.Freeze();
            return frame;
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

        private void MinimizeToTray_Click(object sender, RoutedEventArgs e) => HideToTray();

        private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        /// <summary>隐藏主窗口到系统托盘，并记住隐藏前是最大化还是普通状态。</summary>
        public void HideToTray()
        {
            if (!IsVisible) return;
            _restoreWindowState = WindowState == WindowState.Maximized
                ? WindowState.Maximized
                : WindowState.Normal;
            Hide();
            WindowState = WindowState.Normal;
        }

        private void MaximizeWindow_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_isExitRequested && !Dispatcher.HasShutdownStarted)
            {
                // 开启「退出时最小化到系统托盘」时，点击关闭按钮只收起主窗口，进程继续在托盘运行。
                if (_config.Current.ExitToTray)
                {
                    e.Cancel = true;
                    HideToTray();
                    base.OnClosing(e);
                    return;
                }

                // 退出前阻止主程序与仍在运行的桌面分身同时退出，提示用户先停止桌面分身。
                if (!EnsureChildSessionClosedBeforeExit())
                {
                    e.Cancel = true;
                    base.OnClosing(e);
                    return;
                }
            }

            if (!_isExitRequested)
            {
                _isExitRequested = true;
                Application.Current.Shutdown();
            }
            base.OnClosing(e);
        }

        /// <summary>托盘菜单「退出」：先做桌面分身退出保护，再标记为主动退出（绕过关闭到托盘）。</summary>
        public void ExitApplication()
        {
            if (!EnsureChildSessionClosedBeforeExit()) return;
            _isExitRequested = true;
            Application.Current.Shutdown();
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
            _trayIcon?.Dispose();
            _trayIcon = null;
            _notifyIconViewModel.Dispose();
            (DataContext as IDisposable)?.Dispose();
            base.OnClosed(e);
        }

        /// <summary>从系统托盘恢复主窗口，并还原隐藏前的最大化状态。</summary>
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