using System;
using System.Collections.Generic;
using System.Linq;
using TrustStar.Models;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels.PersonalPanel
{
    /// <summary>战斗监控台 · 意志槽展示项（槽位 7 奥义 / 槽位 8 绝技）。</summary>
    public sealed class LoadoutWillSlotDisplay
    {
        public string RoleText { get; init; } = string.Empty;
        public string SlotText { get; init; } = string.Empty;
        public bool HasValue { get; init; }
        public string Name { get; init; } = string.Empty;
        public string SkillName { get; init; } = string.Empty;
        public string MetaText { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
    }

    /// <summary>战斗监控台 · 技能栏槽位展示项。</summary>
    public sealed class LoadoutSkillSlotDisplay
    {
        public string SlotLabel { get; init; } = string.Empty;
        public string SkillName { get; init; } = string.Empty;
        public string ProgressText { get; init; } = string.Empty;
        public bool HasProgress { get; init; }
    }

    /// <summary>战斗监控台 · 天赋节点展示项。</summary>
    public sealed class LoadoutTalentNodeDisplay
    {
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public bool HasDescription { get; init; }
        public string ToolTipText { get; init; } = string.Empty;
    }

    /// <summary>战斗监控台 · 心相仪节点展示项（普通节点优先按 S5 刻痕词条解析，其次中级 / 大型节点）。</summary>
    public sealed class LoadoutHeartNodeDisplay
    {
        public string Name { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
        public string LevelText { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string Note { get; init; } = string.Empty;
        public bool HasNote { get; init; }
        public string? IconPath { get; init; }
        public bool HasIcon { get; init; }
    }

    /// <summary>战斗监控台 · 心相仪投影展示项（模板 ID → 刻痕 / 投影名称）。</summary>
    public sealed class LoadoutHeartTemplateDisplay
    {
        public string Name { get; init; } = string.Empty;
        public string BadgeText { get; init; } = string.Empty;
        public string MetaText { get; init; } = string.Empty;
        public IReadOnlyList<LoadoutHeartNodeDisplay> Nodes { get; init; } = Array.Empty<LoadoutHeartNodeDisplay>();
        public bool HasNodes => Nodes.Count > 0;
    }

    /// <summary>战斗监控台 · 一条心相仪线展示项（如 S5 巡游心相仪）。</summary>
    public sealed class LoadoutHeartLineDisplay
    {
        public string Title { get; init; } = string.Empty;
        public string SchemeText { get; init; } = string.Empty;
        public IReadOnlyList<LoadoutHeartTemplateDisplay> Templates { get; init; } = Array.Empty<LoadoutHeartTemplateDisplay>();
        public bool HasTemplates => Templates.Count > 0;
    }

    /// <summary>角色配置（0x15）在战斗监控台里展示所需的完整、不可变展示数据；在抓包线程构建后整体切 UI 线程应用。</summary>
    public sealed class LoadoutDisplayData
    {
        public bool HasData { get; init; }
        public string UpdatedText { get; init; } = string.Empty;
        public IReadOnlyList<LoadoutWillSlotDisplay> WillSlots { get; init; } = Array.Empty<LoadoutWillSlotDisplay>();
        public string WillSummaryText { get; init; } = "已拥有意志 0 个";
        public IReadOnlyList<LoadoutSkillSlotDisplay> Skills { get; init; } = Array.Empty<LoadoutSkillSlotDisplay>();
        public string SkillSummaryText { get; init; } = "0 个槽位";
        public IReadOnlyList<LoadoutTalentNodeDisplay> Talents { get; init; } = Array.Empty<LoadoutTalentNodeDisplay>();
        public string TalentSummaryText { get; init; } = "等待天赋数据";
        public IReadOnlyList<LoadoutHeartLineDisplay> HeartLines { get; init; } = Array.Empty<LoadoutHeartLineDisplay>();
        public string HeartSummaryText { get; init; } = "等待心相仪数据";
        public string EquipTalentText { get; init; } = "映痕：等待抓包";
    }

    /// <summary>
    /// 0x15 角色配置快照 → 展示数据（纯字典查询，无 IO，可在抓包线程调用，避免占用 UI 线程）。
    /// </summary>
    public static class CharacterLoadoutDisplayBuilder
    {
        public static LoadoutDisplayData Empty(ICatalogService catalog) => Build(CharacterLoadoutSnapshot.Empty, catalog);

        public static LoadoutDisplayData Build(CharacterLoadoutSnapshot? snapshot, ICatalogService catalog)
        {
            snapshot ??= CharacterLoadoutSnapshot.Empty;
            var willSlots = new List<LoadoutWillSlotDisplay>
            {
                BuildWillSlot(snapshot, catalog, 7, "奥义意志"),
                BuildWillSlot(snapshot, catalog, 8, "绝技意志"),
            };

            if (!snapshot.HasData)
            {
                return new LoadoutDisplayData
                {
                    HasData = false,
                    UpdatedText = string.Empty,
                    WillSlots = willSlots,
                    EquipTalentText = "映痕：等待抓包",
                };
            }

            var skills = new List<LoadoutSkillSlotDisplay>();
            foreach (var slot in snapshot.Slots)
            {
                if (slot.SkillId == 0) continue;
                string progress = string.Empty;
                if (snapshot.SkillProgress.TryGetValue(slot.SkillId, out var p) && p != null)
                {
                    var parts = new List<string>();
                    if (p.Level > 0) parts.Add($"Lv.{p.Level}");
                    if (p.RemodelLevel > 0) parts.Add($"改造 {p.RemodelLevel}");
                    progress = string.Join(" · ", parts);
                }
                skills.Add(new LoadoutSkillSlotDisplay
                {
                    SlotLabel = GetSlotLabel(slot.SlotId),
                    SkillName = catalog.GetSkillName(slot.SkillId),
                    ProgressText = progress,
                    HasProgress = !string.IsNullOrWhiteSpace(progress),
                });
            }

            var talents = new List<LoadoutTalentNodeDisplay>();
            foreach (int nodeId in snapshot.TalentNodeIds)
            {
                var node = catalog.GetTalentNode(nodeId);
                string name = node != null && !string.IsNullOrWhiteSpace(node.Name) ? node.Name : $"天赋 {nodeId}";
                string desc = node?.Description ?? string.Empty;
                bool hasDesc = !string.IsNullOrWhiteSpace(desc);
                talents.Add(new LoadoutTalentNodeDisplay
                {
                    Name = name,
                    Description = desc,
                    HasDescription = hasDesc,
                    ToolTipText = hasDesc ? desc : name,
                });
            }

            var heartLines = new List<LoadoutHeartLineDisplay>();
            int projectionCount = 0;
            int activeNodeCount = 0;
            var heartSeason = snapshot.Seasons
                .Where(s => s.Lines.Count > 0)
                .OrderByDescending(s => s.SeasonId)
                .FirstOrDefault();
            if (heartSeason != null)
            {
                foreach (var line in heartSeason.Lines)
                {
                    string lineName = catalog.GetHeartLineName(heartSeason.SeasonId, line.LineId) ?? $"心相仪 {line.LineId}";
                    string seasonName = catalog.GetSeasonName(heartSeason.SeasonId) ?? string.Empty;
                    string title = string.IsNullOrWhiteSpace(seasonName)
                        ? $"{lineName}（第 {heartSeason.SeasonId} 赛季）"
                        : $"{lineName}（第 {heartSeason.SeasonId} 赛季 · {seasonName}）";
                    var templates = new List<LoadoutHeartTemplateDisplay>();
                    foreach (var tpl in line.Templates)
                    {
                        var info = catalog.GetHeartTemplate(tpl.TemplateId);
                        string tplName = info != null && !string.IsNullOrWhiteSpace(info.Name)
                            ? info.Name
                            : $"心相仪投影 {tpl.TemplateId}";
                        var nodes = BuildHeartNodes(tpl, info, catalog);
                        projectionCount++;
                        activeNodeCount += nodes.Count(n => n.LevelText != "未激活");
                        var metaParts = new List<string> { $"模板 {tpl.TemplateId}" };
                        if (tpl.ActivateEffectScore > 0) metaParts.Add($"效果分 {tpl.ActivateEffectScore}");
                        if (tpl.AreaList.Count > 0) metaParts.Add($"区域 {tpl.AreaList.Count} 个");
                        templates.Add(new LoadoutHeartTemplateDisplay
                        {
                            Name = tplName,
                            BadgeText = tpl.IsActive ? "已激活" : "未激活",
                            MetaText = string.Join(" · ", metaParts),
                            Nodes = nodes,
                        });
                    }
                    heartLines.Add(new LoadoutHeartLineDisplay
                    {
                        Title = title,
                        SchemeText = line.CurrentSchemeId > 0
                            ? $"当前方案 #{line.CurrentSchemeId}"
                            : "当前方案 · 编号未随 0x15 下发",
                        Templates = templates,
                    });
                }
            }

            string equipText;
            if (snapshot.EquipTalentEntries.Count > 0)
            {
                var names = snapshot.EquipTalentEntries.Select(e =>
                {
                    var entry = catalog.GetSeasonTalentEntry(e.EntryId);
                    return entry != null && !string.IsNullOrWhiteSpace(entry.Name) ? entry.Name : $"词条 {e.EntryId}";
                }).ToList();
                string joined = names.Count > 5 ? string.Join("、", names.Take(5)) + $" 等 {names.Count} 条" : string.Join("、", names);
                equipText = $"映痕：{joined}";
            }
            else if (snapshot.HasEquipTalentEntryField)
            {
                equipText = "映痕：未镶嵌";
            }
            else
            {
                equipText = "映痕：当前 0x15 快照未携带字段 12.7";
            }

            return new LoadoutDisplayData
            {
                HasData = true,
                UpdatedText = $"已同步角色配置 · {snapshot.UpdatedAt:HH:mm:ss}",
                WillSlots = willSlots,
                WillSummaryText = snapshot.OwnedWills.Count > 0 ? $"已拥有意志 {snapshot.OwnedWills.Count} 个" : "意志池未下发",
                Skills = skills,
                SkillSummaryText = $"{skills.Count} 个槽位",
                Talents = talents,
                TalentSummaryText = BuildTalentSummary(snapshot, talents.Count),
                HeartLines = heartLines,
                HeartSummaryText = heartLines.Count == 0
                    ? "心相仪数据未下发"
                    : $"{projectionCount} 个心相投影 · {activeNodeCount} 个已激活节点",
                EquipTalentText = equipText,
            };
        }

        private static LoadoutWillSlotDisplay BuildWillSlot(CharacterLoadoutSnapshot snapshot, ICatalogService catalog, int slotId, string roleText)
        {
            string slotText = $"槽位 {slotId}";
            var slot = snapshot.Slots.FirstOrDefault(s => s.SlotId == slotId);
            if (slot == null || slot.SkillId == 0)
            {
                return new LoadoutWillSlotDisplay
                {
                    RoleText = roleText,
                    SlotText = slotText,
                    HasValue = false,
                    Name = "未装备",
                    SkillName = "—",
                    MetaText = $"{roleText} · {slotText}",
                };
            }

            var will = catalog.GetWillSkill(slot.SkillId);
            var skillProgress = snapshot.SkillProgress.TryGetValue(slot.SkillId, out var p) ? p : null;
            var meta = new List<string>();
            if (will != null && !string.IsNullOrWhiteSpace(will.Type)) meta.Add(will.Type);
            if (will != null && will.CooldownSeconds > 0) meta.Add($"冷却 {will.CooldownSeconds}s");
            if (skillProgress != null)
            {
                if (skillProgress.Level > 0) meta.Add($"等级 {skillProgress.Level}");
                if (skillProgress.RemodelLevel > 0) meta.Add($"改造 {skillProgress.RemodelLevel}");
            }
            if (meta.Count == 0) meta.Add(slotText);

            string skillName = catalog.GetSkillName(slot.SkillId);
            if (skillName.StartsWith("技能 ", StringComparison.Ordinal) && will != null && !string.IsNullOrWhiteSpace(will.ShortSkillName))
                skillName = will.ShortSkillName;

            return new LoadoutWillSlotDisplay
            {
                RoleText = roleText,
                SlotText = slotText,
                HasValue = true,
                Name = will != null && !string.IsNullOrWhiteSpace(will.Name) ? will.Name : $"未知意志 {slot.SkillId}",
                SkillName = skillName,
                MetaText = string.Join(" · ", meta),
                Description = will?.Description ?? string.Empty,
            };
        }

        private static List<LoadoutHeartNodeDisplay> BuildHeartNodes(LoadoutHeartTemplate tpl, HeartTemplateInfo? info, ICatalogService catalog)
        {
            var nodes = new List<LoadoutHeartNodeDisplay>();
            foreach (var node in tpl.NormalNodes.OrderBy(n => n.NodeId))
            {
                var entry = catalog.GetSeasonTalentEntry(node.NodeId);
                string fallbackName = info != null && info.CoreId == node.NodeId && !string.IsNullOrWhiteSpace(info.Name)
                    ? info.Name
                    : $"节点 {node.NodeId}";
                string desc = entry != null && !string.IsNullOrWhiteSpace(entry.Description)
                    ? entry.Description
                    : "词条文案未收录（仅显示抓包等级）";
                nodes.Add(new LoadoutHeartNodeDisplay
                {
                    Name = entry != null && !string.IsNullOrWhiteSpace(entry.Name) ? entry.Name : fallbackName,
                    Category = entry != null && !string.IsNullOrWhiteSpace(entry.Category) ? entry.Category : "普通",
                    LevelText = node.ActiveLevel > 0 ? $"Lv.{node.ActiveLevel}" : "未激活",
                    Description = desc,
                    Note = entry?.Note ?? string.Empty,
                    HasNote = !string.IsNullOrWhiteSpace(entry?.Note),
                    IconPath = entry?.IconPath,
                    HasIcon = !string.IsNullOrWhiteSpace(entry?.IconPath),
                });
            }
            foreach (var node in tpl.MiddleNodes.OrderBy(n => n.NodeId))
            {
                nodes.Add(new LoadoutHeartNodeDisplay
                {
                    Name = $"中级节点 {node.NodeId}",
                    Category = "中级节点",
                    LevelText = "已装配",
                    Description = node.ItemId > 0
                        ? $"幻象因子道具 {node.ItemId} · UUID {node.FactorUuid}"
                        : $"节点 {node.NodeId}",
                });
            }
            foreach (var node in tpl.BigNodes.OrderBy(n => n.Slot))
            {
                nodes.Add(new LoadoutHeartNodeDisplay
                {
                    Name = catalog.GetSkillName(node.FantasyId),
                    Category = "大型节点",
                    LevelText = $"槽位 {node.Slot}",
                    Description = $"幻象技能 {node.FantasyId}",
                });
            }
            return nodes;
        }

        private static string BuildTalentSummary(CharacterLoadoutSnapshot snapshot, int nodeCount)
        {
            var parts = new List<string>();
            if (snapshot.TotalTalentPoints > 0)
                parts.Add($"已用 {snapshot.UsedTalentPoints} / {snapshot.TotalTalentPoints} 点");
            else
                parts.Add($"已用 {snapshot.UsedTalentPoints} 点");
            parts.Add($"{nodeCount} 个节点");
            if (snapshot.TalentStageCfgId > 0) parts.Add($"阶段 {snapshot.TalentStageCfgId}");
            return string.Join(" · ", parts);
        }

        private static string GetSlotLabel(int slotId)
        {
            if (slotId == 7) return "奥义槽";
            if (slotId == 8) return "绝技槽";
            if (slotId >= 1 && slotId <= 9) return $"技能槽 {slotId}";
            return $"槽位 {slotId}";
        }
    }
}
