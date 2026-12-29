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
        public int HitCount { get; set; }
        public int CritCount { get; set; }
        public long MaxHit { get; set; }
        public double CritRate => HitCount > 0 ? (double)CritCount / HitCount * 100.0 : 0;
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

        public double RealTimeDps { get; set; }
        public double MaxRealTimeDps { get; set; }
        public double TotalDps { get; set; }
        public double RealTimeHps { get; set; }
        public double MaxRealTimeHps { get; set; }
        public double TotalHps { get; set; }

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
        public long TotalHealing { get; set; }

        public long TotalTakenDamage { get; set; }
        public double RealTimeTakenDps { get; set; }
        public double MaxRealTimeTakenDps { get; set; }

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
        public long TeamTotalHealing { get; init; }
        public long TeamTotalTakenDamage { get; init; }
        public double TeamRealtimeDps { get; init; }
        public double TeamRealtimeHps { get; init; }
        public double TeamRealtimeTakenDps { get; init; }
        public double TeamMaxRealtimeDps { get; init; }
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