namespace TrustStar.Models
{
    public sealed class SchoolTalentInfo
    {
        public int TalentId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string Effect { get; init; } = string.Empty;
        public string TargetName { get; init; } = string.Empty;
        public string? IconPath { get; init; }
    }

    public readonly record struct DpsTimelinePoint(double Second, long RealTimeDps, long TotalDamage);

    public sealed class SkillStatData
    {
        public int SkillId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public long Damage { get; set; }
        public long Healing { get; set; }
        /// <summary>对队友（目标不是自己）的治疗量。</summary>
        public long TeamHealing { get; set; }
        /// <summary>对自身（目标是自己）的治疗量。</summary>
        public long SelfHealing { get; set; }
        public int DamageHitCount { get; set; }
        public int DamageCritCount { get; set; }
        public long DamageMaxHit { get; set; }
        public int HealingHitCount { get; set; }
        public int HealingCritCount { get; set; }
        public long HealingMaxHit { get; set; }
    }

    /// <summary>玩家受到伤害的技能来源聚合（原始承伤与 hpLessen 实际掉血分开统计）。</summary>
    public sealed class TakenSkillStatData
    {
        public int SkillId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public long RawDamage { get; init; }
        public long EffectiveDamage { get; init; }
        public int HitCount { get; init; }
        public long MaxRawHit { get; init; }
        public long MaxEffectiveHit { get; init; }
    }

    /// <summary>单次阵亡记录：致命一击与阵亡前这条命受到的最大单次伤害，用于阵亡页与详细窗口。</summary>
    public sealed class DeathRecordData
    {
        public int Index { get; init; }
        /// <summary>相对战斗开始的秒数（无伤害计时时为 0）。</summary>
        public int CombatSecond { get; init; }
        public int CauseSkillId { get; init; }
        public string CauseName { get; init; } = string.Empty;
        /// <summary>最后一击的原始伤害（协议 Value）。</summary>
        public long FatalDamage { get; init; }
        /// <summary>最后一击造成的实际掉血（协议 hpLessen）。</summary>
        public long FatalHpLoss { get; init; }
        /// <summary>本条命阵亡前受到的最大单次原始伤害。</summary>
        public long MaxHitBeforeDeath { get; init; }
        /// <summary>本条命阵亡前受到的最大单次实际掉血。</summary>
        public long MaxHpLossBeforeDeath { get; init; }
        public bool IsCrit { get; init; }
    }

    public sealed class PlayerStatData
    {
        public string Uid { get; init; } = string.Empty;
        public string Name { get; set; } = "未知玩家";
        public string? ProfessionName { get; set; }
        public int ProfessionId { get; set; }
        /// <summary>流派名：自己来自 SyncContainerData 的 talent_stage_cfg_id；队友来自 Buff→流派 推断。</summary>
        public string? SchoolName { get; set; }
        public int SchoolId { get; set; }
        public bool SchoolInferred { get; set; }
        /// <summary>巡游强度：SocialData.user_attr_data.seasonStrength（属性 11440 / seasonStrength）。</summary>
        public int SeasonStrength { get; set; }
        /// <summary>能力评分：SocialData.user_attr_data.fightPoint（属性 10030 / fightPoint）。</summary>
        public int FightPoint { get; set; }
        /// <summary>角色等级：SocialData.basic_data.level（字段 6）。</summary>
        public int RoleLevel { get; set; }
        /// <summary>赛季等级：SocialData.basic_data.season_level（字段 19），游戏内显示为 角色等级(+赛季等级)。</summary>
        public int SeasonLevel { get; set; }
        public bool IsCurrentPlayer { get; set; }
        public string? AvatarPath { get; set; }
        /// <summary>玩家携带/本局已观测到的意志技能 ID（最多 2 个）：自己来自 0x15 槽位 7/8，队友来自意志技能释放记录。</summary>
        public IReadOnlyList<int> WillSkillIds { get; set; } = Array.Empty<int>();

        public double RealTimeDps { get; set; }
        public double MaxRealTimeDps { get; set; }
        public double TotalDps { get; set; }
        public double RealTimeHps { get; set; }
        public double MaxRealTimeHps { get; set; }
        public double TotalHps { get; set; }
        /// <summary>对队友治疗的实时 HPS（不含自身治疗）。</summary>
        public double RealTimeTeamHps { get; set; }
        public double TotalTeamHps { get; set; }

        public long DamageNormal { get; set; }
        public long DamageCritical { get; set; }
        public long DamageLucky { get; set; }
        public long DamageCritLucky { get; set; }
        public long DamageHpLessen { get; set; }
        public long TotalDamage { get; set; }

        public int CountNormal { get; set; }
        public int CountCritical { get; set; }
        public int CountLucky { get; set; }
        public int TotalHitCount { get; set; }

        public long HealingNormal { get; set; }
        public long HealingCritical { get; set; }
        public long HealingLucky { get; set; }
        public long HealingCritLucky { get; set; }
        /// <summary>全部治疗量（含自身治疗）。</summary>
        public long TotalHealing { get; set; }
        /// <summary>对队友（目标不是自己）的治疗量；治疗榜与团队治疗按此口径。</summary>
        public long TeamHealing { get; set; }
        /// <summary>对自身治疗量。</summary>
        public long SelfHealing { get; set; }

        /// <summary>对玩家的原始承伤合计（不含自身技能造成的自伤）。</summary>
        public long TotalTakenDamage { get; set; }
        /// <summary>对玩家承伤的实际掉血合计（hpLessen，不含自伤）。</summary>
        public long EffectiveTakenDamage { get; set; }
        /// <summary>自身技能造成的自伤合计（不计入承伤排行）。</summary>
        public long SelfDamage { get; set; }
        public double RealTimeTakenDps { get; set; }
        public double MaxRealTimeTakenDps { get; set; }
        /// <summary>阵亡次数（按致死事件 IsDead 去重累计）。</summary>
        public int DeathCount { get; set; }
        /// <summary>各次阵亡中，“阵亡前受到最大单次伤害”的最高原始值。</summary>
        public long MaxHitBeforeDeath { get; set; }
        /// <summary>各次阵亡中，“阵亡前受到最大单次伤害”的最高实际掉血。</summary>
        public long MaxHpLossBeforeDeath { get; set; }
        public IReadOnlyList<DeathRecordData> Deaths { get; set; } = Array.Empty<DeathRecordData>();
        public IReadOnlyList<TakenSkillStatData> TakenSkills { get; set; } = Array.Empty<TakenSkillStatData>();

        public double DamageSharePercent { get; set; }
        public double HealingSharePercent { get; set; }
        public double TakenSharePercent { get; set; }
        public int Rank { get; set; }
        public IReadOnlyList<SkillStatData> Skills { get; set; } = Array.Empty<SkillStatData>();
        /// <summary>每秒采样：实时秒伤 + 累计伤害，用于玩家详细窗口的时间曲线图。</summary>
        public IReadOnlyList<DpsTimelinePoint> Timeline { get; set; } = Array.Empty<DpsTimelinePoint>();
    }

    public sealed class SchoolStageInfo
    {
        public int SchoolId { get; init; }
        public string Name { get; init; } = string.Empty;
        public bool IsFirstStage { get; init; }
    }

    public sealed class DummyTimerSnapshot
    {
        public bool IsRunning { get; init; }
        public bool IsCompleted { get; init; }
        public int DurationSeconds { get; init; }
        public double ElapsedSeconds { get; init; }
        public double RemainingSeconds { get; init; }
        public long FrozenTotalDamage { get; init; }
        public double FrozenTotalDps { get; init; }
    }

    public sealed class DpsSnapshot
    {
        public DateTime Timestamp { get; init; }
        /// <summary>战斗统计纪元：每次“清空/刷新”递增，用于丢弃刷新前生成、刷新后才送达的旧快照。</summary>
        public long CombatEpoch { get; init; }
        public bool IsCapturing { get; init; }
        public long TeamTotalDamage { get; init; }
        /// <summary>团队对队友治疗合计（不含自身治疗）。</summary>
        public long TeamTotalHealing { get; init; }
        /// <summary>团队原始承伤合计（不含自身技能自伤）。</summary>
        public long TeamTotalTakenDamage { get; init; }
        public double TeamRealtimeDps { get; init; }
        public double TeamRealtimeHps { get; init; }
        public double TeamRealtimeTakenDps { get; init; }
        public double TeamMaxRealtimeDps { get; init; }
        public int TeamTotalDeaths { get; init; }
        public long TeamMaxHitBeforeDeath { get; init; }
        public string? CurrentPlayerUid { get; init; }
        public int CombatDurationSeconds { get; init; }
        public IReadOnlyList<PlayerStatData> Players { get; init; } = Array.Empty<PlayerStatData>();
        /// <summary>Buff 监控：当前生效的玩家 Buff。</summary>
        public IReadOnlyList<ActiveBuffData> ActiveBuffs { get; init; } = Array.Empty<ActiveBuffData>();
        /// <summary>Buff 监控：最近 80 条添加/移除/层数变动事件（新到旧）。</summary>
        public IReadOnlyList<BuffEventData> BuffEvents { get; init; } = Array.Empty<BuffEventData>();
        public DummyTimerSnapshot DummyTimer { get; init; } = new() { DurationSeconds = 180 };
    }
}