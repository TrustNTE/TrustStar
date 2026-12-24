using System.Windows;
using StarTrustDPS.ViewModels;

namespace StarTrustDPS.Views.Windows
{
    public partial class UpdateWindow : Window
    {
        private readonly UpdateWindowViewModel _viewModel;

        public UpdateWindow(UpdateWindowViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = viewModel;
            FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("AppFontRegular");
            viewModel.RequestClose += OnRequestClose;
            Loaded += OnLoaded;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoaded;
            await _viewModel.CheckCommand.ExecuteAsync(null);
        }

        private void OnRequestClose() => Dispatcher.Invoke(Close);

        private void OpenReleasesClick(object sender, RoutedEventArgs e)
        {
            // 发布页地址由配置里的更新源派生，默认不带外链，仅保留占位。
        }
    }
}