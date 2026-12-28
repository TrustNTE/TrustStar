namespace TrustStar.Models
{
    /// <summary>
    /// 玩家资料缓存条目：UID → 名字/职业/流派/巡游强度/能力评分。
    /// 对照 StarResonanceDps 的 PlayerInfoCache.dat：名字只在玩家进入视野/社交/聊天时下发，
    /// 抓包中途启动时不会再收到历史 SyncNearEntities，必须靠本地缓存复用已知名字。
    /// </summary>
    public sealed class PlayerInfoCacheEntry
    {
        public string Uid { get; set; } = string.Empty;
        public string? Name { get; set; }
        public int ProfessionId { get; set; }
        /// <summary>职业是否由场景实体实时属性确认过（高于可能滞后的队伍社交快照，跨会话保留优先级）。</summary>
        public bool ProfessionFromEntity { get; set; }
        public string? SchoolName { get; set; }
        public int SchoolId { get; set; }
        public bool SchoolInferred { get; set; }
        /// <summary>该缓存是否为上一次抓包识别到的本人角色，用于未抓包启动时兜底当前职业/流派。</summary>
        public bool IsCurrentPlayer { get; set; }
        public int SeasonStrength { get; set; }
        public int FightPoint { get; set; }
        public int RoleLevel { get; set; }
        public int SeasonLevel { get; set; }
        public long UpdatedAtUtcTicks { get; set; }

        public PlayerInfoCacheEntry Clone() => (PlayerInfoCacheEntry)MemberwiseClone();
    }
}