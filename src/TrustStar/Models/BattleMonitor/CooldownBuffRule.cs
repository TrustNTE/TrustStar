using System;

namespace TrustStar.Models.BattleMonitor
{
    /// <summary>战斗监控台 · 冷却监控分类（静态映射来自 cooldown_rules.csv）。</summary>
    public enum CooldownBuffCategory
    {
        /// <summary>技能冷却标记 Buff。</summary>
        Skill = 0,
        /// <summary>天赋冷却标记 Buff。</summary>
        Talent = 1,
        /// <summary>赛季天赋冷却标记 Buff。</summary>
        Season = 2,
    }

    /// <summary>
    /// 冷却监控规则：只提供 BuffID → 分类 / 名称 / 来源天赋或刻痕 的静态映射；
    /// 是否触发、何时移除、实际持续多久、当前是否冷却中 全部来自实时抓包，不在这里写死。
    /// </summary>
    public sealed class CooldownBuffRule
    {
        public int BuffId { get; init; }
        public CooldownBuffCategory Category { get; init; }
        public string Name { get; init; } = string.Empty;
        /// <summary>所属天赋名 / 赛季刻痕名；技能冷却标记为空。</summary>
        public string SourceName { get; init; } = string.Empty;
        public string RawDesignName { get; init; } = string.Empty;

        public string DisplayName => !string.IsNullOrWhiteSpace(Name)
            ? Name
            : (!string.IsNullOrWhiteSpace(SourceName) ? SourceName : "未知冷却");

        public string CategoryText => Category switch
        {
            CooldownBuffCategory.Skill => "技能CD",
            CooldownBuffCategory.Talent => "天赋CD",
            CooldownBuffCategory.Season => "赛季天赋CD",
            _ => "冷却",
        };

        /// <summary>遮罩副标题：只显示可读来源或冷却类型，不暴露抓包映射用的 BuffID。</summary>
        public string DetailText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(SourceName)) return $"来源：{SourceName}";
                if (!string.IsNullOrWhiteSpace(RawDesignName)
                    && !string.Equals(RawDesignName, Name, StringComparison.Ordinal))
                    return RawDesignName;
                return $"{CategoryText}标记";
            }
        }
    }
}
