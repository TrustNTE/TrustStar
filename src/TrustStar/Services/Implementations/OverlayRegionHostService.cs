using System.Windows;
using TrustStar.Services.Interfaces;
using TrustStar.Views.Windows;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 遮罩区域宿主实现：每个区域 Key 对应一个 DraggableOverlayWindow，懒创建、常驻复用。
    /// </summary>
    public sealed class OverlayRegionHostService : IOverlayRegionHost, IDisposable
    {
        private sealed class RegionEntry
        {
            public DraggableOverlayWindow Window = null!;
            public FrameworkElement Content = null!;
        }

        private readonly IGameWindowBindingService _binding;
        private readonly ILogService _log;
        private readonly Dictionary<string, RegionEntry> _regions = new();
        // 区域还没 Show 过（窗口未创建）时先记下自定义位置，首次 Show 时套用
        private readonly Dictionary<string, (double? X, double? Y)> _pendingOffsets = new();
        private bool _disposed;

        public event Action<string, double, double>? OffsetCommitted;

        public OverlayRegionHostService(IGameWindowBindingService binding, ILogService log)
        {
            _binding = binding;
            _log = log;
        }

        public void Show(string regionKey, FrameworkElement content, double defaultTopDip, double? defaultLeftDip = null, bool showOnlyWhenGameForeground = false)
        {
            RunOnUi(() =>
            {
                if (_disposed) return;
                bool created = false;
                if (!_regions.TryGetValue(regionKey, out var entry))
                {
                    var window = new DraggableOverlayWindow(_binding, _log)
                    {
                        DefaultTopDip = defaultTopDip,
                        DefaultLeftDip = defaultLeftDip,
                        ShowOnlyWhenGameForeground = showOnlyWhenGameForeground,
                    };
                    window.Attach(content);
                    window.OffsetCommitted += (x, y) => OffsetCommitted?.Invoke(regionKey, x, y);
                    entry = new RegionEntry { Window = window, Content = content };
                    _regions[regionKey] = entry;
                    created = true;
                }
                else if (!ReferenceEquals(entry.Content, content))
                {
                    entry.Window.Attach(content);
                    entry.Content = content;
                    entry.Window.DefaultTopDip = defaultTopDip;
                    entry.Window.DefaultLeftDip = defaultLeftDip;
                }
                else
                {
                    if (Math.Abs(entry.Window.DefaultTopDip - defaultTopDip) > 0.01)
                        entry.Window.DefaultTopDip = defaultTopDip;
                    if (entry.Window.DefaultLeftDip != defaultLeftDip)
                        entry.Window.DefaultLeftDip = defaultLeftDip;
                }

                if (created && _pendingOffsets.TryGetValue(regionKey, out var pending))
                {
                    entry.Window.SetCustomOffset(pending.X, pending.Y);
                }
                if (entry.Window.ShowOnlyWhenGameForeground != showOnlyWhenGameForeground)
                    entry.Window.ShowOnlyWhenGameForeground = showOnlyWhenGameForeground;

                entry.Window.ShowOverlay();
            });
        }

        public void Hide(string regionKey)
        {
            RunOnUi(() =>
            {
                if (_regions.TryGetValue(regionKey, out var entry)) entry.Window.HideOverlay();
            });
        }

        public void HideAll()
        {
            RunOnUi(() =>
            {
                foreach (var entry in _regions.Values) entry.Window.HideOverlay();
            });
        }

        public void Refresh(string regionKey)
        {
            RunOnUi(() =>
            {
                if (_regions.TryGetValue(regionKey, out var entry)) entry.Window.RefreshPlacement();
            });
        }

        public void SetCustomOffset(string regionKey, double? xDip, double? yDip)
        {
            _pendingOffsets[regionKey] = (xDip, yDip);
            RunOnUi(() =>
            {
                if (_regions.TryGetValue(regionKey, out var entry)) entry.Window.SetCustomOffset(xDip, yDip);
            });
        }

        public bool IsShown(string regionKey)
        {
            return _regions.TryGetValue(regionKey, out var entry) && entry.Window.IsVisible;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            RunOnUi(() =>
            {
                foreach (var entry in _regions.Values)
                {
                    try { entry.Window.Close(); } catch { }
                }
                _regions.Clear();
            });
        }

        private static void RunOnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(action);
        }
    }
}