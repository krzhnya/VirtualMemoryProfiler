# Компонент профайлера: менеджер виртуальной памяти

Отдельный компонент для большого профайлера: запускает тестируемую программу,
периодически снимает метрики памяти процесса и выводит их в консоль и/или CSV.
Сбор метрик отделён от вывода — компонент можно встроить в монолитную программу.

## Состав

```
src/VirtualMemoryProfiler   — сам профайлер (запуск цели, опрос, таблица, CSV)
  MemorySample.cs           — модель одного замера + формат CSV
  ProcessMemorySampler.cs   — опрос памяти процесса (независим от вывода)
  PlatformMemorySource.cs   — выбор реализации по ОС
  WindowsMemoryMetricsSource.cs — Windows (реализация по умолчанию)
  MacMemoryMetricsSource.cs — macOS, экспериментально; файл можно удалить
  Program.cs                — запуск цели и консольное/CSV-представление
src/MemoryStressTest        — тестовая программа (нагрузка на память)
src/SampleDataProcessor     — модельная программа обработки массива для демонстрации
tests/run-tests.ps1         — автоматические сценарии проверки
tests/TEST_PLAN.md          — сценарии, условия и критерии приёмки
tests/results/              — отчёты и CSV последнего прогона (генерируются)
```

## Быстрый старт (Windows, PowerShell)

Все команды выполнять из корня проекта:

```powershell
cd C:\Users\Anastasia\Desktop\VirtualMemoryProfiler
```

### 1. Сборка (если запуск первый или код менялся)

```powershell
dotnet build .\src\VirtualMemoryProfiler\VirtualMemoryProfiler.csproj -c Release -p:Platform=x64
dotnet build .\src\MemoryStressTest\MemoryStressTest.csproj -c Release -p:Platform=x64
```

Ожидаемый результат: `Сборка успешно завершена`, ошибок 0.

### 2. Обычный запуск

```powershell
dotnet .\src\VirtualMemoryProfiler\bin\x64\Release\net10.0\VirtualMemoryProfiler.dll .\src\MemoryStressTest\bin\x64\Release\net10.0\MemoryStressTest.dll --mb 256 --duration 15 --threads 2 --interval-ms 500 --output metrics.csv
```

Что здесь задаётся:
- `.dll` после профайлера — тестовая программа, которую нужно профилировать (можно заменить на любой `.exe` или `.dll`);
- `--mb 256 --duration 15 --threads 2` — параметры тестовой программы;
- `--interval-ms 500` — интервал опроса;
- `--output metrics.csv` — путь к CSV-отчёту (параметр необязательный; если его убрать, будет только таблица в консоли).

В кейсе о медленной обработке данных вместо `MemoryStressTest.dll` укажите путь
к **исходной программе, которая обрабатывает ваш массив/набор данных**, а после
пути передайте её обычные аргументы. Например:

```powershell
dotnet .\src\VirtualMemoryProfiler\bin\x64\Release\net10.0\VirtualMemoryProfiler.dll .\путь\к\ВашейПрограмме.dll .\данные\input.bin --output .\tests\results\case-run.csv
```

`MemoryStressTest` — только демонстрационная нагрузка для проверки профайлера;
она не заменяет программу из кейса. Чтобы сравнить производительность, запускайте
исходную программу с одинаковыми данными и настройками, а время смотрите в консоли
и в `case-run.summary.csv`.

Пока исходная программа не выдана, можно показать работу связки на модельном
примере обработки массива. Это демонстрационный заместитель, а не программа из кейса:

```powershell
dotnet build .\src\SampleDataProcessor\SampleDataProcessor.csproj -c Release -p:Platform=x64
dotnet .\src\VirtualMemoryProfiler\bin\x64\Release\net10.0\VirtualMemoryProfiler.dll .\src\SampleDataProcessor\bin\x64\Release\net10.0\SampleDataProcessor.dll --items 20000000 --passes 60 --interval-ms 500 --output .\tests\results\sample-processing.csv
```

`--items` задаёт число элементов массива, `--passes` — число проходов обработки.
Программа печатает контрольную сумму и время только вычислений. Профайлер отдельно
запишет полное время процесса (включая запуск .NET) и память в `sample-processing.csv` и
`sample-processing.summary.csv`. Для сравнения устройств используйте одинаковые
значения параметров и одну сборку `Release x64`; начните с меньшего `--items`,
если на компьютере мало свободной памяти.

Для контролируемой демонстрации вытеснения страниц можно сравнить запуск без
дополнительного флага с запуском `--trim-working-set`. Последний принудительно
очищает Working Set перед каждым проходом. Флаг `--trim-only` запускает контроль
из 30 вызовов очистки без выделения и обработки большого массива, чтобы оценить
накладные расходы самих вызовов. Это экспериментальная имитация вытеснения страниц,
а не замена измерению жёстких ошибок страниц через ETW.

Для отдельного анализа характера доступа к памяти можно запустить цель под
Intel VTune Memory Access:

```powershell
dotnet .\src\VirtualMemoryProfiler\bin\x64\Release\net10.0\VirtualMemoryProfiler.dll .\src\SampleDataProcessor\bin\x64\Release\net10.0\SampleDataProcessor.dll --items 20000000 --passes 100 --vtune-memory-access --vtune-result-dir .\tests\results\vtune-memory-access
```

Для этого режима требуется установленный Intel VTune и подтверждение UAC
для аппаратных счётчиков. VTune запускает целевую программу и сохраняет
отчёт в указанную папку; обычный CSV профайлера в этом режиме не создаётся.

Ожидаемый результат:
- в консоли печатается таблица замеров;
- после неё — сводка и строка `Возможные патологии не обнаружены: метрики стабильны.` (для штатного режима);
- в конце — `Тестовая программа завершилась с кодом 0. Профилирование остановлено.`;
- создаётся файл `metrics.csv` с замерами памяти;
- рядом создаётся `metrics.summary.csv` с полным временем выполнения целевой программы,
  кодом завершения и числом замеров.

> Для ручных прогонов удобнее писать CSV в `.\tests\results\manual-run.csv`, чтобы не засорять корень проекта. Раннер тестов проверяет корень и предупреждает о посторонних файлах.

### 3. Запуск с диагностикой патологии (утечка)

```powershell
dotnet .\src\VirtualMemoryProfiler\bin\x64\Release\net10.0\VirtualMemoryProfiler.dll .\src\MemoryStressTest\bin\x64\Release\net10.0\MemoryStressTest.dll --mode leak --leak-mb 24 --duration 6 --interval-ms 500
```

Ожидаемый результат:
- Private растёт ступеньками примерно на 24 МиБ каждую секунду;
- после таблицы печатается `[!] Возможная утечка памяти: ...`;
- тестовая программа сообщает `Leaked ... MiB in ... chunks`.

### 4. Автоматические проверки (перед демонстрацией)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\run-tests.ps1
```

Ожидаемый результат:
- пересобираются Release x64, Debug x64, Release x86;
- выполняются 16 сценариев (62 критерия);
- итог `ИТОГ: PASS. Проверок: 62, успешно: 62, провалено: 0`;
- отчёт сохраняется в `tests\results\report.md`.

Код возврата `0` — все проверки пройдены, `1` — есть провалы.

## Справка по параметрам

Справка профайлера:

```powershell
dotnet .\src\VirtualMemoryProfiler\bin\x64\Release\net10.0\VirtualMemoryProfiler.dll
```

Параметры профайлера:
- `--interval-ms` — интервал опроса, 100–60000 мс (по умолчанию 1000);
- `--output` — путь к CSV-файлу.

Если задан `--output`, профайлер автоматически создаёт рядом сводный файл
`<имя>.summary.csv`. Например, для `metrics.csv` это `metrics.summary.csv`.
В нём сохраняются путь к целевой программе, время выполнения в секундах,
код завершения и количество замеров. Точное время также печатается в консоль.

Параметры тестовой программы (`MemoryStressTest`):
- `--mb` — объём памяти, МиБ (по умолчанию 256; для steady/leak до 65536, но реально ограничено доступной RAM);
- `--duration` — длительность, секунды;
- `--threads` — число рабочих потоков;
- `--exit-code` — код возврата теста (для проверки обработки);
- `--mode` — `steady` (штатная нагрузка), `leak` (утечка), `churn` (постоянное выделение/освобождение);
- `--leak-mb` — размер одного шага утечки, МиБ;
- `--max-mb` — предел утечки, МиБ;
- `--chunk-mb` — размер блока для churn, МиБ.

> В PowerShell команды можно переносить обратной кавычкой `` ` ``, но она должна быть **последним символом в строке** (без пробела после неё). В `cmd.exe` перенос строк через `` ` `` не работает — используйте команду в одну строку.

## Метрики

| Столбец | Смысл |
|---|---|
| Working Set | физическая память (ОЗУ), занимаемая процессом сейчас |
| Private | частная память процесса, не разделяемая с другими |
| Pagefile | память процесса в файле подкачки (commit charge) |
| Virtual | всё виртуальное адресное пространство, включая зарезервированное |
| Сбоев/с | page faults в секунду (прирост между замерами) |
| Потоки | число потоков тестовой программы |

В CSV дополнительно: пик Working Set и Pagefile, суммарные page faults,
свободная физическая память, Commit Total/Limit и загрузка ОЗУ системы.
После прогона печатается сводка: пики и максимум сбоев/с.

Счётчики page faults, Pagefile и системные метрики на Windows снимаются через Win32
(`GetProcessMemoryInfo`, `GlobalMemoryStatusEx`). Для macOS есть отдельная
экспериментальная реализация — см. раздел ниже.

## Диагностика патологий

После таблицы профайлер анализирует динамику и печатает возможные патологии
или строку `Возможные патологии не обнаружены`. Правила работают с изменениями
во времени, а не с абсолютными значениями:

- **утечка** — Private растёт на большинстве шагов, суммарный рост ≥ 64 МиБ
  (или ≥ 1% от максимума Private, если процесс большой) и к концу не снижается;
- **давление на память** — Pagefile вырос ≥ 64 МиБ и свободной физической памяти
  осталось < 512 МиБ;
- **thrashing** — сбои высокие в большинстве замеров при росте Pagefile и малом
  объёме свободной памяти;
- **churn** — сбои высокие, но памяти хватает: выводится примечание, а не патология.

Готовые команды для проверки (из корня проекта, одной строкой):

```powershell
# Утечка: +24 МиБ каждую секунду — должна обнаружиться
dotnet .\src\VirtualMemoryProfiler\bin\x64\Release\net10.0\VirtualMemoryProfiler.dll .\src\MemoryStressTest\bin\x64\Release\net10.0\MemoryStressTest.dll --mode leak --leak-mb 24 --duration 6 --interval-ms 500

# Штатная нагрузка — патологий быть не должно
dotnet .\src\VirtualMemoryProfiler\bin\x64\Release\net10.0\VirtualMemoryProfiler.dll .\src\MemoryStressTest\bin\x64\Release\net10.0\MemoryStressTest.dll --mode steady --mb 64 --duration 5 --interval-ms 500

# Churn: постоянное выделение/освобождение — ложной «утечки» быть не должно
dotnet .\src\VirtualMemoryProfiler\bin\x64\Release\net10.0\VirtualMemoryProfiler.dll .\src\MemoryStressTest\bin\x64\Release\net10.0\MemoryStressTest.dll --mode churn --chunk-mb 32 --duration 5 --interval-ms 500
```

## Сборка (детали)

Нужен .NET SDK 10 (проекты на `net10.0`). Платформы: x64 и x86; конфигурации Debug/Release.

```powershell
# Release x64 (основной)
dotnet build .\src\VirtualMemoryProfiler\VirtualMemoryProfiler.csproj -c Release -p:Platform=x64
dotnet build .\src\MemoryStressTest\MemoryStressTest.csproj -c Release -p:Platform=x64

# Debug x64
dotnet build .\src\VirtualMemoryProfiler\VirtualMemoryProfiler.csproj -c Debug -p:Platform=x64
dotnet build .\src\MemoryStressTest\MemoryStressTest.csproj -c Debug -p:Platform=x64

# Release x86 (нужен установленный x86-хост dotnet)
dotnet build .\src\VirtualMemoryProfiler\VirtualMemoryProfiler.csproj -c Release -p:Platform=x86
dotnet build .\src\MemoryStressTest\MemoryStressTest.csproj -c Release -p:Platform=x86
```

Профайлер завершается автоматически, когда завершается тестовая программа.
Цель в виде `.dll` запускается тем же хостом `dotnet`, которым запущен сам профайлер,
поэтому x86-сборка корректно работает через `C:\Program Files (x86)\dotnet\dotnet.exe`
(если он установлен).

## Встраивание в общий профайлер

Сбор метрик вынесен в класс и не зависит от способа вывода:

```csharp
using var target = Process.Start(...);
var sampler = new ProcessMemorySampler(target);

while (!target.HasExited)
{
    if (sampler.TryRead(out var sample))
    {
        // sample: WorkingSetBytes, PrivateBytes, VirtualBytes, PageFaults, PagefileBytes,
        // AvailablePhysicalBytes, CommitTotalBytes, CommitLimitBytes, MemoryLoadPercent, Threads
        collector.Add("virtual-memory", sample);   // общая шина данных монолита
    }
    await Task.Delay(1000);
}
```

`TryRead` возвращает `false`, если процесс завершился в момент опроса — это штатное
завершение, а не ошибка. Консольная таблица и CSV в `Program.cs` — лишь один из
потребителей `MemorySample`; GUI или общий отчёт могут использовать тот же поток замеров.

## Большие объёмы

- `--mb` принимается до 65536 МиБ; тест режет выделение на массивы не больше
  256 МиБ, потому что один `byte[]` в .NET ограничен ~2 ГБ.
- На x86-процессе `--mb` ограничен 1024 МиБ: адресное пространство ~4 ГБ.
- Счётчики профайлера 64-битные, но `PageFaultCount` в Windows 32-битный;
  переход через 2^32 обрабатывается как переполнение, а не как отрицательная скорость.
- Порог диагностики роста масштабируется: 64 МиБ или 1 % от максимума Private,
  что больше.
- Ограничения больших прогонов: вывод тестовой программы буферизуется в памяти
  профайлера (гигабайты логов не рассчитаны), CSV растёт линейно (~200 байт на замер),
  а история замеров хранится в памяти для диагностики.

## macOS (экспериментально)

Реализация для macOS лежит в отдельном файле
`src/VirtualMemoryProfiler/MacMemoryMetricsSource.cs`. Она подключается по имени
типа, поэтому **файл можно удалить целиком** — остальной код продолжит собираться,
на Windows ничего не изменится, а на macOS профайлер выведет понятное сообщение,
что реализации нет.

Что используется (без прав администратора):

- `libproc` → `proc_pidinfo(PROC_PIDTASKINFO)` — резидентная/виртуальная память,
  fault count, число потоков;
- `mach` → `host_statistics64(HOST_VM_INFO64)` — свободная/неактивная/спекулятивная
  память системы;
- `sysctl` → `hw.memsize`, `hw.pagesize`, `vm.swapusage`.

Семантика отличается от Windows, и это отражено в коде:

| Поле | macOS |
|---|---|
| Working Set | resident size |
| Private | resident size (private footprint без `task_for_pid` недоступен) |
| Virtual | virtual size |
| Pagefile | использованный системный swap (per-process swap в macOS нет) |
| PageFaults | `pti_faults` (32-битный, переполнение обрабатывается) |
| Available | free + inactive + speculative |
| Commit Total/Limit | приближение: занятая память + swap / RAM + swap |
| Threads | `pti_threadnum` |

Сборка и запуск на Mac (без `-p:Platform`, хост сам выберет архитектуру):

```bash
dotnet build src/VirtualMemoryProfiler/VirtualMemoryProfiler.csproj -c Release
dotnet build src/MemoryStressTest/MemoryStressTest.csproj -c Release
dotnet src/VirtualMemoryProfiler/bin/Release/net10.0/VirtualMemoryProfiler.dll \
  src/MemoryStressTest/bin/Release/net10.0/MemoryStressTest.dll --mb 64 --duration 5 --interval-ms 500
```

**Код не проверялся на реальном Mac.** При первом запуске:

1. Сравните Working Set с колонкой «Real Memory» в Activity Monitor — значения
   должны быть одного порядка.
2. Сравните число потоков с Activity Monitor.
3. Если получено `DllNotFoundException`, проверьте имя библиотеки
   (`libSystem.B.dylib` в разных версиях macOS).
4. Автотесты `tests/run-tests.ps1` рассчитаны на Windows и на Mac не запускались;
   для macOS нужен отдельный прогон (например, через `pwsh` без x86-сценариев).

## Ограничения

- Page faults снимаются суммарно; разделение на hard/soft и page-in latency
  требуют ETW с правами администратора и пока не реализованы.
- TLB misses и huge pages не реализованы: нужны аппаратные счётчики/специальные API.
- На Windows метрики снимаются через Win32 API; macOS-реализация экспериментальная
  (см. раздел выше) и не проверялась на реальном Mac.
- Commit Total/Limit считаются по `GlobalMemoryStatusEx` (RAM + pagefile);
  это системный commit, а не «виртуальная память процесса».
