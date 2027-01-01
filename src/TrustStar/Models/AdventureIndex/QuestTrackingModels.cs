using System;
using System.Collections.Generic;
using System.Linq;

namespace TrustStar.Models.AdventureIndex
{
    /// <summary>任务目标的场景坐标（来自解包目标实体点位，如 NPC、区域中心、场景物件或怪物刷新点）。</summary>
    public readonly record struct QuestTargetPosition(float X, float Y, float Z);

    /// <summary>一个任务步骤下的目标（NPC 对话 / 进入区域 / 场景交互 / 自动演出等）。</summary>
    public sealed record QuestGoalData
    {
        public int GoalIndex { get; init; }
        public int TargetType { get; init; }
        public string TargetTypeName { get; init; } = string.Empty;
        public string TriggerLabel { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string NpcName { get; init; } = string.Empty;
        public int NpcId { get; init; }
        public int FlowId { get; init; }
        public int SceneId { get; init; }
        public string SceneName { get; init; } = string.Empty;
        public int ZoneId { get; init; }
        public int OperateId { get; init; }
        public string ObjectText { get; init; } = string.Empty;
        public IReadOnlyList<QuestTargetPosition> Positions { get; init; } = Array.Empty<QuestTargetPosition>();

        public bool HasPosition => Positions.Count > 0;

        public string DisplayText
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(ObjectText)) return ObjectText.Trim();
                if (!string.IsNullOrWhiteSpace(NpcName)) return NpcName.Trim();
                if (!string.IsNullOrWhiteSpace(TriggerLabel)) return TriggerLabel.Trim();
                return Description.Trim();
            }
        }
    }

    /// <summary>任务的一个步骤及其目标列表。</summary>
    public sealed record QuestStepData
    {
        public int StepId { get; init; }
        public string Title { get; init; } = string.Empty;
        public int NextStep { get; init; }
        public IReadOnlyList<QuestGoalData> Goals { get; init; } = Array.Empty<QuestGoalData>();

        public string GoalSummary
        {
            get
            {
                if (Goals.Count == 0) return string.Empty;
                var parts = Goals
                    .Select(g => g.DisplayText)
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                return parts.Length == 0 ? string.Empty : string.Join("；", parts);
            }
        }
    }

    /// <summary>任务静态定义（来自解包任务库）；完整任务带步骤与目标坐标，其余任务只有基础信息。</summary>
    public sealed record QuestDefinition
    {
        public int QuestId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
        public string QuestTypeName { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public int StartStep { get; init; }
        public int StepCount { get; init; }
        public string SeasonText { get; init; } = QuestSeasonClassifier.Unknown;
        public IReadOnlyList<QuestStepData> Steps { get; init; } = Array.Empty<QuestStepData>();

        public bool HasStepDetails => Steps.Count > 0;

        public QuestStepData? FindStep(int stepId)
        {
            for (int i = 0; i < Steps.Count; i++)
            {
                if (Steps[i].StepId == stepId) return Steps[i];
            }
            return null;
        }

        public int IndexOfStep(int stepId)
        {
            for (int i = 0; i < Steps.Count; i++)
            {
                if (Steps[i].StepId == stepId) return i;
            }
            return -1;
        }
    }

    /// <summary>从解包任务分类中识别赛季（如「S5支线·蒙特诺尔溪谷」→ S5）；无法识别时返回「未知」。</summary>
    public static class QuestSeasonClassifier
    {
        public const string Unknown = "未知";

        public static string Detect(string? category)
        {
            if (string.IsNullOrWhiteSpace(category)) return Unknown;
            string text = category.Trim();
            if (text.Length < 2 || (text[0] != 'S' && text[0] != 's') || !char.IsDigit(text[1])) return Unknown;
            int end = 2;
            while (end < text.Length && char.IsDigit(text[end])) end++;
            return "S" + text.Substring(1, end - 1);
        }
    }

    /// <summary>0x15 任务容器中的一条已接任务（questId + 当前 stepId + 状态 + 目标类型）。</summary>
    public sealed record QuestTaskEntry
    {
        public int QuestId { get; init; }
        public int StepId { get; init; }
        public int Status { get; init; }
        public int TargetType { get; init; }
    }

    /// <summary>0x4c 任务步骤切换通知：f1 questId、f2 旧 stepId、f4 新 stepId。</summary>
    public sealed record QuestStepChangedEvent
    {
        public int QuestId { get; init; }
        public int OldStepId { get; init; }
        public int NewStepId { get; init; }
    }

    /// <summary>0x4b 新任务加入。</summary>
    public sealed record QuestAcceptedEvent
    {
        public int QuestId { get; init; }
    }

    /// <summary>0x4e 任务完成。</summary>
    public sealed record QuestCompletedEvent
    {
        public int QuestId { get; init; }
    }

    /// <summary>手动加载任务库的结果（UI 用来提示加载成功/失败）。</summary>
    public sealed record QuestDatasetLoadResult
    {
        public bool Success { get; init; }
        public string Message { get; init; } = string.Empty;
        public int TotalQuestCount { get; init; }
        public int S5QuestCount { get; init; }
        public int S5StepCount { get; init; }
        public int FullQuestCount { get; init; }
        public int FullStepCount { get; init; }
    }

    /// <summary>当前已接任务列表中的一项（UI 展示与切换用）。</summary>
    public sealed record QuestProgressItem
    {
        public int QuestId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string MetaText { get; init; } = string.Empty;
        public string StepText { get; init; } = string.Empty;
        public bool IsCurrent { get; init; }

        public string DisplayText
        {
            get
            {
                string prefix = IsCurrent ? "▶ " : "　";
                string meta = string.IsNullOrWhiteSpace(MetaText) ? string.Empty : $" · {MetaText}";
                return $"{prefix}{Name}（#{QuestId}）{meta}\n　　{StepText}";
            }
        }
    }

    /// <summary>任务追踪模块的只读快照：数据集状态、当前识别任务、距离与已接任务列表。</summary>
    public sealed record QuestTrackingSnapshot
    {
        public bool DatasetLoaded { get; init; }
        public string DatasetText { get; init; } = "尚未加载任务数据";
        public int DatasetQuestCount { get; init; }
        public int DatasetS5StepCount { get; init; }

        public bool HasCurrentQuest { get; init; }
        public int CurrentQuestId { get; init; }
        public string CurrentTitle { get; init; } = string.Empty;
        public string CurrentMetaText { get; init; } = string.Empty;
        public string CurrentStepText { get; init; } = string.Empty;
        public string CurrentGoalText { get; init; } = string.Empty;
        public string CurrentActionText { get; init; } = string.Empty;
        public bool CurrentNeedsCombat { get; init; }
        public string DistanceText { get; init; } = string.Empty;
        public string PositionText { get; init; } = string.Empty;

        public string AutomationStatusText { get; init; } = "未启动";
        public IReadOnlyList<QuestProgressItem> ActiveQuests { get; init; } = Array.Empty<QuestProgressItem>();
    }
}
