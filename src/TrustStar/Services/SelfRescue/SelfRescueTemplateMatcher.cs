using System.IO;
using OpenCvSharp;
using TrustStar.Models.SelfRescue;
using TrustStar.Services.Implementations;
using TrustStar.Services.RealtimeTriggers;

namespace TrustStar.Services.SelfRescue
{
    /// <summary>
    /// 自救模板加载与匹配（BGR 彩色归一化互相关）。
    /// 模板文件位于输出目录 Assets\RealtimeTriggers\SelfRescue\；用内存字节解码，不占用模板文件句柄。
    /// 缓存按模板文件「最后写入时间 + 文件长度」失效，替换磁盘模板后下次使用自动生效。
    /// </summary>
    public sealed class SelfRescueTemplateMatcher : IDisposable
    {
        /// <summary>模板可用性：可用 / 文件不存在 / 文件存在但解码失败或尺寸不合法。</summary>
        public enum TemplateAvailability
        {
            Available,
            Missing,
            Invalid,
        }

        private sealed record CachedTemplate(Mat Mat, long LastWriteUtcTicks, long Length);

        private readonly object _gate = new();
        private readonly Dictionary<SelfRescueTemplateId, CachedTemplate> _templates = new();
        private bool _disposed;

        /// <summary>模板是否可用（存在、可解码且尺寸能放入定义 ROI）。</summary>
        public bool IsAvailable(SelfRescueTemplateId id)
        {
            var def = SelfRescueTemplateCatalog.Find(id);
            if (def == null) return false;
            return GetAvailability(def, out _) == TemplateAvailability.Available;
        }

        /// <summary>
        /// 检查模板是否可用：会实际读取并解码模板、校验尺寸是否能放入定义 ROI；
        /// 可用时顺带写入缓存，后续匹配直接复用。
        /// </summary>
        public TemplateAvailability GetAvailability(SelfRescueTemplateDef def, out string reason)
        {
            reason = string.Empty;
            if (_disposed)
            {
                reason = "模板匹配器已释放";
                return TemplateAvailability.Invalid;
            }

            lock (_gate)
            {
                return EnsureTemplateLocked(def, out _, out reason);
            }
        }

        /// <summary>校验单个模板是否可用，并输出不可用原因。</summary>
        public bool ValidateTemplate(SelfRescueTemplateDef def, out string reason)
            => GetAvailability(def, out reason) == TemplateAvailability.Available;

        /// <summary>预检全部自救模板；任意一个不可用即返回 false，并给出全部不可用项。</summary>
        public bool ValidateAll(out string error)
        {
            var failures = new List<string>();
            foreach (var def in SelfRescueTemplateCatalog.All)
            {
                if (!ValidateTemplate(def, out string reason))
                    failures.Add($"{def.DisplayName} {def.FileName}（{reason}）");
            }

            if (failures.Count == 0)
            {
                error = string.Empty;
                return true;
            }

            error = $"{failures.Count}/{SelfRescueTemplateCatalog.All.Count} 个模板不可用：{string.Join("、", failures)}";
            return false;
        }

        /// <summary>清空模板缓存，下次匹配或预检时重新从磁盘读取模板。</summary>
        public void ReloadTemplates()
        {
            if (_disposed) return;
            lock (_gate)
            {
                foreach (var cached in _templates.Values)
                {
                    try { cached.Mat?.Dispose(); } catch { }
                }
                _templates.Clear();
            }
        }

        /// <summary>
        /// 在模板定义自己的 ROI 内按阈值匹配一帧 1920×1080 标准 BGR 帧；
        /// 未命中返回 null，bestScore 输出 ROI 内最高相似度（用于 debug「没找到」日志）。
        /// </summary>
        public TemplateMatchResult? Match(Mat frameBgr, SelfRescueTemplateDef def, out double bestScore)
        {
            bestScore = 0;
            if (_disposed || frameBgr == null || frameBgr.Empty()) return null;

            int x, y, w, h;
            if (def.IsWholeWindow)
            {
                x = 0;
                y = 0;
                w = frameBgr.Width;
                h = frameBgr.Height;
            }
            else
            {
                x = Math.Clamp(def.Roi.X, 0, frameBgr.Width);
                y = Math.Clamp(def.Roi.Y, 0, frameBgr.Height);
                int right = Math.Clamp(def.Roi.X + def.Roi.Width, 0, frameBgr.Width);
                int bottom = Math.Clamp(def.Roi.Y + def.Roi.Height, 0, frameBgr.Height);
                w = right - x;
                h = bottom - y;
            }
            if (w <= 1 || h <= 1) return null;

            lock (_gate)
            {
                var availability = EnsureTemplateLocked(def, out var template, out _);
                if (availability != TemplateAvailability.Available
                    || template == null
                    || template.Empty()
                    || template.Width > w
                    || template.Height > h)
                {
                    return null;
                }

                using var roiView = new Mat(frameBgr, new Rect(x, y, w, h));
                using var result = new Mat();
                Cv2.MatchTemplate(roiView, template, result, TemplateMatchModes.CCoeffNormed);
                Cv2.MinMaxLoc(result, out _, out double maxVal, out _, out Point maxLoc);
                if (!double.IsNaN(maxVal) && maxVal > 0) bestScore = maxVal;
                if (double.IsNaN(maxVal) || maxVal < def.Threshold) return null;
                var rect = new Rect(x + maxLoc.X, y + maxLoc.Y, template.Width, template.Height);
                return new TemplateMatchResult { Rect = rect, Score = maxVal };
            }
        }

        private TemplateAvailability EnsureTemplateLocked(
            SelfRescueTemplateDef def,
            out Mat? template,
            out string reason)
        {
            template = null;
            reason = string.Empty;

            string path = SelfRescueTemplateCatalog.FullPathOf(def);
            long lastWriteUtcTicks;
            long length;

            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    RemoveCachedLocked(def.Id);
                    reason = $"模板文件不存在：{path}";
                    return TemplateAvailability.Missing;
                }
                lastWriteUtcTicks = info.LastWriteTimeUtc.Ticks;
                length = info.Length;
            }
            catch (Exception ex)
            {
                RemoveCachedLocked(def.Id);
                reason = $"读取模板文件信息失败：{ex.GetBaseException().Message}";
                return TemplateAvailability.Invalid;
            }

            if (_templates.TryGetValue(def.Id, out var cached)
                && cached.LastWriteUtcTicks == lastWriteUtcTicks
                && cached.Length == length
                && cached.Mat != null
                && !cached.Mat.Empty())
            {
                if (!IsTemplateCompatible(def, cached.Mat.Width, cached.Mat.Height, out reason))
                {
                    RemoveCachedLocked(def.Id);
                    return TemplateAvailability.Invalid;
                }
                template = cached.Mat;
                return TemplateAvailability.Available;
            }

            // 文件被替换、删除或上次未缓存：先释放旧模板，再按当前磁盘内容加载
            RemoveCachedLocked(def.Id);
            try
            {
                // ReadAllBytes 读取后立即关闭文件句柄，不占用模板文件
                byte[] bytes = File.ReadAllBytes(path);
                var mat = Cv2.ImDecode(bytes, ImreadModes.Color);
                if (mat == null || mat.Empty())
                {
                    mat?.Dispose();
                    reason = "模板解码失败或图片为空";
                    return TemplateAvailability.Invalid;
                }

                if (!IsTemplateCompatible(def, mat.Width, mat.Height, out string fitReason))
                {
                    mat.Dispose();
                    reason = $"模板尺寸 {mat.Width}×{mat.Height} 不合法：{fitReason}";
                    return TemplateAvailability.Invalid;
                }

                _templates[def.Id] = new CachedTemplate(mat, lastWriteUtcTicks, length);
                template = mat;
                return TemplateAvailability.Available;
            }
            catch (Exception ex)
            {
                reason = $"读取/解码模板异常：{ex.GetBaseException().Message}";
                return TemplateAvailability.Invalid;
            }
        }

        private void RemoveCachedLocked(SelfRescueTemplateId id)
        {
            if (!_templates.TryGetValue(id, out var cached)) return;
            try { cached.Mat?.Dispose(); } catch { }
            _templates.Remove(id);
        }

        private static bool IsTemplateCompatible(
            SelfRescueTemplateDef def,
            int templateWidth,
            int templateHeight,
            out string reason)
        {
            reason = string.Empty;
            if (templateWidth <= 0 || templateHeight <= 0)
            {
                reason = "模板尺寸为 0";
                return false;
            }

            if (def.IsWholeWindow)
            {
                if (templateWidth > RenderContextManager.BaseWidth || templateHeight > RenderContextManager.BaseHeight)
                {
                    reason = $"模板 {templateWidth}×{templateHeight} 大于标准窗口 {RenderContextManager.BaseWidth}×{RenderContextManager.BaseHeight}";
                    return false;
                }
                return true;
            }

            var roi = def.Roi;
            if (roi.X < 0 || roi.Y < 0 || roi.Width <= 1 || roi.Height <= 1
                || roi.X + roi.Width > RenderContextManager.BaseWidth
                || roi.Y + roi.Height > RenderContextManager.BaseHeight)
            {
                reason = $"ROI ({roi.X},{roi.Y},{roi.Width}×{roi.Height}) 非法或超出标准窗口";
                return false;
            }

            if (templateWidth > roi.Width || templateHeight > roi.Height)
            {
                reason = $"模板 {templateWidth}×{templateHeight} 大于 ROI {roi.Width}×{roi.Height}";
                return false;
            }
            return true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_gate)
            {
                foreach (var cached in _templates.Values)
                {
                    try { cached.Mat?.Dispose(); } catch { }
                }
                _templates.Clear();
            }
        }
    }
}