using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.Services.Interfaces
{
    public sealed record NativeModuleSolution(int Score, IReadOnlyList<int> ModuleIndices);

    public interface IModuleOptimizerNative
    {
        bool IsCudaAvailable { get; }
        bool IsOpenClAvailable { get; }

        IReadOnlyList<NativeModuleSolution> Enumerate(
            IReadOnlyList<GameModule> modules,
            IReadOnlySet<int> targetAttributes,
            IReadOnlySet<int> excludeAttributes,
            IReadOnlyDictionary<int, int> minAttrRequirements,
            int maxSolutions,
            int maxWorkers,
            int combinationSize);

        IReadOnlyList<NativeModuleSolution> BeamSearch(
            IReadOnlyList<GameModule> modules,
            IReadOnlySet<int> targetAttributes,
            IReadOnlySet<int> excludeAttributes,
            IReadOnlyDictionary<int, int> minAttrRequirements,
            int maxSolutions,
            int beamWidth,
            int expandPerState,
            int combinationSize,
            int maxWorkers);
    }
}