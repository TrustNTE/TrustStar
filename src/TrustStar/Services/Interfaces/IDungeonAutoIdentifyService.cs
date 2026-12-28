using TrustStar.Models.DungeonMonitor;
using TrustStar.Models.PlayerState;

namespace TrustStar.Services.Interfaces
{
    /// <summary>自动识别副本的结果：命中哪个副本方案、依据的场景名/场景 ID、匹配方式（仅用于 DEBUG 日志）。</summary>
    public sealed class DungeonIdentificationResult
    {
        public DungeonProfile Profile { get; init; } = null!;
        public string SceneName { get; init; } = string.Empty;
        public int SceneId { get; init; }
        public string MatchReason { get; init; } = string.Empty;
    }

    /// <summary>
    /// 智能播报模式的副本自动识别：根据抓包自身场景属性（场景 ID / 场景名）匹配 Dungeons 下的副本方案。
    /// 副本场景才会命中；大世界、家园、协会场景返回 null。
    /// </summary>
    public interface IDungeonAutoIdentifyService
    {
        DungeonIdentificationResult? Identify(PlayerStateSnapshot state);
    }
}