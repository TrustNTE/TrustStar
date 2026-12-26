using StarTrustDPS.Models.PlayerState;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 玩家当前状态服务：把抓包层的自身坐标、场景属性与场景目录合成为只读快照。
    /// 其他模块可直接读取 Current/GetCurrent，或订阅 StateChanged 获取更新。
    /// </summary>
    public interface IPlayerStateService
    {
        /// <summary>最近一次状态快照（不可变对象，线程安全读取）。</summary>
        PlayerStateSnapshot Current { get; }

        /// <summary>快照变化（坐标、场景、分线、UID 任一更新；在抓包线程触发，订阅方自行切 UI 线程）。</summary>
        event Action<PlayerStateSnapshot>? StateChanged;

        PlayerStateSnapshot GetCurrent();

        /// <summary>日志行：阿斯特里斯1线 玩家当前坐标 X坐标216.3 Y坐标54.9 Z坐标200.1</summary>
        string FormatLogLine(PlayerStateSnapshot state);

        /// <summary>完整摘要：大世界 · 阿斯特里斯1线（场景ID 8） · 坐标 X=... Y=... Z=...</summary>
        string FormatSummary(PlayerStateSnapshot state);
    }
}