using System;
using OpenCvSharp;

namespace TrustStar.Services.RealtimeTriggers
{
    /// <summary>
    /// 不稳定空间入口菜单「单人 / 双人」复选框的像素判定与点击点计算。
    /// 模板只截取「单/双人」文字，复选框位于文字左侧；勾选后框内显示青色对勾，未勾选为白色空框。
    /// 实时触发与冒险索引「不稳定空间」自动化共用，避免两处坐标/颜色判定各写一份。
    /// </summary>
    public static class UnstableSpaceEntryUi
    {
        /// <summary>识别「单/双人」复选框是否已勾选（勾选后框内青色对勾像素占比达到阈值）。</summary>
        public static bool IsSingleDuoChecked(Mat bgr, TemplateMatchResult match, double scale)
        {
            int x0 = match.Rect.X - (int)Math.Round(30 * scale);
            int y0 = match.Rect.Y + (int)Math.Round(11 * scale);
            int w = Math.Max(4, (int)Math.Round(22 * scale));
            int h = Math.Max(4, (int)Math.Round(22 * scale));
            int x1 = Math.Clamp(x0 + w, 0, bgr.Width);
            int y1 = Math.Clamp(y0 + h, 0, bgr.Height);
            x0 = Math.Clamp(x0, 0, Math.Max(0, x1 - 1));
            y0 = Math.Clamp(y0, 0, Math.Max(0, y1 - 1));
            if (x1 <= x0 || y1 <= y0) return false;

            int cyan = 0, total = 0;
            int step = Math.Max(1, (int)Math.Round(scale));
            for (int y = y0; y < y1; y += step)
            {
                for (int x = x0; x < x1; x += step)
                {
                    var p = bgr.At<Vec3b>(y, x);
                    int b = p.Item0, g = p.Item1, r = p.Item2;
                    if (g > r + 20 && b > r + 10) cyan++;
                    total++;
                }
            }
            return total > 0 && cyan >= Math.Max(4, total * 0.25);
        }

        /// <summary>「单/双人」复选框的点击点（1920×1080 逻辑坐标）：文字左侧 18px、下移 20px。</summary>
        public static (int X, int Y) SingleDuoClickPoint(TemplateMatchResult match, double scale)
        {
            int x = match.Rect.X - (int)Math.Round(18 * scale);
            int y = match.Rect.Y + (int)Math.Round(20 * scale);
            return (x, y);
        }
    }
}
