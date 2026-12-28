using System.Windows;
using System.Windows.Threading;
using TrustStar.Models;
using TrustStar.Models.Hotkey;
using TrustStar.Services.Interfaces;
using TrustStar.Views.Controls;
using TrustStar.Views.Windows;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 游戏内日志遮罩 + 快捷键提示遮罩的统一调度：
    /// 默认开启，自动绑定游戏窗口后显示在左侧预设位置；日志遮罩常驻点击穿透、只在截图引擎运行且游戏前台时显示；
    /// 停止截图引擎后遮罩与快捷键提示立即隐藏；快捷键提示窗贴在日志遮罩靠近屏幕中心的一侧，随日志遮罩的位置/大小/拖动同步移动。
    /// </summary>
    public sealed class LogOverlayService : ILogOverlayService
    {
        private readonly ILogService _log;
        private readonly IConfigService _config;
        private readonly IGameWindowBindingService _binding;
        private readonly ICaptureEngineService _capture;
        private readonly HotkeyCoordinatorService _hotkeys;
        private readonly DispatcherTimer _autoBindTimer;

        private const int MaxMaskHistoryLines = 80;
        private readonly object _maskHistoryGate = new();
        private readonly Queue<string> _maskHistory = new();
        private bool _maskWasShowing;
        private LogOverlayWindow? _maskWindow;
        private HotkeyHintWindow? _hintWindow;
        private IReadOnlyList<HotkeyHintEntry> _entries = Array.Empty<HotkeyHintEntry>();
        private int _appliedRows = -1;
        private int _appliedSpeed = -1;
        private bool _hintSettingsDirty = true;
        private bool _disposed;
        private bool _layoutBusy;

        public LogOverlayService(
            ILogService log,
            IConfigService config,
            IGameWindowBindingService binding,
            ICaptureEngineService capture,
            HotkeyCoordinatorService hotkeys)
        {
            _log = log;
            _config = config;
            _binding = binding;
            _capture = capture;
            _hotkeys = hotkeys;

            RunOnUi(CreateWindows);

            _log.OnLogReceived += OnLogReceived;
            _binding.BindingChanged += OnBindingChanged;
            _binding.BoundsChanged += OnBindingBoundsChanged;
            _capture.StateChanged += OnCaptureStateChanged;
            _hotkeys.HotKeysChanged += OnHotKeysChanged;

            _autoBindTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(1500)
            };
            _autoBindTimer.Tick += OnAutoBindTick;

            RefreshHotkeyHints();
            RefreshFromConfig();
            UpdateAutoBindTimer();
        }

        private void CreateWindows()
        {
            if (_disposed) return;
            _maskWindow = new LogOverlayWindow(_binding, _log);
            _maskWindow.BoundsApplied += OnMaskBoundsApplied;
            _maskWindow.OffsetCommitted += OnMaskOffsetCommitted;
            _hintWindow = new HotkeyHintWindow();
        }

        private void OnLogReceived(string line)
        {
            if (_disposed) return;
            var config = _config.Current;
            if (!config.LogMaskEnabled || !IsLineAllowedForMask(line, config)) return;

            // 后台/主窗口前台时遮罩会隐藏，但最近日志仍要保留一小段，重新显示时回填，避免刚切回游戏时面板空白。
            RememberMaskHistoryLine(line);

            var window = _maskWindow;
            if (window is null || !window.IsLogVisible) return;
            window.EnqueueLine(line);
        }

        private void RememberMaskHistoryLine(string line)
        {
            lock (_maskHistoryGate)
            {
                while (_maskHistory.Count >= MaxMaskHistoryLines) _maskHistory.Dequeue();
                _maskHistory.Enqueue(line);
            }
        }

        /// <summary>按当前遮罩勾选的级别做快速前缀过滤，被关闭的级别在进入遮罩解析队列前就丢弃。</summary>
        private static bool IsLineAllowedForMask(string line, AppConfig config)
        {
            if (line.Contains("] [PKT]", StringComparison.Ordinal)) return config.LogMaskLogPacket;
            if (line.Contains("] [DEBUG]", StringComparison.Ordinal)) return config.LogMaskLogDebug;
            if (line.Contains("] [TRACE]", StringComparison.Ordinal)) return false;
            if (line.Contains("] [WARN]", StringComparison.Ordinal)) return config.LogMaskLogWarn;
            if (line.Contains("] [ERROR]", StringComparison.Ordinal)) return config.LogMaskLogError;
            if (line.Contains("] [CAPTURE]", StringComparison.Ordinal)) return config.LogMaskLogCapture;
            return config.LogMaskLogInfo;
        }

        private void OnHotKeysChanged() => RefreshHotkeyHints();

        // 截图引擎启动/停止后立即刷新遮罩显隐：停止截图后遮罩日志不在游戏内继续显示
        private void OnCaptureStateChanged() => RunOnUi(RefreshFromConfigOnUi);

        private void OnBindingChanged()
        {
            UpdateAutoBindTimer();
            RunOnUi(UpdateHintLayout);
        }

        private void OnBindingBoundsChanged()
        {
            RunOnUi(() =>
            {
                if (!_binding.IsBound || !_binding.IsGameVisible)
                    _hintWindow?.HideHint();
                else
                    UpdateHintLayout();
            });
        }

        private void OnMaskBoundsApplied(OverlayMaskBounds bounds)
        {
            var mask = _maskWindow;
            bool showing = mask != null && bounds.Width > 0 && bounds.Height > 0 && bounds.IsForeground;

            // 每次从隐藏切回可见时，用最近保留的日志回填遮罩，保证一出现就有内容。
            if (showing && !_maskWasShowing && mask != null)
            {
                mask.ClearLogs();
                string[] snapshot;
                lock (_maskHistoryGate) snapshot = _maskHistory.ToArray();
                foreach (string line in snapshot) mask.EnqueueLine(line);
            }
            _maskWasShowing = showing;

            UpdateHintLayout();
        }

        private void OnMaskOffsetCommitted(double x, double y)
        {
            var c = _config.Current;
            c.LogMaskCustomX = x;
            c.LogMaskCustomY = y;
            _config.Save();
            RunOnUi(UpdateHintLayout);
        }

        private void OnAutoBindTick(object? sender, EventArgs e)
        {
            if (_disposed) return;
            if (!_config.Current.LogMaskEnabled || _binding.IsBound)
            {
                UpdateAutoBindTimer();
                return;
            }
            _binding.BindToGameWindow(quiet: true);
        }

        private void UpdateAutoBindTimer()
        {
            if (_disposed || _autoBindTimer == null) return;
            bool need = _config.Current.LogMaskEnabled && !_binding.IsBound;
            if (need && !_autoBindTimer.IsEnabled) _autoBindTimer.Start();
            else if (!need && _autoBindTimer.IsEnabled) _autoBindTimer.Stop();
        }

        public void RefreshFromConfig()
        {
            RunOnUi(RefreshFromConfigOnUi);
        }

        private void RefreshFromConfigOnUi()
        {
            if (_disposed || _maskWindow == null || _hintWindow == null) return;
            var c = _config.Current;

            _maskWindow.SetAppearance(c.LogMaskOpacity, c.LogMaskTextOpacity);
            _maskWindow.SetAllowedLevels(GetAllowedLevels(c));
            // 先清掉自定义位置再切换预设位置，避免切换瞬间用旧自定义坐标重排一次
            _maskWindow.SetCustomOffset(c.LogMaskCustomX, c.LogMaskCustomY);
            _maskWindow.SetPositionMode(c.LogMaskPosition);

            _hintWindow.SetStyle(c.LogMaskOpacity, c.LogMaskTextOpacity);
            if (_appliedRows != c.HotkeyHintRowCount)
            {
                _appliedRows = c.HotkeyHintRowCount;
                _hintWindow.SetVisibleRows(c.HotkeyHintRowCount);
            }
            if (_appliedSpeed != c.HotkeyHintScrollSpeed)
            {
                _appliedSpeed = c.HotkeyHintScrollSpeed;
                _hintWindow.SetScrollSpeed(c.HotkeyHintScrollSpeed);
            }
            if (_hintSettingsDirty)
            {
                _hintSettingsDirty = false;
                _hintWindow.SetEntries(_entries);
            }

            if (c.LogMaskEnabled && _capture.IsRunning)
            {
                _maskWindow.ShowMask();
                UpdateHintLayout();
            }
            else
            {
                _maskWindow.HideMask();
                _hintWindow.HideHint();
            }

            UpdateAutoBindTimer();
        }

        public void SetMoveMode(bool enabled)
        {
            RunOnUi(() => _maskWindow?.SetMoveMode(enabled));
        }

        public void RefreshHotkeyHints()
        {
            var entries = HotkeyCoordinatorService.BuildHintEntries(_hotkeys.HotKeys);
            RunOnUi(() =>
            {
                if (_disposed) return;
                _entries = entries;
                _hintSettingsDirty = true;
                RefreshFromConfigOnUi();
            });
        }

        private void UpdateHintLayout()
        {
            if (_disposed || _layoutBusy || _maskWindow == null || _hintWindow == null) return;
            _layoutBusy = true;
            try
            {
                var c = _config.Current;
                bool shouldShow = c.HotkeyHintMaskEnabled && c.LogMaskEnabled &&
                                  _entries.Count > 0 &&
                                  _maskWindow.IsShown &&
                                  _binding.IsBound && _binding.IsGameVisible;

                if (!shouldShow)
                {
                    _hintWindow.HideHint();
                    return;
                }

                OverlayMaskBounds rect = _maskWindow.CurrentBounds;
                if (rect.Width <= 0 || rect.Height <= 0 || !rect.IsForeground)
                {
                    _hintWindow.HideHint();
                    return;
                }

                double scale = rect.DpiScale > 0.1 ? rect.DpiScale : 1.0;
                double widthDip = rect.Width / scale;
                _hintWindow.Width = widthDip;

                const double gapDip = 8;
                double heightDip = _hintWindow.ContentHeightDip;
                int widthPx = Math.Max(1, (int)Math.Round(widthDip * scale));
                int heightPx = Math.Max(1, (int)Math.Round(heightDip * scale));
                int gapPx = Math.Max(1, (int)Math.Round(gapDip * scale));

                WindowClientBounds client = _binding.ClientBounds;
                bool logInTopHalf = rect.Top + rect.Height / 2 < client.Top + client.Height / 2;
                int hintY = logInTopHalf ? rect.Top + rect.Height + gapPx : rect.Top - gapPx - heightPx;

                _hintWindow.ShowAtPx(rect.Left, hintY, widthPx, heightPx, foreground: true);
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[日志遮罩] 刷新快捷键提示位置失败：{ex.Message}");
            }
            finally
            {
                _layoutBusy = false;
            }
        }

        private static IEnumerable<LogEntryLevel> GetAllowedLevels(AppConfig c)
        {
            var levels = new List<LogEntryLevel>();
            if (c.LogMaskLogInfo) levels.Add(LogEntryLevel.Info);
            if (c.LogMaskLogWarn) levels.Add(LogEntryLevel.Warn);
            if (c.LogMaskLogError) levels.Add(LogEntryLevel.Error);
            if (c.LogMaskLogDebug) levels.Add(LogEntryLevel.Debug);
            if (c.LogMaskLogPacket) levels.Add(LogEntryLevel.Packet);
            if (c.LogMaskLogCapture) levels.Add(LogEntryLevel.Capture);
            return levels;
        }

        private static void RunOnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(action);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _log.OnLogReceived -= OnLogReceived;
            _binding.BindingChanged -= OnBindingChanged;
            _binding.BoundsChanged -= OnBindingBoundsChanged;
            _capture.StateChanged -= OnCaptureStateChanged;
            _hotkeys.HotKeysChanged -= OnHotKeysChanged;
            try { _autoBindTimer.Stop(); _autoBindTimer.Tick -= OnAutoBindTick; } catch { }

            var mask = _maskWindow;
            var hint = _hintWindow;
            _maskWindow = null;
            _hintWindow = null;
            RunOnUi(() =>
            {
                try { mask?.Close(); } catch { }
                try { hint?.Close(); } catch { }
            });
        }
    }
}