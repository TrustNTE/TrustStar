using System.Windows.Media;

namespace StarTrustDPS.Helpers
{
    /// <summary>
    /// 玩家列表每行的强调色条：按排名循环取色，保证相邻玩家颜色不同、暗色主题下清晰可辨。
    /// 排行弹窗另外使用更深一档的进度条配色，保证白色文字压在彩色条上仍然清晰。
    /// </summary>
    public static class RowAccentPalette
    {
        private static readonly SolidColorBrush[] Brushes = CreateBrushes();
        private static readonly SolidColorBrush[] BarBrushes = CreateBarBrushes();
        private static readonly SolidColorBrush Fallback = CreateBrush("#E85D75");
        private static readonly SolidColorBrush FallbackBar = CreateBrush("#3F6FE5");
        private static readonly SolidColorBrush RowBase = CreateBrush("#E61B1B29");

        public static SolidColorBrush Get(int rank)
        {
            int index = rank > 0 ? (rank - 1) % Brushes.Length : 0;
            return Brushes[index];
        }

        /// <summary>排行弹窗进度条的填充色：比列表色条更深、饱和度更高，白字对比度更好。</summary>
        public static SolidColorBrush GetBarBrush(int rank)
        {
            if (rank <= 0) return FallbackBar;
            int index = (rank - 1) % BarBrushes.Length;
            return BarBrushes[index];
        }

        /// <summary>排行弹窗每行的深色底板，彩色进度条叠在底板上表示伤害占比。</summary>
        public static Brush GetRowBackground(int rank) => RowBase;

        public static SolidColorBrush Default => Fallback;

        private static SolidColorBrush[] CreateBrushes()
        {
            string[] colors =
            {
                "#E85D75", // 玫红
                "#F2994A", // 橙
                "#F2C94C", // 琥珀
                "#6FCF97", // 薄荷绿
                "#4DD0C8", // 青
                "#56CCF2", // 天蓝
                "#6C8CFF", // 靛蓝
                "#BB86FC", // 紫
                "#F178B6", // 粉
                "#FFB86B", // 蜜桃
                "#9BE564", // 黄绿
                "#5C7CFA", // 宝蓝
            };

            var result = new SolidColorBrush[colors.Length];
            for (int i = 0; i < colors.Length; i++)
                result[i] = CreateBrush(colors[i]);
            return result;
        }

        private static SolidColorBrush[] CreateBarBrushes()
        {
            string[] colors =
            {
                "#3F6FE5", // 蓝（第 1 名满条，贴近参考项目）
                "#A9861A", // 金
                "#6B46D9", // 紫
                "#1E8C7F", // 青绿
                "#C04767", // 玫红
                "#2B7FB8", // 天蓝
                "#5B5BD6", // 靛蓝
                "#8A56C9", // 紫罗兰
                "#C25B92", // 粉
                "#B86A24", // 橙
                "#5C8A2E", // 橄榄绿
                "#3D5FC4", // 宝蓝
            };

            var result = new SolidColorBrush[colors.Length];
            for (int i = 0; i < colors.Length; i++)
                result[i] = CreateBrush(colors[i]);
            return result;
        }

        private static SolidColorBrush CreateBrush(string hex)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            brush.Freeze();
            return brush;
        }
    }
}