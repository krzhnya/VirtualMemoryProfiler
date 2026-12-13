using System.Globalization;

namespace VirtualMemoryProfiler;

/// <summary>
/// Один замер памяти процесса и состояния памяти системы.
/// Отдельная модель данных: её можно передавать в общий профайлер,
/// писать в CSV, отображать в консоли или GUI.
/// </summary>
public sealed record MemorySample(
    DateTimeOffset TimestampUtc,
    long WorkingSetBytes,
    long PrivateBytes,
    long VirtualBytes,
    long PeakWorkingSetBytes,
    long PageFaults,
    long PagefileBytes,
    long PeakPagefileBytes,
    long AvailablePhysicalBytes,
    long CommitTotalBytes,
    long CommitLimitBytes,
    int MemoryLoadPercent,
    int Threads)
{
    public const string CsvHeader =
        "timestamp_utc,working_set_bytes,private_bytes,virtual_bytes,peak_working_set_bytes," +
        "page_faults_total,pagefile_bytes,peak_pagefile_bytes,available_physical_bytes," +
        "commit_total_bytes,commit_limit_bytes,memory_load_percent,threads,faults_per_sec";

    /// <param name="faultsPerSecond">
    /// Производная метрика: прирост <see cref="PageFaults"/> между двумя замерами.
    /// Для первого замера неизвестна, поэтому в CSV остаётся пустая ячейка.
    /// </param>
    public string ToCsvRow(double? faultsPerSecond = null) => string.Join(',',
        TimestampUtc.ToString("O", CultureInfo.InvariantCulture),
        WorkingSetBytes,
        PrivateBytes,
        VirtualBytes,
        PeakWorkingSetBytes,
        PageFaults,
        PagefileBytes,
        PeakPagefileBytes,
        AvailablePhysicalBytes,
        CommitTotalBytes,
        CommitLimitBytes,
        MemoryLoadPercent,
        Threads,
        faultsPerSecond?.ToString("F1", CultureInfo.InvariantCulture) ?? "");
}
