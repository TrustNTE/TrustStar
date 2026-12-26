using System.Runtime.InteropServices;

namespace StarTrustDPS.Helpers
{
    /// <summary>截图引擎的 Mat → WPF 可跨线程显示的 BitmapSource。</summary>
    public static class ImageHelper
    {
        public static System.Windows.Media.Imaging.BitmapSource? MatToBitmapSource(OpenCvSharp.Mat mat)
        {
            if (mat == null || mat.Empty()) return null;

            OpenCvSharp.Mat bgra = mat;
            bool needConvert = mat.Channels() == 3;
            if (needConvert)
            {
                bgra = new OpenCvSharp.Mat();
                OpenCvSharp.Cv2.CvtColor(mat, bgra, OpenCvSharp.ColorConversionCodes.BGR2BGRA);
            }

            if (!bgra.IsContinuous()) bgra = bgra.Clone();
            int width = bgra.Cols, height = bgra.Rows;
            int step = (int)bgra.Step();
            byte[] pixels = new byte[step * height];
            if (bgra.Data != IntPtr.Zero) Marshal.Copy(bgra.Data, pixels, 0, pixels.Length);
            if (needConvert) bgra.Dispose();

            var bs = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, pixels, step);
            bs.Freeze();
            return bs;
        }

        /// <summary>WPF 冻结帧 → OpenCV 三通道 BGR Mat，供实时触发模板匹配使用；调用方负责 Dispose。</summary>
        public static OpenCvSharp.Mat? BitmapSourceToBgrMat(System.Windows.Media.Imaging.BitmapSource? source)
        {
            if (source == null || source.PixelWidth <= 0 || source.PixelHeight <= 0) return null;

            System.Windows.Media.Imaging.BitmapSource bgraSource = source;
            if (source.Format != System.Windows.Media.PixelFormats.Bgra32)
                bgraSource = new System.Windows.Media.Imaging.FormatConvertedBitmap(
                    source, System.Windows.Media.PixelFormats.Bgra32, null, 0);

            int width = bgraSource.PixelWidth;
            int height = bgraSource.PixelHeight;
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            bgraSource.CopyPixels(pixels, stride, 0);

            using var bgra = new OpenCvSharp.Mat(height, width, OpenCvSharp.MatType.CV_8UC4);
            Marshal.Copy(pixels, 0, bgra.Data, pixels.Length);
            var bgr = new OpenCvSharp.Mat();
            OpenCvSharp.Cv2.CvtColor(bgra, bgr, OpenCvSharp.ColorConversionCodes.BGRA2BGR);
            return bgr;
        }
    }
}