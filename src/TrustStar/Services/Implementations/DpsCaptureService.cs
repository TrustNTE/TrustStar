using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using SharpPcap;
using SharpPcap.LibPcap;
using TrustStar.Services.Capture;
using TrustStar.Services.Interfaces;
using TrustStar.Services.Protocol;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 抓包 + TCP 流重组 + 协议解码 + 统计快照；负责把链路层报文还原为游戏协议流。
    /// </summary>
    public sealed class DpsCaptureService : IDpsEngine, ICaptureDeviceAutoMode, IDisposable
    {
        private readonly ILogService _log;
        private readonly IConfigService _config;
        private readonly DpsStatistics _stats;
        private readonly PacketProcessor _processor;

        private readonly object _captureLock = new();
        private LibPcapLiveDevice? _device;
        private System.Threading.Timer? _statsTimer;
        private System.Threading.Timer? _cleanupTimer;
        private volatile bool _isCapturing;
        private volatile int _dummySeconds = 180;
        private readonly object _autoResetLock = new();

        // 自动网卡识别：保留手动首选网卡，后台探测到其它网卡承载游戏流量时自动切换
        private volatile bool _autoSelectDevice;
        private CancellationTokenSource? _autoSelectCts;
        private long _autoSelectGeneration;
        private volatile string? _activeDeviceName;
        private volatile string? _activeDeviceDescription;
        private volatile string? _preferredDeviceName;
        private long _captureStartedAtMs;
        private long _lastGameSignalMs;

        // TCP 流重组状态（对照 main.js _data / tcp_next_seq / tcp_cache / current_server）
        private readonly object _tcpLock = new();
        private string _currentServer = string.Empty;
        private string _lastSceneServer = string.Empty;
        private long _tcpNextSeq = -1;
        private long _tcpLastTimeMs;
        private byte[] _stream = Array.Empty<byte>();
        private int _streamLength;
        private readonly Dictionary<long, byte[]> _tcpCache = new();

        // 新场景连接在识别前的分段重组：换场景/进出协会时新连接首帧可能是很大的 SyncContainerData，
        // 会被 TCP 拆成多个分段，先按连接缓存到完整帧再切换，避免首帧丢失。
        private const int MaxSceneCandidates = 16;
        private const int MaxSceneCandidateBuffer = 4 * 1024 * 1024;
        private readonly Dictionary<string, SceneCandidate> _sceneCandidates = new();
        private string _previousSceneServer = string.Empty;
        private long _sceneSwitchedAtMs;

        // 场景服 Notify 头的 serviceUuid 0x63335342；任意 TCP 分段里都能直接看到，不依赖首包格式
        private static readonly byte[] SceneServiceSignature = GameTrafficDetector.SceneServiceSignature;

        // 社交/聊天/队伍共用一条辅助连接：Notify 压缩帧头后面会出现对应 serviceUuid，单独重组
        private static readonly byte[][] AuxServiceSignatures = GameTrafficDetector.AuxServiceSignatures;
        private string _socialServer = string.Empty;
        private long _socialNextSeq = -1;
        private long _socialLastTimeMs;
        private byte[] _socialStream = Array.Empty<byte>();
        private int _socialStreamLength;
        private readonly Dictionary<long, byte[]> _socialCache = new();

        // IP 分片重组
        private readonly object _fragLock = new();
        private readonly Dictionary<string, IpFrag> _ipFrags = new();
        private long _lastFragPruneMs;
        private const int MaxTcpOutOfOrderEntries = 256;
        private const int MaxIpFragEntries = 256;

        
        public event Action<Models.DpsSnapshot>? StatsUpdated;
        public event Action? StateChanged;
        public event Action<byte[]>? SyncContainerDataReceived;
        public event Action<byte[]>? SyncContainerDirtyDataReceived;
        public event Action<Models.AdventureIndex.QuestAcceptedEvent>? QuestAccepted;
        public event Action<Models.AdventureIndex.QuestStepChangedEvent>? QuestStepChanged;
        public event Action<Models.AdventureIndex.QuestCompletedEvent>? QuestCompleted;
        public event Action<Models.TeleportNoticeEvent>? TeleportNoticeReceived;
        public event Action<Models.ShowMessageEvent>? ShowMessageReceived;
        public event Action<Models.BossDeadlySkillCdEvent>? BossDeadlySkillCdReceived;
        public event Action<Models.EnemyEntityAttrEvent>? EnemyEntityAttrsReceived;
        public event Action<Models.PlayerBuffEffectEvent>? PlayerBuffEffectReceived;
        public event Action<Models.EnemyDebuffAppliedEvent>? EnemyDebuffApplied;
        public event Action<Models.TeamRosterUpdatedEvent>? TeamRosterUpdated;
        public event Action<Models.SelfWorldPose>? SelfPoseUpdated;
        public event Action<Models.SelfSceneInfo>? SelfSceneUpdated;
        public event Action<Models.PlayerState.SelfAttributesSnapshot>? SelfAttributesUpdated;
        public event Action<Models.PlayerState.CharacterLoadoutSnapshot>? CharacterLoadoutUpdated;
        public event Action<Models.OtherPlayerObservedEvent>? OtherPlayerObserved;
        public event Action? SceneContextReset;
        public event Action<Models.TeamInfoUpdatedEvent>? TeamInfoUpdated;
        public event Action<Models.TeamMemberLeftEvent>? TeamMemberLeft;
        public event Action<Models.TeamActivityEvent>? TeamActivityUpdated;
        public event Action<Models.TeamVoteResultEvent>? TeamVoteResultReceived;
        public event Action<Models.DungeonFlowEvent>? DungeonFlowUpdated;
        public event Action? ActiveDeviceChanged;

        public bool IsCapturing => _isCapturing;
        public string? ActiveDeviceName => _activeDeviceName;
        public string? ActiveDeviceDescription => _activeDeviceDescription;
        public string? CurrentPlayerUid => _processor.CurrentUserUid != 0 ? _processor.CurrentUserUid.ToString() : null;

        public bool AutoSelectDevice
        {
            get => _autoSelectDevice;
            set
            {
                if (_autoSelectDevice == value) return;
                _autoSelectDevice = value;
                if (!_isCapturing) return;

                if (value)
                {
                    lock (_captureLock)
                    {
                        if (_isCapturing) StartAutoSelectWorkerLocked();
                    }
                    return;
                }

                lock (_captureLock)
                {
                    CancelAutoSelectWorkerLocked();
                }
                string? manualDevice = _preferredDeviceName ?? _config.Current.SelectedDeviceName;
                if (!string.IsNullOrWhiteSpace(manualDevice) &&
                    !string.Equals(manualDevice, _activeDeviceName, StringComparison.Ordinal))
                {
                    QueueRestoreManualDevice(manualDevice);
                }
            }
        }

        /// <summary>当前缓存的自身人物属性快照（个人面板打开时立刻回填；还没收到 0x03 时为空快照）。</summary>
        public Models.PlayerState.SelfAttributesSnapshot CurrentSelfAttributes => _processor.GetSelfAttributesSnapshot();

        /// <summary>当前缓存的角色配置快照（0x15：意志 / 技能栏 / 天赋 / 心相仪 / 映痕；还没收到时为空快照）。</summary>
        public Models.PlayerState.CharacterLoadoutSnapshot CurrentCharacterLoadout => _processor.GetCharacterLoadoutSnapshot();

        public IReadOnlyList<Models.PlayerState.NearbyEntitySnapshot> GetNearbyEntities() => _processor.GetNearbyEntities();

        public Models.PlayerState.SelfCombatSnapshot GetSelfCombatSnapshot() => _processor.GetSelfCombatSnapshot();

        public int DummyTimerSeconds
        {
            get => _dummySeconds;
            set
            {
                _dummySeconds = value;
                _stats.DummyTimerSeconds = value;
            }
        }

        public bool DummyTimerEnabled
        {
            get => _stats.DummyTimerEnabled;
            set => _stats.DummyTimerEnabled = value;
        }

        public DpsCaptureService(ILogService log, ICatalogService catalog, IConfigService config, IPlayerInfoCacheService playerCache)
        {
            _log = log;
            _config = config;
            _stats = new DpsStatistics(catalog, log, playerCache)
            {
                DummyTimerSeconds = config.Current.DummyTimerSeconds,
                DummyTimerEnabled = config.Current.DummyTimerEnabled
            };
            _dummySeconds = config.Current.DummyTimerSeconds;
            _autoSelectDevice = config.Current.AutoSelectCaptureDevice;
            _processor = new PacketProcessor(_stats, log);
            // 软弹弹问答等功能复用同一条抓包链路：处理器收到 0x08 / 0x2e 后原样转发
            _processor.SyncContainerDataReceived += payload => SyncContainerDataReceived?.Invoke(payload);
            _processor.SyncContainerDirtyDataReceived += payload => SyncContainerDirtyDataReceived?.Invoke(payload);
            _processor.QuestAccepted += evt => QuestAccepted?.Invoke(evt);
            _processor.QuestStepChanged += evt => QuestStepChanged?.Invoke(evt);
            _processor.QuestCompleted += evt => QuestCompleted?.Invoke(evt);
            _processor.TeleportNoticeReceived += evt => TeleportNoticeReceived?.Invoke(evt);
            _processor.ShowMessageReceived += message => ShowMessageReceived?.Invoke(message);
            _processor.BossDeadlySkillCdReceived += evt => BossDeadlySkillCdReceived?.Invoke(evt);
            _processor.EnemyEntityAttrsReceived += evt => EnemyEntityAttrsReceived?.Invoke(evt);
            _processor.PlayerBuffEffectReceived += evt => PlayerBuffEffectReceived?.Invoke(evt);
            _processor.EnemyDebuffApplied += evt => EnemyDebuffApplied?.Invoke(evt);
            _processor.TeamRosterUpdated += evt => TeamRosterUpdated?.Invoke(evt);
            _processor.SelfPoseUpdated += pose => SelfPoseUpdated?.Invoke(pose);
            _processor.SelfSceneUpdated += info => SelfSceneUpdated?.Invoke(info);
            _processor.SelfAttributesUpdated += snapshot => SelfAttributesUpdated?.Invoke(snapshot);
            _processor.CharacterLoadoutUpdated += snapshot => CharacterLoadoutUpdated?.Invoke(snapshot);
            _processor.OtherPlayerObserved += evt => OtherPlayerObserved?.Invoke(evt);
            _processor.TeamInfoUpdated += evt => TeamInfoUpdated?.Invoke(evt);
            _processor.TeamMemberLeft += evt => TeamMemberLeft?.Invoke(evt);
            _processor.TeamActivityUpdated += evt => TeamActivityUpdated?.Invoke(evt);
            _processor.TeamVoteResultReceived += evt => TeamVoteResultReceived?.Invoke(evt);
            _processor.DungeonFlowUpdated += evt => DungeonFlowUpdated?.Invoke(evt);
        }

        public IReadOnlyList<CaptureDeviceInfo> GetDevices()
        {
            var result = new List<CaptureDeviceInfo>();
            try
            {
                foreach (var dev in CaptureDeviceProbe.GetFreshDevices(_log))
                {
                    result.Add(new CaptureDeviceInfo
                    {
                        Name = dev.Name,
                        Description = string.IsNullOrWhiteSpace(dev.Description) ? dev.Name : dev.Description
                    });
                }
            }
            catch (Exception ex)
            {
                _log.LogError($"[DPS] 枚举网卡失败（检查 Npcap 是否安装 / 是否管理员运行）：{ex.Message}");
            }
            return result;
        }

        public void Start(string deviceName)
        {
            if (_isCapturing) Stop();
            try
            {
                string startedDescription;
                lock (_captureLock)
                {
                    var devices = CaptureDeviceProbe.GetFreshDevices(_log);
                    var dev = devices.FirstOrDefault(d => d.Name == deviceName)
                              ?? devices.FirstOrDefault();
                    if (dev == null) throw new InvalidOperationException("未找到可用网卡（Npcap 未安装？）");

                    OpenCaptureDevice(dev);
                    _device = dev;
                    _activeDeviceName = dev.Name;
                    _activeDeviceDescription = SafeDeviceDescription(dev);
                    _preferredDeviceName = dev.Name;
                    Interlocked.Exchange(ref _captureStartedAtMs, Environment.TickCount64);
                    Interlocked.Exchange(ref _lastGameSignalMs, 0);

                    ClearTcpState();
                    _isCapturing = true;
                    _statsTimer = new System.Threading.Timer(_ => PublishSnapshot(), null, 0, 250);
                    _cleanupTimer = new System.Threading.Timer(_ => TcpCleanup(), null, 5000, 5000);
                    if (_autoSelectDevice) StartAutoSelectWorkerLocked();

                    startedDescription = _activeDeviceDescription ?? dev.Name;
                }

                _log.LogPacket($"抓包已启动：{startedDescription}");
                ActiveDeviceChanged?.Invoke();
                StateChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _log.LogError($"[DPS] 启动抓包失败：{ex.Message}");
                Stop();
                throw;
            }
        }

        public void Stop()
        {
            bool wasCapturing;
            lock (_captureLock)
            {
                wasCapturing = _isCapturing;
                _isCapturing = false;
                CancelAutoSelectWorkerLocked();

                try { _statsTimer?.Dispose(); }
                catch (Exception ex) { _log.LogDebug($"[DPS] 释放统计定时器失败：{ex.Message}"); }
                try { _cleanupTimer?.Dispose(); }
                catch (Exception ex) { _log.LogDebug($"[DPS] 释放清理定时器失败：{ex.Message}"); }
                _statsTimer = null;
                _cleanupTimer = null;

                CloseCaptureDeviceLocked(_device);
                _device = null;
                _activeDeviceName = null;
                _activeDeviceDescription = null;

                ClearTcpState();
            }

            if (wasCapturing)
            {
                _log.LogPacket("抓包已停止");
                ActiveDeviceChanged?.Invoke();
                StateChanged?.Invoke();
            }
        }

        private void OpenCaptureDevice(LibPcapLiveDevice dev)
        {
            try
            {
                dev.Open(new DeviceConfiguration { Immediate = true, ReadTimeout = 100 });
                dev.Filter = "ip and tcp";
                dev.OnPacketArrival += OnPacketArrival;
                dev.StartCapture();
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[DPS] 打开抓包网卡失败：{SafeDeviceDescription(dev)}，{ex.Message}");
                try { dev.OnPacketArrival -= OnPacketArrival; }
                catch (Exception unsubEx) { _log.LogDebug($"[DPS] 取消网卡事件订阅失败：{unsubEx.Message}"); }
                try
                {
                    if (dev.Opened)
                    {
                        dev.StopCapture();
                        dev.Close();
                    }
                }
                catch (Exception closeEx)
                {
                    _log.LogDebug($"[DPS] 关闭打开失败的抓包网卡异常：{closeEx.Message}");
                }
                throw;
            }
        }

        private void CloseCaptureDeviceLocked(LibPcapLiveDevice? dev)
        {
            if (dev == null) return;
            try { dev.OnPacketArrival -= OnPacketArrival; }
            catch (Exception ex) { _log.LogDebug($"[DPS] 取消抓包网卡事件订阅失败：{ex.Message}"); }
            try
            {
                if (dev.Opened) dev.StopCapture();
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[DPS] 停止抓包网卡失败：{ex.Message}");
            }
            try
            {
                if (dev.Opened) dev.Close();
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[DPS] 关闭抓包网卡失败：{ex.Message}");
            }
        }

        private static string SafeDeviceDescription(LibPcapLiveDevice dev)
        {
            try
            {
                return string.IsNullOrWhiteSpace(dev.Description) ? dev.Name : dev.Description;
            }
            catch (Exception)
            {
                return dev.Name ?? string.Empty;
            }
        }

        private void StartAutoSelectWorkerLocked()
        {
            CancelAutoSelectWorkerLocked();
            long generation = ++_autoSelectGeneration;
            var cts = new CancellationTokenSource();
            _autoSelectCts = cts;
            _ = Task.Run(() => RunAutoSelectWorkerAsync(cts, generation));
        }

        private void CancelAutoSelectWorkerLocked()
        {
            _autoSelectGeneration++;
            CancellationTokenSource? cts = _autoSelectCts;
            _autoSelectCts = null;
            if (cts == null) return;
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private async Task RunAutoSelectWorkerAsync(CancellationTokenSource cts, long generation)
        {
            CancellationToken cancellationToken = cts.Token;
            try
            {
                int failedProbes = 0;
                while (!cancellationToken.IsCancellationRequested &&
                       _isCapturing &&
                       _autoSelectDevice &&
                       Volatile.Read(ref _autoSelectGeneration) == generation)
                {
                    long now = Environment.TickCount64;
                    long lastSignal = Interlocked.Read(ref _lastGameSignalMs);
                    if (lastSignal > 0 && now - lastSignal < 2500)
                    {
                        failedProbes = 0;
                        await Task.Delay(800, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    long startedAt = Interlocked.Read(ref _captureStartedAtMs);
                    if (startedAt > 0 && now - startedAt < 1500)
                    {
                        await Task.Delay(400, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    string? currentDevice = _activeDeviceName;
                    if (string.IsNullOrWhiteSpace(currentDevice)) break;

                    IReadOnlyList<CaptureDeviceProbeResult> probeResults = await CaptureDeviceProbe
                        .ProbeDevicesAsync(currentDevice, TimeSpan.FromMilliseconds(1500), cancellationToken, _log)
                        .ConfigureAwait(false);
                    CaptureDeviceProbeResult? best = CaptureDeviceProbeSelector.SelectBest(probeResults);
                    if (best != null)
                    {
                        _log.LogDebug($"[DPS] 自动识别网卡命中：{best.DeviceDescription}（游戏包={best.GamePacketHits}，TCP={best.TcpPacketCount}）");
                        TrySwitchCaptureDevice(best.DeviceName, best.BufferedPackets, "自动识别游戏流量", generation);
                        failedProbes = 0;
                    }
                    else
                    {
                        failedProbes++;
                        _log.LogDebug($"[DPS] 自动识别网卡未发现游戏流量：候选数={probeResults.Count}，连续未命中={failedProbes}");
                    }

                    bool neverSeenGameTraffic = Interlocked.Read(ref _lastGameSignalMs) <= 0;
                    int delayMs = best != null
                        ? 1500
                        : neverSeenGameTraffic
                            ? 300
                            : Math.Min(8000, 2000 + failedProbes * 1500);
                    await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException ex)
            {
                _log.LogDebug($"[DPS] 自动识别网卡后台任务已取消：{ex.Message}");
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[DPS] 自动识别网卡后台任务异常：{ex.Message}");
                _log.LogDebug($"[DPS] 自动识别网卡后台任务异常堆栈：{ex}");
            }
            finally
            {
                try { cts.Dispose(); }
                catch (ObjectDisposedException) { }
            }
        }

        private void QueueRestoreManualDevice(string deviceName)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    TrySwitchCaptureDevice(deviceName, null, "关闭自动识别，恢复手动网卡", expectedGeneration: null);
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"[DPS] 恢复手动抓包网卡失败：{ex.Message}");
                    _log.LogDebug($"[DPS] 恢复手动抓包网卡失败堆栈：{ex}");
                }
            });
        }

        /// <summary>
        /// 切换到指定抓包网卡；自动切换传入预期代次避免旧探测任务影响新抓包会话，恢复手动网卡传入 null。
        /// </summary>
        private bool TrySwitchCaptureDevice(
            string deviceName,
            IReadOnlyList<RawPacketSnapshot>? replayPackets,
            string reason,
            long? expectedGeneration)
        {
            string oldDescription;
            string newDescription;
            lock (_captureLock)
            {
                if (!_isCapturing) return false;
                if (expectedGeneration.HasValue)
                {
                    if (!_autoSelectDevice ||
                        expectedGeneration.Value != Volatile.Read(ref _autoSelectGeneration))
                        return false;
                }
                else if (_autoSelectDevice)
                {
                    return false;
                }

                if (string.Equals(deviceName, _activeDeviceName, StringComparison.Ordinal)) return false;

                LibPcapLiveDevice? newDevice;
                try
                {
                    newDevice = CaptureDeviceProbe.GetFreshDevices(_log)
                        .FirstOrDefault(d => string.Equals(d.Name, deviceName, StringComparison.Ordinal));
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"[DPS] 枚举抓包网卡失败，无法切换：{ex.Message}");
                    _log.LogDebug($"[DPS] 枚举抓包网卡失败堆栈：{ex}");
                    return false;
                }
                if (newDevice == null)
                {
                    _log.LogDebug($"[DPS] 抓包网卡切换目标不存在：{deviceName}");
                    return false;
                }

                oldDescription = _activeDeviceDescription ?? _activeDeviceName ?? "未知网卡";
                try
                {
                    OpenCaptureDevice(newDevice);
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"[DPS] 切换抓包网卡失败（{SafeDeviceDescription(newDevice)}）：{ex.Message}");
                    _log.LogDebug($"[DPS] 切换抓包网卡失败堆栈：{ex}");
                    return false;
                }

                CloseCaptureDeviceLocked(_device);
                _device = newDevice;
                _activeDeviceName = newDevice.Name;
                _activeDeviceDescription = SafeDeviceDescription(newDevice);
                newDescription = _activeDeviceDescription;
                ClearTcpState();
                Interlocked.Exchange(ref _lastGameSignalMs, Environment.TickCount64);
            }

            _log.LogPacket($"切换抓包网卡（{reason}）：{oldDescription} → {newDescription}");

            if (replayPackets != null)
            {
                foreach (RawPacketSnapshot packet in replayPackets)
                {
                    if (!_isCapturing) break;
                    ProcessRawPacketSafe(packet.Data, packet.LinkLayerType);
                }
            }

            ActiveDeviceChanged?.Invoke();
            return true;
        }

        public void Clear()
        {
            ClearTcpState();
            _processor.Reset();
            _stats.Clear();
            PublishSnapshot();
        }

        /// <summary>
        /// 刷新统计：只清空战斗统计并立即广播空快照，不重置 TCP 流重组、当前场景服或当前玩家 UID，
        /// 因此抓包过程中点击刷新后，后续伤害包仍能继续解析并重新累计。
        /// </summary>
        public Models.DpsSnapshot ResetStats()
        {
            _stats.ResetCombatData();
            var snapshot = _stats.BuildSnapshot(_isCapturing);
            PublishSnapshot(snapshot);
            return snapshot;
        }

        public Models.DpsSnapshot GetSnapshot() => _stats.BuildSnapshot(_isCapturing);

        public Models.PlayerIdentitySnapshot? GetCurrentPlayerIdentity() => _stats.GetCurrentIdentity();

        private void PublishSnapshot()
        {
            if (_isCapturing) CheckIdleAutoReset();
            try { StatsUpdated?.Invoke(_stats.BuildSnapshot(_isCapturing)); }
            catch { }
        }

        /// <summary>
        /// 空闲自动刷新：超过设置秒数没有任何新的伤害/治疗来源时，自动清空本轮统计并重新计算。
        /// 只在确实存在统计数据时触发，清空后保留玩家资料、当前 UID 与抓包连接。
        /// </summary>
        private void CheckIdleAutoReset()
        {
            int idleSeconds = _config.Current.DpsIdleResetSeconds;
            if (idleSeconds <= 0) return;

            long last = _stats.LastCombatActivityMs;
            if (last <= 0 || Environment.TickCount64 - last < idleSeconds * 1000L) return;

            lock (_autoResetLock)
            {
                if (!_isCapturing) return;
                idleSeconds = _config.Current.DpsIdleResetSeconds;
                if (idleSeconds <= 0) return;
                last = _stats.LastCombatActivityMs;
                if (last <= 0 || Environment.TickCount64 - last < idleSeconds * 1000L) return;
                if (!_stats.HasCombatData()) return;

                ResetStats();
                _log.LogInfo($"[DPS] 超过 {idleSeconds} 秒没有新的伤害/治疗来源，自动清空统计并重新计算");
            }
        }

        private void PublishSnapshot(Models.DpsSnapshot snapshot)
        {
            try { StatsUpdated?.Invoke(snapshot); }
            catch { }
        }

        private void TcpCleanup()
        {
            long now = Environment.TickCount64;
            lock (_tcpLock)
            {
                if (_tcpLastTimeMs != 0 && now - _tcpLastTimeMs > 10_000) ClearSceneTcpStateLocked();
                if (_socialLastTimeMs != 0 && now - _socialLastTimeMs > 10_000) ClearSocialTcpStateLocked();
                PruneSceneCandidatesLocked(now);
            }
        }

        private void ClearTcpState()
        {
            lock (_tcpLock) ClearTcpStateLocked();
            // 抓包停止/重新开始/手动清空时，旧的场景属性与坐标都不能再沿用
            _processor.ResetSelfSceneContext();
            try { SceneContextReset?.Invoke(); } catch { }
        }

        private void ClearTcpStateLocked()
        {
            ClearSceneTcpStateLocked();
            ClearSocialTcpStateLocked();
            _lastSceneServer = string.Empty;
            _previousSceneServer = string.Empty;
            _sceneSwitchedAtMs = 0;
            _sceneCandidates.Clear();
        }

        private void ClearSceneTcpStateLocked()
        {
            _currentServer = string.Empty;
            _tcpNextSeq = -1;
            _tcpLastTimeMs = 0;
            _streamLength = 0;
            _tcpCache.Clear();
            // 停止抓包/换服时释放曾经扩到很大的重组缓冲，避免几 MB 数组在后台长期常驻。
            if (_stream.Length > 64 * 1024) _stream = Array.Empty<byte>();
        }

        private void ClearSocialTcpStateLocked()
        {
            _socialServer = string.Empty;
            _socialNextSeq = -1;
            _socialLastTimeMs = 0;
            _socialStreamLength = 0;
            _socialCache.Clear();
            if (_socialStream.Length > 64 * 1024) _socialStream = Array.Empty<byte>();
        }

        /// <summary>限制乱序 TCP 缓存规模并清理已经推进过的旧序号，避免极端乱序/丢包时字典只增不减。</summary>
        private void PruneTcpCacheLocked(long nextSeq)
        {
            if (_tcpCache.Count == 0) return;
            if (_tcpCache.Count >= MaxTcpOutOfOrderEntries)
            {
                _tcpCache.Clear();
                return;
            }
            if (nextSeq < 0) return;
            List<long>? stale = null;
            unchecked
            {
                uint next = (uint)nextSeq;
                foreach (long key in _tcpCache.Keys)
                {
                    uint seq = (uint)key;
                    if ((int)(next - seq) > 0) (stale ??= new List<long>()).Add(key);
                }
            }
            if (stale != null)
            {
                foreach (long key in stale) _tcpCache.Remove(key);
            }
        }

        private void PruneSocialCacheLocked(long nextSeq)
        {
            if (_socialCache.Count == 0) return;
            if (_socialCache.Count >= MaxTcpOutOfOrderEntries)
            {
                _socialCache.Clear();
                return;
            }
            if (nextSeq < 0) return;
            List<long>? stale = null;
            unchecked
            {
                uint next = (uint)nextSeq;
                foreach (long key in _socialCache.Keys)
                {
                    uint seq = (uint)key;
                    if ((int)(next - seq) > 0) (stale ??= new List<long>()).Add(key);
                }
            }
            if (stale != null)
            {
                foreach (long key in stale) _socialCache.Remove(key);
            }
        }

        // ══════════ 抓包回调 ══════════

        private void OnPacketArrival(object sender, PacketCapture e)
        {
            if (!_isCapturing) return;
            try
            {
                var packet = e.GetPacket();
                ProcessRawPacket(packet.Data, packet.LinkLayerType);
            }
            catch (Exception ex)
            {
                _log.LogError($"[DPS] 处理抓包数据包异常：{ex.GetType().Name}: {ex.Message}");
                _log.LogDebug($"[DPS] 处理抓包数据包异常堆栈：{ex}");
            }
        }

        private void ProcessRawPacketSafe(byte[]? data, PacketDotNet.LinkLayers linkLayerType)
        {
            if (!_isCapturing) return;
            try
            {
                ProcessRawPacket(data, linkLayerType);
            }
            catch (Exception ex)
            {
                _log.LogError($"[DPS] 回放抓包数据包异常：{ex.GetType().Name}: {ex.Message}");
                _log.LogDebug($"[DPS] 回放抓包数据包异常堆栈：{ex}");
            }
        }

        private void ProcessRawPacket(byte[]? data, PacketDotNet.LinkLayers linkLayerType)
        {
            if (!_isCapturing || data == null) return;
            int link = RawLinkOffset(linkLayerType);
            if (link < 0) return;
            int ipOffset = ParseLinkToIp(data, link);
            if (ipOffset < 0 || ipOffset >= data.Length) return;

            if ((data[ipOffset] >> 4) == 4)
            {
                if (IsFragmented(data, ipOffset))
                {
                    var full = TryDefragment(data, ipOffset);
                    if (full == null) return;
                    data = full;
                    ipOffset = 0;
                }
                HandleIPv4(data, ipOffset);
            }
        }

        private void HandleIPv4(byte[] data, int ipOffset)
        {
            if (data.Length < ipOffset + 20) return;
            if ((data[ipOffset] >> 4) != 4) return;
            int ihl = (data[ipOffset] & 0x0F) * 4;
            if (ihl < 20 || data.Length < ipOffset + ihl) return;
            if (data[ipOffset + 9] != 6) return; // 只要 TCP

            int totalLen = (data[ipOffset + 2] << 8) | data[ipOffset + 3];
            int ipEnd = Math.Min(ipOffset + (totalLen > 0 ? totalLen : data.Length - ipOffset), data.Length);
            int l4 = ipOffset + ihl;
            if (l4 + 20 > ipEnd) return;

            var srcIp = new IPAddress(new[] { data[ipOffset + 12], data[ipOffset + 13], data[ipOffset + 14], data[ipOffset + 15] });
            var dstIp = new IPAddress(new[] { data[ipOffset + 16], data[ipOffset + 17], data[ipOffset + 18], data[ipOffset + 19] });
            int srcPort = (data[l4] << 8) | data[l4 + 1];
            int dstPort = (data[l4 + 2] << 8) | data[l4 + 3];
            long seq = ((uint)data[l4 + 4] << 24) | ((uint)data[l4 + 5] << 16) | ((uint)data[l4 + 6] << 8) | data[l4 + 7];
            int tcpHdr = ((data[l4 + 12] >> 4) & 0x0F) * 4;
            if (tcpHdr < 20 || l4 + tcpHdr > ipEnd) return;

            int payloadLen = ipEnd - l4 - tcpHdr;
            if (payloadLen <= 0) return;
            var buf = new byte[payloadLen];
            Buffer.BlockCopy(data, l4 + tcpHdr, buf, 0, payloadLen);

            HandleTcpSegment(srcIp + ":" + srcPort, dstPort, seq, buf);
        }

        private void HandleTcpSegment(string srcKey, int dstPort, long seq, byte[] buf)
        {
            long now = Environment.TickCount64;
            lock (_tcpLock)
            {
                if (_currentServer != srcKey)
                {
                    if (_socialServer != srcKey) TryDetectSocialServer(srcKey, seq, buf);
                    if (_socialServer == srcKey)
                    {
                        HandleSocialSegmentLocked(seq, buf);
                        return;
                    }

                    // 刚切走不到 2 秒的旧场景连接残余包直接忽略，防止新旧连接交替时来回切服。
                    if (srcKey == _previousSceneServer && now - _sceneSwitchedAtMs < 2000) return;

                    if (TryFeedSceneCandidate(srcKey, seq, buf, now, out var candidateData, out var candidateSeq))
                    {
                        _sceneCandidates.Remove(srcKey);
                        SwitchSceneServerLocked(srcKey, candidateSeq, 0, now, "场景帧");
                        if (candidateData.Length > 0) AppendStream(candidateData, 0, candidateData.Length);
                        _tcpNextSeq = (candidateSeq + candidateData.Length) & 0xFFFFFFFFL;
                        _tcpLastTimeMs = now;
                        ProcessSceneStreamLocked();
                    }
                    return;
                }

                if (_tcpNextSeq < 0)
                {
                    _tcpNextSeq = seq;
                }

                if (seq >= _tcpNextSeq)
                {
                    if (seq == _tcpNextSeq)
                    {
                        AppendStream(buf, 0, buf.Length);
                        _tcpNextSeq = (seq + buf.Length) & 0xFFFFFFFFL;
                        _tcpLastTimeMs = now;
                    }
                    else
                    {
                        _tcpCache[seq] = buf;
                        PruneTcpCacheLocked(_tcpNextSeq);
                    }
                }
                else if (seq + buf.Length > _tcpNextSeq)
                {
                    int skip = (int)(_tcpNextSeq - seq);
                    AppendStream(buf, skip, buf.Length - skip);
                    _tcpNextSeq = (seq + buf.Length) & 0xFFFFFFFFL;
                    _tcpLastTimeMs = now;
                }

                // 按序拼接乱序缓存
                while (_tcpCache.TryGetValue(_tcpNextSeq, out var cached))
                {
                    _tcpCache.Remove(_tcpNextSeq);
                    AppendStream(cached, 0, cached.Length);
                    _tcpNextSeq = (_tcpNextSeq + cached.Length) & 0xFFFFFFFFL;
                    _tcpLastTimeMs = now;
                }
                PruneTcpCacheLocked(_tcpNextSeq);
                ProcessSceneStreamLocked();
            }
        }

        /// <summary>按 4 字节大端长度前缀切场景流帧并交给协议处理器。</summary>
        private void ProcessSceneStreamLocked()
        {
            int consumed = 0;
            while (_streamLength - consumed >= 4)
            {
                uint packetSize = ((uint)_stream[consumed] << 24) | ((uint)_stream[consumed + 1] << 16)
                                  | ((uint)_stream[consumed + 2] << 8) | _stream[consumed + 3];
                if (packetSize > 0x0FFFFF || packetSize < 4)
                {
                    _log.LogError($"[DPS] 无效包大小 {packetSize}，重置 TCP 状态");
                    // 只清场景 TCP 重组状态，保留 _lastSceneServer 以便重同步后仍能正确判断换场景
                    ClearSceneTcpStateLocked();
                    return;
                }
                if (_streamLength - consumed < packetSize) break;

                var frame = new byte[packetSize];
                Buffer.BlockCopy(_stream, consumed, frame, 0, (int)packetSize);
                consumed += (int)packetSize;
                Interlocked.Exchange(ref _lastGameSignalMs, Environment.TickCount64);
                _processor.ProcessPacket(frame);

                if (_processor.CurrentUserUid != 0)
                    MaybePublishUid(_processor.CurrentUserUid);

                // 打桩/统计在锁外不可重入，这里直接返回；剩余数据留在流里等下次拼接
                if (!_isCapturing) break;
            }
            if (consumed > 0)
            {
                int remain = _streamLength - consumed;
                if (remain > 0) Buffer.BlockCopy(_stream, consumed, _stream, 0, remain);
                _streamLength = remain;
            }
        }

        private long _lastPublishedUid;

        private void MaybePublishUid(long uid)
        {
            if (uid == _lastPublishedUid) return;
            _lastPublishedUid = uid;
            _log.LogPacket($"当前玩家 UID 更新：{uid}");
            StateChanged?.Invoke();
        }

        /// <summary>识别社交/聊天/队伍辅助连接：Notify 压缩帧头后面带 serviceUuid（0x254c89a3 / 0x09d4a768 / 0x399fca69）。</summary>
        private void TryDetectSocialServer(string srcKey, long seq, byte[] buf)
        {
            try
            {
                foreach (var signature in AuxServiceSignatures)
                {
                    int idx = buf.AsSpan().IndexOf(signature);
                    if (idx < 6) continue; // service 前是 4 字节长度 + 2 字节帧类型
                    int start = idx - 6;
                    ushort frameType = (ushort)((buf[start + 4] << 8) | buf[start + 5]);
                    uint frameSize = ((uint)buf[start] << 24) | ((uint)buf[start + 1] << 16) | ((uint)buf[start + 2] << 8) | buf[start + 3];
                    // 只识别服务端下发 Notify 帧，避免把客户端上行 Call 绑定成辅助流
                    if ((frameType & 0x7fff) != 2 || frameSize < 6 || frameSize > 0x0FFFFF) continue;
                    _socialServer = srcKey;
                    _socialNextSeq = (seq + start) & 0xFFFFFFFFL;
                    _socialLastTimeMs = Environment.TickCount64;
                    _socialStreamLength = 0;
                    _socialCache.Clear();
                    Interlocked.Exchange(ref _lastGameSignalMs, Environment.TickCount64);
                    _log.LogPacket($"识别社交/队伍服务器地址：{srcKey}");
                    return;
                }
            }
            catch { }
        }

        private void HandleSocialSegmentLocked(long seq, byte[] buf)
        {
            if (_socialNextSeq < 0) _socialNextSeq = seq;

            if (seq >= _socialNextSeq)
            {
                if (seq == _socialNextSeq)
                {
                    AppendSocialStream(buf, 0, buf.Length);
                    _socialNextSeq = (seq + buf.Length) & 0xFFFFFFFFL;
                    _socialLastTimeMs = Environment.TickCount64;
                }
                else
                {
                    _socialCache[seq] = buf;
                    PruneSocialCacheLocked(_socialNextSeq);
                }
            }
            else if (seq + buf.Length > _socialNextSeq)
            {
                int skip = (int)(_socialNextSeq - seq);
                AppendSocialStream(buf, skip, buf.Length - skip);
                _socialNextSeq = (seq + buf.Length) & 0xFFFFFFFFL;
                _socialLastTimeMs = Environment.TickCount64;
            }

            while (_socialCache.TryGetValue(_socialNextSeq, out var cached))
            {
                _socialCache.Remove(_socialNextSeq);
                AppendSocialStream(cached, 0, cached.Length);
                _socialNextSeq = (_socialNextSeq + cached.Length) & 0xFFFFFFFFL;
                _socialLastTimeMs = Environment.TickCount64;
            }
            PruneSocialCacheLocked(_socialNextSeq);

            int consumed = 0;
            while (_socialStreamLength - consumed >= 4)
            {
                uint packetSize = ((uint)_socialStream[consumed] << 24) | ((uint)_socialStream[consumed + 1] << 16)
                                  | ((uint)_socialStream[consumed + 2] << 8) | _socialStream[consumed + 3];
                if (packetSize > 0x0FFFFF || packetSize < 4)
                {
                    _log.LogWarning($"[DPS] 社交资料流数据包大小异常（{packetSize}），已重置该连接状态");
                    ClearSocialTcpStateLocked();
                    return;
                }
                if (_socialStreamLength - consumed < packetSize) break;

                var frame = new byte[packetSize];
                Buffer.BlockCopy(_socialStream, consumed, frame, 0, (int)packetSize);
                consumed += (int)packetSize;
                Interlocked.Exchange(ref _lastGameSignalMs, Environment.TickCount64);
                _processor.ProcessPacket(frame);
            }
            if (consumed > 0)
            {
                int remain = _socialStreamLength - consumed;
                if (remain > 0) Buffer.BlockCopy(_socialStream, consumed, _socialStream, 0, remain);
                _socialStreamLength = remain;
            }
        }

        private void AppendSocialStream(byte[] src, int offset, int count)
        {
            if (count <= 0) return;
            int need = _socialStreamLength + count;
            if (need > _socialStream.Length)
            {
                int newCap = Math.Max(need, Math.Max(4096, _socialStream.Length * 2));
                var grown = new byte[newCap];
                if (_socialStreamLength > 0) Buffer.BlockCopy(_socialStream, 0, grown, 0, _socialStreamLength);
                _socialStream = grown;
            }
            Buffer.BlockCopy(src, offset, _socialStream, _socialStreamLength, count);
            _socialStreamLength += count;
        }

        /// <summary>
        /// 缓存未识别连接的 TCP 分段，直到能判断出它是不是场景服（支持大帧跨多个 TCP 分段）。
        /// 识别成功返回从完整帧边界开始的重组数据，调用方切换场景服后一次性入流处理。
        /// </summary>
        private bool TryFeedSceneCandidate(string srcKey, long seq, byte[] buf, long now, out byte[] data, out long dataSeq)
        {
            data = Array.Empty<byte>();
            dataSeq = 0;
            if (!_sceneCandidates.TryGetValue(srcKey, out var candidate))
            {
                PruneSceneCandidatesLocked(now);
                if (_sceneCandidates.Count >= MaxSceneCandidates) return false;
                candidate = new SceneCandidate();
                _sceneCandidates[srcKey] = candidate;
            }

            if (!candidate.Append(seq, buf, now, MaxSceneCandidateBuffer) ||
                candidate.TotalBytes > 2 * 1024 * 1024)
            {
                _sceneCandidates.Remove(srcKey);
                return false;
            }

            while (true)
            {
                if (candidate.Length < 6) return false;
                var b = candidate.Buffer;
                int len = candidate.Length;
                uint size = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
                // 非场景服务的长连接不要一直缓存：超过 2MB 仍没识别出场景帧就放弃
                if (candidate.TotalBytes > 2 * 1024 * 1024)
                {
                    _sceneCandidates.Remove(srcKey);
                    return false;
                }
                if (size < 6 || size > 0x0FFFFF)
                {
                    _sceneCandidates.Remove(srcKey);
                    return false;
                }
                int type = (b[4] << 8) | b[5];
                int msgType = type & 0x7fff;
                if (msgType != 2 && msgType != 3 && msgType != 4 && msgType != 6 && msgType != 7)
                {
                    _sceneCandidates.Remove(srcKey);
                    return false;
                }

                if (msgType == 2)
                {
                    // 直接 Notify：22 字节头部就能确认场景 serviceUuid + method，无需等整个大包
                    if (len < 22) return false;
                    bool sceneSignature = true;
                    for (int i = 0; i < SceneServiceSignature.Length; i++)
                    {
                        if (b[6 + i] != SceneServiceSignature[i]) { sceneSignature = false; break; }
                    }
                    uint method = ((uint)b[18] << 24) | ((uint)b[19] << 16) | ((uint)b[20] << 8) | b[21];
                    if (sceneSignature && method > 0 && method <= 0x2000)
                    {
                        data = candidate.TakeAll();
                        dataSeq = candidate.BaseSeq;
                        return true;
                    }
                    if (len < size) return false;
                    candidate.Consume((int)size);
                    continue;
                }

                // FrameDown / Return / 其他帧必须等完整顶层帧才能解压或校验内容
                if (len < size) return false;
                if (msgType == 6)
                {
                    var frame = new byte[size];
                    Buffer.BlockCopy(b, 0, frame, 0, (int)size);
                    if (ContainsSceneNotify(frame, 0))
                    {
                        data = candidate.TakeAll();
                        dataSeq = candidate.BaseSeq;
                        return true;
                    }
                    candidate.Consume((int)size);
                    continue;
                }

                if (msgType == 3 && size == 0x62)
                {
                    var frame = new byte[0x62];
                    Buffer.BlockCopy(b, 0, frame, 0, 0x62);
                    if (IsLoginReturnFrame(frame))
                    {
                        candidate.Consume(0x62);
                        data = candidate.Length > 0 ? candidate.TakeAll() : Array.Empty<byte>();
                        dataSeq = candidate.BaseSeq;
                        return true;
                    }
                }

                // 前面夹带的非场景完整帧跳过，继续看后续帧
                candidate.Consume((int)size);
                if (candidate.TotalBytes > 2 * 1024 * 1024 && candidate.Length == 0)
                {
                    _sceneCandidates.Remove(srcKey);
                    return false;
                }
            }
        }

        private static bool IsLoginReturnFrame(byte[] frame)
        {
            if (frame.Length != 0x62) return false;
            bool head = frame[0] == 0x00 && frame[1] == 0x00 && frame[2] == 0x00 && frame[3] == 0x62
                        && frame[4] == 0x00 && frame[5] == 0x03
                        && frame[6] == 0x00 && frame[7] == 0x00 && frame[8] == 0x00 && frame[9] == 0x01;
            bool mid = frame[14] == 0x00 && frame[15] == 0x00 && frame[16] == 0x00 && frame[17] == 0x00
                       && frame[18] == 0x0a && frame[19] == 0x4e;
            return head && mid;
        }

        private void PruneSceneCandidatesLocked(long now)
        {
            if (_sceneCandidates.Count == 0) return;
            List<string>? stale = null;
            foreach (var kv in _sceneCandidates)
            {
                if (now - kv.Value.LastTimeMs > 10_000) (stale ??= new List<string>()).Add(kv.Key);
            }
            if (stale != null)
            {
                foreach (var key in stale) _sceneCandidates.Remove(key);
            }
            while (_sceneCandidates.Count >= MaxSceneCandidates)
            {
                string? oldestKey = null;
                long oldest = long.MaxValue;
                foreach (var kv in _sceneCandidates)
                {
                    if (kv.Value.LastTimeMs < oldest) { oldest = kv.Value.LastTimeMs; oldestKey = kv.Key; }
                }
                if (oldestKey == null) break;
                _sceneCandidates.Remove(oldestKey);
            }
        }

        /// <summary>单帧内是否包含场景 Notify（直接 Notify 或 FrameDown 的子帧，子帧可能被 zstd 压缩）。</summary>
        private static bool ContainsSceneNotify(byte[] frame, int depth)
        {
            if (depth > 4 || frame.Length < 6) return false;
            uint size = ((uint)frame[0] << 24) | ((uint)frame[1] << 16) | ((uint)frame[2] << 8) | frame[3];
            if (size < 6 || size > frame.Length) return false;
            int type = (frame[4] << 8) | frame[5];
            int msgType = type & 0x7fff;

            if (msgType == 2)
            {
                // Notify 头：4 长度 + 2 类型 + 8 serviceUuid + 4 保留 + 4 method
                if (size < 22) return false;
                for (int i = 0; i < SceneServiceSignature.Length; i++)
                    if (frame[6 + i] != SceneServiceSignature[i]) return false;
                // method 必须像正常场景服方法号（目前已知均 < 0x2000）
                uint method = ((uint)frame[18] << 24) | ((uint)frame[19] << 16) | ((uint)frame[20] << 8) | frame[21];
                return method > 0 && method <= 0x2000;
            }

            if (msgType != 6 || size <= 10) return false; // FrameDown: 前 4 字节 serverSequenceId
            var nested = frame.AsSpan(10, (int)size - 10).ToArray();
            if ((type & 0x8000) != 0)
            {
                var decompressed = TryZstdDecompress(nested);
                if (decompressed == null) return false;
                nested = decompressed;
            }

            int off = 0;
            while (off + 6 <= nested.Length)
            {
                uint subSize = ((uint)nested[off] << 24) | ((uint)nested[off + 1] << 16)
                               | ((uint)nested[off + 2] << 8) | nested[off + 3];
                if (subSize < 6 || subSize > nested.Length - off) break;
                var sub = nested.AsSpan(off, (int)subSize).ToArray();
                if (ContainsSceneNotify(sub, depth + 1)) return true;
                off += (int)subSize;
            }
            return false;
        }

        private static byte[]? TryZstdDecompress(byte[] data)
        {
            try
            {
                using var decompressor = new ZstdSharp.Decompressor();
                return decompressor.Unwrap(data).ToArray();
            }
            catch { return null; }
        }

        private void SwitchSceneServerLocked(string srcKey, long seq, int startOffset, long now, string reason)
        {
            string prev = _lastSceneServer;
            bool isSceneChange = !string.IsNullOrEmpty(prev) && prev != srcKey;

            if (isSceneChange)
            {
                _previousSceneServer = prev;
                _sceneSwitchedAtMs = now;
            }
            _currentServer = srcKey;
            _tcpNextSeq = (seq + startOffset) & 0xFFFFFFFFL;
            _streamLength = 0;
            _tcpCache.Clear();
            _tcpLastTimeMs = now;
            _lastSceneServer = srcKey;
            Interlocked.Exchange(ref _lastGameSignalMs, Environment.TickCount64);

            _log.LogPacket(isSceneChange
                ? $"场景服务器切换（{reason}）：{prev} → {srcKey}"
                : $"识别场景服务器地址（{reason}）：{srcKey}");

            if (isSceneChange && _config.Current.DpsResetOnSceneChange)
            {
                ResetStats();
                _log.LogPacket("检测到换场景，自动清空战斗统计并重新计算（保留玩家资料与抓包连接）");
            }

            if (isSceneChange)
            {
                _processor.ResetSelfSceneContext();
                try { SceneContextReset?.Invoke(); } catch { }
            }
        }

        private void AppendStream(byte[] src, int offset, int count)
        {
            if (count <= 0) return;
            int need = _streamLength + count;
            if (need > _stream.Length)
            {
                int newCap = Math.Max(need, Math.Max(4096, _stream.Length * 2));
                var grown = new byte[newCap];
                if (_streamLength > 0) Buffer.BlockCopy(_stream, 0, grown, 0, _streamLength);
                _stream = grown;
            }
            Buffer.BlockCopy(src, offset, _stream, _streamLength, count);
            _streamLength += count;
        }

        // ══════════ 链路层 / IP 分片解析 ══════════

        private static int RawLinkOffset(PacketDotNet.LinkLayers t) => (int)t switch
        {
            1 => 14, 0 => 4, 114 => 4, 101 => 0,
            12 => 0, 113 => 16, 276 => 20, _ => -1
        };

        private static int ParseLinkToIp(byte[] data, int link)
        {
            if (link == 14)
            {
                if (data.Length < 14) return -1;
                int etherType = (data[12] << 8) | data[13];
                int off = 14;
                while (etherType is 0x8100 or 0x88A8 or 0x9100)
                {
                    if (data.Length < off + 4) return -1;
                    etherType = (data[off + 2] << 8) | data[off + 3];
                    off += 4;
                }
                if (etherType is 0x0800 or 0x86DD) return off;
                if (etherType == 0x8864)
                {
                    if (data.Length < off + 8 || data[off + 1] != 0) return -1;
                    int pppProto = (data[off + 6] << 8) | data[off + 7];
                    return pppProto is 0x0021 or 0x0057 ? off + 8 : -1;
                }
                return -1;
            }
            return link;
        }

        private static bool IsFragmented(byte[] data, int ipOffset)
        {
            if (data.Length < ipOffset + 8) return false;
            int flagsFrag = (data[ipOffset + 6] << 8) | data[ipOffset + 7];
            return (flagsFrag & 0x3FFF) != 0;
        }

        private byte[]? TryDefragment(byte[] data, int ipOffset)
        {
            int ihl = (data[ipOffset] & 0x0F) * 4;
            int totalIp = (data[ipOffset + 2] << 8) | data[ipOffset + 3];
            int ipId = (data[ipOffset + 4] << 8) | data[ipOffset + 5];
            int flagsFrag = (data[ipOffset + 6] << 8) | data[ipOffset + 7];
            bool moreFrag = (flagsFrag & 0x2000) != 0;
            int fragOff = (flagsFrag & 0x1FFF) * 8;
            int proto = data[ipOffset + 9];
            string key = $"{data[ipOffset + 12]}.{data[ipOffset + 13]}.{data[ipOffset + 14]}.{data[ipOffset + 15]}|" +
                         $"{data[ipOffset + 16]}.{data[ipOffset + 17]}.{data[ipOffset + 18]}.{data[ipOffset + 19]}|{ipId}|{proto}";

            int copyLen = Math.Min(totalIp, data.Length) - ipOffset - ihl;
            if (copyLen <= 0) return null;
            var frag = new byte[copyLen];
            Array.Copy(data, ipOffset + ihl, frag, 0, copyLen);

            lock (_fragLock)
            {
                long now = Environment.TickCount64;
                // 每次插入都按时间节流清理过期分片，不能等字典超过 256 才开始删；
                // 清理后仍超硬上限时淘汰最早的分片，保证异常流量下内存有界。
                if (_ipFrags.Count > 0 && (now - _lastFragPruneMs >= 1000 || _ipFrags.Count >= MaxIpFragEntries))
                {
                    _lastFragPruneMs = now;
                    var expiredKeys = _ipFrags.Where(kv => now - kv.Value.FirstSeen > 15_000).Select(kv => kv.Key).ToList();
                    foreach (var k in expiredKeys) _ipFrags.Remove(k);
                    if (_ipFrags.Count >= MaxIpFragEntries)
                    {
                        var oldestKeys = _ipFrags.OrderBy(kv => kv.Value.FirstSeen)
                            .Take(_ipFrags.Count - MaxIpFragEntries + 1)
                            .Select(kv => kv.Key)
                            .ToList();
                        foreach (var k in oldestKeys) _ipFrags.Remove(k);
                    }
                }

                if (!_ipFrags.TryGetValue(key, out var entry) || now - entry.FirstSeen > 15_000)
                {
                    entry = new IpFrag { FirstSeen = now };
                    _ipFrags[key] = entry;
                }
                if (entry.Parts.Count > 64) return null;

                if (fragOff == 0)
                {
                    entry.HeaderLen = ihl;
                    entry.Header = new byte[ihl];
                    Array.Copy(data, ipOffset, entry.Header, 0, ihl);
                }
                if (!moreFrag && fragOff > 0) entry.TotalLen = fragOff + frag.Length;
                if (!entry.Parts.Any(p => p.Off == fragOff)) entry.Parts.Add((fragOff, frag));
                if (entry.TotalLen < 0 || entry.Header == null) return null;

                entry.Parts.Sort((a, b) => a.Off.CompareTo(b.Off));
                int cursor = 0;
                foreach (var p in entry.Parts)
                {
                    if (p.Off > cursor) return null;
                    if (p.Off + p.Data.Length > cursor) cursor = p.Off + p.Data.Length;
                }
                if (cursor < entry.TotalLen) return null;

                var full = new byte[entry.TotalLen];
                Array.Copy(entry.Header, 0, full, 0, entry.HeaderLen);
                foreach (var p in entry.Parts)
                {
                    if (p.Off >= entry.TotalLen) continue;
                    Array.Copy(p.Data, 0, full, p.Off, Math.Min(p.Data.Length, entry.TotalLen - p.Off));
                }
                _ipFrags.Remove(key);
                return full;
            }
        }

        private sealed class SceneCandidate
        {
            public long BaseSeq = -1;
            public long LastTimeMs;
            public long TotalBytes;
            public byte[] Buffer = new byte[4096];
            public int Length;
            public readonly Dictionary<long, byte[]> OutOfOrder = new();

            private long ExpectedSeq => (BaseSeq + Length) & 0xFFFFFFFFL;

            public bool Append(long seq, byte[] data, long now, int maxBytes)
            {
                LastTimeMs = now;
                if (BaseSeq < 0)
                {
                    BaseSeq = seq;
                    if (!AppendBytes(data, 0, data.Length, maxBytes)) return false;
                    return true;
                }

                long expected = ExpectedSeq;
                if (seq == expected)
                {
                    if (!AppendBytes(data, 0, data.Length, maxBytes)) return false;
                }
                else if ((int)((uint)seq - (uint)expected) > 0)
                {
                    if (OutOfOrder.Count < 64) OutOfOrder[seq] = data;
                    return true;
                }
                else
                {
                    int skip = (int)((uint)expected - (uint)seq);
                    if (skip >= 0 && skip < data.Length)
                    {
                        if (!AppendBytes(data, skip, data.Length - skip, maxBytes)) return false;
                    }
                    else return true;
                }

                while (OutOfOrder.Count > 0)
                {
                    long exp = ExpectedSeq;
                    long foundKey = long.MinValue;
                    foreach (long key in OutOfOrder.Keys)
                    {
                        if ((uint)key == (uint)exp) { foundKey = key; break; }
                    }
                    if (foundKey == long.MinValue) break;
                    var cached = OutOfOrder[foundKey];
                    OutOfOrder.Remove(foundKey);
                    if (!AppendBytes(cached, 0, cached.Length, maxBytes)) return false;
                }
                return true;
            }

            private bool AppendBytes(byte[] src, int offset, int count, int maxBytes)
            {
                if (count <= 0) return true;
                if (Length + count > maxBytes) return false;
                int need = Length + count;
                if (need > Buffer.Length)
                {
                    int capacity = Buffer.Length;
                    while (capacity < need) capacity = Math.Min(maxBytes, Math.Max(need, capacity * 2));
                    var grown = new byte[capacity];
                    if (Length > 0) System.Buffer.BlockCopy(Buffer, 0, grown, 0, Length);
                    Buffer = grown;
                }
                System.Buffer.BlockCopy(src, offset, Buffer, Length, count);
                Length += count;
                TotalBytes += count;
                return true;
            }

            public void Consume(int count)
            {
                if (count <= 0) return;
                if (count >= Length)
                {
                    BaseSeq = (BaseSeq + Length) & 0xFFFFFFFFL;
                    Length = 0;
                    return;
                }
                System.Buffer.BlockCopy(Buffer, count, Buffer, 0, Length - count);
                Length -= count;
                BaseSeq = (BaseSeq + count) & 0xFFFFFFFFL;
            }

            public byte[] TakeAll()
            {
                if (Length <= 0) return Array.Empty<byte>();
                var result = new byte[Length];
                System.Buffer.BlockCopy(Buffer, 0, result, 0, Length);
                return result;
            }
        }

        private sealed class IpFrag
        {
            public long FirstSeen;
            public int HeaderLen;
            public byte[]? Header;
            public int TotalLen = -1;
            public List<(int Off, byte[] Data)> Parts = new();
        }

        public void Dispose() => Stop();
    }
}