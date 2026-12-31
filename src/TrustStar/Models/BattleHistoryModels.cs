namespace TrustStar.Models
{
    /// <summary>一条战斗/打桩历史记录：归档时的场景 ID、Boss 名与完整玩家统计快照。</summary>
    public sealed class BattleHistoryRecord
    {
        public string Id { get; init; } = string.Empty;
        public DateTime SavedAt { get; init; }
        /// <summary>归档时的场景表 ID（来自玩家状态 SceneId，兜底按场景名反查场景目录）。</summary>
        public int SceneId { get; init; }
        public string SceneName { get; init; } = string.Empty;
        /// <summary>副本/场地显示名：优先取副本方案 DungeonName，无匹配时回退场景名。</summary>
        public string DungeonName { get; init; } = string.Empty;
        /// <summary>Boss 名（来自副本方案 BossName），非副本/无映射时为「—」。</summary>
        public string BossName { get; init; } = "—";
        public DpsSnapshot Snapshot { get; init; } = new();
    }

    /// <summary>历史记录归档时的场地定位结果。</summary>
    public sealed record BattleHistoryLocationInfo(
        int SceneId,
        string SceneName,
        string DungeonName,
        string BossName,
        string ProfileId);
}
