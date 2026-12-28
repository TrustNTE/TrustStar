using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.Models.ModuleOptimizer
{
    /// <summary>某个天赋阶段/职业流派对应的模组推荐词条（数据来自 TalentStageTable）。</summary>
    public sealed record SchoolModuleRecommendation(
        int StageId,
        int ProfessionId,
        string ProfessionName,
        int SchoolId,
        string SchoolName,
        int TalentStage,
        IReadOnlyList<ModuleEffectInfo> Effects)
    {
        public string Title
        {
            get
            {
                string profession = ProfessionName.Trim();
                string school = SchoolName.Trim();
                if (profession.Length > 0 && school.Length > 0) return $"{profession} · {school}";
                return profession.Length > 0 ? profession : school;
            }
        }

        public string Summary => Effects.Count > 0
            ? "推荐：" + string.Join("、", Effects.Select(item => item.Name))
            : "当前流派暂无模组推荐数据";
    }
}