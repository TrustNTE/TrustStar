using System.IO;
using OpenCvSharp;

namespace StarTrustDPS.Services.RealtimeTriggers
{
    public enum RealtimeTemplateId
    {
        AutoPass,
        EnterDungeon,
        Cancel,
        TeammateConfirm,
        Revive,
        SingleDuo
    }

    public sealed class TemplateMatchResult
    {
        public Rect Rect { get; init; }
        public double Score { get; init; }
        public Point Center => new(Rect.X + Rect.Width / 2, Rect.Y + Rect.Height / 2);
    }

    /// <summary>实时触发的模板加载与匹配（BGR 彩色归一化互相关），模板缩放结果按尺寸缓存。</summary>
    public sealed class RealtimeTemplateMatcher : IDisposable
    {
        private static readonly IReadOnlyDictionary<RealtimeTemplateId, string> RelativePaths =
            new Dictionary<RealtimeTemplateId, string>
            {
                [RealtimeTemplateId.AutoPass] = Path.Combine("Assets", "RealtimeTriggers", "AutoStory", "but_pass.bmp"),
                [RealtimeTemplateId.EnterDungeon] = Path.Combine("Assets", "RealtimeTriggers", "UnstableSpace", "btu_enterDungeon.png"),
                [RealtimeTemplateId.Cancel] = Path.Combine("Assets", "RealtimeTriggers", "UnstableSpace", "btu_cancel.PNG"),
                [RealtimeTemplateId.TeammateConfirm] = Path.Combine("Assets", "RealtimeTriggers", "UnstableSpace", "btu_teammate_confirm.png"),
                [RealtimeTemplateId.Revive] = Path.Combine("Assets", "RealtimeTriggers", "UnstableSpace", "btu_revive.png"),
                [RealtimeTemplateId.SingleDuo] = Path.Combine("Assets", "RealtimeTriggers", "UnstableSpace", "btu_singleDuo.png")
            };

        private readonly object _gate = new();
        private readonly Dictionary<RealtimeTemplateId, Mat?> _baseTemplates = new();
        private readonly Dictionary<(RealtimeTemplateId Id, int W, int H), Mat> _scaledCache = new();
        private bool _disposed;

        public TemplateMatchResult? Match(Mat frameBgr, RealtimeTemplateId id, Rect roi, double templateScale, double threshold)
        {
            if (_disposed || frameBgr.Empty()) return null;
            int x = Math.Clamp(roi.X, 0, frameBgr.Width);
            int y = Math.Clamp(roi.Y, 0, frameBgr.Height);
            int right = Math.Clamp(roi.X + roi.Width, 0, frameBgr.Width);
            int bottom = Math.Clamp(roi.Y + roi.Height, 0, frameBgr.Height);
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
                if (double.IsNaN(maxVal) || maxVal < threshold) return null;
                var rect = new Rect(x + maxLoc.X, y + maxLoc.Y, template.Width, template.Height);
                return new TemplateMatchResult { Rect = rect, Score = maxVal };
            }
        }

        private Mat? GetScaledTemplate(RealtimeTemplateId id, double scale)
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

        private static Mat? LoadTemplate(RealtimeTemplateId id)
        {
            try
            {
                if (!RelativePaths.TryGetValue(id, out var relative)) return null;
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relative);
                if (!File.Exists(path)) return null;
                byte[] bytes = File.ReadAllBytes(path);
                return Cv2.ImDecode(bytes, ImreadModes.Color);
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