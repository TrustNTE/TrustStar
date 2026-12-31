namespace TrustStar.Models.BattleMonitor
{
    /// <summary>一条人物属性在遮罩里的图标与颜色（图标文件名来自已解包的 Assets\Icons\Talent\common_*.png 白色字形，运行时着色）。</summary>
    public readonly record struct BattleAttributeVisual(string IconFileName, string ColorHex);

    /// <summary>
    /// 战斗监控台 · 人物属性遮罩的静态显示映射：AttrId/名称 → 解包图标 + 颜色。
    /// 只决定「长什么样」，属性的值、是否勾选、是否显示仍完全来自抓包与面板勾选。
    /// </summary>
    public static class BattleAttributeIconCatalog
    {
        private const string FallbackIcon = "common_icon07.png";
        private const string FallbackColor = "#FFD54F";

        private static readonly (int AttrId, string Name, string Icon, string Color)[] Entries =
        {
            // 暴击与几率
            (11110, "暴击", "common_icon12.png", "#FF9F43"),
            (11710, "暴击率", "common_icon12.png", "#FFB74D"),
            (12510, "暴击伤害", "common_icon12.png", "#FF7043"),
            (12740, "暴击治疗", "common_icon04.png", "#66BB6A"),
            (12520, "暴击伤害抵抗", "common_icon08.png", "#FF8A65"),
            (11780, "幸运", "common_attrluck.png", "#FFD54F"),
            (12530, "幸运一击伤害", "common_attrluck.png", "#FFE082"),
            (11970, "格挡", "common_icon07.png", "#4FC3F7"),
            (12540, "格挡伤害减免", "common_icon08.png", "#29B6F6"),
            (11930, "急速", "common_attrhaste.png", "#26C6DA"),
            (11940, "精通", "common_attrmastery.png", "#AB47BC"),
            (11950, "全能", "common_attrversatility.png", "#B0BEC5"),

            // 基础属性
            (11320, "生命上限", "common_icon04.png", "#43A047"),
            (11310, "当前生命", "common_icon04.png", "#81C784"),
            (11330, "物理攻击", "common_icon05.png", "#EF5350"),
            (11340, "魔法攻击", "common_icon06.png", "#7E57C2"),
            (11350, "物理防御", "common_icon07.png", "#42A5F5"),
            (11360, "魔法防御", "common_icon07.png", "#EC407A"),
            (11010, "力量", "common_icon05.png", "#E53935"),
            (11020, "智力", "common_icon06.png", "#5C6BC0"),
            (11030, "敏捷", "common_attrdexterity.png", "#00ACC1"),
            (11040, "耐力", "common_icon08.png", "#8D6E63"),

            // 伤害与治疗
            (12550, "物理伤害加成", "common_icon13.png", "#FF5722"),
            (12570, "魔法伤害加成", "common_icon12.png", "#BA68C8"),
            (12630, "对首领增伤", "common_icon03.png", "#F4511E"),
            (12650, "对护盾伤害加成", "common_icon03.png", "#FFA726"),
            (12560, "物理伤害减免", "common_icon08.png", "#FFCA28"),
            (12580, "魔法伤害减免", "common_icon07.png", "#F06292"),
            (12640, "对首领抵抗", "common_icon08.png", "#A1887F"),
            (12660, "护盾受到伤害减免", "common_icon07.png", "#64B5F6"),
            (11790, "治疗强度", "common_icon04.png", "#26A69A"),
            (11800, "受治疗强度", "common_icon04.png", "#9CCC65"),

            // 速度与元素
            (11720, "攻击速度", "common_icon13.png", "#03A9F4"),
            (11730, "施法速度", "common_attrhaste.png", "#4DD0E1"),
            (11740, "蓄力速度", "common_attrhaste.png", "#4DB6AC"),
            (11760, "技能冷却缩减", "common_icon08.png", "#7986CB"),
            (13000, "全元素强度", "common_icon12.png", "#F48FB1"),
            (11500, "全元素攻击", "common_icon03.png", "#FFB300"),
            (13200, "全元素抗性", "common_icon07.png", "#9575CD"),
            (13100, "元素增伤", "common_icon12.png", "#FF1744"),
            (13310, "元素减伤", "common_icon08.png", "#AED581"),
        };

        private static readonly Dictionary<int, BattleAttributeVisual> ById = BuildById();
        private static readonly Dictionary<string, BattleAttributeVisual> ByName = BuildByName();

        public static IReadOnlyList<int> MappedAttrIds { get; } = Entries.Select(e => e.AttrId).ToArray();

        public static BattleAttributeVisual Resolve(int attrId, string? name)
        {
            if (attrId > 0 && ById.TryGetValue(attrId, out var byId)) return byId;
            if (!string.IsNullOrWhiteSpace(name) && ByName.TryGetValue(name.Trim(), out var byName)) return byName;
            return new BattleAttributeVisual(FallbackIcon, FallbackColor);
        }

        private static Dictionary<int, BattleAttributeVisual> BuildById()
        {
            var map = new Dictionary<int, BattleAttributeVisual>();
            foreach (var e in Entries) map[e.AttrId] = new BattleAttributeVisual(e.Icon, e.Color);
            return map;
        }

        private static Dictionary<string, BattleAttributeVisual> BuildByName()
        {
            var map = new Dictionary<string, BattleAttributeVisual>(StringComparer.Ordinal);
            foreach (var e in Entries) map[e.Name] = new BattleAttributeVisual(e.Icon, e.Color);
            return map;
        }
    }
}
