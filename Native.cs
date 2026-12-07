using System.Runtime.InteropServices;

namespace Vigie;

static class Native
{
    [DllImport("ntdll.dll")]
    public static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    [StructLayout(LayoutKind.Sequential)]
    public struct PERFORMANCE_INFORMATION
    {
        public uint cb;
        public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    public static extern bool GetPerformanceInfo(ref PERFORMANCE_INFORMATION info, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetSystemCpuSetInformation(IntPtr info, int length, out int returned, IntPtr process, uint flags);

    // PDH avec noms anglais : fonctionne sur un Windows en français
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern int PdhOpenQuery(string? source, IntPtr user, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [DllImport("pdh.dll")]
    public static extern int PdhCollectQueryData(IntPtr query);

    [StructLayout(LayoutKind.Explicit)]
    public struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double Value;
    }

    [DllImport("pdh.dll")]
    public static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PDH_FMT_COUNTERVALUE value);

    public const uint PDH_FMT_DOUBLE_NOCAP100 = 0x200 | 0x8000;
}

/// <summary>Petite requête PDH : un compteur par chemin anglais.</summary>
sealed class Pdh
{
    readonly IntPtr _query;
    readonly List<IntPtr> _counters = new();

    public Pdh(IEnumerable<string> paths)
    {
        Native.PdhOpenQuery(null, IntPtr.Zero, out _query);
        foreach (var p in paths)
        {
            Native.PdhAddEnglishCounter(_query, p, IntPtr.Zero, out var c);
            _counters.Add(c);
        }
        Native.PdhCollectQueryData(_query);
    }

    public double[] Read()
    {
        Native.PdhCollectQueryData(_query);
        var r = new double[_counters.Count];
        for (int i = 0; i < r.Length; i++)
            r[i] = _counters[i] != IntPtr.Zero && Native.PdhGetFormattedCounterValue(_counters[i], Native.PDH_FMT_DOUBLE_NOCAP100, IntPtr.Zero, out var v) == 0 ? v.Value : 0;
        return r;
    }
}
