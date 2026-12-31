using TrustStar.Models;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 玩家当前状态聚合：订阅抓包层的自身坐标（0x2e attr 52/53）、场景属性（attr 340~343）
    /// 与传送通知（0x05 TeleportNotice 的 SceneId，用于场景属性缺失时兜底回填当前场景基础 ID），
    /// 用场景目录把场景 ID/场景名解析成大世界地图或副本名称，并维护分线与世界坐标快照。
    /// 大世界坐标属于调试细节，按节流频率写入 DEBUG，不进入 INFO，避免移动时刷屏并遵守日志分级规范。
    /// </summary>
    public sealed class PlayerStateService : IPlayerStateService, IDisposable
    {
        // 大世界日志节流：移动超过 1 米且间隔满 5 秒写一条；原地不动时每 30 秒补一条心跳
        private const long OverworldMoveLogIntervalMs = 5000;
        private const long OverworldIdleLogIntervalMs = 30000;
        private const float OverworldMoveLogDistance = 1.0f;

        private readonly IDpsEngine _engine;
        private readonly ISceneCatalogService _catalog;
        private readonly ILogService _log;
        private readonly object _gate = new();

        private PlayerStateSnapshot _current = new() { UpdatedAt = DateTimeOffset.Now };

        // 自身场景属性累计（服务端按增量下发，一次可能只带其中一个字段）
        private string? _rawSceneName;
        private int _sceneBasicId;
        private long _sceneUuid;
        private int _channel;
        private bool _hasRawSceneName;
        private bool _hasChannel;

        // 大世界日志节流状态
        private long _lastLogAtMs;
        private string _lastLogLocation = string.Empty;
        private float _lastLogX;
        private float _lastLogZ;

        public PlayerStateService(IDpsEngine engine, ISceneCatalogService catalog, ILogService log)
        {
            _engine = engine;
            _catalog = catalog;
            _log = log;

            SelfAttributesSnapshot initialAttributes = _engine.CurrentSelfAttributes;
            if (initialAttributes != null)
            {
                PlayerRideState initialRide = PlayerRideState.FromAttributes(initialAttributes.Values);
                if (initialRide.IsRiding) _current = _current with { Ride = initialRide };
            }

            _engine.SelfPoseUpdated += OnSelfPoseUpdated;
            _engine.SelfSceneUpdated += OnSelfSceneUpdated;
            _engine.SelfAttributesUpdated += OnSelfAttributesUpdated;
            _engine.SceneContextReset += OnSceneContextReset;
            _engine.TeleportNoticeReceived += OnTeleportNotice;
        }

        public PlayerStateSnapshot Current => _current;

        public event Action<PlayerStateSnapshot>? StateChanged;

        public PlayerStateSnapshot GetCurrent() => _current;

        public string FormatLogLine(PlayerStateSnapshot state) => state.FormatLogLine();

        public string FormatSummary(PlayerStateSnapshot state) => state.FormatSummary();

        private void OnSceneContextReset()
        {
            PlayerStateSnapshot snapshot;
            lock (_gate)
            {
                ClearSceneLocked();
                snapshot = _current with
                {
                    PlayerUid = ReadPlayerUid(),
                    SceneId = 0,
                    SceneName = "未知场景",
                    RawSceneName = null,
                    Channel = 0,
                    SceneUuid = 0,
                    Category = SceneCategory.Unknown,
                    HasSceneInfo = false,
                    HasPosition = false,
                    HasForward = false,
                    Ride = PlayerRideState.Walking,
                    UpdatedAt = DateTimeOffset.Now
                };
                _current = snapshot;
            }
            RaiseStateChanged(snapshot);
        }

        /// <summary>
        /// 自身属性增量/全量更新：只解析骑乘相关属性（11 / 600 / 603 / 604 / 605），
        /// 仅在步行/骑乘状态变化时更新快照，避免高频属性刷新触发无意义的状态通知。
        /// </summary>
        private void OnSelfAttributesUpdated(SelfAttributesSnapshot attributes)
        {
            if (attributes == null) return;
            PlayerRideState ride = PlayerRideState.FromAttributes(attributes.Values);
            PlayerStateSnapshot snapshot;
            lock (_gate)
            {
                if (_current.Ride == ride) return;
                snapshot = _current with
                {
                    Ride = ride,
                    UpdatedAt = DateTimeOffset.Now
                };
                _current = snapshot;
            }

            _log.LogDebug($"[玩家状态] 骑乘状态变化：{ride.DisplayText}");
            RaiseStateChanged(snapshot);
        }

        private void OnSelfSceneUpdated(SelfSceneInfo info)
        {
            PlayerStateSnapshot snapshot;
            lock (_gate)
            {
                if (info.HasSceneName && !string.IsNullOrWhiteSpace(info.RawSceneName))
                {
                    _rawSceneName = info.RawSceneName!.Trim();
                    _hasRawSceneName = true;
                }
                if (info.HasSceneBasicId && info.SceneBasicId > 0) _sceneBasicId = info.SceneBasicId;
                if (info.HasSceneUuid && info.SceneUuid != 0) _sceneUuid = info.SceneUuid;
                if (info.HasChannel && info.Channel >= 0)
                {
                    _channel = info.Channel;
                    _hasChannel = true;
                }

                snapshot = BuildSnapshotLocked(resetLogThrottle: true);
            }

            if (snapshot.HasSceneInfo)
            {
                _log.LogDebug($"[玩家状态] 场景信息：{snapshot.CategoryText} · {snapshot.DisplayLocation}");
                _log.LogDebug($"[玩家状态] 场景信息详情：{snapshot.FormatSummary()}");
            }

            RaiseStateChanged(snapshot);

            // 场景属性到达时若已有坐标，立即输出一条大世界日志
            TryLogOverworld(snapshot, force: true);
        }

        /// <summary>
        /// 传送通知兜底：0x03 SyncSceneInfo 暂时收不到可识别的 340~343 场景属性时，
        /// 0x05 TeleportNotice 的 SceneId 仍会随传送/副本切换下发，用它更新场景基础 ID 并从场景目录解析场景名/类别。
        /// 传送通知里的坐标不是玩家实际落点（与 0x2E attr 52 不一致），这里只用 SceneId，不动坐标。
        /// </summary>
        private void OnTeleportNotice(TeleportNoticeEvent evt)
        {
            if (evt.SceneId <= 0) return;
            PlayerStateSnapshot snapshot;
            lock (_gate)
            {
                if (_sceneBasicId == evt.SceneId) return;
                // 场景身份已变化：旧场景名/实例 UUID/分线作废，场景名交给场景目录按新 ID 解析
                _rawSceneName = null;
                _hasRawSceneName = false;
                _sceneUuid = 0;
                _channel = 0;
                _hasChannel = false;
                _sceneBasicId = evt.SceneId;
                snapshot = BuildSnapshotLocked(resetLogThrottle: true);
            }

            if (snapshot.HasSceneInfo)
            {
                _log.LogDebug($"[玩家状态] 场景信息（传送通知）：{snapshot.CategoryText} · {snapshot.DisplayLocation}（场景ID {snapshot.SceneId}）");
            }

            RaiseStateChanged(snapshot);
            TryLogOverworld(snapshot, force: true);
        }

        private void OnSelfPoseUpdated(SelfWorldPose pose)
        {
            PlayerStateSnapshot snapshot;
            lock (_gate)
            {
                snapshot = _current with
                {
                    PlayerUid = ReadPlayerUid(),
                    HasPosition = true,
                    X = pose.X,
                    Y = pose.Y,
                    Z = pose.Z,
                    HasForward = pose.HasForward,
                    ForwardX = pose.ForwardX,
                    ForwardY = pose.ForwardY,
                    ForwardZ = pose.ForwardZ,
                    UpdatedAt = DateTimeOffset.Now
                };
                _current = snapshot;
            }

            RaiseStateChanged(snapshot);
            TryLogOverworld(snapshot, force: false);
        }

        /// <summary>按累计的场景属性与当前坐标/UID 生成新快照；必须在 _gate 内调用。</summary>
        private PlayerStateSnapshot BuildSnapshotLocked(bool resetLogThrottle)
        {
            var entry = _sceneBasicId > 0 ? _catalog.FindById(_sceneBasicId) : null;
            if (entry == null && _hasRawSceneName && !string.IsNullOrWhiteSpace(_rawSceneName))
                entry = _catalog.FindByName(_rawSceneName!);

            int sceneId = _sceneBasicId > 0 ? _sceneBasicId : (entry?.Id ?? 0);
            string sceneName;
            SceneCategory category;
            if (entry != null)
            {
                sceneName = entry.Name;
                category = entry.Category;
            }
            else if (_hasRawSceneName && !string.IsNullOrWhiteSpace(_rawSceneName))
            {
                sceneName = _rawSceneName!;
                category = SceneCategory.Unknown;
            }
            else if (_sceneBasicId > 0)
            {
                sceneName = $"场景{_sceneBasicId}";
                category = SceneCategory.Unknown;
            }
            else
            {
                sceneName = "未知场景";
                category = SceneCategory.Unknown;
            }

            bool hasSceneInfo = _hasRawSceneName || _sceneBasicId > 0 || _sceneUuid != 0;
            int channel = _hasChannel ? _channel : 0;
            if (channel <= 0 && _hasRawSceneName)
                channel = PlayerStateSnapshot.TryParseChannelSuffix(_rawSceneName);

            var previous = _current;
            // 场景身份变化时（例如同一条连接里直接切到另一个副本）旧坐标立即作废，避免新场景名配旧坐标写日志
            string oldKey = previous.HasSceneInfo
                ? $"{previous.SceneId}|{previous.SceneName}|{previous.SceneUuid}"
                : string.Empty;
            string newKey = $"{sceneId}|{sceneName}|{_sceneUuid}";
            bool changedScene = previous.HasSceneInfo && !string.Equals(oldKey, newKey, StringComparison.Ordinal);

            var snapshot = previous with
            {
                PlayerUid = ReadPlayerUid(),
                SceneId = sceneId,
                SceneName = sceneName,
                RawSceneName = _rawSceneName,
                Channel = channel,
                SceneUuid = _sceneUuid,
                Category = category,
                HasSceneInfo = hasSceneInfo,
                HasPosition = changedScene ? false : previous.HasPosition,
                HasForward = changedScene ? false : previous.HasForward,
                UpdatedAt = DateTimeOffset.Now
            };
            _current = snapshot;

            if (resetLogThrottle)
            {
                _lastLogAtMs = 0;
                _lastLogLocation = string.Empty;
            }
            return snapshot;
        }

        /// <summary>只在大世界且坐标已知时写日志；换场景立即写，移动中按间隔节流，静止定期补心跳。</summary>
        private void TryLogOverworld(PlayerStateSnapshot snapshot, bool force)
        {
            if (!snapshot.IsOverworld || !snapshot.HasPosition || !snapshot.HasSceneInfo) return;

            string location = snapshot.DisplayLocation;
            long now = Environment.TickCount64;
            bool shouldLog;
            lock (_gate)
            {
                bool locationChanged = !string.Equals(_lastLogLocation, location, StringComparison.Ordinal);
                float dx = snapshot.X - _lastLogX;
                float dz = snapshot.Z - _lastLogZ;
                float moved = MathF.Sqrt(dx * dx + dz * dz);
                long elapsed = now - _lastLogAtMs;

                shouldLog = force
                            || locationChanged
                            || (elapsed >= OverworldMoveLogIntervalMs && moved >= OverworldMoveLogDistance)
                            || elapsed >= OverworldIdleLogIntervalMs;
                if (shouldLog)
                {
                    _lastLogAtMs = now;
                    _lastLogLocation = location;
                    _lastLogX = snapshot.X;
                    _lastLogZ = snapshot.Z;
                }
            }

            if (shouldLog)
                _log.LogDebug($"[玩家状态] {snapshot.FormatLogLine()}");
        }

        private void ClearSceneLocked()
        {
            _rawSceneName = null;
            _sceneBasicId = 0;
            _sceneUuid = 0;
            _channel = 0;
            _hasRawSceneName = false;
            _hasChannel = false;
            _lastLogAtMs = 0;
            _lastLogLocation = string.Empty;
        }

        private long ReadPlayerUid()
        {
            return long.TryParse(_engine.CurrentPlayerUid, out long uid) ? uid : 0;
        }

        private void RaiseStateChanged(PlayerStateSnapshot snapshot)
        {
            try { StateChanged?.Invoke(snapshot); }
            catch (Exception ex) { _log.LogDebug($"[玩家状态] StateChanged 订阅方异常：{ex.Message}"); }
        }

        public void Dispose()
        {
            _engine.SelfPoseUpdated -= OnSelfPoseUpdated;
            _engine.SelfSceneUpdated -= OnSelfSceneUpdated;
            _engine.SelfAttributesUpdated -= OnSelfAttributesUpdated;
            _engine.SceneContextReset -= OnSceneContextReset;
            _engine.TeleportNoticeReceived -= OnTeleportNotice;
        }
    }
}