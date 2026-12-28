using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.ViewModels.ModuleCalculator
{
    public sealed record ModuleCategoryOption(string DisplayName, ModuleCategory Category);

    public sealed record CombinationSizeOption(int Value, string DisplayName);
}