namespace TrustStar.Models.DungeonMonitor
{
    /// <summary>
    /// 智能播报模式的按副本勾选状态：Profiles[副本方案 Id][条目键] = 是否播报。
    /// 条目键由条目类型和游戏内 ID 组成（skill:{SkillId} / buff:{BuffId}），缺省视为开启（默认全部勾选）。
    /// </summary>
    public sealed class DungeonBroadcastSettings
    {
        public Dictionary<string, Dictionary<string, bool>> Profiles { get; set; } = new();
    }
}