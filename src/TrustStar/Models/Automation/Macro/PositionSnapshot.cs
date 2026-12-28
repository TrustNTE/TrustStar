using System;
using TrustStar.Models.Automation;

namespace TrustStar.Models.Automation.Macro
{
    /// <summary>挂在事件或轨迹点上的坐标快照（世界坐标 + 地图像素 + 区域名称）。</summary>
    public sealed class PositionSnapshot
    {
        /// <summary>世界坐标 X（厘米）。</summary>
        public double X { get; set; }
        /// <summary>世界坐标 Y（厘米，水平面第二轴）。</summary>
        public double Y { get; set; }
        /// <summary>高度 Z（厘米），门控时忽略。</summary>
        public double Z { get; set; }
        public double MapPx { get; set; }
        public double MapPy { get; set; }
        public string? AreaName { get; set; }
        public DateTime Timestamp { get; set; }

        public static PositionSnapshot? From(PositionSample? s)
        {
            if (s == null) return null;
            return new PositionSnapshot
            {
                X = s.X, Y = s.Y, Z = s.Z,
                MapPx = s.MapPx, MapPy = s.MapPy,
                AreaName = s.AreaName,
                Timestamp = s.Timestamp
            };
        }

        /// <summary>水平面距离（厘米），忽略 Z。</summary>
        public double Distance2DTo(PositionSnapshot? other)
        {
            if (other == null) return double.NaN;
            double dx = X - other.X, dy = Y - other.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }
}