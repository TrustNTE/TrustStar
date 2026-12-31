using System;
using TrustStar.Services.RealtimeTriggers;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class DungeonOpeningStateMachineTests
    {
        private static DungeonOpeningSessionSpec Spec(double playAtMs = 0) => new()
        {
            SceneId = 253,
            ReadySeconds = 1798666447,
            PlaySeconds = 1798666452,
            ReadyAtMs = playAtMs - 5000,
            PlayAtMs = playAtMs,
            GapMs = 5000
        };

        private static DungeonOpeningObservation Obs(
            bool foreground = true,
            bool geometry = true,
            bool capture = true,
            bool locked = true,
            bool manual = false,
            DungeonOpeningScreenObservation screen = DungeonOpeningScreenObservation.MainInterface)
            => new(foreground, geometry, capture, locked, manual, screen);

        private static DungeonOpeningScreenObservation Panel => DungeonOpeningScreenObservation.PanelOpen;
        private static DungeonOpeningScreenObservation Main => DungeonOpeningScreenObservation.MainInterface;
        private static DungeonOpeningScreenObservation NotPanel => DungeonOpeningScreenObservation.NotPanel;
        private static DungeonOpeningScreenObservation Unclear => DungeonOpeningScreenObservation.Unclear;

        [Fact]
        public void Constructor_NullSpec_ThrowsArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => new DungeonOpeningStateMachine(null!, 0));
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(401)]
        public void Constructor_DelayOutOfRange_ThrowsArgumentOutOfRange(int delay)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new DungeonOpeningStateMachine(Spec(), delay));
        }

        [Fact]
        public void NormalFlow_OpensPressesAtEarliest_ClosesAndConfirmsUntilObserveEnd()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(0.5, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.PressOpen, sm.Tick(32, Obs()).Kind);
            sm.OnPressResult(true, 32.5);
            Assert.Equal(1, sm.Presses);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(60, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.PressClose, sm.Tick(66, Obs(locked: false, screen: Panel)).Kind);
            sm.OnPressResult(true, 66.5);
            Assert.Equal(2, sm.Presses);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(80, Obs(locked: true, screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(90, Obs(locked: true, screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(2399, Obs(screen: NotPanel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(2400, Obs(screen: NotPanel)).Kind);

            Assert.True(sm.IsFinished);
            var result = sm.Result!;
            Assert.True(result.Success);
            Assert.Equal(2, result.Presses);
            Assert.Equal(32.5, result.FirstPressMs);
            Assert.Equal(66.5, result.ClosePressMs);
            Assert.Equal(90, result.ReturnMs);
            Assert.False(result.StillOpenAtEnd);
            Assert.False(result.ReopenUsed);
            Assert.False(result.ReopenAndCloseShareSpent);
            Assert.Contains("已返回主界面", result.Status);
            Assert.Contains("2 次面板键", result.Status);
            Assert.Contains("首按 +", result.Status);
            Assert.Contains("关页 +", result.Status);
            Assert.Contains("确认 +", result.Status);
        }

        [Fact]
        public void PreExistingPanel_SkipsOpenPress_ClosesOnceAndSucceeds()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(0, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.PressClose, sm.Tick(5, Obs(locked: false, screen: Panel)).Kind);
            sm.OnPressResult(true, 5.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(20, Obs(screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(30, Obs(screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(2400, Obs(screen: NotPanel)).Kind);

            var result = sm.Result!;
            Assert.True(result.Success);
            Assert.Equal(1, result.Presses);
            Assert.Null(result.FirstPressMs);
            Assert.Contains("人物页已关闭", result.Status);
            Assert.Contains("1 次面板键", result.Status);
        }

        [Fact]
        public void ReopenWithin135ms_ThenVerifiesTwoPanelFrames_ClosesAndSucceeds()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            Assert.Equal(DungeonOpeningActionKind.PressOpen, sm.Tick(32, Obs()).Kind);
            sm.OnPressResult(true, 32.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(50, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.PressReopen, sm.Tick(60, Obs()).Kind);
            sm.OnPressResult(true, 60.5);
            Assert.Equal(2, sm.Presses);
            Assert.True(sm.ReopenUsed);
            Assert.True(sm.ExtraOpportunityUsed);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(90, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(96, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.PressClose, sm.Tick(102, Obs(locked: false, screen: Panel)).Kind);
            sm.OnPressResult(true, 102.5);
            Assert.Equal(3, sm.Presses);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(120, Obs(screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(130, Obs(screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(2400, Obs(screen: NotPanel)).Kind);

            var result = sm.Result!;
            Assert.True(result.Success);
            Assert.Equal(3, result.Presses);
            Assert.True(result.ReopenUsed);
            Assert.True(result.ReopenAndCloseShareSpent);
            Assert.Contains("3 次面板键", result.Status);
        }

        [Fact]
        public void ReopenThenCloseFails_SharedOpportunitySpent_NoFourthPress()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            Assert.Equal(DungeonOpeningActionKind.PressOpen, sm.Tick(32, Obs()).Kind);
            sm.OnPressResult(true, 32.5);
            sm.Tick(50, Obs());
            Assert.Equal(DungeonOpeningActionKind.PressReopen, sm.Tick(60, Obs()).Kind);
            sm.OnPressResult(true, 60.5);
            sm.Tick(90, Obs(locked: false, screen: Panel));
            sm.Tick(96, Obs(locked: false, screen: Panel));
            Assert.Equal(DungeonOpeningActionKind.PressClose, sm.Tick(102, Obs(locked: false, screen: Panel)).Kind);
            sm.OnPressResult(true, 102.5);
            Assert.Equal(3, sm.Presses);

            // 关页后人物页仍在：共用机会已用完，不再补关
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(190, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(1005, Obs(locked: false, screen: Panel)).Kind);

            var result = sm.Result!;
            Assert.False(result.Success);
            Assert.True(result.StillOpenAtEnd);
            Assert.Equal(3, result.Presses);
            Assert.Contains("请手动关闭", result.Status);
        }

        [Fact]
        public void CloseFails_ExtraUnused_RetriesCloseOnceThenSucceeds()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            Assert.Equal(DungeonOpeningActionKind.PressOpen, sm.Tick(32, Obs()).Kind);
            sm.OnPressResult(true, 32.5);
            sm.Tick(60, Obs(locked: false, screen: Panel));
            Assert.Equal(DungeonOpeningActionKind.PressClose, sm.Tick(66, Obs(locked: false, screen: Panel)).Kind);
            sm.OnPressResult(true, 66.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(100, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.PressCloseRetry, sm.Tick(150, Obs(locked: false, screen: Panel)).Kind);
            sm.OnPressResult(true, 150.5);
            Assert.Equal(3, sm.Presses);
            Assert.True(sm.ExtraOpportunityUsed);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(170, Obs(screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(180, Obs(screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(2400, Obs(screen: NotPanel)).Kind);

            var result = sm.Result!;
            Assert.True(result.Success);
            Assert.Equal(3, result.Presses);
            Assert.True(result.ReopenAndCloseShareSpent);
            Assert.Contains("3 次面板键", result.Status);
        }

        [Fact]
        public void CloseRetryAlsoFails_NoMorePressesAndReportsManualClose()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            sm.Tick(32, Obs());
            sm.OnPressResult(true, 32.5);
            sm.Tick(60, Obs(locked: false, screen: Panel));
            sm.Tick(66, Obs(locked: false, screen: Panel));
            sm.OnPressResult(true, 66.5);
            sm.Tick(150, Obs(locked: false, screen: Panel));
            sm.OnPressResult(true, 150.5);
            Assert.Equal(3, sm.Presses);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(250, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(1060, Obs(locked: false, screen: Panel)).Kind);
            Assert.False(sm.Result!.Success);
            Assert.True(sm.Result!.StillOpenAtEnd);
            Assert.Equal(3, sm.Result!.Presses);
        }

        [Fact]
        public void ReopenWindowMissed_NoReopenPress_PanelNeverAppears_FailsAtProfileDeadline()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            Assert.Equal(DungeonOpeningActionKind.PressOpen, sm.Tick(32, Obs()).Kind);
            sm.OnPressResult(true, 32.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(130, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(136, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(140, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(150, Obs()).Kind);
            Assert.Equal(1, sm.Presses);

            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(790, Obs()).Kind);
            Assert.False(sm.Result!.Success);
            Assert.Contains("未确认人物页", sm.Result!.Status);
        }

        [Fact]
        public void FirstDelay_ShiftsPressAndDisablesReopenFallback()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 100);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(0.5, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(131, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.PressOpen, sm.Tick(132, Obs()).Kind);
            sm.OnPressResult(true, 132.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(140, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(150, Obs()).Kind);
            Assert.Equal(1, sm.Presses);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(900, Obs()).Kind);
            Assert.False(sm.Result!.Success);
        }

        [Fact]
        public void CursorUnlockedAfterFirstPress_DisablesReopen()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            sm.Tick(32, Obs());
            sm.OnPressResult(true, 32.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(40, Obs(locked: false, screen: Unclear)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(50, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(60, Obs()).Kind);
            Assert.Equal(1, sm.Presses);
        }

        [Fact]
        public void ManualPanelKeyAfterFirstPress_DisablesReopen()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            sm.Tick(32, Obs());
            sm.OnPressResult(true, 32.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(40, Obs(manual: true, screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(50, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(60, Obs()).Kind);
            Assert.Equal(1, sm.Presses);
            Assert.True(sm.ManualKeyDetected);
        }

        [Fact]
        public void PreExistingPanelWithManualKey_RequiresTwoPanelFramesBeforeClose()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(0, Obs(locked: false, manual: true, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(10, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.PressClose, sm.Tick(16, Obs(locked: false, screen: Panel)).Kind);
            sm.OnPressResult(true, 16.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(30, Obs(screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(40, Obs(screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(2400, Obs(screen: NotPanel)).Kind);
            Assert.True(sm.Result!.Success);
            Assert.Equal(1, sm.Result!.Presses);
            Assert.True(sm.Result!.ManualKeyDetected);
        }

        [Fact]
        public void ManualKeyDuringPreflight_WaitsForReleaseThenPresses()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(0, Obs(manual: true)).Kind);
            Assert.Equal(DungeonOpeningActionKind.PressOpen, sm.Tick(35, Obs()).Kind);
            sm.OnPressResult(true, 35.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(50, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(60, Obs()).Kind);
            Assert.Equal(1, sm.Presses);
            Assert.True(sm.ManualKeyDetected);
        }

        [Fact]
        public void UnclearFrameBeforeClose_RequiresTwoPanelFrames()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            sm.Tick(32, Obs());
            sm.OnPressResult(true, 32.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(45, Obs(capture: true, screen: Unclear)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(55, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(60, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.PressClose, sm.Tick(66, Obs(locked: false, screen: Panel)).Kind);
        }

        [Fact]
        public void CursorNeverReturnsToCenter_FailsAfterCenterWaitLimit()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(0, Obs(locked: false)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(451, Obs(locked: false)).Kind);
            Assert.False(sm.Result!.Success);
            Assert.Contains("读秒面板未退场", sm.Result!.Status);
        }

        [Fact]
        public void CaptureUnavailableUntilFirstPressDeadline_Fails()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(0, Obs(capture: false, screen: Unclear)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(501, Obs(capture: false, screen: Unclear)).Kind);
            Assert.False(sm.Result!.Success);
            Assert.Contains("错过开场时机", sm.Result!.Status);
        }

        [Fact]
        public void ForegroundLost_AbortsImmediately()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(0, Obs()).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(10, Obs(foreground: false)).Kind);
            Assert.False(sm.Result!.Success);
            Assert.Contains("不在前台", sm.Result!.Status);
            Assert.Equal(0, sm.Presses);
        }

        [Fact]
        public void InvalidWindowGeometry_AbortsImmediately()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(0, Obs(geometry: false)).Kind);
            Assert.False(sm.Result!.Success);
            Assert.Contains("16:9", sm.Result!.Status);
        }

        [Fact]
        public void PressSendFailed_FinishesWithFailureAndZeroPresses()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            Assert.Equal(DungeonOpeningActionKind.PressOpen, sm.Tick(32, Obs()).Kind);
            sm.OnPressResult(false, 32.5);
            Assert.True(sm.IsFinished);
            Assert.False(sm.Result!.Success);
            Assert.Equal(0, sm.Presses);
            Assert.Contains("按键未发送", sm.Result!.Status);
        }

        [Fact]
        public void VerifyClosed_NotReturningInTime_Fails()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            sm.Tick(32, Obs());
            sm.OnPressResult(true, 32.5);
            sm.Tick(60, Obs(locked: false, screen: Panel));
            sm.Tick(66, Obs(locked: false, screen: Panel));
            sm.OnPressResult(true, 66.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(100, Obs(screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(966, Obs(screen: Unclear)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(967, Obs(screen: Unclear)).Kind);
            Assert.False(sm.Result!.Success);
            Assert.Contains("未确认返回主界面", sm.Result!.Status);
        }

        [Fact]
        public void VerifyClosed_MainWithoutCursorLock_DoesNotConfirm()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            sm.Tick(32, Obs());
            sm.OnPressResult(true, 32.5);
            sm.Tick(60, Obs(locked: false, screen: Panel));
            sm.Tick(66, Obs(locked: false, screen: Panel));
            sm.OnPressResult(true, 66.5);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(100, Obs(locked: false, screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(110, Obs(locked: false, screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(967, Obs(locked: false, screen: Main)).Kind);
            Assert.False(sm.Result!.Success);
        }

        [Fact]
        public void Observing_PanelReopenedWithPressAvailable_ClosesAndSucceedsBeforeObserveEnd()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            sm.Tick(32, Obs());
            sm.OnPressResult(true, 32.5);
            sm.Tick(60, Obs(locked: false, screen: Panel));
            sm.Tick(66, Obs(locked: false, screen: Panel));
            sm.OnPressResult(true, 66.5);
            sm.Tick(80, Obs(screen: Main));
            sm.Tick(90, Obs(screen: Main));
            Assert.Equal(2, sm.Presses);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(2300, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.PressClose, sm.Tick(2306, Obs(locked: false, screen: Panel)).Kind);
            sm.OnPressResult(true, 2306.5);
            Assert.Equal(3, sm.Presses);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(2380, Obs(screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(2390, Obs(screen: Main)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(2400, Obs(screen: NotPanel)).Kind);
            Assert.True(sm.Result!.Success);
            Assert.Equal(3, sm.Result!.Presses);
        }

        [Fact]
        public void Observing_PanelReopenedWithNoOpportunity_EndsWithManualCloseHint()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            sm.Tick(0.5, Obs());
            sm.Tick(32, Obs());
            sm.OnPressResult(true, 32.5);
            sm.Tick(60, Obs(locked: false, screen: Panel));
            sm.Tick(66, Obs(locked: false, screen: Panel));
            sm.OnPressResult(true, 66.5);
            sm.Tick(150, Obs(locked: false, screen: Panel));
            sm.OnPressResult(true, 150.5);
            sm.Tick(170, Obs(screen: Main));
            sm.Tick(180, Obs(screen: Main));
            Assert.Equal(3, sm.Presses);
            Assert.True(sm.ExtraOpportunityUsed);

            Assert.Equal(DungeonOpeningActionKind.None, sm.Tick(2000, Obs(locked: false, screen: Panel)).Kind);
            Assert.Equal(DungeonOpeningActionKind.Finish, sm.Tick(2400, Obs(locked: false, screen: Panel)).Kind);
            Assert.False(sm.Result!.Success);
            Assert.True(sm.Result!.StillOpenAtEnd);
            Assert.Contains("请手动关闭", sm.Result!.Status);
        }

        [Fact]
        public void NeedsMainInterfaceCheck_OnlyWhenMainClassificationIsRequired()
        {
            var sm = new DungeonOpeningStateMachine(Spec(), 0);
            Assert.True(sm.NeedsMainInterfaceCheck(0));
            sm.Tick(0.5, Obs());
            sm.Tick(32, Obs());
            sm.OnPressResult(true, 32.5);
            Assert.True(sm.NeedsMainInterfaceCheck(40));
            Assert.False(sm.NeedsMainInterfaceCheck(140));
            sm.Tick(60, Obs(locked: false, screen: Panel));
            Assert.True(sm.NeedsMainInterfaceCheck(70));
            sm.Tick(66, Obs(locked: false, screen: Panel));
            sm.OnPressResult(true, 66.5);
            Assert.True(sm.NeedsMainInterfaceCheck(70));
            sm.Tick(80, Obs(screen: Main));
            sm.Tick(90, Obs(screen: Main));
            Assert.False(sm.NeedsMainInterfaceCheck(100));
        }
    }
}
