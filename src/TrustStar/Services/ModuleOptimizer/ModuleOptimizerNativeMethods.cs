using System.Runtime.InteropServices;

namespace TrustStar.Services.ModuleOptimizer
{
    internal static class ModuleOptimizerNativeMethods
    {
        internal const string DllName = "TrustStar.ModuleOptimizer.Native";

        [StructLayout(LayoutKind.Sequential)]
        internal struct MoPartInput
        {
            public int Id;
            public int Value;
            public IntPtr Name;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MoModuleInput
        {
            public int ConfigId;
            public long Uuid;
            public int Quality;
            public IntPtr Parts;
            public int PartCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct MoFlatSolutions
        {
            public int Count;
            public int CombinationSize;
            public IntPtr Scores;
            public IntPtr ModuleIndices;
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int mo_test_cuda();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern int mo_test_opencl();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr mo_optimize_enumeration(
            [In] MoModuleInput[] modules,
            int moduleCount,
            [In] int[] targetAttrIds,
            int targetCount,
            [In] int[] excludeAttrIds,
            int excludeCount,
            [In] int[] minAttrIds,
            [In] int[] minAttrValues,
            int minAttrCount,
            int maxSolutions,
            int maxWorkers,
            int combinationSize);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern IntPtr mo_optimize_beam_search(
            [In] MoModuleInput[] modules,
            int moduleCount,
            [In] int[] targetAttrIds,
            int targetCount,
            [In] int[] excludeAttrIds,
            int excludeCount,
            [In] int[] minAttrIds,
            [In] int[] minAttrValues,
            int minAttrCount,
            int maxSolutions,
            int beamWidth,
            int expandPerState,
            int combinationSize,
            int maxWorkers);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        internal static extern void mo_free_solutions(IntPtr result);
    }
}