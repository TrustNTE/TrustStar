using System;
using System.Collections.Generic;
using TrustStar.Models.AdventureIndex;
using TrustStar.Models.PlayerState;
using TrustStar.Services.AdventureIndex;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class QuestTrackingAutomationTests
    {
        private const string SyntheticS5Json = """
        {
          "任务": [
            {
              "quest_id": 40001, "name": "清剿测试", "category": "S5支线·测试",
              "quest_type_name": "普通支线", "description": "说明", "start_step": 40001001, "step_count": 1,
              "steps": [
                {
                  "step_id": 40001001, "title": "清剿森林狼", "next_step": 0,
                  "goals": [
                    {
                      "goal_index": 1, "target_type": 109, "target_type_name": "TargetInvolveKillMonster",
                      "trigger_label": "击杀怪物", "desc": "击杀指定怪物", "object_text": "森林狼"
                    }
                  ]
                }
              ]
            },
            {
              "quest_id": 40002, "name": "对话测试", "category": "S5支线·测试",
              "quest_type_name": "普通支线", "description": "说明", "start_step": 40002001, "step_count": 1,
              "steps": [
                {
                  "step_id": 40002001, "title": "与米歇尔对话", "next_step": 0,
                  "goals": [
                    {
                      "goal_index": 1, "target_type": 310, "target_type_name": "TargetNpcFlow",
                      "trigger_label": "与NPC对话", "desc": "与指定 NPC 对话", "npc_id": 23090601, "npc_name": "米歇尔",
                      "flow_id": 33090601, "scene_id": 10, "scene_name": "蒙特诺尔溪谷", "object_text": "米歇尔（23090601）",
                      "npc_entities_scene": [ { "uid": 1, "pos": [10.0, 100.0, 0.0] } ]
                    }
                  ]
                }
              ]
            }
          ]
        }
        """;

        [Fact]
        public void RideState_FromAttributes_ParsesVehicleAndWalking()
        {
            Assert.False(PlayerRideState.FromAttributes(new Dictionary<int, byte[]>()).IsRiding);
            Assert.Equal("步行", PlayerRideState.Walking.DisplayText);

            var ridingAttrs = new Dictionary<int, byte[]>
            {
                [11] = new byte[] { 34 },
                [600] = EncodeVarint(12010102),
                [603] = new byte[] { 2 },
                [604] = new byte[] { 2 },
                [605] = EncodeVarint(21398720),
            };
            var riding = PlayerRideState.FromAttributes(ridingAttrs);
            Assert.True(riding.IsRiding);
            Assert.Equal(2, riding.RideStage);
            Assert.Equal(2, riding.RideType);
            Assert.Equal(12010102, riding.RideId);
            Assert.True(riding.IsVehicle);
            Assert.Equal("骑乘载具", riding.DisplayText);

            // 服务端用空值清除骑乘属性后（PacketProcessor 移除对应键）回到步行
            var cleared = new Dictionary<int, byte[]>(ridingAttrs);
            cleared.Remove(11);
            cleared.Remove(600);
            cleared.Remove(603);
            cleared.Remove(604);
            cleared.Remove(605);
            Assert.False(PlayerRideState.FromAttributes(cleared).IsRiding);

            // 仅保留 AttrRideStage=0 的清除事件：不再视为骑乘
            var stageClearedOnly = new Dictionary<int, byte[]> { [603] = new byte[] { 0 } };
            Assert.False(PlayerRideState.FromAttributes(stageClearedOnly).IsRiding);

            // 仅 AttrRideStage=2 也表示骑乘中
            var stageOnly = PlayerRideState.FromAttributes(new Dictionary<int, byte[]> { [603] = new byte[] { 2 } });
            Assert.True(stageOnly.IsRiding);
            Assert.False(stageOnly.IsVehicle);
            Assert.Equal("骑乘中", stageOnly.DisplayText);
        }

        [Fact]
        public void ActionClassifier_ClassifiesKillTalkAndOthers()
        {
            var killStep = new QuestStepData
            {
                StepId = 1,
                Goals = new[]
                {
                    new QuestGoalData { TargetType = QuestStepActionClassifier.TargetTypeKillMonster, TargetTypeName = "TargetInvolveKillMonster" },
                },
            };
            var talkStep = new QuestStepData
            {
                StepId = 2,
                Goals = new[]
                {
                    new QuestGoalData { TargetType = QuestStepActionClassifier.TargetTypeNpcFlow, TargetTypeName = "TargetNpcFlow" },
                },
            };
            var mixedStep = new QuestStepData
            {
                StepId = 3,
                Goals = new[]
                {
                    new QuestGoalData { TargetType = QuestStepActionClassifier.TargetTypeNpcFlow },
                    new QuestGoalData { TargetType = QuestStepActionClassifier.TargetTypeKillMonsterGroup },
                },
            };

            Assert.Equal(QuestStepActionKind.KillMonster, QuestStepActionClassifier.Classify(killStep));
            Assert.True(QuestStepActionClassifier.NeedsCombat(QuestStepActionKind.KillMonster));
            Assert.Contains("击败/破坏", QuestStepActionClassifier.GetDisplayText(QuestStepActionKind.KillMonster));

            Assert.Equal(QuestStepActionKind.Talk, QuestStepActionClassifier.Classify(talkStep));
            Assert.False(QuestStepActionClassifier.NeedsCombat(QuestStepActionKind.Talk));

            // 混合步骤只要有击杀目标就按需要战斗处理
            Assert.Equal(QuestStepActionKind.KillMonster, QuestStepActionClassifier.Classify(mixedStep));
            Assert.Equal(QuestStepActionKind.EnterZone, QuestStepActionClassifier.Classify(null, 208));
            Assert.Equal(QuestStepActionKind.Operate, QuestStepActionClassifier.Classify(null, 302));
            Assert.Equal(QuestStepActionKind.AutoFlow, QuestStepActionClassifier.Classify(null, 409));
            Assert.Equal(QuestStepActionKind.Unknown, QuestStepActionClassifier.Classify(null, 0));
        }

        [Fact]
        public void ActionClassifier_ClassifiesDefeatAndDestroyByText()
        {
            // 表里挂在触发计数/离开视觉层/场景交互下的击败、破坏、清除步骤，也要识别为需要战斗
            var defeatTriggerStep = new QuestStepData
            {
                StepId = 11,
                Title = "击败虚蚀娜宝，清除突然出现的虚雾",
                Goals = new[] { new QuestGoalData { TargetType = QuestStepActionClassifier.TargetTypeTriggerCount, Description = "触发计数型目标" } },
            };
            var defeatVisualStep = new QuestStepData
            {
                StepId = 12,
                Title = "击败鸮鸮",
                Goals = new[] { new QuestGoalData { TargetType = 340, Description = "离开视觉层" } },
            };
            var destroyOperateStep = new QuestStepData
            {
                StepId = 13,
                Title = "清除聚集的虚雾残痕",
                Goals = new[] { new QuestGoalData { TargetType = QuestStepActionClassifier.TargetTypeFinishOperate, Description = "与场景中的交互物件交互" } },
            };
            var hiddenDestroyStep = new QuestStepData
            {
                StepId = 14,
                Title = "破坏附近的浮瞳",
                Goals = new[] { new QuestGoalData { TargetType = QuestStepActionClassifier.TargetTypeFinishOperate } },
            };
            var resolvedTalkStep = new QuestStepData
            {
                StepId = 15,
                Title = "向艾维斯说明纠纷已解决",
                Goals = new[] { new QuestGoalData { TargetType = QuestStepActionClassifier.TargetTypeNpcFlow } },
            };
            var driveAwayStep = new QuestStepData
            {
                StepId = 16,
                Title = "驱赶出现的鸮鸮",
                Goals = new[] { new QuestGoalData { TargetType = 340, Description = "离开视觉层" } },
            };

            Assert.Equal(QuestStepActionKind.KillMonster, QuestStepActionClassifier.Classify(defeatTriggerStep));
            Assert.Equal(QuestStepActionKind.KillMonster, QuestStepActionClassifier.Classify(defeatVisualStep));
            Assert.Equal(QuestStepActionKind.KillMonster, QuestStepActionClassifier.Classify(destroyOperateStep));
            Assert.Equal(QuestStepActionKind.KillMonster, QuestStepActionClassifier.Classify(hiddenDestroyStep));
            Assert.Equal(QuestStepActionKind.KillMonster, QuestStepActionClassifier.Classify(driveAwayStep));
            // 「纠纷已解决」是对话，不是战斗
            Assert.Equal(QuestStepActionKind.Talk, QuestStepActionClassifier.Classify(resolvedTalkStep));
        }

        [Fact]
        public void State_UsesTargetTypeFallbackWhenStepDetailsMissing()
        {
            QuestCatalog catalog = QuestCatalogLoader.Parse(SyntheticS5Json, "[]");
            var state = new QuestTrackingState();
            state.SetCatalog(catalog);

            // 任务在解包库里没有该步骤明细时，用 0x15 下发的目标类型兜底识别战斗
            state.ApplyFullSnapshot(new[]
            {
                new QuestTaskEntry { QuestId = 40001, StepId = 40001999, Status = 2, TargetType = QuestStepActionClassifier.TargetTypeKillMonster },
            });
            var snap = state.BuildSnapshot(new PlayerStateSnapshot(), "未启动");
            Assert.True(state.CurrentStepNeedsCombat);
            Assert.True(snap.CurrentNeedsCombat);
            Assert.Contains("按 0x15 目标类型兜底", snap.CurrentActionText);

            // 目标类型不是战斗且文案无战斗关键词时，不误判为战斗
            state.ApplyFullSnapshot(new[]
            {
                new QuestTaskEntry { QuestId = 40002, StepId = 40002999, Status = 2, TargetType = QuestStepActionClassifier.TargetTypeNpcFlow },
            });
            Assert.False(state.CurrentStepNeedsCombat);
        }

        [Fact]
        public void State_StepChanged_DoesNotInheritStaleTargetType()
        {
            QuestCatalog catalog = QuestCatalogLoader.Parse(SyntheticS5Json, "[]");
            var state = new QuestTrackingState();
            state.SetCatalog(catalog);

            // 0x15 全量下发的旧步骤带战斗目标类型，但任务库没有该步骤
            state.ApplyFullSnapshot(new[]
            {
                new QuestTaskEntry { QuestId = 40001, StepId = 40001999, Status = 2, TargetType = QuestStepActionClassifier.TargetTypeKillMonster },
            });
            Assert.True(state.CurrentStepNeedsCombat);

            // 0x4c 切到同样没有步骤明细的新步骤后，不能继续沿用 0x15 的旧 TargetType
            state.ApplyStepChanged(40001, 40001999, 40001998);
            Assert.Equal(QuestStepActionKind.Unknown, state.CurrentActionKind);
            Assert.False(state.CurrentStepNeedsCombat);
            var snap = state.BuildSnapshot(new PlayerStateSnapshot(), "未启动");
            Assert.DoesNotContain("按 0x15 目标类型兜底", snap.CurrentActionText);

            // 新步骤在任务库中有明细时，仍按解包步骤目标类型识别为战斗
            state.ApplyStepChanged(40001, 40001998, 40001001);
            Assert.Equal(QuestStepActionKind.KillMonster, state.CurrentActionKind);
            Assert.True(state.CurrentStepNeedsCombat);
        }

        [Fact]
        public void State_ExposesCombatFlagActionTextAndTargetDistance()
        {
            QuestCatalog catalog = QuestCatalogLoader.Parse(SyntheticS5Json, "[]");
            var state = new QuestTrackingState();
            state.SetCatalog(catalog);

            state.ApplyStepChanged(40001, 0, 40001001);
            var killSnap = state.BuildSnapshot(new PlayerStateSnapshot(), "未启动");
            Assert.True(killSnap.CurrentNeedsCombat);
            Assert.Contains("击败/破坏", killSnap.CurrentActionText);
            Assert.True(state.CurrentStepNeedsCombat);
            Assert.False(state.TryGetCurrentTargetDistance(new PlayerStateSnapshot(), out _));

            state.ApplyFullSnapshot(new[] { new QuestTaskEntry { QuestId = 40002, StepId = 40002001, Status = 2, TargetType = 310 } });
            var player = new PlayerStateSnapshot
            {
                HasSceneInfo = true,
                SceneId = 10,
                SceneName = "蒙特诺尔溪谷",
                HasPosition = true,
                X = 60.0f,
                Y = 105.0f,
                Z = 0.0f,
                Ride = PlayerRideState.Walking,
            };
            var talkSnap = state.BuildSnapshot(player, "未启动");
            Assert.False(talkSnap.CurrentNeedsCombat);
            Assert.Contains("与 NPC 对话", talkSnap.CurrentActionText);
            Assert.False(state.CurrentStepNeedsCombat);
            Assert.True(state.TryGetCurrentTargetDistance(player, out double distance));
            Assert.Equal(50.0, distance, 3);
            Assert.Contains("步行", talkSnap.PositionText);

            var ridingPlayer = player with { Ride = new PlayerRideState(true, 2, 2, 12010102) };
            var ridingSnap = state.BuildSnapshot(ridingPlayer, "未启动");
            Assert.Contains("骑乘载具", ridingSnap.PositionText);
        }

        [Fact]
        public void ReachPolicy_EvaluatesProgressArrivalAndFailures()
        {
            Assert.Equal(QuestReachCheckResult.NotReached, QuestReachPolicy.EvaluateVAttempt(30.0, 29.5));
            Assert.Equal(QuestReachCheckResult.Progress, QuestReachPolicy.EvaluateVAttempt(30.0, 28.9));
            Assert.Equal(QuestReachCheckResult.Arrived, QuestReachPolicy.EvaluateVAttempt(30.0, 1.9));
            Assert.Equal(QuestReachCheckResult.Unknown, QuestReachPolicy.EvaluateVAttempt(null, 10.0));
            Assert.Equal(QuestReachCheckResult.Unknown, QuestReachPolicy.EvaluateVAttempt(10.0, null));
            Assert.Equal(QuestReachCheckResult.Unknown, QuestReachPolicy.EvaluateVAttempt(double.NaN, 1.0));

            Assert.False(QuestReachPolicy.ShouldAnnounceUnreachable(1));
            Assert.True(QuestReachPolicy.ShouldAnnounceUnreachable(QuestReachPolicy.RequiredConsecutiveFailures));
        }

        private static byte[] EncodeVarint(ulong value)
        {
            var bytes = new List<byte>();
            do
            {
                byte b = (byte)(value & 0x7F);
                value >>= 7;
                if (value != 0) b |= 0x80;
                bytes.Add(b);
            } while (value != 0);
            return bytes.ToArray();
        }
    }
}
