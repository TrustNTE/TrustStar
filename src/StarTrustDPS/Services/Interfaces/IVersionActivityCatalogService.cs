using StarTrustDPS.Models.VersionActivity;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>版本活动目录服务：读取 UserData/VersionActivities/activities.json，校验、排序后供页面消费。</summary>
    public interface IVersionActivityCatalogService
    {
        /// <summary>当前有效条目（已过滤非法项、已排序：Current 优先 → 版本倒序 → SortOrder → 名称）。</summary>
        IReadOnlyList<VersionActivityInfo> Activities { get; }

        event EventHandler? CatalogChanged;

        VersionActivityInfo? FindById(string id);

        void Reload();
    }
}