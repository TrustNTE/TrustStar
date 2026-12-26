using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.ViewModels;
using Wpf.Ui.Controls;

namespace StarTrustDPS.Views.Windows
{
    /// <summary>字体包下载窗口（移植自 TrustSP）。</summary>
    public partial class FontDownloadWindow : FluentWindow
    {
        private readonly ILogService? _log;
        private readonly FontDownloadWindowViewModel _vm;

        public FontDownloadWindow(FontDownloadWindowViewModel vm, ILogService? log = null)
        {
            InitializeComponent();
            _log = log;
            _vm = vm;
            DataContext = vm;
            vm.CloseRequested += () => { try { Close(); } catch { } };
            Loaded += (_, _) =>
            {
                LoadLogo();
                _vm.Start();
            };
        }

        private void LoadLogo()
        {
            try
            {
                Logo.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/titlelogo.png"));
                return;
            }
            catch { }

            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "Assets", "titlelogo.png");
                if (File.Exists(path))
                {
                    Logo.Source = new BitmapImage(new Uri(path, UriKind.Absolute));
                    return;
                }
                _log?.Log("[字体] 下载窗口：Assets\\titlelogo.png 未找到，已隐藏图片区。");
            }
            catch (Exception ex)
            {
                _log?.Log("[字体] 下载窗口：加载 titlelogo.png 失败: " + ex.Message);
            }
            Logo.Visibility = Visibility.Collapsed;
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _vm.Cancel();
        }
    }
}