using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using TrustStar.Helpers;
using TrustStar.Models.Ocr;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Automation.Scripting
{
    /// <summary>找图结果（1080P 逻辑坐标）。CX/CY 为中心点，可直接传给 automation.Click。</summary>
    public sealed class VisionMatch
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int W { get; set; }
        public int H { get; set; }
        public int CX { get; set; }
        public int CY { get; set; }
        public override string ToString() => $"({CX},{CY}) {W}x{H}";
    }

    /// <summary>
    /// JS 视觉 API（vision 宿主对象）：截图 / 找图 / 取色 / OCR / 存模板图。
    /// 所有坐标均为 1080P 逻辑坐标，帧经渲染上下文归一化，与 automation.Click 坐标系一致。
    /// </summary>
    public sealed class JsVisionApi
    {
        private readonly AutomationService _auto;
        private readonly IRenderContextManager _render;
        private readonly IOcrService _ocr;

        /// <summary>停止检查（引擎每次执行时设置）：WaitFind 轮询据此提前退出。</summary>
        public Func<bool> StopRequested = () => false;

        private readonly string _tplDir;
        private readonly object _tplLock = new();
        private readonly Dictionary<string, Mat> _tplCache = new();

        public JsVisionApi(AutomationService auto, IRenderContextManager render, IOcrService ocr)
        {
            _auto = auto;
            _render = render;
            _ocr = ocr;
            _tplDir = LocateTemplateDir();
            Directory.CreateDirectory(_tplDir);
        }

        /// <summary>定位模板目录：从输出目录向上查找 UserData\Templates，找不到时在输出目录旁创建。</summary>
        private static string LocateTemplateDir()
        {
            var candidates = new List<string>();
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (int i = 0; dir != null && i < 6; i++, dir = dir.Parent)
                candidates.Add(Path.Combine(dir.FullName, "UserData", "Templates"));
            candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "UserData", "Templates"));

            foreach (var c in candidates)
                if (Directory.Exists(c)) return c;

            var fallback = Path.Combine(AppContext.BaseDirectory, "UserData", "Templates");
            Directory.CreateDirectory(fallback);
            return fallback;
        }

        /// <summary>抓一帧并归一化到 1080P；瞬时失败返回 null，窗口未绑定抛异常。</summary>
        private Mat? TryGrabFrame()
        {
            if (_auto.CurrentHwnd == IntPtr.Zero) throw new InvalidOperationException("游戏窗口未绑定，无法截图");
            return _auto.GetLatestFrame();
        }

        private Mat GrabFrame() =>
            TryGrabFrame() ?? throw new InvalidOperationException("截图失败：请确认截图引擎已启动");

        /// <summary>加载灰度模板（防路径穿越，仅限 UserData\Templates，带缓存）。</summary>
        private Mat LoadTemplate(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("模板名为空");
            var full = Path.GetFullPath(Path.Combine(_tplDir, name));
            var rel = Path.GetRelativePath(_tplDir, full);
            if (rel.StartsWith("..") || Path.IsPathRooted(rel))
                throw new UnauthorizedAccessException($"[安全拦截] 模板路径越界: {name}");
            if (!File.Exists(full))
                throw new FileNotFoundException($"模板不存在: {full}");

            lock (_tplLock)
            {
                if (_tplCache.TryGetValue(rel, out var cached)) return cached;
                using var color = Cv2.ImRead(full, ImreadModes.Color);
                if (color.Empty()) throw new InvalidOperationException($"模板读取失败: {name}");
                var gray = new Mat();
                Cv2.CvtColor(color, gray, ColorConversionCodes.BGR2GRAY);
                _tplCache[rel] = gray;
                return gray;
            }
        }

        /// <summary>清空模板缓存（每次脚本执行前调用，编辑模板后立即生效）。</summary>
        public void ClearCache()
        {
            lock (_tplLock)
            {
                foreach (var m in _tplCache.Values) m.Dispose();
                _tplCache.Clear();
            }
        }

        /// <summary>截当前画面存为 PNG 到 UserData\Templates（用于制作模板），返回相对路径。</summary>
        public string SaveShot(string name = "debug.png")
        {
            var full = Path.Combine(_tplDir, Path.GetFileName(name));
            using var frame = GrabFrame();
            Cv2.ImWrite(full, frame);
            return $"UserData\\Templates\\{Path.GetFileName(name)}";
        }

        /// <summary>模板找图：找到返回 {X,Y,W,H,CX,CY}，没找到返回 null。</summary>
        public VisionMatch? Find(string template, double threshold = 0.8)
        {
            using var frame = GrabFrame();
            var tpl = LoadTemplate(template);
            bool ok = ImageMatcher.MatchMulti(frame, new List<Mat> { tpl },
                new Rect(0, 0, frame.Width, frame.Height), 1.0, threshold, out var rect);
            if (!ok) return null;
            return new VisionMatch
            {
                X = rect.X, Y = rect.Y, W = rect.Width, H = rect.Height,
                CX = rect.X + rect.Width / 2, CY = rect.Y + rect.Height / 2
            };
        }

        /// <summary>等待模板出现（轮询）：找到立即返回位置；超时或被停止返回 null。</summary>
        public VisionMatch? WaitFind(string template, int timeoutMs, int intervalMs = 200, double threshold = 0.8)
        {
            if (intervalMs < 50) intervalMs = 50;
            var tpl = LoadTemplate(template);
            var deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);
            while (Environment.TickCount64 < deadline)
            {
                if (StopRequested()) return null;
                using (var frame = TryGrabFrame())
                {
                    if (frame != null && ImageMatcher.MatchMulti(frame, new List<Mat> { tpl },
                        new Rect(0, 0, frame.Width, frame.Height), 1.0, threshold, out var rect))
                    {
                        return new VisionMatch
                        {
                            X = rect.X, Y = rect.Y, W = rect.Width, H = rect.Height,
                            CX = rect.X + rect.Width / 2, CY = rect.Y + rect.Height / 2
                        };
                    }
                }
                Thread.Sleep(intervalMs);
            }
            return null;
        }

        /// <summary>取像素颜色（1080P 坐标）→ "#RRGGBB"。</summary>
        public string Pixel(int x, int y)
        {
            using var frame = GrabFrame();
            x = Math.Clamp(x, 0, frame.Width - 1);
            y = Math.Clamp(y, 0, frame.Height - 1);
            var bgr = frame.At<Vec3b>(y, x);
            return $"#{bgr.Item2:X2}{bgr.Item1:X2}{bgr.Item0:X2}";
        }

        /// <summary>OCR 整屏 → 识别文本（无文字返回空串）。</summary>
        public string Ocr()
        {
            using var frame = GrabFrame();
            var region = TrustStar.Models.Ocr.OcrRegion.FromXYWH(0, 0, frame.Width, frame.Height);
            return _ocr.RecognizeRegionAsync(frame, region, CancellationToken.None).GetAwaiter().GetResult().Text;
        }

        /// <summary>区域 OCR（1080P 坐标）→ 识别文本。</summary>
        public string OcrRegion(int x, int y, int w, int h)
        {
            using var frame = GrabFrame();
            var roi = new Rect(x, y, w, h).Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (roi.Width <= 0 || roi.Height <= 0) return "";
            var region = TrustStar.Models.Ocr.OcrRegion.FromXYWH(roi.X, roi.Y, roi.Width, roi.Height);
            return _ocr.RecognizeRegionAsync(frame, region, CancellationToken.None).GetAwaiter().GetResult().Text;
        }

        /// <summary>暖色填充占比（0~1）：统计 ROI 内 R−B 大于 warmGap 的像素比例，适用红/橙渐变血条。</summary>
        public double WarmRatio(int x, int y, int w, int h, int warmGap = 40)
        {
            using var frame = GrabFrame();
            var roi = new Rect(x, y, w, h).Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (roi.Width <= 0 || roi.Height <= 0) throw new ArgumentException($"ROI 越界: {x},{y},{w},{h}");

            using var crop = new Mat(frame, roi);
            int rows = crop.Rows, cols = crop.Cols;
            long hit = 0, total = 0;
            for (int row = 0; row < rows; row++)
                for (int col = 0; col < cols; col++)
                {
                    var p = crop.At<Vec3b>(row, col);
                    total++;
                    if (p.Item2 - p.Item0 > warmGap) hit++;
                }
            return total == 0 ? 0 : (double)hit / total;
        }

        /// <summary>指定色填充占比（0~1）：统计 ROI 内与 color 欧氏距离不大于 tolerance 的像素比例，适用纯色血条。</summary>
        public double BarRatio(int x, int y, int w, int h, string color = "#40FF40", int tolerance = 70)
        {
            using var frame = GrabFrame();
            var roi = new Rect(x, y, w, h).Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (roi.Width <= 0 || roi.Height <= 0) throw new ArgumentException($"ROI 越界: {x},{y},{w},{h}");

            var (r, g, b) = ParseHex(color ?? "#40FF40");
            using var crop = new Mat(frame, roi);
            int rows = crop.Rows, cols = crop.Cols;
            long hit = 0, total = 0;
            for (int row = 0; row < rows; row++)
                for (int col = 0; col < cols; col++)
                {
                    var p = crop.At<Vec3b>(row, col);
                    int dr = p.Item2 - r, dg = p.Item1 - g, db = p.Item0 - b;
                    total++;
                    if (dr * dr + dg * dg + db * db <= tolerance * tolerance) hit++;
                }
            return total == 0 ? 0 : (double)hit / total;
        }

        /// <summary>颜色解析 "#RRGGBB" → (r,g,b)。</summary>
        private static (byte r, byte g, byte b) ParseHex(string? color)
        {
            var hex = (color ?? "").TrimStart('#');
            if (hex.Length != 6) throw new ArgumentException("颜色格式应为 #RRGGBB");
            return (Convert.ToByte(hex[..2], 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex[4..], 16));
        }

        /// <summary>区域内找色：从上到下、从左到右扫描，返回第一个接近 color 的像素（W=H=1）；找不到返回 null。</summary>
        public VisionMatch? FindColor(int x, int y, int w, int h, string color, int tolerance = 30)
        {
            using var frame = GrabFrame();
            var roi = new Rect(x, y, w, h).Intersect(new Rect(0, 0, frame.Width, frame.Height));
            if (roi.Width <= 0 || roi.Height <= 0) return null;
            var (r, g, b) = ParseHex(color);
            using var crop = new Mat(frame, roi);
            int rows = crop.Rows, cols = crop.Cols;
            for (int row = 0; row < rows; row++)
                for (int col = 0; col < cols; col++)
                {
                    var p = crop.At<Vec3b>(row, col);
                    int db = p.Item0 - b, dg = p.Item1 - g, dr = p.Item2 - r;
                    if (dr * dr + dg * dg + db * db <= tolerance * tolerance)
                    {
                        int px = roi.X + col, py = roi.Y + row;
                        return new VisionMatch { X = px, Y = py, W = 1, H = 1, CX = px, CY = py };
                    }
                }
            return null;
        }

        /// <summary>比色：(x,y) 处像素是否接近 color（欧氏距离不大于 tolerance）。</summary>
        public bool CompareColor(int x, int y, string color, int tolerance = 30)
        {
            using var frame = GrabFrame();
            x = Math.Clamp(x, 0, frame.Width - 1);
            y = Math.Clamp(y, 0, frame.Height - 1);
            var (r, g, b) = ParseHex(color);
            var p = frame.At<Vec3b>(y, x);
            int db = p.Item0 - b, dg = p.Item1 - g, dr = p.Item2 - r;
            return dr * dr + dg * dg + db * db <= tolerance * tolerance;
        }

        /// <summary>多模板找图结果（带模板名）。</summary>
        public sealed class NamedMatch
        {
            public string Name { get; init; } = "";
            public int X { get; init; }
            public int Y { get; init; }
            public int W { get; init; }
            public int H { get; init; }
            public int CX { get; init; }
            public int CY { get; init; }
        }

        /// <summary>多模板找图：同帧内依次尝试每个模板，返回第一个命中的（带模板名）；全未命中返回 null。</summary>
        public NamedMatch? FindAny(string[] templates, double threshold = 0.8)
        {
            using var frame = GrabFrame();
            foreach (var name in templates)
            {
                var tpl = LoadTemplate(name);
                if (ImageMatcher.MatchMulti(frame, new List<Mat> { tpl },
                        new Rect(0, 0, frame.Width, frame.Height), 1.0, threshold, out var rect))
                    return new NamedMatch
                    {
                        Name = name,
                        X = rect.X, Y = rect.Y, W = rect.Width, H = rect.Height,
                        CX = rect.X + rect.Width / 2, CY = rect.Y + rect.Height / 2
                    };
            }
            return null;
        }
    }
}