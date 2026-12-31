using System.Threading;
using System.Threading.Tasks;
using TrustStar.Models.AdventureIndex;

namespace TrustStar.Services.Interfaces
{
    /// <summary>冒险索引各玩法模块的统一启动/停止契约。</summary>
    public interface IAdventureModuleService
    {
        AdventureModuleId ModuleId { get; }
        string DisplayName { get; }
        bool IsRunning { get; }

        /// <summary>启动模块；返回 true 表示已实际启动，false 表示该玩法暂未接入。</summary>
        Task<bool> StartAsync(CancellationToken cancellationToken = default);

        /// <summary>停止模块。</summary>
        Task StopAsync(CancellationToken cancellationToken = default);
    }
}
