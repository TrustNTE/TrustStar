namespace TrustStar.Models.ModuleOptimizer
{
    public sealed class ModuleOptimizationSolution
    {
        public int Rank { get; init; }
        public int Score { get; init; }
        public IReadOnlyList<GameModule> Modules { get; init; } = Array.Empty<GameModule>();
        public IReadOnlyDictionary<string, int> AttrBreakdown { get; init; } = new Dictionary<string, int>();

        public int TotalAttrValue => AttrBreakdown.Values.Sum();

        public string AttrSummary => AttrBreakdown.Count == 0
            ? "-"
            : string.Join(" / ", AttrBreakdown
                .OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}+{pair.Value}"));

        public string ModuleNamesSummary => string.Join("、", Modules.Select(module => module.Name));
    }
}