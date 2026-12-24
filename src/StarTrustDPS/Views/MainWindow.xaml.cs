using System.ComponentModel;
using System.Windows;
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
        private Type _currentPageType = typeof(DashboardPage);

        public MainWindow(INavigationService navigationService, INavigationViewPageProvider pageProvider, MainWindowViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;

            _navigationService = navigationService;
            RootNavigation.SetPageProviderService(pageProvider);
            _navigationService.SetNavigationControl(RootNavigation);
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
            _navigationService.Navigate(typeof(DashboardPage));
            if (DataContext is MainWindowViewModel vm)
                await vm.RunStartupTasksAsync();
        }

        /// <summary>点击左侧「伤害排行」直接打开独立弹窗，不改变主窗口当前页面与导航高亮。</summary>
        private void RankingNavItem_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainWindowViewModel vm)
                vm.OpenRankingCommand.Execute(null);

            // NavigationView 点击菜单项后会自行把该项设为 IsActive，这里恢复主页面高亮
            Dispatcher.BeginInvoke(new Action(() =>
            {
                RankingNavItem.IsActive = false;
                foreach (var item in RootNavigation.MenuItems.OfType<NavigationViewItem>())
                {
                    if (item != RankingNavItem && item.TargetPageType == _currentPageType)
                    {
                        item.IsActive = true;
                        break;
                    }
                }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            Application.Current.Shutdown();
        }

        protected override void OnClosed(EventArgs e)
        {
            (DataContext as IDisposable)?.Dispose();
            base.OnClosed(e);
        }

        public void ShowWindow()
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }

        public INavigationView GetNavigation() => RootNavigation;
        public bool Navigate(Type pageType) => _navigationService.Navigate(pageType);
        public void SetPageService(INavigationViewPageProvider pageProvider) => RootNavigation.SetPageProviderService(pageProvider);
        public void SetServiceProvider(IServiceProvider serviceProvider) { }
        public void CloseWindow() => Close();
    }
}