using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using DriverGuard.Models;
using Microsoft.Win32;

namespace DriverGuard.Services;

public record GpuLiveTelemetry(int TempC, int UtilizationPercent, int MemoryUsedMb, int MemoryTotalMb, string PowerWatts)
{
    public string Summary => $"{TempC}°C  •  Yük: %{UtilizationPercent}  •  VRAM: {MemoryUsedMb}/{MemoryTotalMb} MB" +
                             (!string.IsNullOrWhiteSpace(PowerWatts) ? $"  •  {PowerWatts}W" : "");
}

public class MaintenanceToolsService(AuditLogService audit)
{
    private const string HkcuRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string HkcuDisabledPath = @"Software\AegisCore\DisabledStartup";
    private const string AutoStartValueName = "AegisCorePro";

    private long _prevBytesRecv;
    private long _prevBytesSent;
    private DateTime _prevNetSample = DateTime.MinValue;

    public (double downKbps, double upKbps) SampleLiveNetworkSpeed()
    {
        long totalRecv = 0;
        long totalSent = 0;

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                var stats = ni.GetIPv4Statistics();
                totalRecv += stats.BytesReceived;
                totalSent += stats.BytesSent;
            }
            catch { }
        }

        var now = DateTime.UtcNow;
        if (_prevNetSample == DateTime.MinValue)
        {
            _prevBytesRecv = totalRecv;
            _prevBytesSent = totalSent;
            _prevNetSample = now;
            return (0, 0);
        }

        var secs = Math.Max(0.2, (now - _prevNetSample).TotalSeconds);
        var downKbps = Math.Max(0, (totalRecv - _prevBytesRecv) / 1024.0 / secs);
        var upKbps = Math.Max(0, (totalSent - _prevBytesSent) / 1024.0 / secs);

        _prevBytesRecv = totalRecv;
        _prevBytesSent = totalSent;
        _prevNetSample = now;
        return (downKbps, upKbps);
    }

    public static string FormatSpeed(double kbps) =>
        kbps >= 1024 ? $"{kbps / 1024.0:F2} MB/s" : $"{kbps:F0} KB/s";

    public async Task<GpuLiveTelemetry?> SampleNvidiaGpuAsync(CancellationToken ct = default)
    {
        try
        {
            var cmd = await SafeCommandRunner.RunProcessAsync(
                "nvidia-smi",
                ["--query-gpu=temperature.gpu,utilization.gpu,memory.used,memory.total,power.draw", "--format=csv,noheader,nounits"],
                4000,
                ct);

            if (!cmd.Success || string.IsNullOrWhiteSpace(cmd.StandardOutput)) return null;
            var line = cmd.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(line)) return null;

            var parts = line.Split(',').Select(p => p.Trim()).ToArray();
            if (parts.Length < 4) return null;

            int.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out var temp);
            int.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out var util);
            int.TryParse(parts[2], NumberStyles.Any, CultureInfo.InvariantCulture, out var memUsed);
            int.TryParse(parts[3], NumberStyles.Any, CultureInfo.InvariantCulture, out var memTot);
            var pwr = parts.Length >= 5 && double.TryParse(parts[4], NumberStyles.Any, CultureInfo.InvariantCulture, out var w)
                ? $"{w:F0}" : "";

            return new GpuLiveTelemetry(temp, util, memUsed, memTot, pwr);
        }
        catch
        {
            return null;
        }
    }

    // --- STARTUP MANAGER (Safe, reversible HKCU toggle) ---

    public List<StartupAppItem> GetStartupApps()
    {
        var list = new List<StartupAppItem>();

        try
        {
            using var runKey = Registry.CurrentUser.OpenSubKey(HkcuRunPath, writable: false);
            if (runKey != null)
            {
                foreach (var name in runKey.GetValueNames())
                {
                    var cmd = runKey.GetValue(name)?.ToString() ?? "";
                    list.Add(new StartupAppItem
                    {
                        Name = name,
                        Command = cmd,
                        Location = "Kullanıcı (HKCU)",
                        RegistryPath = HkcuRunPath,
                        IsEnabled = true
                    });
                }
            }
        }
        catch { }

        try
        {
            using var disKey = Registry.CurrentUser.OpenSubKey(HkcuDisabledPath, writable: false);
            if (disKey != null)
            {
                foreach (var name in disKey.GetValueNames())
                {
                    if (list.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
                    var cmd = disKey.GetValue(name)?.ToString() ?? "";
                    list.Add(new StartupAppItem
                    {
                        Name = name,
                        Command = cmd,
                        Location = "Kullanıcı (Devre Dışı)",
                        RegistryPath = HkcuDisabledPath,
                        IsEnabled = false
                    });
                }
            }
        }
        catch { }

        try
        {
            using var hklmKey = Registry.LocalMachine.OpenSubKey(HkcuRunPath, writable: false);
            if (hklmKey != null)
            {
                foreach (var name in hklmKey.GetValueNames())
                {
                    var cmd = hklmKey.GetValue(name)?.ToString() ?? "";
                    list.Add(new StartupAppItem
                    {
                        Name = name,
                        Command = cmd,
                        Location = "Sistem (HKLM - Salt Okunur)",
                        RegistryPath = "HKLM",
                        IsEnabled = true
                    });
                }
            }
        }
        catch { }

        return list.OrderBy(x => x.Location).ThenBy(x => x.Name).ToList();
    }

    public (bool success, string message) ToggleStartupApp(StartupAppItem item)
    {
        if (item.RegistryPath == "HKLM")
            return (false, "Sistem genelindeki (HKLM) başlangıç kayıtları güvenlik amacıyla salt-okunur korunmaktadır.");

        try
        {
            if (item.IsEnabled)
            {
                // Move from HKCU\Run to HKCU\Software\AegisCore\DisabledStartup (100% reversible!)
                using var disKey = Registry.CurrentUser.CreateSubKey(HkcuDisabledPath);
                disKey.SetValue(item.Name, item.Command);

                using var runKey = Registry.CurrentUser.OpenSubKey(HkcuRunPath, writable: true);
                runKey?.DeleteValue(item.Name, throwOnMissingValue: false);

                audit.Log("Başlangıç Yöneticisi", $"Devre dışı bırakıldı: {item.Name}", "Başarılı", "İstendiğinde geri açılabilir.");
                return (true, $"'{item.Name}' başlangıçtan devre dışı bırakıldı (istediğiniz zaman yeniden etkinleştirebilirsiniz).");
            }
            else
            {
                using var runKey = Registry.CurrentUser.CreateSubKey(HkcuRunPath);
                runKey.SetValue(item.Name, item.Command);

                using var disKey = Registry.CurrentUser.OpenSubKey(HkcuDisabledPath, writable: true);
                disKey?.DeleteValue(item.Name, throwOnMissingValue: false);

                audit.Log("Başlangıç Yöneticisi", $"Yeniden etkinleştirildi: {item.Name}", "Başarılı");
                return (true, $"'{item.Name}' başlangıçta yeniden etkinleştirildi.");
            }
        }
        catch (Exception ex)
        {
            return (false, $"İşlem yapılamadı: {ex.Message}");
        }
    }

    public bool SetStartWithWindows(bool enable)
    {
        try
        {
            using var runKey = Registry.CurrentUser.CreateSubKey(HkcuRunPath);
            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return false;
                runKey.SetValue(AutoStartValueName, $"\"{exePath}\" --minimized");
                audit.Log("Ayarlar", "Windows başlangıcında sessiz başlatma etkinleştirildi", "Başarılı");
            }
            else
            {
                runKey.DeleteValue(AutoStartValueName, throwOnMissingValue: false);
                audit.Log("Ayarlar", "Windows başlangıcında otomatik başlatma kapatıldı", "Bilgi");
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    // --- SAFE USER TEMP CACHE CLEANER (Never touches System32!) ---

    public async Task<TempCleanSummary> ScanTempFilesAsync(CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            var tempDir = Path.GetTempPath();
            long bytes = 0;
            int count = 0;
            if (Directory.Exists(tempDir))
            {
                foreach (var file in Directory.EnumerateFiles(tempDir, "*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true }))
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        var fi = new FileInfo(file);
                        if (fi.LastWriteTime < DateTime.Now.AddHours(-2))
                        {
                            bytes += fi.Length;
                            count++;
                        }
                    }
                    catch { }
                }
            }
            return new TempCleanSummary
            {
                UserTempMb = Math.Round(bytes / (1024.0 * 1024.0), 1),
                UserTempFiles = count
            };
        }, ct);
    }

    public async Task<(double freedMb, int deletedFiles)> CleanUserTempSafeAsync(CancellationToken ct = default)
    {
        audit.Log("Önbellek Temizliği", "Kullanıcı geçici dosyaları (%TEMP%) güvenle temizleniyor", "Bilgi");
        return await Task.Run(() =>
        {
            var tempDir = Path.GetTempPath();
            long freedBytes = 0;
            int deleted = 0;
            if (Directory.Exists(tempDir))
            {
                foreach (var file in Directory.EnumerateFiles(tempDir, "*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true }))
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        var fi = new FileInfo(file);
                        if (fi.LastWriteTime < DateTime.Now.AddHours(-2))
                        {
                            var len = fi.Length;
                            fi.Delete();
                            freedBytes += len;
                            deleted++;
                        }
                    }
                    catch { /* Skip files currently in use */ }
                }
            }
            var mb = Math.Round(freedBytes / (1024.0 * 1024.0), 1);
            audit.Log("Önbellek Temizliği", $"Temizlik tamamlandı: {mb:F1} MB ({deleted} dosya)", "Başarılı");
            return (mb, deleted);
        }, ct);
    }

    // --- NETWORK & SYSTEM INTEGRITY TOOLS ---

    public async Task<string> TestNetworkPingAsync()
    {
        try
        {
            using var ping = new Ping();
            var r1 = await ping.SendPingAsync("1.1.1.1", 2500);
            var r2 = await ping.SendPingAsync("8.8.8.8", 2500);
            var t1 = r1.Status == IPStatus.Success ? $"{r1.RoundtripTime} ms" : "Erişilemedi";
            var t2 = r2.Status == IPStatus.Success ? $"{r2.RoundtripTime} ms" : "Erişilemedi";
            var msg = $"Cloudflare (1.1.1.1): {t1}  |  Google DNS (8.8.8.8): {t2}";
            audit.Log("Ağ Tanılama", "Ping gecikme testi tamamlandı", "Başarılı", msg);
            return msg;
        }
        catch (Exception ex)
        {
            return $"Ping testi yapılamadı: {ex.Message}";
        }
    }

    public async Task<(bool success, string message)> FlushDnsAsync(CancellationToken ct = default)
    {
        var cmd = await SafeCommandRunner.RunProcessAsync("ipconfig", ["/flushdns"], 15000, ct);
        if (cmd.Success)
        {
            audit.Log("Ağ Tanılama", "DNS çözümleyici önbelleği temizlendi", "Başarılı");
            return (true, "Windows DNS önbelleği başarıyla temizlendi.");
        }
        return (false, "DNS önbelleği temizlenemedi.");
    }

    public async Task<(bool success, string message)> RunSfcVerifyOnlyAsync(CancellationToken ct = default)
    {
        if (!SafeCommandRunner.IsAdministrator())
            return (false, "Salt-okunur Windows dosya bütünlüğü doğrulaması (sfc /verifyonly) için Yönetici izni gerekir.");

        audit.Log("Sistem Bütünlüğü", "Resmi Windows sfc /verifyonly (salt-okunur) doğrulaması başlatıldı", "Bilgi");
        var cmd = await SafeCommandRunner.RunProcessAsync("sfc", ["/verifyonly"], 240000, ct);
        var output = (cmd.StandardOutput + " " + cmd.StandardError).Replace("\0", "").Trim();
        audit.Log("Sistem Bütünlüğü", "sfc /verifyonly tamamlandı", cmd.Success ? "Başarılı" : "Uyarı",
            output.Length > 200 ? output[..200] : output);
        return (cmd.Success, string.IsNullOrWhiteSpace(output) ? "Doğrulama tamamlandı." : output);
    }
}
