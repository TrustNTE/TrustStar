using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    /// <summary>
    /// Buff 监控页 ViewModel：重点清单（意志/限制 Buff）+ 抓包实时生效 Buff + 最近事件。
    /// 数据全部来自 DpsStatistics 的 250ms 快照，与伤害排行使用同一套刷新链路。
    /// </summary>
    public partial class BuffMonitorViewModel : ObservableObject, IDisposable
    {
        private const int MaxEventRows = 30;

        private readonly IDpsEngine _engine;
        private readonly ICatalogService _catalog;
        private readonly List<BuffWatchRowViewModel> _allWatchRows = new();
        private DpsSnapshot? _lastSnapshot;

        public ObservableCollection<BuffWatchRowViewModel> LimitWatchRows { get; } = new();
        public ObservableCollection<BuffWatchRowViewModel> WillWatchRows { get; } = new();
        public ObservableCollection<ActiveBuffRowViewModel> ActiveRows { get; } = new();
        public ObservableCollection<BuffEventRowViewModel> EventRows { get; } = new();

        [ObservableProperty] private string _searchText = string.Empty;
        [ObservableProperty] private bool _onlyWatch;

        [ObservableProperty] private string _summaryText = "尚未收到抓包数据";
        [ObservableProperty] private string _watchSummaryText = "重点生效 0 / 0";
        [ObservableProperty] private string _activeSummaryText = "生效中 0 条";
        [ObservableProperty] private string _eventSummaryText = "最近事件 0 条";
        [ObservableProperty] private string _liveEmptyText = "开始抓包后，玩家获得/移除 Buff 会实时显示在这里。";
        [ObservableProperty] private bool _isLiveEmpty = true;
        [ObservableProperty] private bool _hasEvents;
        [ObservableProperty] private bool _hasVisibleWatch = true;

        public BuffMonitorViewModel(IDpsEngine engine, ICatalogService catalog)
        {
            _engine = engine;
            _catalog = catalog;
            _engine.StatsUpdated += OnStatsUpdated;

            foreach (var info in _catalog.GetWatchBuffs())
            {
                var row = BuffWatchRowViewModel.From(info);
                _allWatchRows.Add(row);
                if (row.Category == "限制") LimitWatchRows.Add(row);
                else WillWatchRows.Add(row);
            }
            WatchSummaryText = $"重点生效 0 / {_allWatchRows.Count}";
        }

        private void OnStatsUpdated(DpsSnapshot snapshot)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) Apply(snapshot);
            else dispatcher.BeginInvoke(() => Apply(snapshot));
        }

        partial void OnSearchTextChanged(string value) => RefreshFilteredViews();
        partial void OnOnlyWatchChanged(bool value) => RefreshFilteredViews();

        private void Apply(DpsSnapshot snapshot)
        {
            _lastSnapshot = snapshot;
            foreach (var row in _allWatchRows) row.Update(snapshot.ActiveBuffs);
            RebuildWatchView();
            RebuildLiveRows(snapshot);

            int watchActive = snapshot.ActiveBuffs.Count(b => b.IsWatch);
            int players = snapshot.ActiveBuffs.Select(b => b.Uid).Distinct().Count();
            SummaryText = snapshot.ActiveBuffs.Count == 0 && snapshot.BuffEvents.Count == 0 && !snapshot.IsCapturing
                ? "尚未收到抓包数据"
                : $"生效中 {snapshot.ActiveBuffs.Count} 条 · 涉及 {players} 名玩家 · 重点生效 {watchActive} 条 · 最近事件 {snapshot.BuffEvents.Count} 条";
            WatchSummaryText = $"重点生效 {watchActive} / {_allWatchRows.Count}";
        }

        private void RefreshFilteredViews()
        {
            RebuildWatchView();
            if (_lastSnapshot != null) RebuildLiveRows(_lastSnapshot);
        }

        private void RebuildWatchView()
        {
            string keyword = SearchText.Trim();
            var limit = _allWatchRows.Where(r => r.Category == "限制" && r.Matches(keyword)).ToList();
            var will = _allWatchRows.Where(r => r.Category != "限制" && r.Matches(keyword)).ToList();

            LimitWatchRows.Clear();
            foreach (var row in limit) LimitWatchRows.Add(row);
            WillWatchRows.Clear();
            foreach (var row in will) WillWatchRows.Add(row);
            HasVisibleWatch = limit.Count > 0 || will.Count > 0;
        }

        private void RebuildLiveRows(DpsSnapshot snapshot)
        {
            string keyword = SearchText.Trim();
            IEnumerable<ActiveBuffData> active = snapshot.ActiveBuffs;
            if (OnlyWatch) active = active.Where(b => b.IsWatch);
            if (keyword.Length > 0) active = active.Where(b => MatchesActive(b, keyword));

            ActiveRows.Clear();
            foreach (var buff in active)
                ActiveRows.Add(ActiveBuffRowViewModel.From(buff, _catalog.GetProfessionIcon(buff.ProfessionId)));

            IEnumerable<BuffEventData> events = snapshot.BuffEvents;
            if (OnlyWatch) events = events.Where(e => e.IsWatch);
            if (keyword.Length > 0) events = events.Where(e => MatchesEvent(e, keyword));

            EventRows.Clear();
            foreach (var e in events.Take(MaxEventRows))
                EventRows.Add(BuffEventRowViewModel.From(e));

            IsLiveEmpty = ActiveRows.Count == 0;
            LiveEmptyText = snapshot.ActiveBuffs.Count == 0
                ? "开始抓包后，玩家获得/移除 Buff 会实时显示在这里；重点清单里的 Buff 生效时也会在上方亮起。"
                : "当前筛选条件下没有生效中的 Buff。";
            ActiveSummaryText = $"生效中 {ActiveRows.Count} 条" + (OnlyWatch ? "（仅重点）" : string.Empty);
            HasEvents = EventRows.Count > 0;
            EventSummaryText = $"最近事件 {EventRows.Count} 条" + (OnlyWatch ? "（仅重点）" : string.Empty);
        }

        private static bool MatchesActive(ActiveBuffData b, string keyword)
            => b.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || b.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || b.PlayerName.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || b.Tags.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || b.BuffId.ToString().Contains(keyword, StringComparison.Ordinal);

        private static bool MatchesEvent(BuffEventData e, string keyword)
            => e.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || e.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || e.PlayerName.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || e.Action.Contains(keyword, StringComparison.OrdinalIgnoreCase)
            || e.BuffId.ToString().Contains(keyword, StringComparison.Ordinal);

        public void Dispose() => _engine.StatsUpdated -= OnStatsUpdated;
    }
}