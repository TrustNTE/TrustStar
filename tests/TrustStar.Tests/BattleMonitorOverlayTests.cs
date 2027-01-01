using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Google.Protobuf;
using TrustStar.Models;
using TrustStar.Models.BattleMonitor;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Implementations;
using TrustStar.Services.Protocol;
using TrustStar.ViewModels.PersonalPanel;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class BattleMonitorOverlayTests
    {
        [Fact]
        public void CatalogService_LoadsWillBuffRules_WithCorrectNamesAndDangerFlags()
        {
            var catalog = new CatalogService(new SilentLog());

            IReadOnlyList<WillBuffRule> rules = catalog.GetWillBuffRules();
            Assert.Equal(48, rules.Count);
            Assert.Null(catalog.GetWillBuffRule(30501));
            Assert.Null(catalog.GetWillBuffRule(35101));
            Assert.NotNull(catalog.GetWillBuffRule(2110131));
            Assert.False(catalog.GetWillBuffRule(2110131)!.IsDanger);
            Assert.True(catalog.GetWillBuffRule(2110131)!.AllyBenefit);
            Assert.Equal("哥布林巫医", catalog.GetWillBuffRule(2110131)!.WillName);
            Assert.NotNull(catalog.GetWillBuffRule(3210161));
            Assert.True(catalog.GetWillBuffRule(3210161)!.IsDanger);
            Assert.False(catalog.GetWillBuffRule(3210161)!.AllyBenefit);
            Assert.Equal("哥布林欺诈师", catalog.GetWillBuffRule(3210161)!.WillName);
            Assert.Equal("法法菈", catalog.GetWillBuffRule(2110117)!.WillName);
            Assert.Equal("艾露娜", catalog.GetWillBuffRule(2110057)!.WillName);
            Assert.Equal("卡特格里夫", catalog.GetWillBuffRule(2110140)!.WillName);
            Assert.True(catalog.GetWillBuffRule(2110140)!.AllyBenefit);
            Assert.True(catalog.GetWillBuffRule(2110034)!.HasDuration);
        }

        [Fact]
        public void ResolveSelfWillTiers_OnlyReadsOwnedLoadoutAndNormalizesRange()
        {
            var loadout = new CharacterLoadoutSnapshot
            {
                Slots = new[]
                {
                    new LoadoutSkillSlot { SlotId = 1, SkillId = 2321 },
                    new LoadoutSkillSlot { SlotId = 7, SkillId = 3921 },
                    new LoadoutSkillSlot { SlotId = 8, SkillId = 3971 },
                },
                OwnedWills = new[]
                {
                    new LoadoutWillSkill { SkillId = 3921, RemodelLevel = 5 },
                    new LoadoutWillSkill { SkillId = 3971, RemodelLevel = 9 },
                },
            };

            var tiers = BattleMonitorOverlayBuilder.ResolveSelfWillTiers(loadout);

            Assert.Equal(5, tiers[3921]);
            Assert.DoesNotContain(3971, tiers.Keys); // 9 超出 0~5，视为未知，不猜
            Assert.Empty(BattleMonitorOverlayBuilder.ResolveSelfWillTiers(null));
        }

        [Fact]
        public void BuildWillRows_UsesCapturedActiveBuffDurationAndOnlySelfTier()
        {
            var now = new DateTime(2026, 12, 31, 12, 0, 10, DateTimeKind.Local);
            var rules = new Dictionary<int, WillBuffRule>
            {
                [2110034] = Rule(2110034, 3921, "蒂娜", "队友增益", 20, ally: true),
            };
            var snapshot = new DpsSnapshot
            {
                Timestamp = now.AddSeconds(-2),
                CurrentPlayerUid = "100",
                ActiveBuffs = new[]
                {
                    new ActiveBuffData { Uid = "100", PlayerName = "自己", BuffId = 2110034, ElapsedSeconds = 5 },
                    new ActiveBuffData { Uid = "200", PlayerName = "队友A", BuffId = 2110034, ElapsedSeconds = 10 },
                },
            };

            var rows = BattleMonitorOverlayBuilder.BuildWillRows(
                snapshot, rules, null, new Dictionary<int, int> { [3921] = 5 }, _ => "/icon.png", now);

            Assert.Equal(2, rows.Count);
            var self = rows.Single(r => r.PlayerUid == "100");
            Assert.Equal(5, self.Tier);
            Assert.True(self.HasDuration);
            Assert.Equal(13, self.RemainingSeconds, 3); // 20 - (5 + 2)
            Assert.Equal(13.0 / 20.0, self.Progress, 3);
            Assert.Equal("/icon.png", self.IconPath);

            var ally = rows.Single(r => r.PlayerUid == "200");
            Assert.Null(ally.Tier); // 队友阶数抓包未下发：不猜
            Assert.Equal(8, ally.RemainingSeconds, 3);
        }

        [Fact]
        public void BuildWillRows_FallsBackToLoadoutCharIdForSelfTier()
        {
            var now = new DateTime(2026, 12, 31, 12, 0, 10, DateTimeKind.Local);
            var rules = new Dictionary<int, WillBuffRule>
            {
                [2110034] = Rule(2110034, 3921, "蒂娜", "队友增益", 20, ally: true),
            };
            var snapshot = new DpsSnapshot
            {
                Timestamp = now,
                CurrentPlayerUid = string.Empty,
                ActiveBuffs = new[]
                {
                    new ActiveBuffData { Uid = "100", PlayerName = "自己", BuffId = 2110034, ElapsedSeconds = 5 },
                },
            };

            var rows = BattleMonitorOverlayBuilder.BuildWillRows(
                snapshot, rules, null, new Dictionary<int, int> { [3921] = 5 }, _ => "/icon.png", now, selfCharId: 100);

            var self = Assert.Single(rows);
            Assert.Equal(5, self.Tier);
        }

        [Fact]
        public void BuildWillRows_HiddenExcludedAndDangerSortedFirst()
        {
            var now = new DateTime(2026, 12, 31, 12, 0, 0, DateTimeKind.Local);
            var rules = new Dictionary<int, WillBuffRule>
            {
                [2110140] = Rule(2110140, 3971, "卡特格里夫", "队友增益", 15, ally: true),
                [3210161] = new WillBuffRule
                {
                    BuffId = 3210161, WillId = 3961, WillName = "哥布林欺诈师", BuffName = "全场轰炸",
                    Role = "危险", DurationSeconds = 10, IsDanger = true, AlertText = "大范围魔法伤害，会波及至多20名友方",
                },
                [2110999] = Rule(2110999, 0, "未收录", "限制", 10, ally: false),
            };
            var snapshot = new DpsSnapshot
            {
                Timestamp = now,
                CurrentPlayerUid = "100",
                ActiveBuffs = new[]
                {
                    new ActiveBuffData { Uid = "200", PlayerName = "队友A", BuffId = 2110140, ElapsedSeconds = 0 },
                    new ActiveBuffData { Uid = "300", PlayerName = "队友B", BuffId = 3210161, ElapsedSeconds = 0 },
                    new ActiveBuffData { Uid = "100", PlayerName = "自己", BuffId = 2110999, ElapsedSeconds = 0 },
                },
            };

            var rows = BattleMonitorOverlayBuilder.BuildWillRows(
                snapshot, rules, new HashSet<int> { 2110999 }, new Dictionary<int, int>(), null, now);

            Assert.Equal(2, rows.Count);
            Assert.True(rows[0].IsDanger);
            Assert.Equal("哥布林欺诈师", rows[0].Title);
            Assert.Equal("卡特格里夫", rows[1].Title);
            Assert.All(rows, r => Assert.Null(r.Tier));
        }

        [Fact]
        public void BuildAllyRows_FlagsDangerCasterAndOnlyAllyBenefitOrDanger_FromCapturedBuffs()
        {
            var rules = new Dictionary<int, WillBuffRule>
            {
                [2110140] = Rule(2110140, 3971, "卡特格里夫", "队友增益", 15, ally: true),
                [2110131] = new WillBuffRule
                {
                    BuffId = 2110131, WillId = 3962, WillName = "哥布林巫医", BuffName = "治愈巫术",
                    Role = "队友增益", DurationSeconds = 20, AllyBenefit = true,
                },
                [3210161] = new WillBuffRule
                {
                    BuffId = 3210161, WillId = 3961, WillName = "哥布林欺诈师", BuffName = "全场轰炸",
                    Role = "危险", DurationSeconds = 10, IsDanger = true, AlertText = "大范围魔法伤害，会波及至多20名友方",
                },
                [2110118] = Rule(2110118, 3951, "法法菈", "自身增益", 0, ally: false),
            };
            var roster = new[]
            {
                new TeamRosterMember { Uid = 100, Name = "自己" },
                new TeamRosterMember { Uid = 200, Name = "队友A" },
                new TeamRosterMember { Uid = 300, Name = "队友B" },
            };
            var players = new[]
            {
                new PlayerStatData { Uid = "100", Name = "自己", ProfessionName = "灵魂乐手" },
                new PlayerStatData { Uid = "200", Name = "队友A", ProfessionName = "雷影剑士" },
            };
            var buffs = new[]
            {
                new ActiveBuffData { Uid = "200", BuffId = 2110140 },
                new ActiveBuffData { Uid = "200", BuffId = 2110118 },
                new ActiveBuffData { Uid = "300", BuffId = 2110131 },
                new ActiveBuffData { Uid = "300", BuffId = 3210161 },
            };

            var rows = BattleMonitorOverlayBuilder.BuildAllyRows(roster, players, buffs, rules, null);

            Assert.Equal(3, rows.Count);
            var ally = rows.Single(r => r.Key == "200");
            Assert.Equal("雷影剑士", ally.ProfessionText);
            Assert.False(ally.IsDanger);
            Assert.Equal("卡特格里夫", Assert.Single(ally.Tags).Text);

            var caster = rows.Single(r => r.Key == "300");
            Assert.True(caster.IsDanger);
            Assert.Contains("哥布林欺诈师", caster.DangerText);
            Assert.Contains("队友B", caster.DangerText);
            Assert.Contains(caster.Tags, t => t.Text == "哥布林巫医" && !t.IsDanger);
            Assert.Contains(caster.Tags, t => t.Text == "哥布林欺诈师" && t.IsDanger);
            Assert.Equal("职业未知", caster.ProfessionText);
        }

        [Theory]
        [InlineData(0, "你放了零阶蒂娜")]
        [InlineData(3, "你放了三阶蒂娜")]
        [InlineData(5, "你放了五阶蒂娜")]
        public void BuildVoiceText_SelfTier_AnnouncesChineseTier(int tier, string expected)
        {
            var rule = Rule(2110140, 3921, "蒂娜", "队友增益", 0, ally: true);
            Assert.Equal(expected, BattleMonitorOverlayViewModel.BuildVoiceText(rule, "Hakimi", tier, isSelf: true));
        }

        [Fact]
        public void BuildVoiceText_UnknownTierForAlly_DoesNotGuessTier()
        {
            var rule = Rule(2110140, 3921, "蒂娜", "队友增益", 0, ally: true);

            Assert.Equal("Hakimi放了蒂娜", BattleMonitorOverlayViewModel.BuildVoiceText(rule, "Hakimi", null, isSelf: false));
            Assert.Equal("Hakimi放了三阶蒂娜", BattleMonitorOverlayViewModel.BuildVoiceText(rule, "Hakimi", 3, isSelf: false));
            Assert.Equal("你放了蒂娜", BattleMonitorOverlayViewModel.BuildVoiceText(rule, "自己", null, isSelf: true));
        }

        [Fact]
        public void BuildVoiceText_Danger()
        {
            var danger = new WillBuffRule { BuffId = 3210161, WillName = "哥布林欺诈师", IsDanger = true };
            Assert.Equal("注意，队友B释放了哥布林欺诈师，全队注意躲避",
                BattleMonitorOverlayViewModel.BuildVoiceText(danger, "队友B", null, isSelf: false));
        }

        [Fact]
        public void BuildVoiceText_GoblinWitchDoctorAllyBenefit()
        {
            var gain = new WillBuffRule { BuffId = 2110131, WillName = "哥布林巫医", AllyBenefit = true };
            Assert.Equal("队友B放了哥布林巫医",
                BattleMonitorOverlayViewModel.BuildVoiceText(gain, "队友B", null, isSelf: false));
        }

        [Fact]
        public void CatalogService_TeamWillCandidates_GroupAllyAndDangerRulesByWill()
        {
            var catalog = new CatalogService(new SilentLog());
            var groups = catalog.GetWillBuffRules()
                .Where(r => r.WillId > 0 && (r.AllyBenefit || r.IsDanger))
                .GroupBy(r => r.WillId)
                .ToArray();

            Assert.Equal(19, groups.Length);
            var wuYi = groups.Single(g => g.Key == 3962).ToArray();
            Assert.Contains(wuYi, r => r.AllyBenefit && !r.IsDanger && r.BuffId == 2110131);
            var zhaPianShi = groups.Single(g => g.Key == 3961).ToArray();
            Assert.Contains(zhaPianShi, r => r.IsDanger && r.BuffId == 3210161);
            var aiLuna = groups.Single(g => g.Key == 3920).ToArray();
            Assert.Contains(aiLuna, r => r.BuffId == 2110057);
            Assert.Contains(groups, g => g.Any(r => r.DisplayName == "卡特格里夫"));
            Assert.Null(new AppConfig().BattleMonitorTeamWillSelectedIds);
        }

        [Fact]
        public void BuildAllyRows_ExcludedTeamWillBuff_HidesTagAndDangerFlag()
        {
            var rules = new Dictionary<int, WillBuffRule>
            {
                [3210161] = new WillBuffRule
                {
                    BuffId = 3210161, WillId = 3961, WillName = "哥布林欺诈师", BuffName = "全场轰炸",
                    Role = "危险", DurationSeconds = 10, IsDanger = true, AlertText = "大范围魔法伤害，会波及至多20名友方",
                },
            };
            var roster = new[] { new TeamRosterMember { Uid = 300, Name = "队友B" } };
            var buffs = new[] { new ActiveBuffData { Uid = "300", BuffId = 3210161 } };

            var shown = BattleMonitorOverlayBuilder.BuildAllyRows(roster, null, buffs, rules, null);
            Assert.True(Assert.Single(shown).IsDanger);

            var hidden = BattleMonitorOverlayBuilder.BuildAllyRows(roster, null, buffs, rules, new HashSet<int> { 3210161 });
            Assert.False(Assert.Single(hidden).IsDanger);
            Assert.Empty(Assert.Single(hidden).Tags);
        }

        [Fact]
        public void AttributeIconCatalog_CoversAllAttributesWithUniqueColorsAndExistingIcons()
        {
            var catalog = new CatalogService(new SilentLog());
            Assert.Equal(41, BattleAttributeIconCatalog.MappedAttrIds.Count);

            var colors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int attrId in BattleAttributeIconCatalog.MappedAttrIds)
            {
                BattleAttributeVisual visual = BattleAttributeIconCatalog.Resolve(attrId, null);
                Assert.True(colors.Add(visual.ColorHex), $"重复颜色：{visual.ColorHex}");
                Assert.NotNull(catalog.GetTalentIconPath(visual.IconFileName));
            }

            BattleAttributeVisual byName = BattleAttributeIconCatalog.Resolve(0, "智力");
            Assert.Equal("common_icon06.png", byName.IconFileName);
            Assert.Equal(byName, BattleAttributeIconCatalog.Resolve(11020, "智力"));
            Assert.Equal("common_icon07.png", BattleAttributeIconCatalog.Resolve(999999, "未知属性").IconFileName);
        }

        [Fact]
        public void OverlayBackgroundOpacity_DefaultsTo20Percent_AndBuildsExpectedAlphaBrush()
        {
            Assert.Equal(0.2, new AppConfig().BattleMonitorOverlayBackgroundOpacity);

            var brush20 = Assert.IsType<System.Windows.Media.SolidColorBrush>(
                BattleMonitorOverlayViewModel.BuildOverlayBackgroundBrush(20));
            Assert.Equal((byte)Math.Round(0.2 * 255), brush20.Color.A);
            Assert.Equal((byte)0x11, brush20.Color.R);

            var brush0 = Assert.IsType<System.Windows.Media.SolidColorBrush>(
                BattleMonitorOverlayViewModel.BuildOverlayBackgroundBrush(0));
            Assert.Equal(0, brush0.Color.A);

            var brush100 = Assert.IsType<System.Windows.Media.SolidColorBrush>(
                BattleMonitorOverlayViewModel.BuildOverlayBackgroundBrush(100));
            Assert.Equal(255, brush100.Color.A);
        }

        [Fact]
        public void BuildWillRows_ExpiredBuffIsFilteredOut_NoZeroSecondGhostRows()
        {
            var now = new DateTime(2026, 12, 31, 12, 0, 20, DateTimeKind.Local);
            var rules = new Dictionary<int, WillBuffRule>
            {
                [3210101] = Rule(3210101, 3908, "姆克王", "队友增益", 15, ally: true, buffName: "姆克防护"),
                [2110131] = new WillBuffRule
                {
                    BuffId = 2110131, WillId = 3962, WillName = "哥布林巫医", BuffName = "治愈巫术",
                    Role = "队友增益", DurationSeconds = 20, AllyBenefit = true,
                },
                [3210161] = new WillBuffRule
                {
                    BuffId = 3210161, WillId = 3961, WillName = "哥布林欺诈师", BuffName = "全场轰炸",
                    Role = "危险", DurationSeconds = 0.1, IsDanger = true, AlertText = "大范围魔法伤害，会波及至多20名友方",
                },
            };
            var snapshot = new DpsSnapshot
            {
                Timestamp = now,
                CurrentPlayerUid = "100",
                ActiveBuffs = new[]
                {
                    new ActiveBuffData { Uid = "200", PlayerName = "HOSHI", BuffId = 3210101, ElapsedSeconds = 15.2 },
                    new ActiveBuffData { Uid = "201", PlayerName = "Ryz", BuffId = 3210101, ElapsedSeconds = 40 },
                    new ActiveBuffData { Uid = "300", PlayerName = "库可", BuffId = 2110131, ElapsedSeconds = 20 },
                    new ActiveBuffData { Uid = "301", PlayerName = "队友C", BuffId = 3210161, ElapsedSeconds = 0.2 },
                    new ActiveBuffData { Uid = "400", PlayerName = "Ares", BuffId = 3210101, ElapsedSeconds = 0.2 },
                },
            };

            var rows = BattleMonitorOverlayBuilder.BuildWillRows(
                snapshot, rules, null, new Dictionary<int, int>(), null, now);

            var only = Assert.Single(rows);
            Assert.Equal("Ares", only.PlayerName);
            Assert.True(only.RemainingSeconds > 14.7);
            Assert.DoesNotContain(rows, r => r.IsDanger);
        }

        [Fact]
        public void BuildAllyRows_ExpiredActiveBuff_DoesNotLeaveStaleTag()
        {
            var rules = new Dictionary<int, WillBuffRule>
            {
                [3210101] = Rule(3210101, 3908, "姆克王", "队友增益", 15, ally: true, buffName: "姆克防护"),
            };
            var roster = new[] { new TeamRosterMember { Uid = 200, Name = "队友A" } };
            var buffs = new[]
            {
                new ActiveBuffData { Uid = "200", BuffId = 3210101, ElapsedSeconds = 15.0 },
                new ActiveBuffData { Uid = "200", BuffId = 3210101, ElapsedSeconds = 3.0 },
            };

            var rows = BattleMonitorOverlayBuilder.BuildAllyRows(roster, null, buffs, rules, null);

            Assert.Equal("姆克王", Assert.Single(Assert.Single(rows).Tags).Text);
        }

        [Fact]
        public void WillTierFormatter_NormalizesOutOfRangeToUnknown()
        {
            Assert.Equal("5阶", WillTierFormatter.DisplayBadge(5));
            Assert.Equal(string.Empty, WillTierFormatter.DisplayBadge(null));
            Assert.Equal(string.Empty, WillTierFormatter.DisplayBadge(6));
            Assert.Equal(string.Empty, WillTierFormatter.ChineseTier(-1));
        }

        [Fact]
        public void CatalogService_LoadsCooldownRules_ClassifiedFromUnpackedTables()
        {
            var catalog = new CatalogService(new SilentLog());

            IReadOnlyList<CooldownBuffRule> rules = catalog.GetCooldownBuffRules();
            Assert.Equal(39, rules.Count);
            Assert.Equal(4, rules.Count(r => r.Category == CooldownBuffCategory.Season));
            Assert.Equal(15, rules.Count(r => r.Category == CooldownBuffCategory.Talent));
            Assert.Equal(20, rules.Count(r => r.Category == CooldownBuffCategory.Skill));

            var season = catalog.GetCooldownBuffRule(3004901);
            Assert.NotNull(season);
            Assert.Equal(CooldownBuffCategory.Season, season!.Category);
            Assert.Equal("幻灭崩界cd", season.DisplayName);
            Assert.Equal("幻灭崩界", season.SourceName);

            var talent = catalog.GetCooldownBuffRule(2206042);
            Assert.NotNull(talent);
            Assert.Equal(CooldownBuffCategory.Talent, talent!.Category);
            Assert.Equal("裁决之环CD", talent.DisplayName);
            Assert.Equal("裁决之环", talent.SourceName);

            var skill = catalog.GetCooldownBuffRule(40012);
            Assert.NotNull(skill);
            Assert.Equal(CooldownBuffCategory.Skill, skill!.Category);
            Assert.Equal("太刀镰-空CDbuff", skill.DisplayName);
            Assert.Null(catalog.GetCooldownBuffRule(99999999));
        }

        [Fact]
        public void BuildCooldownRows_UsesCapturedBuffAndLearnedDuration_OnlySelfAndNotExcluded()
        {
            var now = new DateTime(2026, 12, 31, 12, 0, 10, DateTimeKind.Local);
            var rules = new Dictionary<int, CooldownBuffRule>
            {
                [3004901] = new CooldownBuffRule { BuffId = 3004901, Category = CooldownBuffCategory.Season, Name = "幻灭崩界cd", SourceName = "幻灭崩界" },
                [2206042] = new CooldownBuffRule { BuffId = 2206042, Category = CooldownBuffCategory.Talent, Name = "裁决之环CD", SourceName = "裁决之环" },
                [40012] = new CooldownBuffRule { BuffId = 40012, Category = CooldownBuffCategory.Skill, Name = "太刀镰-空CDbuff" },
            };
            var snapshot = new DpsSnapshot
            {
                Timestamp = now.AddSeconds(-1),
                CurrentPlayerUid = "100",
                ActiveBuffs = new[]
                {
                    new ActiveBuffData { Uid = "100", BuffId = 3004901, ElapsedSeconds = 1.0 },
                    new ActiveBuffData { Uid = "100", BuffId = 2206042, ElapsedSeconds = 4.0 },
                    new ActiveBuffData { Uid = "100", BuffId = 40012, ElapsedSeconds = 1.0 },
                    new ActiveBuffData { Uid = "200", BuffId = 3004901, ElapsedSeconds = 0.5 },
                },
            };
            var learned = new Dictionary<int, double> { [3004901] = 5.0 };
            var excluded = new HashSet<int> { 40012 };

            var seasonRows = BattleMonitorOverlayBuilder.BuildCooldownRows(
                snapshot, rules, CooldownBuffCategory.Season, excluded, learned, now);
            var season = Assert.Single(seasonRows);
            Assert.Equal(3004901, season.BuffId);
            Assert.Equal("幻灭崩界cd", season.Title);
            Assert.True(season.HasCountdown);
            Assert.Equal(3.0, season.RemainingSeconds, 3); // 5 - (1 + 1)
            Assert.Equal(0.6, season.Progress, 3);

            var talentRows = BattleMonitorOverlayBuilder.BuildCooldownRows(
                snapshot, rules, CooldownBuffCategory.Talent, excluded, learned, now);
            var talent = Assert.Single(talentRows);
            Assert.False(talent.HasCountdown); // 未抓包到完整周期：不编造总时长
            Assert.Equal(5.0, talent.ElapsedSeconds, 3);
            Assert.Equal(0, talent.Progress);

            var skillRows = BattleMonitorOverlayBuilder.BuildCooldownRows(
                snapshot, rules, CooldownBuffCategory.Skill, excluded, learned, now);
            Assert.Empty(skillRows);
        }

        [Fact]
        public void ApplyBuffEffect_ResolvesBuffIdOnRemove_ForCaptureDurationLearning()
        {
            var stats = new DpsStatistics(new CatalogService(new SilentLog()), new SilentLog());
            Assert.Equal(0, stats.ApplyBuffEffect(100, 1, 55, 3004901));
            Assert.Equal(0, stats.ApplyBuffEffect(100, 1, 55, 0)); // 重复 AddTo 空数据
            Assert.Equal(3004901, stats.ApplyBuffEffect(100, 2, 55, 0));
            Assert.Equal(0, stats.ApplyBuffEffect(100, 2, 55, 0)); // 已移除
        }

        [Fact]
        public void ApplyBuffEffect_Type6UpdateSetsAbsoluteStacks_WithoutRemovingBuff()
        {
            var stats = new DpsStatistics(new CatalogService(new SilentLog()), new SilentLog());
            Assert.Equal(0, stats.ApplyBuffEffect(100, 1, 77, 3005501, out bool removed));
            Assert.False(removed);

            Assert.Equal(3005501, stats.ApplyBuffEffect(100, 5, 77, 0, out removed));
            Assert.False(removed);

            // Type=6 是层数/持续时间刷新（EffectType=19），field1=12 表示最新绝对层数；不能把 Buff 移除
            Assert.Equal(3005501, stats.ApplyBuffEffect(100, 6, 77, 0, out removed, true, 12, 0));
            Assert.False(removed);

            Assert.Equal(3005501, stats.ApplyBuffEffect(100, 6, 77, 0, out removed, true, 11, 0));
            Assert.False(removed);

            // 漏掉 AddTo 的持久层数 Buff：调用方带回 BuffID 时也能用 Type=6 建回状态，后续 Remove 仍可解析
            Assert.Equal(3005501, stats.ApplyBuffEffect(100, 6, 88, 3005501, out removed, true, 12, 0));
            Assert.False(removed);
            Assert.Equal(3005501, stats.ApplyBuffEffect(100, 2, 88, 0, out removed));
            Assert.True(removed);
        }

        [Fact]
        public void GameProto_DecodesType6BuffLayerUpdateRawData()
        {
            byte[] rawData = BuildVarintFields((1, 12));
            byte[] logic;
            using (var logicMs = new MemoryStream())
            {
                var logicOut = new CodedOutputStream(logicMs);
                logicOut.WriteTag(1, WireFormat.WireType.Varint);
                logicOut.WriteInt32(19);
                logicOut.WriteTag(2, WireFormat.WireType.LengthDelimited);
                logicOut.WriteBytes(ByteString.CopyFrom(rawData));
                logicOut.Flush();
                logic = logicMs.ToArray();
            }
            byte[] buffEffect;
            using (var effectMs = new MemoryStream())
            {
                var effectOut = new CodedOutputStream(effectMs);
                effectOut.WriteTag(1, WireFormat.WireType.Varint);
                effectOut.WriteInt32(6);
                effectOut.WriteTag(2, WireFormat.WireType.Varint);
                effectOut.WriteInt32(25456);
                effectOut.WriteTag(3, WireFormat.WireType.Varint);
                effectOut.WriteUInt64(2703753856);
                effectOut.WriteTag(5, WireFormat.WireType.LengthDelimited);
                effectOut.WriteBytes(ByteString.CopyFrom(logic));
                effectOut.Flush();
                buffEffect = effectMs.ToArray();
            }
            byte[] buffSync = BuildLengthDelimitedField(2, buffEffect);
            byte[] deltaPayload = BuildLengthDelimitedField(10, buffSync);

            var delta = GameProto.DecodeAoiSyncDelta(deltaPayload);

            var buff = Assert.Single(delta.Buffs);
            Assert.Equal(6, buff.Type);
            Assert.Equal(25456, buff.BuffUuid);
            Assert.Equal(2703753856, buff.HostUuid);
            Assert.Equal(19, buff.EffectType);
            Assert.True(buff.HasStackCount);
            Assert.Equal(12, buff.StackCount);
            Assert.Equal(0, buff.DurationMs);
        }

        private static byte[] BuildVarintFields(params (int Field, ulong Value)[] fields)
        {
            using var ms = new MemoryStream();
            var cos = new CodedOutputStream(ms);
            foreach (var (field, value) in fields)
            {
                cos.WriteTag(field, WireFormat.WireType.Varint);
                cos.WriteUInt64(value);
            }
            cos.Flush();
            return ms.ToArray();
        }

        private static byte[] BuildLengthDelimitedField(int field, byte[] payload)
        {
            using var ms = new MemoryStream();
            var cos = new CodedOutputStream(ms);
            cos.WriteTag(field, WireFormat.WireType.LengthDelimited);
            cos.WriteBytes(ByteString.CopyFrom(payload));
            cos.Flush();
            return ms.ToArray();
        }

        [Fact]
        public void CatalogService_LoadsSeasonMarkMonitors_WithEightMarksAndCoreBranches()
        {
            var catalog = new CatalogService(new SilentLog());
            var monitors = catalog.GetSeasonMarkMonitors();

            Assert.Equal(8, monitors.Count);
            var stackBreak = monitors.Single(m => m.Name == "叠势迸破");
            Assert.Equal(2301, stackBreak.CoreId);
            Assert.Contains(stackBreak.Tracks, t => t.BuffId == 3005901
                && t.Kind == SeasonMarkTrackKind.Stack && t.MaxStacks == 5 && Math.Abs(t.DurationSeconds - 8) < 0.01);
            Assert.Contains(stackBreak.Tracks, t => t.BuffId == 3005902
                && t.Kind == SeasonMarkTrackKind.Trigger && t.SortOrder == 2);

            var dreamArrows = monitors.Single(m => m.Name == "梦幻箭雨");
            Assert.Contains(dreamArrows.Tracks, t => t.BuffId == 3002411 && t.MaxStacks == 4);
            Assert.Contains(dreamArrows.Tracks, t => t.BuffId == 3002412
                && t.Kind == SeasonMarkTrackKind.Cooldown && Math.Abs(t.DurationSeconds - 7) < 0.01);
            Assert.All(monitors, m => Assert.True(m.Tracks.Count > 0));
            Assert.All(monitors, m => Assert.False(string.IsNullOrWhiteSpace(m.IconPath)));

            var battleWill = monitors.Single(m => m.Name == "战意激荡");
            var battleWillStack = battleWill.Tracks.Single(t => t.BuffId == 3005501);
            Assert.Equal(10, battleWillStack.MaxStacks);

            var stackBreakStack = stackBreak.Tracks.Single(t => t.BuffId == 3005901);
            Assert.Equal(5, stackBreakStack.MaxStacks);

            // 上限加成词条从赛季词条描述读取，不在监控表里写死节点 ID/加成数值
            Assert.Contains("战意层数上限+2", catalog.GetSeasonTalentEntry(2106)!.Description);
            Assert.Contains("蓄势层数上限+2", catalog.GetSeasonTalentEntry(2310)!.Description);
        }

        [Fact]
        public void SeasonMarkTracker_BuildRows_AppliesSelectedEntryMaxStacksBonus()
        {
            var monitor = new SeasonMarkMonitorInfo
            {
                CoreId = 2101,
                Name = "战意激荡",
                Tracks = new[]
                {
                    new SeasonMarkTrackInfo
                    {
                        BuffId = 3005501, Label = "战意", Kind = SeasonMarkTrackKind.Stack,
                        MaxStacks = 10, SortOrder = 1,
                    },
                },
            };
            long now = 100000;
            var snapshot = new Dictionary<int, SeasonMarkTrackSnapshot>
            {
                [3005501] = new SeasonMarkTrackSnapshot
                {
                    BuffId = 3005501, Stacks = 9, HasActive = true,
                    LatestStartTick = now - 5000, LatestChangeTick = now - 5000,
                },
            };
            SeasonTalentEntryInfo? Resolver(int entryId) => entryId switch
            {
                2106 => new SeasonTalentEntryInfo { EntryId = 2106, Name = "战意·激昂上限", Description = "战意层数上限+2。" },
                _ => null,
            };

            var baseRows = SeasonMarkTracker.BuildRows(new[] { monitor }, snapshot, null, now);
            var baseRow = Assert.Single(baseRows);
            Assert.Equal("9/10", baseRow.StackText);
            Assert.True(baseRow.HasStack);
            Assert.False(baseRow.HasDetail);

            var upgradedRows = SeasonMarkTracker.BuildRows(
                new[] { monitor }, snapshot, null, now, new HashSet<int> { 2106 }, Resolver);
            Assert.Equal("9/12", Assert.Single(upgradedRows).StackText);

            // 描述里出现多个上限词条时按实际点亮的节点累加，不写死固定值
            Assert.Equal(2, SeasonMarkTracker.ParseStackCapBonus("战意层数上限+2。", "战意"));
            Assert.Equal(3, SeasonMarkTracker.ParseStackCapBonus("战意层数上限+2，额外战意层数上限+1。", "战意"));
            Assert.Equal(2, SeasonMarkTracker.ParseStackCapBonus("蓄势层数上限+2（进入迸破所需层数也+2）。", "蓄势"));
            Assert.Equal(0, SeasonMarkTracker.ParseStackCapBonus("战意层数上限+2。", "蓄势"));
        }

        [Fact]
        public void SeasonMarkTracker_UsesActiveBuffsWhenLoadoutMissing()
        {
            var monitor = new SeasonMarkMonitorInfo
            {
                CoreId = 2101,
                Name = "战意激荡",
                Tracks = new[]
                {
                    new SeasonMarkTrackInfo { BuffId = 3005501, Label = "战意", Kind = SeasonMarkTrackKind.Stack, MaxStacks = 10, SortOrder = 1 },
                    new SeasonMarkTrackInfo { BuffId = 3005503, Label = "触发CD", Kind = SeasonMarkTrackKind.Cooldown, DurationSeconds = 10, SortOrder = 2 },
                },
            };
            var monitors = new[] { monitor };
            var activeBuffs = new[]
            {
                new ActiveBuffData { Uid = "100", BuffId = 3005501, Stacks = 4 },
                new ActiveBuffData { Uid = "200", BuffId = 3005501, Stacks = 9 },
                new ActiveBuffData { Uid = "100", BuffId = 3005550, Stacks = 1 },
            };
            var entries = new[]
            {
                new SeasonTalentEntryInfo { EntryId = 2106, Name = "战意·激昂上限", Description = "战意层数上限+2。", BuffId = 3005550 },
                new SeasonTalentEntryInfo { EntryId = 2107, Name = "战意·余势未消", Description = "战意层数扣除时有30%概率返还1层。", BuffId = 3005560 },
            };

            Assert.Equal(2101, SeasonMarkTracker.ResolveEquippedCoreIdFromActiveBuffs(monitors, activeBuffs, "100", 100));
            Assert.Null(SeasonMarkTracker.ResolveEquippedCoreIdFromActiveBuffs(monitors, activeBuffs, "999", 999));
            Assert.Equal(new[] { 2106 },
                SeasonMarkTracker.ResolveSelectedEntryIdsFromActiveBuffs(entries, activeBuffs, "100", 100).OrderBy(x => x).ToArray());

            var tracked = new Dictionary<int, SeasonMarkTrackSnapshot>
            {
                [3005501] = new SeasonMarkTrackSnapshot { BuffId = 3005501, Stacks = 9, HasActive = true },
            };
            var merged = SeasonMarkTracker.MergeActiveBuffStacks(monitors, tracked, activeBuffs, "100", 100);
            Assert.Equal(4, merged[3005501].Stacks);
            Assert.True(merged[3005501].HasActive);

            // 自身没有 ActiveBuff 且事件追踪也没有该 Buff 时按 0 层显示，不能把队友的层数混进来
            var mergedOther = SeasonMarkTracker.MergeActiveBuffStacks(monitors, null, activeBuffs, "300", 300);
            Assert.Equal(0, mergedOther[3005501].Stacks);
            Assert.False(mergedOther[3005501].HasActive);

            // 事件追踪自身已经抓到层数（例如漏掉 AddTo、只靠 Type=6 更新与动态绑定）时，不被空 ActiveBuffs 清成 0
            var mergedSelfFallback = SeasonMarkTracker.MergeActiveBuffStacks(monitors, tracked, activeBuffs, "300", 300);
            Assert.Equal(9, mergedSelfFallback[3005501].Stacks);
            Assert.True(mergedSelfFallback[3005501].HasActive);
        }

        [Fact]
        public void CooldownRule_SubtitleUsesReadableSource_WithoutRawBuffId()
        {
            var skill = new CooldownBuffRule
            {
                BuffId = 55419, Category = CooldownBuffCategory.Skill, Name = "圣灵冷却", RawDesignName = "圣灵冷却",
            };
            Assert.Equal("技能CD标记", skill.DetailText);
            Assert.DoesNotContain("55419", skill.DetailText);

            var season = new CooldownBuffRule
            {
                BuffId = 3005503, Category = CooldownBuffCategory.Season, Name = "战意激荡·cd",
                SourceName = "战意激荡", RawDesignName = "cd",
            };
            Assert.Equal("来源：战意激荡", season.DetailText);
            Assert.DoesNotContain("3005503", season.DetailText);
        }

        [Fact]
        public void SeasonMarkTracker_ResolveEquippedCoreId_UsesOnlyActiveTemplateOfCurrentSeason()
        {
            var monitors = new[]
            {
                new SeasonMarkMonitorInfo { CoreId = 1801, Name = "幻灭崩界" },
                new SeasonMarkMonitorInfo { CoreId = 2201, Name = "激励圣咏" },
                new SeasonMarkMonitorInfo { CoreId = 2301, Name = "叠势迸破" },
            };
            var loadout = new CharacterLoadoutSnapshot
            {
                Seasons = new[]
                {
                    new LoadoutSeason
                    {
                        SeasonId = 4,
                        Lines = new[]
                        {
                            new LoadoutHeartLine
                            {
                                LineId = 800522,
                                Templates = new[] { new LoadoutHeartTemplate { TemplateId = 9, IsActive = true } },
                            },
                        },
                    },
                    new LoadoutSeason
                    {
                        SeasonId = 5,
                        Lines = new[]
                        {
                            new LoadoutHeartLine
                            {
                                LineId = 800522,
                                Templates = new[]
                                {
                                    new LoadoutHeartTemplate { TemplateId = 21, IsActive = true, NormalNodes = new[] { new LoadoutHeartNormalNode { NodeId = 2201, ActiveLevel = 1 } } },
                                    new LoadoutHeartTemplate { TemplateId = 22, IsActive = false, NormalNodes = new[] { new LoadoutHeartNormalNode { NodeId = 2301, ActiveLevel = 1 } } },
                                },
                            },
                        },
                    },
                },
            };

            int? coreId = SeasonMarkTracker.ResolveEquippedCoreId(
                loadout, monitors, templateId => templateId == 21 ? 2201 : templateId == 22 ? 2301 : 0);

            Assert.Equal(2201, coreId);
            // 模板映射缺失时按激活模板里的节点 ID 兜底
            Assert.Equal(2201, SeasonMarkTracker.ResolveEquippedCoreId(loadout, monitors));

            // 当前最高赛季没有激活模板时不回退到旧赛季，也不默认返回全部刻痕
            var inactiveSeason5 = new CharacterLoadoutSnapshot
            {
                Seasons = new[]
                {
                    new LoadoutSeason
                    {
                        SeasonId = 4,
                        Lines = new[] { new LoadoutHeartLine { Templates = new[] { new LoadoutHeartTemplate { TemplateId = 9, IsActive = true } } } },
                    },
                    new LoadoutSeason
                    {
                        SeasonId = 5,
                        Lines = new[] { new LoadoutHeartLine { Templates = new[] { new LoadoutHeartTemplate { TemplateId = 21, IsActive = false } } } },
                    },
                },
            };
            Assert.Null(SeasonMarkTracker.ResolveEquippedCoreId(inactiveSeason5, monitors, _ => 2201));
            Assert.Null(SeasonMarkTracker.ResolveEquippedCoreId(null, monitors, _ => 2201));

            var selected = SeasonMarkTracker.ResolveSelectedEntryIds(loadout);
            Assert.Contains(2201, selected);
            Assert.DoesNotContain(2301, selected);
            Assert.Equal(new[] { 2201 }, selected.ToArray());
            Assert.Empty(SeasonMarkTracker.ResolveSelectedEntryIds(inactiveSeason5));

            // isActive 字段缺失/全为 false 但模板里确实有节点进度时，仍按该模板识别刻痕与点亮词条
            var progressOnlySeason5 = new CharacterLoadoutSnapshot
            {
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
                                Templates = new[]
                                {
                                    new LoadoutHeartTemplate
                                    {
                                        TemplateId = 21,
                                        IsActive = false,
                                        NormalNodes = new[]
                                        {
                                            new LoadoutHeartNormalNode { NodeId = 2201, ActiveLevel = 0 },
                                            new LoadoutHeartNormalNode { NodeId = 2212, ActiveLevel = 0 },
                                        },
                                    },
                                },
                            },
                        },
                    },
                },
            };
            Assert.Equal(2201, SeasonMarkTracker.ResolveEquippedCoreId(progressOnlySeason5, monitors, _ => 2201));
            Assert.Equal(new[] { 2201, 2212 },
                SeasonMarkTracker.ResolveSelectedEntryIds(progressOnlySeason5).OrderBy(x => x).ToArray());
        }

        [Fact]
        public void SeasonMarkTracker_TracksStacksDropExpiryTriggerAndHiddenFilter()
        {
            var monitor = new SeasonMarkMonitorInfo
            {
                CoreId = 2301,
                Name = "叠势迸破",
                IconPath = "icon.png",
                Tracks = new[]
                {
                    new SeasonMarkTrackInfo { BuffId = 3005901, Label = "蓄势", Kind = SeasonMarkTrackKind.Stack, MaxStacks = 5, DurationSeconds = 8, SortOrder = 1 },
                    new SeasonMarkTrackInfo { BuffId = 3005902, Label = "迸破", Kind = SeasonMarkTrackKind.Trigger, DurationSeconds = 8, SortOrder = 2 },
                },
            };
            var monitors = new[] { monitor };
            var tracker = new SeasonMarkTracker(monitors);

            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 1, BuffUuid = 10, BuffId = 3005901 });
            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 5, BuffUuid = 10, BuffId = 3005901 });
            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 5, BuffUuid = 10, BuffId = 3005901 });
            long now = Environment.TickCount64;
            var snapshot = tracker.CaptureSnapshot(now);
            var row = Assert.Single(SeasonMarkTracker.BuildRows(monitors, snapshot, null, now));
            Assert.Equal("3/5", row.StackText);
            Assert.Contains("迸破 未触发", row.DetailText);
            Assert.True(row.IsActive);
            Assert.False(row.IsAlert);

            // Type=6 Update：field1 是最新绝对层数（3 -> 2），不是 RemoveLayer
            tracker.Record(new PlayerBuffEffectEvent
            {
                HostUid = 100, Type = 6, BuffUuid = 10, BuffId = 3005901,
                EffectType = 19, HasStackCount = true, StackCount = 2,
            });
            now = Environment.TickCount64;
            snapshot = tracker.CaptureSnapshot(now);
            row = Assert.Single(SeasonMarkTracker.BuildRows(monitors, snapshot, null, now));
            Assert.Equal("2/5", row.StackText);
            Assert.Equal("掉层 -1", row.AlertText);
            Assert.True(row.IsAlert);

            // 8 秒后未续层：剩余层数超时清空，同样触发掉层提示
            now += 8500;
            snapshot = tracker.CaptureSnapshot(now);
            row = Assert.Single(SeasonMarkTracker.BuildRows(monitors, snapshot, null, now));
            Assert.Equal("0/5", row.StackText);
            Assert.Equal("掉层 -2", row.AlertText);
            Assert.True(row.IsAlert);

            // 迸破触发：高亮 + 8 秒倒计时；隐藏该刻痕后不输出
            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 1, BuffUuid = 11, BuffId = 3005902 });
            now = Environment.TickCount64;
            snapshot = tracker.CaptureSnapshot(now);
            row = Assert.Single(SeasonMarkTracker.BuildRows(monitors, snapshot, null, now));
            Assert.Contains("迸破 8.0s", row.DetailText);
            Assert.True(row.IsFlashing);
            Assert.Empty(SeasonMarkTracker.BuildRows(monitors, snapshot, new HashSet<int> { 2301 }, now));
        }

        [Fact]
        public void SeasonMarkTracker_BindsUnknownLayerUpdateAfterCoreTrigger_AndKeepsAbsoluteStacks()
        {
            var monitor = new SeasonMarkMonitorInfo
            {
                CoreId = 2101,
                Name = "战意激荡",
                IconPath = "icon.png",
                Tracks = new[]
                {
                    new SeasonMarkTrackInfo { BuffId = 3005501, Label = "战意", Kind = SeasonMarkTrackKind.Stack, MaxStacks = 10, SortOrder = 1 },
                    new SeasonMarkTrackInfo { BuffId = 3005503, Label = "触发CD", Kind = SeasonMarkTrackKind.Cooldown, DurationSeconds = 10, SortOrder = 2 },
                },
            };
            var monitors = new[] { monitor };
            var tracker = new SeasonMarkTracker(monitors);

            // 工具启动晚于登录：3005501 的 AddTo 没抓到，只抓到同一次触发的 3005503 和紧随其后的 Type=6 层数更新
            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 1, BuffUuid = 50, BuffId = 3005503 });
            tracker.Record(new PlayerBuffEffectEvent
            {
                HostUid = 100, Type = 6, BuffUuid = 99, BuffId = 0,
                EffectType = 19, HasStackCount = true, StackCount = 12,
            });
            long now = Environment.TickCount64;
            var snapshot = tracker.CaptureSnapshot(now);
            var row = Assert.Single(SeasonMarkTracker.BuildRows(monitors, snapshot, null, now, null, null, 12));
            Assert.Equal("12/12", row.StackText);
            Assert.Contains("触发CD", row.DetailText);

            // 后续更新沿用同一 BuffUuid 的动态绑定：12 -> 11 记掉层，而不是把 Buff 移除
            tracker.Record(new PlayerBuffEffectEvent
            {
                HostUid = 100, Type = 6, BuffUuid = 99, BuffId = 0,
                EffectType = 19, HasStackCount = true, StackCount = 11,
            });
            now = Environment.TickCount64;
            snapshot = tracker.CaptureSnapshot(now);
            row = Assert.Single(SeasonMarkTracker.BuildRows(monitors, snapshot, null, now, null, null, 12));
            Assert.Equal("11/12", row.StackText);
            Assert.Equal("掉层 -1", row.AlertText);

            // Remove 也可以不带 BuffId，按已绑定的 Uuid 清空并保留实测上限 12
            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 2, BuffUuid = 99, BuffId = 0, IsRemoved = true });
            now = Environment.TickCount64;
            snapshot = tracker.CaptureSnapshot(now);
            row = Assert.Single(SeasonMarkTracker.BuildRows(monitors, snapshot, null, now, null, null, 12));
            Assert.Equal("0/12", row.StackText);
            Assert.True(snapshot[3005501].ObservedMaxStacks >= 12);
        }

        [Fact]
        public void SeasonMarkTracker_ActiveBuffMerge_DoesNotZeroStacksMissingFromActiveBuffs()
        {
            var monitor = new SeasonMarkMonitorInfo
            {
                CoreId = 2101,
                Name = "战意激荡",
                Tracks = new[]
                {
                    new SeasonMarkTrackInfo { BuffId = 3005501, Label = "战意", Kind = SeasonMarkTrackKind.Stack, MaxStacks = 10, SortOrder = 1 },
                },
            };
            var tracked = new Dictionary<int, SeasonMarkTrackSnapshot>
            {
                [3005501] = new SeasonMarkTrackSnapshot
                {
                    BuffId = 3005501, Stacks = 12, HasActive = true, ObservedMaxStacks = 12,
                    LastTriggerTick = long.MinValue / 2, LastDropTick = long.MinValue / 2,
                },
            };

            // 漏掉 AddTo 时 ActiveBuffs 里没有 3005501，不能用空集合把事件追踪到的 12 层覆盖成 0
            var merged = SeasonMarkTracker.MergeActiveBuffStacks(
                new[] { monitor }, tracked, Array.Empty<ActiveBuffData>(), "100", 100);
            Assert.Equal(12, merged[3005501].Stacks);
            Assert.Equal(12, merged[3005501].ObservedMaxStacks);

            var withActive = SeasonMarkTracker.MergeActiveBuffStacks(
                new[] { monitor }, tracked,
                new[] { new ActiveBuffData { Uid = "100", BuffId = 3005501, Stacks = 12 } }, "100", 100);
            Assert.Equal(12, withActive[3005501].Stacks);
        }

        [Fact]
        public void SeasonMarkTracker_CooldownCountsDownFromTableDuration_AndFlashesOnlyBriefly()
        {
            var monitor = new SeasonMarkMonitorInfo
            {
                CoreId = 1801,
                Name = "幻灭崩界",
                Tracks = new[]
                {
                    new SeasonMarkTrackInfo { BuffId = 3004901, Label = "幻灭冲击", Kind = SeasonMarkTrackKind.Cooldown, DurationSeconds = 5, SortOrder = 1 },
                },
            };
            var monitors = new[] { monitor };
            var tracker = new SeasonMarkTracker(monitors);
            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 1, BuffUuid = 20, BuffId = 3004901 });

            long now = Environment.TickCount64;
            var snapshot = tracker.CaptureSnapshot(now);
            var row = Assert.Single(SeasonMarkTracker.BuildRows(monitors, snapshot, null, now));
            Assert.Contains("幻灭冲击 5.0s", row.DetailText);
            Assert.True(row.IsFlashing);
            Assert.True(row.IsActive);

            long later = now + 2000;
            snapshot = tracker.CaptureSnapshot(later);
            row = Assert.Single(SeasonMarkTracker.BuildRows(monitors, snapshot, null, later));
            Assert.Contains("幻灭冲击 3.0s", row.DetailText); // 5 - 2
            Assert.False(row.IsFlashing); // 高亮只在 1.5 秒内
            Assert.True(row.IsActive);

            long ready = now + 6000;
            snapshot = tracker.CaptureSnapshot(ready);
            row = Assert.Single(SeasonMarkTracker.BuildRows(monitors, snapshot, null, ready));
            Assert.Contains("幻灭冲击 就绪", row.DetailText);
            Assert.False(row.IsActive);
        }

        [Fact]
        public void CatalogService_LoadsKeyTriggers_WithEightEffectsAndStaticDurations()
        {
            var catalog = new CatalogService(new SilentLog());
            var defs = catalog.GetKeyTriggers();

            Assert.Equal(7, defs.Count);
            Assert.Equal(
                new[] { 2302420, 2302120, 2110308, 2110034, 2110140, 2110061, 2110176 },
                defs.Select(d => d.BuffId).ToArray());
            Assert.Equal("生命波动", defs[0].Name);
            Assert.DoesNotContain(defs, d => d.BuffId == 866309); // 负面 Debuff 不再写死，改为抓包自动识别
            Assert.Equal("塔塔·无敌", defs.Single(d => d.BuffId == 2110061).Name);
            Assert.Equal(8, defs.Single(d => d.BuffId == 2110061).DurationSeconds, 3);
            Assert.Equal(5, defs.Single(d => d.BuffId == 2302420).DurationSeconds, 3);
            Assert.Equal(20, defs.Single(d => d.BuffId == 2110176).DurationSeconds, 3);
            Assert.Equal(0, defs.Single(d => d.BuffId == 2302120).DurationSeconds, 3);
            Assert.All(defs, d => Assert.False(string.IsNullOrWhiteSpace(d.Name)));
        }

        [Fact]
        public void KeyTriggerTracker_TracksTriggerCountdownFlashExpiryAndHiddenFilter()
        {
            var defs = new[]
            {
                new KeyTriggerInfo { BuffId = 2110061, Name = "塔塔·无敌", Category = "意志", DurationSeconds = 8, SortOrder = 1 },
                new KeyTriggerInfo { BuffId = 2302120, Name = "全队幸暴", Category = "模组", DurationSeconds = 0, SortOrder = 2 },
            };
            var tracker = new KeyTriggerTracker(defs);

            long start = Environment.TickCount64;
            var snapshot = tracker.CaptureSnapshot(start);
            var rows = KeyTriggerTracker.BuildRows(defs, snapshot, null, start);
            Assert.All(rows, r => Assert.Equal("未触发", r.StateText));
            Assert.All(rows, r => Assert.False(r.IsActive));

            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 1, BuffUuid = 10, BuffId = 2110061 });
            long now = Environment.TickCount64;
            snapshot = tracker.CaptureSnapshot(now);
            rows = KeyTriggerTracker.BuildRows(defs, snapshot, null, now);
            var row = rows.Single(r => r.BuffId == 2110061);
            Assert.True(row.IsActive);
            Assert.True(row.IsFlashing);
            Assert.StartsWith("已触发", row.StateText);
            Assert.Equal("未触发", rows.Single(r => r.BuffId == 2302120).StateText);
            Assert.DoesNotContain(KeyTriggerTracker.BuildRows(defs, snapshot, new HashSet<int> { 2110061 }, now),
                r => r.BuffId == 2110061);

            long later = now + 2000;
            snapshot = tracker.CaptureSnapshot(later);
            row = KeyTriggerTracker.BuildRows(defs, snapshot, null, later).Single(r => r.BuffId == 2110061);
            Assert.True(row.IsActive);
            Assert.False(row.IsFlashing); // 高亮只在 1.5 秒内
            Assert.Contains("6.0s", row.StateText); // 8 - 2

            long expired = now + 8500;
            snapshot = tracker.CaptureSnapshot(expired);
            row = KeyTriggerTracker.BuildRows(defs, snapshot, null, expired).Single(r => r.BuffId == 2110061);
            Assert.False(row.IsActive);
            Assert.Equal("未触发", row.StateText);

            // 无表内时长的条目：没有 Remove 时一直算已触发，Remove 后回到未触发
            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 1, BuffUuid = 20, BuffId = 2302120 });
            now = Environment.TickCount64;
            snapshot = tracker.CaptureSnapshot(now);
            row = KeyTriggerTracker.BuildRows(defs, snapshot, null, now).Single(r => r.BuffId == 2302120);
            Assert.True(row.IsActive);
            Assert.Equal("已触发", row.StateText);

            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 2, BuffUuid = 20, BuffId = 2302120 });
            now = Environment.TickCount64;
            snapshot = tracker.CaptureSnapshot(now);
            row = KeyTriggerTracker.BuildRows(defs, snapshot, null, now).Single(r => r.BuffId == 2302120);
            Assert.False(row.IsActive);
            Assert.Equal("未触发", row.StateText);
        }

        [Fact]
        public void NegativeDebuffTracker_AutomaticallySyncsAndReplacesOtherDebuffs()
        {
            var catalog = new CatalogService(new SilentLog());
            var poisonInfo = catalog.GetBuffInfo(866309);
            var burnInfo = catalog.GetBuffInfo(4501);
            Assert.True(NegativeDebuffTracker.IsNegativeDebuff(poisonInfo));
            Assert.True(NegativeDebuffTracker.IsNegativeDebuff(burnInfo));
            Assert.False(NegativeDebuffTracker.IsNegativeDebuff(catalog.GetBuffInfo(2110061)));

            var tracker = new NegativeDebuffTracker();
            long now = Environment.TickCount64;
            var rows = NegativeDebuffTracker.BuildRows(tracker.CaptureSnapshot(), now);
            var row = Assert.Single(rows);
            Assert.Equal("负面Debuff", row.Name);
            Assert.Equal("未触发", row.StateText);
            Assert.False(row.IsActive);

            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 1, BuffUuid = 1, BuffId = 866309 }, poisonInfo!.Name);
            now = Environment.TickCount64;
            rows = NegativeDebuffTracker.BuildRows(tracker.CaptureSnapshot(), now);
            row = Assert.Single(rows);
            Assert.Equal("恶性递质", row.Name);
            Assert.True(row.IsActive);
            Assert.True(row.IsFlashing);
            Assert.Equal("已触发", row.StateText);

            // 另一个负面 Debuff 同时出现：全部显示，不需要改映射表
            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 1, BuffUuid = 2, BuffId = 4501 }, burnInfo!.Name);
            now = Environment.TickCount64;
            rows = NegativeDebuffTracker.BuildRows(tracker.CaptureSnapshot(), now);
            Assert.Equal(2, rows.Count);
            Assert.Contains(rows, r => r.Name == "恶性递质" && r.IsActive);
            Assert.Contains(rows, r => r.Name == "灼烧" && r.IsActive);

            // 两个都结束后：保留最近触发的灼烧为未触发，自动替换恶性递质
            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 2, BuffUuid = 1, BuffId = 866309 }, null);
            tracker.Record(new PlayerBuffEffectEvent { HostUid = 100, Type = 2, BuffUuid = 2, BuffId = 4501 }, null);
            now = Environment.TickCount64;
            rows = NegativeDebuffTracker.BuildRows(tracker.CaptureSnapshot(), now);
            row = Assert.Single(rows);
            Assert.Equal("灼烧", row.Name);
            Assert.Equal("未触发", row.StateText);
            Assert.False(row.IsActive);
        }

        private static WillBuffRule Rule(int buffId, int willId, string willName, string role, double duration, bool ally, string buffName = "效果")
            => new()
            {
                BuffId = buffId,
                WillId = willId,
                WillName = willName,
                SkillName = "技能",
                BuffName = buffName,
                Role = role,
                DurationSeconds = duration,
                AllyBenefit = ally,
            };

        private sealed class SilentLog : TrustStar.Services.Interfaces.ILogService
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
