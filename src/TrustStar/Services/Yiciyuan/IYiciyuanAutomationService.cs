using TrustStar.Models.Yiciyuan;

namespace TrustStar.Services.Yiciyuan
{
    /// <summary>
    /// 游星岛 · 异次元惩戒自动化服务：
    /// 判位（1A / 2A / 3A）→ 地图导航到 NPC 咪夏 → 按 F 报名 → 等 0x05 进场 → 走到木桩 → 等开局
    /// → 战斗（技能 1/2 冷却好就放，否则左键；静默挂机不攻击）→ 等 1004454/0x05 出场 → 150s 冷却 → 循环。
    /// </summary>
    public interface IYiciyuanAutomationService
    {
        /// <summary>是否正在运行。</summary>
        bool IsRunning { get; }

        /// <summary>当前状态快照（含实时计算的冷却剩余）。</summary>
        YiciyuanSnapshot Snapshot { get; }

        /// <summary>状态 / 快照变化（可能来自后台循环线程，UI 自行切线程）。</summary>
        event Action? SnapshotChanged;

        /// <summary>启动自动化（已运行则忽略）。</summary>
        void Start();

        /// <summary>停止自动化并复位；reason 写入快照的 LastMessage。</summary>
        void Stop(string reason);
    }
}