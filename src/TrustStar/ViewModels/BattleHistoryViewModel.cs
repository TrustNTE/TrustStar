using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels
{
    /// <summary>
    /// 战斗历史窗口 ViewModel：左侧历史记录列表（新到旧，最多 5 份），
    /// 右侧查看选中记录的场地 ID、Boss 名与完整玩家数据（DPS/承伤/治疗/阵亡四口径，点击玩家打开详细窗口）。
    /// </summary>
    public sealed partial class BattleHistoryViewModel : ObservableObject, IDisposable
    {
        private readonly IBattleHistoryService _history;
        private readonly ICatalogService _catalog;
        private readonly IConfigService _config;
        private readonly IWindowService _windowService;
        private bool _disposed;
        private bool _useChineseDamageUnits;

        public ObservableCollection<BattleHistoryRecordViewModel> Records { get; } = new();
        public ObservableCollection<PlayerDpsRowViewModel> Rows { get; } = new();

        [ObservableProperty] private BattleHistoryRecordViewModel? _selectedRecord;
        [ObservableProperty] private bool _isEmpty = true;
        [ObservableProperty] private string _emptyText = "暂无历史记录";
        [ObservableProperty] private string _recordHeaderText = "暂无历史记录";
        [ObservableProperty] private string _recordMetaText = "打桩结束、刷新或换场景时自动保存，默认保留最近 5 份";
        [ObservableProperty] private string _teamSummaryText = string.Empty;
        [ObservableProperty] private string _historyHintText = string.Empty;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsDpsTab))]
        [NotifyPropertyChangedFor(nameof(IsDamageTakenTab))]
        [NotifyPropertyChangedFor(nameof(IsHealingTab))]
        [NotifyPropertyChangedFor(nameof(IsDeathsTab))]
        [NotifyPropertyChangedFor(nameof(MetricTotalHeader))]
        [NotifyPropertyChangedFor(nameof(MetricRateHeader))]
        private RankingMetric _activeMetric = RankingMetric.Dps;

        public bool IsDpsTab => ActiveMetric == RankingMetric.Dps;
        public bool IsDamageTakenTab => ActiveMetric == RankingMetric.DamageTaken;
        public bool IsHealingTab => ActiveMetric == RankingMetric.Healing;
        public bool IsDeathsTab => ActiveMetric == RankingMetric.Deaths;

        public string MetricTotalHeader => ActiveMetric switch
        {
            RankingMetric.DamageTaken => "总承伤",
            RankingMetric.Healing => "团队治疗",
            RankingMetric.Deaths => "阵亡次数",
            _ => "总伤害"
        };

        public string MetricRateHeader => ActiveMetric switch
        {
            RankingMetric.DamageTaken => "承伤/秒",
            RankingMetric.Healing => "团队治疗/秒",
            _ => "秒伤"
        };

        public BattleHistoryViewModel(
            IBattleHistoryService history,
            ICatalogService catalog,
            IConfigService config,
            IWindowService windowService)
        {
            _history = history;
            _catalog = catalog;
            _config = config;
            _useChineseDamageUnits = config.Current.UseChineseDamageUnits;
            _windowService = windowService;
            HistoryHintText = $"默认保留最近 {history.MaxRecords} 份，保存满后自动覆盖最旧一份";

            ReloadRecords();
            _history.HistoryChanged += OnHistoryChanged;
            _config.Changed += OnConfigChanged;
        }

        private void OnConfigChanged()
        {
            if (_disposed) return;
            bool useChineseUnits = _config.Current.UseChineseDamageUnits;
            if (_useChineseDamageUnits == useChineseUnits) return;
            _useChineseDamageUnits = useChineseUnits;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                RebuildRows();
                return;
            }
            if (dispatcher.CheckAccess()) RebuildRows();
            else dispatcher.BeginInvoke(RebuildRows);
        }

        private void OnHistoryChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) ReloadRecords();
            else dispatcher.BeginInvoke(ReloadRecords);
        }

        private void ReloadRecords()
        {
            if (_disposed) return;
            string? selectedId = SelectedRecord?.Id;
            bool wasNewestSelected = Records.Count == 0 || (Records.Count > 0 && ReferenceEquals(SelectedRecord, Records[0]));

            Records.Clear();
            foreach (var record in _history.Records)
                Records.Add(new BattleHistoryRecordViewModel(record));

            BattleHistoryRecordViewModel? next = null;
            if (!wasNewestSelected && selectedId != null)
                next = Records.FirstOrDefault(r => string.Equals(r.Id, selectedId, StringComparison.Ordinal));
            SelectedRecord = next ?? Records.FirstOrDefault();
        }

        partial void OnSelectedRecordChanged(BattleHistoryRecordViewModel? value)
        {
            UpdateRecordHeader();
            RebuildRows();
        }

        partial void OnActiveMetricChanged(RankingMetric value)
        {
            RebuildRows();
        }

        [RelayCommand]
        private void SwitchMetric(string? metricName)
        {
            if (Enum.TryParse<RankingMetric>(metricName, ignoreCase: true, out var metric))
                ActiveMetric = metric;
        }

        /// <summary>重新读取本地历史记录文件并刷新列表（保留当前选中记录，若已不存在则回到最新一份）。</summary>
        [RelayCommand]
        private void Refresh()
        {
            if (_disposed) return;
            HistoryHintText = $"默认保留最近 {_history.MaxRecords} 份，保存满后自动覆盖最旧一份";
            _history.Reload();
        }

        [RelayCommand]
        private void OpenDetail(PlayerDpsRowViewModel? row)
        {
            if (row == null) return;
            _windowService.ShowPlayerDetailWindow(row.Source, ActiveMetric, row.Rank);
        }

        private void UpdateRecordHeader()
        {
            var selected = SelectedRecord;
            if (selected == null)
            {
                RecordHeaderText = "暂无历史记录";
                RecordMetaText = "打桩结束、刷新或换场景时自动保存，默认保留最近 5 份";
                TeamSummaryText = string.Empty;
                EmptyText = "暂无历史记录";
                return;
            }

            RecordHeaderText = selected.HeaderTitle;
            RecordMetaText = $"{selected.BossText} · {selected.ModeText} · 战斗时长 {selected.DurationText} · {selected.SavedAtText} 保存";
            EmptyText = "该记录没有可显示的玩家数据";
        }

        private void RebuildRows()
        {
            Rows.Clear();
            var selected = SelectedRecord;
            if (selected?.Record.Snapshot == null)
            {
                IsEmpty = true;
                TeamSummaryText = string.Empty;
                return;
            }

            var snapshot = selected.Record.Snapshot;
            IEnumerable<PlayerStatData> source = snapshot.Players;
            if (_config.Current.SelfOnlyMode)
                source = source.Where(p => p.IsCurrentPlayer);

            IEnumerable<PlayerStatData> filtered = ActiveMetric switch
            {
                RankingMetric.DamageTaken => source.Where(p => p.TotalTakenDamage > 0),
                RankingMetric.Healing => source.Where(p => p.TeamHealing > 0),
                RankingMetric.Deaths => source.Where(p => p.DeathCount > 0),
                _ => source.Where(p => p.TotalDamage > 0 || p.TotalHealing > 0)
            };

            List<PlayerStatData> ordered = ActiveMetric switch
            {
                RankingMetric.DamageTaken => filtered.OrderByDescending(p => p.TotalTakenDamage).ThenByDescending(p => p.TotalDamage).ToList(),
                RankingMetric.Healing => filtered.OrderByDescending(p => p.TeamHealing).ThenByDescending(p => p.TotalHealing).ToList(),
                RankingMetric.Deaths => filtered.OrderByDescending(p => p.DeathCount).ThenByDescending(p => p.MaxHitBeforeDeath).ThenByDescending(p => p.TotalTakenDamage).ToList(),
                _ => filtered.OrderByDescending(p => p.TotalDamage).ThenByDescending(p => p.TotalHealing).ToList()
            };

            long topValue = ordered.Count > 0 ? GetMetricTotal(ordered[0], ActiveMetric) : 0;
            for (int i = 0; i < ordered.Count; i++)
            {
                var player = ordered[i];
                var row = new PlayerDpsRowViewModel { Uid = player.Uid };
                row.Update(player, i + 1, _catalog, ActiveMetric, topValue, _useChineseDamageUnits);
                Rows.Add(row);
            }

            IsEmpty = ordered.Count == 0;
            UpdateTeamSummary(snapshot);
        }

        private static long GetMetricTotal(PlayerStatData p, RankingMetric metric) => metric switch
        {
            RankingMetric.DamageTaken => p.TotalTakenDamage,
            RankingMetric.Healing => p.TeamHealing,
            RankingMetric.Deaths => p.DeathCount,
            _ => p.TotalDamage
        };

        private void UpdateTeamSummary(DpsSnapshot snapshot)
        {
            string durationText = RankFormatter.FormatDuration(TimeSpan.FromSeconds(Math.Max(0, snapshot.CombatDurationSeconds)));
            if (ActiveMetric == RankingMetric.Deaths)
            {
                TeamSummaryText = $"战斗时长 {durationText} · 团队阵亡 {snapshot.TeamTotalDeaths} 次 · 阵亡前最大伤害 {RankFormatter.FormatNumber(snapshot.TeamMaxHitBeforeDeath)}";
                return;
            }

            long total;
            double rate;
            string totalLabel;
            string rateLabel;
            switch (ActiveMetric)
            {
                case RankingMetric.DamageTaken:
                    totalLabel = "团队总承伤";
                    rateLabel = "团队承伤/秒";
                    total = snapshot.TeamTotalTakenDamage;
                    rate = snapshot.TeamRealtimeTakenDps;
                    break;
                case RankingMetric.Healing:
                    totalLabel = "团队总治疗";
                    rateLabel = "团队治疗/秒";
                    total = snapshot.TeamTotalHealing;
                    rate = snapshot.TeamRealtimeHps;
                    break;
                default:
                    totalLabel = "团队总伤";
                    rateLabel = "团队秒伤";
                    total = snapshot.TeamTotalDamage;
                    rate = snapshot.TeamRealtimeDps;
                    break;
            }
            TeamSummaryText = $"战斗时长 {durationText} · {totalLabel} {RankFormatter.FormatNumber(total)} · {rateLabel} {RankFormatter.FormatNumber(rate)}";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _history.HistoryChanged -= OnHistoryChanged;
            _config.Changed -= OnConfigChanged;
        }
    }
}
