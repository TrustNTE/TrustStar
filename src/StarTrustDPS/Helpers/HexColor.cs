using System.Globalization;
using System.Windows.Media;

namespace StarTrustDPS.Helpers
{
    /// <summary>遮罩配色用的 #RRGGBB ↔ 冻结 Brush 转换：一次解析到处复用，绑定里直接拿 Brush。</summary>
    public static class HexColor
    {
        public static Color ParseOr(string? hex, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            string s = hex.Trim();
            if (s.StartsWith('#')) s = s[1..];
            if (s.Length != 6) return fallback;
            if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb)) return fallback;
            return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        public static SolidColorBrush ToBrush(string? hex, Color fallback)
        {
            var brush = new SolidColorBrush(ParseOr(hex, fallback));
            brush.Freeze();
            return brush;
        }
    }
}