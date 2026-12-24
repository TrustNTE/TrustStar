using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    /// <summary>
    /// 统计表页 ViewModel：默认显示前 20 名玩家，滚动/点击加载更多时按 20 名追加。
    /// 行对象按 UID 复用并原地刷新，99+ 玩家时不会因为每帧重建导致滚动位置丢失。
    /// </summary>
    public partial class PlayerStatsViewModel : ObservableObject, IDisposable
    {
        public const int BatchSize = 20;
        private const int RefreshIntervalMs = 500;

        private readonly IDpsEngine _engine;
        private readonly IConfigService _config;
        private readonly ICatalogService _catalog;
        private readonly IWindowService _windowService;

        private readonly Dictionary<string, PlayerStatsRowViewModel> _rowByUid = new();
        private List<PlayerStatsRowViewModel> _allOrderedRows = new();
        private int _loadedCount = BatchSize;
        private long _lastDispatchMs;

        public ObservableCollection<PlayerStatsRowViewModel> Rows { get; } = new();

        [ObservableProperty] private string _summaryText = "暂无玩家";
        [ObservableProperty] private string _loadStatusText = "暂无玩家数据";
        [ObservableProperty] private string _loadMoreText = "加载更多";
        [ObservableProperty] private bool _hasMore;
        [ObservableProperty] private bool _isTableEmpty = true;
        [ObservableProperty] private string _emptyText = "开始抓包后，玩家统计数据会实时显示在这里。";

        public PlayerStatsViewModel(IDpsEngine engine, IConfigService config, ICatalogService catalog, IWindowService windowService)
        {
            _engine = engine;
            _config = config;
            _catalog = catalog;
            _windowService = windowService;
            _engine.StatsUpdated += OnStatsUpdated;
        }

        private void OnStatsUpdated(DpsSnapshot snapshot)
        {
            long now = Environment.TickCount64;
            if (now - _lastDispatchMs < RefreshIntervalMs) return;
            _lastDispatchMs = now;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) Apply(snapshot);
            else dispatcher.BeginInvoke(() => Apply(snapshot));
        }

        private void Apply(DpsSnapshot snapshot)
        {
            IEnumerable<PlayerStatData> source = snapshot.Players;
            if (_config.Current.SelfOnlyMode)
            {
                source = string.IsNullOrEmpty(snapshot.CurrentPlayerUid)
                    ? Enumerable.Empty<PlayerStatData>()
                    : source.Where(p => p.IsCurrentPlayer);
            }

            var ordered = source
                .OrderByDescending(p => p.TotalDamage)
                .ThenByDescending(p => p.TotalHealing)
                .ToList();

            var orderedRows = new List<PlayerStatsRowViewModel>(ordered.Count);
            for (int i = 0; i < ordered.Count; i++)
            {
                var p = ordered[i];
                if (!_rowByUid.TryGetValue(p.Uid, out var row))
                {
                    row = new PlayerStatsRowViewModel { Uid = p.Uid };
                    _rowByUid[p.Uid] = row;
                }
                row.Update(p, i + 1, _catalog);
                orderedRows.Add(row);
            }

            var alive = orderedRows.Select(r => r.Uid).ToHashSet(StringComparer.Ordinal);
            foreach (string uid in _rowByUid.Keys.Where(k => !alive.Contains(k)).ToList())
                _rowByUid.Remove(uid);

            _allOrderedRows = orderedRows;
            if (_allOrderedRows.Count == 0) _loadedCount = BatchSize;

            SyncVisibleRows();
            UpdateStatus();
        }

        private void SyncVisibleRows()
        {
            int take = Math.Min(_loadedCount, _allOrderedRows.Count);
            var wanted = _allOrderedRows.Take(take).ToList();
            var wantedSet = new HashSet<PlayerStatsRowViewModel>(wanted);

            for (int i = Rows.Count - 1; i >= 0; i--)
            {
                if (!wantedSet.Contains(Rows[i])) Rows.RemoveAt(i);
            }

            for (int i = 0; i < wanted.Count; i++)
            {
                var row = wanted[i];
                int index = Rows.IndexOf(row);
                if (index < 0) Rows.Insert(Math.Min(i, Rows.Count), row);
                else if (index != i) Rows.Move(index, i);
            }
        }

        private void UpdateStatus()
        {
            int total = _allOrderedRows.Count;
            int shown = Rows.Count;
            HasMore = shown < total;
            IsTableEmpty = total == 0;
            SummaryText = total == 0 ? "暂无玩家" : $"共 {total} 名玩家";
            LoadStatusText = total == 0
                ? "暂无玩家数据"
                : $"已显示 {shown} / {total} 名 · 每批 {BatchSize} 名，向下滚动自动加载";
            LoadMoreText = HasMore
                ? $"加载更多（+{Math.Min(BatchSize, total - shown)}）"
                : "已全部显示";
        }

        [RelayCommand]
        private void OpenDetail(PlayerStatsRowViewModel? row)
        {
            if (row == null) return;
            _windowService.ShowPlayerDetailWindow(row.Source);
        }

        [RelayCommand]
        private void LoadMore()
        {
            if (_allOrderedRows.Count <= _loadedCount) return;
            _loadedCount = Math.Min(_allOrderedRows.Count, _loadedCount + BatchSize);
            SyncVisibleRows();
            UpdateStatus();
        }

        /// <summary>滚动到底部附近时由页面 code-behind 调用，自动追加下一批 20 名玩家。</summary>
        public void LoadMoreIfNeeded()
        {
            if (HasMore) LoadMore();
        }

        public void Dispose() => _engine.StatsUpdated -= OnStatsUpdated;
    }
}