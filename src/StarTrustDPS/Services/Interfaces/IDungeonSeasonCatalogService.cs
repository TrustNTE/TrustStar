using StarTrustDPS.Models.DungeonMonitor;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>副本赛季目录服务：读取 Assets\Data\DungeonMonitor\dungeon_seasons.json，按 S5 → S1 排序后供「副本监控」页左栏赛季分类使用。</summary>
    public interface IDungeonSeasonCatalogService
    {
        /// <summary>赛季列表（从上到下 S5 → S1），每个赛季带该赛季能确认归属的副本条目。</summary>
        IReadOnlyList<DungeonSeasonInfo> Seasons { get; }
    }
}