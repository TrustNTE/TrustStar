using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using StarTrustDPS.Helpers;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Capture;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.Services.RealtimeTriggers;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 实时触发执行引擎：
    /// 1) 自动剧情：右上角识别 but_pass.bmp，连续命中后按 ESC；
    /// 2) 不稳定空间：世界坐标进入入口范围后按 F，模板匹配点击进入副本/取消/确认/复活；
    /// 3) 队伍协议：TeamNtf 解析活动状态与副本 ID，动态比较自身 charId 与队长/发起者判定队长或队友。
    /// </summary>
    public sealed class RealtimeTriggerService : IRealtimeTriggerService, ICaptureBusinessModule
    {
        private const ushort VkEscape = 0x1B;
        private const ushort VkF = 0x46;

        private const int LoopIntervalMs = 50;
        private const int ClickCooldownMs = 300;
        private const int FPressCooldownMs = 1000;
        private const double UiReferenceWidth = 1920.0;
        private const double UiReferenceHeight = 1080.0;

        private static readonly Rect EnterDungeonRefRoi = new(1723, 966, 151, 66);
        private static readonly Rect CancelRefRoi = new(1648, 943, 151, 103);
        private static readonly Rect ConfirmRefRoi = new(1676, 968, 116, 51);
        private static readonly Rect ReviveRefRoi = new(1590, 899, 62, 100);
        private static readonly Rect SingleDuoRefRoi = new(1475, 892, 180, 62);

        private readonly IConfigService _config;
        private readonly IDpsEngine _dps;
        private readonly ICaptureEngineService _capture;
        private readonly IGameWindowBindingService _window;
        private readonly IInputSimulationService _input;
        private readonly ICoordinateMapper _coordMapper;
        private readonly IRealtimeTriggerVoiceService _voice;
        private readonly CaptureBusinessLifecycleService _lifecycle;
        private readonly ILogService _log;
        private readonly RealtimeTemplateMatcher _matcher = new();
        private readonly Dictionary<int, string> _dungeonNames = LoadDungeonNames();

        private readonly object _gate = new();
        private readonly object _frameGate = new();
        private readonly object _statusGate = new();

        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private bool _disposed;
        private bool _lastEnabledState;
        private bool _capturePausedLogged;

        // 抓包线程写入、循环线程消费的共享状态
        private SelfWorldPose? _lastPose;
        private bool _poseStale;
        private long _selfCharId;
        private long _teamLeaderId;
        private int _rosterCount;
        private TeamActivityEvent? _activity;
        private bool _inDungeon;
        private bool _lastActivityWasDoing;
        private long _inDungeonAtMs;

        private BitmapSource? _pendingFrame;
        private long _pendingFrameAtMs;
        private long _lastProcessedFrameAtMs;

        // 只在循环线程访问的节流/去重状态
        private long _lastFPressMs;
        private long _lastEscMs;
        private long _lastClickMs;
        private long _lastReviveClickMs;
        private long _lastSingleDuoClickMs;
        private long _enterClickAtMs;
        private int _loopPrevActivityState = -1;
        private int _autoStoryHits;
        private int _enterHits;
        private int _cancelHits;
        private int _confirmHits;
        private int _reviveHits;
        private bool _outOfRangeAnnounced;
        private string _lastRoleLogKey = string.Empty;
        private string _lastLeaderWaitKey = string.Empty;
        private string _lastTeamCountLogKey = string.Empty;
        private string _voteClickKey = string.Empty;
        private int _voteClickCount;
        private long _lastVoteClickMs;
        private long _lastForegroundActivationAttemptMs;
        private bool _foregroundActivateFailedLogged;

        private string _statusText = "等待启动截图引擎";

        public string StatusText
        {
            get { lock (_statusGate) return _statusText; }
        }

        public event Action? StatusChanged;

        public RealtimeTriggerService(
            IConfigService config,
            IDpsEngine dps,
            ICaptureEngineService capture,
            IGameWindowBindingService window,
            IInputSimulationService input,
            ICoordinateMapper coordMapper,
            IRealtimeTriggerVoiceService voice,
            CaptureBusinessLifecycleService lifecycle,
            ILogService log)
        {
            _config = config;
            _dps = dps;
            _capture = capture;
            _window = window;
            _input = input;
            _coordMapper = coordMapper;
            _voice = voice;
            _lifecycle = lifecycle;
            _log = log;

            _dps.SelfPoseUpdated += OnSelfPoseUpdated;
            _dps.TeamRosterUpdated += OnTeamRosterUpdated;
            _dps.TeamInfoUpdated += OnTeamInfoUpdated;
            _dps.TeamMemberLeft += OnTeamMemberLeft;
            _dps.TeamActivityUpdated += OnTeamActivityUpdated;
            _dps.TeamVoteResultReceived += OnTeamVoteResultReceived;
            _capture.FrameCaptured += OnFrameCaptured;
            _config.Changed += OnConfigChanged;

            _lastEnabledState = _config.Current.RealtimeAutoStoryEnabled || _config.Current.RealtimeUnstableSpaceEnabled;
            _capture.TriggerDemand = _lastEnabledState;
            _lifecycle.Register(this);
            _log.LogInfo("[实时触发] 执行引擎已启动：进入不稳定空间入口坐标范围后自动按F");
            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => LoopAsync(_cts.Token));
        }

        public string BusinessName => "实时触发";

        /// <summary>
        /// 截图引擎停止时终止实时触发业务：关闭自动剧情/不稳定空间开关，清空抓包与模板匹配状态。
        /// </summary>
        public bool StopForCaptureEngineStopped()
        {
            var cfg = _config.Current;
            bool wasEnabled = cfg.RealtimeAutoStoryEnabled || cfg.RealtimeUnstableSpaceEnabled;
            bool hadRuntimeState;
            lock (_gate)
            {
                hadRuntimeState = _activity != null || _inDungeon;
                _lastPose = null;
                _poseStale = true;
                _activity = null;
                _inDungeon = false;
                _lastActivityWasDoing = false;
                _inDungeonAtMs = 0;
            }
            lock (_frameGate)
            {
                hadRuntimeState |= _pendingFrame != null;
                _pendingFrame = null;
                _pendingFrameAtMs = 0;
                _lastProcessedFrameAtMs = 0;
            }

            _lastEnabledState = false;
            _capturePausedLogged = false;
            _outOfRangeAnnounced = false;
            _lastRoleLogKey = string.Empty;
            _lastLeaderWaitKey = string.Empty;
            _lastTeamCountLogKey = string.Empty;
            _voteClickKey = string.Empty;
            _voteClickCount = 0;
            _lastVoteClickMs = 0;
            _enterClickAtMs = 0;
            _lastSingleDuoClickMs = 0;
            _loopPrevActivityState = -1;
            ResetTransientHits();

            try { _capture.TriggerDemand = false; } catch { }

            if (wasEnabled)
            {
                cfg.RealtimeAutoStoryEnabled = false;
                cfg.RealtimeUnstableSpaceEnabled = false;
                _config.Save();
            }

            if (!wasEnabled && !hadRuntimeState) return false;

            SetStatus("已停止（截图引擎已停止）");
            _log.LogInfo("[实时触发] 截图引擎已停止，已终止自动剧情与不稳定空间业务");
            return true;
        }

        private static Dictionary<int, string> LoadDungeonNames()
        {
            var fallback = new Dictionary<int, string>
            {
                [6024] = "卡尼曼试炼", [6225] = "衰败深处", [6424] = "无音之都",
                [6519] = "诅咒的煌墓", [6529] = "机化处理所", [6548] = "隐雾猎场",
                [6568] = "环海石礁", [6595] = "镜中的审判", [6618] = "荒芜之庭"
            };
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Data", "RealtimeTriggers", "unstable_dungeons.json");
                if (!File.Exists(path)) return fallback;
                var rows = JsonSerializer.Deserialize<List<DungeonRow>>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (rows == null) return fallback;
                var map = new Dictionary<int, string>();
                foreach (var row in rows)
                {
                    if (row.SceneId > 0 && !string.IsNullOrWhiteSpace(row.Name)) map[row.SceneId] = row.Name!;
                }
                return map.Count > 0 ? map : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private sealed class DungeonRow
        {
            public int SceneId { get; set; }
            public string? Name { get; set; }
        }

        private string DungeonName(int sceneId) =>
            _dungeonNames.TryGetValue(sceneId, out var name) ? name : $"未知副本{sceneId}";

        private void OnConfigChanged()
        {
            var cfg = _config.Current;
            bool enabled = cfg.RealtimeAutoStoryEnabled || cfg.RealtimeUnstableSpaceEnabled;
            _capture.TriggerDemand = enabled;
            if (enabled && !_lastEnabledState)
            {
                _capturePausedLogged = false;
            }
            _lastEnabledState = enabled;
            if (!cfg.RealtimeUnstableSpaceEnabled)
            {
                _outOfRangeAnnounced = false;
            }
        }

        private void OnFrameCaptured(BitmapSource frame, long timestampMs)
        {
            lock (_frameGate)
            {
                _pendingFrame = frame;
                _pendingFrameAtMs = timestampMs;
            }
        }

        private void OnSelfPoseUpdated(SelfWorldPose pose)
        {
            lock (_gate)
            {
                _lastPose = pose;
                _poseStale = false;
            }
        }

        private void OnTeamRosterUpdated(TeamRosterUpdatedEvent evt)
        {
            int newCount = evt.Members?.Count ?? 0;
            bool changed;
            lock (_gate)
            {
                if (evt.SelfUid > 0) _selfCharId = evt.SelfUid;
                changed = newCount != _rosterCount;
                _rosterCount = newCount;
            }
            if (changed) _log.LogInfo($"[实时触发] 队伍人数更新：{newCount} 人");
        }

        private void OnTeamMemberLeft(TeamMemberLeftEvent evt)
        {
            int newCount;
            bool changed;
            lock (_gate)
            {
                if (_rosterCount <= 0) return;
                newCount = Math.Max(0, _rosterCount - 1);
                changed = newCount != _rosterCount;
                _rosterCount = newCount;
            }
            if (changed) _log.LogInfo($"[实时触发] 队员离队：剩余 {newCount} 人");
        }

        private void OnTeamInfoUpdated(TeamInfoUpdatedEvent evt)
        {
            int rosterLog = -1;
            lock (_gate)
            {
                if (evt.SelfCharId > 0) _selfCharId = evt.SelfCharId;
                if (evt.MemberCount > 0 && evt.MemberCount != _rosterCount)
                {
                    _rosterCount = evt.MemberCount;
                    rosterLog = _rosterCount;
                }
                if (evt.IsDissolved || evt.TeamId == 0)
                {
                    _teamLeaderId = 0;
                    if (evt.IsDissolved)
                    {
                        _rosterCount = 0;
                        _activity = null;
                        _inDungeon = false;
                        _lastActivityWasDoing = false;
                    }
                    _lastRoleLogKey = string.Empty;
                }
                else if (evt.LeaderId > 0)
                {
                    _teamLeaderId = evt.LeaderId;
                }
            }
            if (rosterLog >= 0) _log.LogInfo($"[实时触发] 队伍人数更新：{rosterLog} 人");
        }

        private void OnTeamActivityUpdated(TeamActivityEvent evt)
        {
            long now = Environment.TickCount64;
            lock (_gate)
            {
                if (evt.CreatorCharId > 0 && _teamLeaderId == 0)
                    _teamLeaderId = evt.CreatorCharId;
                if (_rosterCount <= 0 && evt.MemberCharIds.Count > 0)
                    _rosterCount = evt.MemberCharIds.Count;
                _activity = evt;

                if (evt.State == TeamActivityStateCode.Doing)
                {
                    _inDungeon = true;
                    _lastActivityWasDoing = true;
                    _inDungeonAtMs = now;
                    _poseStale = true; // 等新场景坐标包，避免用旧入口坐标误判
                }
                else if (evt.State == TeamActivityStateCode.None || evt.State == TeamActivityStateCode.End)
                {
                    // 进入 Doing 后加载阶段服务端可能立刻下发 None/End 收尾，不能据此清掉 inDungeon，
                    // 否则加载画面还停留在入口界面时会再次点击进入副本；等回到入口坐标的 8 秒兜底再重置。
                    if (!_lastActivityWasDoing && evt.State == TeamActivityStateCode.End)
                        _inDungeon = false;
                }
            }

            string name = DungeonName(evt.SceneId);
            if (evt.State == TeamActivityStateCode.Voting)
                _log.LogInfo($"[实时触发] 队伍进本确认：{name}({evt.SceneId}) 发起者={evt.CreatorCharId} 状态=Voting");
            else if (evt.State == TeamActivityStateCode.Doing)
                _log.LogInfo($"[实时触发] 队伍活动进入副本：{name}({evt.SceneId})");
            else if (evt.State == TeamActivityStateCode.None && evt.SceneId > 0)
                _log.LogInfo($"[实时触发] 队伍进本活动已取消/结束：{name}({evt.SceneId})");
        }

        private void OnTeamVoteResultReceived(TeamVoteResultEvent evt)
        {
            _log.LogDebug($"[实时触发] 队伍确认结果：code={evt.Code} charId={evt.CharId}");
        }

        private void SetStatus(string text)
        {
            lock (_statusGate)
            {
                if (_statusText == text) return;
                _statusText = text;
            }
            try { StatusChanged?.Invoke(); } catch { }
        }

        private async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try { Tick(); }
                catch (Exception ex) { _log.LogDebug($"[实时触发] 循环异常：{ex.Message}"); }
                try { await Task.Delay(LoopIntervalMs, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        private void Tick()
        {
            var cfg = _config.Current;
            bool autoStory = cfg.RealtimeAutoStoryEnabled;
            bool unstable = cfg.RealtimeUnstableSpaceEnabled;
            _capture.TriggerDemand = autoStory || unstable;

            if (!autoStory && !unstable)
            {
                SetStatus("已关闭");
                ResetTransientHits();
                return;
            }

            if (!_window.IsBound) _window.BindToGameWindow(quiet: true);
            if (!_window.IsGameVisible)
            {
                SetStatus("等待游戏窗口");
                ResetTransientHits();
                return;
            }

            if (!_capture.IsRunning)
            {
                if (!_capturePausedLogged)
                {
                    _capturePausedLogged = true;
                    _log.LogWarning("[实时触发] 截图引擎未运行，实时触发已暂停：请到「启动」页点击「启动」");
                }
                SetStatus("等待在「启动」页启动截图引擎");
                ResetTransientHits();
                return;
            }
            _capturePausedLogged = false;

            bool requiresForeground = _input.RequiresForeground;
            bool foreground = _window.IsGameForeground;
            if (foreground) _foregroundActivateFailedLogged = false;

            // 拿最新一帧（只处理尚未消费过的帧）
            BitmapSource? frame = null;
            lock (_frameGate)
            {
                if (_pendingFrame != null && _pendingFrameAtMs > _lastProcessedFrameAtMs)
                {
                    frame = _pendingFrame;
                    _lastProcessedFrameAtMs = _pendingFrameAtMs;
                }
            }

            // 从当前自身 UID 兜底刷新（CurrentPlayerUid 可能比 TeamRoster 更早拿到）
            long engineUid = 0;
            if (!string.IsNullOrWhiteSpace(_dps.CurrentPlayerUid)) long.TryParse(_dps.CurrentPlayerUid, out engineUid);

            SelfWorldPose? pose;
            bool poseStale;
            long selfId, leaderId;
            int rosterCount;
            TeamActivityEvent? activity;
            bool inDungeon;
            long inDungeonAtMs;
            lock (_gate)
            {
                if (engineUid > 0) _selfCharId = engineUid;
                pose = _lastPose;
                poseStale = _poseStale;
                selfId = _selfCharId;
                leaderId = _teamLeaderId;
                rosterCount = _rosterCount;
                activity = _activity;
                inDungeon = _inDungeon;
                inDungeonAtMs = _inDungeonAtMs;
            }

            long now = Environment.TickCount64;
            // 队伍人数：优先用社交名单/入队推送；活动里有完整成员表时兜底；无队伍（无队长）视为单人
            int teamCount = rosterCount;
            if (teamCount <= 0 && activity != null && activity.MemberCharIds.Count > 0)
                teamCount = activity.MemberCharIds.Count;
            if (teamCount <= 0 && leaderId == 0)
                teamCount = 1;
            bool inZone = pose.HasValue && !poseStale && IsInEntranceZone(pose.Value, cfg);

            // 退出副本兜底：Doing 后超过 8 秒，新的坐标包又回到入口范围，说明已经出本回到门口
            if (unstable && inDungeon && inZone && now - inDungeonAtMs > 8000)
            {
                lock (_gate)
                {
                    _inDungeon = false;
                    _lastActivityWasDoing = false;
                    _activity = null;
                }
                _loopPrevActivityState = TeamActivityStateCode.None;
                _enterClickAtMs = 0;
                _voteClickCount = 0;
                _lastVoteClickMs = 0;
                inDungeon = false;
                activity = null;
                _log.LogInfo("[实时触发] 检测到已回到入口范围，重新开始下一轮");
            }

            // 身份判定：优先用队伍 leaderId，其次用本次活动发起者 creator_char_id；都未知时按队长流程尝试，活动到来后再纠正
            bool roleConfirmed = false;
            bool isLeader = false;
            if (selfId > 0)
            {
                if (leaderId > 0)
                {
                    isLeader = leaderId == selfId;
                    roleConfirmed = true;
                }
                else if (activity != null && activity.CreatorCharId > 0)
                {
                    isLeader = activity.CreatorCharId == selfId;
                    roleConfirmed = true;
                }
                else
                {
                    isLeader = true; // 无队伍信息时先按队长/单人流程走
                }
            }

            if (roleConfirmed)
            {
                string roleKey = isLeader ? $"L:{selfId}:{leaderId}" : $"T:{selfId}:{leaderId}";
                if (roleKey != _lastRoleLogKey)
                {
                    _lastRoleLogKey = roleKey;
                    _log.LogInfo(isLeader
                        ? $"当前身份：队长（自己 {selfId}）"
                        : $"当前身份：队友（自己 {selfId}，队长 {leaderId}）");
                }
            }

            // 不在入口范围：队长/单人语音提醒一次，回到范围后重置
            if (unstable && pose.HasValue && !poseStale)
            {
                if (!inZone)
                {
                    if (!inDungeon && !_outOfRangeAnnounced && (!roleConfirmed || isLeader))
                    {
                        _outOfRangeAnnounced = true;
                        _log.LogInfo("当前不在不稳定空间坐标范围内，请前往 不稳定空间");
                        _voice.Speak("当前不在不稳定空间坐标范围内请前往 不稳定空间");
                    }
                }
                else
                {
                    _outOfRangeAnnounced = false;
                }
            }
            else if (!unstable)
            {
                _outOfRangeAnnounced = false;
            }

            string roleText = roleConfirmed ? (isLeader ? "队长" : "队友") : "身份待确认";
            string stateText = requiresForeground && !foreground
                ? "游戏未在前台"
                : inDungeon
                    ? "副本中"
                    : inZone ? "入口范围内" : "等待前往入口";
            if (isLeader && !inDungeon && teamCount >= 3 && teamCount < 5)
                stateText = inZone ? $"入口范围内 · 等待满5人({teamCount}/5)" : $"等待满5人({teamCount}/5)";
            SetStatus($"{roleText} · {stateText}");

            if (requiresForeground && !foreground && !IsAutoActivateOnBackground(cfg))
            {
                ResetTransientHits();
                return;
            }

            if (frame == null) return;
            using var bgr = ImageHelper.BitmapSourceToBgrMat(frame);
            if (bgr == null || bgr.Empty()) return;

            if (autoStory) ProcessAutoStory(bgr, cfg, now);
            if (unstable) ProcessUnstableSpace(bgr, cfg, activity, inZone, poseStale, inDungeon, isLeader, teamCount, now);
        }

        private static bool IsAutoActivateOnBackground(AppConfig cfg) =>
            string.Equals(cfg.RealtimeNotForegroundAction, AppConfig.RealtimeNotForegroundActivate, StringComparison.Ordinal);

        /// <summary>执行按键/点击前确认游戏在前台；选择「自动切回游戏并继续」时按需激活游戏窗口。</summary>
        private bool EnsureForegroundForAction(AppConfig cfg)
        {
            if (!_input.RequiresForeground) return true;
            if (_window.IsGameForeground) return true;
            if (!IsAutoActivateOnBackground(cfg)) return false;

            long now = Environment.TickCount64;
            if (now - _lastForegroundActivationAttemptMs < 1000) return false;
            _lastForegroundActivationAttemptMs = now;

            if (_window.ActivateGameWindow())
            {
                _log.LogInfo("[实时触发] 检测到需要操作，已自动将游戏窗口切回前台");
                return true;
            }

            if (!_foregroundActivateFailedLogged)
            {
                _foregroundActivateFailedLogged = true;
                _log.LogWarning("[实时触发] 自动切回游戏窗口失败，请手动点击游戏窗口后重试");
            }
            return false;
        }

        private void ResetTransientHits()
        {
            _autoStoryHits = 0;
            _enterHits = 0;
            _cancelHits = 0;
            _confirmHits = 0;
            _reviveHits = 0;
        }

        private bool IsInEntranceZone(SelfWorldPose pose, AppConfig cfg)
        {
            double dx = pose.X - cfg.RealtimeEntranceCenterX;
            double dz = pose.Z - cfg.RealtimeEntranceCenterZ;
            return dx * dx + dz * dz <= cfg.RealtimeEntranceRadius * cfg.RealtimeEntranceRadius;
        }

        private void ProcessAutoStory(Mat bgr, AppConfig cfg, long now)
        {
            // 识别模板按 3440×1440 参考分辨率采集；标准帧固定 1920×1080，按帧高比例换算出多档模板缩放兜底 UI 缩放差异
            var roi = new Rect((int)(bgr.Width * 0.78), 0, Math.Max(1, (int)(bgr.Width * 0.22)), Math.Max(1, (int)(bgr.Height * 0.26)));
            double baseScale = bgr.Height / 1440.0;
            double[] scales =
            {
                baseScale * 0.85, baseScale, baseScale * 1.15, bgr.Height / 1080.0
            };

            bool found = false;
            var tried = new List<int>();
            foreach (double s in scales)
            {
                double safeScale = Math.Clamp(s, 0.4, 2.0);
                int bucket = (int)Math.Round(safeScale * 100);
                if (tried.Contains(bucket)) continue;
                tried.Add(bucket);
                if (_matcher.Match(bgr, RealtimeTemplateId.AutoPass, roi, safeScale, 0.86) != null)
                {
                    found = true;
                    break;
                }
            }

            _autoStoryHits = found ? _autoStoryHits + 1 : 0;
            if (_autoStoryHits >= 2 && now - _lastEscMs >= 1800)
            {
                if (!EnsureForegroundForAction(cfg))
                {
                    _autoStoryHits = 0;
                    return;
                }
                _autoStoryHits = 0;
                _lastEscMs = now;
                _input.PressKey(_window.Handle, VkEscape);
                _log.LogInfo("按键esc 跳过对话");
            }
        }

        private void ProcessUnstableSpace(
            Mat bgr, AppConfig cfg, TeamActivityEvent? activity,
            bool inZone, bool poseStale, bool inDungeon, bool isLeader, int teamCount, long now)
        {
            // 帧已归一化为 1920×1080 标准帧：基准 ROI 为 1:1；保留比例/居中换算以兼容非标准帧
            double scale = Math.Min(bgr.Width / UiReferenceWidth, bgr.Height / UiReferenceHeight);
            double offsetX = (bgr.Width - UiReferenceWidth * scale) / 2.0;
            double offsetY = (bgr.Height - UiReferenceHeight * scale) / 2.0;

            Rect MapRoi(Rect r) => new(
                (int)Math.Round(offsetX + r.X * scale),
                (int)Math.Round(offsetY + r.Y * scale),
                Math.Max(1, (int)Math.Round(r.Width * scale)),
                Math.Max(1, (int)Math.Round(r.Height * scale)));

            // 复活优先：任何身份/任何阶段，阵亡 UI 出现就点
            var revive = _matcher.Match(bgr, RealtimeTemplateId.Revive, MapRoi(ReviveRefRoi), scale, 0.76);
            _reviveHits = revive != null ? _reviveHits + 1 : 0;
            if (revive != null && (_reviveHits >= 2 || revive.Score >= 0.9) && now - _lastReviveClickMs >= 2500
                && EnsureForegroundForAction(cfg))
            {
                ClickMatch(revive);
                _lastReviveClickMs = now;
                _lastClickMs = now;
                _reviveHits = 0;
                _log.LogInfo("点击复活");
            }

            var enter = _matcher.Match(bgr, RealtimeTemplateId.EnterDungeon, MapRoi(EnterDungeonRefRoi), scale, 0.76);
            var cancel = _matcher.Match(bgr, RealtimeTemplateId.Cancel, MapRoi(CancelRefRoi), scale, 0.76);
            var confirm = _matcher.Match(bgr, RealtimeTemplateId.TeammateConfirm, MapRoi(ConfirmRefRoi), scale, 0.76);

            _enterHits = enter != null ? _enterHits + 1 : 0;
            _cancelHits = cancel != null ? _cancelHits + 1 : 0;
            _confirmHits = confirm != null ? _confirmHits + 1 : 0;

            bool enterReady = enter != null && (_enterHits >= 2 || enter.Score >= 0.9);
            bool cancelReady = cancel != null && (_cancelHits >= 2 || cancel.Score >= 0.9);
            bool confirmReady = confirm != null && (_confirmHits >= 2 || confirm.Score >= 0.9);

            int state = activity?.State ?? TeamActivityStateCode.None;
            int sceneId = activity?.SceneId ?? 0;

            if (state != _loopPrevActivityState)
            {
                if (state == TeamActivityStateCode.None || state == TeamActivityStateCode.End || state == TeamActivityStateCode.Doing)
                {
                    _enterClickAtMs = 0;
                    _voteClickKey = string.Empty;
                    _voteClickCount = 0;
                    _lastVoteClickMs = 0;
                    _lastLeaderWaitKey = string.Empty;
                }
                _loopPrevActivityState = state;
            }

            var selected = ParseSelectedIds(cfg.RealtimeUnstableDungeonIds);
            bool activityOpen = state == TeamActivityStateCode.Start || state == TeamActivityStateCode.Checking || state == TeamActivityStateCode.Voting;
            bool voting = state == TeamActivityStateCode.Voting && sceneId > 0;
            bool selectedDungeon = sceneId > 0 && selected.Contains(sceneId);

            if (voting)
            {
                string voteKey = $"{activity!.ActivityId}:{activity.Time}:{sceneId}:{activity.CreatorCharId}";
                if (voteKey != _voteClickKey)
                {
                    _voteClickKey = voteKey;
                    _voteClickCount = 0;
                    _lastVoteClickMs = 0;
                }

                // 识别到确认弹窗立刻点击，之后按 300ms 节奏持续重试到窗口消失，不设次数上限
                bool voteClickAllowed = now - _lastVoteClickMs >= ClickCooldownMs;

                if (isLeader)
                {
                    if (selectedDungeon)
                    {
                        if (_lastLeaderWaitKey != voteKey)
                        {
                            _lastLeaderWaitKey = voteKey;
                            _log.LogInfo($"[实时触发] 目标副本在勾选列表内：{DungeonName(sceneId)}({sceneId})，等待队友确认");
                        }
                    }
                    else if (cancelReady && voteClickAllowed && EnsureForegroundForAction(cfg))
                    {
                        ClickMatch(cancel!);
                        _lastClickMs = now;
                        _lastVoteClickMs = now;
                        _voteClickCount++;
                        _cancelHits = 0;
                        _log.LogInfo($"点击取消（第 {_voteClickCount} 次）");
                    }
                }
                else
                {
                    if (selectedDungeon)
                    {
                        if (confirmReady && voteClickAllowed && EnsureForegroundForAction(cfg))
                        {
                            ClickMatch(confirm!);
                            _lastClickMs = now;
                            _lastVoteClickMs = now;
                            _voteClickCount++;
                            _confirmHits = 0;
                            _log.LogInfo($"点击确认（第 {_voteClickCount} 次）");
                        }
                    }
                    else if (cancelReady && voteClickAllowed && EnsureForegroundForAction(cfg))
                    {
                        ClickMatch(cancel!);
                        _lastClickMs = now;
                        _lastVoteClickMs = now;
                        _voteClickCount++;
                        _cancelHits = 0;
                        _log.LogInfo($"点击取消（第 {_voteClickCount} 次）");
                    }
                }
                return;
            }

            if (inDungeon || state == TeamActivityStateCode.Doing)
            {
                _enterClickAtMs = 0;
                _voteClickCount = 0;
                return;
            }

            // 队长流程：站在入口范围 → 按 F → UI 出现后按队伍人数处理模式与进入副本
            // 队友只在上面 Voting 分支点确认/取消，不主动开面板、不点进入副本
            if (!isLeader) return;
            if (activityOpen && state != TeamActivityStateCode.None) return; // Start/Checking 等服务端出确认弹窗

            // 队伍人数规则：1~2 人走单/双人模式；超过 2 人（3~4 人）不按 F，满 5 人才交互；5 人直接进副本
            if (teamCount <= 0)
            {
                if (_lastTeamCountLogKey != "UNKNOWN")
                {
                    _lastTeamCountLogKey = "UNKNOWN";
                    _log.LogInfo("[实时触发] 队伍人数同步中，暂不按F/进入副本");
                }
                return;
            }
            if (teamCount > 2 && teamCount < 5)
            {
                string waitKey = $"WAIT5:{teamCount}";
                if (_lastTeamCountLogKey != waitKey)
                {
                    _lastTeamCountLogKey = waitKey;
                    _log.LogInfo($"[实时触发] 当前队伍 {teamCount} 人，超过2人需满5人才按F交互，等待队友");
                }
                return;
            }
            _lastTeamCountLogKey = string.Empty;

            var singleDuo = _matcher.Match(bgr, RealtimeTemplateId.SingleDuo, MapRoi(SingleDuoRefRoi), scale, 0.74);
            if (enterReady)
            {
                if (teamCount <= 2)
                {
                    if (singleDuo == null)
                    {
                        if (_lastLeaderWaitKey != "NO_SINGLE_DUO_TPL")
                        {
                            _lastLeaderWaitKey = "NO_SINGLE_DUO_TPL";
                            _log.LogWarning("[实时触发] 未识别到「单/双人」模式选项，等待界面刷新");
                        }
                        return;
                    }
                    if (!IsCheckboxChecked(bgr, singleDuo, scale))
                    {
                        if (now - _lastClickMs >= ClickCooldownMs && now - _lastSingleDuoClickMs >= 1200
                            && EnsureForegroundForAction(cfg))
                        {
                            ClickSingleDuo(singleDuo, scale);
                            _lastClickMs = now;
                            _lastSingleDuoClickMs = now;
                            _enterHits = 0;
                            _log.LogInfo("[实时触发] 点击单/双人模式");
                        }
                        return;
                    }
                }

                if (_enterClickAtMs == 0 && now - _lastClickMs >= ClickCooldownMs)
                {
                    if (!EnsureForegroundForAction(cfg)) return;
                    ClickMatch(enter!);
                    _enterClickAtMs = now;
                    _lastClickMs = now;
                    _enterHits = 0;
                    _log.LogInfo(teamCount <= 2 ? "点击进入副本（单/双人模式）" : $"点击进入副本（多人组队 {teamCount}/5）");
                }
                else if (_enterClickAtMs > 0 && now - _enterClickAtMs > 6000)
                {
                    // 6 秒还没等到服务端响应，允许重新点击
                    _enterClickAtMs = 0;
                }
                return;
            }

            if (inZone && !poseStale && _enterClickAtMs == 0)
            {
                if (now - _lastFPressMs >= FPressCooldownMs && now - _lastClickMs >= ClickCooldownMs
                    && EnsureForegroundForAction(cfg))
                {
                    _input.PressKey(_window.Handle, VkF);
                    _lastFPressMs = now;
                    _enterHits = 0;
                    _log.LogInfo(teamCount <= 2
                        ? "[实时触发] 已在入口坐标范围内（单/双人模式），按F打开不稳定空间界面"
                        : $"[实时触发] 已在入口坐标范围内（多人组队 {teamCount}/5），按F打开不稳定空间界面");
                }
            }
        }

        /// <summary>识别「单/双人」复选框是否已勾选：勾选后框内为青色对勾，未勾选为白色空框。</summary>
        private static bool IsCheckboxChecked(Mat bgr, TemplateMatchResult match, double scale)
        {
            // 模板只取「单/双人」文字（勾选后文字不变），复选框在文字左侧 30px 处
            int x0 = match.Rect.X - (int)Math.Round(30 * scale);
            int y0 = match.Rect.Y + (int)Math.Round(11 * scale);
            int w = Math.Max(4, (int)Math.Round(22 * scale));
            int h = Math.Max(4, (int)Math.Round(22 * scale));
            int x1 = Math.Clamp(x0 + w, 0, bgr.Width);
            int y1 = Math.Clamp(y0 + h, 0, bgr.Height);
            x0 = Math.Clamp(x0, 0, Math.Max(0, x1 - 1));
            y0 = Math.Clamp(y0, 0, Math.Max(0, y1 - 1));
            if (x1 <= x0 || y1 <= y0) return false;

            int cyan = 0, total = 0;
            int step = Math.Max(1, (int)Math.Round(scale));
            for (int y = y0; y < y1; y += step)
            {
                for (int x = x0; x < x1; x += step)
                {
                    var p = bgr.At<Vec3b>(y, x);
                    int b = p.Item0, g = p.Item1, r = p.Item2;
                    if (g > r + 20 && b > r + 10) cyan++;
                    total++;
                }
            }
            return total > 0 && cyan >= Math.Max(4, total * 0.25);
        }

        private void ClickSingleDuo(TemplateMatchResult match, double scale)
        {
            int x = match.Rect.X - (int)Math.Round(18 * scale);
            int y = match.Rect.Y + (int)Math.Round(20 * scale);
            var (clientX, clientY) = _coordMapper.LogicalToClient(_window.Handle, x, y);
            _input.ClickWindow(_window.Handle, clientX, clientY);
        }

        private static HashSet<int> ParseSelectedIds(string? raw)
        {
            var set = new HashSet<int>();
            if (string.IsNullOrWhiteSpace(raw)) return set;
            foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out int id) && id > 0) set.Add(id);
            }
            return set;
        }

        private void ClickMatch(TemplateMatchResult match)
        {
            // 帧已归一化为 1920×1080 标准帧，匹配中心即 1080P 逻辑坐标，经坐标映射还原为屏幕物理坐标
            var (clientX, clientY) = _coordMapper.LogicalToClient(_window.Handle, match.Center.X, match.Center.Y);
            _input.ClickWindow(_window.Handle, clientX, clientY);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _lifecycle.Unregister(this); } catch { }
            try { _capture.TriggerDemand = false; } catch { }
            try { _dps.SelfPoseUpdated -= OnSelfPoseUpdated; } catch { }
            try { _dps.TeamRosterUpdated -= OnTeamRosterUpdated; } catch { }
            try { _dps.TeamInfoUpdated -= OnTeamInfoUpdated; } catch { }
            try { _dps.TeamMemberLeft -= OnTeamMemberLeft; } catch { }
            try { _dps.TeamActivityUpdated -= OnTeamActivityUpdated; } catch { }
            try { _dps.TeamVoteResultReceived -= OnTeamVoteResultReceived; } catch { }
            try { _capture.FrameCaptured -= OnFrameCaptured; } catch { }
            try { _config.Changed -= OnConfigChanged; } catch { }
            try { _cts?.Cancel(); } catch { }
            try { _loopTask?.Wait(500); } catch { }
            _cts?.Dispose();
            _matcher.Dispose();
        }
    }
}