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
    /// 任务步骤动作分类：依据解包步骤的 goals[].target_type 判断当前步骤是对话、击杀怪物还是其他类型。
    /// 109=TargetInvolveKillMonster / 137=TargetKillMonsterGroup 属于需要战斗的击杀目标；
    /// 310=TargetNpcFlow 对话；208 进入区域；302 场景交互；409 自动演出；24 触发计数。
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

        public static QuestStepActionKind Classify(QuestStepData? step, int fallbackTargetType = 0)
        {
            if (step != null && step.Goals.Count > 0)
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
                if (hasTalk) return QuestStepActionKind.Talk;
                return MapTargetType(firstKnownType);
            }
            return MapTargetType(fallbackTargetType);
        }

        public static bool NeedsCombat(QuestStepActionKind kind) => kind == QuestStepActionKind.KillMonster;

        public static string GetDisplayText(QuestStepActionKind kind) => kind switch
        {
            QuestStepActionKind.KillMonster => "击杀怪物（需战斗）",
            QuestStepActionKind.Talk => "与 NPC 对话",
            QuestStepActionKind.EnterZone => "进入区域",
            QuestStepActionKind.Operate => "场景交互",
            QuestStepActionKind.AutoFlow => "自动演出",
            QuestStepActionKind.TriggerCount => "触发计数",
            QuestStepActionKind.Other => "其他目标",
            _ => "未知",
        };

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
