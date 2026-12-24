using System.Windows.Media.Imaging;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>游戏窗口截图引擎：按配置引擎/抓帧间隔持续抓帧，供预览与画中画消费。</summary>
    public interface ICaptureEngineService : IDisposable
    {
        bool IsRunning { get; }
        IntPtr GameWindowHandle { get; }
        /// <summary>预览窗口或画中画正在显示时才转换并派发帧，避免无人观看时白耗 CPU。</summary>
        bool PreviewDemand { get; set; }
        event Action<BitmapSource, long>? FrameCaptured;

        bool Start();
        void Stop();
        void UpdateCaptureMode(string mode);
        void UpdateInterval(int ms);
    }
}