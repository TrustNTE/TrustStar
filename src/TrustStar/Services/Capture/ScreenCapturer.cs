using OpenCvSharp;
using System;
using System.Runtime.InteropServices;

namespace TrustStar.Services.Capture
{
    public class ScreenCapturer
    {
        // ================= 基础 Win32 API =================
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint cLines, byte[] lpvBits, ref BITMAPINFO lpbmi, uint usage);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int rop);

        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        // 屏幕直读新增 API
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes; public ushort biBitCount;
            public uint biCompression; public uint biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter;
            public uint biClrUsed; public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors; }

        // 实例级像素缓冲：Capture 由调用方串行化，实例内复用即可；Release 时置空，避免 4K 整帧缓冲跟随后台线程常驻。
        private byte[]? _pixScratch;

        // ============ 引擎化模式（WGC / DWM）：常驻会话，失败回退 PrintWindow ============
        // 每个引擎跨帧复用（Start 成本高）；hwnd 变化重建；连续启动失败 3 次后本实例内固定回退。
        // 线程约束：引擎会话（WGC 帧池 / BitBlt DIB）不支持多线程同时 Capture，
        // GameService 在调用方层面用一把截图锁把所有 Capture 串行化，本类内部不再假设固定线程。
        private TrustStar.Services.Capture.WgcCapture? _wgcEngine;
        private IntPtr _wgcHwnd;
        private int _wgcStartFails;
        private TrustStar.Services.Capture.DwmSharedSurfaceCapture? _dwmEngine;
        private IntPtr _dwmHwnd;
        private int _dwmStartFails;
        private const int MaxEngineStartFails = 3;

        // BitBlt 池化会话（DIBSection 常驻）：窗口/尺寸变化时重建
        private TrustStar.Services.Capture.BitBltSession? _bitBltSession;
        private IntPtr _bitBltHwnd;

        // ================= 核心逻辑 =================

        /// <summary>默认截图引擎（配置为空或无法识别时使用）。</summary>
        public const string DefaultMode = "WGC";

        /// <summary>
        /// 设置页下拉框的引擎显示名，也是引擎编号的唯一来源：① WGC、② PrintWindow、③ DXGI、④ BitBlt、⑤ DWM。
        /// 引擎本身按名字识别（NormalizeMode），与编号无关；调整编号只需改这里和下方文档/日志文案。
        /// </summary>
        public static readonly string[] EngineDisplayNames =
            new[] { "① WGC", "② PrintWindow", "③ DXGI", "④ BitBlt", "⑤ DWM" };

        public static string NormalizeMode(string? raw) => raw switch
        {
            null or "" => DefaultMode,
            var s when s.Contains("WGC") => "WGC",
            var s when s.Contains("PrintWindow") => "PrintWindow",
            var s when s.Contains("DXGI") => "Screen",    // 把 DXGI 的坑位让给屏幕直读
            var s when s.Contains("BitBlt") => "BitBlt",
            var s when s.Contains("DWM") => "DWM",
            _ => DefaultMode
        };

        /// <summary>
        /// 引擎显示名（带当前编号，如 "① WGC"）。
        /// 按规范化后的引擎名查表得到，所以旧配置里的旧编号（如曾经的 "① PrintWindow"）会自动显示成现在的编号。
        /// </summary>
        public static string ModeDisplayName(string? raw)
        {
            string mode = NormalizeMode(raw);
            foreach (var name in EngineDisplayNames)
            {
                if (NormalizeMode(name) == mode) return name;
            }
            return EngineDisplayNames[0];
        }

        /// <summary>
        /// 引擎后台能力标签。
        /// 可后台 = 游戏窗口被其他窗口遮挡也能截到自己的画面；
        /// 需前台 = 读的是屏幕合成结果，窗口被遮挡就会截到遮挡它的窗口（不要求键盘焦点）。
        /// </summary>
        public static string ModeBackgroundTag(string? raw) => NormalizeMode(raw) switch
        {
            "Screen" => "【游戏窗口需前台】",   // ③ DXGI 档：屏幕直读
            _ => "【游戏窗口可后台】"
        };

        /// <summary>日志用完整描述，如 "① WGC【游戏窗口可后台】"。</summary>
        public static string DescribeEngine(string? raw) => ModeDisplayName(raw) + ModeBackgroundTag(raw);

        /// <summary>设置页「抓帧方式」下拉的 GPU 选项文案。</summary>
        public const string FrameBackendGpu = "GPU";

        /// <summary>设置页「抓帧方式」下拉的 CPU 选项文案。</summary>
        public const string FrameBackendCpu = "CPU";

        /// <summary>设置页「抓帧方式」下拉选项：GPU 使用显卡抓帧，CPU 使用窗口绘制抓帧。</summary>
        public static readonly string[] FrameBackendOptions = { FrameBackendGpu, FrameBackendCpu };

        /// <summary>
        /// 判断引擎是否属于 GPU 抓帧路径：WGC 与 DWM 读取显卡合成/共享表面；
        /// PrintWindow、屏幕直读（③ DXGI）与 BitBlt 走 CPU / GDI 路径。空值或未知值按默认引擎 WGC 处理。
        /// </summary>
        public static bool IsGpuEngine(string? raw) => NormalizeMode(raw) is "WGC" or "DWM";

        /// <summary>把当前配置的截图引擎显示名映射为设置页「抓帧方式」选项文案。</summary>
        public static string FrameBackendDisplayName(string? engineMode) =>
            IsGpuEngine(engineMode) ? FrameBackendGpu : FrameBackendCpu;

        /// <summary>
        /// 把设置页「抓帧方式」选项映射为具体截图引擎显示名：
        /// GPU → ① WGC（默认显卡抓帧），CPU → ② PrintWindow（窗口绘制抓帧，兼容性优先）。
        /// 空值、空白或无法识别的输入回退到默认的 GPU 引擎，与 <see cref="DefaultMode"/> 保持一致。
        /// </summary>
        public static string CaptureModeForFrameBackend(string? backend)
        {
            if (string.IsNullOrWhiteSpace(backend)) return ModeDisplayName("WGC");
            string text = backend.Trim();
            if (text.Contains("CPU", StringComparison.OrdinalIgnoreCase)) return ModeDisplayName("PrintWindow");
            if (text.Contains("GPU", StringComparison.OrdinalIgnoreCase)) return ModeDisplayName("WGC");
            return ModeDisplayName("WGC");
        }

        /// <summary>当前抓帧模式是否继续使用指定引擎会话；模式为空、未知或与引擎不匹配时返回 false（需要释放该会话）。</summary>
        public static bool ShouldKeepEngineSession(string? engineKey, string? activeMode) =>
            !string.IsNullOrWhiteSpace(engineKey) &&
            string.Equals(engineKey, activeMode, StringComparison.Ordinal);

        /// <summary>
        /// 释放当前模式不再使用的常驻引擎会话（WGC 帧池 / DWM 表面 / BitBlt 会话），
        /// 让切走后的旧引擎不再后台空转占用 GPU。调用方需与 <see cref="Capture"/> 使用同一把抓帧锁串行访问。
        /// </summary>
        public void ReleaseInactiveEngines(string? mode)
        {
            if (!ShouldKeepEngineSession("WGC", mode)) StopWgcEngine();
            if (!ShouldKeepEngineSession("DWM", mode)) StopDwmEngine();
            if (!ShouldKeepEngineSession("BitBlt", mode)) StopBitBltSession();
        }

        public Mat? Capture(IntPtr hWnd, string mode)
        {
            try
            {
                // 切走模式时停掉引擎会话，避免后台空转烧 GPU（WGC 帧池/DWM 表面都常驻）
                ReleaseInactiveEngines(mode);

                Mat? mat = mode switch
                {
                    "BitBlt" => CaptureByBitBlt(hWnd),
                    "Screen" => CaptureByScreenRegion(hWnd),
                    "WGC" => CaptureByWgc(hWnd),
                    "DWM" => CaptureByDwm(hWnd),
                    _ => CaptureByPrintWindow(hWnd, 3)
                };

                //        兜底：如果抓到的是空图，或者由于全屏独占抓失败了，强制降级用 PrintWindow 再试一次
                if (mat == null || mat.Empty())
                {
                    return CaptureByPrintWindow(hWnd, 3);
                }
                return mat;
            }
            catch { return null; }
        }

        // ============ WGC 引擎调度 ============
        private Mat? CaptureByWgc(IntPtr hWnd)
        {
            if (_wgcStartFails >= MaxEngineStartFails)
                return CaptureByPrintWindow(hWnd, 3); // 反复启动失败：本实例内固定回退，不再反复试
            try
            {
                if (_wgcEngine == null || _wgcHwnd != hWnd)
                {
                    _wgcEngine?.Dispose();
                    _wgcEngine = null;
                    _wgcHwnd = hWnd;
                    var engine = new TrustStar.Services.Capture.WgcCapture();
                    engine.Start(hWnd);
                    _wgcEngine = engine;
                    _wgcStartFails = 0;
                }
                var mat = _wgcEngine.Capture();
                if (mat != null && !mat.Empty()) return mat;
                return CaptureByPrintWindow(hWnd, 3); // 帧未就绪/暂时失败 → PrintWindow 兜底
            }
            catch
            {
                _wgcStartFails++;
                StopWgcEngine();
                return CaptureByPrintWindow(hWnd, 3);
            }
        }

        // ============ DWM 共享表面引擎调度 ============
        private Mat? CaptureByDwm(IntPtr hWnd)
        {
            if (_dwmStartFails >= MaxEngineStartFails)
                return CaptureByPrintWindow(hWnd, 3);
            try
            {
                if (_dwmEngine == null || _dwmHwnd != hWnd)
                {
                    _dwmEngine?.Dispose();
                    _dwmEngine = null;
                    _dwmHwnd = hWnd;
                    var engine = new TrustStar.Services.Capture.DwmSharedSurfaceCapture();
                    engine.Start(hWnd);
                    _dwmEngine = engine;
                    _dwmStartFails = 0;
                }
                var mat = _dwmEngine.Capture();
                if (mat != null && !mat.Empty()) return mat;
                return CaptureByPrintWindow(hWnd, 3);
            }
            catch
            {
                _dwmStartFails++;
                StopDwmEngine();
                return CaptureByPrintWindow(hWnd, 3);
            }
        }

        private void StopWgcEngine()
        {
            _wgcEngine?.Dispose();
            _wgcEngine = null;
            _wgcHwnd = IntPtr.Zero;
            _wgcStartFails = 0;
        }

        /// <summary>
        /// 当前 WGC 缓存画面的真实生产时刻（TickCount64）。
        /// 仅 WGC 引擎运行且成功出过帧时有值；其它引擎/尚未出帧返回 null，调用方按"刚截到"处理。
        /// 主动截图模式下由 GameService.CaptureFrame 用它给返回的帧标注拍摄时刻：
        /// WGC 的 Capture 只是从帧池取最近一帧，帧可能是几十毫秒前生成的，用真实生产时刻算帧龄才准确。
        /// 线程约束与 Capture 相同：由 GameService 的截图锁串行化访问。
        /// </summary>
        public long? GetActiveContentTickMs()
        {
            var engine = _wgcEngine;
            if (engine == null || _wgcHwnd == IntPtr.Zero) return null;
            long tick = engine.LastContentTickMs;
            return tick > 0 ? tick : null;
        }

        private void StopDwmEngine()
        {
            _dwmEngine?.Dispose();
            _dwmEngine = null;
            _dwmHwnd = IntPtr.Zero;
            _dwmStartFails = 0;
        }

        /// <summary>停止并释放常驻截图会话（WGC/DWM/BitBlt），下次启动重新建。</summary>
        public void Release()
        {
            StopWgcEngine();
            StopDwmEngine();
            StopBitBltSession();
            _pixScratch = null;
        }

        private void StopBitBltSession()
        {
            _bitBltSession?.Dispose();
            _bitBltSession = null;
            _bitBltHwnd = IntPtr.Zero;
        }

        private Mat? CaptureByScreenRegion(IntPtr hWnd)
        {
            if (!GetClientRect(hWnd, out RECT rc)) return null;
            int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
            if (w <= 0 || h <= 0) return null;

            var pt = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(hWnd, ref pt)) return null;

            IntPtr deskDC = GetDC(IntPtr.Zero);
            IntPtr memDC = CreateCompatibleDC(deskDC);
            IntPtr bmp = CreateCompatibleBitmap(deskDC, w, h);
            IntPtr old = SelectObject(memDC, bmp);

            Mat? result = null;
            GCHandle handle = default;

            try
            {
                //        核心   ：加入 CAPTUREBLT 标志 (0x40000000)
                // 防止无边框全屏被其他窗口遮挡导致截出黑屏
                if (BitBlt(memDC, 0, 0, w, h, deskDC, pt.X, pt.Y, 0x00CC0020 | 0x40000000))
                    result = ExtractMatFromBitmap(memDC, bmp, w, h, ref handle);
            }
            finally
            {
                if (handle.IsAllocated) handle.Free();
                SelectObject(memDC, old);
                DeleteObject(bmp);
                DeleteDC(memDC);
                ReleaseDC(IntPtr.Zero, deskDC);
            }
            return result;
        }

        private Mat? CaptureByBitBlt(IntPtr hWnd)
        {
            if (!GetClientRect(hWnd, out RECT rect)) return null;
            int width = rect.Right - rect.Left; int height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0) return null;

            try
            {
                // 池化会话：窗口变化、尺寸变化或会话失效时重建（DIBSection/DC 常驻，创建成本低）
                if (_bitBltSession == null || _bitBltHwnd != hWnd || _bitBltSession.Invalid ||
                    _bitBltSession.Width != width || _bitBltSession.Height != height)
                {
                    _bitBltSession?.Dispose();
                    _bitBltSession = null;
                    _bitBltSession = new TrustStar.Services.Capture.BitBltSession(hWnd, width, height);
                    _bitBltHwnd = hWnd;
                }
                var mat = _bitBltSession.GetImage();
                if (mat == null)
                {
                    // BitBlt 失败：销毁会话强制下一帧重建
                    _bitBltSession.Dispose();
                    _bitBltSession = null;
                }
                return mat;
            }
            catch
            {
                StopBitBltSession();
                return null;
            }
        }

        private Mat? CaptureByPrintWindow(IntPtr hWnd, uint flags)
        {
            if (!GetClientRect(hWnd, out RECT rect)) return null;
            int width = rect.Right - rect.Left; int height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0) return null;

            IntPtr hWndDC = GetWindowDC(hWnd);
            IntPtr mfcDC = CreateCompatibleDC(hWndDC);
            IntPtr saveBitMap = CreateCompatibleBitmap(hWndDC, width, height);
            IntPtr hOld = SelectObject(mfcDC, saveBitMap);

            Mat? result = null;
            GCHandle handle = default;

            try
            {
                if (PrintWindow(hWnd, mfcDC, flags))
                    result = ExtractMatFromBitmap(mfcDC, saveBitMap, width, height, ref handle);
            }
            finally
            {
                if (handle.IsAllocated) handle.Free();
                SelectObject(mfcDC, hOld);
                DeleteObject(saveBitMap);
                DeleteDC(mfcDC);
                ReleaseDC(hWnd, hWndDC);
            }
            return result;
        }

        private Mat? ExtractMatFromBitmap(IntPtr mfcDC, IntPtr saveBitMap, int width, int height, ref GCHandle handle)
        {
            BITMAPINFO bmi = new BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER));
            bmi.bmiHeader.biWidth = width; bmi.bmiHeader.biHeight = -height;
            bmi.bmiHeader.biPlanes = 1; bmi.bmiHeader.biBitCount = 32; bmi.bmiHeader.biCompression = 0;

            int need = width * height * 4;
            byte[] pixels = (_pixScratch != null && _pixScratch.Length == need)
                ? _pixScratch : (_pixScratch = new byte[need]);

            int res = GetDIBits(mfcDC, saveBitMap, 0, (uint)height, pixels, ref bmi, 0);

            if (res > 0)
            {
                handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                IntPtr ptr = handle.AddrOfPinnedObject();

                using (var tempMat = Mat.FromPixelData(height, width, MatType.CV_8UC4, ptr, width * 4))
                {
                    var result = new Mat();
                    Cv2.CvtColor(tempMat, result, ColorConversionCodes.BGRA2BGR);
                    return result;
                }
            }
            return null;
        }
    }
}
