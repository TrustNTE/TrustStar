using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using TrustStar.Services.Interfaces;

namespace TrustStar.Views.Windows
{
    /// <summary>
    /// 可复用的「自由定位悬浮遮罩宿主」：只覆盖内容卡片本身（窗口尺寸 = 内容测量尺寸），不整窗遮罩、不抢焦点、不进任务栏/Alt+Tab、置顶。
    /// 交互：常年点击穿透（WS_EX_TRANSPARENT）；按住 ALT + 鼠标左键在卡片上按住即可拖动，位置可拖出游戏窗口外。
    /// 位置：默认贴在游戏客户区右边（X = 客户区宽 - 卡片宽，Y = DefaultTopDip）；拖动后保存为相对客户区左上角的 DIP 偏移，
    /// 游戏窗口移动/缩放时自动跟随，最小化/隐藏/解绑时自动隐藏。
    /// 拖动检测不依赖窗口自身接收鼠标事件（点击穿透窗口收不到），而是 DispatcherTimer 轮询 ALT/左键状态与光标位置。
    /// </summary>
    public partial class DraggableOverlayWindow : Window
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

        private readonly IGameWindowBindingService _binding;
        private readonly ILogService _log;
        private readonly DispatcherTimer _dragTimer;

        private FrameworkElement? _content;
        private bool _wantsVisible;
        private bool _disposed;

        // 自定义位置（相对游戏客户区左上角，DIP）；null = 走默认位置（贴右边）
        private double? _customXDip;
        private double? _customYDip;
        private double _defaultTopDip;
        private double? _defaultLeftDip;

        // ApplyBounds 最近一次实际应用的位置（DIP，相对客户区左上角），拖动起点用
        private double _lastAppliedXDip;
        private double _lastAppliedYDip;

        // 上一次 SetWindowPos 的物理像素矩形，拖动命中检测用
        private bool _hasLastBounds;
        private int _lastX;
        private int _lastY;
        private int _lastWidth;
        private int _lastHeight;

        // 拖动状态
        private bool _prevLeftDown;
        private bool _dragging;
        private POINT _dragStartCursorPx;
        private double _dragStartXDip;
        private double _dragStartYDip;

        // 下一次布局完成后的尺寸刷新是否已排队（多次 RefreshPlacement 合并为一次）
        private bool _placementRefreshPending;

        public DraggableOverlayWindow(IGameWindowBindingService binding, ILogService log)
        {
            _binding = binding;
            _log = log;
            InitializeComponent();
            SourceInitialized += OnSourceInitialized;
            _binding.BoundsChanged += OnBindingBoundsChanged;
            _binding.BindingChanged += OnBindingChanged;

            _dragTimer = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            _dragTimer.Tick += OnDragTimerTick;
        }

        /// <summary>默认位置（贴右边）的顶部偏移（DIP）。</summary>
        public double DefaultTopDip
        {
            get => _defaultTopDip;
            set { _defaultTopDip = value; RefreshPlacement(); }
        }

        /// <summary>默认位置左偏移（DIP）；null = 贴游戏客户区右边（旧行为）。</summary>
        public double? DefaultLeftDip
        {
            get => _defaultLeftDip;
            set { _defaultLeftDip = value; RefreshPlacement(); }
        }

        /// <summary>当前是否正在拖动。</summary>
        public bool IsDragging => _dragging;

        /// <summary>
        /// true：仅当游戏窗口处于前台时显示；游戏切到后台/最小化/隐藏立即隐藏，切回前台自动恢复显示（仍保持 _wantsVisible 状态）。
        /// false：游戏窗口只要可见就显示（旧行为）。
        /// </summary>
        public bool ShowOnlyWhenGameForeground { get; set; }

        /// <summary>是否处于自定义位置（用户拖过）。</summary>
        public bool HasCustomOffset => _customXDip.HasValue && _customYDip.HasValue;

        /// <summary>拖动结束：报告新的自定义偏移（相对游戏客户区左上角，DIP）。</summary>
        public event Action<double, double>? OffsetCommitted;

        /// <summary>注入要显示的遮罩内容（替换原有内容）。窗口会按该内容的实际尺寸收缩为卡片大小。</summary>
        public void Attach(FrameworkElement content)
        {
            OverlayRoot.Children.Clear();
            _content = content;
            OverlayRoot.Children.Add(content);
            _hasLastBounds = false;
        }

        /// <summary>设置自定义位置（DIP，相对游戏客户区左上角）；传 null 回到默认贴右边。</summary>
        public void SetCustomOffset(double? xDip, double? yDip)
        {
            _customXDip = xDip;
            _customYDip = yDip;
            RunOnUi(() => { if (_wantsVisible) ApplyBounds(force: true); });
        }

        /// <summary>
        /// 内容尺寸变化后调用：延迟到本轮布局完成后再重新测量并更新卡片位置与大小（无变化时跳过）。
        /// 行集合 / 可见性刚变更时立即 Measure 可能仍拿到旧的 DesiredSize，导致新增行被窗口高度裁剪。
        /// </summary>
        public void RefreshPlacement()
        {
            RunOnUi(SchedulePlacementRefresh);
        }

        /// <summary>把尺寸刷新排到 Loaded 优先级：先让 WPF 完成集合与布局更新，再测量真实内容高度。</summary>
        private void SchedulePlacementRefresh()
        {
            if (_disposed || !_wantsVisible || _placementRefreshPending) return;
            _placementRefreshPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                _placementRefreshPending = false;
                if (_disposed || !_wantsVisible) return;
                if (_content != null)
                {
                    _content.InvalidateMeasure();
                    _content.UpdateLayout();
                }
                ApplyBounds(force: false);
            }));
        }

        /// <summary>请求显示遮罩；游戏窗口未绑定/不可见时保持隐藏，绑定恢复后由事件自动显示。</summary>
        public void ShowOverlay()
        {
            _wantsVisible = true;
            _hasLastBounds = false;
            RunOnUi(() =>
            {
                if (!CanDisplayNow())
                {
                    if (IsVisible) Hide();
                    StopDragTimer();
                    return;
                }
                if (!IsVisible) Show();
                ApplyBounds(force: true);
                StartDragTimer();
            });
        }

        /// <summary>当前是否允许显示遮罩：已绑定、游戏窗口可见；开启 ShowOnlyWhenGameForeground 时还要求游戏在前台。</summary>
        private bool CanDisplayNow()
        {
            if (_disposed || !_binding.IsBound || !_binding.IsGameVisible) return false;
            if (!ShowOnlyWhenGameForeground) return true;
            return _binding.IsGameForeground;
        }

        /// <summary>请求隐藏遮罩。</summary>
        public void HideOverlay()
        {
            _wantsVisible = false;
            _hasLastBounds = false;
            EndDragIfAny();
            RunOnUi(() =>
            {
                StopDragTimer();
                if (IsVisible) Hide();
            });
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            long exStyle = GetWindowLongPtrCompat(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtrCompat(hwnd, GWL_EXSTYLE,
                new IntPtr(exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST));
        }

        private void OnBindingBoundsChanged() => RunOnUi(() =>
        {
            if (!_wantsVisible || _disposed) return;
            if (!CanDisplayNow())
            {
                EndDragIfAny();
                if (IsVisible) Hide();
                StopDragTimer();
                return;
            }
            if (!IsVisible) Show();
            ApplyBounds(force: true);
            StartDragTimer();
        });

        private void OnBindingChanged() => RunOnUi(() =>
        {
            if (!_wantsVisible) return;
            if (!_binding.IsBound || !CanDisplayNow())
            {
                EndDragIfAny();
                if (IsVisible) Hide();
                StopDragTimer();
                return;
            }
            if (!IsVisible) Show();
            ApplyBounds(force: true);
            StartDragTimer();
        });

        // ───────────────────────────── 位置与尺寸 ─────────────────────────────

        private void ApplyBounds(bool force)
        {
            if (!_wantsVisible || _disposed) return;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                if (!_binding.IsBound)
                {
                    if (IsVisible) Hide();
                    return;
                }

                WindowClientBounds b = _binding.ClientBounds;
                if (!b.IsVisible || b.Width <= 0 || b.Height <= 0
                    || (ShowOnlyWhenGameForeground && (!b.IsForeground || !_binding.IsGameForeground)))
                {
                    if (IsVisible) Hide();
                    return;
                }

                double scale = b.DpiScale > 0.1 ? b.DpiScale : 1.0;
                double clientWidthDip = b.Width / scale;
                double clientHeightDip = b.Height / scale;

                // 卡片尺寸完全跟内容走：只覆盖需要的那一小块区域
                double widthDip = 1;
                double heightDip = 1;
                if (_content != null)
                {
                    double maxWidthDip = Math.Max(120, clientWidthDip);
                    _content.Measure(new Size(maxWidthDip, double.PositiveInfinity));
                    Size desired = _content.DesiredSize;
                    if (!double.IsNaN(desired.Width) && !double.IsInfinity(desired.Width) && desired.Width > 0)
                        widthDip = Math.Min(desired.Width, maxWidthDip);
                    if (!double.IsNaN(desired.Height) && !double.IsInfinity(desired.Height) && desired.Height > 0)
                        heightDip = desired.Height;
                }
                widthDip = Math.Max(1, widthDip);
                heightDip = Math.Max(1, heightDip);

                // 默认位置：指定 DefaultLeftDip 时贴左上基准，否则贴右边；自定义位置允许负值/超出客户区（可拖到窗口外）
                double xDip = _customXDip ?? (_defaultLeftDip.HasValue
                    ? _defaultLeftDip.Value
                    : Math.Round(clientWidthDip - widthDip));
                double yDip = _customYDip ?? _defaultTopDip;

                int widthPx = Math.Max(1, (int)Math.Round(widthDip * scale));
                int heightPx = Math.Max(1, (int)Math.Round(heightDip * scale));
                int x = b.Left + (int)Math.Round(xDip * scale);
                int y = b.Top + (int)Math.Round(yDip * scale);

                if (!force && _hasLastBounds && x == _lastX && y == _lastY && widthPx == _lastWidth && heightPx == _lastHeight)
                    return;

                if (!IsVisible) Show();
                SetWindowPos(hwnd, HwndTopmost, x, y, widthPx, heightPx, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                _lastX = x;
                _lastY = y;
                _lastWidth = widthPx;
                _lastHeight = heightPx;
                _hasLastBounds = true;
                _lastAppliedXDip = xDip;
                _lastAppliedYDip = yDip;

                // 跨 DPI 显示器时 WPF 会按新 DPI 重新调整窗口尺寸，这里按卡片物理像素再贴一次
                if (Math.Abs(ActualWidth * scale - widthPx) > 1.5 || Math.Abs(ActualHeight * scale - heightPx) > 1.5)
                    SetWindowPos(hwnd, HwndTopmost, x, y, widthPx, heightPx, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[OVERLAY] 同步遮罩位置失败：{ex.Message}");
            }
        }

        // ───────────────────────────── ALT + 左键拖动 ─────────────────────────────

        private void StartDragTimer()
        {
            if (!_dragTimer.IsEnabled) _dragTimer.Start();
        }

        private void StopDragTimer()
        {
            if (_dragTimer.IsEnabled) _dragTimer.Stop();
            _prevLeftDown = false;
        }

        private void OnDragTimerTick(object? sender, EventArgs e)
        {
            if (_disposed || !_wantsVisible || !IsVisible) return;

            bool altDown = (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
            bool leftDown = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
            bool pressed = leftDown && !_prevLeftDown;
            _prevLeftDown = leftDown;

            if (!GetCursorPos(out POINT cursor)) return;

            if (!_dragging)
            {
                if (!pressed || !altDown || !_hasLastBounds) return;
                // 左键按下那一刻光标要落在卡片矩形内才算抓住本遮罩
                if (cursor.X < _lastX || cursor.X > _lastX + _lastWidth || cursor.Y < _lastY || cursor.Y > _lastY + _lastHeight)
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
                _log.LogInfo("[OVERLAY] 遮罩位置已保存");
                _log.LogDebug($"[OVERLAY] 遮罩位置详情：X={x:F0}, Y={y:F0}（相对游戏客户区，DIP）");
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[OVERLAY] 保存遮罩位置失败：{ex.Message}");
                _log.LogDebug($"[OVERLAY] 保存遮罩位置异常详情：X={x:F0}, Y={y:F0}（相对游戏客户区，DIP） | {ex}");
            }
        }

        private void EndDragIfAny()
        {
            if (!_dragging) return;
            _dragging = false;
        }

        private void RunOnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(action);
        }

        protected override void OnClosed(EventArgs e)
        {
            _disposed = true;
            _dragTimer.Stop();
            _dragTimer.Tick -= OnDragTimerTick;
            _binding.BoundsChanged -= OnBindingBoundsChanged;
            _binding.BindingChanged -= OnBindingChanged;
            _content = null;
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