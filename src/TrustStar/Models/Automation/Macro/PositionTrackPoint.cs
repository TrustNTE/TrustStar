namespace TrustStar.Models.Automation.Macro
{
    /// <summary>定位轨迹点：录制相对时间 + 坐标快照 + 朝向快照。</summary>
    public sealed class PositionTrackPoint
    {
        /// <summary>录制相对时间（毫秒，与 MacroEvent.Time 同刻度）。</summary>
        public int TimeMs { get; set; }
        public PositionSnapshot Position { get; set; } = new();
        /// <summary>朝向角（度，0 = 上顺时针）；无有效读数为 null。</summary>
        public double? HeadingDeg { get; set; }
        /// <summary>朝向样本在写入时刻的年龄（毫秒）。</summary>
        public long? HeadingAgeMs { get; set; }
        /// <summary>朝向置信度（0..1）；无有效读数为 null。</summary>
        public double? HeadingConf { get; set; }
    }
}