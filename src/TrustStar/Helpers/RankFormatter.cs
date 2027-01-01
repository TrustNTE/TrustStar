using System.Globalization;

namespace TrustStar.Helpers
{
    /// <summary>伤害排名的奖牌前缀与数字格式化。</summary>
    public static class RankFormatter
    {
        public const string GoldMedal = "🥇";
        public const string SilverMedal = "🥈";
        public const string BronzeMedal = "🥉";

        /// <summary>第 1 名 🥇、第 2 名 🥈、第 3 名 🥉，其余无前缀。</summary>
        public static string MedalFor(int rank) => rank switch
        {
            1 => GoldMedal,
            2 => SilverMedal,
            3 => BronzeMedal,
            _ => string.Empty
        };

        /// <summary>给玩家名字拼上排名奖牌前缀（仅前三名）。</summary>
        public static string FormatRankedName(int rank, string name)
        {
            string medal = MedalFor(rank);
            string safeName = string.IsNullOrWhiteSpace(name) ? "未知玩家" : name;
            return medal.Length == 0 ? safeName : medal + " " + safeName;
        }

        public static string FormatNumber(long value)
        {
            if (value >= 100_000_000L) return (value / 100_000_000.0).ToString("0.00", CultureInfo.InvariantCulture) + "亿";
            if (value >= 10_000L) return (value / 10_000.0).ToString("0.00", CultureInfo.InvariantCulture) + "万";
            return value.ToString("N0", CultureInfo.InvariantCulture);
        }

        public static string FormatNumber(double value) => FormatNumber((long)Math.Round(value));

        /// <summary>紧凑格式：25m / 100K，适合窄列右对齐展示。</summary>
        public static string FormatCompact(long value)
        {
            if (value >= 1_000_000_000L) return (value / 1_000_000_000.0).ToString("0.##", CultureInfo.InvariantCulture) + "b";
            if (value >= 1_000_000L) return (value / 1_000_000.0).ToString("0.##", CultureInfo.InvariantCulture) + "m";
            if (value >= 1_000L) return (value / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            return value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>伤害排行总数值：紧凑模式显示 M/K（如 1.44M），中文模式显示 万/亿。</summary>
        public static string FormatMetricTotal(long value, bool useChineseUnits)
            => useChineseUnits ? FormatNumber(value) : FormatCompactUpper(value);

        /// <summary>伤害排行 / 时间曲线的每秒数值：紧凑模式显示 K/S、m/S，中文模式显示 万/秒、亿/秒。</summary>
        public static string FormatRate(double value, bool useChineseUnits)
            => useChineseUnits ? FormatNumber(value) + "/秒" : FormatCompactPlain(value) + "/S";

        /// <summary>时间曲线纵轴刻度：紧凑模式保留 k/m，中文模式显示 万/亿。</summary>
        public static string FormatAxisValue(double value, bool useChineseUnits)
            => useChineseUnits ? FormatNumber(value) : FormatCompact((long)Math.Round(value));

        /// <summary>伤害排行弹窗：M/K 紧凑格式（如 1.44M）。</summary>
        public static string FormatCompactUpper(long value) => FormatCompact(value).ToUpperInvariant();

        /// <summary>实时速率紧凑值（不带 /S 后缀，供排行与历史列拼接使用）。</summary>
        public static string FormatCompactPlain(double value) => FormatCompact((long)Math.Round(value));

        public static string FormatDuration(TimeSpan time)
        {
            if (time.TotalHours >= 1) return $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
            return $"{time.Minutes:00}:{time.Seconds:00}";
        }

        /// <summary>赛季等级显示格式：与游戏内一致显示为 60(+10)；缺少赛季等级时只显示角色等级，缺失时显示 —。</summary>
        public static string FormatSeasonLevel(int roleLevel, int seasonLevel)
        {
            if (roleLevel <= 0) return seasonLevel > 0 ? $"(+{seasonLevel})" : "—";
            return seasonLevel > 0
                ? $"{roleLevel.ToString(CultureInfo.InvariantCulture)}(+{seasonLevel.ToString(CultureInfo.InvariantCulture)})"
                : roleLevel.ToString(CultureInfo.InvariantCulture);
        }
    }
}