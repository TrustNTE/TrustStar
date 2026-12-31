using System.Collections.Generic;

namespace TrustStar.Models
{
    /// <summary>赛季刻痕（SeasonTalent）的一条词条：核心 / 普通 / 精炼。</summary>
    public sealed class SeasonTalentEntryInfo
    {
        public int EntryId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string? IconPath { get; init; }
        /// <summary>词条对应的 BuffID；无独立 Buff 时为 0。</summary>
        public int BuffId { get; init; }
        /// <summary>解包备注（缺文案 / 描述为推断待核）；无备注为空。</summary>
        public string Note { get; init; } = string.Empty;
    }

    /// <summary>赛季刻痕（SeasonTalent）的一个刻痕：核心词条 + 全部词条（含核心、普通、精炼）。</summary>
    public sealed class SeasonTalentInfo
    {
        public int CoreId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string? IconPath { get; init; }
        public string CoreDescription { get; init; } = string.Empty;
        public IReadOnlyList<SeasonTalentEntryInfo> Entries { get; init; } = [];
    }

    /// <summary>赛季刻痕遮罩里一个可观测分支的类型（静态映射，运行状态全部由抓包决定）。</summary>
    public enum SeasonMarkTrackKind
    {
        /// <summary>冷却标记：AddTo/Replace 触发，按表内时长（缺失时用抓包实测）倒计时。</summary>
        Cooldown,
        /// <summary>层数：按抓包 Stacks 显示 x/上限，层数下降 / 超时掉层高亮提示。</summary>
        Stack,
        /// <summary>触发节点：AddTo/Replace 时点亮，带表内持续时间时同时显示倒计时。</summary>
        Trigger,
        /// <summary>持续生效类状态：有抓包实例即显示生效中。</summary>
        Presence,
    }

    /// <summary>赛季刻痕遮罩的一条追踪分支（来自 season_mark_monitors.csv）。</summary>
    public sealed class SeasonMarkTrackInfo
    {
        public int BuffId { get; init; }
        public string Label { get; init; } = string.Empty;
        public SeasonMarkTrackKind Kind { get; init; }
        public int MaxStacks { get; init; }
        public double DurationSeconds { get; init; }
        public int SortOrder { get; init; }
    }

    /// <summary>赛季刻痕遮罩的一个刻痕块（8 个刻痕，关联 season_talents.json 的名称/图标）。</summary>
    public sealed class SeasonMarkMonitorInfo
    {
        public int CoreId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string? IconPath { get; init; }
        public IReadOnlyList<SeasonMarkTrackInfo> Tracks { get; init; } = [];
    }
}
