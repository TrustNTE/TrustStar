namespace TrustStar.Models.BattleMonitor
{
    /// <summary>人物属性遮罩的一行（名称 + 已格式化抓包值）。</summary>
    public sealed class BattleAttributeLine
    {
        /// <summary>FightAttrTable 的属性 ID，用于查静态图标/颜色映射；0 时按名称兜底。</summary>
        public int AttrId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Value { get; init; } = string.Empty;
    }

    /// <summary>增幅意志遮罩的一行（纯数据，由实时抓包快照计算）。</summary>
    public sealed class WillBuffOverlayRowData
    {
        public string Key { get; init; } = string.Empty;
        public string PlayerUid { get; init; } = string.Empty;
        public string PlayerName { get; init; } = string.Empty;
        public string IconPath { get; init; } = string.Empty;
        public int WillId { get; init; }
        public int? Tier { get; init; }
        public string Title { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
        public string BuffName { get; init; } = string.Empty;
        public string Role { get; init; } = string.Empty;
        public bool IsCooldownGate { get; init; }
        public bool IsDanger { get; init; }
        public bool HasDuration { get; init; }
        public double RemainingSeconds { get; init; }
        public double ElapsedSeconds { get; init; }
        public double Progress { get; init; }
        public string AlertText { get; init; } = string.Empty;
    }

    /// <summary>队友意志监控里的一名队友及其当前生效的队友增益/危险意志标签。</summary>
    public sealed class AllyWillOverlayRowData
    {
        public string Key { get; init; } = string.Empty;
        public string PlayerName { get; init; } = string.Empty;
        public string ProfessionText { get; init; } = string.Empty;
        public IReadOnlyList<AllyWillTagData> Tags { get; init; } = Array.Empty<AllyWillTagData>();
        public bool IsDanger { get; init; }
        public string DangerText { get; init; } = string.Empty;
        public string Signature { get; init; } = string.Empty;
    }

    public sealed class AllyWillTagData
    {
        public string Text { get; init; } = string.Empty;
        public bool IsDanger { get; init; }
        public bool IsCooldownGate { get; init; }
    }

    /// <summary>冷却监控遮罩的一行（纯数据，来自实时抓包 ActiveBuff + 抓包学到的实际时长）。</summary>
    public sealed class CooldownOverlayRowData
    {
        public string Key { get; init; } = string.Empty;
        public int BuffId { get; init; }
        public CooldownBuffCategory Category { get; init; }
        public string Title { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
        /// <summary>是否已从抓包观察到过完整 AddTo→Remove 周期；没有时只显示已持续时长。</summary>
        public bool HasCountdown { get; init; }
        public double RemainingSeconds { get; init; }
        public double ElapsedSeconds { get; init; }
        /// <summary>剩余时间占抓包实测时长的比例（0~1）。</summary>
        public double Progress { get; init; }
    }

    /// <summary>0~5 阶的显示与语音文案（阶数只来自抓包；未知时绝不猜测）。</summary>
    public static class WillTierFormatter
    {
        private static readonly string[] ChineseDigits = ["零", "一", "二", "三", "四", "五"];

        public static int? Normalize(int? tier)
        {
            if (!tier.HasValue) return null;
            int value = tier.Value;
            if (value < 0 || value > 5) return null;
            return value;
        }

        /// <summary>已知 0~5 阶时返回「N阶」；抓包未下发阶数时返回空字符串（界面隐藏徽章，不显示问号也不猜）。</summary>
        public static string DisplayBadge(int? tier)
        {
            int? value = Normalize(tier);
            return value.HasValue ? $"{value.Value}阶" : string.Empty;
        }

        /// <summary>语音播报用：五阶 / 三阶 / 零阶；未知返回空字符串。</summary>
        public static string ChineseTier(int? tier)
        {
            int? value = Normalize(tier);
            return value.HasValue ? $"{ChineseDigits[value.Value]}阶" : string.Empty;
        }
    }
}
