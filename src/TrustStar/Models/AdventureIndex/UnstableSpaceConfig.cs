namespace TrustStar.Models.AdventureIndex
{
    /// <summary>
    /// 冒险索引 · 不稳定空间的持久化设置（AppConfig.UnstableSpace）。
    /// 赛季商店购买按这里的配置执行：是否购买、每通关 N 次买一次、买第几个商品、是否优先买本周限购。
    /// </summary>
    public sealed class UnstableSpaceConfig
    {
        public const int DefaultPurchaseEveryNClears = 8;
        public const int MinPurchaseEveryNClears = 1;
        public const int MaxPurchaseEveryNClears = 99;

        public const int DefaultPurchaseItemIndex = 1;
        public const int MinPurchaseItemIndex = 1;
        /// <summary>赛季商店商品格子数（3 行 × 7 列 = 21 个）。</summary>
        public const int MaxPurchaseItemIndex = 21;

        /// <summary>通关后是否自动购买赛季商店物品（默认关闭，按用户配置开启）。</summary>
        public bool PurchaseEnabled { get; set; } = false;

        /// <summary>每通关 N 次购买一次（默认 8 次）。</summary>
        public int PurchaseEveryNClears { get; set; } = DefaultPurchaseEveryNClears;

        /// <summary>购买第几个商品（1~21，按商店 3 行 × 7 列从左到右、从上到下编号）。</summary>
        public int PurchaseItemIndex { get; set; } = DefaultPurchaseItemIndex;

        /// <summary>是否优先购买「本周限购」里未售罄的商品（默认开启）。</summary>
        public bool PurchaseQuotaLimitedFirst { get; set; } = true;

        /// <summary>把配置值收敛到合法范围（加载旧配置或用户输入越界时调用）。</summary>
        public void Normalize()
        {
            if (PurchaseEveryNClears <= 0) PurchaseEveryNClears = DefaultPurchaseEveryNClears;
            PurchaseEveryNClears = System.Math.Clamp(PurchaseEveryNClears, MinPurchaseEveryNClears, MaxPurchaseEveryNClears);
            if (PurchaseItemIndex <= 0) PurchaseItemIndex = DefaultPurchaseItemIndex;
            PurchaseItemIndex = System.Math.Clamp(PurchaseItemIndex, MinPurchaseItemIndex, MaxPurchaseItemIndex);
        }
    }
}
