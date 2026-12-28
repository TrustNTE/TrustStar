namespace TrustStar.Models.ModuleOptimizer
{
    public sealed class ModuleOptimizationResult
    {
        public IReadOnlyList<ModuleOptimizationSolution> Solutions { get; init; } = Array.Empty<ModuleOptimizationSolution>();
        public int TotalModules { get; init; }
        public int FilteredModules { get; init; }
        public int CandidateModules { get; init; }
        public string Strategy { get; init; } = string.Empty;
        public string Message { get; init; } = string.Empty;
        public TimeSpan Elapsed { get; init; }
        public bool CudaAvailable { get; init; }
        public bool OpenClAvailable { get; init; }
    }
}