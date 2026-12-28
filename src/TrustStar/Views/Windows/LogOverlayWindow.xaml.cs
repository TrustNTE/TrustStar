using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TrustStar.Services.Interfaces;
using TrustStar.Views.Controls;
using WpfColor = System.Windows.Media.Color;

namespace TrustStar.Views.Windows
{
    /// <summary>日志遮罩在屏幕上的实际物理像素矩形与当前前台状态（供快捷键提示窗相对定位）。</summary>
    public readonly record struct OverlayMaskBounds(int Left, int Top, int Width, int Height, double DpiScale, bool IsForeground);

    /// <summary>
    /// 游戏内日志悬浮遮罩：
    /// 只覆盖日志面板所需的 450×200 区域（不整窗遮罩），常年置顶、点击穿透、不抢焦点、不进任务栏/Alt+Tab；
    /// 显示位置跟随游戏客户区：左侧（客户区左 +43, 上 +475）/ 右侧（客户区右 -40, 上 +485），默认左侧；
        /// 拖动后保存相对游戏客户区的偏移，游戏窗口移动时遮罩会一起跟随；
    /// 仅在「ALT 移动模式」勾选期间允许按住 ALT + 鼠标左键拖动（通过轮询全局按键 + 光标位置，不依赖窗口接收鼠标事件），
    /// 游戏不在前台时自动隐去（Opacity=0），最小化/隐藏/解绑时自动隐藏。
    /// </summary>
    public partial class LogOverlayWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_TRANSPARENT = 0x00000020L;
        private const long WS_EX_TOOLWINDOW = 0x00000080L;
        private const long WS_EX_NOACTIVATE = 0x08000000L;
        private const long WS_EX_TOPMOST = 0x00000008L;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const int VK_LBUTTON = 0x01;
        private const int VK_MENU = 0x12;

        private static readonly IntPtr HwndTopmost = new(-1);

        public const double MaskWidthDip = 450;
        public const double MaskHeightDip = 200;
        private const double LeftPresetOffsetXDip = 43;
        private const double LeftPresetOffsetYDip = 475;
        private const double RightPresetMarginDip = 40;
        private const double RightPresetOffsetYDip = 485;

        private readonly IGameWindowBindingService _binding;
        private readonly ILogService _log;
        private readonly DispatcherTimer _dragTimer;

        private volatile bool _wantsVisible;
        private volatile bool _logVisible;
        private volatile bool _disposed;
        private bool _moveModeEnabled;
        private int _positionMode; // 0=左侧(43,475) 1=右侧(1430,485)，默认左侧

        private double? _customXDip;
        private double? _customYDip;
        private double _backgroundOpacity = 0.3;
        private double _textOpacity = 1.0;

        private double _lastAppliedXDip;
        private double _lastAppliedYDip;
        private bool _hasLastBounds;
        private int _lastX;
        private int _lastY;
        private int _lastWidth;
        private int _lastHeight;

        private bool _prevLeftDown;
        private bool _dragging;
        private POINT _dragStartCursorPx;
        private double _dragStartXDip;
        private double _dragStartYDip;

        /// <summary>遮罩位置/尺寸/前台状态应用后触发（UI 线程）；快捷键提示窗据此跟随定位。</summary>
        public event Action<OverlayMaskBounds>? BoundsApplied;

        /// <summary>ALT 拖动结束：报告新的自定义偏移（相对游戏客户区左上角，DIP）。</summary>
        public event Action<double, double>? OffsetCommitted;

        public LogOverlayWindow(IGameWindowBindingService binding, ILogService log)
        {
            _binding = binding;
            _log = log;
            InitializeComponent();
            // 透明分层遮罩不能被当成主窗口：WPF 会把首个实例化的 Window 自动设为 Application.MainWindow，
            // 而应用/切换主题时 WPF-UI 会重刷 MainWindow 的合成背景底色，导致整块遮罩变成不透明 #202020
            if (Application.Current != null && ReferenceEquals(Application.Current.MainWindow, this))
                Application.Current.MainWindow = null;
            // 窗口本身必须完全透明，底色只由 MaskBorder 的透明度控制，避免整块变成不透明黑底
            Background = Brushes.Transparent;
            MaskConsole.MaxVisibleLines = 10;

            SourceInitialized += OnSourceInitialized;
            _binding.BoundsChanged += OnBindingBoundsChanged;
            _binding.BindingChanged += OnBindingChanged;

            _dragTimer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(30)
            };
            _dragTimer.Tick += OnDragTimerTick;

            ApplyAppearance();
        }

        public bool IsMoveModeEnabled => _moveModeEnabled;

        public OverlayMaskBounds CurrentBounds { get; private set; } =
            new(0, 0, 0, 0, 1.0, false);

        public bool IsShown => _wantsVisible && IsVisible;

        /// <summary>
        /// 供日志线程无锁判断当前是否能接收日志：只有遮罩实际显示（已绑定游戏、游戏在前台）时才为 true。
        /// 隐藏/切后台时不入队，避免后台挂机持续解析并积压无意义的日志行。
        /// </summary>
        public bool IsLogVisible => _wantsVisible && _logVisible;

        public void EnqueueLine(string line) => MaskConsole.EnqueueLine(line);

        public void ClearLogs() => MaskConsole.Clear();

        public void SetAllowedLevels(IEnumerable<LogEntryLevel>? levels)
        {
            MaskConsole.SetMaskAllowedLevels(levels);
        }

        public void SetAppearance(double backgroundOpacity, double textOpacity)
        {
            _backgroundOpacity = double.IsFinite(backgroundOpacity) ? Math.Clamp(backgroundOpacity, 0.0, 1.0) : 0.3;
            _textOpacity = double.IsFinite(textOpacity) ? Math.Clamp(textOpacity, 0.1, 1.0) : 1.0;
            RunOnUi(ApplyAppearance);
        }

        private void ApplyAppearance()
        {
            // 背景固定深灰 #121212，透明度直接换算成 alpha；文字透明度作用于整个日志内容（标题与列表一起变淡）
            byte alpha = (byte)(Math.Clamp(_backgroundOpacity, 0.0, 1.0) * 255);
            MaskBorder.Background = new SolidColorBrush(WpfColor.FromArgb(alpha, 0x12, 0x12, 0x12));
            MaskConsole.Opacity = Math.Clamp(_textOpacity, 0.0, 1.0);
        }

        /// <summary>设置显示位置：0=游戏内左侧（距左 43、上 475） 1=游戏内右侧（距右 40、上 485）；自定义坐标存在时优先使用自定义位置。</summary>
        public void SetPositionMode(int mode)
        {
            _positionMode = Math.Clamp(mode, 0, 1);
            if (_wantsVisible) RunOnUi(() => ApplyBounds(force: true));
        }

        /// <summary>设置 ALT 拖动后的自定义位置（相对游戏客户区左上角的偏移 DIP）；传 null 回到预设位置显示。</summary>
        public void SetCustomOffset(double? xDip, double? yDip)
        {
            _customXDip = xDip;
            _customYDip = yDip;
            if (_wantsVisible) RunOnUi(() => ApplyBounds(force: true));
        }

        public void SetMoveMode(bool enabled)
        {
            if (_moveModeEnabled == enabled) return;
            _moveModeEnabled = enabled;
            if (!enabled && _dragging) FinishDrag();
            RunOnUi(() =>
            {
                MoveBadge.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
                MaskBorder.BorderBrush = enabled
                    ? new SolidColorBrush(WpfColor.FromArgb(0xCC, 0xFF, 0xD1, 0x66))
                    : new SolidColorBrush(WpfColor.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
                UpdateDragTimer();
            });
        }

        /// <summary>请求显示遮罩；游戏窗口未绑定/不可见时保持隐藏，绑定恢复后由事件自动显示。</summary>
        public void ShowMask()
        {
            _wantsVisible = true;
            _hasLastBounds = false;
            RunOnUi(() => SyncWindowVisibility(forceBounds: true));
        }

        /// <summary>请求隐藏遮罩。</summary>
        public void HideMask()
        {
            _wantsVisible = false;
            _logVisible = false;
            _hasLastBounds = false;
            EndDragIfAny();
            RunOnUi(() =>
            {
                StopDragTimer();
                if (IsVisible) Hide();
            });
        }

        /// <summary>
        /// 只在游戏处于前台且可见时显示遮罩；游戏切到后台、最小化或解绑时直接隐藏窗口，不在其它窗口上方继续置顶。
        /// </summary>
        private void SyncWindowVisibility(bool forceBounds)
        {
            if (!_wantsVisible || _disposed) return;
            if (!_binding.IsBound || !_binding.IsGameVisible || !_binding.IsGameForeground)
            {
                _logVisible = false;
                if (IsVisible) Hide();
                _hasLastBounds = false;
                StopDragTimer();
                CurrentBounds = new OverlayMaskBounds(0, 0, 0, 0, 1.0, false);
                try { BoundsApplied?.Invoke(CurrentBounds); }
                catch (Exception ex) { _log.LogDebug($"[日志遮罩] BoundsApplied 处理异常：{ex.Message}"); }
                return;
            }
            if (!IsVisible) Show();
            // 先允许日志入队，再应用位置；随后 BoundsApplied 回填历史时不会漏掉并发的日志。
            _logVisible = true;
            ApplyBounds(force: forceBounds);
            UpdateDragTimer();
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            long exStyle = GetWindowLongPtrCompat(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtrCompat(hwnd, GWL_EXSTYLE,
                new IntPtr(exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST));
        }

        private void OnBindingBoundsChanged() => RunOnUi(() => SyncWindowVisibility(forceBounds: true));

        private void OnBindingChanged() => RunOnUi(() => SyncWindowVisibility(forceBounds: true));

        private void ApplyBounds(bool force)
        {
            if (!_wantsVisible || _disposed) return;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                if (!_binding.IsBound)
                {
                    _logVisible = false;
                    if (IsVisible) Hide();
                    return;
                }

                WindowClientBounds b = _binding.ClientBounds;
                if (!b.IsVisible || b.Width <= 0 || b.Height <= 0)
                {
                    _logVisible = false;
                    if (IsVisible) Hide();
                    return;
                }

                // 游戏不在前台时直接隐藏，不留下置顶遮罩
                if (!b.IsForeground)
                {
                    _logVisible = false;
                    if (IsVisible) Hide();
                    _hasLastBounds = false;
                    StopDragTimer();
                    CurrentBounds = new OverlayMaskBounds(0, 0, 0, 0, b.DpiScale > 0.1 ? b.DpiScale : 1.0, false);
                    try { BoundsApplied?.Invoke(CurrentBounds); }
                    catch (Exception ex) { _log.LogDebug($"[日志遮罩] BoundsApplied 处理异常：{ex.Message}"); }
                    return;
                }

                double scale = b.DpiScale > 0.1 ? b.DpiScale : 1.0;

                double widthDip = MaskWidthDip;
                double heightDip = MaskHeightDip;

                double originXDip = b.Left / scale;
                double originYDip = b.Top / scale;
                double clientWidthDip = b.Width / scale;
                double clientHeightDip = b.Height / scale;

                // 预设位置与拖动偏移都相对游戏客户区左上角计算：游戏窗口化/偏移到屏幕别处时遮罩仍在游戏内可见
                double offsetXDip;
                double offsetYDip;
                if (_customXDip.HasValue && _customYDip.HasValue)
                {
                    offsetXDip = _customXDip.Value;
                    offsetYDip = _customYDip.Value;
                }
                else if (_positionMode == 1)
                {
                    offsetXDip = Math.Max(0, clientWidthDip - widthDip - RightPresetMarginDip);
                    offsetYDip = Math.Min(RightPresetOffsetYDip, Math.Max(0, clientHeightDip - heightDip - 10));
                }
                else
                {
                    offsetXDip = Math.Min(LeftPresetOffsetXDip, Math.Max(0, clientWidthDip - widthDip - 10));
                    offsetYDip = Math.Min(LeftPresetOffsetYDip, Math.Max(0, clientHeightDip - heightDip - 10));
                }

                double xDip = originXDip + offsetXDip;
                double yDip = originYDip + offsetYDip;

                int widthPx = Math.Max(1, (int)Math.Round(widthDip * scale));
                int heightPx = Math.Max(1, (int)Math.Round(heightDip * scale));
                int x = (int)Math.Round(xDip * scale);
                int y = (int)Math.Round(yDip * scale);

                // 只在游戏前台显示，进入这里即保持完全不透明（透明度由 MaskBorder 背景控制）
                Opacity = 1.0;

                bool rectChanged = !_hasLastBounds || x != _lastX || y != _lastY ||
                                   widthPx != _lastWidth || heightPx != _lastHeight;
                if (force || rectChanged)
                {
                    if (!IsVisible) Show();
                    SetWindowPos(hwnd, HwndTopmost, x, y, widthPx, heightPx, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                    _lastX = x;
                    _lastY = y;
                    _lastWidth = widthPx;
                    _lastHeight = heightPx;
                    _hasLastBounds = true;
                    _lastAppliedXDip = offsetXDip;
                    _lastAppliedYDip = offsetYDip;

                    // 跨 DPI 显示器时 WPF 会按新 DPI 重新调整窗口尺寸，这里按遮罩物理像素再贴一次
                    if (Math.Abs(ActualWidth * scale - widthPx) > 1.5 || Math.Abs(ActualHeight * scale - heightPx) > 1.5)
                        SetWindowPos(hwnd, HwndTopmost, x, y, widthPx, heightPx, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                }

                CurrentBounds = new OverlayMaskBounds(x, y, widthPx, heightPx, scale, b.IsForeground);
                try { BoundsApplied?.Invoke(CurrentBounds); }
                catch (Exception ex) { _log.LogDebug($"[日志遮罩] BoundsApplied 处理异常：{ex.Message}"); }
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[日志遮罩] 同步遮罩位置失败：{ex.Message}");
            }
        }

        // ───────────────────────────── ALT + 左键拖动（仅移动模式开启时生效）─────────────────────────────

        private void UpdateDragTimer()
        {
            if (_disposed || !_wantsVisible || !IsVisible || !_moveModeEnabled)
            {
                StopDragTimer();
                return;
            }
            if (!_dragTimer.IsEnabled) _dragTimer.Start();
        }

        private void StopDragTimer()
        {
            if (_dragTimer.IsEnabled) _dragTimer.Stop();
            _prevLeftDown = false;
        }

        private void OnDragTimerTick(object? sender, EventArgs e)
        {
            if (_disposed || !_wantsVisible || !IsVisible || !_moveModeEnabled) return;
            if (!_binding.IsBound || !_binding.IsGameVisible || !_binding.IsGameForeground)
            {
                if (_dragging) FinishDrag();
                return;
            }

            bool altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
            bool leftDown = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
            bool pressed = leftDown && !_prevLeftDown;
            _prevLeftDown = leftDown;

            if (!GetCursorPos(out POINT cursor)) return;

            if (!_dragging)
            {
                if (!pressed || !altDown || !_hasLastBounds) return;
                if (cursor.X < _lastX || cursor.X > _lastX + _lastWidth ||
                    cursor.Y < _lastY || cursor.Y > _lastY + _lastHeight)
                    return;

                _dragging = true;
                _dragStartCursorPx = cursor;
                _dragStartXDip = _lastAppliedXDip;
                _dragStartYDip = _lastAppliedYDip;
                return;
            }

            if (!leftDown || !altDown)
            {
                FinishDrag();
                return;
            }

            double scale = _binding.ClientBounds.DpiScale;
            if (scale <= 0.1) scale = 1.0;
            _customXDip = _dragStartXDip + (cursor.X - _dragStartCursorPx.X) / scale;
            _customYDip = _dragStartYDip + (cursor.Y - _dragStartCursorPx.Y) / scale;
            ApplyBounds(force: true);
        }

        private void FinishDrag()
        {
            if (!_dragging) return;
            _dragging = false;
            double x = _customXDip ?? _lastAppliedXDip;
            double y = _customYDip ?? _lastAppliedYDip;
            try
            {
                OffsetCommitted?.Invoke(x, y);
                _log.LogInfo("[日志遮罩] 位置已保存");
                _log.LogDebug($"[日志遮罩] 位置详情：X={x:F0}, Y={y:F0}（相对游戏客户区左上角，DIP）");
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[日志遮罩] 保存位置失败：{ex.Message}");
                _log.LogDebug($"[日志遮罩] 保存位置异常详情：X={x:F0}, Y={y:F0}（相对游戏客户区左上角，DIP） | {ex}");
            }
        }

        private void EndDragIfAny()
        {
            if (_dragging) FinishDrag();
        }

        private static void RunOnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(action);
        }

        protected override void OnClosed(EventArgs e)
        {
            _disposed = true;
            _logVisible = false;
            _dragTimer.Stop();
            _dragTimer.Tick -= OnDragTimerTick;
            _binding.BoundsChanged -= OnBindingBoundsChanged;
            _binding.BindingChanged -= OnBindingChanged;
            base.OnClosed(e);
        }

        // ───────────────────────────── Win32 ─────────────────────────────

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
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
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    }
}