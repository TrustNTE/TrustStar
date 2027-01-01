using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TrustStar.Models.AdventureIndex;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>冒险索引总服务：按模块 ID 分发到各自模块服务（不稳定空间 / 自动钓鱼 / 任务追踪 / 自动采集 / 首领讨伐）。</summary>
    public sealed class AdventureIndexService : IAdventureIndexService
    {
        private readonly Dictionary<AdventureModuleId, IAdventureModuleService> _modules;

        public AdventureIndexService(IEnumerable<IAdventureModuleService> modules)
        {
            ArgumentNullException.ThrowIfNull(modules);
            _modules = new Dictionary<AdventureModuleId, IAdventureModuleService>();
            foreach (var module in modules)
            {
                if (module == null) continue;
                if (!Enum.IsDefined(module.ModuleId))
                    throw new ArgumentOutOfRangeException(nameof(modules), module.ModuleId, "未知的冒险索引模块。");
                if (!_modules.TryAdd(module.ModuleId, module))
                    throw new InvalidOperationException($"冒险索引模块重复注册：{module.ModuleId}");
            }
        }

        public Task<bool> StartAsync(AdventureModuleId moduleId, CancellationToken cancellationToken = default)
        {
            var module = Resolve(moduleId);
            cancellationToken.ThrowIfCancellationRequested();
            return module.StartAsync(cancellationToken);
        }

        public Task StopAsync(AdventureModuleId moduleId, CancellationToken cancellationToken = default)
        {
            var module = Resolve(moduleId);
            cancellationToken.ThrowIfCancellationRequested();
            return module.StopAsync(cancellationToken);
        }

        private IAdventureModuleService Resolve(AdventureModuleId moduleId)
        {
            if (!Enum.IsDefined(moduleId))
                throw new ArgumentOutOfRangeException(nameof(moduleId), moduleId, "未知的冒险索引模块。");
            if (!_modules.TryGetValue(moduleId, out var module))
                throw new InvalidOperationException($"冒险索引模块未注册：{moduleId}");
            return module;
        }
    }
}
