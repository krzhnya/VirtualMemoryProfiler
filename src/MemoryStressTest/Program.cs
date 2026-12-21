const int MaxArrayBytes = 256 * 1024 * 1024;

int mb = Value("--mb", 256, 1, 65536);
int seconds = Value("--duration", 15, 0, 3600);
int workers = Value("--threads", 1, 1, 64);
int exitCode = Value("--exit-code", 0, 0, 255);
string mode = Text("--mode", "steady");
int leakMb = Value("--leak-mb", 24, 1, 512);
int maxMb = Value("--max-mb", 2048, 64, 16384);
int chunkMb = Value("--chunk-mb", 32, 1, 512);
int pageSize = Environment.SystemPageSize;

Console.WriteLine($"PID={Environment.ProcessId}, mode={mode}, allocating={mb} MiB, workers={workers}, exit-code={exitCode}");

if (!Environment.Is64BitProcess && mb > 1024)
{
    Console.Error.WriteLine("Для x86-процесса --mb ограничен 1024 МиБ: адресное пространство ~4 ГБ.");
    return 2;
}

switch (mode)
{
    case "steady":
        await RunSteadyAsync();
        break;
    case "leak":
        await RunLeakAsync();
        break;
    case "churn":
        await RunChurnAsync();
        break;
    default:
        Console.Error.WriteLine($"Неизвестный режим '{mode}'. Доступны: steady, leak, churn.");
        return 2;
}
Console.WriteLine("Done");
return exitCode;

// Штатная нагрузка: выделили фиксированный объём и работаем с ним до конца.
// Крупные объёмы режем на массивы не больше 256 МиБ: byte[] в .NET не может быть больше ~2 ГБ.
async Task RunSteadyAsync()
{
    long totalBytes = mb * 1024L * 1024;
    var buffers = new List<byte[]>[workers];
    for (int t = 0; t < workers; t++)
    {
        long workerBytes = totalBytes / workers + (t < totalBytes % workers ? 1 : 0);
        buffers[t] = AllocateChunks(workerBytes);
    }

    long until = Environment.TickCount64 + seconds * 1000L;
    await Task.WhenAll(buffers.Select(chunks => Task.Run(() => Work(chunks, until))));
}

// Утечка: каждую секунду добавляем новый кусок и никогда его не освобождаем.
async Task RunLeakAsync()
{
    var kept = new List<byte[]>();
    long capBytes = maxMb * 1024L * 1024;
    long allocated = 0;
    long until = Environment.TickCount64 + seconds * 1000L;

    while (Environment.TickCount64 < until && allocated < capBytes)
    {
        int size = (int)Math.Min(leakMb * 1024L * 1024, capBytes - allocated);
        var chunk = new byte[size];
        Touch(chunk);
        kept.Add(chunk);
        allocated += size;
        await Task.Delay(1000);
    }

    Console.WriteLine($"Leaked {allocated / 1024 / 1024} MiB in {kept.Count} chunks");
    GC.KeepAlive(kept);
}

// Churn: постоянно выделяем и отпускаем новые страницы, общий объём остаётся небольшим.
async Task RunChurnAsync()
{
    long until = Environment.TickCount64 + seconds * 1000L;
    int chunks = 0;

    while (Environment.TickCount64 < until)
    {
        Touch(new byte[chunkMb * 1024 * 1024]);
        chunks++;
        GC.Collect();
        await Task.Delay(250);
    }

    Console.WriteLine($"Churned {chunks} chunks of {chunkMb} MiB");
}

List<byte[]> AllocateChunks(long bytes)
{
    var chunks = new List<byte[]>();
    while (bytes > 0)
    {
        int size = (int)Math.Min(bytes, MaxArrayBytes);
        var chunk = new byte[size];
        Touch(chunk);
        chunks.Add(chunk);
        bytes -= size;
    }
    return chunks;
}

void Work(List<byte[]> chunks, long until)
{
    int chunkIndex = 0;
    int offset = 0;
    while (Environment.TickCount64 < until)
    {
        var chunk = chunks[chunkIndex];
        chunk[offset]++;
        offset += pageSize;
        if (offset >= chunk.Length)
        {
            offset = 0;
            chunkIndex = (chunkIndex + 1) % chunks.Count;
        }
    }
}

void Touch(byte[] buffer)
{
    for (int i = 0; i < buffer.Length; i += pageSize) buffer[i] = 1;
}

int Value(string key, int fallback, int min, int max)
{
    int i = Array.IndexOf(args, key);
    return i >= 0 && i + 1 < args.Length ? Math.Clamp(int.Parse(args[i + 1]), min, max) : fallback;
}

string Text(string key, string fallback)
{
    int i = Array.IndexOf(args, key);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}
