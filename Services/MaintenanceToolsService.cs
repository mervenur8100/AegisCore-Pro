using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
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

    // --- GAMING & ESSENTIAL RUNTIME LIBRARIES DETECTOR & SILENT INSTALLER ---

    public List<GameRuntimeItem> InspectGameRuntimes()
    {
        var list = new List<GameRuntimeItem>();
        var sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);

        // 1. DirectX End-User Runtime (DirectX 9/10/11/12 Legacy & XInput)
        bool hasDx9 = File.Exists(Path.Combine(sys32, "d3dx9_43.dll")) && File.Exists(Path.Combine(sys32, "XInput1_3.dll"));
        list.Add(new GameRuntimeItem
        {
            WingetId = "Microsoft.DirectX",
            Name = "DirectX End-User Runtime (9.0c / 11 / 12)",
            Purpose = "Oyun grafik ve XInput kontrolcü kütüphaneleri (d3dx9_43, XInput1_3)",
            IsInstalled = hasDx9,
            InstalledVersion = hasDx9 ? "DirectX 12 + 9.0c Tam" : "Temel DX12 (DX9 Eksik)",
            StatusText = hasDx9 ? "Kurulu" : "Eksik",
            IsSelected = !hasDx9
        });

        // 2. Visual C++ 2015-2022 Redistributable (x64)
        var (vc64Ok, vc64Ver) = CheckVcRedist(@"SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64");
        list.Add(new GameRuntimeItem
        {
            WingetId = "Microsoft.VCRedist.2015+.x64",
            Name = "Microsoft Visual C++ 2015–2022 (64-bit)",
            Purpose = "Modern AAA oyunlar ve 64-bit uygulamalar (vcruntime140.dll)",
            IsInstalled = vc64Ok,
            InstalledVersion = vc64Ok ? vc64Ver : "-",
            StatusText = vc64Ok ? "Kurulu" : "Eksik",
            IsSelected = !vc64Ok
        });

        // 3. Visual C++ 2015-2022 Redistributable (x86)
        var (vc86Ok, vc86Ver) = CheckVcRedist(@"SOFTWARE\WOW6432Node\Microsoft\VisualStudio\14.0\VC\Runtimes\x86");
        list.Add(new GameRuntimeItem
        {
            WingetId = "Microsoft.VCRedist.2015+.x86",
            Name = "Microsoft Visual C++ 2015–2022 (32-bit)",
            Purpose = "Steam/Epic başlatıcıları ve 32-bit oyun bileşenleri",
            IsInstalled = vc86Ok,
            InstalledVersion = vc86Ok ? vc86Ver : "-",
            StatusText = vc86Ok ? "Kurulu" : "Eksik",
            IsSelected = !vc86Ok
        });

        // 4. Visual C++ 2013 Redistributable (x64)
        var (vc13Ok, vc13Ver) = CheckVcRedist(@"SOFTWARE\Wow6432Node\Microsoft\VisualStudio\12.0\VC\Runtimes\x64");
        if (!vc13Ok) vc13Ok = File.Exists(Path.Combine(sys32, "msvcp120.dll"));
        list.Add(new GameRuntimeItem
        {
            WingetId = "Microsoft.VCRedist.2013.x64",
            Name = "Microsoft Visual C++ 2013 (64-bit)",
            Purpose = "Klasik oyun motorları (Unreal Engine 3/4, msvcp120.dll)",
            IsInstalled = vc13Ok,
            InstalledVersion = vc13Ok ? (string.IsNullOrWhiteSpace(vc13Ver) ? "12.0" : vc13Ver) : "-",
            StatusText = vc13Ok ? "Kurulu" : "Eksik",
            IsSelected = !vc13Ok
        });

        // 5. .NET Framework 4.8 / 4.8.1
        var (net48Ok, net48Ver) = CheckNetFramework48();
        list.Add(new GameRuntimeItem
        {
            WingetId = "Microsoft.DotNet.Framework.DeveloperPack_4",
            Name = "Microsoft .NET Framework 4.8+",
            Purpose = "Windows masaüstü yazılımları ve oyun başlatıcıları",
            IsInstalled = net48Ok,
            InstalledVersion = net48Ver,
            StatusText = net48Ok ? "Kurulu" : "Eksik",
            IsSelected = false,
            CanInstallViaWinget = !net48Ok
        });

        // 6. .NET Desktop Runtime 8.0 LTS (x64)
        var (net8Ok, net8Ver) = CheckDotNetDesktopRuntime("8.");
        list.Add(new GameRuntimeItem
        {
            WingetId = "Microsoft.DotNet.DesktopRuntime.8",
            Name = "Microsoft .NET Desktop Runtime 8 LTS (x64)",
            Purpose = "Modern .NET 8 masaüstü uygulamaları ve araçları",
            IsInstalled = net8Ok,
            InstalledVersion = net8Ok ? net8Ver : "-",
            StatusText = net8Ok ? "Kurulu" : "Eksik",
            IsSelected = !net8Ok
        });

        // 7. OpenAL 3D Audio Library
        bool hasOpenAl = File.Exists(Path.Combine(sys32, "OpenAL32.dll"));
        list.Add(new GameRuntimeItem
        {
            WingetId = "CreativeTechnology.OpenAL",
            Name = "OpenAL 3D Ses Kütüphanesi",
            Purpose = "3D çevresel oyun ses motoru (OpenAL32.dll)",
            IsInstalled = hasOpenAl,
            InstalledVersion = hasOpenAl ? "OpenAL32 Aktif" : "-",
            StatusText = hasOpenAl ? "Kurulu" : "Eksik",
            IsSelected = !hasOpenAl
        });

        return list;
    }

    public async Task<(int installed, int failed, string message)> InstallGameRuntimesAsync(
        IReadOnlyCollection<GameRuntimeItem> selectedItems,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        int ok = 0;
        int fail = 0;

        foreach (var item in selectedItems)
        {
            if (ct.IsCancellationRequested) break;
            item.StatusText = "Kuruluyor...";
            statusProgress?.Report($"Oyun/Sistem bileşeni sessizce kuruluyor: {item.Name}...");
            audit.Log("Oyun Bileşenleri", $"{item.Name} ({item.WingetId}) sessizce kuruluyor", "Bilgi");

            var cmd = await SafeCommandRunner.RunProcessAsync(
                "winget",
                ["install", "--id", item.WingetId, "--exact", "--silent", "--disable-interactivity", "--accept-package-agreements", "--accept-source-agreements"],
                240000,
                ct);

            if (cmd.Success)
            {
                ok++;
                item.IsInstalled = true;
                item.IsSelected = false;
                item.StatusText = "Kuruldu";
                audit.Log("Oyun Bileşenleri", $"{item.Name} başarıyla kuruldu", "Başarılı");
            }
            else
            {
                fail++;
                item.StatusText = "Hata";
                audit.Log("Oyun Bileşenleri", $"{item.Name} kurulamadı", "Uyarı", cmd.StandardError.Trim());
            }
        }

        return (ok, fail, $"Oyun ve sistem kütüphaneleri işlemi tamamlandı — Başarılı: {ok}, Hatalı: {fail}.");
    }

    private static (bool installed, string version) CheckVcRedist(string subKeyPath)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: false);
            if (key == null) return (false, "-");
            var inst = key.GetValue("Installed") is int i && i == 1;
            if (!inst) return (false, "-");
            var maj = key.GetValue("Major");
            var min = key.GetValue("Minor");
            var bld = key.GetValue("Bld");
            return (true, $"{maj}.{min}.{bld}");
        }
        catch { return (false, "-"); }
    }

    private static (bool installed, string version) CheckNetFramework48()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", writable: false);
            if (key?.GetValue("Release") is int rel && rel >= 528040)
            {
                string ver = rel >= 533320 ? "4.8.1" : "4.8";
                return (true, ver);
            }
            return (false, "-");
        }
        catch { return (false, "-"); }
    }

    private static (bool installed, string version) CheckDotNetDesktopRuntime(string prefix)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            if (!Directory.Exists(dir)) return (false, "-");
            var match = Directory.GetDirectories(dir)
                .Select(Path.GetFileName)
                .Where(n => n != null && n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(n => n)
                .FirstOrDefault();
            return match != null ? (true, match) : (false, "-");
        }
        catch { return (false, "-"); }
    }

    // =========================================================================
    // OPTİMİZASYON & YEDEK: SÜRÜCÜ KALINTISI TEMİZLİĞİ + GÜVENLİ KAYIT DEFTERİ BAKIMI
    // =========================================================================

    public string RegistryBackupDir
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriverGuard", "RegistryBackups");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public string? GetLatestRegistryBackupPath()
    {
        if (!Directory.Exists(RegistryBackupDir)) return null;
        return Directory.GetFiles(RegistryBackupDir, "*.reg")
            .OrderByDescending(File.GetCreationTimeUtc)
            .FirstOrDefault();
    }

    public async Task<List<DriverLeftoverItem>> ScanDriverLeftoversAsync(
        IReadOnlyCollection<DriverStorePackage> storePackages,
        CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            var list = new List<DriverLeftoverItem>();

            // 1. Safe non-system Vendor Driver Unpack Leftover Folders (NVIDIA / AMD / Intel / SwSetup)
            string[] vendorRoots = [@"C:\NVIDIA", @"C:\AMD", @"C:\Intel", @"C:\SwSetup"];
            foreach (var root in vendorRoots)
            {
                if (ct.IsCancellationRequested) break;
                if (!Directory.Exists(root)) continue;
                try
                {
                    long bytes = Directory.EnumerateFiles(root, "*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true })
                        .Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
                    if (bytes > 512 * 1024)
                    {
                        list.Add(new DriverLeftoverItem
                        {
                            Category = "Üretici Kurulum Kalıntısı",
                            Name = $"{Path.GetFileName(root)} Sürücü Açma Önbelleği",
                            PathOrInf = root,
                            SizeMb = Math.Round(bytes / (1024.0 * 1024.0), 1),
                            IsDirectoryCache = true,
                            SafetyNote = "Kurulum sonrası diskte kalan geçici açma klasörü (Aktif sürücüyü etkilemez)"
                        });
                    }
                }
                catch { }
            }

            // 2. Temp folder vendor installer folders (%TEMP%\NVIDIA*, AMD*, Intel*)
            try
            {
                var tempRoot = Path.GetTempPath();
                foreach (var dir in Directory.EnumerateDirectories(tempRoot))
                {
                    var dn = Path.GetFileName(dir);
                    if (!dn.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase) &&
                        !dn.StartsWith("AMD", StringComparison.OrdinalIgnoreCase) &&
                        !dn.StartsWith("Intel", StringComparison.OrdinalIgnoreCase) &&
                        !dn.StartsWith("Realtek", StringComparison.OrdinalIgnoreCase))
                        continue;

                    long bytes = Directory.EnumerateFiles(dir, "*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true })
                        .Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
                    if (bytes > 100 * 1024)
                    {
                        list.Add(new DriverLeftoverItem
                        {
                            Category = "Geçici Sürücü Paketi",
                            Name = dn,
                            PathOrInf = dir,
                            SizeMb = Math.Round(bytes / (1024.0 * 1024.0), 1),
                            IsDirectoryCache = true,
                            SafetyNote = "Kullanıcı %TEMP% sürücü kurulum kalıntısı"
                        });
                    }
                }
            }
            catch { }

            // 3. Superseded / Orphan OEM Driver Store packages
            foreach (var pkg in storePackages.Where(p => p.IsSafeCandidate))
            {
                list.Add(new DriverLeftoverItem
                {
                    Category = pkg.Usage == DriverPackageUsage.SupersededOld ? "Eski Sürüm OEM Sürücü" : "Yetim OEM Sürücü",
                    Name = $"{pkg.ProviderName} — {pkg.OriginalName} (v{pkg.DriverVersion})",
                    PathOrInf = pkg.PublishedName,
                    SizeMb = 0,
                    IsDirectoryCache = false,
                    StorePackageRef = pkg,
                    SafetyNote = "Silinmeden önce Yedekleme Kasasına otomatik kopyalanır"
                });
            }

            audit.Log("Kalıntı Taraması", $"{list.Count} sürücü kalıntısı / eski paket tespit edildi", "Bilgi");
            return list;
        }, ct);
    }

    public async Task<(int cleanedCount, double freedMb, string summary)> CleanDriverLeftoversAsync(
        IReadOnlyCollection<DriverLeftoverItem> selectedItems,
        BackupVaultService vault,
        CancellationToken ct = default)
    {
        int cleaned = 0;
        double freedMb = 0;

        foreach (var item in selectedItems)
        {
            if (ct.IsCancellationRequested) break;
            if (item.IsDirectoryCache)
            {
                try
                {
                    if (Directory.Exists(item.PathOrInf))
                    {
                        Directory.Delete(item.PathOrInf, recursive: true);
                        cleaned++;
                        freedMb += item.SizeMb;
                        audit.Log("Kalıntı Temizliği", $"Üretici kurulum kalıntısı temizlendi: {item.PathOrInf}", "Başarılı", $"{item.SizeMb:F1} MB");
                    }
                }
                catch { }
            }
            else if (item.StorePackageRef != null && SafeCommandRunner.IsAdministrator())
            {
                var (ok, _) = await vault.BackupAndRemoveOldDriverAsync(item.StorePackageRef, ct);
                if (ok) cleaned++;
            }
        }

        var msg = $"{cleaned}/{selectedItems.Count} sürücü kalıntısı güvenle temizlendi" +
                  (freedMb > 0 ? $" (~{freedMb:F1} MB disk alanı açıldı)." : ".");
        return (cleaned, freedMb, msg);
    }

    public async Task<List<RegistryIssueItem>> ScanRegistryIssuesAsync(CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            var issues = new List<RegistryIssueItem>();

            // Strict safety rule: ONLY inspect non-critical HKCU user application reference caches pointing to deleted local .exe files!
            (string subKey, string issueLabel)[] safeHkcuTargets =
            [
                (@"Software\Microsoft\Windows\CurrentVersion\Run", "Kırık Başlangıç Kaydı"),
                (@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store", "Silinmiş Uygulama Uyumluluk Kaydı"),
                (@"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", "Yetim Uygulama Kabuk Önbelleği")
            ];

            foreach (var (subKey, label) in safeHkcuTargets)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
                    if (key == null) continue;
                    foreach (var valName in key.GetValueNames())
                    {
                        if (string.IsNullOrWhiteSpace(valName)) continue;
                        string candidate = subKey.EndsWith("Run", StringComparison.OrdinalIgnoreCase)
                            ? (key.GetValue(valName)?.ToString() ?? "")
                            : valName;

                        var exePath = ExtractLocalExePath(candidate);
                        if (exePath != null && !File.Exists(exePath))
                        {
                            issues.Add(new RegistryIssueItem
                            {
                                IssueType = label,
                                RegistrySubKey = $@"HKCU\{subKey}",
                                ValueName = valName,
                                BrokenTargetPath = exePath
                            });
                        }
                    }
                }
                catch { }
            }

            audit.Log("Kayıt Defteri Bakımı", $"Salt-okunur kayıt defteri taraması tamamlandı: {issues.Count} yetim/kırık kayıt bulundu", "Bilgi");
            return issues;
        }, ct);
    }

    private static string? ExtractLocalExePath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        // Handle MuiCache suffix like C:\Path\App.exe.FriendlyAppName
        int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx < 3) return null;
        var trimmed = s[..(exeIdx + 4)].Trim('"').Trim();
        if (trimmed.Length > 4 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && trimmed[2] == '\\')
        {
            // Never flag Windows system paths
            if (trimmed.StartsWith(@"C:\Windows", StringComparison.OrdinalIgnoreCase)) return null;
            return trimmed;
        }
        return null;
    }

    public async Task<(bool success, int cleanedCount, string backupFile, string message)> BackupAndCleanRegistryIssuesAsync(
        IReadOnlyCollection<RegistryIssueItem> selectedIssues,
        CancellationToken ct = default)
    {
        if (selectedIssues.Count == 0)
            return (false, 0, "", "Temizlenecek kayıt seçilmedi.");

        // Mandatory Step 1: Export .reg backup of affected HKCU keys before touching anything!
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var backupFile = Path.Combine(RegistryBackupDir, $"AegisCore_RegBackup_{stamp}.reg");

        var distinctKeys = selectedIssues.Select(i => i.RegistrySubKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var sbReg = new StringBuilder();
        sbReg.AppendLine("Windows Registry Editor Version 5.00");
        sbReg.AppendLine();

        foreach (var fullKey in distinctKeys)
        {
            var tempPart = Path.Combine(Path.GetTempPath(), $"reg_part_{Guid.NewGuid():N}.reg");
            var exp = await SafeCommandRunner.RunProcessAsync("reg.exe", ["export", fullKey, tempPart, "/y"], 15000, ct);
            if (exp.Success && File.Exists(tempPart))
            {
                var lines = await File.ReadAllLinesAsync(tempPart, ct);
                foreach (var line in lines.Skip(1)) sbReg.AppendLine(line);
                try { File.Delete(tempPart); } catch { }
            }
        }
        await File.WriteAllTextAsync(backupFile, sbReg.ToString(), Encoding.Unicode, ct);

        // Step 2: Remove only the user-approved orphaned HKCU values
        int cleaned = 0;
        foreach (var issue in selectedIssues)
        {
            try
            {
                var relPath = issue.RegistrySubKey.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase)
                    ? issue.RegistrySubKey[5..]
                    : issue.RegistrySubKey;
                using var key = Registry.CurrentUser.OpenSubKey(relPath, writable: true);
                if (key != null)
                {
                    key.DeleteValue(issue.ValueName, throwOnMissingValue: false);
                    cleaned++;
                }
            }
            catch { }
        }

        var msg = $"{cleaned} kırık kayıt temizlendi. Otomatik yedek alındı: {Path.GetFileName(backupFile)}";
        audit.Log("Kayıt Defteri Bakımı", msg, "Başarılı", backupFile);
        return (true, cleaned, backupFile, msg);
    }

    public async Task<(bool success, string message)> RestoreLatestRegistryBackupAsync(CancellationToken ct = default)
    {
        var latest = GetLatestRegistryBackupPath();
        if (string.IsNullOrWhiteSpace(latest) || !File.Exists(latest))
            return (false, "Henüz alınmış bir Kayıt Defteri (.reg) yedeği bulunmuyor.");

        var cmd = await SafeCommandRunner.RunProcessAsync("reg.exe", ["import", latest], 20000, ct);
        if (cmd.Success)
        {
            var msg = $"Kayıt Defteri yedeği ({Path.GetFileName(latest)}) başarıyla geri yüklendi (Rollback).";
            audit.Log("Kayıt Defteri Rollback", msg, "Başarılı", latest);
            return (true, msg);
        }
        return (false, $"Kayıt Defteri yedeği geri yüklenemedi: {cmd.StandardError}");
    }

    // =========================================================================
    // YARDIM & AYARLAR: ADIM ADIM SORUN GİDERME ASİSTANI
    // =========================================================================

    public static List<TroubleshootScenario> BuildTroubleshootScenarios() =>
    [
        new()
        {
            Id = "audio",
            IconGlyph = "\uE767",
            Title = "Ses Çıkmıyor / Mikrofon veya Kulaklık Algılanmıyor",
            Subtitle = "Windows Ses Servisi (Audiosrv), ses uç noktaları ve PnP sürücü hata kodlarını denetler.",
            StepsPreview = "1. Windows Audio & EndpointBuilder servis kontrolü  →  2. Hatalı/devre dışı ses sürücüsü tespiti  →  3. Ses alt sistemini yenileme",
            FixButtonText = "Ses Servisini & Aygıtı Onar"
        },
        new()
        {
            Id = "network",
            IconGlyph = "\uE839",
            Title = "İnternet Kopuyor / Yüksek Ping / DNS Çözümleme Sorunu",
            Subtitle = "Wi-Fi/Ethernet bağdaştırıcı durumunu, DNS çözümleyiciyi ve ağ gecikmesini adım adım test eder.",
            StepsPreview = "1. Ağ kartı ve sürücü sağlık testi  →  2. Cloudflare/Google DNS ping kontrolü  →  3. DNS önbelleği sıfırlama",
            FixButtonText = "Ağ & DNS Önbelleğini Onar"
        },
        new()
        {
            Id = "fps_thermal",
            IconGlyph = "\uE945",
            Title = "Oyunlarda FPS Düşüşü / Anlık Takılma & Yüksek Isı",
            Subtitle = "GPU/Disk sıcaklığını, güç planını, arka plan kripto/bloatware yükünü ve eksik DirectX/VC++ paketlerini inceler.",
            StepsPreview = "1. Sıcaklık & Kripto/Bloatware kontrolü  →  2. DirectX & Visual C++ kütüphane denetimi  →  3. Yüksek Performans + RAM Rahatlatma",
            FixButtonText = "Oyun & Performans Onarımı"
        },
        new()
        {
            Id = "bsod_rollback",
            IconGlyph = "\uE7BA",
            Title = "Güncelleme Sonrası Sürücü Çökmesi / Mavi Ekran (Rollback)",
            Subtitle = "Hata kodu veren (Kod 10/28/43) veya imzasız sürücüleri bulur ve tek tıkla Yedekleme Kasasına döndürür.",
            StepsPreview = "1. PnP Hata Kodu & WHQL imza kontrolü  →  2. Yedekleme Kasası Rollback kontrolü  →  3. Geri Yükleme Sihirbazı",
            FixButtonText = "Rollback / Kurtarma Başlat"
        }
    ];
}
