using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using TrustStar.Helpers.Input;
using TrustStar.Models;
using TrustStar.Models.AdventureIndex;
using TrustStar.Models.Ocr;
using TrustStar.Models.PlayerState;
using TrustStar.Models.Yiciyuan;
using TrustStar.Services.AdventureIndex.UnstableSpace;
using TrustStar.Services.Capture;
using TrustStar.Services.InputGuard;
using TrustStar.Services.Interfaces;
using TrustStar.Services.RealtimeTriggers;
using TrustStar.Services.Yiciyuan;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 冒险索引 · 不稳定空间模块（仅处理卡尼曼试炼 6024 / 镜中的审判 6595）：
    /// 1) 进本沿用实时触发的抓包方案（TeamNtf TeamActivity 的 Voting 状态 + SceneId 判定，不用副本标题模板匹配：
    ///    随机到 6024/6595 就点确认/等待，随机到其它副本点取消重随）；当前场景 ID 来自抓包自身场景属性（attr 341），
    ///    进入 6024/6595 后按各自线路自动执行。
    /// 2) 卡尼曼试炼 / 镜中的审判按各自线路执行（大师 6 池线路，含第三跳台 + Boss 机关）。
    /// 3) 副本内战斗 / 脱战 / 死亡走抓包（attr 104 战斗状态、attr 11 动作状态），交互目标来自附近实体抓包（attr 10 配置 ID + attr 52 坐标）。
    /// 4) 通关结算、复活、赛季商店购买用模板点击；赛季商店购买按「设置 → 不稳定空间 · 赛季商店购买」的配置执行。
    /// 说明：镜头绝对朝向由短按 W 的净位移估算（look_at）；跳台按键使用单次前台租约内的连续按键序列（W 全程按住）。
    /// </summary>
    public sealed class UnstableSpaceService : IUnstableSpaceService
    {
        private const string LogPrefix = "[不稳定空间]";
        private const string TriggerDemandOwner = "UnstableSpace";

        private const ushort VkEscape = 0x1B;
        private const ushort VkSpace = 0x20;
        private const ushort VkA = 0x41;
        private const ushort VkD = 0x44;
        private const ushort VkW = 0x57;
        private const ushort VkS = 0x53;
        private const ushort VkF = 0x46;
        private const ushort VkH = 0x48;
        private const ushort VkO = 0x4F;
        private const ushort VkQ = 0x51;
        private const ushort VkLShift = 0xA0;
        private const ushort VkRControl = 0xA3;

        private const double UiReferenceWidth = 1920.0;
        private const double UiReferenceHeight = 1080.0;
        /// <summary>相对鼠标转动镜头的像素/度。</summary>
        private const double MousePixelsPerDegree = 9.6;

        /// <summary>跳台按键序列的单步类型。</summary>
        private enum JumpStepKind
        {
            /// <summary>按下并保持（直到后续抬起步骤）。</summary>
            Down,
            /// <summary>抬起已按住的键。</summary>
            Up,
            /// <summary>短按一次：按下 → 保持 HoldMs → 抬起。</summary>
            Tap,
        }

        /// <summary>跳台按键序列的一步：动作类型 / 按键 / 短按保持毫秒 / 执行后等待毫秒。</summary>
        private readonly record struct JumpStep(JumpStepKind Kind, ushort Key, int HoldMs, int AfterMs);

        private readonly IConfigService _config;
        private readonly IDpsEngine _dps;
        private readonly IPlayerStateService _playerState;
        private readonly ICaptureEngineService _capture;
        private readonly IGameWindowBindingService _window;
        private readonly IForegroundInputGuard _guard;
        private readonly ICoordinateMapper _coordMapper;
        private readonly CaptureBusinessLifecycleService _lifecycle;
        private readonly IOcrService _ocr;
        private readonly ILogService _log;
        private readonly UnstableSpaceTemplateMatcher _matcher = new();
        private readonly YiciyuanWalkController _walker;

        private readonly object _lifecycleGate = new();
        private readonly object _frameGate = new();
        private readonly object _statusGate = new();
        private CancellationTokenSource? _cts;
        private Task? _worker;
        private volatile bool _running;
        private bool _hooked;
        private bool _disposed;

        private Mat? _frameBuffer;
        private Mat? _workFrame;

        private string _statusText = "未启动";

        // 抓包缓存：队伍活动（Voting 判定）与队伍身份
        private int _activityState = TeamActivityStateCode.None;
        private int _activitySceneId;
        private int _activityMemberCount;
        private long _activityCreatorCharId;
        private long _selfCharId;
        private long _teamLeaderId;
        private int _teamMemberCount;
        private bool _enteringDungeon;
        private long _enteringSinceMs;

        // 通关统计 & 购买节流
        private int _clearCount;
        private int _lastRedeemClearCount;

        // 入口界面交互节流
        private long _lastSingleDuoClickMs;
        private long _lastEnterClickAtMs;
        private long _lastFPressAtMs;

        // 镜头朝向估算（look_at 用，短按 W 的净位移求镜头前向）
        private bool _cameraYawKnown;
        private double _cameraYawDeg;

        public AdventureModuleId ModuleId => AdventureModuleId.UnstableSpace;
        public string DisplayName => "不稳定空间";
        public bool IsRunning => _running;
        public string BusinessName => "不稳定空间";
        public string StatusText { get { lock (_statusGate) return _statusText; } }

        /// <summary>状态文本变化（可能在任意线程触发，订阅方自行切 UI 线程）。</summary>
        public event Action? StatusChanged;

        public UnstableSpaceService(
            IConfigService config,
            IDpsEngine dps,
            IPlayerStateService playerState,
            ICaptureEngineService capture,
            IGameWindowBindingService window,
            IForegroundInputGuard guard,
            ICoordinateMapper coordMapper,
            CaptureBusinessLifecycleService lifecycle,
            IOcrService ocr,
            ILogService log)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _dps = dps ?? throw new ArgumentNullException(nameof(dps));
            _playerState = playerState ?? throw new ArgumentNullException(nameof(playerState));
            _capture = capture ?? throw new ArgumentNullException(nameof(capture));
            _window = window ?? throw new ArgumentNullException(nameof(window));
            _guard = guard ?? throw new ArgumentNullException(nameof(guard));
            _coordMapper = coordMapper ?? throw new ArgumentNullException(nameof(coordMapper));
            _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));
            _ocr = ocr ?? throw new ArgumentNullException(nameof(ocr));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _walker = new YiciyuanWalkController(guard, playerState, log);
            _lifecycle.Register(this);
            _dps.TeamActivityUpdated += OnTeamActivityUpdated;
            _dps.TeamInfoUpdated += OnTeamInfoUpdated;
            _dps.TeamRosterUpdated += OnTeamRosterUpdated;
            _dps.TeamMemberLeft += OnTeamMemberLeft;
        }

        public Task<bool> StartAsync(CancellationToken cancellationToken = default)
        {
            lock (_lifecycleGate)
            {
                if (_running) return Task.FromResult(true);
                if (_disposed) return Task.FromResult(false);
                _running = true;
                _cts = new CancellationTokenSource();
                _clearCount = 0;
                _lastRedeemClearCount = 0;
                _activityState = TeamActivityStateCode.None;
                _activitySceneId = 0;
                _activityMemberCount = 0;
                _activityCreatorCharId = 0;
                _enteringDungeon = false;
                _enteringSinceMs = 0;
                _cameraYawKnown = false;
                _lastSingleDuoClickMs = 0;
                _lastEnterClickAtMs = 0;
                _lastFPressAtMs = 0;
            }

            if (!_hooked)
            {
                _capture.FrameMatCaptured += OnFrameCaptured;
                _hooked = true;
            }
            _capture.SetTriggerDemand(TriggerDemandOwner, true);
            SetStatus("已启动，等待进入不稳定空间");
            var token = _cts!.Token;
            _worker = Task.Run(() => RunAsync(token));
            _log.Log($"{LogPrefix} 已启动：仅处理卡尼曼试炼（6024）/ 镜中的审判（6595），进本走实时触发同款抓包");
            foreach (var def in UnstableSpaceTemplateCatalog.All)
            {
                if (def.Required && !UnstableSpaceTemplateCatalog.IsAvailable(def.Id))
                    _log.LogWarning($"{LogPrefix} 模板缺失：{def.FileName}（{def.Description}）");
            }
            return Task.FromResult(true);
        }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            CancellationTokenSource? cts;
            Task? worker;
            lock (_lifecycleGate)
            {
                if (!_running && _cts == null) return;
                _running = false;
                cts = _cts;
                _cts = null;
                worker = _worker;
                _worker = null;
            }
            try { cts?.Cancel(); } catch { }
            if (worker != null)
            {
                try { await Task.WhenAny(worker, Task.Delay(5000, cancellationToken)).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            CleanupAfterStop();
            SetStatus("未启动");
            _log.Log($"{LogPrefix} 已停止");
        }

        public bool StopForCaptureEngineStopped()
        {
            if (!_running) return false;
            try { StopAsync().GetAwaiter().GetResult(); }
            catch (Exception ex) { _log.LogDebug($"{LogPrefix} 截图引擎停止回调异常：{ex.Message}"); }
            return true;
        }

        private void CleanupAfterStop()
        {
            if (_hooked)
            {
                try { _capture.FrameMatCaptured -= OnFrameCaptured; } catch { }
                _hooked = false;
            }
            try { _capture.SetTriggerDemand(TriggerDemandOwner, false); } catch { }
            try { _walker.EndWalk(); } catch { }
        }

        private void OnTeamActivityUpdated(TeamActivityEvent evt)
        {
            lock (_lifecycleGate)
            {
                _activityState = evt.State;
                _activitySceneId = evt.SceneId;
                _activityMemberCount = evt.MemberCharIds?.Count ?? 0;
                if (evt.CreatorCharId > 0) _activityCreatorCharId = evt.CreatorCharId;
                if (evt.State == TeamActivityStateCode.Doing)
                {
                    if (!_enteringDungeon)
                    {
                        _enteringDungeon = true;
                        _enteringSinceMs = Environment.TickCount64;
                    }
                }
                else if (evt.State == TeamActivityStateCode.None)
                {
                    // 回到入口界面后由 RunEntranceAsync 的 8 秒兜底解除进入中标记，这里不直接清
                }
            }
        }

        private void OnTeamInfoUpdated(TeamInfoUpdatedEvent evt)
        {
            lock (_lifecycleGate)
            {
                if (evt.SelfCharId > 0) _selfCharId = evt.SelfCharId;
                if (evt.MemberCount > 0) _teamMemberCount = evt.MemberCount;
                if (evt.IsDissolved || evt.TeamId == 0)
                {
                    _teamLeaderId = 0;
                    if (evt.IsDissolved) _teamMemberCount = 0;
                }
                else if (evt.LeaderId > 0)
                {
                    _teamLeaderId = evt.LeaderId;
                }
            }
        }

        private void OnTeamRosterUpdated(TeamRosterUpdatedEvent evt)
        {
            lock (_lifecycleGate)
            {
                if (evt.SelfUid > 0) _selfCharId = evt.SelfUid;
                _teamMemberCount = evt.Members?.Count ?? 0;
            }
        }

        private void OnTeamMemberLeft(TeamMemberLeftEvent evt)
        {
            lock (_lifecycleGate)
            {
                if (_teamMemberCount > 0) _teamMemberCount = Math.Max(0, _teamMemberCount - 1);
                if (evt.SelfCharId > 0) _selfCharId = evt.SelfCharId;
            }
        }

        private void OnFrameCaptured(Mat frame, long timestampMs)
        {
            if (frame.Empty()) return;
            lock (_frameGate)
            {
                if (_frameBuffer == null || _frameBuffer.Size() != frame.Size() || _frameBuffer.Type() != frame.Type())
                {
                    _frameBuffer?.Dispose();
                    _frameBuffer = new Mat(frame.Size(), frame.Type());
                }
                frame.CopyTo(_frameBuffer);
            }
        }

        /// <summary>取最新一帧的副本（复用工作缓冲）；同一轮逻辑里需要多次匹配时应只取一次帧再分别匹配。</summary>
        private Mat? GrabFrame()
        {
            lock (_frameGate)
            {
                if (_frameBuffer == null) return null;
                if (_workFrame == null || _workFrame.Size() != _frameBuffer.Size() || _workFrame.Type() != _frameBuffer.Type())
                {
                    _workFrame?.Dispose();
                    _workFrame = new Mat();
                }
                _frameBuffer.CopyTo(_workFrame);
                return _workFrame;
            }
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

        private IntPtr Hwnd => _window.IsBound && _window.IsGameVisible ? _window.Handle : IntPtr.Zero;

        // ───────────────────────── 主循环 ─────────────────────────

        private async Task RunAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        if (!_window.IsBound) _window.BindToGameWindow(quiet: true);
                        if (!_window.IsGameVisible) { SetStatus("等待游戏窗口"); await Task.Delay(500, token); continue; }
                        if (!_capture.IsRunning) { SetStatus("等待在「启动」页启动截图引擎"); await Task.Delay(500, token); continue; }

                        var player = _playerState.Current;
                        int sceneId = player.HasSceneInfo ? player.SceneId : 0;
                        if (UnstableSpaceRouteMath.IsSupportedScene(sceneId))
                        {
                            await RunDungeonAsync(sceneId, token);
                            continue;
                        }
                        if (sceneId == 0 && !player.HasSceneInfo) { SetStatus("等待抓包场景信息"); await Task.Delay(500, token); continue; }

                        await RunEntranceAsync(player, token);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        _log.LogError($"{LogPrefix} 流程异常：{ex.GetType().Name}: {ex.Message}");
                        _log.LogDebug($"{LogPrefix} 流程异常堆栈：{ex}");
                        SetStatus($"异常：{ex.Message}");
                        await Task.Delay(1000, token);
                    }
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                CleanupAfterStop();
                if (!_running) SetStatus("未启动");
            }
        }

        // ───────────────────────── 进本：抓包方案 ─────────────────────────

        private async Task RunEntranceAsync(PlayerStateSnapshot player, CancellationToken token)
        {
            int state, sceneId, activityMembers, teamMembers;
            long selfCharId, teamLeaderId, creatorCharId;
            bool entering;
            long enteringSince;
            lock (_lifecycleGate)
            {
                state = _activityState;
                sceneId = _activitySceneId;
                activityMembers = _activityMemberCount;
                teamMembers = _teamMemberCount;
                selfCharId = _selfCharId;
                teamLeaderId = _teamLeaderId;
                creatorCharId = _activityCreatorCharId;
                entering = _enteringDungeon;
                enteringSince = _enteringSinceMs;
            }

            long now = Environment.TickCount64;

            // 身份判定：自身 UID 优先取引擎抓包，其次队伍推送；队长优先队伍队长，其次活动发起者
            long engineUid = 0;
            if (!string.IsNullOrWhiteSpace(_dps.CurrentPlayerUid)) long.TryParse(_dps.CurrentPlayerUid, out engineUid);
            long selfId = engineUid > 0 ? engineUid : selfCharId;
            long leaderId = teamLeaderId > 0 ? teamLeaderId : creatorCharId;
            bool isLeader = true;
            if (selfId > 0 && leaderId > 0) isLeader = leaderId == selfId;

            // 1) 匹配确认阶段：只看抓包 SceneId（6024 / 6595 进本，其它副本取消重随）
            if (state == TeamActivityStateCode.Voting)
            {
                if (sceneId <= 0)
                {
                    SetStatus("等待匹配结果…");
                    await Task.Delay(300, token);
                    return;
                }
                if (UnstableSpaceRouteMath.IsSupportedScene(sceneId))
                {
                    SetStatus($"匹配到{UnstableSpaceRouteMath.SceneName(sceneId)}（{sceneId}），等待进本");
                    if (!isLeader) await ClickTemplateAsync(UnstableSpaceTemplateId.TeammateConfirm, 400, token);
                    await Task.Delay(300, token);
                }
                else
                {
                    SetStatus($"随机到其它副本（{sceneId}），取消匹配重新随机");
                    if (await ClickTemplateAsync(UnstableSpaceTemplateId.Cancel, 600, token))
                        _log.Log($"{LogPrefix} 随机到其它副本（{sceneId}），已点击取消");
                    await Task.Delay(800, token);
                }
                return;
            }

            // 进入副本后的兜底：已回到入口范围且超过 8 秒，说明本轮进本流程已结束，解除「进入中」标记
            if (entering)
            {
                bool backInZone = player.HasPosition && IsInEntranceZone(player);
                if (backInZone && now - enteringSince > 8000)
                {
                    lock (_lifecycleGate)
                    {
                        _enteringDungeon = false;
                        _activityState = TeamActivityStateCode.None;
                        _activitySceneId = 0;
                    }
                    _lastEnterClickAtMs = 0;
                    await Task.Delay(200, token);
                    return;
                }
                SetStatus("正在进入副本，等待抓包场景 ID（6024 / 6595）");
                await Task.Delay(400, token);
                return;
            }

            int teamCount = teamMembers;
            if (teamCount <= 0) teamCount = activityMembers;
            if (teamCount <= 0 && (leaderId == 0 || (selfId > 0 && leaderId == selfId))) teamCount = 1;

            // 服务端发起/确认中：等待出确认弹窗，不做其它操作
            if (state == TeamActivityStateCode.Start || state == TeamActivityStateCode.Checking)
            {
                SetStatus("等待匹配确认弹窗…");
                await Task.Delay(300, token);
                return;
            }

            // 队友不主动开面板、不点进入副本，只在上面的 Voting 分支响应确认/取消
            if (!isLeader)
            {
                SetStatus("队友：等待队长发起进入不稳定空间");
                await Task.Delay(500, token);
                return;
            }

            // 2) 主界面：入口触发区按 F 打开菜单 → 单/双人 → 进入副本
            if (!player.HasPosition) { SetStatus("等待角色坐标"); await Task.Delay(500, token); return; }
            if (!IsInEntranceZone(player)) { SetStatus("请前往不稳定空间入口附近"); await Task.Delay(800, token); return; }

            // 队伍人数规则：1~2 人走单/双人模式；3~4 人等待满 5 人；5 人直接进副本
            if (teamCount <= 0)
            {
                SetStatus("等待队伍人数同步…");
                await Task.Delay(400, token);
                return;
            }
            if (teamCount > 2 && teamCount < 5)
            {
                SetStatus($"队伍 {teamCount} 人，等待满 5 人后再进入");
                await Task.Delay(500, token);
                return;
            }

            now = Environment.TickCount64;
            var frame = GrabFrame();
            if (frame == null) { await Task.Delay(80, token); return; }
            var enter = _matcher.Match(frame, UnstableSpaceTemplateId.EnterDungeon);
            var singleDuo = _matcher.Match(frame, UnstableSpaceTemplateId.SingleDuo);

            if (enter != null)
            {
                if (teamCount <= 2)
                {
                    if (singleDuo == null)
                    {
                        SetStatus("等待「单人 / 双人」模式选项刷新…");
                        await Task.Delay(200, token);
                        return;
                    }
                    if (!UnstableSpaceEntryUi.IsSingleDuoChecked(frame, singleDuo, 1.0))
                    {
                        if (now - _lastSingleDuoClickMs >= 1200)
                        {
                            var (clickX, clickY) = UnstableSpaceEntryUi.SingleDuoClickPoint(singleDuo, 1.0);
                            if (ClickLogicalPoint(clickX, clickY, token))
                            {
                                _lastSingleDuoClickMs = now;
                                _lastEnterClickAtMs = 0;
                                _log.Log($"{LogPrefix} 已点击「单人 / 双人」复选框");
                            }
                        }
                        await Task.Delay(150, token);
                        return;
                    }
                }

                if (_lastEnterClickAtMs == 0)
                {
                    if (ClickLogicalPoint(enter.Center.X, enter.Center.Y, token))
                    {
                        _lastEnterClickAtMs = now;
                        SetStatus("已点击进入副本，等待抓包场景 ID（6024 / 6595）");
                        _log.Log(teamCount <= 2
                            ? $"{LogPrefix} 已点击进入副本（单/双人模式）"
                            : $"{LogPrefix} 已点击进入副本（多人组队 {teamCount}/5）");
                    }
                }
                else if (now - _lastEnterClickAtMs > 6000)
                {
                    // 6 秒还没等到服务端响应（没有切场景/进入中状态），允许重新点击
                    _lastEnterClickAtMs = 0;
                }
                await Task.Delay(150, token);
                return;
            }

            // 菜单未打开：按 F 打开入口菜单
            if (now - _lastFPressAtMs >= 1500)
            {
                _lastFPressAtMs = now;
                if (await PressKeyAsync(VkF, 0, token))
                    _log.Log($"{LogPrefix} 已在入口按 F 打开不稳定空间菜单");
            }
            SetStatus("不稳定空间入口：按 F 打开菜单并选择副本");
            await Task.Delay(200, token);
        }

        private bool IsInEntranceZone(PlayerStateSnapshot player)
        {
            var cfg = _config.Current;
            return UnstableSpaceRouteMath.HorizontalDistance(player.X, player.Z, cfg.RealtimeEntranceCenterX, cfg.RealtimeEntranceCenterZ)
                   <= cfg.RealtimeEntranceRadius;
        }

        // ───────────────────────── 副本流程 ─────────────────────────

        private async Task RunDungeonAsync(int sceneId, CancellationToken token)
        {
            string name = UnstableSpaceRouteMath.SceneName(sceneId);
            bool cleared;
            try
            {
                cleared = sceneId == UnstableSpaceRouteMath.KanamiaTrialSceneId
                    ? await RunKanamiaTrialAsync(token)
                    : await RunMirrorJudgmentAsync(token);
            }
            finally
            {
                try { _walker.EndWalk(); } catch { }
            }

            if (!cleared)
            {
                SetStatus($"{name} 流程未完成，等待场景变化后重试");
                _log.LogWarning($"{LogPrefix} {name}（{sceneId}）流程未完成");
                await Task.Delay(3000, token);
                return;
            }

            _clearCount++;
            SetStatus($"{name} 已通关（累计 {_clearCount} 次）");
            _log.Log($"{LogPrefix} {name} 已通关（累计 {_clearCount} 次）");
            await WaitLeaveDungeonAsync(sceneId, token);
            await MaybePurchaseAsync(token);
        }

        /// <summary>通关后等待真正离开副本场景，避免仍在副本内时重跑整条线路或在本内按 O 打开商店。</summary>
        private async Task WaitLeaveDungeonAsync(int sceneId, CancellationToken token)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var p = _playerState.Current;
                if (p.HasSceneInfo && p.SceneId != sceneId) return;
                await Task.Delay(300, token);
            }
        }

        // ───────────── 卡尼曼试炼线路 ─────────────

        private const float KanamiaInstrumentX = 127.950f;
        private const float KanamiaInstrumentZ = 188.320f;
        private const int KanamiaFirstEntityUuid = 3473728;
        private const int KanamiaMonsterAttrId = 40324;
        private const int EntityTypeMonster = 1;
        private const int EntityTypeNpc = 2;
        private const int EntityTypePlayer = 10;
        private const int EntityTypeDummy = 11;
        private const int MirrorDummyAttrId = 3400013;

        private async Task<bool> RunKanamiaTrialAsync(CancellationToken token)
        {
            SetStatus("卡尼曼试炼：前往开启仪器");
            if (!await InvestigateAsync(KanamiaInstrumentX, KanamiaInstrumentZ, 1000, token)) return false;

            SetStatus("卡尼曼试炼：前往卡尼曼试炼战斗区域");
            if (!await MoveToAsync(127.548f, 186.092f, 1.0, 60000, token)) return false;
            if (!await MoveToAsync(126.823f, 150.646f, 1.0, 90000, token)) return false;
            if (!await MoveToAsync(127.337f, 129.118f, 1.0, 60000, token)) return false;

            if (!await KanamiaFightAsync("第一轮", token)) return false;
            if (!await InteractAsync("试炼实体", KanamiaFirstEntityUuid, null, null, scroll: false, moveDelayMs: 0, token)) return false;
            if (!await KanamiaFightAsync("第二轮", token)) return false;
            if (!await InteractAsync("怪物 40324", null, EntityTypeMonster, KanamiaMonsterAttrId, scroll: true, moveDelayMs: 4000, token)) return false;
            if (!await KanamiaFightAsync("第三轮", token)) return false;
            if (!await InteractAsync("NPC", null, EntityTypeNpc, null, scroll: false, moveDelayMs: 10000, token)) return false;

            SetStatus("卡尼曼试炼：跳过 Boss 出场动画");
            for (int i = 0; i < 3; i++)
            {
                await PressKeyAsync(VkEscape, 2000, token);
                var p = _playerState.Current;
                if (p.HasSceneInfo && p.SceneId != UnstableSpaceRouteMath.KanamiaTrialSceneId) return false;
            }

            var boss = await WaitTargetAsync("首领", null, EntityTypeMonster, null, 60000, token);
            if (boss == null) return false;
            if (!await MoveToAsync(boss.X, boss.Z, 1.0, 60000, token)) return false;
            await Task.Delay(1000, token);
            await ClickLogicalAsync(0.5, 0.5, 0, token);
            return await KanamiaFightAsync("首领", token) && await HandleEndAsync(UnstableSpaceRouteMath.KanamiaTrialSceneId, token);
        }

        /// <summary>卡尼曼试炼战斗：先按技能栏像素判断自动战斗是否已开启，未开启才按 H；结束时未确认关闭再按 H。</summary>
        private async Task<bool> KanamiaFightAsync(string label, CancellationToken token)
        {
            SetStatus($"卡尼曼试炼：{label}战斗中");
            if (DetectAutoCombatState() is not true)
                await PressKeyAsync(VkH, 0, token);
            try
            {
                if (!await WaitInCombatAsync(30000, token))
                {
                    _log.LogWarning($"{LogPrefix} 卡尼曼试炼 {label} 未进入战斗");
                    return false;
                }
                if (!await WaitOutOfCombatAsync(300000, token))
                {
                    _log.LogWarning($"{LogPrefix} 卡尼曼试炼 {label} 战斗超时");
                    return false;
                }
                return true;
            }
            finally
            {
                if (DetectAutoCombatState() is not false)
                    await PressKeyAsync(VkH, 100, token);
            }
        }

        private bool? DetectAutoCombatState()
        {
            var frame = GrabFrame();
            return frame == null ? null : UnstableSpaceAutoCombatDetector.Detect(frame);
        }

        private async Task<bool> InvestigateAsync(float x, float z, int interactionDelayMs, CancellationToken token)
        {
            SetStatus("准备交互开本仪器");
            await Task.Delay(2000, token);
            SetStatus($"前往调查点（{x:F1}, {z:F1}）");
            if (!await MoveToAsync(x, z, 1.5, 90000, token)) return false;
            if (interactionDelayMs > 0) await Task.Delay(interactionDelayMs, token);
            await PressKeyAsync(VkF, 0, token);
            await Task.Delay(1000, token);
            SetStatus("点击开本");
            await ClickLogicalAsync(0.632, 0.857, 8000, token);
            return true;
        }

        private async Task<NearbyEntitySnapshot?> WaitTargetAsync(
            string label, long? uuid, int? entityType, int? attrId, int timeoutMs, CancellationToken token)
        {
            SetStatus($"等待{label}出现");
            long deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                token.ThrowIfCancellationRequested();
                var target = FindClosestEntity(e =>
                    (uuid == null || e.Uuid == uuid)
                    && (entityType == null || e.EntType == entityType)
                    && (attrId == null || e.AttrId == attrId)
                    && e.HasPosition && !e.IsDead);
                if (target != null) return target;
                await Task.Delay(150, token);
            }
            _log.LogWarning($"{LogPrefix} 等待{label}超时");
            return null;
        }

        private NearbyEntitySnapshot? FindClosestEntity(Func<NearbyEntitySnapshot, bool> predicate)
        {
            var p = _playerState.Current;
            if (!p.HasPosition) return null;
            NearbyEntitySnapshot? best = null;
            double bestDistance = double.MaxValue;
            foreach (var e in _dps.GetNearbyEntities())
            {
                if (!predicate(e)) continue;
                double d = UnstableSpaceRouteMath.HorizontalDistance(p.X, p.Z, e.X, e.Z);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = e;
                }
            }
            return best;
        }

        private NearbyEntitySnapshot? FindEntityByUuid(long uuid)
        {
            foreach (var e in _dps.GetNearbyEntities())
                if (e.Uuid == uuid) return e;
            return null;
        }

        private async Task<bool> InteractAsync(
            string label, long? uuid, int? entityType, int? attrId, bool scroll, int moveDelayMs, CancellationToken token)
        {
            var target = await WaitTargetAsync(label, uuid, entityType, attrId, 60000, token);
            if (target == null) return false;
            if (moveDelayMs > 0) await Task.Delay(moveDelayMs, token);

            for (int attempt = 1; attempt <= 2; attempt++)
            {
                var current = FindEntityByUuid(target.Uuid);
                if (current == null) return true;
                SetStatus($"卡尼曼试炼：前往{label}交互（第{attempt}次）");
                if (!await MoveToAsync(current.X, current.Z, 1.0, 60000, token)) return false;
                await Task.Delay(1000, token);
                if (FindEntityByUuid(target.Uuid) == null) return true;
                if (scroll)
                {
                    await ScrollAtScreenCenterAsync(token);
                    await Task.Delay(200, token);
                }
                await PressKeyAsync(VkF, 0, token);
                if (await WaitUntilAsync(() => FindEntityByUuid(target.Uuid) == null, 3000, token)) return true;
            }
            _log.LogWarning($"{LogPrefix} {label}交互后仍未消失");
            return false;
        }

        /// <summary>把光标移到游戏窗口中心后滚动一格滚轮（用于交互目标列表滚动）。</summary>
        private async Task ScrollAtScreenCenterAsync(CancellationToken token)
        {
            var hwnd = Hwnd;
            if (hwnd == IntPtr.Zero) return;
            var (clientX, clientY) = _coordMapper.LogicalToClient(hwnd, (int)(UiReferenceWidth / 2), (int)(UiReferenceHeight / 2));
            var point = new Win32Input.POINT { X = clientX, Y = clientY };
            if (Win32Input.ClientToScreen(hwnd, ref point))
            {
                Win32Input.MouseMoveAbsolute(point.X, point.Y);
                await Task.Delay(80, token);
            }
            Win32Input.MouseWheel(-120);
        }

        // ───────────── 镜中的审判线路（大师 6 池） ─────────────

        private async Task<bool> RunMirrorJudgmentAsync(CancellationToken token)
        {
            await InvestigateAsync(-29.350f, -7.840f, 2000, token);

            SetStatus("镜中的审判：等待人机往前冲");
            await Task.Delay(4000, token);
            if (!await MoveToAsync(-9.190f, -19.024f, 2.0, 90000, token)) return false;
            await PressKeyAsync(VkH, 200, token);

            var monsters = new (int AttrId, float X, float Z)[]
            {
                (34017, -9.000f, -19.000f),
                (34018, -9.000f, 15.600f),
                (34019, 18.000f, 0.000f),
            };
            SetStatus("镜中的审判：大广场战斗中");
            if (!await ClearMonstersAsync(monsters, token)) return false;
            if (!await WaitOutOfCombatAsync(180000, token))
            {
                _log.LogWarning($"{LogPrefix} 镜中的审判 广场三个桩清完了但剩余小怪超时未脱战");
                return false;
            }
            await PressKeyAsync(VkH, 200, token);
            await PickupSpecialRewardAsync(1207, token);
            await Task.Delay(3000, token);

            SetStatus("镜中的审判：第一次跳台");
            await PressKeyAsync(VkSpace, 200, token);
            await PressKeyAsync(VkSpace, 2000, token);
            if (!await RetryJumpSequenceAsync(new Func<CancellationToken, Task<bool>>[] { JumpToArea2Async }, token)) return false;
            if (!await CompleteCombatAsync("第一个小浮空岛战斗中", 180000, token)) return false;

            SetStatus("镜中的审判：第二次跳台");
            await PressKeyAsync(VkSpace, 200, token);
            await PressKeyAsync(VkSpace, 2000, token);
            bool jump3Succeeded = await JumpToArea3Async(token);
            if (!IsInDungeon(UnstableSpaceRouteMath.MirrorJudgmentSceneId)) return false;
            if (!jump3Succeeded
                && !await RetryJumpSequenceAsync(new Func<CancellationToken, Task<bool>>[] { JumpToArea2Async, JumpToArea3Async }, token))
                return false;
            if (!await CompleteCombatAsync("第二个小浮空岛战斗中", 180000, token)) return false;

            // 不稳定空间属于大师 6 池：固定执行第三次跳台 + Boss 机关
            SetStatus("镜中的审判：第三次跳台");
            await PressKeyAsync(VkSpace, 200, token);
            await PressKeyAsync(VkSpace, 2000, token);
            bool jump4Succeeded = await JumpToArea4Async(token);
            if (!IsInDungeon(UnstableSpaceRouteMath.MirrorJudgmentSceneId)) return false;
            if (!jump4Succeeded
                && !await RetryJumpSequenceAsync(new Func<CancellationToken, Task<bool>>[] { JumpToArea2Async, JumpToArea3Async, JumpToArea4Async }, token))
                return false;
            if (!await CompleteCombatAsync("第三个小浮空岛战斗中", 180000, token)) return false;

            SetStatus("镜中的审判：前往Boss机关");
            if (!await MoveToAsync(124.370f, -5.790f, 0.2, 120000, token)) return false;
            await Task.Delay(1000, token);
            await PressKeyAsync(VkF, 0, token);

            SetStatus("镜中的审判：道中清完了，等待Boss动画");
            await Task.Delay(7000, token);
            var boss = FindClosestEntity(e => e.AttrId == 34000 && e.HasPosition);
            if (boss == null)
            {
                _log.LogWarning($"{LogPrefix} 镜中的审判 没有检测到 Boss（attr_id 34000）");
                return false;
            }
            SetStatus("镜中的审判：Boss战中");
            if (!await MoveToAsync(boss.X, boss.Z, 2.0, 120000, token)) return false;
            await ClickLogicalAsync(0.5, 0.5, 500, token);
            if (!await CompleteCombatAsync("Boss战", 420000, token)) return false;
            return await HandleEndAsync(UnstableSpaceRouteMath.MirrorJudgmentSceneId, token);
        }

        private async Task<bool> CompleteCombatAsync(string stateText, int timeoutMs, CancellationToken token)
        {
            SetStatus($"镜中的审判：{stateText}");
            await PressKeyAsync(VkH, 200, token);
            if (!await WaitInCombatAsync(30000, token))
            {
                await PressKeyAsync(VkH, 200, token);
                return false;
            }
            if (!await WaitOutOfCombatAsync(timeoutMs, token))
            {
                await PressKeyAsync(VkH, 200, token);
                return false;
            }
            await PressKeyAsync(VkH, 200, token);
            await PickupSpecialRewardAsync(1207, token);
            return true;
        }

        private async Task<bool> ClearMonstersAsync((int AttrId, float X, float Z)[] monsters, CancellationToken token)
        {
            foreach (var monster in monsters)
            {
                while (!await MoveToAsync(monster.X, monster.Z, 2.0, 90000, token))
                {
                    token.ThrowIfCancellationRequested();
                    if (!IsInDungeon(UnstableSpaceRouteMath.MirrorJudgmentSceneId)) return false;
                    await Task.Delay(1000, token);
                }
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    var entities = _dps.GetNearbyEntities();
                    if (!AnyAttrId(entities, monster.AttrId)) break;

                    var dummyPositions = new List<(double X, double Z)>();
                    foreach (var e in entities)
                    {
                        if (e.EntType == EntityTypeDummy && e.AttrId == MirrorDummyAttrId && e.HasPosition)
                            dummyPositions.Add((e.X, e.Z));
                    }
                    var p = _playerState.Current;
                    if (dummyPositions.Count > 0 && p.HasPosition && NearAny(p.X, p.Z, dummyPositions, 6.0))
                    {
                        var safe = UnstableSpaceRouteMath.FirstClockwiseSafePosition(p.X, p.Z, dummyPositions, 6.0);
                        if (safe.HasValue)
                            await MoveToAsync((float)safe.Value.X, (float)safe.Value.Z, 1.0, 30000, token);
                    }
                    await Task.Delay(200, token);
                }
            }
            return true;
        }

        private static bool AnyAttrId(IReadOnlyList<NearbyEntitySnapshot> entities, int attrId)
        {
            for (int i = 0; i < entities.Count; i++)
                if (entities[i].AttrId == attrId) return true;
            return false;
        }

        private static bool NearAny(double x, double z, IReadOnlyList<(double X, double Z)> positions, double minimumDistance)
        {
            for (int i = 0; i < positions.Count; i++)
                if (UnstableSpaceRouteMath.HorizontalDistance(x, z, positions[i].X, positions[i].Z) < minimumDistance) return true;
            return false;
        }

        private async Task<bool> RetryJumpSequenceAsync(Func<CancellationToken, Task<bool>>[] jumpSteps, CancellationToken token)
        {
            while (IsInDungeon(UnstableSpaceRouteMath.MirrorJudgmentSceneId))
            {
                token.ThrowIfCancellationRequested();
                bool allSucceeded = true;
                foreach (var step in jumpSteps)
                {
                    bool succeeded = await step(token);
                    if (!IsInDungeon(UnstableSpaceRouteMath.MirrorJudgmentSceneId)) return false;
                    if (!succeeded)
                    {
                        allSucceeded = false;
                        break;
                    }
                }
                if (allSucceeded) return true;
            }
            return false;
        }

        private bool IsInDungeon(int sceneId)
        {
            var p = _playerState.Current;
            return !p.HasSceneInfo || p.SceneId == sceneId;
        }

        // 三次跳台：走到起点 → 看地面 → 两次纠正视角 → 切步行修正站位 → 按键序列 → 没被传送回失败点即成功
        private Task<bool> JumpToArea2Async(CancellationToken token) => JumpToAreaAsync(
            startX: 22.693f, startZ: -12.085f, cameraDir: 90, startTolerance: 2.0,
            viaOrigin: true, tiltMouseDown: true,
            steps: new[]
            {
                new JumpStep(JumpStepKind.Down, VkW, 0, 820),
                new JumpStep(JumpStepKind.Tap, VkSpace, 180, 230),
                new JumpStep(JumpStepKind.Tap, VkSpace, 190, 210),
                new JumpStep(JumpStepKind.Tap, VkQ, 160, 1690),
                new JumpStep(JumpStepKind.Tap, VkQ, 110, 110),
                new JumpStep(JumpStepKind.Up, VkW, 0, 5000),
            }, token);

        private Task<bool> JumpToArea3Async(CancellationToken token) => JumpToAreaAsync(
            startX: 57.887f, startZ: -10.731f, cameraDir: 33, startTolerance: 2.0,
            viaOrigin: false, tiltMouseDown: true,
            steps: new[]
            {
                new JumpStep(JumpStepKind.Down, VkW, 0, 190),
                new JumpStep(JumpStepKind.Down, VkLShift, 0, 630),
                new JumpStep(JumpStepKind.Tap, VkSpace, 250, 290),
                new JumpStep(JumpStepKind.Tap, VkSpace, 230, 0),
                new JumpStep(JumpStepKind.Up, VkLShift, 0, 190),
                new JumpStep(JumpStepKind.Tap, VkQ, 180, 190),
                new JumpStep(JumpStepKind.Tap, VkQ, 140, 830),
                new JumpStep(JumpStepKind.Tap, VkSpace, 170, 280),
                new JumpStep(JumpStepKind.Tap, VkSpace, 180, 320),
                new JumpStep(JumpStepKind.Tap, VkQ, 170, 1370),
                new JumpStep(JumpStepKind.Tap, VkQ, 110, 110),
                new JumpStep(JumpStepKind.Up, VkW, 0, 5000),
            }, token);

        private Task<bool> JumpToArea4Async(CancellationToken token) => JumpToAreaAsync(
            startX: 91.977f, startZ: 21.035f, cameraDir: 135, startTolerance: 2.0,
            viaOrigin: false, tiltMouseDown: false,
            steps: new[]
            {
                new JumpStep(JumpStepKind.Down, VkW, 0, 120),
                new JumpStep(JumpStepKind.Tap, VkLShift, 560, 250),
                new JumpStep(JumpStepKind.Tap, VkSpace, 210, 300),
                new JumpStep(JumpStepKind.Tap, VkSpace, 180, 370),
                new JumpStep(JumpStepKind.Tap, VkQ, 170, 1920),
                new JumpStep(JumpStepKind.Tap, VkQ, 20, 0),
                new JumpStep(JumpStepKind.Up, VkW, 0, 5000),
            }, token);

        private async Task<bool> JumpToAreaAsync(
            float startX, float startZ, double cameraDir, double startTolerance,
            bool viaOrigin, bool tiltMouseDown, JumpStep[] steps, CancellationToken token)
        {
            if (viaOrigin && !await MoveToAsync(0f, 0f, 2.0, 90000, token)) return false;
            if (!await MoveToAsync(startX, startZ, startTolerance, 90000, token)) return false;

            // 看地面（第三次跳台不移动鼠标）
            if (tiltMouseDown && _window.IsBound && _window.IsGameForeground) Win32Input.MouseMoveRelative(0, 500);
            await LookAtAsync(cameraDir, token);
            await Task.Delay(1000, token);
            await LookAtAsync(cameraDir, token);
            // 释放普通走位占用的租约，同时保留按镜头朝向设定的方向基准
            if (_cameraYawKnown)
            {
                _walker.EndWalk();
                _walker.SetBasisFromCameraYaw(_cameraYawDeg);
            }

            // 切步行后先后退 1 秒再前进 0.5 秒修正站位，走到精确起点再切回跑步
            await PressKeyAsync(VkRControl, 200, token);
            if (!await HoldKeysAsync(new[] { VkS }, 1000, token)) return false;
            await Task.Delay(100, token);
            if (!await HoldKeysAsync(new[] { VkW }, 500, token)) return false;
            await Task.Delay(100, token);
            bool fineMoved = _cameraYawKnown
                ? await FineMoveToAsync(startX, startZ, 0.1, _cameraYawDeg, 30000, token)
                : await MoveToAsync(startX, startZ, 0.1, 30000, token);
            if (!fineMoved) return false;
            await PressKeyAsync(VkRControl, 200, token);

            if (!await RunJumpKeySequenceAsync(steps, token)) return false;
            bool teleported = IsTeleportedBack();
            if (teleported) _log.Log($"{LogPrefix} 跳台失败：角色被传送回失败点");
            return !teleported;
        }

        /// <summary>
        /// 在单个前台租约内按顺序执行跳台按键序列：W 从按下到抬起全程保持，中途穿插空格 / 浮空 / 冲刺短按，
        /// 任意异常或取消都会在 finally 里把仍按住的键全部抬起，避免卡键。
        /// </summary>
        private async Task<bool> RunJumpKeySequenceAsync(JumpStep[] steps, CancellationToken token)
        {
            var hwnd = Hwnd;
            if (hwnd == IntPtr.Zero) return false;
            using var lease = _guard.Acquire(hwnd, token);
            if (lease == null || !_guard.IsForeground(hwnd)) return false;

            var pressed = new List<ushort>(4);
            try
            {
                foreach (var step in steps)
                {
                    token.ThrowIfCancellationRequested();
                    if (!_guard.IsForeground(hwnd))
                    {
                        _log.LogDebug($"{LogPrefix} 跳台按键序列中断：游戏窗口不在前台");
                        return false;
                    }
                    switch (step.Kind)
                    {
                        case JumpStepKind.Down:
                            if (!pressed.Contains(step.Key))
                            {
                                Win32Input.KeyDown(step.Key);
                                pressed.Add(step.Key);
                            }
                            break;
                        case JumpStepKind.Up:
                            if (pressed.Remove(step.Key)) Win32Input.KeyUp(step.Key);
                            break;
                        case JumpStepKind.Tap:
                            Win32Input.KeyDown(step.Key);
                            if (!pressed.Contains(step.Key)) pressed.Add(step.Key);
                            await Task.Delay(Math.Max(1, step.HoldMs), token);
                            pressed.Remove(step.Key);
                            Win32Input.KeyUp(step.Key);
                            break;
                    }
                    if (step.AfterMs > 0) await Task.Delay(step.AfterMs, token);
                }
                return true;
            }
            finally
            {
                for (int i = pressed.Count - 1; i >= 0; i--)
                {
                    try { Win32Input.KeyUp(pressed[i]); } catch { }
                }
            }
        }

        private bool IsTeleportedBack()
        {
            var p = _playerState.Current;
            if (!p.HasPosition) return false;
            if (UnstableSpaceRouteMath.HorizontalDistance(p.X, p.Z, -43.480, -7.870) < 1.0) return true;
            if (UnstableSpaceRouteMath.HorizontalDistance(p.X, p.Z, 19.050, 13.770) < 1.0) return true;
            return false;
        }

        private async Task<bool> PickupSpecialRewardAsync(int attrId, CancellationToken token)
        {
            long deadline = Environment.TickCount64 + 5000;
            NearbyEntitySnapshot? target = null;
            while (Environment.TickCount64 < deadline)
            {
                target = FindClosestEntity(e => e.AttrId == attrId && e.HasPosition);
                if (target != null) break;
                await Task.Delay(150, token);
            }
            if (target == null) return false;
            if (!await MoveToAsync(target.X, target.Z, 1.5, 20000, token)) return false;
            await Task.Delay(500, token);
            await PressKeyAsync(VkF, 300, token);
            return true;
        }

        // ───────────────────────── 结算 / 死亡 ─────────────────────────

        private async Task<bool> HandleEndAsync(int dungeonSceneId, CancellationToken token)
        {
            SetStatus($"{UnstableSpaceRouteMath.SceneName(dungeonSceneId)}：结算中");
            long deadline = Environment.TickCount64 + 120000;
            long lastNextClickMs = 0;
            long lastExitClickMs = 0;
            while (Environment.TickCount64 < deadline)
            {
                token.ThrowIfCancellationRequested();
                var p = _playerState.Current;
                if (p.HasSceneInfo && p.SceneId != dungeonSceneId) return true;

                var frame = GrabFrame();
                if (frame == null) { await Task.Delay(80, token); continue; }

                long now = Environment.TickCount64;
                var next = _matcher.Match(frame, UnstableSpaceTemplateId.Next);
                if (next != null)
                {
                    if (now - lastNextClickMs >= 1500 && ClickLogicalPoint(next.Center.X, next.Center.Y, token))
                        lastNextClickMs = now;
                    await Task.Delay(300, token);
                    continue;
                }
                var exit = _matcher.Match(frame, UnstableSpaceTemplateId.Exit);
                if (exit != null)
                {
                    if (now - lastExitClickMs >= 1500 && ClickLogicalPoint(exit.Center.X, exit.Center.Y, token))
                        lastExitClickMs = now;
                    await Task.Delay(300, token);
                    continue;
                }
                if (_matcher.Match(frame, UnstableSpaceTemplateId.Loading) != null)
                {
                    await Task.Delay(500, token);
                    continue;
                }
                await Task.Delay(150, token);
            }
            return false;
        }

        /// <summary>
        /// 阵亡处理：点击「复活」按钮；若误触到「使用复活豆」确认弹窗，点击弹窗外的取消位置关闭。
        /// </summary>
        private async Task TryHandleDeathAsync(CancellationToken token)
        {
            var self = _dps.GetSelfCombatSnapshot();
            if (!self.IsDead) return;
            var frame = GrabFrame();
            if (frame == null) { await Task.Delay(120, token); return; }

            if (_matcher.Match(frame, UnstableSpaceTemplateId.UseReviveBean) != null)
            {
                ClickLogicalPoint(
                    (int)Math.Round(0.37 * UiReferenceWidth),
                    (int)Math.Round(0.74 * UiReferenceHeight), token);
                await Task.Delay(800, token);
                return;
            }
            var revive = _matcher.Match(frame, UnstableSpaceTemplateId.Revive);
            if (revive != null && ClickLogicalPoint(revive.Center.X, revive.Center.Y, token))
            {
                _log.Log($"{LogPrefix} 阵亡：已点击复活");
                await Task.Delay(800, token);
                return;
            }
            await Task.Delay(300, token);
        }

        // ───────────────────────── 抓包状态等待 ─────────────────────────

        private bool IsInCombatNow()
        {
            if (_dps.GetSelfCombatSnapshot().InCombat) return true;
            long selfUuid = 0;
            var p = _playerState.Current;
            if (p.PlayerUid > 0) selfUuid = (p.PlayerUid << 16) | ((long)EntityTypePlayer << 6);
            var entities = _dps.GetNearbyEntities();
            for (int i = 0; i < entities.Count; i++)
            {
                var e = entities[i];
                if (e.EntType == EntityTypePlayer && e.Uuid != selfUuid && e.InCombat) return true;
            }
            return false;
        }

        private async Task<bool> WaitInCombatAsync(int timeoutMs, CancellationToken token)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                token.ThrowIfCancellationRequested();
                if (IsInCombatNow()) return true;
                await TryHandleDeathAsync(token);
                await Task.Delay(60, token);
            }
            return false;
        }

        private async Task<bool> WaitOutOfCombatAsync(int timeoutMs, CancellationToken token)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            long outOfCombatSinceMs = 0;
            while (Environment.TickCount64 < deadline)
            {
                token.ThrowIfCancellationRequested();
                long now = Environment.TickCount64;
                if (_dps.GetSelfCombatSnapshot().IsDead)
                {
                    outOfCombatSinceMs = 0;
                    await TryHandleDeathAsync(token);
                    await Task.Delay(200, token);
                    continue;
                }
                if (IsInCombatNow())
                {
                    outOfCombatSinceMs = 0;
                }
                else
                {
                    if (outOfCombatSinceMs == 0) outOfCombatSinceMs = now;
                    else if (now - outOfCombatSinceMs >= 3000) return true;
                }
                await Task.Delay(80, token);
            }
            return false;
        }

        private async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, CancellationToken token)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            do
            {
                token.ThrowIfCancellationRequested();
                if (condition()) return true;
                await Task.Delay(100, token);
            } while (Environment.TickCount64 < deadline);
            return condition();
        }

        // ───────────────────────── 移动 / 镜头 ─────────────────────────

        private async Task<bool> MoveToAsync(float x, float z, double tolerance, int timeoutMs, CancellationToken token)
        {
            int startScene = _playerState.Current.SceneId;
            long deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                token.ThrowIfCancellationRequested();
                if (_dps.GetSelfCombatSnapshot().IsDead)
                {
                    await TryHandleDeathAsync(token);
                    continue;
                }
                var p = _playerState.Current;
                if (!p.HasPosition) { await Task.Delay(60, token); continue; }
                if (p.HasSceneInfo && startScene > 0 && p.SceneId != startScene) return false;
                if (UnstableSpaceRouteMath.HorizontalDistance(p.X, p.Z, x, z) <= tolerance) return true;
                var hwnd = Hwnd;
                if (hwnd == IntPtr.Zero) { await Task.Delay(100, token); continue; }
                if (!_walker.TryStepToward($"US:{x:F1},{z:F1}", new WorldPoint(x, 0f, z), hwnd, token))
                    await Task.Delay(60, token);
            }
            var last = _playerState.Current;
            return last.HasPosition && UnstableSpaceRouteMath.HorizontalDistance(last.X, last.Z, x, z) <= tolerance;
        }

        /// <summary>
        /// 已知镜头朝向下的精细走位（步行模式修正跳台站位）：按按键时长随剩余距离缩短，
        /// 不依赖方向探测，避免在平台边缘标定方向时走位过冲或失足。
        /// </summary>
        private async Task<bool> FineMoveToAsync(float targetX, float targetZ, double tolerance, double cameraYawDeg, int timeoutMs, CancellationToken token)
        {
            int startScene = _playerState.Current.SceneId;
            long deadline = Environment.TickCount64 + timeoutMs;
            double rad = cameraYawDeg * Math.PI / 180.0;
            double forwardX = Math.Sin(rad), forwardZ = Math.Cos(rad);
            double rightX = Math.Cos(rad), rightZ = -Math.Sin(rad);

            while (Environment.TickCount64 < deadline)
            {
                token.ThrowIfCancellationRequested();
                var p = _playerState.Current;
                if (!p.HasPosition) { await Task.Delay(60, token); continue; }
                if (p.HasSceneInfo && startScene > 0 && p.SceneId != startScene) return false;

                double dx = targetX - p.X;
                double dz = targetZ - p.Z;
                double dist = Math.Sqrt(dx * dx + dz * dz);
                if (dist <= tolerance) return true;

                double ux = dx / dist;
                double uz = dz / dist;
                double forwardAmount = ux * forwardX + uz * forwardZ;
                double rightAmount = ux * rightX + uz * rightZ;

                var keys = new List<ushort>(2);
                bool useFwd = forwardAmount > 0.35;
                bool useBack = forwardAmount < -0.35;
                bool useRight = rightAmount > 0.35;
                bool useLeft = rightAmount < -0.35;
                if (!useFwd && !useBack && !useRight && !useLeft)
                {
                    if (Math.Abs(forwardAmount) >= Math.Abs(rightAmount))
                    {
                        if (forwardAmount >= 0) useFwd = true;
                        else useBack = true;
                    }
                    else
                    {
                        if (rightAmount >= 0) useRight = true;
                        else useLeft = true;
                    }
                }
                if (useFwd) keys.Add(VkW);
                else if (useBack) keys.Add(VkS);
                if (useRight) keys.Add(VkD);
                else if (useLeft) keys.Add(VkA);

                // 步行速度按约 2.4 m/s 估算按键时长，单步不超过 180ms，靠近目标后自动收短
                int holdMs = (int)Math.Clamp(dist / 2.4 * 1000.0, 25, 180);
                if (!await HoldKeysAsync(keys, holdMs, token)) return false;
                await Task.Delay(120, token);
            }
            var last = _playerState.Current;
            return last.HasPosition && UnstableSpaceRouteMath.HorizontalDistance(last.X, last.Z, targetX, targetZ) <= tolerance;
        }

        private async Task LookAtAsync(double targetYaw, CancellationToken token)
        {
            if (!_cameraYawKnown)
            {
                double? estimated = await ProbeCameraYawAsync(token);
                if (estimated == null)
                {
                    _log.LogDebug($"{LogPrefix} 镜头朝向估算失败（角色未移动），跳过 look_at({targetYaw:F0})");
                    return;
                }
                _cameraYawDeg = estimated.Value;
                _cameraYawKnown = true;
                _walker.SetBasisFromCameraYaw(_cameraYawDeg);
            }
            double delta = UnstableSpaceRouteMath.AngleDelta(targetYaw, _cameraYawDeg);
            if (await RotateCameraByAsync(delta, token))
            {
                _cameraYawDeg = UnstableSpaceRouteMath.NormalizeDegrees(targetYaw);
                _walker.SetBasisFromCameraYaw(_cameraYawDeg);
            }
        }

        private async Task<bool> RotateCameraByAsync(double degrees, CancellationToken token)
        {
            if (Math.Abs(degrees) < 0.5) return true;
            if (!_window.IsBound || !_window.IsGameForeground) return false;
            Win32Input.MouseMoveRelative((int)Math.Round(degrees * MousePixelsPerDegree), 0);
            _walker.EndWalk(); // 镜头转动后 W 的世界方向变了，清掉标定重新探测
            await Task.Delay(150, token);
            return true;
        }

        /// <summary>短按 W 取净位移方向估算镜头前向（0° = +Z，90° = +X），用于 look_at。</summary>
        private async Task<double?> ProbeCameraYawAsync(CancellationToken token)
        {
            var before = _playerState.Current;
            if (!before.HasPosition || !before.HasSceneInfo) return null;
            if (!await HoldKeysAsync(new[] { VkW }, 260, token)) return null;
            await Task.Delay(400, token);
            var after = _playerState.Current;
            if (!after.HasPosition || after.SceneId != before.SceneId) return null;
            double dx = after.X - before.X;
            double dz = after.Z - before.Z;
            if (Math.Sqrt(dx * dx + dz * dz) < 0.25) return null;
            return UnstableSpaceRouteMath.YawFromDelta(dx, dz);
        }

        // ───────────────────────── 基础输入 ─────────────────────────

        private async Task<bool> PressKeyAsync(ushort virtualKey, int afterMs, CancellationToken token)
        {
            var hwnd = Hwnd;
            if (hwnd == IntPtr.Zero) { if (afterMs > 0) await Task.Delay(afterMs, token); return false; }
            bool pressed = _guard.TryPressKey(hwnd, virtualKey, token);
            if (afterMs > 0) await Task.Delay(afterMs, token);
            return pressed;
        }

        private async Task<bool> HoldKeysAsync(IReadOnlyList<ushort> keys, int holdMs, CancellationToken token)
        {
            var hwnd = Hwnd;
            if (hwnd == IntPtr.Zero || keys.Count == 0) return false;
            using var lease = _guard.Acquire(hwnd, token);
            if (lease == null) return false;
            return _guard.TryHoldKeys(lease, keys, holdMs, token);
        }

        private bool ClickLogicalPoint(int logicalX, int logicalY, CancellationToken token)
        {
            var hwnd = Hwnd;
            if (hwnd == IntPtr.Zero) return false;
            var (clientX, clientY) = _coordMapper.LogicalToClient(hwnd, logicalX, logicalY);
            return _guard.TryClickWindow(hwnd, clientX, clientY, token);
        }

        private async Task<bool> ClickLogicalAsync(double normalizedX, double normalizedY, int afterMs, CancellationToken token)
        {
            bool clicked = ClickLogicalPoint(
                (int)Math.Round(normalizedX * UiReferenceWidth),
                (int)Math.Round(normalizedY * UiReferenceHeight), token);
            if (afterMs > 0) await Task.Delay(afterMs, token);
            return clicked;
        }

        private TemplateMatchResult? TryMatch(UnstableSpaceTemplateId id)
        {
            var frame = GrabFrame();
            if (frame == null) return null;
            return _matcher.Match(frame, id);
        }

        private async Task<bool> ClickTemplateAsync(UnstableSpaceTemplateId id, int timeoutMs, CancellationToken token)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            do
            {
                token.ThrowIfCancellationRequested();
                var match = TryMatch(id);
                if (match != null && ClickLogicalPoint(match.Center.X, match.Center.Y, token)) return true;
                await Task.Delay(80, token);
            } while (Environment.TickCount64 < deadline);
            return false;
        }

        private async Task<bool> WaitForTemplateAsync(UnstableSpaceTemplateId id, int timeoutMs, CancellationToken token)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            do
            {
                token.ThrowIfCancellationRequested();
                if (TryMatch(id) != null) return true;
                await Task.Delay(100, token);
            } while (Environment.TickCount64 < deadline);
            return false;
        }

        // ───────────────────────── 赛季商店购买（按设置） ─────────────────────────

        private async Task MaybePurchaseAsync(CancellationToken token)
        {
            var cfg = _config.Current.UnstableSpace;
            if (cfg == null || !cfg.PurchaseEnabled) return;

            int every = Math.Clamp(cfg.PurchaseEveryNClears,
                UnstableSpaceConfig.MinPurchaseEveryNClears, UnstableSpaceConfig.MaxPurchaseEveryNClears);
            if (_clearCount <= 0 || _clearCount % every != 0 || _lastRedeemClearCount == _clearCount) return;

            SetStatus($"赛季商店购买中（累计通关 {_clearCount} 次）…");
            if (!await OpenSeasonShopAsync(token))
            {
                _log.LogWarning($"{LogPrefix} 未识别到赛季积分商店（模板 商店选中），已跳过本次购买");
                return;
            }

            int itemIndex = Math.Clamp(cfg.PurchaseItemIndex,
                UnstableSpaceConfig.MinPurchaseItemIndex, UnstableSpaceConfig.MaxPurchaseItemIndex);
            if (cfg.PurchaseQuotaLimitedFirst)
            {
                int quotaIndex = DetectQuotaLimitedPurchasableIndex();
                if (quotaIndex > 0)
                {
                    itemIndex = quotaIndex;
                    _log.Log($"{LogPrefix} 本周限购可购买第 {itemIndex} 列商品，优先购买");
                }
            }

            var itemPosition = UnstableSpaceRouteMath.SeasonShopItemGrid[itemIndex - 1];
            bool clicked = await ClickLogicalAsync(itemPosition.X, itemPosition.Y, 1000, token)   // 选择商品
                && await ClickLogicalAsync(0.812, 0.676, 1000, token)                             // 购买
                && await ClickLogicalAsync(0.633, 0.856, 1000, token);                            // 确认
            await PressKeyAsync(VkO, 300, token);                                                 // 关闭赛季中枢
            if (!clicked)
            {
                _log.LogWarning($"{LogPrefix} 赛季商店购买点击未发出，本次购买中止");
                return;
            }
            _lastRedeemClearCount = _clearCount;
            _log.Log($"{LogPrefix} 赛季商店购买完成：第 {itemIndex} 号商品（累计通关 {_clearCount} 次）");
            SetStatus($"赛季商店已购买第 {itemIndex} 号商品");
        }

        private async Task<bool> OpenSeasonShopAsync(CancellationToken token)
        {
            await PressKeyAsync(VkO, 2000, token);                 // 赛季中枢
            await ClickLogicalAsync(0.034, 0.557, 1000, token);     // 赛季积分商店页签
            return await WaitForTemplateAsync(UnstableSpaceTemplateId.SeasonShopSelected, 3000, token);
        }

        /// <summary>按「本周限购」文字 + 已售罄模板找出第一个可购买的限购列（1~6），没有返回 0。</summary>
        private int DetectQuotaLimitedPurchasableIndex()
        {
            if (!_ocr.IsInitialized) return 0;
            var frame = GrabFrame();
            if (frame == null) return 0;
            int fw = frame.Width;
            int fh = frame.Height;
            for (int col = 0; col < UnstableSpaceRouteMath.QuotaColumns.Count; col++)
            {
                var (left, right) = UnstableSpaceRouteMath.QuotaColumns[col];
                string text;
                try
                {
                    var textRect = UnstableSpaceRouteMath.NormalizedToFrameRect(
                        left, UnstableSpaceRouteMath.QuotaTextBandTop, right, UnstableSpaceRouteMath.QuotaTextBandBottom, fw, fh);
                    var region = new OcrRegion(textRect.X, textRect.Y, textRect.X + textRect.Width, textRect.Y + textRect.Height);
                    text = _ocr.RecognizeRegion(frame, region).Text ?? string.Empty;
                }
                catch
                {
                    continue;
                }
                if (!text.Contains("本周限购", StringComparison.Ordinal)) continue;
                var soldOutRect = UnstableSpaceRouteMath.NormalizedToFrameRect(
                    left, UnstableSpaceRouteMath.SoldOutBandTop, right, UnstableSpaceRouteMath.SoldOutBandBottom, fw, fh);
                bool soldOut = _matcher.MatchInRect(frame, UnstableSpaceTemplateId.SoldOut, soldOutRect, 0.75, out _) != null;
                if (!soldOut) return col + 1;
            }
            return 0;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            // 不阻塞等待：只取消令牌，后台循环会在取消后自行退出并清理
            CancellationTokenSource? cts;
            lock (_lifecycleGate)
            {
                _running = false;
                cts = _cts;
                _cts = null;
            }
            try { cts?.Cancel(); } catch { }
            CleanupAfterStop();
            try { _lifecycle.Unregister(this); } catch { }
            _dps.TeamActivityUpdated -= OnTeamActivityUpdated;
            _dps.TeamInfoUpdated -= OnTeamInfoUpdated;
            _dps.TeamRosterUpdated -= OnTeamRosterUpdated;
            _dps.TeamMemberLeft -= OnTeamMemberLeft;
            _matcher.Dispose();
            lock (_frameGate)
            {
                _frameBuffer?.Dispose();
                _frameBuffer = null;
                // 工作帧可能仍被后台线程用于模板匹配，不在此强制释放，交给 GC 回收，避免退出瞬间的释放竞争
                _workFrame = null;
            }
        }
    }
}
