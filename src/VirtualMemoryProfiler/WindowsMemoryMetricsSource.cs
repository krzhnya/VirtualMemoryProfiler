using System.Diagnostics;

namespace VirtualMemoryProfiler;

/// <summary>Текущая (Windows) реализация источника метрик.</summary>
internal sealed class WindowsMemoryMetricsSource : IMemoryMetricsSource
{
    public MemorySample Read(Process process)
    {
        process.Refresh();
        var native = NativeMemoryMetrics.GetProcessCounters(process);
        var system = NativeMemoryMetrics.GetSystemState();

        return new MemorySample(
            TimestampUtc: DateTimeOffset.UtcNow,
            WorkingSetBytes: native.WorkingSetBytes,
            PrivateBytes: native.PrivateBytes,
            VirtualBytes: process.VirtualMemorySize64,
            PeakWorkingSetBytes: native.PeakWorkingSetBytes,
            PageFaults: native.PageFaults,
            PagefileBytes: native.PagefileBytes,
            PeakPagefileBytes: native.PeakPagefileBytes,
            AvailablePhysicalBytes: system.AvailablePhysicalBytes,
            CommitTotalBytes: system.CommitTotalBytes,
            CommitLimitBytes: system.CommitLimitBytes,
            MemoryLoadPercent: system.MemoryLoadPercent,
            Threads: process.Threads.Count);
    }
}
