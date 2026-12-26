using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;

namespace StarTrustDPS.Helpers.Presentation
{
    /// <summary>
    /// 主题化消息框：跟随 WPF-UI 深浅主题，正文用程序 logo（Assets\titlelogo.png），
    /// 标题栏图标用 Assets\titlelogo.ico，替代 Win32 经典 MessageBox。
    /// </summary>
    public static class UiMessageBox
    {
        private static ImageSource? _appIcon;
        private static ImageSource? _logoImage;

        /// <summary>确认框：返回 true = 用户点了主按钮。</summary>
        public static bool Confirm(string title, string message,
            string confirmText = "确定", string cancelText = "取消")
        {
            var box = Create(title, BuildBody(message));
            box.PrimaryButtonText = confirmText;
            box.CloseButtonText = cancelText;
            var task = box.ShowDialogAsync();
            PumpUntil(task);
            return task.GetAwaiter().GetResult() == Wpf.Ui.Controls.MessageBoxResult.Primary;
        }

        /// <summary>信息框：只有一个确认按钮。</summary>
        public static void Info(string title, string message, string okText = "好的")
        {
            var box = Create(title, BuildBody(message));
            box.CloseButtonText = okText;
            PumpUntil(box.ShowDialogAsync());
        }

        /// <summary>错误框：只有一个确认按钮。</summary>
        public static void Error(string title, string message, string okText = "好的")
        {
            var box = Create(title, BuildBody(message));
            box.CloseButtonText = okText;
            PumpUntil(box.ShowDialogAsync());
        }

        /// <summary>同步接口里等待异步弹窗完成：在当前 UI 线程推一个 DispatcherFrame 处理消息，避免阻塞死锁。</summary>
        private static void PumpUntil(Task task)
        {
            if (task.IsCompleted) return;

            var frame = new DispatcherFrame();
            var dispatcher = Dispatcher.CurrentDispatcher;
            task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)));
            Dispatcher.PushFrame(frame);
        }

        private static Wpf.Ui.Controls.MessageBox Create(string title, object content)
        {
            var owner = Application.Current?.MainWindow;
            return new Wpf.Ui.Controls.MessageBox
            {
                Title = title,
                Content = content,
                SizeToContent = SizeToContent.WidthAndHeight,
                MinWidth = 360,
                MaxWidth = 560,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = owner is null || !owner.IsLoaded
                    ? WindowStartupLocation.CenterScreen
                    : WindowStartupLocation.CenterOwner,
                Owner = owner is not null && owner.IsLoaded ? owner : null,
                Icon = TryLoadAppIcon()
            };
        }

        private static StackPanel BuildBody(string message)
        {
            var text = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 420
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

            var panel = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = new Thickness(8, 4, 8, 8)
            };

            var logo = TryLoadLogoImage();
            if (logo is not null)
            {
                var image = new Image
                {
                    Source = logo,
                    Width = 32,
                    Height = 32,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                    Margin = new Thickness(0, 0, 0, 10)
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                panel.Children.Add(image);
            }

            panel.Children.Add(text);
            return panel;
        }

        private static ImageSource? TryLoadAppIcon()
        {
            try
            {
                _appIcon ??= new BitmapImage(new Uri("pack://application:,,,/Assets/titlelogo.ico"));
                return _appIcon;
            }
            catch
            {
                return null;
            }
        }

        private static ImageSource? TryLoadLogoImage()
        {
            if (_logoImage is not null) return _logoImage;

            try
            {
                var ico = new BitmapImage();
                ico.BeginInit();
                ico.UriSource = new Uri("pack://application:,,,/Assets/titlelogo.ico");
                ico.CacheOption = BitmapCacheOption.OnLoad;
                ico.EndInit();
                ico.Freeze();
                _logoImage = ico;
                return _logoImage;
            }
            catch { }

            try
            {
                var png = new BitmapImage(new Uri("pack://application:,,,/Assets/titlelogo.png"));
                png.Freeze();
                _logoImage = png;
                return _logoImage;
            }
            catch
            {
                return null;
            }
        }
    }
}