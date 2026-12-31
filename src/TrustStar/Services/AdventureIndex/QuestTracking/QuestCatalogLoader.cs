using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using TrustStar.Models.AdventureIndex;

namespace TrustStar.Services.AdventureIndex
{
    /// <summary>解包任务库：S5 完整任务（步骤 + 目标 + NPC 坐标）与全量任务基础索引的合并结果。</summary>
    public sealed class QuestCatalog
    {
        private readonly Dictionary<int, QuestDefinition> _quests;

        internal QuestCatalog(Dictionary<int, QuestDefinition> quests, int s5QuestCount, int s5StepCount)
        {
            _quests = quests;
            S5QuestCount = s5QuestCount;
            S5StepCount = s5StepCount;
        }

        public int TotalQuestCount => _quests.Count;
        public int S5QuestCount { get; }
        public int S5StepCount { get; }

        public bool TryGet(int questId, out QuestDefinition definition) => _quests.TryGetValue(questId, out definition!);

        public IReadOnlyDictionary<int, QuestDefinition> All => _quests;
    }

    /// <summary>
    /// 读取并合并两份解包任务 JSON：
    /// - quests_s5_full.json：S5 赛季任务全量解包（80 个任务 / 598 个步骤 / NPC 实体坐标）
    /// - quests_all_basic.json：全部任务基础索引（1369 条，补全非 S5 任务名称与分类）
    /// 合并时 S5 完整任务优先，全量索引只补全 S5 里没有的任务。
    /// </summary>
    public static class QuestCatalogLoader
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        public static QuestCatalog LoadFromFiles(string s5JsonPath, string allBasicJsonPath)
        {
            if (!File.Exists(s5JsonPath)) throw new FileNotFoundException($"缺少 S5 任务解包数据：{s5JsonPath}", s5JsonPath);
            if (!File.Exists(allBasicJsonPath)) throw new FileNotFoundException($"缺少全量任务索引数据：{allBasicJsonPath}", allBasicJsonPath);
            return Parse(File.ReadAllText(s5JsonPath), File.ReadAllText(allBasicJsonPath));
        }

        public static QuestCatalog Parse(string s5Json, string allBasicJson)
        {
            if (string.IsNullOrWhiteSpace(s5Json)) throw new InvalidDataException("S5 任务解包数据为空。");
            if (string.IsNullOrWhiteSpace(allBasicJson)) throw new InvalidDataException("全量任务索引数据为空。");

            var s5Root = JsonSerializer.Deserialize<S5RootDto>(s5Json, JsonOptions)
                ?? throw new InvalidDataException("S5 任务解包数据格式无效。");
            if (s5Root.Tasks == null) throw new InvalidDataException("S5 任务解包数据缺少「任务」列表。");

            var allTasks = JsonSerializer.Deserialize<List<AllTaskDto>>(allBasicJson, JsonOptions)
                ?? throw new InvalidDataException("全量任务索引数据格式无效。");

            var quests = new Dictionary<int, QuestDefinition>();
            int s5QuestCount = 0, s5StepCount = 0;
            foreach (var dto in s5Root.Tasks)
            {
                if (dto == null || dto.QuestId <= 0) continue;
                var def = MapS5Task(dto);
                if (def.Steps.Count > 0)
                {
                    s5QuestCount++;
                    s5StepCount += def.Steps.Count;
                }
                quests[def.QuestId] = def;
            }

            foreach (var dto in allTasks)
            {
                if (dto == null || dto.QuestId <= 0 || quests.ContainsKey(dto.QuestId)) continue;
                string category = dto.Category?.Trim() ?? string.Empty;
                quests[dto.QuestId] = new QuestDefinition
                {
                    QuestId = dto.QuestId,
                    Name = string.IsNullOrWhiteSpace(dto.Name) ? $"未命名任务 #{dto.QuestId}" : dto.Name.Trim(),
                    Category = category,
                    QuestTypeName = dto.QuestTypeName?.Trim() ?? string.Empty,
                    Description = dto.Description?.Trim() ?? string.Empty,
                    StartStep = dto.StartStep,
                    StepCount = dto.StepCount,
                    SeasonText = QuestSeasonClassifier.Detect(category),
                    Steps = Array.Empty<QuestStepData>(),
                };
            }

            return new QuestCatalog(quests, s5QuestCount, s5StepCount);
        }

        private static QuestDefinition MapS5Task(S5TaskDto dto)
        {
            string category = dto.Category?.Trim() ?? string.Empty;
            var steps = new List<QuestStepData>();
            if (dto.Steps != null)
            {
                foreach (var stepDto in dto.Steps)
                {
                    if (stepDto == null || stepDto.StepId <= 0) continue;
                    var goals = new List<QuestGoalData>();
                    if (stepDto.Goals != null)
                    {
                        foreach (var goalDto in stepDto.Goals)
                        {
                            if (goalDto == null) continue;
                            goals.Add(MapGoal(goalDto));
                        }
                    }
                    steps.Add(new QuestStepData
                    {
                        StepId = stepDto.StepId,
                        Title = stepDto.Title?.Trim() ?? string.Empty,
                        NextStep = stepDto.NextStep,
                        Goals = goals,
                    });
                }
            }

            return new QuestDefinition
            {
                QuestId = dto.QuestId,
                Name = string.IsNullOrWhiteSpace(dto.Name) ? $"未命名任务 #{dto.QuestId}" : dto.Name.Trim(),
                Category = category,
                QuestTypeName = dto.QuestTypeName?.Trim() ?? string.Empty,
                Description = dto.Description?.Trim() ?? string.Empty,
                StartStep = dto.StartStep,
                StepCount = dto.StepCount,
                SeasonText = QuestSeasonClassifier.Detect(category),
                Steps = steps,
            };
        }

        private static QuestGoalData MapGoal(S5GoalDto dto)
        {
            var positions = new List<QuestTargetPosition>();
            var entities = dto.NpcEntitiesScene is { Count: > 0 } ? dto.NpcEntitiesScene : dto.NpcEntitiesAll;
            if (entities != null)
            {
                foreach (var entity in entities)
                {
                    if (entity?.Pos == null || entity.Pos.Count < 3) continue;
                    double x = entity.Pos[0], y = entity.Pos[1], z = entity.Pos[2];
                    if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) continue;
                    positions.Add(new QuestTargetPosition((float)x, (float)y, (float)z));
                }
            }

            return new QuestGoalData
            {
                GoalIndex = dto.GoalIndex,
                TargetType = dto.TargetType,
                TargetTypeName = dto.TargetTypeName?.Trim() ?? string.Empty,
                TriggerLabel = dto.TriggerLabel?.Trim() ?? string.Empty,
                Description = dto.Description?.Trim() ?? string.Empty,
                NpcName = dto.NpcName?.Trim() ?? string.Empty,
                NpcId = dto.NpcId,
                FlowId = dto.FlowId,
                SceneId = dto.SceneId,
                SceneName = dto.SceneName?.Trim() ?? string.Empty,
                ZoneId = dto.ZoneId,
                OperateId = dto.InteractId,
                ObjectText = dto.ObjectText?.Trim() ?? string.Empty,
                Positions = positions,
            };
        }

        private sealed class S5RootDto
        {
            [JsonPropertyName("任务")]
            public List<S5TaskDto>? Tasks { get; set; }
        }

        private sealed class S5TaskDto
        {
            [JsonPropertyName("quest_id")] public int QuestId { get; set; }
            [JsonPropertyName("name")] public string? Name { get; set; }
            [JsonPropertyName("category")] public string? Category { get; set; }
            [JsonPropertyName("quest_type_name")] public string? QuestTypeName { get; set; }
            [JsonPropertyName("description")] public string? Description { get; set; }
            [JsonPropertyName("start_step")] public int StartStep { get; set; }
            [JsonPropertyName("step_count")] public int StepCount { get; set; }
            [JsonPropertyName("steps")] public List<S5StepDto>? Steps { get; set; }
        }

        private sealed class S5StepDto
        {
            [JsonPropertyName("step_id")] public int StepId { get; set; }
            [JsonPropertyName("title")] public string? Title { get; set; }
            [JsonPropertyName("next_step")] public int NextStep { get; set; }
            [JsonPropertyName("goals")] public List<S5GoalDto>? Goals { get; set; }
        }

        private sealed class S5GoalDto
        {
            [JsonPropertyName("goal_index")] public int GoalIndex { get; set; }
            [JsonPropertyName("target_type")] public int TargetType { get; set; }
            [JsonPropertyName("target_type_name")] public string? TargetTypeName { get; set; }
            [JsonPropertyName("trigger_label")] public string? TriggerLabel { get; set; }
            [JsonPropertyName("desc")] public string? Description { get; set; }
            [JsonPropertyName("npc_id")] public int NpcId { get; set; }
            [JsonPropertyName("npc_name")] public string? NpcName { get; set; }
            [JsonPropertyName("flow_id")] public int FlowId { get; set; }
            [JsonPropertyName("scene_id")] public int SceneId { get; set; }
            [JsonPropertyName("scene_name")] public string? SceneName { get; set; }
            [JsonPropertyName("zone_id")] public int ZoneId { get; set; }
            [JsonPropertyName("interact_id")] public int InteractId { get; set; }
            [JsonPropertyName("object_text")] public string? ObjectText { get; set; }
            [JsonPropertyName("npc_entities_scene")] public List<NpcEntityDto>? NpcEntitiesScene { get; set; }
            [JsonPropertyName("npc_entities_all")] public List<NpcEntityDto>? NpcEntitiesAll { get; set; }
        }

        private sealed class NpcEntityDto
        {
            [JsonPropertyName("uid")] public long Uid { get; set; }
            [JsonPropertyName("pos")] public List<double>? Pos { get; set; }
        }

        private sealed class AllTaskDto
        {
            [JsonPropertyName("quest_id")] public int QuestId { get; set; }
            [JsonPropertyName("name")] public string? Name { get; set; }
            [JsonPropertyName("category")] public string? Category { get; set; }
            [JsonPropertyName("quest_type_name")] public string? QuestTypeName { get; set; }
            [JsonPropertyName("description")] public string? Description { get; set; }
            [JsonPropertyName("start_step")] public int StartStep { get; set; }
            [JsonPropertyName("step_count")] public int StepCount { get; set; }
        }
    }
}
