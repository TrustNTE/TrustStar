namespace TrustStar.Models
{
    /// <summary>抓包统计中识别出的当前玩家身份快照（职业、流派、天赋阶段）。</summary>
    public sealed record PlayerIdentitySnapshot(
        long Uid,
        string? Name,
        int ProfessionId,
        string? ProfessionName,
        int StageCfgId,
        int SchoolId,
        string? SchoolName,
        bool SchoolInferred);
}