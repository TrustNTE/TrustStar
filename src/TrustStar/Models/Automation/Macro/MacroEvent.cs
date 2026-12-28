using System.Text.Json.Serialization;
using TrustStar.Models.Automation;

namespace TrustStar.Models.Automation.Macro
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum MacroEventType
    {
        KeyDown, KeyUp,
        MouseMoveTo, MouseMoveBy,
        MouseDown, MouseUp,
        MouseWheel
    }

    /// <summary>单条录制事件。Time 为相对录制起点的毫秒数。</summary>
    public class MacroEvent
    {
        public MacroEventType Type { get; set; }
        public long Time { get; set; }
        public int? KeyCode { get; set; }
        public int? MouseX { get; set; }
        public int? MouseY { get; set; }
        public string? MouseButton { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? CameraOrientation { get; set; }

        /// <summary>录制该事件时的坐标快照；未抓到坐标时为 null。</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public PositionSnapshot? Position { get; set; }
    }
}