using TrustStar.Models.ModuleOptimizer;
using TrustStar.Services.ModuleOptimizer;

namespace TrustStar.ViewModels.ModuleCalculator
{
    public sealed class ModulePartDisplayViewModel
    {
        public int EffectId { get; init; }
        public string Name { get; init; } = string.Empty;
        public int Value { get; init; }
        public string IconUri { get; init; } = string.Empty;
        public bool IsExtreme { get; init; }
        public bool IsRecommended { get; init; }
        public string ValueText => $"+{Value}";
        public string CompactText => $"{Name} +{Value}";

        public static ModulePartDisplayViewModel FromPart(GameModulePart part, IReadOnlySet<int>? recommendedEffectIds = null)
        {
            var info = ModuleEffectCatalog.Get(part.Id);
            var name = info?.Name ?? ModuleCatalog.NormalizeAttributeName(part.Name);
            if (string.IsNullOrWhiteSpace(name)) name = ModuleCatalog.GetAttrName(part.Id);
            return new ModulePartDisplayViewModel
            {
                EffectId = part.Id,
                Name = name,
                Value = part.Value,
                IconUri = info?.IconUri ?? ModuleEffectCatalog.GetIconUriByName(name),
                IsExtreme = info?.IsExtreme ?? name.StartsWith("极·", StringComparison.Ordinal),
                IsRecommended = recommendedEffectIds?.Contains(part.Id) ?? false
            };
        }
    }
}