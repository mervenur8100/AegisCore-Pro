using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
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
    private List<GameRuntimeItem> _gameRuntimes = [];
    private List<ActiveNetworkConnection> _allNetworkConnections = [];
    private List<ProcessUsageItem> _cryptoAnomalies = [];
    private List<DriverLeftoverItem> _driverLeftovers = [];
    private List<RegistryIssueItem> _registryIssues = [];
    private readonly List<TroubleshootScenario> _troubleshootScenarios = MaintenanceToolsService.BuildTroubleshootScenarios();
    private int? _lastGpuTempC;

    private readonly Queue<int> _cpuHistory = new();
    private readonly Queue<int> _ramHistory = new();
    private readonly Queue<int> _netHistory = new();
    private readonly Queue<string> _consoleLines = new();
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
    private readonly ObservableCollection<AuditLogEntry> _visibleAuditEntries = [];
    private readonly ObservableCollection<CriticalAlertItem> _criticalAlerts = [];

    private string _updateCategoryFilter = "All";
    private string _driverStatusFilter = "All";
    private string _storeStatusFilter = "All";
    private string _tcpRiskFilter = "All";
    private string _auditCategoryFilter = "All";
    private string _selectedThemeCategory = "all";

    private TaskCompletionSource<bool>? _modalTcs;
    private ActiveNetworkConnection? _inspectedSocket;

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

        // Initialize 50 Light Themes Engine with default 'nordic-cobalt' on first migration, and persist user choice thereafter
        if (!_settings.LightThemeEngineInitialized)
        {
            _settings.ThemeId = ThemeService.DefaultThemeId;
            _settings.TitleBarStyle = "theme-match";
            _settings.LightThemeEngineInitialized = true;
            _settingsService.Save(_settings);
        }
        _settings.ThemeId = ThemeService.NormalizeThemeId(_settings.ThemeId);
        _settings.TitleBarStyle = ThemeService.NormalizeTitleBarMode(_settings.TitleBarStyle);

        UpdatesGrid.ItemsSource = _visibleUpdates;
        DriverStoreGrid.ItemsSource = _visibleStorePackages;
        VaultGrid.ItemsSource = _backups;
        SecurityFindingsGrid.ItemsSource = _securityFindings;
        NetworkConnectionsGrid.ItemsSource = _networkConnections;
        AuditLogGrid.ItemsSource = _visibleAuditEntries;
        CriticalAlertsList.ItemsSource = _criticalAlerts;
        TroubleshootItemsControl.ItemsSource = _troubleshootScenarios;
        VaultPathText.Text = $"Yedekleme Kasası Konumu: {_vaultService.VaultRootPath}";

        _audit.Entries.CollectionChanged += AuditEntries_CollectionChanged;
        ApplyAuditFilter();

        ThemeCategoriesControl.ItemsSource = ThemeService.Categories;
        ApplyThemeCatalogFilter();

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

        // Instant (< 20ms) native Win32/Registry hardware & health snapshot
        _currentOverview = _systemInspector.InspectInstantNative();
        RenderSystemOverview(_currentOverview);
        UpdateDashboardKpisAndHealth();
        StartupAppsGrid.ItemsSource = _toolsService.GetStartupApps();
        UpdateHistoryGrid.ItemsSource = _vaultService.LoadUpdateHistory();
        IgnoreListGrid.ItemsSource = _vaultService.LoadIgnoreList();
        RefreshGameRuntimesUi();

        if (Environment.GetCommandLineArgs().Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)))
        {
            ShowInTaskbar = true;
            Loaded += (_, _) => Hide();
        }

        Loaded += async (_, _) =>
        {
            await Task.Delay(400);
            _ = CheckForAppUpdateAsync(manual: false);
            await RunFullScanAsync(isBackground: false);
        };
        Closing += MainWindow_Closing;
    }

    private static System.Windows.Media.Brush ResBrush(string key) =>
        System.Windows.Application.Current.Resources[key] as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Transparent;

    // =========================================================================
    // FRAMELESS WINDOW CONTROLS
    // =========================================================================

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeRestoreWindow_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (MaxRestoreIcon == null) return;
        bool isMax = WindowState == WindowState.Maximized;
        MaxRestoreIcon.Text = isMax ? "\uE923" : "\uE922";
        MainShellRoot.Margin = isMax ? new Thickness(6) : new Thickness(0);
    }

    // =========================================================================
    // TOUCH 3: FROSTED GLASS MODAL & TOAST NOTIFICATION ENGINE (ZERO MessageBox)
    // =========================================================================

    private void SetBackdropBlur(bool active)
    {
        MainShellRoot.Effect = active ? new BlurEffect { Radius = 12, KernelType = KernelType.Gaussian } : null;
    }

    private Task<bool> ShowGlassConfirmAsync(
        string title,
        string body,
        string confirmText = "Onayla ve Devam Et",
        string? cancelText = "Vazgeç",
        string? monoDetails = null,
        bool isDanger = false,
        string iconGlyph = "\uEA18")
    {
        _modalTcs?.TrySetResult(false);
        _modalTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        ModalTitleText.Text = title;
        ModalBodyText.Text = body;
        ModalIconGlyph.Text = iconGlyph;
        ModalIconGlyph.Foreground = isDanger ? ResBrush("AccentRed") : ResBrush("AccentCyan");
        ModalIconBadge.BorderBrush = isDanger ? ResBrush("AccentRed") : ResBrush("BorderAccentSubtle");

        if (!string.IsNullOrWhiteSpace(monoDetails))
        {
            ModalMonoDetailText.Text = monoDetails;
            ModalMonoDetailBorder.Visibility = Visibility.Visible;
        }
        else
        {
            ModalMonoDetailBorder.Visibility = Visibility.Collapsed;
        }

        if (string.IsNullOrWhiteSpace(cancelText))
        {
            ModalCancelButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            ModalCancelButton.Content = cancelText;
            ModalCancelButton.Visibility = Visibility.Visible;
        }

        ModalConfirmButton.Content = confirmText;
        ModalConfirmButton.Style = (Style)System.Windows.Application.Current.Resources[isDanger ? "DangerButton" : "PrimaryButton"];

        SetBackdropBlur(true);
        GlassModalOverlay.Visibility = Visibility.Visible;
        return _modalTcs.Task;
    }

    private Task ShowGlassNoticeAsync(string title, string body, string? monoDetails = null, bool isWarning = false) =>
        ShowGlassConfirmAsync(
            title,
            body,
            confirmText: "Tamam",
            cancelText: null,
            monoDetails: monoDetails,
            isDanger: isWarning,
            iconGlyph: isWarning ? "\uE7BA" : "\uEA18");

    private void CloseGlassModal(bool result)
    {
        GlassModalOverlay.Visibility = Visibility.Collapsed;
        if (SocketModalOverlay.Visibility != Visibility.Visible)
            SetBackdropBlur(false);
        _modalTcs?.TrySetResult(result);
    }

    private void ModalConfirm_Click(object sender, RoutedEventArgs e) => CloseGlassModal(true);

    private void ModalCancel_Click(object sender, RoutedEventArgs e) => CloseGlassModal(false);

    private void ShowToast(string title, string message, string kind = "info", bool isBackground = false)
    {
        if (_settings.DoNotDisturbMode && isBackground && kind != "danger")
            return;

        Dispatcher.InvokeAsync(async () =>
        {
            while (ToastHostPanel.Children.Count >= 3)
                ToastHostPanel.Children.RemoveAt(0);

            var accentBrush = kind switch
            {
                "success" => ResBrush("AccentGreen"),
                "warn" => ResBrush("AccentAmber"),
                "danger" => ResBrush("AccentRed"),
                _ => ResBrush("AccentCyan")
            };

            string glyph = kind switch
            {
                "success" => "\uE73E",
                "warn" => "\uE7BA",
                "danger" => "\uE783",
                _ => "\uE946"
            };

            var tx = new TranslateTransform(40, 0);
            var progressBar = new Border
            {
                Height = 3,
                CornerRadius = new CornerRadius(1.5),
                Background = accentBrush,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                Width = 328,
                Margin = new Thickness(0, 9, 0, 0)
            };

            var contentStack = new StackPanel();
            var topRow = new DockPanel();
            var iconTxt = new TextBlock
            {
                Text = glyph,
                FontFamily = (System.Windows.Media.FontFamily)System.Windows.Application.Current.Resources["IconFont"],
                FontSize = 14,
                Foreground = accentBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 9, 0)
            };
            DockPanel.SetDock(iconTxt, Dock.Left);
            topRow.Children.Add(iconTxt);
            topRow.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.8,
                FontWeight = FontWeights.Bold,
                Foreground = ResBrush("TextPrimary"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            contentStack.Children.Add(topRow);
            contentStack.Children.Add(new TextBlock
            {
                Text = message,
                FontSize = 11.5,
                Foreground = ResBrush("TextSecondary"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(23, 3, 0, 0)
            });
            contentStack.Children.Add(progressBar);

            var card = new Border
            {
                Background = ResBrush("BgModal"),
                BorderBrush = accentBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(14, 11, 14, 9),
                Margin = new Thickness(0, 8, 0, 0),
                Opacity = 0,
                RenderTransform = tx,
                Child = contentStack
            };

            ToastHostPanel.Children.Add(card);

            card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            tx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(36, 0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            progressBar.BeginAnimation(WidthProperty, new DoubleAnimation(328, 0, TimeSpan.FromMilliseconds(3500)));

            await Task.Delay(3500);
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220)));
            await Task.Delay(230);
            ToastHostPanel.Children.Remove(card);
        });
    }

    private void AppendToolsConsole(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        Dispatcher.InvokeAsync(() =>
        {
            var stamp = DateTime.Now.ToString("HH:mm:ss");
            _consoleLines.Enqueue($"[{stamp}] {message}");
            while (_consoleLines.Count > 45) _consoleLines.Dequeue();
            ToolsConsoleOutputText.Text = string.Join("\n", _consoleLines);
            ToolsConsoleScrollViewer?.ScrollToEnd();
        });
    }

    private void ClearToolsConsole_Click(object sender, RoutedEventArgs e)
    {
        _consoleLines.Clear();
        ToolsConsoleOutputText.Text = "> Konsol temizlendi. Arka plan gizli CMD ve bakım çıktıları burada canlı görüntülenir.";
    }

    // =========================================================================
    // PRIVILEGE, TRAY & TIMERS
    // =========================================================================

    private void UpdatePrivilegeBadge()
    {
        var isAdmin = SafeCommandRunner.IsAdministrator();
        if (isAdmin)
        {
            SecurityBadgeBorder.Background = ResBrush("TrustBannerBg");
            SecurityBadgeBorder.BorderBrush = ResBrush("TrustBannerBorder");
            SecurityBadgeIcon.Text = "\uEA18";
            SecurityBadgeIcon.Foreground = ResBrush("TrustBannerText");
            SecurityBadgeTitle.Text = "Yönetici Modu (Güvenli)";
            SecurityBadgeTitle.Foreground = ResBrush("TextPrimary");
            SecurityBadgeDesc.Text = "Kurulum, temizlik ve yedek geri yükleme yetkisi aktif.";
            ElevateButton.Visibility = Visibility.Collapsed;
            AdminActiveBadge.Visibility = Visibility.Visible;
        }
        else
        {
            SecurityBadgeBorder.Background = ResBrush("BgAccentSubtle");
            SecurityBadgeBorder.BorderBrush = ResBrush("BorderAccentSubtle");
            SecurityBadgeIcon.Text = "\uE72E";
            SecurityBadgeIcon.Foreground = ResBrush("AccentCyan");
            SecurityBadgeTitle.Text = "Korumalı Salt-Okunur Mod";
            SecurityBadgeTitle.Foreground = ResBrush("TextPrimary");
            SecurityBadgeDesc.Text = "Onay olmadan sistemde değişiklik yapılmaz.";
            ElevateButton.Visibility = Visibility.Visible;
            AdminActiveBadge.Visibility = Visibility.Collapsed;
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
            Text = "AegisCore Pro v4.6.0 — Sistem, Sürücü & Sızma Kalkanı"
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
            if (!_settings.DoNotDisturbMode)
            {
                _trayIcon?.ShowBalloonTip(
                    3000,
                    "AegisCore Pro v4.6.0 Arka Planda Koruyor",
                    "WHQL sürücü güncellemeleri ve sızma kalkanı düzenli olarak izlenmeye devam edecek.",
                    Forms.ToolTipIcon.Info);
            }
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

                    int netPct = (int)Math.Clamp((sample.downKbps + sample.upKbps) / 120.0, 4, 100);
                    PushHistory(_cpuHistory, sample.cpu, 30);
                    PushHistory(_ramHistory, sample.percent, 30);
                    PushHistory(_netHistory, netPct, 30);

                    DrawAreaSparkline(CpuSparkLine, CpuSparkArea, CpuSparkCanvas, _cpuHistory);
                    DrawAreaSparkline(RamSparkLine, RamSparkArea, RamSparkCanvas, _ramHistory);
                    DrawAreaSparkline(NetSparkLine, NetSparkArea, NetSparkCanvas, _netHistory);

                    if (_telemetryTickCount % 4 == 1)
                    {
                        var gpu = await _toolsService.SampleNvidiaGpuAsync();
                        if (gpu != null)
                        {
                            _lastGpuTempC = gpu.TempC;
                            LiveGpuTempText.Text = $"NVIDIA GPU: {gpu.TempC}°C  •  Yük: %{gpu.UtilizationPercent}";
                            LiveGpuTempText.Foreground = gpu.TempC >= 85
                                ? ResBrush("AccentRed")
                                : (gpu.TempC >= 75 ? ResBrush("AccentAmber") : ResBrush("AccentCyan"));
                            LiveGpuSubText.Text = $"VRAM: {gpu.MemoryUsedMb} / {gpu.MemoryTotalMb} MB" +
                                                  (!string.IsNullOrWhiteSpace(gpu.PowerWatts) ? $"  •  Güç: {gpu.PowerWatts}W" : "");
                            foreach (var g in _currentOverview.Gpus.Where(x =>
                                         x.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
                                         x.Brand.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)))
                            {
                                g.TemperatureText = $"{gpu.TempC}°C";
                            }
                        }
                        else
                        {
                            _lastGpuTempC = null;
                            LiveGpuTempText.Text = "Ağ Trafiği Canlı İzleniyor";
                            LiveGpuTempText.Foreground = ResBrush("TextPrimary");
                            LiveGpuSubText.Text = "Harici NVIDIA sensörü uyku modunda veya algılanmadı";
                        }

                        await RefreshCryptoAnomaliesAndThermalUiAsync();
                    }
                }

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

    private static void DrawAreaSparkline(System.Windows.Shapes.Polyline line, System.Windows.Shapes.Polygon area, Canvas canvas, Queue<int> values)
    {
        var w = canvas.ActualWidth > 10 ? canvas.ActualWidth : 240;
        var h = canvas.ActualHeight > 10 ? canvas.ActualHeight : 48;
        var arr = values.ToArray();
        if (arr.Length == 0) return;

        var linePts = new PointCollection();
        var areaPts = new PointCollection { new(0, h) };

        double step = arr.Length > 1 ? w / (arr.Length - 1) : w;
        for (int i = 0; i < arr.Length; i++)
        {
            double x = i * step;
            double y = h - ((arr[i] / 100.0) * (h - 6)) - 3;
            var pt = new System.Windows.Point(x, y);
            linePts.Add(pt);
            areaPts.Add(pt);
        }
        areaPts.Add(new System.Windows.Point((arr.Length - 1) * step, h));

        line.Points = linePts;
        area.Points = areaPts;
    }

    private void ConfigureMonitorTimer()
    {
        _monitorTimer.Stop();
        _monitorTimer.Tick -= MonitorTimer_Tick;

        if (_settings.AutoMonitorEnabled)
        {
            var minutes = Math.Clamp(_settings.CheckIntervalMinutes, 15, 10080);
            _monitorTimer.Interval = TimeSpan.FromMinutes(minutes);
            _monitorTimer.Tick += MonitorTimer_Tick;
            _monitorTimer.Start();
            var label = minutes >= 10080 ? "Haftalık" : minutes >= 1440 ? "Günlük" : minutes >= 60 ? $"Her {minutes / 60} saat" : $"Her {minutes} dk";
            SidebarMonitorStatus.Text = $"Sürekli İzleme: {label}";
            MonitorDot.Fill = ResBrush("AccentGreen");
        }
        else
        {
            SidebarMonitorStatus.Text = "Sürekli İzleme: Kapalı";
            MonitorDot.Fill = ResBrush("TextMuted");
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
        FullScanBtnText.Text = busy ? "Taranıyor..." : "Tüm Taramayı Başlat";
        HeaderStatusText.Text = statusText;

        if (busy)
        {
            ScanBtnRotate.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
        }
        else
        {
            ScanBtnRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            ScanBtnRotate.Angle = 0;
        }
    }

    // =========================================================================
    // FULL SYSTEM, WHQL DRIVER & SECURITY SCAN
    // =========================================================================

    private async Task RunFullScanAsync(bool isBackground)
    {
        if (_isBusy) return;
        try
        {
            SetBusy(true, "Sistem, donanım kaynakları, sürücü deposu ve resmi WHQL güncellemeleri taranıyor...");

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

            var storeTask = _driverService.AnalyzeDriverStoreAsync(_allInstalledDrivers);
            var updTask = _driverService.ScanUpdatesAsync(_settings.IncludeAppUpdates, _allInstalledDrivers, _vaultService);
            await Task.WhenAll(storeTask, updTask);

            _allStorePackages = storeTask.Result;
            ApplyStoreSearchAndFilter();

            var oldCount = _allStorePackages.Count(p => p.Usage == DriverPackageUsage.SupersededOld);
            var unusedCount = _allStorePackages.Count(p => p.Usage == DriverPackageUsage.UnusedOrphan);
            CleanupSummaryText.Text = $"Toplam {_allStorePackages.Count} OEM paketi — Eski sürüm: {oldCount}, Kullanılmayan: {unusedCount}.";

            _allUpdates = _settings.WhqlOnlyMode
                ? updTask.Result.Where(u => u.Category != "Sürücü" || u.IsWhqlVerified).ToList()
                : updTask.Result;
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
            ApplyUpdateFilter(); // Refresh empty-state visibility after _isBusy clears

            var hasCritUpdates = _allUpdates.Any(u => u.IsCritical);
            var shouldNotify = _settings.NotifyOnlyCritical ? hasCritUpdates : (_allUpdates.Count > 0 || oldCount > 0);
            await RefreshCryptoAnomaliesAndThermalUiAsync();
            _driverLeftovers = await _toolsService.ScanDriverLeftoversAsync(_allStorePackages);
            DriverLeftoversGrid.ItemsSource = _driverLeftovers;
            LeftoversSummaryText.Text = $"Tespit edilen temizlenebilir sürücü kalıntısı / eski paket: {_driverLeftovers.Count} adet (~{_driverLeftovers.Sum(x => x.SizeMb):F1} MB önbellek).";

            if (isBackground && _settings.NotifyOnUpdates && !_settings.DoNotDisturbMode && shouldNotify)
            {
                _trayIcon?.ShowBalloonTip(
                    5000,
                    "AegisCore Pro Güncelleme Bildirimi",
                    $"{drvUpdCount} WHQL sürücü, {winUpdCount} sistem, {appUpdCount} uygulama güncellemesi tespit edildi.",
                    Forms.ToolTipIcon.Info);
            }
            else if (!isBackground)
            {
                ShowToast("Tam Tarama Tamamlandı",
                    $"{_allInstalledDrivers.Count} sürücü ve {_currentOverview.HardwareHealthItems.Count} donanım denetlendi ({_allUpdates.Count} güncelleme).",
                    "success");
            }
        }
        catch (Exception ex)
        {
            _audit.Log("Genel", "Tarama sırasında hata oluştu", "Hata", ex.Message);
            SetBusy(false, $"Tarama hatası: {ex.Message}");
            ShowToast("Tarama Uyarısı", ex.Message, "warn");
        }
    }

    private void UpdateDashboardKpisAndHealth()
    {
        KpiUpdatesCount.Text = _allUpdates.Count.ToString();
        var drvCount = _allUpdates.Count(u => u.Category == "Sürücü");
        KpiUpdatesSub.Text = drvCount > 0 ? $"{drvCount} WHQL sürücü mevcut" : "Tüm WHQL sürücüler güncel";

        NavUpdatesBadge.Visibility = _allUpdates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NavUpdatesBadgeText.Text = _allUpdates.Count.ToString();

        KpiDriversCount.Text = _allInstalledDrivers.Count.ToString();
        var errDrivers = _allInstalledDrivers.Count(d => d.ErrorCode != 0);
        var threatCount = _lastSecurityReport.CriticalCount + _lastSecurityReport.WarningCount;
        KpiDriversSub.Text = errDrivers > 0
            ? $"{errDrivers} aygıtta sürücü uyarısı"
            : $"{threatCount} Tehdit · Tüm aygıtlar sağlıklı";

        var cleanable = _allStorePackages.Count(p => p.IsSafeCandidate);
        KpiOldDriversCount.Text = cleanable.ToString();
        NavCleanupBadge.Visibility = cleanable > 0 ? Visibility.Visible : Visibility.Collapsed;
        NavCleanupBadgeText.Text = cleanable.ToString();

        KpiBackupsCount.Text = _backups.Count.ToString();
        var totalBackupMb = _backups.Sum(b => b.SizeBytes) / (1024.0 * 1024.0);
        KpiBackupsSub.Text = _backups.Count > 0 ? $"Toplam {totalBackupMb:F1} MB yedekli" : "Tek tıkla geri yüklenebilir";

        int score = 100;
        var notes = new List<string>();
        if (errDrivers > 0)
        {
            score -= Math.Min(25, errDrivers * 10);
            notes.Add($"{errDrivers} hatalı aygıt");
        }
        if (drvCount > 0)
        {
            score -= Math.Min(18, drvCount * 4);
            notes.Add($"{drvCount} sürücü güncellemesi");
        }
        var winUpds = _allUpdates.Count(u => u.Category == "Windows");
        if (winUpds > 0)
        {
            score -= Math.Min(12, winUpds * 4);
            notes.Add($"{winUpds} Windows güncellemesi");
        }
        if (cleanable > 5)
        {
            score -= 4;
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

        System.Windows.Media.Brush ringBrush;
        if (score >= 90)
        {
            HealthHeadline.Text = "Sistem Sağlığı Mükemmel";
            ringBrush = ResBrush("AccentGreen");
            ReactorOuterRing.Stroke = ResBrush("AccentCyan");
        }
        else if (score >= 70)
        {
            HealthHeadline.Text = "Sistem İyi — Önerilen İyileştirmeler Mevcut";
            ringBrush = ResBrush("AccentAmber");
            ReactorOuterRing.Stroke = ResBrush("AccentAmber");
        }
        else
        {
            HealthHeadline.Text = "Sistem Bakım ve Güncelleme Gerektiriyor";
            ringBrush = ResBrush("AccentRed");
            ReactorOuterRing.Stroke = ResBrush("AccentRed");
        }

        HealthProgressBar.Foreground = ringBrush;
        HealthScoreText.Foreground = ringBrush;
        ReactorInnerRing.Stroke = ringBrush;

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
            DashboardHealthSummaryStrip.Text = $"{o.HardwareHealthItems.Count} donanım bileşeni denetlendi — Ortalama Donanım Sağlığı %{avgH}";
        }
        VendorLinksControl.ItemsSource = SystemInspectorService.BuildOfficialVendorLinks(o);

        SecDefenderVal.Text = o.DefenderStatus;
        SecFirewallVal.Text = o.FirewallStatus;
        SecBootVal.Text = o.SecureBootStatus;
        SecTpmVal.Text = o.TpmStatus;
        DashUptimeText.Text = $"Çalışma Süresi: {o.UptimeText}  |  Son Başlatma: {o.LastBootTime}";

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
        SmartDrivesGrid.ItemsSource = o.SmartDrives;
        UpdateDashThermalAndSmartCard();
    }

    // =========================================================================
    // FILTERING, EMPTY STATES & NAVIGATION
    // =========================================================================

    private void ApplyUpdateFilter()
    {
        _visibleUpdates.Clear();
        var filtered = _updateCategoryFilter == "All"
            ? _allUpdates
            : _allUpdates.Where(u => u.Category == _updateCategoryFilter);

        foreach (var item in filtered)
            _visibleUpdates.Add(item);

        if (UpdatesEmptyStateCard != null)
        {
            bool showEmpty = !_isBusy && _visibleUpdates.Count == 0;
            UpdatesEmptyStateCard.Visibility = showEmpty ? Visibility.Visible : Visibility.Collapsed;
            UpdatesGrid.Opacity = showEmpty ? 0.25 : 1.0;
        }

        UpdateSelectionCounters();
        HighlightFilterPills();
    }

    private void UpdateSelectionCounters()
    {
        var selectedCount = _allUpdates.Count(u => u.IsSelected);
        UpdatesSelectedCountText.Text = $"{selectedCount} / {_allUpdates.Count} seçili";
        InstallUpdatesBtnText.Text = selectedCount > 0
            ? $"Seçilenleri Güvenle Kur ({selectedCount})"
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
                d.VenDevCode.Contains(q, StringComparison.OrdinalIgnoreCase) ||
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

    private void ApplyTcpSearchAndFilter()
    {
        var q = TcpSearchBox?.Text?.Trim() ?? "";
        IEnumerable<ActiveNetworkConnection> seq = _allNetworkConnections;

        seq = _tcpRiskFilter switch
        {
            "Normal" => seq.Where(c => c.RiskLevel.Contains("Normal", StringComparison.OrdinalIgnoreCase) || c.RiskLevel.Contains("Güvenli", StringComparison.OrdinalIgnoreCase)),
            "Suspicious" => seq.Where(c => !c.RiskLevel.Contains("Normal", StringComparison.OrdinalIgnoreCase) && !c.RiskLevel.Contains("Güvenli", StringComparison.OrdinalIgnoreCase)),
            _ => seq
        };

        if (!string.IsNullOrWhiteSpace(q))
        {
            seq = seq.Where(c =>
                c.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                c.RemoteEndpoint.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                c.ExecutablePath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                c.ProcessId.ToString().Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        _networkConnections.Clear();
        foreach (var c in seq) _networkConnections.Add(c);
        if (LiveConnectionsCountText != null)
            LiveConnectionsCountText.Text = $"{_networkConnections.Count} / {_allNetworkConnections.Count} bağlantı";
        HighlightFilterPills();
    }

    private void AuditEntries_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Dispatcher.InvokeAsync(ApplyAuditFilter);
    }

    private void ApplyAuditFilter()
    {
        if (AuditSearchBox == null) return;
        var q = AuditSearchBox.Text?.Trim() ?? "";
        IEnumerable<AuditLogEntry> seq = _audit.Entries;

        if (_auditCategoryFilter != "All")
        {
            seq = seq.Where(a => a.Category.Contains(_auditCategoryFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            seq = seq.Where(a =>
                a.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Action.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Details.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                a.Status.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        _visibleAuditEntries.Clear();
        foreach (var item in seq) _visibleAuditEntries.Add(item);
        HighlightFilterPills();
    }

    private void HighlightFilterPills()
    {
        var activeBg = ResBrush("BgAccentSubtle");
        var activeBorder = ResBrush("AccentCyan");
        var normalBg = ResBrush("BgSurface");
        var normalBorder = ResBrush("BorderSubtle");

        void StylePill(System.Windows.Controls.Button? btn, bool active)
        {
            if (btn == null) return;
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

        StylePill(FilterTcpAll, _tcpRiskFilter == "All");
        StylePill(FilterTcpNormal, _tcpRiskFilter == "Normal");
        StylePill(FilterTcpSuspicious, _tcpRiskFilter == "Suspicious");

        StylePill(FilterAudAll, _auditCategoryFilter == "All");
        StylePill(FilterAudTheme, _auditCategoryFilter == "Tema");
        StylePill(FilterAudUpdate, _auditCategoryFilter == "Güncelleme");
        StylePill(FilterAudStore, _auditCategoryFilter == "Sürücü");
        StylePill(FilterAudSecurity, _auditCategoryFilter == "Güvenlik");
    }

    private void LoadBackupsIntoUi()
    {
        _backups.Clear();
        foreach (var b in _vaultService.LoadBackups())
            _backups.Add(b);

        var totalMb = _backups.Sum(b => b.SizeBytes) / (1024.0 * 1024.0);
        VaultStatsText.Text = $"Toplam {_backups.Count} yedek ({totalMb:F2} MB) — Sorun durumunda tek tıkla geri yüklenebilir.";

        if (VaultEmptyStateCard != null)
        {
            bool empty = _backups.Count == 0;
            VaultEmptyStateCard.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            VaultGrid.Opacity = empty ? 0.25 : 1.0;
        }

        UpdateDashboardKpisAndHealth();
    }

    private void LoadSettingsIntoUi()
    {
        ChkGlobalDnd.IsChecked = _settings.DoNotDisturbMode;
        ChkRuleUnsignedBlock.IsChecked = _settings.RuleBlockUnsignedDrivers;
        ChkRuleCryptoAlert.IsChecked = _settings.RuleAutoAlertCryptoAnomaly;
        ChkRuleThermalAlert.IsChecked = _settings.RuleAutoThermalAlert;
        ChkRuleMandatoryBackup.IsChecked = _settings.RuleMandatoryBackupBeforeChange;
        ChkRuleHttpsSha256.IsChecked = _settings.RuleEnforceHttpsSha256Defender;

        ChkAutoMonitor.IsChecked = _settings.AutoMonitorEnabled;
        ChkMinimizeTray.IsChecked = _settings.MinimizeToTray;
        ChkNotifications.IsChecked = _settings.NotifyOnUpdates;
        ChkNotifyOnlyCritical.IsChecked = _settings.NotifyOnlyCritical;
        ChkWhqlOnly.IsChecked = _settings.WhqlOnlyMode || _settings.RuleBlockUnsignedDrivers;
        ChkAutoBackupBeforeInstall.IsChecked = _settings.AutoBackupBeforeInstall || _settings.RuleMandatoryBackupBeforeChange;
        ChkIncludeApps.IsChecked = _settings.IncludeAppUpdates;
        ChkStartWithWindows.IsChecked = _settings.StartWithWindows;

        if (DriversWhqlBadge != null)
            DriversWhqlBadge.Text = (_settings.WhqlOnlyMode || _settings.RuleBlockUnsignedDrivers) ? "WHQL Zorunlu ✓" : "Dijital İmzalı ✓";

        foreach (ComboBoxItem item in CmbInterval.Items)
        {
            if (item.Tag?.ToString() == _settings.CheckIntervalMinutes.ToString())
            {
                CmbInterval.SelectedItem = item;
                break;
            }
        }
        if (CmbInterval.SelectedItem == null) CmbInterval.SelectedIndex = 2;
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
            "Updates" => "Sürücüler & WHQL Güncelleme Merkezi",
            "Security" => "Sızma & Tehdit Kalkanı",
            "System" => "Donanım Sağlığı, S.M.A.R.T. & Sıcaklık Takibi",
            "Processes" => "Canlı Kaynak & Süreç Monitörü",
            "Cleanup" => "Sürücü Kalıntısı & Eski OEM Temizliği",
            "Vault" => "Yedekleme & Rollback Kasası",
            "Tools" => "Optimizasyon, Kayıt Defteri & Bakım Merkezi",
            "Themes" => "Temalar & Görünüm Stüdyosu",
            "Settings" => "Yardım, Sorun Giderme Asistanı & Otomatik Kurallar",
            _ => "AegisCore Pro"
        };

        var activeBg = ResBrush("BgAccentSubtle");
        var activeFg = ResBrush("TextPrimary");
        var activeBar = ResBrush("AccentCyan");
        var clear = System.Windows.Media.Brushes.Transparent;
        var normalFg = ResBrush("TextSecondary");

        void StyleNav(System.Windows.Controls.Button b, bool active)
        {
            b.Background = active ? activeBg : clear;
            b.Foreground = active ? activeFg : normalFg;
            b.BorderBrush = active ? activeBar : clear; // Drives the 3px glowing left neon bar!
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

    // =========================================================================
    // DASHBOARD QUICK ACTIONS
    // =========================================================================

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
        var activeFg = ResBrush("OnAccentText");
        var normalBg = System.Windows.Media.Brushes.Transparent;
        var normalBorder = System.Windows.Media.Brushes.Transparent;
        var normalFg = ResBrush("TextSecondary");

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
            var summary = res.FreedMb >= 10
                ? $"{res.FreedMb:F0} MB serbest bırakıldı (%{res.BeforePercent} → %{res.AfterPercent}) — {res.TrimmedProcessCount} süreç rahatlatıldı."
                : $"Bellek dengeli durumda (%{res.AfterPercent}) — {res.TrimmedProcessCount} süreç optimize edildi.";
            RamOptimizeStatusText.Text = summary;
            HeaderStatusText.Text = res.Message;
            ShowToast("RAM Rahatlatma Tamamlandı", summary, "success");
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
        ShowToast("Güç & Performans Modu", msg, ok ? "success" : "warn");
    }

    // =========================================================================
    // PAGE 2: DRIVER UPDATES, HARDWARE IDs & IGNORE LIST
    // =========================================================================

    private async void FindOldDriverUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Eski ve uyarılı sürücüler için çevrimiçi resmi WHQL güncel sürümler aranıyor...");
        try
        {
            if (_allInstalledDrivers.Count == 0)
                _allInstalledDrivers = await _driverService.GetInstalledDriversAsync();

            var (matched, oldCount) = await _driverService.FindUpdatesForOldDriversAsync(_allInstalledDrivers, _vaultService);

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
            SetBusy(false, $"Eski sürüm taraması tamamlandı: {matched.Count} güncel sürücü bulundu.");
            ApplyUpdateFilter();
            UpdateDashboardKpisAndHealth();

            if (matched.Count > 0)
                ShowToast("WHQL Güncel Sürücüler Bulundu", $"{oldCount} eski sürücü incelendi, {matched.Count} güncel paket otomatik seçildi.", "success");
            else
                ShowToast("Eski Sürüm Taraması", $"{oldCount} eski tarihli sürücü incelendi; Windows Update üzerinde daha yeni paket bulunmuyor.", "info");
        }
        catch (Exception ex)
        {
            SetBusy(false, $"Eski sürüm tarama hatası: {ex.Message}");
            ShowToast("Tarama Hatası", ex.Message, "danger");
        }
    }

    private void CopySelectedHardwareId_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledDriversGrid.SelectedItem is not InstalledDriverInfo drv || string.IsNullOrWhiteSpace(drv.HardwareId) || drv.HardwareId == "-")
        {
            ShowToast("Aygıt Seçilmedi", "Lütfen Donanım Kimliğini (VEN/DEV) kopyalamak istediğiniz sürücü satırını seçin.", "warn");
            return;
        }
        System.Windows.Clipboard.SetText(drv.HardwareId);
        HeaderStatusText.Text = $"Donanım Kimliği kopyalandı: {drv.HardwareId}";
        ShowToast("Donanım Kimliği Kopyalandı", drv.HardwareId, "success");
    }

    private void OpenSelectedDriverCatalog_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledDriversGrid.SelectedItem is not InstalledDriverInfo drv)
        {
            ShowToast("Aygıt Seçilmedi", "Lütfen katalogda aramak istediğiniz bir sürücü satırına tıklayın.", "warn");
            return;
        }

        Process.Start(new ProcessStartInfo { FileName = drv.CatalogSearchUrl, UseShellExecute = true });
        _audit.Log("Güncelleme Tarama", $"Microsoft Update Kataloğu açıldı: {drv.DeviceName}", "Bilgi", drv.HardwareId);
        ShowToast("Microsoft Update Kataloğu", $"{drv.DeviceName} için resmi katalog tarayıcıda açıldı.", "info");
    }

    // =========================================================================
    // PAGE 3: SECURITY SHIELD & TCP SOCKET INSPECTOR GLASS MODAL
    // =========================================================================

    private void RenderSecurityReport(SecurityScanReport report, bool notifyOnCritical)
    {
        _lastSecurityReport = report;
        _securityFindings.Clear();
        foreach (var f in report.Findings) _securityFindings.Add(f);

        _allNetworkConnections = report.Connections.ToList();
        ApplyTcpSearchAndFilter();

        bool hasFindings = report.Findings.Count > 0;
        SecurityCleanBanner.Visibility = hasFindings ? Visibility.Collapsed : Visibility.Visible;
        SecurityFindingsGrid.Opacity = hasFindings ? 1.0 : 0.15;

        SecurityShieldHeadline.Text = report.RiskSummary;
        SecurityShieldHeadline.Foreground = report.CriticalCount > 0
            ? ResBrush("AccentRed")
            : (report.WarningCount > 0 ? ResBrush("AccentAmber") : ResBrush("AccentGreen"));

        SecurityShieldMetrics.Text =
            $"Son tarama ({report.ScannedAt:HH:mm:ss}) · Süreç: {report.CheckedProcesses} · Çekirdek: {report.CheckedDrivers} · " +
            $"Başlangıç: {report.CheckedStartupItems} · WMI: {report.CheckedWmiSubscriptions} · TCP: {report.CheckedConnections}";

        var alertCount = report.CriticalCount + report.WarningCount;
        NavSecurityBadgeText.Text = alertCount.ToString();
        if (alertCount > 0)
        {
            NavSecurityBadge.Background = ResBrush("AccentRed");
            NavSecurityBadge.BorderBrush = ResBrush("AccentRed");
            NavSecurityBadgeText.Foreground = System.Windows.Media.Brushes.White;
            TitleShieldDot.Fill = ResBrush("AccentAmber");
            TitleShieldStatusText.Text = $"Kalkan Uyarısı · {alertCount} Anomali";
        }
        else
        {
            NavSecurityBadge.Background = ResBrush("TrustBannerBg");
            NavSecurityBadge.BorderBrush = ResBrush("TrustBannerBorder");
            NavSecurityBadgeText.Foreground = ResBrush("TrustBannerText");
            TitleShieldDot.Fill = ResBrush("AccentGreen");
            TitleShieldStatusText.Text = "Sistem Korunuyor · 0 Tehdit";
        }

        if (notifyOnCritical && report.CriticalCount > 0 && _settings.NotifyOnUpdates)
        {
            _trayIcon?.ShowBalloonTip(
                6000,
                "AegisCore Pro — Güvenlik & Sızma Uyarısı",
                $"{report.CriticalCount} kritik güvenlik anomalisi tespit edildi!",
                Forms.ToolTipIcon.Warning);
        }
    }

    private async Task RunSecurityShieldScanAsync(bool isBackground)
    {
        if (_isBusy) return;
        if (!isBackground) SetBusy(true, "Derin sızma, çekirdek sürücü, WMI kalıcılık ve TCP soket taraması yapılıyor...");
        try
        {
            var report = await _securityShield.RunDeepSecurityScanAsync();
            RenderSecurityReport(report, isBackground);
            UpdateDashboardKpisAndHealth();
            if (!isBackground)
            {
                SetBusy(false, $"Güvenlik kalkanı taraması tamamlandı: {report.RiskSummary}");
                ShowToast("Güvenlik Kalkanı", report.RiskSummary, report.CriticalCount > 0 ? "danger" : "success");
            }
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
        await ShowGlassNoticeAsync("Windows Defender Çekirdek Taraması", msg, isWarning: !ok);
    }

    private async void KillSelectedFindingProcess_Click(object sender, RoutedEventArgs e)
    {
        if (SecurityFindingsGrid.SelectedItem is not SecurityFinding finding || !finding.ProcessId.HasValue)
        {
            ShowToast("Süreç Seçilmedi", "Lütfen çalışan bir sürece (PID) bağlı bir anomali satırı seçin.", "warn");
            return;
        }

        var confirmed = await ShowGlassConfirmAsync(
            "Şüpheli Süreci Sonlandır",
            $"'{finding.Target}' (PID: {finding.ProcessId}) sürecini güvenli şekilde sonlandırmak istediğinize emin misiniz?",
            confirmText: "Süreci Sonlandır",
            monoDetails: $"PID: {finding.ProcessId}\nKategori: {finding.Category}\nYol: {finding.PathOrDetail}",
            isDanger: true,
            iconGlyph: "\uE7BA");

        if (!confirmed) return;

        if (_securityShield.TerminateProcessSafely(finding.ProcessId.Value, finding.Target))
        {
            ShowToast("Süreç Sonlandırıldı", $"'{finding.Target}' (PID {finding.ProcessId}) sonlandırıldı.", "success");
            await RunSecurityShieldScanAsync(false);
        }
        else
        {
            ShowToast("İşlem Yapılamadı", "Süreç sonlandırılamadı (zaten kapanmış veya Yönetici izni gerekiyor).", "danger");
        }
    }

    private void TcpRiskFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag)
        {
            _tcpRiskFilter = tag;
            ApplyTcpSearchAndFilter();
        }
    }

    private void TcpSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyTcpSearchAndFilter();

    private void NetworkConnectionsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e) => OpenSocketInspectorModal();

    private void InspectSelectedSocket_Click(object sender, RoutedEventArgs e) => OpenSocketInspectorModal();

    private void OpenSocketInspectorModal()
    {
        if (NetworkConnectionsGrid.SelectedItem is not ActiveNetworkConnection conn)
        {
            ShowToast("Soket Seçilmedi", "İncelemek istediğiniz aktif TCP bağlantı satırına tıklayın.", "info");
            return;
        }

        _inspectedSocket = conn;
        SockModalProcessText.Text = conn.ProcessName;
        SockModalPidText.Text = conn.ProcessId.ToString();
        SockModalRemoteText.Text = conn.RemoteEndpoint;
        SockModalStateText.Text = conn.State;
        SockModalRiskText.Text = conn.RiskLevel;
        SockModalPathText.Text = string.IsNullOrWhiteSpace(conn.ExecutablePath) ? "Sistem Çekirdek Süreci / Erişim Kısıtlı" : conn.ExecutablePath;

        string sigStatus = "Doğrulanamadı (Sistem / Korumalı Yol)";
        bool sigValid = false;
        if (!string.IsNullOrWhiteSpace(conn.ExecutablePath) && File.Exists(conn.ExecutablePath))
        {
            try
            {
#pragma warning disable SYSLIB0057
                using var cert = X509Certificate.CreateFromSignedFile(conn.ExecutablePath);
#pragma warning restore SYSLIB0057
                var publisher = cert.Subject.Split(',')[0].Replace("CN=", "").Trim();
                sigStatus = $"Dijital İmzalı ({publisher})";
                sigValid = true;
            }
            catch
            {
                var fvi = FileVersionInfo.GetVersionInfo(conn.ExecutablePath);
                sigStatus = !string.IsNullOrWhiteSpace(fvi.CompanyName)
                    ? $"Gömülü İmza Yok (Üretici: {fvi.CompanyName})"
                    : "Dijital İmza Bulunamadı (İmzasız Dosya)";
            }
        }
        SockModalSignatureText.Text = sigStatus;
        SockModalSignatureText.Foreground = sigValid ? ResBrush("AccentGreen") : ResBrush("AccentAmber");

        SetBackdropBlur(true);
        SocketModalOverlay.Visibility = Visibility.Visible;
    }

    private void CloseSocketModal_Click(object sender, RoutedEventArgs e)
    {
        SocketModalOverlay.Visibility = Visibility.Collapsed;
        if (GlassModalOverlay.Visibility != Visibility.Visible)
            SetBackdropBlur(false);
    }

    private async void TerminateSocketProcess_Click(object sender, RoutedEventArgs e)
    {
        if (_inspectedSocket == null) return;
        var sock = _inspectedSocket;
        SocketModalOverlay.Visibility = Visibility.Collapsed;

        var confirmed = await ShowGlassConfirmAsync(
            "Bağlantıyı Kes & Süreci Sonlandır",
            $"'{sock.ProcessName}' (PID: {sock.ProcessId}) sürecini sonlandırarak {sock.RemoteEndpoint} bağlantısını kesmek istiyor musunuz?",
            confirmText: "Bağlantıyı Kes",
            monoDetails: $"Süreç: {sock.ProcessName} (PID {sock.ProcessId})\nUzak Hedef: {sock.RemoteEndpoint}\nYol: {sock.ExecutablePath}",
            isDanger: true);

        if (!confirmed) return;

        if (_securityShield.TerminateProcessSafely(sock.ProcessId, sock.ProcessName))
        {
            ShowToast("Bağlantı Kesildi", $"{sock.ProcessName} süreci ve TCP soketi kapatıldı.", "success");
            await RunSecurityShieldScanAsync(false);
        }
        else
        {
            ShowToast("Korumalı Süreç", "Sistem süreci veya Yönetici yetkisi gerektiren süreç kapatılamadı.", "warn");
        }
    }

    // =========================================================================
    // REPORTS, RESTORE POINT & VENDOR LINKS
    // =========================================================================

    private void VendorLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string url && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            _audit.Log("Üretici Desteği", "Resmi üretici sürücü sayfası açıldı", "Bilgi", url);
            ShowToast("Resmi Üretici Sayfası", "Tarayıcıda güvenli HTTPS bağlantısı açıldı.", "info");
        }
    }

    private async void CreateRestorePoint_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (!SafeCommandRunner.IsAdministrator())
        {
            await PromptElevationAsync("Windows Sistem Geri Yükleme Noktası oluşturmak için Yönetici izni gerekir.");
            return;
        }

        SetBusy(true, "Windows Sistem Geri Yükleme Noktası oluşturuluyor...");
        var (ok, msg) = await _vaultService.CreateSystemRestorePointAsync();
        SetBusy(false, ok ? "Sistem Geri Yükleme Noktası oluşturuldu." : "Geri yükleme noktası oluşturulamadı.");
        ShowToast("Sistem Geri Yükleme Noktası", msg, ok ? "success" : "warn");
    }

    private async void RefreshSystemButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Sistem ve donanım bilgileri yenileniyor...");
        _currentOverview = await _systemInspector.InspectAsync();
        RenderSystemOverview(_currentOverview);
        UpdateDashboardKpisAndHealth();
        SetBusy(false, "Donanım bilgileri güncellendi.");
        ShowToast("Donanım Envanteri Güncellendi", $"{_currentOverview.HardwareHealthItems.Count} donanım bileşeni yeniden ölçüldü.", "success");
    }

    private string BuildTextReport()
    {
        var o = _currentOverview;
        var sb = new StringBuilder();
        sb.AppendLine("============================================================");
        sb.AppendLine($"  AegisCore Pro v4.6.0 — Sistem & Sürücü Raporu ({DateTime.Now:dd.MM.yyyy HH:mm})");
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
        ShowToast("Rapor Kopyalandı", "Detaylı sistem ve donanım sağlık raporu panoya kopyalandı.", "success");
    }

    private void ExportFullReport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Sistem Raporunu Kaydet",
            Filter = "Metin Dosyası (*.txt)|*.txt",
            FileName = $"AegisCore_Rapor_{DateTime.Now:yyyyMMdd_HHmm}.txt"
        };
        if (dlg.ShowDialog() == true)
        {
            File.WriteAllText(dlg.FileName, BuildTextReport(), Encoding.UTF8);
            _audit.Log("Rapor", "Sistem raporu dışa aktarıldı", "Başarılı", dlg.FileName);
            ShowToast("Rapor Kaydedildi", Path.GetFileName(dlg.FileName), "success");
        }
    }

    private void ExportDriversCsv_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Yüklü Sürücüleri CSV Olarak Kaydet",
            Filter = "CSV Dosyası (*.csv)|*.csv",
            FileName = $"AegisCore_Suruculer_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dlg.ShowDialog() == true)
        {
            var sb = new StringBuilder();
            sb.AppendLine("AygitAdi;VenDev;Sinif;Saglayici;Surum;Tarih;INF;Imza;Durum");
            foreach (var d in _allInstalledDrivers)
            {
                sb.AppendLine($"\"{d.DeviceName}\";\"{d.VenDevCode}\";\"{d.DeviceClass}\";\"{d.Provider}\";\"{d.Version}\";\"{d.DriverDate}\";\"{d.InfName}\";\"{d.SignedText}\";\"{d.StatusText}\"");
            }
            File.WriteAllText(dlg.FileName, sb.ToString(), Encoding.UTF8);
            _audit.Log("Rapor", "Yüklü sürücü listesi CSV olarak kaydedildi", "Başarılı", dlg.FileName);
            ShowToast("CSV Dışa Aktarıldı", $"{_allInstalledDrivers.Count} sürücü kaydı kaydedildi.", "success");
        }
    }

    private void ExportAuditLog_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Güvenlik Denetim Günlüğünü Kaydet",
            Filter = "Metin Dosyası (*.txt)|*.txt",
            FileName = $"AegisCore_Denetim_{DateTime.Now:yyyyMMdd_HHmm}.txt"
        };
        if (dlg.ShowDialog() == true)
        {
            var lines = _audit.Entries.Select(x => $"[{x.Timestamp:yyyy-MM-dd HH:mm:ss}] [{x.Category}] [{x.Status}] {x.Action} — {x.Details}");
            File.WriteAllLines(dlg.FileName, lines, Encoding.UTF8);
            ShowToast("Denetim Günlüğü Kaydedildi", Path.GetFileName(dlg.FileName), "success");
        }
    }

    // =========================================================================
    // UPDATES BULK ACTIONS, IGNORE LIST & SILENT BATCH INSTALL
    // =========================================================================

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
        SetBusy(true, "Resmi Windows Update WHQL sürücü ve sistem güncellemeleri VEN/DEV bazlı taranıyor...");
        if (_allInstalledDrivers.Count == 0)
            _allInstalledDrivers = await _driverService.GetInstalledDriversAsync();
        var raw = await _driverService.ScanUpdatesAsync(_settings.IncludeAppUpdates, _allInstalledDrivers, _vaultService);
        _allUpdates = _settings.WhqlOnlyMode
            ? raw.Where(u => u.Category != "Sürücü" || u.IsWhqlVerified).ToList()
            : raw;
        foreach (var u in _allUpdates) u.PropertyChanged += (_, _) => UpdateSelectionCounters();
        SetBusy(false, "Güncelleme taraması tamamlandı.");
        ApplyUpdateFilter();
        UpdatesSummaryText.Text = _allUpdates.Count == 0
            ? "Bekleyen güncelleme bulunamadı."
            : $"{_allUpdates.Count} doğrulanmış güncelleme bulundu.";
        UpdateDashboardKpisAndHealth();
        ShowToast("Güncelleme Taraması", _allUpdates.Count == 0 ? "Tüm sürücüleriniz güncel." : $"{_allUpdates.Count} güncelleme hazır.", "success");
    }

    private void IgnoreSelectedUpdate_Click(object sender, RoutedEventArgs e)
    {
        var targets = new List<UpdateCandidate>();
        if (UpdatesGrid.SelectedItem is UpdateCandidate focused)
            targets.Add(focused);
        else
            targets.AddRange(_allUpdates.Where(u => u.IsSelected));

        if (targets.Count == 0)
        {
            ShowToast("Öğe Seçilmedi", "Yoksayma Listesine almak istediğiniz güncellemeyi seçin.", "warn");
            return;
        }

        int added = 0;
        foreach (var item in targets)
        {
            var key = !string.IsNullOrWhiteSpace(item.MatchedHardwareId) && item.MatchedHardwareId != "-"
                ? item.MatchedHardwareId
                : (!string.IsNullOrWhiteSpace(item.UpdateId) ? item.UpdateId : item.Title);

            if (_vaultService.AddToIgnoreList(new IgnoredDriverItem
            {
                Key = key,
                Title = item.Title,
                HardwareId = item.MatchedHardwareId,
                PinnedVersion = item.CurrentVersion,
                Reason = "Kullanıcı güncelleme listesinden gizledi (mevcut sürümde sabitlendi)"
            }))
            {
                added++;
            }
            _allUpdates.Remove(item);
        }

        IgnoreListGrid.ItemsSource = _vaultService.LoadIgnoreList();
        ApplyUpdateFilter();
        UpdateDashboardKpisAndHealth();
        ShowToast("Yoksayma Listesine Eklendi", $"{added} öğe mevcut sürümde sabitlendi ve taramalardan gizlendi.", "success");
    }

    private void IgnoreSelectedInstalledDriver_Click(object sender, RoutedEventArgs e)
    {
        if (InstalledDriversGrid.SelectedItem is not InstalledDriverInfo drv)
        {
            ShowToast("Aygıt Seçilmedi", "Mevcut sürümde sabitlemek istediğiniz aygıt satırını seçin.", "warn");
            return;
        }

        var key = drv.VenDevCode != "-" ? drv.VenDevCode : drv.DeviceName;
        var ok = _vaultService.AddToIgnoreList(new IgnoredDriverItem
        {
            Key = key,
            Title = drv.DeviceName,
            HardwareId = drv.VenDevCode,
            PinnedVersion = $"{drv.Version} ({drv.DriverDate})",
            Reason = "Yüklü sürücü envanterinden sabitlendi"
        });

        IgnoreListGrid.ItemsSource = _vaultService.LoadIgnoreList();
        _allUpdates.RemoveAll(u => _vaultService.IsIgnored(u.UpdateId, u.MatchedHardwareId, u.Title));
        ApplyUpdateFilter();
        UpdateDashboardKpisAndHealth();

        ShowToast(ok ? "Sürüm Sabitlendi" : "Zaten Listede",
            ok ? $"{drv.DeviceName} ({drv.Version}) Yoksayma Listesine alındı." : $"{drv.DeviceName} zaten Yoksayma Listesinde.",
            ok ? "success" : "info");
    }

    private void RemoveSelectedIgnored_Click(object sender, RoutedEventArgs e)
    {
        if (IgnoreListGrid.SelectedItem is not IgnoredDriverItem ig)
        {
            ShowToast("Satır Seçilmedi", "Yoksaymadan çıkarmak istediğiniz aygıtı listeden seçin.", "warn");
            return;
        }

        _vaultService.RemoveFromIgnoreList(ig.Key);
        IgnoreListGrid.ItemsSource = _vaultService.LoadIgnoreList();
        ShowToast("Yoksayma Kaldırıldı", $"'{ig.Title}' sonraki taramada tekrar kontrol edilecek.", "success");
    }

    private async void InstallSelectedUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _allUpdates.Where(u => u.IsSelected).ToList();
        if (selected.Count == 0)
        {
            ShowToast("Güncelleme Seçilmedi", "Lütfen kurmak istediğiniz en az bir güncellemeyi işaretleyin.", "warn");
            return;
        }

        if (selected.Any(u => u.Category is "Sürücü" or "Windows") && !SafeCommandRunner.IsAdministrator())
        {
            await PromptElevationAsync("Resmi WHQL Windows Update sürücü ve sistem güncellemelerini kurmak için Yönetici izni gerekir.");
            return;
        }

        var previewList = string.Join("\n", selected.Take(10).Select(s => $"• [{s.Category}] {s.Title} ({s.NewVersion})")) +
                          (selected.Count > 10 ? $"\n... ve {selected.Count - 10} paket daha" : "");

        var confirmed = await ShowGlassConfirmAsync(
            $"Sessiz Toplu Kurulum Onayı ({selected.Count} Paket)",
            "Seçilen güncellemeler resmi kaynaklardan (HTTPS + WHQL) sırayla ve ek onay penceresi çıkarmadan arka planda kurulacaktır.",
            confirmText: "Güvenle Kurulumu Başlat",
            monoDetails: previewList,
            iconGlyph: "\uE896");

        if (!confirmed) return;

        if (ChkAutoRestoreBeforeInstall.IsChecked == true && SafeCommandRunner.IsAdministrator())
        {
            InstallTrackerPanel.Visibility = Visibility.Visible;
            InstallActiveItemText.Text = "Güvenlik Adımı 1/2: Kurulum öncesi Windows Geri Yükleme Noktası oluşturuluyor...";
            InstallNextQueueText.Text = "Sorun olursa tek tıkla geri dönebilmeniz için sistem korunuyor.";
            InstallProgressBar.Value = 1;
            InstallPercentText.Text = "%1";
            await _vaultService.CreateSystemRestorePointAsync();
        }

        _settings.AutoBackupBeforeInstall = ChkAutoBackupBeforeInstall.IsChecked == true;
        if (ChkAutoBackupBeforeInstall.IsChecked == true && selected.Any(u => u.Category == "Sürücü"))
        {
            InstallTrackerPanel.Visibility = Visibility.Visible;
            InstallActiveItemText.Text = "Güvenlik Adımı 2/2: Mevcut çalışan sürücüler Yedekleme Kasasına yedekleniyor...";
            InstallNextQueueText.Text = "Uyumsuzluk durumunda Yedekleme Kasasından tek tıkla eski sürücüye (Rollback) dönebilirsiniz.";
            InstallProgressBar.Value = 2;
            InstallPercentText.Text = "%2";
            if (_allStorePackages.Count == 0)
            {
                if (_allInstalledDrivers.Count == 0)
                    _allInstalledDrivers = await _driverService.GetInstalledDriversAsync();
                _allStorePackages = await _driverService.AnalyzeDriverStoreAsync(_allInstalledDrivers);
            }
            var backedCount = await _vaultService.BackupActiveDriversBeforeUpdateAsync(selected, _allStorePackages);
            if (backedCount > 0) LoadBackupsIntoUi();
        }

        _installCts?.Cancel();
        _installCts = new CancellationTokenSource();
        _pauseController = new PauseController();
        PauseInstallButton.Content = "Duraklat";

        InstallTrackerPanel.Visibility = Visibility.Visible;
        InstallProgressBar.Value = 3;
        InstallPercentText.Text = "%3";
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
            HeaderStatusText.Text = $"[{p.OverallPercent}%] {p.Stage} ({p.CurrentIndex}/{p.TotalCount}): {p.CurrentItemTitle}";
        });

        var liveCmdProgress = new Progress<string>(line =>
        {
            InstallLiveCmdBorder.Visibility = Visibility.Visible;
            InstallLiveCmdText.Text = line;
            AppendToolsConsole(line);
        });

        InstallLiveCmdBorder.Visibility = selected.Any(s => s.SupportsCmdUpgrade) ? Visibility.Visible : Visibility.Collapsed;
        InstallLiveCmdText.Text = "Gizli arka plan CMD oturumu başlatıldı...";

        SetBusy(true, $"{selected.Count} güncelleme sırayla indiriliyor ve sessizce kuruluyor...");
        var result = await _driverService.InstallUpdatesAsync(selected, progress, _pauseController, _installCts.Token, liveCmdProgress);
        InstallLiveCmdBorder.Visibility = Visibility.Collapsed;
        InstallTrackerPanel.Visibility = Visibility.Collapsed;
        SetBusy(false, $"Kurulum tamamlandı — Başarılı: {result.Succeeded}, Hatalı: {result.Failed}.");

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

        _trayIcon?.ShowBalloonTip(
            7000,
            result.Failed > 0
                ? $"AegisCore Pro — {result.Failed} Güncelleme Kurulamadı"
                : "AegisCore Pro — Güncellemeler Tamamlandı",
            result.NotificationText,
            result.Failed > 0 ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

        if (result.Failed > 0)
        {
            var failedCmdCandidates = selected
                .Where(s => s.InstallStatus.Contains("Hata", StringComparison.OrdinalIgnoreCase) && s.SupportsCmdUpgrade)
                .ToList();

            if (failedCmdCandidates.Count > 0)
            {
                var runInCmd = await ShowGlassConfirmAsync(
                    "Sessiz Modda Takılan Paketler — Görünür CMD Yedeği",
                    $"{failedCmdCandidates.Count} paket arka plan sessiz modda onay/yetki beklediği için tamamlanamadı.\n\nBu paketleri şimdi gerçek CMD penceresinde (Yönetici yetkisiyle) otomatik çalıştırıp tamamlamak ister misiniz?",
                    confirmText: "CMD Penceresinde Aç ve Güncelle",
                    cancelText: "Sonra",
                    monoDetails: result.SummaryMessage,
                    isDanger: false,
                    iconGlyph: "\uE756");

                if (runInCmd)
                {
                    var cmds = failedCmdCandidates
                        .Select(DriverService.BuildCmdCommandForCandidate)
                        .Where(c => !string.IsNullOrWhiteSpace(c))
                        .Cast<string>()
                        .ToList();
                    if (SafeCommandRunner.LaunchVisibleCmdWindow("Etkilesimli Paket Guncelleme", cmds, asAdmin: true))
                    {
                        _audit.Log("Görünür CMD", $"{cmds.Count} paket etkileşimli Yönetici CMD penceresinde başlatıldı", "Bilgi");
                        ShowToast("CMD Penceresi Açıldı", "Komutlar yeni açılan CMD penceresinde otomatik başlatıldı.", "info");
                    }
                    return;
                }
            }

            var openSites = await ShowGlassConfirmAsync(
                "Kurulum Sonucu & Resmi İndirme Yönlendirmesi",
                $"Güncellenemeyen {result.Failed} öğenin en güncel sürümünü doğrudan resmi üretici web sitelerinden indirmeniz için tarayıcıda açmak ister misiniz?",
                confirmText: "Resmi Siteleri Aç",
                cancelText: "Kapat",
                monoDetails: result.SummaryMessage,
                isDanger: true);

            if (openSites)
            {
                var urls = result.Failures
                    .Select(f => f.OfficialDownloadUrl)
                    .Where(u => !string.IsNullOrWhiteSpace(u) && u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(5)
                    .ToList();

                foreach (var url in urls)
                    Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });

                _audit.Log("Resmi İndirme", $"{urls.Count} resmi üretici/uygulama indirme sayfası tarayıcıda açıldı", "Bilgi");
            }
        }
        else
        {
            ShowToast("Kurulum Tamamlandı", $"{result.Succeeded} güncelleme başarıyla kuruldu.", "success");
            await RunFullScanAsync(false);
        }
    }

    private async void OpenSelectedVisibleCmd_Click(object sender, RoutedEventArgs e)
    {
        var targets = new List<UpdateCandidate>();
        var failedCmds = _allUpdates.Where(u => u.InstallStatus.Contains("Hata", StringComparison.OrdinalIgnoreCase) && u.SupportsCmdUpgrade).ToList();
        if (failedCmds.Count > 0)
            targets.AddRange(failedCmds);
        else if (UpdatesGrid.SelectedItem is UpdateCandidate focused && focused.SupportsCmdUpgrade)
            targets.Add(focused);
        else
            targets.AddRange(_allUpdates.Where(u => u.IsSelected && u.SupportsCmdUpgrade));

        if (targets.Count == 0)
        {
            ShowToast("CMD Paketi Seçilmedi", "Lütfen Python, pip, npm veya Winget tabanlı bir uygulama güncellemesi seçin.", "warn");
            return;
        }

        var cmds = targets
            .Select(DriverService.BuildCmdCommandForCandidate)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Cast<string>()
            .ToList();

        var confirmed = await ShowGlassConfirmAsync(
            "Görünür CMD Penceresinde Güncelle",
            $"Seçili {cmds.Count} paket görünür Windows CMD penceresinde (Yönetici modunda) otomatik çalıştırılacak:",
            confirmText: "CMD Penceresini Başlat",
            monoDetails: string.Join("\n", cmds.Select(c => $"> {c}")),
            iconGlyph: "\uE756");

        if (!confirmed) return;

        if (SafeCommandRunner.LaunchVisibleCmdWindow("Paket Guncelleyici", cmds, asAdmin: true))
        {
            _audit.Log("Görünür CMD", $"{cmds.Count} güncelleme komutu CMD penceresinde başlatıldı", "Başarılı");
            ShowToast("CMD Başlatıldı", $"{cmds.Count} komut görünür CMD penceresinde yürütülüyor.", "success");
        }
        else
        {
            ShowToast("CMD Açılamadı", "Yönetici izni reddedildi veya CMD başlatılamadı.", "warn");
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
            var failedItems = _allUpdates.Where(u => u.InstallStatus.Contains("Hata", StringComparison.OrdinalIgnoreCase)).ToList();
            targets = failedItems.Count > 0 ? failedItems : _allUpdates.Where(u => u.IsSelected).ToList();
        }

        if (targets.Count == 0)
        {
            ShowToast("Güncelleme Seçilmedi", "Resmi indirme sayfasını açmak istediğiniz satırı seçin.", "warn");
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
        ShowToast("Resmi Kaynak Açıldı", $"{openedUrls.Count} doğrulanmış HTTPS indirme sayfası açıldı.", "info");
    }

    private void PauseResumeInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_pauseController == null) return;
        if (_pauseController.IsPaused)
        {
            _pauseController.Resume();
            PauseInstallButton.Content = "Duraklat";
            InstallEtaText.Text = "Devam ediliyor...";
            ShowToast("Kurulum Devam Ediyor", "Güncelleme kuyruğu sürdürüldü.", "info");
        }
        else
        {
            _pauseController.Pause();
            PauseInstallButton.Content = "Devam Et";
            InstallEtaText.Text = "Mevcut adım bitince duraklatılacak...";
            ShowToast("Kurulum Duraklatıldı", "Mevcut paket tamamlandığında kuyruk bekletilecek.", "warn");
        }
    }

    private void CancelInstall_Click(object sender, RoutedEventArgs e)
    {
        _pauseController?.Resume();
        _installCts?.Cancel();
        InstallEtaText.Text = "İptal ediliyor...";
        ShowToast("İptal Ediliyor", "Güncelleme kuyruğu güvenli şekilde durduruluyor.", "warn");
    }

    // =========================================================================
    // PAGE 5: LIVE PROCESS MONITOR & TURBO MODAL BLOATWARE CLOSER
    // =========================================================================

    private async Task RefreshProcessListAsync()
    {
        var q = ProcessSearchBox.Text?.Trim() ?? "";
        var list = await _processMonitor.SampleProcessesAsync(_processSortBy, q);
        ProcessesGrid.ItemsSource = list;

        var bloatCount = list.Count(x => x.IsBloatware);
        var bloatRamMb = list.Where(x => x.IsBloatware).Sum(x => x.RamMb);
        ProcessMonitorSummary.Text = bloatCount > 0
            ? $"Toplam {list.Count} aktif süreç — {bloatCount} gereksiz arka plan uygulaması tespit edildi (~{bloatRamMb:F0} MB RAM tüketiyor)."
            : $"Toplam {list.Count} aktif süreç anlık izleniyor — gereksiz Windows arka plan uygulaması tespit edilmedi.";

        HighlightProcessSortPills();
    }

    private void HighlightProcessSortPills()
    {
        var activeBg = ResBrush("BgAccentSubtle");
        var activeBorder = ResBrush("AccentCyan");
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
            ShowToast("Süreç Seçilmedi", "Kapatmak istediğiniz uygulamayı tablodan seçin.", "warn");
            return;
        }

        var confirmed = await ShowGlassConfirmAsync(
            "Uygulamayı Güvenle Kapat",
            $"'{item.ProcessName}' uygulamasını kapatmak istediğinize emin misiniz?",
            confirmText: "Uygulamayı Kapat",
            monoDetails: $"Süreç: {item.DisplayName}\nPID: {item.ProcessId}  |  RAM: {item.RamText}  |  CPU: {item.CpuText}",
            isDanger: true);

        if (!confirmed) return;

        var (ok, msg) = _processMonitor.CloseProcessSafely(item);
        HeaderStatusText.Text = msg;
        ShowToast(ok ? "Uygulama Kapatıldı" : "Korumalı Süreç", msg, ok ? "success" : "warn");
        await RefreshProcessListAsync();
    }

    private async void CloseUnnecessaryApps_Click(object sender, RoutedEventArgs e)
    {
        var allProcs = await _processMonitor.SampleProcessesAsync("Bloat", "");
        var bloats = allProcs.Where(p => p.IsBloatware && !p.IsProtected).ToList();
        var estMb = bloats.Sum(b => b.RamMb);

        var preview = bloats.Count > 0
            ? string.Join("\n", bloats.Take(12).Select(b => $"• {b.ProcessName} (PID {b.ProcessId}) — {b.RamText}")) +
              $"\n\nTahmini Kazanılacak RAM: ~{estMb:F0} MB + Çalışma Kümesi Optimizasyonu"
            : "• Şu an açık gereksiz arka plan uygulaması yok; yalnızca güvenli RAM çalışma kümesi rahatlatılacak.";

        var confirmed = await ShowGlassConfirmAsync(
            "Tek Tuşla Turbo Hızlandırma",
            "Aşağıdaki gereksiz arka plan uygulamaları kapatılacak ve sistem belleği güvenli şekilde rahatlatılacak (kritik Windows süreçlerine dokunulmaz):",
            confirmText: "Turbo Hızlandırmayı Uygula",
            monoDetails: preview,
            iconGlyph: "\uE945");

        if (!confirmed) return;

        CloseBloatButton.IsEnabled = false;
        HeaderStatusText.Text = "Gereksiz Windows arka plan uygulamaları kapatılıyor ve RAM rahatlatılıyor...";
        try
        {
            var res = await _processMonitor.CloseUnnecessaryWindowsAppsAsync();
            HeaderStatusText.Text = res.Message;
            ShowToast("Turbo Hızlandırma Tamamlandı", res.Message, "success");
            await RefreshProcessListAsync();
        }
        finally
        {
            CloseBloatButton.IsEnabled = true;
        }
    }

    // =========================================================================
    // PAGE 8: MAINTENANCE BENTO TOOLS, GAMING RUNTIMES & LIVE CONSOLE
    // =========================================================================

    private async void UpgradeAllPythonPip_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Python ve pip paketleri arka plan gizli CMD oturumunda güncelleniyor...");
        PythonCmdSummaryText.Text = "Gizli CMD çalışıyor — alttaki canlı terminalden izleyebilirsiniz...";
        AppendToolsConsole("=== Arka Plan Gizli CMD: Python & pip Güncellemesi Başlatıldı ===");

        var liveProg = new Progress<string>(line =>
        {
            HeaderStatusText.Text = line;
            AppendToolsConsole(line);
        });

        var (ok, summary) = await _driverService.UpgradeAllPythonPipBackgroundAsync(liveProg);
        PythonCmdSummaryText.Text = summary;
        SetBusy(false, summary);
        ShowToast(ok ? "Python & pip Güncellendi" : "Python Bulunamadı", summary, ok ? "success" : "warn");
    }

    private async void LaunchPythonVisibleCmd_Click(object sender, RoutedEventArgs e)
    {
        var pyExe = await DriverService.DetectRealPythonExecutableAsync() ?? "python";
        var pyWinget = _allUpdates.FirstOrDefault(u =>
            !string.IsNullOrWhiteSpace(u.WingetId) &&
            u.WingetId.StartsWith("Python.Python", StringComparison.OrdinalIgnoreCase))?.WingetId;

        var cmds = new List<string>();
        if (!string.IsNullOrWhiteSpace(pyWinget))
            cmds.Add($"winget upgrade --id \"{pyWinget}\" --exact --accept-package-agreements --accept-source-agreements");
        else
            cmds.Add("winget upgrade --query Python.Python --accept-package-agreements --accept-source-agreements");

        cmds.Add($"{pyExe} -m pip install --upgrade pip setuptools wheel");
        foreach (var pipUpd in _allUpdates.Where(u => !string.IsNullOrWhiteSpace(u.PipPackageName)).Take(15))
        {
            cmds.Add($"{pyExe} -m pip install --upgrade \"{pipUpd.PipPackageName}\"");
        }

        if (SafeCommandRunner.LaunchVisibleCmdWindow("Python ve pip Guncelleyici", cmds, asAdmin: false))
        {
            _audit.Log("Görünür CMD", "Python & pip etkileşimli CMD oturumu açıldı", "Bilgi");
            ShowToast("Görünür CMD Açıldı", "Python ve pip güncelleme komutları CMD penceresinde başlatıldı.", "info");
        }
    }

    private async void ScanTempFiles_Click(object sender, RoutedEventArgs e)
    {
        TempCleanSummaryText.Text = "Kullanıcı geçici dosyaları (%TEMP%) taranıyor...";
        AppendToolsConsole("Kullanıcı %TEMP% dizini salt-okunur taranıyor...");
        var res = await _toolsService.ScanTempFilesAsync();
        var msg = $"Temizlenebilir güvenli geçici dosya: {res.UserTempMb:F1} MB ({res.UserTempFiles} dosya).";
        TempCleanSummaryText.Text = msg;
        AppendToolsConsole(msg);
        ShowToast("Önbellek Taraması", msg, "info");
    }

    private async void CleanTempFiles_Click(object sender, RoutedEventArgs e)
    {
        var confirmed = await ShowGlassConfirmAsync(
            "Güvenli Önbellek Temizliği",
            "Kullanıcı geçici klasöründeki (%TEMP%) kullanımda olmayan eski önbellek dosyaları temizlenecek. Sistem dosyalarına dokunulmaz.",
            confirmText: "Güvenle Temizle",
            iconGlyph: "\uE74D");
        if (!confirmed) return;

        TempCleanSummaryText.Text = "Güvenli temizlik yapılıyor...";
        AppendToolsConsole("Kullanımda olmayan eski %TEMP% dosyaları temizleniyor...");
        var (freedMb, deleted) = await _toolsService.CleanUserTempSafeAsync();
        var msg = $"Temizlik tamamlandı: {freedMb:F1} MB alan açıldı ({deleted} dosya silindi).";
        TempCleanSummaryText.Text = msg;
        AppendToolsConsole(msg);
        ShowToast("Önbellek Temizlendi", msg, "success");
    }

    private async void TestPing_Click(object sender, RoutedEventArgs e)
    {
        ToolsResultText.Text = "DNS gecikme testi yapılıyor...";
        AppendToolsConsole("Cloudflare (1.1.1.1) ve Google DNS (8.8.8.8) ICMP ping ölçülüyor...");
        var res = await _toolsService.TestNetworkPingAsync();
        ToolsResultText.Text = res;
        AppendToolsConsole(res);
        ShowToast("Ağ Gecikme Testi", res, "info");
    }

    private async void FlushDns_Click(object sender, RoutedEventArgs e)
    {
        AppendToolsConsole("ipconfig /flushdns çalıştırılıyor...");
        var (ok, msg) = await _toolsService.FlushDnsAsync();
        ToolsResultText.Text = msg;
        AppendToolsConsole(msg);
        ShowToast("DNS Önbelleği", msg, ok ? "success" : "warn");
    }

    private async void SfcVerifyOnly_Click(object sender, RoutedEventArgs e)
    {
        if (!SafeCommandRunner.IsAdministrator())
        {
            await PromptElevationAsync("Resmi Windows bütünlük doğrulaması (sfc /verifyonly) için Yönetici izni gerekir.");
            return;
        }
        SetBusy(true, "Windows sistem dosyalarının bütünlüğü salt-okunur doğrulanıyor (sfc /verifyonly)...");
        AppendToolsConsole("sfc /verifyonly başlatıldı (bu işlem 1-2 dakika sürebilir)...");
        var (ok, msg) = await _toolsService.RunSfcVerifyOnlyAsync();
        SetBusy(false, "Windows bütünlük doğrulaması tamamlandı.");
        AppendToolsConsole(msg.Length > 260 ? msg[..260] + "..." : msg);
        await ShowGlassNoticeAsync("Windows Sistem Bütünlüğü (SFC)", "Salt-okunur bütünlük doğrulaması tamamlandı.", monoDetails: msg, isWarning: !ok);
    }

    private void RefreshGameRuntimesUi()
    {
        _gameRuntimes = _toolsService.InspectGameRuntimes();
        GameRuntimesGrid.ItemsSource = _gameRuntimes;
        var installed = _gameRuntimes.Count(x => x.IsInstalled);
        var missing = _gameRuntimes.Count - installed;
        GameRuntimesSummaryText.Text = missing == 0
            ? $"Tüm temel oyun ve program kütüphaneleri ({installed}/{_gameRuntimes.Count}) sisteminizde eksiksiz kurulu."
            : $"{installed}/{_gameRuntimes.Count} kütüphane kurulu — {missing} eksik bileşen otomatik seçildi, tek tıkla tamamlayabilirsiniz.";
    }

    private void RefreshGameRuntimes_Click(object sender, RoutedEventArgs e)
    {
        RefreshGameRuntimesUi();
        AppendToolsConsole("DirectX, VC++ 2013-2022, .NET ve OpenAL çalışma zamanları denetlendi.");
        ShowToast("Oyun Bileşenleri", "Kütüphane durumları güncellendi.", "info");
    }

    private async void InstallSelectedGameRuntimes_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var targets = _gameRuntimes.Where(x => x.IsSelected).ToList();
        if (targets.Count == 0)
            targets = _gameRuntimes.Where(x => !x.IsInstalled && x.CanInstallViaWinget).ToList();

        if (targets.Count == 0)
        {
            ShowToast("Eksik Bileşen Yok", "Kurulacak seçili veya eksik kütüphane bulunamadı.", "info");
            return;
        }

        InstallGameRuntimesButton.IsEnabled = false;
        SetBusy(true, $"{targets.Count} oyun/program bileşeni resmi Microsoft paketleriyle sessizce kuruluyor...");
        try
        {
            var prog = new Progress<string>(msg =>
            {
                HeaderStatusText.Text = msg;
                GameRuntimesSummaryText.Text = msg;
                AppendToolsConsole(msg);
            });
            var (_, failed, summary) = await _toolsService.InstallGameRuntimesAsync(targets, prog);
            RefreshGameRuntimesUi();
            SetBusy(false, summary);
            AppendToolsConsole(summary);
            ShowToast("Oyun & Program Bileşenleri", summary, failed > 0 ? "warn" : "success");
        }
        finally
        {
            InstallGameRuntimesButton.IsEnabled = true;
        }
    }

    private void RefreshStartupApps_Click(object sender, RoutedEventArgs e)
    {
        StartupAppsGrid.ItemsSource = _toolsService.GetStartupApps();
        ShowToast("Başlangıç Yöneticisi", "Başlangıç uygulamaları yenilendi.", "info");
    }

    private void ToggleStartupApp_Click(object sender, RoutedEventArgs e)
    {
        if (StartupAppsGrid.SelectedItem is not StartupAppItem item)
        {
            ShowToast("Uygulama Seçilmedi", "Açmak veya kapatmak istediğiniz başlangıç öğesini seçin.", "warn");
            return;
        }
        var (ok, msg) = _toolsService.ToggleStartupApp(item);
        StartupAppsGrid.ItemsSource = _toolsService.GetStartupApps();
        AppendToolsConsole(msg);
        ShowToast("Başlangıç Yöneticisi", msg, ok ? "success" : "warn");
    }

    // =========================================================================
    // PAGE 6: DRIVER STORE CLEANUP
    // =========================================================================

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
        ShowToast("Toplu Seçim", count > 0 ? $"{count} temizlenebilir OEM paketi seçildi." : "Temizlenebilir paket bulunamadı.", count > 0 ? "info" : "warn");
    }

    private void SelectOldDrivers_Click(object sender, RoutedEventArgs e)
    {
        int count = 0;
        foreach (var pkg in _allStorePackages)
        {
            pkg.IsSelected = pkg.Usage == DriverPackageUsage.SupersededOld;
            if (pkg.IsSelected) count++;
        }
        ShowToast("Eski Sürümler", count > 0 ? $"{count} eski sürüm OEM paketi seçildi." : "Eski sürüm sürücü paketi bulunamadı.", "info");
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
        ShowToast("Sürücü Deposu Tarandı", $"{_allStorePackages.Count} OEM paketi analiz edildi.", "success");
    }

    private async void RemoveSelectedDrivers_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _allStorePackages.Where(p => p.IsSelected && p.IsSafeCandidate).ToList();
        if (selected.Count == 0)
        {
            ShowToast("Paket Seçilmedi", "Kaldırılacak en az bir eski veya kullanılmayan OEM paketi seçin (aktif paketler korumalıdır).", "warn");
            return;
        }

        if (!SafeCommandRunner.IsAdministrator())
        {
            await PromptElevationAsync("Eski sürücü paketlerini yedekleyip kaldırmak için Yönetici izni gerekir.");
            return;
        }

        var listPreview = string.Join("\n", selected.Take(10).Select(p =>
            $"• {p.PublishedName} ({p.OriginalName}) — v{p.DriverVersion} [{p.UsageLabel}]")) +
            (selected.Count > 10 ? $"\n... ve {selected.Count - 10} paket daha" : "");

        var confirmed = await ShowGlassConfirmAsync(
            $"Eski Sürücü Kaldırma Onayı ({selected.Count} Paket)",
            "Her paket silinmeden ÖNCE Yedekleme Kasasına kopyalanacaktır. Yedek alınamazsa silme işlemi otomatik iptal edilir.",
            confirmText: "Yedekle ve Kaldır",
            monoDetails: listPreview,
            isDanger: true,
            iconGlyph: "\uE74D");

        if (!confirmed) return;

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

        if (errors.Count > 0)
            await ShowGlassNoticeAsync("Temizlik Sonucu", $"{removed} paket yedeklenip kaldırıldı; bazı paketler Windows koruması nedeniyle atlandı.", string.Join("\n", errors.Take(6)), isWarning: true);
        else
            ShowToast("Temizlik Tamamlandı", $"{removed} eski sürücü paketi kasaya yedeklendi ve temizlendi.", "success");
    }

    // =========================================================================
    // PAGE 7: BACKUP VAULT & OFFLINE PACKS
    // =========================================================================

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
        if (_allStorePackages.Count == 0)
        {
            SetBusy(true, "Aktif OEM sürücüleri taranıyor...");
            if (_allInstalledDrivers.Count == 0)
                _allInstalledDrivers = await _driverService.GetInstalledDriversAsync();
            _allStorePackages = await _driverService.AnalyzeDriverStoreAsync(_allInstalledDrivers);
            SetBusy(false, "OEM sürücü analizi hazır.");
        }

        var activeOems = _allStorePackages.Where(p => p.Usage == DriverPackageUsage.Active).ToList();
        if (activeOems.Count == 0)
        {
            ShowToast("OEM Paketi Bulunamadı", "Yedeklenecek aktif üçüncü parti OEM sürücüsü bulunamadı.", "warn");
            return;
        }

        var confirmed = await ShowGlassConfirmAsync(
            "Tam Aktif Sürücü Yedeği",
            $"Sistemdeki {activeOems.Count} aktif üçüncü parti OEM sürücü paketi Yedekleme Kasasına kopyalanacak. Devam edilsin mi?",
            confirmText: "Tümünü Kasaya Yedekle",
            iconGlyph: "\uE74E");
        if (!confirmed) return;

        SetBusy(true, $"{activeOems.Count} aktif sürücü yedekleniyor...");
        int okCount = 0;
        foreach (var pkg in activeOems)
        {
            var (ok, _, _) = await _vaultService.BackupDriverPackageAsync(pkg, "Kullanıcı tarafından tam sürücü yedeği");
            if (ok) okCount++;
        }

        LoadBackupsIntoUi();
        SetBusy(false, $"{okCount}/{activeOems.Count} sürücü Yedekleme Kasasına kaydedildi.");
        ShowToast("Tam Yedekleme Tamamlandı", $"{okCount} aktif sürücü Yedekleme Kasasına kaydedildi.", "success");
    }

    private async void RestoreSelectedBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var targets = _backups.Where(b => b.IsSelected).ToList();
        if (targets.Count == 0 && VaultGrid.SelectedItem is BackupRecord single)
            targets.Add(single);

        if (targets.Count == 0)
        {
            ShowToast("Yedek Seçilmedi", "Geri yüklemek (Rollback) istediğiniz en az bir yedeği seçin.", "warn");
            return;
        }

        if (!SafeCommandRunner.IsAdministrator())
        {
            await PromptElevationAsync("Yedekten sürücü geri yüklemek (Rollback) için Yönetici izni gerekir.");
            return;
        }

        var preview = string.Join("\n", targets.Take(8).Select(r => $"• {r.OriginalName} ({r.PublishedName}) — v{r.DriverVersion}"));
        var confirmed = await ShowGlassConfirmAsync(
            "Sürücü Geri Yükleme (Rollback) Onayı",
            $"Seçili {targets.Count} yedek sürücü paketi sisteme tekrar kurulacak:",
            confirmText: "Yedekten Geri Yükle",
            monoDetails: preview);
        if (!confirmed) return;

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
        if (errs.Count > 0)
            await ShowGlassNoticeAsync("Geri Yükleme Sonucu", $"{restored} sürücü geri yüklendi.", string.Join("\n", errs.Take(5)), isWarning: true);
        else
            ShowToast("Rollback Başarılı", $"{restored} sürücü başarıyla eski sürümüne döndürüldü.", "success");
    }

    private async void DeleteSelectedBackup_Click(object sender, RoutedEventArgs e)
    {
        var targets = _backups.Where(b => b.IsSelected).ToList();
        if (targets.Count == 0 && VaultGrid.SelectedItem is BackupRecord single)
            targets.Add(single);

        if (targets.Count == 0)
        {
            ShowToast("Yedek Seçilmedi", "Kasadan silmek istediğiniz yedek kayıtlarını seçin.", "warn");
            return;
        }

        var confirmed = await ShowGlassConfirmAsync(
            "Yedek Kayıtlarını Sil",
            $"Seçili {targets.Count} yedeği kasadan kalıcı olarak silmek istiyor musunuz?",
            confirmText: "Kalıcı Olarak Sil",
            isDanger: true,
            iconGlyph: "\uE74D");
        if (!confirmed) return;

        foreach (var rec in targets)
            _vaultService.DeleteBackupRecord(rec);

        LoadBackupsIntoUi();
        ShowToast("Yedekler Silindi", $"{targets.Count} yedek kaydı kasadan kaldırıldı.", "info");
    }

    private void LaunchSystemRestoreUi_Click(object sender, RoutedEventArgs e)
    {
        _vaultService.LaunchWindowsSystemRestoreUi();
        ShowToast("Sistem Geri Yükleme", "Windows Sistem Geri Yükleme sihirbazı (rstrui.exe) başlatıldı.", "info");
    }

    private async void ExportOfflineNetworkPack_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        using var dlg = new Forms.FolderBrowserDialog
        {
            Description = "Çevrimdışı Ağ Sürücüsü Paketinin (Wi-Fi / Ethernet / Bluetooth) kaydedileceği USB veya klasörü seçin",
            UseDescriptionForTitle = true
        };
        if (dlg.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath)) return;

        SetBusy(true, "Aktif Wi-Fi, Ethernet ve Bluetooth sürücüleri SHA-256 doğrulamalı çevrimdışı pakete aktarılıyor...");
        if (_allStorePackages.Count == 0)
        {
            if (_allInstalledDrivers.Count == 0)
                _allInstalledDrivers = await _driverService.GetInstalledDriversAsync();
            _allStorePackages = await _driverService.AnalyzeDriverStoreAsync(_allInstalledDrivers);
        }

        var packDir = Path.Combine(dlg.SelectedPath, $"AegisCore_Cevrimdisi_Ag_Paketi_{DateTime.Now:yyyyMMdd}");
        var (ok, _, msg) = await _vaultService.ExportOfflineNetworkDriverPackAsync(packDir, _allStorePackages);
        SetBusy(false, ok ? "Çevrimdışı Ağ Paketi hazırlandı." : "Çevrimdışı Ağ Paketi oluşturulamadı.");
        await ShowGlassNoticeAsync("Çevrimdışı Ağ Kurtarma Paketi", msg, isWarning: !ok);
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
        await ShowGlassNoticeAsync("Çevrimdışı Tam Sürücü Paketi", msg, isWarning: !ok);
    }

    private async void InstallOfflineFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (!SafeCommandRunner.IsAdministrator())
        {
            await PromptElevationAsync("Çevrimdışı klasörden sürücü kurmak için Yönetici izni gerekir.");
            return;
        }

        using var dlg = new Forms.FolderBrowserDialog
        {
            Description = "İçinde .inf sürücü dosyaları bulunan çevrimdışı klasörü seçin",
            UseDescriptionForTitle = true
        };
        if (dlg.ShowDialog() != Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath)) return;

        var confirmed = await ShowGlassConfirmAsync(
            "Çevrimdışı Saf Sürücü Kurulumu",
            "Seçilen klasör SHA-256 bütünlük kontrolü, Windows Defender taraması ve Bloatware filtresinden geçirilerek yalnızca saf .inf sürücüleri kurulacaktır.",
            confirmText: "Doğrula ve Kur",
            monoDetails: dlg.SelectedPath);
        if (!confirmed) return;

        SetBusy(true, "SHA-256, Defender ve Bloatware kontrolüyle çevrimdışı sürücüler kuruluyor...");
        var (ok, msg) = await _vaultService.InstallOfflineDriverFolderAsync(dlg.SelectedPath);
        SetBusy(false, ok ? "Çevrimdışı sürücü kurulumu tamamlandı." : "Çevrimdışı kurulum uyarılı tamamlandı.");
        await ShowGlassNoticeAsync("Çevrimdışı Kurulum Sonucu", msg, isWarning: !ok);
    }

    // =========================================================================
    // PAGE 9 & 10: THEMES, SETTINGS, AUDIT FILTERS & SELF-UPDATER
    // =========================================================================

    private void AuditCategoryFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag)
        {
            _auditCategoryFilter = tag;
            ApplyAuditFilter();
        }
    }

    private void AuditSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyAuditFilter();

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        _settings.RuleBlockUnsignedDrivers = ChkRuleUnsignedBlock.IsChecked == true;
        _settings.RuleAutoAlertCryptoAnomaly = ChkRuleCryptoAlert.IsChecked == true;
        _settings.RuleAutoThermalAlert = ChkRuleThermalAlert.IsChecked == true;
        _settings.RuleMandatoryBackupBeforeChange = ChkRuleMandatoryBackup.IsChecked == true;
        _settings.RuleEnforceHttpsSha256Defender = ChkRuleHttpsSha256.IsChecked == true;
        _settings.DoNotDisturbMode = ChkGlobalDnd.IsChecked == true;

        _settings.AutoMonitorEnabled = ChkAutoMonitor.IsChecked == true;
        _settings.MinimizeToTray = ChkMinimizeTray.IsChecked == true;
        _settings.NotifyOnUpdates = ChkNotifications.IsChecked == true;
        _settings.NotifyOnlyCritical = ChkNotifyOnlyCritical.IsChecked == true;
        _settings.WhqlOnlyMode = ChkWhqlOnly.IsChecked == true || _settings.RuleBlockUnsignedDrivers;
        _settings.AutoBackupBeforeInstall = ChkAutoBackupBeforeInstall.IsChecked == true || _settings.RuleMandatoryBackupBeforeChange;
        _settings.IncludeAppUpdates = ChkIncludeApps.IsChecked == true;
        _settings.StartWithWindows = ChkStartWithWindows.IsChecked == true;

        ChkWhqlOnly.IsChecked = _settings.WhqlOnlyMode;
        ChkAutoBackupBeforeInstall.IsChecked = _settings.AutoBackupBeforeInstall;
        if (DriversWhqlBadge != null)
            DriversWhqlBadge.Text = _settings.WhqlOnlyMode ? "WHQL Zorunlu ✓" : "Dijital İmzalı ✓";

        _toolsService.SetStartWithWindows(_settings.StartWithWindows);
        ApplyCurrentThemeAndRefresh();

        if (CmbInterval.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var mins))
            _settings.CheckIntervalMinutes = mins;

        _settingsService.Save(_settings);
        ConfigureMonitorTimer();
        RebuildCriticalAlerts();
        _audit.Log("Güvenlik Kuralları", "Otomatik güvenlik kuralları ve izleme politikası kaydedildi", "Başarılı",
            $"WHQL Engel: {_settings.RuleBlockUnsignedDrivers}, Kripto Uyarı: {_settings.RuleAutoAlertCryptoAnomaly}, Zorunlu Yedek: {_settings.RuleMandatoryBackupBeforeChange}, DND: {_settings.DoNotDisturbMode}");

        ShowToast("Kurallar & Ayarlar Kaydedildi", "Otomatik güvenlik kuralları anında devreye alındı.", "success");
    }

    // =========================================================================
    // GLOBAL DND, CRITICAL ALERT CENTER, S.M.A.R.T./THERMAL, LEFTOVERS, REGISTRY & WIZARD
    // =========================================================================

    private void GlobalDndToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.DoNotDisturbMode = ChkGlobalDnd.IsChecked == true;
        _settingsService.Save(_settings);
        RebuildCriticalAlerts();
        _audit.Log("Rahatsız Etme", _settings.DoNotDisturbMode ? "Rahatsız Etme Modu etkinleştirildi (arka plan bildirimleri sessiz)" : "Rahatsız Etme Modu kapatıldı", "Bilgi");
        ShowToast(_settings.DoNotDisturbMode ? "Rahatsız Etme Aktif" : "Bildirimler Açık",
            _settings.DoNotDisturbMode ? "Oyun/çalışma sırasında arka plan bildirim pencereleri sessize alındı." : "Standart güvenlik ve güncelleme bildirimleri aktif.",
            "info");
    }

    private void ToggleAlertDrawer_Click(object sender, RoutedEventArgs e)
    {
        RebuildCriticalAlerts();
        AlertDrawerOverlay.Visibility = AlertDrawerOverlay.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void ClearAlerts_Click(object sender, RoutedEventArgs e)
    {
        _criticalAlerts.Clear();
        UpdateGlobalAlertBadgeUi();
        AlertDrawerEmptyText.Visibility = Visibility.Visible;
    }

    private void AlertItemNavigate_Click(object sender, RoutedEventArgs e)
    {
        AlertDrawerOverlay.Visibility = Visibility.Collapsed;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string navTag)
            SetActiveNav(navTag);
    }

    private void InspectSuspiciousFromDash_Click(object sender, RoutedEventArgs e)
    {
        SetActiveNav(_cryptoAnomalies.Count > 0 ? "System" : "Processes");
    }

    private void UpdateDashThermalAndSmartCard()
    {
        if (DashCpuTempBadge == null) return;
        var o = _currentOverview;

        DashCpuTempBadge.Text = o.CpuThermalZoneTempC.HasValue
            ? $"CPU: {o.CpuThermalZoneTempC.Value}°C (%{o.CpuLoadPercent})"
            : $"CPU Yük: %{o.CpuLoadPercent}";

        DashGpuTempBadge.Text = _lastGpuTempC.HasValue
            ? $"GPU: {_lastGpuTempC.Value}°C"
            : (o.Gpus.Count > 0 ? "GPU: Normal / Uyku" : "GPU: Dahili");
        DashGpuTempBadge.Foreground = (_lastGpuTempC ?? 45) >= _settings.ThermalAlertThresholdC
            ? ResBrush("AccentRed")
            : ResBrush("AccentGreen");

        var maxDiskTemp = o.SmartDrives.Where(d => d.TemperatureC.HasValue).Select(d => d.TemperatureC!.Value).DefaultIfEmpty(0).Max();
        var minLife = o.SmartDrives.Select(d => d.RemainingLifePercent).DefaultIfEmpty(100).Min();
        DashDiskTempBadge.Text = maxDiskTemp > 0
            ? $"Disk: {maxDiskTemp}°C · Ömür %{minLife}"
            : $"S.M.A.R.T. Ömür: %{minLife}";
        DashDiskTempBadge.Foreground = (maxDiskTemp >= 68 || minLife < 80) ? ResBrush("AccentAmber") : ResBrush("AccentGreen");

        var totalErrors = o.SmartDrives.Sum(d => d.ReadWriteErrors);
        DashSmartThermalSummaryText.Text =
            $"{o.SmartDrives.Count} fiziksel disk S.M.A.R.T. ile izleniyor — En düşük kalan ömür: %{minLife}  •  Okuma/Yazma hatası: {totalErrors}  •  Termal Eşik: {_settings.ThermalAlertThresholdC}°C";

        if (SysThermalHeaderBadge != null)
        {
            SysThermalHeaderBadge.Text = _lastGpuTempC.HasValue
                ? $"GPU {_lastGpuTempC.Value}°C  •  Disk {(maxDiskTemp > 0 ? $"{maxDiskTemp}°C" : "Serin")}"
                : $"Disk {(maxDiskTemp > 0 ? $"{maxDiskTemp}°C" : "Serin")}  •  Termal Normal";
        }
    }

    private async Task RefreshCryptoAnomaliesAndThermalUiAsync()
    {
        var procs = await _processMonitor.SampleProcessesAsync("Anomaly", "");
        _cryptoAnomalies = procs.Where(p => p.IsCryptoOrAnomaly).ToList();
        CryptoAnomaliesGrid.ItemsSource = _cryptoAnomalies;

        if (_cryptoAnomalies.Count > 0)
        {
            var top = _cryptoAnomalies[0];
            CryptoAnomalySummaryText.Text = $"DİKKAT: {_cryptoAnomalies.Count} anormal/şüpheli süreç tespit edildi! ({top.ProcessName} — {top.AnomalyReason})";
            CryptoAnomalySummaryText.Foreground = ResBrush("AccentRed");

            DashSuspiciousProcessStrip.Background = ResBrush("WarnBannerBg");
            DashSuspiciousProcessStrip.BorderBrush = ResBrush("AccentRed");
            DashSuspiciousIcon.Text = "\uE7BA";
            DashSuspiciousIcon.Foreground = ResBrush("AccentRed");
            DashSuspiciousText.Text = $"ŞÜPHELİ SÜREÇ / ANORMAL KAYNAK UYARISI: {top.ProcessName} (PID {top.ProcessId}) — {top.AnomalyReason}";
            DashSuspiciousText.Foreground = ResBrush("WarnBannerText");
            DashSuspiciousActionBtn.Content = "Hemen Durdur / İncele →";
        }
        else
        {
            CryptoAnomalySummaryText.Text = "Gizli kripto madenci imzası veya penceresiz yüksek CPU/GPU tüketen süreç bulunmadı.";
            CryptoAnomalySummaryText.Foreground = ResBrush("AccentGreen");

            DashSuspiciousProcessStrip.Background = ResBrush("TrustBannerBg");
            DashSuspiciousProcessStrip.BorderBrush = ResBrush("TrustBannerBorder");
            DashSuspiciousIcon.Text = "\uEA18";
            DashSuspiciousIcon.Foreground = ResBrush("TrustBannerText");
            DashSuspiciousText.Text = "Şüpheli Süreç & Kripto Kalkanı Aktif — Gizli yüksek CPU/GPU tüketen veya imzasız anormal süreç tespit edilmedi.";
            DashSuspiciousText.Foreground = ResBrush("TrustBannerText");
            DashSuspiciousActionBtn.Content = "Canlı Süreçleri İncele →";
        }

        UpdateDashThermalAndSmartCard();
        RebuildCriticalAlerts();
    }

    private void RebuildCriticalAlerts()
    {
        _criticalAlerts.Clear();

        if (_settings.RuleAutoAlertCryptoAnomaly)
        {
            foreach (var anom in _cryptoAnomalies.Take(5))
            {
                _criticalAlerts.Add(new CriticalAlertItem
                {
                    Severity = "Kritik",
                    Category = "Kripto / Kaynak",
                    Title = $"Anormal Süreç: {anom.ProcessName} (PID {anom.ProcessId})",
                    Detail = $"{anom.AnomalyReason} — RAM: {anom.RamText}, CPU: {anom.CpuText}",
                    TargetNavPage = "System",
                    RelatedPid = anom.ProcessId
                });
            }
        }

        foreach (var f in _lastSecurityReport.Findings.Take(6))
        {
            _criticalAlerts.Add(new CriticalAlertItem
            {
                Severity = f.Severity,
                Category = f.Category,
                Title = $"Güvenlik Kalkanı: {f.Target}",
                Detail = f.Description,
                TargetNavPage = "Security",
                RelatedPid = f.ProcessId
            });
        }

        if (_settings.RuleAutoThermalAlert)
        {
            if (_lastGpuTempC.HasValue && _lastGpuTempC.Value >= _settings.ThermalAlertThresholdC)
            {
                _criticalAlerts.Add(new CriticalAlertItem
                {
                    Severity = "Kritik",
                    Category = "Sıcaklık",
                    Title = $"Yüksek GPU Sıcaklığı ({_lastGpuTempC.Value}°C)",
                    Detail = $"Belirlenen güvenli termal eşik ({_settings.ThermalAlertThresholdC}°C) aşıldı.",
                    TargetNavPage = "System"
                });
            }

            foreach (var sd in _currentOverview.SmartDrives.Where(d => (d.TemperatureC ?? 0) >= 68 || d.RemainingLifePercent < 75))
            {
                _criticalAlerts.Add(new CriticalAlertItem
                {
                    Severity = "Uyarı",
                    Category = "S.M.A.R.T.",
                    Title = $"Disk S.M.A.R.T. Uyarısı: {sd.DriveName}",
                    Detail = $"Kalan Ömür: %{sd.RemainingLifePercent}, Sıcaklık: {sd.TemperatureDisplay}, Hata: {sd.ErrorsDisplay}",
                    TargetNavPage = "System"
                });
            }
        }

        foreach (var errDrv in _allInstalledDrivers.Where(d => d.ErrorCode != 0).Take(4))
        {
            _criticalAlerts.Add(new CriticalAlertItem
            {
                Severity = "Uyarı",
                Category = "Sürücü Hatası",
                Title = $"Hatalı Aygıt Sürücüsü: {errDrv.DeviceName}",
                Detail = $"PnP Hata Kodu {errDrv.ErrorCode} ({errDrv.VenDevCode}) — Yardım & Ayarlar asistanından onarabilirsiniz.",
                TargetNavPage = "Settings"
            });
        }

        UpdateGlobalAlertBadgeUi();
    }

    private void UpdateGlobalAlertBadgeUi()
    {
        if (GlobalAlertCountText == null) return;
        int count = _criticalAlerts.Count;
        GlobalAlertCountText.Text = count.ToString();
        AlertDrawerEmptyText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (count > 0)
        {
            GlobalAlertBadge.Background = ResBrush("AccentRed");
            GlobalAlertBadge.BorderBrush = ResBrush("AccentRed");
            GlobalAlertCountText.Foreground = System.Windows.Media.Brushes.White;
            TitleShieldDot.Fill = ResBrush("AccentAmber");
            TitleShieldStatusText.Text = _settings.DoNotDisturbMode
                ? $"Rahatsız Etme · {count} Uyarı"
                : $"Kritik Uyarı · {count} Bildirim";
        }
        else
        {
            GlobalAlertBadge.Background = ResBrush("TrustBannerBg");
            GlobalAlertBadge.BorderBrush = ResBrush("TrustBannerBorder");
            GlobalAlertCountText.Foreground = ResBrush("TrustBannerText");
            TitleShieldDot.Fill = ResBrush("AccentGreen");
            TitleShieldStatusText.Text = _settings.DoNotDisturbMode
                ? "Rahatsız Etme Modu · 0 Tehdit"
                : "Sistem Korunuyor · 0 Tehdit";
        }
    }

    private async void ScanCryptoAnomalies_Click(object sender, RoutedEventArgs e)
    {
        await RefreshCryptoAnomaliesAndThermalUiAsync();
        ShowToast("Kripto & Kaynak Taraması",
            _cryptoAnomalies.Count == 0 ? "Şüpheli kripto madenci veya anormal yük tespit edilmedi." : $"{_cryptoAnomalies.Count} anormal süreç tespit edildi!",
            _cryptoAnomalies.Count == 0 ? "success" : "danger");
    }

    private async void StopSelectedAnomalyProcess_Click(object sender, RoutedEventArgs e)
    {
        var target = CryptoAnomaliesGrid.SelectedItem as ProcessUsageItem ?? _cryptoAnomalies.FirstOrDefault();
        if (target == null)
        {
            ShowToast("Anormal Süreç Yok", "Sonlandırılacak şüpheli/anormal bir süreç bulunmuyor.", "info");
            return;
        }

        var confirmed = await ShowGlassConfirmAsync(
            "Anormal / Kripto Şüpheli Süreci Durdur",
            $"'{target.ProcessName}' (PID: {target.ProcessId}) sürecini hemen durdurmak istiyor musunuz?",
            confirmText: "Süreci Sonlandır",
            monoDetails: $"Neden: {target.AnomalyReason}\nCPU: {target.CpuText}  |  RAM: {target.RamText}\nYol: {target.ExecutablePath}",
            isDanger: true);

        if (!confirmed) return;

        var (ok, msg) = _processMonitor.CloseProcessSafely(target);
        ShowToast(ok ? "Anormal Süreç Durduruldu" : "Kapatılamadı", msg, ok ? "success" : "warn");
        await RefreshCryptoAnomaliesAndThermalUiAsync();
    }

    private async void ScanDriverLeftovers_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Eski OEM sürücü paketleri ve kurulum sonrası üretici kalıntı klasörleri taranıyor...");
        if (_allStorePackages.Count == 0)
        {
            if (_allInstalledDrivers.Count == 0)
                _allInstalledDrivers = await _driverService.GetInstalledDriversAsync();
            _allStorePackages = await _driverService.AnalyzeDriverStoreAsync(_allInstalledDrivers);
        }
        _driverLeftovers = await _toolsService.ScanDriverLeftoversAsync(_allStorePackages);
        DriverLeftoversGrid.ItemsSource = _driverLeftovers;
        var mb = _driverLeftovers.Sum(x => x.SizeMb);
        LeftoversSummaryText.Text = $"Toplam {_driverLeftovers.Count} temizlenebilir sürücü kalıntısı bulundu (~{mb:F1} MB kurulum önbelleği).";
        AppendToolsConsole(LeftoversSummaryText.Text);
        SetBusy(false, LeftoversSummaryText.Text);
        ShowToast("Kalıntı Taraması Tamamlandı", LeftoversSummaryText.Text, "info");
    }

    private async void CleanDriverLeftovers_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _driverLeftovers.Where(x => x.IsSelected).ToList();
        if (selected.Count == 0)
        {
            ShowToast("Kalıntı Seçilmedi", "Temizlemek için önce 'Kalıntıları Tara' düğmesine basıp öğe seçin.", "warn");
            return;
        }

        if (selected.Any(x => !x.IsDirectoryCache) && !SafeCommandRunner.IsAdministrator())
        {
            await PromptElevationAsync("OEM sürücü deposu kalıntılarını yedekleyip kaldırmak için Yönetici izni gerekir.");
            return;
        }

        var confirmed = await ShowGlassConfirmAsync(
            $"Sürücü Kalıntısı Temizliği ({selected.Count} Öğe)",
            "Seçilen üretici kurulum önbellekleri ve eski OEM sürücü kopyaları (önce Yedekleme Kasasına yedeklenerek) güvenle temizlenecek.",
            confirmText: "Yedekle ve Temizle",
            monoDetails: string.Join("\n", selected.Take(10).Select(x => $"• [{x.Category}] {x.Name} ({x.SizeDisplay})")));
        if (!confirmed) return;

        SetBusy(true, "Sürücü kalıntıları yedeklenerek temizleniyor...");
        var (_, _, summary) = await _toolsService.CleanDriverLeftoversAsync(selected, _vaultService);
        LoadBackupsIntoUi();
        _allStorePackages = await _driverService.AnalyzeDriverStoreAsync(_allInstalledDrivers);
        _driverLeftovers = await _toolsService.ScanDriverLeftoversAsync(_allStorePackages);
        DriverLeftoversGrid.ItemsSource = _driverLeftovers;
        LeftoversSummaryText.Text = summary;
        AppendToolsConsole(summary);
        SetBusy(false, summary);
        ShowToast("Sürücü Kalıntıları Temizlendi", summary, "success");
    }

    private async void ScanRegistryIssues_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Kayıt Defteri kırık uygulama ve başlangıç referansları salt-okunur taranıyor...");
        _registryIssues = await _toolsService.ScanRegistryIssuesAsync();
        RegistryIssuesGrid.ItemsSource = _registryIssues;
        RegistrySummaryText.Text = _registryIssues.Count == 0
            ? "Kayıt Defteriniz temiz — silinmiş dosyalara işaret eden kırık kullanıcı kaydı bulunamadı."
            : $"{_registryIssues.Count} yetim/kırık kayıt bulundu. Onarım öncesi otomatik .reg yedeği alınır.";
        AppendToolsConsole(RegistrySummaryText.Text);
        SetBusy(false, RegistrySummaryText.Text);
        ShowToast("Kayıt Defteri Taraması", RegistrySummaryText.Text, "success");
    }

    private async void CleanRegistryIssues_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        var selected = _registryIssues.Where(x => x.IsSelected).ToList();
        if (selected.Count == 0)
        {
            ShowToast("Kayıt Seçilmedi", "Onarmak için önce 'Kayıt Defterini Tara' ile kırık kayıtları tarayın.", "warn");
            return;
        }

        var confirmed = await ShowGlassConfirmAsync(
            $"Güvenli Kayıt Defteri Onarımı ({selected.Count} Kayıt)",
            "İşlemden hemen önce etkilenen anahtarların tam .reg yedeği alınacaktır. Dilediğiniz an tek tıkla geri yükleyebilirsiniz (Rollback).",
            confirmText: ".reg Yedek Al ve Onar",
            monoDetails: string.Join("\n", selected.Take(10).Select(x => $"• [{x.IssueType}] {x.BrokenTargetPath}")));
        if (!confirmed) return;

        SetBusy(true, "Kayıt Defteri .reg yedeği alınıyor ve kırık kayıtlar temizleniyor...");
        var (ok, _, _, msg) = await _toolsService.BackupAndCleanRegistryIssuesAsync(selected);
        _registryIssues = await _toolsService.ScanRegistryIssuesAsync();
        RegistryIssuesGrid.ItemsSource = _registryIssues;
        RegistrySummaryText.Text = msg;
        AppendToolsConsole(msg);
        SetBusy(false, msg);
        ShowToast("Kayıt Defteri Onarıldı", msg, ok ? "success" : "warn");
    }

    private async void RollbackRegistry_Click(object sender, RoutedEventArgs e)
    {
        var latest = _toolsService.GetLatestRegistryBackupPath();
        if (string.IsNullOrWhiteSpace(latest))
        {
            ShowToast("Yedek Bulunamadı", "Henüz alınmış bir Kayıt Defteri (.reg) yedeği bulunmuyor.", "info");
            return;
        }

        var confirmed = await ShowGlassConfirmAsync(
            "Kayıt Defteri Rollback (.reg Geri Yükleme)",
            "Son alınan Kayıt Defteri yedeği sisteme geri aktarılacak. Onaylıyor musunuz?",
            confirmText: "Yedeği Geri Yükle",
            monoDetails: latest);
        if (!confirmed) return;

        var (ok, msg) = await _toolsService.RestoreLatestRegistryBackupAsync();
        AppendToolsConsole(msg);
        ShowToast("Kayıt Defteri Rollback", msg, ok ? "success" : "warn");
    }

    // --- STEP-BY-STEP TROUBLESHOOTING WIZARD ---

    private async void DiagnoseAllScenarios_Click(object sender, RoutedEventArgs e)
    {
        foreach (var sc in _troubleshootScenarios)
            await DiagnoseSingleScenarioAsync(sc);
        ShowToast("Sorun Giderme Asistanı", "4 temel sistem senaryosu adım adım teşhis edildi.", "success");
    }

    private async void RunScenarioDiagnose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string id)
        {
            var sc = _troubleshootScenarios.FirstOrDefault(x => x.Id == id);
            if (sc != null) await DiagnoseSingleScenarioAsync(sc);
        }
    }

    private async Task DiagnoseSingleScenarioAsync(TroubleshootScenario sc)
    {
        sc.StatusBadge = "Taranıyor...";
        switch (sc.Id)
        {
            case "audio":
            {
                var svc = await SafeCommandRunner.RunPowerShellAsync("(Get-Service Audiosrv).Status", 8000);
                var svcRunning = svc.StandardOutput.Contains("Running", StringComparison.OrdinalIgnoreCase);
                var errAud = _allInstalledDrivers.Where(d =>
                    (d.HardwareDomain.Contains("Ses") || d.DeviceClass.Contains("MEDIA", StringComparison.OrdinalIgnoreCase)) &&
                    d.ErrorCode != 0).ToList();

                sc.StatusBadge = (!svcRunning || errAud.Count > 0) ? "Sorun Bulundu" : "Sağlıklı ✓";
                sc.LiveResult =
                    $"[Adım 1] Windows Audio Servisi: {(svcRunning ? "Çalışıyor (OK)" : "DURMUŞ!")}\n" +
                    $"[Adım 2] Algılanan Ses Aygıtı: {_currentOverview.AudioDevices.Count} adet, Sürücü Hatası: {errAud.Count}\n" +
                    $"[Adım 3] Öneri: {(!svcRunning || errAud.Count > 0 ? "'Ses Servisini & Aygıtı Onar' ile servisi yeniden başlatın." : "Ses alt sistemi ve WHQL sürücüler sağlıklı.")}";
                break;
            }
            case "network":
            {
                var activeNics = _currentOverview.NetworkAdapters.Count(n => n.Status == "Bağlı");
                var pingRes = await _toolsService.TestNetworkPingAsync();
                bool hasIssue = activeNics == 0 || pingRes.Contains("Erişilemedi");
                sc.StatusBadge = hasIssue ? "Uyarı" : "Sağlıklı ✓";
                sc.LiveResult =
                    $"[Adım 1] Aktif Ağ Bağdaştırıcısı: {activeNics} bağlı aygıt\n" +
                    $"[Adım 2] Canlı DNS Gecikmesi: {pingRes}\n" +
                    $"[Adım 3] Öneri: {(hasIssue ? "DNS önbelleğini sıfırlayın veya Yedek Kasasından Çevrimdışı Ağ Paketini kurun." : "Ağ bağlantısı ve DNS çözümleme kararlı.")}";
                break;
            }
            case "fps_thermal":
            {
                var missingRuntimes = _gameRuntimes.Count(r => !r.IsInstalled);
                var gpuNote = _lastGpuTempC.HasValue ? $"{_lastGpuTempC.Value}°C" : "Normal";
                var isHighPerf = _activePowerMode == PowerModeType.HighPerformance;
                bool needsTune = missingRuntimes > 0 || !isHighPerf || _cryptoAnomalies.Count > 0 || (_lastGpuTempC ?? 50) >= 82;
                sc.StatusBadge = needsTune ? "İyileştirilebilir" : "Optimum ✓";
                sc.LiveResult =
                    $"[Adım 1] GPU Isısı: {gpuNote} · Anormal Arka Plan Yükü: {_cryptoAnomalies.Count}\n" +
                    $"[Adım 2] Eksik Oyun Kütüphanesi (DX/VC++/.NET): {missingRuntimes} adet\n" +
                    $"[Adım 3] Güç Planı: {(_activePowerMode == PowerModeType.HighPerformance ? "Yüksek Performans" : "Dengeli/Tasarruf (FPS için Yüksek Performans önerilir)")}";
                break;
            }
            case "bsod_rollback":
            {
                var errDrvs = _allInstalledDrivers.Where(d => d.ErrorCode != 0).ToList();
                var unsignedDrvs = _allInstalledDrivers.Count(d => !d.IsSigned);
                sc.StatusBadge = errDrvs.Count > 0 ? $"{errDrvs.Count} Hata Kodu" : "Kararlı ✓";
                sc.LiveResult =
                    $"[Adım 1] PnP Hata Kodu Veren Sürücü: {errDrvs.Count} adet · İmzasız Sürücü: {unsignedDrvs}\n" +
                    $"[Adım 2] Kasadaki Rollback Yedeği: {_backups.Count} paket hazır\n" +
                    $"[Adım 3] {(errDrvs.Count > 0 ? $"Hatalı aygıt: {errDrvs[0].DeviceName} (Kod {errDrvs[0].ErrorCode}) -> Rollback önerilir." : "Tüm çekirdek ve PnP sürücüler hata kodu vermeden çalışıyor.")}";
                break;
            }
        }
    }

    private async void RunScenarioAutoFix_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string id) return;
        var sc = _troubleshootScenarios.FirstOrDefault(x => x.Id == id);
        if (sc == null) return;

        switch (id)
        {
            case "audio":
                if (SafeCommandRunner.IsAdministrator())
                {
                    await SafeCommandRunner.RunPowerShellAsync("Restart-Service Audiosrv -Force; pnputil /scan-devices", 20000);
                    sc.StatusBadge = "Onarıldı ✓";
                    sc.LiveResult = "Windows Audio (Audiosrv) servisi yeniden başlatıldı ve tak-çalıştır ses donanımları yeniden tarandı.";
                    ShowToast("Ses Alt Sistemi Onarıldı", sc.LiveResult, "success");
                }
                else
                {
                    Process.Start(new ProcessStartInfo { FileName = "msdt.exe", Arguments = "-id AudioPlaybackDiagnostic", UseShellExecute = true });
                    ShowToast("Ses Sorun Giderici", "Windows resmi ses tanılama aracı başlatıldı.", "info");
                }
                break;

            case "network":
                var (_, dnsMsg) = await _toolsService.FlushDnsAsync();
                var pingAfter = await _toolsService.TestNetworkPingAsync();
                sc.StatusBadge = "Onarıldı ✓";
                sc.LiveResult = $"{dnsMsg}\nGüncel Ping: {pingAfter}";
                ShowToast("Ağ & DNS Onarıldı", dnsMsg, "success");
                break;

            case "fps_thermal":
                await _optimizerService.SetPowerModeAsync(PowerModeType.HighPerformance);
                await RefreshPowerPlansAsync();
                var turboRes = await _processMonitor.CloseUnnecessaryWindowsAppsAsync();
                sc.StatusBadge = "Optimize Edildi ✓";
                sc.LiveResult = $"Yüksek Performans güç planı etkinleştirildi.\n{turboRes.Message}";
                ShowToast("Oyun & FPS Optimizasyonu", turboRes.Message, "success");
                break;

            case "bsod_rollback":
                SetActiveNav("Vault");
                ShowToast("Rollback Kasası Açıldı", "Sorunlu sürücüyü seçip 'Geri Yükle' veya 'Sistem Geri Yükleme' ile eski kararlı sürüme dönebilirsiniz.", "info");
                break;
        }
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
                    "Yeni sürümü hemen indirmek için 'Şimdi Güncelle' düğmesine basın.",
                    Forms.ToolTipIcon.Info);
            }
        }
        else if (manual)
        {
            ShowToast("AegisCore Pro Güncel", $"En son sürümü ({AppUpdaterService.CurrentVersionText}) kullanıyorsunuz.", "success");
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
            await ShowGlassNoticeAsync("AegisCore Pro Güncelleme Hazır", msg);
            ExitApplication();
        }
        else
        {
            AppUpdateNowButton.IsEnabled = true;
            AppUpdateProgressBar.Visibility = Visibility.Collapsed;
            ShowToast("Güncelleme Uyarısı", msg, "warn");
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
        _settings.ThemeId = ThemeService.NormalizeThemeId(_settings.ThemeId);
        _settings.TitleBarStyle = ThemeService.NormalizeTitleBarMode(_settings.TitleBarStyle);

        var wpPreview = ThemeService.ApplyTheme(this, _settings.ThemeId, _settings.TitleBarStyle);
        WallpaperColorPreviewDot.Fill = new SolidColorBrush(wpPreview);
        var activePalette = ThemeService.GetTheme(_settings.ThemeId);
        if (ActiveThemeHeaderBadge != null)
            ActiveThemeHeaderBadge.Text = $"Aktif: {activePalette.DisplayName} ({activePalette.CategoryBoard})";

        SetActiveNav(_activePage);
        UpdatePrivilegeBadge();
        HighlightFilterPills();
        HighlightProcessSortPills();
        HighlightPowerButtons();
        HighlightTitleBarStyleButtons();
        UpdateDashboardKpisAndHealth();
    }

    private void HighlightTitleBarStyleButtons()
    {
        var activeBg = ResBrush("BgAccentSubtle");
        var activeBorder = ResBrush("AccentCyan");
        var normalBg = ResBrush("BgElevated");
        var normalBorder = ResBrush("BorderSubtle");

        void StyleBtn(System.Windows.Controls.Button b, bool active)
        {
            b.Background = active ? activeBg : normalBg;
            b.BorderBrush = active ? activeBorder : normalBorder;
        }

        var mode = ThemeService.NormalizeTitleBarMode(_settings.TitleBarStyle);
        StyleBtn(BtnTitleBarWpSoft, mode == "wallpaper-soft");
        StyleBtn(BtnTitleBarWpVibrant, mode == "wallpaper-vivid");
        StyleBtn(BtnTitleBarUnified, mode == "theme-match");
    }

    private void RefreshWallpaperColor_Click(object sender, RoutedEventArgs e)
    {
        ApplyCurrentThemeAndRefresh();
        _audit.Log("Tema", "Masaüstü duvar kağıdı baskın tonu yeniden tarandı ve başlık çubuğuna uygulandı", "Başarılı");
        ShowToast("Duvar Kağıdı Senkronize Edildi", "Mica/Acrylic cam katmanı duvar kağıdı renginizle güncellendi.", "success");
    }

    private void TitleBarStyle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string style)
        {
            _settings.TitleBarStyle = ThemeService.NormalizeTitleBarMode(style);
            _settings.MatchTitleBarToWallpaper = _settings.TitleBarStyle != "theme-match";
            _settingsService.Save(_settings);
            ApplyCurrentThemeAndRefresh();

            var desc = _settings.TitleBarStyle switch
            {
                "wallpaper-vivid" => "Başlık çubuğu duvar kağıdınızın canlı Acrylic tonuna ayarlandı.",
                "theme-match" => "Başlık çubuğu seçili tema başlığıyla tek parça (Oksijen) birleştirildi.",
                _ => "Başlık çubuğu duvar kağıdınızın yumuşak Mica tonuna ayarlandı."
            };
            HeaderStatusText.Text = desc;
            _audit.Log("Tema", $"Başlık çubuğu modu değiştirildi: {_settings.TitleBarStyle}", "Başarılı", desc);
            ShowToast("Başlık Çubuğu Modu", desc, "info");
        }
    }

    private void ApplyThemeCatalogFilter()
    {
        if (ThemesCatalogControl == null) return;
        foreach (var cat in ThemeService.Categories)
            cat.IsSelected = cat.Id.Equals(_selectedThemeCategory, StringComparison.OrdinalIgnoreCase);

        var activeCat = ThemeService.Categories.FirstOrDefault(c => c.IsSelected) ?? ThemeService.Categories[0];
        if (SelectedCategoryBoardText != null) SelectedCategoryBoardText.Text = activeCat.Board;
        if (SelectedCategoryDescText != null) SelectedCategoryDescText.Text = $"{activeCat.Title} — {activeCat.Description}";

        var q = ThemeSearchBox?.Text?.Trim() ?? "";
        IEnumerable<AppThemePalette> seq = ThemeService.Themes;

        if (_selectedThemeCategory.Equals("all-dark", StringComparison.OrdinalIgnoreCase))
            seq = seq.Where(t => !t.IsLight);
        else if (_selectedThemeCategory.Equals("all-light", StringComparison.OrdinalIgnoreCase))
            seq = seq.Where(t => t.IsLight);
        else if (!_selectedThemeCategory.Equals("all", StringComparison.OrdinalIgnoreCase))
            seq = seq.Where(t => t.CategoryId.Equals(_selectedThemeCategory, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(q))
        {
            seq = seq.Where(t =>
                t.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.CategoryTitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Id.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        ThemesCatalogControl.ItemsSource = seq.ToList();
    }

    private void ThemeCategoryPill_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string catId)
        {
            _selectedThemeCategory = catId;
            ApplyThemeCatalogFilter();
        }
    }

    private void ThemeSearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyThemeCatalogFilter();

    private void SwitchToDarkTheme_Click(object sender, RoutedEventArgs e)
    {
        _settings.ThemeId = ThemeService.DefaultDarkThemeId;
        _settingsService.Save(_settings);
        _selectedThemeCategory = "all-dark";
        ApplyCurrentThemeAndRefresh();
        ApplyThemeCatalogFilter();
        var palette = ThemeService.GetTheme(_settings.ThemeId);
        _audit.Log("Tema", $"Koyu mod etkinleştirildi: {palette.DisplayName}", "Başarılı", palette.Id);
        ShowToast("Koyu Tema Aktif", $"{palette.DisplayName} ve 10 koyu tema koleksiyonu yüklendi.", "success");
    }

    private void ResetDefaultTheme_Click(object sender, RoutedEventArgs e)
    {
        _settings.ThemeId = ThemeService.DefaultThemeId;
        _settingsService.Save(_settings);
        _selectedThemeCategory = "all-light";
        ApplyCurrentThemeAndRefresh();
        ApplyThemeCatalogFilter();
        var palette = ThemeService.GetTheme(_settings.ThemeId);
        _audit.Log("Tema", $"Varsayılan açık tema yüklendi: {palette.DisplayName}", "Başarılı", palette.Id);
        ShowToast("Açık Tema Aktif", $"{palette.DisplayName} (60–30–10 WCAG AA) uygulandı.", "success");
    }

    private void ThemeSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string themeId)
        {
            _settings.ThemeId = ThemeService.NormalizeThemeId(themeId);
            _settingsService.Save(_settings);
            ApplyCurrentThemeAndRefresh();
            var palette = ThemeService.GetTheme(_settings.ThemeId);
            HeaderStatusText.Text = $"Tema uygulandı: {palette.DisplayName} ({palette.CategoryBoard} • {palette.CategoryTitle})";
            _audit.Log("Tema", $"Canlı tema değiştirildi: {palette.DisplayName}", "Başarılı",
                $"ID: {palette.Id} | Kategori: {palette.CategoryBoard} {palette.CategoryTitle}");
            ShowToast("Tema Uygulandı", $"{palette.DisplayName} ({palette.CategoryTitle}) anında etkinleştirildi.", "success");
        }
    }

    private async void ElevateButton_Click(object sender, RoutedEventArgs e)
    {
        await PromptElevationAsync("Kurulum, eski sürücü temizliği, geri yükleme noktası ve yedekten geri yükleme işlemleri için Yönetici modunda yeniden başlatılacak.");
    }

    private async Task PromptElevationAsync(string reason)
    {
        var confirmed = await ShowGlassConfirmAsync(
            "Yönetici Yetkisi Gerekli",
            $"{reason}\n\nAegisCore Pro'yu şimdi Yönetici modunda yeniden başlatmak ister misiniz?",
            confirmText: "Yönetici Modunda Başlat",
            iconGlyph: "\uE7EF");

        if (confirmed && SafeCommandRunner.RestartAsAdministrator())
        {
            ExitApplication();
        }
    }
}
