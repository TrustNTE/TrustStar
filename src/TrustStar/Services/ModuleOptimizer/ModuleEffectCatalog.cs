using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.Services.ModuleOptimizer
{
    /// <summary>
    /// 模组词条目录：EffectID、中文名、类别和图标映射。
    /// 数据来自当前客户端 ModEffectTable；推荐词条由 ModuleRecommendationCatalog 按玩家当前流派动态解析。
    /// </summary>
    public static class ModuleEffectCatalog
    {
        private static readonly IReadOnlyList<ModuleEffectInfo> AllInternal =
        [
            Create(1110, "力量加持", "攻击", 1, 11, false),
            Create(1111, "敏捷加持", "攻击", 1, 39, false),
            Create(1112, "智力加持", "攻击", 1, 34, false),
            Create(1113, "特攻伤害加持", "攻击", 1, 2, false),
            Create(1114, "精英打击", "攻击", 1, 38, false),
            Create(1205, "特攻治疗加持", "其他", 2, 23, false),
            Create(1206, "专精治疗加持", "其他", 2, 42, false),
            Create(1307, "抵御魔法", "守护", 3, 9, false),
            Create(1308, "抵御物理", "守护", 3, 14, false),
            Create(1407, "施法专注", "万能", 4, 13, false),
            Create(1408, "攻速专注", "万能", 4, 26, false),
            Create(1409, "暴击专注", "万能", 4, 19, false),
            Create(1410, "幸运专注", "万能", 4, 48, false),
            Create(2104, "极·伤害叠加", "攻击", 1, 16, true),
            Create(2105, "极·灵活身法", "攻击", 1, 6, true),
            Create(2204, "极·生命凝聚", "其他", 2, 12, true),
            Create(2205, "极·急救措施", "其他", 2, 24, true),
            Create(2304, "极·绝境守护", "守护", 3, 45, true),
            Create(2404, "极·生命波动", "万能", 4, 4, true),
            Create(2405, "极·生命吸取", "万能", 4, 35, true),
            Create(2406, "极·全队幸暴", "万能", 4, 17, true)
        ];

        private static readonly IReadOnlyDictionary<int, ModuleEffectInfo> ByIdInternal =
            AllInternal.ToDictionary(item => item.EffectId);

        private static readonly IReadOnlyDictionary<string, ModuleEffectInfo> ByNameInternal =
            AllInternal.ToDictionary(item => item.Name, StringComparer.Ordinal);

        private static readonly IReadOnlyDictionary<string, string> LegacyNameAliases =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["特攻伤害"] = "特攻伤害加持",
                ["极-伤害叠加"] = "极·伤害叠加",
                ["极-灵活身法"] = "极·灵活身法",
                ["极-生命凝聚"] = "极·生命凝聚",
                ["极-急救措施"] = "极·急救措施",
                ["极-生命波动"] = "极·生命波动",
                ["极-生命汲取"] = "极·生命吸取",
                ["极-全队幸暴"] = "极·全队幸暴",
                ["极-绝境守护"] = "极·绝境守护"
            };

        public static IReadOnlyList<ModuleEffectInfo> All => AllInternal;

        public static IReadOnlyList<string> AllNames { get; } =
            AllInternal.Select(item => item.Name).ToArray();

        public static ModuleEffectInfo? Get(int effectId) =>
            ByIdInternal.TryGetValue(effectId, out var info) ? info : null;

        public static bool TryGet(int effectId, out ModuleEffectInfo info) =>
            ByIdInternal.TryGetValue(effectId, out info!);

        public static ModuleEffectInfo? GetByName(string? name) =>
            TryGetByName(name, out var info) ? info : null;

        public static bool TryGetByName(string? name, out ModuleEffectInfo info)
        {
            info = null!;
            if (string.IsNullOrWhiteSpace(name)) return false;
            var trimmed = name.Trim();
            if (TryResolveAlias(trimmed, out var canonical))
            {
                trimmed = canonical;
            }
            return ByNameInternal.TryGetValue(trimmed, out info!);
        }

        public static string NormalizeName(string? name, string fallback)
        {
            if (string.IsNullOrWhiteSpace(name)) return fallback;
            var trimmed = name.Trim();
            return TryResolveAlias(trimmed, out var canonical) ? canonical : trimmed;
        }

        public static string GetDisplayName(string? name, string fallback)
        {
            if (TryGetByName(name, out var info)) return info.Name;
            return string.IsNullOrWhiteSpace(name) ? fallback : name.Trim();
        }

        public static int GetIconNumber(int effectId, int fallback = 1) =>
            ByIdInternal.TryGetValue(effectId, out var info) ? info.IconNumber : fallback;

        public static string GetIconUri(int effectId, int fallback = 1) =>
            $"pack://application:,,,/Assets/ModuleEffects/mod_effect_icon_{GetIconNumber(effectId, fallback):000}.png";

        public static string GetIconUriByName(string? name)
        {
            if (TryGetByName(name, out var info)) return info.IconUri;
            return $"pack://application:,,,/Assets/ModuleEffects/mod_effect_icon_{GetIconNumber(0, 11):000}.png";
        }

        private static bool TryResolveAlias(string name, out string canonical)
        {
            if (LegacyNameAliases.TryGetValue(name, out canonical!)) return true;
            canonical = name;
            return false;
        }

        private static ModuleEffectInfo Create(
            int effectId,
            string name,
            string categoryName,
            int effectType,
            int iconNumber,
            bool isExtreme) =>
            new(effectId, name, categoryName, effectType, iconNumber, isExtreme);
    }
}