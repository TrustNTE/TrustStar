namespace TrustStar.Models.PlayerState
{
    /// <summary>
    /// 自身人物属性快照：0x03 SyncSceneInfo 的 self.attrs（全量，约 200 条，FightAttrTable 中 IsSyncMe=true 的
    /// 暴击 / 暴击伤害 / 生命 / 攻击等都在里面），以及 0x2e 自身 delta 里出现的属性增量。
    /// 在抓包线程生成，订阅方自行切 UI 线程。
    /// </summary>
    public sealed class SelfAttributesSnapshot
    {
        /// <summary>空属性表（0x03 尚未到达，或抓包被清空）。必须先于 Empty 初始化。</summary>
        public static IReadOnlyDictionary<int, byte[]> EmptyValues { get; } = new Dictionary<int, byte[]>();

        /// <summary>空快照（0x03 尚未到达，或抓包被清空）。</summary>
        public static SelfAttributesSnapshot Empty { get; } = new()
        {
            UpdatedAt = DateTimeOffset.Now,
            Values = EmptyValues
        };

        /// <summary>自身实体 UUID（切角色后会变化）。</summary>
        public long PlayerUuid { get; init; }

        /// <summary>快照生成时间（本地时间）。</summary>
        public DateTimeOffset UpdatedAt { get; init; }

        /// <summary>
        /// 属性 ID → 协议 Attr.RawData 原始字节（裸 varint，按 FightAttrTable 的 AttrNumType 解释：
        /// 0 = 普通数值、1 = 万分比、2 = 毫秒）。快照不可变，读取方不要修改字节内容。
        /// </summary>
        public IReadOnlyDictionary<int, byte[]> Values { get; init; } = EmptyValues;

        public int Count => Values.Count;
    }
}
