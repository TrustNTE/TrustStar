using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TrustStar.Models.ChildSession;
using TrustStar.ViewModels.ChildSession;
using TrustStar.Views.ChildSession.Controls;

namespace TrustStar.Views.ChildSession
{
    /// <summary>
    /// 桌面分身容器窗口：承载 RDP ActiveX 画面并显示连接控制。
    /// RDP 控件是 WinForms 宿主，因此窗口只处理宿主生命周期、窗口位置/比例和关闭确认，
    /// 业务状态与命令都留在视图模型里，避免视图直接操作会话。
    /// </summary>
    public partial class ChildSessionWindow : Wpf.Ui.Controls.FluentWindow
    {
        private const int WmSizing = 0x0214;
        private const int WmszLeft = 1;
        private const int WmszRight = 2;
        private const int WmszTop = 3;
        private const int WmszTopLeft = 4;
        private const int WmszTopRight = 5;
        private const int WmszBottom = 6;
        private const int WmszBottomLeft = 7;
        private const int WmszBottomRight = 8;
        private const double DefaultWindowWidth = 1280d;
        private const double SmallWindowWidth = 500d;
        private const double TitleBarHeight = 32d;
        private const double AspectRatio = 16d / 9d;

        private readonly ChildSessionWindowViewModel _viewModel;
        private readonly DispatcherTimer _positionSaveTimer;
        private HwndSource? _source;
        private IntPtr _windowHandle;
        private bool _fullScreenHotKeyRegistered;
        private const int FullScreenHotKeyId = 0x5453;
        private const int WmHotKey = 0x0312;
        private const uint ModNoRepeat = 0x4000;
        private const uint VkF11 = 0x7A;
        private bool _closeRequestInProgress;
        private bool _changingLayout;
        private bool _isFullScreenApplied;
        private bool _applyingFullScreen;
        private WindowState _preFullScreenWindowState = WindowState.Normal;
        private ResizeMode _preFullScreenResizeMode = ResizeMode.CanResize;
        private Rect _preFullScreenBounds;

        internal RdpActiveXHost RdpHost { get; } = new();

        internal bool AllowClose { get; set; }

        public ChildSessionWindow(ChildSessionWindowViewModel viewModel)
        {
            DataContext = _viewModel = viewModel;
            InitializeComponent();
            RdpFormsHost.Child = RdpHost;

            _positionSaveTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(450)
            };
            _positionSaveTimer.Tick += OnPositionSaveTimerTick;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            Loaded += OnWindowLoaded;
            LocationChanged += OnWindowLocationChanged;
            PreviewKeyDown += OnPreviewKeyDown;
            Activated += OnWindowActivated;
            Deactivated += OnWindowDeactivated;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _source = PresentationSource.FromVisual(this) as HwndSource;
            _windowHandle = _source?.Handle ?? IntPtr.Zero;
            _source?.AddHook(WndProc);
            if (IsActive) RegisterFullScreenHotKey();
        }

        private void OnWindowActivated(object? sender, EventArgs e) => RegisterFullScreenHotKey();

        private void OnWindowDeactivated(object? sender, EventArgs e) => UnregisterFullScreenHotKey();

        private void RegisterFullScreenHotKey()
        {
            if (_fullScreenHotKeyRegistered || _windowHandle == IntPtr.Zero) return;
            // 全屏时标题栏已隐藏，RDP ActiveX 又会吞掉普通键盘消息；窗口激活期间注册 F11 热键保证随时能退出全屏。
            _fullScreenHotKeyRegistered = RegisterHotKey(_windowHandle, FullScreenHotKeyId, ModNoRepeat, VkF11);
        }

        private void UnregisterFullScreenHotKey()
        {
            if (!_fullScreenHotKeyRegistered || _windowHandle == IntPtr.Zero) return;
            UnregisterHotKey(_windowHandle, FullScreenHotKeyId);
            _fullScreenHotKeyRegistered = false;
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            _changingLayout = true;
            try
            {
                ApplySavedPosition(_viewModel.NormalWindowPosition, DefaultWindowWidth);
            }
            finally
            {
                _changingLayout = false;
            }

            if (_viewModel.IsFullScreen)
                ApplyFullScreen(true);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_fullScreenHotKeyRegistered || e.Key != Key.F11) return;
            _viewModel.ToggleFullScreenCommand.Execute(null);
            e.Handled = true;
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ChildSessionWindowViewModel.IsSmallWindowMode))
                ApplySmallWindowMode(_viewModel.IsSmallWindowMode);
            else if (e.PropertyName == nameof(ChildSessionWindowViewModel.IsFullScreen))
                ApplyFullScreen(_viewModel.IsFullScreen);
        }

        private void ApplyFullScreen(bool fullScreen)
        {
            if (_isFullScreenApplied == fullScreen) return;

            _applyingFullScreen = true;
            try
            {
                if (fullScreen)
                {
                    _preFullScreenWindowState = WindowState;
                    _preFullScreenResizeMode = ResizeMode;
                    _preFullScreenBounds = WindowState == WindowState.Maximized
                        ? RestoreBounds
                        : new Rect(Left, Top, Width, Height);
                    if (WindowState != WindowState.Normal)
                        WindowState = WindowState.Normal;

                    ResizeMode = ResizeMode.NoResize;
                    WindowTitleBar.Visibility = Visibility.Collapsed;

                    var handle = new WindowInteropHelper(this).Handle;
                    var screen = System.Windows.Forms.Screen.FromHandle(handle);
                    var monitorBounds = screen.Bounds;
                    var dpi = VisualTreeHelper.GetDpi(this);
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = monitorBounds.Left / dpi.DpiScaleX;
                    Top = monitorBounds.Top / dpi.DpiScaleY;
                    Width = monitorBounds.Width / dpi.DpiScaleX;
                    Height = monitorBounds.Height / dpi.DpiScaleY;
                    _isFullScreenApplied = true;
                    return;
                }

                _isFullScreenApplied = false;
                WindowTitleBar.Visibility = Visibility.Visible;
                ResizeMode = _preFullScreenResizeMode;
                WindowState = WindowState.Normal;
                Left = _preFullScreenBounds.Left;
                Top = _preFullScreenBounds.Top;
                Width = _preFullScreenBounds.Width;
                Height = _preFullScreenBounds.Height;
                if (_preFullScreenWindowState != WindowState.Normal)
                    WindowState = _preFullScreenWindowState;
            }
            finally
            {
                _applyingFullScreen = false;
            }
        }

        private void ApplySmallWindowMode(bool smallWindowMode)
        {
            if (_isFullScreenApplied)
                _viewModel.IsFullScreen = false;

            // 小窗与普通窗口各自记忆位置，切换前先把当前坐标归档到原模式，避免丢失用户摆好的布局。
            SaveCurrentPosition();
            _changingLayout = true;
            try
            {
                var targetWidth = smallWindowMode ? SmallWindowWidth : DefaultWindowWidth;
                Width = targetWidth;
                Height = targetWidth / AspectRatio + TitleBarHeight;
                var saved = smallWindowMode
                    ? _viewModel.SmallWindowPosition
                    : _viewModel.NormalWindowPosition;
                ApplySavedPosition(saved, targetWidth);
            }
            finally
            {
                _changingLayout = false;
            }
        }

        private void ApplySavedPosition(WindowPositionConfig? position, double windowWidth)
        {
            if (position is not null && TryRestorePosition(position, windowWidth)) return;

            // 没有历史位置或历史位置已落在屏幕外时，保留系统居中结果，避免窗口打开后看不见。
            if (!IsLoaded && WindowStartupLocation == WindowStartupLocation.CenterScreen) return;

            var workArea = SystemParameters.WorkArea;
            Left = workArea.Left + Math.Max(0, (workArea.Width - windowWidth) / 2);
            Top = workArea.Top + Math.Max(0, (workArea.Height - ActualHeight) / 2);
        }

        private bool TryRestorePosition(WindowPositionConfig position, double windowWidth)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var left = position.Left / dpi.DpiScaleX;
            var top = position.Top / dpi.DpiScaleY;
            var height = windowWidth / AspectRatio + TitleBarHeight;
            var virtualLeft = SystemParameters.VirtualScreenLeft;
            var virtualTop = SystemParameters.VirtualScreenTop;
            var virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
            var virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

            // 至少留出一小块标题栏和内容区在可见范围内，防止拔掉外接屏后窗口完全跑到屏幕外。
            if (left + windowWidth < virtualLeft + 80
                || left > virtualRight - 80
                || top + 40 < virtualTop
                || top > virtualBottom - 80)
            {
                return false;
            }

            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
            return true;
        }

        private void OnWindowLocationChanged(object? sender, EventArgs e)
        {
            if (_changingLayout || _applyingFullScreen || _isFullScreenApplied || WindowState != WindowState.Normal) return;
            _positionSaveTimer.Stop();
            _positionSaveTimer.Start();
        }

        private void OnPositionSaveTimerTick(object? sender, EventArgs e)
        {
            _positionSaveTimer.Stop();
            SaveCurrentPosition();
        }

        private void SaveCurrentPosition()
        {
            if (!IsLoaded || _changingLayout || _applyingFullScreen || _isFullScreenApplied || WindowState != WindowState.Normal) return;
            if (!IsVisible) return;

            try
            {
                var topLeft = PointToScreen(new Point(0, 0));
                var position = new WindowPositionConfig((int)Math.Round(topLeft.X), (int)Math.Round(topLeft.Y));
                if (_viewModel.IsSmallWindowMode)
                    _viewModel.SmallWindowPosition = position;
                else
                    _viewModel.NormalWindowPosition = position;
            }
            catch (InvalidOperationException)
            {
                // 窗口句柄尚未创建完成时无法换算屏幕坐标，等下一次位置变化再保存即可。
            }
        }

        private IntPtr WndProc(IntPtr hWnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WmHotKey && wParam.ToInt32() == FullScreenHotKeyId)
            {
                _viewModel.ToggleFullScreenCommand.Execute(null);
                handled = true;
                return IntPtr.Zero;
            }

            if (message != WmSizing
                || !_viewModel.KeepAspectRatio
                || WindowState != WindowState.Normal
                || lParam == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            var sizingEdge = unchecked((int)wParam.ToInt64());
            var rect = Marshal.PtrToStructure<NativeRect>(lParam);
            if (!ConstrainRect(hWnd, ref rect, sizingEdge))
                return IntPtr.Zero;

            Marshal.StructureToPtr(rect, lParam, false);
            handled = true;
            return new IntPtr(1);
        }

        private bool ConstrainRect(IntPtr hWnd, ref NativeRect rect, int sizingEdge)
        {
            if (sizingEdge is < WmszLeft or > WmszBottomRight) return false;
            if (!GetWindowRect(hWnd, out var windowRect)) return false;
            if (RdpFormsHost.ActualWidth <= 0 || RdpFormsHost.ActualHeight <= 0) return false;

            var contentTopLeft = RdpFormsHost.PointToScreen(new Point(0, 0));
            var contentBottomRight = RdpFormsHost.PointToScreen(
                new Point(RdpFormsHost.ActualWidth, RdpFormsHost.ActualHeight));
            var contentWidth = Math.Abs(contentBottomRight.X - contentTopLeft.X);
            var contentHeight = Math.Abs(contentBottomRight.Y - contentTopLeft.Y);
            if (contentWidth <= 0 || contentHeight <= 0) return false;

            var frameWidth = Math.Max(0, windowRect.Right - windowRect.Left - contentWidth);
            var frameHeight = Math.Max(0, windowRect.Bottom - windowRect.Top - contentHeight);
            var dpi = VisualTreeHelper.GetDpi(this);
            var minimumOuterWidth = MinWidth * dpi.DpiScaleX;
            var minimumOuterHeight = MinHeight * dpi.DpiScaleY;
            var minimumContentWidth = Math.Max(
                1,
                Math.Max(minimumOuterWidth - frameWidth, (minimumOuterHeight - frameHeight) * AspectRatio));
            var minimumContentHeight = minimumContentWidth / AspectRatio;

            var requestedWidth = Math.Max(1, rect.Right - rect.Left);
            var requestedHeight = Math.Max(1, rect.Bottom - rect.Top);
            var widthDrivenContentWidth = Math.Max(minimumContentWidth, requestedWidth - frameWidth);
            var widthDrivenHeight = widthDrivenContentWidth / AspectRatio + frameHeight;
            var heightDrivenContentHeight = Math.Max(minimumContentHeight, requestedHeight - frameHeight);
            var heightDrivenWidth = heightDrivenContentHeight * AspectRatio + frameWidth;

            var useWidthAsDriver = sizingEdge is WmszLeft or WmszRight
                || (sizingEdge is WmszTopLeft or WmszTopRight or WmszBottomLeft or WmszBottomRight
                    && Math.Abs(widthDrivenHeight - requestedHeight)
                    <= Math.Abs(heightDrivenWidth - requestedWidth) / AspectRatio);

            var targetWidth = Math.Max(1, (int)Math.Round(
                useWidthAsDriver ? widthDrivenContentWidth + frameWidth : heightDrivenWidth));
            var targetHeight = Math.Max(1, (int)Math.Round(
                useWidthAsDriver ? widthDrivenHeight : heightDrivenContentHeight + frameHeight));

            if (sizingEdge is WmszLeft or WmszTopLeft or WmszBottomLeft)
                rect.Left = rect.Right - targetWidth;
            else
                rect.Right = rect.Left + targetWidth;

            if (sizingEdge is WmszTop or WmszTopLeft or WmszTopRight)
                rect.Top = rect.Bottom - targetHeight;
            else
                rect.Bottom = rect.Top + targetHeight;

            return true;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (AllowClose || Dispatcher.HasShutdownStarted)
            {
                base.OnClosing(e);
                return;
            }

            e.Cancel = true;
            base.OnClosing(e);
            if (_closeRequestInProgress) return;

            _closeRequestInProgress = true;
            SaveCurrentPosition();
            if (!_viewModel.HasChildSession)
            {
                _closeRequestInProgress = false;
                Hide();
                return;
            }

            // 关闭确认改为普通异步流程，不在 OnClosing 里嵌套 PushFrame 消息泵，避免重入和未观察任务异常。
            _ = ConfirmAndLogoffAsync();
        }

        private async Task ConfirmAndLogoffAsync()
        {
            try
            {
                if (!await ConfirmLogoffAsync())
                    return;

                await _viewModel.LogoffAndHideAsync();
            }
            finally
            {
                _closeRequestInProgress = false;
            }
        }

        private async Task<bool> ConfirmLogoffAsync()
        {
            var box = new Wpf.Ui.Controls.MessageBox
            {
                Title = "关闭 TrustStar 桌面分身",
                Content = "关闭会断开 RDP 并注销桌面分身，其中所有正在运行的软件都会被关闭，未保存的数据会丢失。是否继续？",
                PrimaryButtonText = "确定",
                CloseButtonText = "取消",
                SizeToContent = SizeToContent.WidthAndHeight,
                MinWidth = 400,
                MaxWidth = 560,
                ResizeMode = ResizeMode.NoResize,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            return await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary;
        }

        protected override void OnClosed(EventArgs e)
        {
            _positionSaveTimer.Stop();
            _positionSaveTimer.Tick -= OnPositionSaveTimerTick;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            Loaded -= OnWindowLoaded;
            LocationChanged -= OnWindowLocationChanged;
            PreviewKeyDown -= OnPreviewKeyDown;
            Activated -= OnWindowActivated;
            Deactivated -= OnWindowDeactivated;
            UnregisterFullScreenHotKey();
            _source?.RemoveHook(WndProc);
            _source = null;

            RdpFormsHost.Child = null;
            RdpHost.Dispose();
            _viewModel.Dispose();
            base.OnClosed(e);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }
}