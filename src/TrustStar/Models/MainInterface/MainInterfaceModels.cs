namespace TrustStar.Models.MainInterface
{
    /// <summary>
    /// 主界面判断用到的模板 ID（顺序与模板表一致）。
    /// </summary>
    public enum MainInterfaceTemplateId
    {
        /// <summary>三个点。</summary>
        ThreeDots,

        /// <summary>游泳。</summary>
        Swim,

        /// <summary>追中的任务。</summary>
        TrackQuest,

        /// <summary>四个格子。</summary>
        FourGrids,

        /// <summary>玩家编号。</summary>
        PlayerId,

        /// <summary>长安导航。</summary>
        ChanganNav,
    }

    /// <summary>单个模板的判断结果。</summary>
    public sealed record MainInterfaceTemplateResult(
        MainInterfaceTemplateId Id,
        string DisplayName,
        string FileName,
        bool TemplateAvailable,
        bool Found,
        double BestScore,
        int CenterX,
        int CenterY,
        bool WholeWindow);

    /// <summary>
    /// 一次主界面判断的完整结果：6 个模板中任意 3 个命中即 <see cref="IsMainInterface"/> 为 true。
    /// </summary>
    public sealed class MainInterfaceJudgeResult
    {
        /// <summary>判定为主界面所需的命中模板数：3。</summary>
        public const int RequiredHitCount = 3;

        /// <summary>是否判定玩家在主界面（命中数 ≥ 3）。</summary>
        public bool IsMainInterface { get; init; }

        /// <summary>已命中模板数。</summary>
        public int HitCount { get; init; }

        /// <summary>
        /// 本次实际参与判断的模板结果。
        /// IsMainInterface 短路时可能少于 6 个；Judge 为全部 6 个。
        /// </summary>
        public IReadOnlyList<MainInterfaceTemplateResult> Templates { get; init; } = Array.Empty<MainInterfaceTemplateResult>();

        /// <summary>是否因为已达到 3 个命中而提前结束（未继续检查剩余模板）。</summary>
        public bool ShortCircuited { get; init; }
    }
}