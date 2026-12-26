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

        /// <summary>实时触发模板匹配需要消费帧时置位；与预览需求任一开启即持续抓帧。</summary>
        bool TriggerDemand { get; set; }
        event Action<BitmapSource, long>? FrameCaptured;

        /// <summary>截图引擎启动/停止状态变化（可能由实时触发服务等后台调用触发，订阅方自行切回 UI 线程）。</summary>
        event Action? StateChanged;

        /// <summary>
        /// 截图引擎开始停止（IsRunning 已置为 false，但抓帧循环与资源尚未释放完毕）。
        /// 业务模块收到后必须立即终止，避免在停止等待期间重新拉起引擎或继续执行。
        /// </summary>
        event Action? Stopping;

        bool Start();
        void Stop();
        void UpdateCaptureMode(string mode);
        void UpdateInterval(int ms);
    }
}