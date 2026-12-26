using System.Globalization;

namespace StarTrustDPS.Helpers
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

        /// <summary>紧凑格式：25m / 100K（居右对齐时更接近参考图样式）。</summary>
        public static string FormatCompact(long value)
        {
            if (value >= 1_000_000_000L) return (value / 1_000_000_000.0).ToString("0.##", CultureInfo.InvariantCulture) + "b";
            if (value >= 1_000_000L) return (value / 1_000_000.0).ToString("0.##", CultureInfo.InvariantCulture) + "m";
            if (value >= 1_000L) return (value / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K";
            return value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>伤害排行弹窗：M/K 紧凑格式（匹配参考项目 1.44M 风格）。</summary>
        public static string FormatCompactUpper(long value) => FormatCompact(value).ToUpperInvariant();

        /// <summary>实时 DPS 紧凑值（不带 /S，排行弹窗用 [7.72K] 样式）。</summary>
        public static string FormatCompactPlain(double value) => FormatCompact((long)Math.Round(value));

        public static string FormatCompactDps(double value)
        {
            long v = (long)Math.Round(value);
            if (v >= 1_000_000_000L) return (v / 1_000_000_000.0).ToString("0.##", CultureInfo.InvariantCulture) + "B/S";
            if (v >= 1_000_000L) return (v / 1_000_000.0).ToString("0.##", CultureInfo.InvariantCulture) + "M/S";
            if (v >= 1_000L) return (v / 1_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K/S";
            return v.ToString(CultureInfo.InvariantCulture) + "/S";
        }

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