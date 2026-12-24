using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace StarTrustDPS.Update
{
    public partial class UpdateWindow : Window
    {
        private readonly UpdaterViewModel _vm;
        private bool _isUpdating;

        public UpdateWindow(UpdaterViewModel vm)
        {
            InitializeComponent();
            _vm = vm;
            DataContext = vm;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (_isUpdating)
            {
                e.Cancel = true;
                Program.CancelUpdate();
                UpdateStatus("正在取消更新，请稍候...", isError: true);
                return;
            }
            base.OnClosing(e);
        }

        /// <summary>开始下载 / 校验 / 解压 / 替换；异步在后台线程执行，不阻塞 UI。</summary>
        public async void BeginUpdate()
        {
            if (_isUpdating) return;

            _isUpdating = true;
            RetryBtn.Visibility = Visibility.Collapsed;
            StartBtn.Visibility = Visibility.Collapsed;
            CloseBtn.Visibility = Visibility.Collapsed;
            DownloadProgress.Visibility = Visibility.Visible;

            bool success = await Task.Run(() => Program.StartUpdateAsync(this));

            _isUpdating = false;
            if (!success)
            {
                RetryBtn.Visibility = Visibility.Visible;
                CloseBtn.Visibility = Visibility.Visible;
            }
        }

        /// <summary>初始化失败、清单非法、等待主程序超时等场景：只留关闭按钮。</summary>
        public void SetCloseOnly()
        {
            _isUpdating = false;
            StartBtn.Visibility = Visibility.Collapsed;
            RetryBtn.Visibility = Visibility.Collapsed;
            CloseBtn.Visibility = Visibility.Visible;
        }

        public void UpdateStatus(string message, bool isError = false)
        {
            OnUi(() =>
            {
                _vm.StatusText = message;
                StatusTextBlock.Foreground = isError
                    ? new SolidColorBrush(Color.FromRgb(255, 82, 82))
                    : (Brush)FindResource("TextBrush");
            });
        }

        public void UpdateProgress(double value) => OnUi(() => _vm.ProgressPercent = value);

        public void SetDetail(string text) => OnUi(() => _vm.DetailText = text);

        public void SetProgressText(string text) => OnUi(() => _vm.ProgressText = text);

        /// <summary>完成态：由 Program.StartUpdateAsync 在替换成功后调用。</summary>
        public void ShowDoneState(bool updated, string? version = null)
        {
            _isUpdating = false;
            RetryBtn.Visibility = Visibility.Collapsed;
            CloseBtn.Visibility = Visibility.Collapsed;
            DownloadProgress.Visibility = Visibility.Collapsed;
            UpdateStatus(updated
                ? (string.IsNullOrEmpty(version) ? "您已更新完毕，当前已是最新版本" : $"已更新到 v{version}，当前已是最新版本")
                : "您已安装最新版本，无需更新");
            StartBtn.Visibility = Visibility.Visible;
        }

        private void StartBtn_Click(object sender, RoutedEventArgs e) => Program.LaunchMainAndExit();

        private void RetryBtn_Click(object sender, RoutedEventArgs e) => BeginUpdate();

        private void CloseBtn_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

        private void OnUi(Action action)
        {
            if (Dispatcher.CheckAccess()) action();
            else Dispatcher.Invoke(action);
        }
    }
}