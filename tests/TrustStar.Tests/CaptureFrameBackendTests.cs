using System;
using TrustStar.Services.Capture;
using Xunit;

namespace TrustStar.Tests
{
    /// <summary>
    /// 设置页「截图引擎 → 抓帧方式」与启动页「截图引擎选择」的映射测试：
    /// GPU 默认对应 ① WGC（含 ⑤ DWM），CPU 对应 ② PrintWindow（③ DXGI / ④ BitBlt 也按 CPU 归类）。
    /// </summary>
    public sealed class CaptureFrameBackendTests
    {
        [Fact]
        public void FrameBackendOptions_ContainsGpuDefaultAndCpu()
        {
            Assert.Equal(2, ScreenCapturer.FrameBackendOptions.Length);
            Assert.Equal(ScreenCapturer.FrameBackendGpu, ScreenCapturer.FrameBackendOptions[0]);
            Assert.Equal(ScreenCapturer.FrameBackendCpu, ScreenCapturer.FrameBackendOptions[1]);
            Assert.Equal("GPU", ScreenCapturer.FrameBackendGpu);
            Assert.Equal("CPU", ScreenCapturer.FrameBackendCpu);
        }

        [Fact]
        public void CaptureModeForFrameBackend_GpuOption_MapsToDefaultWgcEngine()
        {
            string expected = ScreenCapturer.ModeDisplayName("WGC");

            Assert.Equal(expected, ScreenCapturer.CaptureModeForFrameBackend(ScreenCapturer.FrameBackendGpu));
            Assert.Equal(expected, ScreenCapturer.CaptureModeForFrameBackend("GPU"));
            Assert.Equal(expected, ScreenCapturer.CaptureModeForFrameBackend(" gpu "));
        }

        [Fact]
        public void CaptureModeForFrameBackend_CpuOption_MapsToPrintWindowEngine()
        {
            string expected = ScreenCapturer.ModeDisplayName("PrintWindow");

            Assert.Equal(expected, ScreenCapturer.CaptureModeForFrameBackend(ScreenCapturer.FrameBackendCpu));
            Assert.Equal(expected, ScreenCapturer.CaptureModeForFrameBackend(" cpu "));
            Assert.Equal(expected, ScreenCapturer.CaptureModeForFrameBackend("Cpu"));
        }

        [Fact]
        public void CaptureModeForFrameBackend_NullEmptyWhitespaceOrUnknown_FallsBackToGpuDefault()
        {
            string expected = ScreenCapturer.ModeDisplayName("WGC");

            Assert.Equal(expected, ScreenCapturer.CaptureModeForFrameBackend(null));
            Assert.Equal(expected, ScreenCapturer.CaptureModeForFrameBackend(""));
            Assert.Equal(expected, ScreenCapturer.CaptureModeForFrameBackend("   "));
            Assert.Equal(expected, ScreenCapturer.CaptureModeForFrameBackend("自动"));
            Assert.Equal(expected, ScreenCapturer.CaptureModeForFrameBackend("未知模式"));
        }

        [Fact]
        public void FrameBackendDisplayName_AllEngineDisplayNames_ClassifiedByGpuPath()
        {
            Assert.Equal(ScreenCapturer.FrameBackendGpu, ScreenCapturer.FrameBackendDisplayName("① WGC"));
            Assert.Equal(ScreenCapturer.FrameBackendCpu, ScreenCapturer.FrameBackendDisplayName("② PrintWindow"));
            Assert.Equal(ScreenCapturer.FrameBackendCpu, ScreenCapturer.FrameBackendDisplayName("③ DXGI"));
            Assert.Equal(ScreenCapturer.FrameBackendCpu, ScreenCapturer.FrameBackendDisplayName("④ BitBlt"));
            Assert.Equal(ScreenCapturer.FrameBackendGpu, ScreenCapturer.FrameBackendDisplayName("⑤ DWM"));

            Assert.Equal(5, ScreenCapturer.EngineDisplayNames.Length);
            foreach (string name in ScreenCapturer.EngineDisplayNames)
            {
                bool expectedGpu = ScreenCapturer.NormalizeMode(name) is "WGC" or "DWM";
                Assert.Equal(expectedGpu, ScreenCapturer.IsGpuEngine(name));
                Assert.Equal(expectedGpu ? ScreenCapturer.FrameBackendGpu : ScreenCapturer.FrameBackendCpu,
                    ScreenCapturer.FrameBackendDisplayName(name));
            }
        }

        [Fact]
        public void FrameBackendDisplayName_InternalAndLegacyEngineNames_UseSameGrouping()
        {
            Assert.Equal(ScreenCapturer.FrameBackendGpu, ScreenCapturer.FrameBackendDisplayName("WGC"));
            Assert.Equal(ScreenCapturer.FrameBackendGpu, ScreenCapturer.FrameBackendDisplayName("DWM"));
            Assert.Equal(ScreenCapturer.FrameBackendCpu, ScreenCapturer.FrameBackendDisplayName("PrintWindow"));
            Assert.Equal(ScreenCapturer.FrameBackendCpu, ScreenCapturer.FrameBackendDisplayName("BitBlt"));
            // 旧编号配置按引擎名识别，归类不受编号变化影响
            Assert.Equal(ScreenCapturer.FrameBackendCpu, ScreenCapturer.FrameBackendDisplayName("① PrintWindow"));
            Assert.Equal(ScreenCapturer.FrameBackendGpu, ScreenCapturer.FrameBackendDisplayName("④ DWM"));
        }

        [Fact]
        public void FrameBackendDisplayName_NullEmptyOrUnknown_FallsBackToDefaultGpu()
        {
            Assert.Equal(ScreenCapturer.FrameBackendGpu, ScreenCapturer.FrameBackendDisplayName(null));
            Assert.Equal(ScreenCapturer.FrameBackendGpu, ScreenCapturer.FrameBackendDisplayName(""));
            Assert.Equal(ScreenCapturer.FrameBackendGpu, ScreenCapturer.FrameBackendDisplayName("   "));
            Assert.Equal(ScreenCapturer.FrameBackendGpu, ScreenCapturer.FrameBackendDisplayName("未知引擎"));
            Assert.True(ScreenCapturer.IsGpuEngine(null));
            Assert.True(ScreenCapturer.IsGpuEngine(""));
        }

        [Fact]
        public void FrameBackendOption_RoundTrip_YieldsSameOptionAndCompatibleEngine()
        {
            foreach (string option in ScreenCapturer.FrameBackendOptions)
            {
                string engine = ScreenCapturer.CaptureModeForFrameBackend(option);
                Assert.Equal(option, ScreenCapturer.FrameBackendDisplayName(engine));
                Assert.Contains(engine, ScreenCapturer.EngineDisplayNames);
            }
        }

        [Fact]
        public void FrameBackendOption_SelectedEngine_GpuOptionsUseWgcAndCpuOptionsUsePrintWindow()
        {
            // 设置页选择 GPU / CPU 后分别写入 ① WGC / ② PrintWindow，两端下拉都能直接匹配
            string gpuMode = ScreenCapturer.CaptureModeForFrameBackend(ScreenCapturer.FrameBackendGpu);
            string cpuMode = ScreenCapturer.CaptureModeForFrameBackend(ScreenCapturer.FrameBackendCpu);

            Assert.Equal("① WGC", gpuMode);
            Assert.Equal("② PrintWindow", cpuMode);
            Assert.Contains(gpuMode, ScreenCapturer.EngineDisplayNames);
            Assert.Contains(cpuMode, ScreenCapturer.EngineDisplayNames);
        }
    }
}
