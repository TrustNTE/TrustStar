using System;
using System.Threading.Tasks;

namespace TrustStar.Services.Automation
{
    /// <summary>任务车道互斥协调器（单例）：启动用户级任务前，先有界停掉正在运行的调度器分组与其他用户级任务。</summary>
    public sealed class TaskLaneCoordinator
    {
        private SchedulerService? _scheduler;

        /// <summary>应用启动时调用一次，绑定调度器实例。</summary>
        public void Bind(SchedulerService scheduler)
        {
            _scheduler = scheduler;
        }

        /// <summary>“优先启动为准”：启动新任务前停止调度器分组与其他用户级任务。</summary>
        public async Task PreemptForUserTaskAsync()
        {
            if (_scheduler?.IsRunning == true)
            {
                try { _scheduler.Stop(); } catch { }
            }
            await TaskRuntimeRegistry.StopAllAsync(TimeSpan.FromSeconds(2));
        }
    }
}