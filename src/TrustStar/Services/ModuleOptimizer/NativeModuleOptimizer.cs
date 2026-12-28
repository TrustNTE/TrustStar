using System.Runtime.InteropServices;
using System.Text;
using TrustStar.Models.ModuleOptimizer;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.ModuleOptimizer
{
    public sealed class NativeModuleOptimizer : IModuleOptimizerNative
    {
        private const int MaxSolutionsLimit = 1000;
        private readonly ILogService _log;
        private readonly Lazy<bool> _cudaAvailable;
        private readonly Lazy<bool> _openClAvailable;

        public NativeModuleOptimizer(ILogService log)
        {
            _log = log;
            _cudaAvailable = new Lazy<bool>(() => QueryAvailability(ModuleOptimizerNativeMethods.mo_test_cuda, "CUDA"));
            _openClAvailable = new Lazy<bool>(() => QueryAvailability(ModuleOptimizerNativeMethods.mo_test_opencl, "OpenCL"));
        }

        public bool IsCudaAvailable => _cudaAvailable.Value;

        public bool IsOpenClAvailable => _openClAvailable.Value;

        public IReadOnlyList<NativeModuleSolution> Enumerate(
            IReadOnlyList<GameModule> modules,
            IReadOnlySet<int> targetAttributes,
            IReadOnlySet<int> excludeAttributes,
            IReadOnlyDictionary<int, int> minAttrRequirements,
            int maxSolutions,
            int maxWorkers,
            int combinationSize)
        {
            return Invoke(
                isBeamSearch: false,
                modules,
                targetAttributes,
                excludeAttributes,
                minAttrRequirements,
                maxSolutions,
                beamWidth: 0,
                expandPerState: 0,
                combinationSize,
                maxWorkers);
        }

        public IReadOnlyList<NativeModuleSolution> BeamSearch(
            IReadOnlyList<GameModule> modules,
            IReadOnlySet<int> targetAttributes,
            IReadOnlySet<int> excludeAttributes,
            IReadOnlyDictionary<int, int> minAttrRequirements,
            int maxSolutions,
            int beamWidth,
            int expandPerState,
            int combinationSize,
            int maxWorkers)
        {
            return Invoke(
                isBeamSearch: true,
                modules,
                targetAttributes,
                excludeAttributes,
                minAttrRequirements,
                maxSolutions,
                beamWidth,
                expandPerState,
                combinationSize,
                maxWorkers);
        }

        private bool QueryAvailability(Func<int> query, string name)
        {
            try
            {
                var available = query() != 0;
                _log.LogDebug($"[模组计算] {name} 加速{(available ? "可用" : "不可用，使用 CPU")}");
                return available;
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                _log.LogWarning($"[模组计算] 原生库不可用（{name} 检测失败）：{ex.Message}");
                return false;
            }
        }

        private unsafe IReadOnlyList<NativeModuleSolution> Invoke(
            bool isBeamSearch,
            IReadOnlyList<GameModule> modules,
            IReadOnlySet<int> targetAttributes,
            IReadOnlySet<int> excludeAttributes,
            IReadOnlyDictionary<int, int> minAttrRequirements,
            int maxSolutions,
            int beamWidth,
            int expandPerState,
            int combinationSize,
            int maxWorkers)
        {
            if (modules == null || modules.Count == 0 || modules.Count < combinationSize)
            {
                return Array.Empty<NativeModuleSolution>();
            }
            if (combinationSize is < 1 or > 6)
            {
                throw new ArgumentOutOfRangeException(nameof(combinationSize), "模组组合数量只支持 1~6");
            }
            if (modules.Count > 4095)
            {
                throw new ArgumentOutOfRangeException(nameof(modules), "参与原生计算的模组数量不能超过 4095 个");
            }

            var cappedMaxSolutions = Math.Clamp(maxSolutions, 1, MaxSolutionsLimit);
            var cappedWorkers = Math.Clamp(maxWorkers, 1, 64);
            var nativeModules = new ModuleOptimizerNativeMethods.MoModuleInput[modules.Count];
            var totalParts = modules.Sum(module => module.Parts.Count);
            var nativeParts = new ModuleOptimizerNativeMethods.MoPartInput[totalParts];
            var partOffsets = new int[modules.Count];
            var partNameOffsets = new int[totalParts];
            var nameBuffer = new List<byte>();
            var partCursor = 0;

            for (var i = 0; i < modules.Count; i++)
            {
                var module = modules[i];
                partOffsets[i] = partCursor;
                foreach (var part in module.Parts)
                {
                    partNameOffsets[partCursor] = nameBuffer.Count;
                    var nameBytes = Encoding.UTF8.GetBytes(part.Name ?? string.Empty);
                    nameBuffer.AddRange(nameBytes);
                    nameBuffer.Add(0);
                    nativeParts[partCursor] = new ModuleOptimizerNativeMethods.MoPartInput
                    {
                        Id = part.Id,
                        Value = part.Value,
                        Name = IntPtr.Zero
                    };
                    partCursor++;
                }
                nativeModules[i] = new ModuleOptimizerNativeMethods.MoModuleInput
                {
                    ConfigId = module.ConfigId,
                    Uuid = module.Uuid,
                    Quality = module.Quality,
                    Parts = IntPtr.Zero,
                    PartCount = module.Parts.Count
                };
            }

            var targetIds = targetAttributes.OrderBy(id => id).ToArray();
            var excludeIds = excludeAttributes.OrderBy(id => id).ToArray();
            var minIds = minAttrRequirements.Keys.OrderBy(id => id).ToArray();
            var minValues = minIds.Select(id => minAttrRequirements[id]).ToArray();
            var nameBytesArray = nameBuffer.ToArray();

            try
            {
                fixed (ModuleOptimizerNativeMethods.MoPartInput* partsPtr = nativeParts)
                fixed (byte* namePtr = nameBytesArray)
                {
                    for (var i = 0; i < nativeParts.Length; i++)
                    {
                        nativeParts[i].Name = namePtr == null
                            ? IntPtr.Zero
                            : new IntPtr(namePtr + partNameOffsets[i]);
                    }
                    for (var i = 0; i < nativeModules.Length; i++)
                    {
                        nativeModules[i].Parts = nativeParts.Length == 0
                            ? IntPtr.Zero
                            : new IntPtr(partsPtr + partOffsets[i]);
                    }

                    IntPtr resultPtr = isBeamSearch
                        ? ModuleOptimizerNativeMethods.mo_optimize_beam_search(
                            nativeModules,
                            nativeModules.Length,
                            targetIds,
                            targetIds.Length,
                            excludeIds,
                            excludeIds.Length,
                            minIds,
                            minValues,
                            minIds.Length,
                            cappedMaxSolutions,
                            Math.Clamp(beamWidth, 1, 100000),
                            Math.Clamp(expandPerState, 0, 1000),
                            combinationSize,
                            cappedWorkers)
                        : ModuleOptimizerNativeMethods.mo_optimize_enumeration(
                            nativeModules,
                            nativeModules.Length,
                            targetIds,
                            targetIds.Length,
                            excludeIds,
                            excludeIds.Length,
                            minIds,
                            minValues,
                            minIds.Length,
                            cappedMaxSolutions,
                            cappedWorkers,
                            combinationSize);

                    return CopyAndFreeResult(resultPtr, modules.Count, combinationSize);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                _log.LogError($"[模组计算] 原生库加载失败：{ex.Message}");
                throw new InvalidOperationException(
                    "模组计算原生库（TrustStar.ModuleOptimizer.Native.dll）加载失败，请确认程序目录下存在该文件。", ex);
            }
        }

        private static IReadOnlyList<NativeModuleSolution> CopyAndFreeResult(
            IntPtr resultPtr,
            int moduleCount,
            int combinationSize)
        {
            if (resultPtr == IntPtr.Zero)
            {
                throw new InvalidOperationException("模组计算核心执行失败或内存分配失败。");
            }

            try
            {
                var header = Marshal.PtrToStructure<ModuleOptimizerNativeMethods.MoFlatSolutions>(resultPtr);
                if (header.Count < 0 || header.Count > MaxSolutionsLimit)
                {
                    throw new InvalidOperationException($"原生计算结果数量异常：{header.Count}");
                }
                if (header.CombinationSize != combinationSize)
                {
                    throw new InvalidOperationException($"原生计算结果组合数量不匹配：{header.CombinationSize} != {combinationSize}");
                }
                if (header.Count == 0)
                {
                    return Array.Empty<NativeModuleSolution>();
                }
                if (header.Scores == IntPtr.Zero || header.ModuleIndices == IntPtr.Zero)
                {
                    throw new InvalidOperationException("原生计算结果指针为空。");
                }

                var scores = new int[header.Count];
                Marshal.Copy(header.Scores, scores, 0, header.Count);
                var flatIndices = new int[header.Count * combinationSize];
                Marshal.Copy(header.ModuleIndices, flatIndices, 0, flatIndices.Length);

                var solutions = new List<NativeModuleSolution>(header.Count);
                var indices = new int[combinationSize];
                for (var i = 0; i < header.Count; i++)
                {
                    for (var j = 0; j < combinationSize; j++)
                    {
                        var index = flatIndices[i * combinationSize + j];
                        if (index < 0 || index >= moduleCount)
                        {
                            throw new InvalidOperationException($"原生计算结果包含越界模组索引：{index}");
                        }
                        indices[j] = index;
                    }
                    solutions.Add(new NativeModuleSolution(scores[i], indices.ToArray()));
                }
                return solutions;
            }
            finally
            {
                ModuleOptimizerNativeMethods.mo_free_solutions(resultPtr);
            }
        }
    }
}