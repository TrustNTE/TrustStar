using System.Collections.Generic;

namespace TrustStar.Models.Automation.Macro
{
    /// <summary>宏/定位文件根模型。</summary>
    public class MacroFile
    {
        public int SchemaVersion { get; set; } = 1;
        public MacroInfo Info { get; set; } = new();
        public List<MacroEvent> MacroEvents { get; set; } = new();
        public List<PositionTrackPoint> PositionTrack { get; set; } = new();
    }
}