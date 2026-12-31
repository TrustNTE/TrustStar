namespace TrustStar.Models.BattleMonitor
{
    /// <summary>
    /// 战斗监控台 · 遮罩模式的一条意志 Buff 规则（静态表 Assets\Data\BattleMonitor\will_buffs.csv）。
    /// 只提供 BuffID → 意志名 / 角色 / 表内持续时间 / 危险标记等静态映射；
    /// 「当前是否生效、挂在谁身上、已持续多久」全部来自实时抓包（ActiveBuffData），不在这里写死。
    /// </summary>
    public sealed class WillBuffRule
    {
        public int BuffId { get; init; }
        /// <summary>意志技能 ID（wills.json / 图标映射的 key）；共享内置 CD 等无法区分具体意志时为 0。</summary>
        public int WillId { get; init; }
        public string WillName { get; init; } = string.Empty;
        public string SkillName { get; init; } = string.Empty;
        public string BuffName { get; init; } = string.Empty;
        /// <summary>队友增益 / 自身增益 / 内置CD / 危险 / 限制。</summary>
        public string Role { get; init; } = string.Empty;
        /// <summary>解包表 DestroyParam 的持续时间（秒）；0 表示表未给时长，只显示抓包已持续时长。</summary>
        public double DurationSeconds { get; init; }
        public bool AllyBenefit { get; init; }
        public bool IsDanger { get; init; }
        public string AlertText { get; init; } = string.Empty;
        public string Note { get; init; } = string.Empty;

        public bool IsCooldownGate => string.Equals(Role, "内置CD", StringComparison.Ordinal);
        public bool HasDuration => DurationSeconds > 0.05;
        public string DisplayName => !string.IsNullOrWhiteSpace(WillName) ? WillName : BuffName;
    }
}
