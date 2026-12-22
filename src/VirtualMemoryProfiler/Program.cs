using System.Diagnostics;
using System.Globalization;
using VirtualMemoryProfiler;

Console.OutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

if (args.Length == 0 || args[0] == "--help")
{
    Console.WriteLine("Профайлер виртуальной памяти");
    Console.WriteLine("Использование: VirtualMemoryProfiler <программа.exe|программа.dll> [аргументы] [--interval-ms 1000] [--output metrics.csv] [--vtune-memory-access]");
    Console.WriteLine("Пример: VirtualMemoryProfiler MemoryStressTest.dll --mb 256 --duration 15 --threads 2");
    Console.WriteLine("--vtune-memory-access — запустить цель под Intel VTune Memory Access; может потребоваться подтверждение UAC.");
    Console.WriteLine("--vtune-result-dir <путь> — папка результата VTune (по умолчанию создаётся автоматически).");
    return;
}

int interval = 1000;
string? output = null;
bool vtuneMemoryAccess = false;
string? vtuneResultDirectory = null;
var targetArgs = new List<string>();
for (int i = 1; i < args.Length; i++)
{
    if (args[i] == "--interval-ms")
    {
        if (i + 1 >= args.Length || !int.TryParse(args[i + 1], out int value))
        {
            Console.Error.WriteLine("Ошибка: --interval-ms требует целое число от 100 до 60000.");
            Environment.ExitCode = 2;
            return;
        }
        interval = Math.Clamp(value, 100, 60000);
        i++;
    }
    else if (args[i] == "--output" && i + 1 < args.Length) output = args[++i];
    else if (args[i] == "--vtune-memory-access") vtuneMemoryAccess = true;
    else if (args[i] == "--vtune-result-dir" && i + 1 < args.Length) vtuneResultDirectory = args[++i];
    else targetArgs.Add(args[i]);
}

if (vtuneMemoryAccess)
{
    if (output is not null)
    {
        Console.Error.WriteLine("Ошибка: в режиме VTune не используется --output; задайте --vtune-result-dir.");
        Environment.ExitCode = 2;
        return;
    }

    string resultPath = vtuneResultDirectory
        ?? Path.Combine(Environment.CurrentDirectory,
            $"vtune-memory-access-{DateTime.Now:yyyyMMdd-HHmmss}");
    try
    {
        Environment.ExitCode = VtuneMemoryAccessLauncher.Run(args[0], targetArgs, resultPath);
    }
    catch (Exception e)
    {
        Console.Error.WriteLine($"Ошибка запуска VTune: {e.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

var isDll = args[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
var start = new ProcessStartInfo(isDll ? GetDotnetHost() : args[0])
{
    UseShellExecute = false,
    RedirectStandardOutput = true,
    RedirectStandardError = true
};
if (isDll) start.ArgumentList.Add(args[0]);
foreach (var arg in targetArgs) start.ArgumentList.Add(arg);

using var process = new Process { StartInfo = start };
try
{
    var runWatch = Stopwatch.StartNew();
    if (!process.Start()) throw new InvalidOperationException("Не удалось запустить тестовую программу.");

    // Вывод тестовой программы читаем параллельно, чтобы не переполнить буфер и не смешивать его с таблицей.
    var targetOut = process.StandardOutput.ReadToEndAsync();
    var targetErr = process.StandardError.ReadToEndAsync();
    var sampler = new ProcessMemorySampler(process);

    using var writer = output is null ? null : new StreamWriter(output, false, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    writer?.WriteLine(MemorySample.CsvHeader);

    string targetName = isDll
        ? $"{Path.GetFileNameWithoutExtension(args[0])} (через dotnet)"
        : process.ProcessName;

    Console.WriteLine("ПРОФАЙЛЕР ВИРТУАЛЬНОЙ ПАМЯТИ");
    Console.WriteLine($"Тестовая программа : {targetName}");
    Console.WriteLine($"PID               : {process.Id}");
    Console.WriteLine($"Интервал опроса   : {interval} мс");
    if (output != null) Console.WriteLine($"CSV-отчёт         : {Path.GetFullPath(output)}");
    Console.WriteLine();
    Console.WriteLine("Что означают столбцы:");
    Console.WriteLine("  Working Set — сколько физической памяти (ОЗУ) занимает процесс сейчас;");
    Console.WriteLine("  Private     — частная память процесса (не разделяемая с другими);");
    Console.WriteLine("  Pagefile    — сколько памяти процесса вынесено в файл подкачки (commit charge);");
    Console.WriteLine("  Virtual     — всё виртуальное адресное пространство, включая зарезервированное,");
    Console.WriteLine("                поэтому у .NET оно большое и не равно занятой ОЗУ;");
    Console.WriteLine("  Сбоев/с     — жёсткие и мягкие страничные сбои в секунду (прирост с прошлого замера);");
    Console.WriteLine("  Потоки      — число потоков тестовой программы.");
    Console.WriteLine();
    Console.WriteLine("Дополнительно в CSV: пик Working Set и Pagefile, суммарные page faults,");
    Console.WriteLine("свободная физическая память, Commit Total/Limit и загрузка ОЗУ системы.");
    Console.WriteLine("Профилирование остановится автоматически, когда завершится тестовая программа.");

    const int lineWidth = 92;
    Console.WriteLine(new string('-', lineWidth));
    Console.WriteLine($"{"Время",-10}{"Working Set",12}{"Private",11}{"Pagefile",12}{"Virtual",14}{"Сбоев/с",11}{"Потоки",8}");
    Console.WriteLine($"{"",-10}{"МиБ",12}{"МиБ",11}{"МиБ",12}{"МиБ",14}{"",11}{"",8}");
    Console.WriteLine(new string('-', lineWidth));

    MemorySample? previous = null;
    var history = new List<MemorySample>();
    var faultRates = new List<double?>();
    int sampleCount = 0;
    long peakWorkingSet = 0;
    long peakPagefile = 0;
    double peakFaultsPerSecond = 0;
    long minAvailablePhysical = long.MaxValue;
    long peakCommitTotal = 0;
    int peakMemoryLoad = 0;

    while (!process.HasExited)
    {
        if (!sampler.TryRead(out var sample)) break;

        double? faultsPerSecond = null;
        if (previous is not null)
        {
            double elapsed = (sample.TimestampUtc - previous.TimestampUtc).TotalSeconds;
            if (elapsed > 0)
            {
                // PageFaultCount — 32-битный счётчик на стороне Windows и может переполниться
                // на очень долгих прогонах; отрицательная дельта означает переход через 2^32.
                long faultsDelta = sample.PageFaults - previous.PageFaults;
                if (faultsDelta < 0) faultsDelta += 1L << 32;
                faultsPerSecond = faultsDelta / elapsed;
            }
        }
        previous = sample;
        history.Add(sample);
        faultRates.Add(faultsPerSecond);

        sampleCount++;
        peakWorkingSet = Math.Max(peakWorkingSet, sample.WorkingSetBytes);
        peakPagefile = Math.Max(peakPagefile, sample.PagefileBytes);
        peakFaultsPerSecond = Math.Max(peakFaultsPerSecond, faultsPerSecond ?? 0);
        minAvailablePhysical = Math.Min(minAvailablePhysical, sample.AvailablePhysicalBytes);
        peakCommitTotal = Math.Max(peakCommitTotal, sample.CommitTotalBytes);
        peakMemoryLoad = Math.Max(peakMemoryLoad, sample.MemoryLoadPercent);

        string faultsText = faultsPerSecond is null ? "—" : faultsPerSecond.Value.ToString("F1", CultureInfo.CurrentCulture);
        Console.WriteLine($"{sample.TimestampUtc.ToLocalTime():HH:mm:ss}  {MiB(sample.WorkingSetBytes),9:F1}  {MiB(sample.PrivateBytes),8:F1}  {MiB(sample.PagefileBytes),9:F1}  {MiB(sample.VirtualBytes),11:F1}  {faultsText,9}  {sample.Threads,6}");

        writer?.WriteLine(sample.ToCsvRow(faultsPerSecond));
        writer?.Flush();

        await Task.Delay(interval);
    }

    process.WaitForExit();
    runWatch.Stop();
    string report = await targetOut;
    string errors = await targetErr;
    double runSeconds = runWatch.Elapsed.TotalSeconds;
    string runSecondsText = runSeconds.ToString("F3", CultureInfo.InvariantCulture);

    Console.WriteLine($"Время выполнения тестовой программы: {runSecondsText} с.");
    if (output != null)
    {
        string summaryPath = Path.ChangeExtension(output, ".summary.csv");
        string summary = "target,elapsed_seconds,exit_code,sample_count" + Environment.NewLine +
                         $"{CsvEscape(args[0])},{runSecondsText},{process.ExitCode},{sampleCount}" + Environment.NewLine;
        File.WriteAllText(summaryPath, summary, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Console.WriteLine($"Итог по запуску сохранён: {Path.GetFullPath(summaryPath)}");

        if (sampleCount > 0)
        {
            string chartPath = Path.ChangeExtension(output, ".svg");
            MemoryChartWriter.Write(chartPath, history);
            Console.WriteLine($"График памяти сохранён: {Path.GetFullPath(chartPath)}");
        }
    }

    Console.WriteLine(new string('-', lineWidth));
    if (sampleCount > 0)
    {
        var diagnostics = MemoryDiagnostics.Analyze(history, faultRates);
        if (diagnostics.Pathologies.Count == 0)
            Console.WriteLine("Возможные патологии не обнаружены: метрики стабильны.");
        else
        {
            Console.WriteLine("Возможные патологии:");
            foreach (var pathology in diagnostics.Pathologies)
                Console.WriteLine($"  [!] {pathology}");
        }
        foreach (var note in diagnostics.Notes)
            Console.WriteLine($"  Примечание: {note}");

        Console.WriteLine(new string('-', lineWidth));
        Console.WriteLine("Сводка по процессу и системе:");
        Console.WriteLine($"  Замеров          : {sampleCount}");
        Console.WriteLine($"  Пик Working Set  : {MiB(peakWorkingSet),8:F1} МиБ");
        Console.WriteLine($"  Пик Pagefile     : {MiB(peakPagefile),8:F1} МиБ");
        Console.WriteLine($"  Макс. сбоев/с    : {peakFaultsPerSecond,8:F1}");
        Console.WriteLine($"  Мин. свободно ОЗУ: {MiB(minAvailablePhysical),8:F1} МиБ");
        Console.WriteLine($"  Пик Commit       : {MiB(peakCommitTotal),8:F1} МиБ");
        Console.WriteLine($"  Макс. загрузка ОЗУ: {peakMemoryLoad,6} %");
        Console.WriteLine(new string('-', lineWidth));
    }
    else
    {
        Console.WriteLine("Диагностика невозможна: не удалось снять ни одного замера.");
    }

    Console.WriteLine($"Тестовая программа завершилась с кодом {process.ExitCode}. Профилирование остановлено.");
    if (!string.IsNullOrWhiteSpace(report))
        Console.WriteLine($"Ответ тестовой программы: {report.Trim()}");
    if (!string.IsNullOrWhiteSpace(errors))
        Console.WriteLine($"Ошибки тестовой программы: {errors.Trim()}");
}
catch (Exception e)
{
    Console.Error.WriteLine($"Ошибка профайлера: {e.Message}");
    Environment.ExitCode = 1;
}

static double MiB(long bytes) => bytes / 1024d / 1024d;

static string CsvEscape(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

// Запускаем .dll тем же хостом dotnet, которым запущен сам профайлер:
// иначе x86-профайлер попытается запустить x86-тест через 64-битный dotnet и получит несовместимость архитектур.
static string GetDotnetHost()
{
    var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
    if (!string.IsNullOrWhiteSpace(host) && File.Exists(host)) return host;

    var processPath = Environment.ProcessPath;
    if (!string.IsNullOrWhiteSpace(processPath) &&
        Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        return processPath;

    return "dotnet";
}
