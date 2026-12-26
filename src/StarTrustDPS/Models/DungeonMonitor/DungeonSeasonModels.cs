namespace StarTrustDPS.Models.DungeonMonitor
{
    /// <summary>副本赛季目录（Assets\Data\DungeonMonitor\dungeon_seasons.json）：只列能确认赛季归属的副本，从上到下 S5 → S1。</summary>
    public sealed class DungeonSeasonCatalog
    {
        public string CurrentSeason { get; set; } = string.Empty;
        public List<DungeonSeasonInfo> Seasons { get; set; } = new();
    }

    public sealed class DungeonSeasonInfo
    {
        public string Id { get; set; } = string.Empty;
        public List<DungeonSeasonDungeon> Dungeons { get; set; } = new();

        /// <summary>是否当前赛季（徽标高亮 + 默认选中），由目录服务按 CurrentSeason 计算。</summary>
        public bool IsCurrentSeason { get; set; }
    }

    public sealed class DungeonSeasonDungeon
    {
        /// <summary>对应 Assets\Data\DungeonMonitor\Dungeons\&lt;副本名&gt;\profile.json 里的 Id。</summary>
        public string ProfileId { get; set; } = string.Empty;

        /// <summary>卡片标题：该副本在对应赛季里的正式名（如「不稳定空间·蚀·巨塔遗迹」）。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>玩法标签（不稳定空间 / 团队副本）。</summary>
        public string Tag { get; set; } = string.Empty;
    }
}