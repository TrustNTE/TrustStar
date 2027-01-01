using System;
using System.Collections.Generic;
using OpenCvSharp;

namespace TrustStar.Services.AdventureIndex.UnstableSpace
{
    /// <summary>不稳定空间纯计算工具：场景 ID 表、角度差、绕桩安全点、赛季商店 21 格商品坐标与限购列判定。</summary>
    public static class UnstableSpaceRouteMath
    {
        public const int KanamiaTrialSceneId = 6024;
        public const int MirrorJudgmentSceneId = 6595;

        /// <summary>赛季积分商店 21 个商品格（3 行 × 7 列）的归一化坐标（1920×1080 基准，按 行→列 编号 1~21）。</summary>
        public static readonly IReadOnlyList<(double X, double Y)> SeasonShopItemGrid = new[]
        {
            (0.176, 0.338), (0.296, 0.338), (0.416, 0.338), (0.536, 0.338), (0.657, 0.338), (0.777, 0.338), (0.897, 0.338),
            (0.176, 0.612), (0.296, 0.612), (0.416, 0.612), (0.536, 0.612), (0.657, 0.612), (0.777, 0.612), (0.897, 0.612),
            (0.176, 0.887), (0.296, 0.887), (0.416, 0.887), (0.536, 0.887), (0.657, 0.887), (0.777, 0.887), (0.897, 0.887),
        };

        /// <summary>「本周限购」文字所在的 6 个商品列的横向边界（归一化）。</summary>
        public static readonly IReadOnlyList<(double Left, double Right)> QuotaColumns = new[]
        {
            (0.118, 0.235), (0.235, 0.356), (0.356, 0.475), (0.475, 0.596), (0.596, 0.717), (0.717, 0.835),
        };

        public const double QuotaTextBandTop = 0.388;
        public const double QuotaTextBandBottom = 0.415;
        public const double SoldOutBandTop = 0.420;
        public const double SoldOutBandBottom = 0.465;

        public static bool IsSupportedScene(int sceneId) =>
            sceneId == KanamiaTrialSceneId || sceneId == MirrorJudgmentSceneId;

        public static string SceneName(int sceneId) => sceneId switch
        {
            KanamiaTrialSceneId => "卡尼曼试炼",
            MirrorJudgmentSceneId => "镜中的审判",
            _ => $"场景 {sceneId}"
        };

        public static double HorizontalDistance(double x1, double z1, double x2, double z2)
        {
            double dx = x2 - x1;
            double dz = z2 - z1;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>点到线段（起点→目标点）在 XZ 平面上的垂直距离，用于判断走位是否明显偏离规划直线。</summary>
        public static double DistancePointToSegment(
            double pointX, double pointZ,
            double startX, double startZ,
            double endX, double endZ)
        {
            double segmentX = endX - startX;
            double segmentZ = endZ - startZ;
            double lengthSquared = segmentX * segmentX + segmentZ * segmentZ;
            if (lengthSquared <= 1e-9)
                return HorizontalDistance(pointX, pointZ, startX, startZ);
            double t = ((pointX - startX) * segmentX + (pointZ - startZ) * segmentZ) / lengthSquared;
            t = Math.Clamp(t, 0.0, 1.0);
            double closestX = startX + segmentX * t;
            double closestZ = startZ + segmentZ * t;
            return HorizontalDistance(pointX, pointZ, closestX, closestZ);
        }

        /// <summary>把角度差收敛到 [-180, 180]（正数 = 顺时针 / 向右转）。</summary>
        public static double AngleDelta(double target, double current)
        {
            double delta = (target - current) % 360.0;
            if (delta > 180.0) delta -= 360.0;
            if (delta < -180.0) delta += 360.0;
            return delta;
        }

        /// <summary>归一化角度到 [0, 360)。</summary>
        public static double NormalizeDegrees(double degrees)
        {
            double v = degrees % 360.0;
            if (v < 0) v += 360.0;
            return v;
        }

        /// <summary>由短按 W 的净位移求镜头前向朝向（约定 0° = +Z 方向，90° = +X 方向）。</summary>
        public static double YawFromDelta(double dx, double dz)
        {
            return NormalizeDegrees(Math.Atan2(dx, dz) * 180.0 / Math.PI);
        }

        /// <summary>
        /// 镜中的审判 · 广场桩怪旁的「假人」绕行：角色离假人（entity_type 11 / attr_id 3400013）小于安全距离时，
        /// 保持与原点相同半径，从当前角度开始顺时针找第一个与所有假人距离都 ≥ 安全距离的落点。
        /// </summary>
        public static (double X, double Z)? FirstClockwiseSafePosition(
            double currentX, double currentZ,
            IReadOnlyList<(double X, double Z)> obstacles, double minimumDistance)
        {
            double radius = Math.Sqrt(currentX * currentX + currentZ * currentZ);
            if (radius <= double.Epsilon) return null;
            double startAngle = Math.Atan2(currentZ, currentX);
            for (int step = 1; step <= 360; step++)
            {
                double angle = startAngle - step * Math.PI / 180.0;
                double cx = radius * Math.Cos(angle);
                double cz = radius * Math.Sin(angle);
                bool safe = true;
                for (int i = 0; i < obstacles.Count; i++)
                {
                    if (HorizontalDistance(cx, cz, obstacles[i].X, obstacles[i].Z) < minimumDistance)
                    {
                        safe = false;
                        break;
                    }
                }
                if (safe) return (cx, cz);
            }
            return null;
        }

        /// <summary>把归一化矩形换算成帧像素 ROI（帧按 1920×1080 标准帧处理；实际帧尺寸不同时按比例缩放）。</summary>
        public static Rect NormalizedToFrameRect(double left, double top, double right, double bottom, int frameWidth, int frameHeight)
        {
            int x = (int)Math.Round(left * frameWidth);
            int y = (int)Math.Round(top * frameHeight);
            int w = Math.Max(1, (int)Math.Round((right - left) * frameWidth));
            int h = Math.Max(1, (int)Math.Round((bottom - top) * frameHeight));
            return new Rect(x, y, w, h);
        }
    }
}
