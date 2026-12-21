using System.Diagnostics;

int items = ReadInt("--items", 12_000_000, 1, 50_000_000);
int passes = ReadInt("--passes", 8, 1, 100);

long bytes = (long)items * sizeof(double);
Console.WriteLine("Демонстрационная программа обработки массива");
Console.WriteLine($"Элементов: {items:N0}; проходов: {passes}; размер массива: {bytes / 1024d / 1024d:F1} МиБ");

var timer = Stopwatch.StartNew();
var data = new double[items];

// Детерминированное заполнение: одинаковые параметры дают одинаковый вход на любом запуске.
for (int i = 0; i < data.Length; i++)
    data[i] = ((i * 17L) % 100_003) / 1000d;

double checksum = 0;
for (int pass = 0; pass < passes; pass++)
{
    double passChecksum = 0;
    for (int i = 0; i < data.Length; i++)
    {
        double value = data[i];
        value = Math.Sqrt(value * 1.000001 + (i % 97) * 0.01 + pass * 0.001);
        data[i] = value;
        passChecksum += value;
    }

    checksum += passChecksum;
    Console.WriteLine($"Проход {pass + 1}/{passes} завершён; промежуточная сумма: {passChecksum:F3}");
}

timer.Stop();
Console.WriteLine($"Контрольная сумма: {checksum:F6}");
Console.WriteLine($"Время вычислений программы: {timer.Elapsed.TotalSeconds:F3} с.");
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
