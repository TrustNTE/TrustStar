using System.Collections.Concurrent;
using OpenCvSharp;
using TrustStar.Models;
using TrustStar.Models.PlayerState;
using TrustStar.Models.Yiciyuan;
using TrustStar.Services.Capture;
using TrustStar.Services.ClickVerification;
using TrustStar.Services.InputGuard;
using TrustStar.Services.Interfaces;
using TrustStar.Services.MainInterface;
using TrustStar.Services.RealtimeTriggers;
using TrustStar.Services.SelfRescue;

namespace TrustStar.Services.Yiciyuan
{
    /// <summary>
    /// 游星岛 · 异次元惩戒自动化状态机（外部只读抓包 + 截图模板匹配 + 键鼠模拟，无注入、无 GameBridge）。
    ///
    /// 一轮流程（点「启动」后：不在开放时间先停在「等待开放时间」，到点进入判位）：
    ///   DecidingBranch（先判断是否在主界面，不在则自救后重判主界面）
    ///     ├─ 在 NPC 咪夏附近（距离 ≤ NpcArriveRadiusMeters）→ WaitingInteract
    ///     └─ 不在 NPC 附近 → NavigatingToNpc：统一活动导航
    ///            （按 ESC 前确认主界面 → 按 ESC → 前往嘉年华（图片+文字模板都在才点图片中心）
    ///              → 切换到异次元 → 异次元活动界面（仅判断）→ 立即前往
    ///              → 导航（稳定命中后再点，确认按钮消失为准，未消失 500ms 后重试 ≤2 次）
    ///              → 等待回到主界面（加载 3s 后检查，最长 12s，超时重跑整条导航）
    ///              → 获取坐标（无坐标短按 W 120ms 触发 attr52）+ 先跟随自动寻路，停住未到或未启动则 WASD 补齐
    ///              → 到达即停住角色/中断自动寻路）
    ///   → WaitingInteract（站在 NPC 咪夏旁边一圈内即可按 F，不需要交互模板；三条件见下）→ 按 F → Registering
    ///   → 抓包 0x08 1004452 读秒 → WaitingTeleportIn → 抓包 0x05 295 进场
    ///   → MovingToDummy（WASD 走到木桩）→ WaitingGameStart（抓包 1004453 开始）
    ///   → Fighting（1 技能 5250 脚踢 CD 好就放；2 技能 5251 拳打 120ms 连点；都 CD 左键普攻；静默挂机不输入）
    ///   → 抓包 1004454 结束 → WaitingGameEnd → 抓包 0x05 298 出场
    ///   → Cooldown（出场回固定点后 WASD 走回 NPC，到达后按报名冷却 150s 等待/直接回 WaitingInteract）→ …
    ///   按 F 前三条件必须同时满足：站在 NPC 咪夏旁边 + 报名内置 CD 已过 + 场地里没人（见 TickWaitingInteract / IsFieldOccupied）。
    /// </summary>
    public sealed class YiciyuanAutomationService : IYiciyuanAutomationService, ICaptureBusinessModule
    {
        private const int LoopIntervalMs = 50;
        private const long FrameStaleMs = 1500;
        private const string TriggerDemandOwner = "Yiciyuan";
        private const int TemplateConfirmHits = 2;
        private const int FPressIntervalMs = 1500;

        private const long NavStepTimeoutMs = 10000;
        private const long NavArrivalTimeoutMs = 60000;
        private const long ArrivalAutoNavGraceMs = 1200;   // 点「导航」后先给缺德地图一点启动时间，不抢着按 WASD
        private const long ArrivalAutoNavIdleMs = 900;     // 自动寻路停住这么久还没到 NPC，就改用 WASD 补齐
        private const long ArrivalStopSettleMs = 300;      // 到达 NPC 后短按 S 中断自动寻路，等待角色停稳再进入下一步
        private const int PositionTriggerHoldMs = 120;     // 无自身坐标时短按 W 的时长，用来触发 0x2E attr52 下发
        private const long PositionTriggerIntervalMs = 1200;
        private const long RegisterTimeoutMs = 4000;
        private const long FieldClearWaitTimeoutMs = 90000; // 按 F 被拒绝后等待本轮结束的最长时间（一轮约 60~75 秒）
        private const long TeleportInTimeoutMs = 15000;
        private const long TeleportLandingSettleMs = 800; // 0x05 落地后等传送/入场锁定结束再探测 WASD，避免第一脚被吞
        private const long WalkToDummyTimeoutMs = 20000;
        private const long GameStartTimeoutMs = 90000;
        private const long FightFallbackEndMs = 95000;
        private const long GameEndTimeoutMs = 30000;
        // 等待回到主界面：地图加载 3 秒后开始检查，最长 12 秒，超时重跑整条导航
        private const long NavReturnMainInitialWaitMs = 3000;
        private const long NavReturnMainTimeoutMs = 12000;
        // 点击「导航」前的稳定确认与点击后的效果校验（只确认按钮消失）：重试次数与冷却
        private const long NavStableBeforeClickMs = 450;
        private const int NavClickMaxRetries = 2;
        private const int NavClickRetryCooldownMs = 500;
        private const int NavEffectTimeoutMs = 2500;
        private const int NavFrameTimeoutMs = 1000;

        private const string DefaultOpenStart = "10:00";
        private const string DefaultOpenEnd = "24:00";
        private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

        private static readonly HashSet<string> WatchedMessageIds = new()
        {
            YiciyuanFacts.MsgCountdown,
            YiciyuanFacts.MsgStart,
            YiciyuanFacts.MsgEnd,
            YiciyuanFacts.MsgSettle,
            YiciyuanFacts.MsgNotInWaitStage,
            YiciyuanFacts.MsgRegisterCooldown,
        };

        /// <summary>前往 NPC 的活动导航步骤（按队列顺序执行）。</summary>
        private enum NavStep
        {
            /// <summary>按 ESC 打开活动入口面板（按键前确认主界面；不在主界面则退回判位先自救）。</summary>
            PressEscKey,

            /// <summary>前往嘉年华：Btu_Carnival_ActivityImage 与 Btu_Carnival_ActivityText 两个模板都在 → 点击图片中心。</summary>
            ClickCarnival,

            /// <summary>切换到异次元：点击 Btu_Carnival_YiciyuanTab 中心。</summary>
            ClickYiciyuanTab,

            /// <summary>仅判断：异次元活动界面（Btu_Carnival_YiciyuanPage，不点击不按键）。</summary>
            CheckYiciyuanPage,

            /// <summary>点击「立即前往」（Btu_Carnival_GoNow 中心）。</summary>
            ClickGoNow,

            /// <summary>点击「导航」（Btu_Carnival_Nav 中心）：稳定命中 0.45s 后点击，以按钮消失作为点击生效依据。</summary>
            ClickNav,

            /// <summary>等待回到主界面：点击导航后地图加载 3s 开始检查，最长 12s，超时重跑整条导航。</summary>
            WaitReturnMain,

            /// <summary>获取坐标（无坐标短按 W 120ms 触发 attr52）→ 自动寻路先跟随，停住未到或未启动用 WASD 补齐 → 到达 NPC。</summary>
            WalkToNpc,
        }

        private readonly IConfigService _config;
        private readonly IDpsEngine _dps;
        private readonly ICaptureEngineService _capture;
        private readonly IGameWindowBindingService _window;
        private readonly IForegroundInputGuard _guard;
        private readonly IClickEffectVerifier _clickVerifier;
        private readonly ICoordinateMapper _coordMapper;
        private readonly IPlayerStateService _playerState;
        private readonly CaptureBusinessLifecycleService _lifecycle;
        private readonly IMainInterfaceService _mainInterface;
        private readonly ISelfRescueService _selfRescue;
        private readonly ILogService _log;
        private readonly YiciyuanTemplateMatcher _matcher = new();
        private readonly YiciyuanWalkController _walker;

        private readonly object _gate = new();
        private readonly object _frameGate = new();
        private readonly object _reportGate = new();

        private readonly ConcurrentQueue<(string MessageId, string FirstArg, long AtMs)> _messageQueue = new();
        private readonly ConcurrentQueue<(TeleportNoticeEvent Evt, long AtMs)> _teleportQueue = new();

        // 「场地里有没有人」抓包判据：其他玩家最近坐标（0x06 快照 / 0x2d 增量）+ 木桩 attr 11 状态（抓包线程写，状态机线程读）
        private readonly ConcurrentDictionary<long, OtherPlayerTrack> _otherPlayers = new();
        private int _dummyEntityState;
        private long _lastOtherPlayerPruneAtMs;

        private readonly record struct OtherPlayerTrack(float X, float Z, bool HasPosition, long UpdatedAtMs);

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        // 本次运行的取消令牌：停止时取消，前台保护「暂停等待」立即返回 false，不会在停止后才把按键发出去
        private volatile CancellationTokenSource? _runCts;

        // 双缓冲复用 Mat：截图线程把最新标准 BGR 帧复制到 _pendingFrameMat，循环线程交换后匹配 _readyFrameMat
        private Mat? _pendingFrameMat;
        private Mat? _readyFrameMat;
        private long _pendingFrameAtMs;
        private long _readyFrameAtMs;
        // 帧序号单调递增：点击效果校验只接受点击后的新帧，避免拿点击前的缓存帧误判
        private long _frameSeq;
        private long _pendingFrameSeq;
        private long _readyFrameSeq;

        // 运行态
        private bool _isRunning;
        private YiciyuanState _state = YiciyuanState.Stopped;
        private YiciyuanBranch _branch = YiciyuanBranch.Unknown;
        private YiciyuanRunMode _mode = YiciyuanRunMode.AutoAttack;
        private string _farmModeText = AppConfig.YiciyuanFarmModeWeekly;
        private int _targetRounds; // 0 = 无限循环
        private long _stateEnteredAtMs;
        private int _round;
        private string _lastMessage = string.Empty;

        // ───────────── 执行统计与日志报告（_reportGate 保护）─────────────
        private bool _runStatsActive;
        private long _runStartedAtMs;
        private int _registerAttempts;
        private int _registerSuccesses;
        private int _registerFailures;
        private int _enteredFieldCount;
        private int _exitedFieldCount;
        private int _arrivedNpcCount;
        private int _nearbySamples;
        private int _nearbyTotal;
        private int _nearbyMax;
        private int _fieldTotal;
        private int _fieldMax;
        private long _lastPlayerCountSampleAtMs;
        private readonly List<string> _visitedMaps = new();
        private bool _cooldownArrivalLogged;

        // 导航计划
        private Queue<NavStep>? _navPlan;
        private long _navStepEnteredAtMs;
        private int _navHits;
        private int _navAttempt;
        // 点击「导航」后的效果校验状态：watch 非空表示点击已注入，正在按点击后的新帧确认按钮消失
        private ClickEffectWatch? _navClickWatch;
        private long _navStableSinceMs;
        private long _navStableLastFrameSeq;
        private bool _navHasClicked;
        private int _navClickRetries;
        private long _navNextClickAtMs;
        private bool _navVerifyNoFrameLogged;
        private readonly Dictionary<YiciyuanTemplateId, bool> _lastFoundById = new(); // 每个模板上次「找到了/没找到」的日志去重状态
        // WalkToNpc：先看缺德地图自动寻路有没有在带人走，停住后还没到 NPC 再用 WASD 补齐；到达后要中断自动寻路并停稳
        private bool _arrivalWatchInitialized;
        private float _arrivalWatchLastX;
        private float _arrivalWatchLastZ;
        private long _arrivalWatchLastMoveAtMs;
        private bool _walkOverrodeAutoNav;
        private bool _autoNavStopSent;
        private long _autoNavStopAtMs;
        private long _lastPositionTriggerAtMs;
        // 传送落地后先确认坐标刷新到落点（298 出场落点 / 295 进场落点），避免拿上一张地图的旧坐标开始走
        private bool _landingConfirmed;

        // 判位自救：不在主界面时调用 ISelfRescueService（其内部已复用 IMainInterfaceService 判断主界面），成功后重判主界面
        private Task<bool>? _mapRescueTask;
        private CancellationTokenSource? _mapRescueCts;
        private long _mainCheckMinFrameAtMs; // 自救完成后只认这个时间之后截到的新帧再判主界面，避免拿自救前的旧帧反复触发

        // 抓包事件时间戳（循环线程 DrainCaptureEvents 写入）
        private long _lastCountdownAtMs;
        private int _lastCountdownSeconds = -1;
        private long _lastStartAtMs;
        private long _lastEndAtMs;
        private long _lastNotInWaitAtMs;
        private volatile bool _fieldClearWaitActive;
        private volatile bool _fieldClearSeenEndStage;
        private long _fieldClearWaitSinceMs;
        private long _lastCooldownNoticeAtMs;
        private long _lastTeleportInAtMs;
        private long _lastTeleportOutAtMs;

        // 交互 / 攻击 / 冷却
        private long _lastFPressAtMs;
        private long _nextPressAllowedAtMs;
        private long _lastKickAtMs;
        private long _lastPunchAtMs;
        private long _lastLeftClickAtMs;
        private int _kickCasts;
        private int _punchCasts;
        private long _cooldownStartAtMs;

        // 等帧排障节流
        private long _lastWaitingFrameLogAtMs;
        private bool _openTimeParseWarned;

        public event Action? SnapshotChanged;

        public YiciyuanAutomationService(
            IConfigService config,
            IDpsEngine dps,
            ICaptureEngineService capture,
            IGameWindowBindingService window,
            IForegroundInputGuard guard,
            IClickEffectVerifier clickVerifier,
            ICoordinateMapper coordMapper,
            IPlayerStateService playerState,
            CaptureBusinessLifecycleService lifecycle,
            IMainInterfaceService mainInterface,
            ISelfRescueService selfRescue,
            ILogService log)
        {
            _config = config;
            _dps = dps;
            _capture = capture;
            _window = window;
            _guard = guard;
            _clickVerifier = clickVerifier;
            _coordMapper = coordMapper;
            _playerState = playerState;
            _lifecycle = lifecycle;
            _mainInterface = mainInterface;
            _selfRescue = selfRescue;
            _log = log;
            _walker = new YiciyuanWalkController(guard, playerState, log);

            _dps.ShowMessageReceived += OnShowMessage;
            _dps.TeleportNoticeReceived += OnTeleportNotice;
            _dps.OtherPlayerObserved += OnOtherPlayerObserved;
            _dps.EnemyEntityAttrsReceived += OnEnemyEntityAttrs;
            _dps.SceneContextReset += OnSceneContextReset;
            _capture.FrameMatCaptured += OnFrameCaptured;
            _lifecycle.Register(this);

            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => LoopAsync(_cts.Token));
        }

        public string BusinessName => "异次元惩戒";

        public bool IsRunning => _isRunning;

        public YiciyuanSnapshot Snapshot => BuildSnapshot();

        // ───────────── 启动 / 停止 / 生命周期 ─────────────

        public void Start()
        {
            long now = Environment.TickCount64;
            lock (_gate)
            {
                if (_isRunning) return;
                ResetRuntimeStateLocked(now);
                var cfg = _config.Current;
                _mode = ParseMode(cfg.YiciyuanRunMode);
                _farmModeText = NormalizeFarmMode(cfg.YiciyuanFarmMode);
                _targetRounds = ResolveTargetRounds(cfg, _farmModeText);
                _isRunning = true;
                _state = YiciyuanState.WaitingOpenWindow;
                _stateEnteredAtMs = now;
                _lastMessage = "已启动，等待开放时间";
                _runCts?.Cancel();
                _runCts = new CancellationTokenSource();
            }

            ClearQueues();
            BeginRunStats(now);
            _capture.SetTriggerDemand(TriggerDemandOwner, true);
            _log.LogInfo($"[异次元惩戒] 自动化已启动：模式={ModeText(_mode)}，执行模式={_farmModeText}，执行次数={(_targetRounds > 0 ? $"{_targetRounds} 次" : "无限循环")}");
            LogActionInfo("启动检查", now, "自动循环：判位 →（NPC 旁直接报名 / 活动导航到 NPC）→ 进场 → 木桩战斗 → 出场 → 回 NPC");
            RaiseSnapshotChanged();
        }

        public void Stop(string reason)
        {
            if (!_isRunning && _state == YiciyuanState.Stopped) return;
            StopInternal(YiciyuanState.Stopped, string.IsNullOrWhiteSpace(reason) ? "用户停止" : reason, warn: false);
        }

        /// <summary>截图引擎停止时统一终止本业务。</summary>
        public bool StopForCaptureEngineStopped()
        {
            bool wasRunning = _isRunning;
            if (wasRunning || _state != YiciyuanState.Stopped)
                StopInternal(YiciyuanState.Stopped, "截图引擎已停止", warn: false);
            return wasRunning;
        }

        private void Fault(string reason)
        {
            StopInternal(YiciyuanState.Faulted, reason, warn: true);
        }

        private void StopInternal(YiciyuanState terminalState, string reason, bool warn)
        {
            CancellationTokenSource? rescueCts;
            CancellationTokenSource? runCts;
            int round;
            int target;
            YiciyuanRunMode mode;
            string farmMode;
            lock (_gate)
            {
                _isRunning = false;
                _state = terminalState;
                _stateEnteredAtMs = Environment.TickCount64;
                _lastMessage = reason;
                _navPlan = null;
                ResetNavClickVerification();
                _cooldownStartAtMs = 0;
                round = _round;
                target = _targetRounds;
                mode = _mode;
                farmMode = _farmModeText;
                rescueCts = _mapRescueCts;
                _mapRescueCts = null;
                _mapRescueTask = null;
                runCts = _runCts;
                _runCts = null;
            }

            // 停止时取消进行中的自救流程与前台「暂停等待」
            try { rescueCts?.Cancel(); } catch { }
            try { runCts?.Cancel(); } catch { }
            // 取消后再释放走位租约：保证正在按住的 WASD 已经抬起，并取消临时置顶（不归还焦点）
            _walker.EndWalk();

            // 只撤销异次元惩戒自己的抓帧需求，实时触发等其他功能按各自来源登记/释放
            _capture.SetTriggerDemand(TriggerDemandOwner, false);

            if (warn) _log.LogWarning($"[异次元惩戒] 自动化已中止：{reason}");
            else _log.LogInfo($"[异次元惩戒] 已停止：{reason}");

            // 正常执行完、用户停止、截图引擎停止或异常中止：每次运行只生成一次报告
            var report = EndRunStats(round, target, mode, farmMode);
            if (report != null) WriteRunReport(report, reason);

            RaiseSnapshotChanged();
        }

        private void ResetRuntimeStateLocked(long now)
        {
            _walker.EndWalk();
            _state = YiciyuanState.WaitingOpenWindow;
            _stateEnteredAtMs = now;
            _branch = YiciyuanBranch.Unknown;
            _round = 0;
            _targetRounds = 0;
            _farmModeText = AppConfig.YiciyuanFarmModeWeekly;
            _kickCasts = 0;
            _punchCasts = 0;
            _navHits = 0;
            _navAttempt = 0;
            _navPlan = null;
            _navStepEnteredAtMs = 0;
            ResetNavClickVerification();
            _lastFoundById.Clear();
            _mapRescueTask = null;
            _mapRescueCts = null;
            _mainCheckMinFrameAtMs = 0;
            _lastCountdownAtMs = 0;
            _lastCountdownSeconds = -1;
            _lastStartAtMs = 0;
            _lastEndAtMs = 0;
            _lastNotInWaitAtMs = 0;
            _fieldClearWaitActive = false;
            _fieldClearSeenEndStage = false;
            _fieldClearWaitSinceMs = 0;
            _lastCooldownNoticeAtMs = 0;
            _lastTeleportInAtMs = 0;
            _lastTeleportOutAtMs = 0;
            _lastFPressAtMs = 0;
            _nextPressAllowedAtMs = 0;
            _lastKickAtMs = 0;
            _lastPunchAtMs = 0;
            _lastLeftClickAtMs = 0;
            _cooldownStartAtMs = 0;
            _lastWaitingFrameLogAtMs = 0;
            _openTimeParseWarned = false;
            _cooldownArrivalLogged = false;
            ResetWalkToNpcState();
            _landingConfirmed = false;
        }

        private void ClearQueues()
        {
            while (_messageQueue.TryDequeue(out _)) { }
            while (_teleportQueue.TryDequeue(out _)) { }
        }

        // ───────────── 抓包 / 帧事件（后台线程写入，只入队不处理）─────────────

        private void OnShowMessage(ShowMessageEvent message)
        {
            if (!_isRunning) return;
            string? id = message.MessageId;
            if (string.IsNullOrEmpty(id) || !WatchedMessageIds.Contains(id)) return;
            _messageQueue.Enqueue((id, message.FirstArg, Environment.TickCount64));
        }

        private void OnTeleportNotice(TeleportNoticeEvent evt)
        {
            if (!_isRunning) return;
            _teleportQueue.Enqueue((evt, Environment.TickCount64));
        }

        // 其他玩家观测不依赖是否正在运行：一直缓存最近坐标，启动后「场地里有没有人」立刻有判据
        private void OnOtherPlayerObserved(OtherPlayerObservedEvent evt)
        {
            long now = Environment.TickCount64;
            if (evt.HasPosition)
            {
                _otherPlayers[evt.Uuid] = new OtherPlayerTrack(evt.X, evt.Z, true, now);
            }
            else if (_otherPlayers.TryGetValue(evt.Uuid, out var cur))
            {
                // 不带坐标的 0x2d 增量只刷新存活时间，坐标沿用最近一次 attr 52
                _otherPlayers[evt.Uuid] = cur with { UpdatedAtMs = now };
            }

            if (_otherPlayers.Count >= 64 && now - _lastOtherPlayerPruneAtMs >= 5000)
            {
                _lastOtherPlayerPruneAtMs = now;
                foreach (var kv in _otherPlayers)
                {
                    if (now - kv.Value.UpdatedAtMs > 120_000)
                        _otherPlayers.TryRemove(kv.Key, out _);
                }
            }
        }

        // 木桩（UUID 19071040）实体状态 attr 11：9 结束阶段 / 12 出场阶段 / 0 清空
        private void OnEnemyEntityAttrs(EnemyEntityAttrEvent evt)
        {
            if (evt.Uuid != YiciyuanFacts.DummyUuid) return;
            _dummyEntityState = evt.State;
            if (evt.State == YiciyuanFacts.DummyStateEndStage || evt.State == YiciyuanFacts.DummyStateExitStage)
                _fieldClearSeenEndStage = true;
            if (_isRunning)
                _log.LogDebug($"[异次元惩戒] 木桩 19071040 attr11={evt.State}");
        }

        // 换场景 / 清空抓包后旧的玩家坐标与木桩状态作废
        private void OnSceneContextReset()
        {
            _walker.EndWalk();
            _otherPlayers.Clear();
            _dummyEntityState = 0;
        }

        private void OnFrameCaptured(Mat frame, long timestampMs)
        {
            if (!_isRunning || frame.Empty()) return;
            lock (_frameGate)
            {
                if (_pendingFrameMat is null
                    || _pendingFrameMat.Rows != frame.Rows
                    || _pendingFrameMat.Cols != frame.Cols
                    || _pendingFrameMat.Type() != frame.Type())
                {
                    _pendingFrameMat?.Dispose();
                    _pendingFrameMat = new Mat(frame.Rows, frame.Cols, frame.Type());
                }
                frame.CopyTo(_pendingFrameMat);
                _pendingFrameAtMs = timestampMs;
                _pendingFrameSeq = ++_frameSeq;
            }
        }

        private void SwapFrameIfPending()
        {
            lock (_frameGate)
            {
                if (_pendingFrameMat == null) return;
                (_pendingFrameMat, _readyFrameMat) = (_readyFrameMat, _pendingFrameMat);
                _readyFrameAtMs = _pendingFrameAtMs;
                _readyFrameSeq = _pendingFrameSeq;
            }
        }

        private Mat? CurrentFrame(long now, long minFrameAtMs = 0)
        {
            lock (_frameGate)
            {
                if (_readyFrameMat == null || now - _readyFrameAtMs > FrameStaleMs) return null;
                if (_readyFrameAtMs < minFrameAtMs) return null;
                return _readyFrameMat;
            }
        }

        /// <summary>取当前标准帧快照（带序号和截帧时间）；Mat 只在本次轮询调用期间使用。</summary>
        private bool TryGetFrameSnapshot(long now, out ClickFrameSnapshot snapshot)
        {
            lock (_frameGate)
            {
                if (_readyFrameMat == null || now - _readyFrameAtMs > FrameStaleMs)
                {
                    snapshot = default;
                    return false;
                }
                snapshot = new ClickFrameSnapshot(_readyFrameMat, _readyFrameSeq, _readyFrameAtMs);
                return true;
            }
        }

        // ───────────── 主循环 ─────────────

        private async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_isRunning) RunTick();
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"[异次元惩戒] 状态机循环异常：{ex.Message}");
                }

                try { await Task.Delay(LoopIntervalMs, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        private void RunTick()
        {
            long now = Environment.TickCount64;
            SwapFrameIfPending();
            DrainCaptureEvents();
            MaybeSampleActivityPlayers(now);

            switch (_state)
            {
                case YiciyuanState.WaitingOpenWindow: TickWaitingOpenWindow(now); break;
                case YiciyuanState.DecidingBranch: TickDecidingBranch(now); break;
                case YiciyuanState.NavigatingToNpc: TickNavigatingToNpc(now); break;
                case YiciyuanState.WaitingInteract: TickWaitingInteract(now); break;
                case YiciyuanState.Registering: TickRegistering(now); break;
                case YiciyuanState.WaitingTeleportIn: TickWaitingTeleportIn(now); break;
                case YiciyuanState.MovingToDummy: TickMovingToDummy(now); break;
                case YiciyuanState.WaitingGameStart: TickWaitingGameStart(now); break;
                case YiciyuanState.Fighting: TickFighting(now); break;
                case YiciyuanState.WaitingGameEnd: TickWaitingGameEnd(now); break;
                case YiciyuanState.Cooldown: TickCooldown(now); break;
                default: break;
            }
        }

        private void DrainCaptureEvents()
        {
            while (_messageQueue.TryDequeue(out var m))
            {
                switch (m.MessageId)
                {
                    case YiciyuanFacts.MsgCountdown:
                        _lastCountdownAtMs = m.AtMs;
                        _lastCountdownSeconds = int.TryParse(m.FirstArg, out int sec) ? sec : -1;
                        break;
                    case YiciyuanFacts.MsgStart:
                        _lastStartAtMs = m.AtMs;
                        break;
                    case YiciyuanFacts.MsgEnd:
                        _lastEndAtMs = m.AtMs;
                        break;
                    case YiciyuanFacts.MsgSettle:
                        _log.LogDebug("[异次元惩戒] 抓包 1004604（结算提示）");
                        break;
                    case YiciyuanFacts.MsgNotInWaitStage:
                        _lastNotInWaitAtMs = m.AtMs;
                        break;
                    case YiciyuanFacts.MsgRegisterCooldown:
                        _lastCooldownNoticeAtMs = m.AtMs;
                        break;
                }
            }

            while (_teleportQueue.TryDequeue(out var t))
            {
                bool? isEnter = ClassifyTeleport(t.Evt);
                if (isEnter == true)
                {
                    _lastTeleportInAtMs = t.AtMs;
                    _log.LogDebug($"[异次元惩戒] 抓包 0x05 进场传送(295)：落点 ({t.Evt.X:F2}, {t.Evt.Y:F2}, {t.Evt.Z:F2})");
                }
                else if (isEnter == false)
                {
                    _lastTeleportOutAtMs = t.AtMs;
                    _log.LogDebug($"[异次元惩戒] 抓包 0x05 出场传送(298)：落点 ({t.Evt.X:F2}, {t.Evt.Y:F2}, {t.Evt.Z:F2})");
                }
            }
        }

        /// <summary>0x05 传送分类：true=进场(295)、false=出场(298)、null=与异次元惩戒无关的传送。</summary>
        private static bool? ClassifyTeleport(TeleportNoticeEvent evt)
        {
            if (evt.HasTeleportType)
            {
                if (evt.TeleportType == YiciyuanFacts.TeleportTypeEnter) return true;
                if (evt.TeleportType == YiciyuanFacts.TeleportTypeExit) return false;
                return null;
            }
            if (evt.HasPosition && evt.SceneId == YiciyuanFacts.YouxingdaoSceneId)
            {
                // 没带类型时按落点就近判断
                double dIn = YiciyuanFacts.TeleportInPos.DistanceXZ(evt.X, evt.Z);
                double dOut = YiciyuanFacts.TeleportOutPos.DistanceXZ(evt.X, evt.Z);
                return dIn < dOut;
            }
            return null;
        }

        // ───────────── 状态：等待开放时间（北京时间，默认 10:00–24:00）─────────────

        private void TickWaitingOpenWindow(long now)
        {
            var (startMin, endMin, startText, endText) = GetOpenWindow();
            int minuteOfDay = BeijingMinuteOfDay();
            if (!IsInOpenWindow(minuteOfDay, startMin, endMin))
            {
                UpdateMessageIfChanged($"等待开放时间（北京时间 {startText}–{endText}）");
                return;
            }
            SetState(YiciyuanState.DecidingBranch, $"已进入开放时间（北京时间 {startText}–{endText}）");
        }

        private (int StartMin, int EndMin, string StartText, string EndText) GetOpenWindow()
        {
            var cfg = _config.Current;
            string startText = (cfg.YiciyuanOpenStart ?? string.Empty).Trim();
            string endText = (cfg.YiciyuanOpenEnd ?? string.Empty).Trim();
            bool okStart = TryParseTimeOfDay(startText, out int startMin);
            bool okEnd = TryParseTimeOfDay(endText, out int endMin);
            if (okStart && okEnd) return (startMin, endMin, startText, endText);

            if (!_openTimeParseWarned)
            {
                _openTimeParseWarned = true;
                _log.LogWarning($"[异次元惩戒] 开放时间格式无效（{startText}–{endText}），回退默认 {DefaultOpenStart}–{DefaultOpenEnd}");
            }
            return (10 * 60, 24 * 60, DefaultOpenStart, DefaultOpenEnd);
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

        private static int BeijingMinuteOfDay()
        {
            var bj = DateTimeOffset.UtcNow.ToOffset(BeijingOffset);
            return bj.Hour * 60 + bj.Minute;
        }

        private static bool IsInOpenWindow(int minuteOfDay, int startMin, int endMin)
        {
            if (startMin == endMin) return true;
            if (startMin < endMin) return minuteOfDay >= startMin && minuteOfDay < endMin;
            // 跨午夜（例如 20:00–04:00）
            return minuteOfDay >= startMin || minuteOfDay < endMin;
        }

        // ───────────── 状态：判位 ─────────────

        private void TickDecidingBranch(long now)
        {
            if (_mapRescueTask != null)
            {
                TickDecideSelfRescue(now);
                return;
            }

            // 先判主界面：不在主界面先自救，成功后重新判主界面，再判是否在 NPC 附近
            Mat? frame = CurrentFrame(now, _mainCheckMinFrameAtMs);
            if (frame == null)
            {
                LogWaitingFrameDebug(now, "判断是否在主界面");
                UpdateMessageIfChanged("等待截图帧…判断主界面");
                return;
            }

            if (!_mainInterface.IsMainInterface(frame))
            {
                StartDecideSelfRescue();
                return;
            }
            _mainCheckMinFrameAtMs = 0;

            // 主界面确认后再判是否在 NPC 旁边：有坐标按距离判断；尚未收到坐标时走活动导航，
            // 到「获取坐标」步骤再短按 W 触发 attr 52
            var st = _playerState.Current;
            bool nearNpc = st.HasPosition && IsNearNpc();
            lock (_gate) _branch = nearNpc ? YiciyuanBranch.InNpcRange : YiciyuanBranch.NotNearNpc;
            _navAttempt = 0;

            if (nearNpc)
            {
                SetState(YiciyuanState.WaitingInteract, "已在 NPC 咪夏附近");
                RecordArrivedNpc();
                LogActionInfo("到达 NPC 咪夏旁边（判位：已在附近）", now, "在 NPC 咪夏旁直接报名");
                return;
            }
            if (!st.HasPosition)
                _log.LogDebug("[异次元惩戒] 判位：已在主界面，尚未收到自身坐标，先按不在 NPC 旁处理并执行活动导航");
            StartNavigation();
        }

        /// <summary>判位发现不在主界面：启动一次 ISelfRescueService 自救，完成后回到 DecidingBranch 重新判断主界面。</summary>
        private void StartDecideSelfRescue()
        {
            _walker.EndWalk();
            CancellationTokenSource cts;
            lock (_gate)
            {
                cts = CancellationTokenSource.CreateLinkedTokenSource(_cts?.Token ?? CancellationToken.None);
                _mapRescueCts = cts;
            }
            _navHits = 0;
            _lastFoundById.Clear();
            _log.LogDebug("[异次元惩戒] 判位：不在主界面，开始执行自救流程");
            UpdateMessageIfChanged("不在主界面，正在自救…");
            try
            {
                _mapRescueTask = _selfRescue.RescueAsync(cts.Token);
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[异次元惩戒] 启动自救流程异常：{ex.GetBaseException().Message}");
                lock (_gate) { if (ReferenceEquals(_mapRescueCts, cts)) _mapRescueCts = null; }
                try { cts.Dispose(); } catch { }
                Fault("不在主界面，自救启动失败");
            }
        }

        private void TickDecideSelfRescue(long now)
        {
            if (!_mapRescueTask!.IsCompleted)
            {
                UpdateMessageIfChanged("不在主界面，正在自救…");
                return;
            }

            var finishedTask = _mapRescueTask;
            _mapRescueTask = null;
            CancellationTokenSource? rescueCts;
            lock (_gate)
            {
                rescueCts = _mapRescueCts;
                _mapRescueCts = null;
            }
            try { rescueCts?.Dispose(); } catch { }

            bool rescued;
            try { rescued = finishedTask.GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                _log.LogWarning($"[异次元惩戒] 自救流程异常：{ex.GetBaseException().Message}");
                rescued = false;
            }

            if (!_isRunning) return;

            if (!rescued)
            {
                Fault("不在主界面，自救失败或已取消");
                return;
            }

            _log.LogInfo("[异次元惩戒] 自救成功，已回到主界面");
            _log.LogDebug("[异次元惩戒] 自救完成，重新判断是否在主界面");
            UpdateMessageIfChanged("自救成功，重新判断主界面");
            // 自救期间可能残留旧帧：只认自救结束之后截到的新帧再判一次主界面
            _mainCheckMinFrameAtMs = Environment.TickCount64;
        }

        // ───────────── 状态：活动导航（ESC → 前往嘉年华 → 异次元 → 立即前往 → 导航 → 回主界面 → 走向 NPC）─────────────

        /// <summary>
        /// 不在 NPC 附近时的统一导航步骤：按 ESC 打开活动入口 → 前往嘉年华 → 切换到异次元 → 异次元活动界面
        /// → 立即前往 → 导航 → 等待回到主界面 → 获取坐标并走向 NPC 咪夏。各步骤内部按画面状态可跳过已走过的步骤，重试时不会重复按 ESC。
        /// </summary>
        private static Queue<NavStep> BuildNavPlan() => new(new[]
        {
            NavStep.PressEscKey,
            NavStep.ClickCarnival,
            NavStep.ClickYiciyuanTab,
            NavStep.CheckYiciyuanPage,
            NavStep.ClickGoNow,
            NavStep.ClickNav,
            NavStep.WaitReturnMain,
            NavStep.WalkToNpc,
        });

        private void StartNavigation()
        {
            long now = Environment.TickCount64;
            _navAttempt++;
            _navPlan = BuildNavPlan();
            _navHits = 0;
            _lastFoundById.Clear();
            _navStepEnteredAtMs = now;
            ResetNavClickVerification();
            ResetWalkToNpcState();

            SetState(YiciyuanState.NavigatingToNpc, "不在 NPC 附近：ESC → 前往嘉年华 → 异次元 → 立即前往 → 导航 → 回到主界面 → 走向 NPC");
            _log.LogDebug($"[异次元惩戒] 导航计划：{string.Join(" → ", _navPlan.Select(DescribeNavStep))}");
        }

        private void TickNavigatingToNpc(long now)
        {
            if (_navPlan == null || _navPlan.Count == 0)
            {
                SetState(YiciyuanState.DecidingBranch, "导航步骤已走完，重新判位");
                return;
            }

            NavStep step = _navPlan.Peek();

            // WaitReturnMain（12s）与 WalkToNpc（60s）在各自步骤内按专用超时处理，其余步骤统一 10s
            if (step is not (NavStep.WaitReturnMain or NavStep.WalkToNpc)
                && now - _navStepEnteredAtMs > NavStepTimeoutMs)
            {
                if (_navAttempt < 2)
                {
                    _log.LogWarning($"[异次元惩戒] 导航步骤「{DescribeNavStep(step)}」超时，重试整条导航");
                    StartNavigation();
                    return;
                }
                Fault($"导航步骤超时：{DescribeNavStep(step)}");
                return;
            }

            switch (step)
            {
                case NavStep.PressEscKey:
                    TickPressEscKey(now);
                    break;

                case NavStep.ClickCarnival:
                    TickClickCarnival(now);
                    break;

                case NavStep.ClickYiciyuanTab:
                    TickClickYiciyuanTab(now);
                    break;

                case NavStep.CheckYiciyuanPage:
                    TickCheckNavTemplate(now, YiciyuanTemplateId.YiciyuanPage, "异次元活动界面");
                    break;

                case NavStep.ClickGoNow:
                    TickClickNavTemplate(now, YiciyuanTemplateId.GoNow, "立即前往");
                    break;

                case NavStep.ClickNav:
                    TickClickNavWithVerification(now);
                    break;

                case NavStep.WaitReturnMain:
                    TickWaitReturnMain(now);
                    break;

                case NavStep.WalkToNpc:
                    TickWalkToNpc(now);
                    break;
            }
        }

        /// <summary>
        /// 按 ESC 打开活动入口面板：先确认主界面（不在主界面则退回判位先自救），
        /// 再统一走 IForegroundInputGuard 按 ESC（临时置顶后立即释放，不长期占用）。
        /// 画面里已经能看到嘉年华入口或异次元活动界面时跳过按 ESC（面板已经开着，再按会把面板关掉）。
        /// </summary>
        private void TickPressEscKey(long now)
        {
            Mat? frame = CurrentFrame(now, _mainCheckMinFrameAtMs);
            if (frame == null)
            {
                LogWaitingFrameDebug(now, "按 ESC 键");
                UpdateMessageIfChanged("等待截图帧…");
                return;
            }

            // 反应式：面板已经开着（能看到嘉年华入口或异次元活动界面）→ 不再按 ESC，直接进下一步
            if (IsTemplateVisible(YiciyuanTemplateId.YiciyuanPage, now, out _)
                || TryMatchCarnivalEntry(frame, out _, out _))
            {
                _log.LogDebug("[异次元惩戒] 活动面板已经打开，跳过按 ESC 键");
                AdvanceNavStep(now, string.Empty, isAction: false);
                return;
            }

            // 按 ESC 前确认主界面；不在主界面时退回判位，由判位流程先自救再重新判断是否在 NPC 附近
            if (!_mainInterface.IsMainInterface(frame))
            {
                _log.LogDebug("[异次元惩戒] 按 ESC 前不在主界面，退回判位先自救");
                SetState(YiciyuanState.DecidingBranch, "不在主界面，返回判位自救");
                return;
            }

            _navHits++;
            if (_navHits < TemplateConfirmHits) return;

            if (!PressEscKey()) return;
            AdvanceNavStep(now, "按 ESC 键", isAction: true);
        }

        /// <summary>
        /// 按 ESC 键打开活动入口面板：统一走 IForegroundInputGuard（已在前台直接按；不在前台按设置页策略暂停等待或临时置顶，
        /// 动作结束立即释放临时置顶，不归还焦点）。返回 false 表示这次没按出去，不推进导航步骤。
        /// </summary>
        private bool PressEscKey()
        {
            IntPtr hwnd = _window.Handle;
            if (hwnd == IntPtr.Zero)
            {
                _log.LogDebug("[异次元惩戒] 按 ESC 键前未绑定游戏窗口句柄，无法按键");
                return false;
            }

            return _guard.TryPressKey(hwnd, YiciyuanFacts.EscKeyVirtualKey, RunToken);
        }

        /// <summary>
        /// 前往嘉年华：ROI 内「图片_嘉年华活动」和「文字_嘉年华活动」两个模板都命中才算找到，连续命中 2 次后点击图片中心。
        /// 已经在异次元活动界面（例如重试时画面已走到下一步）直接跳过，不重复点。
        /// </summary>
        private void TickClickCarnival(long now)
        {
            if (IsTemplateVisible(YiciyuanTemplateId.YiciyuanPage, now, out _))
            {
                _log.LogDebug("[异次元惩戒] 已在异次元活动界面，跳过前往嘉年华");
                AdvanceNavStep(now, string.Empty, isAction: false);
                return;
            }

            Mat? frame = CurrentFrame(now);
            if (frame == null)
            {
                LogWaitingFrameDebug(now, "前往嘉年华");
                UpdateMessageIfChanged("等待截图帧…");
                return;
            }

            if (!EnsureNavTemplateReady(YiciyuanTemplateId.CarnivalImage)
                || !EnsureNavTemplateReady(YiciyuanTemplateId.CarnivalText))
                return;

            if (!TryMatchCarnivalEntry(frame, out var imageMatch, out _))
            {
                _navHits = 0;
                return;
            }

            _navHits++;
            if (_navHits < TemplateConfirmHits) return;

            if (!ClickMatch(imageMatch!)) return;
            AdvanceNavStep(now, "前往嘉年华", isAction: true);
        }

        /// <summary>
        /// 同一个画面里同时匹配嘉年华入口的图片模板和文字模板（两个模板的「找到了/没找到」各记一条 DEBUG），
        /// 两个都命中才返回 true，imageMatch 输出图片模板的命中位置（点击图片中心用）。
        /// </summary>
        private bool TryMatchCarnivalEntry(Mat frame, out TemplateMatchResult? imageMatch, out TemplateMatchResult? textMatch)
        {
            imageMatch = null;
            textMatch = null;
            var imageDef = YiciyuanTemplateCatalog.Find(YiciyuanTemplateId.CarnivalImage);
            var textDef = YiciyuanTemplateCatalog.Find(YiciyuanTemplateId.CarnivalText);
            if (imageDef == null || textDef == null) return false;

            var image = _matcher.Match(frame, YiciyuanTemplateId.CarnivalImage, out double imageScore);
            LogTemplateCheckDebug(imageDef, image != null, imageScore);
            var text = _matcher.Match(frame, YiciyuanTemplateId.CarnivalText, out double textScore);
            LogTemplateCheckDebug(textDef, text != null, textScore);

            if (image == null || text == null) return false;
            imageMatch = image;
            textMatch = text;
            return true;
        }

        /// <summary>
        /// 切换到异次元：点击 Btu_Carnival_YiciyuanTab 中心。已经在异次元活动界面（Btu_Carnival_YiciyuanPage 可见）时直接跳过。
        /// </summary>
        private void TickClickYiciyuanTab(long now)
        {
            if (IsTemplateVisible(YiciyuanTemplateId.YiciyuanPage, now, out _))
            {
                _log.LogDebug("[异次元惩戒] 已在异次元活动界面，跳过切换到异次元");
                AdvanceNavStep(now, string.Empty, isAction: false);
                return;
            }
            TickClickNavTemplate(now, YiciyuanTemplateId.YiciyuanTab, "切换到异次元");
        }

        /// <summary>在模板 ROI 内找到 → 点击模板中心坐标 → 记 info 日志 → 进入下一步。</summary>
        private void TickClickNavTemplate(long now, YiciyuanTemplateId id, string infoText)
        {
            if (!TryFindNavTemplate(now, id, out var match)) return;

            _navHits++;
            if (_navHits < TemplateConfirmHits) return;

            // 前台保护拦截 / 点击未发出去时不推进步骤，下一帧再试
            if (!ClickMatch(match)) return;
            AdvanceNavStep(now, infoText, isAction: true);
        }

        /// <summary>在模板 ROI 内找到 → 仅判断不点击 → 记 info 日志 → 进入下一步。</summary>
        private void TickCheckNavTemplate(long now, YiciyuanTemplateId id, string infoText)
        {
            if (!TryFindNavTemplate(now, id, out _)) return;

            _navHits++;
            if (_navHits < TemplateConfirmHits) return;

            AdvanceNavStep(now, infoText, isAction: false);
        }

        /// <summary>
        /// 点击「导航」：
        /// 1) 导航按钮连续稳定命中约 0.45s 后再点击，避免面板刚出现/地图过渡时点击被吞；
        /// 2) 点击注入后用点击后的新帧确认「导航按钮消失」（连续 2 帧），不再要求坐标或位移；
        /// 3) 超时先复核：按钮已消失按成功推进；按钮仍在且未超过 2 次重试则 500ms 后重试。
        /// </summary>
        private void TickClickNavWithVerification(long now)
        {
            if (_navClickWatch != null)
            {
                PollNavClickVerification(now);
                return;
            }
            if (now < _navNextClickAtMs) return;

            var def = YiciyuanTemplateCatalog.Find(YiciyuanTemplateId.Nav);
            if (def == null || !EnsureNavTemplateReady(YiciyuanTemplateId.Nav)) return;
            if (!TryGetFrameSnapshot(now, out var snapshot))
            {
                LogWaitingFrameDebug(now, "点击导航按钮");
                UpdateMessageIfChanged("等待截图帧…");
                return;
            }

            var match = _matcher.Match(snapshot.Frame, YiciyuanTemplateId.Nav, out double bestScore);
            LogTemplateCheckDebug(def, match != null, bestScore);

            if (match == null)
            {
                _navStableSinceMs = 0;
                _navStableLastFrameSeq = 0;
                _navHits = 0;
                if (_navHasClicked)
                {
                    // 已注入过点击，重试等待期间按钮消失：按点击生效推进
                    _log.LogDebug("[异次元惩戒] 「导航」按钮已消失，按点击已生效推进");
                    AdvanceNavStep(now, "缺德地图为您导航", isAction: true);
                }
                return;
            }

            if (_navStableSinceMs == 0 || _navStableLastFrameSeq != snapshot.Sequence)
            {
                if (_navStableSinceMs == 0) _navStableSinceMs = now;
                _navStableLastFrameSeq = snapshot.Sequence;
            }
            _navHits++;

            // 首次点击前需按钮稳定 0.4–0.5s；超时重试已确认过界面，冷却结束即可按最新坐标重点
            if (!_navHasClicked && now - _navStableSinceMs < NavStableBeforeClickMs) return;

            if (!ClickMatch(match))
            {
                // 注入未确认（前台拦截/坐标校验失败/注入失败）时不推进，也不在下一帧立刻狂点
                _navStableSinceMs = 0;
                _navStableLastFrameSeq = 0;
                _navHits = 0;
                _navNextClickAtMs = now + NavClickRetryCooldownMs;
                return;
            }

            _navHasClicked = true;
            _navClickWatch = _clickVerifier.Begin(BuildNavEffectSpec(), snapshot.Sequence, Environment.TickCount64);
            _navVerifyNoFrameLogged = false;
            _navStepEnteredAtMs = Environment.TickCount64;
            _log.LogDebug($"[异次元惩戒] 「导航」点击已注入（重试 {_navClickRetries}/{NavClickMaxRetries}），等待新帧确认按钮消失（基准帧={snapshot.Sequence}，超时={NavEffectTimeoutMs}ms，帧停滞阈值={NavFrameTimeoutMs}ms）");
        }

        private void PollNavClickVerification(long now)
        {
            var watch = _navClickWatch;
            if (watch == null) return;

            ClickFrameSnapshot? snapshot = TryGetFrameSnapshot(now, out var current) ? current : null;
            switch (watch.Poll(snapshot, now))
            {
                case ClickEffectPollResult.Pending:
                    return;

                case ClickEffectPollResult.Cancelled:
                    _navClickWatch = null;
                    return;

                case ClickEffectPollResult.Confirmed:
                    _navClickWatch = null;
                    _navClickRetries = 0;
                    _navNextClickAtMs = 0;
                    _log.LogDebug($"[异次元惩戒] 「导航」点击效果已确认：按钮已消失（耗时约 {now - watch.ClickCompletedAtMs}ms）");
                    AdvanceNavStep(now, "缺德地图为您导航", isAction: true);
                    return;

                case ClickEffectPollResult.NoNewFrame:
                    // 帧流停滞时暂停重试并报错，不因拿不到校验帧而反复盲点
                    if (!_navVerifyNoFrameLogged)
                    {
                        _navVerifyNoFrameLogged = true;
                        _log.LogWarning("[异次元惩戒] 「导航」点击效果校验等待新帧超时（截图帧停滞），已暂停重试，等待新帧恢复");
                    }
                    return;

                case ClickEffectPollResult.TimedOut:
                    _navClickWatch = null;
                    _log.LogWarning("[异次元惩戒] 点击「导航」后效果校验超时（按钮未消失），开始重试前复核");
                    RecheckBeforeNavClickRetry(now);
                    return;
            }
        }

        private ClickEffectSpec BuildNavEffectSpec()
        {
            // 点击注入已由前台保护确认；游戏响应偏慢时坐标/位移可能晚于按钮消失，这里只以按钮消失为准
            return new ClickEffectSpec(
                "导航按钮消失",
                frame => _matcher.Match(frame, YiciyuanTemplateId.Nav) == null,
                timeoutMs: NavEffectTimeoutMs,
                frameTimeoutMs: NavFrameTimeoutMs,
                confirmFrames: TemplateConfirmHits);
        }

        /// <summary>
        /// 重试前复核：仍在当前导航步骤、有新鲜帧；按钮已消失则按生效推进，
        /// 按钮仍在且未超过 2 次重试则 500ms 后重试点击。
        /// </summary>
        private void RecheckBeforeNavClickRetry(long now)
        {
            if (!_isRunning) return;
            if (_navPlan == null || _navPlan.Count == 0 || _navPlan.Peek() != NavStep.ClickNav)
            {
                _log.LogDebug("[异次元惩戒] 导航点击复核：当前步骤已变化，不再重试原点击");
                return;
            }
            if (!TryGetFrameSnapshot(now, out var snapshot))
            {
                _log.LogDebug("[异次元惩戒] 导航点击复核：暂无新鲜截图帧，不重击原坐标");
                _navNextClickAtMs = now + NavClickRetryCooldownMs;
                return;
            }

            var def = YiciyuanTemplateCatalog.Find(YiciyuanTemplateId.Nav);
            if (def == null || !EnsureNavTemplateReady(YiciyuanTemplateId.Nav)) return;
            var navMatch = _matcher.Match(snapshot.Frame, YiciyuanTemplateId.Nav, out double bestScore);
            LogTemplateCheckDebug(def, navMatch != null, bestScore);
            if (navMatch == null)
            {
                _log.LogDebug("[异次元惩戒] 导航点击复核：按钮已消失，按点击已生效推进");
                AdvanceNavStep(now, "缺德地图为您导航", isAction: true);
                return;
            }

            if (_navClickRetries >= NavClickMaxRetries)
            {
                _log.LogWarning($"[异次元惩戒] 导航点击复核：已重试 {_navClickRetries} 次仍未生效，转入状态恢复");
                RestartNavigationOrFault("点击「导航」效果校验超时（已重试）");
                return;
            }

            _navClickRetries++;
            _navStableSinceMs = 0;
            _navStableLastFrameSeq = 0;
            _navNextClickAtMs = now + NavClickRetryCooldownMs;
            _navStepEnteredAtMs = now;
            _log.LogDebug($"[异次元惩戒] 导航点击复核：仍停留原界面且导航按钮存在，{NavClickRetryCooldownMs}ms 后重试点击（第 {_navClickRetries}/{NavClickMaxRetries} 次）");
        }

        private void RestartNavigationOrFault(string reason)
        {
            if (_navAttempt < 2)
            {
                _log.LogWarning($"[异次元惩戒] {reason}，重试整条导航");
                StartNavigation();
                return;
            }
            Fault(reason);
        }

        private void ResetNavClickVerification()
        {
            try { _navClickWatch?.Cancel(); } catch { }
            _navClickWatch = null;
            _navStableSinceMs = 0;
            _navStableLastFrameSeq = 0;
            _navHasClicked = false;
            _navClickRetries = 0;
            _navNextClickAtMs = 0;
            _navVerifyNoFrameLogged = false;
        }

        /// <summary>
        /// 导航步骤公共的模板检查：模板缺失记错误日志并中止；写 debug「找到了 / 未找到」；
        /// 命中返回 true（match 非空）；未命中把 _navHits 清零返回 false。
        /// </summary>
        private bool TryFindNavTemplate(long now, YiciyuanTemplateId id, out TemplateMatchResult match)
        {
            match = null!;
            var def = YiciyuanTemplateCatalog.Find(id);
            if (def == null)
            {
                _log.LogDebug($"[异次元惩戒] 模板未定义：{id}");
                Fault("模板未定义，自动化已中止");
                return false;
            }

            if (!EnsureNavTemplateReady(id)) return false;

            Mat? frame = CurrentFrame(now);
            if (frame == null)
            {
                LogWaitingFrameDebug(now, $"模板 {def.FileName}");
                UpdateMessageIfChanged("等待截图帧…");
                return false;
            }

            var result = _matcher.Match(frame, id, out double bestScore);
            LogTemplateCheckDebug(def, result != null, bestScore);

            if (result == null)
            {
                _navHits = 0;
                return false;
            }

            match = result;
            return true;
        }

        /// <summary>模板文件缺失时记错误日志并中止自动化；就绪返回 true。</summary>
        private bool EnsureNavTemplateReady(YiciyuanTemplateId id)
        {
            if (_matcher.IsAvailable(id)) return true;
            var def = YiciyuanTemplateCatalog.Find(id);
            if (def != null) LogTemplateMissing(def);
            Fault("模板文件缺失，无法继续导航");
            return false;
        }

        private void LogTemplateMissing(YiciyuanTemplateDef def)
        {
            _log.LogError("[异次元惩戒] 模板文件缺失，自动化流程已停止。");
            _log.LogDebug($"[异次元惩戒] 缺失模板：{def.FileName}（{def.Description}），路径 {YiciyuanTemplateCatalog.FullPathOf(def)}");
        }

        /// <summary>debug 日志「找到了没有找到？」——每个模板单独去重，命中 / 未找到状态变化时才记一条，避免 20fps 刷屏。</summary>
        private void LogTemplateCheckDebug(YiciyuanTemplateDef def, bool found, double bestScore)
        {
            if (_lastFoundById.TryGetValue(def.Id, out bool last) && last == found) return;
            _lastFoundById[def.Id] = found;
            if (found)
                _log.LogDebug($"[异次元惩戒] 找到了模板：{def.FileName}（相似度 {bestScore:F2}）");
            else
                _log.LogDebug($"[异次元惩戒] 没有找到模板：{def.FileName}（最高相似度 {bestScore:F2}）");
        }

        /// <summary>
        /// 导航确认后等待地图加载并回到主界面：前 3s 只等待，之后每 tick 用自救结束后截到的新帧判主界面，最长 12s；
        /// 超时重跑整条导航（回到按 ESC）。
        /// </summary>
        private void TickWaitReturnMain(long now)
        {
            long elapsed = now - _navStepEnteredAtMs;
            if (elapsed > NavReturnMainTimeoutMs)
            {
                RestartNavigationOrFault("等待回到主界面超时");
                return;
            }

            if (elapsed < NavReturnMainInitialWaitMs)
            {
                UpdateMessageIfChanged("等待地图加载回到主界面…");
                return;
            }

            Mat? frame = CurrentFrame(now, _navStepEnteredAtMs);
            if (frame == null)
            {
                LogWaitingFrameDebug(now, "等待回到主界面");
                UpdateMessageIfChanged("等待地图加载回到主界面…");
                return;
            }

            if (_mainInterface.IsMainInterface(frame))
            {
                _log.LogDebug($"[异次元惩戒] 已回到主界面（等待 {elapsed}ms），开始获取自身坐标并走向 NPC 咪夏");
                AdvanceNavStep(now, string.Empty, isAction: false);
                return;
            }

            UpdateMessageIfChanged("等待地图加载回到主界面…");
        }

        /// <summary>
        /// 获取自身坐标并走向 NPC 咪夏：
        /// 无坐标 → 每 1.2s 短按 W 120ms 触发 0x2E attr 52；有坐标 → 先跟随缺德地图自动寻路，
        /// 未启动/中途停住/未到 → WASD 闭环补齐；到达 NPC 半径后停住角色（短按 S 中断自动寻路）再进入交互等待。
        /// </summary>
        private void TickWalkToNpc(long now)
        {
            var st = _playerState.Current;

            // 自动寻路停步按 2.5m 交互圈接收；WASD 主动补位时收步到 1.8m，避免停在交互圈边缘
            double stopRadius = _walkOverrodeAutoNav
                ? YiciyuanFacts.NpcWalkStopRadiusMeters
                : YiciyuanFacts.NpcArriveRadiusMeters;
            if (st.HasPosition && IsNearNpc(stopRadius))
            {
                if (_walkOverrodeAutoNav)
                {
                    _navPlan = null;
                    SetState(YiciyuanState.WaitingInteract, "已到达 NPC 咪夏旁");
                    RecordArrivedNpc();
                    LogActionInfo("到达 NPC 咪夏旁边", now, "在 NPC 咪夏旁直接报名");
                    return;
                }

                // 自动寻路把人带到了 NPC 旁：停住角色，避免自动寻路继续把人带离 NPC
                if (!_autoNavStopSent)
                {
                    if (!TryPressKey(YiciyuanFacts.WalkBackKeyVirtualKey)) return;
                    _autoNavStopSent = true;
                    _autoNavStopAtMs = now;
                    _log.LogDebug("[异次元惩戒] 自动寻路已到 NPC 咪夏旁，短按 S 停止角色");
                    return;
                }
                if (now - _autoNavStopAtMs < ArrivalStopSettleMs) return;
                if (IsNearNpc())
                {
                    _navPlan = null;
                    SetState(YiciyuanState.WaitingInteract, "已到达 NPC 咪夏旁");
                    RecordArrivedNpc();
                    LogActionInfo("到达 NPC 咪夏旁边", now, "在 NPC 咪夏旁直接报名");
                    return;
                }
                // 停步被带出交互圈：改用 WASD 走回 NPC
                _walkOverrodeAutoNav = true;
            }

            if (now - _navStepEnteredAtMs > NavArrivalTimeoutMs)
            {
                if (_navAttempt < 2)
                {
                    _log.LogWarning("[异次元惩戒] 导航到达 NPC 超时，重试整条导航");
                    StartNavigation();
                    return;
                }
                Fault("导航走向 NPC 咪夏超时");
                return;
            }

            if (!st.HasPosition)
            {
                UpdateMessageIfChanged("等待自身坐标…");
                if (now - _lastPositionTriggerAtMs < PositionTriggerIntervalMs) return;
                _lastPositionTriggerAtMs = now;
                _walker.EndWalk();

                IntPtr hwnd = _window.Handle;
                if (hwnd == IntPtr.Zero) return;
                var lease = _guard.Acquire(hwnd, RunToken);
                if (lease == null) return;
                using (lease)
                {
                    if (_guard.TryHoldKeys(lease, new[] { YiciyuanFacts.WalkForwardKeyVirtualKey }, PositionTriggerHoldMs, RunToken))
                    {
                        _walkOverrodeAutoNav = true;
                        _log.LogDebug("[异次元惩戒] 尚未收到自身坐标，短按 W 触发坐标同步");
                    }
                }
                return;
            }

            if (!_arrivalWatchInitialized)
            {
                _arrivalWatchInitialized = true;
                _arrivalWatchLastX = st.X;
                _arrivalWatchLastZ = st.Z;
                _arrivalWatchLastMoveAtMs = now;
            }
            else
            {
                double mx = st.X - _arrivalWatchLastX;
                double mz = st.Z - _arrivalWatchLastZ;
                if (mx * mx + mz * mz >= 0.25 * 0.25)
                {
                    _arrivalWatchLastX = st.X;
                    _arrivalWatchLastZ = st.Z;
                    _arrivalWatchLastMoveAtMs = now;
                }
            }

            bool autoNavMoving = now - _arrivalWatchLastMoveAtMs < ArrivalAutoNavIdleMs;
            if (!_walkOverrodeAutoNav)
            {
                if (now - _navStepEnteredAtMs < ArrivalAutoNavGraceMs || autoNavMoving)
                {
                    UpdateMessageIfChanged("缺德地图导航中…自动前往 NPC 咪夏");
                    return;
                }
                _walkOverrodeAutoNav = true;
                _log.LogDebug($"[异次元惩戒] 自动寻路未到达 NPC，切换 WASD 走向 NPC 咪夏（当前位置 X={st.X:F1} Z={st.Z:F1}）");
            }

            double dist = YiciyuanFacts.NpcMixiaPos.DistanceXZ(st.X, st.Z);
            UpdateMessageIfChanged($"WASD 走向 NPC 咪夏（剩余 {dist:F1}m）");
            TryWalkToward("NPC 咪夏", YiciyuanFacts.NpcMixiaPos);
        }

        private void ResetWalkToNpcState()
        {
            _arrivalWatchInitialized = false;
            _arrivalWatchLastX = 0;
            _arrivalWatchLastZ = 0;
            _arrivalWatchLastMoveAtMs = 0;
            _walkOverrodeAutoNav = false;
            _autoNavStopSent = false;
            _autoNavStopAtMs = 0;
            _lastPositionTriggerAtMs = 0;
        }

        private void AdvanceNavStep(long now, string infoText, bool isAction = false)
        {
            if (_navPlan != null && _navPlan.Count > 0) _navPlan.Dequeue();
            _navStepEnteredAtMs = now;
            _navHits = 0;
            _lastFoundById.Clear();
            _mainCheckMinFrameAtMs = 0;
            ResetNavClickVerification();
            ResetWalkToNpcState();
            if (string.IsNullOrEmpty(infoText)) return;
            if (isAction)
                _log.LogInfo($"[异次元惩戒] {infoText}");
            else
                _log.LogDebug($"[异次元惩戒] {infoText}");
        }

        private static string DescribeNavStep(NavStep step) => step switch
        {
            NavStep.PressEscKey => "按 ESC 键",
            NavStep.ClickCarnival => "前往嘉年华",
            NavStep.ClickYiciyuanTab => "切换到异次元",
            NavStep.CheckYiciyuanPage => "异次元活动界面",
            NavStep.ClickGoNow => "立即前往",
            NavStep.ClickNav => "导航",
            NavStep.WaitReturnMain => "等待回到主界面",
            NavStep.WalkToNpc => "获取坐标并走向 NPC 咪夏",
            _ => step.ToString(),
        };

        // ───────────── 状态：站在 NPC 咪夏旁等按 F ─────────────

        private void TickWaitingInteract(long now)
        {
            if (now < _nextPressAllowedAtMs) return;

            // 上一次按 F 被拒绝（无响应 / 7621）：抓包看不到场地内的人时，先用木桩 attr11 的 9/12→0 等本轮真正结束，期间绝不重复按 F
            if (_fieldClearWaitActive)
            {
                if (_fieldClearSeenEndStage && _dummyEntityState == 0)
                {
                    _fieldClearWaitActive = false;
                    _fieldClearSeenEndStage = false;
                    _fieldClearWaitSinceMs = 0;
                    _nextPressAllowedAtMs = now + 300;
                    _log.LogDebug("[异次元惩戒] 场地已空出（木桩 attr11 9/12→0），恢复报名");
                    LogActionInfo("场地已空出：恢复报名", now, "在 NPC 咪夏旁直接报名");
                    return;
                }
                if (now - _fieldClearWaitSinceMs > FieldClearWaitTimeoutMs)
                {
                    _fieldClearWaitActive = false;
                    _fieldClearSeenEndStage = false;
                    _fieldClearWaitSinceMs = 0;
                    _log.LogWarning("[异次元惩戒] 等待场地空出超过 90 秒，重新探测一次报名");
                }
                else
                {
                    UpdateMessageIfChanged(_fieldClearSeenEndStage
                        ? "场地里有人，等待本轮出场/场地空出…"
                        : "场地里有人，等待本轮结束/场地空出…");
                    return;
                }
            }

            // 不需要交互提示模板：NPC 咪夏旁边一圈范围内就能按 F 交互，只按距离判断
            bool nearNpc = IsNearNpc();
            if (!nearNpc)
            {
                if (now - _stateEnteredAtMs > 3000)
                    SetState(YiciyuanState.DecidingBranch, "不在 NPC 附近，重新判位");
                return;
            }

            // 按 F 三条件：③ 站在 NPC 咪夏旁边（nearNpc）→ ② 报名内置 CD 已过 → ① 场地里没人，全满足才按 F
            long cooldownRemain = RegisterCooldownRemainMs(now);
            if (cooldownRemain > 0)
            {
                string cdText = $"报名冷却中，剩余 {Math.Ceiling(cooldownRemain / 1000.0):0} 秒";
                if (!string.Equals(_lastMessage, cdText, StringComparison.Ordinal))
                    _log.LogDebug($"[异次元惩戒] 暂不按 F：{cdText}");
                UpdateMessageIfChanged(cdText);
                return;
            }

            if (IsFieldOccupied(now, out string occupyDetail))
            {
                string blockText = $"场地里有人（{occupyDetail}），等待场地空出";
                if (!string.Equals(_lastMessage, blockText, StringComparison.Ordinal))
                    _log.LogDebug($"[异次元惩戒] 暂不按 F：{blockText}");
                UpdateMessageIfChanged(blockText);
                return;
            }

            if (now - _lastFPressAtMs < FPressIntervalMs) return;
            if (!TryPressKey(YiciyuanFacts.VkF)) return;
            _lastFPressAtMs = now;
            _log.LogDebug("[异次元惩戒] F 交互三条件满足（在 NPC 旁 / 报名冷却已过 / 场地无人），按 F 报名");
            SetState(YiciyuanState.Registering, "已按 F 报名");
            RecordRegisterAttempt();
            LogActionInfo("报名尝试：已按 F", now, "在 NPC 咪夏旁报名 → 等读秒 / 进场");
        }

        // ───────────── 状态：已按 F，等进场 ─────────────

        private void TickRegistering(long now)
        {
            if (_lastTeleportInAtMs > _stateEnteredAtMs)
            {
                // 没读到读秒直接进场也算报名成功：150 秒报名冷却从这一刻起算
                _cooldownStartAtMs = _lastTeleportInAtMs;
                SetState(YiciyuanState.MovingToDummy, "收到 0x05 进场传送(295)");
                RecordRegisterSuccess();
                LogActionInfo("报名成功：收到进场传送（未读秒）", now, "报名成功 → 进入活动场地");
                NotifyEnteredField(now);
                return;
            }
            if (_lastCountdownAtMs > _stateEnteredAtMs)
            {
                // 读秒 1004452 = 报名成功：150 秒报名冷却从这一刻起算
                _cooldownStartAtMs = _lastCountdownAtMs;
                string sec = _lastCountdownSeconds >= 0 ? $" {_lastCountdownSeconds}s" : string.Empty;
                SetState(YiciyuanState.WaitingTeleportIn, $"已开始读秒（1004452{sec}）");
                RecordRegisterSuccess();
                LogActionInfo($"报名成功：已开始读秒（1004452{sec}）", now, "报名成功 → 等待进场传送");
                return;
            }
            if (_lastNotInWaitAtMs > _stateEnteredAtMs)
            {
                _log.LogDebug("[异次元惩戒] 提示 7621：当前不在等待阶段，稍后重试按 F");
                SetState(YiciyuanState.WaitingInteract, "7621 不在等待阶段，等待场地空出");
                RecordRegisterFailure();
                BeginFieldClearWait(now);
                LogActionInfo("报名失败：不在等待阶段（7621），等待场地空出", now, "等待本轮结束/场地空出 → 重新报名");
                return;
            }
            if (_lastCooldownNoticeAtMs > _stateEnteredAtMs)
            {
                _cooldownStartAtMs = now;
                SetState(YiciyuanState.Cooldown, "报名冷却提示 16003013，重新计时 150s");
                RecordRegisterFailure();
                LogActionInfo("报名失败：报名冷却中（16003013）", now, "重新计时 → 等冷却结束后再报名");
                return;
            }
            if (now - _stateEnteredAtMs > RegisterTimeoutMs)
            {
                SetState(YiciyuanState.WaitingInteract, "按 F 后无响应，等待场地空出");
                RecordRegisterFailure();
                BeginFieldClearWait(now);
                LogActionInfo("报名失败：按 F 后无响应（4 秒超时，场地可能有人）", now, "等待本轮结束/场地空出 → 重新报名");
            }
        }

        private void BeginFieldClearWait(long now)
        {
            _fieldClearWaitActive = true;
            _fieldClearSeenEndStage = false;
            _fieldClearWaitSinceMs = now;
        }

        private void TickWaitingTeleportIn(long now)
        {
            if (_lastTeleportInAtMs > _stateEnteredAtMs)
            {
                SetState(YiciyuanState.MovingToDummy, "收到 0x05 进场传送(295)");
                NotifyEnteredField(now);
                return;
            }
            if (now - _stateEnteredAtMs > TeleportInTimeoutMs)
            {
                SetState(YiciyuanState.DecidingBranch, "等进场传送超时，重新判位");
                LogActionInfo("进入场地失败：等待进场传送超时", now, "重新判位");
            }
        }

        private void NotifyEnteredField(long now)
        {
            RecordEnterField();
            LogActionInfo("进入场地", now, "活动场地：走向木桩 → 自动攻击 → 等出场");
        }

        // ───────────── 状态：走向木桩 ─────────────

        private void TickMovingToDummy(long now)
        {
            if (_lastTeleportOutAtMs > _stateEnteredAtMs)
            {
                BeginRoundEnd(_lastTeleportOutAtMs, "收到 0x05 出场传送(298)");
                return;
            }
            if (_lastEndAtMs > _stateEnteredAtMs || HasRoundEnded())
            {
                // 没走到木桩/没开打就被踢出来时，按活动结束处理，等 298 出场后走正常冷却轮次
                SetState(YiciyuanState.WaitingGameEnd, "活动结束（1004454）");
                return;
            }

            var st = _playerState.Current;
            if (st.HasPosition)
            {
                if (!_landingConfirmed)
                {
                    // 295 进场通知已到，但坐标快照可能还是进场前的；等落点坐标刷新后再走，避免拿旧地图坐标下令
                    if (YiciyuanFacts.TeleportInPos.DistanceXZ(st.X, st.Z) <= 4.0)
                    {
                        _landingConfirmed = true;
                    }
                    else
                    {
                        UpdateMessageIfChanged("已进场，等待落点坐标刷新…");
                        return;
                    }
                }

                double dist = YiciyuanFacts.DummyPos.DistanceXZ(st.X, st.Z);
                if (dist <= YiciyuanFacts.DummyArriveRadiusMeters)
                {
                    if (HasRoundStarted())
                        SetState(YiciyuanState.Fighting, $"已到木桩旁（活动已开始，距离 {dist:F1}m）");
                    else
                        SetState(YiciyuanState.WaitingGameStart, $"已到木桩旁（距离 {dist:F1}m）");
                    return;
                }
                if (now - _stateEnteredAtMs < TeleportLandingSettleMs)
                {
                    UpdateMessageIfChanged("已进场，等待落地稳定…");
                    return;
                }
                UpdateMessageIfChanged($"WASD 走向木桩（剩余 {dist:F1}m）");
                TryWalkToward("木桩", YiciyuanFacts.DummyPos);
            }
            else
            {
                UpdateMessageIfChanged("已进场，等待玩家坐标…");
            }

            if (now - _stateEnteredAtMs > WalkToDummyTimeoutMs)
            {
                Fault("未能走到木桩旁：WASD 移动超时");
            }
        }

        // ───────────── 状态：等开局 / 战斗 / 等结束 ─────────────

        private void TickWaitingGameStart(long now)
        {
            if (_lastEndAtMs > _stateEnteredAtMs || HasRoundEnded())
            {
                SetState(YiciyuanState.WaitingGameEnd, "收到 1004454 结束（未先收到开始，按结束处理）");
                return;
            }
            if (_lastStartAtMs > _stateEnteredAtMs || HasRoundStarted())
            {
                SetState(YiciyuanState.Fighting, "活动开始（1004453）");
                return;
            }
            if (now - _stateEnteredAtMs > GameStartTimeoutMs)
            {
                Fault("等待活动开始（1004453）超时");
            }
        }

        /// <summary>本轮是否已收到 1004453「开始」：开始时间在本轮进场传送之后、且晚于上一轮出场传送。</summary>
        private bool HasRoundStarted() =>
            _lastStartAtMs > 0
            && _lastStartAtMs > _lastTeleportInAtMs
            && _lastStartAtMs > _lastTeleportOutAtMs;

        /// <summary>本轮是否已收到 1004454「结束」：结束时间在本轮进场传送之后、且晚于上一轮出场传送。</summary>
        private bool HasRoundEnded() =>
            _lastEndAtMs > 0
            && _lastEndAtMs > _lastTeleportInAtMs
            && _lastEndAtMs > _lastTeleportOutAtMs;

        private void TickFighting(long now)
        {
            if (_lastTeleportOutAtMs > _stateEnteredAtMs)
            {
                BeginRoundEnd(_lastTeleportOutAtMs, "收到 0x05 出场传送(298)");
                return;
            }
            if (_lastEndAtMs > _stateEnteredAtMs)
            {
                SetState(YiciyuanState.WaitingGameEnd, "活动结束（1004454）");
                return;
            }
            if (now - _stateEnteredAtMs > FightFallbackEndMs)
            {
                SetState(YiciyuanState.WaitingGameEnd, "战斗超时兜底（未收到 1004454）");
                return;
            }

            // 静默挂机：战斗阶段不发送任何按键 / 点击
            if (_mode == YiciyuanRunMode.SilentAfk) return;

            AttackTick(now);
        }

        private void AttackTick(long now)
        {
            IntPtr hwnd = _window.Handle;
            if (hwnd == IntPtr.Zero) return;

            // 1 技能：脚踢 5250（实测最短施放间隔 1.59s → 1.6s 冷却）
            if (now - _lastKickAtMs >= YiciyuanFacts.KickIntervalMs)
            {
                if (TryPressKey(YiciyuanFacts.KickKeyVirtualKey))
                {
                    _lastKickAtMs = now;
                    _kickCasts++;
                }
                return;
            }

            // 2 技能：拳打 5251（实测连发间隔约 0.1s）
            if (now - _lastPunchAtMs >= YiciyuanFacts.PunchIntervalMs)
            {
                if (TryPressKey(YiciyuanFacts.PunchKeyVirtualKey))
                {
                    _lastPunchAtMs = now;
                    _punchCasts++;
                }
                return;
            }

            // 1、2 技能都在冷却 → 左键普攻（前台保护没放行时不记时间戳，下一 tick 再试）
            if (now - _lastLeftClickAtMs >= YiciyuanFacts.LeftClickIntervalMs)
            {
                var (cx, cy) = _coordMapper.LogicalToClient(
                    hwnd, (int)YiciyuanFacts.AttackClickLogicalX, (int)YiciyuanFacts.AttackClickLogicalY);
                if (_guard.TryClickWindow(hwnd, cx, cy, RunToken))
                    _lastLeftClickAtMs = now;
            }
        }

        private void TickWaitingGameEnd(long now)
        {
            if (_lastTeleportOutAtMs > _stateEnteredAtMs)
            {
                BeginRoundEnd(_lastTeleportOutAtMs, "收到 0x05 出场传送(298)");
                return;
            }
            if (now - _stateEnteredAtMs > GameEndTimeoutMs)
            {
                _log.LogWarning("[异次元惩戒] 未等到出场传送，已按超时兜底开始冷却");
                _log.LogDebug("[异次元惩戒] 未等到 0x05 出场传送(298)，按超时兜底");
                BeginRoundEnd(now, "等出场传送超时兜底");
            }
        }

        private void BeginRoundEnd(long teleportOutAtMs, string reason)
        {
            int round;
            int target;
            lock (_gate)
            {
                _round++;
                round = _round;
                target = _targetRounds;
                // 报名冷却从「报名成功」起算；没见到报名成功回包（中途启动等）时按出场时刻兜底
                if (_cooldownStartAtMs <= 0) _cooldownStartAtMs = teleportOutAtMs;
            }

            RecordExitField();
            LogActionInfo($"退出场地（{reason}）", Environment.TickCount64, "出场 → 走回 NPC 咪夏（等报名冷却）");

            // 执行次数（刷周长默认 12 次 / 刷经验 0 = 无限循环）：达到目标轮数即自动停止，不再进冷却
            if (target > 0 && round >= target)
            {
                _log.LogDebug($"[异次元惩戒] 达到目标轮数：{reason}，已执行 {round}/{target} 次");
                StopInternal(YiciyuanState.Stopped, $"已执行 {round}/{target} 次，自动停止", warn: false);
                return;
            }

            string progress = target > 0 ? $"第 {round}/{target} 轮" : $"第 {round} 轮";
            long cooldownRemain = RegisterCooldownRemainMs(Environment.TickCount64);
            // 出场后统一先进入冷却/回 NPC 状态：人在固定出场点（距 NPC 约 5.5m），必须 WASD 走回 NPC 旁，
            // 不能直接回判位触发整条活动导航
            SetState(YiciyuanState.Cooldown, cooldownRemain > 0
                ? $"{reason}，{progress}结束，报名冷却剩余 {Math.Ceiling(cooldownRemain / 1000.0):0} 秒"
                : $"{reason}，{progress}结束，WASD 走回 NPC 咪夏");
        }

        // ───────────── 状态：冷却 + 走回 NPC ─────────────

        private void TickCooldown(long now)
        {
            long remain = _cooldownStartAtMs + YiciyuanFacts.RegisterCooldownMs - now;
            var st = _playerState.Current;

            // WASD 主动走回 NPC 时收步到 1.8m，不停在 2.5m 交互圈边缘
            if (st.HasPosition && IsNearNpc(YiciyuanFacts.NpcWalkStopRadiusMeters))
            {
                _walker.EndWalk();
                if (!_cooldownArrivalLogged)
                {
                    _cooldownArrivalLogged = true;
                    RecordArrivedNpc();
                    if (remain > 0)
                    {
                        LogActionInfo($"到达 NPC 咪夏旁边（报名冷却剩余 {Math.Ceiling(remain / 1000.0):0} 秒）", now, "在 NPC 咪夏旁等待报名冷却");
                    }
                    else
                    {
                        LogActionInfo("到达 NPC 咪夏旁边", now, "在 NPC 咪夏旁直接报名");
                    }
                }
                if (remain <= 0)
                {
                    SetState(YiciyuanState.WaitingInteract, "已回到 NPC 咪夏旁，报名冷却已过");
                    return;
                }
                UpdateMessageIfChanged($"报名冷却中，已回到 NPC 咪夏旁，剩余 {Math.Ceiling(remain / 1000.0):0} 秒");
                return;
            }

            if (!st.HasPosition)
            {
                UpdateMessageIfChanged(remain > 0
                    ? $"报名冷却中，剩余 {Math.Ceiling(remain / 1000.0):0} 秒；等待自身坐标…"
                    : "等待自身坐标…");
                return;
            }

            if (!_landingConfirmed)
            {
                // 298 出场落点固定 (366.80, 60.15, 103.40)：等坐标刷新到落点附近再走，避免拿副本里的旧坐标下令
                if (YiciyuanFacts.TeleportOutPos.DistanceXZ(st.X, st.Z) <= 4.0)
                {
                    _landingConfirmed = true;
                }
                else
                {
                    UpdateMessageIfChanged(remain > 0
                        ? $"报名冷却中，剩余 {Math.Ceiling(remain / 1000.0):0} 秒；已出场，等待落点坐标刷新…"
                        : "已出场，等待落点坐标刷新…");
                    return;
                }
            }

            double dist = YiciyuanFacts.NpcMixiaPos.DistanceXZ(st.X, st.Z);
            if (now - _stateEnteredAtMs < TeleportLandingSettleMs)
            {
                UpdateMessageIfChanged(remain > 0
                    ? $"报名冷却中，剩余 {Math.Ceiling(remain / 1000.0):0} 秒；已出场，等待落地稳定…"
                    : "已出场，等待落地稳定…");
                return;
            }
            UpdateMessageIfChanged(remain > 0
                ? $"报名冷却中，剩余 {Math.Ceiling(remain / 1000.0):0} 秒；WASD 走回 NPC 咪夏（剩余 {dist:F1}m）"
                : $"WASD 走回 NPC 咪夏（剩余 {dist:F1}m）");
            TryWalkToward("NPC 咪夏", YiciyuanFacts.NpcMixiaPos);
        }

        // ───────────── 抓包判据：报名内置 CD / 场地里有没有人 ─────────────

        /// <summary>报名内置冷却剩余毫秒（0 = 已过）：从报名成功（1004452 读秒 / 0x05 进场）时刻起算 150 秒。</summary>
        private long RegisterCooldownRemainMs(long now)
        {
            if (_cooldownStartAtMs <= 0) return 0;
            long remain = _cooldownStartAtMs + YiciyuanFacts.RegisterCooldownMs - now;
            return remain > 0 ? remain : 0;
        }

        /// <summary>
        /// 场地里有没有人：
        /// ① 其他玩家（uuid≠自己）最近坐标距木桩 ≤ FieldOccupyRadiusMeters（0x06 快照 / 0x2d 增量 attr 52，超时未刷新视为离开）；
        /// ② 木桩 attr 11 = 9（结束阶段，约 10 秒）或 12（出场阶段，约 1 秒），等 11 清空为 0 才算场地空出。
        /// </summary>
        private bool IsFieldOccupied(long now, out string detail)
        {
            if (_dummyEntityState == YiciyuanFacts.DummyStateEndStage)
            {
                detail = "木桩结束阶段";
                return true;
            }
            if (_dummyEntityState == YiciyuanFacts.DummyStateExitStage)
            {
                detail = "木桩出场阶段";
                return true;
            }

            foreach (var kv in _otherPlayers)
            {
                var p = kv.Value;
                if (!p.HasPosition) continue;
                if (now - p.UpdatedAtMs > YiciyuanFacts.FieldPlayerStaleMs) continue;
                double dist = YiciyuanFacts.DummyPos.DistanceXZ(p.X, p.Z);
                if (dist <= YiciyuanFacts.FieldOccupyRadiusMeters)
                {
                    detail = $"其他玩家距木桩 {dist:F1}m";
                    return true;
                }
            }

            detail = string.Empty;
            return false;
        }

        // ───────────── 移动（WASD 走位，见 YiciyuanWalkController）─────────────

        /// <summary>
        /// 朝目标点走动的唯一入口：按自身坐标闭环，用 W/A/S/D 短按逐步靠近目标。
        /// 按键走 IForegroundInputGuard 的租约 + TryHoldKeys（连续行走只临时置顶一次，结束/换状态立即释放置顶，不归还焦点）。
        /// </summary>
        private bool TryWalkToward(string targetName, WorldPoint target)
        {
            IntPtr hwnd = _window.Handle;
            if (hwnd == IntPtr.Zero) return false;
            return _walker.TryStepToward(targetName, target, hwnd, RunToken);
        }

        // ───────────── 输入 / 模板 / 状态辅助 ─────────────

/// <summary>本次运行的取消令牌：停止时取消，让前台保护「暂停等待」立刻放弃本次输入。</summary>
        private CancellationToken RunToken => _runCts?.Token ?? CancellationToken.None;

        private bool TryPressKey(ushort vk)
        {
            if (vk == 0) return false;
            IntPtr hwnd = _window.Handle;
            if (hwnd == IntPtr.Zero) return false;
            return _guard.TryPressKey(hwnd, vk, RunToken);
        }

        private bool ClickMatch(TemplateMatchResult match)
        {
            IntPtr hwnd = _window.Handle;
            if (hwnd == IntPtr.Zero) return false;
            var (clientX, clientY) = _coordMapper.LogicalToClient(hwnd, match.Center.X, match.Center.Y);
            return _guard.TryClickWindow(hwnd, clientX, clientY, RunToken);
        }

        private bool IsTemplateVisible(YiciyuanTemplateId id, long now, out TemplateMatchResult? match)
        {
            match = null;
            if (!_matcher.IsAvailable(id)) return false;
            Mat? frame = CurrentFrame(now);
            if (frame == null) return false;
            match = _matcher.Match(frame, id);
            return match != null;
        }

        private bool IsNearNpc(double radiusMeters = YiciyuanFacts.NpcArriveRadiusMeters)
        {
            var st = _playerState.Current;
            return st.HasPosition
                   && YiciyuanFacts.NpcMixiaPos.DistanceXZ(st.X, st.Z) <= radiusMeters;
        }

        private void SetState(YiciyuanState newState, string reason)
        {
            long now = Environment.TickCount64;
            // 离开当前状态就结束这段连续行走：释放临时置顶（不归还焦点）并清掉旧方向标定
            _walker.EndWalk();
            lock (_gate)
            {
                _state = newState;
                _stateEnteredAtMs = now;
                _lastMessage = reason;
                _navHits = 0;
                _lastFoundById.Clear();
                _landingConfirmed = false;
                ResetWalkToNpcState();
                if (newState != YiciyuanState.NavigatingToNpc)
                {
                    ResetNavClickVerification();
                    _navPlan = null;
                }
                if (newState == YiciyuanState.Fighting)
                {
                    _kickCasts = 0;
                    _punchCasts = 0;
                    _lastKickAtMs = 0;
                    _lastPunchAtMs = 0;
                    _lastLeftClickAtMs = 0;
                }
                if (newState == YiciyuanState.Cooldown)
                {
                    _cooldownArrivalLogged = false;
                }
            }
            _log.LogDebug($"[异次元惩戒] {YiciyuanSnapshot.DescribeState(newState)}：{reason}");
            RaiseSnapshotChanged();
        }

        /// <summary>等帧排障：每 2 秒记一条 DEBUG，区分是引擎没开、抓帧需求没置上还是帧过期，避免静默等到 10 秒超时看不出原因。</summary>
        private void LogWaitingFrameDebug(long now, string stage)
        {
            if (now - _lastWaitingFrameLogAtMs < 2000) return;
            _lastWaitingFrameLogAtMs = now;
            long readyAtMs;
            lock (_frameGate) readyAtMs = _readyFrameAtMs;
            string frameAge = readyAtMs > 0 ? $"{now - readyAtMs}ms" : "无帧";
            _log.LogDebug($"[异次元惩戒] 等待截图帧（{stage}）：截图引擎运行中={_capture.IsRunning}，抓帧需求={_capture.TriggerDemand}，最近帧距今={frameAge}");
        }

        private void UpdateMessageIfChanged(string message)
        {
            bool changed;
            lock (_gate)
            {
                changed = !string.Equals(_lastMessage, message, StringComparison.Ordinal);
                if (changed) _lastMessage = message;
            }
            if (changed) RaiseSnapshotChanged();
        }

        private void RaiseSnapshotChanged()
        {
            try { SnapshotChanged?.Invoke(); } catch { }
        }

        // ───────────── INFO 日志上下文、运行统计与结束报告 ─────────────

        private sealed record RunReportSnapshot(
            long DurationMs,
            int Round,
            int TargetRounds,
            YiciyuanRunMode Mode,
            string FarmModeText,
            int RegisterAttempts,
            int RegisterSuccesses,
            int RegisterFailures,
            int EnteredFieldCount,
            int ExitedFieldCount,
            int ArrivedNpcCount,
            int NearbySamples,
            int NearbyTotal,
            int NearbyMax,
            int FieldTotal,
            int FieldMax,
            IReadOnlyList<string> VisitedMaps);

        private void BeginRunStats(long now)
        {
            lock (_reportGate)
            {
                _runStatsActive = true;
                _runStartedAtMs = now;
                _registerAttempts = 0;
                _registerSuccesses = 0;
                _registerFailures = 0;
                _enteredFieldCount = 0;
                _exitedFieldCount = 0;
                _arrivedNpcCount = 0;
                _nearbySamples = 0;
                _nearbyTotal = 0;
                _nearbyMax = 0;
                _fieldTotal = 0;
                _fieldMax = 0;
                _lastPlayerCountSampleAtMs = 0;
                _visitedMaps.Clear();
            }
        }

        private RunReportSnapshot? EndRunStats(int round, int targetRounds, YiciyuanRunMode mode, string farmModeText)
        {
            lock (_reportGate)
            {
                if (!_runStatsActive) return null;
                _runStatsActive = false;
                long durationMs = Math.Max(0, Environment.TickCount64 - _runStartedAtMs);
                return new RunReportSnapshot(
                    durationMs,
                    round,
                    targetRounds,
                    mode,
                    farmModeText,
                    _registerAttempts,
                    _registerSuccesses,
                    _registerFailures,
                    _enteredFieldCount,
                    _exitedFieldCount,
                    _arrivedNpcCount,
                    _nearbySamples,
                    _nearbyTotal,
                    _nearbyMax,
                    _fieldTotal,
                    _fieldMax,
                    _visitedMaps.ToArray());
            }
        }

        private void RecordRegisterAttempt() => UpdateRunStat(ref _registerAttempts);
        private void RecordRegisterSuccess() => UpdateRunStat(ref _registerSuccesses);
        private void RecordRegisterFailure() => UpdateRunStat(ref _registerFailures);
        private void RecordEnterField() => UpdateRunStat(ref _enteredFieldCount);
        private void RecordExitField() => UpdateRunStat(ref _exitedFieldCount);
        private void RecordArrivedNpc() => UpdateRunStat(ref _arrivedNpcCount);

        private void UpdateRunStat(ref int counter)
        {
            lock (_reportGate)
            {
                if (_runStatsActive) counter++;
            }
        }

        private (int Nearby, int InField) CountActivityPlayers(long now)
        {
            int nearby = 0;
            int inField = 0;
            foreach (var kv in _otherPlayers)
            {
                var p = kv.Value;
                if (!p.HasPosition) continue;
                if (now - p.UpdatedAtMs > YiciyuanFacts.FieldPlayerStaleMs) continue;
                bool insideField = YiciyuanFacts.DummyPos.DistanceXZ(p.X, p.Z) <= YiciyuanFacts.FieldOccupyRadiusMeters;
                bool nearNpc = YiciyuanFacts.NpcMixiaPos.DistanceXZ(p.X, p.Z) <= YiciyuanFacts.ActivityNearbyRadiusMeters;
                if (!insideField && !nearNpc) continue;
                nearby++;
                if (insideField) inField++;
            }
            return (nearby, inField);
        }

        private void RecordPlayerSample(int nearby, int inField, string map)
        {
            lock (_reportGate)
            {
                if (!_runStatsActive) return;
                _nearbySamples++;
                _nearbyTotal += nearby;
                if (nearby > _nearbyMax) _nearbyMax = nearby;
                _fieldTotal += inField;
                if (inField > _fieldMax) _fieldMax = inField;
                if (!string.IsNullOrEmpty(map) && map != "未知场景" && !_visitedMaps.Contains(map))
                    _visitedMaps.Add(map);
            }
        }

        private void MaybeSampleActivityPlayers(long now)
        {
            if (now - _lastPlayerCountSampleAtMs < 5000) return;
            _lastPlayerCountSampleAtMs = now;
            var counts = CountActivityPlayers(now);
            RecordPlayerSample(counts.Nearby, counts.InField, CurrentMapName());
        }

        private string CurrentMapName()
        {
            var st = _playerState.Current;
            if (!string.IsNullOrWhiteSpace(st.DisplayLocation)) return st.DisplayLocation;
            if (!string.IsNullOrWhiteSpace(st.SceneName)) return st.SceneName;
            return "未知场景";
        }

        private string DescribeCurrentRoute(string? overrideRoute = null)
        {
            if (!string.IsNullOrEmpty(overrideRoute)) return overrideRoute;
            YiciyuanState state;
            lock (_gate) state = _state;
            return state switch
            {
                YiciyuanState.WaitingOpenWindow => "等待活动开放时间窗",
                YiciyuanState.DecidingBranch => "判位：在 NPC 旁直接报名 / 否则活动导航到 NPC",
                YiciyuanState.NavigatingToNpc => "活动导航 → NPC 咪夏",
                YiciyuanState.WaitingInteract => "在 NPC 咪夏旁直接报名",
                YiciyuanState.Registering => "已按 F：等待报名结果",
                YiciyuanState.WaitingTeleportIn => "报名成功：等待进场传送",
                YiciyuanState.MovingToDummy => "活动场地：走向木桩",
                YiciyuanState.WaitingGameStart => "木桩旁：等待活动开始",
                YiciyuanState.Fighting => "木桩旁：自动攻击",
                YiciyuanState.WaitingGameEnd => "等待活动结束 / 出场",
                YiciyuanState.Cooldown => "出场 → 走回 NPC 咪夏（等报名冷却）",
                YiciyuanState.Faulted => "异常中止",
                YiciyuanState.Stopped => "已停止",
                _ => "处理中",
            };
        }

        private void LogActionInfo(string action, long now, string? routeOverride = null)
        {
            var counts = CountActivityPlayers(now);
            string map = CurrentMapName();
            RecordPlayerSample(counts.Nearby, counts.InField, map);
            string route = DescribeCurrentRoute(routeOverride);
            _log.LogInfo($"[异次元惩戒] {action}｜当前地图：{map}｜当前路线：{route}｜活动附近玩家：{counts.Nearby} 人（含场地内 {counts.InField} 人）");
        }

        private void WriteRunReport(RunReportSnapshot r, string reason)
        {
            long mark = r.Round * YiciyuanFacts.RewardResonanceMarkPerRun;
            long medal = r.Round * YiciyuanFacts.RewardCommemorativeMedalPerRun;
            long exp = r.Round * YiciyuanFacts.RewardSeasonExpPerRun;
            string progress = r.TargetRounds > 0 ? $"{r.Round}/{r.TargetRounds}" : $"{r.Round}/∞";
            string maps = r.VisitedMaps.Count > 0 ? string.Join("、", r.VisitedMaps) : "未知场景";
            double avgNearby = r.NearbySamples > 0 ? (double)r.NearbyTotal / r.NearbySamples : 0;
            double avgField = r.NearbySamples > 0 ? (double)r.FieldTotal / r.NearbySamples : 0;

            _log.LogInfo($"[异次元惩戒] ===== 执行报告（{reason}）=====");
            _log.LogInfo($"[异次元惩戒] 执行情况：模式={ModeText(r.Mode)}，执行策略={r.FarmModeText}，完成进度={progress}，运行时长={FormatDuration(r.DurationMs)}，地图={maps}");
            _log.LogInfo($"[异次元惩戒] 流程统计：报名尝试 {r.RegisterAttempts} 次（成功 {r.RegisterSuccesses} / 失败 {r.RegisterFailures}），进入场地 {r.EnteredFieldCount} 次，退出场地 {r.ExitedFieldCount} 次，到达 NPC 旁 {r.ArrivedNpcCount} 次");
            _log.LogInfo($"[异次元惩戒] 玩家统计：活动附近平均 {avgNearby:F1} 人（含场地内平均 {avgField:F1} 人），峰值 {r.NearbyMax} 人（含场地内 {r.FieldMax} 人）");
            _log.LogInfo($"[异次元惩戒] 奖励统计：远星巡游共鸣印记 ×{mark}，游星纪念章 ×{medal}，远星巡游赛季经验 ×{exp}");
            _log.LogInfo("[异次元惩戒] 奖励口径：未捕获到独立奖励协议包（仅 0x16 容器增量），按完成轮次 × 每轮固定奖励估算（每轮：远星巡游共鸣印记 ×5、游星纪念章 ×6000、远星巡游赛季经验 ×200000）");
        }

        private static string FormatDuration(long durationMs)
        {
            var t = TimeSpan.FromMilliseconds(Math.Max(0, durationMs));
            return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        }

        private YiciyuanSnapshot BuildSnapshot()
        {
            long now = Environment.TickCount64;
            lock (_gate)
            {
                long cooldownRemain = 0;
                if (_state == YiciyuanState.Cooldown && _cooldownStartAtMs > 0)
                    cooldownRemain = Math.Max(0, _cooldownStartAtMs + YiciyuanFacts.RegisterCooldownMs - now);

                double distNpc = -1;
                double distDummy = -1;
                var st = _playerState.Current;
                if (st.HasPosition)
                {
                    distNpc = YiciyuanFacts.NpcMixiaPos.DistanceXZ(st.X, st.Z);
                    distDummy = YiciyuanFacts.DummyPos.DistanceXZ(st.X, st.Z);
                }

                return new YiciyuanSnapshot
                {
                    IsRunning = _isRunning,
                    State = _state,
                    Branch = _branch,
                    Mode = _mode,
                    Round = _round,
                    TargetRounds = _targetRounds,
                    FarmModeText = _farmModeText,
                    CooldownRemainMs = cooldownRemain,
                    DistanceToNpc = distNpc,
                    DistanceToDummy = distDummy,
                    KickCasts = _kickCasts,
                    PunchCasts = _punchCasts,
                    LastMessage = _lastMessage,
                };
            }
        }

        public static YiciyuanRunMode ParseMode(string? text) =>
            string.Equals(text, AppConfig.YiciyuanModeSilentAfk, StringComparison.Ordinal)
                ? YiciyuanRunMode.SilentAfk
                : YiciyuanRunMode.AutoAttack;

        private static string ModeText(YiciyuanRunMode mode) =>
            mode == YiciyuanRunMode.SilentAfk ? AppConfig.YiciyuanModeSilentAfk : AppConfig.YiciyuanModeAutoAttack;

        /// <summary>执行模式归一化：只认「2 刷经验模式」，其余一律按默认「1 刷周长模式」。</summary>
        public static string NormalizeFarmMode(string? text) =>
            string.Equals(text, AppConfig.YiciyuanFarmModeExp, StringComparison.Ordinal)
                ? AppConfig.YiciyuanFarmModeExp
                : AppConfig.YiciyuanFarmModeWeekly;

        /// <summary>取当前执行模式对应的执行次数（刷周长→周长次数默认 12；刷经验→经验次数默认 0 = 无限循环）。</summary>
        private static int ResolveTargetRounds(AppConfig cfg, string farmMode) =>
            farmMode == AppConfig.YiciyuanFarmModeExp
                ? Math.Max(0, cfg.YiciyuanExpRunCount)
                : Math.Max(0, cfg.YiciyuanWeeklyRunCount);
    }
}