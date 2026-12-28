using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;

namespace TrustStar.Helpers.Presentation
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
            string confirmText = "确定", string cancelText = "取消", Window? owner = null)
        {
            var box = Create(title, BuildBody(message), owner);
            box.PrimaryButtonText = confirmText;
            box.CloseButtonText = cancelText;
            var task = box.ShowDialogAsync();
            PumpUntil(task);
            return task.GetAwaiter().GetResult() == Wpf.Ui.Controls.MessageBoxResult.Primary;
        }

        /// <summary>信息框：只有一个确认按钮。</summary>
        public static void Info(string title, string message, string okText = "好的", Window? owner = null)
        {
            var box = Create(title, BuildBody(message), owner);
            box.CloseButtonText = okText;
            PumpUntil(box.ShowDialogAsync());
        }

        /// <summary>信息框（带示意图与可点击链接）：按屏幕工作区自适应放大，图片可点击查看原图。</summary>
        public static void InfoWithImageAndLink(string title, string message, string imageUri,
            string linkPrompt, string linkText, string linkUri, string okText = "我知道了", Window? owner = null)
        {
            var workArea = SystemParameters.WorkArea;
            double dialogWidth = Math.Clamp(workArea.Width * 0.62, 680, 1040);
            double panelWidth = Math.Max(520, dialogWidth - 72);
            double imageMaxHeight = Math.Clamp(workArea.Height * 0.55, 320, 620);
            var box = Create(title, BuildImageLinkBody(title, message, imageUri, linkPrompt, linkText, linkUri,
                    panelWidth, imageMaxHeight), owner,
                minWidth: Math.Min(560, dialogWidth), maxWidth: dialogWidth + 24);
            box.CloseButtonText = okText;
            PumpUntil(box.ShowDialogAsync());
        }

        /// <summary>错误框：只有一个确认按钮。</summary>
        public static void Error(string title, string message, string okText = "好的", Window? owner = null)
        {
            var box = Create(title, BuildBody(message), owner);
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

        private static Wpf.Ui.Controls.MessageBox Create(string title, object content, Window? owner = null,
            double minWidth = 360, double maxWidth = 560)
        {
            // 优先挂到调用方窗口：桌面分身可能置顶或独立于主窗口，挂在主窗口时弹框会被遮住。
            var activeOwner = owner is { IsLoaded: true }
                ? owner
                : Application.Current?.MainWindow is { IsLoaded: true } mainWindow
                    ? mainWindow
                    : null;
            return new Wpf.Ui.Controls.MessageBox
            {
                Title = title,
                Content = content,
                SizeToContent = SizeToContent.WidthAndHeight,
                MinWidth = minWidth,
                MaxWidth = maxWidth,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = activeOwner is null
                    ? WindowStartupLocation.CenterScreen
                    : WindowStartupLocation.CenterOwner,
                Owner = activeOwner,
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

        private static StackPanel BuildImageLinkBody(string title, string message, string imageUri,
            string linkPrompt, string linkText, string linkUri, double panelWidth, double imageMaxHeight)
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = new Thickness(8, 4, 8, 8),
                Width = panelWidth
            };

            var text = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            panel.Children.Add(text);

            ImageSource? source = TryLoadAssetImage(imageUri);
            if (source is not null)
            {
                var image = new Image
                {
                    Source = source,
                    MaxWidth = panelWidth,
                    MaxHeight = imageMaxHeight,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    Margin = new Thickness(0, 12, 0, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = "点击查看原图"
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                image.MouseLeftButtonUp += (_, args) =>
                {
                    args.Handled = true;
                    ShowOriginalImageWindow(source, title, Window.GetWindow(image));
                };
                panel.Children.Add(image);
            }

            var prompt = new TextBlock
            {
                Text = linkPrompt,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Margin = new Thickness(0, 12, 0, 0)
            };
            prompt.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            panel.Children.Add(prompt);

            var hyperlink = new Hyperlink { NavigateUri = new Uri(linkUri) };
            hyperlink.Inlines.Add(new Run(linkText));
            hyperlink.RequestNavigate += (_, args) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = linkUri,
                        UseShellExecute = true
                    });
                }
                catch { }
                args.Handled = true;
            };

            var linkBlock = new TextBlock { Margin = new Thickness(0, 4, 0, 0), FontSize = 13 };
            linkBlock.Inlines.Add(hyperlink);
            panel.Children.Add(linkBlock);
            return panel;
        }

        /// <summary>点击提示框里的示意图后，用独立窗口按原始像素尺寸展示（屏幕放不下时提供滚动）。</summary>
        private static void ShowOriginalImageWindow(ImageSource source, string title, Window? owner)
        {
            var workArea = SystemParameters.WorkArea;
            int pixelWidth = source is BitmapSource bitmap ? bitmap.PixelWidth : 992;
            int pixelHeight = source is BitmapSource bitmap2 ? bitmap2.PixelHeight : 617;

            var image = new Image
            {
                Source = source,
                Stretch = Stretch.None,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12)
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

            var viewer = new Window
            {
                Title = $"{title} - 原图",
                Owner = owner is { IsLoaded: true } ? owner : null,
                Width = Math.Min(workArea.Width * 0.88, pixelWidth + 48),
                Height = Math.Min(workArea.Height * 0.88, pixelHeight + 78),
                MinWidth = 520,
                MinHeight = 380,
                WindowStartupLocation = owner is { IsLoaded: true }
                    ? WindowStartupLocation.CenterOwner
                    : WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.CanResize,
                ShowInTaskbar = false,
                Content = new ScrollViewer
                {
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = image
                }
            };
            viewer.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Escape) viewer.Close();
            };
            viewer.Show();
            viewer.Activate();
        }

        private static ImageSource? TryLoadAssetImage(string uri)
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri(uri, UriKind.Absolute);
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch
            {
                return null;
            }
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