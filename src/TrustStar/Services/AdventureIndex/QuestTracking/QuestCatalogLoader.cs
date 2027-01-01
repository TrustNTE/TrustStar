using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using TrustStar.Models.AdventureIndex;

namespace TrustStar.Services.AdventureIndex
{
    /// <summary>解包任务库：全量任务步骤（步骤 + 目标 + 目标坐标）与基础任务索引的合并结果。</summary>
    public sealed class QuestCatalog
    {
        private readonly Dictionary<int, QuestDefinition> _quests;

        internal QuestCatalog(
            Dictionary<int, QuestDefinition> quests,
            int s5QuestCount,
            int s5StepCount,
            int fullQuestCount = 0,
            int fullStepCount = 0)
        {
            _quests = quests;
            S5QuestCount = s5QuestCount;
            S5StepCount = s5StepCount;
            FullQuestCount = fullQuestCount;
            FullStepCount = fullStepCount;
        }

        public int TotalQuestCount => _quests.Count;
        public int S5QuestCount { get; }
        public int S5StepCount { get; }
        /// <summary>带完整步骤明细的任务数（来自全量完整任务库；未加载该文件时为 0）。</summary>
        public int FullQuestCount { get; }
        /// <summary>全量完整任务库的步骤总数（未加载该文件时为 0）。</summary>
        public int FullStepCount { get; }

        public bool TryGet(int questId, out QuestDefinition definition) => _quests.TryGetValue(questId, out definition!);

        public IReadOnlyDictionary<int, QuestDefinition> All => _quests;
    }

    /// <summary>
    /// 读取并合并解包任务 JSON：
    /// - quests_all_full.json：全量任务步骤与目标坐标（当前客户端全部任务，优先加载）
    /// - quests_s5_full.json：S5 赛季任务完整数据（保留兼容与 S5 统计）
    /// - quests_all_basic.json：全部任务基础索引（补全完整任务库里没有的任务）
    /// 合并时全量完整任务优先，其次 S5 完整任务，全量索引只补全缺失任务。
    /// </summary>
    public static class QuestCatalogLoader
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        public static QuestCatalog LoadFromFiles(string s5JsonPath, string allBasicJsonPath, string? allFullJsonPath = null)
        {
            if (!File.Exists(s5JsonPath)) throw new FileNotFoundException($"缺少 S5 任务解包数据：{s5JsonPath}", s5JsonPath);
            if (!File.Exists(allBasicJsonPath)) throw new FileNotFoundException($"缺少全量任务索引数据：{allBasicJsonPath}", allBasicJsonPath);
            string? allFullJson = null;
            if (!string.IsNullOrWhiteSpace(allFullJsonPath))
            {
                if (!File.Exists(allFullJsonPath)) throw new FileNotFoundException($"缺少全量任务完整数据：{allFullJsonPath}", allFullJsonPath);
                allFullJson = File.ReadAllText(allFullJsonPath);
            }
            return Parse(File.ReadAllText(s5JsonPath), File.ReadAllText(allBasicJsonPath), allFullJson);
        }

        public static QuestCatalog Parse(string s5Json, string allBasicJson, string? allFullJson = null)
        {
            if (string.IsNullOrWhiteSpace(s5Json)) throw new InvalidDataException("S5 任务解包数据为空。");
            if (string.IsNullOrWhiteSpace(allBasicJson)) throw new InvalidDataException("全量任务索引数据为空。");
            if (allFullJson != null && string.IsNullOrWhiteSpace(allFullJson)) throw new InvalidDataException("全量任务完整数据为空。");

            var s5Root = JsonSerializer.Deserialize<QuestRootDto>(s5Json, JsonOptions)
                ?? throw new InvalidDataException("S5 任务解包数据格式无效。");
            if (s5Root.Tasks == null) throw new InvalidDataException("S5 任务解包数据缺少「任务」列表。");

            var allTasks = JsonSerializer.Deserialize<List<AllTaskDto>>(allBasicJson, JsonOptions)
                ?? throw new InvalidDataException("全量任务索引数据格式无效。");

            var quests = new Dictionary<int, QuestDefinition>();
            int s5QuestCount = 0, s5StepCount = 0;
            foreach (var dto in s5Root.Tasks)
            {
                if (dto == null || dto.QuestId <= 0) continue;
                var def = MapTask(dto);
                if (def.Steps.Count > 0)
                {
                    s5QuestCount++;
                    s5StepCount += def.Steps.Count;
                }
                quests[def.QuestId] = def;
            }

            int fullQuestCount = 0, fullStepCount = 0;
            if (allFullJson != null)
            {
                var fullRoot = JsonSerializer.Deserialize<QuestRootDto>(allFullJson, JsonOptions)
                    ?? throw new InvalidDataException("全量任务完整数据格式无效。");
                if (fullRoot.Tasks == null) throw new InvalidDataException("全量任务完整数据缺少「任务」列表。");
                foreach (var dto in fullRoot.Tasks)
                {
                    if (dto == null || dto.QuestId <= 0) continue;
                    var def = MapTask(dto);
                    if (def.Steps.Count > 0)
                    {
                        fullQuestCount++;
                        fullStepCount += def.Steps.Count;
                    }
                    quests[def.QuestId] = def;
                }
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

            return new QuestCatalog(quests, s5QuestCount, s5StepCount, fullQuestCount, fullStepCount);
        }

        private static QuestDefinition MapTask(QuestTaskDto dto)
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

        private static QuestGoalData MapGoal(QuestGoalDto dto)
        {
            var positions = new List<QuestTargetPosition>();
            if (dto.TargetPositions != null)
            {
                // 全量完整任务库：统一读取目标坐标，空数组表示该目标没有可验证坐标，不回退到其他场景的 NPC 实体
                foreach (var item in dto.TargetPositions)
                {
                    if (item == null) continue;
                    AppendPosition(item.Pos, positions);
                }
            }
            else
            {
                // 旧 S5 数据兼容：没有 target_positions 字段时从 NPC 实体列表读取
                var entities = dto.NpcEntitiesScene is { Count: > 0 } ? dto.NpcEntitiesScene : dto.NpcEntitiesAll;
                if (entities != null)
                {
                    foreach (var entity in entities)
                    {
                        if (entity == null) continue;
                        AppendPosition(entity.Pos, positions);
                    }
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

        private static void AppendPosition(List<double>? pos, List<QuestTargetPosition> positions)
        {
            if (pos == null || pos.Count < 3) return;
            double x = pos[0], y = pos[1], z = pos[2];
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z)) return;
            positions.Add(new QuestTargetPosition((float)x, (float)y, (float)z));
        }

        private sealed class QuestRootDto
        {
            [JsonPropertyName("任务")]
            public List<QuestTaskDto>? Tasks { get; set; }
        }

        private sealed class QuestTaskDto
        {
            [JsonPropertyName("quest_id")] public int QuestId { get; set; }
            [JsonPropertyName("name")] public string? Name { get; set; }
            [JsonPropertyName("category")] public string? Category { get; set; }
            [JsonPropertyName("quest_type_name")] public string? QuestTypeName { get; set; }
            [JsonPropertyName("description")] public string? Description { get; set; }
            [JsonPropertyName("start_step")] public int StartStep { get; set; }
            [JsonPropertyName("step_count")] public int StepCount { get; set; }
            [JsonPropertyName("steps")] public List<QuestStepDto>? Steps { get; set; }
        }

        private sealed class QuestStepDto
        {
            [JsonPropertyName("step_id")] public int StepId { get; set; }
            [JsonPropertyName("title")] public string? Title { get; set; }
            [JsonPropertyName("next_step")] public int NextStep { get; set; }
            [JsonPropertyName("goals")] public List<QuestGoalDto>? Goals { get; set; }
        }

        private sealed class QuestGoalDto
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
            [JsonPropertyName("target_positions")] public List<TargetPositionDto>? TargetPositions { get; set; }
        }

        private sealed class NpcEntityDto
        {
            [JsonPropertyName("uid")] public long Uid { get; set; }
            [JsonPropertyName("pos")] public List<double>? Pos { get; set; }
        }

        private sealed class TargetPositionDto
        {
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
