using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels
{
    /// <summary>
    /// 伤害排行页 ViewModel：支持 DPS / 承伤 / 治疗三种口径切换与降序排行；500ms 节流 + 按 UID 复用行对象并原地更新，
    /// 避免 100+ 玩家时每 250ms 清空重建集合导致 UI 线程卡顿与滚动跳动。
    /// </summary>
    public partial class RankingViewModel : ObservableObject, IDisposable
    {
        private const int RefreshIntervalMs = 500;

        private readonly IDpsEngine _engine;
        private readonly IConfigService _config;
        private readonly ICatalogService _catalog;
        private readonly IWindowService _windowService;

        private readonly Dictionary<string, PlayerDpsRowViewModel> _rowByUid = new();
        private DpsSnapshot? _lastSnapshot;
        private long _lastDispatchMs;
        private long _acceptedEpoch = -1;
        private volatile bool _isRefreshing;
        private bool _isWindowActive;

        /// <summary>完整排行列表（排行弹窗打开时才同步，窗口关闭后保持为空以降低主 UI 线程负担）。</summary>
        public ObservableCollection<PlayerDpsRowViewModel> Rows { get; } = new();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsDpsTab))]
        [NotifyPropertyChangedFor(nameof(IsDamageTakenTab))]
        [NotifyPropertyChangedFor(nameof(IsHealingTab))]
        [NotifyPropertyChangedFor(nameof(MetricTotalHeader))]
        [NotifyPropertyChangedFor(nameof(MetricRateHeader))]
        private RankingMetric _activeMetric = RankingMetric.Dps;

        public bool IsDpsTab => ActiveMetric == RankingMetric.Dps;
        public bool IsDamageTakenTab => ActiveMetric == RankingMetric.DamageTaken;
        public bool IsHealingTab => ActiveMetric == RankingMetric.Healing;

        public string MetricTotalHeader => ActiveMetric switch
        {
            RankingMetric.DamageTaken => "总承伤",
            RankingMetric.Healing => "总治疗",
            _ => "总伤害"
        };

        public string MetricRateHeader => ActiveMetric switch
        {
            RankingMetric.DamageTaken => "承伤/秒",
            RankingMetric.Healing => "治疗/秒",
            _ => "秒伤"
        };

        [ObservableProperty] private string _teamSummaryText = "团队总伤 0 · 团队秒伤 0";
        [ObservableProperty] private bool _isEmpty = true;
        [ObservableProperty] private double _dataOpacity = 1.0;
        [ObservableProperty] private Brush _windowBackgroundBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x20, 0x20, 0x20));
        [ObservableProperty] private Brush _windowBorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        [ObservableProperty] private Brush _tablePanelBrush = new SolidColorBrush(Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF));

        public RankingViewModel(IDpsEngine engine, IConfigService config, ICatalogService catalog, IWindowService windowService)
        {
            _engine = engine;
            _config = config;
            _catalog = catalog;
            _windowService = windowService;
            ApplyAppearance(config.Current);
            _engine.StatsUpdated += OnStatsUpdated;
        }

        /// <summary>按配置刷新排行窗口底色/面板透明度与玩家数据透明度；窗口背景始终是 #202020 的 ARGB 变体。</summary>
        public void ApplyAppearance(AppConfig config)
        {
            double background = Math.Clamp(config.RankingBackgroundOpacity, 0.0, 1.0);
            double data = Math.Clamp(config.RankingDataOpacity, 0.1, 1.0);
            DataOpacity = data;

            byte backgroundAlpha = (byte)Math.Round(background * 255);
            WindowBackgroundBrush = new SolidColorBrush(Color.FromArgb(backgroundAlpha, 0x20, 0x20, 0x20));
            WindowBorderBrush = new SolidColorBrush(Color.FromArgb(backgroundAlpha == 0 ? (byte)0 : (byte)0x22, 0xFF, 0xFF, 0xFF));
            TablePanelBrush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(background * 0x0A), 0xFF, 0xFF, 0xFF));
        }

        private void OnStatsUpdated(DpsSnapshot snapshot)
        {
            if (_isRefreshing) return;
            if (snapshot.CombatEpoch < Interlocked.Read(ref _acceptedEpoch)) return;

            _lastSnapshot = snapshot;

            long now = Environment.TickCount64;
            if (now - _lastDispatchMs < RefreshIntervalMs) return;
            _lastDispatchMs = now;

            RunOnUi(() =>
            {
                // 刷新瞬间可能仍有刷新前生成的旧快照在派发队列里，按纪元丢弃，避免旧排行回填
                if (_isRefreshing || !_isWindowActive) return;
                if (snapshot.CombatEpoch < Interlocked.Read(ref _acceptedEpoch)) return;
                Apply(snapshot);
            });
        }

        /// <summary>
        /// 刷新数据：立即清空排行页面并重置战斗统计（保留玩家资料、当前 UID 与抓包连接），
        /// 后续伤害事件从零重新累计。刷新前的旧快照按 CombatEpoch 丢弃。
        /// </summary>
        [RelayCommand]
        private void RefreshData()
        {
            _isRefreshing = true;
            try
            {
                Rows.Clear();
                _rowByUid.Clear();
                IsEmpty = true;
                _lastDispatchMs = 0;

                var snapshot = _engine.ResetStats();
                long epoch = Math.Max(Interlocked.Read(ref _acceptedEpoch), snapshot.CombatEpoch);
                Interlocked.Exchange(ref _acceptedEpoch, epoch);
                _lastSnapshot = snapshot;
                Apply(snapshot);
            }
            finally
            {
                _isRefreshing = false;
            }
        }

        /// <summary>排行弹窗打开/关闭时切换刷新；关闭后清空行对象，主窗口不承担 100+ 玩家行的持续属性通知。</summary>
        public void SetWindowActive(bool active)
        {
            if (_isWindowActive == active) return;
            _isWindowActive = active;

            RunOnUi(() =>
            {
                if (active)
                {
                    if (_lastSnapshot != null) Apply(_lastSnapshot);
                    return;
                }

                Rows.Clear();
                _rowByUid.Clear();
                ActiveMetric = RankingMetric.Dps;
            });
        }

        [RelayCommand]
        private void SwitchMetric(string? metricName)
        {
            if (Enum.TryParse<RankingMetric>(metricName, ignoreCase: true, out var metric))
                ActiveMetric = metric;
        }

        partial void OnActiveMetricChanged(RankingMetric value)
        {
            UpdateTeamSummary(_lastSnapshot);
            if (_isWindowActive && _lastSnapshot != null)
                Apply(_lastSnapshot);
        }

        private static void RunOnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(action);
        }

        private void Apply(DpsSnapshot snapshot)
        {
            if (!_isWindowActive) return;

            IEnumerable<PlayerStatData> source = snapshot.Players;
            if (_config.Current.SelfOnlyMode && !string.IsNullOrEmpty(snapshot.CurrentPlayerUid))
                source = source.Where(p => p.IsCurrentPlayer);
            else if (_config.Current.SelfOnlyMode && string.IsNullOrEmpty(snapshot.CurrentPlayerUid))
                source = Enumerable.Empty<PlayerStatData>();

            IEnumerable<PlayerStatData> filtered = ActiveMetric switch
            {
                RankingMetric.DamageTaken => source.Where(p => p.TotalTakenDamage > 0),
                RankingMetric.Healing => source.Where(p => p.TotalHealing > 0),
                _ => source.Where(p => p.TotalDamage > 0 || p.TotalHealing > 0)
            };
            List<PlayerStatData> ordered = ActiveMetric switch
            {
                RankingMetric.DamageTaken => filtered.OrderByDescending(p => p.TotalTakenDamage).ThenByDescending(p => p.TotalDamage).ToList(),
                RankingMetric.Healing => filtered.OrderByDescending(p => p.TotalHealing).ThenByDescending(p => p.TotalDamage).ToList(),
                _ => filtered.OrderByDescending(p => p.TotalDamage).ThenByDescending(p => p.TotalHealing).ToList()
            };

            var orderedRows = new List<PlayerDpsRowViewModel>(ordered.Count);
            long topValue = ordered.Count > 0 ? GetMetricTotal(ordered[0], ActiveMetric) : 0;
            for (int i = 0; i < ordered.Count; i++)
            {
                var p = ordered[i];
                if (!_rowByUid.TryGetValue(p.Uid, out var row))
                {
                    row = new PlayerDpsRowViewModel { Uid = p.Uid };
                    _rowByUid[p.Uid] = row;
                }
                row.Update(p, i + 1, _catalog, ActiveMetric, topValue);
                orderedRows.Add(row);
            }

            // 清理已经不在快照里的玩家行，防止内存与集合无限增长
            var alive = orderedRows.Select(r => r.Uid).ToHashSet(StringComparer.Ordinal);
            foreach (string uid in _rowByUid.Keys.Where(k => !alive.Contains(k)).ToList())
                _rowByUid.Remove(uid);
            SyncCollection(Rows, orderedRows, orderedRows.Count);

            IsEmpty = ordered.Count == 0;
            UpdateTeamSummary(snapshot);
        }

        private static long GetMetricTotal(PlayerStatData p, RankingMetric metric) => metric switch
        {
            RankingMetric.DamageTaken => p.TotalTakenDamage,
            RankingMetric.Healing => p.TotalHealing,
            _ => p.TotalDamage
        };

        private void UpdateTeamSummary(DpsSnapshot? snapshot)
        {
            long total = 0;
            double rate = 0;
            string totalLabel;
            string rateLabel;
            switch (ActiveMetric)
            {
                case RankingMetric.DamageTaken:
                    totalLabel = "团队总承伤";
                    rateLabel = "团队承伤/秒";
                    if (snapshot != null)
                    {
                        total = snapshot.TeamTotalTakenDamage;
                        rate = snapshot.TeamRealtimeTakenDps;
                    }
                    break;
                case RankingMetric.Healing:
                    totalLabel = "团队总治疗";
                    rateLabel = "团队治疗/秒";
                    if (snapshot != null)
                    {
                        total = snapshot.TeamTotalHealing;
                        rate = snapshot.TeamRealtimeHps;
                    }
                    break;
                default:
                    totalLabel = "团队总伤";
                    rateLabel = "团队秒伤";
                    if (snapshot != null)
                    {
                        total = snapshot.TeamTotalDamage;
                        rate = snapshot.TeamRealtimeDps;
                    }
                    break;
            }
            TeamSummaryText = $"{totalLabel} {RankFormatter.FormatNumber(total)} · {rateLabel} {RankFormatter.FormatNumber(rate)}";
        }

        /// <summary>原地同步集合顺序（Move/Insert/Remove），不触发整表 Reset。</summary>
        private static void SyncCollection(ObservableCollection<PlayerDpsRowViewModel> target, List<PlayerDpsRowViewModel> orderedRows, int take)
        {
            var wanted = orderedRows.Take(take).ToList();
            var wantedSet = new HashSet<PlayerDpsRowViewModel>(wanted);

            for (int i = target.Count - 1; i >= 0; i--)
            {
                if (!wantedSet.Contains(target[i])) target.RemoveAt(i);
            }

            for (int i = 0; i < wanted.Count; i++)
            {
                var row = wanted[i];
                int index = target.IndexOf(row);
                if (index < 0) target.Insert(Math.Min(i, target.Count), row);
                else if (index != i) target.Move(index, i);
            }
        }

        [RelayCommand]
        private void OpenDetail(PlayerDpsRowViewModel? row)
        {
            if (row == null) return;
            _windowService.ShowPlayerDetailWindow(row.Source);
        }

        public void Dispose() => _engine.StatsUpdated -= OnStatsUpdated;
    }
}