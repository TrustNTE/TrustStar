using System.Windows;
using System.Windows.Interop;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Views.Windows
{
    /// <summary>
    /// 可复用的「游戏窗口内局部遮罩宿主」：
    /// 把任意 FrameworkElement 作为卡片叠到已绑定游戏窗口的客户区上方，窗口尺寸 = 卡片尺寸（只遮罩需要区域，不再全屏/整窗遮罩）；
    /// 位置由 Anchor 相对游戏客户区宽高计算（左上/中上/右上/正中/左下/中下/右下），游戏窗口移动/缩放/DPI 改变时自动跟随；
    /// 点击穿透、不抢焦点、不进任务栏/Alt+Tab、置顶；游戏最小化/隐藏/窗口关闭时自动隐藏。
    /// 窗口句柄与客户区大小由 IGameWindowBindingService 提供，其他功能可直接复用本窗口。
    /// </summary>
    public partial class OverlayHostWindow : Window
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private static readonly IntPtr HwndTopmost = new(-1);

        private readonly IGameWindowBindingService _binding;
        private readonly ILogService _log;
        private FrameworkElement? _content;
        private OverlayAnchor _anchor = OverlayAnchor.Center;
        private bool _wantsVisible;
        private bool _disposed;
        private bool _hasLastBounds;
        private int _lastX;
        private int _lastY;
        private int _lastWidth;
        private int _lastHeight;

        public OverlayHostWindow(IGameWindowBindingService binding, ILogService log)
        {
            _binding = binding;
            _log = log;
            InitializeComponent();
            SourceInitialized += OnSourceInitialized;
            _binding.BoundsChanged += OnBindingBoundsChanged;
            _binding.BindingChanged += OnBindingChanged;
        }

        /// <summary>当前停靠锚点（相对游戏客户区）。</summary>
        public OverlayAnchor Anchor => _anchor;

        /// <summary>注入要显示的遮罩内容（替换原有内容）。窗口会按该内容的实际尺寸收缩为卡片大小。</summary>
        public void Attach(FrameworkElement content)
        {
            OverlayRoot.Children.Clear();
            _content = content;
            OverlayRoot.Children.Add(content);
            _hasLastBounds = false;
        }

        /// <summary>设置遮罩卡片在游戏客户区内的停靠位置；可见时立即重排，隐藏时在下次显示时生效。</summary>
        public void SetAnchor(OverlayAnchor anchor)
        {
            if (_anchor == anchor) return;
            _anchor = anchor;
            _hasLastBounds = false;
            RunOnUi(() =>
            {
                if (_wantsVisible) ApplyBounds(force: true);
            });
        }

        /// <summary>题目/选项文字变化导致卡片高度变化后调用：重新测量内容并更新卡片位置与大小（无变化时跳过）。</summary>
        public void RefreshPlacement()
        {
            RunOnUi(() =>
            {
                if (_wantsVisible) ApplyBounds(force: false);
            });
        }

        /// <summary>请求显示遮罩；若游戏窗口未绑定/不可见则保持隐藏，等绑定恢复后由事件自动显示。</summary>
        public void ShowOverlay()
        {
            _wantsVisible = true;
            _hasLastBounds = false;
            RunOnUi(() =>
            {
                if (!_binding.IsBound || !_binding.IsGameVisible)
                {
                    if (IsVisible) Hide();
                    return;
                }
                if (!IsVisible) Show();
                ApplyBounds(force: true);
            });
        }

        /// <summary>请求隐藏遮罩。</summary>
        public void HideOverlay()
        {
            _wantsVisible = false;
            _hasLastBounds = false;
            RunOnUi(() =>
            {
                if (IsVisible) Hide();
            });
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST);
        }

        private void OnBindingBoundsChanged() => RunOnUi(() => ApplyBounds(force: true));

        private void OnBindingChanged() => RunOnUi(() =>
        {
            if (!_wantsVisible) return;
            if (!_binding.IsBound)
            {
                if (IsVisible) Hide();
                return;
            }
            if (_binding.IsGameVisible)
            {
                if (!IsVisible) Show();
                ApplyBounds(force: true);
            }
            else if (IsVisible)
            {
                Hide();
            }
        });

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
                if (!b.IsVisible || b.Width <= 0 || b.Height <= 0)
                {
                    if (IsVisible) Hide();
                    return;
                }

                double scale = b.DpiScale > 0.1 ? b.DpiScale : 1.0;
                double clientWidthDip = b.Width / scale;
                double clientHeightDip = b.Height / scale;

                // 卡片宽度按游戏客户区宽度自适应（默认 880 DIP，窗口较窄时收缩），高度按内容测量
                double panelWidthDip = OverlayLayout.ComputePanelWidthDip(clientWidthDip);
                double maxPanelHeightDip = OverlayLayout.ComputeMaxPanelHeightDip(clientHeightDip);
                double panelHeightDip = Math.Min(360, maxPanelHeightDip);

                if (_content != null)
                {
                    _content.Width = panelWidthDip;
                    _content.MaxHeight = maxPanelHeightDip;
                    _content.Measure(new Size(panelWidthDip, maxPanelHeightDip));
                    double desiredHeight = _content.DesiredSize.Height;
                    if (!double.IsNaN(desiredHeight) && !double.IsInfinity(desiredHeight) && desiredHeight > 0)
                        panelHeightDip = Math.Min(desiredHeight, maxPanelHeightDip);
                }

                panelHeightDip = Math.Max(1, panelHeightDip);
                (double relXDip, double relYDip) = OverlayLayout.ComputePositionDip(
                    _anchor, clientWidthDip, clientHeightDip, panelWidthDip, panelHeightDip);

                int widthPx = Math.Max(1, (int)Math.Round(panelWidthDip * scale));
                int heightPx = Math.Max(1, (int)Math.Round(panelHeightDip * scale));
                widthPx = Math.Min(widthPx, b.Width);
                heightPx = Math.Min(heightPx, b.Height);

                int x = b.Left + (int)Math.Round(relXDip * scale);
                int y = b.Top + (int)Math.Round(relYDip * scale);
                x = Math.Clamp(x, b.Left, b.Left + Math.Max(0, b.Width - widthPx));
                y = Math.Clamp(y, b.Top, b.Top + Math.Max(0, b.Height - heightPx));

                if (!force && _hasLastBounds && x == _lastX && y == _lastY && widthPx == _lastWidth && heightPx == _lastHeight)
                    return;

                if (!IsVisible) Show();
                SetWindowPos(hwnd, HwndTopmost, x, y, widthPx, heightPx, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                _lastX = x;
                _lastY = y;
                _lastWidth = widthPx;
                _lastHeight = heightPx;
                _hasLastBounds = true;

                // 跨 DPI 显示器时 WPF 会按新 DPI 重新调整窗口尺寸，这里按卡片物理像素再贴一次
                if (Math.Abs(ActualWidth * scale - widthPx) > 1.5 || Math.Abs(ActualHeight * scale - heightPx) > 1.5)
                    SetWindowPos(hwnd, HwndTopmost, x, y, widthPx, heightPx, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[OVERLAY] 同步遮罩位置失败：{ex.Message}");
            }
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
            _binding.BoundsChanged -= OnBindingBoundsChanged;
            _binding.BindingChanged -= OnBindingChanged;
            _content = null;
            base.OnClosed(e);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
    }
}