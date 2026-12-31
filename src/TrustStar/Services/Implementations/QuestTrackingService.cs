using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using TrustStar.Models.AdventureIndex;
using TrustStar.Models.PlayerState;
using TrustStar.Services.AdventureIndex;
using TrustStar.Services.Capture;
using TrustStar.Services.InputGuard;
using TrustStar.Services.Interfaces;
using TrustStar.Services.MainInterface;
using TrustStar.Services.Protocol;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 冒险索引 · 任务追踪服务：
    /// 1) 玩家在 UI 手动加载解包任务库（后台读文件 + 解析 JSON，不阻塞 UI）；
    /// 2) 抓包事件只入队，0x15/0x16/0x4b/0x4c/0x4e 都由专用后台线程解析，0x15 大包不占 UI/抓包线程；
    /// 3) 结合角色坐标（0x2e attr52）与解包 NPC 坐标计算水平 X/Z 距离，并结合解包目标类型判断是否需要战斗；
    /// 4) 启动后且识别到当前任务时，轮询主界面，命中后用前台保护按住 V 键（默认 3 秒）追踪任务，每个任务只自动追踪一次；
    /// 5) 当前步骤需要战斗且自身处于骑乘状态时只按一次 G 离开载具并等待步行确认，避免 G 切换键重复上车；
    /// 6) 能测距的步骤长按 V 后观察是否向目标靠近，连续 2 次未到达则用豆包音色语音提醒手动前往并停止自动追踪。
    /// </summary>
    public sealed class QuestTrackingService : IQuestTrackingService
    {
        private const string LogPrefix = "[任务追踪]";
        private const ushort VirtualKeyV = 0x56;
        private const ushort VirtualKeyG = 0x47;
        private const int ReachObservationTimeoutMs = 2000;
        private const int ReachObservationPollIntervalMs = 150;
        private const int DismountWaitTimeoutMs = 2000;
        private const int DismountWaitPollIntervalMs = 100;
        private static readonly ushort[] HoldVKeys = { VirtualKeyV };

        private static readonly string S5DataPath = Path.Combine(
            AppContext.BaseDirectory, "Assets", "Data", "AdventureIndex", "QuestTracking", "quests_s5_full.json");
        private static readonly string AllBasicDataPath = Path.Combine(
            AppContext.BaseDirectory, "Assets", "Data", "AdventureIndex", "QuestTracking", "quests_all_basic.json");

        private enum QuestPacketKind
        {
            SyncTasks,
            DirtyTasks,
            Accepted,
            StepChanged,
            Completed,
        }

        private readonly struct QuestPacketMessage
        {
            public QuestPacketKind Kind { get; }
            public byte[]? Payload { get; }
            public int Arg1 { get; }
            public int Arg2 { get; }
            public int Arg3 { get; }

            public QuestPacketMessage(QuestPacketKind kind, byte[]? payload = null, int arg1 = 0, int arg2 = 0, int arg3 = 0)
            {
                Kind = kind;
                Payload = payload;
                Arg1 = arg1;
                Arg2 = arg2;
                Arg3 = arg3;
            }
        }

        private readonly IDpsEngine _engine;
        private readonly IPlayerStateService _playerState;
        private readonly ICaptureEngineService _capture;
        private readonly IMainInterfaceService _mainInterface;
        private readonly IForegroundInputGuard _inputGuard;
        private readonly IQuestTrackingVoiceService _voice;
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly CaptureBusinessLifecycleService _lifecycle;
        private readonly QuestTrackingState _state = new();
        private readonly object _gate = new();

        private readonly ConcurrentQueue<QuestPacketMessage> _packetQueue = new();
        private readonly SemaphoreSlim _packetSignal = new(0);
        private readonly CancellationTokenSource _workerCts = new();
        private readonly Task _workerTask;
        private readonly SemaphoreSlim _loadGate = new(1, 1);

        private QuestTrackingSnapshot _snapshot = new();
        private PlayerStateSnapshot _playerStateSnapshot;
        private bool _isRunning;
        private bool _disposed;
        private int _trackedQuestId;
        private int _vAttemptQuestId;
        private int _vAttemptStepId;
        private int _vFailureCount;
        private int _unreachableRemindedQuestId;
        private int _unreachableRemindedStepId;
        private bool _dismountKeySentForCurrentRide;
        private string _stoppedStatusText = "未启动";
        private string _transientStatus = string.Empty;
        private CancellationTokenSource? _runCts;
        private Task? _runTask;

        public QuestTrackingService(
            IDpsEngine engine,
            IPlayerStateService playerState,
            ICaptureEngineService capture,
            IMainInterfaceService mainInterface,
            IForegroundInputGuard inputGuard,
            IQuestTrackingVoiceService voice,
            IConfigService config,
            CaptureBusinessLifecycleService lifecycle,
            ILogService log)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _playerState = playerState ?? throw new ArgumentNullException(nameof(playerState));
            _capture = capture ?? throw new ArgumentNullException(nameof(capture));
            _mainInterface = mainInterface ?? throw new ArgumentNullException(nameof(mainInterface));
            _inputGuard = inputGuard ?? throw new ArgumentNullException(nameof(inputGuard));
            _voice = voice ?? throw new ArgumentNullException(nameof(voice));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
            _log = log ?? throw new ArgumentNullException(nameof(log));

            _playerStateSnapshot = _playerState.Current;
            _snapshot = BuildSnapshotLocked();

            _engine.SyncContainerDataReceived += OnSyncContainerDataReceived;
            _engine.SyncContainerDirtyDataReceived += OnSyncContainerDirtyDataReceived;
            _engine.QuestAccepted += OnQuestAccepted;
            _engine.QuestStepChanged += OnQuestStepChanged;
            _engine.QuestCompleted += OnQuestCompleted;
            _playerState.StateChanged += OnPlayerStateChanged;
            _lifecycle.Register(this);

            _workerTask = Task.Run(() => ProcessPacketLoopAsync(_workerCts.Token));
        }

        public AdventureModuleId ModuleId => AdventureModuleId.QuestTracking;
        public string DisplayName => "任务追踪";
        public string BusinessName => "任务追踪";

        public bool IsRunning
        {
            get { lock (_gate) return _isRunning; }
        }

        public QuestTrackingSnapshot Snapshot
        {
            get { lock (_gate) return _snapshot; }
        }

        public event Action<QuestTrackingSnapshot>? SnapshotChanged;

        public async Task<QuestDatasetLoadResult> LoadDatasetAsync(CancellationToken cancellationToken = default)
        {
            await _loadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                QuestCatalog catalog = await Task.Run(
                    () => QuestCatalogLoader.LoadFromFiles(S5DataPath, AllBasicDataPath),
                    cancellationToken).ConfigureAwait(false);

                lock (_gate)
                {
                    if (_disposed) throw new ObjectDisposedException(nameof(QuestTrackingService));
                    _state.SetCatalog(catalog);
                }
                PublishSnapshot();

                string message = $"加载成功：全量索引 {catalog.TotalQuestCount} 个任务，S5 完整任务 {catalog.S5QuestCount} 个 / {catalog.S5StepCount} 步";
                _log.LogDebug($"{LogPrefix} {message}（S5={S5DataPath}，全量={AllBasicDataPath}）");
                return new QuestDatasetLoadResult
                {
                    Success = true,
                    Message = message,
                    TotalQuestCount = catalog.TotalQuestCount,
                    S5QuestCount = catalog.S5QuestCount,
                    S5StepCount = catalog.S5StepCount,
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is InvalidDataException)
            {
                string message = $"加载任务数据失败：{ex.Message}";
                _log.LogWarning($"{LogPrefix} {message}");
                _log.LogDebug($"{LogPrefix} 加载任务数据异常堆栈：{ex}");
                return new QuestDatasetLoadResult { Success = false, Message = message };
            }
            finally
            {
                try { _loadGate.Release(); } catch (ObjectDisposedException) { }
            }
        }

        public bool SelectQuest(int questId)
        {
            bool changed;
            lock (_gate)
            {
                if (_disposed) return false;
                changed = _state.SelectQuest(questId);
                if (changed)
                {
                    _transientStatus = string.Empty;
                    _vAttemptQuestId = 0;
                    _vAttemptStepId = 0;
                    _vFailureCount = 0;
                }
            }
            if (changed) PublishSnapshot();
            return changed;
        }

        public Task<bool> StartAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(QuestTrackingService));
                if (_isRunning) return Task.FromResult(true);
            }

            if (!_capture.IsRunning)
                throw new InvalidOperationException("截图引擎未运行，请先启动截图引擎后再启动任务追踪。");
            if (!_mainInterface.ValidateTemplates(out _, out string templateError))
                throw new InvalidOperationException($"主界面判断模板不可用，无法启动任务追踪：{templateError}");

            CancellationTokenSource runCts = new();
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(QuestTrackingService));
                if (_isRunning) return Task.FromResult(true);
                _isRunning = true;
                _trackedQuestId = 0;
                _vAttemptQuestId = 0;
                _vAttemptStepId = 0;
                _vFailureCount = 0;
                _unreachableRemindedQuestId = 0;
                _unreachableRemindedStepId = 0;
                _dismountKeySentForCurrentRide = false;
                _transientStatus = string.Empty;
                _stoppedStatusText = "未启动";
                _runCts = runCts;
                var runToken = runCts.Token;
                _runTask = Task.Run(() => AutomationLoopAsync(runToken));
            }
            PublishSnapshot();
            _log.LogDebug($"{LogPrefix} 已启动：识别到当前任务且位于主界面时按住 V {ReadHoldKeyMs()}ms 追踪；战斗步骤骑乘时按 G 下车；连续 2 次未到达将语音提醒");
            return Task.FromResult(true);
        }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StopInternal("未启动", out _, out Task? runTask);
            if (runTask != null)
            {
                try { await runTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                catch (TimeoutException) { _log.LogDebug($"{LogPrefix} 停止等待自动化循环超时，已取消其令牌"); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { _log.LogDebug($"{LogPrefix} 停止自动化循环时出现异常：{ex.GetType().Name}: {ex.Message}"); }
            }
        }

        public bool StopForCaptureEngineStopped()
        {
            StopInternal("截图引擎已停止，模块已暂停", out _, out _);
            return true;
        }

        private void StopInternal(string stoppedStatusText, out CancellationTokenSource? cts, out Task? runTask)
        {
            bool wasRunning;
            lock (_gate)
            {
                wasRunning = _isRunning;
                cts = _runCts;
                runTask = _runTask;
                _runCts = null;
                _runTask = null;
                _isRunning = false;
                _transientStatus = string.Empty;
                _stoppedStatusText = stoppedStatusText;
            }

            if (cts != null)
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                ScheduleRunTokenDispose(cts, runTask);
            }
            if (wasRunning) PublishSnapshot();
        }

        private static void ScheduleRunTokenDispose(CancellationTokenSource cts, Task? runTask)
        {
            if (runTask == null || runTask.IsCompleted)
            {
                cts.Dispose();
                return;
            }
            _ = runTask.ContinueWith(_ =>
            {
                try { cts.Dispose(); } catch (ObjectDisposedException) { }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private void OnSyncContainerDataReceived(byte[] payload)
        {
            if (payload == null || payload.Length == 0) return;
            Enqueue(new QuestPacketMessage(QuestPacketKind.SyncTasks, payload));
        }

        private void OnSyncContainerDirtyDataReceived(byte[] payload)
        {
            if (payload == null || payload.Length == 0) return;
            Enqueue(new QuestPacketMessage(QuestPacketKind.DirtyTasks, payload));
        }

        private void OnQuestAccepted(QuestAcceptedEvent evt) =>
            Enqueue(new QuestPacketMessage(QuestPacketKind.Accepted, arg1: evt.QuestId));

        private void OnQuestStepChanged(QuestStepChangedEvent evt) =>
            Enqueue(new QuestPacketMessage(QuestPacketKind.StepChanged, arg1: evt.QuestId, arg2: evt.OldStepId, arg3: evt.NewStepId));

        private void OnQuestCompleted(QuestCompletedEvent evt) =>
            Enqueue(new QuestPacketMessage(QuestPacketKind.Completed, arg1: evt.QuestId));

        private void Enqueue(QuestPacketMessage message)
        {
            lock (_gate)
            {
                if (_disposed) return;
            }
            _packetQueue.Enqueue(message);
            try { _packetSignal.Release(); } catch (ObjectDisposedException) { }
        }

        private async Task ProcessPacketLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try { await _packetSignal.WaitAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }

                bool dirty = false;
                while (_packetQueue.TryDequeue(out var message))
                {
                    try
                    {
                        if (ProcessPacketMessage(message)) dirty = true;
                    }
                    catch (Exception ex)
                    {
                        _log.LogWarning($"{LogPrefix} 处理任务协议包异常（{message.Kind}）：{ex.GetType().Name}: {ex.Message}");
                        _log.LogDebug($"{LogPrefix} 处理任务协议包异常堆栈：{ex}");
                    }
                }
                if (dirty) PublishSnapshot();
            }
        }

        private bool ProcessPacketMessage(QuestPacketMessage message)
        {
            switch (message.Kind)
            {
                case QuestPacketKind.SyncTasks:
                {
                    if (message.Payload == null || !QuestProtoDecoder.TryDecodeSyncTaskEntries(message.Payload, out var entries))
                    {
                        _log.LogDebug($"{LogPrefix} 0x15 未找到任务容器或解码失败，保留现有任务状态");
                        return false;
                    }
                    lock (_gate)
                    {
                        if (_disposed) return false;
                        _state.ApplyFullSnapshot(entries);
                        _transientStatus = string.Empty;
                    }
                    _log.LogDebug($"{LogPrefix} 0x15 已接任务全量同步：{entries.Count} 条，当前任务={CurrentQuestIdDebug()}");
                    return true;
                }
                case QuestPacketKind.DirtyTasks:
                {
                    if (message.Payload == null || !QuestProtoDecoder.TryDecodeDirtyTaskQuestIds(message.Payload, out var ids) || ids.Count == 0)
                        return false;
                    lock (_gate)
                    {
                        if (_disposed) return false;
                        _state.ApplyDirtyQuestIds(ids);
                        _transientStatus = string.Empty;
                    }
                    _log.LogDebug($"{LogPrefix} 0x16 全量任务脏容器：{ids.Count} 个任务");
                    return true;
                }
                case QuestPacketKind.Accepted:
                {
                    lock (_gate)
                    {
                        if (_disposed) return false;
                        _state.ApplyAccepted(message.Arg1);
                        _transientStatus = string.Empty;
                    }
                    _log.LogDebug($"{LogPrefix} 0x4b 新任务加入 questId={message.Arg1}");
                    return true;
                }
                case QuestPacketKind.StepChanged:
                {
                    lock (_gate)
                    {
                        if (_disposed) return false;
                        _state.ApplyStepChanged(message.Arg1, message.Arg2, message.Arg3);
                        _transientStatus = string.Empty;
                    }
                    _log.LogDebug($"{LogPrefix} 0x4c 任务步骤切换 questId={message.Arg1} {message.Arg2} → {message.Arg3}");
                    return true;
                }
                case QuestPacketKind.Completed:
                {
                    lock (_gate)
                    {
                        if (_disposed) return false;
                        _state.ApplyCompleted(message.Arg1);
                        _transientStatus = string.Empty;
                    }
                    _log.LogDebug($"{LogPrefix} 0x4e 任务完成 questId={message.Arg1}，当前任务={CurrentQuestIdDebug()}");
                    return true;
                }
                default:
                    return false;
            }
        }

        private string CurrentQuestIdDebug()
        {
            lock (_gate) return _state.CurrentQuestId.ToString();
        }

        private void OnPlayerStateChanged(PlayerStateSnapshot state)
        {
            lock (_gate)
            {
                if (_disposed) return;
                _playerStateSnapshot = state;
            }
            PublishSnapshot();
        }

        private void PublishSnapshot()
        {
            QuestTrackingSnapshot snapshot;
            lock (_gate)
            {
                if (_disposed) return;
                _snapshot = BuildSnapshotLocked();
                snapshot = _snapshot;
            }
            try { SnapshotChanged?.Invoke(snapshot); }
            catch (Exception ex) { _log.LogDebug($"{LogPrefix} 快照通知异常：{ex.GetType().Name}: {ex.Message}"); }
        }

        private QuestTrackingSnapshot BuildSnapshotLocked() =>
            _state.BuildSnapshot(_playerStateSnapshot, BuildAutomationStatusLocked());

        private string BuildAutomationStatusLocked()
        {
            if (!_isRunning) return _stoppedStatusText;
            if (_state.Catalog == null) return "运行中：请先在界面点击「加载任务数据」";
            int currentId = _state.CurrentQuestId;
            if (currentId <= 0) return "运行中：等待抓包识别当前任务";
            if (IsUnreachableRemindedLocked(currentId)) return "连续 2 次长按 V 未到达，请手动前往";
            if (_trackedQuestId == currentId) return $"已追踪任务「{GetQuestNameLocked(currentId)}」";
            if (!string.IsNullOrEmpty(_transientStatus)) return _transientStatus;
            return $"已识别当前任务，等待主界面后按住 V {FormatSeconds(ReadHoldKeyMs())} 秒";
        }

        private bool IsUnreachableRemindedLocked(int questId) =>
            _unreachableRemindedQuestId == questId
            && _unreachableRemindedStepId == _state.CurrentStepId;

        private string GetQuestNameLocked(int questId)
        {
            if (_state.Catalog != null && _state.Catalog.TryGet(questId, out var def)) return def.Name;
            return $"#{questId}";
        }

        private async Task AutomationLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                if (!_capture.IsRunning)
                {
                    StopForCaptureEngineStopped();
                    break;
                }

                bool shouldCheck;
                int targetQuestId;
                int pollIntervalMs;
                lock (_gate)
                {
                    if (!_isRunning || _disposed) break;
                    pollIntervalMs = ReadPollIntervalMsLocked();
                    targetQuestId = _state.CurrentQuestId;
                    shouldCheck = _state.Catalog != null
                        && targetQuestId > 0
                        && _trackedQuestId != targetQuestId
                        && !IsUnreachableRemindedLocked(targetQuestId);
                }

                try
                {
                    // 需要战斗且正在骑乘时先下车等待步行确认；未就绪时本轮不按 V，避免骑乘状态按 V/继续战斗
                    bool dismountReady = await EnsureDismountedForCombatAsync(token).ConfigureAwait(false);
                    if (!dismountReady)
                    {
                        await Task.Delay(pollIntervalMs, token).ConfigureAwait(false);
                        continue;
                    }

                    if (shouldCheck)
                    {
                        await TryProcessQuestAsync(targetQuestId, token).ConfigureAwait(false);
                    }
                    else
                    {
                        ClearTransientStatus();
                    }

                    await Task.Delay(pollIntervalMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"{LogPrefix} 自动化循环异常：{ex.GetType().Name}: {ex.Message}");
                    _log.LogDebug($"{LogPrefix} 自动化循环异常堆栈：{ex}");
                    try { await Task.Delay(pollIntervalMs, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        /// <summary>
        /// 当前步骤需要战斗且抓包识别到骑乘状态时按一次 G 离开载具，并等待属性更新为步行。
        /// G 是切换键（再按会重新驾驶载具），因此每次骑乘状态只按一次，确认步行后才重新允许触发。
        /// 返回 true 表示当前无需下车或已确认步行，本轮可以继续执行主界面判断/按 V。
        /// </summary>
        private async Task<bool> EnsureDismountedForCombatAsync(CancellationToken token)
        {
            bool needsDismount;
            bool alreadyPressed;
            lock (_gate)
            {
                if (!_isRunning || _disposed) return false;
                bool isRiding = _playerStateSnapshot.IsRiding;
                if (!isRiding) _dismountKeySentForCurrentRide = false;
                bool needsCombat = _state.Catalog != null
                    && _state.CurrentQuestId > 0
                    && _state.CurrentStepNeedsCombat;
                needsDismount = needsCombat && isRiding;
                alreadyPressed = _dismountKeySentForCurrentRide;
            }

            if (!needsDismount) return true;
            if (alreadyPressed)
            {
                SetTransientStatus("已按 G，等待步行确认（不会重复按 G）…");
                return false;
            }

            if (token.IsCancellationRequested) return false;
            IntPtr hwnd = _capture.GameWindowHandle;
            if (hwnd == IntPtr.Zero)
            {
                SetTransientStatus("未找到游戏窗口句柄，无法按 G 离开载具");
                return false;
            }

            bool pressed;
            try
            {
                pressed = _inputGuard.TryPressKey(hwnd, VirtualKeyG, token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            if (token.IsCancellationRequested) return false;
            if (!pressed)
            {
                SetTransientStatus("按 G 离开载具失败，等待重试");
                return false;
            }

            bool accepted = false;
            lock (_gate)
            {
                if (!_isRunning || _disposed)
                {
                    _dismountKeySentForCurrentRide = false;
                }
                else
                {
                    _dismountKeySentForCurrentRide = true;
                    _transientStatus = "已按 G，等待步行确认（不会重复按 G）…";
                    accepted = true;
                }
            }
            if (!accepted) return false;

            PublishSnapshot();
            _log.LogDebug($"{LogPrefix} 当前步骤需要战斗且处于骑乘状态，已按 G 离开载具");

            bool walked = await WaitForWalkStateAsync(token).ConfigureAwait(false);
            if (!walked) return false;

            lock (_gate)
            {
                if (_isRunning && !_disposed && !_playerStateSnapshot.IsRiding)
                {
                    _dismountKeySentForCurrentRide = false;
                    _transientStatus = string.Empty;
                }
            }
            _log.LogDebug($"{LogPrefix} 已确认离开载具，恢复步行状态");
            PublishSnapshot();
            return true;
        }

        private async Task<bool> WaitForWalkStateAsync(CancellationToken token)
        {
            long deadline = Environment.TickCount64 + DismountWaitTimeoutMs;
            while (true)
            {
                bool riding;
                lock (_gate) riding = _playerStateSnapshot.IsRiding;
                if (!riding) return true;
                if (Environment.TickCount64 >= deadline) break;

                try { await Task.Delay(DismountWaitPollIntervalMs, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return false; }
            }

            _log.LogWarning($"{LogPrefix} 已按 G 离开载具，{DismountWaitTimeoutMs}ms 内未收到步行状态更新；保持等待且不会再次按 G，避免重新驾驶载具");
            return false;
        }

        private void ClearTransientStatus()
        {
            bool changed = false;
            lock (_gate)
            {
                if (_disposed || !_isRunning || _transientStatus.Length == 0) return;
                _transientStatus = string.Empty;
                changed = true;
            }
            if (changed) PublishSnapshot();
        }

        private async Task TryProcessQuestAsync(int targetQuestId, CancellationToken token)
        {
            if (token.IsCancellationRequested) return;

            using Mat? frame = _capture.CaptureOneFrame();
            if (frame == null || frame.Empty()) return;
            if (!_mainInterface.IsMainInterface(frame))
            {
                ClearTransientStatus();
                return;
            }
            if (token.IsCancellationRequested) return;

            IntPtr hwnd = _capture.GameWindowHandle;
            if (hwnd == IntPtr.Zero)
            {
                SetTransientStatus("未找到游戏窗口句柄，等待重试");
                return;
            }

            double? beforeDistance = null;
            int attemptStepId;
            lock (_gate)
            {
                if (!_isRunning || _disposed || _state.CurrentQuestId != targetQuestId) return;
                attemptStepId = _state.CurrentStepId;
                if (_vAttemptQuestId != targetQuestId || _vAttemptStepId != attemptStepId)
                {
                    _vAttemptQuestId = targetQuestId;
                    _vAttemptStepId = attemptStepId;
                    _vFailureCount = 0;
                }
                if (_state.TryGetCurrentTargetDistance(_playerStateSnapshot, out double distance) && distance >= 0)
                    beforeDistance = distance;
            }

            int holdMs = ReadHoldKeyMs();
            SetTransientStatus($"正在主界面按住 V {FormatSeconds(holdMs)} 秒…");
            try
            {
                using ForegroundInputLease? lease = _inputGuard.Acquire(hwnd, token, TimeSpan.FromSeconds(2));
                if (lease == null)
                {
                    if (!token.IsCancellationRequested) SetTransientStatus("未获取到前台输入许可，等待重试");
                    return;
                }
                bool ok = _inputGuard.TryHoldKeys(lease, HoldVKeys, holdMs, token);
                if (!ok)
                {
                    if (!token.IsCancellationRequested) SetTransientStatus("按住 V 未完成，等待重试");
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (token.IsCancellationRequested) return;

            // 没有目标坐标/跨场景的步骤无法判定是否到达：保持原有行为，按住 V 成功即视为已追踪
            if (!beforeDistance.HasValue)
            {
                MarkTracked(targetQuestId, holdMs, QuestReachCheckResult.Unknown);
                return;
            }

            SetTransientStatus("正在确认是否向任务目标接近…");
            QuestReachCheckResult outcome = await ObserveVProgressAsync(targetQuestId, attemptStepId, beforeDistance.Value, token).ConfigureAwait(false);
            if (outcome is QuestReachCheckResult.Unknown or QuestReachCheckResult.Progress or QuestReachCheckResult.Arrived)
            {
                MarkTracked(targetQuestId, holdMs, outcome);
                return;
            }

            int failures;
            lock (_gate)
            {
                if (!_isRunning || _disposed || _state.CurrentQuestId != targetQuestId || _state.CurrentStepId != attemptStepId) return;
                _vFailureCount++;
                failures = _vFailureCount;
            }

            if (QuestReachPolicy.ShouldAnnounceUnreachable(failures))
            {
                bool accepted = false;
                lock (_gate)
                {
                    if (!_disposed && _isRunning && _state.CurrentQuestId == targetQuestId && _state.CurrentStepId == attemptStepId)
                    {
                        _trackedQuestId = targetQuestId;
                        _unreachableRemindedQuestId = targetQuestId;
                        _unreachableRemindedStepId = attemptStepId;
                        _vFailureCount = 0;
                        _transientStatus = "连续 2 次长按 V 未到达，请手动前往";
                        accepted = true;
                    }
                }
                if (!accepted) return;

                _log.LogWarning($"{LogPrefix} 任务 questId={targetQuestId} 步骤 {attemptStepId} 连续 {failures} 次长按 V 未向目标接近，停止自动追踪并语音提醒手动前往");
                PublishSnapshot();
                try
                {
                    await _voice.PlayUnreachableReminderAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // 语音播放期间模块被停止：静默结束
                }
                return;
            }

            _log.LogDebug($"{LogPrefix} 任务 questId={targetQuestId} 步骤 {attemptStepId} 长按 V 后未向目标接近（第 {failures}/{QuestReachPolicy.RequiredConsecutiveFailures} 次），准备重试");
            SetTransientStatus($"长按 V 未向目标靠近（第 {failures}/{QuestReachPolicy.RequiredConsecutiveFailures} 次），准备重试");
        }

        /// <summary>按住 V 后在观察窗口内轮询角色与目标的水平距离，判断是否已到达/明显靠近。</summary>
        private async Task<QuestReachCheckResult> ObserveVProgressAsync(
            int targetQuestId,
            int attemptStepId,
            double beforeMeters,
            CancellationToken token)
        {
            long deadline = Environment.TickCount64 + ReachObservationTimeoutMs;
            while (true)
            {
                if (token.IsCancellationRequested) return QuestReachCheckResult.Unknown;

                double? currentDistance = null;
                lock (_gate)
                {
                    if (!_isRunning || _disposed) return QuestReachCheckResult.Unknown;
                    if (_state.CurrentQuestId != targetQuestId || _state.CurrentStepId != attemptStepId)
                        return QuestReachCheckResult.Unknown;
                    if (_state.TryGetCurrentTargetDistance(_playerStateSnapshot, out double distance))
                        currentDistance = distance;
                }
                if (!currentDistance.HasValue) return QuestReachCheckResult.Unknown;

                QuestReachCheckResult result = QuestReachPolicy.EvaluateVAttempt(beforeMeters, currentDistance.Value);
                if (result is QuestReachCheckResult.Progress or QuestReachCheckResult.Arrived) return result;
                if (Environment.TickCount64 >= deadline) return result;

                try { await Task.Delay(ReachObservationPollIntervalMs, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return QuestReachCheckResult.Unknown; }
            }
        }

        private void MarkTracked(int targetQuestId, int holdMs, QuestReachCheckResult outcome)
        {
            bool accepted = false;
            lock (_gate)
            {
                if (!_disposed && _isRunning && _state.CurrentQuestId == targetQuestId)
                {
                    _trackedQuestId = targetQuestId;
                    _vFailureCount = 0;
                    _transientStatus = string.Empty;
                    accepted = true;
                }
            }
            if (!accepted) return;

            string note = outcome switch
            {
                QuestReachCheckResult.Arrived => "，已到达目标附近",
                QuestReachCheckResult.Progress => "，已向目标靠近",
                _ => string.Empty,
            };
            _log.LogDebug($"{LogPrefix} 已在主界面按住 V {holdMs}ms 追踪任务 questId={targetQuestId}{note}");
            PublishSnapshot();
        }

        private void SetTransientStatus(string text)
        {
            bool changed = false;
            lock (_gate)
            {
                if (_disposed || !_isRunning) return;
                if (!string.Equals(_transientStatus, text, StringComparison.Ordinal))
                {
                    _transientStatus = text;
                    changed = true;
                }
            }
            if (changed) PublishSnapshot();
        }

        private int ReadHoldKeyMs()
        {
            var cfg = _config.Current.QuestTracking;
            int value = cfg?.HoldKeyMs ?? QuestTrackingConfig.DefaultHoldKeyMs;
            if (value <= 0) value = QuestTrackingConfig.DefaultHoldKeyMs;
            return Math.Clamp(value, QuestTrackingConfig.MinHoldKeyMs, QuestTrackingConfig.MaxHoldKeyMs);
        }

        private static string FormatSeconds(int milliseconds) =>
            (milliseconds / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

        private int ReadPollIntervalMsLocked()
        {
            var cfg = _config.Current.QuestTracking;
            int value = cfg?.MainInterfacePollIntervalMs ?? QuestTrackingConfig.DefaultMainInterfacePollIntervalMs;
            if (value <= 0) value = QuestTrackingConfig.DefaultMainInterfacePollIntervalMs;
            return Math.Clamp(value, QuestTrackingConfig.MinMainInterfacePollIntervalMs, QuestTrackingConfig.MaxMainInterfacePollIntervalMs);
        }

        public void Dispose()
        {
            CancellationTokenSource? runCts;
            Task? runTask;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _isRunning = false;
                runCts = _runCts;
                runTask = _runTask;
                _runCts = null;
                _runTask = null;
            }

            _lifecycle.Unregister(this);
            _engine.SyncContainerDataReceived -= OnSyncContainerDataReceived;
            _engine.SyncContainerDirtyDataReceived -= OnSyncContainerDirtyDataReceived;
            _engine.QuestAccepted -= OnQuestAccepted;
            _engine.QuestStepChanged -= OnQuestStepChanged;
            _engine.QuestCompleted -= OnQuestCompleted;
            _playerState.StateChanged -= OnPlayerStateChanged;

            if (runCts != null)
            {
                try { runCts.Cancel(); } catch (ObjectDisposedException) { }
                ScheduleRunTokenDispose(runCts, runTask);
            }
            try { _workerCts.Cancel(); } catch (ObjectDisposedException) { }
            try { _packetSignal.Release(); } catch (ObjectDisposedException) { }
            try { _workerTask.Wait(1000); } catch (Exception ex) { _log.LogDebug($"{LogPrefix} 等待协议处理线程退出异常：{ex.Message}"); }
            _packetSignal.Dispose();
            _workerCts.Dispose();
            _loadGate.Dispose();
        }
    }
}
