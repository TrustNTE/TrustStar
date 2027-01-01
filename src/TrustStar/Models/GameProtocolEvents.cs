namespace TrustStar.Models
{
    /// <summary>
    /// 场景服 Notify method 0x08（展示 MessageTable 消息）推送：
    /// 载荷只带消息 ID 字符串 + 若干参数，文本内容需按消息 ID 查表（软弹弹问答题库见 Assets\Data\softball）。
    /// </summary>
    public sealed class ShowMessageEvent
    {
        /// <summary>消息体内固定字段（抓包样本恒为 1）。</summary>
        public int Code { get; init; }

        /// <summary>消息 ID 字符串，例如 "50329036"。</summary>
        public string MessageId { get; init; } = string.Empty;

        /// <summary>消息参数（例如出题消息的「本轮顺序」"1"）。</summary>
        public IReadOnlyList<string> Args { get; init; } = Array.Empty<string>();

        public string FirstArg => Args.Count > 0 ? Args[0] : string.Empty;
    }

    /// <summary>
    /// 场景服 Notify method 0x08 上的 BossDeadlySkillCD（DBM 技能倒计时预告）。
    /// 载荷：payload.f1 → wrapper.f2 → { f1 kind（抓包观测恒为 29）, f2 packed varint×3 = [SkillLevelId, 持续秒数, 有效次数], f3 服务端时间戳(ms) }。
    /// 与文本消息共用 0x08，因此用「SkillLevelId 量级 + 时间戳量级」与文本消息区分。
    /// </summary>
    public sealed class BossDeadlySkillCdEvent
    {
        /// <summary>消息子类型（抓包观测值 29）。</summary>
        public int Kind { get; init; }

        /// <summary>SkillFightLevelID（= 技能 ID × 100 + 序号，如 660040801 → 技能 6600408），与 DbmTable.Id 同一口径。</summary>
        public int SkillLevelId { get; init; }

        /// <summary>预告的持续秒数：15 即 15 秒后进入读条；0 表示本条没有倒计时预告。</summary>
        public int DurationSeconds { get; init; }

        /// <summary>有效次数（抓包观测恒为 1）。</summary>
        public int ValidCount { get; init; }

        /// <summary>服务端时间戳（毫秒，与 Boss 属性 106 同一时钟域，与本机时钟有固定偏差，只作关联用）。</summary>
        public long ServerTimeMs { get; init; }

        /// <summary>技能 ID（SkillFightLevelID / 100）。</summary>
        public int SkillId => SkillLevelId / 100;
    }

    /// <summary>
    /// Boss 等非玩家实体的属性增量（0x2d / 0x2e / 0x06 里累积后的完整状态）：
    /// 读条状态 11、当前技能 100、读条开始时间 106、连段 101、施放计数 108、当前目标 30/450/456、生命 11310/11320。
    /// </summary>
    public sealed class EnemyEntityAttrEvent
    {
        public long Uuid { get; init; }
        /// <summary>attr 11：2=读条中，0=空闲。</summary>
        public int State { get; init; }
        /// <summary>attr 100：当前正在施放的技能 ID（空闲为 0）。</summary>
        public int SkillId { get; init; }
        /// <summary>attr 106：读条开始时间戳（毫秒，服务端时钟域）。</summary>
        public long SkillBeginTimeMs { get; init; }
        /// <summary>attr 101：连段/阶段序号。</summary>
        public int Combo { get; init; }
        /// <summary>attr 108：施放计数。</summary>
        public int CastCount { get; init; }
        /// <summary>attr 30/450/456：当前目标实体 UUID（>>16 即玩家 UID）。</summary>
        public long TargetUuid { get; init; }
        /// <summary>attr 11310：当前生命。</summary>
        public long Hp { get; init; }
        /// <summary>attr 11320：生命上限。</summary>
        public long MaxHp { get; init; }
    }

    /// <summary>
    /// 当前队伍名单快照：来自社交资料推送（服务 0x254c89a3 / method 1）SocialData.team_data(12) 的 team_member_data map(12.8)。
    /// 每次推送都是整队最新名单（含自己，不在队伍时只有自己），整包覆盖；入队/退队/换人随下一次推送自动生效。
    /// </summary>
    public sealed class TeamRosterUpdatedEvent
    {
        /// <summary>自身角色 UID（SocialData 顶层字段 1）。</summary>
        public long SelfUid { get; init; }

        /// <summary>队伍成员（含自己）。</summary>
        public IReadOnlyList<TeamRosterMember> Members { get; init; } = Array.Empty<TeamRosterMember>();
    }

    /// <summary>队伍名单里的一个成员：角色 UID + 角色名（名字可能缺失，由消费方按已有资料补齐）。</summary>
    public sealed class TeamRosterMember
    {
        public long Uid { get; init; }
        public string Name { get; init; } = string.Empty;
    }

    /// <summary>玩家 BuffEffectSync 的原始条目（AddTo 时 BuffId 为 BuffTable 的 BuffID，Remove 时为 0，需按 BuffUuid 关联）。</summary>
    public sealed class PlayerBuffEffectEvent
    {
        public long HostUid { get; init; }
        /// <summary>1=AddTo、2=Remove、3=Replace、4=Timer、5=StackLayer、6=Update（层数/持续时间刷新，非移除）。</summary>
        public int Type { get; init; }
        public int BuffUuid { get; init; }
        public int BuffId { get; init; }
        /// <summary>本次事件是否真正移除了 Buff 实例（仅 Type=2 Remove 为 true）。</summary>
        public bool IsRemoved { get; init; }
        /// <summary>释放者/来源玩家 UID（来自 Buff LogicEffect RawData field7；0 表示抓包事件未携带，消费方用 HostUid 兜底）。</summary>
        public long SourceUid { get; init; }
        public long TriggerTime { get; init; }
        /// <summary>BuffLogicEffectInfo field1：18=AddTo 初始化，19=层数/持续更新（Type=6）；0 表示事件未携带 LogicEffect。</summary>
        public int EffectType { get; init; }
        /// <summary>Type=6（EffectType=19）时 LogicEffect RawData field1 给出的最新绝对层数。</summary>
        public bool HasStackCount { get; init; }
        public int StackCount { get; init; }
        /// <summary>Buff 持续时间（毫秒）；AddTo 取 RawData field11，Type=6 Update 取 RawData field2，0 表示未携带。</summary>
        public int DurationMs { get; init; }
    }

    /// <summary>
    /// 敌方给玩家上的 Debuff 信号：敌方实体（Boss / 召唤体）打向玩家的伤害事件里，owner_id 是 BuffTable 的 BuffID（如 885031 蛮血威压）。
    /// 持续掉血类 Debuff 每秒跳一次伤害、会反复发同一条事件，消费方按心跳 TTL 续期；普通技能伤害的 owner_id 是技能 ID，由消费方用 Buff 表过滤掉。
    /// </summary>
    public sealed class EnemyDebuffAppliedEvent
    {
        /// <summary>被上 Debuff 的玩家 UID（目标实体 UUID &gt;&gt; 16）。</summary>
        public long TargetUid { get; init; }
        /// <summary>被上 Debuff 的玩家实体 UUID。</summary>
        public long TargetUuid { get; init; }
        /// <summary>施加者实体 UUID（Boss / 召唤体，低 16 位不是玩家类型）。</summary>
        public long AttackerUuid { get; init; }
        /// <summary>伤害事件 owner_id，即 BuffTable 的 BuffID（如 885031）。</summary>
        public int BuffId { get; init; }
    }

    /// <summary>
    /// 场景服 Notify method 0x05 传送通知（异次元惩戒进场 / 出场抓包实测）：
    /// payload.f1 → f1 → { f1 场景基础 ID, f2 观测恒为 2, f3 → { f2 → { f1 → { f1/f2/f3 = x/y/z float32, f4 = 朝向 float32(可缺省) }, f2 = 传送特效 ID(观测 3001) }, f3 → { f1 = 传送类型 } }, f5 观测恒为 1 }。
    /// 传送类型：295 = 异次元惩戒进场，298 = 异次元惩戒出场（坐标即传送后的落点）。
    /// </summary>
    public sealed class TeleportNoticeEvent
    {
        /// <summary>传送目标场景基础 ID（异次元惩戒：11 = 游星岛；活动内瞬移不切图）。</summary>
        public int SceneId { get; init; }

        /// <summary>是否解到 x/y/z 落点。</summary>
        public bool HasPosition { get; init; }

        /// <summary>传送后落点坐标（米）。</summary>
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }

        /// <summary>是否带朝向（出场样本不含 f4，进门样本有）。</summary>
        public bool HasRotation { get; init; }
        public float Rotation { get; init; }

        /// <summary>传送特效 ID（抓包样本 3001，语义待定）。</summary>
        public int FxId { get; init; }

        /// <summary>传送类型：295 = 进场，298 = 出场（其它值原样保留）。</summary>
        public int TeleportType { get; init; }
        public bool HasTeleportType { get; init; }
    }

    /// <summary>
    /// 自身实体世界坐标（来自 0x2e SyncToMeDeltaInfo 的 attr 52，单位：米）。
    /// Forward 为 attr 53「朝向前方点」，没有该属性时 HasForward=false。
    /// </summary>
    public readonly record struct SelfWorldPose(
        float X,
        float Y,
        float Z,
        bool HasForward,
        float ForwardX,
        float ForwardY,
        float ForwardZ);

    /// <summary>
    /// 其他玩家实体（0x06 SyncNearEntities 快照 / 0x2d SyncNearDeltaInfo 增量里的 type=10 角色，uuid≠自己）的一次观测。
    /// 0x2d 增量不带 attr 52 时 HasPosition=false，但这条观测本身代表该玩家仍在场景内（用来刷新存活时间）。
    /// </summary>
    public sealed class OtherPlayerObservedEvent
    {
        /// <summary>玩家实体 UUID（&gt;&gt;16 即角色 UID）。</summary>
        public long Uuid { get; init; }

        /// <summary>角色 UID。</summary>
        public long Uid { get; init; }

        /// <summary>本次观测是否带 attr 52 世界坐标。</summary>
        public bool HasPosition { get; init; }

        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
    }

    /// <summary>
    /// 自身实体携带的场景属性增量（场景服 SyncToMeDeltaInfo 的 BaseDelta）：
    /// attr 340=场景名（字符串）、341=场景基础 ID、342=场景实例 UUID、343=分线/频道。
    /// 服务端按增量下发，可能一次只带其中部分字段；Has* 表示本包是否出现该属性。
    /// </summary>
    public readonly record struct SelfSceneInfo(
        string? RawSceneName,
        int SceneBasicId,
        long SceneUuid,
        int Channel,
        bool HasSceneName,
        bool HasSceneBasicId,
        bool HasSceneUuid,
        bool HasChannel);
}