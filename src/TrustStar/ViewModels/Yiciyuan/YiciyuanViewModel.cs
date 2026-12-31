using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Models;
using TrustStar.Models.Yiciyuan;
using TrustStar.Services;
using TrustStar.Services.Interfaces;
using TrustStar.Services.Yiciyuan;
using TrustStar.Views.Controls;
using TrustStar.Views.Windows;

namespace TrustStar.ViewModels.Yiciyuan
{
    /// <summary>
    /// 版本活动「游星岛 · 异次元惩戒」行内展开设置 VM：
    /// 运行模式（1 自动攻击 / 2 静默挂机）、执行模式（1 刷周长模式 / 2 刷经验模式）与各自的执行次数、启动与运行状态展示。
    /// 点「启动」即直接交给状态机执行（不做开放时间等前置判断）；停止走活动行头部的启停按钮。
    /// </summary>
    public partial class YiciyuanViewModel : ObservableObject, IDisposable
    {
        private const string OverlayRegionKey = "yiciyuan_status";
        private const double OverlayDefaultTopDip = 96;

        private readonly IYiciyuanAutomationService _service;
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IOverlayRegionHost _overlayHost;
        private readonly YiciyuanOverlayViewModel _overlayViewModel;
        private readonly YiciyuanOverlayView _overlayView;
        private readonly DispatcherTimer _timer;
        private bool _overlayShown;
        private bool _disposed;

        /// <summary>模式下拉选项（与 AppConfig.YiciyuanRunMode 两个常量一致）。</summary>
        public IReadOnlyList<string> ModeOptions { get; } = new[]
        {
            AppConfig.YiciyuanModeAutoAttack,
            AppConfig.YiciyuanModeSilentAfk,
        };

        /// <summary>执行模式下拉选项（默认选「1 刷周长模式」）。</summary>
        public IReadOnlyList<string> FarmModeOptions { get; } = new[]
        {
            AppConfig.YiciyuanFarmModeWeekly,
            AppConfig.YiciyuanFarmModeExp,
        };

        public YiciyuanViewModel(
            IYiciyuanAutomationService service,
            IConfigService config,
            ILogService log,
            IOverlayRegionHost overlayHost,
            YiciyuanOverlayViewModel overlayViewModel,
            YiciyuanOverlayView overlayView)
        {
            _service = service;
            _config = config;
            _log = log;
            _overlayHost = overlayHost;
            _overlayViewModel = overlayViewModel;
            _overlayView = overlayView;

            var cfg = _config.Current;
            _selectedMode = NormalizeMode(cfg.YiciyuanRunMode);
            _selectedFarmMode = NormalizeFarmMode(cfg.YiciyuanFarmMode);
            _weeklyCountText = Math.Max(0, cfg.YiciyuanWeeklyRunCount).ToString();
            _expCountText = Math.Max(0, cfg.YiciyuanExpRunCount).ToString();
            _openStartText = string.IsNullOrWhiteSpace(cfg.YiciyuanOpenStart) ? "10:00" : cfg.YiciyuanOpenStart.Trim();
            _openEndText = string.IsNullOrWhiteSpace(cfg.YiciyuanOpenEnd) ? "24:00" : cfg.YiciyuanOpenEnd.Trim();
            _overlayEnabled = cfg.YiciyuanOverlayEnabled;

            _service.SnapshotChanged += OnServiceSnapshotChanged;
            _overlayHost.OffsetCommitted += OnOverlayOffsetCommitted;
            _overlayHost.SetCustomOffset(OverlayRegionKey, cfg.YiciyuanOverlayX, cfg.YiciyuanOverlayY);

            _timer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _timer.Tick += (_, _) => RefreshFromSnapshot();

            RefreshFromSnapshot();
        }

        // ───────────── 启停（VersionActivityItemViewModel / 设置页共用）─────────────

        [ObservableProperty]
        private bool _isActivityRunning;

        [ObservableProperty]
        private string _operationMessage = string.Empty;

        /// <summary>启动自动化：未启动截图引擎时弹「截图引擎未启动」引导窗并阻止启动；已就绪则直接执行。</summary>
        public bool StartActivity()
        {
            if (!EngineGuard.EnsureReady()) return false;
            if (_service.IsRunning) return true;
            _service.Start();
            IsActivityRunning = true;
            _timer.Start();
            OperationMessage = $"异次元惩戒自动化已启动（{SelectedMode} · {SelectedFarmMode}）";
            return true;
        }

        public void StopActivity()
        {
            _service.Stop("用户停止");
            IsActivityRunning = false;
            _timer.Stop();
            RefreshFromSnapshot();
            OperationMessage = "异次元惩戒自动化已停止";
        }

        /// <summary>打开内置文档阅读器查看使用说明（Assets\Docs\yiciyuan-guide.md）。</summary>
        [RelayCommand]
        private void OpenDoc() =>
            DocViewerWindow.ShowDoc("异次元惩戒", "yiciyuan-guide.md",
                "异次元惩戒说明文档缺失，请检查 Assets\\Docs\\yiciyuan-guide.md。");

        // ───────────── 运行模式 ─────────────

        [ObservableProperty]
        private string _selectedMode;

        partial void OnSelectedModeChanged(string value)
        {
            string mode = NormalizeMode(value);
            var cfg = _config.Current;
            if (!string.Equals(cfg.YiciyuanRunMode, mode, StringComparison.Ordinal))
            {
                cfg.YiciyuanRunMode = mode;
                _config.Save();
            }
            _log.Log($"[异次元惩戒] 运行模式：{mode}");
        }

        private static string NormalizeMode(string? text) =>
            string.Equals(text, AppConfig.YiciyuanModeSilentAfk, StringComparison.Ordinal)
                ? AppConfig.YiciyuanModeSilentAfk
                : AppConfig.YiciyuanModeAutoAttack;

        // ───────────── 执行模式 + 执行次数 ─────────────

        [ObservableProperty]
        private string _selectedFarmMode;

        [ObservableProperty]
        private string _weeklyCountText = "12";

        [ObservableProperty]
        private string _expCountText = "0";

        /// <summary>当前执行模式是否为「1 刷周长模式」（界面只显示该模式自己的执行次数）。</summary>
        public bool IsWeeklyFarmMode =>
            string.Equals(SelectedFarmMode, AppConfig.YiciyuanFarmModeWeekly, StringComparison.Ordinal);

        /// <summary>当前执行模式是否为「2 刷经验模式」。</summary>
        public bool IsExpFarmMode => !IsWeeklyFarmMode;

        partial void OnSelectedFarmModeChanged(string value)
        {
            string mode = NormalizeFarmMode(value);
            var cfg = _config.Current;
            if (!string.Equals(cfg.YiciyuanFarmMode, mode, StringComparison.Ordinal))
            {
                cfg.YiciyuanFarmMode = mode;
                _config.Save();
            }
            OnPropertyChanged(nameof(IsWeeklyFarmMode));
            OnPropertyChanged(nameof(IsExpFarmMode));
            _log.Log($"[异次元惩戒] 执行模式：{mode}");
        }

        partial void OnWeeklyCountTextChanged(string value) => SaveRunCount(value, weekly: true);

        partial void OnExpCountTextChanged(string value) => SaveRunCount(value, weekly: false);

        private void SaveRunCount(string? text, bool weekly)
        {
            if (!int.TryParse((text ?? string.Empty).Trim(), out int count) || count < 0)
            {
                if (!string.IsNullOrWhiteSpace(text))
                    OperationMessage = "执行次数只能填 ≥ 0 的整数";
                return;
            }

            var cfg = _config.Current;
            if (weekly)
            {
                if (cfg.YiciyuanWeeklyRunCount == count) return;
                cfg.YiciyuanWeeklyRunCount = count;
            }
            else
            {
                if (cfg.YiciyuanExpRunCount == count) return;
                cfg.YiciyuanExpRunCount = count;
            }
            _config.Save();
        }

        private static string NormalizeFarmMode(string? text) =>
            string.Equals(text, AppConfig.YiciyuanFarmModeExp, StringComparison.Ordinal)
                ? AppConfig.YiciyuanFarmModeExp
                : AppConfig.YiciyuanFarmModeWeekly;

        // ───────────── 开放时间（北京时间，默认 10:00–24:00）─────────────

        [ObservableProperty]
        private string _openStartText = "10:00";

        [ObservableProperty]
        private string _openEndText = "24:00";

        [RelayCommand]
        private void SaveOpenTime()
        {
            string start = (OpenStartText ?? string.Empty).Trim();
            string end = (OpenEndText ?? string.Empty).Trim();
            if (!TryParseTimeOfDay(start, out _) || !TryParseTimeOfDay(end, out _))
            {
                OperationMessage = "开放时间格式无效，请用 HH:mm（例如 10:00 / 24:00）";
                return;
            }

            var cfg = _config.Current;
            cfg.YiciyuanOpenStart = start;
            cfg.YiciyuanOpenEnd = end;
            _config.Save();
            OperationMessage = $"开放时间已保存：北京时间 {start}–{end}";
            _log.Log($"[异次元惩戒] 开放时间已保存：北京时间 {start}–{end}");
        }

        private static bool TryParseTimeOfDay(string? text, out int minutes)
        {
            minutes = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var parts = text.Trim().Split(':');
            if (parts.Length != 2) return false;
            if (!int.TryParse(parts[0], out int h) || !int.TryParse(parts[1], out int m)) return false;
            if (h < 0 || h > 24 || m < 0 || m > 59) return false;
            if (h == 24 && m != 0) return false;
            minutes = h * 60 + m;
            return true;
        }

        // ───────────── 游戏内状态遮罩 ─────────────

        /// <summary>在游戏窗口内显示状态遮罩（活动名 / 当前执行策略 / 当前执行进度），默认开启。</summary>
        [ObservableProperty]
        private bool _overlayEnabled = true;

        partial void OnOverlayEnabledChanged(bool value)
        {
            _config.Current.YiciyuanOverlayEnabled = value;
            _config.Save();
            RefreshFromSnapshot();
        }

        private void OnOverlayOffsetCommitted(string regionKey, double x, double y)
        {
            if (regionKey != OverlayRegionKey) return;
            _config.Current.YiciyuanOverlayX = x;
            _config.Current.YiciyuanOverlayY = y;
            _config.Save();
        }

        private void UpdateOverlayVisibility(bool running)
        {
            bool shouldShow = OverlayEnabled && running;
            if (shouldShow)
            {
                if (!_overlayShown)
                {
                    _overlayHost.Show(OverlayRegionKey, _overlayView, OverlayDefaultTopDip);
                    _overlayShown = true;
                }
                else
                {
                    _overlayHost.Refresh(OverlayRegionKey);
                }
            }
            else if (_overlayShown)
            {
                _overlayHost.Hide(OverlayRegionKey);
                _overlayShown = false;
            }
        }

        // ───────────── 状态显示 ─────────────

        [ObservableProperty]
        private string _stateText = "未启动";

        [ObservableProperty]
        private string _branchText = "未判位";

        [ObservableProperty]
        private string _roundText = "第 0 轮";

        [ObservableProperty]
        private string _cooldownText = "—";

        [ObservableProperty]
        private string _distanceText = string.Empty;

        [ObservableProperty]
        private string _attackStatsText = string.Empty;

        [ObservableProperty]
        private string _lastMessageText = string.Empty;

        private void OnServiceSnapshotChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess())
            {
                RefreshFromSnapshot();
                return;
            }
            if (dispatcher.HasShutdownStarted) return;
            try { dispatcher.BeginInvoke(new Action(RefreshFromSnapshot)); } catch { }
        }

        private void RefreshFromSnapshot()
        {
            if (_disposed) return;
            var s = _service.Snapshot;

            if (IsActivityRunning != s.IsRunning) IsActivityRunning = s.IsRunning;

            // 运行中由 250ms 定时器刷新冷却读秒；停止 / 中止后自动停表
            if (s.IsRunning && !_timer.IsEnabled) _timer.Start();
            else if (!s.IsRunning && _timer.IsEnabled) _timer.Stop();

            _overlayViewModel.Update(s);
            UpdateOverlayVisibility(s.IsRunning);

            StateText = s.StateText;
            BranchText = s.BranchText;
            RoundText = s.TargetRounds > 0
                ? $"第 {s.Round}/{s.TargetRounds} 轮"
                : $"第 {s.Round} 轮";
            CooldownText = s.State == YiciyuanState.Cooldown
                ? $"报名冷却剩余 {FormatRemain(s.CooldownRemainMs)}"
                : "—";
            DistanceText = (s.DistanceToNpc >= 0 ? $"距 NPC 咪夏 {s.DistanceToNpc:F1}m" : "距 NPC 咪夏 未知")
                           + " · "
                           + (s.DistanceToDummy >= 0 ? $"距木桩 {s.DistanceToDummy:F1}m" : "距木桩 未知");
            AttackStatsText = $"本场按键：脚踢 {s.KickCasts} 次 · 拳打 {s.PunchCasts} 次";
            LastMessageText = s.LastMessage;
        }

        private static string FormatRemain(long ms)
        {
            if (ms < 0) ms = 0;
            var t = TimeSpan.FromMilliseconds(ms);
            return $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _service.SnapshotChanged -= OnServiceSnapshotChanged; } catch { }
            try { _overlayHost.OffsetCommitted -= OnOverlayOffsetCommitted; } catch { }
            if (_overlayShown)
            {
                try { _overlayHost.Hide(OverlayRegionKey); } catch { }
                _overlayShown = false;
            }
            try { _timer.Stop(); } catch { }
        }
    }
}