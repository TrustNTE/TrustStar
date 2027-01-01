using System;
using TrustStar.Services.Capture;
using Xunit;

namespace TrustStar.Tests
{
    /// <summary>
    /// 截图引擎运行中热切换的会话保持判断测试：
    /// 只有当前抓帧模式与引擎匹配时才保留常驻会话，切走或模式非法时必须释放旧会话。
    /// </summary>
    public sealed class CaptureHotSwitchTests
    {
        [Theory]
        [InlineData("WGC", "WGC")]
        [InlineData("PrintWindow", "PrintWindow")]
        [InlineData("Screen", "Screen")]
        [InlineData("BitBlt", "BitBlt")]
        [InlineData("DWM", "DWM")]
        public void ShouldKeepEngineSession_MatchingMode_ReturnsTrue(string engineKey, string activeMode)
        {
            Assert.True(ScreenCapturer.ShouldKeepEngineSession(engineKey, activeMode));
        }

        [Theory]
        [InlineData("WGC", "PrintWindow")]
        [InlineData("WGC", "DWM")]
        [InlineData("DWM", "WGC")]
        [InlineData("BitBlt", "Screen")]
        [InlineData("WGC", null)]
        [InlineData("DWM", "")]
        [InlineData("BitBlt", "   ")]
        [InlineData("WGC", "未知模式")]
        [InlineData("WGC", "① WGC")]
        public void ShouldKeepEngineSession_DifferentOrInvalidMode_ReturnsFalse(string engineKey, string? activeMode)
        {
            Assert.False(ScreenCapturer.ShouldKeepEngineSession(engineKey, activeMode));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void ShouldKeepEngineSession_NullOrEmptyEngineKey_ReturnsFalse(string? engineKey)
        {
            Assert.False(ScreenCapturer.ShouldKeepEngineSession(engineKey, "WGC"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("WGC")]
        [InlineData("PrintWindow")]
        [InlineData("Screen")]
        [InlineData("BitBlt")]
        [InlineData("DWM")]
        [InlineData("未知模式")]
        public void ReleaseInactiveEngines_FreshInstance_AcceptsAllModesWithoutActiveSession(string? mode)
        {
            var capturer = new ScreenCapturer();

            capturer.ReleaseInactiveEngines(mode);

            Assert.Null(capturer.GetActiveContentTickMs());
        }
    }
}
