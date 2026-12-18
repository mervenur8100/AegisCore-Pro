namespace DriverGuard.Models;

public class SecurityFinding
{
    public string Severity { get; set; } = "Bilgi"; // Kritik, Yüksek, Orta, Bilgi
    public string Category { get; set; } = "";
    public string Target { get; set; } = "";
    public string PathOrDetail { get; set; } = "";
    public string Description { get; set; } = "";
    public int? ProcessId { get; set; }
    public DateTime DetectedAt { get; set; } = DateTime.Now;
    public string TimeText => DetectedAt.ToString("HH:mm:ss");
}

public class ActiveNetworkConnection
{
    public string ProcessName { get; set; } = "-";
    public int ProcessId { get; set; }
    public string LocalEndpoint { get; set; } = "-";
    public string RemoteEndpoint { get; set; } = "-";
    public string State { get; set; } = "-";
    public string ExecutablePath { get; set; } = "-";
    public string RiskLevel { get; set; } = "Normal";
}

public class SecurityScanReport
{
    public List<SecurityFinding> Findings { get; set; } = [];
    public List<ActiveNetworkConnection> Connections { get; set; } = [];

    public int CheckedProcesses { get; set; }
    public int CheckedDrivers { get; set; }
    public int CheckedStartupItems { get; set; }
    public int CheckedWmiSubscriptions { get; set; }
    public int CheckedConnections { get; set; }

    public bool DefenderRealTimeActive { get; set; }
    public int DefenderSignatureAgeDays { get; set; }
    public int DefenderRecentThreats { get; set; }

    public int CriticalCount => Findings.Count(f => f.Severity is "Kritik" or "Yüksek");
    public int WarningCount => Findings.Count(f => f.Severity == "Orta");

    public string RiskSummary => CriticalCount > 0
        ? $"{CriticalCount} Yüksek/Kritik Anomali Tespit Edildi"
        : (WarningCount > 0 ? $"{WarningCount} İncelenmesi Gereken Bulgu" : "Sızma veya Anomali Tespit Edilmedi (Temiz)");

    public DateTime ScannedAt { get; set; } = DateTime.Now;
}
