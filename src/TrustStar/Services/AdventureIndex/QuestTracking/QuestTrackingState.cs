using System;
using System.Collections.Generic;
using System.Linq;
using TrustStar.Models.AdventureIndex;
using TrustStar.Models.PlayerState;

namespace TrustStar.Services.AdventureIndex
{
    /// <summary>
    /// 任务追踪纯状态机（不涉及线程/UI/输入）：
    /// 维护抓包识别到的已接任务与当前任务，结合手动加载的解包任务库生成只读快照与水平距离。
    /// 0x15 全量替换已接任务列表；0x4c 切换当前步骤并设为当前任务；0x4b 新任务加入；0x4e 任务完成移除。
    /// </summary>
    public sealed class QuestTrackingState
    {
        private sealed class ActiveQuestState
        {
            public int QuestId;
            public int StepId;
            public int Status;
            public int TargetType;
            public long Order;
        }

        private readonly Dictionary<int, ActiveQuestState> _active = new();
        private QuestCatalog? _catalog;
        private int _currentQuestId;
        private long _orderSequence;

        public int CurrentQuestId => _currentQuestId;
        public int ActiveCount => _active.Count;
        public QuestCatalog? Catalog => _catalog;

        public int CurrentStepId =>
            _currentQuestId > 0 && _active.TryGetValue(_currentQuestId, out var current) ? current.StepId : 0;

        /// <summary>当前步骤动作类型：优先解包步骤明细，步骤缺失时用 0x15 的目标类型兜底；未加载任务库或未识别任务时返回 Unknown。</summary>
        public QuestStepActionKind CurrentActionKind
        {
            get
            {
                if (_currentQuestId <= 0 || _catalog == null) return QuestStepActionKind.Unknown;
                if (!_active.TryGetValue(_currentQuestId, out var state)) return QuestStepActionKind.Unknown;
                QuestStepData? step = null;
                if (_catalog.TryGet(_currentQuestId, out var def)) step = def.FindStep(state.StepId);
                return QuestStepActionClassifier.Classify(step, state.TargetType);
            }
        }

        /// <summary>当前步骤是否需要战斗（击败/破坏等需要按 G 下车后按 H 自动战斗的目标）。</summary>
        public bool CurrentStepNeedsCombat => QuestStepActionClassifier.NeedsCombat(CurrentActionKind);

        /// <summary>当前步骤目标与角色的水平 X/Z 距离（米）；无目标坐标、缺角色坐标或跨场景时返回 false。</summary>
        public bool TryGetCurrentTargetDistance(PlayerStateSnapshot player, out double distance)
        {
            distance = 0;
            if (player == null || _currentQuestId <= 0 || _catalog == null) return false;
            if (!_active.TryGetValue(_currentQuestId, out var state)) return false;
            if (!_catalog.TryGet(_currentQuestId, out var def) || !def.HasStepDetails) return false;
            var step = def.FindStep(state.StepId);
            if (step == null) return false;
            return TryResolveTargetDistance(step, player, out distance, out _, out _);
        }

        public void SetCatalog(QuestCatalog catalog)
        {
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        /// <summary>0x15 登录/切场景全量任务容器：整表替换已接任务；当前任务仍存在则保留，否则取第一条。</summary>
        public void ApplyFullSnapshot(IReadOnlyList<QuestTaskEntry> entries)
        {
            _active.Clear();
            if (entries != null)
            {
                foreach (var entry in entries)
                {
                    if (entry == null || entry.QuestId <= 0) continue;
                    _active[entry.QuestId] = new ActiveQuestState
                    {
                        QuestId = entry.QuestId,
                        StepId = entry.StepId,
                        Status = entry.Status,
                        TargetType = entry.TargetType,
                        Order = ++_orderSequence,
                    };
                }
            }

            if (_currentQuestId <= 0 || !_active.ContainsKey(_currentQuestId))
            {
                _currentQuestId = 0;
                foreach (var entry in entries ?? Array.Empty<QuestTaskEntry>())
                {
                    if (entry != null && entry.QuestId > 0)
                    {
                        _currentQuestId = entry.QuestId;
                        break;
                    }
                }
            }
        }

        /// <summary>0x16 全量任务脏容器只提供 questId 列表：只补缺失的已接任务，不覆盖 0x15 已拿到的 stepId。</summary>
        public void ApplyDirtyQuestIds(IReadOnlyList<int> questIds)
        {
            if (questIds == null) return;
            foreach (int questId in questIds)
            {
                if (questId <= 0 || _active.ContainsKey(questId)) continue;
                _active[questId] = new ActiveQuestState { QuestId = questId, Order = ++_orderSequence };
            }
            if (_currentQuestId <= 0 && questIds.Count > 0)
            {
                foreach (int questId in questIds)
                {
                    if (_active.ContainsKey(questId)) { _currentQuestId = questId; break; }
                }
            }
        }

        /// <summary>0x4c：更新当前步骤，并把该任务设为当前识别任务。</summary>
        public void ApplyStepChanged(int questId, int oldStepId, int newStepId)
        {
            if (questId <= 0 || newStepId <= 0) return;
            if (!_active.TryGetValue(questId, out var state))
            {
                state = new ActiveQuestState { QuestId = questId };
                _active[questId] = state;
            }
            state.StepId = newStepId;
            state.Status = 2;
            // 0x15 的 TargetType 只对应下发时的旧步骤；0x4c 切到新步骤后清空，避免任务库缺少该步骤时沿用旧目标类型误判战斗
            state.TargetType = 0;
            state.Order = ++_orderSequence;
            _currentQuestId = questId;
        }

        /// <summary>0x4b：新任务加入，作为当前识别任务。</summary>
        public void ApplyAccepted(int questId)
        {
            if (questId <= 0) return;
            if (!_active.TryGetValue(questId, out var state))
            {
                state = new ActiveQuestState { QuestId = questId, Status = 2 };
                _active[questId] = state;
            }
            state.Order = ++_orderSequence;
            _currentQuestId = questId;
        }

        /// <summary>0x4e：任务完成移除；若移除的是当前任务，切到最近更新的剩余已接任务。</summary>
        public void ApplyCompleted(int questId)
        {
            if (questId <= 0) return;
            _active.Remove(questId);
            if (_currentQuestId != questId) return;
            _currentQuestId = 0;
            long bestOrder = long.MinValue;
            foreach (var state in _active.Values)
            {
                if (state.Order > bestOrder)
                {
                    bestOrder = state.Order;
                    _currentQuestId = state.QuestId;
                }
            }
        }

        /// <summary>玩家在 UI 上手动切换当前任务；返回是否切换成功。</summary>
        public bool SelectQuest(int questId)
        {
            if (questId <= 0 || !_active.ContainsKey(questId)) return false;
            _currentQuestId = questId;
            return true;
        }

        public QuestTrackingSnapshot BuildSnapshot(PlayerStateSnapshot player, string automationStatusText)
        {
            player ??= new PlayerStateSnapshot();
            string positionText = BuildPositionText(player);

            string datasetText = _catalog == null
                ? "尚未加载任务数据"
                : _catalog.FullQuestCount > 0
                    ? $"已加载任务库：全量索引 {_catalog.TotalQuestCount} 个任务 · 完整步骤 {_catalog.FullQuestCount} 个任务 / {_catalog.FullStepCount} 步"
                    : $"已加载任务库：全量索引 {_catalog.TotalQuestCount} 个任务 · S5 完整数据 {_catalog.S5QuestCount} 个任务 / {_catalog.S5StepCount} 步";

            var items = BuildActiveItems(out var currentItem);
            CurrentQuestInfo? currentInfo = BuildCurrentInfo(currentItem, player);

            if (currentInfo == null)
            {
                return new QuestTrackingSnapshot
                {
                    DatasetLoaded = _catalog != null,
                    DatasetText = datasetText,
                    DatasetQuestCount = _catalog?.TotalQuestCount ?? 0,
                    DatasetS5StepCount = _catalog?.S5StepCount ?? 0,
                    HasCurrentQuest = false,
                    DistanceText = _catalog == null ? "加载任务数据后自动计算目标距离" : string.Empty,
                    PositionText = positionText,
                    AutomationStatusText = automationStatusText ?? "未启动",
                    ActiveQuests = items,
                };
            }

            return new QuestTrackingSnapshot
            {
                DatasetLoaded = _catalog != null,
                DatasetText = datasetText,
                DatasetQuestCount = _catalog?.TotalQuestCount ?? 0,
                DatasetS5StepCount = _catalog?.S5StepCount ?? 0,
                HasCurrentQuest = true,
                CurrentQuestId = currentInfo.QuestId,
                CurrentTitle = currentInfo.Title,
                CurrentMetaText = currentInfo.MetaText,
                CurrentStepText = currentInfo.StepText,
                CurrentGoalText = currentInfo.GoalText,
                CurrentActionText = currentInfo.ActionText,
                CurrentNeedsCombat = currentInfo.NeedsCombat,
                DistanceText = currentInfo.DistanceText,
                PositionText = positionText,
                AutomationStatusText = automationStatusText ?? "未启动",
                ActiveQuests = items,
            };
        }

        private sealed record CurrentQuestInfo(
            int QuestId,
            string Title,
            string MetaText,
            string StepText,
            string GoalText,
            string ActionText,
            bool NeedsCombat,
            string DistanceText);

        private List<QuestProgressItem> BuildActiveItems(out QuestProgressItem? currentItem)
        {
            currentItem = null;
            if (_active.Count == 0) return new List<QuestProgressItem>();

            var ordered = _active.Values
                .OrderByDescending(s => s.QuestId == _currentQuestId)
                .ThenByDescending(s => s.Order)
                .ToList();
            var items = new List<QuestProgressItem>(ordered.Count);
            foreach (var state in ordered)
            {
                bool isCurrent = state.QuestId == _currentQuestId;
                var item = BuildProgressItem(state, isCurrent);
                if (isCurrent) currentItem = item;
                items.Add(item);
            }
            return items;
        }

        private QuestProgressItem BuildProgressItem(ActiveQuestState state, bool isCurrent)
        {
            QuestDefinition? def = null;
            if (_catalog != null) _catalog.TryGet(state.QuestId, out def);

            if (def == null)
            {
                string name = $"未解包任务 #{state.QuestId}";
                string meta = _catalog == null ? "任务库未加载" : "任务库未收录";
                string step = state.StepId > 0 ? $"步骤 ID {state.StepId}（无解包明细）" : "等待步骤推送";
                return new QuestProgressItem { QuestId = state.QuestId, Name = name, MetaText = meta, StepText = step, IsCurrent = isCurrent };
            }

            return new QuestProgressItem
            {
                QuestId = state.QuestId,
                Name = def.Name,
                MetaText = BuildMetaText(def),
                StepText = BuildStepText(def, state.StepId),
                IsCurrent = isCurrent,
            };
        }

        private CurrentQuestInfo? BuildCurrentInfo(QuestProgressItem? currentItem, PlayerStateSnapshot player)
        {
            if (currentItem == null || _currentQuestId <= 0) return null;
            if (!_active.TryGetValue(_currentQuestId, out var state)) return null;

            QuestDefinition? def = null;
            if (_catalog != null) _catalog.TryGet(state.QuestId, out def);

            if (def == null)
            {
                string meta = _catalog == null
                    ? $"任务 ID {state.QuestId} · 任务库未加载"
                    : $"任务 ID {state.QuestId} · 任务库未收录该任务";
                string step = state.StepId > 0 ? $"步骤 ID {state.StepId}（无步骤解包明细）" : "等待步骤信息（0x4c / 0x15）";
                string goal = _catalog == null ? "加载任务数据后显示任务名称、赛季与步骤" : "该任务不在解包任务库中，仅能显示抓包任务 ID 与步骤 ID";
                QuestStepActionKind fallbackKind = QuestStepActionClassifier.Classify(null, state.TargetType);
                string action = _catalog == null
                    ? "当前动作：加载任务数据后判断"
                    : (fallbackKind == QuestStepActionKind.Unknown
                        ? "当前动作：未知（任务未收录）"
                        : $"当前动作：{QuestStepActionClassifier.GetDisplayText(fallbackKind)}（按 0x15 目标类型兜底）");
                string dist = _catalog == null ? "加载任务数据后自动计算目标距离" : "任务库未收录该任务，无法计算距离";
                return new CurrentQuestInfo(state.QuestId, currentItem.Name, meta, step, goal, action, QuestStepActionClassifier.NeedsCombat(fallbackKind), dist);
            }

            var stepData = def.FindStep(state.StepId);
            string stepText = BuildStepText(def, state.StepId);
            string goalText;
            if (stepData != null)
                goalText = string.IsNullOrWhiteSpace(stepData.GoalSummary) ? "当前步骤无目标描述" : stepData.GoalSummary;
            else if (!def.HasStepDetails)
                goalText = "该任务暂无解包步骤明细（当前任务库未收录该任务的步骤）";
            else if (state.StepId <= 0)
                goalText = "等待步骤推送（0x4c / 0x15）";
            else
                goalText = $"抓包步骤 ID {state.StepId} 不在任务 {def.QuestId} 的解包步骤中";

            QuestStepActionKind actionKind = QuestStepActionClassifier.Classify(stepData, state.TargetType);
            string actionText;
            if (stepData != null)
            {
                actionText = $"当前动作：{QuestStepActionClassifier.GetDisplayText(actionKind)}";
            }
            else if (actionKind != QuestStepActionKind.Unknown)
            {
                actionText = $"当前动作：{QuestStepActionClassifier.GetDisplayText(actionKind)}（按 0x15 目标类型兜底）";
            }
            else if (!def.HasStepDetails)
                actionText = "当前动作：无步骤明细，无法判断";
            else if (state.StepId <= 0)
                actionText = "当前动作：等待步骤推送";
            else
                actionText = "当前动作：当前步骤不在解包数据中，无法判断";
            bool needsCombat = QuestStepActionClassifier.NeedsCombat(actionKind);

            string metaText = $"任务 ID {def.QuestId} · {BuildMetaText(def)}";
            return new CurrentQuestInfo(
                state.QuestId,
                def.Name,
                metaText,
                stepText,
                goalText,
                actionText,
                needsCombat,
                BuildDistanceText(def, state, stepData, player));
        }

        private static string BuildMetaText(QuestDefinition def)
        {
            var parts = new List<string>(3);
            parts.Add($"赛季 {def.SeasonText}");
            if (!string.IsNullOrWhiteSpace(def.Category)) parts.Add(def.Category);
            if (!string.IsNullOrWhiteSpace(def.QuestTypeName)) parts.Add(def.QuestTypeName);
            return string.Join(" · ", parts);
        }

        private static string BuildStepText(QuestDefinition def, int stepId)
        {
            if (stepId <= 0) return "等待步骤信息（0x4c / 0x15）";
            if (!def.HasStepDetails) return $"步骤 ID {stepId}（无步骤解包明细）";
            int index = def.IndexOfStep(stepId);
            if (index < 0) return $"步骤 ID {stepId}（不在该任务解包步骤中）";
            var step = def.Steps[index];
            return string.IsNullOrWhiteSpace(step.Title)
                ? $"第 {index + 1}/{def.Steps.Count} 步"
                : $"第 {index + 1}/{def.Steps.Count} 步：{step.Title}";
        }

        private static string BuildDistanceText(QuestDefinition def, ActiveQuestState state, QuestStepData? step, PlayerStateSnapshot player)
        {
            if (!def.HasStepDetails) return "该任务无解包步骤，无法计算目标距离";
            if (step == null) return state.StepId <= 0 ? "等待步骤推送（0x4c）后计算距离" : "当前步骤不在解包数据中，无法计算距离";
            if (!TryResolveTargetDistance(step, player, out double minDistance, out QuestGoalData? target, out string failureText))
                return failureText;

            QuestGoalData resolvedTarget = target!;
            string who = !string.IsNullOrWhiteSpace(resolvedTarget.NpcName)
                ? resolvedTarget.NpcName
                : (!string.IsNullOrWhiteSpace(resolvedTarget.TriggerLabel) ? resolvedTarget.TriggerLabel : "目标");
            return $"距{who}约 {minDistance:F1} 米（水平 X/Z）";
        }

        /// <summary>解析步骤目标与角色的水平距离；失败时返回界面展示用的具体原因。</summary>
        private static bool TryResolveTargetDistance(
            QuestStepData step,
            PlayerStateSnapshot player,
            out double minDistance,
            out QuestGoalData? target,
            out string failureText)
        {
            minDistance = 0;
            target = null;
            failureText = string.Empty;
            if (step.Goals.Count == 0)
            {
                failureText = "当前步骤没有目标数据";
                return false;
            }

            for (int i = 0; i < step.Goals.Count; i++)
            {
                if (step.Goals[i].HasPosition)
                {
                    target = step.Goals[i];
                    break;
                }
            }
            if (target == null)
            {
                var goal = step.Goals[0];
                if (goal.TargetType == QuestStepActionClassifier.TargetTypeInZone)
                    failureText = $"无法计算距离：进入区域目标只下发区域 ID（{goal.ZoneId}）";
                else if (goal.TargetType == QuestStepActionClassifier.TargetTypeFinishOperate)
                    failureText = $"无法计算距离：场景交互目标只下发交互 ID（{goal.OperateId}）";
                else if (goal.TargetType == QuestStepActionClassifier.TargetTypeAutoFlow)
                    failureText = "自动演出步骤，无目标坐标";
                else
                {
                    string label = string.IsNullOrWhiteSpace(goal.TriggerLabel) ? "该" : goal.TriggerLabel;
                    failureText = $"无法计算距离：{label}目标无坐标";
                }
                return false;
            }

            if (!player.HasPosition)
            {
                failureText = "等待角色坐标（0x2e 属性 52）后计算距离";
                return false;
            }
            if (target.SceneId > 0)
            {
                if (!player.HasSceneInfo)
                {
                    failureText = "等待角色场景信息后计算距离";
                    return false;
                }
                bool sceneMatch;
                if (player.SceneId > 0)
                {
                    sceneMatch = player.SceneId == target.SceneId;
                }
                else
                {
                    string playerScene = PlayerStateSnapshot.StripChannelSuffix(player.RawSceneName ?? player.SceneName);
                    sceneMatch = string.Equals(playerScene, target.SceneName, StringComparison.Ordinal);
                }
                if (!sceneMatch)
                {
                    string targetScene = string.IsNullOrWhiteSpace(target.SceneName)
                        ? $"场景 {target.SceneId}"
                        : $"{target.SceneName}（场景 {target.SceneId}）";
                    failureText = $"目标在「{targetScene}」，当前在「{player.DisplayLocation}」，不在同一场景无法计算距离";
                    return false;
                }
            }

            float min = float.MaxValue;
            for (int i = 0; i < target.Positions.Count; i++)
            {
                var pos = target.Positions[i];
                float dx = player.X - pos.X;
                float dz = player.Z - pos.Z;
                float distance = MathF.Sqrt(dx * dx + dz * dz);
                if (distance < min) min = distance;
            }
            minDistance = min;
            return true;
        }

        private static string BuildPositionText(PlayerStateSnapshot player)
        {
            if (!player.HasSceneInfo && !player.HasPosition) return "等待角色场景与坐标";
            if (!player.HasPosition) return $"{player.DisplayLocation} · 等待角色坐标（0x2e）";
            return $"{player.DisplayLocation} · X={player.X:F1} Z={player.Z:F1} · {player.RideStateText}";
        }
    }
}
