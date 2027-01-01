using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Google.Protobuf;
using TrustStar.Models.AdventureIndex;
using TrustStar.Models.PlayerState;
using TrustStar.Services.AdventureIndex;
using TrustStar.Services.Protocol;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class QuestTrackingTests
    {
        // 2026-12-31 完整任务流程.pcapng 实际抓包（0x4c：30906 步骤 30906001 → 30906002）
        private const string StepChangedHex = "0a1208baf1011091adde0e18012092adde0e2802";
        // 实际抓包 0x4b：新任务 30907 加入
        private const string AcceptedHex = "0a050a03bbf101";
        // 实际抓包 0x4e：任务 30906 完成
        private const string CompletedHex = "0a0408baf101";

        [Fact]
        public void DecodeStepChanged_RealCapture_ParsesQuestAndStepIds()
        {
            bool ok = QuestProtoDecoder.TryDecodeQuestStepChanged(Convert.FromHexString(StepChangedHex), out var evt);

            Assert.True(ok);
            Assert.Equal(30906, evt.QuestId);
            Assert.Equal(30906001, evt.OldStepId);
            Assert.Equal(30906002, evt.NewStepId);
        }

        [Fact]
        public void DecodeAcceptedAndCompleted_RealCapture_ParsesQuestIds()
        {
            Assert.True(QuestProtoDecoder.TryDecodeQuestAccepted(Convert.FromHexString(AcceptedHex), out var accepted));
            Assert.Equal(30907, accepted.QuestId);

            Assert.True(QuestProtoDecoder.TryDecodeQuestCompleted(Convert.FromHexString(CompletedHex), out var completed));
            Assert.Equal(30906, completed.QuestId);
        }

        [Fact]
        public void Decoders_RejectMalformedOrEmptyPayloads()
        {
            Assert.False(QuestProtoDecoder.TryDecodeQuestStepChanged(Array.Empty<byte>(), out _));
            Assert.False(QuestProtoDecoder.TryDecodeQuestStepChanged(new byte[] { 0x0a, 0x02, 0x08, 0x01 }, out _));
            Assert.False(QuestProtoDecoder.TryDecodeQuestAccepted(new byte[] { 0xff, 0xff }, out _));
            Assert.False(QuestProtoDecoder.TryDecodeQuestCompleted(Array.Empty<byte>(), out _));
            Assert.False(QuestProtoDecoder.TryDecodeSyncTaskEntries(Array.Empty<byte>(), out _));
            Assert.False(QuestProtoDecoder.TryDecodeDirtyTaskQuestIds(Array.Empty<byte>(), out _));
        }

        [Fact]
        public void DecodeSyncTaskEntries_SyntheticPayload_ParsesEntries()
        {
            byte[] payload = BuildSyncPayload(
                (30906, 30906001, 2, 310),
                (30907, 30907002, 2, 310),
                (30032, 0, 2, 0));

            bool ok = QuestProtoDecoder.TryDecodeSyncTaskEntries(payload, out var entries);

            Assert.True(ok);
            Assert.Equal(3, entries.Count);
            Assert.Equal(30906, entries[0].QuestId);
            Assert.Equal(30906001, entries[0].StepId);
            Assert.Equal(2, entries[0].Status);
            Assert.Equal(310, entries[0].TargetType);
            Assert.Equal(30907, entries[1].QuestId);
            Assert.Equal(30907002, entries[1].StepId);
            Assert.Equal(310, entries[1].TargetType);
            Assert.Equal(0, entries[2].StepId);
        }

        [Fact]
        public void ParseDirtyFullTaskSnapshot_ParsesQuestIds_AndRejectsPartialShape()
        {
            byte[] full = BuildDirtySnapshot(171003, 30907);
            bool ok = QuestProtoDecoder.TryParseDirtyFullTaskSnapshot(full, out var ids);
            Assert.True(ok);
            Assert.Equal(new[] { 171003, 30907 }, ids);

            // 0x16 步骤增量脏包（-2,176,1,... 后还有额外子对象）不是全量快照形态，不能误当任务列表
            var partialTokens = new List<int> { -2, 192, 8, -2, 176, 1, 0, 0, 1, 30906, -2, 48, 5, 1, 0, 0, 0, 1, 9, 1, 0, 0, 0, 302, -3, 5, 0, 0, 1, 30906, -2, 24, 1, 1, 0, 0, 1, 30906002, -3, -3, -3 };
            byte[] partial = ToLittleEndian(partialTokens);
            Assert.False(QuestProtoDecoder.TryParseDirtyFullTaskSnapshot(partial, out _));
        }

        [Fact]
        public void CatalogLoader_MergesS5FullAndAllBasic_PrefersS5Details()
        {
            const string s5Json = """
            {
              "任务": [
                {
                  "quest_id": 30906, "name": "铁匠的传承", "category": "S5支线·蒙特诺尔溪谷",
                  "quest_type_name": "普通支线", "description": "说明", "start_step": 30906001, "step_count": 1,
                  "steps": [
                    {
                      "step_id": 30906001, "title": "与米歇尔对话", "next_step": 0,
                      "goals": [
                        {
                          "goal_index": 1, "target_type": 310, "target_type_name": "TargetNpcFlow",
                          "trigger_label": "与NPC对话", "desc": "与指定 NPC 对话", "npc_id": 23090601, "npc_name": "米歇尔",
                          "flow_id": 33090601, "scene_id": 10, "scene_name": "蒙特诺尔溪谷", "object_text": "米歇尔（23090601）",
                          "npc_entities_scene": [ { "uid": 1, "pos": [146.88, 364.86, -17.89] }, { "uid": 2, "pos": [57.07, 364.83, 28.1] } ]
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            """;
            const string allJson = """
            [
              { "quest_id": 30906, "name": "重复条目不应覆盖S5", "category": "其他赛季/活动", "quest_type_name": "旧", "step_count": 1 },
              { "quest_id": 50340, "name": "其他赛季任务", "category": "S5赛季任务", "quest_type_name": "支线", "step_count": 5 },
              { "quest_id": 90001, "name": "未知赛季任务", "category": "其他赛季/活动", "quest_type_name": "活动", "step_count": 2 }
            ]
            """;

            QuestCatalog catalog = QuestCatalogLoader.Parse(s5Json, allJson);

            Assert.Equal(3, catalog.TotalQuestCount);
            Assert.Equal(1, catalog.S5QuestCount);
            Assert.Equal(1, catalog.S5StepCount);

            Assert.True(catalog.TryGet(30906, out var s5));
            Assert.Equal("铁匠的传承", s5.Name);
            Assert.Equal("S5", s5.SeasonText);
            Assert.True(s5.HasStepDetails);
            var step = s5.FindStep(30906001);
            Assert.NotNull(step);
            Assert.Equal(2, step!.Goals[0].Positions.Count);
            Assert.Equal(57.07f, step.Goals[0].Positions[1].X, 3);
            Assert.Equal(28.1f, step.Goals[0].Positions[1].Z, 3);
            Assert.Equal(10, step.Goals[0].SceneId);

            Assert.True(catalog.TryGet(50340, out var otherS5));
            Assert.Equal("S5", otherS5.SeasonText);
            Assert.False(otherS5.HasStepDetails);

            Assert.True(catalog.TryGet(90001, out var unknown));
            Assert.Equal("未知", unknown.SeasonText);
        }

        [Fact]
        public void CatalogLoader_LoadsActualResourceFiles_WithExpectedCountsAndQuests()
        {
            string? assetDir = FindQuestAssetDirectory();
            Assert.False(string.IsNullOrEmpty(assetDir), "未找到仓库内任务追踪资源目录");

            QuestCatalog catalog = QuestCatalogLoader.LoadFromFiles(
                Path.Combine(assetDir!, "quests_s5_full.json"),
                Path.Combine(assetDir, "quests_all_basic.json"));

            Assert.Equal(80, catalog.S5QuestCount);
            Assert.Equal(598, catalog.S5StepCount);
            Assert.True(catalog.TotalQuestCount > 1000);

            Assert.True(catalog.TryGet(30906, out var q1));
            Assert.Equal("铁匠的传承", q1.Name);
            Assert.Equal("S5", q1.SeasonText);
            Assert.Equal(7, q1.Steps.Count);
            var s1 = q1.FindStep(30906001);
            Assert.NotNull(s1);
            Assert.Equal(310, s1!.Goals[0].TargetType);
            Assert.Equal("米歇尔", s1.Goals[0].NpcName);
            Assert.Equal(2, s1.Goals[0].Positions.Count);

            Assert.True(catalog.TryGet(30907, out var q2));
            Assert.Equal("论剑，亦论价", q2.Name);
            Assert.Equal(12, q2.Steps.Count);
            var s2 = q2.FindStep(30907005);
            Assert.NotNull(s2);
            Assert.Equal(302, s2!.Goals[0].TargetType);
            Assert.Equal(1755, s2.Goals[0].OperateId);
            Assert.False(s2.Goals[0].HasPosition);
        }

        [Fact]
        public void CatalogLoader_LoadsActualFullResource_CoversBranchHiddenQuestsAndTargetPositions()
        {
            QuestCatalog catalog = LoadActualFullCatalog();

            Assert.Equal(1369, catalog.TotalQuestCount);
            Assert.Equal(80, catalog.S5QuestCount);
            Assert.Equal(598, catalog.S5StepCount);
            Assert.Equal(1364, catalog.FullQuestCount);
            Assert.Equal(9337, catalog.FullStepCount);

            // 隐藏任务 186211「解救工匠」：击败毛球怪物（137 怪物组）带 ScenePointInfo 点位
            Assert.True(catalog.TryGet(186211, out var rescue));
            Assert.Equal("解救工匠", rescue.Name);
            var rescueStep = rescue.FindStep(186211001);
            Assert.NotNull(rescueStep);
            Assert.Equal("击败毛球怪物", rescueStep!.Title);
            Assert.Equal(137, rescueStep.Goals[0].TargetType);
            Assert.Single(rescueStep.Goals[0].Positions);
            Assert.InRange(rescueStep.Goals[0].Positions[0].X, -48.1f, -48.0f);
            Assert.InRange(rescueStep.Goals[0].Positions[0].Z, -22.8f, -22.6f);

            // 普通支线 30043「绝路无处逢生」：进入区域 224/237 有区域中心坐标，结尾 NPC 对话有坐标
            Assert.True(catalog.TryGet(30043, out var rescueQuest));
            Assert.Equal(6, rescueQuest.Steps.Count);
            var zoneStep = rescueQuest.FindStep(30043001);
            Assert.NotNull(zoneStep);
            Assert.Equal(208, zoneStep!.Goals[0].TargetType);
            Assert.Equal(224, zoneStep.Goals[0].ZoneId);
            Assert.Single(zoneStep.Goals[0].Positions);
            Assert.InRange(zoneStep.Goals[0].Positions[0].X, -57.9f, -57.8f);
            var talkStep = rescueQuest.FindStep(30043006);
            Assert.NotNull(talkStep);
            Assert.NotEmpty(talkStep!.Goals[0].Positions);

            // 30044 的进入区域、30045 的连续 NPC 对话都有目标坐标
            Assert.True(catalog.TryGet(30044, out var grassQuest));
            var grassZone = grassQuest.FindStep(30044002);
            Assert.NotNull(grassZone);
            Assert.Single(grassZone!.Goals[0].Positions);
            Assert.True(catalog.TryGet(30045, out var timeQuest));
            Assert.Equal(3, timeQuest.Steps.Count);
            var timeTalk = timeQuest.FindStep(30045001);
            Assert.NotNull(timeTalk);
            Assert.Single(timeTalk!.Goals[0].Positions);

            // 30035「在最深处」：破坏附近的浮瞳（109 击杀怪物）带怪物刷新点坐标
            Assert.True(catalog.TryGet(30035, out var deepQuest));
            var destroyStep = deepQuest.FindStep(30035003);
            Assert.NotNull(destroyStep);
            Assert.Equal(109, destroyStep!.Goals[0].TargetType);
            Assert.NotEmpty(destroyStep.Goals[0].Positions);
            Assert.Equal(QuestStepActionKind.KillMonster, QuestStepActionClassifier.Classify(destroyStep));

            // 30032 隐藏任务对话有坐标；500191 触发计数有步骤但没有坐标
            Assert.True(catalog.TryGet(30032, out var hiddenTalk));
            var hiddenTalkStep = hiddenTalk.FindStep(30032001);
            Assert.NotNull(hiddenTalkStep);
            Assert.Equal(92, hiddenTalkStep!.Goals[0].SceneId);
            Assert.Single(hiddenTalkStep.Goals[0].Positions);
            Assert.True(catalog.TryGet(500191, out var triggerQuest));
            Assert.Equal("未命名任务 #500191", triggerQuest.Name);
            var triggerStep = triggerQuest.FindStep(500191001);
            Assert.NotNull(triggerStep);
            Assert.Equal(24, triggerStep!.Goals[0].TargetType);
            Assert.False(triggerStep.Goals[0].HasPosition);

            // 30668 的多个场景交互目标都有各自坐标；S5 的 30907005 场景交互也能从完整库拿到坐标
            Assert.True(catalog.TryGet(30668, out var mushroomQuest));
            var interactStep = mushroomQuest.FindStep(30668006);
            Assert.NotNull(interactStep);
            Assert.Equal(3, interactStep!.Goals.Count);
            Assert.All(interactStep.Goals, g => Assert.Single(g.Positions));
            Assert.True(catalog.TryGet(30907, out var s5Quest));
            var s5Operate = s5Quest.FindStep(30907005);
            Assert.NotNull(s5Operate);
            Assert.Equal(1755, s5Operate!.Goals[0].OperateId);
            Assert.Single(s5Operate.Goals[0].Positions);

            // 特殊剧情场景 51302 没有同场景 NPC 实体：target_positions 为空时不能回退到其他场景 NPC 坐标
            Assert.True(catalog.TryGet(1851302, out var storyQuest));
            var storyStep = storyQuest.FindStep(1851302001);
            Assert.NotNull(storyStep);
            Assert.Equal(51302, storyStep!.Goals[0].SceneId);
            Assert.False(storyStep.Goals[0].HasPosition);
        }

        [Fact]
        public void CatalogLoader_FullJsonTargetPositions_DoesNotFallbackWhenEmpty_AndSkipsInvalidPoints()
        {
            const string fullJson = """
            {
              "任务": [
                {
                  "quest_id": 41001, "name": "全量坐标测试", "category": "其他赛季/活动",
                  "quest_type_name": "普通支线", "description": "说明", "start_step": 41001001, "step_count": 1,
                  "steps": [
                    {
                      "step_id": 41001001, "title": "测试步骤", "next_step": 0,
                      "goals": [
                        {
                          "goal_index": 1, "target_type": 310, "target_type_name": "TargetNpcFlow",
                          "trigger_label": "与NPC对话", "desc": "与指定 NPC 对话", "npc_id": 1, "npc_name": "测试NPC",
                          "scene_id": 10, "scene_name": "测试场景", "object_text": "测试NPC",
                          "npc_entities_scene": [ { "uid": 1, "pos": [1.0, 2.0, 3.0] } ],
                          "target_positions": []
                        },
                        {
                          "goal_index": 2, "target_type": 208, "target_type_name": "TargetInZone",
                          "trigger_label": "进入区域", "desc": "进入指定区域", "scene_id": 10, "zone_id": 2,
                          "object_text": "进入区域 2",
                          "target_positions": [
                            { "uid": 2, "pos": [10.0, 20.0, 30.0] },
                            { "uid": 3, "pos": [1.0, 2.0] },
                            { "uid": 4, "pos": null }
                          ]
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            """;

            QuestCatalog catalog = QuestCatalogLoader.Parse("{\"任务\":[]}", "[]", fullJson);

            Assert.Equal(1, catalog.TotalQuestCount);
            Assert.Equal(1, catalog.FullQuestCount);
            Assert.Equal(1, catalog.FullStepCount);
            Assert.True(catalog.TryGet(41001, out var quest));
            var step = quest.FindStep(41001001);
            Assert.NotNull(step);
            // 显式给出空 target_positions 时，不能回退读取 npc_entities_scene
            Assert.False(step!.Goals[0].HasPosition);
            // 非法/不完整坐标被跳过，只保留有效坐标
            Assert.Single(step.Goals[1].Positions);
            Assert.Equal(10.0f, step.Goals[1].Positions[0].X, 3);
            Assert.Equal(30.0f, step.Goals[1].Positions[0].Z, 3);

            Assert.Throws<InvalidDataException>(() => QuestCatalogLoader.Parse("{\"任务\":[]}", "[]", "   "));
            Assert.Throws<InvalidDataException>(() => QuestCatalogLoader.Parse("{\"任务\":[]}", "[]", "{}"));
        }

        [Fact]
        public void State_FullCatalog_ComputesCombatAndDistanceForBranchAndHiddenQuests()
        {
            QuestCatalog catalog = LoadActualFullCatalog();
            var state = new QuestTrackingState();
            state.SetCatalog(catalog);

            // 186211「解救工匠」击败毛球怪物：137 目标带怪物组点位，可计算距离且判定需要战斗
            state.ApplyStepChanged(186211, 0, 186211001);
            var rescuePlayer = new PlayerStateSnapshot
            {
                HasSceneInfo = true, SceneId = 91, SceneName = "陷落回廊",
                HasPosition = true, X = -48.0f, Y = 52.0f, Z = -22.7f,
            };
            var rescueSnap = state.BuildSnapshot(rescuePlayer, "未启动");
            Assert.True(state.CurrentStepNeedsCombat);
            Assert.True(state.TryGetCurrentTargetDistance(rescuePlayer, out double rescueDistance));
            Assert.InRange(rescueDistance, 0.0, 0.2);
            Assert.Contains("米", rescueSnap.DistanceText);

            // 30035「在最深处」破坏附近的浮瞳：109 目标带怪物刷新点坐标，可计算距离
            state.ApplyStepChanged(30035, 0, 30035003);
            var deepPlayer = new PlayerStateSnapshot
            {
                HasSceneInfo = true, SceneId = 92, SceneName = "晦暗之底",
                HasPosition = true, X = -34.1f, Y = 151.0f, Z = -29.9f,
            };
            Assert.True(state.CurrentStepNeedsCombat);
            Assert.True(state.TryGetCurrentTargetDistance(deepPlayer, out double deepDistance));
            Assert.InRange(deepDistance, 0.0, 0.2);

            // 30043「绝路无处逢生」进入区域 224：区域中心坐标可计算距离
            state.ApplyStepChanged(30043, 0, 30043001);
            var zonePlayer = new PlayerStateSnapshot
            {
                HasSceneInfo = true, SceneId = 91, SceneName = "陷落回廊",
                HasPosition = true, X = -57.9f, Y = 58.0f, Z = -214.1f,
            };
            Assert.False(state.CurrentStepNeedsCombat);
            Assert.True(state.TryGetCurrentTargetDistance(zonePlayer, out double zoneDistance));
            Assert.InRange(zoneDistance, 0.0, 0.2);
        }

        [Fact]
        public void State_BeforeAndAfterCatalogLoad_ShowsUnpackedAndDistance()
        {
            var state = new QuestTrackingState();
            state.ApplyFullSnapshot(new[] { new QuestTaskEntry { QuestId = 30906, StepId = 30906001, Status = 2, TargetType = 310 } });
            var player = PlayerAtScene10(57.0f, 367.0f, 28.0f);

            var before = state.BuildSnapshot(player, "未启动");
            Assert.False(before.DatasetLoaded);
            Assert.True(before.HasCurrentQuest);
            Assert.Equal("未解包任务 #30906", before.CurrentTitle);
            Assert.Contains("加载任务数据", before.DistanceText);

            state.SetCatalog(LoadActualCatalog());
            var after = state.BuildSnapshot(player, "未启动");
            Assert.True(after.DatasetLoaded);
            Assert.Equal("铁匠的传承", after.CurrentTitle);
            Assert.Contains("赛季 S5", after.CurrentMetaText);
            Assert.Contains("第 1/7 步", after.CurrentStepText);
            Assert.Contains("米歇尔", after.CurrentGoalText);
            Assert.Contains("米歇尔", after.DistanceText);
            Assert.Contains("米", after.DistanceText);
            Assert.Single(after.ActiveQuests);
        }

        [Fact]
        public void State_StepChangedAndCompleted_UpdatesCurrentAndDistance()
        {
            var state = new QuestTrackingState();
            state.SetCatalog(LoadActualCatalog());
            var player = PlayerAtScene10(57.0f, 367.0f, 28.0f);

            state.ApplyStepChanged(30906, 30906001, 30906002);
            var snap = state.BuildSnapshot(player, "未启动");
            Assert.Equal(30906, state.CurrentQuestId);
            Assert.Contains("第 2/7 步", snap.CurrentStepText);
            Assert.Contains("交互 ID（1744）", snap.DistanceText);

            state.ApplyCompleted(30906);
            var afterComplete = state.BuildSnapshot(player, "未启动");
            Assert.False(afterComplete.HasCurrentQuest);
            Assert.Empty(afterComplete.ActiveQuests);

            state.ApplyAccepted(30907);
            state.ApplyStepChanged(30907, 30907001, 30907002);
            var q2 = state.BuildSnapshot(player, "未启动");
            Assert.Equal("论剑，亦论价", q2.CurrentTitle);
            Assert.Contains("第 2/12 步", q2.CurrentStepText);
            Assert.Contains("瓦林", q2.DistanceText);
        }

        [Fact]
        public void State_CrossSceneAndNoPosition_ReportsDistanceLimitation()
        {
            var state = new QuestTrackingState();
            state.SetCatalog(LoadActualCatalog());
            state.ApplyStepChanged(30906, 0, 30906001);

            var otherScene = new PlayerStateSnapshot
            {
                HasSceneInfo = true, SceneId = 9, SceneName = "巴哈马尔高原", HasPosition = true,
                X = 57.0f, Y = 367.0f, Z = 28.0f,
            };
            var cross = state.BuildSnapshot(otherScene, "未启动");
            Assert.Contains("不在同一场景", cross.DistanceText);

            var noPosition = new PlayerStateSnapshot
            {
                HasSceneInfo = true, SceneId = 10, SceneName = "蒙特诺尔溪谷", HasPosition = false,
            };
            var waiting = state.BuildSnapshot(noPosition, "未启动");
            Assert.Contains("等待角色坐标", waiting.DistanceText);
        }

        [Fact]
        public void State_SelectQuestAndFullSnapshotReplacement_Works()
        {
            var state = new QuestTrackingState();
            state.SetCatalog(LoadActualCatalog());
            state.ApplyFullSnapshot(new[]
            {
                new QuestTaskEntry { QuestId = 30906, StepId = 30906001, Status = 2 },
                new QuestTaskEntry { QuestId = 30907, StepId = 30907001, Status = 2 },
            });
            var emptyPlayer = new PlayerStateSnapshot();
            Assert.Equal(30906, state.CurrentQuestId);

            state.ApplyStepChanged(30907, 30907001, 30907002);
            Assert.Equal(30907, state.CurrentQuestId);
            Assert.True(state.SelectQuest(30906));
            Assert.Equal(30906, state.CurrentQuestId);
            Assert.False(state.SelectQuest(99999));

            // 再次 0x15 全量时保留仍存在的当前任务
            state.ApplyFullSnapshot(new[]
            {
                new QuestTaskEntry { QuestId = 30907, StepId = 30907002, Status = 2 },
                new QuestTaskEntry { QuestId = 30906, StepId = 30906002, Status = 2 },
            });
            Assert.Equal(30906, state.CurrentQuestId);
            var snap = state.BuildSnapshot(emptyPlayer, "未启动");
            Assert.Equal(2, snap.ActiveQuests.Count);
            Assert.True(snap.ActiveQuests[0].IsCurrent);
            Assert.Equal(30906, snap.ActiveQuests[0].QuestId);
        }

        [Fact]
        public void State_DirtyQuestIds_OnlyAddsMissingWithoutOverwritingStep()
        {
            var state = new QuestTrackingState();
            state.SetCatalog(LoadActualCatalog());
            state.ApplyFullSnapshot(new[] { new QuestTaskEntry { QuestId = 30906, StepId = 30906001, Status = 2 } });
            state.ApplyDirtyQuestIds(new[] { 30906, 30907 });

            Assert.Equal(2, state.ActiveCount);
            Assert.Equal(30906, state.CurrentQuestId);
            var snap = state.BuildSnapshot(new PlayerStateSnapshot(), "未启动");
            var q1 = Assert.Single(snap.ActiveQuests, i => i.QuestId == 30906);
            Assert.Contains("第 1/7 步", q1.StepText);
            var q2 = Assert.Single(snap.ActiveQuests, i => i.QuestId == 30907);
            Assert.Contains("等待步骤信息", q2.StepText);
        }

        private static QuestCatalog LoadActualFullCatalog()
        {
            string? assetDir = FindQuestAssetDirectory();
            Assert.False(string.IsNullOrEmpty(assetDir));
            return QuestCatalogLoader.LoadFromFiles(
                Path.Combine(assetDir!, "quests_s5_full.json"),
                Path.Combine(assetDir, "quests_all_basic.json"),
                Path.Combine(assetDir, "quests_all_full.json"));
        }

        private static QuestCatalog LoadActualCatalog()
        {
            string? assetDir = FindQuestAssetDirectory();
            Assert.False(string.IsNullOrEmpty(assetDir));
            return QuestCatalogLoader.LoadFromFiles(
                Path.Combine(assetDir!, "quests_s5_full.json"),
                Path.Combine(assetDir, "quests_all_basic.json"));
        }

        private static string? FindQuestAssetDirectory()
        {
            string? dir = AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(dir))
            {
                string candidate = Path.Combine(dir, "src", "TrustStar", "Assets", "Data", "AdventureIndex", "QuestTracking");
                if (Directory.Exists(candidate)) return candidate;
                dir = Directory.GetParent(dir)?.FullName;
            }
            return null;
        }

        private static PlayerStateSnapshot PlayerAtScene10(float x, float y, float z) => new()
        {
            HasSceneInfo = true,
            SceneId = 10,
            SceneName = "蒙特诺尔溪谷",
            RawSceneName = "蒙特诺尔溪谷1线",
            Channel = 1,
            HasPosition = true,
            X = x,
            Y = y,
            Z = z,
        };

        private static byte[] BuildSyncPayload(params (int QuestId, int StepId, int Status, int TargetType)[] entries)
        {
            using var containerStream = new MemoryStream();
            var containerOut = new CodedOutputStream(containerStream);
            foreach (var (questId, stepId, status, targetType) in entries)
            {
                byte[] detail = BuildTaskDetail(questId, stepId, status, targetType);
                using var entryStream = new MemoryStream();
                var entryOut = new CodedOutputStream(entryStream);
                entryOut.WriteTag(1, WireFormat.WireType.Varint);
                entryOut.WriteInt32(questId);
                entryOut.WriteTag(2, WireFormat.WireType.LengthDelimited);
                entryOut.WriteBytes(ByteString.CopyFrom(detail));
                entryOut.Flush();
                containerOut.WriteTag(1, WireFormat.WireType.LengthDelimited);
                containerOut.WriteBytes(ByteString.CopyFrom(entryStream.ToArray()));
            }
            containerOut.Flush();

            using var charStream = new MemoryStream();
            var charOut = new CodedOutputStream(charStream);
            charOut.WriteTag(8, WireFormat.WireType.LengthDelimited);
            charOut.WriteBytes(ByteString.CopyFrom(containerStream.ToArray()));
            charOut.Flush();

            using var payloadStream = new MemoryStream();
            var payloadOut = new CodedOutputStream(payloadStream);
            payloadOut.WriteTag(1, WireFormat.WireType.LengthDelimited);
            payloadOut.WriteBytes(ByteString.CopyFrom(charStream.ToArray()));
            payloadOut.Flush();
            return payloadStream.ToArray();
        }

        private static byte[] BuildTaskDetail(int questId, int stepId, int status, int targetType)
        {
            using var goalStream = new MemoryStream();
            var goalOut = new CodedOutputStream(goalStream);
            goalOut.WriteTag(2, WireFormat.WireType.Varint);
            goalOut.WriteInt32(targetType);
            goalOut.Flush();

            using var detailStream = new MemoryStream();
            var detailOut = new CodedOutputStream(detailStream);
            detailOut.WriteTag(1, WireFormat.WireType.Varint);
            detailOut.WriteInt32(questId);
            detailOut.WriteTag(2, WireFormat.WireType.Varint);
            detailOut.WriteInt32(stepId);
            detailOut.WriteTag(3, WireFormat.WireType.Varint);
            detailOut.WriteInt32(status);
            detailOut.WriteTag(9, WireFormat.WireType.LengthDelimited);
            detailOut.WriteBytes(ByteString.CopyFrom(goalStream.ToArray()));
            detailOut.Flush();
            return detailStream.ToArray();
        }

        private static byte[] BuildDirtySnapshot(params int[] questIds)
        {
            var tokens = new List<int> { -2, 0, 8, -2, 0, 1, 0, 0, questIds.Length };
            foreach (int questId in questIds)
            {
                // 每个任务子对象：48 字节负载（12 个 int32，最后一个 310 为目标类型）+ 结束标记 -3
                tokens.Add(questId);
                tokens.Add(-2);
                tokens.Add(48);
                tokens.AddRange(new[] { 5, 1, 0, 0, 0, 1, 9, 1, 0, 0, 0, questId == 30906 ? 310 : 0, -3 });
            }
            tokens.Add(-3);
            tokens.Add(-3);
            return ToLittleEndian(tokens);
        }

        private static byte[] ToLittleEndian(List<int> tokens)
        {
            byte[] bytes = new byte[tokens.Count * 4];
            for (int i = 0; i < tokens.Count; i++)
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4, 4), tokens[i]);
            return bytes;
        }
    }
}
