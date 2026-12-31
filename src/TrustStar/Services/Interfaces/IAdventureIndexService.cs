using System;
using System.Threading;
using System.Threading.Tasks;
using TrustStar.Models.AdventureIndex;

namespace TrustStar.Services.Interfaces
{
    /// <summary>冒险索引玩法服务占位契约：当前仅提供 UI 启动入口，具体玩法流程待接入。</summary>
    public interface IAdventureIndexService
    {
        /// <summary>启动指定玩法模块；返回 true 表示已实际启动。</summary>
        Task<bool> StartAsync(AdventureModuleId moduleId, CancellationToken cancellationToken = default);

        /// <summary>停止指定玩法模块。</summary>
        Task StopAsync(AdventureModuleId moduleId, CancellationToken cancellationToken = default);
    }
}
