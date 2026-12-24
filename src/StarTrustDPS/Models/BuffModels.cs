namespace StarTrustDPS.Models
{
    /// <summary>BuffTable 的一条完整元数据；Name 已按「显示名 → 设计名 → 既有映射」兜底。</summary>
    public sealed class BuffInfoData
    {
        public int BuffId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string DesignName { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string Tags { get; init; } = string.Empty;
        public string Icon { get; init; } = string.Empty;
        public string DurationText { get; init; } = string.Empty;
        public string CooldownText { get; init; } = string.Empty;

        /// <summary>是否属于「Buff 监控」重点清单（意志/限制类）。</summary>
        public bool IsWatch { get; init; }
        public string WatchCategory { get; init; } = string.Empty;
        public string WatchOwner { get; init; } = string.Empty;
        public string WatchNote { get; init; } = string.Empty;
    }

    /// <summary>抓包中某个玩家当前生效的一条 Buff（BuffEffectSync → AddTo/Remove）。</summary>
    public sealed class ActiveBuffData
    {
        public string Uid { get; init; } = string.Empty;
        public string PlayerName { get; init; } = string.Empty;
        public int ProfessionId { get; init; }
        public string? ProfessionName { get; init; }
        public string? SchoolName { get; init; }
        public int BuffId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string Tags { get; init; } = string.Empty;
        public bool IsWatch { get; init; }
        public string WatchCategory { get; init; } = string.Empty;
        public string WatchOwner { get; init; } = string.Empty;
        public int Stacks { get; init; }
        public double ElapsedSeconds { get; init; }
    }

    /// <summary>最近的 Buff 添加/移除/层数变动事件。</summary>
    public sealed class BuffEventData
    {
        public DateTime Time { get; init; }
        public string Uid { get; init; } = string.Empty;
        public string PlayerName { get; init; } = string.Empty;
        public int BuffId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Action { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public bool IsWatch { get; init; }
        public string WatchCategory { get; init; } = string.Empty;
        public int Stacks { get; init; }
        public double DurationSeconds { get; init; }
    }
}