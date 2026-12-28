using System.IO;
using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.Services.ModuleOptimizer
{
    /// <summary>
    /// 职业流派 → 模组推荐词条目录。
    /// 数据由当前客户端 TalentStageTable 全量解包生成（Assets/Data/module_recommendations.json），
    /// 按玩家天赋阶段 ID 优先匹配，只有流派 ID 时按流派 ID 回退匹配。
    /// </summary>
    public static class ModuleRecommendationCatalog
    {
        private static readonly IReadOnlyDictionary<int, SchoolModuleRecommendation> ByStageId;
        private static readonly IReadOnlyDictionary<int, SchoolModuleRecommendation> BySchoolId;
        private static readonly IReadOnlyDictionary<int, IReadOnlyList<SchoolModuleRecommendation>> ByProfession;

        static ModuleRecommendationCatalog()
        {
            var all = Load();
            ByStageId = all.ToDictionary(item => item.StageId);
            var schools = all
                .Where(item => item.SchoolId > 0)
                .GroupBy(item => item.SchoolId)
                .Select(group => group.OrderByDescending(item => item.TalentStage).ThenBy(item => item.StageId).First())
                .ToArray();
            BySchoolId = schools.ToDictionary(item => item.SchoolId);
            ByProfession = schools
                .GroupBy(item => item.ProfessionId)
                .Where(group => group.Key > 0)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<SchoolModuleRecommendation>)group.OrderBy(item => item.SchoolId).ToArray());
        }

        public static IReadOnlyCollection<SchoolModuleRecommendation> All => ByStageId.Values.ToArray();

        /// <summary>可识别的主流派数量（9 个职业 × 2 个转职流派 = 18）。</summary>
        public static int SchoolCount => BySchoolId.Count;

        /// <summary>有流派推荐数据的职业数量。</summary>
        public static int ProfessionCount => ByProfession.Count;

        /// <summary>返回某职业的两个流派（按游戏内流派页签顺序：SchoolId 升序）。</summary>
        public static IReadOnlyList<SchoolModuleRecommendation> GetSchoolsByProfession(int professionId) =>
            ByProfession.TryGetValue(professionId, out var schools) ? schools : Array.Empty<SchoolModuleRecommendation>();

        /// <summary>
        /// 解析推荐词条：优先精确匹配阶段 ID；阶段未知或一阶时按流派 ID 回退。
        /// 未匹配返回 null，不做任何职业/流派兜底。
        /// </summary>
        public static SchoolModuleRecommendation? Resolve(int? stageCfgId, int? schoolId)
        {
            if (stageCfgId is > 0 && ByStageId.TryGetValue(stageCfgId.Value, out var byStage))
                return byStage;
            if (schoolId is > 0 && BySchoolId.TryGetValue(schoolId.Value, out var bySchool))
                return bySchool;
            return null;
        }

        private static List<SchoolModuleRecommendation> Load()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Data", "module_recommendations.json");
            var result = new List<SchoolModuleRecommendation>();
            if (!File.Exists(path)) return result;

            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("stages", out var stages) || stages.ValueKind != System.Text.Json.JsonValueKind.Object)
                    return result;

                foreach (var prop in stages.EnumerateObject())
                {
                    if (!int.TryParse(prop.Name, out int stageId) || prop.Value.ValueKind != System.Text.Json.JsonValueKind.Object)
                        continue;
                    var value = prop.Value;
                    int professionId = ReadInt(value, "professionId");
                    int schoolId = ReadInt(value, "schoolId");
                    int talentStage = ReadInt(value, "talentStage");
                    string professionName = ReadString(value, "professionName");
                    string schoolName = ReadString(value, "schoolName");
                    var effects = new List<ModuleEffectInfo>();
                    if (value.TryGetProperty("recommendedEffectIds", out var ids) && ids.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        foreach (var idElement in ids.EnumerateArray())
                        {
                            if (!idElement.TryGetInt32(out int effectId)) continue;
                            var effect = ModuleEffectCatalog.Get(effectId);
                            if (effect != null) effects.Add(effect);
                        }
                    }

                    if (effects.Count == 0) continue;
                    result.Add(new SchoolModuleRecommendation(stageId, professionId, professionName, schoolId, schoolName, talentStage, effects));
                }
            }
            catch
            {
                // 数据文件损坏时按无推荐处理，界面显示等待/暂无推荐，不影响计算功能。
            }

            return result;
        }

        private static int ReadInt(System.Text.Json.JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var value) && value.TryGetInt32(out int result) ? result : 0;

        private static string ReadString(System.Text.Json.JsonElement obj, string name) =>
            obj.TryGetProperty(name, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
    }
}