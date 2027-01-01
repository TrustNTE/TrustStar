namespace TrustStar.Models.PlayerState
{
    /// <summary>
    /// 附近实体快照（来源 0x06 SyncNearEntities 出现列表 / 0x2D 附近增量 / 0x2E 自身增量）。
    /// 属性语义：attr 10 = 实体配置 ID（attr_id）、attr 11 = 动作状态（9 = 死亡、27 = 复活中）、
    /// attr 104 = 战斗状态（非 0 = 战斗中）、attr 52 = 世界坐标。
    /// </summary>
    public sealed class NearbyEntitySnapshot
    {
        /// <summary>动作状态：死亡（倒地不可操作）。</summary>
        public const int ActorStateDead = 9;
        /// <summary>动作状态：复活中（仍按阵亡处理）。</summary>
        public const int ActorStateResurrection = 27;
        /// <summary>动作状态：释放技能（按战斗中处理）。</summary>
        public const int ActorStateSkill = 2;

        public long Uuid { get; init; }
        /// <summary>实体类型（uuid 高 8 位；10 = 玩家类角色）。</summary>
        public int EntType { get; init; }
        /// <summary>attr 10 实体配置 ID（怪物 / NPC / 可交互物，例如试炼实体、首领、镜审判怪物 34017~34019）。</summary>
        public int AttrId { get; init; }
        public bool HasPosition { get; init; }
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
        public bool HasActorState { get; init; }
        public int ActorState { get; init; }
        public bool HasCombatState { get; init; }
        public int CombatState { get; init; }

        /// <summary>动作状态为死亡或复活中。</summary>
        public bool IsDead => HasActorState && (ActorState == ActorStateDead || ActorState == ActorStateResurrection);

        /// <summary>战斗中：战斗状态非 0，或正在释放技能。</summary>
        public bool InCombat => (HasCombatState && CombatState != 0)
            || (HasActorState && ActorState == ActorStateSkill);
    }

    /// <summary>自身战斗 / 动作状态（attr 104 战斗状态 + attr 11 动作状态，来自 0x2E BaseDelta 或 0x03 自身实体属性）。</summary>
    public readonly record struct SelfCombatSnapshot(bool HasCombatState, int CombatState, bool HasActorState, int ActorState)
    {
        /// <summary>战斗中：战斗状态非 0，或动作状态为技能 / 死亡 / 复活中。</summary>
        public bool InCombat => (HasCombatState && CombatState != 0)
            || (HasActorState && (ActorState == NearbyEntitySnapshot.ActorStateSkill
                || ActorState == NearbyEntitySnapshot.ActorStateDead
                || ActorState == NearbyEntitySnapshot.ActorStateResurrection));

        /// <summary>阵亡：动作状态为死亡或复活中。</summary>
        public bool IsDead => HasActorState
            && (ActorState == NearbyEntitySnapshot.ActorStateDead
                || ActorState == NearbyEntitySnapshot.ActorStateResurrection);
    }
}
