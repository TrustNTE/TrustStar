using System.Diagnostics;
using TrustStar.Models.ModuleOptimizer;
using TrustStar.Services.Interfaces;
using TrustStar.Services.ModuleOptimizer;

namespace TrustStar.Services.Implementations
{
    public sealed class ModuleOptimizerService : IModuleOptimizerService
    {
        private const int BeamWidth = 5096;
        private const int BeamExpandPerState = 0;
        private const int BeamMaxWorkers = 3;
        private const int MaxSolutions = 100;
        private const int EnumerationNum = 500;
        private const int CpuEnumerationLimit = 800;
        private const int CudaEnumerationLimit = 1000;
        private const int MaxNativeModules = 4095;

        private readonly IModuleOptimizerNative _native;
        private readonly ILogService _log;

        private sealed class CandidateSolution
        {
            public required IReadOnlyList<GameModule> Modules { get; init; }
            public int Score { get; set; }
            public required Dictionary<string, int> AttrBreakdown { get; init; }
        }

        public ModuleOptimizerService(IModuleOptimizerNative native, ILogService log)
        {
            _native = native;
            _log = log;
        }

        public bool IsCudaAvailable => _native.IsCudaAvailable;

        public bool IsOpenClAvailable => _native.IsOpenClAvailable;

        public Task<ModuleOptimizationResult> OptimizeAsync(
            IReadOnlyList<GameModule> modules,
            ModuleOptimizationRequest request,
            CancellationToken cancellationToken = default)
        {
            return Task.Run(() => OptimizeCore(modules, request, cancellationToken), cancellationToken);
        }

        private ModuleOptimizationResult OptimizeCore(
            IReadOnlyList<GameModule> modules,
            ModuleOptimizationRequest request,
            CancellationToken cancellationToken)
        {
            if (modules == null) throw new ArgumentNullException(nameof(modules));
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (request.CombinationSize is not (4 or 5 or 6))
            {
                throw new ArgumentOutOfRangeException(nameof(request), "组合数量只支持 4、5 或 6");
            }

            var stopwatch = Stopwatch.StartNew();
            cancellationToken.ThrowIfCancellationRequested();

            var topN = Math.Clamp(request.TopN, 1, 100);
            var combinationSize = request.CombinationSize;
            var targetAttributes = NormalizeAttributes(request.TargetAttributes);
            var excludeAttributes = NormalizeAttributes(request.ExcludeAttributes);
            var minAttrRequirements = NormalizeMinAttrRequirements(request.MinAttrSumRequirements);
            var targetSet = targetAttributes.ToHashSet(StringComparer.Ordinal);

            var afterAttributeFilter = FilterByAttributes(modules, targetSet, request.MatchCount);
            var filteredModules = FilterByCategory(afterAttributeFilter, request.Category);
            _log.LogDebug(
                $"[模组计算] 开始计算：分类={ModuleCatalog.GetCategoryName(request.Category)}，组合={combinationSize}，" +
                $"库存={modules.Count}，属性筛选后={afterAttributeFilter.Count}，分类筛选后={filteredModules.Count}，" +
                $"枚举模式={(request.EnumerationMode ? "是" : "否")}");

            if (filteredModules.Count < combinationSize)
            {
                stopwatch.Stop();
                return BuildResult(
                    Array.Empty<CandidateSolution>(),
                    modules.Count,
                    filteredModules.Count,
                    filteredModules.Count,
                    "无可用策略",
                    $"{ModuleCatalog.GetCategoryName(request.Category)}类型模组数量不足 {combinationSize} 个，无法形成完整搭配",
                    stopwatch.Elapsed);
            }

            var cudaAvailable = _native.IsCudaAvailable;
            var openClAvailable = _native.IsOpenClAvailable;
            var cpuCount = Math.Max(1, Environment.ProcessorCount);
            var targetIds = ResolveAttrIds(targetAttributes);
            var excludeIds = ResolveAttrIds(excludeAttributes);
            var minAttrIds = ResolveMinAttrIds(minAttrRequirements);

            var beamSolutions = new List<CandidateSolution>();
            var enumSolutions = new List<CandidateSolution>();
            var candidateCount = filteredModules.Count;
            string strategy;
            var enumerationMode = request.EnumerationMode;
            if (enumerationMode && combinationSize >= 5)
            {
                _log.LogWarning($"[模组计算] {combinationSize} 模组模式不支持纯枚举计算，已自动切换为常规优化");
                enumerationMode = false;
            }

            if (enumerationMode)
            {
                var enumList = filteredModules;
                var enumLimit = cudaAvailable ? CudaEnumerationLimit : CpuEnumerationLimit;
                if (enumList.Count > enumLimit)
                {
                    enumList = PrefilterByTotalValue(enumList, enumLimit, targetSet);
                }
                candidateCount = enumList.Count;
                enumSolutions.AddRange(ConvertSolutions(
                    enumList,
                    _native.Enumerate(
                        enumList,
                        targetIds,
                        excludeIds,
                        minAttrIds,
                        MaxSolutions,
                        cpuCount,
                        combinationSize)));
                strategy = $"枚举（{(cudaAvailable ? "CUDA" : "CPU")}，{enumList.Count} 个模组）";
            }
            else
            {
                var (topModules, candidateModules) = PrefilterModules(filteredModules, targetSet);
                candidateCount = candidateModules.Count;

                if (combinationSize == 6)
                {
                    strategy = "Beam Search（6 模组，CPU）";
                    beamSolutions.AddRange(ConvertSolutions(
                        candidateModules,
                        _native.BeamSearch(
                            candidateModules,
                            targetIds,
                            excludeIds,
                            minAttrIds,
                            MaxSolutions,
                            BeamWidth,
                            BeamExpandPerState,
                            combinationSize,
                            Math.Min(BeamMaxWorkers, cpuCount))));
                }
                else if (combinationSize == 5)
                {
                    if (cudaAvailable)
                    {
                        strategy = $"并行（CUDA 枚举 + Beam Search）";
                        var results = RunParallel(
                            () => ConvertSolutions(
                                topModules,
                                _native.Enumerate(
                                    topModules,
                                    targetIds,
                                    excludeIds,
                                    minAttrIds,
                                    MaxSolutions,
                                    cpuCount,
                                    combinationSize)),
                            () => ConvertSolutions(
                                candidateModules,
                                _native.BeamSearch(
                                    candidateModules,
                                    targetIds,
                                    excludeIds,
                                    minAttrIds,
                                    MaxSolutions,
                                    BeamWidth,
                                    BeamExpandPerState,
                                    combinationSize,
                                    Math.Min(BeamMaxWorkers, cpuCount))),
                            cancellationToken);
                        enumSolutions.AddRange(results.Item1);
                        beamSolutions.AddRange(results.Item2);
                    }
                    else
                    {
                        strategy = "Beam Search（5 模组，CPU）";
                        beamSolutions.AddRange(ConvertSolutions(
                            candidateModules,
                            _native.BeamSearch(
                                candidateModules,
                                targetIds,
                                excludeIds,
                                minAttrIds,
                                MaxSolutions,
                                BeamWidth,
                                BeamExpandPerState,
                                combinationSize,
                                Math.Min(BeamMaxWorkers, cpuCount))));
                    }
                }
                else if (candidateModules.Count > EnumerationNum)
                {
                    strategy = $"并行（CPU 枚举 + Beam Search）";
                    var results = RunParallel(
                        () => ConvertSolutions(
                            topModules,
                            _native.Enumerate(
                                topModules,
                                targetIds,
                                excludeIds,
                                minAttrIds,
                                MaxSolutions,
                                cpuCount,
                                combinationSize)),
                        () => ConvertSolutions(
                            candidateModules,
                            _native.BeamSearch(
                                candidateModules,
                                targetIds,
                                excludeIds,
                                minAttrIds,
                                MaxSolutions,
                                BeamWidth,
                                BeamExpandPerState,
                                combinationSize,
                                Math.Min(BeamMaxWorkers, cpuCount))),
                        cancellationToken);
                    enumSolutions.AddRange(results.Item1);
                    beamSolutions.AddRange(results.Item2);
                }
                else
                {
                    strategy = $"枚举（CPU，{topModules.Count} 个模组）";
                    enumSolutions.AddRange(ConvertSolutions(
                        topModules,
                        _native.Enumerate(
                            topModules,
                            targetIds,
                            excludeIds,
                            minAttrIds,
                            MaxSolutions,
                            cpuCount,
                            combinationSize)));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var merged = beamSolutions.Concat(enumSolutions).ToList();
            var deduplicated = Deduplicate(merged);
            var filteredByMinAttr = FilterByMinAttr(deduplicated, minAttrRequirements);
            var sorted = filteredByMinAttr.OrderByDescending(solution => solution.Score).ToList();
            var topSolutions = sorted.Take(topN).ToList();

            if (targetAttributes.Count > 0 || minAttrRequirements.Count > 0)
            {
                foreach (var solution in topSolutions)
                {
                    solution.Score = ModuleCatalog.ComputeScore(solution.AttrBreakdown);
                }
            }

            stopwatch.Stop();
            var message = topSolutions.Count == 0
                ? "未找到符合条件的模组搭配"
                : $"计算完成，共 {topSolutions.Count} 组搭配，最高评分 {topSolutions[0].Score}";
            _log.LogDebug(
                $"[模组计算] 计算完成：策略={strategy}，候选模组={candidateCount}，耗时={stopwatch.Elapsed.TotalSeconds:F2}s，" +
                $"返回={topSolutions.Count}，{message}");
            return BuildResult(
                topSolutions,
                modules.Count,
                filteredModules.Count,
                candidateCount,
                strategy,
                message,
                stopwatch.Elapsed,
                cudaAvailable,
                openClAvailable);
        }

        private static List<string> NormalizeAttributes(IReadOnlyList<string>? attributes)
        {
            if (attributes == null || attributes.Count == 0) return new List<string>();
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var attribute in attributes)
            {
                var normalized = ModuleCatalog.NormalizeAttributeName(attribute);
                if (!string.IsNullOrEmpty(normalized) && seen.Add(normalized))
                {
                    result.Add(normalized);
                }
            }
            return result;
        }

        private static Dictionary<string, int> NormalizeMinAttrRequirements(
            IReadOnlyDictionary<string, int>? requirements)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            if (requirements == null) return result;
            foreach (var (name, value) in requirements)
            {
                var normalized = ModuleCatalog.NormalizeAttributeName(name);
                if (!string.IsNullOrEmpty(normalized) && value > 0)
                {
                    result[normalized] = value;
                }
            }
            return result;
        }

        private static IReadOnlyList<GameModule> FilterByAttributes(
            IReadOnlyList<GameModule> modules,
            IReadOnlySet<string> targetAttributes,
            int matchCount)
        {
            if (targetAttributes.Count == 0)
            {
                return modules;
            }

            var requiredCount = Math.Max(0, matchCount);
            var filtered = new List<GameModule>(modules.Count);
            foreach (var module in modules)
            {
                var matched = 0;
                foreach (var part in module.Parts)
                {
                    var partName = ModuleCatalog.NormalizeAttributeName(part.Name);
                    if (targetAttributes.Contains(partName))
                    {
                        matched++;
                    }
                }
                if (matched >= requiredCount)
                {
                    filtered.Add(module);
                }
            }
            return filtered;
        }

        private static IReadOnlyList<GameModule> FilterByCategory(
            IReadOnlyList<GameModule> modules,
            ModuleCategory category)
        {
            if (category == ModuleCategory.All)
            {
                return modules;
            }
            return modules
                .Where(module => ModuleCatalog.GetModuleCategory(module.ConfigId) == category)
                .ToList();
        }

        private static List<GameModule> PrefilterByTotalValue(
            IReadOnlyList<GameModule> modules,
            int takeCount,
            IReadOnlySet<string> targetAttributes)
        {
            return modules
                .Select((module, index) => (module, index, score: TotalValueForTarget(module, targetAttributes)))
                .OrderByDescending(item => item.score)
                .ThenBy(item => item.index)
                .Take(takeCount)
                .Select(item => item.module)
                .ToList();
        }

        private static int TotalValueForTarget(GameModule module, IReadOnlySet<string> targetAttributes)
        {
            var total = 0;
            foreach (var part in module.Parts)
            {
                if (targetAttributes.Count == 0 ||
                    targetAttributes.Contains(ModuleCatalog.NormalizeAttributeName(part.Name)))
                {
                    total += part.Value;
                }
            }
            return total;
        }

        private static (List<GameModule> TopModules, List<GameModule> CandidateModules) PrefilterModules(
            IReadOnlyList<GameModule> modules,
            IReadOnlySet<string> targetAttributes)
        {
            var topModules = PrefilterByTotalValue(modules, EnumerationNum, targetAttributes);

            var attrModules = new Dictionary<string, List<(GameModule Module, int Value)>>(StringComparer.Ordinal);
            foreach (var module in modules)
            {
                foreach (var part in module.Parts)
                {
                    var attrName = ModuleCatalog.NormalizeAttributeName(part.Name);
                    if (string.IsNullOrEmpty(attrName)) continue;
                    if (targetAttributes.Count > 0 && !targetAttributes.Contains(attrName)) continue;
                    if (!attrModules.TryGetValue(attrName, out var list))
                    {
                        list = new List<(GameModule, int)>();
                        attrModules[attrName] = list;
                    }
                    list.Add((module, part.Value));
                }
            }

            var singleAttrNum = attrModules.Count <= 5 ? 120 : 60;
            var candidateModules = new List<GameModule>(topModules);
            foreach (var list in attrModules.Values)
            {
                candidateModules.AddRange(list
                    .Select((item, index) => (item.Module, item.Value, index))
                    .OrderByDescending(item => item.Value)
                    .ThenBy(item => item.index)
                    .Take(singleAttrNum)
                    .Select(item => item.Module));
            }

            var seenUuids = new HashSet<long>();
            var uniqueCandidates = new List<GameModule>(candidateModules.Count);
            foreach (var module in candidateModules)
            {
                if (seenUuids.Add(module.Uuid))
                {
                    uniqueCandidates.Add(module);
                }
            }
            if (uniqueCandidates.Count > MaxNativeModules)
            {
                uniqueCandidates = uniqueCandidates.Take(MaxNativeModules).ToList();
            }
            return (topModules, uniqueCandidates);
        }

        private static HashSet<int> ResolveAttrIds(IEnumerable<string> attributeNames)
        {
            var ids = new HashSet<int>();
            foreach (var name in attributeNames)
            {
                if (ModuleCatalog.TryGetAttrId(name, out var id))
                {
                    ids.Add(id);
                }
            }
            return ids;
        }

        private static Dictionary<int, int> ResolveMinAttrIds(IReadOnlyDictionary<string, int> requirements)
        {
            var ids = new Dictionary<int, int>();
            foreach (var (name, value) in requirements)
            {
                if (value > 0 && ModuleCatalog.TryGetAttrId(name, out var id))
                {
                    ids[id] = value;
                }
            }
            return ids;
        }

        private static (T1, T2) RunParallel<T1, T2>(
            Func<T1> first,
            Func<T2> second,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var task1 = Task.Run(first, cancellationToken);
            var task2 = Task.Run(second, cancellationToken);
            Task.WhenAll(task1, task2).GetAwaiter().GetResult();
            cancellationToken.ThrowIfCancellationRequested();
            return (task1.Result, task2.Result);
        }

        private static List<CandidateSolution> ConvertSolutions(
            IReadOnlyList<GameModule> inputModules,
            IReadOnlyList<NativeModuleSolution> nativeSolutions)
        {
            var result = new List<CandidateSolution>(nativeSolutions.Count);
            foreach (var nativeSolution in nativeSolutions)
            {
                if (nativeSolution.ModuleIndices.Count != 0 &&
                    nativeSolution.ModuleIndices.Any(index => index < 0 || index >= inputModules.Count))
                {
                    continue;
                }
                var modules = nativeSolution.ModuleIndices.Select(index => inputModules[index]).ToList();
                var breakdown = ModuleCatalog.BuildAttrBreakdown(modules)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                result.Add(new CandidateSolution
                {
                    Modules = modules,
                    Score = nativeSolution.Score,
                    AttrBreakdown = breakdown
                });
            }
            return result;
        }

        private static List<CandidateSolution> Deduplicate(IReadOnlyList<CandidateSolution> solutions)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<CandidateSolution>(solutions.Count);
            foreach (var solution in solutions)
            {
                var key = string.Join(",", solution.Modules.Select(module => module.Uuid).OrderBy(uuid => uuid));
                if (seen.Add(key))
                {
                    result.Add(solution);
                }
            }
            return result;
        }

        private static List<CandidateSolution> FilterByMinAttr(
            IReadOnlyList<CandidateSolution> solutions,
            IReadOnlyDictionary<string, int> requirements)
        {
            if (requirements.Count == 0)
            {
                return solutions.ToList();
            }
            return solutions
                .Where(solution => requirements.All(requirement =>
                    solution.AttrBreakdown.TryGetValue(requirement.Key, out var value) &&
                    value >= requirement.Value))
                .ToList();
        }

        private ModuleOptimizationResult BuildResult(
            IReadOnlyList<CandidateSolution> solutions,
            int totalModules,
            int filteredModules,
            int candidateModules,
            string strategy,
            string message,
            TimeSpan elapsed,
            bool? cudaAvailable = null,
            bool? openClAvailable = null)
        {
            var uiSolutions = new List<ModuleOptimizationSolution>(solutions.Count);
            for (var i = 0; i < solutions.Count; i++)
            {
                var solution = solutions[i];
                uiSolutions.Add(new ModuleOptimizationSolution
                {
                    Rank = i + 1,
                    Score = solution.Score,
                    Modules = solution.Modules,
                    AttrBreakdown = solution.AttrBreakdown
                });
            }

            return new ModuleOptimizationResult
            {
                Solutions = uiSolutions,
                TotalModules = totalModules,
                FilteredModules = filteredModules,
                CandidateModules = candidateModules,
                Strategy = strategy,
                Message = message,
                Elapsed = elapsed,
                CudaAvailable = cudaAvailable ?? false,
                OpenClAvailable = openClAvailable ?? false
            };
        }
    }
}