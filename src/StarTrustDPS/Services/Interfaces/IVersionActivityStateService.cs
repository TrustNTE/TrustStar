namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>版本活动用户状态服务：收藏/喜欢的唯一持久化出口。</summary>
    public interface IVersionActivityStateService
    {
        IReadOnlyCollection<string> Favorites { get; }

        IReadOnlyCollection<string> Likes { get; }

        event EventHandler? StateChanged;

        bool IsFavorite(string id);

        bool IsLiked(string id);

        /// <summary>切换收藏并立即落盘，返回切换后的状态。</summary>
        bool ToggleFavorite(string id);

        /// <summary>切换喜欢并立即落盘，返回切换后的状态。</summary>
        bool ToggleLike(string id);
    }
}