namespace StarTrustDPS.Models.PlayerState
{
    /// <summary>场景大类：决定玩家当前是在大世界、副本还是家园/协会等独立场景。</summary>
    public enum SceneCategory
    {
        Unknown = 0,
        Overworld = 1,
        Dungeon = 2,
        Instance = 3,
        Homeland = 4,
        Union = 5
    }

    /// <summary>场景表（SceneTable.json + 副本总目录.csv）合并后的一条场景资料。</summary>
    public sealed class SceneCatalogEntry
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public SceneCategory Category { get; set; }
        public int SceneType { get; set; }
        public int SceneSubType { get; set; }
        public int ParentId { get; set; }
        public int ResourceId { get; set; }
        public float MapWidth { get; set; }
        public float MapHeight { get; set; }
        /// <summary>同一场景的其它副本名/别名（如不稳定空间、极限难度的条目）。</summary>
        public List<string>? Aliases { get; set; }
    }

    internal sealed class SceneCatalogFile
    {
        public int Version { get; set; }
        public string Source { get; set; } = string.Empty;
        public int SceneCount { get; set; }
        public List<SceneCatalogEntry> Scenes { get; set; } = new();
    }
}