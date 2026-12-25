using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DriverGuard.Models;

public class SystemOverview
{
    public string ComputerName { get; set; } = "-";
    public string Manufacturer { get; set; } = "-";
    public string Model { get; set; } = "-";
    public string SystemFamily { get; set; } = "-";
    public string SerialNumber { get; set; } = "-";

    public string OsName { get; set; } = "-";
    public string OsDisplayVersion { get; set; } = "-";
    public string OsVersion { get; set; } = "-";
    public string OsBuild { get; set; } = "-";
    public string OsArchitecture { get; set; } = "-";
    public string OsInstallDate { get; set; } = "-";
    public string LastBootTime { get; set; } = "-";
    public string UptimeText { get; set; } = "-";

    public string MotherboardManufacturer { get; set; } = "-";
    public string MotherboardProduct { get; set; } = "-";
    public string BiosManufacturer { get; set; } = "-";
    public string BiosVersion { get; set; } = "-";
    public string BiosDate { get; set; } = "-";

    public string CpuName { get; set; } = "-";
    public int CpuCores { get; set; }
    public int CpuLogicalProcessors { get; set; }
    public int CpuMaxClockMhz { get; set; }
    public int CpuLoadPercent { get; set; }

    public double TotalRamGb { get; set; }
    public double UsedRamGb { get; set; }
    public int RamUsagePercent => TotalRamGb > 0 ? (int)Math.Round((UsedRamGb / TotalRamGb) * 100) : 0;
    public List<string> RamModules { get; set; } = [];

    // Security Posture (Read-only)
    public string SecureBootStatus { get; set; } = "Bilinmiyor";
    public string TpmStatus { get; set; } = "Bilinmiyor";
    public string DefenderStatus { get; set; } = "Bilinmiyor";
    public string FirewallStatus { get; set; } = "Bilinmiyor";

    public List<HardwareComponentItem> Gpus { get; set; } = [];
    public List<DiskVolumeInfo> DiskVolumes { get; set; } = [];
    public List<HardwareComponentItem> Disks { get; set; } = [];
    public List<HardwareComponentItem> NetworkAdapters { get; set; } = [];
    public List<HardwareComponentItem> AudioDevices { get; set; } = [];
    public List<HardwareHealthItem> HardwareHealthItems { get; set; } = [];
    public List<SmartDriveInfo> SmartDrives { get; set; } = [];
    public int? CpuThermalZoneTempC { get; set; }
    public string BatteryStatus { get; set; } = "Masaüstü / Pil Yok";

    public DateTime ScannedAt { get; set; } = DateTime.Now;
}

public class HardwareHealthItem
{
    public string ComponentType { get; set; } = "";
    public string ModelName { get; set; } = "-";
    public int HealthPercent { get; set; } = 100;
    public string HealthLabel => HealthPercent >= 90 ? "Mükemmel" : (HealthPercent >= 70 ? "İyi / Dikkat" : "Riskli");
    public string HealthPercentText => $"%{HealthPercent}";
    public string BadgeText => $"{HealthLabel} %{HealthPercent}";
    public string BarColor => HealthPercent >= 90 ? "#10B981" : (HealthPercent >= 70 ? "#D97706" : "#DC2626");
    public string Diagnostics { get; set; } = "";
    public string IconGlyph => ComponentType switch
    {
        var s when s.Contains("İşlemci", StringComparison.OrdinalIgnoreCase) || s.Contains("CPU", StringComparison.OrdinalIgnoreCase) => "\uE950",
        var s when s.Contains("Ekran", StringComparison.OrdinalIgnoreCase) || s.Contains("GPU", StringComparison.OrdinalIgnoreCase) => "\uE7F4",
        var s when s.Contains("Anakart", StringComparison.OrdinalIgnoreCase) || s.Contains("BIOS", StringComparison.OrdinalIgnoreCase) => "\uE964",
        var s when s.Contains("Bellek", StringComparison.OrdinalIgnoreCase) || s.Contains("RAM", StringComparison.OrdinalIgnoreCase) => "\uE9D9",
        var s when s.Contains("Disk", StringComparison.OrdinalIgnoreCase) || s.Contains("Depolama", StringComparison.OrdinalIgnoreCase) || s.Contains("SSD", StringComparison.OrdinalIgnoreCase) => "\uEDA2",
        var s when s.Contains("Ağ", StringComparison.OrdinalIgnoreCase) => "\uE839",
        var s when s.Contains("Pil", StringComparison.OrdinalIgnoreCase) => "\uEBB5",
        _ => "\uE90F"
    };
}

public class DiskVolumeInfo
{
    public string DriveLetter { get; set; } = "C:";
    public string Label { get; set; } = "Sistem";
    public string FileSystem { get; set; } = "NTFS";
    public double TotalGb { get; set; }
    public double FreeGb { get; set; }
    public double UsedGb => Math.Max(0, TotalGb - FreeGb);
    public int UsedPercent => TotalGb > 0 ? (int)Math.Round((UsedGb / TotalGb) * 100) : 0;
    public string SummaryText => $"{FreeGb:F1} GB boş / {TotalGb:F1} GB toplam ({FileSystem})";
}

public class HardwareComponentItem
{
    public string Category { get; set; } = "";
    public string Brand { get; set; } = "-";
    public string Name { get; set; } = "-";
    public string TemperatureText { get; set; } = "-";
    public string DriverVersionText { get; set; } = "-";
    public string Details { get; set; } = "-";
    public string Status { get; set; } = "Tamam";
    public int HealthPercent { get; set; } = 100;
    public string HealthText => $"%{HealthPercent}";
}

public class KeyValueDetail
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "-";
}

public class VendorSupportLink
{
    public string Name { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Url { get; set; } = "";
    public string Badge { get; set; } = "Resmi";
}

public class InstalledDriverInfo
{
    public string DeviceName { get; set; } = "-";
    public string InfName { get; set; } = "-";
    public string Provider { get; set; } = "-";
    public string Version { get; set; } = "-";
    public string DriverDate { get; set; } = "-";
    public DateTime? ParsedDate { get; set; }
    public string DeviceClass { get; set; } = "-";
    public string HardwareId { get; set; } = "-";
    public bool IsSigned { get; set; }
    public string Signer { get; set; } = "-";
    public int ErrorCode { get; set; }

    public bool IsOutdatedWarning => ParsedDate.HasValue && ParsedDate.Value < DateTime.Now.AddYears(-2);
    public bool IsWhql => IsSigned && (Signer.Contains("Hardware Compatibility", StringComparison.OrdinalIgnoreCase) ||
                                       Signer.Contains("Microsoft Windows", StringComparison.OrdinalIgnoreCase));
    public string SignedText => IsWhql ? "WHQL İmzalı" : (IsSigned ? "Dijital İmzalı" : "İmzasız");
    public string VenDevCode
    {
        get
        {
            if (string.IsNullOrWhiteSpace(HardwareId) || HardwareId == "-") return "-";
            var m = System.Text.RegularExpressions.Regex.Match(HardwareId, @"(VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}|VID_[0-9A-F]{4}&PID_[0-9A-F]{4})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Value.ToUpperInvariant() : HardwareId;
        }
    }
    public string HardwareDomain
    {
        get
        {
            var c = (DeviceClass ?? "").ToLowerInvariant();
            if (c.Contains("display")) return "Ekran Kartı (GPU)";
            if (c.Contains("net")) return "Ağ (Wi-Fi / Ethernet)";
            if (c.Contains("bluetooth")) return "Bluetooth";
            if (c.Contains("media") || c.Contains("audio") || c.Contains("sound")) return "Ses & Medya";
            if (c.Contains("camera") || c.Contains("image")) return "Kamera & Görüntü";
            if (c.Contains("print")) return "Yazıcı";
            if (c.Contains("hdc") || c.Contains("scsi") || c.Contains("disk") || c.Contains("nvme")) return "Depolama";
            if (c.Contains("usb") || c.Contains("hid") || c.Contains("keyboard") || c.Contains("mouse")) return "USB & Çevre Birimi";
            if (c.Contains("system")) return "Anakart & Yonga Seti";
            return string.IsNullOrWhiteSpace(DeviceClass) ? "Diğer" : DeviceClass;
        }
    }
    public string StatusText => ErrorCode != 0
        ? $"Hata (Kod {ErrorCode})"
        : (IsOutdatedWarning ? "Eski Tarihli" : "Sağlıklı");
    public string CatalogSearchUrl =>
        "https://www.catalog.update.microsoft.com/Search.aspx?q=" +
        Uri.EscapeDataString(!string.IsNullOrWhiteSpace(HardwareId) && HardwareId != "-" ? HardwareId : DeviceName);
}

public enum DriverPackageUsage
{
    Active,
    SupersededOld,
    UnusedOrphan
}

public class DriverStorePackage : INotifyPropertyChanged
{
    private bool _isSelected;

    public string PublishedName { get; set; } = "";
    public string OriginalName { get; set; } = "";
    public string ProviderName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string DriverVersion { get; set; } = "";
    public string DriverDate { get; set; } = "";
    public DateTime? ParsedDate { get; set; }
    public string SignerName { get; set; } = "";
    public DriverPackageUsage Usage { get; set; }
    public string UsageReason { get; set; } = "";
    public string? ActiveReplacementVersion { get; set; }

    public bool IsSafeCandidate => Usage != DriverPackageUsage.Active;

    public string UsageLabel => Usage switch
    {
        DriverPackageUsage.Active => "Aktif (Korumalı)",
        DriverPackageUsage.SupersededOld => "Eski Sürüm",
        DriverPackageUsage.UnusedOrphan => "Kullanılmayan",
        _ => "Bilinmiyor"
    };

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value && IsSafeCandidate)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class UpdateCandidate : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private string _installStatus = "Bekliyor";
    private string _failureReason = "";
    private string _recommendedAction = "";

    public string UpdateId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "Sürücü"; // Sürücü, Windows, Uygulama
    public string Manufacturer { get; set; } = "-";
    public string DriverClass { get; set; } = "-";
    public string CurrentVersion { get; set; } = "-";
    public string NewVersion { get; set; } = "-";
    public string ReleaseDate { get; set; } = "-";
    public double SizeMb { get; set; }
    public string Description { get; set; } = "";
    public string Source { get; set; } = "Windows Update (Resmi)";
    public string? WingetId { get; set; }
    public string? PipPackageName { get; set; }
    public string? CustomCmdUpgrade { get; set; }
    public string OfficialDownloadUrl { get; set; } = "";
    public string MatchedHardwareId { get; set; } = "-";
    public bool IsWhqlVerified { get; set; } = true;
    public bool IsCritical { get; set; } = true;
    public bool SupportsCmdUpgrade =>
        !string.IsNullOrWhiteSpace(CustomCmdUpgrade) ||
        !string.IsNullOrWhiteSpace(PipPackageName) ||
        !string.IsNullOrWhiteSpace(WingetId) ||
        UpdateId == "DEFENDER_SIGNATURE_UPDATE";
    public string SecurityBadge => Category == "Sürücü"
        ? (IsWhqlVerified ? "WHQL + HTTPS" : "İmzalı + HTTPS")
        : "HTTPS + Hash";

    public string SizeText => SizeMb > 0 ? $"{SizeMb:F1} MB" : "-";

    public string InstallStatus
    {
        get => _installStatus;
        set
        {
            if (_installStatus != value)
            {
                _installStatus = value;
                OnPropertyChanged();
            }
        }
    }

    public string FailureReason
    {
        get => _failureReason;
        set
        {
            if (_failureReason != value)
            {
                _failureReason = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DetailNote));
            }
        }
    }

    public string RecommendedAction
    {
        get => _recommendedAction;
        set
        {
            if (_recommendedAction != value)
            {
                _recommendedAction = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DetailNote));
            }
        }
    }

    public string DetailNote => string.IsNullOrWhiteSpace(FailureReason)
        ? Source
        : $"{FailureReason} → {RecommendedAction}";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public record InstallFailureDetail(
    string Title,
    string Category,
    string Stage,
    string Reason,
    string RecommendedAction,
    string OfficialDownloadUrl = "");

public record InstallBatchResult(
    int Succeeded,
    int Failed,
    bool RebootRequired,
    List<InstallFailureDetail> Failures,
    string SummaryMessage,
    string NotificationText);

public class UpdateHistoryEntry
{
    public DateTime InstalledAt { get; set; } = DateTime.Now;
    public string Title { get; set; } = "";
    public string Category { get; set; } = "Sürücü";
    public string OldVersion { get; set; } = "-";
    public string NewVersion { get; set; } = "-";
    public string Status { get; set; } = "Başarılı";
    public string Note { get; set; } = "";
    public string DateDisplay => InstalledAt.ToString("dd.MM.yyyy HH:mm");
}

public class UpdateInstallProgress
{
    public int CurrentIndex { get; set; }
    public int TotalCount { get; set; }
    public int OverallPercent { get; set; }
    public string Stage { get; set; } = ""; // Hazırlanıyor, İndiriliyor, Kuruluyor, Tamamlandı
    public string CurrentItemTitle { get; set; } = "";
    public string NextItemsText { get; set; } = "";
    public string EtaText { get; set; } = "Hesaplanıyor...";
}

public class StartupAppItem
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public string Location { get; set; } = "";
    public string RegistryPath { get; set; } = "";
    public bool IsEnabled { get; set; } = true;
    public string StatusText => IsEnabled ? "Aktif" : "Devre Dışı";
}

public class TempCleanSummary
{
    public double UserTempMb { get; set; }
    public int UserTempFiles { get; set; }
    public double WindowsTempMb { get; set; }
    public double TotalReclaimableMb => Math.Round(UserTempMb + WindowsTempMb, 1);
}

public class BackupRecord : INotifyPropertyChanged
{
    private bool _isSelected;

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string PublishedName { get; set; } = "";
    public string OriginalName { get; set; } = "";
    public string ProviderName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string DriverVersion { get; set; } = "";
    public string DriverDate { get; set; } = "";
    public DateTime BackedUpAt { get; set; } = DateTime.Now;
    public string Reason { get; set; } = "";
    public string BackupFolderPath { get; set; } = "";
    public long SizeBytes { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public string SizeDisplay => SizeBytes >= 1024 * 1024
        ? $"{SizeBytes / (1024.0 * 1024.0):F2} MB"
        : $"{Math.Max(1, SizeBytes / 1024.0):F0} KB";

    public string BackedUpAtDisplay => BackedUpAt.ToString("dd.MM.yyyy HH:mm");

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class AuditLogEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Category { get; set; } = "Sistem";
    public string Action { get; set; } = "";
    public string Status { get; set; } = "Başarılı";
    public string Details { get; set; } = "";

    public string TimeDisplay => Timestamp.ToString("HH:mm:ss");
}

public class AppSettings
{
    public bool AutoMonitorEnabled { get; set; } = true;
    public int CheckIntervalMinutes { get; set; } = 60;
    public bool MinimizeToTray { get; set; } = true;
    public bool NotifyOnUpdates { get; set; } = true;
    public bool IncludeAppUpdates { get; set; } = true;
    public bool AutoBackupBeforeDelete { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public string ThemeId { get; set; } = "nordic-cobalt";
    public bool LightThemeEngineInitialized { get; set; } = false;
    public bool MatchTitleBarToWallpaper { get; set; } = true;
    public string TitleBarStyle { get; set; } = "WallpaperSoft"; // WallpaperSoft, WallpaperVibrant, ThemeUnified
    public bool WhqlOnlyMode { get; set; } = true;
    public bool AutoBackupBeforeInstall { get; set; } = true;
    public bool NotifyOnlyCritical { get; set; } = false;

    // Global DND & Automatic Security Rules (v7.2)
    public bool DoNotDisturbMode { get; set; } = false;
    public bool RuleBlockUnsignedDrivers { get; set; } = true;
    public bool RuleAutoAlertCryptoAnomaly { get; set; } = true;
    public bool RuleAutoThermalAlert { get; set; } = true;
    public int ThermalAlertThresholdC { get; set; } = 82;
    public bool RuleMandatoryBackupBeforeChange { get; set; } = true;
    public bool RuleEnforceHttpsSha256Defender { get; set; } = true;
}

public class SmartDriveInfo
{
    public string DriveName { get; set; } = "-";
    public string MediaType { get; set; } = "SSD";
    public string BusType { get; set; } = "NVMe";
    public double CapacityGb { get; set; }
    public string HealthStatus { get; set; } = "Sağlıklı";
    public int RemainingLifePercent { get; set; } = 100;
    public int? TemperatureC { get; set; }
    public int? PowerOnHours { get; set; }
    public long ReadWriteErrors { get; set; }
    public string FirmwareVersion { get; set; } = "-";

    public string CapacityDisplay => CapacityGb > 0 ? $"{CapacityGb:F0} GB" : "-";
    public string LifeDisplay => $"%{RemainingLifePercent}";
    public string TemperatureDisplay => TemperatureC.HasValue && TemperatureC.Value > 0 ? $"{TemperatureC.Value}°C" : "Sensör Yok";
    public string PowerOnDisplay => PowerOnHours.HasValue && PowerOnHours.Value > 0 ? $"{PowerOnHours.Value:N0} saat" : "-";
    public string ErrorsDisplay => $"{ReadWriteErrors} hata";
    public string BarColor => RemainingLifePercent >= 90 && (TemperatureC ?? 35) < 70
        ? "#10B981"
        : (RemainingLifePercent >= 70 && (TemperatureC ?? 35) < 80 ? "#D97706" : "#DC2626");
}

public class CriticalAlertItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Severity { get; set; } = "Kritik"; // Kritik, Uyarı
    public string Category { get; set; } = "Güvenlik";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string TargetNavPage { get; set; } = "Security";
    public int? RelatedPid { get; set; }
    public DateTime DetectedAt { get; set; } = DateTime.Now;
    public string TimeDisplay => DetectedAt.ToString("HH:mm:ss");
}

public class DriverLeftoverItem : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public string Category { get; set; } = "";
    public string Name { get; set; } = "";
    public string PathOrInf { get; set; } = "";
    public double SizeMb { get; set; }
    public string SafetyNote { get; set; } = "";
    public DriverStorePackage? StorePackageRef { get; set; }
    public bool IsDirectoryCache { get; set; }

    public string SizeDisplay => SizeMb >= 0.1 ? $"{SizeMb:F1} MB" : "OEM Paket";

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class RegistryIssueItem : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public string IssueType { get; set; } = "";
    public string RegistrySubKey { get; set; } = "";
    public string ValueName { get; set; } = "";
    public string BrokenTargetPath { get; set; } = "";
    public string SafetyNote { get; set; } = ".reg Yedekli Güvenli Temizlik";

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class TroubleshootScenario : INotifyPropertyChanged
{
    private string _statusBadge = "Hazır";
    private string _liveResult = "Adım adım canlı sistem teşhisi için 'Teşhis Et' düğmesine basın.";

    public string Id { get; set; } = "";
    public string IconGlyph { get; set; } = "\uE90F";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string StepsPreview { get; set; } = "";
    public string FixButtonText { get; set; } = "Otomatik Onar";

    public string StatusBadge
    {
        get => _statusBadge;
        set { if (_statusBadge != value) { _statusBadge = value; OnPropertyChanged(); } }
    }

    public string LiveResult
    {
        get => _liveResult;
        set { if (_liveResult != value) { _liveResult = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class IgnoredDriverItem
{
    public string Key { get; set; } = ""; // UpdateId or normalized HardwareId
    public string Title { get; set; } = "";
    public string HardwareId { get; set; } = "-";
    public string PinnedVersion { get; set; } = "-";
    public string Reason { get; set; } = "Kullanıcı tarafından mevcut sürümde sabitlendi";
    public DateTime IgnoredAt { get; set; } = DateTime.Now;
    public string DateDisplay => IgnoredAt.ToString("dd.MM.yyyy HH:mm");
}

public class GameRuntimeItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private string _statusText = "Kontrol Ediliyor";

    public string WingetId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string InstalledVersion { get; set; } = "-";
    public bool IsInstalled { get; set; }
    public bool CanInstallViaWinget { get; set; } = true;

    public string StatusText
    {
        get => _statusText;
        set
        {
            if (_statusText != value)
            {
                _statusText = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
