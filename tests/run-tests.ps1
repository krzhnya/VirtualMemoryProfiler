param(
    [switch]$SkipBuild,
    [string]$OutDir = (Join-Path $PSScriptRoot 'results')
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$Inv = [System.Globalization.CultureInfo]::InvariantCulture

$root = Split-Path -Parent $PSScriptRoot
$profProj = Join-Path $root 'src\VirtualMemoryProfiler\VirtualMemoryProfiler.csproj'
$targetProj = Join-Path $root 'src\MemoryStressTest\MemoryStressTest.csproj'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$builds = @(
    @{ Config = 'Release'; Platform = 'x64' },
    @{ Config = 'Debug';   Platform = 'x64' },
    @{ Config = 'Release'; Platform = 'x86' }
)

function Get-ProfilerPath([string]$Config, [string]$Platform) {
    Join-Path $root "src\VirtualMemoryProfiler\bin\$Platform\$Config\net10.0\VirtualMemoryProfiler.dll"
}
function Get-TargetPath([string]$Config, [string]$Platform) {
    Join-Path $root "src\MemoryStressTest\bin\$Platform\$Config\net10.0\MemoryStressTest.dll"
}

function Invoke-Profiler {
    param([string[]]$Arguments, [int]$TimeoutSec = 60, [string]$DotnetPath = 'dotnet')

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $DotnetPath
    $psi.Arguments = (($Arguments | ForEach-Object { '"' + ($_ -replace '"', '\"') + '"' }) -join ' ')
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8

    $p = New-Object System.Diagnostics.Process
    $p.StartInfo = $psi
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    [void]$p.Start()
    $outTask = $p.StandardOutput.ReadToEndAsync()
    $errTask = $p.StandardError.ReadToEndAsync()
    $finished = $p.WaitForExit($TimeoutSec * 1000)
    if (-not $finished) {
        try { $p.Kill() } catch { }
        [void]$p.WaitForExit(5000)
    }
    $sw.Stop()

    $stdout = ''
    $stderr = ''
    try { $stdout = $outTask.Result } catch { }
    try { $stderr = $errTask.Result } catch { }
    if ($stdout.Length -gt 0 -and $stdout[0] -eq [char]0xFEFF) { $stdout = $stdout.Substring(1) }

    [pscustomobject]@{
        ExitCode = if ($finished) { $p.ExitCode } else { -1 }
        TimedOut = -not $finished
        Stdout   = $stdout
        Stderr   = $stderr
        Elapsed  = $sw.Elapsed.TotalSeconds
    }
}

function New-Scenario([string]$Id, [string]$Name) {
    [pscustomobject]@{
        Id     = $Id
        Name   = $Name
        Checks = New-Object System.Collections.ArrayList
    }
}

function Add-Check {
    param($Scenario, [string]$Criterion, [bool]$Ok, [string]$Detail = '')
    [void]$Scenario.Checks.Add([pscustomobject]@{ Criterion = $Criterion; Ok = $Ok; Detail = $Detail })
}

function Load-Samples([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return @() }
    return @(Import-Csv -LiteralPath $Path -Encoding UTF8)
}

function Get-TimeGaps($Samples) {
    $times = @($Samples | ForEach-Object { [DateTimeOffset]::Parse($_.timestamp_utc, $Inv) })
    $gaps = @()
    for ($i = 1; $i -lt $times.Count; $i++) { $gaps += ($times[$i] - $times[$i - 1]).TotalSeconds }
    return $gaps
}

function Format-MiB([double]$Bytes) { '{0:F1} MiB' -f ($Bytes / 1MB) }

# ---------------------------------------------------------------- build stage
$buildStatus = @{}
if (-not $SkipBuild) {
    Write-Host '=== Build: Release x64 / Debug x64 / Release x86 ===' -ForegroundColor Cyan
    foreach ($b in $builds) {
        $key = "$($b.Config)-$($b.Platform)"
        $log = Join-Path $OutDir "build-$key.log"
        & dotnet build $profProj -c $($b.Config) -p:Platform=$($b.Platform) --nologo -v q -t:Rebuild *> $log
        $okProf = ($LASTEXITCODE -eq 0)
        & dotnet build $targetProj -c $($b.Config) -p:Platform=$($b.Platform) --nologo -v q -t:Rebuild *>> $log
        $okTarget = ($LASTEXITCODE -eq 0)
        $buildStatus[$key] = ($okProf -and $okTarget)
        $color = if ($buildStatus[$key]) { 'Green' } else { 'Red' }
        Write-Host ("  {0,-14} {1}" -f $key, $(if ($buildStatus[$key]) { 'OK' } else { 'FAILED' })) -ForegroundColor $color
        if (-not $buildStatus[$key]) { Write-Host (Get-Content $log -Tail 20 | Out-String) }
    }
    if (-not $buildStatus['Release-x64']) { throw 'Release x64 build failed; scenarios cannot run.' }
}
else {
    foreach ($b in $builds) { $buildStatus["$($b.Config)-$($b.Platform)"] = $true }
}

$prof = Get-ProfilerPath 'Release' 'x64'
$target = Get-TargetPath 'Release' 'x64'
$scenarios = New-Object System.Collections.ArrayList


# ---------------------------------------------------------------- S1
$s = New-Scenario 'S1' 'Запуск без аргументов (справка)'
$r = Invoke-Profiler -Arguments @($prof) -TimeoutSec 20
Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
Add-Check $s 'Выводится заголовок профайлера' ($r.Stdout -match 'ПРОФАЙЛЕР ВИРТУАЛЬНОЙ ПАМЯТИ') ''
Add-Check $s 'В справке есть --interval-ms' ($r.Stdout -match '--interval-ms') ''
Add-Check $s 'Завершение быстрее 10 с' ($r.Elapsed -lt 10) ('{0:F2} s' -f $r.Elapsed)
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S2
$s = New-Scenario 'S2' 'Базовый прогон: 64 МиБ, 2 потока, 3 с, CSV'
$csv = Join-Path $OutDir 'basic.csv'
$summaryCsv = Join-Path $OutDir 'basic.summary.csv'
$chartSvg = Join-Path $OutDir 'basic.svg'
Remove-Item $csv -ErrorAction SilentlyContinue
Remove-Item $summaryCsv -ErrorAction SilentlyContinue
Remove-Item $chartSvg -ErrorAction SilentlyContinue
$r = Invoke-Profiler @($prof, $target, '--mb', '64', '--duration', '3', '--threads', '2', '--interval-ms', '500', '--output', $csv) -TimeoutSec 30
$samples = Load-Samples $csv
$runSummary = if (Test-Path $summaryCsv) { Import-Csv $summaryCsv | Select-Object -First 1 } else { $null }
$runSummaryOk = $null -ne $runSummary -and
    [double]::Parse($runSummary.elapsed_seconds, $Inv) -ge 2.5 -and
    [double]::Parse($runSummary.elapsed_seconds, $Inv) -le 10 -and
    [int]$runSummary.exit_code -eq 0 -and
    [int]$runSummary.sample_count -eq $samples.Count
$expectedColumns = @('timestamp_utc', 'working_set_bytes', 'private_bytes', 'virtual_bytes', 'peak_working_set_bytes', 'page_faults_total', 'pagefile_bytes', 'peak_pagefile_bytes', 'available_physical_bytes', 'commit_total_bytes', 'commit_limit_bytes', 'memory_load_percent', 'threads', 'faults_per_sec')
$columnsOk = $false
if ($samples.Count -gt 0) {
    $actual = @($samples[0].PSObject.Properties.Name)
    $columnsOk = (($actual -join ',') -eq ($expectedColumns -join ','))
}
$timeGaps = Get-TimeGaps $samples
$increasing = $true
foreach ($g in $timeGaps) { if ($g -lt 0) { $increasing = $false } }
$numericOk = $true
foreach ($row in $samples) {
    if (-not ([long]$row.working_set_bytes -gt 0 -and [long]$row.private_bytes -gt 0 -and [int]$row.threads -ge 1)) { $numericOk = $false }
}
$faultsNonDecreasing = $true
$previousFaults = -1L
foreach ($row in $samples) {
    $current = [long]$row.page_faults_total
    if ($previousFaults -ge 0 -and $current -lt $previousFaults) { $faultsNonDecreasing = $false }
    $previousFaults = $current
}
$systemOk = $true
foreach ($row in $samples) {
    $ok = ([long]$row.pagefile_bytes -ge 0) -and
          ([long]$row.available_physical_bytes -gt 0) -and
          ([long]$row.commit_total_bytes -gt 0) -and
          ([long]$row.commit_total_bytes -le [long]$row.commit_limit_bytes) -and
          ([int]$row.memory_load_percent -ge 0) -and ([int]$row.memory_load_percent -le 100)
    if (-not $ok) { $systemOk = $false }
}
$faultsPerSecondOk = $true
foreach ($row in $samples | Select-Object -Skip 1) {
    $value = 0.0
    if (-not [string]::IsNullOrEmpty($row.faults_per_sec)) {
        $value = [double]::Parse($row.faults_per_sec, $Inv)
    }
    if ($value -lt 0) { $faultsPerSecondOk = $false }
}
$columnsDetail = ''
if (-not $columnsOk -and $samples.Count -gt 0) { $columnsDetail = ($samples[0].PSObject.Properties.Name -join ',') }
Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
Add-Check $s 'CSV создан' (Test-Path $csv) $csv
Add-Check $s 'Итоговый CSV с временем выполнения создан' (Test-Path $summaryCsv) $summaryCsv
Add-Check $s 'График Working Set/Private создан' (Test-Path $chartSvg) $chartSvg
Add-Check $s 'Время, код завершения и число замеров записаны корректно' $runSummaryOk $(if ($runSummary) { "duration=$($runSummary.elapsed_seconds)s exit=$($runSummary.exit_code) samples=$($runSummary.sample_count)" } else { 'summary missing' })
Add-Check $s 'Заголовок CSV совпадает с ожидаемым' $columnsOk $columnsDetail
Add-Check $s 'Не менее 3 замеров за 3 с при интервале 500 мс' ($samples.Count -ge 3) "samples=$($samples.Count)"
Add-Check $s 'Все значения памяти положительны, потоков >= 1' $numericOk ''
Add-Check $s 'Суммарные page faults не убывают' $faultsNonDecreasing ''
Add-Check $s 'faults_per_sec неотрицателен' $faultsPerSecondOk ''
Add-Check $s 'System-метрики корректны (pagefile, Available, Commit, Load)' $systemOk ''
Add-Check $s 'Метки времени не убывают' $increasing ''
$maxWs = ($samples | Measure-Object -Property working_set_bytes -Maximum).Maximum
$peakWs = ($samples | Measure-Object -Property peak_working_set_bytes -Maximum).Maximum
Add-Check $s 'Peak Working Set >= текущего максимума' ([long]$peakWs -ge [long]$maxWs) "peak=$peakWs ws=$maxWs"
$interleaved = @($r.Stdout -split "`r?`n" | Where-Object { $_ -match '^PID=' })
Add-Check $s 'Вывод теста не смешан с таблицей' ($interleaved.Count -eq 0) "interleaved=$($interleaved.Count)"
Add-Check $s 'Профайлер завершился после теста (2.5-10 с)' ($r.Elapsed -ge 2.5 -and $r.Elapsed -le 10) ('{0:F2} s' -f $r.Elapsed)
Add-Check $s 'Сообщение о завершении тестовой программы' ($r.Stdout -match 'Профилирование остановлено') ''
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S3
$s = New-Scenario 'S3' 'Соблюдение интервала 1000 мс'
$csv = Join-Path $OutDir 'interval.csv'
Remove-Item $csv -ErrorAction SilentlyContinue
$r = Invoke-Profiler @($prof, $target, '--mb', '32', '--duration', '4', '--threads', '1', '--interval-ms', '1000', '--output', $csv) -TimeoutSec 30
$samples = Load-Samples $csv
$gaps = Get-TimeGaps $samples
$meanGap = 0
if ($gaps.Count -gt 0) { $meanGap = ($gaps | Measure-Object -Average).Average }
Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
Add-Check $s 'Число замеров 2-6 за 4 с' ($samples.Count -ge 2 -and $samples.Count -le 6) "samples=$($samples.Count)"
Add-Check $s 'Средний интервал 0.75-1.25 с' ($meanGap -ge 0.75 -and $meanGap -le 1.25) ('{0:F2} s' -f $meanGap)
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S4
$s = New-Scenario 'S4' 'Учёт выделенной памяти: 256 МиБ'
$csv = Join-Path $OutDir 'memory.csv'
Remove-Item $csv -ErrorAction SilentlyContinue
$r = Invoke-Profiler @($prof, $target, '--mb', '256', '--duration', '2', '--threads', '1', '--interval-ms', '400', '--output', $csv) -TimeoutSec 30
$samples = Load-Samples $csv
$maxPrivate = 0
$maxWs = 0
if ($samples.Count -gt 0) {
    $maxPrivate = [long]($samples | Measure-Object -Property private_bytes -Maximum).Maximum
    $maxWs = [long]($samples | Measure-Object -Property working_set_bytes -Maximum).Maximum
}
Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
Add-Check $s 'Private Bytes >= 230 МиБ' ($maxPrivate -ge 230MB) (Format-MiB $maxPrivate)
Add-Check $s 'Working Set >= 180 МиБ' ($maxWs -ge 180MB) (Format-MiB $maxWs)
Add-Check $s 'Есть хотя бы один замер' ($samples.Count -ge 1) "samples=$($samples.Count)"
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S5
$s = New-Scenario 'S5' 'Многопоточность: 4 рабочих потока'
$csv = Join-Path $OutDir 'threads.csv'
Remove-Item $csv -ErrorAction SilentlyContinue
$r = Invoke-Profiler @($prof, $target, '--mb', '64', '--duration', '3', '--threads', '4', '--interval-ms', '500', '--output', $csv) -TimeoutSec 30
$samples = Load-Samples $csv
$maxThreads = 0
if ($samples.Count -gt 0) { $maxThreads = [int]($samples | Measure-Object -Property threads -Maximum).Maximum }
Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
Add-Check $s 'Максимум потоков >= 5 (главный + 4 рабочих)' ($maxThreads -ge 5) "maxThreads=$maxThreads"
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S6
$s = New-Scenario 'S6' 'Ошибочный путь к тестовой программе'
$r = Invoke-Profiler @($prof, (Join-Path $root 'no-such-program.exe')) -TimeoutSec 20
Add-Check $s 'Код возврата 1' ($r.ExitCode -eq 1) "exit=$($r.ExitCode)"
Add-Check $s 'Сообщение об ошибке в stderr' (-not [string]::IsNullOrWhiteSpace($r.Stderr)) $r.Stderr.Trim()
Add-Check $s 'Нет необработанного исключения' ($r.Stderr -notmatch 'Unhandled exception|Необработанное исключение') ''
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S7
# Повторяем несколько раз: быстрый тест завершается в момент опроса,
# это проверяет отсутствие гонки при чтении свойств уже завершившегося процесса.
$s = New-Scenario 'S7' 'Быстрое завершение цели с кодом 7 (5 повторов)'
$csv = Join-Path $OutDir 'exitcode.csv'
$okRuns = 0
$details = @()
for ($i = 1; $i -le 5; $i++) {
    Remove-Item $csv -ErrorAction SilentlyContinue
    $r = Invoke-Profiler @($prof, $target, '--mb', '16', '--duration', '1', '--threads', '1', '--exit-code', '7', '--interval-ms', '300', '--output', $csv) -TimeoutSec 20
    $ok = ($r.ExitCode -eq 0) -and ($r.Stdout -match 'кодом\s+7\b') -and (Test-Path $csv)
    if ($ok) { $okRuns++ } else { $details += "run ${i}: exit=$($r.ExitCode), stderr=$($r.Stderr.Trim())" }
}
Add-Check $s 'Все 5 запусков: профайлер завершился с 0 и отразил код теста 7, CSV создан' ($okRuns -eq 5) "$okRuns/5 $(($details -join '; '))"
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S8
$s = New-Scenario 'S8' 'Длительный прогон: 8 с, интервал 250 мс'
$csv = Join-Path $OutDir 'long.csv'
Remove-Item $csv -ErrorAction SilentlyContinue
$r = Invoke-Profiler @($prof, $target, '--mb', '32', '--duration', '8', '--threads', '2', '--interval-ms', '250', '--output', $csv) -TimeoutSec 25
$samples = Load-Samples $csv
Add-Check $s 'Нет тайм-аута/зависания' (-not $r.TimedOut) ('elapsed={0:F2} s' -f $r.Elapsed)
Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
Add-Check $s 'Не менее 20 замеров' ($samples.Count -ge 20) "samples=$($samples.Count)"
Add-Check $s 'Завершение в пределах 7.5-15 с' ($r.Elapsed -ge 7.5 -and $r.Elapsed -le 15) ('{0:F2} s' -f $r.Elapsed)
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S9
$s = New-Scenario 'S9' 'Работа без CSV (только консоль)'
$r = Invoke-Profiler @($prof, $target, '--mb', '16', '--duration', '2', '--threads', '1', '--interval-ms', '500') -TimeoutSec 20
$tableRows = @($r.Stdout -split "`r?`n" | Where-Object { $_ -match '^\d{2}:\d{2}:\d{2}\s' })
Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
Add-Check $s 'Таблица выводится в консоль' ($tableRows.Count -ge 1) "rows=$($tableRows.Count)"
Add-Check $s 'Строка о CSV отсутствует' ($r.Stdout -notmatch 'CSV-отчёт') ''
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S10
$s = New-Scenario 'S10' 'Сборка и запуск x86'
$buildOk = $buildStatus['Release-x86']
Add-Check $s 'Сборка Release x86 успешна' $buildOk ''
if ($buildOk) {
    $prof86 = Get-ProfilerPath 'Release' 'x86'
    $target86 = Get-TargetPath 'Release' 'x86'
    $dotnet86 = 'C:\Program Files (x86)\dotnet\dotnet.exe'
    if (-not (Test-Path $dotnet86)) {
        Add-Check $s 'Запуск x86 (пропущено: нет x86-хоста dotnet)' $true 'SKIP'
    }
    else {
        $r = Invoke-Profiler @($prof86, $target86, '--mb', '32', '--duration', '2', '--threads', '1', '--interval-ms', '500') -TimeoutSec 30 -DotnetPath $dotnet86
        $rows = @($r.Stdout -split "`r?`n" | Where-Object { $_ -match '^\d{2}:\d{2}:\d{2}\s' })
        Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) ("exit=$($r.ExitCode); stderr=$($r.Stderr.Trim())")
        Add-Check $s 'Метрики выводятся (>= 1 замер)' ($rows.Count -ge 1) "rows=$($rows.Count)"
    }
}
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S11
$s = New-Scenario 'S11' 'Сборка Debug x64 и запуск'
Add-Check $s 'Сборка Debug x64 успешна' ($buildStatus['Debug-x64']) ''
if ($buildStatus['Debug-x64']) {
    $profDbg = Get-ProfilerPath 'Debug' 'x64'
    $targetDbg = Get-TargetPath 'Debug' 'x64'
    $csv = Join-Path $OutDir 'debug.csv'
    Remove-Item $csv -ErrorAction SilentlyContinue
    $r = Invoke-Profiler @($profDbg, $targetDbg, '--mb', '16', '--duration', '2', '--threads', '1', '--interval-ms', '500', '--output', $csv) -TimeoutSec 25
    $samples = Load-Samples $csv
    Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
    Add-Check $s 'CSV заполнен' ($samples.Count -ge 1) "samples=$($samples.Count)"
}
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S12
$s = New-Scenario 'S12' 'Системные метрики и page faults под нагрузкой 256 МиБ'
$csv = Join-Path $OutDir 'system.csv'
Remove-Item $csv -ErrorAction SilentlyContinue
$r = Invoke-Profiler @($prof, $target, '--mb', '256', '--duration', '3', '--threads', '1', '--interval-ms', '500', '--output', $csv) -TimeoutSec 30
$samples = Load-Samples $csv
$minFaults = 0; $maxFaults = 0; $maxFaultsPerSecond = 0; $maxPagefile = 0
$commitOk = $true
if ($samples.Count -gt 0) {
    $minFaults = [long]($samples | Measure-Object -Property page_faults_total -Minimum).Minimum
    $maxFaults = [long]($samples | Measure-Object -Property page_faults_total -Maximum).Maximum
    $maxPagefile = [long]($samples | Measure-Object -Property pagefile_bytes -Maximum).Maximum
    foreach ($row in $samples) {
        if (-not [string]::IsNullOrEmpty($row.faults_per_sec)) {
            $v = [double]::Parse($row.faults_per_sec, $Inv)
            if ($v -gt $maxFaultsPerSecond) { $maxFaultsPerSecond = $v }
        }
        if (-not ([long]$row.commit_total_bytes -gt 0 -and [long]$row.commit_total_bytes -le [long]$row.commit_limit_bytes)) { $commitOk = $false }
    }
}
Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
Add-Check $s 'Не менее 2 замеров' ($samples.Count -ge 2) "samples=$($samples.Count)"
Add-Check $s 'Page faults растут при выделении 256 МиБ' ($maxFaults -gt $minFaults) "min=$minFaults max=$maxFaults"
Add-Check $s 'Есть всплеск faults/sec (> 1000)' ($maxFaultsPerSecond -gt 1000) ('{0:F1}/s' -f $maxFaultsPerSecond)
Add-Check $s 'Pagefile процесса задействован (> 0)' ($maxPagefile -gt 0) (Format-MiB $maxPagefile)
Add-Check $s 'Commit Total в пределах Commit Limit' $commitOk ''
Add-Check $s 'Печатается сводка по системе' ($r.Stdout -match 'Сводка по процессу и системе') ''
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S13
$s = New-Scenario 'S13' 'Неверное значение --interval-ms'
$r = Invoke-Profiler @($prof, $target, '--interval-ms', 'abc') -TimeoutSec 20
Add-Check $s 'Код возврата 2' ($r.ExitCode -eq 2) "exit=$($r.ExitCode)"
Add-Check $s 'Понятное сообщение об ошибке' ($r.Stderr -match '--interval-ms') $r.Stderr.Trim()
Add-Check $s 'Нет необработанного исключения' ($r.Stderr -notmatch 'Unhandled exception|Необработанное исключение') ''
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S14
$s = New-Scenario 'S14' 'Диагностика утечки памяти'
$csv = Join-Path $OutDir 'leak.csv'
Remove-Item $csv -ErrorAction SilentlyContinue
$r = Invoke-Profiler @($prof, $target, '--mode', 'leak', '--leak-mb', '24', '--duration', '6', '--interval-ms', '500', '--output', $csv) -TimeoutSec 30
$samples = Load-Samples $csv
$growth = 0
if ($samples.Count -ge 3) { $growth = [long]$samples[-1].private_bytes - [long]$samples[1].private_bytes }
Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
Add-Check $s 'Профайлер сообщает о возможной утечке' ($r.Stdout -match 'Возможная утечка') ''
Add-Check $s 'Private вырос не менее чем на 64 МиБ' ($growth -ge 64MB) (Format-MiB $growth)
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S15
$s = New-Scenario 'S15' 'Стабильная нагрузка: ложных утечек нет'
$r = Invoke-Profiler @($prof, $target, '--mode', 'steady', '--mb', '64', '--duration', '4', '--interval-ms', '500') -TimeoutSec 30
Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
Add-Check $s 'Утечка не обнаружена' ($r.Stdout -notmatch 'Возможная утечка') ''
Add-Check $s 'Выведено «патологии не обнаружены»' ($r.Stdout -match 'не обнаружены') ''
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- S16
$s = New-Scenario 'S16' 'Churn: нет ложных срабатываний диагностики'
$r = Invoke-Profiler @($prof, $target, '--mode', 'churn', '--chunk-mb', '32', '--duration', '4', '--interval-ms', '500') -TimeoutSec 30
Add-Check $s 'Код возврата 0' ($r.ExitCode -eq 0) "exit=$($r.ExitCode)"
Add-Check $s 'Нет утечки/thrashing/давления' ($r.Stdout -notmatch 'Возможная утечка|thrashing|Признаки давления') ''
Add-Check $s 'Выведено «патологии не обнаружены»' ($r.Stdout -match 'не обнаружены') ''
[void]$scenarios.Add($s)

# ---------------------------------------------------------------- report
$totalChecks = 0
$failedChecks = 0
foreach ($sc in $scenarios) {
    $totalChecks += $sc.Checks.Count
    $failedChecks += @($sc.Checks | Where-Object { -not $_.Ok }).Count
}

Write-Host ''
Write-Host '=============== РЕЗУЛЬТАТЫ ===============' -ForegroundColor Cyan
foreach ($sc in $scenarios) {
    $failed = @($sc.Checks | Where-Object { -not $_.Ok })
    $status = if ($failed.Count -eq 0) { 'PASS' } else { 'FAIL' }
    $color = if ($failed.Count -eq 0) { 'Green' } else { 'Red' }
    Write-Host ("[{0}] {1,-6} {2}" -f $sc.Id, $status, $sc.Name) -ForegroundColor $color
    foreach ($c in $sc.Checks) {
        $mark = if ($c.Ok) { '  ok  ' } else { ' fail ' }
        $cColor = if ($c.Ok) { 'DarkGray' } else { 'Red' }
        $detail = if ($c.Detail) { " -> $($c.Detail)" } else { '' }
        Write-Host ("       {0} {1}{2}" -f $mark, $c.Criterion, $detail) -ForegroundColor $cColor
    }
}
Write-Host ''
$summary = "Проверок: $totalChecks, успешно: $($totalChecks - $failedChecks), провалено: $failedChecks"
if ($failedChecks -eq 0) { Write-Host "ИТОГ: PASS. $summary" -ForegroundColor Green }
else { Write-Host "ИТОГ: FAIL. $summary" -ForegroundColor Red }

# ---------------------------------------------------------------- hygiene
# Раннер обязан писать всё только в $OutDir (по умолчанию tests/results).
# Если в корне появились посторонние файлы — это ошибка в самом раннере.
$unexpected = @(Get-ChildItem -Force -LiteralPath $root |
    Where-Object {
        -not $_.Name.StartsWith('.') -and
        $_.Name -ne 'README.md' -and
        $_.Name -ne 'src' -and
        $_.Name -ne 'tests' -and
        $_.Extension -ne '.slnx'
    } |
    Select-Object -ExpandProperty Name)
if ($unexpected.Count -gt 0) {
    Write-Host ''
    Write-Host 'ВНИМАНИЕ: в корне проекта появились посторонние файлы:' -ForegroundColor Yellow
    foreach ($n in $unexpected) { Write-Host "  $n" -ForegroundColor Yellow }
    Write-Host "Результаты должны писаться только в $OutDir" -ForegroundColor Yellow
}

$md = New-Object System.Text.StringBuilder
[void]$md.AppendLine('# Отчёт о тестировании профайлера виртуальной памяти')
[void]$md.AppendLine('')
[void]$md.AppendLine("Дата: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')")
[void]$md.AppendLine("Платформа: $([Environment]::OSVersion.VersionString), .NET SDK $(dotnet --version)")
[void]$md.AppendLine('')
[void]$md.AppendLine('| Сценарий | Проверка | Статус | Детали |')
[void]$md.AppendLine('|---|---|---|---|')
foreach ($sc in $scenarios) {
    foreach ($c in $sc.Checks) {
        $status = if ($c.Ok) { 'PASS' } else { 'FAIL' }
        $detail = ($c.Detail -replace '\|', '\|') -replace "`r?`n", ' '
        [void]$md.AppendLine("| $($sc.Id) $($sc.Name) | $($c.Criterion) | $status | $detail |")
    }
}
[void]$md.AppendLine('')
[void]$md.AppendLine("**Итог:** $summary")
if ($unexpected.Count -eq 0) {
    [void]$md.AppendLine('')
    [void]$md.AppendLine('**Корень проекта:** посторонних файлов нет.')
} else {
    [void]$md.AppendLine('')
    [void]$md.AppendLine("**Корень проекта:** посторонние файлы: $($unexpected -join ', ').")
}
$reportPath = Join-Path $OutDir 'report.md'
[System.IO.File]::WriteAllText($reportPath, $md.ToString(), (New-Object System.Text.UTF8Encoding $true))
Write-Host "Отчёт: $reportPath"

if ($failedChecks -gt 0) { exit 1 }
exit 0
