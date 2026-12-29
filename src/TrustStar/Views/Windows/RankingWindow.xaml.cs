using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using TrustStar.Models;
using TrustStar.Services.Interfaces;
using TrustStar.ViewModels;

namespace TrustStar.Views.Windows
{
    /// <summary>
    /// 独立伤害排行弹窗：单行紧凑顶栏（DPS/承伤/治疗切换/刷新/置顶/窗口控制）+ 虚拟化表格。
    /// 统一透明 Window + WindowChrome：支持背景/玩家数据透明度；窗口置顶时仅最上方一条顶栏可交互，
    /// 顶栏下方通过动态 WS_EX_TRANSPARENT + WM_NCHITTEST 透传鼠标到下方游戏；取消置顶立即恢复正常交互。
    /// 字体按窗口宽度统一缩放。
    /// </summary>
    public partial class RankingWindow : Window
    {
        private const double DesignWidth = 920d;
        private const double BaseFontSize = 14d;
        private const double MinFontSize = 10.5d;
        private const double MaxFontSize = 20d;
        private const int WmNchittest = 0x0084;
        private const int Httransparent = -1;
        private const int WmGetMinMaxInfo = 0x0024;
        private const uint MonitorDefaultToNearest = 2;
        private const int GwlExStyle = -20;
        private const long WsExTransparent = 0x00000020L;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            public NativePoint Reserved;
            public NativePoint MaxSize;
            public NativePoint MaxPosition;
            public NativePoint MinTrackSize;
            public NativePoint MaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public NativeRect Monitor;
            public NativeRect Work;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr newValue);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out NativePoint point);

        private readonly RankingViewModel _viewModel;
        private readonly IConfigService _config;
        private readonly DispatcherTimer _clickThroughTimer;
        private HwndSource? _hwndSource;
        private IntPtr _windowHandle;
        private bool _isClickThrough;
        private bool _isDragging;

        public RankingWindow(RankingViewModel viewModel, IConfigService config)
        {
            InitializeComponent();
            _viewModel = viewModel;
            _config = config;
            DataContext = viewModel;
            _config.Changed += OnConfigChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            ApplyMetricHeaders();
            ApplyWindowChrome();

            // 置顶穿透需要跨进程生效：WS_EX_TRANSPARENT 只能用全局光标位置轮询切换，
            // 否则鼠标移到顶栏时窗口收不到消息，无法恢复顶部点击与拖动。
            _clickThroughTimer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(20)
            };
            _clickThroughTimer.Tick += OnClickThroughTimerTick;
        }

        private void ApplyWindowChrome()
        {
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            });
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _hwndSource = PresentationSource.FromVisual(this) as HwndSource;
            _windowHandle = _hwndSource?.Handle ?? IntPtr.Zero;
            _hwndSource?.AddHook(WndProc);
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == TopmostProperty)
            {
                if (!Topmost) SetClickThrough(false);
                else UpdateClickThroughState();
            }
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            UpdateWindowSurfaceState();
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            UpdateWindowSurfaceState();
            ApplyConfigToWindow();
            UpdateFontScale();
            _viewModel.SetWindowActive(true);
            _clickThroughTimer.Start();
            UpdateClickThroughState();
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _config.Changed -= OnConfigChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _clickThroughTimer.Stop();
            _clickThroughTimer.Tick -= OnClickThroughTimerTick;
            SetClickThrough(false);
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }
            _windowHandle = IntPtr.Zero;
            _viewModel.SetWindowActive(false);
        }

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFontScale();

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(RankingViewModel.MetricTotalHeader)
                || e.PropertyName == nameof(RankingViewModel.MetricRateHeader))
            {
                ApplyMetricHeaders();
            }
        }

        private void ApplyMetricHeaders()
        {
            if (MetricTotalColumn != null) MetricTotalColumn.Header = _viewModel.MetricTotalHeader;
            if (MetricRateColumn != null) MetricRateColumn.Header = _viewModel.MetricRateHeader;
        }

        private void OnConfigChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess())
            {
                if (IsLoaded) ApplyConfigToWindow();
            }
            else
            {
                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (IsLoaded) ApplyConfigToWindow();
                }));
            }
        }

        private void ApplyConfigToWindow()
        {
            _viewModel.ApplyAppearance(_config.Current);
            ApplyColumnWeights();
            ApplyColumnVisibility();
        }

        /// <summary>按设置页配置逐列应用宽度权重，实时改变列宽以及相邻列之间的间隔。</summary>
        private void ApplyColumnWeights()
        {
            if (RankingGrid == null) return;
            var config = _config.Current;
            SetColumnWeight("序号", config.RankingColIndexWeight, AppConfig.DefaultRankingColIndexWeight);
            SetColumnWeight("玩家姓名", config.RankingColNameWeight, AppConfig.DefaultRankingColNameWeight);
            SetColumnWeight("UID", config.RankingColUidWeight, AppConfig.DefaultRankingColUidWeight);
            SetColumnWeight("职业", config.RankingColProfessionWeight, AppConfig.DefaultRankingColProfessionWeight);
            SetColumnWeight("流派", config.RankingColSchoolWeight, AppConfig.DefaultRankingColSchoolWeight);
            SetColumnWeight("赛季等级", config.RankingColSeasonLevelWeight, AppConfig.DefaultRankingColSeasonLevelWeight);
            SetColumnWeight("巡游强度", config.RankingColSeasonStrengthWeight, AppConfig.DefaultRankingColSeasonStrengthWeight);
            SetColumnWeight("能力评分", config.RankingColFightPointWeight, AppConfig.DefaultRankingColFightPointWeight);
            SetColumnWeight(MetricTotalColumn, config.RankingColTotalDamageWeight, AppConfig.DefaultRankingColTotalDamageWeight);
            SetColumnWeight(MetricRateColumn, config.RankingColDpsWeight, AppConfig.DefaultRankingColDpsWeight);
        }

        private void SetColumnWeight(DataGridColumn? column, double weight, double fallback)
        {
            if (column == null) return;
            double normalized = double.IsFinite(weight) && weight > 0
                ? Math.Clamp(weight, AppConfig.RankingColumnWeightMin, AppConfig.RankingColumnWeightMax)
                : fallback;
            column.Width = new DataGridLength(normalized, DataGridLengthUnitType.Star);
        }

        private void SetColumnWeight(string header, double weight, double fallback)
        {
            double normalized = double.IsFinite(weight) && weight > 0
                ? Math.Clamp(weight, AppConfig.RankingColumnWeightMin, AppConfig.RankingColumnWeightMax)
                : fallback;
            foreach (var column in RankingGrid.Columns)
            {
                if (string.Equals(column.Header as string, header, StringComparison.Ordinal))
                    column.Width = new DataGridLength(normalized, DataGridLengthUnitType.Star);
            }
        }

        private void ApplyColumnVisibility()
        {
            if (RankingGrid == null) return;
            var config = _config.Current;
            SetColumnVisibility("玩家姓名", config.RankingShowName);
            SetColumnVisibility("UID", config.RankingShowUid);
            SetColumnVisibility("职业", config.RankingShowProfession);
            SetColumnVisibility("流派", config.RankingShowSchool);
            SetColumnVisibility("赛季等级", config.RankingShowSeasonLevel);
            SetColumnVisibility("巡游强度", config.RankingShowSeasonStrength);
            SetColumnVisibility("能力评分", config.RankingShowFightPoint);
            SetColumnVisibility(MetricTotalColumn, config.RankingShowTotalDamage);
            SetColumnVisibility(MetricRateColumn, config.RankingShowDps);
            UpdateHorizontalScrollMode();
        }

        private void SetColumnVisibility(DataGridColumn? column, bool visible)
        {
            if (column == null) return;
            column.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// 当前勾选列的最小宽度能放下时禁用横向滚动条，列宽按比例自适应填满；
        /// 只有勾选列太多、缩到最小宽度仍放不下时才启用横向滚动，避免内容被硬裁掉。
        /// </summary>
        private void UpdateHorizontalScrollMode()
        {
            if (RankingGrid == null) return;
            double minWidthSum = 0;
            foreach (var column in RankingGrid.Columns)
            {
                if (column.Visibility == Visibility.Visible)
                    minWidthSum += column.MinWidth;
            }

            double available = Math.Max(0, RankingGrid.ActualWidth - 2);
            var scrollViewer = FindVisualChild<ScrollViewer>(RankingGrid);
            if (scrollViewer != null && scrollViewer.ComputedVerticalScrollBarVisibility == Visibility.Visible)
                available -= SystemParameters.VerticalScrollBarWidth;

            var wanted = minWidthSum > available + 1 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            if (RankingGrid.HorizontalScrollBarVisibility != wanted)
                RankingGrid.HorizontalScrollBarVisibility = wanted;
        }

        private void SetColumnVisibility(string header, bool visible)
        {
            foreach (var column in RankingGrid.Columns)
            {
                if (string.Equals(column.Header as string, header, StringComparison.Ordinal))
                    column.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void UpdateWindowSurfaceState()
        {
            if (WindowSurface == null) return;
            bool maximized = WindowState == WindowState.Maximized;
            WindowSurface.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(10);
            WindowSurface.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
            if (MaximizeGlyph != null) MaximizeGlyph.Text = maximized ? "\uE923" : "\uE922";
            if (MaximizeButton != null) MaximizeButton.ToolTip = maximized ? "还原" : "最大化";
        }

        /// <summary>单行顶栏拖动与双击最大化/还原；按钮点击不触发拖动。</summary>
        private void OnTopBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source && FindAncestor<ButtonBase>(source) != null) return;
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                return;
            }
            if (e.LeftButton != MouseButtonState.Pressed) return;
            try
            {
                _isDragging = true;
                DragMove();
            }
            catch { }
            finally
            {
                _isDragging = false;
                UpdateClickThroughState();
            }
        }

        private void OnMinimizeButtonClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void OnMaximizeButtonClick(object sender, RoutedEventArgs e) => ToggleMaximize();

        private void OnCloseButtonClick(object sender, RoutedEventArgs e) => Close();

        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void OnClickThroughTimerTick(object? sender, EventArgs e)
        {
            if (!Topmost && !_isClickThrough) return;
            UpdateClickThroughState();
        }

        /// <summary>
        /// 仅窗口置顶且光标落在顶栏下方的窗口区域内时启用整窗 WS_EX_TRANSPARENT 穿透（跨进程有效）；
        /// 光标回到顶栏、窗口取消置顶、最小化或隐藏时立即恢复正常鼠标交互。
        /// </summary>
        private void UpdateClickThroughState()
        {
            if (_windowHandle == IntPtr.Zero) return;
            if (_isDragging || !Topmost || !IsVisible || WindowState == WindowState.Minimized)
            {
                SetClickThrough(false);
                return;
            }

            bool shouldPassThrough = false;
            try
            {
                if (GetCursorPos(out var cursor))
                {
                    Point local = PointFromScreen(new Point(cursor.X, cursor.Y));
                    double topBarBottom = GetInteractiveBottom();
                    shouldPassThrough = topBarBottom > 0
                        && local.X >= 0 && local.X <= ActualWidth
                        && local.Y >= topBarBottom && local.Y <= ActualHeight;
                }
            }
            catch
            {
                shouldPassThrough = false;
            }

            SetClickThrough(shouldPassThrough);
        }

        private void SetClickThrough(bool enable)
        {
            if (_isClickThrough == enable) return;
            if (_windowHandle == IntPtr.Zero)
            {
                _isClickThrough = enable;
                return;
            }

            long style = GetWindowLongPtr(_windowHandle, GwlExStyle).ToInt64();
            long updated = enable ? style | WsExTransparent : style & ~WsExTransparent;
            if (updated != style)
                SetWindowLongPtr(_windowHandle, GwlExStyle, new IntPtr(updated));
            _isClickThrough = enable;
        }

        /// <summary>
        /// 窗口置顶时：最上方顶栏（截图中的标题/刷新/置顶/窗口控制条）正常接收鼠标，可点击可拖动；
        /// 顶栏下沿以下全部返回 HTTRANSPARENT，配合 WS_EX_TRANSPARENT 把点击、滚轮直接透传给下方游戏窗口。
        /// </summary>
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmGetMinMaxInfo)
            {
                // 透明无边框窗口最大化时按当前显示器工作区限制，避免遮住任务栏或超出屏幕边缘
                try
                {
                    var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                    if (monitor != IntPtr.Zero)
                    {
                        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                        if (GetMonitorInfo(monitor, ref info))
                        {
                            var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                            // 自行处理 WM_GETMINMAXINFO 后必须同步写入最小尺寸，否则拖拽会把窗口缩到小于 MinWidth，
                            // WPF 仍按最小宽度排版导致右侧列和顶部内容被裁掉。
                            double dpiScale = 1.0;
                            try
                            {
                                uint dpi = GetDpiForWindow(hwnd);
                                if (dpi > 0) dpiScale = dpi / 96.0;
                            }
                            catch { }
                            if (MinWidth > 0)
                                mmi.MinTrackSize.X = Math.Max(1, (int)Math.Ceiling(MinWidth * dpiScale));
                            if (MinHeight > 0)
                                mmi.MinTrackSize.Y = Math.Max(1, (int)Math.Ceiling(MinHeight * dpiScale));
                            mmi.MaxPosition.X = Math.Abs(info.Work.Left - info.Monitor.Left);
                            mmi.MaxPosition.Y = Math.Abs(info.Work.Top - info.Monitor.Top);
                            mmi.MaxSize.X = Math.Abs(info.Work.Right - info.Work.Left);
                            mmi.MaxSize.Y = Math.Abs(info.Work.Bottom - info.Work.Top);
                            Marshal.StructureToPtr(mmi, lParam, true);
                            handled = true;
                            return IntPtr.Zero;
                        }
                    }
                }
                catch
                {
                    // 保持系统默认最大化尺寸
                }
            }

            if (msg == WmNchittest && Topmost)
            {
                long lp = lParam.ToInt64();
                int screenX = unchecked((short)(lp & 0xFFFF));
                int screenY = unchecked((short)((lp >> 16) & 0xFFFF));
                try
                {
                    Point local = PointFromScreen(new Point(screenX, screenY));
                    double interactiveBottom = GetInteractiveBottom();
                    if (interactiveBottom > 0 && local.Y >= interactiveBottom)
                    {
                        handled = true;
                        return new IntPtr(Httransparent);
                    }
                }
                catch
                {
                    // 布局尚未完成时保持默认命中测试
                }
            }
            return IntPtr.Zero;
        }

        /// <summary>顶部不穿透区域下沿：仅截图中的单行顶栏（页签/刷新/置顶/窗口控制）。</summary>
        private double GetInteractiveBottom()
        {
            if (TopBar == null || TopBar.ActualHeight <= 0) return 0;
            try
            {
                return TopBar.TransformToAncestor(this)
                    .Transform(new Point(0, TopBar.ActualHeight)).Y;
            }
            catch
            {
                return 0;
            }
        }

        private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T match) return match;
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        /// <summary>窗口自由拖动缩放时，表头与所有行统一按窗口宽度缩放字号。</summary>
        private void UpdateFontScale()
        {
            if (ContentRoot == null || RankingGrid == null || RefreshIcon == null) return;
            double width = ActualWidth > 0 ? ActualWidth : Width;
            double fontSize = Math.Clamp(BaseFontSize * width / DesignWidth, MinFontSize, MaxFontSize);
            TextElement.SetFontSize(ContentRoot, fontSize);
            // DataGrid 默认样式会固定自身字号，表头/单元格/姓名按钮统一从 DataGrid 继承缩放后的字号。
            RankingGrid.FontSize = fontSize;
            RefreshIcon.FontSize = fontSize * 1.15;
            UpdateHorizontalScrollMode();
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match) return match;
                var nested = FindVisualChild<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }
    }
}