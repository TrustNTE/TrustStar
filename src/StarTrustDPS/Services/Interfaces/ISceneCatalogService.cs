using StarTrustDPS.Models.PlayerState;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>场景目录：按场景 ID 或场景名查询大世界/副本分类、名称与地图尺寸。</summary>
    public interface ISceneCatalogService
    {
        int Count { get; }

        SceneCatalogEntry? FindById(int sceneId);

        /// <summary>按场景名查询；兼容「阿斯特里斯1线」「阿斯特里斯1x」这类带分线后缀的名称。</summary>
        SceneCatalogEntry? FindByName(string sceneName);
    }
}