using System.Diagnostics;
using System.Text.Json;
using DriverGuard.Models;

namespace DriverGuard.Services;

public class SecurityShieldService(AuditLogService audit)
{
    /// <summary>
    /// Performs a fast, comprehensive, read-only deep security & intrusion scan using official Windows APIs:
    /// 1. Masquerading / temp-path / unsigned running processes
    /// 2. Unsigned or suspiciously located running kernel drivers (BYOVD / rootkit indicators)
    /// 3. Fileless WMI Event Subscriptions (root\subscription)
    /// 4. Suspicious Startup / Run registry persistence entries
    /// 5. Live external TCP connections mapped to processes (C2 / intrusion monitoring)
    /// 6. Windows Defender live threat & signature telemetry
    /// </summary>
    public async Task<SecurityScanReport> RunDeepSecurityScanAsync(CancellationToken ct = default)
    {
        audit.Log("Güvenlik Kalkanı", "Derin sızma, kalıcılık ve anomali taraması başlatıldı", "Bilgi",
            "Süreçler, çekirdek sürücüleri, WMI abonelikleri, başlangıç kayıtları ve canlı ağ bağlantıları inceleniyor.");

        const string script = @"
$ErrorActionPreference = 'SilentlyContinue'
$findings = [System.Collections.Generic.List[object]]::new()
$connsOut = [System.Collections.Generic.List[object]]::new()

# 1. Process Path & Masquerading Analysis
$procs = @(Get-CimInstance Win32_Process)
$procMap = @{}
$systemNames = @('svchost.exe','lsass.exe','csrss.exe','services.exe','smss.exe','wininit.exe','winlogon.exe','taskhostw.exe','explorer.exe')
$suspiciousDirRx = '(?i)(\\AppData\\Local\\Temp\\|\\Users\\Public\\|\\ProgramData\\[^\\]+\.exe$|\\Downloads\\)'

foreach ($p in $procs) {
    $procMap[[int]$p.ProcessId] = $p
    $name = if ($p.Name) { $p.Name.ToLowerInvariant() } else { '' }
    $path = if ($p.ExecutablePath) { $p.ExecutablePath } else { '' }
    if (-not $path) { continue }

    # Check Windows system process name running outside C:\Windows
    if ($systemNames -contains $name) {
        if ($path -notmatch '(?i)^C:\\Windows\\') {
            $findings.Add([ordered]@{
                Severity = 'Kritik'
                Category = 'Taklit Süreç (Masquerading)'
                Target = $p.Name
                PathOrDetail = $path
                Description = 'Windows sistem süreci adı standart C:\Windows klasörü dışında çalışıyor — olası gizli zararlı!'
                ProcessId = [int]$p.ProcessId
            })
        }
    }

    # Check processes running from Temp / Public / Downloads
    if ($path -match $suspiciousDirRx) {
        $sig = Get-AuthenticodeSignature -FilePath $path
        $sigStatus = if ($sig) { $sig.Status.ToString() } else { 'Unknown' }
        if ($sigStatus -ne 'Valid') {
            $findings.Add([ordered]@{
                Severity = 'Yüksek'
                Category = 'Şüpheli Süreç'
                Target = $p.Name
                PathOrDetail = $path
                Description = ""Geçici/genel klasörden çalışan imzasız süreç (İmza: $sigStatus).""
                ProcessId = [int]$p.ProcessId
            })
        }
    }
}

# 2. Running Kernel Drivers Signature & Path Audit (Rootkit / BYOVD indicator check)
$drivers = @(Get-CimInstance Win32_SystemDriver | Where-Object { $_.State -eq 'Running' })
foreach ($d in $drivers) {
    $dPath = if ($d.PathName) { $d.PathName -replace '^\\\?\?\\','' } else { '' }
    if (-not $dPath) { continue }
    if ($dPath -match '(?i)(\\Temp\\|\\AppData\\|\\Users\\Public\\|\\Downloads\\)') {
        $findings.Add([ordered]@{
            Severity = 'Kritik'
            Category = 'Çekirdek Sürücü Anomalisi'
            Target = $d.Name
            PathOrDetail = $dPath
            Description = 'Çalışan çekirdek sürücüsü standart sistem klasörü dışında (Temp/AppData) konumlanmış — olası rootkit/BYOVD!'
            ProcessId = $null
        })
    } elseif (Test-Path -LiteralPath $dPath) {
        if ($dPath -notmatch '(?i)^C:\\Windows\\System32\\drivers\\') {
            $sig = Get-AuthenticodeSignature -FilePath $dPath
            if ($sig -and $sig.Status -ne 'Valid') {
                $findings.Add([ordered]@{
                    Severity = 'Yüksek'
                    Category = 'İmzasız Çekirdek Sürücüsü'
                    Target = $d.Name
                    PathOrDetail = $dPath
                    Description = ""Standart dışı konumda çalışan sürücünün dijital imzası geçerli değil ($($sig.Status)).""
                    ProcessId = $null
                })
            }
        }
    }
}

# 3. Fileless WMI Event Subscriptions (Stealth Persistence Check)
$wmiConsumers = @(Get-CimInstance -Namespace root\subscription -ClassName CommandLineEventConsumer)
$wmiScripts = @(Get-CimInstance -Namespace root\subscription -ClassName ActiveScriptEventConsumer)
$wmiCount = $wmiConsumers.Count + $wmiScripts.Count
foreach ($c in $wmiConsumers) {
    $findings.Add([ordered]@{
        Severity = 'Yüksek'
        Category = 'WMI Dosyasız Kalıcılık'
        Target = if ($c.Name) { $c.Name } else { 'CommandLineEventConsumer' }
        PathOrDetail = if ($c.CommandLineTemplate) { $c.CommandLineTemplate } else { $c.ExecutablePath }
        Description = 'WMI olay tetikleyicisi tespit edildi. Dosyasız zararlılar sıkça bu yöntemi kullanır — kaynağını doğrulayın.'
        ProcessId = $null
    })
}
foreach ($s in $wmiScripts) {
    $findings.Add([ordered]@{
        Severity = 'Kritik'
        Category = 'WMI Dosyasız Betik'
        Target = if ($s.Name) { $s.Name } else { 'ActiveScriptEventConsumer' }
        PathOrDetail = if ($s.ScriptFileName) { $s.ScriptFileName } else { 'Inline Script' }
        Description = 'WMI ActiveScript kalıcılığı tespit edildi — yüksek riskli gizli betik tetikleyicisi!'
        ProcessId = $null
    })
}

# 4. Startup / Run Registry Persistence Check
$runKeys = @(
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run',
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce',
    'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run',
    'HKLM:\Software\Microsoft\Windows\CurrentVersion\RunOnce'
)
$startupChecked = 0
foreach ($rk in $runKeys) {
    if (-not (Test-Path $rk)) { continue }
    $props = (Get-ItemProperty $rk).PSObject.Properties | Where-Object { $_.Name -notmatch '^PS' }
    foreach ($pr in $props) {
        $startupChecked++
        $val = [string]$pr.Value
        if ($val -match '(?i)(powershell.*-enc|cmd\.exe.*/c.*http|mshta|wscript|cscript|\\AppData\\Local\\Temp\\|\\Users\\Public\\)') {
            $findings.Add([ordered]@{
                Severity = 'Yüksek'
                Category = 'Şüpheli Başlangıç Kaydı'
                Target = $pr.Name
                PathOrDetail = ""$rk => $val""
                Description = 'Windows açılışında gizli komut/betik veya geçici klasör çalıştıran şüpheli başlangıç kaydı.'
                ProcessId = $null
            })
        }
    }
}

# 5. Live External Network Connections (Intrusion / C2 Check)
$tcp = @(Get-NetTCPConnection -State Established,Listen | Select-Object -First 80)
foreach ($c in $tcp) {
    $pidVal = [int]$c.OwningProcess
    $pObj = if ($procMap.ContainsKey($pidVal)) { $procMap[$pidVal] } else { $null }
    $pName = if ($pObj -and $pObj.Name) { $pObj.Name } else { ""PID $pidVal"" }
    $pPath = if ($pObj -and $pObj.ExecutablePath) { $pObj.ExecutablePath } else { '-' }
    $isExternal = ($c.State -eq 'Established') -and ($c.RemoteAddress -notmatch '^(127\.|::1|0\.0\.0\.0|192\.168\.|10\.|172\.(1[6-9]|2[0-9]|3[0-1])\.)')
    $risk = 'Normal'

    if ($isExternal -and $pPath -match $suspiciousDirRx) {
        $risk = 'Şüpheli'
        $findings.Add([ordered]@{
            Severity = 'Yüksek'
            Category = 'Şüpheli Ağ Bağlantısı'
            Target = $pName
            PathOrDetail = ""$($c.RemoteAddress):$($c.RemotePort) ($pPath)""
            Description = 'Geçici/genel klasördeki bir süreç dış IP adresine aktif bağlantı kuruyor — sızma riski!'
            ProcessId = $pidVal
        })
    } elseif ($c.State -eq 'Listen' -and $c.LocalPort -in @(4444, 5555, 6667, 1337, 31337)) {
        $risk = 'Şüpheli'
        $findings.Add([ordered]@{
            Severity = 'Kritik'
            Category = 'Arka Kapı Portu'
            Target = $pName
            PathOrDetail = ""$($c.LocalAddress):$($c.LocalPort)""
            Description = 'Yaygın uzaktan erişim/arka kapı portlarından biri dinlemede!'
            ProcessId = $pidVal
        })
    }

    if ($isExternal -or $risk -ne 'Normal') {
        $connsOut.Add([ordered]@{
            ProcessName = $pName
            ProcessId = $pidVal
            LocalEndpoint = ""$($c.LocalAddress):$($c.LocalPort)""
            RemoteEndpoint = ""$($c.RemoteAddress):$($c.RemotePort)""
            State = $c.State.ToString()
            ExecutablePath = $pPath
            RiskLevel = $risk
        })
    }
}

# 6. Windows Defender Telemetry
$defRt = $false
$sigAge = 0
$defThreats = 0
try {
    $mp = Get-MpComputerStatus
    if ($mp) {
        $defRt = [bool]$mp.RealTimeProtectionEnabled
        $sigAge = [int]$mp.AntivirusSignatureAge
        if (-not $defRt) {
            $findings.Add([ordered]@{
                Severity = 'Yüksek'
                Category = 'Defender Koruması'
                Target = 'Windows Defender'
                PathOrDetail = 'Gerçek Zamanlı Koruma Kapalı'
                Description = 'Windows Defender gerçek zamanlı çekirdek koruması devre dışı!'
                ProcessId = $null
            })
        } elseif ($sigAge -gt 7) {
            $findings.Add([ordered]@{
                Severity = 'Orta'
                Category = 'Defender İmzası'
                Target = 'Virüs Tanımları'
                PathOrDetail = ""$sigAge gündür güncellenmedi""
                Description = 'Windows Defender virüs imzaları eski; güncellemeniz önerilir.'
                ProcessId = $null
            })
        }
    }
    $threats = @(Get-MpThreatDetection | Where-Object { $_.InitialDetectionTime -gt (Get-Date).AddDays(-30) })
    $defThreats = $threats.Count
    foreach ($t in ($threats | Select-Object -First 5)) {
        $findings.Add([ordered]@{
            Severity = 'Orta'
            Category = 'Defender Geçmişi'
            Target = ""Tehdit ID $($t.ThreatID)""
            PathOrDetail = if ($t.Resources) { ($t.Resources -join ', ') } else { '-' }
            Description = ""Son 30 günde Defender tarafından yakalanan tehdit kaydı ($($t.InitialDetectionTime)).""
            ProcessId = $null
        })
    }
} catch {}

[ordered]@{
    Findings = @($findings)
    Connections = @($connsOut)
    CheckedProcesses = $procs.Count
    CheckedDrivers = $drivers.Count
    CheckedStartupItems = $startupChecked
    CheckedWmiSubscriptions = $wmiCount
    CheckedConnections = $tcp.Count
    DefenderRealTimeActive = $defRt
    DefenderSignatureAgeDays = $sigAge
    DefenderRecentThreats = $defThreats
} | ConvertTo-Json -Depth 4 -Compress
";

        var report = new SecurityScanReport { ScannedAt = DateTime.Now };
        var cmd = await SafeCommandRunner.RunPowerShellAsync(script, 60000, ct);

        if (!cmd.Success || string.IsNullOrWhiteSpace(cmd.StandardOutput))
        {
            audit.Log("Güvenlik Kalkanı", "Derin güvenlik taraması tamamlanamadı", "Uyarı", cmd.StandardError);
            return report;
        }

        try
        {
            using var doc = JsonDocument.Parse(cmd.StandardOutput.Trim());
            var root = doc.RootElement;

            report.CheckedProcesses = GetInt(root, "CheckedProcesses");
            report.CheckedDrivers = GetInt(root, "CheckedDrivers");
            report.CheckedStartupItems = GetInt(root, "CheckedStartupItems");
            report.CheckedWmiSubscriptions = GetInt(root, "CheckedWmiSubscriptions");
            report.CheckedConnections = GetInt(root, "CheckedConnections");
            report.DefenderRealTimeActive = root.TryGetProperty("DefenderRealTimeActive", out var rt) && rt.ValueKind == JsonValueKind.True;
            report.DefenderSignatureAgeDays = GetInt(root, "DefenderSignatureAgeDays");
            report.DefenderRecentThreats = GetInt(root, "DefenderRecentThreats");

            if (root.TryGetProperty("Findings", out var fArr) && fArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in fArr.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    report.Findings.Add(new SecurityFinding
                    {
                        Severity = GetStr(el, "Severity", "Orta"),
                        Category = GetStr(el, "Category"),
                        Target = GetStr(el, "Target"),
                        PathOrDetail = GetStr(el, "PathOrDetail"),
                        Description = GetStr(el, "Description"),
                        ProcessId = el.TryGetProperty("ProcessId", out var pid) && pid.TryGetInt32(out var p) ? p : null
                    });
                }
            }

            if (root.TryGetProperty("Connections", out var cArr) && cArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in cArr.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    report.Connections.Add(new ActiveNetworkConnection
                    {
                        ProcessName = GetStr(el, "ProcessName"),
                        ProcessId = GetInt(el, "ProcessId"),
                        LocalEndpoint = GetStr(el, "LocalEndpoint"),
                        RemoteEndpoint = GetStr(el, "RemoteEndpoint"),
                        State = GetStr(el, "State"),
                        ExecutablePath = GetStr(el, "ExecutablePath"),
                        RiskLevel = GetStr(el, "RiskLevel", "Normal")
                    });
                }
            }

            report.Findings = report.Findings
                .OrderBy(f => f.Severity == "Kritik" ? 0 : f.Severity == "Yüksek" ? 1 : f.Severity == "Orta" ? 2 : 3)
                .ToList();

            audit.Log("Güvenlik Kalkanı", report.RiskSummary,
                report.CriticalCount > 0 ? "Uyarı" : "Başarılı",
                $"Süreç: {report.CheckedProcesses}, Çekirdek Sürücü: {report.CheckedDrivers}, WMI: {report.CheckedWmiSubscriptions}, Ağ: {report.CheckedConnections}");
        }
        catch (Exception ex)
        {
            audit.Log("Güvenlik Kalkanı", "Güvenlik yanıtı ayrıştırılamadı", "Hata", ex.Message);
        }

        return report;
    }

    public async Task<(bool success, string message)> TriggerDefenderQuickScanAsync(CancellationToken ct = default)
    {
        audit.Log("Güvenlik Kalkanı", "Resmi Windows Defender Hızlı Tarama başlatılıyor", "Bilgi");
        var cmd = await SafeCommandRunner.RunPowerShellAsync(
            "Update-MpSignature -ErrorAction SilentlyContinue; Start-MpScan -ScanType QuickScan; Write-Output 'SCAN_OK'",
            180000,
            ct);

        if (cmd.Success && cmd.StandardOutput.Contains("SCAN_OK"))
        {
            audit.Log("Güvenlik Kalkanı", "Windows Defender Hızlı Tarama tamamlandı", "Başarılı");
            return (true, "Windows Defender imzaları güncellendi ve hızlı çekirdek taraması başarıyla tamamlandı.");
        }

        var err = string.IsNullOrWhiteSpace(cmd.StandardError) ? cmd.StandardOutput.Trim() : cmd.StandardError.Trim();
        audit.Log("Güvenlik Kalkanı", "Defender taraması başlatılamadı", "Uyarı", err);
        return (false, $"Windows Defender taraması başlatılamadı (Yönetici modu veya Defender servisinin aktif olması gerekebilir): {err}");
    }

    public bool TerminateProcessSafely(int pid, string processName)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.Kill(entireProcessTree: false);
            audit.Log("Güvenlik Kalkanı", $"Şüpheli süreç sonlandırıldı: {processName} (PID {pid})", "Başarılı");
            return true;
        }
        catch (Exception ex)
        {
            audit.Log("Güvenlik Kalkanı", $"Süreç sonlandırılamadı: {processName}", "Hata", ex.Message);
            return false;
        }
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

    private static int GetInt(JsonElement el, string prop)
    {
        if (el.TryGetProperty(prop, out var v) && v.TryGetInt32(out var i)) return i;
        return 0;
    }
}
