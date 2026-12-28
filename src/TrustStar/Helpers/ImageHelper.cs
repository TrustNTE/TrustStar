using System.Buffers;
using System.Runtime.InteropServices;

namespace TrustStar.Helpers
{
    /// <summary>截图引擎的 Mat → WPF 可跨线程显示的 BitmapSource。</summary>
    public static class ImageHelper
    {
        public static System.Windows.Media.Imaging.BitmapSource? MatToBitmapSource(OpenCvSharp.Mat mat)
        {
            if (mat == null || mat.Empty()) return null;

            OpenCvSharp.Mat? converted = null;
            OpenCvSharp.Mat? cloned = null;
            try
            {
                OpenCvSharp.Mat source = mat;
                if (mat.Channels() == 3)
                {
                    converted = new OpenCvSharp.Mat();
                    OpenCvSharp.Cv2.CvtColor(mat, converted, OpenCvSharp.ColorConversionCodes.BGR2BGRA);
                    source = converted;
                }

                // 非连续 Mat 先克隆成连续内存；克隆对象必须在这里释放，否则每帧都会泄漏一块原生像素内存。
                if (!source.IsContinuous())
                {
                    cloned = source.Clone();
                    source = cloned;
                }

                int width = source.Cols, height = source.Rows;
                int step = checked((int)source.Step());
                int length = checked(step * height);
                // BitmapSource.Create 会同步复制像素到自己的缓存，使用完即可归还池化数组，避免 1080P/4K 每帧分配 LOH 大数组。
                byte[] pixels = ArrayPool<byte>.Shared.Rent(length);
                try
                {
                    if (source.Data != IntPtr.Zero) Marshal.Copy(source.Data, pixels, 0, length);
                    var bs = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96,
                        System.Windows.Media.PixelFormats.Bgra32, null, pixels, step);
                    bs.Freeze();
                    return bs;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(pixels);
                }
            }
            finally
            {
                cloned?.Dispose();
                converted?.Dispose();
            }
        }

        /// <summary>WPF 冻结帧 → OpenCV 三通道 BGR Mat，供实时触发模板匹配使用；调用方负责 Dispose。</summary>
        public static OpenCvSharp.Mat? BitmapSourceToBgrMat(System.Windows.Media.Imaging.BitmapSource? source)
        {
            if (source == null || source.PixelWidth <= 0 || source.PixelHeight <= 0) return null;

            System.Windows.Media.Imaging.BitmapSource bgraSource = source;
            if (source.Format != System.Windows.Media.PixelFormats.Bgra32)
            {
                bgraSource = new System.Windows.Media.Imaging.FormatConvertedBitmap(
                    source, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            }

            int width = bgraSource.PixelWidth;
            int height = bgraSource.PixelHeight;
            int stride = width * 4;
            int length = checked(stride * height);
            byte[] pixels = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                bgraSource.CopyPixels(pixels, stride, 0);
                using var bgra = new OpenCvSharp.Mat(height, width, OpenCvSharp.MatType.CV_8UC4);
                Marshal.Copy(pixels, 0, bgra.Data, length);
                var bgr = new OpenCvSharp.Mat();
                OpenCvSharp.Cv2.CvtColor(bgra, bgr, OpenCvSharp.ColorConversionCodes.BGRA2BGR);
                return bgr;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(pixels);
            }
        }
    }
}