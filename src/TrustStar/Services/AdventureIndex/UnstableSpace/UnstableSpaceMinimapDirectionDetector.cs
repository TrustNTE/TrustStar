using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace TrustStar.Services.AdventureIndex.UnstableSpace
{
    /// <summary>
    /// 从游戏画面左上角小地图的半透明白色扇形识别当前镜头朝向。
    /// 角度约定：画面正上方为 0°，顺时针递增；0° 对应世界 +Z，90° 对应世界 +X。
    /// 识别时先把圆形小地图展开成“半径 × 角度”的采样矩阵，找相隔固定扇形宽度的暗→亮 / 亮→暗边界，
    /// 再用扇形内白度与由内向外白度梯度筛选最可信的扇形，供自动走位在无位移探测的情况下获取镜头朝向。
    /// </summary>
    public static class UnstableSpaceMinimapDirectionDetector
    {
        // 小地图区域（相对整帧的归一化左/上/右/下），与游戏 2560×1440 布局一致，其他分辨率按比例缩放
        private const double MinimapLeft = 71.0 / 2560.0;
        private const double MinimapTop = 47.0 / 1440.0;
        private const double MinimapRight = 295.0 / 2560.0;
        private const double MinimapBottom = 271.0 / 1440.0;
        private const int AngleBins = 360;
        // 检测圆半径占小地图短边半径的比例，避开小地图外围边框与四角图标
        private const double DetectionRadiusRatio = 0.50;
        // 排除小地图正中心角色图标的半径（相对整帧高度的归一化值）
        private const double CenterExclusionRadiusRatio = 15.0 / 1440.0;
        // 扇形角度宽度：约 92°，对应一圈 360 个角度采样格里的 92 格
        private const double SectorWidthDegrees = 92.0;
        private const int EdgeWidthBins = 1;
        // 一条真实扇形边界至少 75% 的径向采样点同向变化，才不会被局部道路、图标或地图纹理误判
        private const double MinEdgePointConsistency = 0.75;
        private const double MinPairedEdgeScore = 2e-4;
        private const double CenterWhitenessWeight = 0.35;
        private const double InsideOutsideWhitenessWeight = 0.65;

        /// <summary>识别当前帧小地图扇形中心朝向；画面无小地图或找不到完整扇形边界时返回 false。</summary>
        public static bool TryDetect(Mat? frameBgr, out double yawDegrees)
        {
            yawDegrees = 0;
            if (frameBgr == null || frameBgr.Empty() || frameBgr.Type() != MatType.CV_8UC3) return false;

            int frameWidth = frameBgr.Width;
            int frameHeight = frameBgr.Height;
            int left = Math.Clamp((int)Math.Round(frameWidth * MinimapLeft), 0, Math.Max(0, frameWidth - 1));
            int top = Math.Clamp((int)Math.Round(frameHeight * MinimapTop), 0, Math.Max(0, frameHeight - 1));
            int right = Math.Clamp((int)Math.Round(frameWidth * MinimapRight), left + 1, frameWidth);
            int bottom = Math.Clamp((int)Math.Round(frameHeight * MinimapBottom), top + 1, frameHeight);
            int width = right - left;
            int height = bottom - top;
            if (width < 8 || height < 8) return false;

            // 白度取 B/G/R 三个通道的最小值，压制高饱和度的蓝色、紫色任务图标
            var whiteness = new float[height, width];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    var pixel = frameBgr.At<Vec3b>(top + y, left + x);
                    int minimum = Math.Min(pixel.Item0, Math.Min(pixel.Item1, pixel.Item2));
                    whiteness[y, x] = minimum / 255f;
                }
            }

            double centerX = (width - 1) / 2.0;
            double centerY = (height - 1) / 2.0;
            double regionRadius = Math.Min(width, height) / 2.0;
            double detectionRadius = regionRadius * DetectionRadiusRatio;
            double innerRadius = frameHeight * CenterExclusionRadiusRatio;
            if (innerRadius >= detectionRadius) return false;

            int radialSamples = Math.Max(2, (int)Math.Ceiling(detectionRadius - innerRadius) + 1);
            var polar = new float[radialSamples, AngleBins];
            for (int r = 0; r < radialSamples; r++)
            {
                double radius = innerRadius + (detectionRadius - innerRadius) * r / (radialSamples - 1);
                for (int angleIndex = 0; angleIndex < AngleBins; angleIndex++)
                {
                    double angle = angleIndex * 2.0 * Math.PI / AngleBins;
                    double sampleX = centerX + radius * Math.Sin(angle);
                    double sampleY = centerY - radius * Math.Cos(angle);
                    polar[r, angleIndex] = SampleBilinear(whiteness, width, height, sampleX, sampleY);
                }
            }

            // 沿半径方向取中位数，避免小地图上的单个亮图标支配整个角度探针
            var angleScore = new float[AngleBins];
            var radialValues = new float[radialSamples];
            for (int angleIndex = 0; angleIndex < AngleBins; angleIndex++)
            {
                for (int r = 0; r < radialSamples; r++) radialValues[r] = polar[r, angleIndex];
                angleScore[angleIndex] = Median(radialValues);
            }
            angleScore = CircularSmooth(angleScore, 7);

            int windowSize = Math.Max(1, (int)Math.Round(AngleBins * SectorWidthDegrees / 360.0));
            var windowScore = CircularWindowMean(angleScore, windowSize);

            // 每个半径分别计算“顺时针跨过该角度后变亮/变暗”的边缘响应
            var enterConsistency = new float[AngleBins];
            var leaveConsistency = new float[AngleBins];
            var radialEdge = new float[radialSamples, AngleBins];
            for (int r = 0; r < radialSamples; r++)
            {
                for (int angleIndex = 0; angleIndex < AngleBins; angleIndex++)
                {
                    float after = 0f;
                    float before = 0f;
                    for (int offset = 0; offset < EdgeWidthBins; offset++)
                    {
                        after += polar[r, (angleIndex + offset) % AngleBins];
                        int beforeIndex = ((angleIndex - (offset + 1)) % AngleBins + AngleBins) % AngleBins;
                        before += polar[r, beforeIndex];
                    }
                    radialEdge[r, angleIndex] = (after - before) / EdgeWidthBins;
                }
            }
            for (int angleIndex = 0; angleIndex < AngleBins; angleIndex++)
            {
                int enterCount = 0;
                int leaveCount = 0;
                for (int r = 0; r < radialSamples; r++)
                {
                    if (radialEdge[r, angleIndex] > 0f) enterCount++;
                    if (radialEdge[r, angleIndex] < 0f) leaveCount++;
                }
                enterConsistency[angleIndex] = (float)enterCount / radialSamples;
                leaveConsistency[angleIndex] = (float)leaveCount / radialSamples;
            }

            var enterEdgeScore = new float[AngleBins];
            var leaveEdgeScore = new float[AngleBins];
            for (int angleIndex = 0; angleIndex < AngleBins; angleIndex++)
            {
                for (int r = 0; r < radialSamples; r++) radialValues[r] = radialEdge[r, angleIndex];
                enterEdgeScore[angleIndex] = Median(radialValues);
                for (int r = 0; r < radialSamples; r++) radialValues[r] = -radialEdge[r, angleIndex];
                leaveEdgeScore[angleIndex] = Median(radialValues);
            }

            var pairedEdgeScore = new float[AngleBins];
            var sectorEndIndices = new int[AngleBins];
            for (int angleIndex = 0; angleIndex < AngleBins; angleIndex++)
            {
                int endIndex = (angleIndex + windowSize) % AngleBins;
                sectorEndIndices[angleIndex] = endIndex;
                pairedEdgeScore[angleIndex] = (float)Math.Sqrt(
                    Math.Max(enterEdgeScore[angleIndex], 0f) * Math.Max(leaveEdgeScore[endIndex], 0f));
            }

            var candidateIndices = new List<int>();
            for (int angleIndex = 0; angleIndex < AngleBins; angleIndex++)
            {
                int endIndex = sectorEndIndices[angleIndex];
                if (enterConsistency[angleIndex] >= MinEdgePointConsistency
                    && leaveConsistency[endIndex] >= MinEdgePointConsistency
                    && pairedEdgeScore[angleIndex] >= MinPairedEdgeScore)
                {
                    candidateIndices.Add(angleIndex);
                }
            }
            if (candidateIndices.Count == 0) return false;

            // 特征一：扇形白度靠近小地图中心更亮；比较径向最内 1/3 与最外 1/3 的中位数差
            int radialBandSize = Math.Max(1, radialSamples / 3);
            var centerDiff = new float[AngleBins];
            var innerValues = new float[radialBandSize];
            var outerValues = new float[radialBandSize];
            for (int angleIndex = 0; angleIndex < AngleBins; angleIndex++)
            {
                for (int i = 0; i < radialBandSize; i++) innerValues[i] = polar[i, angleIndex];
                for (int i = 0; i < radialBandSize; i++) outerValues[i] = polar[radialSamples - radialBandSize + i, angleIndex];
                centerDiff[angleIndex] = Median(innerValues) - Median(outerValues);
            }
            var centerWhitenessScore = CircularWindowMean(centerDiff, windowSize);

            // 特征二：扇形窗口内部平均白度应高于整个圆周其余区域的平均白度
            float totalScore = 0f;
            for (int angleIndex = 0; angleIndex < AngleBins; angleIndex++) totalScore += angleScore[angleIndex];
            var insideOutsideScore = new float[AngleBins];
            for (int angleIndex = 0; angleIndex < AngleBins; angleIndex++)
            {
                if (windowSize < AngleBins)
                {
                    float outside = (totalScore - windowScore[angleIndex] * windowSize) / (AngleBins - windowSize);
                    insideOutsideScore[angleIndex] = windowScore[angleIndex] - outside;
                }
                else
                {
                    insideOutsideScore[angleIndex] = windowScore[angleIndex];
                }
            }

            NormalizeCandidates(centerWhitenessScore, candidateIndices);
            NormalizeCandidates(insideOutsideScore, candidateIndices);

            int bestStart = candidateIndices[0];
            float bestFinalScore = float.NegativeInfinity;
            for (int i = 0; i < candidateIndices.Count; i++)
            {
                int angleIndex = candidateIndices[i];
                float finalScore = (float)(CenterWhitenessWeight * centerWhitenessScore[angleIndex]
                                           + InsideOutsideWhitenessWeight * insideOutsideScore[angleIndex]);
                if (finalScore > bestFinalScore)
                {
                    bestFinalScore = finalScore;
                    bestStart = angleIndex;
                }
            }

            yawDegrees = (bestStart + windowSize / 2.0) % AngleBins * 360.0 / AngleBins;
            return true;
        }

        private static float SampleBilinear(float[,] whiteness, int width, int height, double x, double y)
        {
            int x0 = (int)Math.Floor(x);
            int y0 = (int)Math.Floor(y);
            float fx = (float)(x - x0);
            float fy = (float)(y - y0);
            int x1 = x0 + 1;
            int y1 = y0 + 1;
            x0 = Math.Clamp(x0, 0, width - 1);
            x1 = Math.Clamp(x1, 0, width - 1);
            y0 = Math.Clamp(y0, 0, height - 1);
            y1 = Math.Clamp(y1, 0, height - 1);
            float top = whiteness[y0, x0] * (1f - fx) + whiteness[y0, x1] * fx;
            float bottom = whiteness[y1, x0] * (1f - fx) + whiteness[y1, x1] * fx;
            return top * (1f - fy) + bottom * fy;
        }

        private static float Median(float[] values)
        {
            Array.Sort(values);
            int middle = values.Length / 2;
            return values.Length % 2 == 1
                ? values[middle]
                : (values[middle - 1] + values[middle]) * 0.5f;
        }

        private static float[] CircularSmooth(float[] values, int kernelSize)
        {
            int count = values.Length;
            int half = kernelSize / 2;
            var result = new float[count];
            for (int i = 0; i < count; i++)
            {
                float sum = 0f;
                for (int k = -half; k <= half; k++)
                {
                    int index = ((i + k) % count + count) % count;
                    sum += values[index];
                }
                result[i] = sum / (half * 2 + 1);
            }
            return result;
        }

        private static float[] CircularWindowMean(float[] values, int windowSize)
        {
            int count = values.Length;
            var result = new float[count];
            for (int i = 0; i < count; i++)
            {
                float sum = 0f;
                for (int offset = 0; offset < windowSize; offset++)
                    sum += values[(i + offset) % count];
                result[i] = sum / windowSize;
            }
            return result;
        }

        private static void NormalizeCandidates(float[] values, List<int> candidateIndices)
        {
            float minimum = float.MaxValue;
            float maximum = float.MinValue;
            for (int i = 0; i < candidateIndices.Count; i++)
            {
                float value = values[candidateIndices[i]];
                if (value < minimum) minimum = value;
                if (value > maximum) maximum = value;
            }
            float range = maximum - minimum;
            var normalized = new float[values.Length];
            if (range > 1e-6f)
            {
                for (int i = 0; i < candidateIndices.Count; i++)
                {
                    int index = candidateIndices[i];
                    normalized[index] = (values[index] - minimum) / range;
                }
            }
            for (int i = 0; i < candidateIndices.Count; i++)
            {
                int index = candidateIndices[i];
                values[index] = normalized[index];
            }
        }
    }
}
