using System.Globalization;

namespace VirtualMemoryProfiler;

/// <summary>Результат анализа трендов: найденные патологии и нейтральные примечания.</summary>
public sealed record MemoryDiagnosticsResult(
    IReadOnlyList<string> Pathologies,
    IReadOnlyList<string> Notes);

/// <summary>
/// Простые правила диагностики по уже собранным замерам.
/// Работает не с абсолютными значениями, а с изменениями во времени,
/// чтобы не путать штатное выделение памяти с патологией.
/// </summary>
public static class MemoryDiagnostics
{
    private const long GrowthThresholdBytes = 64L * 1024 * 1024;
    private const long LowAvailableBytes = 512L * 1024 * 1024;
    private const long ThrashingAvailableBytes = 1024L * 1024 * 1024;
    private const double HighFaultsPerSecond = 5000;
    private const double MonotonicShare = 0.5;
    private const int MinimumSamples = 3;

    public static MemoryDiagnosticsResult Analyze(
        IReadOnlyList<MemorySample> samples,
        IReadOnlyList<double?> faultsPerSecond)
    {
        var pathologies = new List<string>();
        var notes = new List<string>();

        if (samples.Count < MinimumSamples)
        {
            notes.Add("Недостаточно замеров для анализа трендов.");
            return new MemoryDiagnosticsResult(pathologies, notes);
        }

        var baseline = samples[1];
        var last = samples[^1];
        long maxPrivate = samples.Max(s => s.PrivateBytes);
        long maxPagefile = samples.Max(s => s.PagefileBytes);
        long minAvailable = samples.Min(s => s.AvailablePhysicalBytes);
        // На больших объёмах 64 МиБ — шум, поэтому порог растёт вместе с процессом.
        long growthThreshold = Math.Max(GrowthThresholdBytes, maxPrivate / 100);

        // Утечку и рост Pagefile считаем от второго замера: первый часто застаёт процесс
        // в момент старта, когда память ещё не выделена.
        long privateGrowth = last.PrivateBytes - baseline.PrivateBytes;
        int comparisons = 0;
        int increases = 0;
        for (int i = 2; i < samples.Count; i++)
        {
            comparisons++;
            if (samples[i].PrivateBytes > samples[i - 1].PrivateBytes) increases++;
        }
        double increaseShare = comparisons == 0 ? 0 : (double)increases / comparisons;
        bool notReleased = last.PrivateBytes >= maxPrivate * 0.85;
        if (privateGrowth >= growthThreshold && increaseShare >= MonotonicShare && notReleased)
        {
            pathologies.Add(
                $"Возможная утечка памяти: Private вырос с {MiB(baseline.PrivateBytes)} до {MiB(last.PrivateBytes)} МиБ " +
                $"(+{MiB(privateGrowth)}) и не снижается.");
        }

        long pagefileGrowth = maxPagefile - baseline.PagefileBytes;
        if (pagefileGrowth >= growthThreshold && minAvailable < LowAvailableBytes)
        {
            pathologies.Add(
                $"Признаки давления на память: свободно осталось {MiB(minAvailable)} МиБ, " +
                $"Pagefile вырос на {MiB(pagefileGrowth)} МиБ.");
        }

        // Устойчивые сбои отличают thrashing/churn от одного всплеска при выделении памяти.
        int measuredRates = faultsPerSecond.Count(rate => rate.HasValue);
        int highRates = faultsPerSecond.Count(rate => rate is >= HighFaultsPerSecond);
        bool sustainedFaults = measuredRates >= MinimumSamples && highRates >= measuredRates * 0.5;

        bool thrashing = sustainedFaults &&
                         minAvailable < ThrashingAvailableBytes &&
                         pagefileGrowth >= growthThreshold;
        if (thrashing)
        {
            pathologies.Add(
                $"Признаки thrashing: высокая частота сбоев в {highRates} из {measuredRates} замеров " +
                $"при росте Pagefile и свободных {MiB(minAvailable)} МиБ.");
        }
        else if (sustainedFaults && pathologies.Count == 0)
        {
            notes.Add("Высокая частота сбоев без признаков нехватки памяти — вероятно, штатное выделение и касание страниц (churn).");
        }

        return new MemoryDiagnosticsResult(pathologies, notes);
    }

    private static string MiB(long bytes) =>
        (bytes / 1024d / 1024d).ToString("F1", CultureInfo.CurrentCulture);
}
