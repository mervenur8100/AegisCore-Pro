using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace DriverGuard.Services;

public record AppReleaseInfo(
    string TagName,
    Version ParsedVersion,
    string ReleaseNotes,
    string HtmlUrl,
    string? ZipDownloadUrl,
    long AssetSizeBytes);

public class AppUpdaterService(AuditLogService audit)
{
    private const string LatestReleaseApi = "https://api.github.com/repos/mervenur8100/AegisCore-Pro/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("AegisCorePro-Updater/4.1");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v != null ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(4, 1, 0);
        }
    }

    public static string CurrentVersionText => $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

    public async Task<AppReleaseInfo?> CheckForAppUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString()?.Trim() ?? "" : "";
            var htmlUrl = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
            var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";

            var cleanVer = tag.TrimStart('v', 'V').Split('-')[0];
            if (!Version.TryParse(cleanVer, out var remoteVer)) return null;

            var normalizedRemote = new Version(remoteVer.Major, remoteVer.Minor, Math.Max(0, remoteVer.Build));
            if (normalizedRemote <= CurrentVersion)
                return null;

            string? zipUrl = null;
            long sizeBytes = 0;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        zipUrl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                        sizeBytes = a.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var l) ? l : 0;
                        break;
                    }
                }
            }

            audit.Log("Uygulama Güncelleme", $"Yeni AegisCore Pro sürümü bulundu: {tag}", "Bilgi", htmlUrl);
            return new AppReleaseInfo(tag, normalizedRemote, notes, htmlUrl, zipUrl, sizeBytes);
        }
        catch
        {
            return null;
        }
    }

    public async Task<(bool success, string message)> DownloadAndApplyUpdateAsync(
        AppReleaseInfo release,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.ZipDownloadUrl))
        {
            Process.Start(new ProcessStartInfo { FileName = release.HtmlUrl, UseShellExecute = true });
            return (true, "İndirme sayfası tarayıcıda açıldı.");
        }

        if (!release.ZipDownloadUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            audit.Log("Uygulama Güncelleme", "Güvensiz (HTTPS olmayan) bağlantı engellendi", "Hata", release.ZipDownloadUrl);
            return (false, "Güvenlik Kalkanı: Yalnızca HTTPS üzerinden şifreli indirmelere izin verilir.");
        }

        var workDir = Path.Combine(Path.GetTempPath(), "AegisCoreUpdate_" + Guid.NewGuid().ToString("N")[..8]);
        var zipPath = Path.Combine(workDir, "update.zip");
        var extractDir = Path.Combine(workDir, "extracted");
        Directory.CreateDirectory(extractDir);

        try
        {
            audit.Log("Uygulama Güncelleme", $"{release.TagName} HTTPS üzerinden indiriliyor", "Bilgi", release.ZipDownloadUrl);

            using var resp = await Http.GetAsync(release.ZipDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength ?? release.AssetSizeBytes;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(zipPath))
            {
                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;
                    if (totalBytes > 0)
                        progress?.Report(Math.Clamp((int)Math.Round(readTotal * 100.0 / totalBytes), 1, 95));
                }
            }

            // SHA-256 Integrity Digest + Windows Defender Malware Scan before extraction
            var sha256 = await BackupVaultService.ComputeFileSha256Async(zipPath, ct);
            var (clean, defMsg) = await BackupVaultService.ScanPathWithDefenderAsync(zipPath, ct);
            if (!clean)
            {
                try { Directory.Delete(workDir, true); } catch { }
                audit.Log("Uygulama Güncelleme", "Defender pakette tehdit tespit etti — iptal edildi", "Hata", defMsg);
                return (false, $"Güvenlik Kalkanı: İndirilen paket zararlı taramasından geçemedi ({defMsg}).");
            }
            audit.Log("Uygulama Güncelleme", $"Paket doğrulandı (SHA-256: {sha256[..16]}... | {defMsg})", "Başarılı");

            progress?.Report(100);
            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

            // Locate folder containing AegisCore.exe inside extracted zip
            var exeInside = Directory.GetFiles(extractDir, "AegisCore.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (exeInside == null)
                return (false, "İndirilen güncelleme paketinde AegisCore.exe bulunamadı.");

            var sourceDir = Path.GetDirectoryName(exeInside)!;
            var targetDir = AppContext.BaseDirectory.TrimEnd('\\');
            var pid = Environment.ProcessId;
            var scriptPath = Path.Combine(workDir, "apply_update.ps1");

            var script = $@"
$ErrorActionPreference = 'SilentlyContinue'
for ($i = 0; $i -lt 30; $i++) {{
    if (-not (Get-Process -Id {pid} -ErrorAction SilentlyContinue)) {{ break }}
    Start-Sleep -Milliseconds 300
}}
Copy-Item -Path '{sourceDir.Replace("'", "''")}\*' -Destination '{targetDir.Replace("'", "''")}' -Recurse -Force
Start-Process -FilePath '{Path.Combine(targetDir, "AegisCore.exe").Replace("'", "''")}'
Start-Sleep -Seconds 2
Remove-Item -Path '{workDir.Replace("'", "''")}' -Recurse -Force
";
            await File.WriteAllTextAsync(scriptPath, script, ct);

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });

            audit.Log("Uygulama Güncelleme", $"{release.TagName} uygulanıyor, uygulama yeniden başlatılacak", "Başarılı");
            return (true, $"AegisCore Pro {release.TagName} indirildi. Uygulama şimdi güncellenip yeniden başlatılacak.");
        }
        catch (Exception ex)
        {
            audit.Log("Uygulama Güncelleme", "Güncelleme indirilemedi", "Hata", ex.Message);
            return (false, $"Güncelleme indirilirken hata oluştu: {ex.Message}");
        }
    }
}
