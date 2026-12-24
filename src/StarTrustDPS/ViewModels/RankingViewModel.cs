using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Helpers;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    /// <summary>
    /// 伤害排行页 ViewModel：按总伤害排序；500ms 节流 + 按 UID 复用行对象并原地更新，
    /// 避免 100+ 玩家时每 250ms 清空重建集合导致 UI 线程卡顿与滚动跳动。
    /// </summary>
    public partial class RankingViewModel : ObservableObject, IDisposable
    {
        private const int RefreshIntervalMs = 500;
        private const int DashboardTopCount = 12;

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

        /// <summary>实时统计页卡片只展示前 N 名，避免 Dashboard 的非虚拟化 ItemsControl 渲染 100+ 行。</summary>
        public ObservableCollection<PlayerDpsRowViewModel> TopRows { get; } = new();

        [ObservableProperty] private string _summaryText = "暂无数据";
        [ObservableProperty] private string _currentPlayerUidText = "未识别";
        [ObservableProperty] private bool _isEmpty = true;

        public RankingViewModel(IDpsEngine engine, IConfigService config, ICatalogService catalog, IWindowService windowService)
        {
            _engine = engine;
            _config = config;
            _catalog = catalog;
            _windowService = windowService;
            _engine.StatsUpdated += OnStatsUpdated;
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
                if (_isRefreshing) return;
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
                SummaryText = "暂无数据";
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

        /// <summary>排行弹窗打开/关闭时切换完整列表刷新；关闭后只刷新 Dashboard 需要的 TopRows。</summary>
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
                // 窗口关闭后释放非 Top 行对象，主窗口不承担 100+ 玩家行的持续属性通知
                var keep = TopRows.Select(r => r.Uid).ToHashSet(StringComparer.Ordinal);
                foreach (string uid in _rowByUid.Keys.Where(k => !keep.Contains(k)).ToList())
                    _rowByUid.Remove(uid);
            });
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
            CurrentPlayerUidText = string.IsNullOrEmpty(snapshot.CurrentPlayerUid) ? "未识别" : snapshot.CurrentPlayerUid!;

            IEnumerable<PlayerStatData> source = snapshot.Players;
            if (_config.Current.SelfOnlyMode && !string.IsNullOrEmpty(snapshot.CurrentPlayerUid))
                source = source.Where(p => p.IsCurrentPlayer);
            else if (_config.Current.SelfOnlyMode && string.IsNullOrEmpty(snapshot.CurrentPlayerUid))
                source = Enumerable.Empty<PlayerStatData>();

            var ordered = source.OrderByDescending(p => p.TotalDamage).ThenByDescending(p => p.TotalHealing).ToList();
            int visibleLimit = _isWindowActive ? ordered.Count : Math.Min(DashboardTopCount, ordered.Count);
            int visibleCount = Math.Min(visibleLimit, ordered.Count);

            var orderedRows = new List<PlayerDpsRowViewModel>(visibleCount);
            long topDamage = ordered.Count > 0 ? ordered[0].TotalDamage : 0;
            for (int i = 0; i < visibleCount; i++)
            {
                var p = ordered[i];
                if (!_rowByUid.TryGetValue(p.Uid, out var row))
                {
                    row = new PlayerDpsRowViewModel { Uid = p.Uid };
                    _rowByUid[p.Uid] = row;
                }
                row.Update(p, i + 1, _catalog, topDamage);
                orderedRows.Add(row);
            }

            if (_isWindowActive)
            {
                // 清理已经不在快照里的玩家行，防止内存与集合无限增长
                var alive = orderedRows.Select(r => r.Uid).ToHashSet(StringComparer.Ordinal);
                foreach (string uid in _rowByUid.Keys.Where(k => !alive.Contains(k)).ToList())
                    _rowByUid.Remove(uid);
                SyncCollection(Rows, orderedRows, orderedRows.Count);
            }

            SyncCollection(TopRows, orderedRows, Math.Min(DashboardTopCount, orderedRows.Count));

            IsEmpty = ordered.Count == 0;
            SummaryText = ordered.Count == 0
                ? "暂无数据"
                : $"共 {ordered.Count} 名玩家 · 团队伤害 {RankFormatter.FormatNumber(snapshot.TeamTotalDamage)} · 战斗时长 {RankFormatter.FormatDuration(TimeSpan.FromSeconds(snapshot.CombatDurationSeconds))}";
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