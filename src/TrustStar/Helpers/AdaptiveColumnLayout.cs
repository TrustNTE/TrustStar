using System.Linq;

namespace TrustStar.Helpers
{
    /// <summary>
    /// 排行表格列宽分配：在每列“表头 + 当前单元格文字”最小宽度约束下，按设置权重分配窗口可用宽度；
    /// 内容在最小宽度下仍放不下时返回内容宽度并标记需要横向滚动，避免任何文字被省略号裁掉。
    /// </summary>
    public static class AdaptiveColumnLayout
    {
        public static (double[] Widths, bool NeedsHorizontalScroll) Compute(
            double availableWidth,
            IReadOnlyList<double> requiredWidths,
            IReadOnlyList<double> weights)
        {
            int count = requiredWidths.Count;
            var widths = new double[count];
            if (count == 0) return (widths, false);

            double totalRequired = 0;
            for (int i = 0; i < count; i++)
            {
                double required = double.IsFinite(requiredWidths[i]) ? Math.Max(0, requiredWidths[i]) : 0;
                widths[i] = required;
                totalRequired += required;
            }
            if (!double.IsFinite(availableWidth) || availableWidth <= 0)
                return (widths, totalRequired > 0);

            if (totalRequired > availableWidth + 0.5)
                return (widths, true);

            // 水填式分配：先按权重分，权重分到的宽度低于内容最小宽度的列固定为最小宽度，
            // 剩余宽度再按权重分给其它列，反复直到所有列都不低于内容最小宽度。
            var fixedColumns = new bool[count];
            double remaining = availableWidth;
            while (true)
            {
                double weightSum = 0;
                for (int i = 0; i < count; i++)
                {
                    if (fixedColumns[i]) continue;
                    double weight = i < weights.Count && double.IsFinite(weights[i]) && weights[i] > 0 ? weights[i] : 1.0;
                    weightSum += weight;
                }
                if (weightSum <= 0) break;

                double unit = remaining / weightSum;
                bool clampedAny = false;
                for (int i = 0; i < count; i++)
                {
                    if (fixedColumns[i]) continue;
                    double weight = i < weights.Count && double.IsFinite(weights[i]) && weights[i] > 0 ? weights[i] : 1.0;
                    if (unit * weight + 0.001 < widths[i])
                    {
                        fixedColumns[i] = true;
                        remaining -= widths[i];
                        clampedAny = true;
                    }
                }
                if (!clampedAny)
                {
                    for (int i = 0; i < count; i++)
                    {
                        if (fixedColumns[i]) continue;
                        double weight = i < weights.Count && double.IsFinite(weights[i]) && weights[i] > 0 ? weights[i] : 1.0;
                        widths[i] = Math.Max(widths[i], unit * weight);
                    }
                    break;
                }
            }

            // 极端情况下（剩余宽度为 0 或权重全部无效）兜底：保证总宽度不超过可用宽度且不低于内容宽度
            double sum = 0;
            for (int i = 0; i < count; i++) sum += widths[i];
            if (sum > availableWidth + 0.5)
                return (requiredWidths.Select(r => double.IsFinite(r) ? Math.Max(0, r) : 0).ToArray(), true);

            return (widths, false);
        }
    }
}
