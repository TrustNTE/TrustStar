using System.Windows.Media.Imaging;

namespace TrustStar.Services.Interfaces
{
    /// <summary>游戏窗口截图引擎：按配置引擎/抓帧间隔持续抓帧，供预览与画中画消费。</summary>
    public interface ICaptureEngineService : IDisposable
    {
        bool IsRunning { get; }
        /// <summary>截图引擎是否正在执行停止收尾：IsRunning 已为 false，但抓帧循环或会话资源尚未释放完毕。</summary>
        bool IsStopping { get; }
        IntPtr GameWindowHandle { get; }
        /// <summary>预览窗口或画中画正在显示时才转换并派发帧，避免无人观看时白耗 CPU。</summary>
        bool PreviewDemand { get; set; }

        /// <summary>旧版单一抓帧需求开关（等价于一个匿名来源）；需要与其他功能共存时用 SetTriggerDemand(owner, on)。</summary>
        bool TriggerDemand { get; set; }

        /// <summary>
        /// 按来源登记 / 释放抓帧需求：各功能各用各的 owner，互相不覆盖；
        /// 任一来源需要（或旧版 TriggerDemand 置位）持续抓帧并派发 FrameMatCaptured。
        /// </summary>
        void SetTriggerDemand(string owner, bool on);
        event Action<BitmapSource, long>? FrameCaptured;

        /// <summary>
        /// 实时触发专用的三通道 BGR 帧（仅 TriggerDemand 打开时触发）。
        /// Mat 生命周期只覆盖回调期间，需要异步消费的订阅方必须在回调内复制到自己的复用缓冲，禁止保存引用。
        /// </summary>
        event Action<OpenCvSharp.Mat, long>? FrameMatCaptured;

        /// <summary>截图引擎启动/停止状态变化（可能由实时触发服务等后台调用触发，订阅方自行切回 UI 线程）。</summary>
        event Action? StateChanged;

        /// <summary>
        /// 截图引擎开始停止（IsRunning 已置为 false，但抓帧循环与资源尚未释放完毕）。
        /// 业务模块收到后必须立即终止，避免在停止等待期间重新拉起引擎或继续执行。
        /// </summary>
        event Action? Stopping;

        /// <summary>
        /// 主动抓取一帧（工具箱·开发者工具取色/截图用）：不依赖预览或实时触发订阅。
        /// 返回三通道 BGR Mat，所有权归调用方；截图引擎未运行或抓帧失败返回 null。
        /// </summary>
        OpenCvSharp.Mat? CaptureOneFrame();

        bool Start();
        void Stop();

        /// <summary>
        /// 等待进行中的停止收尾结束：未在停止中或收尾已结束返回 true；超过 timeoutMs 仍未结束返回 false。
        /// 仅供“停止收尾期间点了启动”的界面做延迟自动重试，不用于功能入口判定。
        /// </summary>
        Task<bool> WaitForStopCompletedAsync(int timeoutMs);
        void UpdateCaptureMode(string mode);
        void UpdateInterval(int ms);
    }
}