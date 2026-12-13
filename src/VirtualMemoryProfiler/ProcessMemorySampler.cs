using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace VirtualMemoryProfiler;

/// <summary>
/// Снимает метрики виртуальной памяти процесса. Не зависит от способа вывода:
/// подходит и для консольного профайлера, и для GUI, и для встраивания в монолит.
/// </summary>
/// <example>
/// var sampler = new ProcessMemorySampler(process);
/// if (sampler.TryRead(out var sample))
///     collector.Add("virtual-memory", sample);
/// </example>
public sealed class ProcessMemorySampler
{
    private readonly Process _process;
    private readonly IMemoryMetricsSource _source;

    public ProcessMemorySampler(Process process)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
        _source = PlatformMemorySource.Create()
            ?? throw new PlatformNotSupportedException(
                "Нет реализации метрик памяти для этой ОС. " +
                "Для macOS нужен файл MacMemoryMetricsSource.cs.");
    }

    public Process Process => _process;

    /// <summary>
    /// Читает текущие счётчики памяти процесса и системы.
    /// </summary>
    /// <returns>
    /// <c>true</c> — замер получен; <c>false</c> — процесс завершился между проверкой
    /// и чтением свойств. Завершение — штатная ситуация, а не ошибка.
    /// </returns>
    public bool TryRead([NotNullWhen(true)] out MemorySample? sample)
    {
        try
        {
            sample = _source.Read(_process);
            return true;
        }
        catch (InvalidOperationException)
        {
            // Процесс завершился — замер больше не нужен.
            sample = null;
            return false;
        }
        catch (Win32Exception) when (_process.HasExited)
        {
            // Процесс завершился между Refresh и системным вызовом — тоже штатно.
            sample = null;
            return false;
        }
    }
}
