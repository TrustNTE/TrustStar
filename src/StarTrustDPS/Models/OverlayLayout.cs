namespace StarTrustDPS.Models
{
    /// <summary>遮罩卡片在游戏窗口客户区内的停靠位置（7 个锚点）。</summary>
    public enum OverlayAnchor
    {
        TopLeft = 0,
        TopCenter = 1,
        TopRight = 2,
        Center = 3,
        BottomLeft = 4,
        BottomCenter = 5,
        BottomRight = 6
    }

    /// <summary>
    /// 遮罩布局计算（纯函数，DIP 坐标；OverlayHostWindow 与页面提示共用同一套规则）。
    /// 遮罩窗口只覆盖题目卡片区域，不再覆盖整个游戏客户区；位置相对游戏客户区计算。
    /// </summary>
    public static class OverlayLayout
    {
        /// <summary>问答卡片默认宽度（DIP）；游戏窗口较窄时自动收缩。</summary>
        public const double DefaultPanelWidthDip = 880;

        /// <summary>卡片相对游戏客户区边缘的安全间距（DIP）。</summary>
        public const double EdgeMarginDip = 28;

        public const double MinPanelWidthDip = 240;
        public const double MinPanelHeightDip = 160;

        public static IReadOnlyList<OverlayAnchor> AllAnchors { get; } = new[]
        {
            OverlayAnchor.TopLeft,
            OverlayAnchor.TopCenter,
            OverlayAnchor.TopRight,
            OverlayAnchor.Center,
            OverlayAnchor.BottomLeft,
            OverlayAnchor.BottomCenter,
            OverlayAnchor.BottomRight
        };

        public static string Label(OverlayAnchor anchor) => anchor switch
        {
            OverlayAnchor.TopLeft => "左上",
            OverlayAnchor.TopCenter => "中上",
            OverlayAnchor.TopRight => "右上",
            OverlayAnchor.Center => "正中",
            OverlayAnchor.BottomLeft => "左下",
            OverlayAnchor.BottomCenter => "中下",
            OverlayAnchor.BottomRight => "右下",
            _ => "正中"
        };

        /// <summary>从配置字符串解析（英文枚举名或中文标签均可），非法值回到 Center（正中）。</summary>
        public static OverlayAnchor ParseOrDefault(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return OverlayAnchor.Center;
            string text = value.Trim();
            if (Enum.TryParse<OverlayAnchor>(text, true, out var anchor) && Enum.IsDefined(anchor))
                return anchor;
            return text switch
            {
                "左上" => OverlayAnchor.TopLeft,
                "中上" => OverlayAnchor.TopCenter,
                "右上" => OverlayAnchor.TopRight,
                "正中" => OverlayAnchor.Center,
                "居中" => OverlayAnchor.Center,
                "左下" => OverlayAnchor.BottomLeft,
                "中下" => OverlayAnchor.BottomCenter,
                "右下" => OverlayAnchor.BottomRight,
                _ => OverlayAnchor.Center
            };
        }

        /// <summary>按游戏客户区宽度（DIP）计算卡片宽度：默认 880 DIP，窗口较窄时收缩到客户区减去两侧安全间距。</summary>
        public static double ComputePanelWidthDip(double clientWidthDip)
        {
            double max = Math.Max(MinPanelWidthDip, clientWidthDip - EdgeMarginDip * 2);
            return Math.Max(1, Math.Min(DefaultPanelWidthDip, max));
        }

        public static double ComputeMaxPanelHeightDip(double clientHeightDip)
        {
            return Math.Max(MinPanelHeightDip, clientHeightDip - EdgeMarginDip * 2);
        }

        /// <summary>计算卡片在游戏客户区内的左上角 DIP 坐标（相对客户区左上角），结果会被夹紧在客户区内。</summary>
        public static (double X, double Y) ComputePositionDip(
            OverlayAnchor anchor,
            double clientWidthDip,
            double clientHeightDip,
            double panelWidthDip,
            double panelHeightDip)
        {
            double x = anchor switch
            {
                OverlayAnchor.TopLeft or OverlayAnchor.BottomLeft => EdgeMarginDip,
                OverlayAnchor.TopRight or OverlayAnchor.BottomRight => clientWidthDip - panelWidthDip - EdgeMarginDip,
                _ => (clientWidthDip - panelWidthDip) / 2.0
            };
            double y = anchor switch
            {
                OverlayAnchor.TopLeft or OverlayAnchor.TopCenter or OverlayAnchor.TopRight => EdgeMarginDip,
                OverlayAnchor.BottomLeft or OverlayAnchor.BottomCenter or OverlayAnchor.BottomRight => clientHeightDip - panelHeightDip - EdgeMarginDip,
                _ => (clientHeightDip - panelHeightDip) / 2.0
            };

            double maxX = Math.Max(0, clientWidthDip - panelWidthDip);
            double maxY = Math.Max(0, clientHeightDip - panelHeightDip);
            x = Math.Clamp(x, 0, maxX);
            y = Math.Clamp(y, 0, maxY);
            return (x, y);
        }
    }

    /// <summary>页面下拉框用：锚点值 + 中文标签。</summary>
    public sealed class OverlayAnchorOption
    {
        public OverlayAnchorOption(OverlayAnchor anchor)
        {
            Anchor = anchor;
            Value = anchor.ToString();
            Label = OverlayLayout.Label(anchor);
        }

        public OverlayAnchor Anchor { get; }
        public string Value { get; }
        public string Label { get; }
    }
}