using TrustStar.Models;

namespace TrustStar.Services.Interfaces
{
    /// <summary>
    /// 战斗历史服务：自动归档每轮结束的战斗/打桩快照（场地 ID、Boss 名、玩家数据），
    /// 默认保留最近 5 份，超出后自动覆盖最旧一份，并持久化到本地 JSON。
    /// </summary>
    public interface IBattleHistoryService
    {
        /// <summary>历史记录变化（新归档或重新加载）；在触发线程回调，订阅方自行切 UI 线程。</summary>
        event Action? HistoryChanged;

        /// <summary>当前历史记录，新的在前，最多 MaxRecords 份。</summary>
        IReadOnlyList<BattleHistoryRecord> Records { get; }

        /// <summary>最多保留的历史份数（默认 5）。</summary>
        int MaxRecords { get; }

        /// <summary>重新从本地历史文件读取记录并触发 HistoryChanged（历史窗口“刷新”按钮使用）。</summary>
        void Reload();
    }
}
