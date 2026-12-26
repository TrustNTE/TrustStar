namespace StarTrustDPS.Models.DungeonMonitor
{
    /// <summary>副本收藏/喜欢状态文件（UserData/DungeonMonitor/DungeonFavoriteState.json）的形状。</summary>
    public sealed class DungeonFavoriteState
    {
        public List<string> Favorites { get; set; } = new();

        public List<string> Likes { get; set; } = new();
    }
}