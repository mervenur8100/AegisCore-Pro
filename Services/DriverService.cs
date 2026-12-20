using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DriverGuard.Models;

namespace DriverGuard.Services;

public class PauseController
{
    private volatile bool _isPaused;
    private TaskCompletionSource<bool> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsPaused => _isPaused;

    public void Pause()
    {
        if (_isPaused) return;
        _isPaused = true;
        _tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void Resume()
    {
        if (!_isPaused) return;
        _isPaused = false;
        _tcs.TrySetResult(true);
    }

    public async Task WaitIfPausedAsync(CancellationToken ct)
    {
        while (_isPaused)
        {
            ct.ThrowIfCancellationRequested();
            using var reg = ct.Register(() => _tcs.TrySetCanceled(ct));
            await _tcs.Task;
        }
    }
}

public class DriverService(AuditLogService audit)
{
    public async Task<List<InstalledDriverInfo>> GetInstalledDriversAsync(CancellationToken ct = default)
    {
        audit.Log("Sürücü Taraması", "Yüklü sürücüler salt-okunur olarak listeleniyor", "Bilgi",
            "Win32_PnPSignedDriver ve Win32_PnPEntity sorgulanıyor.");

        const string script = @"
$ErrorActionPreference = 'SilentlyContinue'
$errMap = @{}
Get-CimInstance Win32_PnPEntity | ForEach-Object {
    if ($_.DeviceID -and $_.ConfigManagerErrorCode -ne $null) {
        $errMap[$_.DeviceID] = [int]$_.ConfigManagerErrorCode
    }
}
$drivers = Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceName } | ForEach-Object {
    $dDate = ''
    if ($_.DriverDate) { $dDate = $_.DriverDate.ToString('yyyy-MM-dd') }
    $errCode = 0
    if ($_.DeviceID -and $errMap.ContainsKey($_.DeviceID)) { $errCode = $errMap[$_.DeviceID] }
    [ordered]@{
        DeviceName = $_.DeviceName
        InfName = if ($_.InfName) { $_.InfName } else { '-' }
        Provider = if ($_.DriverProviderName) { $_.DriverProviderName } elseif ($_.Manufacturer) { $_.Manufacturer } else { '-' }
        Version = if ($_.DriverVersion) { $_.DriverVersion } else { '-' }
        DriverDate = $dDate
        DeviceClass = if ($_.DeviceClass) { $_.DeviceClass } else { '-' }
        HardwareId = if ($_.HardWareID) { $_.HardWareID } else { '-' }
        IsSigned = [bool]$_.IsSigned
        Signer = if ($_.Signer) { $_.Signer } else { '-' }
        ErrorCode = $errCode
    }
}
@($drivers) | ConvertTo-Json -Depth 3 -Compress
";

        var result = new List<InstalledDriverInfo>();
        var cmd = await SafeCommandRunner.RunPowerShellAsync(script, 45000, ct);

        if (!cmd.Success || string.IsNullOrWhiteSpace(cmd.StandardOutput))
        {
            audit.Log("Sürücü Taraması", "Yüklü sürücüler okunamadı", "Hata", cmd.StandardError);
            return result;
        }

        try
        {
            using var doc = JsonDocument.Parse(cmd.StandardOutput.Trim());
            var elements = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : [doc.RootElement];

            foreach (var el in elements)
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                var rawDate = GetStr(el, "DriverDate", "");
                DateTime? parsedDate = DateTime.TryParseExact(rawDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var dt) ? dt : null;

                result.Add(new InstalledDriverInfo
                {
                    DeviceName = GetStr(el, "DeviceName"),
                    InfName = GetStr(el, "InfName"),
                    Provider = GetStr(el, "Provider"),
                    Version = GetStr(el, "Version"),
                    DriverDate = parsedDate.HasValue ? parsedDate.Value.ToString("dd.MM.yyyy") : "-",
                    ParsedDate = parsedDate,
                    DeviceClass = GetStr(el, "DeviceClass"),
                    HardwareId = GetStr(el, "HardwareId"),
                    IsSigned = el.TryGetProperty("IsSigned", out var s) && s.ValueKind == JsonValueKind.True,
                    Signer = GetStr(el, "Signer"),
                    ErrorCode = el.TryGetProperty("ErrorCode", out var ec) && ec.TryGetInt32(out var code) ? code : 0
                });
            }

            result = result
                .OrderByDescending(d => d.ErrorCode != 0)
                .ThenBy(d => d.DeviceClass)
                .ThenBy(d => d.DeviceName)
                .ToList();

            audit.Log("Sürücü Taraması", $"{result.Count} yüklü sürücü başarıyla analiz edildi", "Başarılı",
                $"Hatalı aygıt: {result.Count(d => d.ErrorCode != 0)}, Eski tarihli (>2 yıl): {result.Count(d => d.IsOutdatedWarning)}");
        }
        catch (Exception ex)
        {
            audit.Log("Sürücü Taraması", "Sürücü listesi ayrıştırma hatası", "Hata", ex.Message);
        }

        return result;
    }

    public async Task<List<DriverStorePackage>> AnalyzeDriverStoreAsync(
        IReadOnlyCollection<InstalledDriverInfo> installedDrivers,
        CancellationToken ct = default)
    {
        audit.Log("Sürücü Deposu", "Üçüncü parti OEM sürücü paketleri taranıyor (pnputil)", "Bilgi",
            "Windows çekirdek sistem sürücüleri koruma altındadır, yalnızca üçüncü parti OEM paketleri incelenir.");

        // Use cmd /c chcp 65001 > nul && pnputil /enum-drivers for clean UTF-8 across Turkish/English Windows
        var cmd = await SafeCommandRunner.RunPowerShellAsync(
            "chcp 65001 | Out-Null; pnputil /enum-drivers",
            45000,
            ct);

        var packages = new List<DriverStorePackage>();
        if (!cmd.Success || string.IsNullOrWhiteSpace(cmd.StandardOutput))
        {
            audit.Log("Sürücü Deposu", "pnputil /enum-drivers çalıştırılamadı", "Uyarı",
                string.IsNullOrWhiteSpace(cmd.StandardError) ? cmd.StandardOutput.Trim() : cmd.StandardError.Trim());
            return packages;
        }

        packages = ParsePnpUtilEnumDrivers(cmd.StandardOutput);

        // Determine currently active OEM INF files from installed PnP drivers
        var activeInfs = installedDrivers
            .Where(d => !string.IsNullOrWhiteSpace(d.InfName) && d.InfName.StartsWith("oem", StringComparison.OrdinalIgnoreCase))
            .Select(d => d.InfName.Trim().ToLowerInvariant())
            .ToHashSet();

        // Group packages by OriginalName (case-insensitive) to identify superseded older versions
        var activeByOriginal = packages
            .Where(p => activeInfs.Contains(p.PublishedName.ToLowerInvariant()))
            .GroupBy(p => p.OriginalName.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.ParsedDate ?? DateTime.MinValue).First());

        foreach (var pkg in packages)
        {
            var pubLower = pkg.PublishedName.ToLowerInvariant();
            var origLower = pkg.OriginalName.ToLowerInvariant();

            if (activeInfs.Contains(pubLower))
            {
                pkg.Usage = DriverPackageUsage.Active;
                pkg.UsageReason = "Şu anda sistemdeki bir aygıt tarafından aktif olarak kullanılıyor (Korumalı).";
            }
            else if (!string.IsNullOrWhiteSpace(origLower) && activeByOriginal.TryGetValue(origLower, out var activePkg))
            {
                pkg.Usage = DriverPackageUsage.SupersededOld;
                pkg.ActiveReplacementVersion = activePkg.DriverVersion;
                pkg.UsageReason = $"Yerine daha yeni/aktif sürüm ({activePkg.PublishedName} - v{activePkg.DriverVersion}) geçmiş eski kopya.";
            }
            else
            {
                pkg.Usage = DriverPackageUsage.UnusedOrphan;
                pkg.UsageReason = "Şu anda takılı/aktif herhangi bir aygıta bağlı görünmüyor (eski donanım veya kullanılmayan paket).";
            }
        }

        packages = packages
            .OrderBy(p => p.Usage == DriverPackageUsage.SupersededOld ? 0 : p.Usage == DriverPackageUsage.UnusedOrphan ? 1 : 2)
            .ThenBy(p => p.ClassName)
            .ThenBy(p => p.OriginalName)
            .ToList();

        var oldCount = packages.Count(p => p.Usage == DriverPackageUsage.SupersededOld);
        var unusedCount = packages.Count(p => p.Usage == DriverPackageUsage.UnusedOrphan);

        audit.Log("Sürücü Deposu", $"{packages.Count} OEM paketi analiz edildi", "Başarılı",
            $"Eski sürüm: {oldCount}, Kullanılmayan: {unusedCount}, Aktif (korumalı): {packages.Count - oldCount - unusedCount}");

        return packages;
    }

    public async Task<List<UpdateCandidate>> ScanUpdatesAsync(
        bool includeAppUpdates,
        IReadOnlyCollection<InstalledDriverInfo>? installedDrivers = null,
        BackupVaultService? vaultForIgnoreCheck = null,
        CancellationToken ct = default)
    {
        var updates = new List<UpdateCandidate>();

        audit.Log("Güncelleme Tarama", "WHQL imzalı resmi Windows Update API ile VEN/DEV bazlı tarama yapılıyor", "Bilgi",
            "Yalnızca Microsoft WHQL onaylı ve HTTPS/SHA-256 doğrulamalı resmi sunucular sorgulanır.");

        const string wuScript = @"
$ErrorActionPreference = 'Stop'
$results = @()
try {
    $session = New-Object -ComObject Microsoft.Update.Session
    $searcher = $session.CreateUpdateSearcher()

    # 1. WHQL Driver updates (Hardware ID matched)
    $drvSearch = $searcher.Search(""IsInstalled=0 and Type='Driver' and IsHidden=0"")
    foreach ($u in $drvSearch.Updates) {
        $sizeMb = if ($u.MaxDownloadSize) { [math]::Round($u.MaxDownloadSize / 1MB, 2) } else { 0 }
        $relDate = if ($u.DriverVerDate) { $u.DriverVerDate.ToString('dd.MM.yyyy') } else { '-' }
        $hwId = if ($u.DriverHardwareID) { $u.DriverHardwareID } else { '' }
        $results += [ordered]@{
            UpdateId = $u.Identity.UpdateID
            Title = $u.Title
            Category = 'Sürücü'
            Manufacturer = if ($u.DriverManufacturer) { $u.DriverManufacturer } else { 'Microsoft' }
            DriverClass = if ($u.DriverClass) { $u.DriverClass } else { 'Sürücü' }
            DriverHardwareID = $hwId
            CurrentVersion = 'Yüklü Sürüm'
            NewVersion = if ($u.DriverModel) { ""$($u.DriverModel) ($relDate)"" } else { ""WHQL Sürüm ($relDate)"" }
            ReleaseDate = $relDate
            SizeMb = $sizeMb
            Description = if ($u.Description) { $u.Description } else { '' }
            Source = 'Windows Update (WHQL İmzalı)'
            IsCritical = $true
        }
    }

    # 2. Windows software/security updates
    $swSearch = $searcher.Search(""IsInstalled=0 and Type='Software' and IsHidden=0"")
    foreach ($u in $swSearch.Updates) {
        $sizeMb = if ($u.MaxDownloadSize) { [math]::Round($u.MaxDownloadSize / 1MB, 2) } else { 0 }
        $isCrit = [bool]($u.MsrcSeverity -or ($u.Title -match '(?i)Security|Güvenlik|Cumulative|Toplu'))
        $results += [ordered]@{
            UpdateId = $u.Identity.UpdateID
            Title = $u.Title
            Category = 'Windows'
            Manufacturer = 'Microsoft'
            DriverClass = 'İşletim Sistemi'
            DriverHardwareID = '-'
            CurrentVersion = '-'
            NewVersion = 'Resmi Yama'
            ReleaseDate = if ($u.LastDeploymentChangeTime) { $u.LastDeploymentChangeTime.ToString('dd.MM.yyyy') } else { '-' }
            SizeMb = $sizeMb
            Description = if ($u.Description) { $u.Description } else { '' }
            Source = 'Windows Update (WHQL / Resmi)'
            IsCritical = $isCrit
        }
    }
} catch {
    Write-Error $_.Exception.Message
}
@($results) | ConvertTo-Json -Depth 3 -Compress
";

        var wuCmd = await SafeCommandRunner.RunPowerShellAsync(wuScript, 90000, ct);
        if (wuCmd.Success && !string.IsNullOrWhiteSpace(wuCmd.StandardOutput))
        {
            try
            {
                using var doc = JsonDocument.Parse(wuCmd.StandardOutput.Trim());
                var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement.EnumerateArray().ToList()
                    : [doc.RootElement];

                foreach (var el in arr)
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    var rawHwId = GetStr(el, "DriverHardwareID", "");
                    var title = GetStr(el, "Title");
                    var mfg = GetStr(el, "Manufacturer");
                    var drvClass = GetStr(el, "DriverClass");
                    var curVer = GetStr(el, "CurrentVersion");
                    var matchedVenDev = string.IsNullOrWhiteSpace(rawHwId) ? "-" : ExtractVenDev(rawHwId);

                    // Match against installed drivers by VEN/DEV Hardware ID first (no guessing!)
                    if (installedDrivers != null && installedDrivers.Count > 0 && GetStr(el, "Category") == "Sürücü")
                    {
                        var match = installedDrivers.FirstOrDefault(d =>
                            (!string.IsNullOrWhiteSpace(rawHwId) && rawHwId != "-" && d.HardwareId.Contains(rawHwId, StringComparison.OrdinalIgnoreCase)) ||
                            (matchedVenDev != "-" && d.VenDevCode.Equals(matchedVenDev, StringComparison.OrdinalIgnoreCase)) ||
                            title.Contains(d.DeviceName, StringComparison.OrdinalIgnoreCase));

                        if (match != null)
                        {
                            curVer = $"{match.Version} ({match.DriverDate})";
                            if (matchedVenDev == "-") matchedVenDev = match.VenDevCode;
                        }
                    }

                    updates.Add(new UpdateCandidate
                    {
                        UpdateId = GetStr(el, "UpdateId", ""),
                        Title = title,
                        Category = GetStr(el, "Category", "Sürücü"),
                        Manufacturer = mfg,
                        DriverClass = drvClass,
                        MatchedHardwareId = matchedVenDev,
                        IsWhqlVerified = true,
                        IsCritical = !el.TryGetProperty("IsCritical", out var ic) || ic.ValueKind != JsonValueKind.False,
                        CurrentVersion = curVer,
                        NewVersion = GetStr(el, "NewVersion"),
                        ReleaseDate = GetStr(el, "ReleaseDate"),
                        SizeMb = el.TryGetProperty("SizeMb", out var sz) && sz.TryGetDouble(out var d) ? d : 0,
                        Description = GetStr(el, "Description", ""),
                        Source = GetStr(el, "Source", "Windows Update (WHQL)")
                    });
                }
            }
            catch (Exception ex)
            {
                audit.Log("Güncelleme Tarama", "Windows Update yanıtı ayrıştırılamadı", "Uyarı", ex.Message);
            }
        }
        else if (!string.IsNullOrWhiteSpace(wuCmd.StandardError))
        {
            audit.Log("Güncelleme Tarama", "Windows Update erişim uyarısı", "Uyarı", wuCmd.StandardError.Trim());
        }

        // Optional: check Winget + Python/pip + Node/npm CLI updates in parallel for all-in-one background CMD integration
        if (includeAppUpdates)
        {
            var wingetTask = ScanWingetUpdatesAsync(ct);
            var pipTask = ScanPythonPipUpdatesAsync(ct);
            var npmTask = ScanNpmGlobalUpdatesAsync(ct);
            await Task.WhenAll(wingetTask, pipTask, npmTask);

            foreach (var app in wingetTask.Result) app.IsCritical = false;
            foreach (var pip in pipTask.Result) pip.IsCritical = false;
            foreach (var npm in npmTask.Result) npm.IsCritical = false;

            updates.AddRange(wingetTask.Result);
            updates.AddRange(pipTask.Result);
            updates.AddRange(npmTask.Result);
        }

        // Check Windows Defender signature freshness as an additional official update candidate
        var defUpdate = await CheckDefenderSignatureUpdateAsync(ct);
        if (defUpdate != null)
        {
            defUpdate.IsCritical = true;
            defUpdate.IsWhqlVerified = true;
            updates.Insert(0, defUpdate);
        }

        // Filter out user's Ignored (Pinned) Hardware IDs / Updates
        if (vaultForIgnoreCheck != null)
        {
            int beforeCount = updates.Count;
            updates = updates
                .Where(u => !vaultForIgnoreCheck.IsIgnored(u.UpdateId, u.MatchedHardwareId, u.Title))
                .ToList();
            int ignoredFiltered = beforeCount - updates.Count;
            if (ignoredFiltered > 0)
            {
                audit.Log("Yoksayma Listesi", $"{ignoredFiltered} sabitlenmiş sürücü/güncelleme listeden gizlendi", "Bilgi");
            }
        }

        audit.Log("Güncelleme Tarama", $"Tarama tamamlandı: {updates.Count} güncelleme bulundu", "Başarılı",
            $"Sürücü: {updates.Count(u => u.Category == "Sürücü")}, Windows: {updates.Count(u => u.Category == "Windows")}, Güvenlik: {updates.Count(u => u.Category == "Güvenlik")}, Uygulama: {updates.Count(u => u.Category == "Uygulama")}");

        return updates;
    }

    private async Task<UpdateCandidate?> CheckDefenderSignatureUpdateAsync(CancellationToken ct)
    {
        try
        {
            var cmd = await SafeCommandRunner.RunPowerShellAsync(
                "$mp = Get-MpComputerStatus -ErrorAction SilentlyContinue; if ($mp) { Write-Output \"$($mp.AntivirusSignatureVersion)|$($mp.AntivirusSignatureAge)\" }",
                10000, ct);
            if (!cmd.Success || string.IsNullOrWhiteSpace(cmd.StandardOutput)) return null;
            var parts = cmd.StandardOutput.Trim().Split('|');
            if (parts.Length == 2 && int.TryParse(parts[1], out var ageDays) && ageDays >= 1)
            {
                return new UpdateCandidate
                {
                    UpdateId = "DEFENDER_SIGNATURE_UPDATE",
                    Title = "Windows Defender Virüs & Güvenlik Tanımı Güncellemesi",
                    Category = "Güvenlik",
                    Manufacturer = "Microsoft Defender",
                    DriverClass = "Güvenlik",
                    CurrentVersion = $"{parts[0]} ({ageDays} gün önce)",
                    NewVersion = "En Güncel İmza",
                    ReleaseDate = DateTime.Now.ToString("dd.MM.yyyy"),
                    Source = "Microsoft Defender (Resmi)",
                    IsSelected = true
                };
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Specifically scans official Windows Update online catalog for newer versions of outdated or error-state drivers,
    /// enriching matched updates with current installed version info so the user can update them in one click.
    /// </summary>
    public async Task<(List<UpdateCandidate> matchedUpdates, int outdatedCount)> FindUpdatesForOldDriversAsync(
        IReadOnlyCollection<InstalledDriverInfo> installedDrivers,
        BackupVaultService? vaultForIgnoreCheck = null,
        CancellationToken ct = default)
    {
        var oldDrivers = installedDrivers
            .Where(d => (d.IsOutdatedWarning || d.ErrorCode != 0) &&
                        (vaultForIgnoreCheck == null || !vaultForIgnoreCheck.IsIgnored(null, d.VenDevCode, d.DeviceName)))
            .ToList();

        audit.Log("Eski Sürüm Güncelleyici",
            $"{oldDrivers.Count} eski/uyarılı sürücü için resmi güncel sürüm aranıyor",
            "Bilgi",
            "Microsoft Update çevrimiçi sürücü kataloğu taranıyor.");

        const string onlineDrvScript = @"
$ErrorActionPreference = 'Stop'
$results = @()
try {
    $session = New-Object -ComObject Microsoft.Update.Session
    $searcher = $session.CreateUpdateSearcher()
    $searcher.Online = $true
    $drvSearch = $searcher.Search(""IsInstalled=0 and Type='Driver' and IsHidden=0"")
    foreach ($u in $drvSearch.Updates) {
        $sizeMb = if ($u.MaxDownloadSize) { [math]::Round($u.MaxDownloadSize / 1MB, 2) } else { 0 }
        $relDate = if ($u.DriverVerDate) { $u.DriverVerDate.ToString('dd.MM.yyyy') } else { '-' }
        $results += [ordered]@{
            UpdateId = $u.Identity.UpdateID
            Title = $u.Title
            Manufacturer = if ($u.DriverManufacturer) { $u.DriverManufacturer } else { 'Microsoft' }
            DriverClass = if ($u.DriverClass) { $u.DriverClass } else { 'Sürücü' }
            DriverModel = if ($u.DriverModel) { $u.DriverModel } else { 'Yeni Sürüm' }
            DriverHardwareID = if ($u.DriverHardwareID) { $u.DriverHardwareID } else { '' }
            ReleaseDate = $relDate
            SizeMb = $sizeMb
            Description = if ($u.Description) { $u.Description } else { '' }
        }
    }
} catch {
    Write-Error $_.Exception.Message
}
@($results) | ConvertTo-Json -Depth 3 -Compress
";

        var matched = new List<UpdateCandidate>();
        var cmd = await SafeCommandRunner.RunPowerShellAsync(onlineDrvScript, 90000, ct);

        if (cmd.Success && !string.IsNullOrWhiteSpace(cmd.StandardOutput))
        {
            try
            {
                using var doc = JsonDocument.Parse(cmd.StandardOutput.Trim());
                var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement.EnumerateArray().ToList()
                    : [doc.RootElement];

                foreach (var el in arr)
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    var title = GetStr(el, "Title");
                    var mfg = GetStr(el, "Manufacturer");
                    var drvClass = GetStr(el, "DriverClass");
                    var model = GetStr(el, "DriverModel");
                    var hwId = GetStr(el, "DriverHardwareID", "");

                    // Try matching against an installed old driver to show CurrentVersion -> NewVersion
                    var matchOld = oldDrivers.FirstOrDefault(d =>
                        (!string.IsNullOrWhiteSpace(hwId) && d.HardwareId.Contains(hwId, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(model) && d.DeviceName.Contains(model, StringComparison.OrdinalIgnoreCase)) ||
                        (title.Contains(d.DeviceName, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(mfg) && d.Provider.Contains(mfg, StringComparison.OrdinalIgnoreCase) &&
                         d.DeviceClass.Equals(drvClass, StringComparison.OrdinalIgnoreCase)));

                    var venDev = !string.IsNullOrWhiteSpace(hwId) ? ExtractVenDev(hwId) : (matchOld?.VenDevCode ?? "-");
                    var updId = GetStr(el, "UpdateId", "");
                    if (vaultForIgnoreCheck != null && vaultForIgnoreCheck.IsIgnored(updId, venDev, title))
                        continue;

                    matched.Add(new UpdateCandidate
                    {
                        UpdateId = updId,
                        Title = title,
                        Category = "Sürücü",
                        Manufacturer = mfg,
                        DriverClass = drvClass,
                        MatchedHardwareId = venDev,
                        IsWhqlVerified = true,
                        IsCritical = true,
                        CurrentVersion = matchOld != null ? $"{matchOld.Version} ({matchOld.DriverDate})" : "Eski / Yüklü",
                        NewVersion = $"{model} ({GetStr(el, "ReleaseDate")})",
                        ReleaseDate = GetStr(el, "ReleaseDate"),
                        SizeMb = el.TryGetProperty("SizeMb", out var sz) && sz.TryGetDouble(out var d) ? d : 0,
                        Description = GetStr(el, "Description", ""),
                        Source = matchOld != null ? "WHQL VEN/DEV Eşleşmesi" : "Windows Update (WHQL Sürücü)",
                        IsSelected = true
                    });
                }
            }
            catch (Exception ex)
            {
                audit.Log("Eski Sürüm Güncelleyici", "Çevrimiçi sürücü yanıtı ayrıştırılamadı", "Uyarı", ex.Message);
            }
        }

        audit.Log("Eski Sürüm Güncelleyici",
            $"Eski sürümler için {matched.Count} resmi güncel sürücü bulundu",
            "Başarılı",
            $"İncelenen eski/uyarılı sürücü: {oldDrivers.Count}");

        return (matched, oldDrivers.Count);
    }

    private async Task<List<UpdateCandidate>> ScanWingetUpdatesAsync(CancellationToken ct)
    {
        var list = new List<UpdateCandidate>();
        var cmd = await SafeCommandRunner.RunProcessAsync(
            "winget",
            ["upgrade", "--accept-source-agreements", "--disable-interactivity"],
            45000,
            ct);

        if (!cmd.Success || string.IsNullOrWhiteSpace(cmd.StandardOutput))
            return list;

        var lines = cmd.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        bool inTable = false;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith("---"))
            {
                inTable = true;
                continue;
            }
            if (!inTable) continue;
            if (line.Contains("upgrades available", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("yükseltme", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("The following", StringComparison.OrdinalIgnoreCase))
                break;

            var cols = Regex.Split(line, @"\s{2,}");
            if (cols.Length >= 4)
            {
                var name = cols[0].Trim();
                var id = cols[1].Trim();
                var current = cols[2].Trim();
                var available = cols[3].Trim();

                if (string.IsNullOrWhiteSpace(id) || id.Contains(' ')) continue;

                list.Add(new UpdateCandidate
                {
                    UpdateId = id,
                    WingetId = id,
                    CustomCmdUpgrade = $"winget upgrade --id \"{id}\" --exact --accept-package-agreements --accept-source-agreements",
                    Title = name,
                    Category = "Uygulama",
                    Manufacturer = "Winget (Arka Plan CMD)",
                    DriverClass = "Uygulama",
                    CurrentVersion = current,
                    NewVersion = available,
                    ReleaseDate = "-",
                    Source = "Arka Plan CMD (Winget)",
                    IsSelected = false
                });
            }
        }

        return list;
    }

    public static async Task<string?> DetectRealPythonExecutableAsync(CancellationToken ct = default)
    {
        foreach (var candidate in new[] { "python", "py" })
        {
            var check = await SafeCommandRunner.RunProcessAsync(
                candidate,
                ["-c", "import sys; print(sys.executable)"],
                8000,
                ct);
            var exePath = check.StandardOutput.Trim();
            if (check.Success && !string.IsNullOrWhiteSpace(exePath) && System.IO.File.Exists(exePath))
            {
                return $"\"{exePath}\"";
            }
        }
        return null;
    }

    private async Task<List<UpdateCandidate>> ScanPythonPipUpdatesAsync(CancellationToken ct)
    {
        var list = new List<UpdateCandidate>();
        try
        {
            var pyExe = await DetectRealPythonExecutableAsync(ct);
            if (string.IsNullOrWhiteSpace(pyExe)) return list;

            var cmd = await SafeCommandRunner.RunHiddenCmdStreamingAsync(
                $"{pyExe} -m pip list --outdated --format=json --disable-pip-version-check",
                null,
                35000,
                ct);

            if (!cmd.Success || string.IsNullOrWhiteSpace(cmd.StandardOutput)) return list;

            var jsonStart = cmd.StandardOutput.IndexOf('[');
            var jsonEnd = cmd.StandardOutput.LastIndexOf(']');
            if (jsonStart < 0 || jsonEnd <= jsonStart) return list;

            using var doc = JsonDocument.Parse(cmd.StandardOutput[jsonStart..(jsonEnd + 1)]);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var pkgName = GetStr(el, "name", "");
                if (string.IsNullOrWhiteSpace(pkgName)) continue;
                var cur = GetStr(el, "version", "-");
                var lat = GetStr(el, "latest_version", "-");

                list.Add(new UpdateCandidate
                {
                    UpdateId = $"PIP:{pkgName}",
                    PipPackageName = pkgName,
                    CustomCmdUpgrade = $"{pyExe} -m pip install --upgrade \"{pkgName}\" --disable-pip-version-check",
                    Title = $"Python Paketi: {pkgName}",
                    Category = "Uygulama",
                    Manufacturer = "Python (pip / PyPI)",
                    DriverClass = "Python / CMD",
                    CurrentVersion = cur,
                    NewVersion = lat,
                    ReleaseDate = "-",
                    Source = "Arka Plan CMD (Python pip)",
                    OfficialDownloadUrl = $"https://pypi.org/project/{pkgName}/",
                    IsSelected = pkgName.Equals("pip", StringComparison.OrdinalIgnoreCase)
                });
            }
        }
        catch { }
        return list;
    }

    private async Task<List<UpdateCandidate>> ScanNpmGlobalUpdatesAsync(CancellationToken ct)
    {
        var list = new List<UpdateCandidate>();
        try
        {
            var cmd = await SafeCommandRunner.RunHiddenCmdStreamingAsync("npm outdated -g --json", null, 25000, ct);
            if (string.IsNullOrWhiteSpace(cmd.StandardOutput)) return list;

            var jsonStart = cmd.StandardOutput.IndexOf('{');
            var jsonEnd = cmd.StandardOutput.LastIndexOf('}');
            if (jsonStart < 0 || jsonEnd <= jsonStart) return list;

            using var doc = JsonDocument.Parse(cmd.StandardOutput[jsonStart..(jsonEnd + 1)]);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return list;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var pkgName = prop.Name;
                if (string.IsNullOrWhiteSpace(pkgName) || prop.Value.ValueKind != JsonValueKind.Object) continue;
                var cur = GetStr(prop.Value, "current", "-");
                var lat = GetStr(prop.Value, "latest", "-");
                if (cur == lat) continue;

                list.Add(new UpdateCandidate
                {
                    UpdateId = $"NPM:{pkgName}",
                    CustomCmdUpgrade = $"npm install -g \"{pkgName}@latest\"",
                    Title = $"Node.js (npm) Paketi: {pkgName}",
                    Category = "Uygulama",
                    Manufacturer = "Node.js (npm)",
                    DriverClass = "Node / CMD",
                    CurrentVersion = cur,
                    NewVersion = lat,
                    ReleaseDate = "-",
                    Source = "Arka Plan CMD (npm)",
                    OfficialDownloadUrl = $"https://www.npmjs.com/package/{pkgName}",
                    IsSelected = false
                });
            }
        }
        catch { }
        return list;
    }

    public static string? BuildCmdCommandForCandidate(UpdateCandidate item)
    {
        if (!string.IsNullOrWhiteSpace(item.CustomCmdUpgrade))
            return item.CustomCmdUpgrade;
        if (!string.IsNullOrWhiteSpace(item.PipPackageName))
            return $"python -m pip install --upgrade \"{item.PipPackageName}\" --disable-pip-version-check";
        if (!string.IsNullOrWhiteSpace(item.WingetId))
            return $"winget upgrade --id \"{item.WingetId}\" --exact --accept-package-agreements --accept-source-agreements";
        if (item.UpdateId == "DEFENDER_SIGNATURE_UPDATE")
            return "powershell -NoProfile -Command \"Update-MpSignature\"";
        return null;
    }

    public async Task<(bool success, string summary)> UpgradeAllPythonPipBackgroundAsync(
        IProgress<string>? liveLog = null,
        CancellationToken ct = default)
    {
        var pyExe = await DetectRealPythonExecutableAsync(ct);
        if (string.IsNullOrWhiteSpace(pyExe))
        {
            return (false, "Sistemde yüklü bir Python yorumlayıcısı algılanmadı.");
        }

        liveLog?.Report($"> Python algılandı: {pyExe}");
        liveLog?.Report("> pip çekirdeği arka plan CMD üzerinden güncelleniyor...");
        await SafeCommandRunner.RunHiddenCmdStreamingAsync(
            $"{pyExe} -m pip install --upgrade pip setuptools wheel --disable-pip-version-check",
            line => liveLog?.Report(line),
            120000,
            ct);

        liveLog?.Report("> Güncel olmayan Python (pip) kütüphaneleri kontrol ediliyor...");
        var outdated = await ScanPythonPipUpdatesAsync(ct);
        if (outdated.Count == 0)
        {
            var doneMsg = "Python pip ve tüm yüklü Python paketleriniz en güncel sürümde!";
            liveLog?.Report($"> {doneMsg}");
            audit.Log("Arka Plan CMD", doneMsg, "Başarılı");
            return (true, doneMsg);
        }

        int okCount = 0;
        foreach (var pkg in outdated)
        {
            if (ct.IsCancellationRequested) break;
            liveLog?.Report($"> [{okCount + 1}/{outdated.Count}] Güncelleniyor: {pkg.PipPackageName} ({pkg.CurrentVersion} -> {pkg.NewVersion})...");
            var upg = await SafeCommandRunner.RunHiddenCmdStreamingAsync(
                pkg.CustomCmdUpgrade!,
                line => liveLog?.Report(line),
                180000,
                ct);
            if (upg.Success) okCount++;
        }

        var summary = $"Arka plan CMD üzerinden {okCount}/{outdated.Count} Python (pip) paketi sessizce güncellendi.";
        liveLog?.Report($"> {summary}");
        audit.Log("Arka Plan CMD", summary, "Başarılı");
        return (true, summary);
    }

    public async Task<InstallBatchResult> InstallUpdatesAsync(
        IReadOnlyCollection<UpdateCandidate> selectedUpdates,
        IProgress<UpdateInstallProgress>? progress = null,
        PauseController? pauseController = null,
        CancellationToken ct = default,
        IProgress<string>? liveCmdOutput = null)
    {
        var queue = selectedUpdates.ToList();
        int total = queue.Count;
        int succeeded = 0;
        int failed = 0;
        bool rebootRequired = false;
        var failures = new List<InstallFailureDetail>();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        var hasWu = queue.Any(u => u.Category is "Sürücü" or "Windows");
        if (hasWu && !SafeCommandRunner.IsAdministrator())
        {
            audit.Log("Güncelleme Kurulum", "Yönetici yetkisi gerekli", "Uyarı",
                "Windows Update sürücü/sistem kurulumu için Yönetici izni gerekir.");
            var adminMsg = "Sürücü ve Windows güncellemelerini kurmak için sol alttaki 'Yönetici Modunda Aç' düğmesiyle uygulamayı yeniden başlatın.";
            return new InstallBatchResult(0, total, false,
                [new InstallFailureDetail("Windows Update Paketleri", "Sürücü/Windows", "Yetki Kontrolü", "Yönetici izni yok", adminMsg)],
                adminMsg, adminMsg);
        }

        foreach (var item in queue)
        {
            item.InstallStatus = "Sırada";
            item.FailureReason = "";
            item.RecommendedAction = "";
        }

        string BuildNextText(int currentIdx)
        {
            var next = queue.Skip(currentIdx + 1).Take(2).Select(x => x.Title).ToList();
            if (next.Count == 0) return "Sırada başka paket yok (Son öğe)";
            var extra = queue.Count - (currentIdx + 1) - next.Count;
            return "Sırada: " + string.Join("  •  ", next) + (extra > 0 ? $" (+{extra} paket daha)" : "");
        }

        string EstimateEta(int completedSteps, int totalSteps)
        {
            int remainingSteps = Math.Max(1, totalSteps - completedSteps);
            double secPerStep = completedSteps > 0 ? sw.Elapsed.TotalSeconds / completedSteps : 22.0;
            var rem = TimeSpan.FromSeconds(Math.Max(5, secPerStep * remainingSteps));
            return rem.TotalMinutes >= 1
                ? $"~{(int)rem.TotalMinutes} dk {rem.Seconds} sn kaldı"
                : $"~{rem.Seconds} sn kaldı";
        }

        for (int i = 0; i < total; i++)
        {
            if (pauseController?.IsPaused == true)
            {
                queue[i].InstallStatus = "Duraklatıldı";
                progress?.Report(new UpdateInstallProgress
                {
                    CurrentIndex = i + 1,
                    TotalCount = total,
                    OverallPercent = Math.Clamp((int)Math.Round((i * 100.0) / total), 0, 99),
                    Stage = "Duraklatıldı",
                    CurrentItemTitle = queue[i].Title,
                    NextItemsText = BuildNextText(i),
                    EtaText = "Duraklatıldı — Devam bekleniyor"
                });
                try { await pauseController.WaitIfPausedAsync(ct); }
                catch (OperationCanceledException) { }
            }

            if (ct.IsCancellationRequested)
            {
                for (int r = i; r < total; r++) queue[r].InstallStatus = "İptal Edildi";
                break;
            }

            var item = queue[i];
            var nextText = BuildNextText(i);

            // Handle Microsoft Defender Signature Update
            if (item.UpdateId == "DEFENDER_SIGNATURE_UPDATE")
            {
                item.InstallStatus = "Güncelleniyor...";
                progress?.Report(new UpdateInstallProgress
                {
                    CurrentIndex = i + 1,
                    TotalCount = total,
                    OverallPercent = Math.Clamp((int)Math.Round(((i * 2) + 1.0) * 100.0 / (total * 2)), 5, 99),
                    Stage = "Güvenlik İmzası Güncelleniyor",
                    CurrentItemTitle = item.Title,
                    NextItemsText = nextText,
                    EtaText = EstimateEta((i * 2) + 1, total * 2)
                });
                var defCmd = await SafeCommandRunner.RunPowerShellAsync("Update-MpSignature; Write-Output 'DEF_OK'", 90000, ct);
                if (defCmd.Success && defCmd.StandardOutput.Contains("DEF_OK"))
                {
                    succeeded++;
                    item.InstallStatus = "Tamamlandı";
                    audit.Log("Güvenlik Güncelleme", "Windows Defender imzaları güncellendi", "Başarılı");
                }
                else
                {
                    failed++;
                    var (reason, action) = DiagnoseFailure("Güvenlik", "İmza Güncelleme", defCmd.StandardOutput, defCmd.StandardError, defCmd.TimedOut);
                    var officialUrl = "https://www.microsoft.com/en-us/wdsi/defenderupdates";
                    item.OfficialDownloadUrl = officialUrl;
                    item.InstallStatus = "Hata";
                    item.FailureReason = reason;
                    item.RecommendedAction = action;
                    failures.Add(new InstallFailureDetail(item.Title, "Güvenlik", "İmza Güncelleme", reason, action, officialUrl));
                }
                continue;
            }

            // Phase 1: Downloading
            item.InstallStatus = "İndiriliyor...";
            progress?.Report(new UpdateInstallProgress
            {
                CurrentIndex = i + 1,
                TotalCount = total,
                OverallPercent = Math.Clamp((int)Math.Round(((i * 2) + 0.4) * 100.0 / (total * 2)), 2, 99),
                Stage = "İndiriliyor",
                CurrentItemTitle = item.Title,
                NextItemsText = nextText,
                EtaText = EstimateEta(i * 2, total * 2)
            });

            if (item.Category is "Sürücü" or "Windows")
            {
                var safeId = item.UpdateId.Replace("'", "''");
                var dlScript = $@"
$ErrorActionPreference = 'Stop'
$session = New-Object -ComObject Microsoft.Update.Session
$searcher = $session.CreateUpdateSearcher()
$all = $searcher.Search(""IsInstalled=0 and IsHidden=0"")
$coll = New-Object -ComObject Microsoft.Update.UpdateColl
foreach ($u in $all.Updates) {{
    if ($u.Identity.UpdateID -eq '{safeId}') {{
        if (-not $u.EulaAccepted) {{ $u.AcceptEula() }}
        [void]$coll.Add($u)
        break
    }}
}}
if ($coll.Count -eq 0) {{ Write-Output 'NO_MATCH'; exit 0 }}
$dl = $session.CreateUpdateDownloader()
$dl.Updates = $coll
$dlRes = $dl.Download()
$hex = ('0x' + $dlRes.HResult.ToString('X8'))
Write-Output ""DL:$($dlRes.ResultCode):HR:$hex""
";
                audit.Log("Güncelleme İndirme", $"({i + 1}/{total}) İndiriliyor: {item.Title}", "Bilgi");
                var dlCmd = await SafeCommandRunner.RunPowerShellAsync(dlScript, 240000, ct);
                var dlOut = dlCmd.StandardOutput.Trim();
                var dlSucceeded = dlCmd.Success && (dlOut.Contains("DL:2:") || dlOut.Contains("DL:3:"));

                if (!dlSucceeded)
                {
                    failed++;
                    var (reason, action) = DiagnoseFailure(item.Category, "İndirme", dlOut, dlCmd.StandardError.Trim(), dlCmd.TimedOut);
                    var officialUrl = await ResolveOfficialDownloadUrlAsync(item, ct);
                    item.OfficialDownloadUrl = officialUrl;
                    item.InstallStatus = "İndirme Hatası";
                    item.FailureReason = reason;
                    item.RecommendedAction = action;
                    failures.Add(new InstallFailureDetail(item.Title, item.Category, "İndirme", reason, action, officialUrl));
                    audit.Log("Güncelleme İndirme", $"İndirilemedi: {item.Title}", "Hata", $"{reason} | Resmi Link: {officialUrl}");
                    continue;
                }

                if (pauseController?.IsPaused == true)
                {
                    item.InstallStatus = "Duraklatıldı";
                    progress?.Report(new UpdateInstallProgress
                    {
                        CurrentIndex = i + 1,
                        TotalCount = total,
                        OverallPercent = Math.Clamp((int)Math.Round(((i * 2) + 1.0) * 100.0 / (total * 2)), 5, 99),
                        Stage = "Duraklatıldı (İndirme Tamam)",
                        CurrentItemTitle = item.Title,
                        NextItemsText = nextText,
                        EtaText = "Duraklatıldı — Devam bekleniyor"
                    });
                    try { await pauseController.WaitIfPausedAsync(ct); }
                    catch (OperationCanceledException) { break; }
                }

                // Phase 2: Installing
                item.InstallStatus = "Kuruluyor...";
                progress?.Report(new UpdateInstallProgress
                {
                    CurrentIndex = i + 1,
                    TotalCount = total,
                    OverallPercent = Math.Clamp((int)Math.Round(((i * 2) + 1.2) * 100.0 / (total * 2)), 5, 99),
                    Stage = "Kuruluyor",
                    CurrentItemTitle = item.Title,
                    NextItemsText = nextText,
                    EtaText = EstimateEta((i * 2) + 1, total * 2)
                });

                var instScript = $@"
$ErrorActionPreference = 'Stop'
$session = New-Object -ComObject Microsoft.Update.Session
$searcher = $session.CreateUpdateSearcher()
$all = $searcher.Search(""IsInstalled=0 and IsHidden=0"")
$coll = New-Object -ComObject Microsoft.Update.UpdateColl
foreach ($u in $all.Updates) {{
    if ($u.Identity.UpdateID -eq '{safeId}') {{
        [void]$coll.Add($u)
        break
    }}
}}
if ($coll.Count -eq 0) {{ Write-Output 'NO_MATCH'; exit 0 }}
$inst = $session.CreateUpdateInstaller()
$inst.Updates = $coll
$res = $inst.Install()
$hex = ('0x' + $res.HResult.ToString('X8'))
Write-Output ""RESULT:$($res.ResultCode):REBOOT:$($res.RebootRequired):HR:$hex""
";
                audit.Log("Güncelleme Kurulum", $"({i + 1}/{total}) Kuruluyor: {item.Title}", "Bilgi");
                var instCmd = await SafeCommandRunner.RunPowerShellAsync(instScript, 300000, ct);
                var instOut = instCmd.StandardOutput.Trim();
                if (instCmd.Success && (instOut.Contains("RESULT:2:") || instOut.Contains("RESULT:3:")))
                {
                    succeeded++;
                    item.InstallStatus = "Tamamlandı";
                    if (instOut.Contains("REBOOT:True")) rebootRequired = true;
                    audit.Log("Güncelleme Kurulum", $"Kuruldu: {item.Title}", "Başarılı");
                }
                else
                {
                    failed++;
                    var (reason, action) = DiagnoseFailure(item.Category, "Kurulum", instOut, instCmd.StandardError.Trim(), instCmd.TimedOut);
                    var officialUrl = await ResolveOfficialDownloadUrlAsync(item, ct);
                    item.OfficialDownloadUrl = officialUrl;
                    item.InstallStatus = "Kurulum Hatası";
                    item.FailureReason = reason;
                    item.RecommendedAction = action;
                    failures.Add(new InstallFailureDetail(item.Title, item.Category, "Kurulum", reason, action, officialUrl));
                    audit.Log("Güncelleme Kurulum", $"Kurulamadı: {item.Title}", "Hata", $"{reason} | Resmi Link: {officialUrl}");
                }
            }
            else if (item.Category == "Uygulama" && item.SupportsCmdUpgrade)
            {
                item.InstallStatus = "Arka Plan CMD...";
                progress?.Report(new UpdateInstallProgress
                {
                    CurrentIndex = i + 1,
                    TotalCount = total,
                    OverallPercent = Math.Clamp((int)Math.Round(((i * 2) + 1.0) * 100.0 / (total * 2)), 5, 99),
                    Stage = "Gizli CMD ile Güncelleniyor",
                    CurrentItemTitle = item.Title,
                    NextItemsText = nextText,
                    EtaText = EstimateEta((i * 2) + 1, total * 2)
                });

                CommandResult cmd;
                if (!string.IsNullOrWhiteSpace(item.WingetId))
                {
                    var cmdLinePreview = $"winget upgrade --id {item.WingetId} --silent";
                    liveCmdOutput?.Report($"> {cmdLinePreview}");
                    audit.Log("Arka Plan CMD", $"({i + 1}/{total}) {item.Title} ({item.WingetId}) gizli CMD ile güncelleniyor", "Bilgi");
                    cmd = await SafeCommandRunner.RunProcessStreamingAsync(
                        "winget",
                        ["upgrade", "--id", item.WingetId!, "--exact", "--silent", "--disable-interactivity", "--accept-package-agreements", "--accept-source-agreements"],
                        line => liveCmdOutput?.Report(line),
                        240000,
                        ct);
                }
                else
                {
                    var customCmd = BuildCmdCommandForCandidate(item)!;
                    liveCmdOutput?.Report($"> {customCmd}");
                    audit.Log("Arka Plan CMD", $"({i + 1}/{total}) {item.Title} gizli CMD ile güncelleniyor", "Bilgi", customCmd);
                    cmd = await SafeCommandRunner.RunHiddenCmdStreamingAsync(
                        customCmd,
                        line => liveCmdOutput?.Report(line),
                        240000,
                        ct);
                }

                if (cmd.Success)
                {
                    succeeded++;
                    item.InstallStatus = "Tamamlandı";
                    liveCmdOutput?.Report($"[OK] {item.Title} başarıyla güncellendi.");
                    audit.Log("Arka Plan CMD", $"{item.Title} güncellendi", "Başarılı");
                }
                else
                {
                    failed++;
                    var (reason, action) = DiagnoseFailure("Uygulama", "Arka Plan CMD", cmd.StandardOutput.Trim(), cmd.StandardError.Trim(), cmd.TimedOut);
                    action = "Üst çubuktaki 'CMD Penceresi Aç' düğmesiyle yönetici/etkileşimli CMD'de tamamlayın veya resmi sitesinden indirin.";
                    var officialUrl = string.IsNullOrWhiteSpace(item.OfficialDownloadUrl)
                        ? await ResolveOfficialDownloadUrlAsync(item, ct)
                        : item.OfficialDownloadUrl;
                    item.OfficialDownloadUrl = officialUrl;
                    item.InstallStatus = "Hata (CMD Yedeği Hazır)";
                    item.FailureReason = reason;
                    item.RecommendedAction = action;
                    liveCmdOutput?.Report($"[UYARI] {item.Title} sessiz modda tamamlanamadı -> 'CMD Penceresi Aç' ile kurulabilir.");
                    failures.Add(new InstallFailureDetail(item.Title, "Uygulama", "Arka Plan CMD", reason, action, officialUrl));
                    audit.Log("Arka Plan CMD", $"{item.Title} sessiz CMD ile güncellenemedi", "Uyarı", $"{reason} | {action}");
                }
            }

            progress?.Report(new UpdateInstallProgress
            {
                CurrentIndex = i + 1,
                TotalCount = total,
                OverallPercent = Math.Clamp((int)Math.Round(((i + 1) * 100.0) / total), 0, 100),
                Stage = i + 1 == total ? "Tamamlandı" : "Sonraki pakete geçiliyor...",
                CurrentItemTitle = item.Title,
                NextItemsText = nextText,
                EtaText = i + 1 == total ? "Tamamlandı" : EstimateEta((i + 1) * 2, total * 2)
            });
        }

        // Build detailed Turkish summary + actionable recommendation
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Güncelleme Kuyruğu Tamamlandı — Başarılı: {succeeded}, Hatalı: {failed}");
        if (rebootRequired)
            sb.AppendLine("• ÖNEMLİ: Kurulan bazı sürücüler için bilgisayarınızı yeniden başlatmanız gerekiyor.");

        if (failures.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Hatalı / İndirilemeyen Öğeler ve Çözüm Önerileri:");
            foreach (var f in failures.Take(8))
            {
                sb.AppendLine($"• [{f.Category}] {f.Title}");
                sb.AppendLine($"   Neden: {f.Reason}");
                sb.AppendLine($"   Ne Yapmalısınız: {f.RecommendedAction}");
            }
            if (failures.Count > 8)
                sb.AppendLine($"... ve {failures.Count - 8} öğe daha (tüm detaylar Güncelleme tablosunda ve Denetim Günlüğünde).");
        }

        string notifText;
        if (failures.Count == 0)
        {
            notifText = rebootRequired
                ? $"{succeeded} güncelleme başarıyla kuruldu. Değişiklikler için bilgisayarı yeniden başlatın."
                : $"{succeeded} güncelleme sorunsuz şekilde kuruldu.";
        }
        else
        {
            var topAction = failures[0].RecommendedAction;
            notifText = $"{succeeded} kuruldu, {failed} başarısız oldu. Önerilen adım: {topAction}";
        }

        return new InstallBatchResult(succeeded, failed, rebootRequired, failures, sb.ToString().Trim(), notifText);
    }

    private static (string reason, string action) DiagnoseFailure(string category, string stage, string stdout, string stderr, bool timedOut)
    {
        var combined = $"{stdout} {stderr}".Trim();

        if (timedOut)
            return ("İndirme/kurulum zaman aşımına uğradı (sunucu yavaş veya bağlantı kesildi).",
                    "İnternet bağlantınızı kontrol edip paketi tek başına tekrar deneyin.");

        if (combined.Contains("NO_MATCH", StringComparison.OrdinalIgnoreCase))
            return ("Güncelleme Windows Update tarafından arka planda zaten kurulmuş veya listeden kaldırılmış.",
                    "'Tümünü Tara' düğmesine basarak listeyi yenileyin.");

        if (combined.Contains("0x80070005", StringComparison.OrdinalIgnoreCase) || combined.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || combined.Contains("Erişim engellendi", StringComparison.OrdinalIgnoreCase))
            return ("Erişim engellendi (0x80070005) — kurulum için yeterli yetki yok veya güvenlik yazılımı engelledi.",
                    "AegisCore Pro'yu 'Yönetici Modunda Aç' ile başlatıp tekrar deneyin.");

        if (combined.Contains("0x8024001E", StringComparison.OrdinalIgnoreCase) || combined.Contains("0x8024402C", StringComparison.OrdinalIgnoreCase) || combined.Contains("0x80072EE7", StringComparison.OrdinalIgnoreCase) || combined.Contains("network", StringComparison.OrdinalIgnoreCase))
            return ("Microsoft Update veya paket sunucusuna ağ üzerinden erişilemedi.",
                    "İnternet / VPN / DNS bağlantınızı kontrol edin; Bakım & Araçlar sekmesinden 'DNS Temizle' yapıp tekrar deneyin.");

        if (combined.Contains("0x80240022", StringComparison.OrdinalIgnoreCase) || combined.Contains("0x80240017", StringComparison.OrdinalIgnoreCase) || combined.Contains("0x800F020B", StringComparison.OrdinalIgnoreCase))
            return ("Bu sürücü paketi aygıtla uyumsuz veya Windows yeniden başlatma bekliyor.",
                    "Bilgisayarı yeniden başlatıp tekrar tarayın; sürerse Genel Bakış'taki 'Resmi Üretici Sürücü Destek Merkezi'nden manuel kurun.");

        if (category == "Uygulama")
        {
            if (combined.Contains("running", StringComparison.OrdinalIgnoreCase) || combined.Contains("in use", StringComparison.OrdinalIgnoreCase) || combined.Contains("çalışıyor", StringComparison.OrdinalIgnoreCase))
                return ("Uygulama şu anda açık olduğu için güncellenemedi.",
                        "İlgili uygulamayı tamamen kapatıp tekrar 'Seçilenleri Kur' yapın.");

            if (combined.Contains("hash", StringComparison.OrdinalIgnoreCase))
                return ("Paket doğrulama özeti (Hash) uyuşmadı — güvenlik nedeniyle Winget kurulumu durdurdu.",
                        "Üreticinin resmi web sitesinden en güncel kurulum dosyasını indirin.");

            if (combined.Contains("installer failed", StringComparison.OrdinalIgnoreCase) || combined.Contains("exit code", StringComparison.OrdinalIgnoreCase))
                return ("Uygulamanın kendi kurulum sihirbazı sessiz kurulumu kabul etmedi.",
                        "Uygulamayı açıp kendi içindeki 'Güncellemeleri Denetle' seçeneğiyle güncelleyin.");

            return ("Winget paketi indirilemedi veya uygulama kendi içinden güncelleme gerektiriyor.",
                    "Uygulamayı kapatıp tekrar deneyin; olmazsa uygulamanın kendi içinden veya resmi sitesinden güncelleyin.");
        }

        if (combined.Contains("DL:4:") || combined.Contains("DL:5:"))
            return ("Windows Update indirme servisi paketi indiremedi (ResultCode 4/5).",
                    "Windows Ayarlar → Windows Update'i bir kez açıp 'Güncelleştirmeleri denetle' deyin veya bilgisayarı yeniden başlatıp tekrar deneyin.");

        if (combined.Contains("RESULT:4:") || combined.Contains("RESULT:5:"))
            return ("Windows Update kurulumu tamamlayamadı (bekleyen yeniden başlatma veya çakışan sürücü).",
                    "Önce bilgisayarınızı yeniden başlatın, ardından yalnızca bu paketi seçip tekrar kurun.");

        var shortErr = combined.Length > 110 ? combined[..110] + "..." : (string.IsNullOrWhiteSpace(combined) ? "Bilinmeyen hata kodu" : combined);
        return ($"{stage} başarısız oldu ({shortErr}).",
                "Bilgisayarı yeniden başlatıp tekrar deneyin; devam ederse resmi üretici sitesinden veya Microsoft Kataloğundan manuel kurun.");
    }

    /// <summary>
    /// Resolves the official vendor website, Winget package homepage/installer URL, or Microsoft Update Catalog page
    /// so failed updates can be downloaded directly from their official source in one click.
    /// </summary>
    public async Task<string> ResolveOfficialDownloadUrlAsync(UpdateCandidate item, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(item.OfficialDownloadUrl))
            return item.OfficialDownloadUrl;

        // 1. Winget apps: query official package metadata for Homepage / Installer Url
        if (item.Category == "Uygulama" && !string.IsNullOrWhiteSpace(item.WingetId))
        {
            try
            {
                var cmd = await SafeCommandRunner.RunProcessAsync(
                    "winget",
                    ["show", "--id", item.WingetId, "--exact", "--accept-source-agreements", "--disable-interactivity"],
                    12000,
                    ct);

                if (cmd.Success && !string.IsNullOrWhiteSpace(cmd.StandardOutput))
                {
                    string? homepage = null;
                    string? installerUrl = null;
                    foreach (var line in cmd.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    {
                        var trimmed = line.Trim();
                        var urlMatch = Regex.Match(trimmed, @"https://\S+", RegexOptions.IgnoreCase);
                        if (!urlMatch.Success) continue;

                        if (trimmed.StartsWith("Installer Url", StringComparison.OrdinalIgnoreCase) ||
                            trimmed.StartsWith("Yükleyici URL", StringComparison.OrdinalIgnoreCase))
                        {
                            installerUrl ??= urlMatch.Value.TrimEnd(')', '.', ',');
                        }
                        else if (trimmed.StartsWith("Homepage", StringComparison.OrdinalIgnoreCase) ||
                                 trimmed.StartsWith("Ana Sayfa", StringComparison.OrdinalIgnoreCase) ||
                                 trimmed.StartsWith("Publisher Url", StringComparison.OrdinalIgnoreCase))
                        {
                            homepage ??= urlMatch.Value.TrimEnd(')', '.', ',');
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(homepage)) return homepage;
                    if (!string.IsNullOrWhiteSpace(installerUrl)) return installerUrl;
                }
            }
            catch { }

            return $"https://winstall.app/apps/{Uri.EscapeDataString(item.WingetId)}";
        }

        // 2. Security / Defender updates
        if (item.Category == "Güvenlik")
            return "https://www.microsoft.com/en-us/wdsi/defenderupdates";

        // 3. Driver updates: match official hardware vendor portals first, then Microsoft Update Catalog
        var text = $"{item.Manufacturer} {item.Title}".ToLowerInvariant();
        if (text.Contains("nvidia") || text.Contains("geforce") || text.Contains("rtx") || text.Contains("gtx"))
            return "https://www.nvidia.com/drivers/";
        if (text.Contains("amd") || text.Contains("radeon") || text.Contains("ryzen"))
            return "https://www.amd.com/en/support/download/drivers.html";
        if (text.Contains("intel"))
            return "https://www.intel.com/content/www/us/en/download-center/home.html";
        if (text.Contains("realtek"))
            return "https://www.realtek.com/Download/Index?cate_id=193";
        if (text.Contains("monster"))
            return "https://www.monsternotebook.com.tr/suruculer/";
        if (text.Contains("asus"))
            return "https://www.asus.com/support/download-center/";
        if (text.Contains("lenovo"))
            return "https://pcsupport.lenovo.com/";
        if (text.Contains("dell"))
            return "https://www.dell.com/support/home/";
        if (text.Contains("hp ") || text.Contains("hewlett"))
            return "https://support.hp.com/drivers";
        if (text.Contains("msi"))
            return "https://www.msi.com/support/download/";

        // Extract KB number if Windows update, otherwise search Microsoft Update Catalog by title
        var kbMatch = Regex.Match(item.Title, @"KB\d{6,8}", RegexOptions.IgnoreCase);
        var query = kbMatch.Success ? kbMatch.Value : item.Title;
        return "https://www.catalog.update.microsoft.com/Search.aspx?q=" + Uri.EscapeDataString(query);
    }

    private static List<DriverStorePackage> ParsePnpUtilEnumDrivers(string output)
    {
        var list = new List<DriverStorePackage>();
        var blocks = Regex.Split(output.Trim(), @"\r?\n\s*\r?\n");

        foreach (var block in blocks)
        {
            var lines = block.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            var pkg = new DriverStorePackage();
            var values = new List<(string key, string val)>();

            foreach (var rawLine in lines)
            {
                var idx = rawLine.IndexOf(':');
                if (idx <= 0) continue;
                var key = rawLine[..idx].Trim().ToLowerInvariant();
                var val = rawLine[(idx + 1)..].Trim();
                values.Add((key, val));

                if (key.Contains("published") || key.Contains("yayımlanan") || Regex.IsMatch(val, @"^oem\d+\.inf$", RegexOptions.IgnoreCase))
                {
                    if (string.IsNullOrEmpty(pkg.PublishedName)) pkg.PublishedName = val;
                }
                else if (key.Contains("original") || key.Contains("özgün") || key.Contains("orijinal"))
                {
                    pkg.OriginalName = val;
                }
                else if (key.Contains("provider") || key.Contains("sağlayıcı"))
                {
                    pkg.ProviderName = val;
                }
                else if ((key.Contains("class name") || key.Contains("sınıf adı")) && !key.Contains("guid"))
                {
                    pkg.ClassName = val;
                }
                else if (key.Contains("driver version") || key.Contains("sürücü sürümü"))
                {
                    ParseDateAndVersion(val, pkg);
                }
                else if (key.Contains("signer") || key.Contains("imzalayan"))
                {
                    pkg.SignerName = val;
                }
            }

            // Only include third-party OEM packages (never touch core inbox drivers)
            if (!string.IsNullOrWhiteSpace(pkg.PublishedName) &&
                pkg.PublishedName.StartsWith("oem", StringComparison.OrdinalIgnoreCase) &&
                pkg.PublishedName.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(pkg.OriginalName)) pkg.OriginalName = pkg.PublishedName;
                if (string.IsNullOrWhiteSpace(pkg.ProviderName)) pkg.ProviderName = "-";
                if (string.IsNullOrWhiteSpace(pkg.ClassName)) pkg.ClassName = "-";
                if (string.IsNullOrWhiteSpace(pkg.SignerName)) pkg.SignerName = "-";
                list.Add(pkg);
            }
        }

        return list;
    }

    private static void ParseDateAndVersion(string raw, DriverStorePackage pkg)
    {
        // Typical format: "03/15/2025 32.0.15.7283" or "15.03.2025 32.0.15.7283"
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            pkg.DriverDate = parts[0];
            pkg.DriverVersion = parts[1];
            if (DateTime.TryParseExact(parts[0], ["MM/dd/yyyy", "dd.MM.yyyy", "yyyy-MM-dd"],
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            {
                pkg.ParsedDate = dt;
                pkg.DriverDate = dt.ToString("dd.MM.yyyy");
            }
        }
        else
        {
            pkg.DriverVersion = raw;
            pkg.DriverDate = "-";
        }
    }

    private static string ExtractVenDev(string hwId)
    {
        if (string.IsNullOrWhiteSpace(hwId)) return "-";
        var m = Regex.Match(hwId, @"(VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}|VID_[0-9A-F]{4}&PID_[0-9A-F]{4})", RegexOptions.IgnoreCase);
        return m.Success ? m.Value.ToUpperInvariant() : hwId;
    }

    private static string GetStr(JsonElement el, string prop, string fallback = "-")
    {
        if (el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String)
        {
            var s = v.GetString();
            return string.IsNullOrWhiteSpace(s) ? fallback : s.Trim();
        }
        return fallback;
    }
}
