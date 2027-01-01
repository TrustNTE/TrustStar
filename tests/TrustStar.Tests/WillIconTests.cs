using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TrustStar.Models;
using TrustStar.Models.BattleMonitor;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using TrustStar.ViewModels;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class WillIconTests
    {
        [Fact]
        public void AppConfig_RankingWillColumn_DefaultsToVisibleWithOwnWeight()
        {
            var config = new AppConfig();

            Assert.True(config.RankingShowWill);
            Assert.Equal(AppConfig.DefaultRankingColWillWeight, config.RankingColWillWeight);
            Assert.Equal(0.78, AppConfig.DefaultRankingColWillWeight);
        }

        [Fact]
        public void CatalogService_LoadsWillIconsFromUnpackedMapping()
        {
            var catalog = new CatalogService(new FakeLog());

            Assert.Equal("蒂娜", catalog.GetWillSkill(3921)?.Name);
            string? icon = catalog.GetWillIconPath(3921);
            Assert.NotNull(icon);
            Assert.True(File.Exists(icon));
            Assert.EndsWith("skill_aoyi_product_icon_016.png", icon);
            Assert.Null(catalog.GetWillIconPath(999999));
        }

        [Fact]
        public void DpsStatistics_SetEquippedWills_NormalizesAndPrefersOverObservedSkills()
        {
            var stats = new DpsStatistics(new TestCatalog(), new FakeLog());

            stats.SetEquippedWills(101, new[] { 3921, 3921, 999999, 3971, 3701 });
            stats.RecordWillSkillUse(101, 3701);
            stats.AddDamage(101, 1001, 100, false, false, 0);

            var row = Assert.Single(stats.BuildSnapshot(true).Players);
            Assert.Equal(new[] { 3921, 3971 }, row.WillSkillIds);
        }

        [Fact]
        public void DpsStatistics_RecordWillSkillUse_InfersRecentTwoForTeamMember()
        {
            var stats = new DpsStatistics(new TestCatalog(), new FakeLog());
            stats.AddDamage(202, 1001, 100, false, false, 0);

            stats.RecordWillSkillUse(202, 3921);
            stats.RecordWillSkillUse(202, 3921);
            Assert.Equal(new[] { 3921 }, GetWillIds(stats, "202"));

            stats.RecordWillSkillUse(202, 3971);
            Assert.Equal(new[] { 3971, 3921 }, GetWillIds(stats, "202"));

            stats.RecordWillSkillUse(202, 3701);
            Assert.Equal(new[] { 3701, 3971 }, GetWillIds(stats, "202"));

            stats.RecordWillSkillUse(202, 999999);
            Assert.Equal(new[] { 3701, 3971 }, GetWillIds(stats, "202"));
        }

        [Fact]
        public void DpsStatistics_WillMethods_HandleNullAndInvalidArguments()
        {
            var stats = new DpsStatistics(new TestCatalog(), new FakeLog());

            Assert.Throws<ArgumentNullException>(() => stats.SetEquippedWills(1, null!));
            stats.SetEquippedWills(0, new[] { 3921 });
            stats.RecordWillSkillUse(0, 3921);
            stats.RecordWillSkillUse(303, 0);
            stats.RecordWillSkillUse(303, 999999);

            Assert.Empty(stats.BuildSnapshot(true).Players);
        }

        [Fact]
        public void PlayerRow_ResolvesWillIconsNamesAndTooltip()
        {
            var catalog = new TestCatalog();
            var row = new PlayerDpsRowViewModel();
            var player = new PlayerStatData
            {
                Uid = "101",
                Name = "稻七学长",
                IsCurrentPlayer = true,
                TotalDamage = 100,
                TotalHitCount = 1,
                WillSkillIds = new[] { 3921, 3971 },
            };

            row.Update(player, 1, catalog, RankingMetric.Dps, 100, false);

            Assert.Equal("/test/3921.png", row.WillIcon1Path);
            Assert.Equal("/test/3971.png", row.WillIcon2Path);
            Assert.Equal("蒂娜 · 时间法令 / 卡特格里夫 · 超导波动", row.WillSummaryText);
            Assert.Contains("当前装备意志：蒂娜 · 时间法令 / 卡特格里夫 · 超导波动", row.ToolTipText);

            player.WillSkillIds = new[] { 3921 };
            row.Update(player, 1, catalog, RankingMetric.Dps, 100, false);
            Assert.Equal("/test/3921.png", row.WillIcon1Path);
            Assert.Null(row.WillIcon2Path);

            player.WillSkillIds = Array.Empty<int>();
            row.Update(player, 1, catalog, RankingMetric.Dps, 100, false);
            Assert.Null(row.WillIcon1Path);
            Assert.Null(row.WillIcon2Path);
            Assert.Equal(string.Empty, row.WillSummaryText);
        }

        private static int[] GetWillIds(DpsStatistics stats, string uid)
            => stats.BuildSnapshot(true).Players.Single(p => p.Uid == uid).WillSkillIds.ToArray();

        private sealed class TestCatalog : ICatalogService
        {
            private static readonly Dictionary<int, WillSkillInfo> Wills = new()
            {
                [3701] = new WillSkillInfo { SkillId = 3701, Name = "薇尔达", ShortSkillName = "思念乐章" },
                [3921] = new WillSkillInfo { SkillId = 3921, Name = "蒂娜", ShortSkillName = "时间法令" },
                [3971] = new WillSkillInfo { SkillId = 3971, Name = "卡特格里夫", ShortSkillName = "超导波动" },
            };

            public string GetSkillName(int skillId) => $"技能 {skillId}";
            public string GetSkillDescription(int skillId) => string.Empty;
            public string? GetProfessionName(int professionId) => null;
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
            public SeasonTalentEntryInfo? GetSeasonTalentEntry(int entryId) => null;
            public IReadOnlyList<SeasonMarkMonitorInfo> GetSeasonMarkMonitors() => Array.Empty<SeasonMarkMonitorInfo>();
            public WillSkillInfo? GetWillSkill(int skillId) => Wills.TryGetValue(skillId, out var info) ? info : null;
            public string? GetWillIconPath(int skillId) => Wills.ContainsKey(skillId) ? $"/test/{skillId}.png" : null;
            public IReadOnlyList<WillBuffRule> GetWillBuffRules() => Array.Empty<WillBuffRule>();
            public WillBuffRule? GetWillBuffRule(int buffId) => null;
            public IReadOnlyList<CooldownBuffRule> GetCooldownBuffRules() => Array.Empty<CooldownBuffRule>();
            public CooldownBuffRule? GetCooldownBuffRule(int buffId) => null;
            public IReadOnlyList<KeyTriggerInfo> GetKeyTriggers() => Array.Empty<KeyTriggerInfo>();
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
