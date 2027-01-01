using System;
using System.Collections.Generic;
using System.Linq;
using TrustStar.Models;
using TrustStar.Models.BattleMonitor;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class ProfessionSyncTests
    {
        [Fact]
        public void ProfessionSwitch_FromExactSchoolToAnotherClass_ClearsOldSchoolAndIgnoresOldBuffHints()
        {
            var stats = new DpsStatistics(new TestCatalog(), new FakeLog());
            stats.AddDamage(1, 1001, 100, false, false, 0);
            stats.SetProfession(1, 12);
            stats.SetStageCfgId(1, 123, 12);
            Assert.Equal("光盾回复流", GetRow(stats).SchoolName);
            Assert.False(GetRow(stats).SchoolInferred);

            stats.SetProfession(1, 5, fromEntity: true);
            var switched = GetRow(stats);
            Assert.Equal(5, switched.ProfessionId);
            Assert.Null(switched.SchoolName);
            Assert.False(switched.SchoolInferred);

            // 切到新职业后，旧职业的 Buff 不能继续累计成新职业或原职业的流派命中
            stats.AddBuffHints(1, new[] { 501, 502 });
            Assert.Null(GetRow(stats).SchoolName);

            // 切回原职业时没有新的有效 Buff 线索，不应直接冒出上一职业期间的旧命中结果
            stats.SetProfession(1, 12, fromEntity: true);
            Assert.Null(GetRow(stats).SchoolName);
            Assert.False(GetRow(stats).SchoolInferred);

            stats.AddBuffHints(1, new[] { 501 });
            var inferred = GetRow(stats);
            Assert.Equal("光盾回复流", inferred.SchoolName);
            Assert.True(inferred.SchoolInferred);
        }

        [Fact]
        public void ProfessionSwitch_FromClassWithoutSchool_ClearsBuffHits()
        {
            var stats = new DpsStatistics(new TestCatalog(), new FakeLog());
            stats.AddDamage(1, 1001, 100, false, false, 0);
            stats.SetProfession(1, 12, fromEntity: true);
            stats.AddBuffHints(1, new[] { 502 });
            Assert.Equal("防护回复流", GetRow(stats).SchoolName);

            // 模拟一个没有识别出流派的职业（SchoolId=0），期间仍会收到旧职业残留 Buff 的情况
            stats.SetProfession(1, 5, fromEntity: true);
            Assert.Null(GetRow(stats).SchoolName);
            stats.AddBuffHints(1, new[] { 502 });
            Assert.Null(GetRow(stats).SchoolName);

            // 切回原职业后旧命中必须已被清空，不能保留上一次的推断
            stats.SetProfession(1, 12, fromEntity: true);
            Assert.Null(GetRow(stats).SchoolName);
        }

        [Fact]
        public void BuffHints_BatchAndTie_DoNotFlipInferredSchool()
        {
            var stats = new DpsStatistics(new TestCatalog(), new FakeLog());
            stats.AddDamage(1, 1001, 100, false, false, 0);
            stats.SetProfession(1, 12, fromEntity: true);

            stats.AddBuffHints(1, new[] { 501 });
            Assert.Equal("光盾回复流", GetRow(stats).SchoolName);

            // 两个流派命中打平：撤销上次推断，不再保留光盾回复流
            stats.AddBuffHints(1, new[] { 502 });
            Assert.Null(GetRow(stats).SchoolName);
            Assert.False(GetRow(stats).SchoolInferred);

            // 同一批里同时出现两个流派的 Buff，只重算一次且结果为平局，不产生中间流派
            stats.AddBuffHints(1, new[] { 501, 502 });
            Assert.Null(GetRow(stats).SchoolName);

            stats.AddBuffHints(1, new[] { 501 });
            Assert.Equal("光盾回复流", GetRow(stats).SchoolName);
            Assert.True(GetRow(stats).SchoolInferred);
        }

        [Fact]
        public void StageSync_AfterProfessionSwitch_RejectsOldStageAndAcceptsNewStage()
        {
            var stats = new DpsStatistics(new TestCatalog(), new FakeLog());
            stats.AddDamage(1, 1001, 100, false, false, 0);
            stats.SetProfession(1, 12);
            stats.SetStageCfgId(1, 123, 12);

            stats.SetProfession(1, 5, fromEntity: true);
            // 滞后的社交快照仍带旧职业 12 的阶段 123：拒绝，不能把光盾回复流盖到森语者上
            stats.SetStageCfgId(1, 123, 12);
            Assert.Null(GetRow(stats).SchoolName);

            // 新职业的社交资料到达后应立刻同步精确流派
            stats.SetStageCfgId(1, 110, 5);
            var row = GetRow(stats);
            Assert.Equal("惩击流", row.SchoolName);
            Assert.Equal(110, row.SchoolId);
            Assert.False(row.SchoolInferred);
        }

        [Fact]
        public void Transform_ShowsWillNameInSchoolColumn_AndRestoresBaseSchoolOnExit()
        {
            var stats = new DpsStatistics(new TestCatalog(), new FakeLog());
            stats.AddDamage(1, 1001, 100, false, false, 0);
            stats.SetProfession(1, 12);
            stats.SetStageCfgId(1, 123, 12);
            Assert.Equal("神盾骑士", GetRow(stats).ProfessionName);
            Assert.Equal("光盾回复流", GetRow(stats).SchoolName);

            // 变身为露西：基础职业不变，流派列显示变身意志名，不标记为推断
            stats.SetProfession(1, 14, fromEntity: true);
            var transformed = GetRow(stats);
            Assert.Equal(12, transformed.ProfessionId);
            Assert.Equal("神盾骑士", transformed.ProfessionName);
            Assert.Equal("露西", transformed.SchoolName);
            Assert.Equal(0, transformed.SchoolId);
            Assert.False(transformed.SchoolInferred);

            // 变身期间滞后的社交基础职业/阶段不能把变身显示冲掉
            stats.SetProfession(1, 12, fromEntity: false);
            stats.SetStageCfgId(1, 123, 12);
            Assert.Equal("露西", GetRow(stats).SchoolName);

            // 变身期间旧职业 Buff 不参与基础流派推断
            stats.AddBuffHints(1, new[] { 502 });
            Assert.Equal("露西", GetRow(stats).SchoolName);

            // 场景实体恢复基础职业：退出变身并恢复原基础流派
            stats.SetProfession(1, 12, fromEntity: true);
            var restored = GetRow(stats);
            Assert.Equal("神盾骑士", restored.ProfessionName);
            Assert.Equal("光盾回复流", restored.SchoolName);
            Assert.False(restored.SchoolInferred);

            // 可继续变身为纳兹，并在退出后再次恢复
            stats.SetProfession(1, 15, fromEntity: true);
            Assert.Equal("纳兹", GetRow(stats).SchoolName);
            stats.SetProfession(1, 12, fromEntity: true);
            Assert.Equal("光盾回复流", GetRow(stats).SchoolName);
        }

        [Fact]
        public void Transform_SeenBeforeBaseProfession_KeepsWillNameWhenSocialBaseArrives()
        {
            var stats = new DpsStatistics(new TestCatalog(), new FakeLog());
            stats.AddDamage(1, 1001, 100, false, false, 0);
            stats.SetProfession(1, 14, fromEntity: true);
            Assert.Equal("露西", GetRow(stats).SchoolName);

            // 社交资料补上基础职业时，变身显示仍保持露西
            stats.SetProfession(1, 12, fromEntity: false);
            var row = GetRow(stats);
            Assert.Equal(12, row.ProfessionId);
            Assert.Equal("神盾骑士", row.ProfessionName);
            Assert.Equal("露西", row.SchoolName);

            // 场景实体恢复基础职业后退出变身
            stats.SetProfession(1, 12, fromEntity: true);
            row = GetRow(stats);
            Assert.Equal("神盾骑士", row.ProfessionName);
            Assert.Null(row.SchoolName);
        }

        [Fact]
        public void Transform_TaurusAndLimuru_ShowWillNameAndRestoreBaseSchool()
        {
            var stats = new DpsStatistics(new TestCatalog(), new FakeLog());
            stats.AddDamage(1, 1001, 100, false, false, 0);
            stats.SetProfession(1, 12);
            stats.SetStageCfgId(1, 123, 12);

            // 8 是陶洛斯变身形态：不能把基础职业顶成旧名字，流派列显示陶洛斯
            stats.SetProfession(1, 8, fromEntity: true);
            var taurus = GetRow(stats);
            Assert.Equal(12, taurus.ProfessionId);
            Assert.Equal("神盾骑士", taurus.ProfessionName);
            Assert.Equal("陶洛斯", taurus.SchoolName);
            Assert.Equal(0, taurus.SchoolId);
            Assert.False(taurus.SchoolInferred);

            stats.SetProfession(1, 12, fromEntity: true);
            Assert.Equal("光盾回复流", GetRow(stats).SchoolName);

            // 16 是利姆鲁变身形态，同样只在流派列显示意志名
            stats.SetProfession(1, 16, fromEntity: true);
            var limuru = GetRow(stats);
            Assert.Equal(12, limuru.ProfessionId);
            Assert.Equal("利姆鲁", limuru.SchoolName);

            stats.SetProfession(1, 12, fromEntity: true);
            var restored = GetRow(stats);
            Assert.Equal("神盾骑士", restored.ProfessionName);
            Assert.Equal("光盾回复流", restored.SchoolName);
        }

        [Fact]
        public void Transform_StormDragonSkillReplaceBuff_ShowsWillNameAndRestoresOnRemove()
        {
            var stats = new DpsStatistics(new TestCatalog(), new FakeLog());
            stats.AddDamage(1, 1001, 100, false, false, 0);
            stats.SetProfession(1, 12);
            stats.SetStageCfgId(1, 123, 12);

            // 暴风龙维鲁德拉不改变职业 ID，只通过 2110202 技能替换 Buff 进入变身表现
            stats.ApplyBuffEffect(1, 1, 7001, 2110202, out _);
            var transformed = GetRow(stats);
            Assert.Equal(12, transformed.ProfessionId);
            Assert.Equal("神盾骑士", transformed.ProfessionName);
            Assert.Equal("暴风龙维鲁德拉", transformed.SchoolName);
            Assert.Equal(0, transformed.SchoolId);
            Assert.False(transformed.SchoolInferred);

            // 变身期间旧职业 Buff 不能改写流派显示
            stats.AddBuffHints(1, new[] { 502 });
            Assert.Equal("暴风龙维鲁德拉", GetRow(stats).SchoolName);

            int resolved = stats.ApplyBuffEffect(1, 2, 7001, 0, out bool removed);
            Assert.True(removed);
            Assert.Equal(2110202, resolved);
            var restored = GetRow(stats);
            Assert.Equal("光盾回复流", restored.SchoolName);
            Assert.Equal(123, restored.SchoolId);
            Assert.False(restored.SchoolInferred);
        }

        private static PlayerStatData GetRow(DpsStatistics stats)
            => stats.BuildSnapshot(true).Players.Single(p => p.Uid == "1");

        private sealed class TestCatalog : ICatalogService
        {
            private static readonly Dictionary<int, string> Professions = new()
            {
                [5] = "森语者",
                [8] = "陶洛斯",
                [12] = "神盾骑士",
                [14] = "露西",
                [15] = "纳兹",
                [16] = "利姆鲁",
            };

            private static readonly Dictionary<int, string> Wills = new()
            {
                [3894] = "暴风龙维鲁德拉",
                [3896] = "利姆鲁",
                [3949] = "陶洛斯",
                [3982] = "露西",
                [3983] = "纳兹",
            };

            private static readonly Dictionary<int, string> Schools = new()
            {
                [110] = "惩击流",
                [111] = "愈合流",
                [122] = "防护回复流",
                [123] = "光盾回复流",
            };

            private static readonly Dictionary<int, int> SchoolProfessions = new()
            {
                [110] = 5,
                [111] = 5,
                [122] = 12,
                [123] = 12,
            };

            private static readonly Dictionary<int, SchoolStageInfo> Stages = new()
            {
                [110] = new SchoolStageInfo { SchoolId = 110, Name = "惩击流", IsFirstStage = false },
                [123] = new SchoolStageInfo { SchoolId = 123, Name = "光盾回复流", IsFirstStage = false },
            };

            private static readonly Dictionary<int, int[]> BuffSchools = new()
            {
                [501] = new[] { 123 },
                [502] = new[] { 122 },
                [503] = new[] { 110 },
                [504] = new[] { 111 },
            };

            public string GetSkillName(int skillId) => $"技能 {skillId}";
            public string GetSkillDescription(int skillId) => string.Empty;
            public string? GetProfessionName(int professionId) => Professions.TryGetValue(professionId, out var name) ? name : null;
            public string? GetProfessionIcon(int professionId) => null;
            public string? GetSchoolIcon(int schoolId, int professionId) => null;
            public string? GetAvatarPath(string uid) => null;
            public string? GetPlayerIdName(string id) => null;
            public SchoolStageInfo? ResolveStage(int stageCfgId) => Stages.TryGetValue(stageCfgId, out var info) ? info : null;
            public IReadOnlyList<int> GetSchoolsByBuff(int buffId) => BuffSchools.TryGetValue(buffId, out var ids) ? ids : Array.Empty<int>();
            public string? GetSchoolName(int schoolId) => Schools.TryGetValue(schoolId, out var name) ? name : null;
            public int GetSchoolProfessionId(int schoolId) => SchoolProfessions.TryGetValue(schoolId, out var id) ? id : 0;
            public IReadOnlyList<SchoolTalentInfo> GetSchoolTalents(int schoolId) => Array.Empty<SchoolTalentInfo>();
            public string? GetTalentIconPath(string iconFileName) => null;
            public BuffInfoData? GetBuffInfo(int buffId) => null;
            public IReadOnlyList<BuffInfoData> GetWatchBuffs() => Array.Empty<BuffInfoData>();
            public IReadOnlyList<WillBuffRule> GetWillBuffRules() => Array.Empty<WillBuffRule>();
            public WillBuffRule? GetWillBuffRule(int buffId) => null;
            public IReadOnlyList<CooldownBuffRule> GetCooldownBuffRules() => Array.Empty<CooldownBuffRule>();
            public CooldownBuffRule? GetCooldownBuffRule(int buffId) => null;
            public IReadOnlyList<KeyTriggerInfo> GetKeyTriggers() => Array.Empty<KeyTriggerInfo>();
            public IReadOnlyList<SeasonTalentInfo> GetSeasonTalents() => Array.Empty<SeasonTalentInfo>();
            public SeasonTalentEntryInfo? GetSeasonTalentEntry(int entryId) => null;
            public IReadOnlyList<SeasonMarkMonitorInfo> GetSeasonMarkMonitors() => Array.Empty<SeasonMarkMonitorInfo>();
            public WillSkillInfo? GetWillSkill(int skillId)
                => Wills.TryGetValue(skillId, out var name)
                    ? new WillSkillInfo { SkillId = skillId, Name = name }
                    : null;
            public string? GetWillIconPath(int skillId) => null;
            public TalentNodeInfo? GetTalentNode(int nodeId) => null;
            public HeartTemplateInfo? GetHeartTemplate(int templateId) => null;
            public string? GetHeartLineName(int seasonId, int lineId) => null;
            public string? GetSeasonName(int seasonId) => null;
            public int BuffTableCount => 0;
        }

        private sealed class FakeLog : ILogService
        {
            public event Action<string>? OnLogReceived { add { } remove { } }
            public bool IsEnabled { get; set; } = true;
            public bool VerboseEnabled { get; set; }
            public bool PacketEnabled { get; set; } = true;
            public void Log(string message) { }
            public void LogInfo(string message) { }
            public void LogDebug(string message) { }
            public void LogWarning(string message) { }
            public void LogError(string message) { }
            public void LogPacket(string message) { }
            public void LogCapture(string message) { }
            public void LogDungeon(string message) { }
            public int ClearLogFiles() => 0;
            public void Flush() { }
        }
    }
}
