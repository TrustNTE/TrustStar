using System.Text.Json.Serialization;

namespace TrustStar.Models.Automation.Macro
{
    /// <summary>回放位置门控模式。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PositionGateMode
    {
        /// <summary>不校验。</summary>
        Off,
        /// <summary>回放前比对录制起点，超容差则拒绝回放。</summary>
        StartOnly,
        /// <summary>回放中周期性比对，漂移超容差则中止回放。</summary>
        Continuous
    }

    /// <summary>录制模式。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum RecordMode
    {
        /// <summary>纯键鼠宏。</summary>
        MacroOnly,
        /// <summary>纯定位轨迹。</summary>
        PositionOnly,
        /// <summary>键鼠宏 + 定位轨迹。</summary>
        MacroPosition
    }

    public class MacroInfo
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public double RecordDpi { get; set; }
        public PositionGateMode PositionGate { get; set; } = PositionGateMode.Off;
        /// <summary>位置门控容差（厘米，世界坐标水平面距离）。</summary>
        public double PositionGateRadiusCm { get; set; } = 300;
        /// <summary>Continuous 模式下每隔多少个带坐标事件校验一次。</summary>
        public int PositionGateCheckEvery { get; set; } = 20;
        public RecordMode RecordMode { get; set; } = RecordMode.MacroOnly;
        /// <summary>定位轨迹点数。</summary>
        public int PositionSampleCount { get; set; }
    }
}