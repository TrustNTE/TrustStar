using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.Services.ModuleOptimizer
{
    public static class ModuleCatalog
    {
        public const int BasicAttack = 5500101;
        public const int HighPerformanceAttack = 5500102;
        public const int ExcellentAttack = 5500103;
        public const int ExcellentAttackPreferred = 5500104;
        public const int BasicHealing = 5500201;
        public const int HighPerformanceHealing = 5500202;
        public const int ExcellentHealing = 5500203;
        public const int ExcellentHealingPreferred = 5500204;
        public const int BasicProtection = 5500301;
        public const int HighPerformanceProtection = 5500302;
        public const int ExcellentProtection = 5500303;
        public const int ExcellentProtectionPreferred = 5500304;

        public const int StrengthBoost = 1110;
        public const int AgilityBoost = 1111;
        public const int IntelligenceBoost = 1112;
        public const int SpecialAttackDamage = 1113;
        public const int EliteStrike = 1114;
        public const int SpecialHealingBoost = 1205;
        public const int ExpertHealingBoost = 1206;
        public const int MagicResistance = 1307;
        public const int PhysicalResistance = 1308;
        public const int CastingFocus = 1407;
        public const int AttackSpeedFocus = 1408;
        public const int CriticalFocus = 1409;
        public const int LuckFocus = 1410;
        public const int ExtremeDamageStack = 2104;
        public const int ExtremeFlexibleMovement = 2105;
        public const int ExtremeLifeConvergence = 2204;
        public const int ExtremeEmergencyMeasures = 2205;
        public const int ExtremeDesperateGuardian = 2304;
        public const int ExtremeLifeFluctuation = 2404;
        public const int ExtremeLifeDrain = 2405;
        public const int ExtremeTeamCrit = 2406;

        private static readonly int[] AttrThresholds = [1, 4, 8, 12, 16, 20];
        private static readonly int[] BasicAttrPower = [7, 14, 29, 44, 167, 254];
        private static readonly int[] SpecialAttrPower = [14, 29, 59, 89, 298, 448];

        private static readonly int[] TotalAttrPower =
        [
            0, 5, 11, 17, 23, 29, 34, 40, 46, 52, 58, 64, 69, 75, 81, 87, 93, 99, 104, 110, 116,
            122, 128, 133, 139, 145, 151, 157, 163, 168, 174, 180, 186, 192, 198, 203, 209, 215, 221, 227, 233,
            238, 244, 250, 256, 262, 267, 273, 279, 285, 291, 297, 302, 308, 314, 320, 326, 332, 337, 343, 349,
            355, 361, 366, 372, 378, 384, 390, 396, 401, 407, 413, 419, 425, 431, 436, 442, 448, 454, 460, 466,
            471, 477, 483, 489, 495, 500, 506, 512, 518, 524, 530, 535, 541, 547, 553, 559, 565, 570, 576, 582,
            588, 594, 599, 605, 611, 617, 623, 629, 634, 640, 646, 652, 658, 664, 669, 675, 681, 687, 693, 699
        ];

        private static readonly IReadOnlyDictionary<int, string> ModuleNamesInternal = new Dictionary<int, string>
        {
            [BasicAttack] = "基础攻击",
            [HighPerformanceAttack] = "高性能攻击",
            [ExcellentAttack] = "卓越攻击",
            [ExcellentAttackPreferred] = "卓越攻击-优选",
            [BasicHealing] = "基础治疗",
            [HighPerformanceHealing] = "高性能治疗",
            [ExcellentHealing] = "卓越辅助",
            [ExcellentHealingPreferred] = "卓越辅助-优选",
            [BasicProtection] = "基础防护",
            [HighPerformanceProtection] = "高性能守护",
            [ExcellentProtection] = "卓越守护",
            [ExcellentProtectionPreferred] = "卓越守护-优选"
        };

        private static readonly IReadOnlyDictionary<int, string> AttrNamesInternal =
            ModuleEffectCatalog.All.ToDictionary(item => item.EffectId, item => item.Name);

        private static readonly IReadOnlyDictionary<string, int> AttrIdsInternal =
            AttrNamesInternal.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);

        private static readonly IReadOnlyDictionary<string, string> AttrEnglishAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Strength Boost"] = "力量加持",
            ["Agility Boost"] = "敏捷加持",
            ["Intellect Boost"] = "智力加持",
            ["Special Attack"] = "特攻伤害加持",
            ["Elite Strike"] = "精英打击",
            ["Healing Boost"] = "特攻治疗加持",
            ["Healing Enhance"] = "专精治疗加持",
            ["Cast Focus"] = "施法专注",
            ["Attack SPD"] = "攻速专注",
            ["Crit Focus"] = "暴击专注",
            ["Luck Focus"] = "幸运专注",
            ["Resistance"] = "抵御魔法",
            ["Armor"] = "抵御物理",
            ["DMG Stack"] = "极·伤害叠加",
            ["Agile"] = "极·灵活身法",
            ["Life Condense"] = "极·生命凝聚",
            ["First Aid"] = "极·急救措施",
            ["Life Wave"] = "极·生命波动",
            ["Life Steal"] = "极·生命吸取",
            ["Team Luck&Crit"] = "极·全队幸暴",
            ["Final Protection"] = "极·绝境守护"
        };

        private static readonly IReadOnlyDictionary<int, ModuleCategory> ModuleCategoriesInternal = new Dictionary<int, ModuleCategory>
        {
            [BasicAttack] = ModuleCategory.Attack,
            [HighPerformanceAttack] = ModuleCategory.Attack,
            [ExcellentAttack] = ModuleCategory.Attack,
            [ExcellentAttackPreferred] = ModuleCategory.Attack,
            [BasicProtection] = ModuleCategory.Guardian,
            [HighPerformanceProtection] = ModuleCategory.Guardian,
            [ExcellentProtection] = ModuleCategory.Guardian,
            [ExcellentProtectionPreferred] = ModuleCategory.Guardian,
            [BasicHealing] = ModuleCategory.Support,
            [HighPerformanceHealing] = ModuleCategory.Support,
            [ExcellentHealing] = ModuleCategory.Support,
            [ExcellentHealingPreferred] = ModuleCategory.Support
        };

        private static readonly IReadOnlySet<int> SpecialAttrIdsInternal = new HashSet<int>
        {
            ExtremeDamageStack,
            ExtremeFlexibleMovement,
            ExtremeLifeConvergence,
            ExtremeEmergencyMeasures,
            ExtremeLifeFluctuation,
            ExtremeLifeDrain,
            ExtremeTeamCrit,
            ExtremeDesperateGuardian
        };

        private static readonly IReadOnlySet<string> SpecialAttrNamesInternal = new HashSet<string>(
            SpecialAttrIdsInternal.Select(id => AttrNamesInternal[id]),
            StringComparer.Ordinal);

        public static IReadOnlyList<string> AllAttrNames { get; } = AttrNamesInternal.Values.ToArray();

        public static string GetModuleName(int configId) =>
            ModuleNamesInternal.TryGetValue(configId, out var name) ? name : $"未知模组({configId})";

        public static string GetAttrName(int attrId) =>
            AttrNamesInternal.TryGetValue(attrId, out var name) ? name : $"未知属性({attrId})";

        public static ModuleCategory GetModuleCategory(int configId) =>
            ModuleCategoriesInternal.TryGetValue(configId, out var category) ? category : ModuleCategory.Attack;

        public static string GetCategoryName(ModuleCategory category) => category switch
        {
            ModuleCategory.Attack => "攻击",
            ModuleCategory.Guardian => "守护",
            ModuleCategory.Support => "辅助",
            ModuleCategory.All => "全部",
            _ => "全部"
        };

        public static string NormalizeAttributeName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            var trimmed = name.Trim();
            if (ModuleEffectCatalog.TryGetByName(trimmed, out var info)) return info.Name;
            if (AttrEnglishAliases.TryGetValue(trimmed, out var mapped)) return mapped;
            return ModuleEffectCatalog.NormalizeName(trimmed, trimmed);
        }

        public static bool TryGetAttrId(string? name, out int attrId)
        {
            var normalized = NormalizeAttributeName(name);
            if (!string.IsNullOrEmpty(normalized) && AttrIdsInternal.TryGetValue(normalized, out attrId))
            {
                return true;
            }
            attrId = 0;
            return false;
        }

        public static bool IsSpecialAttrName(string name) => SpecialAttrNamesInternal.Contains(name);

        public static int ComputeScore(IReadOnlyDictionary<string, int> attrBreakdown)
        {
            var thresholdPower = 0;
            var totalAttrValue = 0;
            foreach (var (attrName, attrValue) in attrBreakdown)
            {
                totalAttrValue += attrValue;
                var level = 0;
                for (var i = 0; i < AttrThresholds.Length; i++)
                {
                    if (attrValue >= AttrThresholds[i])
                    {
                        level = i + 1;
                    }
                    else
                    {
                        break;
                    }
                }
                if (level <= 0) continue;
                thresholdPower += IsSpecialAttrName(attrName)
                    ? SpecialAttrPower[level - 1]
                    : BasicAttrPower[level - 1];
            }

            var totalPower = totalAttrValue <= 0
                ? 0
                : TotalAttrPower[Math.Min(totalAttrValue, TotalAttrPower.Length - 1)];
            return thresholdPower + totalPower;
        }

        public static IReadOnlyDictionary<string, int> BuildAttrBreakdown(IEnumerable<GameModule> modules)
        {
            var breakdown = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var module in modules)
            {
                foreach (var part in module.Parts)
                {
                    var name = NormalizeAttributeName(part.Name);
                    if (string.IsNullOrEmpty(name)) name = GetAttrName(part.Id);
                    breakdown[name] = breakdown.TryGetValue(name, out var current)
                        ? current + part.Value
                        : part.Value;
                }
            }
            return breakdown;
        }
    }
}