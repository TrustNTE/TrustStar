using System;
using OpenCvSharp;

namespace TrustStar.Services.AdventureIndex.UnstableSpace
{
    /// <summary>
    /// 自动战斗状态检测：读取技能栏固定位置的暗色锚点与技能间隙蓝色描边像素，判断自动战斗是否开启。
    /// 结果语义：true = 已开启；false = 未开启；null = 技能栏不可见（界面被遮挡或不在战斗场景），无法判断。
    /// </summary>
    public static class UnstableSpaceAutoCombatDetector
    {
        // 技能栏暗色锚点（归一化 左/上/右/下，1920×1080 基准），用于确认技能 UI 可见
        private static readonly (double Left, double Top, double Right, double Bottom) SkillUiAnchorBox = (0.503, 0.898, 0.509, 0.904);
        // 锚点颜色 BGR 约 (0, 0, 4)，各通道允许误差 ±2，暗色占比达到 30% 才认为技能栏可见
        private const int AnchorBlue = 0, AnchorGreen = 0, AnchorRed = 4, AnchorTolerance = 2;
        private const double AnchorDarkMinRatio = 0.30;

        // 自动战斗开启时技能间隙出现的蓝色描边检测条（归一化 左/上/右/下）
        private static readonly (double Left, double Top, double Right, double Bottom)[] GapBoxes =
        {
            (0.373, 0.881, 0.377, 0.902),
            (0.398, 0.881, 0.402, 0.902),
            (0.423, 0.881, 0.427, 0.902),
            (0.448, 0.881, 0.452, 0.902),
            (0.473, 0.881, 0.477, 0.902),
            (0.497, 0.896, 0.501, 0.912),
            (0.535, 0.875, 0.540, 0.899),
            (0.573, 0.875, 0.577, 0.899),
        };
        // 任一检测条内蓝色描边像素占比达到 4% 即判定为自动战斗开启
        private const double OutlineMinRatio = 0.04;

        public static bool? Detect(Mat? frameBgr)
        {
            if (frameBgr == null || frameBgr.Empty() || frameBgr.Type() != MatType.CV_8UC3) return null;

            var anchor = ToPixelRect(frameBgr, SkillUiAnchorBox);
            if (anchor.Width <= 0 || anchor.Height <= 0) return null;

            int dark = 0, anchorTotal = 0;
            for (int y = anchor.Y; y < anchor.Y + anchor.Height; y++)
            {
                for (int x = anchor.X; x < anchor.X + anchor.Width; x++)
                {
                    var p = frameBgr.At<Vec3b>(y, x);
                    if (Math.Abs(p.Item0 - AnchorBlue) <= AnchorTolerance
                        && Math.Abs(p.Item1 - AnchorGreen) <= AnchorTolerance
                        && Math.Abs(p.Item2 - AnchorRed) <= AnchorTolerance)
                    {
                        dark++;
                    }
                    anchorTotal++;
                }
            }
            if (anchorTotal == 0 || (double)dark / anchorTotal < AnchorDarkMinRatio) return null;

            foreach (var box in GapBoxes)
            {
                var rect = ToPixelRect(frameBgr, box);
                if (rect.Width <= 0 || rect.Height <= 0) continue;
                int outline = 0, total = 0;
                for (int y = rect.Y; y < rect.Y + rect.Height; y++)
                {
                    for (int x = rect.X; x < rect.X + rect.Width; x++)
                    {
                        var p = frameBgr.At<Vec3b>(y, x);
                        int b = p.Item0, g = p.Item1, r = p.Item2;
                        if (b >= 160 && g >= 100 && b - r >= 50 && b - g >= 10) outline++;
                        total++;
                    }
                }
                if (total > 0 && (double)outline / total >= OutlineMinRatio) return true;
            }
            return false;
        }

        private static Rect ToPixelRect(Mat frame, (double Left, double Top, double Right, double Bottom) box)
        {
            int width = frame.Width;
            int height = frame.Height;
            int left = Math.Clamp((int)Math.Round(box.Left * width), 0, Math.Max(0, width - 1));
            int top = Math.Clamp((int)Math.Round(box.Top * height), 0, Math.Max(0, height - 1));
            int right = Math.Clamp((int)Math.Round(box.Right * width), left + 1, width);
            int bottom = Math.Clamp((int)Math.Round(box.Bottom * height), top + 1, height);
            return new Rect(left, top, right - left, bottom - top);
        }
    }
}
