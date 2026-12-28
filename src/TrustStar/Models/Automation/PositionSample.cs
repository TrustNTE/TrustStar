using System;

namespace TrustStar.Models.Automation
{
    /// <summary>
    /// 一条定位样本：X/Y 为水平面世界坐标（厘米），Z 为高度（厘米）；MapPx/MapPy 为地图像素坐标（无地图数据时为 0）。
    /// </summary>
    public sealed record PositionSample(
        double X,
        double Y,
        double Z,
        double MapPx,
        double MapPy,
        int Width,
        string AreaName,
        DateTime Timestamp,
        string MapId = "main");
}