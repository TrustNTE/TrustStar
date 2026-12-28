namespace TrustStar.Models.ModuleOptimizer
{
    public sealed record GameModule(
        string Name,
        int ConfigId,
        long Uuid,
        int Quality,
        IReadOnlyList<GameModulePart> Parts)
    {
        public int TotalValue => Parts.Sum(part => part.Value);

        public string PartsSummary => Parts.Count == 0
            ? "无词条"
            : string.Join(" / ", Parts.Select(part => $"{part.Name}+{part.Value}"));
    }
}