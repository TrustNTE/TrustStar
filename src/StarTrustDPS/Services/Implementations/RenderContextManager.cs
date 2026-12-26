using OpenCvSharp;
using StarTrustDPS.Services.Interfaces;
using System;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 分辨率归一化上下文（1920×1080 基准）：
    /// 1) 帧侧：任意分辨率的截图经三次插值缩放到 1920×1080 标准帧，ROI / 模板 / OCR 全部只在标准帧上识别；
    /// 2) 输入侧：业务坐标一律按 1080P 逻辑坐标书写，点击前按当前视口比例还原成客户区物理坐标。
    /// 视口尺寸由截图方每帧同步，窗口化 / 全屏 / 改分辨率时归一化系数实时跟随。
    /// </summary>
    public sealed class RenderContextManager : IRenderContextManager
    {
        public const int BaseWidth = 1920;
        public const int BaseHeight = 1080;

        private volatile int _currentWidth = BaseWidth;
        private volatile int _currentHeight = BaseHeight;

        public int CurrentWidth => _currentWidth;

        public int CurrentHeight => _currentHeight;

        public bool IsStandard => _currentWidth == BaseWidth && _currentHeight == BaseHeight;

        public bool IsAbnormalAspectRatio =>
            _currentHeight <= 0 || Math.Abs((double)_currentWidth / _currentHeight - 16.0 / 9.0) > 0.01;

        public void UpdateContext(int width, int height)
        {
            if (width <= 0 || height <= 0) return;
            _currentWidth = width;
            _currentHeight = height;
        }

        public Mat SyncRenderFrame(Mat frame)
        {
            if (frame == null || frame.Empty()) return new Mat();
            if (frame.Width == BaseWidth && frame.Height == BaseHeight)
                return frame.Clone();

            try
            {
                var syncedFrame = new Mat();
                // 三次插值：放大时尽量保留边缘锐度，缩小/放大后模板与 OCR 特征保持稳定
                Cv2.Resize(frame, syncedFrame, new Size(BaseWidth, BaseHeight), 0, 0, InterpolationFlags.Cubic);
                return syncedFrame;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[分辨率归一化] 缩放异常: {ex.Message}");
                return frame.Clone();
            }
        }

        public (int Px, int Py) TranslatePointer(int logicalX, int logicalY)
        {
            int width = _currentWidth;
            int height = _currentHeight;
            int px = (int)Math.Round(logicalX * (double)width / BaseWidth);
            int py = (int)Math.Round(logicalY * (double)height / BaseHeight);
            return (Math.Clamp(px, 0, Math.Max(0, width - 1)), Math.Clamp(py, 0, Math.Max(0, height - 1)));
        }
    }
}