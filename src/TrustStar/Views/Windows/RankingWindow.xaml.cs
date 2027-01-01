using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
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
using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.Services.Interfaces;
using TrustStar.ViewModels;

namespace TrustStar.Views.Windows
{
    /// <summary>
    /// 独立伤害排行弹窗：单行紧凑顶栏（DPS/承伤/治疗/阵亡切换/刷新/置顶/窗口控制）+ 虚拟化表格。
    /// 统一透明 Window + WindowChrome：支持背景/玩家数据透明度；窗口置顶时仅最上方一条顶栏可交互，
    /// 顶栏下方通过动态 WS_EX_TRANSPARENT + WM_NCHITTEST 透传鼠标到下方游戏；取消置顶立即恢复正常交互。
    /// 字体按窗口宽度统一缩放。
    /// </summary>
    public partial class RankingWindow : Window
    {
        private const double DesignWidth = 920d;
        private const double BaseFontSize = 14d;
        private const double MinFontSize = 10.5d;
        private const double MinFitFontSize = 9.5d;
        private const double MaxFontSize = 20d;
        private const int WmNchittest = 0x0084;
        private const int Httransparent = -1;
        private const int WmGetMinMaxInfo = 0x0024;
        private const uint MonitorDefaultToNearest = 2;
        private const int GwlExStyle = -20;
        private const long WsExTransparent = 0x00000020L;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        /// <summary>表头左右内边距合计（RankingColumnHeader Padding=5,5）。</summary>
        private const double ColumnHeaderHorizontalPadding = 10d;

        private readonly Dictionary<(string Text, bool Bold), double> _textWidthCache = new();
        private double _cachedFontSize;
        private double _cachedPixelsPerDip;
        private double _baseScaledFontSize = BaseFontSize;
        private double _appliedFontSize;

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

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        private readonly RankingViewModel _viewModel;
        private readonly IConfigService _config;
        private readonly DispatcherTimer _clickThroughTimer;
        private readonly DispatcherTimer _columnLayoutTimer;
        private readonly HashSet<PlayerDpsRowViewModel> _observedRows = new();
        private ScrollViewer? _boundGridScrollViewer;
        private bool? _lastVerticalScrollBarVisible;
        private static readonly HashSet<string> ColumnRelevantRowProperties = new()
        {
            nameof(PlayerDpsRowViewModel.RankText),
            nameof(PlayerDpsRowViewModel.RawName),
            nameof(PlayerDpsRowViewModel.Uid),
            nameof(PlayerDpsRowViewModel.ProfessionText),
            nameof(PlayerDpsRowViewModel.SchoolText),
            nameof(PlayerDpsRowViewModel.WillIcon1Path),
            nameof(PlayerDpsRowViewModel.WillIcon2Path),
            nameof(PlayerDpsRowViewModel.SeasonLevelText),
            nameof(PlayerDpsRowViewModel.SeasonStrengthText),
            nameof(PlayerDpsRowViewModel.FightPointText),
            nameof(PlayerDpsRowViewModel.MetricTotalCompactText),
            nameof(PlayerDpsRowViewModel.MetricShareText),
            nameof(PlayerDpsRowViewModel.MetricRateCompactText),
            nameof(PlayerDpsRowViewModel.DeathCountText),
            nameof(PlayerDpsRowViewModel.DeathCauseText),
            nameof(PlayerDpsRowViewModel.MaxHitBeforeDeathText)
        };
        private HwndSource? _hwndSource;
        private IntPtr _windowHandle;
        private bool _isClickThrough;
        private bool _isDragging;
        private NativePoint _dragStartCursor;
        private NativeRect _dragStartWindowRect;

        public RankingWindow(RankingViewModel viewModel, IConfigService config)
        {
            InitializeComponent();
            _viewModel = viewModel;
            _config = config;
            DataContext = viewModel;

            // 置顶穿透需要跨进程生效：WS_EX_TRANSPARENT 只能用全局光标位置轮询切换，
            // 否则鼠标移到顶栏时窗口收不到消息，无法恢复顶部点击与拖动。
            _clickThroughTimer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(20)
            };
            _clickThroughTimer.Tick += OnClickThroughTimerTick;

            // 列宽按“表头 + 当前文字”与窗口可用宽度重新排版：合并同一帧内的多次行更新，避免频繁重算列宽。
            _columnLayoutTimer = new DispatcherTimer(DispatcherPriority.Loaded)
            {
                Interval = TimeSpan.FromMilliseconds(30)
            };
            _columnLayoutTimer.Tick += OnColumnLayoutTimerTick;

            _config.Changed += OnConfigChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.Rows.CollectionChanged += OnRankingRowsChanged;
            SyncObservedRows();
            ApplyMetricHeaders();
            ApplyWindowChrome();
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

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            UpdateFontScale();
            RequestColumnLayout();
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            UpdateWindowSurfaceState();
            ApplyConfigToWindow();
            UpdateFontScale();
            _viewModel.SetWindowActive(true);
            _clickThroughTimer.Start();
            UpdateClickThroughState();
            RequestColumnLayout();
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            EndDrag();
            _config.Changed -= OnConfigChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.Rows.CollectionChanged -= OnRankingRowsChanged;
            ClearObservedRows();
            UnbindGridScrollViewer();
            _clickThroughTimer.Stop();
            _clickThroughTimer.Tick -= OnClickThroughTimerTick;
            _columnLayoutTimer.Stop();
            _columnLayoutTimer.Tick -= OnColumnLayoutTimerTick;
            _textWidthCache.Clear();
            SetClickThrough(false);
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }
            _windowHandle = IntPtr.Zero;
            _viewModel.SetWindowActive(false);
        }

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateFontScale();
            RequestColumnLayout();
        }

        private void OnRankingRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            SyncObservedRows();
            RequestColumnLayout();
        }

        /// <summary>订阅每行属性变化：行对象原地刷新时也能触发列宽按新文字重新自适应。</summary>
        private void SyncObservedRows()
        {
            var current = new HashSet<PlayerDpsRowViewModel>(_viewModel.Rows);
            foreach (var row in _observedRows)
            {
                if (current.Contains(row)) continue;
                row.PropertyChanged -= OnRowPropertyChanged;
            }
            _observedRows.Clear();
            foreach (var row in current)
            {
                _observedRows.Add(row);
                row.PropertyChanged += OnRowPropertyChanged;
            }
        }

        private void ClearObservedRows()
        {
            foreach (var row in _observedRows)
                row.PropertyChanged -= OnRowPropertyChanged;
            _observedRows.Clear();
        }

        private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != null && ColumnRelevantRowProperties.Contains(e.PropertyName))
                RequestColumnLayout();
        }

        /// <summary>绑定表格内部 ScrollViewer：行数变化导致垂直滚动条显隐时重新分配列宽，避免最后一列被挤掉。</summary>
        private void BindGridScrollViewer(ScrollViewer? scrollViewer)
        {
            if (ReferenceEquals(_boundGridScrollViewer, scrollViewer)) return;
            UnbindGridScrollViewer();
            _boundGridScrollViewer = scrollViewer;
            if (_boundGridScrollViewer == null) return;
            _boundGridScrollViewer.ScrollChanged += OnGridScrollChanged;
        }

        private void UnbindGridScrollViewer()
        {
            if (_boundGridScrollViewer != null)
                _boundGridScrollViewer.ScrollChanged -= OnGridScrollChanged;
            _boundGridScrollViewer = null;
            _lastVerticalScrollBarVisible = null;
        }

        private void OnGridScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            bool visible = e.VerticalChange != 0 || e.ViewportHeightChange != 0
                ? e.ExtentHeight > e.ViewportHeight
                : _boundGridScrollViewer?.ComputedVerticalScrollBarVisibility == Visibility.Visible;
            if (_lastVerticalScrollBarVisible == visible) return;
            _lastVerticalScrollBarVisible = visible;
            RequestColumnLayout();
        }

        private void OnColumnLayoutTimerTick(object? sender, EventArgs e)
        {
            _columnLayoutTimer.Stop();
            UpdateColumnLayout();
        }

        private void RequestColumnLayout()
        {
            if (!IsLoaded) return;
            if (!_columnLayoutTimer.IsEnabled) _columnLayoutTimer.Start();
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(RankingViewModel.MetricTotalHeader)
                || e.PropertyName == nameof(RankingViewModel.MetricRateHeader))
            {
                ApplyMetricHeaders();
            }
            else if (e.PropertyName == nameof(RankingViewModel.ActiveMetric))
            {
                ApplyMetricHeaders();
                ApplyColumnVisibility();
            }
        }

        private void ApplyMetricHeaders()
        {
            if (MetricTotalColumn != null) MetricTotalColumn.Header = _viewModel.MetricTotalHeader;
            if (MetricRateColumn != null) MetricRateColumn.Header = _viewModel.MetricRateHeader;
            RequestColumnLayout();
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
            ApplyColumnVisibility();
        }

        private void ApplyColumnVisibility()
        {
            if (RankingGrid == null) return;
            var config = _config.Current;
            SetColumnVisibility("玩家姓名", config.RankingShowName);
            SetColumnVisibility("UID", config.RankingShowUid);
            SetColumnVisibility("职业", config.RankingShowProfession);
            SetColumnVisibility("流派", config.RankingShowSchool);
            SetColumnVisibility(WillColumn, config.RankingShowWill);
            SetColumnVisibility("赛季等级", config.RankingShowSeasonLevel);
            SetColumnVisibility("巡游强度", config.RankingShowSeasonStrength);
            SetColumnVisibility("能力评分", config.RankingShowFightPoint);
            bool isDeaths = _viewModel.ActiveMetric == RankingMetric.Deaths;
            SetColumnVisibility(MetricTotalColumn, !isDeaths && config.RankingShowTotalDamage);
            SetColumnVisibility(MetricRateColumn, !isDeaths && config.RankingShowDps);
            SetColumnVisibility(DeathCountColumn, isDeaths);
            SetColumnVisibility(DeathCauseColumn, isDeaths);
            SetColumnVisibility(DeathMaxHitColumn, isDeaths);
            RequestColumnLayout();
        }

        private void SetColumnVisibility(DataGridColumn? column, bool visible)
        {
            if (column == null) return;
            column.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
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

        /// <summary>
        /// 单行顶栏拖动与双击最大化/还原；按钮点击不触发拖动。
        /// 拖动不走 WPF 的阻塞式 DragMove，而是捕获鼠标后直接 SetWindowPos 跟随光标移动，
        /// 这样拖动期间 UI 线程仍然可用，不会把排行刷新和置顶穿透检测全部堵到松手后再补。
        /// </summary>
        private void OnTopBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source && FindAncestor<ButtonBase>(source) != null) return;
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                return;
            }
            if (e.LeftButton != MouseButtonState.Pressed) return;
            if (_windowHandle == IntPtr.Zero || WindowState != WindowState.Normal) return;
            if (!GetCursorPos(out _dragStartCursor) || !GetWindowRect(_windowHandle, out _dragStartWindowRect)) return;
            if (!TopBar.CaptureMouse()) return;

            _isDragging = true;
            _viewModel.SetRefreshPaused(true);
            _clickThroughTimer.Stop();
            SetClickThrough(false);
            e.Handled = true;
        }

        private void OnTopBarMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDragging) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndDrag();
                return;
            }
            if (_windowHandle == IntPtr.Zero || !GetCursorPos(out var cursor)) return;

            int x = _dragStartWindowRect.Left + (cursor.X - _dragStartCursor.X);
            int y = _dragStartWindowRect.Top + (cursor.Y - _dragStartCursor.Y);
            SetWindowPos(_windowHandle, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            e.Handled = true;
        }

        private void OnTopBarMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDragging) return;
            EndDrag();
            e.Handled = true;
        }

        private void OnTopBarLostMouseCapture(object sender, MouseEventArgs e) => EndDrag();

        private void EndDrag()
        {
            if (!_isDragging) return;
            _isDragging = false;
            if (TopBar.IsMouseCaptured) TopBar.ReleaseMouseCapture();
            _viewModel.SetRefreshPaused(false);
            if (IsLoaded) _clickThroughTimer.Start();
            UpdateClickThroughState();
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

        /// <summary>窗口自由拖动缩放时，表头与所有行按窗口宽度计算基准字号；实际字号还会在列排版时按需等比缩小以完整显示全部列。</summary>
        private void UpdateFontScale()
        {
            if (ContentRoot == null || RankingGrid == null || RefreshIcon == null || SettingsIcon == null) return;
            double width = ActualWidth > 0 ? ActualWidth : Width;
            _baseScaledFontSize = Math.Clamp(BaseFontSize * width / DesignWidth, MinFontSize, MaxFontSize);
            ApplyFontSize(_baseScaledFontSize);
        }

        private void ApplyFontSize(double fontSize)
        {
            if (ContentRoot == null || RankingGrid == null || RefreshIcon == null || SettingsIcon == null) return;
            if (Math.Abs(_appliedFontSize - fontSize) < 0.01 && Math.Abs(RankingGrid.FontSize - fontSize) < 0.01) return;
            TextElement.SetFontSize(ContentRoot, fontSize);
            // DataGrid 默认样式会固定自身字号，表头/单元格/姓名按钮统一从 DataGrid 继承缩放后的字号。
            RankingGrid.FontSize = fontSize;
            RefreshIcon.FontSize = fontSize * 1.15;
            SettingsIcon.FontSize = fontSize * 1.15;
            _appliedFontSize = fontSize;
        }

        /// <summary>
        /// 按当前字号实测「表头 + 当前所有行单元格文字」所需最小宽度，再按设置页的列宽权重分配窗口可用宽度：
        /// 窗口够宽时所有列填满窗口且不截断文字；内容最小宽度超出窗口时保持内容宽度并启用横向滚动条。
        /// </summary>
        private void UpdateColumnLayout()
        {
            if (!IsLoaded || RankingGrid == null || RankingGrid.Columns.Count == 0) return;

            var gridScrollViewer = FindVisualChild<ScrollViewer>(RankingGrid);
            BindGridScrollViewer(gridScrollViewer);
            bool verticalScrollVisible = gridScrollViewer?.ComputedVerticalScrollBarVisibility == Visibility.Visible;
            _lastVerticalScrollBarVisible = verticalScrollVisible;
            double verticalScrollWidth = verticalScrollVisible ? SystemParameters.VerticalScrollBarWidth : 0;
            double available = Math.Max(0, RankingGrid.ActualWidth - 2 - verticalScrollWidth);
            if (available <= 1) return;

            double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var normalTypeface = new Typeface(RankingGrid.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var boldTypeface = new Typeface(RankingGrid.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

            var visibleColumns = new List<DataGridColumn>(RankingGrid.Columns.Count);
            var weights = new List<double>(RankingGrid.Columns.Count);
            var weightMap = BuildColumnWeightMap();
            foreach (var column in RankingGrid.Columns)
            {
                if (column.Visibility != Visibility.Visible) continue;
                visibleColumns.Add(column);
                weights.Add(weightMap.TryGetValue(column, out double weight) ? weight : 1.0);
            }
            if (visibleColumns.Count == 0) return;

            // 内容最小宽度总和超过可用宽度时先同步缩小字号再重新实测，尽量让所有列完整显示在窗口内；
            // 只有缩到最小可读字号仍放不下时才启用横向滚动条兜底。
            double minFont = Math.Min(_baseScaledFontSize, MinFitFontSize);
            double fontSize = _baseScaledFontSize > 0 ? _baseScaledFontSize : BaseFontSize;
            List<double> requiredWidths = new(visibleColumns.Count);
            while (true)
            {
                EnsureTextMeasureCache(fontSize, pixelsPerDip);
                requiredWidths = new List<double>(visibleColumns.Count);
                double totalRequired = 0;
                foreach (var column in visibleColumns)
                {
                    double required = MeasureColumnRequired(column, fontSize, pixelsPerDip, normalTypeface, boldTypeface);
                    requiredWidths.Add(required);
                    totalRequired += required;
                }
                if (totalRequired <= available + 0.5 || fontSize <= minFont + 0.001) break;
                double nextFont = Math.Max(minFont, fontSize - 0.25);
                if (nextFont >= fontSize - 0.001) break;
                fontSize = nextFont;
            }
            ApplyFontSize(fontSize);

            var (widths, needsHorizontalScroll) = AdaptiveColumnLayout.Compute(available, requiredWidths, weights);
            for (int i = 0; i < visibleColumns.Count; i++)
            {
                var column = visibleColumns[i];
                double required = Math.Max(0, requiredWidths[i]);
                double targetWidth = Math.Max(required, widths[i]);
                if (Math.Abs(column.MinWidth - required) > 0.1)
                    column.MinWidth = required;
                if (column.Width.UnitType != DataGridLengthUnitType.Pixel || Math.Abs(column.Width.Value - targetWidth) > 0.1)
                    column.Width = new DataGridLength(targetWidth, DataGridLengthUnitType.Pixel);
            }

            var wantedScroll = needsHorizontalScroll ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            if (RankingGrid.HorizontalScrollBarVisibility != wantedScroll)
                RankingGrid.HorizontalScrollBarVisibility = wantedScroll;
        }

        private Dictionary<DataGridColumn, double> BuildColumnWeightMap()
        {
            var config = _config.Current;
            static double Normalize(double value, double fallback) =>
                double.IsFinite(value) && value > 0
                    ? Math.Clamp(value, AppConfig.RankingColumnWeightMin, AppConfig.RankingColumnWeightMax)
                    : fallback;

            return new Dictionary<DataGridColumn, double>
            {
                [IndexColumn] = Normalize(config.RankingColIndexWeight, AppConfig.DefaultRankingColIndexWeight),
                [NameColumn] = Normalize(config.RankingColNameWeight, AppConfig.DefaultRankingColNameWeight),
                [UidColumn] = Normalize(config.RankingColUidWeight, AppConfig.DefaultRankingColUidWeight),
                [ProfessionColumn] = Normalize(config.RankingColProfessionWeight, AppConfig.DefaultRankingColProfessionWeight),
                [SchoolColumn] = Normalize(config.RankingColSchoolWeight, AppConfig.DefaultRankingColSchoolWeight),
                [WillColumn] = Normalize(config.RankingColWillWeight, AppConfig.DefaultRankingColWillWeight),
                [SeasonLevelColumn] = Normalize(config.RankingColSeasonLevelWeight, AppConfig.DefaultRankingColSeasonLevelWeight),
                [SeasonStrengthColumn] = Normalize(config.RankingColSeasonStrengthWeight, AppConfig.DefaultRankingColSeasonStrengthWeight),
                [FightPointColumn] = Normalize(config.RankingColFightPointWeight, AppConfig.DefaultRankingColFightPointWeight),
                [MetricTotalColumn] = Normalize(config.RankingColTotalDamageWeight, AppConfig.DefaultRankingColTotalDamageWeight),
                [MetricRateColumn] = Normalize(config.RankingColDpsWeight, AppConfig.DefaultRankingColDpsWeight),
                [DeathCountColumn] = 0.6,
                [DeathCauseColumn] = 1.45,
                [DeathMaxHitColumn] = 1.05
            };
        }

        private void EnsureTextMeasureCache(double fontSize, double pixelsPerDip)
        {
            if (Math.Abs(_cachedFontSize - fontSize) > 0.01 || Math.Abs(_cachedPixelsPerDip - pixelsPerDip) > 0.0001)
            {
                _textWidthCache.Clear();
                _cachedFontSize = fontSize;
                _cachedPixelsPerDip = pixelsPerDip;
            }
            if (_textWidthCache.Count > 4096) _textWidthCache.Clear();
        }

        private double MeasureColumnRequired(DataGridColumn column, double fontSize, double pixelsPerDip,
            Typeface normalTypeface, Typeface boldTypeface)
        {
            double required = 0;
            if (column.Header is string header && !string.IsNullOrEmpty(header))
            {
                required = MeasureText(header, bold: true, normalTypeface, boldTypeface, fontSize, pixelsPerDip)
                    + ColumnHeaderHorizontalPadding + 2;
            }

            foreach (var row in _viewModel.Rows)
            {
                double cellWidth = MeasureCellWidth(column, row, fontSize, pixelsPerDip, normalTypeface, boldTypeface);
                if (cellWidth > required) required = cellWidth;
            }
            return Math.Ceiling(required + 2);
        }

        private double MeasureCellWidth(DataGridColumn column, PlayerDpsRowViewModel row, double fontSize,
            double pixelsPerDip, Typeface normalTypeface, Typeface boldTypeface)
        {
            const double CellHorizontalPadding = 10d; // CellText Margin="5,7" 左右各 5
            if (ReferenceEquals(column, IndexColumn))
                return MeasureText(row.RankText, true, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            if (ReferenceEquals(column, NameColumn))
            {
                // 头像 32 + 右间距 8 + 姓名（SemiBold）+ PlayerLinkButton 左右内边距 10
                return 40 + MeasureText(row.RawName, true, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            }
            if (ReferenceEquals(column, UidColumn))
                return MeasureText(row.Uid, false, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            if (ReferenceEquals(column, ProfessionColumn))
                return MeasureText(row.ProfessionText, false, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            if (ReferenceEquals(column, SchoolColumn))
                return MeasureText(row.SchoolText, false, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            if (ReferenceEquals(column, WillColumn))
            {
                int iconCount = (string.IsNullOrWhiteSpace(row.WillIcon1Path) ? 0 : 1)
                    + (string.IsNullOrWhiteSpace(row.WillIcon2Path) ? 0 : 1);
                double content = iconCount switch
                {
                    2 => 32 + 2 + 32,
                    1 => 32,
                    _ => MeasureText("—", false, normalTypeface, boldTypeface, fontSize, pixelsPerDip)
                };
                return content + 8 + 2; // Grid Margin="4,4" 左右各 4
            }
            if (ReferenceEquals(column, SeasonLevelColumn))
                return MeasureText(row.SeasonLevelText, false, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            if (ReferenceEquals(column, SeasonStrengthColumn))
                return MeasureText(row.SeasonStrengthText, false, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            if (ReferenceEquals(column, FightPointColumn))
                return MeasureText(row.FightPointText, false, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            if (ReferenceEquals(column, MetricTotalColumn))
            {
                double width = MeasureText(row.MetricTotalCompactText, true, normalTypeface, boldTypeface, fontSize, pixelsPerDip)
                    + 6
                    + MeasureText("(" + row.MetricShareText + ")", false, normalTypeface, boldTypeface, fontSize, pixelsPerDip);
                return width + CellHorizontalPadding;
            }
            if (ReferenceEquals(column, MetricRateColumn))
                return MeasureText(row.MetricRateCompactText + "/S", false, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            if (ReferenceEquals(column, DeathCountColumn))
                return MeasureText(row.DeathCountText, true, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            if (ReferenceEquals(column, DeathCauseColumn))
                return MeasureText(row.DeathCauseText, false, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            if (ReferenceEquals(column, DeathMaxHitColumn))
                return MeasureText(row.MaxHitBeforeDeathText, false, normalTypeface, boldTypeface, fontSize, pixelsPerDip) + CellHorizontalPadding;
            return 0;
        }

        private double MeasureText(string? text, bool bold, Typeface normalTypeface, Typeface boldTypeface,
            double fontSize, double pixelsPerDip)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            var key = (text, bold);
            if (_textWidthCache.TryGetValue(key, out double cached)) return cached;

            var formatted = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                bold ? boldTypeface : normalTypeface,
                fontSize,
                Brushes.White,
                pixelsPerDip);
            double width = formatted.WidthIncludingTrailingWhitespace;
            _textWidthCache[key] = width;
            return width;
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