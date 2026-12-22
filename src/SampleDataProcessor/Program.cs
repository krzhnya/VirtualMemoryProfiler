using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;

int items = ReadInt("--items", 12_000_000, 1, 50_000_000);
int passes = ReadInt("--passes", 8, 1, 100);
bool trimWorkingSet = Environment.GetCommandLineArgs().Contains("--trim-working-set", StringComparer.OrdinalIgnoreCase);
bool trimOnly = Environment.GetCommandLineArgs().Contains("--trim-only", StringComparer.OrdinalIgnoreCase);

if ((trimWorkingSet || trimOnly) && !OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("Режимы вытеснения рабочего набора доступны только в Windows.");
    return 2;
}

long bytes = (long)items * sizeof(double);
Console.WriteLine("Демонстрационная программа обработки массива");
if (trimOnly)
{
    Console.WriteLine($"Контрольный режим: массив не выделяется; вызовов вытеснения: {passes}");
}
else
{
    Console.WriteLine($"Элементов: {items:N0}; проходов: {passes}; размер массива: {bytes / 1024d / 1024d:F1} МиБ");
    Console.WriteLine($"Режим вытеснения страниц: {(trimWorkingSet ? "включён" : "выключен")}");
}

if (trimOnly)
{
    var controlTimer = Stopwatch.StartNew();
    for (int pass = 0; pass < passes; pass++)
        WindowsWorkingSet.TrimCurrent();
    controlTimer.Stop();
    Console.WriteLine($"Контроль: {passes} вызовов вытеснения без обработки большого массива.");
    Console.WriteLine($"Время контрольных вызовов: {controlTimer.Elapsed.TotalSeconds:F3} с.");
    return 0;
}

var totalTimer = Stopwatch.StartNew();
var data = new double[items];

// Детерминированное заполнение: одинаковые параметры дают одинаковый вход на любом запуске.
for (int i = 0; i < data.Length; i++)
    data[i] = ((i * 17L) % 100_003) / 1000d;

var processingTimer = Stopwatch.StartNew();
double checksum = 0;
for (int pass = 0; pass < passes; pass++)
{
    if (trimWorkingSet)
        WindowsWorkingSet.TrimCurrent();

    double passChecksum = 0;
    for (int i = 0; i < data.Length; i++)
    {
        double value = data[i];
        value = Math.Sqrt(value * 1.000001 + (i % 97) * 0.01 + pass * 0.001);
        data[i] = value;
        passChecksum += value;
    }

    checksum += passChecksum;
    if (pass == 0 || (pass + 1) % 10 == 0 || pass + 1 == passes)
        Console.WriteLine($"Проход {pass + 1}/{passes} завершён; промежуточная сумма: {passChecksum:F3}");
}

processingTimer.Stop();
totalTimer.Stop();
Console.WriteLine($"Контрольная сумма: {checksum:F6}");
Console.WriteLine($"Время обработки массива: {processingTimer.Elapsed.TotalSeconds:F3} с.");
Console.WriteLine($"Полное время программы (включая выделение и заполнение): {totalTimer.Elapsed.TotalSeconds:F3} с.");
Console.WriteLine("Обработка завершена.");
return 0;

static int ReadInt(string name, int fallback, int min, int max)
{
    string[] args = Environment.GetCommandLineArgs();
    int index = Array.IndexOf(args, name);
    if (index < 0) return fallback;
    if (index + 1 >= args.Length ||
        !int.TryParse(args[index + 1], out int value) ||
        value < min || value > max)
    {
        Console.Error.WriteLine($"Параметр {name} должен быть целым числом от {min} до {max}.");
        Environment.Exit(2);
    }
    return int.Parse(args[index + 1]);
}

internal static class WindowsWorkingSet
{
    public static void TrimCurrent()
    {
        using Process process = Process.GetCurrentProcess();
        if (!EmptyWorkingSet(process.Handle))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Не удалось очистить Working Set процесса.");
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr process);
}
