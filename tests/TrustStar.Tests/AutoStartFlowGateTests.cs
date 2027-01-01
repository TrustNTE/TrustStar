using System;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using TrustStar.Services.Capture;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using Xunit;

namespace TrustStar.Tests
{
    /// <summary>
    /// 自动启动流程闸门与截图引擎停止收尾相关测试：覆盖“停止后再次启动”卡死问题的关键状态机。
    /// </summary>
    public sealed class AutoStartFlowGateTests
    {
        [Fact]
        public async Task TryEnterAsync_FirstCall_AcquiresGate()
        {
            var gate = new AutoStartFlowGate();

            AutoStartEnterResult result = await gate.TryEnterAsync(CancellationToken.None, 50);

            Assert.Equal(AutoStartEnterOutcome.Acquired, result.Outcome);
            Assert.False(result.WaitedForPrevious);
            Assert.False(result.Token.IsCancellationRequested);
            Assert.True(gate.IsRunning);
        }

        [Fact]
        public async Task TryEnterAsync_WhilePreviousNormalRunning_RejectsAsDuplicate()
        {
            var gate = new AutoStartFlowGate();
            AutoStartEnterResult first = await gate.TryEnterAsync(CancellationToken.None, 50);

            AutoStartEnterResult second = await gate.TryEnterAsync(CancellationToken.None, 50);

            Assert.Equal(AutoStartEnterOutcome.RejectedRunning, second.Outcome);
            Assert.False(second.WaitedForPrevious);
            Assert.Equal(CancellationToken.None, second.Token);
            // 后到的调用不能改动前一轮流程的令牌
            Assert.False(first.Token.IsCancellationRequested);
            Assert.True(gate.IsRunning);
        }

        [Fact]
        public async Task TryEnterAsync_AfterPreviousCancelled_WaitsThenTakesOver()
        {
            var gate = new AutoStartFlowGate();
            using var previousCts = new CancellationTokenSource();
            await gate.TryEnterAsync(previousCts.Token, 50);
            previousCts.Cancel();

            Task<AutoStartEnterResult> takeoverTask = gate.TryEnterAsync(CancellationToken.None, 1000);
            await Task.Delay(30);
            // 旧流程还没退出前，新调用必须等待，不能并发抢占
            Assert.False(takeoverTask.IsCompleted);

            gate.MarkStopping();
            gate.CompleteExit();

            AutoStartEnterResult takeover = await takeoverTask;
            Assert.Equal(AutoStartEnterOutcome.Acquired, takeover.Outcome);
            Assert.True(takeover.WaitedForPrevious);
            Assert.True(gate.IsRunning);
        }

        [Fact]
        public async Task TryEnterAsync_AfterMarkStopping_WaitsUntilCompleteExit()
        {
            var gate = new AutoStartFlowGate();
            await gate.TryEnterAsync(CancellationToken.None, 50);

            // 进入收尾阶段但还没释放：IsRunning 已为 false，但新调用仍不能抢占
            gate.MarkStopping();
            Assert.False(gate.IsRunning);
            Task<AutoStartEnterResult> takeoverTask = gate.TryEnterAsync(CancellationToken.None, 1000);
            await Task.Delay(30);
            Assert.False(takeoverTask.IsCompleted);

            gate.CompleteExit();

            AutoStartEnterResult takeover = await takeoverTask;
            Assert.Equal(AutoStartEnterOutcome.Acquired, takeover.Outcome);
            Assert.True(takeover.WaitedForPrevious);
            Assert.True(gate.IsRunning);
        }

        [Fact]
        public async Task TryEnterAsync_PreviousCancelledButNeverExits_ReturnsTakeoverTimeout()
        {
            var gate = new AutoStartFlowGate();
            using var previousCts = new CancellationTokenSource();
            await gate.TryEnterAsync(previousCts.Token, 50);
            previousCts.Cancel();

            AutoStartEnterResult second = await gate.TryEnterAsync(CancellationToken.None, 60);

            Assert.Equal(AutoStartEnterOutcome.RejectedTakeoverTimeout, second.Outcome);
            Assert.True(second.WaitedForPrevious);
            Assert.Equal(CancellationToken.None, second.Token);
        }

        [Fact]
        public async Task TryEnterAsync_NegativeTakeoverWait_Throws()
        {
            var gate = new AutoStartFlowGate();

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => gate.TryEnterAsync(CancellationToken.None, -1));
        }

        [Fact]
        public async Task TryEnterAsync_CancelledCallerToken_StillAcquiresWithCancelledToken()
        {
            var gate = new AutoStartFlowGate();
            using var callerCts = new CancellationTokenSource();
            callerCts.Cancel();

            AutoStartEnterResult result = await gate.TryEnterAsync(callerCts.Token, 50);

            Assert.Equal(AutoStartEnterOutcome.Acquired, result.Outcome);
            Assert.True(result.Token.IsCancellationRequested);
        }

        [Fact]
        public async Task CompleteExit_WhenIdle_DoesNotThrowAndGateCanBeReused()
        {
            var gate = new AutoStartFlowGate();
            await gate.TryEnterAsync(CancellationToken.None, 50);
            gate.MarkStopping();
            gate.CompleteExit();
            gate.CompleteExit();

            Assert.False(gate.IsRunning);
            AutoStartEnterResult again = await gate.TryEnterAsync(CancellationToken.None, 50);
            Assert.Equal(AutoStartEnterOutcome.Acquired, again.Outcome);
            Assert.False(again.WaitedForPrevious);
        }

        [Fact]
        public async Task CaptureEngine_WaitForStopCompletedAsync_NotStopping_ReturnsTrue()
        {
            using var service = new CaptureEngineService(new FakeLog(), new FakeRenderContext());

            Assert.False(service.IsRunning);
            Assert.False(service.IsStopping);
            Assert.True(await service.WaitForStopCompletedAsync(0));
            Assert.True(await service.WaitForStopCompletedAsync(50));
        }

        [Fact]
        public async Task CaptureEngine_WaitForStopCompletedAsync_NegativeTimeout_Throws()
        {
            using var service = new CaptureEngineService(new FakeLog(), new FakeRenderContext());

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.WaitForStopCompletedAsync(-1));
        }

        [Fact]
        public void CaptureEngine_StopWhenNotRunning_LeavesStoppingFalseAndCanRestart()
        {
            using var service = new CaptureEngineService(new FakeLog(), new FakeRenderContext());

            service.Stop();

            Assert.False(service.IsRunning);
            Assert.False(service.IsStopping);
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

        private sealed class FakeRenderContext : IRenderContextManager
        {
            public int CurrentWidth => 1920;
            public int CurrentHeight => 1080;
            public bool IsStandard => true;
            public bool IsAbnormalAspectRatio => false;
            public void UpdateContext(int width, int height) { }
            public Mat SyncRenderFrame(Mat frame) => frame.Clone();
            public (int Px, int Py) TranslatePointer(int logicalX, int logicalY) => (logicalX, logicalY);
        }
    }
}
