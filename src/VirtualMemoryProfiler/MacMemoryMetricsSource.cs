using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VirtualMemoryProfiler;

/// <summary>
/// Экспериментальная реализация для macOS (x64/ARM64).
/// ЭТОТ ФАЙЛ НЕОБЯЗАТЕЛЕН: он подключается по имени типа через
/// <see cref="PlatformMemorySource"/> и его можно удалить целиком,
/// не трогая остальной код. На Windows он не используется.
///
/// Данные берутся без прав администратора:
///  - libproc: proc_pidinfo(PROC_PIDTASKINFO) — память, сбои, потоки процесса;
///  - mach: host_statistics64(HOST_VM_INFO64) — состояние памяти системы;
///  - sysctl: hw.memsize, hw.pagesize, vm.swapusage.
///
/// Отличия семантики от Windows (сознательные приближения):
///  - Private = Resident: macOS не отдаёт private footprint без task_for_pid;
///  - Pagefile = использованный системный swap (per-process swap не существует);
///  - CommitLimit = RAM + swap, CommitTotal = занятая память + swap.
///
/// ВАЖНО: код не проверялся на реальном Mac. При первом запуске сравните
/// Working Set с Activity Monitor и убедитесь, что значения одного порядка.
/// </summary>
internal sealed class MacMemoryMetricsSource : IMemoryMetricsSource
{
    private const int ProcPidTaskInfo = 4;
    private const int HostVmInfo64 = 4;
    private const uint HostVmInfo64Count = 38; // sizeof(vm_statistics64) / sizeof(integer_t)

    // mach_host_self() выдаёт send right; вызывать его на каждый замер нельзя — утечка портов.
    private static readonly uint HostPort = MachHostSelf();

    private long _peakResident;
    private long _peakSwap;

    public MemorySample Read(Process process)
    {
        var task = ReadTaskInfo(process.Id);
        var system = ReadSystemState();

        long resident = (long)task.ResidentSize;
        _peakResident = Math.Max(_peakResident, resident);
        _peakSwap = Math.Max(_peakSwap, system.SwapUsed);

        return new MemorySample(
            TimestampUtc: DateTimeOffset.UtcNow,
            WorkingSetBytes: resident,
            PrivateBytes: resident,
            VirtualBytes: (long)task.VirtualSize,
            PeakWorkingSetBytes: _peakResident,
            PageFaults: task.Faults,
            PagefileBytes: system.SwapUsed,
            PeakPagefileBytes: _peakSwap,
            AvailablePhysicalBytes: system.Available,
            CommitTotalBytes: system.CommitTotal,
            CommitLimitBytes: system.CommitLimit,
            MemoryLoadPercent: system.MemoryLoad,
            Threads: (int)task.ThreadCount);
    }

    private static ProcTaskInfo ReadTaskInfo(int pid)
    {
        int size = Marshal.SizeOf<ProcTaskInfo>();
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            int written = proc_pidinfo(pid, ProcPidTaskInfo, 0, buffer, size);
            if (written != size)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "proc_pidinfo(PROC_PIDTASKINFO)");
            return Marshal.PtrToStructure<ProcTaskInfo>(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static SystemState ReadSystemState()
    {
        ulong totalPhysical = ReadUInt64Sysctl("hw.memsize");
        int pageSize = ReadPageSize();
        var vm = ReadVmStatistics();

        long available = ((long)vm.FreeCount + vm.InactiveCount + vm.SpeculativeCount) * pageSize;
        if (available > (long)totalPhysical) available = (long)totalPhysical;

        long swapUsed = ReadSwapUsage(out long swapTotal);
        long commitLimit = (long)totalPhysical + swapTotal;
        long commitTotal = Math.Max(0, (long)totalPhysical - available + swapUsed);
        int memoryLoad = totalPhysical == 0
            ? 0
            : (int)Math.Clamp(100.0 * ((long)totalPhysical - available) / (long)totalPhysical, 0, 100);

        return new SystemState(available, commitTotal, commitLimit, memoryLoad, swapUsed);
    }

    private static VmStatistics64 ReadVmStatistics()
    {
        var stats = new VmStatistics64();
        uint count = HostVmInfo64Count;
        int result = host_statistics64(HostPort, HostVmInfo64, ref stats, ref count);
        if (result != 0)
            throw new Win32Exception(result, "host_statistics64(HOST_VM_INFO64)");
        return stats;
    }

    private static int ReadPageSize()
    {
        try
        {
            return (int)ReadUInt64Sysctl("hw.pagesize");
        }
        catch (Win32Exception)
        {
            return Environment.SystemPageSize;
        }
    }

    private static long ReadSwapUsage(out long total)
    {
        total = 0;
        int size = Marshal.SizeOf<XswUsage>();
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            nuint length = (nuint)size;
            if (sysctlbyname("vm.swapusage", buffer, ref length, IntPtr.Zero, 0) != 0)
                return 0; // swap может быть выключен — это не ошибка профилирования

            var usage = Marshal.PtrToStructure<XswUsage>(buffer);
            total = (long)usage.Total;
            return (long)usage.Used;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static ulong ReadUInt64Sysctl(string name)
    {
        int size = sizeof(ulong);
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            nuint length = (nuint)size;
            if (sysctlbyname(name, buffer, ref length, IntPtr.Zero, 0) != 0)
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"sysctl {name}");
            return (ulong)Marshal.ReadInt64(buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private readonly record struct SystemState(
        long Available,
        long CommitTotal,
        long CommitLimit,
        int MemoryLoad,
        long SwapUsed);

    // struct proc_taskinfo из libproc.h. Размер 96 байт на x64 и ARM64.
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcTaskInfo
    {
        public ulong VirtualSize;
        public ulong ResidentSize;
        public ulong TotalUser;
        public ulong TotalSystem;
        public ulong ThreadsUser;
        public ulong ThreadsSystem;
        public int Policy;
        public uint Faults;
        public uint Pageins;
        public uint CowFaults;
        public uint MessagesSent;
        public uint MessagesReceived;
        public uint SyscallsMach;
        public uint SyscallsUnix;
        public uint ContextSwitches;
        public uint ThreadCount;
        public uint NumRunning;
        public int Priority;
    }

    // struct vm_statistics64 из mach/vm_statistics.h. Размер 152 байта.
    [StructLayout(LayoutKind.Sequential)]
    private struct VmStatistics64
    {
        public uint FreeCount;
        public uint ActiveCount;
        public uint InactiveCount;
        public uint WireCount;
        public ulong ZeroFillCount;
        public ulong Reactivations;
        public ulong Pageins;
        public ulong Pageouts;
        public ulong Faults;
        public ulong CowFaults;
        public ulong Lookups;
        public ulong Hits;
        public ulong Purges;
        public uint PurgeableCount;
        public uint SpeculativeCount;
        public ulong Decompressions;
        public ulong Compressions;
        public ulong Swapins;
        public ulong Swapouts;
        public uint CompressorPageCount;
        public uint ThrottledCount;
        public uint ExternalPageCount;
        public uint InternalPageCount;
        public ulong TotalUncompressedPagesInCompressor;
    }

    // struct xsw_usage из sysctl.h.
    [StructLayout(LayoutKind.Sequential)]
    private struct XswUsage
    {
        public ulong Total;
        public ulong Available;
        public ulong Used;
        public uint PageSize;
        public int Encrypted;
    }

    [DllImport("libSystem.B.dylib", SetLastError = true)]
    private static extern int proc_pidinfo(int pid, int flavor, ulong arg, IntPtr buffer, int bufferSize);

    [DllImport("libSystem.B.dylib", SetLastError = true)]
    private static extern int sysctlbyname(string name, IntPtr oldValue, ref nuint oldLength, IntPtr newValue, nuint newLength);

    [DllImport("libSystem.B.dylib", EntryPoint = "mach_host_self")]
    private static extern uint MachHostSelf();

    [DllImport("libSystem.B.dylib")]
    private static extern int host_statistics64(uint host, int flavor, ref VmStatistics64 info, ref uint count);
}
