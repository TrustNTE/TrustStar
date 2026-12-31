using System.IO;
using TrustStar.Models;
using TrustStar.Models.DungeonMonitor;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class BattleHistoryTests
    {
        [Fact]
        public void Tracker_ArchivesOnceWhenDummyTimerCompletes()
        {
            var tracker = new BattleHistoryTracker();
            var epoch1 = Snapshot(1, completed: false);

            Assert.Empty(tracker.Push(epoch1));
            var completed = Snapshot(1, completed: true);
            var archived = tracker.Push(completed);
            Assert.Single(archived);
            Assert.True(archived[0].DummyTimer.IsCompleted);
            Assert.Empty(tracker.Push(Snapshot(1, completed: true)));

            // 已归档的打桩轮次在切换纪元时不应重复归档
            Assert.Empty(tracker.Push(Snapshot(2, completed: false, damage: 0)));
        }

        [Fact]
        public void Tracker_ArchivesPreviousRoundWhenEpochChanges()
        {
            var tracker = new BattleHistoryTracker();
            var epoch1 = Snapshot(1, completed: false);
            Assert.Empty(tracker.Push(epoch1));

            var archived = tracker.Push(Snapshot(2, completed: false, damage: 0));
            Assert.Single(archived);
            Assert.Same(epoch1, archived[0]);

            Assert.Empty(tracker.Push(Snapshot(2, completed: false, damage: 50)));
            var next = Snapshot(3, completed: false, damage: 0);
            Assert.Single(tracker.Push(next));
        }

        [Fact]
        public void Tracker_IgnoresSnapshotsWithoutCombatData()
        {
            var tracker = new BattleHistoryTracker();
            Assert.Empty(tracker.Push(Snapshot(1, completed: false, damage: 0)));
            Assert.Empty(tracker.Push(Snapshot(2, completed: false, damage: 0)));
        }

        [Fact]
        public void Store_KeepsNewestFiveAndOverwritesOldest()
        {
            string dir = Path.Combine(Path.GetTempPath(), "truststar-history-tests-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(dir, "battle_history.json");
            try
            {
                var store = new BattleHistoryStore(file);
                var list = new List<BattleHistoryRecord>();
                for (int i = 1; i <= 6; i++)
                {
                    var record = Record($"r{i}", i, sceneId: 1300 + i, boss: $"Boss{i}");
                    list = store.Add(list, record, AppConfig.DefaultBattleHistoryMaxCount);
                }

                Assert.Equal(5, list.Count);
                Assert.Equal("r6", list[0].Id);
                Assert.Equal("r2", list[4].Id);
                Assert.DoesNotContain(list, r => r.Id == "r1");

                var reloaded = store.Load(AppConfig.DefaultBattleHistoryMaxCount);
                Assert.Equal(5, reloaded.Count);
                Assert.Equal("r6", reloaded[0].Id);
                Assert.Equal("r2", reloaded[4].Id);
                Assert.Equal(1306, reloaded[0].SceneId);
                Assert.Equal("Boss6", reloaded[0].BossName);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void Store_RoundTripsSnapshotPlayerDetails()
        {
            string dir = Path.Combine(Path.GetTempPath(), "truststar-history-tests-" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(dir, "battle_history.json");
            try
            {
                var store = new BattleHistoryStore(file);
                var player = new PlayerStatData
                {
                    Uid = "p1",
                    Name = "测试玩家",
                    ProfessionId = 101,
                    ProfessionName = "剑士",
                    TotalDamage = 123456,
                    TotalHealing = 888,
                    TeamHealing = 666,
                    TotalTakenDamage = 777,
                    DeathCount = 1,
                    WillSkillIds = new[] { 3921, 3971 },
                    Skills = new[]
                    {
                        new SkillStatData { SkillId = 1001, Name = "测试技能", Damage = 123456, DamageHitCount = 5 }
                    },
                    Deaths = new[]
                    {
                        new DeathRecordData { Index = 1, CombatSecond = 42, CauseName = "测试伤害", FatalDamage = 9999 }
                    },
                    Timeline = new[] { new DpsTimelinePoint(1.0, 1000, 1000) }
                };
                var snapshot = new DpsSnapshot
                {
                    Timestamp = new DateTime(2026, 12, 31, 12, 0, 0),
                    CombatEpoch = 7,
                    CombatDurationSeconds = 180,
                    TeamTotalDamage = 123456,
                    Players = new[] { player },
                    DummyTimer = new DummyTimerSnapshot { IsCompleted = true, DurationSeconds = 180 }
                };
                var record = new BattleHistoryRecord
                {
                    Id = "roundtrip",
                    SavedAt = new DateTime(2026, 12, 31, 12, 3, 0),
                    SceneId = 1301,
                    SceneName = "黯影堡垒",
                    DungeonName = "黯影堡垒",
                    BossName = "暗影领主",
                    Snapshot = snapshot
                };

                var list = store.Add(Array.Empty<BattleHistoryRecord>(), record, 5);
                var reloaded = store.Load(5);
                Assert.Single(list);
                Assert.Single(reloaded);
                var r = reloaded[0];
                Assert.Equal(1301, r.SceneId);
                Assert.Equal("暗影领主", r.BossName);
                var p = Assert.Single(r.Snapshot.Players);
                Assert.Equal("测试玩家", p.Name);
                Assert.Equal(new[] { 3921, 3971 }, p.WillSkillIds);
                Assert.Equal(123456, p.TotalDamage);
                Assert.Single(p.Skills);
                Assert.Single(p.Deaths);
                Assert.Single(p.Timeline);
                Assert.Equal(1000, p.Timeline[0].TotalDamage);
                Assert.True(r.Snapshot.DummyTimer.IsCompleted);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void LocationResolver_MatchesAutoProfileBySceneId()
        {
            var profiles = new[]
            {
                new DungeonProfile { Id = "auto_1301", DungeonName = "黯影堡垒", Name = "黯影堡垒 · 暗影领主", BossName = "暗影领主" },
                new DungeonProfile { Id = "auto_1302", DungeonName = "其他副本", BossName = "其他 Boss" }
            };
            var catalog = new FakeSceneCatalog(new SceneCatalogEntry { Id = 1301, Name = "黯影堡垒" });

            var info = BattleHistoryLocationResolver.Resolve(1301, "黯影堡垒", null, profiles, catalog);
            Assert.Equal(1301, info.SceneId);
            Assert.Equal("黯影堡垒", info.DungeonName);
            Assert.Equal("暗影领主", info.BossName);
            Assert.Equal("auto_1301", info.ProfileId);
        }

        [Fact]
        public void LocationResolver_MatchesSpecialProfileBySceneName()
        {
            var profiles = new[]
            {
                new DungeonProfile { Id = "qianhun_rest", DungeonName = "千魂归息之所", BossName = "双生执仪者" }
            };
            var catalog = new FakeSceneCatalog(new SceneCatalogEntry { Id = 2201, Name = "千魂归息之所" });

            var info = BattleHistoryLocationResolver.Resolve(2201, "千魂归息之所", "千魂归息之所1线", profiles, catalog);
            Assert.Equal("千魂归息之所", info.DungeonName);
            Assert.Equal("双生执仪者", info.BossName);
            Assert.Equal("qianhun_rest", info.ProfileId);
        }

        [Fact]
        public void LocationResolver_FallsBackToSceneNameWhenNoProfile()
        {
            var profiles = Array.Empty<DungeonProfile>();
            var catalog = new FakeSceneCatalog(new SceneCatalogEntry { Id = 11, Name = "游星岛" });

            var info = BattleHistoryLocationResolver.Resolve(11, "游星岛", "游星岛", profiles, catalog);
            Assert.Equal(11, info.SceneId);
            Assert.Equal("游星岛", info.DungeonName);
            Assert.Equal("—", info.BossName);
            Assert.Equal(string.Empty, info.ProfileId);
        }

        private static DpsSnapshot Snapshot(long epoch, bool completed, long damage = 100) => new()
        {
            Timestamp = DateTime.Now,
            CombatEpoch = epoch,
            CombatDurationSeconds = completed ? 180 : 30,
            TeamTotalDamage = damage,
            Players = damage > 0
                ? new[] { new PlayerStatData { Uid = "u1", Name = "测试", TotalDamage = damage } }
                : Array.Empty<PlayerStatData>(),
            DummyTimer = new DummyTimerSnapshot { IsCompleted = completed, IsRunning = !completed, DurationSeconds = 180 }
        };

        private static BattleHistoryRecord Record(string id, int index, int sceneId, string boss) => new()
        {
            Id = id,
            SavedAt = new DateTime(2026, 12, 31, 12, index, 0),
            SceneId = sceneId,
            SceneName = "场景" + sceneId,
            DungeonName = "副本" + sceneId,
            BossName = boss,
            Snapshot = Snapshot(index, completed: true)
        };

        private sealed class FakeSceneCatalog : ISceneCatalogService
        {
            private readonly Dictionary<int, SceneCatalogEntry> _byId;
            private readonly Dictionary<string, SceneCatalogEntry> _byName;

            public FakeSceneCatalog(params SceneCatalogEntry[] entries)
            {
                _byId = entries.ToDictionary(e => e.Id);
                _byName = entries.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
            }

            public int Count => _byId.Count;
            public SceneCatalogEntry? FindById(int sceneId) => _byId.GetValueOrDefault(sceneId);
            public SceneCatalogEntry? FindByName(string sceneName) => _byName.GetValueOrDefault(sceneName);
        }
    }
}
