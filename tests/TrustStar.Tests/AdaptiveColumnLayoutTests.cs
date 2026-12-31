using TrustStar.Helpers;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class AdaptiveColumnLayoutTests
    {
        [Fact]
        public void Compute_KeepsContentWidthsAndFillsAvailableSpace()
        {
            // 模拟截图中一行数据：默认权重 + 1 名玩家「Hakimi」的文本宽度（秒伤文字比 0.55× 星号宽度更宽）
            double[] required = { 48, 102, 54, 77, 61, 63, 79, 79, 79, 124, 75 };
            double[] weights = { 0.45, 1.5, 0.75, 0.82, 1.1, 0.78, 0.85, 0.85, 0.85, 1.35, 0.55 };

            var (widths, needsScroll) = AdaptiveColumnLayout.Compute(980, required, weights);

            Assert.False(needsScroll);
            Assert.Equal(980, widths.Sum(), 3);
            for (int i = 0; i < required.Length; i++)
                Assert.True(widths[i] >= required[i] - 0.01, $"列 {i} 宽度 {widths[i]} 小于内容最小宽度 {required[i]}");
            Assert.True(widths[10] >= 75 - 0.01, "秒伤列不应被压到裁切文字");
        }

        [Fact]
        public void Compute_IncreasingColumnWeightWidensThatColumn()
        {
            double[] required = { 48, 102, 54, 77, 61, 63, 79, 79, 79, 124, 75 };
            double[] defaultWeights = { 0.45, 1.5, 0.75, 0.82, 1.1, 0.78, 0.85, 0.85, 0.85, 1.35, 0.55 };
            double[] widerDpsWeights = { 0.45, 1.5, 0.75, 0.82, 1.1, 0.78, 0.85, 0.85, 0.85, 1.35, 2.0 };

            var (defaultWidths, defaultScroll) = AdaptiveColumnLayout.Compute(980, required, defaultWeights);
            var (widerWidths, widerScroll) = AdaptiveColumnLayout.Compute(980, required, widerDpsWeights);

            Assert.False(defaultScroll);
            Assert.False(widerScroll);
            Assert.True(widerWidths[10] > defaultWidths[10] + 20);
            Assert.Equal(980, widerWidths.Sum(), 3);
            for (int i = 0; i < required.Length; i++)
                Assert.True(widerWidths[i] >= required[i] - 0.01);
        }

        [Fact]
        public void Compute_WhenContentExceedsWindow_ReturnsContentWidthsAndRequestsScroll()
        {
            double[] required = { 48, 102, 54, 77, 61, 63, 79, 79, 79, 124, 75 };
            double[] weights = { 0.45, 1.5, 0.75, 0.82, 1.1, 0.78, 0.85, 0.85, 0.85, 1.35, 0.55 };

            var (widths, needsScroll) = AdaptiveColumnLayout.Compute(400, required, weights);

            Assert.True(needsScroll);
            Assert.Equal(required, widths);
        }

        [Fact]
        public void Compute_ClampsHeavyColumnAndRedistributesRemaining()
        {
            double[] required = { 100, 100 };
            double[] weights = { 3.0, 0.2 };

            var (widths, needsScroll) = AdaptiveColumnLayout.Compute(400, required, weights);

            Assert.False(needsScroll);
            Assert.Equal(100, widths[1], 3);
            Assert.Equal(300, widths[0], 3);
            Assert.Equal(400, widths.Sum(), 3);
        }
    }
}
