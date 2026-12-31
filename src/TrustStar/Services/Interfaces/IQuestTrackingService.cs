using System;
using System.Threading;
using System.Threading.Tasks;
using TrustStar.Models.AdventureIndex;

namespace TrustStar.Services.Interfaces
{
    /// <summary>
    /// 冒险索引 · 任务追踪服务：
    /// 玩家手动加载解包任务库；抓包（0x15/0x16/0x4b/0x4c/0x4e）识别当前任务/步骤/赛季；
    /// 结合角色坐标计算到 NPC 目标的水平距离；启动后在主界面自动按住 V 键（默认 3 秒）追踪当前任务。
    /// </summary>
    public interface IQuestTrackingService : IAdventureModuleService, ICaptureBusinessModule, IDisposable
    {
        QuestTrackingSnapshot Snapshot { get; }

        /// <summary>快照变化（可能在抓包线程/后台线程触发，订阅方自行切 UI 线程）。</summary>
        event Action<QuestTrackingSnapshot>? SnapshotChanged;

        /// <summary>手动加载解包任务库（后台读取/解析 JSON）；返回加载结果。</summary>
        Task<QuestDatasetLoadResult> LoadDatasetAsync(CancellationToken cancellationToken = default);

        /// <summary>在已识别任务列表中手动切换当前任务；返回是否切换成功。</summary>
        bool SelectQuest(int questId);
    }
}
