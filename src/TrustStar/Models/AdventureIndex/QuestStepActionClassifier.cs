namespace TrustStar.Models.AdventureIndex
{
    /// <summary>任务步骤动作类型（来自解包目标 target_type）。</summary>
    public enum QuestStepActionKind
    {
        Unknown,
        Talk,
        KillMonster,
        EnterZone,
        Operate,
        AutoFlow,
        TriggerCount,
        Other,
    }

    /// <summary>
    /// 任务步骤动作分类：依据解包步骤的 goals[].target_type 与步骤/目标文案判断当前步骤是对话、击败/破坏还是其他类型。
    /// 109=TargetInvolveKillMonster / 137=TargetKillMonsterGroup 属于需要战斗的击杀目标；
    /// 310=TargetNpcFlow 对话；208 进入区域；302 场景交互；409 自动演出；24 触发计数。
    /// 部分「击败/破坏」步骤在表里是 24/208/302/340 等其他目标类型，需要再用文案关键词兜底识别为战斗。
    /// 0x15/0x16 的 TargetType 可能滞后于 0x4c 步骤切换，仅在没有解包步骤目标时作为兜底。
    /// </summary>
    public static class QuestStepActionClassifier
    {
        public const int TargetTypeNpcFlow = 310;
        public const int TargetTypeKillMonster = 109;
        public const int TargetTypeKillMonsterGroup = 137;
        public const int TargetTypeInZone = 208;
        public const int TargetTypeFinishOperate = 302;
        public const int TargetTypeAutoFlow = 409;
        public const int TargetTypeTriggerCount = 24;

        // 只放明确的战斗/破坏动词，避免把「说明纠纷已解决」这类对话步骤误判成战斗。
        private static readonly string[] CombatKeywords =
        {
            "击败", "破坏", "消灭", "清除", "摧毁", "击退", "驱逐", "驱赶", "狩猎", "击杀", "打倒", "教训", "清理", "赶走", "赶跑", "除掉",
        };

        public static QuestStepActionKind Classify(QuestStepData? step, int fallbackTargetType = 0)
        {
            if (step != null)
            {
                bool hasKill = false;
                bool hasTalk = false;
                int firstKnownType = 0;
                for (int i = 0; i < step.Goals.Count; i++)
                {
                    QuestGoalData? goal = step.Goals[i];
                    if (goal == null) continue;
                    int type = goal.TargetType;
                    if (type is TargetTypeKillMonster or TargetTypeKillMonsterGroup) hasKill = true;
                    else if (type == TargetTypeNpcFlow) hasTalk = true;
                    if (firstKnownType == 0 && type > 0) firstKnownType = type;
                }
                // 混合步骤只要有击杀目标就按“需要战斗”处理，避免骑乘状态下漏按 G
                if (hasKill) return QuestStepActionKind.KillMonster;
                // 表里部分击败/破坏目标挂在其他 target_type（24/208/302/340 等）下，按标题与目标文案补充识别
                if (ContainsCombatKeyword(CollectActionText(step))) return QuestStepActionKind.KillMonster;
                if (hasTalk) return QuestStepActionKind.Talk;
                if (firstKnownType > 0) return MapTargetType(firstKnownType);
            }
            return MapTargetType(fallbackTargetType);
        }

        public static bool NeedsCombat(QuestStepActionKind kind) => kind == QuestStepActionKind.KillMonster;

        public static string GetDisplayText(QuestStepActionKind kind) => kind switch
        {
            QuestStepActionKind.KillMonster => "击败/破坏（需战斗，骑乘按 G 后按 H）",
            QuestStepActionKind.Talk => "与 NPC 对话",
            QuestStepActionKind.EnterZone => "进入区域",
            QuestStepActionKind.Operate => "场景交互",
            QuestStepActionKind.AutoFlow => "自动演出",
            QuestStepActionKind.TriggerCount => "触发计数",
            QuestStepActionKind.Other => "其他目标",
            _ => "未知",
        };

        private static string CollectActionText(QuestStepData step)
        {
            var parts = new List<string> { step.Title ?? string.Empty };
            for (int i = 0; i < step.Goals.Count; i++)
            {
                QuestGoalData? goal = step.Goals[i];
                if (goal == null) continue;
                parts.Add(goal.Description ?? string.Empty);
                parts.Add(goal.ObjectText ?? string.Empty);
                parts.Add(goal.TriggerLabel ?? string.Empty);
            }
            return string.Join(" ", parts);
        }

        private static bool ContainsCombatKeyword(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            for (int i = 0; i < CombatKeywords.Length; i++)
            {
                if (text.IndexOf(CombatKeywords[i], StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        private static QuestStepActionKind MapTargetType(int targetType) => targetType switch
        {
            TargetTypeKillMonster or TargetTypeKillMonsterGroup => QuestStepActionKind.KillMonster,
            TargetTypeNpcFlow => QuestStepActionKind.Talk,
            TargetTypeInZone => QuestStepActionKind.EnterZone,
            TargetTypeFinishOperate => QuestStepActionKind.Operate,
            TargetTypeAutoFlow => QuestStepActionKind.AutoFlow,
            TargetTypeTriggerCount => QuestStepActionKind.TriggerCount,
            0 => QuestStepActionKind.Unknown,
            _ => QuestStepActionKind.Other,
        };
    }
}
