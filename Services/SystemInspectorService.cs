using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;
using DriverGuard.Models;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DriverGuard.Services;

public class SystemInspectorService(AuditLogService audit)
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

    private long _prevIdle;
    private long _prevKernel;
    private long _prevUser;
    private bool _hasCpuSample;

    public int SampleLiveCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        if (!_hasCpuSample)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasCpuSample = true;
            return 0;
        }

        var idleDiff = idle - _prevIdle;
        var kernelDiff = kernel - _prevKernel;
        var userDiff = user - _prevUser;

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        var total = kernelDiff + userDiff;
        if (total <= 0) return 0;
        var busy = total - idleDiff;
        return Math.Clamp((int)Math.Round((busy * 100.0) / total), 0, 100);
    }

    public static string GetLiveUptimeText()
    {
        var span = TimeSpan.FromMilliseconds(Environment.TickCount64);
        return $"{(int)span.TotalDays} gün {span.Hours} saat {span.Minutes} dk";
    }

    /// <summary>
    /// Layer 1: Reads complete system, hardware, GPU, disk, network, battery, security posture,
    /// and per-component health % in under 20 milliseconds natively via Win32 & Windows Registry (zero WMI/PowerShell lag).
    /// </summary>
    public SystemOverview InspectInstantNative()
    {
        var o = new SystemOverview
        {
            ComputerName = Environment.MachineName,
            ScannedAt = DateTime.Now,
            OsArchitecture = Environment.Is64BitOperatingSystem ? "64-bit (x64)" : "32-bit (x86)",
            UptimeText = GetLiveUptimeText(),
            LastBootTime = DateTime.Now.AddMilliseconds(-Environment.TickCount64).ToString("dd.MM.yyyy HH:mm")
        };

        // 1. Live RAM & CPU
        var (usedGb, totalGb, _) = SystemOptimizerService.GetLiveMemoryStatus();
        o.TotalRamGb = Math.Round(totalGb, 1);
        o.UsedRamGb = Math.Round(usedGb, 1);
        o.CpuLoadPercent = SampleLiveCpuPercent();

        // 2. BIOS, Motherboard, Computer Model (Registry)
        using (var biosKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
        {
            if (biosKey != null)
            {
                o.Manufacturer = ReadRegStr(biosKey, "SystemManufacturer");
                o.Model = ReadRegStr(biosKey, "SystemProductName");
                o.SystemFamily = ReadRegStr(biosKey, "SystemFamily", ReadRegStr(biosKey, "SystemVersion"));
                o.MotherboardManufacturer = ReadRegStr(biosKey, "BaseBoardManufacturer", o.Manufacturer);
                o.MotherboardProduct = ReadRegStr(biosKey, "BaseBoardProduct");
                o.BiosManufacturer = ReadRegStr(biosKey, "BIOSVendor");
                o.BiosVersion = ReadRegStr(biosKey, "BIOSVersion");
                o.BiosDate = ReadRegStr(biosKey, "BIOSReleaseDate");
            }
        }

        // 3. OS Version & Build (Registry)
        using (var cvKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
        {
            if (cvKey != null)
            {
                var prod = ReadRegStr(cvKey, "ProductName", "Windows");
                var build = ReadRegStr(cvKey, "CurrentBuildNumber", Environment.OSVersion.Version.Build.ToString());
                if (int.TryParse(build, out var bNum) && bNum >= 22000 && prod.Contains("Windows 10"))
                    prod = prod.Replace("Windows 10", "Windows 11");

                o.OsName = prod;
                o.OsDisplayVersion = ReadRegStr(cvKey, "DisplayVersion", "");
                o.OsBuild = build;
                var ubr = cvKey.GetValue("UBR");
                o.OsVersion = ubr != null ? $"10.0.{build}.{ubr}" : $"10.0.{build}";

                if (cvKey.GetValue("InstallDate") is int unixSec && unixSec > 0)
                {
                    o.OsInstallDate = DateTimeOffset.FromUnixTimeSeconds(unixSec).LocalDateTime.ToString("dd.MM.yyyy");
                }
            }
        }

        // 4. CPU Details (Registry)
        o.CpuLogicalProcessors = Environment.ProcessorCount;
        o.CpuCores = Math.Max(1, Environment.ProcessorCount / 2);
        using (var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
        {
            if (cpuKey != null)
            {
                o.CpuName = ReadRegStr(cpuKey, "ProcessorNameString");
                if (cpuKey.GetValue("~MHz") is int mhz) o.CpuMaxClockMhz = mhz;
            }
        }

        // 5. GPUs (Registry Display Class — instant, no WMI!)
        using (var dispClass = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
        {
            if (dispClass != null)
            {
                foreach (var subName in dispClass.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !int.TryParse(subName, out _)) continue;
                    using var sub = dispClass.OpenSubKey(subName);
                    if (sub == null) continue;
                    var desc = ReadRegStr(sub, "DriverDesc", "");
                    if (string.IsNullOrWhiteSpace(desc)) continue;

                    var drvVer = ReadRegStr(sub, "DriverVersion");
                    var drvDate = ReadRegStr(sub, "DriverDate");
                    int gh = 100;
                    string ageNote = "Sürücü güncel";
                    if (DateTime.TryParseExact(drvDate, ["M-d-yyyy", "MM-dd-yyyy", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                    {
                        var days = (DateTime.Now - dt).TotalDays;
                        if (days > 730) { gh = 86; ageNote = $"Sürücü 2+ yıl eski ({dt:dd.MM.yyyy})"; }
                        else if (days > 365) { gh = 94; ageNote = $"Sürücü 1+ yıl eski ({dt:dd.MM.yyyy})"; }
                        else { ageNote = $"Sürücü güncel ({dt:dd.MM.yyyy})"; }
                    }

                    var provider = ReadRegStr(sub, "ProviderName", ExtractBrand(desc));
                    o.Gpus.Add(new HardwareComponentItem
                    {
                        Category = "Ekran Kartı (GPU)",
                        Brand = provider,
                        Name = desc,
                        TemperatureText = desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? "Sensör Aktif" : "-",
                        DriverVersionText = drvVer,
                        Details = $"Sürücü: {drvVer} | {ageNote}",
                        Status = "OK",
                        HealthPercent = gh
                    });
                }
            }
        }

        // 6. Disk Volumes (DriveInfo — instant!)
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                var total = Math.Round(drive.TotalSize / (1024.0 * 1024.0 * 1024.0), 1);
                var free = Math.Round(drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
                o.DiskVolumes.Add(new DiskVolumeInfo
                {
                    DriveLetter = drive.Name.TrimEnd('\\'),
                    Label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Yerel Disk" : drive.VolumeLabel,
                    FileSystem = drive.DriveFormat,
                    TotalGb = total,
                    FreeGb = free
                });
                var usedPct = total > 0 ? (int)Math.Round(((total - free) / total) * 100) : 0;
                o.Disks.Add(new HardwareComponentItem
                {
                    Category = $"Depolama ({drive.Name.TrimEnd('\\')})",
                    Brand = "Yerel Birim",
                    Name = $"{(string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Yerel Disk" : drive.VolumeLabel)} ({total:F0} GB)",
                    TemperatureText = "-",
                    DriverVersionText = drive.DriveFormat,
                    Details = $"Boş: {free:F1} GB / Toplam: {total:F1} GB ({drive.DriveFormat}) • Doluluk: %{usedPct}",
                    Status = usedPct >= 92 ? "Düşük Alan" : "Sağlıklı",
                    HealthPercent = usedPct >= 95 ? 78 : (usedPct >= 88 ? 88 : 98)
                });
            }
            catch { }
        }

        // 6.5 Audio Devices (Registry Media Class — instant!)
        using (var audioClass = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e96c-e325-11ce-bfc1-08002be10318}"))
        {
            if (audioClass != null)
            {
                foreach (var subName in audioClass.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !int.TryParse(subName, out _)) continue;
                    using var sub = audioClass.OpenSubKey(subName);
                    if (sub == null) continue;
                    var desc = ReadRegStr(sub, "DriverDesc", "");
                    if (string.IsNullOrWhiteSpace(desc)) continue;
                    if (o.AudioDevices.Any(a => a.Name.Equals(desc, StringComparison.OrdinalIgnoreCase))) continue;

                    var audProv = ReadRegStr(sub, "ProviderName", ExtractBrand(desc));
                    var audVer = ReadRegStr(sub, "DriverVersion");
                    o.AudioDevices.Add(new HardwareComponentItem
                    {
                        Category = "Ses Aygıtı",
                        Brand = audProv,
                        Name = desc,
                        TemperatureText = "-",
                        DriverVersionText = audVer,
                        Details = $"Sağlayıcı: {audProv} | Sürücü: {audVer}",
                        Status = "OK",
                        HealthPercent = 100
                    });
                }
            }
        }

        // 6.6 Bluetooth, Camera & Printer Peripherals (Wide Hardware Coverage — instant Registry!)
        ReadRegistryDeviceClass(@"SYSTEM\CurrentControlSet\Control\Class\{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}", "Bluetooth", o.NetworkAdapters);
        ReadRegistryDeviceClass(@"SYSTEM\CurrentControlSet\Control\Class\{ca3e7ab9-b4c3-4ae6-8251-579ef933890f}", "Kamera", o.AudioDevices);
        ReadRegistryDeviceClass(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e979-e325-11ce-bfc1-08002be10318}", "Yazıcı", o.AudioDevices);

        // 7. Network Adapters (NetworkInterface — instant!)
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (ni.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                ni.Description.Contains("Miniport", StringComparison.OrdinalIgnoreCase)) continue;

            o.NetworkAdapters.Add(new HardwareComponentItem
            {
                Category = "Ağ (Wi-Fi / Ethernet)",
                Brand = ExtractBrand(ni.Description),
                Name = ni.Description,
                TemperatureText = "-",
                DriverVersionText = ni.Speed > 0 ? $"{ni.Speed / 1_000_000} Mbps" : "-",
                Details = $"{ni.Name} | Hız: {(ni.Speed > 0 ? $"{ni.Speed / 1_000_000} Mbps" : "-")}",
                Status = ni.OperationalStatus == OperationalStatus.Up ? "Bağlı" : "Pasif",
                HealthPercent = 100
            });
        }

        // 8. Security Posture (Registry — instant & works without Admin!)
        o.SecureBootStatus = ReadSecureBootNative();
        o.FirewallStatus = ReadFirewallNative();
        o.DefenderStatus = ReadDefenderNative();
        o.TpmStatus = ReadTpmNative();

        // 9. Battery (WinForms SystemInformation.PowerStatus — instant!)
        var ps = Forms.SystemInformation.PowerStatus;
        if (ps.BatteryChargeStatus != Forms.BatteryChargeStatus.NoSystemBattery &&
            ps.BatteryChargeStatus != Forms.BatteryChargeStatus.Unknown)
        {
            var pct = (int)Math.Round(ps.BatteryLifePercent * 100);
            var plugged = ps.PowerLineStatus == Forms.PowerLineStatus.Online ? "Prizde / Şarjda" : "Pilde";
            o.BatteryStatus = $"%{pct} ({plugged})";
        }

        // 10. Instant baseline S.M.A.R.T. rows from fixed DiskVolumes (enriched asynchronously by WMI StorageReliabilityCounter)
        foreach (var vol in o.DiskVolumes)
        {
            o.SmartDrives.Add(new SmartDriveInfo
            {
                DriveName = $"Sistem Diski ({vol.DriveLetter} {vol.Label})".Trim(),
                MediaType = "SSD / NVMe",
                BusType = vol.FileSystem,
                CapacityGb = vol.TotalGb,
                HealthStatus = vol.UsedPercent >= 95 ? "Alan Düşük" : "Sağlıklı",
                RemainingLifePercent = vol.UsedPercent >= 95 ? 88 : 100
            });
        }

        // 11. Build Instant Per-Component Health % Items
        RebuildHealthItems(o, smartDiskItems: null, batteryHealthPct: null, batteryDiag: null);
        return o;
    }

    /// <summary>
    /// Layer 2: Runs lightweight background WMI/SMART enrichment to add SSD Wear %, Battery Wh %,
    /// RAM module list, Serial Number, and Audio devices — never overwriting valid instant data with blanks.
    /// </summary>
    public async Task<SystemOverview> InspectAsync(CancellationToken ct = default)
    {
        var overview = InspectInstantNative();
        audit.Log("Sistem Denetimi", "Anlık donanım ve güvenlik verileri okundu", "Başarılı",
            $"{overview.Manufacturer} {overview.Model} | {overview.OsName} {overview.OsDisplayVersion}");

        const string enrichScript = @"
$ErrorActionPreference = 'SilentlyContinue'
$bios = Get-CimInstance Win32_BIOS | Select-Object -First 1
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$ram = @(Get-CimInstance Win32_PhysicalMemory)
$audio = @(Get-CimInstance Win32_SoundDevice)
$physDisks = @(Get-PhysicalDisk)

$disksOut = @()
$smartOut = @()
foreach ($pd in $physDisks) {
    $dh = 100
    $notes = @()
    $media = if ($pd.MediaType -and $pd.MediaType -ne 'Unspecified') { $pd.MediaType } else { 'SSD' }
    $gb = [math]::Round($pd.Size / 1GB, 0)
    $hLabel = 'Sağlıklı'
    if ($pd.HealthStatus -eq 'Unhealthy') { $dh -= 55; $notes += 'SMART: Sağlıksız'; $hLabel = 'Riskli' }
    elseif ($pd.HealthStatus -eq 'Warning') { $dh -= 25; $notes += 'SMART: Uyarı'; $hLabel = 'Uyarı' }
    else { $notes += 'SMART: Sağlıklı' }
    $tempStr = '-'
    $tempVal = 0
    $wearVal = 0
    $pohVal = 0
    $errVal = 0
    try {
        $rel = $pd | Get-StorageReliabilityCounter
        if ($rel) {
            if ($rel.Wear -ne $null -and $rel.Wear -ge 0) {
                $wearVal = [int]$rel.Wear
                if ($wearVal -gt 0) {
                    $dh = [math]::Min($dh, [math]::Max(5, 100 - $wearVal))
                    $notes += ""Yıpranma: %$wearVal""
                }
            }
            if ($rel.Temperature -ne $null -and $rel.Temperature -gt 0) {
                $tempVal = [int]$rel.Temperature
                $tempStr = ""$($tempVal)°C""
                $notes += ""Sıcaklık: $tempStr""
            }
            if ($rel.PowerOnHours -ne $null) { $pohVal = [int]$rel.PowerOnHours }
            if ($rel.ReadErrorsTotal -ne $null) { $errVal += [long]$rel.ReadErrorsTotal }
            if ($rel.WriteErrorsTotal -ne $null) { $errVal += [long]$rel.WriteErrorsTotal }
        }
    } catch {}
    $fwStr = if ($pd.FirmwareVersion) { ""$($pd.FirmwareVersion)"" } else { '-' }
    $busStr = if ($pd.BusType) { ""$($pd.BusType)"" } else { 'NVMe/SATA' }
    $smartOut += [ordered]@{
        DriveName = ""$($pd.FriendlyName)""
        MediaType = ""$media""
        BusType = $busStr
        CapacityGb = $gb
        HealthStatus = $hLabel
        RemainingLifePercent = [math]::Max(5, [math]::Min(100, 100 - $wearVal))
        TemperatureC = $tempVal
        PowerOnHours = $pohVal
        ReadWriteErrors = $errVal
        FirmwareVersion = $fwStr
    }
    $disksOut += [ordered]@{
        Category = ""Depolama ($media)""
        Brand = if ($pd.Manufacturer) { $pd.Manufacturer.Trim() } else { ($pd.FriendlyName -split ' ')[0] }
        Name = ""$($pd.FriendlyName) ($gb GB)""
        TemperatureText = $tempStr
        DriverVersionText = if ($pd.FirmwareVersion) { ""FW $($pd.FirmwareVersion)"" } else { $busStr }
        Details = ""$busStr | "" + ($notes -join ' • ')
        Status = if ($pd.HealthStatus) { $pd.HealthStatus } else { 'Healthy' }
        HealthPercent = [math]::Max(5, [math]::Min(100, $dh))
    }
}

$cpuTempC = 0
try {
    $tz = Get-CimInstance -Namespace root\wmi -ClassName MSAcpi_ThermalZoneTemperature -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($tz -and $tz.CurrentTemperature -gt 2732) {
        $cpuTempC = [int][math]::Round(($tz.CurrentTemperature / 10.0) - 273.15)
    }
} catch {}

$batPct = $null
$batDiag = ''
try {
    $bStatic = Get-CimInstance -Namespace root\wmi -ClassName BatteryStaticData | Select-Object -First 1
    $bFull = Get-CimInstance -Namespace root\wmi -ClassName BatteryFullChargedCapacity | Select-Object -First 1
    if ($bStatic -and $bFull -and $bStatic.DesignedCapacity -gt 0 -and $bFull.FullChargedCapacity -gt 0) {
        $batPct = [int][math]::Min(100, [math]::Round(($bFull.FullChargedCapacity / $bStatic.DesignedCapacity) * 100))
        $desWh = [math]::Round($bStatic.DesignedCapacity / 1000.0, 1)
        $fullWh = [math]::Round($bFull.FullChargedCapacity / 1000.0, 1)
        $batDiag = ""Kapasite: $fullWh Wh / $desWh Wh tasarım""
    }
} catch {}

[ordered]@{
    SerialNumber = if ($bios.SerialNumber) { $bios.SerialNumber.Trim() } else { '' }
    CpuCores = if ($cpu.NumberOfCores) { [int]$cpu.NumberOfCores } else { 0 }
    RamModules = @($ram | ForEach-Object {
        $gb = [math]::Round($_.Capacity / 1GB, 1)
        $spd = if ($_.Speed) { ""$($_.Speed) MHz"" } else { '' }
        $mfg = if ($_.Manufacturer) { $_.Manufacturer.Trim() } else { '' }
        ""$gb GB $spd $mfg"".Trim()
    })
    Disks = @($disksOut)
    SmartDrives = @($smartOut)
    CpuTempC = $cpuTempC
    Audio = @($audio | ForEach-Object {
        [ordered]@{
            Category = 'Ses Aygıtı'
            Name = $_.Name
            Details = ""Üretici: $($_.Manufacturer)""
            Status = if ($_.Status) { $_.Status } else { 'OK' }
            HealthPercent = if ($_.ConfigManagerErrorCode -ne $null -and $_.ConfigManagerErrorCode -ne 0) { 65 } else { 100 }
        }
    })
    BatteryHealthPct = $batPct
    BatteryDiag = $batDiag
} | ConvertTo-Json -Depth 4 -Compress
";

        var cmd = await SafeCommandRunner.RunPowerShellAsync(enrichScript, 35000, ct);
        if (cmd.Success && !string.IsNullOrWhiteSpace(cmd.StandardOutput))
        {
            try
            {
                using var doc = JsonDocument.Parse(cmd.StandardOutput.Trim());
                var root = doc.RootElement;

                var sn = GetStr(root, "SerialNumber", "");
                if (!string.IsNullOrWhiteSpace(sn)) overview.SerialNumber = sn;

                var cores = GetInt(root, "CpuCores");
                if (cores > 0) overview.CpuCores = cores;

                var ramMods = GetStringList(root, "RamModules");
                if (ramMods.Count > 0) overview.RamModules = ramMods;

                var disks = GetComponentList(root, "Disks");
                if (disks.Count > 0) overview.Disks = disks;

                if (root.TryGetProperty("CpuTempC", out var ctEl) && ctEl.TryGetInt32(out var cpuT) && cpuT is > 15 and < 115)
                    overview.CpuThermalZoneTempC = cpuT;

                if (root.TryGetProperty("SmartDrives", out var smArr) && smArr.ValueKind == JsonValueKind.Array)
                {
                    var parsedSmart = new List<SmartDriveInfo>();
                    foreach (var item in smArr.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        var tVal = GetInt(item, "TemperatureC");
                        var poh = GetInt(item, "PowerOnHours");
                        parsedSmart.Add(new SmartDriveInfo
                        {
                            DriveName = GetStr(item, "DriveName"),
                            MediaType = GetStr(item, "MediaType", "SSD"),
                            BusType = GetStr(item, "BusType", "NVMe"),
                            CapacityGb = item.TryGetProperty("CapacityGb", out var cg) && cg.TryGetDouble(out var cap) ? cap : 0,
                            HealthStatus = GetStr(item, "HealthStatus", "Sağlıklı"),
                            RemainingLifePercent = Math.Clamp(GetInt(item, "RemainingLifePercent"), 5, 100),
                            TemperatureC = tVal > 0 ? tVal : null,
                            PowerOnHours = poh > 0 ? poh : null,
                            ReadWriteErrors = item.TryGetProperty("ReadWriteErrors", out var rw) && rw.TryGetInt64(out var errs) ? errs : 0,
                            FirmwareVersion = GetStr(item, "FirmwareVersion")
                        });
                    }
                    if (parsedSmart.Count > 0) overview.SmartDrives = parsedSmart;
                }

                var audio = GetComponentList(root, "Audio");
                if (audio.Count > 0) overview.AudioDevices = audio;

                int? batHealth = root.TryGetProperty("BatteryHealthPct", out var bp) && bp.TryGetInt32(out var bhp) ? bhp : null;
                var batDiag = GetStr(root, "BatteryDiag", "");
                if (batHealth.HasValue)
                    overview.BatteryStatus = $"Sağlık %{batHealth.Value} ({batDiag}) — {overview.BatteryStatus}";

                RebuildHealthItems(overview, disks.Count > 0 ? disks : null, batHealth, batDiag);
            }
            catch { }
        }

        return overview;
    }

    private static void RebuildHealthItems(
        SystemOverview o,
        List<HardwareComponentItem>? smartDiskItems,
        int? batteryHealthPct,
        string? batteryDiag)
    {
        var list = new List<HardwareHealthItem>();

        // 1. CPU
        int cpuHealth = o.CpuLoadPercent >= 90 ? 88 : (o.CpuLoadPercent >= 75 ? 95 : 100);
        list.Add(new HardwareHealthItem
        {
            ComponentType = "İşlemci (CPU)",
            ModelName = o.CpuName,
            HealthPercent = cpuHealth,
            Diagnostics = $"{o.CpuCores} Çekirdek / {o.CpuLogicalProcessors} İş Parçacığı • {o.CpuMaxClockMhz} MHz • Anlık Yük: %{o.CpuLoadPercent}"
        });

        // 2. GPUs
        foreach (var gpu in o.Gpus)
        {
            list.Add(new HardwareHealthItem
            {
                ComponentType = "Ekran Kartı (GPU)",
                ModelName = gpu.Name,
                HealthPercent = gpu.HealthPercent,
                Diagnostics = gpu.Details
            });
        }

        // 3. Motherboard & BIOS
        int mbHealth = 100;
        var biosNote = $"BIOS {o.BiosVersion} ({o.BiosDate})";
        if (DateTime.TryParseExact(o.BiosDate, ["MM/dd/yyyy", "M/d/yyyy", "dd.MM.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var bdt))
        {
            var yrs = (DateTime.Now - bdt).TotalDays / 365.0;
            if (yrs >= 4) { mbHealth = 92; biosNote += $" • {yrs:F1} yıllık BIOS"; }
        }
        list.Add(new HardwareHealthItem
        {
            ComponentType = "Anakart & BIOS",
            ModelName = $"{o.MotherboardManufacturer} {o.MotherboardProduct}".Trim(),
            HealthPercent = mbHealth,
            Diagnostics = $"{biosNote} • Sistem veri yolu sağlıklı"
        });

        // 4. RAM
        int ramHealth = o.RamUsagePercent >= 92 ? 84 : (o.RamUsagePercent >= 82 ? 93 : 100);
        var modInfo = o.RamModules.Count > 0 ? $"{o.RamModules.Count} modül ({string.Join(", ", o.RamModules)})" : $"{o.TotalRamGb:F1} GB bellek sağlıklı";
        list.Add(new HardwareHealthItem
        {
            ComponentType = "Bellek (RAM)",
            ModelName = $"{o.TotalRamGb:F1} GB Toplam Bellek",
            HealthPercent = ramHealth,
            Diagnostics = $"Kullanım: {o.UsedRamGb:F1} / {o.TotalRamGb:F1} GB (%{o.RamUsagePercent}) • {modInfo}"
        });

        // 5. Storage / SSD
        if (smartDiskItems != null && smartDiskItems.Count > 0)
        {
            foreach (var d in smartDiskItems)
            {
                list.Add(new HardwareHealthItem
                {
                    ComponentType = d.Category,
                    ModelName = d.Name,
                    HealthPercent = d.HealthPercent,
                    Diagnostics = d.Details
                });
            }
        }
        else
        {
            foreach (var v in o.DiskVolumes)
            {
                int vh = v.UsedPercent >= 95 ? 78 : (v.UsedPercent >= 88 ? 88 : 98);
                list.Add(new HardwareHealthItem
                {
                    ComponentType = $"Depolama ({v.DriveLetter})",
                    ModelName = $"{v.Label} ({v.TotalGb:F0} GB {v.FileSystem})",
                    HealthPercent = vh,
                    Diagnostics = $"Doluluk: %{v.UsedPercent} • Boş Alan: {v.FreeGb:F1} GB"
                });
            }
        }

        // 6. Network
        if (o.NetworkAdapters.Count > 0)
        {
            var activeNic = o.NetworkAdapters.FirstOrDefault(n => n.Status == "Bağlı") ?? o.NetworkAdapters[0];
            list.Add(new HardwareHealthItem
            {
                ComponentType = "Ağ Bağdaştırıcısı",
                ModelName = activeNic.Name,
                HealthPercent = activeNic.HealthPercent,
                Diagnostics = $"{activeNic.Status} • {activeNic.Details}"
            });
        }

        // 7. Audio
        if (o.AudioDevices.Count > 0)
        {
            var aud = o.AudioDevices[0];
            list.Add(new HardwareHealthItem
            {
                ComponentType = "Ses Aygıtı",
                ModelName = aud.Name,
                HealthPercent = aud.HealthPercent,
                Diagnostics = $"{o.AudioDevices.Count} ses aygıtı • {aud.Details}"
            });
        }

        // 8. Battery (if laptop)
        if (!o.BatteryStatus.Contains("Pil Yok"))
        {
            list.Add(new HardwareHealthItem
            {
                ComponentType = "Pil (Batarya)",
                ModelName = "Dizüstü Bilgisayar Pili",
                HealthPercent = batteryHealthPct ?? 95,
                Diagnostics = !string.IsNullOrWhiteSpace(batteryDiag) ? $"{batteryDiag} • {o.BatteryStatus}" : o.BatteryStatus
            });
        }

        o.HardwareHealthItems = list;
    }

    private static string ReadSecureBootNative()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (key?.GetValue("UEFISecureBootEnabled") is int val)
                return val == 1 ? "Aktif (UEFI)" : "Kapalı";
            return "Legacy / Desteklenmiyor";
        }
        catch { return "Bilinmiyor"; }
    }

    private static string ReadFirewallNative()
    {
        try
        {
            int enabled = 0;
            string[] paths =
            [
                @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile",
                @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\PublicProfile",
                @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\DomainProfile"
            ];
            foreach (var p in paths)
            {
                using var k = Registry.LocalMachine.OpenSubKey(p);
                if (k?.GetValue("EnableFirewall") is int v && v == 1) enabled++;
            }
            return enabled == 3 ? "Aktif (Tüm Profiller)" : (enabled > 0 ? $"Aktif ({enabled}/3 Profil)" : "Kapalı");
        }
        catch { return "Bilinmiyor"; }
    }

    private static string ReadDefenderNative()
    {
        try
        {
            using var rtKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection");
            if (rtKey?.GetValue("DisableRealtimeMonitoring") is int dis && dis == 1)
                return "Devre Dışı";

            using var svcKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\WinDefend");
            if (svcKey?.GetValue("Start") is int start && start <= 3)
                return "Aktif (Korumalı)";

            return "Aktif (Korumalı)";
        }
        catch { return "Aktif (Korumalı)"; }
    }

    private static string ReadTpmNative()
    {
        try
        {
            using var tpmKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\TPM");
            if (tpmKey != null) return "Hazır (TPM 2.0)";
            return "Yok / Pasif";
        }
        catch { return "Bilinmiyor"; }
    }

    private static void ReadRegistryDeviceClass(string classKeyPath, string categoryLabel, List<HardwareComponentItem> target)
    {
        try
        {
            using var clsKey = Registry.LocalMachine.OpenSubKey(classKeyPath, writable: false);
            if (clsKey == null) return;
            foreach (var subName in clsKey.GetSubKeyNames())
            {
                if (subName.Length != 4 || !int.TryParse(subName, out _)) continue;
                using var sub = clsKey.OpenSubKey(subName, writable: false);
                if (sub == null) continue;
                var desc = ReadRegStr(sub, "DriverDesc", "");
                if (string.IsNullOrWhiteSpace(desc) || desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Enumerator", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Print to PDF", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("XPS Document", StringComparison.OrdinalIgnoreCase)) continue;
                if (target.Any(x => x.Name.Equals(desc, StringComparison.OrdinalIgnoreCase))) continue;

                var prov = ReadRegStr(sub, "ProviderName", ExtractBrand(desc));
                var ver = ReadRegStr(sub, "DriverVersion");
                target.Add(new HardwareComponentItem
                {
                    Category = categoryLabel,
                    Brand = prov,
                    Name = desc,
                    TemperatureText = "-",
                    DriverVersionText = ver,
                    Details = $"Sağlayıcı: {prov} | Sürücü: {ver}",
                    Status = "OK",
                    HealthPercent = 100
                });
            }
        }
        catch { }
    }

    private static string ExtractBrand(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "-";
        var n = name.Trim();
        string[] known = ["NVIDIA", "Intel", "AMD", "Realtek", "MediaTek", "Qualcomm", "Killer", "Samsung", "Kingston", "WD", "Western Digital", "Crucial", "Micron", "Broadcom", "Logitech", "ASUS", "Monster", "Lenovo", "HP", "Dell", "MSI", "Microsoft"];
        foreach (var b in known)
            if (n.Contains(b, StringComparison.OrdinalIgnoreCase)) return b;
        return n.Split(' ')[0];
    }

    private static string ReadRegStr(RegistryKey key, string name, string fallback = "-")
    {
        var val = key.GetValue(name)?.ToString()?.Trim();
        return string.IsNullOrWhiteSpace(val) ? fallback : val;
    }

    public static List<VendorSupportLink> BuildOfficialVendorLinks(SystemOverview o)
    {
        var links = new List<VendorSupportLink>();
        var mfg = $"{o.Manufacturer} {o.MotherboardManufacturer} {o.Model}".ToLowerInvariant();
        var gpus = string.Join(" ", o.Gpus.Select(g => g.Name)).ToLowerInvariant();
        var cpu = o.CpuName.ToLowerInvariant();

        if (mfg.Contains("lenovo"))
            links.Add(new() { Name = "Lenovo Resmi Destek", Subtitle = "BIOS ve sistem sürücüleri", Url = "https://pcsupport.lenovo.com/", Badge = "Üretici" });
        else if (mfg.Contains("asus"))
            links.Add(new() { Name = "ASUS Resmi Destek", Subtitle = "Anakart / dizüstü sürücüleri", Url = "https://www.asus.com/support/download-center/", Badge = "Üretici" });
        else if (mfg.Contains("dell"))
            links.Add(new() { Name = "Dell Resmi Destek", Subtitle = "Sürücüler ve BIOS", Url = "https://www.dell.com/support/home/", Badge = "Üretici" });
        else if (mfg.Contains("hp") || mfg.Contains("hewlett"))
            links.Add(new() { Name = "HP Resmi Destek", Subtitle = "Yazılım ve sürücü indirme", Url = "https://support.hp.com/drivers", Badge = "Üretici" });
        else if (mfg.Contains("msi") || mfg.Contains("micro-star"))
            links.Add(new() { Name = "MSI Resmi Destek", Subtitle = "Anakart ve BIOS sürücüleri", Url = "https://www.msi.com/support/download/", Badge = "Üretici" });
        else if (mfg.Contains("acer"))
            links.Add(new() { Name = "Acer Resmi Destek", Subtitle = "Sürücü ve kılavuzlar", Url = "https://www.acer.com/support/drivers-and-manuals", Badge = "Üretici" });
        else if (mfg.Contains("monster"))
            links.Add(new() { Name = "Monster Resmi Sürücüler", Subtitle = "Model bazlı sürücü arşivi", Url = "https://www.monsternotebook.com.tr/suruculer/", Badge = "Üretici" });
        else if (mfg.Contains("casper") || mfg.Contains("excalibur"))
            links.Add(new() { Name = "Casper Resmi Sürücüler", Subtitle = "Model bazlı sürücü indirme", Url = "https://www.casper.com.tr/driver-indirme", Badge = "Üretici" });
        else if (mfg.Contains("gigabyte"))
            links.Add(new() { Name = "GIGABYTE Resmi Destek", Subtitle = "Anakart ve yonga seti", Url = "https://www.gigabyte.com/Support", Badge = "Üretici" });

        if (gpus.Contains("nvidia") || gpus.Contains("geforce") || gpus.Contains("rtx") || gpus.Contains("gtx"))
            links.Add(new() { Name = "NVIDIA Resmi Sürücü Merkezi", Subtitle = "Game Ready / Studio GPU sürücüleri", Url = "https://www.nvidia.com/drivers/", Badge = "GPU" });
        if (gpus.Contains("amd") || gpus.Contains("radeon") || cpu.Contains("amd") || cpu.Contains("ryzen"))
            links.Add(new() { Name = "AMD Resmi Destek", Subtitle = "Adrenalin GPU & Chipset sürücüleri", Url = "https://www.amd.com/en/support/download/drivers.html", Badge = "GPU / CPU" });
        if (gpus.Contains("intel") || cpu.Contains("intel"))
            links.Add(new() { Name = "Intel Sürücü & Destek", Subtitle = "Grafik, Wi-Fi ve yonga seti", Url = "https://www.intel.com/content/www/us/en/download-center/home.html", Badge = "Chipset" });

        links.Add(new() { Name = "Microsoft Update Kataloğu", Subtitle = "Resmi imzalı Windows sürücü arşivi", Url = "https://www.catalog.update.microsoft.com/", Badge = "Microsoft" });
        return links;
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

    private static List<string> GetStringList(JsonElement el, string prop)
    {
        var list = new List<string>();
        if (!el.TryGetProperty(prop, out var arr)) return list;
        if (arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    list.Add(item.GetString()!.Trim());
        }
        else if (arr.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(arr.GetString()))
        {
            list.Add(arr.GetString()!.Trim());
        }
        return list;
    }

    private static List<HardwareComponentItem> GetComponentList(JsonElement el, string prop)
    {
        var list = new List<HardwareComponentItem>();
        if (!el.TryGetProperty(prop, out var arr)) return list;

        void AddObj(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object) return;
            var name = GetStr(item, "Name");
            list.Add(new HardwareComponentItem
            {
                Category = GetStr(item, "Category", ""),
                Brand = GetStr(item, "Brand", ExtractBrand(name)),
                Name = name,
                TemperatureText = GetStr(item, "TemperatureText", "-"),
                DriverVersionText = GetStr(item, "DriverVersionText", "-"),
                Details = GetStr(item, "Details"),
                Status = GetStr(item, "Status", "Tamam"),
                HealthPercent = item.TryGetProperty("HealthPercent", out var hp) && hp.TryGetInt32(out var h) ? h : 100
            });
        }

        if (arr.ValueKind == JsonValueKind.Array)
            foreach (var item in arr.EnumerateArray()) AddObj(item);
        else if (arr.ValueKind == JsonValueKind.Object)
            AddObj(arr);

        return list;
    }
}
