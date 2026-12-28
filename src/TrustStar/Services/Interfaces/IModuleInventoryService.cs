using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.Services.Interfaces
{
    public interface IModuleInventoryService
    {
        ModuleInventorySnapshot? Current { get; }
        string StatusText { get; }
        event Action? InventoryChanged;
    }
}