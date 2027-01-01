using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Google.Protobuf;
using TrustStar.Models;
using TrustStar.Models.BattleMonitor;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Interfaces;
using TrustStar.Services.Protocol;
using TrustStar.ViewModels.PersonalPanel;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class CharacterLoadoutTests
    {
        [Fact]
        public void DecodeSyncContainerData_ParsesSlotsWillsTalentsAndHeartInstrument()
        {
            byte[] payload = BuildSyncContainerPayload(includeEquipField: false, schemeId: 0);

            var info = GameProto.DecodeSyncContainerData(payload);

            Assert.NotNull(info);
            Assert.Equal(35295, info!.CharId);
            Assert.Equal(13, info.CurProfessionId);
            Assert.Equal(119, info.StageCfgId);
            Assert.True(info.HasStageCfgId);

            var loadout = info.Loadout;
            Assert.True(loadout.HasData);
            Assert.Equal(new[] { 1, 7, 8 }, loadout.Slots.Select(s => s.SlotId).ToArray());
            Assert.Equal(new[] { 2321, 3944, 3928 }, loadout.Slots.Select(s => s.SkillId).ToArray());

            Assert.Equal(2, loadout.OwnedWills.Count);
            Assert.True(loadout.SkillProgress.TryGetValue(2321, out var professionSkill));
            Assert.Equal(30, professionSkill!.Level);
            Assert.Equal(6, professionSkill.RemodelLevel);
            Assert.True(loadout.SkillProgress.TryGetValue(3944, out var willSkill));
            Assert.Equal(1, willSkill!.Level);
            Assert.Equal(5, willSkill.RemodelLevel);

            Assert.Equal(70, loadout.UsedTalentPoints);
            Assert.Equal(70, loadout.TotalTalentPoints);
            Assert.Equal(119, loadout.TalentStageCfgId);
            Assert.Equal(new[] { 70024, 10518 }, loadout.TalentNodeIds.ToArray());

            var season = Assert.Single(loadout.Seasons);
            Assert.Equal(5, season.SeasonId);
            var line = Assert.Single(season.Lines);
            Assert.Equal(800522, line.LineId);
            Assert.Equal(0, line.CurrentSchemeId);
            var template = Assert.Single(line.Templates);
            Assert.Equal(21, template.TemplateId);
            Assert.True(template.IsActive);
            Assert.Equal(new[] { 2201, 2202, 2212 }, template.NormalNodes.Select(n => n.NodeId).OrderBy(x => x).ToArray());
            Assert.All(template.NormalNodes, n => Assert.Equal(1, n.ActiveLevel));
            Assert.False(loadout.HasEquipTalentEntryField);
        }

        [Fact]
        public void DecodeSyncContainerData_ParsesEquipTalentEntriesAndSchemeId()
        {
            byte[] payload = BuildSyncContainerPayload(includeEquipField: true, schemeId: 3);

            var info = GameProto.DecodeSyncContainerData(payload);

            Assert.NotNull(info);
            var loadout = info!.Loadout;
            Assert.True(loadout.HasEquipTalentEntryField);
            var entry = Assert.Single(loadout.EquipTalentEntries);
            Assert.Equal(201, entry.SlotAttrId);
            Assert.Equal(2201, entry.EntryId);
            Assert.Equal(999, entry.StoredEntryUid);
            Assert.Equal(3, Assert.Single(Assert.Single(loadout.Seasons).Lines).CurrentSchemeId);
        }

        [Fact]
        public void DisplayBuilder_EmptySnapshot_ShowsPlaceholders()
        {
            var data = CharacterLoadoutDisplayBuilder.Build(CharacterLoadoutSnapshot.Empty, new FakeCatalog());

            Assert.False(data.HasData);
            Assert.Equal(2, data.WillSlots.Count);
            Assert.All(data.WillSlots, slot => Assert.False(slot.HasValue));
            Assert.Empty(data.Skills);
            Assert.Equal("映痕：等待抓包", data.EquipTalentText);
        }

        [Fact]
        public void DisplayBuilder_ResolvesNamesAndSummaries()
        {
            var snapshot = new CharacterLoadoutSnapshot
            {
                CharId = 35295,
                ProfessionId = 13,
                TotalTalentPoints = 70,
                UsedTalentPoints = 70,
                TalentStageCfgId = 119,
                Slots = new[]
                {
                    new LoadoutSkillSlot { SlotId = 1, SkillId = 2321 },
                    new LoadoutSkillSlot { SlotId = 7, SkillId = 3944 },
                    new LoadoutSkillSlot { SlotId = 8, SkillId = 3928 },
                },
                SkillProgress = new Dictionary<int, LoadoutSkillProgress>
                {
                    [2321] = new() { SkillId = 2321, Level = 30, RemodelLevel = 6 },
                    [3944] = new() { SkillId = 3944, Level = 1, RemodelLevel = 5 },
                    [3928] = new() { SkillId = 3928, Level = 1, RemodelLevel = 3 },
                },
                OwnedWills = new[]
                {
                    new LoadoutWillSkill { SkillId = 3944, Level = 1, RemodelLevel = 5 },
                    new LoadoutWillSkill { SkillId = 3928, Level = 1, RemodelLevel = 3 },
                },
                TalentNodeIds = new[] { 70024, 10518 },
                Seasons = new[]
                {
                    new LoadoutSeason
                    {
                        SeasonId = 5,
                        Lines = new[]
                        {
                            new LoadoutHeartLine
                            {
                                LineId = 800522,
                                CurrentSchemeId = 0,
                                Templates = new[]
                                {
                                    new LoadoutHeartTemplate
                                    {
                                        TemplateId = 21,
                                        IsActive = true,
                                        NormalNodes = new[]
                                        {
                                            new LoadoutHeartNormalNode { NodeId = 2212, ActiveLevel = 1 },
                                            new LoadoutHeartNormalNode { NodeId = 2202, ActiveLevel = 1 },
                                            new LoadoutHeartNormalNode { NodeId = 2201, ActiveLevel = 1 },
                                        },
                                    },
                                },
                            },
                        },
                    },
                },
            };

            var data = CharacterLoadoutDisplayBuilder.Build(snapshot, new FakeCatalog());

            Assert.True(data.HasData);
            var will = data.WillSlots[0];
            Assert.True(will.HasValue);
            Assert.Equal("圣域飞鱼", will.Name);
            Assert.Equal("奥义！沧澜风啸", will.SkillName);
            Assert.Contains("冷却 120s", will.MetaText);
            Assert.Contains("改造 5", will.MetaText);
            Assert.Equal("姆克尖兵", data.WillSlots[1].Name);
            Assert.Equal("已拥有意志 2 个", data.WillSummaryText);

            Assert.Equal(3, data.Skills.Count);
            Assert.Equal("Lv.30 · 改造 6", data.Skills[0].ProgressText);
            Assert.Equal("奥义槽", data.Skills[1].SlotLabel);
            Assert.Equal("绝技槽", data.Skills[2].SlotLabel);

            Assert.Equal("已用 70 / 70 点 · 2 个节点 · 阶段 119", data.TalentSummaryText);
            Assert.Equal(new[] { "火元素攻击", "耐力" }, data.Talents.Select(t => t.Name).ToArray());

            var line = Assert.Single(data.HeartLines);
            Assert.Contains("巡游心相仪", line.Title);
            Assert.Contains("远星巡游", line.Title);
            Assert.Contains("编号未随 0x15 下发", line.SchemeText);
            var template = Assert.Single(line.Templates);
            Assert.Equal("激励圣咏", template.Name);
            Assert.Equal(new[] { "激励圣咏", "激励·恩赐和声", "激励·精炼" }, template.Nodes.Select(n => n.Name).ToArray());
            Assert.Equal(new[] { "核心", "普通", "精炼" }, template.Nodes.Select(n => n.Category).ToArray());
            Assert.Equal("映痕：当前 0x15 快照未携带字段 12.7", data.EquipTalentText);
        }

        private static byte[] BuildSyncContainerPayload(bool includeEquipField, int schemeId)
        {
            byte[] professionSkill2321 = Msg(c =>
            {
                FieldVarint(c, 1, 2321);
                FieldVarint(c, 2, 30);
                FieldVarint(c, 4, 6);
            });
            byte[] professionInfo = Msg(c =>
            {
                FieldVarint(c, 1, 13);
                MapMsg(c, 4, 2321, professionSkill2321);
            });

            byte[] will3944 = Msg(c =>
            {
                FieldVarint(c, 1, 3944);
                FieldVarint(c, 2, 1);
                FieldVarint(c, 4, 5);
            });
            byte[] will3928 = Msg(c =>
            {
                FieldVarint(c, 1, 3928);
                FieldVarint(c, 2, 1);
                FieldVarint(c, 4, 3);
            });
            byte[] talentInfo = Msg(c =>
            {
                FieldVarint(c, 1, 70);
                FieldBytes(c, 2, PackedVarints(70024, 10518));
                FieldVarint(c, 4, 119);
            });
            byte[] professionList = Msg(c =>
            {
                FieldVarint(c, 1, 13);
                MapMsg(c, 4, 13, professionInfo);
                MapMsg(c, 7, 3944, will3944);
                MapMsg(c, 7, 3928, will3928);
                FieldVarint(c, 8, 70);
                MapMsg(c, 10, 13, talentInfo);
            });

            byte[] slotContainer = Msg(c =>
            {
                FieldBytes(c, 1, SlotEntry(1, 2321));
                FieldBytes(c, 1, SlotEntry(7, 3944));
                FieldBytes(c, 1, SlotEntry(8, 3928));
            });

            byte[] seasonRoot = Msg(c =>
            {
                FieldBytes(c, 1, Msg(e =>
                {
                    FieldVarint(e, 1, 5);
                    FieldBytes(e, 2, Msg(line =>
                    {
                        FieldBytes(line, 1, Msg(lineMap =>
                        {
                            FieldVarint(lineMap, 1, 800522);
                            FieldBytes(lineMap, 2, Msg(subType =>
                            {
                                FieldBytes(subType, 1, Msg(tplMap =>
                                {
                                    FieldVarint(tplMap, 1, 21);
                                    FieldBytes(tplMap, 2, Msg(area =>
                                    {
                                        FieldBytes(area, 1, NormalNodeMap(2201, 1));
                                        FieldBytes(area, 1, NormalNodeMap(2202, 1));
                                        FieldBytes(area, 1, NormalNodeMap(2212, 1));
                                        FieldVarint(area, 5, 1);
                                    }));
                                }));
                            }));
                        }));
                        if (schemeId != 0) FieldVarint(line, 2, schemeId);
                    }));
                }));
            });

            byte[] charSerialize = Msg(c =>
            {
                FieldVarint(c, 1, 35295);
                if (includeEquipField)
                {
                    FieldBytes(c, 12, Msg(equip =>
                    {
                        FieldBytes(equip, 7, Msg(equipList =>
                        {
                            FieldBytes(equipList, 1, Msg(entry =>
                            {
                                FieldVarint(entry, 1, 201);
                                FieldVarint(entry, 2, 2201);
                                FieldVarint(entry, 3, 999);
                            }));
                        }));
                    }));
                }
                FieldBytes(c, 55, slotContainer);
                FieldBytes(c, 61, professionList);
                FieldBytes(c, 101, seasonRoot);
            });

            return Msg(c => FieldBytes(c, 1, charSerialize));
        }

        private static byte[] SlotEntry(int slotId, int skillId)
            => Msg(c =>
            {
                FieldVarint(c, 1, slotId);
                FieldBytes(c, 2, Msg(v =>
                {
                    FieldVarint(v, 1, slotId);
                    FieldVarint(v, 2, skillId);
                }));
            });

        private static byte[] NormalNodeMap(int nodeId, int activeLevel)
            => Msg(c =>
            {
                FieldVarint(c, 1, nodeId);
                FieldBytes(c, 2, Msg(v => FieldVarint(v, 1, activeLevel)));
            });

        private static void MapMsg(CodedOutputStream cos, int field, int key, byte[] valueMsg)
        {
            FieldBytes(cos, field, Msg(c =>
            {
                FieldVarint(c, 1, key);
                FieldBytes(c, 2, valueMsg);
            }));
        }

        private static void FieldVarint(CodedOutputStream cos, int field, long value)
        {
            cos.WriteTag(field, WireFormat.WireType.Varint);
            cos.WriteInt64(value);
        }

        private static void FieldBytes(CodedOutputStream cos, int field, byte[] bytes)
        {
            cos.WriteTag(field, WireFormat.WireType.LengthDelimited);
            cos.WriteBytes(ByteString.CopyFrom(bytes));
        }

        private static byte[] PackedVarints(params int[] values)
            => Msg(c =>
            {
                foreach (int value in values) c.WriteInt64(value);
            });

        private static byte[] Msg(Action<CodedOutputStream> write)
        {
            using var ms = new MemoryStream();
            var cos = new CodedOutputStream(ms);
            write(cos);
            cos.Flush();
            return ms.ToArray();
        }

        private sealed class FakeCatalog : ICatalogService
        {
            private static readonly Dictionary<int, string> Skills = new()
            {
                [2321] = "琴弦叩击",
                [3944] = "奥义！沧澜风啸",
                [3928] = "绝技！追猎猛斩",
            };

            private static readonly Dictionary<int, WillSkillInfo> Wills = new()
            {
                [3944] = new WillSkillInfo { SkillId = 3944, Name = "圣域飞鱼", Type = "奥义", CooldownSeconds = 120, Description = "召唤首领·圣域飞鱼" },
                [3928] = new WillSkillInfo { SkillId = 3928, Name = "姆克尖兵", Type = "绝技", CooldownSeconds = 120, Description = "召唤精英·姆克尖兵" },
            };

            private static readonly Dictionary<int, TalentNodeInfo> Talents = new()
            {
                [70024] = new TalentNodeInfo { NodeId = 70024, Name = "火元素攻击", Description = "火元素攻击+5" },
                [10518] = new TalentNodeInfo { NodeId = 10518, Name = "耐力", Description = "耐力+30" },
            };

            private static readonly Dictionary<int, SeasonTalentEntryInfo> Entries = new()
            {
                [2201] = new SeasonTalentEntryInfo { EntryId = 2201, Name = "激励圣咏", Category = "核心", Description = "核心描述" },
                [2202] = new SeasonTalentEntryInfo { EntryId = 2202, Name = "激励·恩赐和声", Category = "普通", Description = "普通描述" },
                [2212] = new SeasonTalentEntryInfo { EntryId = 2212, Name = "激励·精炼", Category = "精炼", Description = "精炼描述" },
            };

            public string GetSkillName(int skillId) => Skills.TryGetValue(skillId, out var name) ? name : $"技能 {skillId}";
            public string GetSkillDescription(int skillId) => string.Empty;
            public string? GetProfessionName(int professionId) => "灵魂乐手";
            public string? GetProfessionIcon(int professionId) => null;
            public string? GetSchoolIcon(int schoolId, int professionId) => null;
            public string? GetAvatarPath(string uid) => null;
            public string? GetPlayerIdName(string id) => null;
            public SchoolStageInfo? ResolveStage(int stageCfgId) => null;
            public IReadOnlyList<int> GetSchoolsByBuff(int buffId) => Array.Empty<int>();
            public string? GetSchoolName(int schoolId) => null;
            public int GetSchoolProfessionId(int schoolId) => 0;
            public IReadOnlyList<SchoolTalentInfo> GetSchoolTalents(int schoolId) => Array.Empty<SchoolTalentInfo>();
            public string? GetTalentIconPath(string iconFileName) => null;
            public BuffInfoData? GetBuffInfo(int buffId) => null;
            public IReadOnlyList<BuffInfoData> GetWatchBuffs() => Array.Empty<BuffInfoData>();
            public IReadOnlyList<SeasonTalentInfo> GetSeasonTalents() => Array.Empty<SeasonTalentInfo>();
            public SeasonTalentEntryInfo? GetSeasonTalentEntry(int entryId) => Entries.TryGetValue(entryId, out var entry) ? entry : null;
            public IReadOnlyList<SeasonMarkMonitorInfo> GetSeasonMarkMonitors() => Array.Empty<SeasonMarkMonitorInfo>();
            public WillSkillInfo? GetWillSkill(int skillId) => Wills.TryGetValue(skillId, out var info) ? info : null;
            public string? GetWillIconPath(int skillId) => Wills.ContainsKey(skillId) ? $"/test/will_{skillId}.png" : null;
            public IReadOnlyList<WillBuffRule> GetWillBuffRules() => Array.Empty<WillBuffRule>();
            public WillBuffRule? GetWillBuffRule(int buffId) => null;
            public IReadOnlyList<CooldownBuffRule> GetCooldownBuffRules() => Array.Empty<CooldownBuffRule>();
            public CooldownBuffRule? GetCooldownBuffRule(int buffId) => null;
            public IReadOnlyList<KeyTriggerInfo> GetKeyTriggers() => Array.Empty<KeyTriggerInfo>();
            public TalentNodeInfo? GetTalentNode(int nodeId) => Talents.TryGetValue(nodeId, out var info) ? info : null;
            public HeartTemplateInfo? GetHeartTemplate(int templateId) => templateId == 21
                ? new HeartTemplateInfo { TemplateId = 21, Name = "激励圣咏", SeasonId = 5, LineId = 800522, CoreId = 2201 }
                : null;
            public string? GetHeartLineName(int seasonId, int lineId) => seasonId == 5 && lineId == 800522 ? "巡游心相仪" : null;
            public string? GetSeasonName(int seasonId) => seasonId == 5 ? "远星巡游" : null;
            public int BuffTableCount => 0;
        }
    }
}
