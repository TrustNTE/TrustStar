using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace TrustStar.Services.Automation
{
    /// <summary>运行中任务登记表：记录占用任务车道的用户级任务，便于统一停止。</summary>
    public static class TaskRuntimeRegistry
    {
        public interface ITaskRuntime
        {
            string TaskName { get; }
            Task StopAsync(TimeSpan timeout);
            bool TryStart();
        }

        private static readonly List<ITaskRuntime> Running = new();
        private static readonly object Sync = new();

        /// <summary>账本变化事件：注册/注销时触发。</summary>
        public static event Action? Changed;

        public static int Count { get { lock (Sync) return Running.Count; } }

        public static void Register(ITaskRuntime t)
        {
            lock (Sync) { if (!Running.Contains(t)) Running.Add(t); }
            Changed?.Invoke();
        }

        public static void Unregister(ITaskRuntime t)
        {
            lock (Sync) Running.Remove(t);
            Changed?.Invoke();
        }

        public static ITaskRuntime[] Snapshot()
        {
            lock (Sync) return Running.ToArray();
        }

        public static async Task StopAllAsync(TimeSpan timeoutPerTask)
        {
            ITaskRuntime[] snapshot;
            lock (Sync) snapshot = Running.ToArray();
            foreach (var t in snapshot)
            {
                try { await t.StopAsync(timeoutPerTask); } catch { }
            }
        }

        /// <summary>有界确认：所有任务真正退出（账本清空）才返回 true。</summary>
        public static async Task<bool> WaitAllStoppedAsync(TimeSpan timeout)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                lock (Sync) { if (Running.Count == 0) return true; }
                await Task.Delay(100).ConfigureAwait(false);
            }
            lock (Sync) return Running.Count == 0;
        }
    }
}