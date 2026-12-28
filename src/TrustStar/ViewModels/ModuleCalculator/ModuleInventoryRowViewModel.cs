using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.ViewModels.ModuleCalculator
{
    public sealed class ModuleInventoryRowViewModel
    {
        public int Index { get; init; }
        public string Name { get; init; } = string.Empty;
        public int QualityLevel { get; init; }
        public string QualityText { get; init; } = string.Empty;
        public IReadOnlyList<ModulePartDisplayViewModel> Parts { get; init; } = Array.Empty<ModulePartDisplayViewModel>();
        public string PartsDisplay { get; init; } = string.Empty;
        public int TotalValue { get; init; }
        public long Uuid { get; init; }

        public static ModuleInventoryRowViewModel FromModule(GameModule module, int index) => new()
        {
            Index = index,
            Name = module.Name,
            QualityLevel = module.Quality,
            QualityText = module.Quality > 0 ? $"品质 {module.Quality}" : "品质 -",
            Parts = module.Parts.Select(part => ModulePartDisplayViewModel.FromPart(part)).ToArray(),
            PartsDisplay = module.PartsSummary,
            TotalValue = module.TotalValue,
            Uuid = module.Uuid
        };
    }
}