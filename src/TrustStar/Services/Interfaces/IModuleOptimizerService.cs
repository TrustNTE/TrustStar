using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.Services.Interfaces
{
    public interface IModuleOptimizerService
    {
        bool IsCudaAvailable { get; }
        bool IsOpenClAvailable { get; }

        Task<ModuleOptimizationResult> OptimizeAsync(
            IReadOnlyList<GameModule> modules,
            ModuleOptimizationRequest request,
            CancellationToken cancellationToken = default);
    }
}