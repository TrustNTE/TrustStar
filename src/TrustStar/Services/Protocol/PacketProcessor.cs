using System.Text;
using TrustStar.Models;
using TrustStar.Models.AdventureIndex;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using ZstdSharp;
using static TrustStar.Services.Protocol.GameProto;

namespace TrustStar.Services.Protocol
{
    /// <summary>
    /// 星痕共鸣数据帧解码器（对照 StarResonanceDPS algo/packet.js）：
    /// 处理 4 字节大端长度前缀的帧、Notify / FrameDown、zstd 解压，以及伤害/治疗/实体/容器数据分发。
    /// </summary>
    public sealed class PacketProcessor
    {
        private const long ServiceUuid = 0x0000000063335342L;
        private const long SocialServiceUuid = 0x00000000254c89a3L;
        private const long ChatServiceUuid = 0x0000000009d4a768L;
        private const long TeamServiceUuid = 0x00000000399fca69L;
        private const int MethodSocialNotify = 1;
        private const int MethodChatNotify = 1;

        private const int MethodTeamNoticeUpdateTeamInfo = 1;
        private const int MethodTeamNotifyJoinTeam = 3;
        private const int MethodTeamNotifyLeaveTeam = 4;
        private const int MethodTeamNoticeDissolve = 13;
        private const int MethodTeamNotifyActivityState = 14;
        private const int MethodTeamActivityVoteResult = 17;
        private const int MsgNotify = 2;
        private const int MsgReturn = 3;
        private const int MsgFrameDown = 6;

        private const int MethodSyncSceneInfo = 0x03;
        private const int MethodTeleportNotice = 0x05;
        private const int MethodSyncNearEntities = 0x06;
        private const int MethodShowMessage = 0x08;
        private const int MethodSyncContainerData = 0x15;
        private const int MethodSyncContainerDirtyData = 0x16;
        private const int MethodSyncDungeonData = 0x17;
        private const int MethodSyncDungeonDirtyData = 0x18;
        private const int MethodSyncNearDeltaInfo = 0x2d;
        private const int MethodSyncToMeDeltaInfo = 0x2e;
        private const int MethodQuestAccepted = 0x4b;
        private const int MethodQuestStepChanged = 0x4c;
        private const int MethodQuestCompleted = 0x4e;

        private readonly DpsStatistics _stats;
        private readonly ILogService _log;
        private long _currentUserUuid;
        private long _lastDeltaDecodeWarnMs;

        // 自身场景属性增量累计：服务端可能分多包只带场景名/场景ID/分线中的一部分
        private readonly object _selfSceneGate = new();
        private string? _selfSceneName;
        private int _selfSceneBasicId;
        private long _selfSceneUuid;
        private int _selfSceneChannel;
        private bool _hasSelfSceneName;
        private bool _hasSelfSceneBasicId;
        private bool _hasSelfSceneUuid;
        private bool _hasSelfSceneChannel;

        // 自身人物属性累计（个人面板 · 信息面板用）：0x03 SyncSceneInfo 的 self.attrs 全量替换（约 200 条，
        // FightAttrTable 里 IsSyncMe=true 的暴击/暴击伤害等都在里面），0x2e 自身 delta 里的属性增量按 attrId 合并。
        private readonly object _selfAttrGate = new();
        private readonly Dictionary<int, byte[]> _selfAttrs = new();
        /// <summary>最近一次对外发出的自身属性快照；窗口打开时用 GetSelfAttributesSnapshot 立刻回填，不用等下一条 0x03。</summary>
        private SelfAttributesSnapshot _lastSelfAttrsSnapshot = SelfAttributesSnapshot.Empty;
        // 角色配置快照（0x15 CharSerialize：意志 / 技能栏 / 天赋 / 心相仪 / 映痕）
        private readonly object _loadoutGate = new();
        private CharacterLoadoutSnapshot _lastLoadoutSnapshot = CharacterLoadoutSnapshot.Empty;
        /// <summary>不属于人物属性的自身属性：名字(1)、坐标/朝向(52/53)、场景属性(340~343)，不纳入人物属性快照。</summary>
        private static readonly HashSet<int> NonFightSelfAttrIds = new() { AttrName, AttrPosition, AttrForwardPoint, AttrSceneName, AttrSceneBasicId, AttrSceneUuid, AttrSceneChannel };
        /// <summary>0x03 全量属性到达时写一条 DEBUG 明细，方便核对暴击 / 暴击伤害等关键属性是否真的下发。</summary>
        private static readonly int[] KeySelfAttrIdsForLog = { 11110, 11710, 12510, 12520, 12740, 11320, 11330 };

        // Boss 等非玩家实体的读条状态：属性增量只带变化字段，这里按实体 UUID 累积成完整状态再对外发事件
        private sealed class EnemyEntityState
        {
            public int State;
            public int SkillId;
            public long SkillBeginTimeMs;
            public int Combo;
            public int CastCount;
            public long TargetUuid;
            public long Hp;
            public long MaxHp;
            public DateTime LastUpdateUtc;
        }
        private const int MaxEnemyStateEntries = 512;
        private const double EnemyStateTtlSeconds = 120;
        private readonly object _enemyGate = new();
        private readonly Dictionary<long, EnemyEntityState> _enemyStates = new();
        private DateTime _lastEnemyPruneUtc = DateTime.MinValue;

        // 不稳定空间自动化用：附近实体（attr 10/11/52/104）与自身战斗/动作状态跟踪
        private readonly NearbyEntityTracker _nearbyTracker = new();

        /// <summary>附近实体快照（含怪物/NPC/可交互物坐标与状态）；无数据时返回空表。</summary>
        public List<Models.PlayerState.NearbyEntitySnapshot> GetNearbyEntities() => _nearbyTracker.Snapshot();

        /// <summary>自身战斗/动作状态快照（attr 104 战斗状态 + attr 11 动作状态）。</summary>
        public Models.PlayerState.SelfCombatSnapshot GetSelfCombatSnapshot() => _nearbyTracker.SelfCombat;

        public long CurrentUserUid => _currentUserUuid != 0 ? _currentUserUuid >> 16 : 0;

        /// <summary>场景服 0x15 SyncContainerData 原始字节（已解压）。在抓包线程触发。</summary>
        public event Action<byte[]>? SyncContainerDataReceived;

        /// <summary>场景服 0x16 SyncContainerDirtyData 原始字节（已解压）。在抓包线程触发，订阅方不得阻塞。</summary>
        public event Action<byte[]>? SyncContainerDirtyDataReceived;

        /// <summary>场景服 0x4b 新任务加入。在抓包线程触发。</summary>
        public event Action<QuestAcceptedEvent>? QuestAccepted;

        /// <summary>场景服 0x4c 任务步骤切换。在抓包线程触发。</summary>
        public event Action<QuestStepChangedEvent>? QuestStepChanged;

        /// <summary>场景服 0x4e 任务完成。在抓包线程触发。</summary>
        public event Action<QuestCompletedEvent>? QuestCompleted;

        /// <summary>场景服 0x05 传送通知（异次元惩戒进场 295 / 出场 298，带落点坐标）。在抓包线程触发。</summary>
        public event Action<TeleportNoticeEvent>? TeleportNoticeReceived;

        /// <summary>场景服 0x08 文本消息推送（软弹弹问答出题/公布答案等）。在抓包线程触发。</summary>
        public event Action<ShowMessageEvent>? ShowMessageReceived;

        /// <summary>场景服 0x08 的 BossDeadlySkillCD（DBM 技能倒计时预告）。在抓包线程触发。</summary>
        public event Action<BossDeadlySkillCdEvent>? BossDeadlySkillCdReceived;

        /// <summary>Boss 等非玩家实体的读条/目标属性更新（已按实体累积成完整状态）。在抓包线程触发。</summary>
        public event Action<EnemyEntityAttrEvent>? EnemyEntityAttrsReceived;

        /// <summary>玩家 BuffEffectSync 原始条目（含 BuffId）。在抓包线程触发。</summary>
        public event Action<PlayerBuffEffectEvent>? PlayerBuffEffectReceived;

        /// <summary>敌方实体打向玩家的伤害事件里 owner_id 是 BuffID 的 Debuff 命中信号（如 885031 蛮血威压）。在抓包线程触发。</summary>
        public event Action<EnemyDebuffAppliedEvent>? EnemyDebuffApplied;

        /// <summary>当前队伍名单快照（社交资料推送的 team_data 整队名单）。在抓包线程触发。</summary>
        public event Action<TeamRosterUpdatedEvent>? TeamRosterUpdated;

        /// <summary>0x2e SyncToMeDeltaInfo 中自身实体的世界坐标（attr 52 / 53）。在抓包线程触发。</summary>
        public event Action<SelfWorldPose>? SelfPoseUpdated;

        /// <summary>自身实体的场景属性变化（attr 340/341/342/343）。在抓包线程触发。</summary>
        public event Action<SelfSceneInfo>? SelfSceneUpdated;

        /// <summary>自身人物属性快照（0x03 SyncSceneInfo 的 self.attrs 全量 + 0x2e 自身 delta 增量；暴击/暴击伤害等）。在抓包线程触发。</summary>
        public event Action<SelfAttributesSnapshot>? SelfAttributesUpdated;

        /// <summary>角色配置快照（0x15 SyncContainerData：意志 / 技能栏 / 天赋 / 心相仪 / 映痕）。在抓包线程触发。</summary>
        public event Action<CharacterLoadoutSnapshot>? CharacterLoadoutUpdated;

        /// <summary>其他玩家实体（type=10，uuid≠自己）的观测：0x06 近邻快照 / 0x2d 增量。在抓包线程触发。</summary>
        public event Action<OtherPlayerObservedEvent>? OtherPlayerObserved;

        /// <summary>TeamNtf 队伍基础信息（队长/队伍 ID/成员数）变化。在抓包线程触发。</summary>
        public event Action<TeamInfoUpdatedEvent>? TeamInfoUpdated;

        /// <summary>TeamNtf 队伍中其他成员离队。在抓包线程触发。</summary>
        public event Action<TeamMemberLeftEvent>? TeamMemberLeft;

        /// <summary>TeamNtf 进副本活动状态变化。在抓包线程触发。</summary>
        public event Action<TeamActivityEvent>? TeamActivityUpdated;

        /// <summary>TeamNtf 队员确认/取消结果。在抓包线程触发。</summary>
        public event Action<TeamVoteResultEvent>? TeamVoteResultReceived;

        /// <summary>场景服副本流程通知（0x17 / 0x18 与 0x03 场景重置）。在抓包线程触发，订阅方不得阻塞。</summary>
        public event Action<DungeonFlowEvent>? DungeonFlowUpdated;

        public PacketProcessor(DpsStatistics stats, ILogService log)
        {
            _stats = stats;
            _log = log;
        }

        private static bool IsUuidPlayer(long uuid) => (uuid & 0xFFFF) == 640;

        public void Reset()
        {
            _currentUserUuid = 0;
            _stats.CurrentPlayerUid = null;
            lock (_enemyGate) _enemyStates.Clear();
            _nearbyTracker.Clear();
            ResetSelfAttrs();
            ResetLoadout();
            ResetSelfSceneContext();
        }

        /// <summary>清空已缓存的角色配置快照，并通知订阅方回到等待 0x15 状态（抓包清空时调用）。</summary>
        private void ResetLoadout()
        {
            lock (_loadoutGate) _lastLoadoutSnapshot = CharacterLoadoutSnapshot.Empty;
            try { CharacterLoadoutUpdated?.Invoke(CharacterLoadoutSnapshot.Empty); }
            catch (Exception ex) { LogEventHandlerError("CharacterLoadout", ex); }
        }

        /// <summary>最近一次角色配置快照（还没收到 0x15 或抓包已清空时为空快照）；战斗监控台打开时立刻回填。</summary>
        public CharacterLoadoutSnapshot GetCharacterLoadoutSnapshot()
        {
            lock (_loadoutGate) return _lastLoadoutSnapshot;
        }

        /// <summary>清空已累计的自身人物属性，并通知订阅方回到「等待自身属性包」状态（抓包清空时调用）。</summary>
        private void ResetSelfAttrs()
        {
            lock (_selfAttrGate)
            {
                _selfAttrs.Clear();
                _lastSelfAttrsSnapshot = SelfAttributesSnapshot.Empty;
            }
            try { SelfAttributesUpdated?.Invoke(SelfAttributesSnapshot.Empty); }
            catch (Exception ex) { LogEventHandlerError("SelfAttributes", ex); }
        }

        /// <summary>最近一次自身人物属性快照（还没收到 0x03 时返回空快照）；个人面板打开时用来立刻回填当前人物属性。</summary>
        public SelfAttributesSnapshot GetSelfAttributesSnapshot()
        {
            lock (_selfAttrGate) return _lastSelfAttrsSnapshot;
        }

        /// <summary>清空已累计的自身场景属性，换场景后等待新场景的首包属性重新建立状态。</summary>
        public void ResetSelfSceneContext()
        {
            // 换场景后旧怪物的实体 UUID 不再出现，若一直保留会随跨场景挂机无限增长；随场景上下文一起清掉。
            lock (_enemyGate)
            {
                _enemyStates.Clear();
                _lastEnemyPruneUtc = DateTime.MinValue;
            }
            // 切场景后旧场景的附近实体与自身战斗状态全部作废，等待新场景重新同步
            _nearbyTracker.Clear();
            lock (_selfSceneGate)
            {
                _selfSceneName = null;
                _selfSceneBasicId = 0;
                _selfSceneUuid = 0;
                _selfSceneChannel = 0;
                _hasSelfSceneName = false;
                _hasSelfSceneBasicId = false;
                _hasSelfSceneUuid = false;
                _hasSelfSceneChannel = false;
            }
            RaiseDungeonFlowEvent(new DungeonFlowEvent { Kind = DungeonFlowKind.SceneReset });
        }

        private void RaiseDungeonFlowEvent(DungeonFlowEvent evt)
        {
            try { DungeonFlowUpdated?.Invoke(evt); }
            catch (Exception ex) { LogEventHandlerError("DungeonFlow", ex); }
        }

        private static string ServiceDisplayName(ulong serviceUuid) => serviceUuid switch
        {
            (ulong)ServiceUuid => "场景服",
            (ulong)SocialServiceUuid => "社交服",
            (ulong)ChatServiceUuid => "聊天服",
            (ulong)TeamServiceUuid => "队伍服",
            _ => $"0x{serviceUuid:X16}"
        };

        private static string MethodDisplayName(ulong serviceUuid, int methodId)
        {
            if (serviceUuid == (ulong)ChatServiceUuid) return methodId == MethodChatNotify ? "ChatNotify" : "ChatNtf";
            if (serviceUuid == (ulong)SocialServiceUuid) return methodId == MethodSocialNotify ? "SocialNotify" : "SocialNtf";
            if (serviceUuid == (ulong)TeamServiceUuid)
            {
                return methodId switch
                {
                    MethodTeamNoticeUpdateTeamInfo => "NoticeUpdateTeamInfo",
                    MethodTeamNotifyJoinTeam => "NotifyJoinTeam",
                    MethodTeamNotifyLeaveTeam => "NotifyLeaveTeam",
                    MethodTeamNoticeDissolve => "NoticeTeamDissolve",
                    MethodTeamNotifyActivityState => "NotifyTeamActivityState",
                    MethodTeamActivityVoteResult => "TeamActivityVoteResult",
                    _ => $"TeamNtf"
                };
            }
            return methodId switch
            {
                MethodSyncSceneInfo => "SyncSceneInfo",
                MethodTeleportNotice => "TeleportNotice",
                MethodSyncNearEntities => "SyncNearEntities",
                MethodShowMessage => "ShowMessage",
                MethodSyncContainerData => "SyncContainerData",
                MethodSyncContainerDirtyData => "SyncContainerDirtyData",
                MethodSyncDungeonData => "SyncDungeon",
                MethodSyncDungeonDirtyData => "SyncDungeonDirtyData",
                MethodSyncNearDeltaInfo => "SyncNearDeltaInfo",
                MethodSyncToMeDeltaInfo => "SyncToMeDeltaInfo",
                MethodQuestAccepted => "QuestAccepted",
                MethodQuestStepChanged => "QuestStepChanged",
                MethodQuestCompleted => "QuestCompleted",
                _ => "Unknown"
            };
        }

        private static string HexPreview(byte[] data, int maxBytes = 32)
        {
            if (data == null || data.Length == 0) return string.Empty;
            int n = Math.Min(maxBytes, data.Length);
            string hex = Convert.ToHexString(data, 0, n);
            return data.Length > n ? hex + "..." : hex;
        }

        private void LogEventHandlerError(string eventName, Exception ex)
        {
            _log.LogError($"[PROTO] {eventName} 事件处理异常：{ex.GetType().Name}: {ex.Message}");
            _log.LogDebug($"[PROTO] {eventName} 事件处理异常堆栈：{ex}");
        }

        public void ProcessPacket(byte[] packets)
        {
            try { ProcessPacketCore(packets, 0); }
            catch (Exception ex)
            {
                _log.LogError($"[PROTO] 解析数据包失败：{ex.GetType().Name}: {ex.Message}");
                _log.LogDebug($"[PROTO] 解析数据包失败堆栈：{ex}");
            }
        }

        private void ProcessPacketCore(byte[] buf, int depth)
        {
            if (depth > 4) return;
            int offset = 0;
            while (offset + 4 <= buf.Length)
            {
                uint packetSize = ReadUInt32BE(buf, offset);
                if (packetSize < 6 || packetSize > (uint)(buf.Length - offset))
                {
                    _log.LogPacket($"无效包长度 {packetSize}，剩余 {buf.Length - offset}");
                    return;
                }

                int frameEnd = offset + (int)packetSize;
                int cursor = offset + 4;
                ushort packetType = ReadUInt16BE(buf, cursor);
                cursor += 2;
                bool isZstd = (packetType & 0x8000) != 0;
                int msgType = packetType & 0x7fff;

                switch (msgType)
                {
                    case MsgNotify:
                        ProcessNotify(buf, cursor, frameEnd, isZstd);
                        break;
                    case MsgFrameDown:
                        cursor += 4; // serverSequenceId
                        if (cursor < frameEnd)
                        {
                            int nestedRawLen = frameEnd - cursor;
                            var nested = buf.AsSpan(cursor, nestedRawLen).ToArray();
                            if (isZstd)
                            {
                                var decompressed = TryDecompress(nested);
                                if (decompressed == null)
                                {
                                    _log.LogWarning("[PROTO] FrameDown 数据解压失败，已跳过该帧");
                                    _log.LogDebug($"[PROTO] FrameDown 解压失败 len={nestedRawLen}");
                                    _log.LogPacket($"FrameDown 解压失败 len={nestedRawLen}");
                                    break;
                                }
                                nested = decompressed;
                            }
                            _log.LogPacket($"RX FrameDown len={packetSize} zstd={isZstd} 内层长度={nested.Length}");
                            ProcessPacketCore(nested, depth + 1);
                        }
                        break;
                    case MsgReturn:
                        _log.LogPacket($"RX Return len={packetSize}");
                        break;
                    default:
                        _log.LogPacket($"忽略消息类型 {msgType} len={packetSize}");
                        break;
                }
                offset = frameEnd;
            }
        }

        private void ProcessNotify(byte[] buf, int cursor, int frameEnd, bool isZstd)
        {
            if (cursor + 16 > frameEnd)
            {
                _log.LogPacket($"Notify 头部不足 len={Math.Max(0, frameEnd - cursor)}");
                return;
            }
            ulong serviceUuid = ReadUInt64BE(buf, cursor);
            int methodId = (int)ReadUInt32BE(buf, cursor + 12);
            cursor += 16;

            string svcName = ServiceDisplayName(serviceUuid);
            string methodName = MethodDisplayName(serviceUuid, methodId);
            int rawLen = frameEnd - cursor;

            if (serviceUuid != (ulong)ServiceUuid && serviceUuid != (ulong)SocialServiceUuid &&
                serviceUuid != (ulong)ChatServiceUuid && serviceUuid != (ulong)TeamServiceUuid)
            {
                _log.LogPacket($"RX 跳过非目标服务 {svcName} method=0x{methodId:X}({methodName}) len={rawLen}");
                return;
            }

            var payload = buf.AsSpan(cursor, frameEnd - cursor).ToArray();
            if (isZstd)
            {
                var decompressed = TryDecompress(payload);
                if (decompressed == null)
                {
                    _log.LogWarning("[PROTO] 数据帧解压失败，已跳过该数据帧");
                    _log.LogDebug($"[PROTO] 数据帧解压失败：{svcName} method=0x{methodId:X}({methodName}) len={rawLen}");
                    _log.LogPacket($"RX 解压失败 {svcName} method=0x{methodId:X}({methodName}) len={rawLen}");
                    return;
                }
                payload = decompressed;
            }

            _log.LogPacket($"RX {svcName} method=0x{methodId:X}({methodName}) len={rawLen}" +
                           (isZstd ? $" 解压后={payload.Length}" : string.Empty));

            if (serviceUuid == (ulong)ChatServiceUuid)
            {
                if (methodId == MethodChatNotify) ProcessChatData(payload);
                return;
            }

            if (serviceUuid == (ulong)SocialServiceUuid)
            {
                if (methodId == MethodSocialNotify) ProcessSocialData(payload);
                return;
            }

            if (serviceUuid == (ulong)TeamServiceUuid)
            {
                ProcessTeamNotify(methodId, payload);
                return;
            }

            switch (methodId)
            {
                case MethodSyncSceneInfo: ProcessSyncSceneInfo(payload); break;
                case MethodTeleportNotice: ProcessTeleportNotice(payload); break;
                case MethodSyncNearEntities: ProcessSyncNearEntities(payload); break;
                case MethodShowMessage: ProcessShowMessage(payload); break;
                case MethodSyncContainerData: ProcessSyncContainerData(payload); break;
                case MethodSyncContainerDirtyData: ProcessSyncContainerDirtyData(payload); break;
                case MethodSyncDungeonData: ProcessSyncDungeonData(payload); break;
                case MethodSyncDungeonDirtyData: ProcessSyncDungeonDirtyData(payload); break;
                case MethodSyncNearDeltaInfo: ProcessSyncNearDeltaInfo(payload); break;
                case MethodSyncToMeDeltaInfo: ProcessSyncToMeDeltaInfo(payload); break;
                case MethodQuestAccepted: ProcessQuestAccepted(payload); break;
                case MethodQuestStepChanged: ProcessQuestStepChanged(payload); break;
                case MethodQuestCompleted: ProcessQuestCompleted(payload); break;
                default:
                    _log.LogPacket($"跳过未知 Notify method=0x{methodId:X} len={payload.Length} payload={HexPreview(payload)}");
                    break;
            }
        }

        private void ProcessTeamNotify(int methodId, byte[] payload)
        {
            try
            {
                switch (methodId)
                {
                    case MethodTeamNoticeUpdateTeamInfo:
                    {
                        var info = TeamProtoDecoder.DecodeNoticeUpdateTeamInfo(payload);
                        if (info == null) return;
                        _log.LogPacket($"[PROTO] TeamInfo(NoticeUpdateTeamInfo) team={info.TeamId} leader={info.LeaderId}");
                        TeamInfoUpdated?.Invoke(new TeamInfoUpdatedEvent
                        {
                            TeamId = info.TeamId,
                            LeaderId = info.LeaderId,
                            SelfCharId = CurrentUserUid,
                            Source = "NoticeUpdateTeamInfo"
                        });
                        break;
                    }
                    case MethodTeamNotifyJoinTeam:
                    {
                        var info = TeamProtoDecoder.DecodeNotifyJoinTeam(payload);
                        if (info == null) return;
                        _log.LogPacket($"[PROTO] TeamInfo(NotifyJoinTeam) team={info.TeamId} leader={info.LeaderId}");
                        TeamInfoUpdated?.Invoke(new TeamInfoUpdatedEvent
                        {
                            TeamId = info.TeamId,
                            LeaderId = info.LeaderId,
                            SelfCharId = CurrentUserUid,
                            MemberCount = info.MemberCount,
                            Source = "NotifyJoinTeam"
                        });
                        break;
                    }
                    case MethodTeamNotifyLeaveTeam:
                    {
                        long charId = TeamProtoDecoder.DecodeNotifyLeaveCharId(payload) ?? 0;
                        _log.LogPacket($"[PROTO] TeamLeave charId={charId} self={CurrentUserUid}");
                        if (charId != 0 && charId == CurrentUserUid)
                        {
                            TeamInfoUpdated?.Invoke(new TeamInfoUpdatedEvent
                            {
                                TeamId = 0,
                                LeaderId = 0,
                                SelfCharId = CurrentUserUid,
                                IsDissolved = true,
                                Source = "NotifyLeaveTeam"
                            });
                        }
                        else if (charId != 0)
                        {
                            TeamMemberLeft?.Invoke(new TeamMemberLeftEvent
                            {
                                CharId = charId,
                                SelfCharId = CurrentUserUid
                            });
                        }
                        break;
                    }
                    case MethodTeamNoticeDissolve:
                        _log.LogPacket("[PROTO] TeamDissolve");
                        TeamInfoUpdated?.Invoke(new TeamInfoUpdatedEvent
                        {
                            SelfCharId = CurrentUserUid,
                            IsDissolved = true,
                            Source = "NoticeTeamDissolve"
                        });
                        break;
                    case MethodTeamNotifyActivityState:
                    {
                        var activity = TeamProtoDecoder.DecodeNotifyTeamActivityState(payload);
                        if (activity == null) return;
                        _log.LogPacket($"[PROTO] TeamActivity state={activity.State} scene={activity.SceneId} creator={activity.CreatorCharId}");
                        TeamActivityUpdated?.Invoke(new TeamActivityEvent
                        {
                            ActivityId = activity.ActivityId,
                            State = activity.State,
                            Time = activity.Time,
                            SceneId = activity.SceneId,
                            CreatorCharId = activity.CreatorCharId,
                            AgreeMembers = activity.AgreeMembers.ToArray(),
                            MemberCharIds = activity.MemberCharIds.ToArray()
                        });
                        break;
                    }
                    case MethodTeamActivityVoteResult:
                    {
                        var result = TeamProtoDecoder.DecodeTeamActivityVoteResult(payload);
                        if (result == null) return;
                        _log.LogPacket($"[PROTO] TeamVoteResult code={result.Code} charId={result.CharId}");
                        TeamVoteResultReceived?.Invoke(new TeamVoteResultEvent
                        {
                            Code = result.Code,
                            CharId = result.CharId
                        });
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                _log.LogError($"[PROTO] TeamNtf 通知处理异常（method={methodId}）：{ex.GetType().Name}: {ex.Message}");
                _log.LogDebug($"[PROTO] TeamNtf 通知处理异常堆栈（method={methodId}）：{ex}");
            }
        }

        /// <summary>
        /// 场景服 Notify method 0x03：场景全量同步（切图 / 回到大世界 / 场景重载时下发）。
        /// 消息体（旧格式直接、新格式多包一层 field1）里的 field1 是场景属性（340 场景名 / 341 场景基础 ID / 342 场景实例 UUID / 343 分线），
        /// field2 是自身实体全量属性（含 attr 52 坐标、attr 53 朝向）。
        /// 注意：其他地图切到游星岛后 0x2e 不会带场景属性，场景/坐标就靠这里的全量同步刷新。
        /// </summary>
        private void ProcessSyncSceneInfo(byte[] payload)
        {
            var info = DecodeSceneSyncInfo(payload);
            if (info == null)
            {
                _log.LogWarning("[PROTO] SyncSceneInfo 解码失败，已忽略该数据包");
                _log.LogDebug($"[PROTO] SyncSceneInfo 解码失败 len={payload.Length}");
                _log.LogPacket($"SyncSceneInfo 解码失败 len={payload.Length} payload={HexPreview(payload)}");
                return;
            }
            _log.LogPacket($"SyncSceneInfo sceneAttrs={info.SceneAttrs?.Attrs.Count ?? 0} self={(info.Self != null ? $"uuid={info.Self.Uuid} type={info.Self.EntType} attrs={info.Self.Attrs?.Attrs.Count ?? 0}" : "无")}");
            // 场景全量同步 = 换场景 / 重新进本：旧场景附近实体与自身战斗状态全部作废
            _nearbyTracker.Clear();
            // 场景全量同步（切图 / 重新进本）：清空副本读秒与开场状态
            RaiseDungeonFlowEvent(new DungeonFlowEvent { Kind = DungeonFlowKind.SceneReset });
            if (info.SceneAttrs != null && info.SceneAttrs.Attrs.Count > 0)
            {
                var attrParts = new List<string>(info.SceneAttrs.Attrs.Count);
                foreach (var attr in info.SceneAttrs.Attrs)
                {
                    byte[] raw = attr.RawData ?? Array.Empty<byte>();
                    attrParts.Add($"id={attr.Id} len={raw.Length} hex={HexPreview(raw)}");
                }
                _log.LogDebug($"[PROTO] SyncSceneInfo 场景属性明细：{string.Join(" | ", attrParts)}");
            }

            if (info.SceneAttrs != null)
                ExtractSelfSceneFromAttrs(info.SceneAttrs);

            if (info.Self != null && info.Self.Uuid != 0)
            {
                if (info.Self.Uuid != _currentUserUuid)
                {
                    _currentUserUuid = info.Self.Uuid;
                    string uid = (_currentUserUuid >> 16).ToString();
                    _stats.CurrentPlayerUid = uid;
                    _log.LogPacket($"识别当前玩家 UID：{uid}");
                }
                // 自身实体的场景属性 / 坐标与 0x2e 同一份格式，复用同一套处理（同一份属性只通知一次）
                ExtractSelfSceneFromAttrs(info.Self.Attrs);
                // 0x03 的自身属性集合是全量人物属性（暴击 / 暴击伤害 / 生命 / 攻击等），整包替换后发给个人面板
                RecordSelfAttrs(info.Self.Uuid, info.Self.Attrs, fullReplace: true);
                var selfDelta = new AoiSyncDelta { Uuid = info.Self.Uuid, Attrs = info.Self.Attrs };
                ProcessAoiSyncDelta(selfDelta);
                ExtractSelfPose(selfDelta);
            }
        }

        /// <summary>
        /// 场景服 Notify method 0x17 SyncDungeon（2026-12-31 C本.pcapng 实测）：
        /// 外层 field1 → 内层 field1 scene_id（varint） + field2 FlowInfo{1 phase, 3 ready_s, 4 play_s}。
        /// 解码失败只记 DEBUG，不影响其他抓包功能。
        /// </summary>
        private void ProcessSyncDungeonData(byte[] payload)
        {
            if (!DungeonFlowDecoder.TryDecodeFullSync(payload, out DungeonFlowDecodeResult decoded))
            {
                _log.LogDebug($"[PROTO] SyncDungeon 解码失败，已忽略：{decoded.Error} len={payload.Length}");
                _log.LogPacket($"SyncDungeon 解码失败 len={payload.Length} payload={HexPreview(payload)}");
                return;
            }
            _log.LogDebug($"[PROTO] SyncDungeon scene={decoded.SceneId} phase={decoded.Phase?.ToString() ?? "-"} ready={decoded.ReadySeconds?.ToString() ?? "-"} play={decoded.PlaySeconds?.ToString() ?? "-"}");
            RaiseDungeonFlowEvent(new DungeonFlowEvent
            {
                Kind = DungeonFlowKind.FullSync,
                SceneId = decoded.SceneId,
                Phase = decoded.Phase,
                ReadySeconds = decoded.ReadySeconds,
                PlaySeconds = decoded.PlaySeconds
            });
        }

        /// <summary>
        /// 场景服 Notify method 0x18 SyncDungeonDirtyData：容器增量里偶尔带 FlowInfo（读秒 / 开场），
        /// 大多是与副本流程无关的容器字段，解码成功但没有 phase 时直接忽略，不触发事件。
        /// </summary>
        private void ProcessSyncDungeonDirtyData(byte[] payload)
        {
            if (!DungeonFlowDecoder.TryDecodeDirty(payload, out DungeonFlowDecodeResult decoded))
            {
                _log.LogDebug($"[PROTO] SyncDungeonDirtyData 解码失败，已忽略：{decoded.Error} len={payload.Length}");
                return;
            }
            if (!decoded.HasFlow) return;
            _log.LogDebug($"[PROTO] SyncDungeonDirtyData phase={decoded.Phase} ready={decoded.ReadySeconds?.ToString() ?? "-"} play={decoded.PlaySeconds?.ToString() ?? "-"}");
            RaiseDungeonFlowEvent(new DungeonFlowEvent
            {
                Kind = DungeonFlowKind.Dirty,
                Phase = decoded.Phase,
                ReadySeconds = decoded.ReadySeconds,
                PlaySeconds = decoded.PlaySeconds
            });
        }

        private void ProcessTeleportNotice(byte[] payload)
        {
            var evt = DecodeTeleportNotice(payload);
            if (evt == null)
            {
                _log.LogWarning("[PROTO] TeleportNotice 解码失败，已忽略该数据包");
                _log.LogDebug($"[PROTO] TeleportNotice 解码失败 len={payload.Length}");
                _log.LogPacket($"TeleportNotice 解码失败 len={payload.Length} payload={HexPreview(payload)}");
                return;
            }
            string rot = evt.HasRotation ? evt.Rotation.ToString("F1") : "-";
            _log.LogPacket($"TeleportNotice sceneId={evt.SceneId} type={(evt.HasTeleportType ? evt.TeleportType.ToString() : "-")} fxId={evt.FxId} pos=({evt.X:F2},{evt.Y:F2},{evt.Z:F2}) rot={rot}");
            try { TeleportNoticeReceived?.Invoke(evt); }
            catch (Exception ex) { LogEventHandlerError("TeleportNotice", ex); }
        }

        private void ProcessShowMessage(byte[] payload)
        {
            // 0x08 同时承载 DBM 倒计时预告与文本消息：DBM 负载没有 field5 文本，先按 DBM 解，解不出再走文本消息
            var dbm = DecodeBossDeadlySkillCd(payload);
            if (dbm != null)
            {
                _log.LogPacket($"BossDeadlySkillCD kind={dbm.Kind} skillLevelId={dbm.SkillLevelId} skillId={dbm.SkillId} 持续={dbm.DurationSeconds}s 次数={dbm.ValidCount} serverTime={dbm.ServerTimeMs}");
                try { BossDeadlySkillCdReceived?.Invoke(dbm); }
                catch (Exception ex) { LogEventHandlerError("BossDeadlySkillCd", ex); }
                return;
            }

            var message = DecodeShowMessage(payload);
            if (message == null)
            {
                _log.LogWarning("[PROTO] ShowMessage 解码失败，已忽略该数据包");
                _log.LogDebug($"[PROTO] ShowMessage 解码失败 len={payload.Length}");
                _log.LogPacket($"ShowMessage 解码失败 len={payload.Length} payload={HexPreview(payload)}");
                return;
            }
            _log.LogPacket($"ShowMessage code={message.Code} msgId={message.MessageId} args=[{string.Join(",", message.Args)}]");
            try { ShowMessageReceived?.Invoke(message); }
            catch (Exception ex) { LogEventHandlerError("ShowMessage", ex); }
        }

        private void ProcessSyncNearDeltaInfo(byte[] payload)
        {
            List<AoiSyncDelta> deltas;
            int failedDeltaCount = 0;
            try { deltas = DecodeSyncNearDeltaInfo(payload, out failedDeltaCount); }
            catch (Exception ex)
            {
                _log.LogError($"[PROTO] SyncNearDeltaInfo 外层解析失败：{ex.GetType().Name}: {ex.Message}");
                _log.LogDebug($"[PROTO] SyncNearDeltaInfo 外层解析失败堆栈：{ex}");
                return;
            }
            if (failedDeltaCount > 0) WarnDeltaDecodeFailed(failedDeltaCount);
            _log.LogPacket($"SyncNearDeltaInfo deltas={deltas.Count}");
            foreach (var delta in deltas)
            {
                try { ProcessAoiSyncDelta(delta); }
                catch (Exception ex)
                {
                    _log.LogWarning($"[PROTO] 单条 delta 处理失败：{ex.GetType().Name}: {ex.Message}");
                    _log.LogDebug($"[PROTO] 单条 delta 处理失败堆栈：{ex}");
                }
            }
        }

        /// <summary>
        /// 单条 delta 解码失败时 DecodeSyncNearDeltaInfo 会跳过它继续解同包其他 delta；
        /// 这里把失败事实限流写一条 WARN，避免 0x2D 高频包刷屏，也避免再次出现静默丢伤害。
        /// </summary>
        private void WarnDeltaDecodeFailed(int failedDeltaCount)
        {
            long now = Environment.TickCount64;
            if (now - _lastDeltaDecodeWarnMs < 30_000) return;
            _lastDeltaDecodeWarnMs = now;
            _log.LogWarning($"[PROTO] SyncNearDeltaInfo 有 {failedDeltaCount} 条 delta 解码失败，已跳过该 delta（30 秒内同类告警不重复）");
        }

        private void ProcessSyncToMeDeltaInfo(byte[] payload)
        {
            var info = DecodeSyncToMeDeltaInfo(payload);
            _log.LogPacket($"SyncToMeDeltaInfo entityUid={info.Uuid >> 16} baseDelta={(info.BaseDelta != null ? $"attrs={info.BaseDelta.Attrs?.Attrs.Count ?? 0}" : "无")}");
            if (info.Uuid != 0 && info.Uuid != _currentUserUuid)
            {
                _currentUserUuid = info.Uuid;
                string uid = (_currentUserUuid >> 16).ToString();
                _stats.CurrentPlayerUid = uid;
                _log.LogPacket($"识别当前玩家 UID：{uid}");
            }
            if (info.BaseDelta != null)
            {
                ProcessAoiSyncDelta(info.BaseDelta);
                ExtractSelfPose(info.BaseDelta);
                ExtractSelfSceneFromAttrs(info.BaseDelta.Attrs);
            }
        }

        /// <summary>
        /// 0x2e 里的 BaseDelta 就是自身实体：attr 52 = 世界坐标 (x,y,z)，attr 53 = 朝向前方点。
        /// 服务端只在移动时下发（静止不发包），所以最后一条坐标即当前位置。
        /// </summary>
        private void ExtractSelfPose(AoiSyncDelta delta)
        {
            var attrs = delta.Attrs;
            if (attrs == null || attrs.Attrs.Count == 0) return;

            Attr? positionAttr = null;
            Attr? forwardAttr = null;
            foreach (var attr in attrs.Attrs)
            {
                if (attr.Id == AttrPosition) positionAttr = attr;
                else if (attr.Id == AttrForwardPoint) forwardAttr = attr;
            }
            if (positionAttr == null || !TryDecodeAttrFloat3(positionAttr.RawData, out float x, out float y, out float z))
                return;

            float fx = 0f, fy = 0f, fz = 0f;
            bool hasForward = forwardAttr != null &&
                              TryDecodeAttrFloat3(forwardAttr.RawData, out fx, out fy, out fz);

            _log.LogPacket($"自身坐标 X={x:F1} Y={y:F1} Z={z:F1}" + (hasForward ? $" 朝向=({fx:F1},{fy:F1},{fz:F1})" : string.Empty));
            var pose = new SelfWorldPose(x, y, z, hasForward, fx, fy, fz);
            try { SelfPoseUpdated?.Invoke(pose); }
            catch (Exception ex) { LogEventHandlerError("SelfPose", ex); }
        }

        /// <summary>
        /// 从自身属性集合里提取场景属性（attr 340 场景名 / 341 场景基础 ID / 342 场景实例 UUID / 343 分线）。
        /// 服务端按增量下发，可能一次只带其中一个，需与之前累计值合并后再对外通知。
        /// </summary>
        private void ExtractSelfSceneFromAttrs(AttrCollection? attrs)
        {
            if (attrs == null || attrs.Attrs.Count == 0) return;

            string? sceneName = null;
            int sceneBasicId = 0;
            long sceneUuid = 0;
            int sceneChannel = 0;
            bool gotName = false, gotBasicId = false, gotUuid = false, gotChannel = false;

            foreach (var attr in attrs.Attrs)
            {
                if (attr.RawData == null || attr.RawData.Length == 0) continue;
                switch (attr.Id)
                {
                    case AttrSceneName:
                        string? name = DecodeAttrString(attr.RawData)?.Trim().TrimEnd('\0').Trim();
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            sceneName = name;
                            gotName = true;
                        }
                        break;
                    case AttrSceneBasicId:
                        int basicId = DecodeAttrInt32(attr.RawData);
                        if (basicId > 0)
                        {
                            sceneBasicId = basicId;
                            gotBasicId = true;
                        }
                        break;
                    case AttrSceneUuid:
                        long uuid = DecodeAttrInt64(attr.RawData);
                        if (uuid != 0)
                        {
                            sceneUuid = uuid;
                            gotUuid = true;
                        }
                        break;
                    case AttrSceneChannel:
                        int channel = DecodeAttrInt32(attr.RawData);
                        if (channel >= 0)
                        {
                            sceneChannel = channel;
                            gotChannel = true;
                        }
                        break;
                }
            }

            if (!gotName && !gotBasicId && !gotUuid && !gotChannel) return;

            SelfSceneInfo info;
            lock (_selfSceneGate)
            {
                bool changed = false;
                if (gotName && (!_hasSelfSceneName || !string.Equals(_selfSceneName, sceneName, StringComparison.Ordinal)))
                {
                    _selfSceneName = sceneName;
                    _hasSelfSceneName = true;
                    changed = true;
                }
                if (gotBasicId && (!_hasSelfSceneBasicId || _selfSceneBasicId != sceneBasicId))
                {
                    _selfSceneBasicId = sceneBasicId;
                    _hasSelfSceneBasicId = true;
                    changed = true;
                }
                if (gotUuid && (!_hasSelfSceneUuid || _selfSceneUuid != sceneUuid))
                {
                    _selfSceneUuid = sceneUuid;
                    _hasSelfSceneUuid = true;
                    changed = true;
                }
                if (gotChannel && (!_hasSelfSceneChannel || _selfSceneChannel != sceneChannel))
                {
                    _selfSceneChannel = sceneChannel;
                    _hasSelfSceneChannel = true;
                    changed = true;
                }
                // 同一份属性被 0x2e 与 0x2d 两条路径各读一次时不重复对外发通知
                if (!changed) return;

                info = new SelfSceneInfo(
                    _selfSceneName,
                    _selfSceneBasicId,
                    _selfSceneUuid,
                    _selfSceneChannel,
                    _hasSelfSceneName,
                    _hasSelfSceneBasicId,
                    _hasSelfSceneUuid,
                    _hasSelfSceneChannel);
            }

            _log.LogPacket($"自身场景属性：name={info.RawSceneName ?? "-"} id={info.SceneBasicId} uuid={info.SceneUuid} channel={info.Channel}");
            try { SelfSceneUpdated?.Invoke(info); }
            catch (Exception ex) { LogEventHandlerError("SelfScene", ex); }
        }

        private void ProcessAoiSyncDelta(AoiSyncDelta delta)
        {
            if (delta.Uuid == 0) return;
            _nearbyTracker.ApplyDelta(delta.Uuid, delta.Attrs, _currentUserUuid != 0 && delta.Uuid == _currentUserUuid);
            // 自身场景属性偶尔会跟在 0x2d / 0x06 的自身实体里，统一在这里兜底提取；
            // 其中属于人物属性的条目（暴击 / 暴击伤害 / 生命等）同时合并进个人面板的自身属性快照
            if (_currentUserUuid != 0 && delta.Uuid == _currentUserUuid)
            {
                ExtractSelfSceneFromAttrs(delta.Attrs);
                RecordSelfAttrs(delta.Uuid, delta.Attrs, fullReplace: false);
            }
            bool isTargetPlayer = IsUuidPlayer(delta.Uuid);
            long targetUid = delta.Uuid >> 16;

            // AOI 增量里的 Attrs 同样会携带 AttrName 等玩家属性，之前漏解析导致部分玩家一直显示「玩家 UID」
            if (isTargetPlayer)
            {
                ApplyPlayerAttrs(targetUid, delta.Attrs);
                RaiseOtherPlayerObserved(delta.Uuid, delta.Attrs);
            }
            else ApplyEnemyAttrs(delta.Uuid, delta.Attrs);

            // 场景流 field10 = BuffEffectSync：AddTo 携带 BuffID，Remove 只有运行时 BuffUuid，由 DpsStatistics 按 Uuid 关联（field11 是无关消息）
            Dictionary<long, List<int>>? buffHints = null;
            foreach (var buff in delta.Buffs)
            {
                long hostUuid = buff.HostUuid != 0 ? buff.HostUuid : delta.Uuid;
                if (!IsUuidPlayer(hostUuid)) continue;
                long hostUid = hostUuid >> 16;
                int resolvedBuffId = _stats.ApplyBuffEffect(
                    hostUid, buff.Type, buff.BuffUuid, buff.BuffId, out bool buffRemoved,
                    buff.HasStackCount, buff.StackCount, buff.DurationMs);
                if (buff.BuffId > 0)
                {
                    buffHints ??= new Dictionary<long, List<int>>();
                    if (!buffHints.TryGetValue(hostUid, out var hintIds))
                    {
                        hintIds = new List<int>();
                        buffHints[hostUid] = hintIds;
                    }
                    hintIds.Add(buff.BuffId);
                }
                try
                {
                    PlayerBuffEffectReceived?.Invoke(new PlayerBuffEffectEvent
                    {
                        HostUid = hostUid,
                        Type = buff.Type,
                        BuffUuid = buff.BuffUuid,
                        BuffId = buff.BuffId > 0 ? buff.BuffId : resolvedBuffId,
                        IsRemoved = buffRemoved,
                        SourceUid = buff.SourceUuid > 0 ? buff.SourceUuid >> 16 : 0,
                        TriggerTime = buff.TriggerTime,
                        EffectType = buff.EffectType,
                        HasStackCount = buff.HasStackCount,
                        StackCount = buff.StackCount,
                        DurationMs = buff.DurationMs
                    });
                }
                catch (Exception ex) { LogEventHandlerError("BuffEffect", ex); }
            }
            if (buffHints != null)
            {
                foreach (var kv in buffHints) _stats.AddBuffHints(kv.Key, kv.Value);
            }

            var skillEffect = delta.SkillEffects;
            if (skillEffect == null) return;

            foreach (var dmg in skillEffect.Damages)
            {
                int skillId = dmg.OwnerId;
                if (skillId == 0) continue;

                long attackerUuid = dmg.TopSummonerId != 0 ? dmg.TopSummonerId : dmg.AttackerUuid;
                if (attackerUuid == 0) continue;
                bool isAttackerPlayer = IsUuidPlayer(attackerUuid);
                long attackerUid = attackerUuid >> 16;
                // 队友的意志不随社交资料下发，但意志技能造成伤害/治疗时 owner_id 就是意志技能 ID
                if (isAttackerPlayer) _stats.RecordWillSkillUse(attackerUid, skillId);

                long damage = dmg.HasValue ? dmg.Value : (dmg.HasLuckyValue ? dmg.LuckyValue : 0);
                if (damage == 0) continue;

                bool isCrit = dmg.HasTypeFlag && (dmg.TypeFlag & 1) == 1;
                bool isHeal = dmg.Type == EDamageTypeHeal;
                bool isLucky = dmg.HasLuckyValue;
                long hpLessen = dmg.HpLessenValue;

                if (isTargetPlayer)
                {
                    if (isHeal)
                    {
                        if (isAttackerPlayer) _stats.AddHealing(attackerUid, targetUid, skillId, damage, isCrit, isLucky);
                    }
                    else
                    {
                        _stats.AddTakenDamage(targetUid, attackerUid, skillId, damage, hpLessen, isCrit, dmg.IsDead);
                        // 敌方实体（Boss/召唤体）打向玩家的伤害里，owner_id 是 BuffID 的就是给这名玩家上的 Debuff（普通技能伤害 owner_id 是技能 ID）
                        if (!isAttackerPlayer)
                        {
                            try
                            {
                                EnemyDebuffApplied?.Invoke(new EnemyDebuffAppliedEvent
                                {
                                    TargetUid = targetUid,
                                    TargetUuid = delta.Uuid,
                                    AttackerUuid = attackerUuid,
                                    BuffId = skillId
                                });
                            }
                            catch (Exception ex) { LogEventHandlerError("敌方 Debuff", ex); }
                        }
                    }
                }
                else
                {
                    if (!isHeal && isAttackerPlayer)
                        _stats.AddDamage(attackerUid, skillId, damage, isCrit, isLucky, hpLessen);
                }

                if (_log.PacketEnabled)
                    _log.LogPacket($"{(isHeal ? "治疗" : "伤害")} src={attackerUid} tgt={targetUid} skill={skillId} value={damage} crit={isCrit} lucky={isLucky} hpLessen={hpLessen} dead={dmg.IsDead}");
            }
        }

        /// <summary>
        /// 其他玩家实体观测（0x06 快照与 0x2d 增量共用的出口）：uuid≠自己才转发。
        /// 带 attr 52 时解析出世界坐标；不带坐标的增量也发一条 HasPosition=false，订阅方据此知道该玩家仍在场景内。
        /// </summary>
        private void RaiseOtherPlayerObserved(long uuid, AttrCollection? attrs)
        {
            if (_currentUserUuid != 0 && uuid == _currentUserUuid) return;

            bool hasPosition = false;
            float x = 0f, y = 0f, z = 0f;
            if (attrs != null)
            {
                foreach (var attr in attrs.Attrs)
                {
                    if (attr.Id != AttrPosition || attr.RawData == null || attr.RawData.Length == 0) continue;
                    hasPosition = TryDecodeAttrFloat3(attr.RawData, out x, out y, out z);
                    break;
                }
            }

            try
            {
                OtherPlayerObserved?.Invoke(new OtherPlayerObservedEvent
                {
                    Uuid = uuid,
                    Uid = uuid >> 16,
                    HasPosition = hasPosition,
                    X = x,
                    Y = y,
                    Z = z
                });
            }
            catch (Exception ex) { LogEventHandlerError("OtherPlayerObserved", ex); }
        }

        private void ProcessSyncNearEntities(byte[] payload)
        {
            var entities = DecodeSyncNearEntities(payload, out var disappearUuids);
            _log.LogPacket($"SyncNearEntities entities={entities.Count} disappear={disappearUuids.Count}");
            foreach (long goneUuid in disappearUuids) _nearbyTracker.Remove(goneUuid);
            foreach (var entity in entities)
            {
                if (entity.Uuid == 0) continue;
                bool isSelfEntity = _currentUserUuid != 0 && entity.Uuid == _currentUserUuid;
                _nearbyTracker.ApplyAppear(entity.Uuid, entity.EntType, entity.Attrs, isSelfEntity);
                if (entity.EntType == EEntityTypeEntChar)
                {
                    long playerUid = entity.Uuid >> 16;
                    ApplyPlayerAttrs(playerUid, entity.Attrs);
                    RaiseOtherPlayerObserved(entity.Uuid, entity.Attrs);
                    if (_currentUserUuid != 0 && entity.Uuid == _currentUserUuid)
                    {
                        ExtractSelfSceneFromAttrs(entity.Attrs);
                        RecordSelfAttrs(entity.Uuid, entity.Attrs, fullReplace: false);
                    }
                }
                else
                {
                    // 非角色实体（Boss / 召唤体）：读条状态、当前目标等属性从这里也下发
                    ApplyEnemyAttrs(entity.Uuid, entity.Attrs);
                }
            }
        }

        /// <summary>
        /// 把非玩家实体（Boss 等）的读条/目标属性累积到实体状态里；只要本次增量带了任意一个读条相关属性就对外发一次完整状态。
        /// </summary>
        private void ApplyEnemyAttrs(long entityUuid, AttrCollection? attrs)
        {
            if (attrs == null || attrs.Attrs.Count == 0) return;

            EnemyEntityAttrEvent? snapshot = null;
            lock (_enemyGate)
            {
                bool any = false;
                EnemyEntityState? st = null;
                foreach (var attr in attrs.Attrs)
                {
                    if (attr.Id == 0) continue;
                    if (attr.RawData == null || attr.RawData.Length == 0)
                    {
                        // 清空属性（如木桩 19071040 的 attr 11 从 12 清成空）：实体状态归 0 = 空闲
                        if (attr.Id == AttrEntityState)
                        {
                            st ??= GetEnemyState(entityUuid);
                            st.State = 0;
                            any = true;
                        }
                        continue;
                    }
                    switch (attr.Id)
                    {
                        case AttrEntityState:
                            st ??= GetEnemyState(entityUuid);
                            st.State = DecodeAttrInt32(attr.RawData); any = true; break;
                        case AttrCastSkillId:
                            st ??= GetEnemyState(entityUuid);
                            st.SkillId = DecodeAttrInt32(attr.RawData); any = true; break;
                        case AttrCastBeginTimeMs:
                            st ??= GetEnemyState(entityUuid);
                            st.SkillBeginTimeMs = DecodeAttrInt64(attr.RawData); any = true; break;
                        case AttrCastCombo:
                            st ??= GetEnemyState(entityUuid);
                            st.Combo = DecodeAttrInt32(attr.RawData); any = true; break;
                        case AttrCastCount:
                            st ??= GetEnemyState(entityUuid);
                            st.CastCount = DecodeAttrInt32(attr.RawData); any = true; break;
                        case AttrTargetUuid:
                        case AttrTargetUuidEx1:
                        case AttrTargetUuidEx2:
                            st ??= GetEnemyState(entityUuid);
                            long targetUuid = DecodeAttrInt64(attr.RawData);
                            if (targetUuid != 0) st.TargetUuid = targetUuid;
                            any = true; break;
                        case AttrHp:
                            st ??= GetEnemyState(entityUuid);
                            st.Hp = DecodeAttrInt64(attr.RawData); any = true; break;
                        case AttrMaxHp:
                            st ??= GetEnemyState(entityUuid);
                            st.MaxHp = DecodeAttrInt64(attr.RawData); any = true; break;
                    }
                }
                if (!any || st == null) return;
                snapshot = new EnemyEntityAttrEvent
                {
                    Uuid = entityUuid,
                    State = st.State,
                    SkillId = st.SkillId,
                    SkillBeginTimeMs = st.SkillBeginTimeMs,
                    Combo = st.Combo,
                    CastCount = st.CastCount,
                    TargetUuid = st.TargetUuid,
                    Hp = st.Hp,
                    MaxHp = st.MaxHp
                };
            }

            if (snapshot != null)
            {
                try { EnemyEntityAttrsReceived?.Invoke(snapshot); }
                catch (Exception ex) { LogEventHandlerError("EnemyEntityAttrs", ex); }
            }
        }

        private EnemyEntityState GetEnemyState(long uuid)
        {
            var nowUtc = DateTime.UtcNow;
            if (!_enemyStates.TryGetValue(uuid, out var st))
            {
                if ((nowUtc - _lastEnemyPruneUtc).TotalSeconds >= 5 || _enemyStates.Count >= 256)
                    PruneEnemyStatesLocked(nowUtc);
                st = new EnemyEntityState { LastUpdateUtc = nowUtc };
                _enemyStates[uuid] = st;
            }
            else
            {
                st.LastUpdateUtc = nowUtc;
            }
            return st;
        }

        /// <summary>按最近更新时间清理长期未再出现的实体，超过硬上限时淘汰最旧条目，保证字典容量有界。</summary>
        private void PruneEnemyStatesLocked(DateTime nowUtc)
        {
            _lastEnemyPruneUtc = nowUtc;
            if (_enemyStates.Count == 0) return;

            List<long>? expired = null;
            foreach (var kv in _enemyStates)
            {
                if ((nowUtc - kv.Value.LastUpdateUtc).TotalSeconds <= EnemyStateTtlSeconds) continue;
                (expired ??= new List<long>()).Add(kv.Key);
            }
            if (expired != null)
            {
                foreach (var key in expired) _enemyStates.Remove(key);
            }
            if (_enemyStates.Count <= MaxEnemyStateEntries) return;

            var ordered = new List<KeyValuePair<long, EnemyEntityState>>(_enemyStates);
            ordered.Sort((a, b) => a.Value.LastUpdateUtc.CompareTo(b.Value.LastUpdateUtc));
            var removeCount = _enemyStates.Count - MaxEnemyStateEntries;
            for (int i = 0; i < removeCount; i++)
                _enemyStates.Remove(ordered[i].Key);
        }

        /// <summary>把玩家属性集合（SyncNearEntities 与 AoiSyncDelta.Attrs 共用）写入统计层。</summary>
        private void ApplyPlayerAttrs(long playerUid, AttrCollection? attrs)
        {
            if (attrs == null) return;
            foreach (var attr in attrs.Attrs)
            {
                if (attr.Id == 0 || attr.RawData == null || attr.RawData.Length == 0) continue;
                switch (attr.Id)
                {
                    case AttrName:
                        var name = DecodeAttrString(attr.RawData);
                        if (!string.IsNullOrEmpty(name)) _stats.SetName(playerUid, name);
                        break;
                    case AttrCastSkillId:
                        int castSkillId = DecodeAttrInt32(attr.RawData);
                        if (castSkillId > 0) _stats.RecordWillSkillUse(playerUid, castSkillId);
                        break;
                    case AttrProfessionId:
                        int professionId = DecodeAttrInt32(attr.RawData);
                        // 场景实体属性是当前实时职业，优先级高于可能滞后的队伍社交快照
                        if (professionId != 0) _stats.SetProfession(playerUid, professionId, fromEntity: true);
                        break;
                    case AttrFightPoint:
                        int fightPoint = DecodeAttrInt32(attr.RawData);
                        if (fightPoint != 0) _stats.SetFightPoint(playerUid, fightPoint);
                        break;
                    case AttrSeasonStrength:
                        int seasonStrength = DecodeAttrInt32(attr.RawData);
                        if (seasonStrength != 0) _stats.SetSeasonStrength(playerUid, seasonStrength);
                        break;
                }
            }
        }

        /// <summary>
        /// 记录自身人物属性（个人面板 · 信息面板用）：fullReplace=true 时整包替换（0x03 SyncSceneInfo 的自身全量属性），
        /// false 时按 attrId 合并（0x2e / 0x06 自身实体里出现的属性增量）。
        /// 坐标 / 朝向 / 场景属性 / 名字不纳入；有变化才对外发一次新的不可变快照。
        /// </summary>
        private void RecordSelfAttrs(long selfUuid, AttrCollection? attrs, bool fullReplace)
        {
            if (attrs == null || attrs.Attrs.Count == 0) return;

            SelfAttributesSnapshot? snapshot = null;
            lock (_selfAttrGate)
            {
                bool changed = fullReplace;
                if (fullReplace) _selfAttrs.Clear();
                foreach (var attr in attrs.Attrs)
                {
                    if (attr.Id == 0) continue;
                    if (attr.RawData == null || attr.RawData.Length == 0)
                    {
                        // 服务端用空值清除属性（例如下车时清空骑乘相关属性）；必须删除旧值并发布新快照
                        if (_selfAttrs.Remove(attr.Id)) changed = true;
                        continue;
                    }
                    if (NonFightSelfAttrIds.Contains(attr.Id)) continue;
                    if (_selfAttrs.TryGetValue(attr.Id, out byte[]? old) && old.AsSpan().SequenceEqual(attr.RawData)) continue;
                    _selfAttrs[attr.Id] = attr.RawData;
                    changed = true;
                }
                if (!changed) return;

                var values = new Dictionary<int, byte[]>(_selfAttrs.Count);
                foreach (var kv in _selfAttrs) values[kv.Key] = kv.Value;
                snapshot = new SelfAttributesSnapshot
                {
                    PlayerUuid = selfUuid,
                    UpdatedAt = DateTimeOffset.Now,
                    Values = values
                };
                _lastSelfAttrsSnapshot = snapshot;
            }

            if (fullReplace) LogSelfAttrPreview(snapshot);
            try { SelfAttributesUpdated?.Invoke(snapshot); }
            catch (Exception ex) { LogEventHandlerError("SelfAttributes", ex); }
        }

        /// <summary>0x03 全量属性到达时在 PKT 通道写一条关键属性明细（暴击 / 暴击伤害等原始值），便于核对字段与万分比换算。</summary>
        private void LogSelfAttrPreview(SelfAttributesSnapshot snapshot)
        {
            var parts = new List<string>(KeySelfAttrIdsForLog.Length);
            foreach (int id in KeySelfAttrIdsForLog)
            {
                if (snapshot.Values.TryGetValue(id, out byte[]? raw) && raw.Length > 0)
                    parts.Add($"{id}={DecodeAttrInt32(raw)}");
            }
            _log.LogPacket($"SyncSceneInfo 自身人物属性 {snapshot.Count} 条，关键属性明细：{string.Join(" ", parts)}");
        }

        private void ProcessSyncContainerData(byte[] payload)
        {
            try { SyncContainerDataReceived?.Invoke(payload); }
            catch (Exception ex) { LogEventHandlerError("SyncContainerData", ex); }

            var info = DecodeSyncContainerData(payload);
            if (info == null || info.CharId == 0) return;
            _log.LogPacket($"SyncContainerData charId={info.CharId} name={info.Name ?? "-"} profession={info.CurProfessionId} fightPoint={(info.HasFightPoint ? info.FightPoint.ToString() : "-")} stage={info.StageCfgId}");
            if (!string.IsNullOrEmpty(info.Name)) _stats.SetName(info.CharId, info.Name);
            if (info.HasFightPoint) _stats.SetFightPoint(info.CharId, info.FightPoint);
            // 自己的 profession_list.cur_profession_id 是实时职业，作为权威来源
            if (info.CurProfessionId != 0) _stats.SetProfession(info.CharId, info.CurProfessionId, fromEntity: true);
            if (info.HasStageCfgId) _stats.SetStageCfgId(info.CharId, info.StageCfgId, info.CurProfessionId);

            var loadout = info.Loadout;
            if (loadout.HasData)
            {
                // 槽位 7=奥义意志、8=绝技意志（联动同样落在这两个槽位）；这是自己精确携带的意志
                var equippedWillIds = new List<int>(2);
                foreach (int slotId in new[] { 7, 8 })
                {
                    var slot = loadout.Slots.FirstOrDefault(s => s.SlotId == slotId);
                    if (slot != null && slot.SkillId > 0) equippedWillIds.Add(slot.SkillId);
                }
                if (equippedWillIds.Count > 0) _stats.SetEquippedWills(info.CharId, equippedWillIds);

                lock (_loadoutGate) _lastLoadoutSnapshot = loadout;
                try { CharacterLoadoutUpdated?.Invoke(loadout); }
                catch (Exception ex) { LogEventHandlerError("CharacterLoadout", ex); }
            }
        }

        /// <summary>社交资料推送：一次补齐自己以及队伍列表里全部队友的名字、职业、流派阶段、巡游强度、能力评分。</summary>
        private void ProcessSocialData(byte[] payload)
        {
            var info = DecodeSocialData(payload);
            if (info == null) return;

            ApplySocialDataInfo(info);
            foreach (var member in info.TeamMembers)
            {
                if (member.CharId == info.CharId) continue;
                ApplySocialDataInfo(member);
            }

            // team_data 是整队最新名单：每包整包覆盖下发，队伍增减/换人后的下一次推送即反映变化
            if (info.HasTeamData) RaiseTeamRoster(info);
        }

        private void RaiseTeamRoster(SocialDataInfo info)
        {
            var members = new List<TeamRosterMember>(info.TeamMembers.Count + 1);
            var seen = new HashSet<long>();
            foreach (var member in info.TeamMembers)
            {
                if (member.CharId == 0 || !seen.Add(member.CharId)) continue;
                members.Add(new TeamRosterMember { Uid = member.CharId, Name = member.Name ?? string.Empty });
            }
            // 队伍 map 里没有自己（或不在队伍里）时把自己补进来：单人时名单就是自己一行
            if (info.CharId != 0 && seen.Add(info.CharId))
                members.Add(new TeamRosterMember { Uid = info.CharId, Name = info.Name ?? string.Empty });

            var evt = new TeamRosterUpdatedEvent { SelfUid = info.CharId, Members = members };
            try { TeamRosterUpdated?.Invoke(evt); }
            catch (Exception ex) { LogEventHandlerError("TeamRoster", ex); }
        }

        private void ApplySocialDataInfo(SocialDataInfo info)
        {
            if (info.CharId == 0) return;
            if (!string.IsNullOrEmpty(info.Name)) _stats.SetName(info.CharId, info.Name);
            if (info.HasRoleLevel || info.HasSeasonLevel)
                _stats.SetLevels(info.CharId, info.HasRoleLevel ? info.RoleLevel : 0, info.HasSeasonLevel ? info.SeasonLevel : 0);
            if (info.ProfessionId != 0) _stats.SetProfession(info.CharId, info.ProfessionId);
            // 队伍社交快照里的阶段可能停留在切职业前；必须带上来源职业，避免把旧流派盖到实时职业上
            if (info.HasStageCfgId) _stats.SetStageCfgId(info.CharId, info.StageCfgId, info.ProfessionId);
            if (info.HasFightPoint) _stats.SetFightPoint(info.CharId, info.FightPoint);
            if (info.HasSeasonStrength) _stats.SetSeasonStrength(info.CharId, info.SeasonStrength);
            _log.LogPacket($"社交资料：{info.Name ?? "?"}（UID {info.CharId}）等级={info.RoleLevel}(+{info.SeasonLevel}) 职业={info.ProfessionId} 阶段={info.StageCfgId} 巡游强度={info.SeasonStrength} 能力评分={info.FightPoint}");
        }

        /// <summary>
        /// 正式服聊天服务：世界/场景频道发送者带 UID+名字，先记入资料表（0 伤害不会进排行榜），
        /// 这样开打前就能把名字抓到手，等该玩家造成伤害时直接显示名字而不是 UID。
        /// </summary>
        private void ProcessChatData(byte[] payload)
        {
            var sender = DecodeChatSenderInfo(payload);
            if (sender == null) return;
            _log.LogPacket($"聊天发送者 uid={sender.Uid} name={sender.Name}");
            _stats.SetName(sender.Uid, sender.Name);
        }

        private void ProcessQuestAccepted(byte[] payload)
        {
            if (!QuestProtoDecoder.TryDecodeQuestAccepted(payload, out var evt))
            {
                _log.LogDebug($"[PROTO] QuestAccepted 解码失败，已忽略 len={payload.Length}");
                _log.LogPacket($"QuestAccepted 解码失败 len={payload.Length} payload={HexPreview(payload)}");
                return;
            }
            _log.LogPacket($"QuestAccepted questId={evt.QuestId}");
            _log.LogDebug($"[PROTO] 新任务加入 questId={evt.QuestId}");
            try { QuestAccepted?.Invoke(evt); }
            catch (Exception ex) { LogEventHandlerError("QuestAccepted", ex); }
        }

        private void ProcessQuestStepChanged(byte[] payload)
        {
            if (!QuestProtoDecoder.TryDecodeQuestStepChanged(payload, out var evt))
            {
                _log.LogDebug($"[PROTO] QuestStepChanged 解码失败，已忽略 len={payload.Length}");
                _log.LogPacket($"QuestStepChanged 解码失败 len={payload.Length} payload={HexPreview(payload)}");
                return;
            }
            _log.LogPacket($"QuestStepChanged questId={evt.QuestId} oldStep={evt.OldStepId} newStep={evt.NewStepId}");
            _log.LogDebug($"[PROTO] 任务步骤切换 questId={evt.QuestId} {evt.OldStepId} → {evt.NewStepId}");
            try { QuestStepChanged?.Invoke(evt); }
            catch (Exception ex) { LogEventHandlerError("QuestStepChanged", ex); }
        }

        private void ProcessQuestCompleted(byte[] payload)
        {
            if (!QuestProtoDecoder.TryDecodeQuestCompleted(payload, out var evt))
            {
                _log.LogDebug($"[PROTO] QuestCompleted 解码失败，已忽略 len={payload.Length}");
                _log.LogPacket($"QuestCompleted 解码失败 len={payload.Length} payload={HexPreview(payload)}");
                return;
            }
            _log.LogPacket($"QuestCompleted questId={evt.QuestId}");
            _log.LogDebug($"[PROTO] 任务完成 questId={evt.QuestId}");
            try { QuestCompleted?.Invoke(evt); }
            catch (Exception ex) { LogEventHandlerError("QuestCompleted", ex); }
        }

        private void ProcessSyncContainerDirtyData(byte[] payload)
        {
            // 0x16 原始脏容器先转发给需要的模块（任务追踪只解析小端全量任务列表，不阻塞抓包线程）；
            // 与当前玩家 UID 无关，必须在 UID 尚未识别时也转发。
            try { SyncContainerDirtyDataReceived?.Invoke(payload); }
            catch (Exception ex) { LogEventHandlerError("SyncContainerDirtyData", ex); }

            if (_currentUserUuid == 0) return;
            var buffer = DecodeSyncContainerDirtyBuffer(payload);
            if (buffer == null || buffer.Length < 8) return;

            try
            {
                var reader = new BigEndianReader(buffer);
                if (!reader.StreamHasIdentifier()) return;

                int fieldIndex = reader.ReadInt32();
                reader.ReadInt32(); // skip
                long currentUid = _currentUserUuid >> 16;
                if (fieldIndex == 2)
                {
                    if (!reader.StreamHasIdentifier()) return;
                    fieldIndex = reader.ReadInt32();
                    reader.ReadInt32();
                    switch (fieldIndex)
                    {
                        case 5:
                            string name = reader.ReadStreamString();
                            if (!string.IsNullOrEmpty(name)) _stats.SetName(currentUid, name);
                            break;
                        case 35:
                            int fightPoint = reader.ReadInt32();
                            reader.ReadInt32();
                            _stats.SetFightPoint(currentUid, fightPoint);
                            break;
                    }
                }
            }
            catch { }
        }

        private static byte[]? TryDecompress(byte[] data)
        {
            try
            {
                using var decompressor = new Decompressor();
                return decompressor.Unwrap(data).ToArray();
            }
            catch
            {
                return null;
            }
        }

        private static uint ReadUInt32BE(byte[] b, int off) =>
            ((uint)b[off] << 24) | ((uint)b[off + 1] << 16) | ((uint)b[off + 2] << 8) | b[off + 3];

        private static ushort ReadUInt16BE(byte[] b, int off) => (ushort)((b[off] << 8) | b[off + 1]);

        private static ulong ReadUInt64BE(byte[] b, int off) =>
            ((ulong)ReadUInt32BE(b, off) << 32) | ReadUInt32BE(b, off + 4);

        private sealed class BigEndianReader
        {
            private readonly byte[] _buffer;
            private int _offset;

            public BigEndianReader(byte[] buffer) => _buffer = buffer;

            public int ReadInt32()
            {
                int v = (_buffer[_offset] << 24) | (_buffer[_offset + 1] << 16) | (_buffer[_offset + 2] << 8) | _buffer[_offset + 3];
                _offset += 4;
                return v;
            }

            public bool StreamHasIdentifier()
            {
                int a = ReadInt32();
                ReadInt32();
                if (a != unchecked((int)0xfffffffe)) return false;
                int b = ReadInt32();
                ReadInt32();
                if (b != unchecked((int)0xfffffffd)) return false;
                return true;
            }

            public string ReadStreamString()
            {
                int length = ReadInt32();
                ReadInt32();
                if (length <= 0 || _offset + length > _buffer.Length) return string.Empty;
                string s = Encoding.UTF8.GetString(_buffer, _offset, length);
                _offset += length;
                ReadInt32();
                return s;
            }
        }
    }
}