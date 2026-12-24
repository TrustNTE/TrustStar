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
    }
}