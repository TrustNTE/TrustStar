namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>副本收藏/喜欢用户状态：按副本 profile Id 记录，写入 UserData\DungeonMonitor\DungeonFavoriteState.json 跨启动保留。</summary>
    public interface IDungeonFavoriteStateService
    {
        event EventHandler? StateChanged;

        bool IsFavorite(string profileId);

        bool IsLiked(string profileId);

        bool ToggleFavorite(string profileId);

        bool ToggleLike(string profileId);
    }
}