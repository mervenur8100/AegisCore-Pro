using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DriverGuard.Services;

public class ProcessUsageItem
{
    public int ProcessId { get; set; }
    public string ProcessName { get; set; } = "";
    public string WindowTitle { get; set; } = "";
    public double CpuPercent { get; set; }
    public double RamMb { get; set; }
    public double IoKbps { get; set; }
    public string Category { get; set; } = "Uygulama";
    public bool IsBloatware { get; set; }
    public bool IsProtected { get; set; }
    public bool IsCryptoOrAnomaly { get; set; }
    public string AnomalyReason { get; set; } = "";
    public string ExecutablePath { get; set; } = "";

    public string DisplayName => string.IsNullOrWhiteSpace(WindowTitle) ? ProcessName : $"{ProcessName} — {WindowTitle}";
    public string CpuText => $"%{CpuPercent:F1}";
    public string RamText => RamMb >= 1024 ? $"{RamMb / 1024.0:F2} GB" : $"{RamMb:F0} MB";
    public string IoText => IoKbps >= 1024 ? $"{IoKbps / 1024.0:F2} MB/s" : $"{IoKbps:F0} KB/s";
    public double CpuHeatPercent => Math.Clamp(CpuPercent * 1.8, 0, 100);
    public double RamHeatPercent => Math.Clamp(RamMb / 16.0, 2, 100);
}

public record BloatCleanResult(int ClosedCount, List<string> ClosedNames, double FreedMb, string Message);

public class ProcessMonitorService(AuditLogService audit, SystemOptimizerService optimizer)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS lpIoCounters);

    private static readonly HashSet<string> ProtectedSystemProcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "svchost", "dwm", "fontdrvhost", "Memory Compression",
        "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray",
        "audiodg", "explorer", "ShellExperienceHost", "StartMenuExperienceHost",
        "TextInputHost", "ctfmon", "sihost", "taskhostw", "RuntimeBroker",
        "AegisCore", "DriverGuard"
    };

    private static readonly string[] KnownCryptoMinerKeywords =
    [
        "xmrig", "minerd", "ethminer", "nbminer", "lolminer", "gminer",
        "phoenixminer", "t-rex", "kawpow", "nanominer", "teamredminer",
        "cpuminer", "cryptonight", "nicehash", "monerod"
    ];

    // Safe-to-close non-essential Windows widgets, background telemetry/companion & bloat apps
    private static readonly HashSet<string> UnnecessaryWindowsApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "Widgets", "WidgetService", "PhoneExperienceHost", "YourPhone", "YourPhoneServer",
        "XboxPcApp", "XboxPcAppFT", "XboxApp", "GameBar", "GameBarFTServer", "GamingServicesUI",
        "ms-teams", "Teams", "OneDrive", "Cortana", "Copilot", "Microsoft.Copilot",
        "EdgeUpdate", "MicrosoftEdgeUpdate", "Skype", "SkypeApp", "SkypeBackgroundHost",
        "Clipchamp", "Solitaire", "Microsoft.Photos", "Video.UI", "Music.UI",
        "BingNews", "BingWeather", "PeopleExperienceHost", "FeedbackHub",
        "CalculatorApp", "Maps", "ScreenClippingHost", "CrossDeviceService",
        "AdobeUpdateService", "CCXProcess", "CCLibrary", "CoreSync", "armsvc"
    };

    private readonly Dictionary<int, (TimeSpan cpu, ulong ioBytes, DateTime time)> _prevSamples = [];
    private readonly int _logicalCores = Math.Max(1, Environment.ProcessorCount);

    public Task<List<ProcessUsageItem>> SampleProcessesAsync(string sortBy = "RAM", string search = "")
    {
        return Task.Run(() =>
        {
            var now = DateTime.UtcNow;
            var items = new List<ProcessUsageItem>();
            var activePids = new HashSet<int>();

            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (proc.Id <= 4) continue;
                    activePids.Add(proc.Id);

                    var name = proc.ProcessName;
                    var ramMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                    double cpuPct = 0;
                    double ioKbps = 0;

                    TimeSpan curCpu = TimeSpan.Zero;
                    try { curCpu = proc.TotalProcessorTime; } catch { }

                    ulong curIo = 0;
                    try
                    {
                        if (GetProcessIoCounters(proc.Handle, out var counters))
                            curIo = counters.ReadTransferCount + counters.WriteTransferCount + counters.OtherTransferCount;
                    }
                    catch { }

                    if (_prevSamples.TryGetValue(proc.Id, out var prev))
                    {
                        var elapsedMs = Math.Max(100, (now - prev.time).TotalMilliseconds);
                        var cpuMs = (curCpu - prev.cpu).TotalMilliseconds;
                        if (cpuMs > 0)
                            cpuPct = Math.Clamp((cpuMs / (elapsedMs * _logicalCores)) * 100.0, 0, 100);

                        if (curIo >= prev.ioBytes)
                            ioKbps = ((curIo - prev.ioBytes) / 1024.0) / (elapsedMs / 1000.0);
                    }

                    _prevSamples[proc.Id] = (curCpu, curIo, now);

                    bool isProtected = ProtectedSystemProcs.Contains(name);
                    bool isBloat = !isProtected && UnnecessaryWindowsApps.Contains(name);
                    string title = "";
                    try { title = proc.MainWindowTitle ?? ""; } catch { }

                    bool isMinerKeyword = KnownCryptoMinerKeywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase));
                    string exePath = "";
                    if (!isProtected && (isMinerKeyword || cpuPct >= 14.0))
                    {
                        try { exePath = proc.MainModule?.FileName ?? ""; } catch { }
                    }

                    bool isTempPath = !string.IsNullOrWhiteSpace(exePath) &&
                                      (exePath.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase) ||
                                       exePath.Contains(@"\AppData\Local\Temp", StringComparison.OrdinalIgnoreCase));
                    bool isHighHiddenLoad = !isProtected && string.IsNullOrWhiteSpace(title) && cpuPct >= 42.0;
                    bool isAnomaly = isMinerKeyword || (isTempPath && cpuPct >= 14.0) || isHighHiddenLoad;

                    string anomalyNote = isMinerKeyword
                        ? "Şüpheli Kripto Madenci İmzası!"
                        : (isTempPath && cpuPct >= 14.0
                            ? $"Geçici klasörden (%TEMP%) yüksek CPU yükü (%{cpuPct:F0})"
                            : (isHighHiddenLoad ? $"Penceresiz arka plan sürecinde anormal CPU yükü (%{cpuPct:F0})" : ""));

                    if (!string.IsNullOrWhiteSpace(search) &&
                        !name.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                        !title.Contains(search, StringComparison.OrdinalIgnoreCase))
                        continue;

                    items.Add(new ProcessUsageItem
                    {
                        ProcessId = proc.Id,
                        ProcessName = name,
                        WindowTitle = title.Length > 45 ? title[..45] + "..." : title,
                        CpuPercent = Math.Round(cpuPct, 1),
                        RamMb = Math.Round(ramMb, 1),
                        IoKbps = Math.Round(ioKbps, 1),
                        IsProtected = isProtected,
                        IsBloatware = isBloat,
                        IsCryptoOrAnomaly = isAnomaly,
                        AnomalyReason = anomalyNote,
                        ExecutablePath = exePath,
                        Category = isAnomaly ? "Kripto / Anormal Yük" : (isBloat ? "Gereksiz Arka Plan" : (isProtected ? "Sistem (Korumalı)" : "Uygulama"))
                    });
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }

            // Cleanup exited PIDs from sample cache
            foreach (var oldPid in _prevSamples.Keys.Where(k => !activePids.Contains(k)).ToList())
                _prevSamples.Remove(oldPid);

            IEnumerable<ProcessUsageItem> ordered = sortBy switch
            {
                "CPU" => items.OrderByDescending(x => x.CpuPercent).ThenByDescending(x => x.RamMb),
                "IO" => items.OrderByDescending(x => x.IoKbps).ThenByDescending(x => x.RamMb),
                "Bloat" => items.OrderByDescending(x => x.IsBloatware).ThenByDescending(x => x.RamMb),
                "Anomaly" => items.OrderByDescending(x => x.IsCryptoOrAnomaly).ThenByDescending(x => x.CpuPercent),
                _ => items.OrderByDescending(x => x.RamMb).ThenByDescending(x => x.CpuPercent)
            };

            return ordered.Take(65).ToList();
        });
    }

    public (bool success, string message) CloseProcessSafely(ProcessUsageItem item)
    {
        if (item.IsProtected || ProtectedSystemProcs.Contains(item.ProcessName))
            return (false, $"'{item.ProcessName}' kritik bir Windows sistem sürecidir ve güvenlik gereği kapatılamaz.");

        try
        {
            using var proc = Process.GetProcessById(item.ProcessId);
            proc.Kill(entireProcessTree: false);
            audit.Log("Kaynak Monitörü", $"Uygulama kapatıldı: {item.ProcessName} (PID {item.ProcessId})", "Başarılı",
                $"Serbest kalan RAM: ~{item.RamText}");
            return (true, $"'{item.ProcessName}' başarıyla kapatıldı (~{item.RamText} bellek boşaltıldı).");
        }
        catch (Exception ex)
        {
            return (false, $"'{item.ProcessName}' kapatılamadı (zaten kapanmış veya Yönetici izni gerekiyor olabilir): {ex.Message}");
        }
    }

    /// <summary>
    /// 1-click Turbo Boost: safely closes all running unnecessary Windows widgets/bloatware background apps
    /// without touching critical OS processes, then trims idle RAM working sets.
    /// </summary>
    public async Task<BloatCleanResult> CloseUnnecessaryWindowsAppsAsync(CancellationToken ct = default)
    {
        var (beforeUsed, _, _) = SystemOptimizerService.GetLiveMemoryStatus();
        var closedNames = new List<string>();

        audit.Log("Tek Tuş Hızlandırma", "Gereksiz Windows arka plan uygulamaları kapatılıyor", "Bilgi");

        await Task.Run(() =>
        {
            foreach (var proc in Process.GetProcesses())
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    if (proc.Id <= 4) continue;
                    var name = proc.ProcessName;
                    if (ProtectedSystemProcs.Contains(name)) continue;
                    if (!UnnecessaryWindowsApps.Contains(name)) continue;

                    proc.Kill(entireProcessTree: false);
                    if (!closedNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                        closedNames.Add(name);
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }
        }, ct);

        // Also run safe RAM working-set relief immediately after closing bloatware!
        var ramRes = await optimizer.OptimizeRamSafeAsync(ct);
        var (afterUsed, _, _) = SystemOptimizerService.GetLiveMemoryStatus();
        var totalFreedMb = Math.Max(ramRes.FreedMb, Math.Max(0, (beforeUsed - afterUsed) * 1024.0));

        var msg = closedNames.Count > 0
            ? $"{closedNames.Count} gereksiz arka plan uygulaması kapatıldı ({string.Join(", ", closedNames.Take(6))}{(closedNames.Count > 6 ? "..." : "")}) ve toplam {totalFreedMb:F0} MB RAM serbest bırakıldı!"
            : $"Açık gereksiz Windows uygulaması bulunmadı; RAM optimizasyonu ile {totalFreedMb:F0} MB bellek rahatlatıldı.";

        audit.Log("Tek Tuş Hızlandırma", $"Tamamlandı: {closedNames.Count} uygulama kapatıldı, {totalFreedMb:F0} MB RAM açıldı", "Başarılı",
            string.Join(", ", closedNames));

        return new BloatCleanResult(closedNames.Count, closedNames, totalFreedMb, msg);
    }
}
