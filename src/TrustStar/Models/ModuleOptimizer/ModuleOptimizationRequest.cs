namespace TrustStar.Models.ModuleOptimizer
{
    public sealed class ModuleOptimizationRequest
    {
        public ModuleCategory Category { get; init; } = ModuleCategory.Attack;
        public IReadOnlyList<string> TargetAttributes { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> ExcludeAttributes { get; init; } = Array.Empty<string>();
        public IReadOnlyDictionary<string, int> MinAttrSumRequirements { get; init; } = new Dictionary<string, int>();
        public int MatchCount { get; init; } = 1;
        public int CombinationSize { get; init; } = 5;
        public bool EnumerationMode { get; init; }
        public int TopN { get; init; } = 10;
    }
}