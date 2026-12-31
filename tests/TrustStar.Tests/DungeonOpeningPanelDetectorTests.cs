using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;
using TrustStar.Models;
using TrustStar.Services.RealtimeTriggers;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class DungeonOpeningPanelDetectorTests
    {
        [Fact]
        public void IsPanelOpen_NullFrame_ReturnsFalse()
        {
            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(null));
        }

        [Fact]
        public void IsPanelOpen_EmptyOrDisposedFrame_ReturnsFalse()
        {
            using var empty = new Mat();
            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(empty));

            var disposed = new Mat(1080, 1920, MatType.CV_8UC3, Scalar.All(0));
            disposed.Dispose();
            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(disposed));
        }

        [Fact]
        public void IsPanelOpen_FrameSmallerThanMinimum_ReturnsFalse()
        {
            using var frame = new Mat(359, 640, MatType.CV_8UC3, Scalar.All(0));
            SetLogical(frame, 1042, 51, 150);
            SetLogical(frame, 1175, 51, 150);
            SetLogical(frame, 69, 20, 180);
            SetLogical(frame, 69, 40, 180);

            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(frame));
        }

        [Fact]
        public void IsPanelOpen_TabAndIconPresent_ReturnsTrue()
        {
            using var frame = CreateFrame();
            DrawTab(frame, 150, 150, 0);
            DrawIcon(frame, 180, 0);

            Assert.True(DungeonOpeningPanelDetector.IsPanelOpen(frame));
        }

        [Fact]
        public void IsPanelOpen_Scaled1280x720Frame_ReturnsTrue()
        {
            using var frame = new Mat(720, 1280, MatType.CV_8UC3, Scalar.All(0));
            SetLogical(frame, 1042, 51, 150);
            SetLogical(frame, 1175, 51, 150);
            SetLogical(frame, 69, 20, 180);
            SetLogical(frame, 69, 40, 180);

            Assert.True(DungeonOpeningPanelDetector.IsPanelOpen(frame));
        }

        [Fact]
        public void IsPanelOpen_OnlyTab_ReturnsFalse()
        {
            using var frame = CreateFrame();
            DrawTab(frame, 150, 150, 0);

            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(frame));
        }

        [Fact]
        public void IsPanelOpen_OnlyIcon_ReturnsFalse()
        {
            using var frame = CreateFrame();
            DrawIcon(frame, 180, 0);

            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(frame));
        }

        [Fact]
        public void IsPanelOpen_TabTooDark_ReturnsFalse()
        {
            using var frame = CreateFrame();
            DrawTab(frame, 90, 90, 0);
            DrawIcon(frame, 180, 0);

            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(frame));
        }

        [Fact]
        public void IsPanelOpen_TabTooInconsistent_ReturnsFalse()
        {
            using var frame = CreateFrame();
            DrawTab(frame, 150, 110, 0);
            DrawIcon(frame, 180, 0);

            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(frame));
        }

        [Fact]
        public void IsPanelOpen_TabLacksContrast_ReturnsFalse()
        {
            using var frame = CreateFrame();
            DrawTab(frame, 150, 150, 130);
            DrawIcon(frame, 180, 0);

            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(frame));
        }

        [Fact]
        public void IsPanelOpen_IconTooDark_ReturnsFalse()
        {
            using var frame = CreateFrame();
            DrawTab(frame, 150, 150, 0);
            DrawIcon(frame, 90, 0);

            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(frame));
        }

        [Fact]
        public void IsPanelOpen_IconLacksContrast_ReturnsFalse()
        {
            using var frame = CreateFrame();
            DrawTab(frame, 150, 150, 0);
            DrawIcon(frame, 180, 150);

            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(frame));
        }

        [Fact]
        public void IsPanelOpen_IconOnlyAtSingleYRowNotPaired_ReturnsFalse()
        {
            using var frame = CreateFrame();
            DrawTab(frame, 150, 150, 0);
            // 只点亮 (69,20)，不给下方 +20 像素配对，不满足人物图标形态
            SetLogical(frame, 69, 20, 180);

            Assert.False(DungeonOpeningPanelDetector.IsPanelOpen(frame));
        }

        private static Mat CreateFrame() => new(1080, 1920, MatType.CV_8UC3, Scalar.All(0));

        private static void DrawTab(Mat frame, byte leftValue, byte rightValue, byte surroundValue)
        {
            SetLogical(frame, 1042, 51, leftValue);
            SetLogical(frame, 1175, 51, rightValue);
            SetLogical(frame, 1050, 31, surroundValue);
            SetLogical(frame, 1236, 51, surroundValue);
        }

        private static void DrawIcon(Mat frame, byte brightValue, byte sideValue)
        {
            SetLogical(frame, 69, 20, brightValue);
            SetLogical(frame, 69, 40, brightValue);
            SetLogical(frame, 54, 25, sideValue);
            SetLogical(frame, 84, 25, sideValue);
        }

        private static void SetLogical(Mat frame, int logicalX, int logicalY, byte value)
        {
            int px = (int)Math.Round(logicalX * frame.Width / 1920.0);
            int py = (int)Math.Round(logicalY * frame.Height / 1080.0);
            px = Math.Clamp(px, 0, frame.Width - 1);
            py = Math.Clamp(py, 0, frame.Height - 1);
            frame.Set(py, px, new Vec3b(value, value, value));
        }
    }

    public sealed class DungeonOpeningKeyCatalogTests
    {
        [Fact]
        public void All_Contains48UniqueKeysInOrder()
        {
            var all = DungeonOpeningKeyCatalog.All;

            Assert.Equal(48, all.Count);
            Assert.Equal(48, all.Select(o => o.Label).Distinct(StringComparer.Ordinal).Count());
            Assert.Equal(48, all.Select(o => o.VirtualKey).Distinct().Count());
            Assert.Equal("A", all[0].Label);
            Assert.Equal("Z", all[25].Label);
            Assert.Equal("0", all[26].Label);
            Assert.Equal("9", all[35].Label);
            Assert.Equal("F1", all[36].Label);
            Assert.Equal("F12", all[47].Label);
        }

        [Theory]
        [InlineData("C", 0x43)]
        [InlineData("c", 0x43)]
        [InlineData(" a ", 0x41)]
        [InlineData("0", 0x30)]
        [InlineData("9", 0x39)]
        [InlineData("F1", 0x70)]
        [InlineData("f12", 0x7B)]
        public void TryGetVirtualKey_KnownKey_ReturnsMappedCode(string label, int expected)
        {
            Assert.True(DungeonOpeningKeyCatalog.TryGetVirtualKey(label, out ushort vk));
            Assert.Equal(expected, vk);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("F13")]
        [InlineData("CTRL")]
        [InlineData("AA")]
        [InlineData("Bru_C")]
        public void TryGetVirtualKey_UnknownKey_ReturnsFalseAndZero(string? label)
        {
            Assert.False(DungeonOpeningKeyCatalog.TryGetVirtualKey(label, out ushort vk));
            Assert.Equal(0, vk);
        }

        [Fact]
        public void NormalizeKey_UnknownFallsBackToDefaultC()
        {
            Assert.Equal("C", DungeonOpeningKeyCatalog.DefaultKey);
            Assert.Equal("C", DungeonOpeningKeyCatalog.NormalizeKey(null));
            Assert.Equal("C", DungeonOpeningKeyCatalog.NormalizeKey("not-a-key"));
            Assert.Equal("F12", DungeonOpeningKeyCatalog.NormalizeKey(" f12 "));
            Assert.Equal("7", DungeonOpeningKeyCatalog.NormalizeKey("7"));
        }

        [Fact]
        public void GetVirtualKey_UnknownUsesC()
        {
            Assert.Equal(0x43, DungeonOpeningKeyCatalog.GetVirtualKey("BAD"));
            Assert.Equal(0x43, DungeonOpeningKeyCatalog.GetVirtualKey("C"));
        }

        [Fact]
        public void GetLabel_ConvertsVirtualKeyOrFallsBackToHex()
        {
            Assert.Equal("C", DungeonOpeningKeyCatalog.GetLabel(0x43));
            Assert.Equal("F1", DungeonOpeningKeyCatalog.GetLabel(0x70));
            Assert.Equal("0x1B", DungeonOpeningKeyCatalog.GetLabel(0x1B));
        }

        [Theory]
        [InlineData(-10, 0)]
        [InlineData(0, 0)]
        [InlineData(123, 123)]
        [InlineData(400, 400)]
        [InlineData(999, 400)]
        public void NormalizeFirstDelay_ClampsToRange(int input, int expected)
        {
            Assert.Equal(expected, DungeonOpeningKeyCatalog.NormalizeFirstDelay(input));
        }

        [Fact]
        public void AppConfig_NewDungeonOpeningDefaults_AreDisabledCAndZeroDelay()
        {
            var config = new AppConfig();

            Assert.False(config.RealtimeDungeonOpeningEnabled);
            Assert.Equal("C", config.RealtimeDungeonOpeningKey);
            Assert.Equal(0, config.RealtimeDungeonOpeningFirstDelayMs);
        }
    }
}
