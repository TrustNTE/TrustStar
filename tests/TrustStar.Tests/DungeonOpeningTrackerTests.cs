using System;
using TrustStar.Models;
using TrustStar.Services.RealtimeTriggers;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class DungeonOpeningTrackerTests
    {
        private const long Scene = 253;
        private const long Ready = 1798666447;
        private const long Play = 1798666452;

        private static DungeonFlowEvent Full(long scene, int? phase, long? ready = null, long? play = null) => new()
        {
            Kind = DungeonFlowKind.FullSync,
            SceneId = scene,
            Phase = phase,
            ReadySeconds = ready,
            PlaySeconds = play
        };

        private static DungeonFlowEvent Dirty(int? phase, long? ready = null, long? play = null) => new()
        {
            Kind = DungeonFlowKind.Dirty,
            Phase = phase,
            ReadySeconds = ready,
            PlaySeconds = play
        };

        [Fact]
        public void ReadyThenPlay_ValidGap_StartsOpening()
        {
            var tracker = new DungeonOpeningTracker();
            Assert.Equal(DungeonOpeningDecisionKind.None, tracker.Accept(Full(Scene, 1), 0).Kind);
            Assert.Equal(Scene, tracker.SceneId);

            var ready = tracker.Accept(Dirty(2, Ready), 1000);
            Assert.Equal(DungeonOpeningDecisionKind.ReadyLatched, ready.Kind);
            Assert.True(tracker.HasPendingReady);

            var play = tracker.Accept(Dirty(3, null, Play), 6000);
            Assert.Equal(DungeonOpeningDecisionKind.StartOpening, play.Kind);
            Assert.NotNull(play.Session);
            Assert.Equal(Scene, play.Session!.SceneId);
            Assert.Equal(Ready, play.Session.ReadySeconds);
            Assert.Equal(Play, play.Session.PlaySeconds);
            Assert.Equal(1000, play.Session.ReadyAtMs);
            Assert.Equal(6000, play.Session.PlayAtMs);
            Assert.Equal(5000, play.Session.GapMs);
            Assert.True(tracker.HasUsedOpening);
            Assert.False(tracker.HasPendingReady);
        }

        [Fact]
        public void Accept_NullEvent_ThrowsArgumentNullException()
        {
            var tracker = new DungeonOpeningTracker();
            Assert.Throws<ArgumentNullException>(() => tracker.Accept(null!, 0));
        }

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void Accept_InvalidTimestamp_ThrowsArgumentOutOfRange(double nowMs)
        {
            var tracker = new DungeonOpeningTracker();
            Assert.Throws<ArgumentOutOfRangeException>(() => tracker.Accept(Dirty(2, Ready), nowMs));
        }

        [Fact]
        public void PlayWithoutReady_Cancels()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);

            var play = tracker.Accept(Dirty(3, null, Play), 5000);

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, play.Kind);
            Assert.Contains("未收到读秒通知", play.Reason);
            Assert.False(tracker.HasUsedOpening);
        }

        [Theory]
        [InlineData(3000.0, 5L)] // 回执间隔 2.0s < 3.5s
        [InlineData(8000.0, 5L)] // 回执间隔 7.0s > 6.5s
        [InlineData(5000.0, 3L)] // play_s - ready_s = 3 < 4
        [InlineData(5000.0, 7L)] // play_s - ready_s = 7 > 6
        public void Play_InvalidGapOrSecondDifference_Cancels(double playAtMs, long diffSeconds)
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);
            tracker.Accept(Dirty(2, Ready), 1000);

            var play = tracker.Accept(Dirty(3, null, Ready + diffSeconds), playAtMs);

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, play.Kind);
            Assert.Contains("间隔异常", play.Reason);
            Assert.False(tracker.HasUsedOpening);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(1L << 31)]
        public void InvalidReadySeconds_Cancels(long invalidReady)
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);

            var ready = tracker.Accept(Dirty(2, invalidReady), 1000);

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, ready.Kind);
            Assert.Contains("读秒时间无效", ready.Reason);
            Assert.False(tracker.HasPendingReady);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-5)]
        [InlineData(1L << 31)]
        public void InvalidPlaySeconds_Cancels(long invalidPlay)
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);
            tracker.Accept(Dirty(2, Ready), 1000);

            var play = tracker.Accept(Dirty(3, null, invalidPlay), 6000);

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, play.Kind);
            Assert.Contains("开场时间无效", play.Reason);
        }

        [Fact]
        public void DirtyEventsWithoutFullSync_ValidReadyThenPlay_StartsOpeningWithSceneZero()
        {
            var tracker = new DungeonOpeningTracker();

            var ready = tracker.Accept(Dirty(2, Ready), 1000);
            Assert.Equal(DungeonOpeningDecisionKind.ReadyLatched, ready.Kind);
            Assert.True(tracker.HasPendingReady);

            var play = tracker.Accept(Dirty(3, null, Play), 6000);
            Assert.Equal(DungeonOpeningDecisionKind.StartOpening, play.Kind);
            Assert.NotNull(play.Session);
            Assert.Equal(0, play.Session!.SceneId);
            Assert.Equal(Ready, play.Session.ReadySeconds);
            Assert.Equal(Play, play.Session.PlaySeconds);
            Assert.Null(tracker.SceneId);
            Assert.True(tracker.HasUsedOpening);
        }

        [Fact]
        public void DirtyPlayWithoutReadyWithoutFullSync_CancelsAsMissingReady()
        {
            var tracker = new DungeonOpeningTracker();

            var play = tracker.Accept(Dirty(3, null, Play), 6000);

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, play.Kind);
            Assert.Contains("未收到读秒通知", play.Reason);
            Assert.Null(tracker.SceneId);
            Assert.False(tracker.HasUsedOpening);
        }

        [Fact]
        public void PhasePrepare_CancelsPendingReady()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);
            tracker.Accept(Dirty(2, Ready), 1000);

            var cancel = tracker.Accept(Dirty(1), 1500);

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, cancel.Kind);
            Assert.Contains("读秒已取消", cancel.Reason);
            Assert.False(tracker.HasPendingReady);

            var play = tracker.Accept(Dirty(3, null, Play), 6000);
            Assert.Contains("未收到读秒通知", play.Reason);
        }

        [Fact]
        public void InvalidPhase_CancelsPendingReady()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);
            tracker.Accept(Dirty(2, Ready), 1000);

            var cancel = tracker.Accept(Dirty(9), 1500);

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, cancel.Kind);
            Assert.False(tracker.HasPendingReady);
        }

        [Fact]
        public void ReadyReplaced_LatchesNewReady()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);
            tracker.Accept(Dirty(2, Ready), 1000);

            var replaced = tracker.Accept(Dirty(2, Ready + 1), 2000);

            Assert.Equal(DungeonOpeningDecisionKind.ReadyLatched, replaced.Kind);
            Assert.True(replaced.ReplacedReady);
            Assert.False(tracker.Accept(Dirty(2, Ready + 1), 2500).Kind == DungeonOpeningDecisionKind.ReadyLatched);
        }

        [Fact]
        public void DuplicateReady_IsIgnored()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);
            tracker.Accept(Dirty(2, Ready), 1000);

            var again = tracker.Accept(Dirty(2, Ready), 1500);

            Assert.Equal(DungeonOpeningDecisionKind.None, again.Kind);
            Assert.True(tracker.HasPendingReady);
        }

        [Fact]
        public void DuplicatePlay_IsIgnoredEvenAfterSessionEnded()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);
            tracker.Accept(Dirty(2, Ready), 1000);
            Assert.Equal(DungeonOpeningDecisionKind.StartOpening, tracker.Accept(Dirty(3, null, Play), 6000).Kind);

            tracker.MarkSessionEnded();
            tracker.Accept(Dirty(2, Ready), 7000);
            var duplicate = tracker.Accept(Dirty(3, null, Play), 12000);

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, duplicate.Kind);
            Assert.Contains("重复开场通知", duplicate.Reason);
        }

        [Fact]
        public void NextReadySameScene_AfterSessionEnded_StartsNewOpening()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);
            tracker.Accept(Dirty(2, Ready), 1000);
            tracker.Accept(Dirty(3, null, Play), 6000);
            tracker.MarkSessionEnded();

            var ready2 = tracker.Accept(Dirty(2, Ready + 10), 7000);
            Assert.Equal(DungeonOpeningDecisionKind.ReadyLatched, ready2.Kind);
            var play2 = tracker.Accept(Dirty(3, null, Play + 10), 12000);

            Assert.Equal(DungeonOpeningDecisionKind.StartOpening, play2.Kind);
            Assert.Equal(Play + 10, play2.Session!.PlaySeconds);
        }

        [Fact]
        public void FullSyncSceneChange_CancelsPendingReady()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);
            tracker.Accept(Dirty(2, Ready), 1000);

            var cancel = tracker.Accept(Full(254, 1), 2000);

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, cancel.Kind);
            Assert.Equal(254, tracker.SceneId);
            Assert.False(tracker.HasPendingReady);
        }

        [Fact]
        public void FullSyncSameScenePrepare_CancelsPendingReady()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);
            tracker.Accept(Dirty(2, Ready), 1000);

            var cancel = tracker.Accept(Full(Scene, 1), 2000);

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, cancel.Kind);
            Assert.False(tracker.HasPendingReady);
        }

        [Fact]
        public void FullSyncWithReadyPhase_LatchesReady()
        {
            var tracker = new DungeonOpeningTracker();

            var ready = tracker.Accept(Full(Scene, 2, Ready), 1000);

            Assert.Equal(DungeonOpeningDecisionKind.ReadyLatched, ready.Kind);
            Assert.True(tracker.HasPendingReady);
        }

        [Fact]
        public void FullSyncInvalidScene_CancelsAndClears()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);

            var cancel = tracker.Accept(Full(0, 1), 100);

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, cancel.Kind);
            Assert.Null(tracker.SceneId);
        }

        [Fact]
        public void ResetAll_ClearsSceneAndReady_KeepsRecentDedupe()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);
            tracker.Accept(Dirty(2, Ready), 1000);
            Assert.Equal(DungeonOpeningDecisionKind.StartOpening, tracker.Accept(Dirty(3, null, Play), 6000).Kind);

            var reset = tracker.ResetAll();

            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, reset.Kind);
            Assert.Null(tracker.SceneId);
            Assert.False(tracker.HasUsedOpening);
            Assert.Equal(DungeonOpeningDecisionKind.ReadyLatched, tracker.Accept(Dirty(2, Ready), 7000).Kind);

            tracker.Accept(Full(Scene, 1), 8000);
            tracker.Accept(Dirty(2, Ready), 9000);
            var replay = tracker.Accept(Dirty(3, null, Play), 14000);
            Assert.Equal(DungeonOpeningDecisionKind.Cancelled, replay.Kind);
            Assert.Contains("重复开场通知", replay.Reason);
        }

        [Fact]
        public void HighFrequencyReadyFromDirty_WithPhaseOnly_DoesNotLatch()
        {
            var tracker = new DungeonOpeningTracker();
            tracker.Accept(Full(Scene, 1), 0);

            var ready = tracker.Accept(Dirty(2), 1000);

            Assert.Contains("读秒时间无效", ready.Reason);
            Assert.False(tracker.HasPendingReady);
        }
    }
}
