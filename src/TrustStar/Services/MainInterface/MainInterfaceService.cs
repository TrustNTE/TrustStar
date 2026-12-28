using OpenCvSharp;
using TrustStar.Models.MainInterface;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using TrustStar.Services.RealtimeTriggers;

namespace TrustStar.Services.MainInterface
{
    /// <summary>
    /// 主界面判断服务：6 个模板命中任意 3 个 → 玩家在主界面。
    /// 只做判断（不点击、不按键），只打 DEBUG 日志（找到了 / 没找到）。
    /// </summary>
    public sealed class MainInterfaceService : IMainInterfaceService, IDisposable
    {
        private const string LogPrefix = "[主界面判断]";

        private readonly ILogService _log;
        private readonly IRenderContextManager _renderCtx;
        private readonly MainInterfaceTemplateMatcher _matcher = new();

        // 日志状态：只在「找到了 / 没找到」状态变化时记一条 DEBUG，避免调用方每帧调用时刷屏
        private readonly object _logGate = new();
        private readonly Dictionary<MainInterfaceTemplateId, bool> _lastTemplateFound = new();
        private bool? _lastMainInterface;
        private bool _disposed;

        public MainInterfaceService(ILogService log, IRenderContextManager renderCtx)
        {
            _log = log;
            _renderCtx = renderCtx;
        }

        public bool IsMainInterface(Mat frame) => Evaluate(frame, shortCircuit: true).IsMainInterface;

        public MainInterfaceJudgeResult Judge(Mat frame) => Evaluate(frame, shortCircuit: false);

        public bool ValidateTemplates(out int usableCount, out string error)
        {
            usableCount = 0;
            if (_disposed)
            {
                error = "主界面判断服务已释放";
                return false;
            }

            var failures = new List<string>();
            foreach (var def in MainInterfaceTemplateCatalog.All)
            {
                if (_matcher.ValidateTemplate(def, out string reason))
                {
                    usableCount++;
                }
                else
                {
                    failures.Add($"{def.DisplayName} {def.FileName}（{reason}）");
                }
            }

            if (usableCount < MainInterfaceJudgeResult.RequiredHitCount)
            {
                error = $"主界面可用模板 {usableCount}/{MainInterfaceTemplateCatalog.All.Count}，至少需要 {MainInterfaceJudgeResult.RequiredHitCount} 个；{string.Join("、", failures)}";
                return false;
            }

            error = failures.Count == 0
                ? string.Empty
                : $"主界面可用模板 {usableCount}/{MainInterfaceTemplateCatalog.All.Count}；不可用：{string.Join("、", failures)}";
            return true;
        }

        private MainInterfaceJudgeResult Evaluate(Mat frame, bool shortCircuit)
        {
            if (_disposed || frame == null || frame.Empty())
            {
                LogOverall(false, 0, 0, Array.Empty<string>(), shortCircuited: false);
                return new MainInterfaceJudgeResult
                {
                    IsMainInterface = false,
                    HitCount = 0,
                    Templates = Array.Empty<MainInterfaceTemplateResult>(),
                    ShortCircuited = false,
                };
            }

            // 非 1920×1080 帧先归一化到标准帧（模板与 ROI 都按 1080P 逻辑坐标定义）
            Mat? normalized = null;
            Mat matchFrame = frame;
            if (frame.Width != RenderContextManager.BaseWidth || frame.Height != RenderContextManager.BaseHeight)
            {
                normalized = _renderCtx.SyncRenderFrame(frame);
                if (normalized == null || normalized.Empty())
                {
                    normalized?.Dispose();
                    LogOverall(false, 0, 0, Array.Empty<string>(), shortCircuited: false);
                    return new MainInterfaceJudgeResult
                    {
                        IsMainInterface = false,
                        HitCount = 0,
                        Templates = Array.Empty<MainInterfaceTemplateResult>(),
                        ShortCircuited = false,
                    };
                }
                matchFrame = normalized;
            }

            try
            {
                var defs = MainInterfaceTemplateCatalog.All;
                var results = new List<MainInterfaceTemplateResult>(defs.Count);
                int hitCount = 0;
                bool shortCircuited = false;

                for (int i = 0; i < defs.Count; i++)
                {
                    // 任意 3 个即成立：
                    // - 已命中 ≥ 3 个 → 必定在主界面，剩余模板不用再看；
                    // - 即使剩余模板全部命中也不足 3 个 → 必定不在主界面，同样不用再看。
                    int remainingIncludingCurrent = defs.Count - i;
                    if (shortCircuit && (hitCount >= MainInterfaceJudgeResult.RequiredHitCount
                                         || hitCount + remainingIncludingCurrent < MainInterfaceJudgeResult.RequiredHitCount))
                    {
                        shortCircuited = true;
                        break;
                    }

                    var def = defs[i];
                    var item = CheckTemplate(matchFrame, def);
                    results.Add(item);
                    if (item.Found) hitCount++;
                }

                bool isMainInterface = hitCount >= MainInterfaceJudgeResult.RequiredHitCount;
                var hitNames = results.Where(r => r.Found).Select(r => r.DisplayName).ToArray();
                LogOverall(isMainInterface, hitCount, results.Count, hitNames, shortCircuited);

                return new MainInterfaceJudgeResult
                {
                    IsMainInterface = isMainInterface,
                    HitCount = hitCount,
                    Templates = results,
                    ShortCircuited = shortCircuited,
                };
            }
            finally
            {
                normalized?.Dispose();
            }
        }

        private MainInterfaceTemplateResult CheckTemplate(Mat frame, MainInterfaceTemplateDef def)
        {
            var availability = _matcher.GetAvailability(def, out string unavailableReason);
            bool available = availability == MainInterfaceTemplateMatcher.TemplateAvailability.Available;
            double bestScore = 0;
            TemplateMatchResult? match = null;
            if (available) match = _matcher.Match(frame, def, out bestScore);

            bool found = match != null;
            int centerX = found ? match!.Center.X : -1;
            int centerY = found ? match!.Center.Y : -1;

            LogTemplate(def, availability, found, bestScore, centerX, centerY, unavailableReason);

            return new MainInterfaceTemplateResult(
                def.Id,
                def.DisplayName,
                def.FileName,
                available,
                found,
                bestScore,
                centerX,
                centerY,
                def.IsWholeWindow);
        }

        /// <summary>DEBUG「找到了 / 没找到 / 模板不可用」：同一模板状态变化时记一条，避免每帧刷屏。</summary>
        private void LogTemplate(
            MainInterfaceTemplateDef def,
            MainInterfaceTemplateMatcher.TemplateAvailability availability,
            bool found,
            double bestScore,
            int centerX,
            int centerY,
            string unavailableReason)
        {
            // DEBUG 总闸关闭时不推进状态，打开开发者模式后的下一次调用能立即打出当前状态
            if (!_log.VerboseEnabled) return;
            lock (_logGate)
            {
                if (_lastTemplateFound.TryGetValue(def.Id, out bool last) && last == found) return;
                _lastTemplateFound[def.Id] = found;
            }

            if (found)
            {
                _log.LogDebug($"{LogPrefix} 找到了：{def.DisplayName} {def.FileName}（相似度 {bestScore:F2}，中心 ({centerX},{centerY})）");
            }
            else if (availability == MainInterfaceTemplateMatcher.TemplateAvailability.Missing)
            {
                _log.LogDebug($"{LogPrefix} 没找到：{def.DisplayName} {def.FileName}（模板不可用：模板文件不存在，应放到 {MainInterfaceTemplateCatalog.FullPathOf(def)}）");
            }
            else if (availability == MainInterfaceTemplateMatcher.TemplateAvailability.Invalid)
            {
                _log.LogDebug($"{LogPrefix} 没找到：{def.DisplayName} {def.FileName}（模板不可用：{unavailableReason}）");
            }
            else
            {
                _log.LogDebug($"{LogPrefix} 没找到：{def.DisplayName} {def.FileName}（最高相似度 {bestScore:F2}）");
            }
        }

        /// <summary>DEBUG 整体结论：整体「在主界面 / 没在主界面」状态变化时记一条。</summary>
        private void LogOverall(bool isMainInterface, int hitCount, int evaluatedCount, IReadOnlyList<string> hitNames, bool shortCircuited)
        {
            if (!_log.VerboseEnabled) return;
            lock (_logGate)
            {
                if (_lastMainInterface.HasValue && _lastMainInterface.Value == isMainInterface) return;
                _lastMainInterface = isMainInterface;
            }

            string hits = hitNames.Count > 0 ? string.Join("、", hitNames) : "无";
            string tail = shortCircuited ? "，已提前判定" : string.Empty;
            if (isMainInterface)
            {
                _log.LogDebug($"{LogPrefix} 找到了主界面：命中 {hitCount}/{evaluatedCount}（需要 {MainInterfaceJudgeResult.RequiredHitCount} 个）[{hits}]{tail}");
            }
            else
            {
                _log.LogDebug($"{LogPrefix} 没找到主界面：命中 {hitCount}/{evaluatedCount}（需要 {MainInterfaceJudgeResult.RequiredHitCount} 个）[{hits}]{tail}");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _matcher.Dispose();
        }
    }
}