using TrustStar.Models;
using TrustStar.Models.PlayerState;

namespace TrustStar.Services.Interfaces
{
    public interface IDpsEngine
    {
        event Action<DpsSnapshot>? StatsUpdated;
        event Action? StateChanged;

        /// <summary>场景服 0x15 SyncContainerData 原始字节（已解压），供模组数据解析使用。在抓包线程触发。</summary>
        event Action<byte[]>? SyncContainerDataReceived;

        /// <summary>场景服 0x16 SyncContainerDirtyData 原始字节（已解压），任务追踪后台解析全量任务列表。在抓包线程触发。</summary>
        event Action<byte[]>? SyncContainerDirtyDataReceived;

        /// <summary>场景服 0x4b 新任务加入。在抓包线程触发。</summary>
        event Action<Models.AdventureIndex.QuestAcceptedEvent>? QuestAccepted;

        /// <summary>场景服 0x4c 任务步骤切换。在抓包线程触发。</summary>
        event Action<Models.AdventureIndex.QuestStepChangedEvent>? QuestStepChanged;

        /// <summary>场景服 0x4e 任务完成。在抓包线程触发。</summary>
        event Action<Models.AdventureIndex.QuestCompletedEvent>? QuestCompleted;

        /// <summary>场景服 0x05 传送通知（异次元惩戒进场 295 / 出场 298，带落点坐标）。在抓包线程触发。</summary>
        event Action<TeleportNoticeEvent>? TeleportNoticeReceived;

        /// <summary>场景服 0x08 文本消息推送（MessageTable 消息 ID + 参数）。在抓包线程触发，订阅方自行切 UI 线程。</summary>
        event Action<ShowMessageEvent>? ShowMessageReceived;

        /// <summary>场景服 0x08 上的 BossDeadlySkillCD（DBM 技能倒计时预告）。在抓包线程触发。</summary>
        event Action<BossDeadlySkillCdEvent>? BossDeadlySkillCdReceived;

        /// <summary>Boss 等非玩家实体的读条/目标属性更新（已按实体累积完整状态）。在抓包线程触发。</summary>
        event Action<EnemyEntityAttrEvent>? EnemyEntityAttrsReceived;

        /// <summary>玩家 BuffEffectSync 原始条目（AddTo 携带 BuffTable 的 BuffID）。在抓包线程触发。</summary>
        event Action<PlayerBuffEffectEvent>? PlayerBuffEffectReceived;

        /// <summary>敌方实体打向玩家的伤害事件里 owner_id 是 BuffID 的 Debuff 命中信号（如 885031 蛮血威压）。在抓包线程触发。</summary>
        event Action<EnemyDebuffAppliedEvent>? EnemyDebuffApplied;

        /// <summary>当前队伍名单快照（社交资料推送 team_data 整队名单，随推送刷新）。在抓包线程触发。</summary>
        event Action<TeamRosterUpdatedEvent>? TeamRosterUpdated;

        /// <summary>自身实体世界坐标更新（0x2e 的 attr 52/53，移动时约 3.5 条/秒，静止不发包）。在抓包线程触发。</summary>
        event Action<SelfWorldPose>? SelfPoseUpdated;

        /// <summary>自身场景属性（场景名/场景 ID/实例 UUID/分线）更新。在抓包线程触发。</summary>
        event Action<SelfSceneInfo>? SelfSceneUpdated;

        /// <summary>自身人物属性快照（0x03 SyncSceneInfo 的 self.attrs 全量 + 0x2e 自身 delta 增量；暴击 / 暴击伤害等）。在抓包线程触发。</summary>
        event Action<SelfAttributesSnapshot>? SelfAttributesUpdated;

        /// <summary>当前缓存的自身人物属性快照：个人面板打开时立刻回填，不用等下一条 0x03；还没收到过时为空快照。</summary>
        SelfAttributesSnapshot CurrentSelfAttributes { get; }

        /// <summary>角色配置快照（0x15 SyncContainerData：意志 / 技能栏 / 天赋 / 心相仪 / 映痕）。在抓包线程触发。</summary>
        event Action<CharacterLoadoutSnapshot>? CharacterLoadoutUpdated;

        /// <summary>当前缓存的角色配置快照；战斗监控台打开时立刻回填，还没收到 0x15 时为空快照。</summary>
        CharacterLoadoutSnapshot CurrentCharacterLoadout { get; }

        /// <summary>附近实体快照（0x06 出现 / 0x2D 增量维护：attr 10 配置 ID、attr 52 坐标、attr 11 动作状态、attr 104 战斗状态）。</summary>
        IReadOnlyList<NearbyEntitySnapshot> GetNearbyEntities();

        /// <summary>自身战斗 / 动作状态快照（attr 104 战斗状态 + attr 11 动作状态，0x2E / 0x03 增量维护）。</summary>
        SelfCombatSnapshot GetSelfCombatSnapshot();

        /// <summary>其他玩家实体（type=10，uuid≠自己）的观测：0x06 近邻快照 / 0x2d 增量（带 attr 52 时含坐标）。在抓包线程触发。</summary>
        event Action<OtherPlayerObservedEvent>? OtherPlayerObserved;

        /// <summary>场景上下文被重置（换场景、停止/清空抓包）：此前累计的场景与坐标作废。在抓包线程触发。</summary>
        event Action? SceneContextReset;

        /// <summary>队伍基础信息（队长/队伍 ID/成员数）变化。在抓包线程触发。</summary>
        event Action<TeamInfoUpdatedEvent>? TeamInfoUpdated;

        /// <summary>队伍中其他成员离开（用于及时更新队伍人数）。在抓包线程触发。</summary>
        event Action<TeamMemberLeftEvent>? TeamMemberLeft;

        /// <summary>队伍进副本活动状态变化。在抓包线程触发。</summary>
        event Action<TeamActivityEvent>? TeamActivityUpdated;

        /// <summary>队员确认/取消结果。在抓包线程触发。</summary>
        event Action<TeamVoteResultEvent>? TeamVoteResultReceived;

        /// <summary>
        /// 场景服副本流程通知（0x17 SyncDungeon 全量 / 0x18 SyncDungeonDirtyData 增量 / 0x03 场景重置）。
        /// 在抓包线程触发，订阅方只做校验与投递，不得阻塞或执行输入。
        /// </summary>
        event Action<DungeonFlowEvent>? DungeonFlowUpdated;

        bool IsCapturing { get; }
        string? CurrentPlayerUid { get; }
        int DummyTimerSeconds { get; set; }
        /// <summary>打桩模式开关：关闭时不自动启动打桩倒计时、不冻结统计；必须由用户手动开启。</summary>
        bool DummyTimerEnabled { get; set; }

        /// <summary>枚举可抓包网卡（Npcap）。</summary>
        IReadOnlyList<CaptureDeviceInfo> GetDevices();

        void Start(string deviceName);
        void Stop();
        void Clear();

        /// <summary>
        /// 刷新统计：清空当前伤害/治疗/技能/时间轴并重新开始计算，但保留抓包连接、TCP 重组状态与已识别的玩家资料。
        /// 返回刷新后的空快照，调用方可据此丢弃刷新前生成的旧快照。
        /// </summary>
        DpsSnapshot ResetStats();

        DpsSnapshot GetSnapshot();

        /// <summary>
        /// 当前玩家身份（职业 / 流派 / 天赋阶段），来自 DPS 统计已识别的资料与缓存；
        /// 需要先通过抓包识别过当前玩家 UID，未抓包且无识别记录时返回 null。
        /// </summary>
        PlayerIdentitySnapshot? GetCurrentPlayerIdentity();
    }

    public sealed class CaptureDeviceInfo
    {
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public override string ToString() => Description;
    }
}