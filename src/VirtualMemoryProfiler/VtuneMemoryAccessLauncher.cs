using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace VirtualMemoryProfiler;

/// <summary>Запускает целевой процесс под Intel VTune Memory Access.</summary>
internal static class VtuneMemoryAccessLauncher
{
    public static int Run(string targetPath, IReadOnlyList<string> targetArgs, string resultDirectory)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Intel VTune Memory Access поддерживается здесь только на Windows.");

        string vtunePath = FindVtune();
        string resultPath = Path.GetFullPath(resultDirectory);
        if (Directory.Exists(resultPath) || File.Exists(resultPath))
            throw new IOException($"Папка результата VTune уже существует: {resultPath}");

        string? parent = Path.GetDirectoryName(resultPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var vtuneArgs = new List<string>
        {
            "-collect", "memory-access",
            "-result-dir", resultPath,
            "--"
        };

        string fullTarget = Path.GetFullPath(targetPath);
        if (fullTarget.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            vtuneArgs.Add(GetDotnetHost());
            vtuneArgs.Add(fullTarget);
        }
        else
        {
            vtuneArgs.Add(fullTarget);
        }
        vtuneArgs.AddRange(targetArgs);

        var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var principal = new System.Security.Principal.WindowsPrincipal(identity);
        bool isAdministrator = principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

        var startInfo = new ProcessStartInfo(vtunePath)
        {
            WorkingDirectory = Environment.CurrentDirectory,
            UseShellExecute = !isAdministrator,
            CreateNoWindow = false
        };

        if (isAdministrator)
        {
            foreach (string arg in vtuneArgs)
                startInfo.ArgumentList.Add(arg);
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardError = true;
        }
        else
        {
            // Memory Access uses hardware sampling drivers. Elevate VTune, not the
            // profiler; Windows will ask the user to approve the UAC prompt.
            startInfo.Verb = "runas";
            startInfo.Arguments = string.Join(" ", vtuneArgs.Select(QuoteWindowsArgument));
        }

        Console.WriteLine("Режим Intel VTune Memory Access");
        Console.WriteLine($"VTune             : {vtunePath}");
        Console.WriteLine($"Результат VTune   : {resultPath}");
        if (!isAdministrator)
            Console.WriteLine("Подтвердите запрос UAC, чтобы VTune запустился с правами для аппаратных счётчиков.");

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Не удалось запустить Intel VTune.");

        if (isAdministrator)
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            process.WaitForExit();

            if (!string.IsNullOrWhiteSpace(stdout.Result))
                Console.Write(stdout.Result);
            if (!string.IsNullOrWhiteSpace(stderr.Result))
                Console.Error.Write(stderr.Result);
        }
        else
        {
            process.WaitForExit();
        }

        Console.WriteLine($"VTune завершился с кодом {process.ExitCode}.");
        if (process.ExitCode == 0)
            Console.WriteLine($"Отчёт VTune сохранён в: {resultPath}");
        return process.ExitCode;
    }

    private static string FindVtune()
    {
        var candidates = new List<string>();
        string? configured = Environment.GetEnvironmentVariable("VTUNE_CLI_PATH");
        if (!string.IsNullOrWhiteSpace(configured))
            candidates.Add(configured);

        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        candidates.Add(Path.Combine(programFilesX86, "Intel", "oneAPI", "vtune", "latest", "bin64", "vtune.exe"));
        candidates.Add(Path.Combine(programFiles, "Intel", "oneAPI", "vtune", "latest", "bin64", "vtune.exe"));

        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate = Path.Combine(directory, "vtune.exe");
            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException(
            "Не найден Intel VTune CLI. Установите VTune или задайте переменную VTUNE_CLI_PATH.");
    }

    private static string GetDotnetHost()
    {
        string? host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(host) && File.Exists(host))
            return host;

        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            return processPath;

        return "dotnet";
    }

    private static string QuoteWindowsArgument(string arg)
    {
        if (arg.Length > 0 && !arg.Any(char.IsWhiteSpace) && !arg.Contains('"'))
            return arg;

        var quoted = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                quoted.Append('\\', backslashes * 2 + 1);
                quoted.Append('"');
                backslashes = 0;
                continue;
            }

            quoted.Append('\\', backslashes);
            quoted.Append(c);
            backslashes = 0;
        }

        quoted.Append('\\', backslashes * 2);
        quoted.Append('"');
        return quoted.ToString();
    }
}
