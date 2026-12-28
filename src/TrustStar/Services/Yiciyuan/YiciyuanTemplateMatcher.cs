using System.IO;
using OpenCvSharp;
using TrustStar.Services.RealtimeTriggers;

namespace TrustStar.Services.Yiciyuan
{
    /// <summary>
    /// 异次元惩戒的模板加载与匹配（BGR 彩色归一化互相关，模板缩放结果按尺寸缓存）。
    /// 模板文件位于输出目录下 Assets\RealtimeTriggers\Yiciyuan\。
    /// </summary>
    public sealed class YiciyuanTemplateMatcher : IDisposable
    {
        private readonly object _gate = new();
        private readonly Dictionary<YiciyuanTemplateId, Mat?> _baseTemplates = new();
        private readonly Dictionary<(YiciyuanTemplateId Id, int W, int H), Mat> _scaledCache = new();
        private bool _disposed;

        /// <summary>模板文件是否已就绪（模板清单里登记且文件存在）。</summary>
        public bool IsAvailable(YiciyuanTemplateId id)
        {
            string? relative = YiciyuanTemplateCatalog.RelativePathOf(id);
            if (string.IsNullOrEmpty(relative)) return false;
            return File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relative));
        }

        /// <summary>
        /// 用模板自身的 ROI（未配置时整帧）与阈值匹配一帧标准 BGR 帧；未命中返回 null。
        /// </summary>
        public TemplateMatchResult? Match(Mat frameBgr, YiciyuanTemplateId id)
            => Match(frameBgr, id, out _);

        /// <summary>
        /// 用模板自身的 ROI / 阈值匹配，并输出 ROI 内最高相似度（未命中时用于 debug 日志「未找到 最高 x.xx」）。
        /// </summary>
        public TemplateMatchResult? Match(Mat frameBgr, YiciyuanTemplateId id, out double bestScore)
        {
            bestScore = 0;
            var def = YiciyuanTemplateCatalog.Find(id);
            if (def == null) return null;
            return MatchCore(frameBgr, id, def.Roi, 1.0, def.Threshold, out bestScore);
        }

        /// <summary>按指定 ROI / 缩放 / 阈值匹配（与 RealtimeTemplateMatcher.Match 同语义）。</summary>
        public TemplateMatchResult? Match(Mat frameBgr, YiciyuanTemplateId id, Rect roi, double templateScale, double threshold)
            => MatchCore(frameBgr, id, roi, templateScale, threshold, out _);

        private TemplateMatchResult? MatchCore(Mat frameBgr, YiciyuanTemplateId id, Rect roi, double templateScale, double threshold, out double bestScore)
        {
            bestScore = 0;
            if (_disposed || frameBgr.Empty()) return null;

            int x = Math.Clamp(roi.X, 0, frameBgr.Width);
            int y = Math.Clamp(roi.Y, 0, frameBgr.Height);
            int right = Math.Clamp(roi.X + roi.Width, 0, frameBgr.Width);
            int bottom = Math.Clamp(roi.Y + roi.Height, 0, frameBgr.Height);
            // ROI 未配置（宽高为 0）时整帧搜索
            if (roi.Width <= 0 || roi.Height <= 0)
            {
                x = 0;
                y = 0;
                right = frameBgr.Width;
                bottom = frameBgr.Height;
            }
            int w = right - x;
            int h = bottom - y;
            if (w <= 1 || h <= 1) return null;

            lock (_gate)
            {
                var template = GetScaledTemplate(id, templateScale);
                if (template == null || template.Empty() || template.Width > w || template.Height > h) return null;

                using var roiView = new Mat(frameBgr, new Rect(x, y, w, h));
                using var result = new Mat();
                Cv2.MatchTemplate(roiView, template, result, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(result, out _, out double maxVal, out _, out Point maxLoc);
                if (!double.IsNaN(maxVal) && maxVal > 0) bestScore = maxVal;
                if (double.IsNaN(maxVal) || maxVal < threshold) return null;
                var rect = new Rect(x + maxLoc.X, y + maxLoc.Y, template.Width, template.Height);
                return new TemplateMatchResult { Rect = rect, Score = maxVal };
            }
        }

        private Mat? GetScaledTemplate(YiciyuanTemplateId id, double scale)
        {
            if (!_baseTemplates.TryGetValue(id, out var baseTemplate))
            {
                baseTemplate = LoadTemplate(id);
                _baseTemplates[id] = baseTemplate;
            }
            if (baseTemplate == null || baseTemplate.Empty()) return null;

            double safeScale = Math.Clamp(scale, 0.2, 3.0);
            int width = Math.Max(1, (int)Math.Round(baseTemplate.Width * safeScale));
            int height = Math.Max(1, (int)Math.Round(baseTemplate.Height * safeScale));
            if (Math.Abs(safeScale - 1.0) < 0.001 && width == baseTemplate.Width && height == baseTemplate.Height)
                return baseTemplate;

            var key = (id, width, height);
            if (_scaledCache.TryGetValue(key, out var cached)) return cached;

            var resized = new Mat();
            var interpolation = safeScale < 1.0 ? InterpolationFlags.Area : InterpolationFlags.Cubic;
            Cv2.Resize(baseTemplate, resized, new Size(width, height), 0, 0, interpolation);
            _scaledCache[key] = resized;
            return resized;
        }

        private static Mat? LoadTemplate(YiciyuanTemplateId id)
        {
            try
            {
                string? relative = YiciyuanTemplateCatalog.RelativePathOf(id);
                if (string.IsNullOrEmpty(relative)) return null;
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relative);
                if (!File.Exists(path)) return null;
                // ReadAllBytes 读取后立即关闭文件句柄，不占用模板文件
                byte[] bytes = File.ReadAllBytes(path);
                var mat = Cv2.ImDecode(bytes, ImreadModes.Color);
                if (mat == null || mat.Empty())
                {
                    mat?.Dispose();
                    return null;
                }
                return mat;
            }
            catch
            {
                return null;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_gate)
            {
                foreach (var t in _baseTemplates.Values)
                {
                    try { t?.Dispose(); } catch { }
                }
                _baseTemplates.Clear();
                foreach (var t in _scaledCache.Values)
                {
                    try { t.Dispose(); } catch { }
                }
                _scaledCache.Clear();
            }
        }
    }
}