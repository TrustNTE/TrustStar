using TrustStar.Models.ModuleOptimizer;
using TrustStar.Services.ModuleOptimizer;

namespace TrustStar.ViewModels.ModuleCalculator
{
    public sealed class ModuleSolutionModuleViewModel
    {
        public int Index { get; init; }
        public string Name { get; init; } = string.Empty;
        public string QualityText { get; init; } = string.Empty;
        public IReadOnlyList<ModulePartDisplayViewModel> Parts { get; init; } = Array.Empty<ModulePartDisplayViewModel>();
        public int TotalValue { get; init; }
    }

    public sealed class ModuleSolutionAttrViewModel
    {
        public string Name { get; init; } = string.Empty;
        public int Value { get; init; }
        public string IconUri { get; init; } = string.Empty;
        public bool IsRecommended { get; init; }
        public string ValueText => $"+{Value}";
    }

    public sealed class ModuleSolutionRowViewModel
    {
        public int Rank { get; init; }
        public int Score { get; init; }
        public IReadOnlyList<ModuleSolutionModuleViewModel> Modules { get; init; } = Array.Empty<ModuleSolutionModuleViewModel>();
        public IReadOnlyList<ModuleSolutionAttrViewModel> Attributes { get; init; } = Array.Empty<ModuleSolutionAttrViewModel>();
        public string ModulesDisplay { get; init; } = string.Empty;
        public string AttrDisplay { get; init; } = string.Empty;
        public int TotalAttrValue { get; init; }

        public static ModuleSolutionRowViewModel FromSolution(ModuleOptimizationSolution solution, IReadOnlySet<int>? recommendedEffectIds = null)
        {
            var modules = solution.Modules.Select((module, index) => new ModuleSolutionModuleViewModel
            {
                Index = index + 1,
                Name = module.Name,
                QualityText = module.Quality > 0 ? $"品质 {module.Quality}" : "品质 -",
                Parts = module.Parts.Select(part => ModulePartDisplayViewModel.FromPart(part, recommendedEffectIds)).ToArray(),
                TotalValue = module.TotalValue
            }).ToArray();

            var attributes = solution.AttrBreakdown
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair =>
                {
                    var info = ModuleEffectCatalog.GetByName(pair.Key);
                    return new ModuleSolutionAttrViewModel
                    {
                        Name = info?.Name ?? pair.Key,
                        Value = pair.Value,
                        IconUri = info?.IconUri ?? ModuleEffectCatalog.GetIconUriByName(pair.Key),
                        IsRecommended = info != null && recommendedEffectIds?.Contains(info.EffectId) == true
                    };
                }).ToArray();

            var modulesDisplay = string.Join(Environment.NewLine, solution.Modules.Select((module, index) =>
                $"{index + 1}. {module.Name}：{module.PartsSummary}"));

            return new ModuleSolutionRowViewModel
            {
                Rank = solution.Rank,
                Score = solution.Score,
                Modules = modules,
                Attributes = attributes,
                ModulesDisplay = modulesDisplay,
                AttrDisplay = solution.AttrSummary,
                TotalAttrValue = solution.TotalAttrValue
            };
        }
    }
}