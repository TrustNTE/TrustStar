using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.ViewModels;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class DamageNumberFormatTests
    {
        [Fact]
        public void AppConfig_UseChineseDamageUnits_DefaultsToFalse()
        {
            Assert.False(new AppConfig().UseChineseDamageUnits);
        }

        [Fact]
        public void PlayerRow_MetricTexts_RespectChineseDamageUnitSetting()
        {
            var row = new PlayerDpsRowViewModel();
            var player = new PlayerStatData
            {
                Uid = "101",
                Name = "测试玩家",
                TotalDamage = 123_456,
                RealTimeDps = 12_345
            };

            row.Update(player, 1, null, RankingMetric.Dps, 123_456, useChineseDamageUnits: true);
            Assert.Equal("12.35万", row.MetricTotalCompactText);
            Assert.Equal("1.23万/秒", row.MetricRateCompactText);

            row.Update(player, 1, null, RankingMetric.Dps, 123_456, useChineseDamageUnits: false);
            Assert.Equal("123.5K", row.MetricTotalCompactText);
            Assert.Equal("12.3K/S", row.MetricRateCompactText);
        }
        [Theory]
        [InlineData(0, "0")]
        [InlineData(999, "999")]
        [InlineData(1_000, "1K")]
        [InlineData(7_720, "7.7K")]
        [InlineData(1_440_000, "1.44M")]
        [InlineData(1_500_000_000, "1.5B")]
        public void FormatMetricTotal_CompactPreservesMetricUnits(long value, string expected)
        {
            Assert.Equal(expected, RankFormatter.FormatMetricTotal(value, useChineseUnits: false));
        }

        [Theory]
        [InlineData(0, "0")]
        [InlineData(9_999, "9,999")]
        [InlineData(10_000, "1.00万")]
        [InlineData(1_234_567, "123.46万")]
        [InlineData(144_000_000, "1.44亿")]
        public void FormatMetricTotal_ChineseUsesWanAndYi(long value, string expected)
        {
            Assert.Equal(expected, RankFormatter.FormatMetricTotal(value, useChineseUnits: true));
        }

        [Theory]
        [InlineData(0, "0/S")]
        [InlineData(999, "999/S")]
        [InlineData(7_720, "7.7K/S")]
        [InlineData(1_440_000, "1.44m/S")]
        public void FormatRate_CompactPreservesMetricFormat(double value, string expected)
        {
            Assert.Equal(expected, RankFormatter.FormatRate(value, useChineseUnits: false));
        }

        [Theory]
        [InlineData(0, "0/秒")]
        [InlineData(9_999, "9,999/秒")]
        [InlineData(10_000, "1.00万/秒")]
        [InlineData(1_234_567, "123.46万/秒")]
        [InlineData(144_000_000, "1.44亿/秒")]
        public void FormatRate_ChineseUsesWanYiAndSecondSuffix(double value, string expected)
        {
            Assert.Equal(expected, RankFormatter.FormatRate(value, useChineseUnits: true));
        }

        [Theory]
        [InlineData(0, false, "0")]
        [InlineData(1_500, false, "1.5K")]
        [InlineData(1_500, true, "1,500")]
        [InlineData(25_000, true, "2.50万")]
        [InlineData(250_000_000, true, "2.50亿")]
        public void FormatAxisValue_SelectsUnitStyle(double value, bool useChineseUnits, string expected)
        {
            Assert.Equal(expected, RankFormatter.FormatAxisValue(value, useChineseUnits));
        }
    }
}
