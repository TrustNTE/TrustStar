using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using StarTrustDPS.Models.Hotkey;
using WpfColor = System.Windows.Media.Color;
using WpfSize = System.Windows.Size;

namespace StarTrustDPS.Views.Windows
{
    /// <summary>
    /// 快捷键遮罩提示：盖在游戏窗口上、位于日志遮罩旁边的置顶穿透小窗，列出已配置的快捷键。
    /// 可视区固定显示若干行（默认 4 行，可设置）；超过时整列向上匀速循环滚动。
    /// 位置、显隐与 DPI 物理像素尺寸由 LogOverlayService 统一调度（跟随日志遮罩）。
    /// </summary>
    public partial class HotkeyHintWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TRANSPARENT = 0x00000020L;
        private const long WS_EX_TOOLWINDOW = 0x00000080L;
        private const long WS_EX_NOACTIVATE = 0x08000000L;
        private const long WS_EX_TOPMOST = 0x00000008L;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private static readonly IntPtr HwndTopmost = new(-1);

        public const int DefaultVisibleRows = 4;
        public const int MinRows = 1;
        public const int MaxRows = 20;
        private const double RowHeight = 22;           // 与 XAML 每行 Height 一致
        public const int DefaultScrollSpeed = 20;      // 像素/秒，约 1 秒滚过一行
        public const int MinScrollSpeed = 5;
        public const int MaxScrollSpeed = 40;

        private readonly DispatcherTimer _rollTimer;
        private bool _isClosed;
        private bool _shouldRoll;
        private int _entryCount;
        private int _visibleRows = DefaultVisibleRows;
        private int _scrollSpeed = DefaultScrollSpeed;
        private DateTime _lastTickUtc;
        private double _scrollOffset;

        public static int ClampRows(int rows) => Math.Clamp(rows, MinRows, MaxRows);
        public static int ClampSpeed(int pixelsPerSecond) => Math.Clamp(pixelsPerSecond, MinScrollSpeed, MaxScrollSpeed);

        public int VisibleRows => _visibleRows;
        public double ViewportHeight => _visibleRows * RowHeight;
        public bool IsRolling => _rollTimer.IsEnabled;

        public HotkeyHintWindow()
        {
            InitializeComponent();
            // 透明分层提示窗不能被当成主窗口：避免应用/切换主题时被 WPF-UI 重刷成不透明底色
            if (Application.Current != null && ReferenceEquals(Application.Current.MainWindow, this))
                Application.Current.MainWindow = null;
            UpdateTitle(0);

            _rollTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(30)
            };
            _rollTimer.Tick += (_, _) => AdvanceScrollFromClock();

            SourceInitialized += OnSourceInitialized;
            Closed += (_, _) =>
            {
                _isClosed = true;
                _rollTimer.Stop();
            };
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            long exStyle = GetWindowLongPtrCompat(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtrCompat(hwnd, GWL_EXSTYLE,
                new IntPtr(exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST));
        }

        /// <summary>窗口内容实际高度（含标题与内边距），单位 WPF 逻辑像素；未显示时也能量。</summary>
        public double ContentHeightDip
        {
            get
            {
                if (_isClosed || MainBorder == null) return 0;
                double width = double.IsNaN(Width) ? 450 : Width;
                // 未接入可视化树时修改 Viewport.Height 不会自动向上传播测量失效，逐级失效确保取到新行数对应高度
                RootGrid.InvalidateMeasure();
                Viewport.InvalidateMeasure();
                MainBorder.InvalidateMeasure();
                MainBorder.Measure(new WpfSize(width, double.PositiveInfinity));
                RootGrid.Measure(new WpfSize(Math.Max(0, width - MainBorder.Padding.Left - MainBorder.Padding.Right - MainBorder.BorderThickness.Left - MainBorder.BorderThickness.Right), double.PositiveInfinity));
                double h = MainBorder.DesiredSize.Height;
                return h > 0 ? h : 120;
            }
        }

        public void SetVisibleRows(int rows)
        {
            _visibleRows = ClampRows(rows);
            Viewport.Height = ViewportHeight;
            ApplyRollMode();
            RestartRolling();
        }

        public void SetScrollSpeed(int pixelsPerSecond) => _scrollSpeed = ClampSpeed(pixelsPerSecond);

        public void SetEntries(IReadOnlyList<HotkeyHintEntry> entries)
        {
            HintList.ItemsSource = entries;
            HintListRepeat.ItemsSource = entries;
            _entryCount = entries.Count;
            ApplyRollMode();
            UpdateTitle(entries.Count);
            RestartRolling();
        }

        private void ApplyRollMode()
        {
            _shouldRoll = _entryCount > _visibleRows;
            HintListRepeat.Visibility = _shouldRoll ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateTitle(int count)
        {
            // 表情符号单独指定字体，避免系统挑到单色符号字体变成黑白轮廓
            string title = "已配置的快捷键" + (count > 0 ? $"（{count}）" : string.Empty);
            TitleText.Inlines.Clear();
            TitleText.Inlines.Add(new System.Windows.Documents.Run("💡 ")
            {
                FontFamily = new FontFamily("Segoe UI Emoji"),
                FontWeight = FontWeights.Normal
            });
            TitleText.Inlines.Add(new System.Windows.Documents.Run(title));
        }

        public void SetStyle(double backgroundOpacity, double textOpacity)
        {
            byte a = (byte)(Math.Clamp(backgroundOpacity, 0.0, 1.0) * 255);
            MainBorder.Background = new SolidColorBrush(WpfColor.FromArgb(a, 0x12, 0x12, 0x12));
            Roll.Opacity = Math.Clamp(textOpacity, 0.0, 1.0);
            TitleText.Opacity = Math.Clamp(textOpacity, 0.0, 1.0);
        }

        /// <summary>按物理像素摆到指定位置并显示（已在显示则只移动）。</summary>
        public void ShowAtPx(int x, int y, int widthPx, int heightPx, bool foreground)
        {
            if (_isClosed) return;
            try
            {
                Opacity = foreground ? 1.0 : 0.0;
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero)
                {
                    if (!IsVisible) Show();
                    hwnd = new WindowInteropHelper(this).Handle;
                }
                else if (!IsVisible)
                {
                    Show();
                }
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, HwndTopmost, x, y, widthPx, heightPx, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                if (!_rollTimer.IsEnabled) RestartRolling();
            }
            catch
            {
                // 遮罩窗仅作提示，显示失败不能影响主流程
            }
        }

        public void HideHint()
        {
            if (_isClosed) return;
            StopRolling();
            if (IsVisible) Hide();
        }

        private void RestartRolling()
        {
            StopRolling();
            if (!_shouldRoll || !IsVisible) return;
            _lastTickUtc = DateTime.UtcNow;
            _rollTimer.Start();
            RollShift.Y = -_scrollOffset;
        }

        private void AdvanceScrollFromClock()
        {
            if (!IsVisible)
            {
                StopRolling();
                return;
            }
            var now = DateTime.UtcNow;
            AdvanceScroll(now - _lastTickUtc);
            _lastTickUtc = now;
        }

        /// <summary>推进滚动：只改 RenderTransform.Y，不触发布局。</summary>
        public void AdvanceScroll(TimeSpan elapsed)
        {
            double onePass = _entryCount * RowHeight;
            if (onePass <= 0 || !_shouldRoll) return;
            _scrollOffset = (_scrollOffset + elapsed.TotalSeconds * _scrollSpeed) % onePass;
            RollShift.Y = -_scrollOffset;
        }

        private void StopRolling()
        {
            _rollTimer.Stop();
            _scrollOffset = 0;
            RollShift.Y = 0;
        }

        private static IntPtr GetWindowLongPtrCompat(IntPtr hWnd, int nIndex)
            => IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

        private static IntPtr SetWindowLongPtrCompat(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
            => IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    }
}