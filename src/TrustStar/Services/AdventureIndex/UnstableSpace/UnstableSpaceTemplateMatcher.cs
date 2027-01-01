using System;
using System.Collections.Generic;
using System.IO;
using OpenCvSharp;
using TrustStar.Services.RealtimeTriggers;

namespace TrustStar.Services.AdventureIndex.UnstableSpace
{
    /// <summary>
    /// 不稳定空间的模板加载与匹配（BGR 彩色归一化互相关，模板按尺寸缓存，ROI/阈值取模板清单）。
    /// 模板文件位于输出目录下 Assets\RealtimeTriggers\UnstableSpace\，读取用 ReadAllBytes 立即关句柄。
    /// </summary>
    public sealed class UnstableSpaceTemplateMatcher : IDisposable
    {
        private readonly object _gate = new();
        private readonly Dictionary<UnstableSpaceTemplateId, Mat?> _baseTemplates = new();
        private bool _disposed;

        /// <summary>用模板自身 ROI / 阈值匹配整帧标准 BGR 帧；未命中返回 null。</summary>
        public TemplateMatchResult? Match(Mat frameBgr, UnstableSpaceTemplateId id)
        {
            var def = UnstableSpaceTemplateCatalog.Find(id);
            if (def == null) return null;
            return MatchInRect(frameBgr, id, def.Roi, def.Threshold, out _);
        }

        /// <summary>在指定 ROI 内按给定阈值匹配（商店限购检测等需要按列裁剪 ROI 的场景）。</summary>
        public TemplateMatchResult? MatchInRect(Mat frameBgr, UnstableSpaceTemplateId id, Rect roi, double threshold, out double bestScore)
        {
            bestScore = 0;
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
                Mat? template = GetTemplate(id);
                if (template == null || template.Empty() || template.Width > w || template.Height > h) return null;

                using var roiView = new Mat(frameBgr, new Rect(x, y, w, h));
                using var result = new Mat();
                Cv2.MatchTemplate(roiView, template, result, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(result, out _, out double maxVal, out _, out Point maxLoc);
                if (!double.IsNaN(maxVal) && maxVal > 0) bestScore = maxVal;
                if (double.IsNaN(maxVal) || maxVal < threshold) return null;
                return new TemplateMatchResult
                {
                    Rect = new Rect(x + maxLoc.X, y + maxLoc.Y, template.Width, template.Height),
                    Score = maxVal
                };
            }
        }

        private Mat? GetTemplate(UnstableSpaceTemplateId id)
        {
            if (_baseTemplates.TryGetValue(id, out var cached)) return cached;
            var loaded = LoadTemplate(id);
            _baseTemplates[id] = loaded;
            return loaded;
        }

        private static Mat? LoadTemplate(UnstableSpaceTemplateId id)
        {
            try
            {
                string? relative = UnstableSpaceTemplateCatalog.RelativePathOf(id);
                if (string.IsNullOrEmpty(relative)) return null;
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relative);
                if (!File.Exists(path)) return null;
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
            }
        }
    }
}
