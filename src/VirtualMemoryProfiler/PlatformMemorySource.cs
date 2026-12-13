using System.Diagnostics;

namespace VirtualMemoryProfiler;

/// <summary>
/// Источник метрик памяти для текущей ОС. Windows-реализация — в
/// <see cref="WindowsMemoryMetricsSource"/>, macOS — в отдельном
/// необязательном файле <c>MacMemoryMetricsSource.cs</c>.
/// </summary>
internal interface IMemoryMetricsSource
{
    MemorySample Read(Process process);
}

internal static class PlatformMemorySource
{
    /// <summary>
    /// Возвращает <c>null</c>, если для текущей ОС реализации нет
    /// (например, файл с macOS-реализацией удалён).
    /// </summary>
    public static IMemoryMetricsSource? Create()
    {
        if (OperatingSystem.IsWindows()) return new WindowsMemoryMetricsSource();
        if (OperatingSystem.IsMacOS()) return CreateMac();
        return null;
    }

    // macOS-реализация подключается по имени типа, а не прямой ссылкой.
    // Благодаря этому файл MacMemoryMetricsSource.cs можно просто удалить,
    // не трогая остальной код: на Windows это ничего не изменит.
    private static IMemoryMetricsSource? CreateMac()
    {
        var type = typeof(PlatformMemorySource).Assembly.GetType("VirtualMemoryProfiler.MacMemoryMetricsSource");
        return type is null ? null : Activator.CreateInstance(type) as IMemoryMetricsSource;
    }
}
