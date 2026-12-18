using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using DriverGuard.Models;

namespace DriverGuard.Services;

public class BackupVaultService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly AuditLogService _audit;

    public string VaultRootPath { get; }
    private string ManifestPath => Path.Combine(VaultRootPath, "vault.json");

    public BackupVaultService(AuditLogService audit)
    {
        _audit = audit;
        VaultRootPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DriverGuard",
            "Backups");
        Directory.CreateDirectory(VaultRootPath);
    }

    public List<BackupRecord> LoadBackups()
    {
        if (!File.Exists(ManifestPath)) return [];
        try
        {
            var json = File.ReadAllText(ManifestPath);
            var list = JsonSerializer.Deserialize<List<BackupRecord>>(json) ?? [];
            return list
                .Where(b => Directory.Exists(b.BackupFolderPath))
                .OrderByDescending(b => b.BackedUpAt)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private void SaveBackups(List<BackupRecord> records)
    {
        Directory.CreateDirectory(VaultRootPath);
        File.WriteAllText(ManifestPath, JsonSerializer.Serialize(records, JsonOpts));
    }

    public async Task<(bool success, BackupRecord? record, string message)> BackupDriverPackageAsync(
        DriverStorePackage pkg,
        string reason,
        CancellationToken ct = default)
    {
        if (!IsValidOemInfName(pkg.PublishedName))
        {
            return (false, null, $"Geçersiz veya korumalı sürücü adı: {pkg.PublishedName}. Yalnızca üçüncü parti oem*.inf paketleri işlenebilir.");
        }

        var safeName = SanitizeFolderName($"{DateTime.Now:yyyyMMdd_HHmmss}_{pkg.PublishedName}_{pkg.OriginalName}");
        var targetDir = Path.Combine(VaultRootPath, safeName);
        Directory.CreateDirectory(targetDir);

        _audit.Log("Yedekleme Kasası", $"{pkg.PublishedName} ({pkg.OriginalName}) yedekleniyor", "Bilgi", targetDir);

        var cmd = await SafeCommandRunner.RunProcessAsync(
            "pnputil",
            ["/export-driver", pkg.PublishedName, targetDir],
            60000,
            ct);

        var exportedInfs = Directory.Exists(targetDir)
            ? Directory.GetFiles(targetDir, "*.inf", SearchOption.AllDirectories)
            : [];

        if (!cmd.Success || exportedInfs.Length == 0)
        {
            try { if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true); } catch { }
            var err = string.IsNullOrWhiteSpace(cmd.StandardError) ? cmd.StandardOutput.Trim() : cmd.StandardError.Trim();
            _audit.Log("Yedekleme Kasası", $"{pkg.PublishedName} yedeklenemedi", "Hata", err);
            return (false, null, $"Yedek alınamadı: {err}");
        }

        var totalBytes = Directory.GetFiles(targetDir, "*", SearchOption.AllDirectories)
            .Sum(f => new FileInfo(f).Length);

        var record = new BackupRecord
        {
            PublishedName = pkg.PublishedName,
            OriginalName = pkg.OriginalName,
            ProviderName = pkg.ProviderName,
            ClassName = pkg.ClassName,
            DriverVersion = pkg.DriverVersion,
            DriverDate = pkg.DriverDate,
            BackedUpAt = DateTime.Now,
            Reason = reason,
            BackupFolderPath = targetDir,
            SizeBytes = totalBytes
        };

        var records = LoadBackups();
        records.Insert(0, record);
        SaveBackups(records);

        _audit.Log("Yedekleme Kasası", $"{pkg.PublishedName} başarıyla yedeklendi ({record.SizeDisplay})", "Başarılı", targetDir);
        return (true, record, "Yedek başarıyla oluşturuldu.");
    }

    public async Task<(bool success, string message)> BackupAndRemoveOldDriverAsync(
        DriverStorePackage pkg,
        CancellationToken ct = default)
    {
        // Strict safety checks
        if (pkg.Usage == DriverPackageUsage.Active)
        {
            return (false, "Aktif kullanılan sürücüler güvenlik nedeniyle kaldırılamaz.");
        }

        if (!IsValidOemInfName(pkg.PublishedName))
        {
            return (false, "Sistem sürücüleri koruma altındadır. Yalnızca üçüncü parti oem*.inf paketleri kaldırılabilir.");
        }

        if (!SafeCommandRunner.IsAdministrator())
        {
            return (false, "Eski sürücü paketini kaldırmak için Yönetici yetkisi gerekir.");
        }

        // Step 1: Mandatory backup before deletion
        var (backupOk, _, backupMsg) = await BackupDriverPackageAsync(
            pkg,
            $"Kaldırma öncesi otomatik yedek ({pkg.UsageLabel})",
            ct);

        if (!backupOk)
        {
            _audit.Log("Eski Sürücü Temizliği", $"{pkg.PublishedName} kaldırma iptal edildi (yedek alınamadı)", "Uyarı", backupMsg);
            return (false, $"Güvenlik kuralı: Yedek alınamadığı için silme işlemi iptal edildi.\n{backupMsg}");
        }

        // Step 2: Safe removal WITHOUT /force so Windows double-checks active device bindings
        _audit.Log("Eski Sürücü Temizliği", $"{pkg.PublishedName} kaldırılıyor (pnputil /delete-driver)", "Bilgi");
        var delCmd = await SafeCommandRunner.RunProcessAsync(
            "pnputil",
            ["/delete-driver", pkg.PublishedName],
            60000,
            ct);

        if (delCmd.Success)
        {
            _audit.Log("Eski Sürücü Temizliği", $"{pkg.PublishedName} ({pkg.OriginalName}) güvenli şekilde kaldırıldı", "Başarılı",
                "Yedeği Yedekleme Kasasına kaydedildi.");
            return (true, $"{pkg.PublishedName} yedeklendi ve güvenli şekilde kaldırıldı.");
        }

        var delErr = string.IsNullOrWhiteSpace(delCmd.StandardError) ? delCmd.StandardOutput.Trim() : delCmd.StandardError.Trim();
        _audit.Log("Eski Sürücü Temizliği", $"{pkg.PublishedName} kaldırılamadı", "Uyarı", delErr);
        return (false, $"Sürücü kaldırılamadı (Windows koruması aktif olabilir, yedeği yine de saklandı): {delErr}");
    }

    public async Task<(bool success, string message)> RestoreBackupAsync(BackupRecord record, CancellationToken ct = default)
    {
        if (!SafeCommandRunner.IsAdministrator())
        {
            return (false, "Yedekten sürücü geri yüklemek için Yönetici yetkisi gerekir.");
        }

        if (!Directory.Exists(record.BackupFolderPath))
        {
            return (false, "Yedek klasörü diskte bulunamadı.");
        }

        var infFiles = Directory.GetFiles(record.BackupFolderPath, "*.inf", SearchOption.AllDirectories);
        if (infFiles.Length == 0)
        {
            return (false, "Yedek klasöründe geçerli bir .inf sürücü dosyası bulunamadı.");
        }

        _audit.Log("Geri Yükleme", $"{record.OriginalName} ({record.DriverVersion}) yedekten geri yükleniyor", "Bilgi",
            record.BackupFolderPath);

        int okCount = 0;
        var errors = new List<string>();
        foreach (var inf in infFiles)
        {
            var cmd = await SafeCommandRunner.RunProcessAsync(
                "pnputil",
                ["/add-driver", inf, "/install"],
                90000,
                ct);

            if (cmd.Success)
            {
                okCount++;
            }
            else
            {
                errors.Add(string.IsNullOrWhiteSpace(cmd.StandardError) ? cmd.StandardOutput.Trim() : cmd.StandardError.Trim());
            }
        }

        if (okCount > 0)
        {
            _audit.Log("Geri Yükleme", $"{record.OriginalName} başarıyla geri yüklendi", "Başarılı");
            return (true, $"{record.OriginalName} (v{record.DriverVersion}) başarıyla geri yüklendi.");
        }

        var errText = string.Join(" | ", errors);
        _audit.Log("Geri Yükleme", $"{record.OriginalName} geri yüklenemedi", "Hata", errText);
        return (false, $"Geri yükleme başarısız oldu: {errText}");
    }

    public bool DeleteBackupRecord(BackupRecord record)
    {
        try
        {
            if (Directory.Exists(record.BackupFolderPath))
            {
                Directory.Delete(record.BackupFolderPath, true);
            }
            var records = LoadBackups().Where(r => r.Id != record.Id).ToList();
            SaveBackups(records);
            _audit.Log("Yedekleme Kasası", $"Yedek kaydı silindi: {record.OriginalName}", "Bilgi");
            return true;
        }
        catch (Exception ex)
        {
            _audit.Log("Yedekleme Kasası", "Yedek silinemedi", "Hata", ex.Message);
            return false;
        }
    }

    public async Task<(bool success, string message)> CreateSystemRestorePointAsync(CancellationToken ct = default)
    {
        if (!SafeCommandRunner.IsAdministrator())
        {
            return (false, "Windows Sistem Geri Yükleme Noktası oluşturmak için Yönetici yetkisi gerekir.");
        }

        _audit.Log("Sistem Koruması", "Windows Geri Yükleme Noktası oluşturuluyor", "Bilgi");
        var script = @"
$ErrorActionPreference = 'Stop'
Enable-ComputerRestore -Drive ""$env:SystemDrive\"" -ErrorAction SilentlyContinue
Checkpoint-Computer -Description 'DriverGuard Koruma Noktasi' -RestorePointType 'MODIFY_SETTINGS'
Write-Output 'RESTORE_POINT_OK'
";
        var cmd = await SafeCommandRunner.RunPowerShellAsync(script, 90000, ct);
        if (cmd.Success && cmd.StandardOutput.Contains("RESTORE_POINT_OK"))
        {
            _audit.Log("Sistem Koruması", "Windows Geri Yükleme Noktası başarıyla oluşturuldu", "Başarılı");
            return (true, "Windows Sistem Geri Yükleme Noktası başarıyla oluşturuldu.");
        }

        var err = string.IsNullOrWhiteSpace(cmd.StandardError) ? cmd.StandardOutput.Trim() : cmd.StandardError.Trim();
        _audit.Log("Sistem Koruması", "Geri yükleme noktası oluşturulamadı", "Uyarı", err);
        return (false, $"Geri yükleme noktası oluşturulamadı (Windows 24 saatte bir nokta sınırı uygulamış olabilir): {err}");
    }

    /// <summary>
    /// Exports all third-party OEM drivers to a portable folder with a ready-to-use offline installer script.
    /// </summary>
    public async Task<(bool success, int exportedCount, string message)> ExportOfflineDriverPackAsync(
        string destinationFolder,
        CancellationToken ct = default)
    {
        try
        {
            Directory.CreateDirectory(destinationFolder);
            var driversSub = Path.Combine(destinationFolder, "Drivers");
            Directory.CreateDirectory(driversSub);

            _audit.Log("Çevrimdışı Paket", "Tüm aktif üçüncü parti sürücüler çevrimdışı pakete aktarılıyor", "Bilgi", destinationFolder);

            var cmd = await SafeCommandRunner.RunProcessAsync(
                "pnputil",
                ["/export-driver", "*", driversSub],
                180000,
                ct);

            var infCount = Directory.Exists(driversSub)
                ? Directory.GetFiles(driversSub, "*.inf", SearchOption.AllDirectories).Length
                : 0;

            if (infCount == 0)
            {
                var err = string.IsNullOrWhiteSpace(cmd.StandardError) ? cmd.StandardOutput.Trim() : cmd.StandardError.Trim();
                _audit.Log("Çevrimdışı Paket", "Çevrimdışı paket oluşturulamadı", "Uyarı", err);
                return (false, 0, $"Sürücüler dışa aktarılamadı: {err}");
            }

            // Write a clean 1-click offline installer batch file for emergencies (e.g., missing Wi-Fi after format)
            var batPath = Path.Combine(destinationFolder, "Cevrimdisi_Suruculeri_Kur.bat");
            var batContent = "@echo off\r\necho AegisCore Pro — Cevrimdisi Surucu Paketi Kuruluyor...\r\npnputil /add-driver \"%~dp0Drivers\\*.inf\" /subdirs /install\r\necho.\r\necho Islem tamamlandi. Devam etmek icin bir tusa basin.\r\npause\r\n";
            await File.WriteAllTextAsync(batPath, batContent, ct);

            _audit.Log("Çevrimdışı Paket", $"Çevrimdışı sürücü paketi hazırlandı ({infCount} INF)", "Başarılı", destinationFolder);
            return (true, infCount, $"Çevrimdışı sürücü paketi başarıyla oluşturuldu!\n\nKonum: {destinationFolder}\nPaket sayısı: {infCount} adet sürücü (.inf)\n\nİnternetsiz ortamda kurmak için klasördeki 'Cevrimdisi_Suruculeri_Kur.bat' dosyasını veya AegisCore Pro'daki 'Klasörden Çevrimdışı Kur' düğmesini kullanabilirsiniz.");
        }
        catch (Exception ex)
        {
            return (false, 0, $"Çevrimdışı paket oluşturma hatası: {ex.Message}");
        }
    }

    /// <summary>
    /// Installs drivers from any local offline folder containing .inf packages (no internet needed).
    /// </summary>
    public async Task<(bool success, string message)> InstallOfflineDriverFolderAsync(string sourceFolder, CancellationToken ct = default)
    {
        if (!SafeCommandRunner.IsAdministrator())
            return (false, "Çevrimdışı klasörden sürücü kurmak için Yönetici yetkisi gerekir.");

        if (!Directory.Exists(sourceFolder))
            return (false, "Seçilen klasör bulunamadı.");

        var infs = Directory.GetFiles(sourceFolder, "*.inf", SearchOption.AllDirectories);
        if (infs.Length == 0)
            return (false, "Seçilen klasörde veya alt klasörlerinde geçerli bir .inf sürücü dosyası bulunamadı.");

        _audit.Log("Çevrimdışı Kurulum", $"{infs.Length} adet .inf sürücüsü çevrimdışı klasörden kuruluyor", "Bilgi", sourceFolder);

        var wildcard = Path.Combine(sourceFolder, "*.inf");
        var cmd = await SafeCommandRunner.RunProcessAsync(
            "pnputil",
            ["/add-driver", wildcard, "/subdirs", "/install"],
            240000,
            ct);

        if (cmd.Success)
        {
            _audit.Log("Çevrimdışı Kurulum", $"Çevrimdışı sürücü kurulumu tamamlandı ({infs.Length} INF)", "Başarılı");
            return (true, $"Çevrimdışı klasördeki {infs.Length} sürücü paketi sisteme başarıyla eklendi ve uyumlu aygıtlara kuruldu.");
        }

        var detail = string.IsNullOrWhiteSpace(cmd.StandardError) ? cmd.StandardOutput.Trim() : cmd.StandardError.Trim();
        _audit.Log("Çevrimdışı Kurulum", "Çevrimdışı kurulum kısmi/uyarılı tamamlandı", "Uyarı", detail);
        return (false, $"Çevrimdışı kurulum sonucu:\n{detail}");
    }

    // --- PERSISTENT UPDATE HISTORY ---

    private string HistoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DriverGuard",
        "update_history.json");

    public List<UpdateHistoryEntry> LoadUpdateHistory()
    {
        if (!File.Exists(HistoryPath)) return [];
        try
        {
            var json = File.ReadAllText(HistoryPath);
            return JsonSerializer.Deserialize<List<UpdateHistoryEntry>>(json) ?? [];
        }
        catch { return []; }
    }

    public void AppendUpdateHistory(IEnumerable<UpdateHistoryEntry> newEntries)
    {
        try
        {
            var list = LoadUpdateHistory();
            list.InsertRange(0, newEntries);
            if (list.Count > 300) list = list.Take(300).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
            File.WriteAllText(HistoryPath, JsonSerializer.Serialize(list, JsonOpts));
        }
        catch { }
    }

    private static bool IsValidOemInfName(string name) =>
        !string.IsNullOrWhiteSpace(name) && Regex.IsMatch(name.Trim(), @"^oem\d+\.inf$", RegexOptions.IgnoreCase);

    private static string SanitizeFolderName(string input)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(input.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return cleaned.Length > 80 ? cleaned[..80] : cleaned;
    }
}
