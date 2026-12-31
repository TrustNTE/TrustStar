namespace TrustStar.Models
{
    /// <summary>意志（SkillAoyiTable 的奥义 / 绝技 / 联动意志，101 条全量映射）。</summary>
    public sealed class WillSkillInfo
    {
        public int SkillId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string ShortSkillName { get; init; } = string.Empty;
        public string Type { get; init; } = string.Empty;
        public int StarMax { get; init; }
        public int Rarity { get; init; }
        public int Season { get; init; }
        public int CooldownSeconds { get; init; }
        public int ChargeCount { get; init; }
        public string Description { get; init; } = string.Empty;
    }

    /// <summary>天赋树节点资料（天赋树节点_全量.csv 导出）。</summary>
    public sealed class TalentNodeInfo
    {
        public int NodeId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
    }

    /// <summary>心相仪投影模板（SeasonTalentTemplateTable：模板 ID → 名称 / 赛季 / 所属心相仪 / 核心词条 ID）。</summary>
    public sealed class HeartTemplateInfo
    {
        public int TemplateId { get; init; }
        public string Name { get; init; } = string.Empty;
        public int SeasonId { get; init; }
        public int LineId { get; init; }
        public int CoreId { get; init; }
    }
}
