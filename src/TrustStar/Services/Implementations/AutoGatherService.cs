using System;
using System.Threading;
using System.Threading.Tasks;
using TrustStar.Models.AdventureIndex;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>冒险索引 · 自动采集模块服务：玩法流程待接入，启动返回 false 让 UI 提示暂未开放。</summary>
    public sealed class AutoGatherService : IAdventureModuleService
    {
        public AdventureModuleId ModuleId => AdventureModuleId.AutoGather;
        public string DisplayName => "自动采集";
        public bool IsRunning => false;

        public Task<bool> StartAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(false);
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }
}
