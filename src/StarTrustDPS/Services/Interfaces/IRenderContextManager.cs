using OpenCvSharp;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 渲染上下文与分辨率归一化：
    /// 帧侧把任意窗口尺寸的截图统一到 1920×1080 标准帧，所有 ROI / 模板 / OCR 只写一套 1080P 逻辑坐标；
    /// 输入侧把 1080P 逻辑坐标按当前视口尺寸还原成客户区物理坐标，保证不同分辨率下落点一致。
    /// </summary>
    public interface IRenderContextManager
    {
        /// <summary>当前同步到的视口宽度（游戏客户区物理像素）。</summary>
        int CurrentWidth { get; }

        /// <summary>当前同步到的视口高度（游戏客户区物理像素）。</summary>
        int CurrentHeight { get; }

        /// <summary>当前视口是否恰好为 1920×1080 标准尺寸。</summary>
        bool IsStandard { get; }

        /// <summary>当前视口宽高比是否明显偏离 16:9（偏离时模板匹配可能失准）。</summary>
        bool IsAbnormalAspectRatio { get; }

        /// <summary>同步当前视口尺寸（传入非正数时忽略，保留上一次的有效值）。</summary>
        void UpdateContext(int width, int height);

        /// <summary>
        /// 把截图帧归一化为 1920×1080 标准帧。返回的 Mat 由调用方负责 Dispose；
        /// 原帧已是标准尺寸时同样返回独立副本，不改变原帧所有权。
        /// </summary>
        Mat SyncRenderFrame(Mat frame);

        /// <summary>
        /// 1920×1080 逻辑坐标 → 当前视口客户区物理坐标（按宽高分别等比换算、四舍五入并夹在视口内）。
        /// </summary>
        (int Px, int Py) TranslatePointer(int logicalX, int logicalY);
    }
}