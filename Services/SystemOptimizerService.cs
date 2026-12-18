using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace DriverGuard.Services;

public enum PowerModeType
{
    PowerSaver,
    Balanced,
    HighPerformance,
    Custom
}

public record PowerPlanInfo(string Guid, string Name, PowerModeType Mode, bool IsActive);

public record RamOptimizationResult(
    bool Success,
    double BeforeUsedGb,
    double AfterUsedGb,
    double TotalRamGb,
    int TrimmedProcessCount,
    string Message)
{
    public double FreedMb => Math.Max(0, (BeforeUsedGb - AfterUsedGb) * 1024.0);
    public int BeforePercent => TotalRamGb > 0 ? (int)Math.Round((BeforeUsedGb / TotalRamGb) * 100) : 0;
    public int AfterPercent => TotalRamGb > 0 ? (int)Math.Round((AfterUsedGb / TotalRamGb) * 100) : 0;
}

public class SystemOptimizerService(AuditLogService audit)
{
    private const string GuidPowerSaver = "a1841308-3541-4fab-bc81-f71556f20b4a";
    private const string GuidBalanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string GuidHighPerf = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "svchost", "dwm", "fontdrvhost", "Memory Compression",
        "MsMpEng", "NisSrv", "SecurityHealthService", "audiodg", "DriverGuard"
    };

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    public static (double usedGb, double totalGb, int percent) GetLiveMemoryStatus()
    {
        var status = new MEMORYSTATUSEX();
        if (GlobalMemoryStatusEx(status) && status.ullTotalPhys > 0)
        {
            var totalGb = status.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            var availGb = status.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
            var usedGb = Math.Max(0, totalGb - availGb);
            return (Math.Round(usedGb, 2), Math.Round(totalGb, 2), (int)status.dwMemoryLoad);
        }
        return (0, 0, 0);
    }

    /// <summary>
    /// Safely trims idle working-set memory from user-mode processes using official psapi.dll EmptyWorkingSet.
    /// Never terminates any application and never touches protected OS kernel/system processes.
    /// </summary>
    public async Task<RamOptimizationResult> OptimizeRamSafeAsync(CancellationToken ct = default)
    {
        var (beforeUsed, totalGb, _) = GetLiveMemoryStatus();
        audit.Log("RAM Rahatlatma", "Güvenli çalışma kümesi (Working Set) optimizasyonu başlatıldı", "Bilgi",
            $"Başlangıç kullanımı: {beforeUsed:F2} / {totalGb:F1} GB");

        int trimmedCount = 0;

        await Task.Run(() =>
        {
            var currentPid = Environment.ProcessId;
            foreach (var proc in Process.GetProcesses())
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    if (proc.Id <= 4 || proc.Id == currentPid) continue;
                    if (ProtectedProcesses.Contains(proc.ProcessName)) continue;

                    // Only safely trim processes we have normal handle access to
                    if (EmptyWorkingSet(proc.Handle))
                    {
                        trimmedCount++;
                    }
                }
                catch
                {
                    // Skip processes without access (protected/elevated system processes) — completely safe
                }
                finally
                {
                    proc.Dispose();
                }
            }

            // Also compact our own managed heap
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }, ct);

        await Task.Delay(350, ct);
        var (afterUsed, _, _) = GetLiveMemoryStatus();
        var freedMb = Math.Max(0, (beforeUsed - afterUsed) * 1024.0);

        var msg = freedMb >= 10
            ? $"RAM güvenli şekilde rahatlatıldı: {freedMb:F0} MB bellek serbest bırakıldı ({trimmedCount} arka plan süreci optimize edildi, hiçbir program kapatılmadı)."
            : $"Bellek zaten dengeli durumda ({trimmedCount} süreç optimize edildi, hiçbir program kapatılmadı).";

        audit.Log("RAM Rahatlatma", $"Optimizasyon tamamlandı ({freedMb:F0} MB kazanım)", "Başarılı",
            $"Önce: {beforeUsed:F2} GB -> Sonra: {afterUsed:F2} GB | İşlenen süreç: {trimmedCount}");

        return new RamOptimizationResult(true, beforeUsed, afterUsed, totalGb, trimmedCount, msg);
    }

    public async Task<List<PowerPlanInfo>> GetPowerPlansAsync(CancellationToken ct = default)
    {
        var list = new List<PowerPlanInfo>();
        var cmd = await SafeCommandRunner.RunPowerShellAsync("chcp 65001 | Out-Null; powercfg /list", 15000, ct);
        if (!cmd.Success || string.IsNullOrWhiteSpace(cmd.StandardOutput))
            return list;

        var rx = new Regex(@"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s*\(([^)]+)\)(\s*\*?)");
        foreach (var line in cmd.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var m = rx.Match(line);
            if (!m.Success) continue;

            var guid = m.Groups[1].Value.ToLowerInvariant();
            var name = m.Groups[2].Value.Trim();
            var active = m.Groups[3].Value.Contains('*');

            var mode = ClassifyPowerMode(guid, name);
            list.Add(new PowerPlanInfo(guid, name, mode, active));
        }

        return list;
    }

    public async Task<(bool success, string activeName, string message)> SetPowerModeAsync(PowerModeType targetMode, CancellationToken ct = default)
    {
        var plans = await GetPowerPlansAsync(ct);

        // Find matching existing plan
        var match = plans.FirstOrDefault(p => p.Mode == targetMode);
        string targetGuid = match?.Guid ?? targetMode switch
        {
            PowerModeType.PowerSaver => GuidPowerSaver,
            PowerModeType.HighPerformance => GuidHighPerf,
            _ => GuidBalanced
        };

        var label = targetMode switch
        {
            PowerModeType.HighPerformance => "Yüksek Performans",
            PowerModeType.PowerSaver => "Güç Tasarrufu",
            _ => "Dengeli"
        };

        audit.Log("Güç Yönetimi", $"{label} moduna geçiliyor", "Bilgi", $"Plan GUID: {targetGuid}");

        var cmd = await SafeCommandRunner.RunProcessAsync("powercfg", ["/setactive", targetGuid], 15000, ct);

        // If High Performance or Power Saver plan is hidden on Modern Standby systems, try duplicating built-in scheme
        if (!cmd.Success && match == null)
        {
            var dupCmd = await SafeCommandRunner.RunProcessAsync("powercfg", ["/duplicatescheme", targetGuid], 15000, ct);
            if (dupCmd.Success)
            {
                var m = Regex.Match(dupCmd.StandardOutput, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                if (m.Success)
                {
                    targetGuid = m.Value;
                    cmd = await SafeCommandRunner.RunProcessAsync("powercfg", ["/setactive", targetGuid], 15000, ct);
                }
            }
        }

        if (cmd.Success)
        {
            audit.Log("Güç Yönetimi", $"{label} modu aktifleştirildi", "Başarılı", $"Aktif plan: {match?.Name ?? label}");
            return (true, match?.Name ?? label, $"Güç profili '{label}' olarak ayarlandı.");
        }

        // Graceful Modern Standby fallback: adjust Windows power overlay slider via powercfg /setacvalueindex or report clearly
        var err = string.IsNullOrWhiteSpace(cmd.StandardError) ? cmd.StandardOutput.Trim() : cmd.StandardError.Trim();
        audit.Log("Güç Yönetimi", $"{label} modu ayarlanamadı", "Uyarı", err);
        return (false, plans.FirstOrDefault(p => p.IsActive)?.Name ?? "Dengeli",
            $"Bu cihaz Modern Standby (S0) kullandığı için '{label}' planı Windows tarafından gizlenmiş olabilir.\nDetay: {err}");
    }

    private static PowerModeType ClassifyPowerMode(string guid, string name)
    {
        if (guid == GuidHighPerf || name.Contains("Yüksek", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("High", StringComparison.OrdinalIgnoreCase) || name.Contains("Nihai", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase) || name.Contains("Performans", StringComparison.OrdinalIgnoreCase))
            return PowerModeType.HighPerformance;

        if (guid == GuidPowerSaver || name.Contains("Tasarruf", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Saver", StringComparison.OrdinalIgnoreCase) || name.Contains("Eco", StringComparison.OrdinalIgnoreCase))
            return PowerModeType.PowerSaver;

        if (guid == GuidBalanced || name.Contains("Dengeli", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Balanced", StringComparison.OrdinalIgnoreCase))
            return PowerModeType.Balanced;

        return PowerModeType.Custom;
    }
}
