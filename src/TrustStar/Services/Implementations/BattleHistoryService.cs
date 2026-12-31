using System.IO;
using TrustStar.Models;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 战斗历史服务：订阅 DPS 统计快照，按纪元切换/打桩完成自动归档，
    /// 归档时记录场地 ID（玩家状态场景表 ID）、Boss 名（副本方案）与完整玩家数据快照。
    /// </summary>
    public sealed class BattleHistoryService : IBattleHistoryService, IDisposable
    {
        private readonly IDpsEngine _engine;
        private readonly IPlayerStateService _playerState;
        private readonly ISceneCatalogService _sceneCatalog;
        private readonly IDungeonMonitorService _dungeonMonitor;
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly BattleHistoryStore _store;
        private readonly BattleHistoryTracker _tracker = new();
        private readonly object _gate = new();
        private IReadOnlyList<BattleHistoryRecord> _records;

        public event Action? HistoryChanged;

        public BattleHistoryService(
            IDpsEngine engine,
            IPlayerStateService playerState,
            ISceneCatalogService sceneCatalog,
            IDungeonMonitorService dungeonMonitor,
            IConfigService config,
            ILogService log)
        {
            _engine = engine;
            _playerState = playerState;
            _sceneCatalog = sceneCatalog;
            _dungeonMonitor = dungeonMonitor;
            _config = config;
            _log = log;
            _store = new BattleHistoryStore(GetDefaultStoragePath(), log);
            _records = _store.Load(MaxRecords);
            _engine.StatsUpdated += OnStatsUpdated;
        }

        public IReadOnlyList<BattleHistoryRecord> Records
        {
            get
            {
                lock (_gate) return _records;
            }
        }

        public int MaxRecords => Math.Clamp(
            _config.Current.BattleHistoryMaxCount <= 0 ? AppConfig.DefaultBattleHistoryMaxCount : _config.Current.BattleHistoryMaxCount,
            1, 50);

        private static string GetDefaultStoragePath() =>
            Path.Combine(AppContext.BaseDirectory, "battle_history.json");

        public void Reload()
        {
            IReadOnlyList<BattleHistoryRecord> latest;
            lock (_gate)
            {
                latest = _store.Load(MaxRecords);
                _records = latest;
            }

            _log.LogInfo($"[战斗历史] 已刷新：读取 {latest.Count} 份");
            try { HistoryChanged?.Invoke(); }
            catch (Exception ex) { _log.LogDebug($"[战斗历史] HistoryChanged 订阅方异常：{ex.Message}"); }
        }

        private void OnStatsUpdated(DpsSnapshot snapshot)
        {
            try
            {
                List<DpsSnapshot>? toArchive = null;
                lock (_gate)
                {
                    var archived = _tracker.Push(snapshot);
                    if (archived.Count > 0)
                        toArchive = new List<DpsSnapshot>(archived);
                }

                if (toArchive == null) return;
                foreach (var item in toArchive)
                    ArchiveSnapshot(item);
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[战斗历史] 处理统计快照失败：{ex.Message}");
            }
        }

        private void ArchiveSnapshot(DpsSnapshot snapshot)
        {
            if (!BattleHistoryTracker.HasCombatData(snapshot)) return;

            var state = _playerState.Current;
            var location = BattleHistoryLocationResolver.Resolve(
                state.SceneId,
                state.SceneName,
                state.RawSceneName,
                _dungeonMonitor.AvailableProfiles,
                _sceneCatalog);

            var record = new BattleHistoryRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                SavedAt = DateTime.Now,
                SceneId = location.SceneId,
                SceneName = location.SceneName,
                DungeonName = location.DungeonName,
                BossName = location.BossName,
                Snapshot = snapshot
            };

            IReadOnlyList<BattleHistoryRecord> latest;
            lock (_gate)
            {
                latest = _store.Add(_records, record, MaxRecords);
                _records = latest;
            }

            _log.LogInfo(
                $"[战斗历史] 已保存：场地ID {record.SceneId}（{record.DungeonName}） Boss={record.BossName} " +
                $"玩家 {snapshot.Players.Count} 时长 {snapshot.CombatDurationSeconds}s，当前 {latest.Count}/{MaxRecords} 份");

            try { HistoryChanged?.Invoke(); }
            catch (Exception ex) { _log.LogDebug($"[战斗历史] HistoryChanged 订阅方异常：{ex.Message}"); }
        }

        public void Dispose() => _engine.StatsUpdated -= OnStatsUpdated;
    }
}
