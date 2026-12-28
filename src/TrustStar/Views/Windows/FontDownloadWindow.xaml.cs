using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using TrustStar.Services.Interfaces;
using TrustStar.ViewModels;
using Wpf.Ui.Controls;

namespace TrustStar.Views.Windows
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
                _log?.LogWarning("[字体] 下载窗口图片资源缺失，已隐藏图片区");
                _log?.LogDebug("[字体] 下载窗口：Assets\\titlelogo.png 未找到");
            }
            catch (Exception ex)
            {
                _log?.LogWarning("[字体] 下载窗口图片加载失败，已隐藏图片区");
                _log?.LogDebug($"[字体] 下载窗口加载 titlelogo.png 失败: {ex.Message}");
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