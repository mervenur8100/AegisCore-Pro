using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DriverGuard.Models;
using DriverGuard.Services;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace DriverGuard;

public partial class MainWindow : Window
{
    private readonly AuditLogService _audit = new();
    private readonly SystemInspectorService _systemInspector;
    private readonly DriverService _driverService;
    private readonly BackupVaultService _vaultService;
    private readonly SystemOptimizerService _optimizerService;
    private readonly SecurityShieldService _securityShield;
    private readonly MaintenanceToolsService _toolsService;
    private readonly ProcessMonitorService _processMonitor;
    private readonly AppUpdaterService _appUpdater;
    private readonly SettingsService _settingsService = new();

    private AppSettings _settings;
    private AppReleaseInfo? _pendingAppRelease;
    private SystemOverview _currentOverview = new();
    private SecurityScanReport _lastSecurityReport = new();
    private List<InstalledDriverInfo> _allInstalledDrivers = [];
    private List<UpdateCandidate> _allUpdates = [];
    private List<DriverStorePackage> _allStorePackages = [];
    private readonly Queue<int> _cpuHistory = new();
    private readonly Queue<int> _ramHistory = new();
    private int _telemetryTickCount;
    private bool _telemetryRunning;
    private string _processSortBy = "RAM";
    private CancellationTokenSource? _installCts;
    private PauseController? _pauseController;

    private readonly ObservableCollection<UpdateCandidate> _visibleUpdates = [];
    private readonly ObservableCollection<DriverStorePackage> _visibleStorePackages = [];
    private readonly ObservableCollection<BackupRecord> _backups = [];
    private readonly ObservableCollection<SecurityFinding> _securityFindings = [];
    private readonly ObservableCollection<ActiveNetworkConnection> _networkConnections = [];

    private string _updateCategoryFilter = "All";
    private string _driverStatusFilter = "All";
    private string _storeStatusFilter = "All";

    private readonly DispatcherTimer _monitorTimer = new();
    private readonly DispatcherTimer _securityTimer = new();
    private readonly DispatcherTimer _liveTelemetryTimer = new();
    private Forms.NotifyIcon? _trayIcon;
    private bool _isExplicitExit;
    private bool _isBusy;
    private string _activePage = "Dashboard";
    private PowerModeType? _activePowerMode;

    public MainWindow()
    {
        InitializeComponent();

        _systemInspector = new SystemInspectorService(_audit);
        _driverService = new DriverService(_audit);
        _vaultService = new BackupVaultService(_audit);
        _optimizerService = new SystemOptimizerService(_audit);
        _securityShield = new SecurityShieldService(_audit);
        _toolsService = new MaintenanceToolsService(_audit);
        _processMonitor = new ProcessMonitorService(_audit, _optimizerService);
        _appUpdater = new AppUpdaterService(_audit);
        _settings = _settingsService.Load();

        UpdatesGrid.ItemsSource = _visibleUpdates;
        DriverStoreGrid.ItemsSource = _visibleStorePackages;
        VaultGrid.ItemsSource = _backups;
        SecurityFindingsGrid.ItemsSource = _securityFindings;
        NetworkConnectionsGrid.ItemsSource = _networkConnections;
        AuditLogGrid.ItemsSource = _audit.Entries;
        VaultPathText.Text = $"Yedekleme Kasası Konumu: {_vaultService.VaultRootPath}";

        SoftThemesControl.ItemsSource = ThemeService.Themes.Where(t => t.Group == "Soft").ToList();
        VibrantThemesControl.ItemsSource = ThemeService.Themes.Where(t => t.Group == "Belirgin").ToList();

        LoadSettingsIntoUi();
        LoadBackupsIntoUi();
        SetupTrayIcon();
        ConfigureMonitorTimer();
        ConfigureSecurityMonitorTimer();
        ConfigureLiveTelemetryTimer();
        SetActiveNav("Dashboard");
        HighlightFilterPills();
        UpdatePrivilegeBadge();

        SourceInitialized += (_, _) =>
        {
            ApplyCurrentThemeAndRefresh();
            SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
        };

        // Populate EVERY hardware, security, and health % field INSTANTLY (< 20ms) via native Win32/Registry!
        _currentOverview = _systemInspector.InspectInstantNative();
        RenderSystemOverview(_currentOverview);
        UpdateDashboardKpisAndHealth();
        StartupAppsGrid.ItemsSource = _toolsService.GetStartupApps();
        UpdateHistoryGrid.ItemsSource = _vaultService.LoadUpdateHistory();

        // Support silent tray startup when launched with --minimized at Windows boot
        if (Environment.GetCommandLineArgs().Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)))
        {
            ShowInTaskbar = true;
            Loaded += (_, _) => Hide();
        }

        Loaded += async (_, _) =>
        {
            await Task.Delay(450); // Let window paint & accept instant clicks before starting background scans
            _ = CheckForAppUpdateAsync(manual: false);
            await RunFullScanAsync(isBackground: false);
        };
        Closing += MainWindow_Closing;
    }

    private static System.Windows.Media.Brush ResBrush(string key) =>
        System.Windows.Application.Current.Resources[key] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Transparent;

    private void UpdatePrivilegeBadge()
    {
        var isAdmin = SafeCommandRunner.IsAdministrator();
        if (isAdmin)
        {
            SecurityBadgeBorder.Background = ResBrush("BgAccentSubtle");
            SecurityBadgeBorder.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74));
            SecurityBadgeIcon.Text = "\uEA18";
            SecurityBadgeIcon.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74));
            SecurityBadgeTitle.Text = "Yönetici Modu (Güvenli)";
            SecurityBadgeTitle.Foreground = ResBrush("TextPrimary");
            SecurityBadgeDesc.Text = "Sürücü kurulumu, temizlik ve geri yükleme aktif.";
            ElevateButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            SecurityBadgeBorder.Background = ResBrush("BgAccentSubtle");
            SecurityBadgeBorder.BorderBrush = ResBrush("BorderAccentSubtle");
            SecurityBadgeIcon.Text = "\uE72E";
            SecurityBadgeIcon.Foreground = ResBrush("AccentCyan");
            SecurityBadgeTitle.Text = "Korumalı Salt-Okunur Mod";
            SecurityBadgeTitle.Foreground = ResBrush("TextPrimary");
            SecurityBadgeDesc.Text = "Sistem dosyalarına dokunulmaz. Kurulum/temizlik için yönetici izni istenir.";
            ElevateButton.Visibility = Visibility.Visible;
        }
    }

    private void SetupTrayIcon()
    {
        Icon trayIco = SystemIcons.Shield;
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "aegiscore.ico");
            if (File.Exists(icoPath)) trayIco = new Icon(icoPath);
        }
        catch { }

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = trayIco,
            Visible = true,
            Text = "AegisCore Pro — Sürücü & Sızma Kalkanı"
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("AegisCore Pro'yu Aç", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Şimdi Güncelleme Kontrol Et", null, async (_, _) => await RunBackgroundMonitorCheckAsync());
        menu.Items.Add("Derin Sızma Taraması Yap", null, async (_, _) => await RunSecurityShieldScanAsync(isBackground: true));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Çıkış", null, (_, _) => ExitApplication());

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();
    }

    private void RestoreFromTray()
    {
        Dispatcher.Invoke(() =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        });
    }

    private void ExitApplication()
    {
        _isExplicitExit = true;
        SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
        _monitorTimer.Stop();
        _securityTimer.Stop();
        _liveTelemetryTimer.Stop();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        System.Windows.Application.Current.Shutdown();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_isExplicitExit && _settings.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            _trayIcon?.ShowBalloonTip(
                3000,
                "AegisCore Pro Arka Planda Koruyor",
                "Sürücü güncellemeleri ve sızma kalkanı düzenli olarak izlenmeye devam edecek.",
                Forms.ToolTipIcon.Info);
            return;
        }

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        System.Windows.Application.Current.Shutdown();
    }

    private void ConfigureSecurityMonitorTimer()
    {
        _securityTimer.Stop();
        _securityTimer.Interval = TimeSpan.FromMinutes(5);
        _securityTimer.Tick += async (_, _) =>
        {
            if (_settings.AutoMonitorEnabled && !_isBusy)
                await RunSecurityShieldScanAsync(isBackground: true);
        };
        _securityTimer.Start();
    }

    private void ConfigureLiveTelemetryTimer()
    {
        _liveTelemetryTimer.Stop();
        _liveTelemetryTimer.Interval = TimeSpan.FromSeconds(2);
        _liveTelemetryTimer.Tick += async (_, _) =>
        {
            if (_telemetryRunning) return;
            _telemetryRunning = true;
            try
            {
                _telemetryTickCount++;
                var isDashVisible = ViewDashboard.Visibility == Visibility.Visible;
                var isProcVisible = ViewProcesses.Visibility == Visibility.Visible;

                // Run ALL OS/Network sampling on a background thread so UI clicks are 100% instantaneous!
                if (isDashVisible)
                {
                    var sample = await Task.Run(() =>
                    {
                        var cpu = _systemInspector.SampleLiveCpuPercent();
                        var mem = SystemOptimizerService.GetLiveMemoryStatus();
                        var up = SystemInspectorService.GetLiveUptimeText();
                        var net = _toolsService.SampleLiveNetworkSpeed();
                        return (cpu, mem.usedGb, mem.totalGb, mem.percent, up, net.downKbps, net.upKbps);
                    });

                    _currentOverview.CpuLoadPercent = sample.cpu;
                    _currentOverview.UsedRamGb = Math.Round(sample.usedGb, 1);
                    if (sample.totalGb > 0) _currentOverview.TotalRamGb = Math.Round(sample.totalGb, 1);
                    _currentOverview.UptimeText = sample.up;

                    CpuUsageLabel.Text = $"%{sample.cpu}";
                    CpuProgressBar.Value = sample.cpu;
                    SparkCpuVal.Text = $"%{sample.cpu}";

                    RamUsageLabel.Text = $"{sample.usedGb:F1} / {sample.totalGb:F1} GB (%{sample.percent})";
                    RamProgressBar.Value = sample.percent;
                    SparkRamVal.Text = $"%{sample.percent}";

                    LiveNetSpeedText.Text = $"↓ {MaintenanceToolsService.FormatSpeed(sample.downKbps)}  ↑ {MaintenanceToolsService.FormatSpeed(sample.upKbps)}";
                    DashUptimeText.Text = $"Çalışma Süresi: {sample.up}  |  Son Başlatma: {_currentOverview.LastBootTime}";

                    PushHistory(_cpuHistory, sample.cpu, 30);
                    PushHistory(_ramHistory, sample.percent, 30);
                    DrawSparkline(CpuSparkLine, CpuSparkCanvas, _cpuHistory);
                    DrawSparkline(RamSparkLine, RamSparkCanvas, _ramHistory);

                    // Sample NVIDIA GPU every 8 seconds (zero lag!)
                    if (_telemetryTickCount % 4 == 1)
                    {
                        var gpu = await _toolsService.SampleNvidiaGpuAsync();
                        if (gpu != null)
                        {
                            LiveGpuTempText.Text = $"NVIDIA GPU: {gpu.TempC}°C  •  Yük: %{gpu.UtilizationPercent}";
                            LiveGpuTempText.Foreground = gpu.TempC >= 85
                                ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113))
                                : (gpu.TempC >= 75
                                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36))
                                    : new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)));
                            LiveGpuSubText.Text = $"VRAM: {gpu.MemoryUsedMb} / {gpu.MemoryTotalMb} MB" +
                                                  (!string.IsNullOrWhiteSpace(gpu.PowerWatts) ? $"  •  Güç: {gpu.PowerWatts}W" : "");
                        }
                        else
                        {
                            LiveGpuTempText.Text = "Ağ Trafiği Canlı İzleniyor";
                            LiveGpuSubText.Text = "Harici NVIDIA sensörü uyku modunda veya algılanmadı";
                        }
                    }
                }

                // Only sample process list when the Processes tab is open!
                if (isProcVisible)
                {
                    await RefreshProcessListAsync();
                }
            }
            finally
            {
                _telemetryRunning = false;
            }
        };
        _liveTelemetryTimer.Start();
    }

    private static void PushHistory(Queue<int> queue, int val, int maxCount)
    {
        queue.Enqueue(Math.Clamp(val, 0, 100));
        while (queue.Count > maxCount) queue.Dequeue();
    }

    private static void DrawSparkline(System.Windows.Shapes.Polyline line, Canvas canvas, Queue<int> values)
    {
        var w = canvas.ActualWidth > 10 ? canvas.ActualWidth : 240;
        var h = canvas.ActualHeight > 10 ? canvas.ActualHeight : 44;
        var pts = new PointCollection();
        var arr = values.ToArray();
        if (arr.Length == 0) return;

        double step = arr.Length > 1 ? w / (arr.Length - 1) : w;
        for (int i = 0; i < arr.Length; i++)
        {
            double x = i * step;
            double y = h - ((arr[i] / 100.0) * (h - 4)) - 2;
            pts.Add(new System.Windows.Point(x, y));
        }
        line.Points = pts;
    }

    private void ConfigureMonitorTimer()
    {
        _monitorTimer.Stop();
        _monitorTimer.Tick -= MonitorTimer_Tick;

        if (_settings.AutoMonitorEnabled)
        {
            var minutes = Math.Clamp(_settings.CheckIntervalMinutes, 15, 1440);
            _monitorTimer.Interval = TimeSpan.FromMinutes(minutes);
            _monitorTimer.Tick += MonitorTimer_Tick;
            _monitorTimer.Start();
            SidebarMonitorStatus.Text = $"Sürekli İzleme: Her {minutes} dk";
            MonitorDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(34, 197, 94));
        }
        else
        {
            SidebarMonitorStatus.Text = "Sürekli İzleme: Kapalı";
            MonitorDot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139));
        }
    }

    private async void MonitorTimer_Tick(object? sender, EventArgs e) => await RunBackgroundMonitorCheckAsync();

    private async Task RunBackgroundMonitorCheckAsync()
    {
        if (_isBusy) return;
        _audit.Log("Sürekli İzleme", "Otomatik periyodik güncelleme kontrolü başlatıldı", "Bilgi");
        await RunFullScanAsync(isBackground: true);
    }

    private void SetBusy(bool busy, string statusText)
    {
        _isBusy = busy;
        GlobalProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        FullScanButton.IsEnabled = !busy;
        HeaderStatusText.Text = statusText;
    }

    private async Task RunFullScanAsync(bool isBackground)
    {
        if (_isBusy) return;
        try
        {
            SetBusy(true, "Sistem, donanım kaynakları, sürücü deposu ve resmi güncellemeler taranıyor...");

            // Run independent scans in PARALLEL for maximum speed!
            var sysTask = _systemInspector.InspectAsync();
            var drvTask = _driverService.GetInstalledDriversAsync();
            var secTask = _securityShield.RunDeepSecurityScanAsync();
            var pwrTask = RefreshPowerPlansAsync();

            await Task.WhenAll(sysTask, drvTask, secTask, pwrTask);

            _currentOverview = sysTask.Result;
            RenderSystemOverview(_currentOverview);

            _allInstalledDrivers = drvTask.Result;
            ApplyDriverSearchAndFilter();

            RenderSecurityReport(secTask.Result, isBackground);

            // Next run Driver Store analysis + Online Update scan in parallel
            var storeTask = _driverService.AnalyzeDriverStoreAsync(_allInstalledDrivers);
            var updTask = _driverService.ScanUpdatesAsync(_settings.IncludeAppUpdates);
            await Task.WhenAll(storeTask, updTask);

            _allStorePackages = storeTask.Result;
            ApplyStoreSearchAndFilter();

            var oldCount = _allStorePackages.Count(p => p.Usage == DriverPackageUsage.SupersededOld);
            var unusedCount = _allStorePackages.Count(p => p.Usage == DriverPackageUsage.UnusedOrphan);
            CleanupSummaryText.Text = $"Toplam {_allStorePackages.Count} OEM paketi — Eski sürüm: {oldCount}, Kullanılmayan: {unusedCount}.";

            _allUpdates = updTask.Result;
            foreach (var u in _allUpdates)
                u.PropertyChanged += (_, _) => UpdateSelectionCounters();
            ApplyUpdateFilter();

            var drvUpdCount = _allUpdates.Count(u => u.Category == "Sürücü");
            var winUpdCount = _allUpdates.Count(u => u.Category == "Windows");
            var appUpdCount = _allUpdates.Count(u => u.Category == "Uygulama");
            UpdatesSummaryText.Text = _allUpdates.Count == 0
                ? "Sisteminiz güncel — bekleyen sürücü veya Windows güncellemesi bulunamadı."
                : $"Bulunan güncellemeler — Sürücü: {drvUpdCount} | Windows: {winUpdCount} | Uygulama: {appUpdCount}";

            UpdateDashboardKpisAndHealth();
            SidebarLastCheck.Text = $"Son tarama: {DateTime.Now:HH:mm}";
            SetBusy(false, $"Tarama tamamlandı ({DateTime.Now:HH:mm:ss}) — Tüm veriler resmi salt-okunur API'lerle doğrulandı.");

            if (isBackground && _settings.NotifyOnUpdates && (_allUpdates.Count > 0 || oldCount > 0))
            {
                _trayIcon?.ShowBalloonTip(
                    5000,
                    "DriverGuard Pro Güncelleme Bildirimi",
                    $"{drvUpdCount} sürücü, {winUpdCount} sistem, {appUpdCount} uygulama güncellemesi ve {oldCount} eski sürücü tespit edildi.",
                    Forms.ToolTipIcon.Info);
            }
        }
        catch (Exception ex)
        {
            _audit.Log("Genel", "Tarama sırasında hata oluştu", "Hata", ex.Message);
            SetBusy(false, $"Tarama hatası: {ex.Message}");
        }
    }

    private void UpdateDashboardKpisAndHealth()
    {
        KpiUpdatesCount.Text = _allUpdates.Count.ToString();
        var drvCount = _allUpdates.Count(u => u.Category == "Sürücü");
        KpiUpdatesSub.Text = drvCount > 0 ? $"{drvCount} yeni sürücü mevcut" : "Sürücüler güncel";

        NavUpdatesBadge.Visibility = _allUpdates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NavUpdatesBadgeText.Text = _allUpdates.Count.ToString();

        KpiDriversCount.Text = _allInstalledDrivers.Count.ToString();
        var errDrivers = _allInstalledDrivers.Count(d => d.ErrorCode != 0);
        KpiDriversSub.Text = errDrivers > 0 ? $"{errDrivers} aygıtta sürücü uyarısı" : "Tüm aygıtlar sağlıklı";

        var cleanable = _allStorePackages.Count(p => p.IsSafeCandidate);
        KpiOldDriversCount.Text = cleanable.ToString();
        NavCleanupBadge.Visibility = cleanable > 0 ? Visibility.Visible : Visibility.Collapsed;
        NavCleanupBadgeText.Text = cleanable.ToString();

        KpiBackupsCount.Text = _backups.Count.ToString();
        var totalBackupMb = _backups.Sum(b => b.SizeBytes) / (1024.0 * 1024.0);
        KpiBackupsSub.Text = _backups.Count > 0 ? $"Toplam {totalBackupMb:F1} MB yedekli" : "Tek tıkla geri yüklenebilir";

        // Calculate System Health Score (0-100)
        int score = 100;
        var notes = new List<string>();
        if (errDrivers > 0)
        {
            score -= Math.Min(25, errDrivers * 10);
            notes.Add($"{errDrivers} hatalı aygıt");
        }
        if (drvCount > 0)
        {
            score -= Math.Min(20, drvCount * 5);
            notes.Add($"{drvCount} sürücü güncellemesi");
        }
        var winUpds = _allUpdates.Count(u => u.Category == "Windows");
        if (winUpds > 0)
        {
            score -= Math.Min(15, winUpds * 5);
            notes.Add($"{winUpds} Windows güncellemesi");
        }
        if (cleanable > 5)
        {
            score -= 5;
            notes.Add($"{cleanable} eski/kullanılmayan sürücü paketi");
        }
        if (_currentOverview.DefenderStatus.Contains("Devre Dışı"))
        {
            score -= 15;
            notes.Add("Defender devre dışı");
        }
        if (_currentOverview.DiskVolumes.Any(d => d.UsedPercent >= 90))
        {
            score -= 10;
            notes.Add("düşük disk alanı");
        }

        score = Math.Clamp(score, 0, 100);
        HealthScoreText.Text = score.ToString();
        HealthProgressBar.Value = score;

        if (score >= 85)
        {
            HealthHeadline.Text = "Sistem Sağlığı Mükemmel";
            HealthProgressBar.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(34, 197, 94));
            HealthScoreText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(74, 222, 128));
        }
        else if (score >= 65)
        {
            HealthHeadline.Text = "Sistem İyi — Önerilen İyileştirmeler Mevcut";
            HealthProgressBar.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11));
            HealthScoreText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
        }
        else
        {
            HealthHeadline.Text = "Sistem Bakım ve Güncelleme Gerektiriyor";
            HealthProgressBar.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
            HealthScoreText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));
        }

        HealthSubtext.Text = notes.Count == 0
            ? "Tüm donanım sürücüleri, güvenlik servisleri ve depolama birimleri sağlıklı görünüyor."
            : "Önerilen aksiyonlar: " + string.Join(", ", notes) + ".";
    }

    private void RenderSystemOverview(SystemOverview o)
    {
        var osVerLabel = string.IsNullOrWhiteSpace(o.OsDisplayVersion) ? o.OsVersion : $"{o.OsDisplayVersion} (Build {o.OsBuild})";
        DashModelText.Text = $"{o.Manufacturer} {o.Model}  •  {o.ComputerName}";
        DashOsText.Text = $"{o.OsName} — {osVerLabel}, {o.OsArchitecture}";
        DashCpuText.Text = $"{o.CpuName} ({o.CpuCores} Çekirdek / {o.CpuLogicalProcessors} İş Parçacığı)";
        CpuUsageLabel.Text = $"%{o.CpuLoadPercent}";
        CpuProgressBar.Value = o.CpuLoadPercent;

        RamUsageLabel.Text = $"{o.UsedRamGb:F1} / {o.TotalRamGb:F1} GB (%{o.RamUsagePercent})";
        RamProgressBar.Value = o.RamUsagePercent;

        DashboardDisksControl.ItemsSource = o.DiskVolumes;
        SystemHardwareHealthControl.ItemsSource = o.HardwareHealthItems;
        if (o.HardwareHealthItems.Count > 0)
        {
            var avgH = (int)Math.Round(o.HardwareHealthItems.Average(h => h.HealthPercent));
            DashboardHealthSummaryStrip.Text = $"{o.HardwareHealthItems.Count} donanım bileşeni denetlendi — Ortalama Donanım Sağlığı: %{avgH} (CPU, GPU, Anakart, RAM, SSD, Ağ, Pil)";
        }
        VendorLinksControl.ItemsSource = SystemInspectorService.BuildOfficialVendorLinks(o);

        SecDefenderVal.Text = o.DefenderStatus;
        SecFirewallVal.Text = o.FirewallStatus;
        SecBootVal.Text = o.SecureBootStatus;
        SecTpmVal.Text = o.TpmStatus;
        DashUptimeText.Text = $"Çalışma Süresi: {o.UptimeText}  |  Son Başlatma: {o.LastBootTime}";

        // Structured Key-Value Lists for System & Hardware View
        SysIdentityList.ItemsSource = new List<KeyValueDetail>
        {
            new() { Label = "Bilgisayar Adı", Value = o.ComputerName },
            new() { Label = "Üretici", Value = o.Manufacturer },
            new() { Label = "Model / Seri", Value = $"{o.Model} ({o.SystemFamily})" },
            new() { Label = "Seri Numarası", Value = o.SerialNumber },
            new() { Label = "İşletim Sistemi", Value = o.OsName },
            new() { Label = "Sürüm / Derleme", Value = $"{o.OsDisplayVersion} — {o.OsVersion} (Build {o.OsBuild})" },
            new() { Label = "Mimari", Value = o.OsArchitecture },
            new() { Label = "Kurulum / Çalışma Süresi", Value = $"{o.OsInstallDate}  •  {o.UptimeText}" }
        };

        SysHardwareList.ItemsSource = new List<KeyValueDetail>
        {
            new() { Label = "İşlemci (CPU)", Value = o.CpuName },
            new() { Label = "Çekirdek / Hız", Value = $"{o.CpuCores} Çekirdek, {o.CpuLogicalProcessors} Mantıksal ({o.CpuMaxClockMhz} MHz)" },
            new() { Label = "Anakart", Value = $"{o.MotherboardManufacturer} {o.MotherboardProduct}" },
            new() { Label = "BIOS Üreticisi", Value = o.BiosManufacturer },
            new() { Label = "BIOS Sürümü / Tarihi", Value = $"{o.BiosVersion} ({o.BiosDate})" },
            new() { Label = "Bellek (RAM)", Value = $"{o.TotalRamGb:F1} GB ({o.RamModules.Count} modül — %{o.RamUsagePercent} kullanımda)" },
            new() { Label = "RAM Modülleri", Value = o.RamModules.Count > 0 ? string.Join(" | ", o.RamModules) : "-" },
            new() { Label = "Pil Durumu", Value = o.BatteryStatus }
        };

        var allComponents = new List<HardwareComponentItem>();
        allComponents.AddRange(o.Gpus);
        allComponents.AddRange(o.Disks);
        allComponents.AddRange(o.NetworkAdapters);
        allComponents.AddRange(o.AudioDevices);
        HardwareComponentsGrid.ItemsSource = allComponents;
    }

    // --- FILTERING & BULK SELECTION ---

    private void ApplyUpdateFilter()
    {
        _visibleUpdates.Clear();
        var filtered = _updateCategoryFilter == "All"
            ? _allUpdates
            : _allUpdates.Where(u => u.Category == _updateCategoryFilter);

        foreach (var item in filtered)
            _visibleUpdates.Add(item);

        UpdateSelectionCounters();
        HighlightFilterPills();
    }

    private void UpdateSelectionCounters()
    {
        var selectedCount = _allUpdates.Count(u => u.IsSelected);
        UpdatesSelectedCountText.Text = $"{selectedCount} / {_allUpdates.Count} seçili";
        InstallUpdatesBtnText.Text = selectedCount > 0
            ? $"Seçilenleri Kur ({selectedCount})"
            : "Seçilenleri Güvenle Kur";
    }

    private void ApplyDriverSearchAndFilter()
    {
        var q = DriverSearchBox.Text?.Trim() ?? "";
        IEnumerable<InstalledDriverInfo> seq = _allInstalledDrivers;

        seq = _driverStatusFilter switch
        {
            "Error" => seq.Where(d => d.ErrorCode != 0),
            "Old" => seq.Where(d => d.IsOutdatedWarning),
            "Unsigned" => seq.Where(d => !d.IsSigned),
            _ => seq
        };

        if (!string.IsNullOrWhiteSpace(q))
        {
            seq = seq.Where(d =>
                d.DeviceName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                d.HardwareId.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                d.Provider.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                d.DeviceClass.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                d.InfName.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        var list = seq.ToList();
        InstalledDriversGrid.ItemsSource = list;
        InstalledDriversHeader.Text = $"Yüklü Sürücüler ({list.Count} / {_allInstalledDrivers.Count})";
        HighlightFilterPills();
    }

    private void ApplyStoreSearchAndFilter()
    {
        var q = StoreSearchBox.Text?.Trim() ?? "";
        IEnumerable<DriverStorePackage> seq = _allStorePackages;

        seq = _storeStatusFilter switch
        {
            "Old" => seq.Where(p => p.Usage == DriverPackageUsage.SupersededOld),
            "Unused" => seq.Where(p => p.Usage == DriverPackageUsage.UnusedOrphan),
            "Active" => seq.Where(p => p.Usage == DriverPackageUsage.Active),
            _ => seq
        };

        if (!string.IsNullOrWhiteSpace(q))
        {
            seq = seq.Where(p =>
                p.PublishedName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.OriginalName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.ProviderName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.ClassName.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        _visibleStorePackages.Clear();
        foreach (var item in seq) _visibleStorePackages.Add(item);
        HighlightFilterPills();
    }

    private void HighlightFilterPills()
    {
        var activeBg = ResBrush("BgAccentSubtle");
        var activeBorder = ResBrush("AccentBlue");
        var normalBg = ResBrush("BgSurface");
        var normalBorder = ResBrush("BorderSubtle");

        void StylePill(System.Windows.Controls.Button btn, bool active)
        {
            btn.Background = active ? activeBg : normalBg;
            btn.BorderBrush = active ? activeBorder : normalBorder;
        }

        StylePill(FilterUpdAll, _updateCategoryFilter == "All");
        StylePill(FilterUpdDriver, _updateCategoryFilter == "Sürücü");
        StylePill(FilterUpdWindows, _updateCategoryFilter == "Windows");
        StylePill(FilterUpdApp, _updateCategoryFilter == "Uygulama");

        StylePill(FilterDrvAll, _driverStatusFilter == "All");
        StylePill(FilterDrvErr, _driverStatusFilter == "Error");
        StylePill(FilterDrvOld, _driverStatusFilter == "Old");
        StylePill(FilterDrvUnsigned, _driverStatusFilter == "Unsigned");

        StylePill(FilterStoreAll, _storeStatusFilter == "All");
        StylePill(FilterStoreOld, _storeStatusFilter == "Old");
        StylePill(FilterStoreUnused, _storeStatusFilter == "Unused");
        StylePill(FilterStoreActive, _storeStatusFilter == "Active");
    }

    private void LoadBackupsIntoUi()
    {
        _backups.Clear();
        foreach (var b in _vaultService.LoadBackups())
            _backups.Add(b);

        var totalMb = _backups.Sum(b => b.SizeBytes) / (1024.0 * 1024.0);
        VaultStatsText.Text = $"Toplam {_backups.Count} yedek ({totalMb:F2} MB) — Sorun durumunda tek tıkla geri yüklenebilir.";
        UpdateDashboardKpisAndHealth();
    }

    private void LoadSettingsIntoUi()
    {
        ChkAutoMonitor.IsChecked = _settings.AutoMonitorEnabled;
        ChkMinimizeTray.IsChecked = _settings.MinimizeToTray;
        ChkNotifications.IsChecked = _settings.NotifyOnUpdates;
        ChkIncludeApps.IsChecked = _settings.IncludeAppUpdates;
        ChkStartWithWindows.IsChecked = _settings.StartWithWindows;

        foreach (ComboBoxItem item in CmbInterval.Items)
        {
            if (item.Tag?.ToString() == _settings.CheckIntervalMinutes.ToString())
            {
                CmbInterval.SelectedItem = item;
                break;
            }
        }
        if (CmbInterval.SelectedItem == null) CmbInterval.SelectedIndex = 1;
    }

    private void SetActiveNav(string page)
    {
        _activePage = page;
        ViewDashboard.Visibility = page == "Dashboard" ? Visibility.Visible : Visibility.Collapsed;
        ViewUpdates.Visibility = page == "Updates" ? Visibility.Visible : Visibility.Collapsed;
        ViewSecurity.Visibility = page == "Security" ? Visibility.Visible : Visibility.Collapsed;
        ViewSystem.Visibility = page == "System" ? Visibility.Visible : Visibility.Collapsed;
        ViewProcesses.Visibility = page == "Processes" ? Visibility.Visible : Visibility.Collapsed;
        ViewCleanup.Visibility = page == "Cleanup" ? Visibility.Visible : Visibility.Collapsed;
        ViewVault.Visibility = page == "Vault" ? Visibility.Visible : Visibility.Collapsed;
        ViewTools.Visibility = page == "Tools" ? Visibility.Visible : Visibility.Collapsed;
        ViewThemes.Visibility = page == "Themes" ? Visibility.Visible : Visibility.Collapsed;
        ViewSettings.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        HeaderTitle.Text = page switch
        {
            "Dashboard" => "Genel Bakış",
            "Updates" => "Sürücü & Sistem Güncelleme Merkezi",
            "Security" => "AegisCore Sızma & Tehdit Kalkanı",
            "System" => "Sistem, Model & Donanım Envanteri",
            "Processes" => "Canlı Kaynak & Süreç Monitörü",
            "Cleanup" => "Eski & Kullanılmayan Sürücü Temizliği",
            "Vault" => "Yedekleme & Geri Yükleme Kasası",
            "Tools" => "Bakım, Başlangıç & Ağ Araçları",
            "Themes" => "Temalar & Görünüm Stüdyosu",
            "Settings" => "Sürekli İzleme & Güvenlik Denetim Günlüğü",
            _ => "AegisCore Pro"
        };

        var activeBg = ResBrush("BgAccentSubtle");
        var activeFg = ResBrush("TextPrimary");
        var clearBg = System.Windows.Media.Brushes.Transparent;
        var normalFg = ResBrush("TextSecondary");

        void StyleNav(System.Windows.Controls.Button b, bool active)
        {
            b.Background = active ? activeBg : clearBg;
            b.Foreground = active ? activeFg : normalFg;
        }

        StyleNav(NavDashboard, page == "Dashboard");
        StyleNav(NavUpdates, page == "Updates");
        StyleNav(NavSecurity, page == "Security");
        StyleNav(NavSystem, page == "System");
        StyleNav(NavProcesses, page == "Processes");
        StyleNav(NavCleanup, page == "Cleanup");
        StyleNav(NavVault, page == "Vault");
        StyleNav(NavTools, page == "Tools");
        StyleNav(NavThemes, page == "Themes");
        StyleNav(NavSettings, page == "Settings");

        if (page == "Processes")
        {
            _ = RefreshProcessListAsync();
        }
    }

    // --- EVENT HANDLERS ---

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag)
            SetActiveNav(tag);
    }

    private async void FullScanButton_Click(object sender, RoutedEventArgs e) => await RunFullScanAsync(false);

    private async Task RefreshPowerPlansAsync()
    {
        var plans = await _optimizerService.GetPowerPlansAsync();
        var active = plans.FirstOrDefault(p => p.IsActive);
        _activePowerMode = active?.Mode ?? PowerModeType.Balanced;
        ActivePowerPlanText.Text = active != null ? $"Aktif Plan: {active.Name}" : "Aktif Plan: Dengeli";
        HighlightPowerButtons();
    }

    private void HighlightPowerButtons()
    {
        var activeBg = ResBrush("AccentBlue");
        var activeFg = System.Windows.Media.Brushes.White;
        var normalBg = ResBrush("BgElevated");
        var normalBorder = ResBrush("BorderStrong");
        var normalFg = ResBrush("TextPrimary");

        void StylePowerBtn(System.Windows.Controls.Button b, bool isCurrent)
        {
            b.Background = isCurrent ? activeBg : normalBg;
            b.BorderBrush = isCurrent ? activeBg : normalBorder;
            b.Foreground = isCurrent ? activeFg : normalFg;
        }

        StylePowerBtn(BtnPowerHigh, _activePowerMode == PowerModeType.HighPerformance);
        StylePowerBtn(BtnPowerBalanced, _activePowerMode == PowerModeType.Balanced);
        StylePowerBtn(BtnPowerSaver, _activePowerMode == PowerModeType.PowerSaver);
    }

    private async void OptimizeRam_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        OptimizeRamButton.IsEnabled = false;
        RamOptimizeStatusText.Text = "Bellek güvenli şekilde optimize ediliyor...";
        try
        {
            var res = await _optimizerService.OptimizeRamSafeAsync();
            RamUsageLabel.Text = $"{res.AfterUsedGb:F1} / {res.TotalRamGb:F1} GB (%{res.AfterPercent})";
            RamProgressBar.Value = res.AfterPercent;
            RamOptimizeStatusText.Text = res.FreedMb >= 10
                ? $"{res.FreedMb:F0} MB serbest bırakıldı (%{res.BeforePercent} → %{res.AfterPercent}) — {res.TrimmedProcessCount} süreç rahatlatıldı."
                : $"Bellek dengeli durumda (%{res.AfterPercent}) — {res.TrimmedProcessCount} süreç optimize edildi.";
            HeaderStatusText.Text = res.Message;
        }
        finally
        {
            OptimizeRamButton.IsEnabled = true;
        }
    }

    private async void PowerMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string tag) return;
        var mode = tag switch
        {
            "HighPerformance" => PowerModeType.HighPerformance,
            "PowerSaver" => PowerModeType.PowerSaver,
            _ => PowerModeType.Balanced
        };

        HeaderStatusText.Text = "Windows güç planı değiştiriliyor...";
        var (ok, _, msg) = await _optimizerService.SetPowerModeAsync(mode);
        await RefreshPowerPlansAsync();
        HeaderStatusText.Text = msg;

        if (!ok)
        {
            System.Windows.MessageBox.Show(msg, "DriverGuard Pro Güç Yönetimi", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void FindOldDriverUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Eski ve uyarılı sürücüler için çevrimiçi resmi güncel sürümler aranıyor...");
        try
        {
            if (_allInstalledDrivers.Count == 0)
                _allInstalledDrivers = await _driverService.GetInstalledDriversAsync();

            var (matched, oldCount) = await _driverService.FindUpdatesForOldDriversAsync(_allInstalledDrivers);

            // Merge matched driver updates into _allUpdates (replace/add by UpdateId)
            var existingIds = _allUpdates.Select(u => u.UpdateId).ToHashSet();
            foreach (var m in matched)
            {
                m.PropertyChanged += (_, _) => UpdateSelectionCounters();
                if (!existingIds.Contains(m.UpdateId))
                {
                    _allUpdates.Insert(0, m);
                }
                else
                {
                    var existing = _allUpdates.First(x => x.UpdateId == m.UpdateId);
                    existing.CurrentVersion = m.CurrentVersion;
                    existing.NewVersion = m.NewVersion;
                    existing.Source = m.Source;
                    existing.IsSelected = true;
                }
            }

            _updateCategoryFilter = "Sürücü";
            ApplyUpdateFilter();
            UpdateDashboardKpisAndHealth();

            var summary = matched.Count > 0
                ? $"{oldCount} eski/uyarılı sürücü incelendi ve {matched.Count} resmi güncel sürücü bulundu!\n\nBulunan sürücüler otomatik seçildi; 'Seçilenleri Kur' düğmesine basarak hemen güncelleyebilirsiniz."
                : $"{oldCount} eski tarihli sürücü incelendi. Windows Update üzerinde şu an daha yeni bir sürücü paketi bulunmuyor.\n\nDilerseniz alt listeden herhangi bir sürücüyü seçip 'Katalogda Güncel Ara' ile doğrudan Microsoft Update Kataloğunda Donanım Kimliğiyle arama yapabilirsiniz.";

            SetBusy(false, $"Eski sürüm taraması tamamlandı: {matched.Count} güncel sürücü bulundu.");
            System.Windows.MessageBox.Show(summary, "Eski Sürüm Güncelleyici", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            SetBusy(false, $"Eski sürüm tarama hatası: {ex.Message}");
        }
    }

    private void CopySelectedHardwareId_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledDriversGrid.SelectedItem is not InstalledDriverInfo drv || string.IsNullOrWhiteSpace(drv.HardwareId) || drv.HardwareId == "-")
        {
            System.Windows.MessageBox.Show("Lütfen Donanım Kimliğini (Hardware ID) kopyalamak istediğiniz sürücü satırını seçin.",
                "AegisCore Pro", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        System.Windows.Clipboard.SetText(drv.HardwareId);
        HeaderStatusText.Text = $"Donanım Kimliği kopyalandı: {drv.HardwareId}";
    }

    private void OpenSelectedDriverCatalog_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledDriversGrid.SelectedItem is not InstalledDriverInfo drv)
        {
            System.Windows.MessageBox.Show("Lütfen alt listeden güncelini aramak istediğiniz bir sürücü satırına tıklayın.",
                "AegisCore Pro", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Process.Start(new ProcessStartInfo { FileName = drv.CatalogSearchUrl, UseShellExecute = true });
        _audit.Log("Eski Sürüm Güncelleyici", $"Microsoft Update Kataloğu açıldı: {drv.DeviceName}", "Bilgi", drv.HardwareId);
    }

    // --- DEEP SECURITY & INTRUSION SHIELD HANDLERS ---

    private void RenderSecurityReport(SecurityScanReport report, bool notifyOnCritical)
    {
        _lastSecurityReport = report;
        _securityFindings.Clear();
        foreach (var f in report.Findings) _securityFindings.Add(f);

        _networkConnections.Clear();
        foreach (var c in report.Connections) _networkConnections.Add(c);

        SecurityShieldHeadline.Text = report.RiskSummary;
        SecurityShieldHeadline.Foreground = report.CriticalCount > 0
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113))
            : (report.WarningCount > 0
                ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36))
                : new SolidColorBrush(System.Windows.Media.Color.FromRgb(74, 222, 128)));

        SecurityShieldMetrics.Text =
            $"Son tarama ({report.ScannedAt:HH:mm:ss}) — Süreç: {report.CheckedProcesses} | Çekirdek Sürücüsü: {report.CheckedDrivers} | " +
            $"Başlangıç: {report.CheckedStartupItems} | WMI Aboneliği: {report.CheckedWmiSubscriptions} | TCP Bağlantı: {report.CheckedConnections}";

        LiveConnectionsCountText.Text = $"{report.Connections.Count} aktif dış / izlenen bağlantı";

        var alertCount = report.CriticalCount + report.WarningCount;
        NavSecurityBadge.Visibility = alertCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        NavSecurityBadgeText.Text = alertCount.ToString();

        if (notifyOnCritical && report.CriticalCount > 0 && _settings.NotifyOnUpdates)
        {
            _trayIcon?.ShowBalloonTip(
                6000,
                "AegisCore Pro — Güvenlik & Sızma Uyarısı",
                $"{report.CriticalCount} kritik/yüksek güvenlik anomalisi tespit edildi! İncelemek için tıklayın.",
                Forms.ToolTipIcon.Warning);
        }
    }

    private async Task RunSecurityShieldScanAsync(bool isBackground)
    {
        if (_isBusy) return;
        if (!isBackground) SetBusy(true, "Derin sızma, çekirdek sürücü, WMI kalıcılık ve ağ taraması yapılıyor...");
        try
        {
            var report = await _securityShield.RunDeepSecurityScanAsync();
            RenderSecurityReport(report, isBackground);
            if (!isBackground) SetBusy(false, $"Güvenlik kalkanı taraması tamamlandı: {report.RiskSummary}");
        }
        catch (Exception ex)
        {
            if (!isBackground) SetBusy(false, $"Güvenlik taraması hatası: {ex.Message}");
        }
    }

    private async void RunDeepSecurityScan_Click(object sender, RoutedEventArgs e) => await RunSecurityShieldScanAsync(false);

    private async void DefenderQuickScan_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Windows Defender imzaları güncelleniyor ve çekirdek hızlı taraması başlatılıyor...");
        var (ok, msg) = await _securityShield.TriggerDefenderQuickScanAsync();
        SetBusy(false, ok ? "Windows Defender hızlı taraması tamamlandı." : "Defender taraması başlatılamadı.");
        System.Windows.MessageBox.Show(msg, "AegisCore Pro — Defender Entegrasyonu", MessageBoxButton.OK,
            ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void KillSelectedFindingProcess_Click(object sender, RoutedEventArgs e)
    {
        if (SecurityFindingsGrid.SelectedItem is not SecurityFinding finding || !finding.ProcessId.HasValue)
        {
            System.Windows.MessageBox.Show("Lütfen çalışan bir sürece (PID) bağlı bir bulgu satırı seçin.",
                "AegisCore Pro", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            $"'{finding.Target}' (PID: {finding.ProcessId}) sürecini sonlandırmak istediğinize emin misiniz?\n\nYol: {finding.PathOrDetail}",
            "Şüpheli Süreci Sonlandır",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        if (_securityShield.TerminateProcessSafely(finding.ProcessId.Value, finding.Target))
        {
            System.Windows.MessageBox.Show($"'{finding.Target}' süreci başarıyla sonlandırıldı.", "AegisCore Pro", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            System.Windows.MessageBox.Show("Süreç sonlandırılamadı (zaten kapanmış veya Yönetici izni gerekiyor olabilir).",
                "AegisCore Pro", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void VendorLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string url && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            _audit.Log("Üretici Desteği", "Resmi üretici sürücü sayfası açıldı", "Bilgi", url);
        }
    }

    private async void CreateRestorePoint_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (!SafeCommandRunner.IsAdministrator())
        {
            PromptElevation("Windows Sistem Geri Yükleme Noktası oluşturmak için Yönetici izni gerekir.");
            return;
        }

        SetBusy(true, "Windows Sistem Geri Yükleme Noktası oluşturuluyor...");
        var (ok, msg) = await _vaultService.CreateSystemRestorePointAsync();
        SetBusy(false, ok ? "Sistem Geri Yükleme Noktası oluşturuldu." : "Geri yükleme noktası oluşturulamadı.");
        System.Windows.MessageBox.Show(msg, "DriverGuard Pro", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async void RefreshSystemButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Sistem ve donanım bilgileri yenileniyor...");
        _currentOverview = await _systemInspector.InspectAsync();
        RenderSystemOverview(_currentOverview);
        UpdateDashboardKpisAndHealth();
        SetBusy(false, "Donanım bilgileri güncellendi.");
    }

    private string BuildTextReport()
    {
        var o = _currentOverview;
        var sb = new StringBuilder();
        sb.AppendLine("============================================================");
        sb.AppendLine($"  DriverGuard Pro — Sistem & Sürücü Raporu ({DateTime.Now:dd.MM.yyyy HH:mm})");
        sb.AppendLine("============================================================");
        sb.AppendLine($"Bilgisayar   : {o.Manufacturer} {o.Model} ({o.ComputerName})");
        sb.AppendLine($"Seri No      : {o.SerialNumber}");
        sb.AppendLine($"İşletim Sist.: {o.OsName} {o.OsDisplayVersion} (Build {o.OsBuild}, {o.OsArchitecture})");
        sb.AppendLine($"İşlemci      : {o.CpuName} ({o.CpuCores}C/{o.CpuLogicalProcessors}T, Yük: %{o.CpuLoadPercent})");
        sb.AppendLine($"Anakart/BIOS : {o.MotherboardManufacturer} {o.MotherboardProduct} | BIOS {o.BiosVersion} ({o.BiosDate})");
        sb.AppendLine($"RAM          : {o.UsedRamGb:F1} / {o.TotalRamGb:F1} GB (%{o.RamUsagePercent})");
        sb.AppendLine($"Güvenlik     : Defender={o.DefenderStatus} | Firewall={o.FirewallStatus} | SecureBoot={o.SecureBootStatus} | TPM={o.TpmStatus}");
        sb.AppendLine($"Özet         : {_allInstalledDrivers.Count} sürücü | {_allUpdates.Count} bekleyen güncelleme | {_allStorePackages.Count(p => p.IsSafeCandidate)} eski/kullanılmayan OEM");
        if (o.HardwareHealthItems.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("--- Donanım Sağlık Yüzdeleri (%) ---");
            foreach (var h in o.HardwareHealthItems)
            {
                sb.AppendLine($"• {h.ComponentType} ({h.ModelName}): %{h.HealthPercent} [{h.HealthLabel}] — {h.Diagnostics}");
            }
        }
        return sb.ToString();
    }

    private void CopySystemReport_Click(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(BuildTextReport());
        System.Windows.MessageBox.Show("Sistem raporu panoya kopyalandı.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ExportFullReport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Sistem Raporunu Kaydet",
            Filter = "Metin Dosyası (*.txt)|*.txt",
            FileName = $"DriverGuard_Rapor_{DateTime.Now:yyyyMMdd_HHmm}.txt"
        };
        if (dlg.ShowDialog() == true)
        {
            File.WriteAllText(dlg.FileName, BuildTextReport(), Encoding.UTF8);
            _audit.Log("Rapor", "Sistem raporu dışa aktarıldı", "Başarılı", dlg.FileName);
            System.Windows.MessageBox.Show("Rapor başarıyla kaydedildi.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ExportDriversCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Yüklü Sürücüleri CSV Olarak Kaydet",
            Filter = "CSV Dosyası (*.csv)|*.csv",
            FileName = $"DriverGuard_Suruculer_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dlg.ShowDialog() == true)
        {
            var sb = new StringBuilder();
            sb.AppendLine("AygitAdi;Sinif;Saglayici;Surum;Tarih;INF;Imza;Durum");
            foreach (var d in _allInstalledDrivers)
            {
                sb.AppendLine($"\"{d.DeviceName}\";\"{d.DeviceClass}\";\"{d.Provider}\";\"{d.Version}\";\"{d.DriverDate}\";\"{d.InfName}\";\"{d.SignedText}\";\"{d.StatusText}\"");
            }
            File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
            _audit.Log("Rapor", "Yüklü sürücü listesi CSV olarak kaydedildi", "Başarılı", dlg.FileName);
            System.Windows.MessageBox.Show("Sürücü listesi CSV olarak kaydedildi.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ExportAuditLog_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Güvenlik Denetim Günlüğünü Kaydet",
            Filter = "Metin Dosyası (*.txt)|*.txt",
            FileName = $"DriverGuard_Denetim_{DateTime.Now:yyyyMMdd_HHmm}.txt"
        };
        if (dlg.ShowDialog() == true)
        {
            var lines = _audit.Entries.Select(x => $"[{x.Timestamp:yyyy-MM-dd HH:mm:ss}] [{x.Category}] [{x.Status}] {x.Action} — {x.Details}");
            File.WriteAllLines(dlg.FileName, lines, Encoding.UTF8);
            System.Windows.MessageBox.Show("Denetim günlüğü kaydedildi.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    // --- UPDATES BULK ACTIONS & FILTERS ---

    private void UpdatesSelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var u in _visibleUpdates) u.IsSelected = true;
        UpdateSelectionCounters();
    }

    private void UpdatesSelectDriversOnly_Click(object sender, RoutedEventArgs e)
    {
        foreach (var u in _allUpdates) u.IsSelected = u.Category == "Sürücü";
        UpdateSelectionCounters();
    }

    private void UpdatesClearSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var u in _allUpdates) u.IsSelected = false;
        UpdateSelectionCounters();
    }

    private void UpdateFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag)
        {
            _updateCategoryFilter = tag;
            ApplyUpdateFilter();
        }
    }

    private void DriverFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag)
        {
            _driverStatusFilter = tag;
            ApplyDriverSearchAndFilter();
        }
    }

    private void DriverSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyDriverSearchAndFilter();

    private async void ScanUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Resmi Windows Update sürücü ve sistem güncellemeleri taranıyor...");
        _allUpdates = await _driverService.ScanUpdatesAsync(_settings.IncludeAppUpdates);
        foreach (var u in _allUpdates) u.PropertyChanged += (_, _) => UpdateSelectionCounters();
        ApplyUpdateFilter();
        UpdatesSummaryText.Text = _allUpdates.Count == 0
            ? "Bekleyen güncelleme bulunamadı."
            : $"{_allUpdates.Count} güncelleme bulundu.";
        UpdateDashboardKpisAndHealth();
        SetBusy(false, "Güncelleme taraması tamamlandı.");
    }

    private async void InstallSelectedUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _allUpdates.Where(u => u.IsSelected).ToList();
        if (selected.Count == 0)
        {
            System.Windows.MessageBox.Show("Lütfen kurmak istediğiniz en az bir güncelleme seçin.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (selected.Any(u => u.Category is "Sürücü" or "Windows") && !SafeCommandRunner.IsAdministrator())
        {
            PromptElevation("Resmi Windows Update sürücü/sistem güncellemelerini kurmak için Yönetici izni gerekir.");
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            $"Seçili {selected.Count} güncelleme resmi kaynaklardan kurulacak:\n\n" +
            string.Join("\n", selected.Take(8).Select(s => $"• [{s.Category}] {s.Title}")) +
            (selected.Count > 8 ? $"\n... ve {selected.Count - 8} adet daha" : "") +
            "\n\nDevam etmek istiyor musunuz?",
            "Güncelleme Kurulum Onayı",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        // Automatic Pre-Install Safety: Create Windows System Restore Point if checked
        if (ChkAutoRestoreBeforeInstall.IsChecked == true && SafeCommandRunner.IsAdministrator())
        {
            InstallTrackerPanel.Visibility = Visibility.Visible;
            InstallActiveItemText.Text = "Güvenlik Adımı: Kurulum öncesi Windows Geri Yükleme Noktası oluşturuluyor...";
            InstallNextQueueText.Text = "Sorun olursa tek tıkla geri dönebilmeniz için sistem korunuyor.";
            InstallProgressBar.Value = 1;
            InstallPercentText.Text = "%1";
            await _vaultService.CreateSystemRestorePointAsync();
        }

        _installCts?.Cancel();
        _installCts = new CancellationTokenSource();
        _pauseController = new PauseController();
        PauseInstallButton.Content = "Duraklat";

        InstallTrackerPanel.Visibility = Visibility.Visible;
        InstallProgressBar.Value = 2;
        InstallPercentText.Text = "%2";
        InstallEtaText.Text = "Hazırlanıyor...";
        InstallActiveItemText.Text = $"Başlatılıyor (1/{selected.Count}): {selected[0].Title}";
        InstallNextQueueText.Text = selected.Count > 1 ? $"Sırada: {selected[1].Title}" : "Sırada başka paket yok";

        var progress = new Progress<UpdateInstallProgress>(p =>
        {
            InstallProgressBar.Value = p.OverallPercent;
            InstallPercentText.Text = $"%{p.OverallPercent}";
            InstallEtaText.Text = p.EtaText;
            InstallActiveItemText.Text = $"{p.Stage} ({p.CurrentIndex}/{p.TotalCount}): {p.CurrentItemTitle}";
            InstallNextQueueText.Text = p.NextItemsText;
            HeaderStatusText.Text = $"[{p.OverallPercent}%] {p.Stage} ({p.CurrentIndex}/{p.TotalCount}): {p.CurrentItemTitle} — {p.EtaText}";
        });

        SetBusy(true, $"{selected.Count} güncelleme sırayla indiriliyor ve kuruluyor...");
        var result = await _driverService.InstallUpdatesAsync(selected, progress, _pauseController, _installCts.Token);
        InstallTrackerPanel.Visibility = Visibility.Collapsed;
        SetBusy(false, $"Kurulum tamamlandı — Başarılı: {result.Succeeded}, Hatalı: {result.Failed}.");

        // Record persistent Update History
        var histEntries = selected.Select(s => new UpdateHistoryEntry
        {
            InstalledAt = DateTime.Now,
            Title = s.Title,
            Category = s.Category,
            OldVersion = s.CurrentVersion,
            NewVersion = s.NewVersion,
            Status = s.InstallStatus,
            Note = string.IsNullOrWhiteSpace(s.FailureReason) ? s.Source : $"{s.FailureReason} → {s.RecommendedAction}"
        }).ToList();
        _vaultService.AppendUpdateHistory(histEntries);
        UpdateHistoryGrid.ItemsSource = _vaultService.LoadUpdateHistory();

        // Send Windows Desktop Notification with exact next-step guidance
        _trayIcon?.ShowBalloonTip(
            7000,
            result.Failed > 0
                ? $"AegisCore Pro — {result.Failed} Güncelleme Kurulamadı"
                : "AegisCore Pro — Güncellemeler Tamamlandı",
            result.NotificationText,
            result.Failed > 0 ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

        if (result.Failed > 0)
        {
            var openPrompt = System.Windows.MessageBox.Show(
                result.SummaryMessage +
                $"\n\nGüncellenemeyen {result.Failed} öğenin en güncel sürümünü doğrudan resmi web sitelerinden indirmeniz için sayfaları şimdi tarayıcıda açmak ister misiniz?",
                "AegisCore Pro — Kurulum Sonucu & Resmi İndirme Yönlendirmesi",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (openPrompt == MessageBoxResult.Yes)
            {
                var urls = result.Failures
                    .Select(f => f.OfficialDownloadUrl)
                    .Where(u => !string.IsNullOrWhiteSpace(u) && u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(5)
                    .ToList();

                foreach (var url in urls)
                {
                    Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
                }
                _audit.Log("Resmi İndirme", $"{urls.Count} resmi üretici/uygulama indirme sayfası tarayıcıda açıldı", "Bilgi");
            }
        }
        else
        {
            System.Windows.MessageBox.Show(
                result.SummaryMessage,
                "AegisCore Pro — Kurulum Sonucu",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            await RunFullScanAsync(false);
        }
    }

    private async void OpenFailedOrSelectedOfficialSite_Click(object sender, RoutedEventArgs e)
    {
        var targets = new List<UpdateCandidate>();
        if (UpdatesGrid.SelectedItem is UpdateCandidate focused)
        {
            targets.Add(focused);
        }
        else
        {
            // Prefer failed items first; if none failed, use checked items
            var failedItems = _allUpdates.Where(u => u.InstallStatus.Contains("Hata", StringComparison.OrdinalIgnoreCase)).ToList();
            targets = failedItems.Count > 0 ? failedItems : _allUpdates.Where(u => u.IsSelected).ToList();
        }

        if (targets.Count == 0)
        {
            System.Windows.MessageBox.Show("Lütfen resmi indirme sayfasını açmak istediğiniz bir güncelleme satırını seçin.",
                "AegisCore Pro", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        HeaderStatusText.Text = "Resmi üretici/uygulama indirme bağlantıları çözümleniyor...";
        var openedUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in targets.Take(5))
        {
            var url = await _driverService.ResolveOfficialDownloadUrlAsync(item);
            item.OfficialDownloadUrl = url;
            if (!string.IsNullOrWhiteSpace(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && openedUrls.Add(url))
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
        }

        HeaderStatusText.Text = $"{openedUrls.Count} resmi indirme sayfası tarayıcıda açıldı.";
        _audit.Log("Resmi İndirme", $"{openedUrls.Count} resmi kaynak tarayıcıda açıldı", "Başarılı", string.Join(" | ", openedUrls));
    }

    private void PauseResumeInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_pauseController == null) return;
        if (_pauseController.IsPaused)
        {
            _pauseController.Resume();
            PauseInstallButton.Content = "Duraklat";
            InstallEtaText.Text = "Devam ediliyor...";
            HeaderStatusText.Text = "Güncelleme kuyruğu devam ettiriliyor...";
        }
        else
        {
            _pauseController.Pause();
            PauseInstallButton.Content = "Devam Et";
            InstallEtaText.Text = "Mevcut adım bitince duraklatılacak...";
            HeaderStatusText.Text = "Güncelleme kuyruğu duraklatılıyor...";
        }
    }

    private void CancelInstall_Click(object sender, RoutedEventArgs e)
    {
        _pauseController?.Resume();
        _installCts?.Cancel();
        InstallEtaText.Text = "İptal ediliyor...";
    }

    // --- LIVE PROCESS & RESOURCE MONITOR + 1-CLICK BLOATWARE CLOSER ---

    private async Task RefreshProcessListAsync()
    {
        var q = ProcessSearchBox.Text?.Trim() ?? "";
        var list = await _processMonitor.SampleProcessesAsync(_processSortBy, q);
        ProcessesGrid.ItemsSource = list;

        var bloatCount = list.Count(x => x.IsBloatware);
        var bloatRamMb = list.Where(x => x.IsBloatware).Sum(x => x.RamMb);
        ProcessMonitorSummary.Text = bloatCount > 0
            ? $"Toplam {list.Count} aktif süreç listelendi — {bloatCount} gereksiz arka plan uygulaması tespit edildi (~{bloatRamMb:F0} MB RAM tüketiyor)."
            : $"Toplam {list.Count} aktif süreç anlık izleniyor — gereksiz Windows arka plan uygulaması tespit edilmedi.";

        HighlightProcessSortPills();
    }

    private void HighlightProcessSortPills()
    {
        var activeBg = ResBrush("BgAccentSubtle");
        var activeBorder = ResBrush("AccentBlue");
        var normalBg = ResBrush("BgSurface");
        var normalBorder = ResBrush("BorderSubtle");

        void StylePill(System.Windows.Controls.Button b, bool active)
        {
            b.Background = active ? activeBg : normalBg;
            b.BorderBrush = active ? activeBorder : normalBorder;
        }

        StylePill(SortProcRam, _processSortBy == "RAM");
        StylePill(SortProcCpu, _processSortBy == "CPU");
        StylePill(SortProcIo, _processSortBy == "IO");
        StylePill(SortProcBloat, _processSortBy == "Bloat");
    }

    private async void ProcessSort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag)
        {
            _processSortBy = tag;
            await RefreshProcessListAsync();
        }
    }

    private async void ProcessSearchBox_TextChanged(object sender, TextChangedEventArgs e) => await RefreshProcessListAsync();

    private async void CloseSelectedProcess_Click(object sender, RoutedEventArgs e)
    {
        if (ProcessesGrid.SelectedItem is not ProcessUsageItem item)
        {
            System.Windows.MessageBox.Show("Lütfen kapatmak istediğiniz uygulamayı listeden seçin.", "AegisCore Pro", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            $"'{item.ProcessName}' (PID: {item.ProcessId}, RAM: {item.RamText}) uygulamasını kapatmak istediğinize emin misiniz?",
            "Uygulamayı Kapat", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var (ok, msg) = _processMonitor.CloseProcessSafely(item);
        HeaderStatusText.Text = msg;
        if (!ok) System.Windows.MessageBox.Show(msg, "AegisCore Pro", MessageBoxButton.OK, MessageBoxImage.Warning);
        await RefreshProcessListAsync();
    }

    private async void CloseUnnecessaryApps_Click(object sender, RoutedEventArgs e)
    {
        CloseBloatButton.IsEnabled = false;
        HeaderStatusText.Text = "Gereksiz Windows arka plan uygulamaları kapatılıyor ve RAM rahatlatılıyor...";
        try
        {
            var res = await _processMonitor.CloseUnnecessaryWindowsAppsAsync();
            HeaderStatusText.Text = res.Message;
            _trayIcon?.ShowBalloonTip(5000, "AegisCore Pro — Turbo Hızlandırma", res.Message, Forms.ToolTipIcon.Info);
            System.Windows.MessageBox.Show(res.Message, "Tek Tuşla Turbo Hızlandırma", MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshProcessListAsync();
        }
        finally
        {
            CloseBloatButton.IsEnabled = true;
        }
    }

    // --- MAINTENANCE, STARTUP & NETWORK TOOLS HANDLERS ---

    private async void ScanTempFiles_Click(object sender, RoutedEventArgs e)
    {
        TempCleanSummaryText.Text = "Kullanıcı geçici dosyaları (%TEMP%) taranıyor...";
        var res = await _toolsService.ScanTempFilesAsync();
        TempCleanSummaryText.Text = $"Temizlenebilir güvenli geçici dosya: {res.UserTempMb:F1} MB ({res.UserTempFiles} dosya). Sistem dosyalarına dokunulmaz.";
    }

    private async void CleanTempFiles_Click(object sender, RoutedEventArgs e)
    {
        var confirm = System.Windows.MessageBox.Show(
            "Kullanıcı geçici klasöründeki (%TEMP%) kullanımda olmayan eski dosyalar güvenle temizlenecek. Devam edilsin mi?",
            "Önbellek Temizliği Onayı", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        TempCleanSummaryText.Text = "Güvenli temizlik yapılıyor...";
        var (freedMb, deleted) = await _toolsService.CleanUserTempSafeAsync();
        TempCleanSummaryText.Text = $"Temizlik tamamlandı: {freedMb:F1} MB alan açıldı ({deleted} geçici dosya silindi).";
    }

    private async void TestPing_Click(object sender, RoutedEventArgs e)
    {
        ToolsResultText.Text = "DNS gecikme testi yapılıyor...";
        ToolsResultText.Text = await _toolsService.TestNetworkPingAsync();
    }

    private async void FlushDns_Click(object sender, RoutedEventArgs e)
    {
        var (_, msg) = await _toolsService.FlushDnsAsync();
        ToolsResultText.Text = msg;
    }

    private async void SfcVerifyOnly_Click(object sender, RoutedEventArgs e)
    {
        if (!SafeCommandRunner.IsAdministrator())
        {
            PromptElevation("Resmi Windows bütünlük doğrulaması (sfc /verifyonly) için Yönetici izni gerekir.");
            return;
        }
        SetBusy(true, "Windows sistem dosyalarının bütünlüğü salt-okunur doğrulanıyor (sfc /verifyonly)...");
        var (ok, msg) = await _toolsService.RunSfcVerifyOnlyAsync();
        SetBusy(false, "Windows bütünlük doğrulaması tamamlandı.");
        ToolsResultText.Text = ok ? "Doğrulama tamamlandı (detay pencerede)." : "Doğrulama tamamlanamadı.";
        System.Windows.MessageBox.Show(msg, "Windows Sistem Bütünlüğü (SFC)", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void RefreshStartupApps_Click(object sender, RoutedEventArgs e)
    {
        StartupAppsGrid.ItemsSource = _toolsService.GetStartupApps();
    }

    private void ToggleStartupApp_Click(object sender, RoutedEventArgs e)
    {
        if (StartupAppsGrid.SelectedItem is not StartupAppItem item)
        {
            System.Windows.MessageBox.Show("Lütfen açmak veya kapatmak istediğiniz başlangıç uygulamasını seçin.", "AegisCore Pro", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var (ok, msg) = _toolsService.ToggleStartupApp(item);
        StartupAppsGrid.ItemsSource = _toolsService.GetStartupApps();
        System.Windows.MessageBox.Show(msg, "Başlangıç Yöneticisi", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    // --- DRIVER STORE CLEANUP BULK ACTIONS & FILTERS ---

    private void StoreFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag)
        {
            _storeStatusFilter = tag;
            ApplyStoreSearchAndFilter();
        }
    }

    private void StoreSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyStoreSearchAndFilter();

    private void SelectAllCleanable_Click(object sender, RoutedEventArgs e)
    {
        int count = 0;
        foreach (var pkg in _visibleStorePackages)
        {
            if (pkg.IsSafeCandidate)
            {
                pkg.IsSelected = true;
                count++;
            }
        }
        if (count == 0)
            System.Windows.MessageBox.Show("Mevcut görünümde temizlenebilir eski/kullanılmayan paket bulunamadı.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void SelectOldDrivers_Click(object sender, RoutedEventArgs e)
    {
        int count = 0;
        foreach (var pkg in _allStorePackages)
        {
            pkg.IsSelected = pkg.Usage == DriverPackageUsage.SupersededOld;
            if (pkg.IsSelected) count++;
        }
        if (count == 0)
            System.Windows.MessageBox.Show("Yerine yenisi geçmiş eski sürücü paketi bulunamadı.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ClearStoreSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var pkg in _allStorePackages) pkg.IsSelected = false;
    }

    private async void ScanDriverStore_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Windows Sürücü Deposu (OEM paketleri) taranıyor...");
        if (_allInstalledDrivers.Count == 0)
            _allInstalledDrivers = await _driverService.GetInstalledDriversAsync();

        _allStorePackages = await _driverService.AnalyzeDriverStoreAsync(_allInstalledDrivers);
        ApplyStoreSearchAndFilter();
        UpdateDashboardKpisAndHealth();
        SetBusy(false, $"{_allStorePackages.Count} OEM sürücü paketi analiz edildi.");
    }

    private async void RemoveSelectedDrivers_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _allStorePackages.Where(p => p.IsSelected && p.IsSafeCandidate).ToList();
        if (selected.Count == 0)
        {
            System.Windows.MessageBox.Show("Lütfen kaldırılacak en az bir eski veya kullanılmayan sürücü paketi seçin.\n(Aktif sürücüler koruma altındadır ve seçilemez.)",
                "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!SafeCommandRunner.IsAdministrator())
        {
            PromptElevation("Eski sürücü paketlerini yedekleyip kaldırmak için Yönetici izni gerekir.");
            return;
        }

        var listPreview = string.Join("\n", selected.Take(10).Select(p =>
            $"• {p.PublishedName} ({p.OriginalName}) — v{p.DriverVersion} [{p.UsageLabel}]"));
        if (selected.Count > 10) listPreview += $"\n... ve {selected.Count - 10} paket daha";

        var confirm = System.Windows.MessageBox.Show(
            $"Aşağıdaki {selected.Count} eski/kullanılmayan sürücü paketi kaldırılacak:\n\n{listPreview}\n\n" +
            "GÜVENLİK GARANTİSİ:\n" +
            "• Her paket silinmeden ÖNCE Yedekleme Kasasına kaydedilecektir.\n" +
            "• Yedek alınamazsa silme işlemi otomatik iptal edilir.\n" +
            "• Sorun yaşarsanız Yedekleme Kasasından tek tıkla geri yükleyebilirsiniz.\n\n" +
            "Onaylıyor musunuz?",
            "Eski Sürücü Kaldırma Onayı",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true, $"{selected.Count} sürücü paketi yedekleniyor ve kaldırılıyor...");
        int removed = 0;
        var errors = new List<string>();
        foreach (var pkg in selected)
        {
            var (ok, msg) = await _vaultService.BackupAndRemoveOldDriverAsync(pkg);
            if (ok) removed++;
            else errors.Add($"{pkg.PublishedName}: {msg}");
        }

        LoadBackupsIntoUi();
        _allStorePackages = await _driverService.AnalyzeDriverStoreAsync(_allInstalledDrivers);
        ApplyStoreSearchAndFilter();
        UpdateDashboardKpisAndHealth();
        SetBusy(false, $"Temizlik tamamlandı: {removed}/{selected.Count} paket yedeklenerek kaldırıldı.");

        var summary = $"{removed} sürücü paketi başarıyla yedeklendi ve kaldırıldı.";
        if (errors.Count > 0)
            summary += "\n\nKaldırılamayanlar:\n" + string.Join("\n", errors.Take(5));

        System.Windows.MessageBox.Show(summary, "DriverGuard Pro Temizlik Sonucu", MessageBoxButton.OK,
            errors.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    // --- BACKUP VAULT BULK ACTIONS ---

    private void VaultSelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var b in _backups) b.IsSelected = true;
    }

    private void VaultClearSelection_Click(object sender, RoutedEventArgs e)
    {
        foreach (var b in _backups) b.IsSelected = false;
    }

    private async void BackupAllOem_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var activeOems = _allStorePackages.Where(p => p.Usage == DriverPackageUsage.Active).ToList();
        if (activeOems.Count == 0)
        {
            System.Windows.MessageBox.Show("Yedeklenecek aktif OEM sürücü paketi bulunamadı. Önce tarama yapın.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            $"Sistemdeki {activeOems.Count} aktif üçüncü parti sürücü paketi Yedekleme Kasasına kopyalanacak. Devam edilsin mi?",
            "Tam Sürücü Yedeği",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true, $"{activeOems.Count} aktif sürücü yedekleniyor...");
        int okCount = 0;
        foreach (var pkg in activeOems)
        {
            var (ok, _, _) = await _vaultService.BackupDriverPackageAsync(pkg, "Kullanıcı tarafından tam sürücü yedeği");
            if (ok) okCount++;
        }

        LoadBackupsIntoUi();
        SetBusy(false, $"{okCount}/{activeOems.Count} sürücü Yedekleme Kasasına kaydedildi.");
        System.Windows.MessageBox.Show($"{okCount} sürücü başarıyla Yedekleme Kasasına kaydedildi.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void RestoreSelectedBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var targets = _backups.Where(b => b.IsSelected).ToList();
        if (targets.Count == 0 && VaultGrid.SelectedItem is BackupRecord single)
            targets.Add(single);

        if (targets.Count == 0)
        {
            System.Windows.MessageBox.Show("Lütfen geri yüklemek istediğiniz en az bir yedek seçin.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!SafeCommandRunner.IsAdministrator())
        {
            PromptElevation("Yedekten sürücü geri yüklemek için Yönetici izni gerekir.");
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            $"Seçili {targets.Count} yedek sürücü sisteme tekrar kurulacak:\n\n" +
            string.Join("\n", targets.Take(8).Select(r => $"• {r.OriginalName} ({r.PublishedName}) — v{r.DriverVersion}")) +
            "\n\nGeri yüklemeyi onaylıyor musunuz?",
            "Sürücü Geri Yükleme Onayı",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true, $"{targets.Count} sürücü yedekten geri yükleniyor...");
        int restored = 0;
        var errs = new List<string>();
        foreach (var rec in targets)
        {
            var (ok, msg) = await _vaultService.RestoreBackupAsync(rec);
            if (ok) restored++;
            else errs.Add(msg);
        }

        SetBusy(false, $"{restored}/{targets.Count} sürücü geri yüklendi.");
        var resultMsg = $"{restored} sürücü başarıyla geri yüklendi." + (errs.Count > 0 ? "\n\nHatalar:\n" + string.Join("\n", errs.Take(4)) : "");
        System.Windows.MessageBox.Show(resultMsg, "DriverGuard Pro Geri Yükleme", MessageBoxButton.OK,
            errs.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    private void DeleteSelectedBackup_Click(object sender, RoutedEventArgs e)
    {
        var targets = _backups.Where(b => b.IsSelected).ToList();
        if (targets.Count == 0 && VaultGrid.SelectedItem is BackupRecord single)
            targets.Add(single);

        if (targets.Count == 0)
        {
            System.Windows.MessageBox.Show("Lütfen silmek istediğiniz yedek kayıtlarını seçin.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = System.Windows.MessageBox.Show(
            $"Seçili {targets.Count} yedeği kasadan kalıcı olarak silmek istiyor musunuz?",
            "Yedekleri Sil",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes) return;

        foreach (var rec in targets)
            _vaultService.DeleteBackupRecord(rec);

        LoadBackupsIntoUi();
    }

    private void OpenVaultFolder_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = _vaultService.VaultRootPath,
            UseShellExecute = true
        });
    }

    private async void ExportOfflinePack_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        using var dlg = new Forms.FolderBrowserDialog
        {
            Description = "Çevrimdışı sürücü paketinin kaydedileceği klasörü (veya USB sürücüyü) seçin",
            UseDescriptionForTitle = true
        };
        if (dlg.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath)) return;

        var packDir = Path.Combine(dlg.SelectedPath, $"AegisCore_Cevrimdisi_Suruculer_{DateTime.Now:yyyyMMdd}");
        SetBusy(true, "Tüm aktif sürücüler çevrimdışı pakete dışa aktarılıyor...");
        var (ok, _, msg) = await _vaultService.ExportOfflineDriverPackAsync(packDir);
        SetBusy(false, ok ? "Çevrimdışı sürücü paketi hazırlandı." : "Çevrimdışı paket oluşturulamadı.");
        System.Windows.MessageBox.Show(msg, "AegisCore Pro — Çevrimdışı Sürücü Paketi", MessageBoxButton.OK,
            ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async void InstallOfflineFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (!SafeCommandRunner.IsAdministrator())
        {
            PromptElevation("Çevrimdışı klasörden sürücü kurmak için Yönetici izni gerekir.");
            return;
        }

        using var dlg = new Forms.FolderBrowserDialog
        {
            Description = "İçinde .inf sürücü dosyaları bulunan çevrimdışı klasörü seçin",
            UseDescriptionForTitle = true
        };
        if (dlg.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath)) return;

        var confirm = System.Windows.MessageBox.Show(
            $"Seçilen klasördeki tüm uyumlu .inf sürücü paketleri internetsiz olarak kurulacak:\n\n{dlg.SelectedPath}\n\nDevam edilsin mi?",
            "Çevrimdışı Sürücü Kurulum Onayı", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true, "Çevrimdışı klasörden sürücüler kuruluyor...");
        var (ok, msg) = await _vaultService.InstallOfflineDriverFolderAsync(dlg.SelectedPath);
        SetBusy(false, ok ? "Çevrimdışı sürücü kurulumu tamamlandı." : "Çevrimdışı kurulum tamamlandı (uyarılı).");
        System.Windows.MessageBox.Show(msg, "AegisCore Pro — Çevrimdışı Kurulum", MessageBoxButton.OK,
            ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoMonitorEnabled = ChkAutoMonitor.IsChecked == true;
        _settings.MinimizeToTray = ChkMinimizeTray.IsChecked == true;
        _settings.NotifyOnUpdates = ChkNotifications.IsChecked == true;
        _settings.IncludeAppUpdates = ChkIncludeApps.IsChecked == true;
        _settings.StartWithWindows = ChkStartWithWindows.IsChecked == true;

        _toolsService.SetStartWithWindows(_settings.StartWithWindows);
        ApplyCurrentThemeAndRefresh();

        if (CmbInterval.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var mins))
            _settings.CheckIntervalMinutes = mins;

        _settingsService.Save(_settings);
        ConfigureMonitorTimer();
        _audit.Log("Ayarlar", "İzleme ve bildirim ayarları kaydedildi", "Başarılı",
            $"Otomatik İzleme: {_settings.AutoMonitorEnabled}, Sıklık: {_settings.CheckIntervalMinutes} dk");

        System.Windows.MessageBox.Show("Ayarlar kaydedildi ve sürekli izleme güncellendi.", "DriverGuard Pro", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async Task CheckForAppUpdateAsync(bool manual)
    {
        var rel = await _appUpdater.CheckForAppUpdateAsync();
        if (rel != null)
        {
            _pendingAppRelease = rel;
            AppUpdateBannerText.Text = $"Yeni AegisCore Pro sürümü yayınlandı: {rel.TagName} (Mevcut: {AppUpdaterService.CurrentVersionText}) — Tek tıkla güncelleyin!";
            AppUpdateBanner.Visibility = Visibility.Visible;
            if (_settings.NotifyOnUpdates)
            {
                _trayIcon?.ShowBalloonTip(
                    6000,
                    $"AegisCore Pro {rel.TagName} Yayında!",
                    "Yeni sürümü hemen indirmek için AegisCore Pro penceresindeki 'Şimdi Güncelle' düğmesine basın.",
                    Forms.ToolTipIcon.Info);
            }
        }
        else if (manual)
        {
            System.Windows.MessageBox.Show(
                $"AegisCore Pro güncel! Şu an en son sürümü ({AppUpdaterService.CurrentVersionText}) kullanıyorsunuz.",
                "AegisCore Pro Güncelleyici", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void CheckAppUpdateManual_Click(object sender, RoutedEventArgs e)
    {
        HeaderStatusText.Text = "GitHub üzerinden yeni AegisCore Pro sürümü kontrol ediliyor...";
        await CheckForAppUpdateAsync(manual: true);
        HeaderStatusText.Text = "Uygulama sürüm kontrolü tamamlandı.";
    }

    private async void ApplyAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingAppRelease == null) return;
        AppUpdateNowButton.IsEnabled = false;
        AppUpdateProgressBar.Visibility = Visibility.Visible;
        AppUpdateBannerText.Text = $"AegisCore Pro {_pendingAppRelease.TagName} indiriliyor...";

        var prog = new Progress<int>(pct =>
        {
            AppUpdateProgressBar.Value = pct;
            AppUpdateBannerText.Text = $"AegisCore Pro {_pendingAppRelease.TagName} indiriliyor... %{pct}";
        });

        var (ok, msg) = await _appUpdater.DownloadAndApplyUpdateAsync(_pendingAppRelease, prog);
        if (ok && !string.IsNullOrWhiteSpace(_pendingAppRelease.ZipDownloadUrl))
        {
            System.Windows.MessageBox.Show(msg, "AegisCore Pro Güncelleme", MessageBoxButton.OK, MessageBoxImage.Information);
            ExitApplication();
        }
        else
        {
            AppUpdateNowButton.IsEnabled = true;
            AppUpdateProgressBar.Visibility = Visibility.Collapsed;
            System.Windows.MessageBox.Show(msg, "AegisCore Pro Güncelleme", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DismissAppUpdateBanner_Click(object sender, RoutedEventArgs e)
    {
        AppUpdateBanner.Visibility = Visibility.Collapsed;
    }

    private void SystemEvents_UserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.Color or UserPreferenceCategory.General)
        {
            Dispatcher.Invoke(ApplyCurrentThemeAndRefresh);
        }
    }

    private void ApplyCurrentThemeAndRefresh()
    {
        var wpPreview = ThemeService.ApplyTheme(this, _settings.ThemeId, _settings.TitleBarStyle);
        WallpaperColorPreviewDot.Fill = new SolidColorBrush(wpPreview);
        SetActiveNav(_activePage);
        UpdatePrivilegeBadge();
        HighlightFilterPills();
        HighlightProcessSortPills();
        HighlightPowerButtons();
        HighlightTitleBarStyleButtons();
    }

    private void HighlightTitleBarStyleButtons()
    {
        var activeBg = ResBrush("BgAccentSubtle");
        var activeBorder = ResBrush("AccentBlue");
        var normalBg = ResBrush("BgElevated");
        var normalBorder = ResBrush("BorderStrong");

        void StyleBtn(System.Windows.Controls.Button b, bool active)
        {
            b.Background = active ? activeBg : normalBg;
            b.BorderBrush = active ? activeBorder : normalBorder;
        }

        StyleBtn(BtnTitleBarWpSoft, _settings.TitleBarStyle == "WallpaperSoft");
        StyleBtn(BtnTitleBarWpVibrant, _settings.TitleBarStyle == "WallpaperVibrant");
        StyleBtn(BtnTitleBarUnified, _settings.TitleBarStyle == "ThemeUnified");
    }

    private void TitleBarStyle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string style)
        {
            _settings.TitleBarStyle = style;
            _settings.MatchTitleBarToWallpaper = style != "ThemeUnified";
            _settingsService.Save(_settings);
            ApplyCurrentThemeAndRefresh();
            HeaderStatusText.Text = style switch
            {
                "WallpaperVibrant" => "Başlık çubuğu duvar kağıdınızın canlı mücevher tonuna ayarlandı.",
                "ThemeUnified" => "Başlık çubuğu seçili tema başlığıyla yekpare birleştirildi.",
                _ => "Başlık çubuğu duvar kağıdınızın yumuşak uyumlu tonuna ayarlandı."
            };
        }
    }

    private void ThemeSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string themeId)
        {
            _settings.ThemeId = themeId;
            _settingsService.Save(_settings);
            ApplyCurrentThemeAndRefresh();
            var palette = ThemeService.GetTheme(themeId);
            HeaderStatusText.Text = $"Tema uygulandı: {palette.DisplayName} ({palette.Group})";
            _audit.Log("Görünüm", $"Tema uygulandı: {palette.DisplayName}", "Başarılı",
                $"Grup: {palette.Group} | Başlık Çubuğu: {_settings.TitleBarStyle}");
        }
    }

    private void ElevateButton_Click(object sender, RoutedEventArgs e)
    {
        PromptElevation("Kurulum, eski sürücü temizliği, geri yükleme noktası ve yedekten geri yükleme işlemleri için Yönetici modunda yeniden başlatılacak.");
    }

    private void PromptElevation(string reason)
    {
        var res = System.Windows.MessageBox.Show(
            $"{reason}\n\nDriverGuard Pro'yu Yönetici olarak yeniden başlatmak ister misiniz?",
            "Yönetici İzni Gerekli",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (res == MessageBoxResult.Yes && SafeCommandRunner.RestartAsAdministrator())
        {
            ExitApplication();
        }
    }
}
