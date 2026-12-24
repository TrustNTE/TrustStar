using StarTrustDPS.Models;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 玩家资料持久化缓存（UID → 名字/职业/流派等）。
    /// 对照参考项目 StarResonanceDps 的 PlayerInfoCache.dat，解决抓包中途启动时错过来自
    /// SyncNearEntities 的玩家名、界面一直显示「玩家 UID」的问题。
    /// </summary>
    public interface IPlayerInfoCacheService
    {
        bool TryGet(string uid, out PlayerInfoCacheEntry entry);
        IReadOnlyList<PlayerInfoCacheEntry> GetAll();
        void Remember(PlayerInfoCacheEntry entry);
        void Save();
    }
}