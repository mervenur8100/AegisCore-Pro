using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace DriverGuard.Services;

public record CommandResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut = false)
{
    public bool Success => ExitCode == 0 && !TimedOut;
}

public static class SafeCommandRunner
{
    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool RestartAsAdministrator()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return false;

            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(startInfo);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<CommandResult> RunPowerShellAsync(string script, int timeoutMs = 60000, CancellationToken ct = default)
    {
        // Write UTF-8 with BOM to a temporary .ps1 file so large scripts never hit Windows' 32KB command-line limit
        var wrapped = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; $OutputEncoding = [System.Text.Encoding]::UTF8;\r\n" + script;
        var tempFile = Path.Combine(Path.GetTempPath(), $"aegiscore_{Guid.NewGuid():N}.ps1");
        try
        {
            await File.WriteAllTextAsync(tempFile, wrapped, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct);
            return await RunProcessAsync(
                "powershell.exe",
                ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", tempFile],
                timeoutMs,
                ct);
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    public static async Task<CommandResult> RunProcessAsync(
        string fileName,
        IEnumerable<string> arguments,
        int timeoutMs = 60000,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        }
        catch (Exception ex)
        {
            return new CommandResult(-1, string.Empty, ex.Message);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            return new CommandResult(process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            return new CommandResult(-1, string.Empty, "İşlem zaman aşımına uğradı veya iptal edildi.", TimedOut: true);
        }
    }

    /// <summary>
    /// Runs a command completely invisibly in a hidden background CMD session (CreateNoWindow = true)
    /// while streaming every clean stdout/stderr line live to the in-app Cyber-Glass terminal.
    /// </summary>
    public static async Task<CommandResult> RunHiddenCmdStreamingAsync(
        string cmdCommand,
        Action<string>? onOutputLine = null,
        int timeoutMs = 240000,
        CancellationToken ct = default)
    {
        var tempBat = Path.Combine(Path.GetTempPath(), $"aegiscore_cmd_{Guid.NewGuid():N}.cmd");
        var batBody = $"@echo off\r\nchcp 65001 >nul\r\n{cmdCommand}\r\n";
        try
        {
            await File.WriteAllTextAsync(tempBat, batBody, new UTF8Encoding(false), ct);
            return await RunProcessStreamingAsync("cmd.exe", ["/c", tempBat], onOutputLine, timeoutMs, ct);
        }
        finally
        {
            try { if (File.Exists(tempBat)) File.Delete(tempBat); } catch { }
        }
    }

    public static async Task<CommandResult> RunProcessStreamingAsync(
        string fileName,
        IEnumerable<string> arguments,
        Action<string>? onOutputLine = null,
        int timeoutMs = 240000,
        CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        var stdoutSb = new StringBuilder();
        var stderrSb = new StringBuilder();
        object sync = new();

        void HandleLine(string? raw, bool isErr)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var cleaned = CleanConsoleLine(raw);
            if (string.IsNullOrWhiteSpace(cleaned) || cleaned.Length <= 2) return;
            lock (sync)
            {
                if (isErr) stderrSb.AppendLine(cleaned);
                else stdoutSb.AppendLine(cleaned);
            }
            onOutputLine?.Invoke(cleaned);
        }

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => HandleLine(e.Data, false);
        process.ErrorDataReceived += (_, e) => HandleLine(e.Data, true);

        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        }
        catch (Exception ex)
        {
            return new CommandResult(-1, string.Empty, ex.Message);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
            lock (sync)
            {
                return new CommandResult(process.ExitCode, stdoutSb.ToString(), stderrSb.ToString());
            }
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            return new CommandResult(-1, stdoutSb.ToString(), "İşlem zaman aşımına uğradı veya iptal edildi.", TimedOut: true);
        }
    }

    /// <summary>
    /// Opens an interactive visible Windows CMD window (optionally elevated as Administrator) for stubborn
    /// installers that require interactive license/UAC confirmation.
    /// </summary>
    public static bool LaunchVisibleCmdWindow(string title, IEnumerable<string> commands, bool asAdmin = false)
    {
        try
        {
            var tempBat = Path.Combine(Path.GetTempPath(), $"aegiscore_interactive_{DateTime.Now:HHmmss}.cmd");
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("chcp 65001 >nul");
            sb.AppendLine($"title AegisCore Pro — {title}");
            sb.AppendLine("color 0B");
            sb.AppendLine($"echo ============================================================");
            sb.AppendLine($"echo   AegisCore Pro — Canli CMD Guncelleme Oturumu");
            sb.AppendLine($"echo ============================================================");
            sb.AppendLine("echo.");
            foreach (var cmd in commands)
            {
                sb.AppendLine($"echo ^> {cmd}");
                sb.AppendLine(cmd);
                sb.AppendLine("echo.");
            }
            sb.AppendLine("echo ============================================================");
            sb.AppendLine("echo   Islem tamamlandi. Bu pencereyi kapatabilirsiniz.");
            sb.AppendLine("echo ============================================================");
            sb.AppendLine("pause");

            File.WriteAllText(tempBat, sb.ToString(), new UTF8Encoding(false));

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{tempBat}\"",
                UseShellExecute = true
            };
            if (asAdmin) psi.Verb = "runas";
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string CleanConsoleLine(string raw)
    {
        // Strip ANSI escape sequences and spinner characters (\, |, /, -)
        var noAnsi = Regex.Replace(raw, @"\x1B\[[0-9;]*[a-zA-Z]", "");
        var trimmed = noAnsi.Replace("\r", "").Replace("\b", "").Trim();
        if (trimmed is "-" or "\\" or "|" or "/") return "";
        return trimmed;
    }
}
