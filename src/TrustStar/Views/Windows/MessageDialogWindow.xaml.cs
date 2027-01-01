using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrustStar.Services.Interfaces;
using Wpf.Ui.Controls;

namespace TrustStar.Views.Windows
{
    /// <summary>弹窗语义类型，决定头部徽章的图标与强调色。</summary>
    public enum MessageDialogKind
    {
        Info,
        Confirm,
        Error
    }

    /// <summary>
    /// 项目统一弹窗：Fluent 风格的模态提示框（图标徽章 + 标题 + 正文 + 底部操作按钮），
    /// 支持信息 / 确认 / 错误提示，以及带示意图和可点击链接的图文提示。
    /// </summary>
    public partial class MessageDialogWindow : FluentWindow
    {
        private const string DialogBrandName = "TrustStar";

        private static readonly SolidColorBrush AccentBrush = CreateFrozenBrush(0xFF, 0x60, 0xCD, 0xFF);
        private static readonly SolidColorBrush AccentTintBrush = CreateFrozenBrush(0x1F, 0x60, 0xCD, 0xFF);
        private static readonly SolidColorBrush AccentStrokeBrush = CreateFrozenBrush(0x38, 0x60, 0xCD, 0xFF);
        private static readonly SolidColorBrush ErrorBrush = CreateFrozenBrush(0xFF, 0xFF, 0x7B, 0x7B);
        private static readonly SolidColorBrush ErrorTintBrush = CreateFrozenBrush(0x24, 0xFF, 0x7B, 0x7B);
        private static readonly SolidColorBrush ErrorStrokeBrush = CreateFrozenBrush(0x44, 0xFF, 0x7B, 0x7B);

        private string _dialogTitle = DialogBrandName;
        private string? _linkUri;
        private ImageSource? _promptImage;

        private MessageDialogWindow()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
            // 正文过长时在弹窗内滚动，避免大段错误信息把弹窗撑出屏幕
            MessageScroll.MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height * 0.45, 180, 460);
        }

        /// <summary>确认框：返回 true = 用户点了主按钮。</summary>
        public static bool ShowConfirm(string title, string message,
            string confirmText = "确定", string cancelText = "取消", Window? owner = null)
        {
            var dialog = Create(MessageDialogKind.Confirm, title, message, owner);
            dialog.PrimaryButton.Content = string.IsNullOrWhiteSpace(confirmText) ? "确定" : confirmText;
            dialog.SecondaryButton.Content = string.IsNullOrWhiteSpace(cancelText) ? "取消" : cancelText;
            dialog.SecondaryButton.Visibility = Visibility.Visible;
            return dialog.ShowDialog() == true;
        }

        /// <summary>信息框：只有一个确认按钮。</summary>
        public static void ShowInfo(string title, string message, string okText = "好的", Window? owner = null)
        {
            ShowSingleButton(MessageDialogKind.Info, title, message, okText, owner);
        }

        /// <summary>错误框：只有一个确认按钮。</summary>
        public static void ShowError(string title, string message, string okText = "好的", Window? owner = null)
        {
            ShowSingleButton(MessageDialogKind.Error, title, message, okText, owner);
        }

        /// <summary>图文提示框：按屏幕工作区自适应大小，示意图可点击查看原图，底部附可点击链接。</summary>
        public static void ShowInfoWithImageAndLink(string title, string message, string imageUri,
            string linkPrompt, string linkText, string linkUri, string okText = "我知道了", Window? owner = null)
        {
            CreateImageLinkDialog(title, message, imageUri, linkPrompt, linkText, linkUri, okText, owner)
                .ShowDialog();
        }

        private static MessageDialogWindow CreateImageLinkDialog(string title, string message, string imageUri,
            string linkPrompt, string linkText, string linkUri, string okText, Window? owner)
        {
            var dialog = Create(MessageDialogKind.Info, title, message, owner);

            Rect workArea = SystemParameters.WorkArea;
            double dialogWidth = Math.Clamp(workArea.Width * 0.62, 680, 1040);
            dialog.Width = dialogWidth;
            dialog.MinWidth = Math.Min(560, dialogWidth);
            dialog.MaxWidth = dialogWidth + 24;

            ImageSource? source = TryLoadAssetImage(imageUri);
            if (source is not null)
            {
                dialog._promptImage = source;
                dialog.PromptImage.Source = source;
                dialog.PromptImage.MaxHeight = Math.Clamp(workArea.Height * 0.5, 300, 600);
                RenderOptions.SetBitmapScalingMode(dialog.PromptImage, BitmapScalingMode.HighQuality);
                dialog.ImageCard.Visibility = Visibility.Visible;
            }
            else
            {
                dialog.ImageCard.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(linkPrompt))
                dialog.LinkPromptText.Text = linkPrompt;
            else
                dialog.LinkPromptText.Visibility = Visibility.Collapsed;

            string linkLabel = string.IsNullOrWhiteSpace(linkText) ? linkUri : linkText;
            if (!string.IsNullOrWhiteSpace(linkLabel))
            {
                dialog.ActionLinkButton.Content = linkLabel;
                dialog._linkUri = linkUri;
            }
            else
            {
                dialog.ActionLinkButton.Visibility = Visibility.Collapsed;
            }

            dialog.ImageLinkPanel.Visibility = Visibility.Visible;
            dialog.PrimaryButton.Content = string.IsNullOrWhiteSpace(okText) ? "我知道了" : okText;
            return dialog;
        }

        private static void ShowSingleButton(MessageDialogKind kind, string title, string message, string okText, Window? owner)
        {
            var dialog = Create(kind, title, message, owner);
            dialog.PrimaryButton.Content = string.IsNullOrWhiteSpace(okText) ? "好的" : okText;
            dialog.ShowDialog();
        }

        private static MessageDialogWindow Create(MessageDialogKind kind, string? title, string? message, Window? owner)
        {
            var dialog = new MessageDialogWindow
            {
                Title = string.IsNullOrWhiteSpace(title) ? DialogBrandName : title.Trim()
            };
            dialog._dialogTitle = dialog.Title;
            dialog.HeadingText.Text = string.IsNullOrWhiteSpace(title) ? "提示" : title.Trim();

            string body = message ?? string.Empty;
            dialog.MessageText.Text = body;
            if (string.IsNullOrWhiteSpace(body))
                dialog.MessageText.Visibility = Visibility.Collapsed;

            Window? resolvedOwner = ResolveOwner(owner);
            if (resolvedOwner is not null)
            {
                dialog.Owner = resolvedOwner;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            dialog.ApplyKind(kind);
            dialog.PrimaryButton.Content = "好的";
            dialog.SecondaryButton.Visibility = Visibility.Collapsed;
            return dialog;
        }

        /// <summary>优先使用调用方指定的宿主窗口，其次当前激活窗口，最后回退主窗口。</summary>
        private static Window? ResolveOwner(Window? owner)
        {
            if (owner is { IsLoaded: true }) return owner;

            Application? app = Application.Current;
            if (app is null) return null;

            foreach (Window window in app.Windows)
            {
                if (window is { IsLoaded: true, IsActive: true } && window is not MessageDialogWindow)
                    return window;
            }

            return app.MainWindow is { IsLoaded: true } main ? main : null;
        }

        private void ApplyKind(MessageDialogKind kind)
        {
            if (kind == MessageDialogKind.Error)
            {
                KindIcon.Symbol = SymbolRegular.ErrorCircle24;
                KindIcon.Foreground = ErrorBrush;
                IconBadge.Background = ErrorTintBrush;
                IconBadge.BorderBrush = ErrorStrokeBrush;
                return;
            }

            KindIcon.Symbol = kind == MessageDialogKind.Confirm ? SymbolRegular.Question24 : SymbolRegular.Info24;
            KindIcon.Foreground = AccentBrush;
            IconBadge.Background = AccentTintBrush;
            IconBadge.BorderBrush = AccentStrokeBrush;
        }

        private void OnPrimaryClick(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void OnSecondaryClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            // 确认框按 Esc 视为取消；单按钮提示按 Esc 直接关闭
            DialogResult = SecondaryButton.Visibility != Visibility.Visible;
        }

        private void OnImageCardClick(object sender, MouseButtonEventArgs e)
        {
            if (_promptImage is null) return;
            ShowOriginalImageWindow(_promptImage, _dialogTitle, this);
            e.Handled = true;
        }

        private void OnActionLinkClick(object sender, RoutedEventArgs e)
        {
            string? target = _linkUri;
            if (string.IsNullOrWhiteSpace(target) ||
                !Uri.TryCreate(target, UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                LogWarning($"[弹窗] 链接地址无效，已忽略：{target}");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ObjectDisposedException)
            {
                LogWarning($"[弹窗] 打开链接失败：{ex.Message}");
            }
        }

        /// <summary>点击提示框里的示意图后，用独立窗口按原始像素尺寸展示（屏幕放不下时提供滚动）。</summary>
        private static void ShowOriginalImageWindow(ImageSource source, string title, Window? owner)
        {
            Rect workArea = SystemParameters.WorkArea;
            int pixelWidth = source is BitmapSource bitmap ? bitmap.PixelWidth : 992;
            int pixelHeight = source is BitmapSource bitmap2 ? bitmap2.PixelHeight : 617;

            var image = new System.Windows.Controls.Image
            {
                Source = source,
                Stretch = Stretch.None,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12)
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

            var scrollViewer = new System.Windows.Controls.ScrollViewer
            {
                HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                Content = image
            };

            var titleBar = new TitleBar
            {
                Title = $"{title} - 原图",
                ShowMinimize = false,
                ShowMaximize = true
            };

            var root = new System.Windows.Controls.Grid();
            root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            System.Windows.Controls.Grid.SetRow(titleBar, 0);
            System.Windows.Controls.Grid.SetRow(scrollViewer, 1);
            root.Children.Add(titleBar);
            root.Children.Add(scrollViewer);

            bool hasOwner = owner is { IsLoaded: true };
            var viewer = new FluentWindow
            {
                Title = $"{title} - 原图",
                Owner = hasOwner ? owner : null,
                Width = Math.Min(workArea.Width * 0.88, pixelWidth + 48),
                Height = Math.Min(workArea.Height * 0.88, pixelHeight + 78),
                MinWidth = 520,
                MinHeight = 380,
                WindowStartupLocation = hasOwner ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                WindowBackdropType = WindowBackdropType.Mica,
                ExtendsContentIntoTitleBar = true,
                ResizeMode = ResizeMode.CanResize,
                ShowInTaskbar = false,
                Content = root
            };
            viewer.SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
            viewer.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Escape) viewer.Close();
            };
            viewer.Show();
            viewer.Activate();
        }

        private static ImageSource? TryLoadAssetImage(string imageUri)
        {
            if (string.IsNullOrWhiteSpace(imageUri) || !Uri.TryCreate(imageUri, UriKind.Absolute, out Uri? uri))
            {
                LogWarning($"[弹窗] 示意图地址无效：{imageUri}");
                return null;
            }

            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = uri;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception ex) when (ex is IOException or FileFormatException or UriFormatException or NotSupportedException or InvalidOperationException)
            {
                LogWarning($"[弹窗] 示意图加载失败：{ex.Message}");
                return null;
            }
        }

        private static SolidColorBrush CreateFrozenBrush(byte alpha, byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
            brush.Freeze();
            return brush;
        }

        private static void LogWarning(string message)
        {
            IServiceProvider? services = App.Services;
            if (services?.GetService(typeof(ILogService)) is ILogService log)
                log.LogWarning(message);
        }
    }
}
