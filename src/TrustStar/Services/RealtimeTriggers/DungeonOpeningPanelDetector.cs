using OpenCvSharp;

namespace TrustStar.Services.RealtimeTriggers
{
    /// <summary>
    /// 人物页（个人信息面板）画面识别（1920×1080 逻辑坐标，移植自星盒/饼盒的快速像素判定）：
    /// 1) 「信息」页签两端同时变亮且与周围暗背景形成对比；
    /// 2) 人物头像图标滑入：中间亮列与左右暗列形成对比。
    /// 两项同时满足才判定人物页已打开。只读画面，不发送任何输入。
    /// </summary>
    public static class DungeonOpeningPanelDetector
    {
        public const int BaseWidth = 1920;
        public const int BaseHeight = 1080;
        public const int MinFrameWidth = 640;
        public const int MinFrameHeight = 360;

        private const int TabMinBrightness = 95;
        private const int TabMaxPairDelta = 32;
        private const int TabMinContrast = 32;
        private const int IconMinBright = 102;
        private const int IconMinContrast = 48;

        /// <summary>判断当前帧是否为人物页（兼容任意尺寸 BGR 帧，按 1920×1080 逻辑坐标换算）。</summary>
        public static bool IsPanelOpen(Mat? frame)
        {
            if (frame == null || frame.IsDisposed || frame.Empty()) return false;
            int width = frame.Width;
            int height = frame.Height;
            if (width < MinFrameWidth || height < MinFrameHeight) return false;

            if (!MatchesTab(frame, width, height)) return false;
            return MatchesIcon(frame, width, height);
        }

        private static bool MatchesTab(Mat frame, int width, int height)
        {
            int a = Light(frame, width, height, 1042, 51);
            int b = Light(frame, width, height, 1175, 51);
            int min = Math.Min(a, b);
            if (min < TabMinBrightness || Math.Abs(a - b) > TabMaxPairDelta) return false;
            int around = Math.Max(
                Light(frame, width, height, 1050, 31),
                Light(frame, width, height, 1236, 51));
            return min >= around + TabMinContrast;
        }

        private static bool MatchesIcon(Mat frame, int width, int height)
        {
            for (int y = 10; y <= 43; y++)
            {
                int bright = Math.Min(
                    Light(frame, width, height, 69, y),
                    Light(frame, width, height, 69, y + 20));
                if (bright < IconMinBright) continue;
                int side = Math.Max(
                    Light(frame, width, height, 54, y + 5),
                    Light(frame, width, height, 84, y + 5));
                if (bright >= side + IconMinContrast) return true;
            }
            return false;
        }

        /// <summary>逻辑坐标 (x,y) 对应像素的 RGB 最小通道值（三个通道都亮才算亮）。</summary>
        private static int Light(Mat frame, int width, int height, int x, int y)
        {
            int px = (int)Math.Round(x * width / (double)BaseWidth);
            int py = (int)Math.Round(y * height / (double)BaseHeight);
            px = Math.Clamp(px, 0, width - 1);
            py = Math.Clamp(py, 0, height - 1);
            Vec3b color = frame.At<Vec3b>(py, px);
            return Math.Min(color.Item0, Math.Min(color.Item1, color.Item2));
        }
    }
}
