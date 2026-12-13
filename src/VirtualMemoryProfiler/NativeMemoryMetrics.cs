using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VirtualMemoryProfiler;

/// <summary>Системные показатели памяти, не зависящие от конкретного процесса.</summary>
internal readonly record struct SystemMemoryStatus(
    long AvailablePhysicalBytes,
    long CommitTotalBytes,
    long CommitLimitBytes,
    int MemoryLoadPercent);

/// <summary>
/// P/Invoke-обёртки над Win32 API для счётчиков, которых нет в классе <see cref="Process"/>:
/// page faults, использование pagefile и состояние памяти системы.
/// </summary>
internal static class NativeMemoryMetrics
{
    /// <summary>Счётчики памяти процесса, недоступные через <see cref="Process"/>.</summary>
    internal readonly record struct ProcessMemoryCounters(
        long WorkingSetBytes,
        long PrivateBytes,
        long PeakWorkingSetBytes,
        long PageFaults,
        long PagefileBytes,
        long PeakPagefileBytes);

    internal static ProcessMemoryCounters GetProcessCounters(Process process)
    {
        var counters = new PROCESS_MEMORY_COUNTERS_EX { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>() };
        if (!GetProcessMemoryInfo(process.Handle, out counters, counters.cb))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "GetProcessMemoryInfo");

        // Все счётчики берём из одного вызова, чтобы они описывали один и тот же момент,
        // а не несколько последовательных чтений свойств Process.
        return new ProcessMemoryCounters(
            WorkingSetBytes: (long)counters.WorkingSetSize,
            PrivateBytes: (long)counters.PrivateUsage,
            PeakWorkingSetBytes: (long)counters.PeakWorkingSetSize,
            PageFaults: counters.PageFaultCount,
            PagefileBytes: (long)counters.PagefileUsage,
            PeakPagefileBytes: (long)counters.PeakPagefileUsage);
    }

    internal static SystemMemoryStatus GetSystemState()
    {
        var memory = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref memory))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "GlobalMemoryStatusEx");

        // ullTotalPageFile для 64-битного процесса — это общий лимит commit (RAM + pagefile),
        // ullAvailPageFile — сколько из него ещё свободно. Так не нужен GetPerformanceInfo
        // с его платформозависимой упаковкой структуры.
        long commitLimit = (long)memory.ullTotalPageFile;
        long commitAvailable = (long)memory.ullAvailPageFile;

        return new SystemMemoryStatus(
            AvailablePhysicalBytes: (long)memory.ullAvailPhys,
            CommitTotalBytes: Math.Max(0, commitLimit - commitAvailable),
            CommitLimitBytes: commitLimit,
            MemoryLoadPercent: (int)memory.dwMemoryLoad);
    }

    // PROCESS_MEMORY_COUNTERS_EX из psapi.h. Размер cb обязателен: API проверяет его.
    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS_EX
    {
        public uint cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
    }

    // MEMORYSTATUSEX из sysinfoapi.h.
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMemoryInfo(IntPtr hProcess, out PROCESS_MEMORY_COUNTERS_EX counters, uint cb);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX memory);
}
