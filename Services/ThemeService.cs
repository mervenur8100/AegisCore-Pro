using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;

namespace DriverGuard.Services;

public class AppThemePalette : INotifyPropertyChanged
{
    private bool _isActive;

    public string Id { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string Group { get; init; } = "Soft"; // "Soft" or "Belirgin"
    public bool IsLight { get; init; }
    public bool DynamicWallpaperSync { get; init; }
    public string Canvas { get; init; } = "#0A101D";
    public string Sidebar { get; init; } = "#0B1220";
    public string Header { get; init; } = "#0C1424";
    public string Surface { get; init; } = "#111A2C";
    public string Elevated { get; init; } = "#17233A";
    public string HeroStart { get; init; } = "#13223A";
    public string HeroEnd { get; init; } = "#0D1526";
    public string AccentSubtleBg { get; init; } = "#132946";
    public string AccentSubtleBorder { get; init; } = "#244B7A";
    public string BorderSubtle { get; init; } = "#1E2D45";
    public string BorderStrong { get; init; } = "#2F4568";
    public string TextPrimary { get; init; } = "#F1F5F9";
    public string TextSecondary { get; init; } = "#94A3B8";
    public string TextMuted { get; init; } = "#64748B";
    public string AccentPrimary { get; init; } = "#38BDF8";
    public string AccentSecondary { get; init; } = "#6366F1";
    public string Success { get; init; } = "#10B981";
    public string Warning { get; init; } = "#F59E0B";
    public string Danger { get; init; } = "#EF4444";
    public string Aurora1 { get; init; } = "#0EA5E9";
    public string Aurora2 { get; init; } = "#4F46E5";
    public string Aurora3 { get; init; } = "#14B8A6";

    // Backward-compatible property alias for XAML bindings
    public string AccentBright => AccentPrimary;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive != value)
            {
                _isActive = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ActiveBadgeVisibility));
            }
        }
    }

    public Visibility ActiveBadgeVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class ThemeService
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_MAINWINDOW = 2;      // Mica
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    // Exact 10 themes from design-tokens.json (Single Source of Truth)
    public static readonly List<AppThemePalette> Themes =
    [
        // =========================================================================
        // SOFT TEMALAR (5 Kart)
        // =========================================================================
        new()
        {
            Id = "okyanus-anhrasit", DisplayName = "Okyanus Anhrasit",
            Subtitle = "Dengeli, sakin dokunsal koyu ton", Group = "Soft", IsLight = false,
            Canvas = "#0A101D", Sidebar = "#DF0B1220", Header = "#E60C1424",
            Surface = "#CC111A2C", Elevated = "#D917243B",
            HeroStart = "#14243D", HeroEnd = "#0D1628",
            AccentSubtleBg = "#2E38BDF8", AccentSubtleBorder = "#5538BDF8",
            BorderSubtle = "#1FFFFFFF", BorderStrong = "#36FFFFFF",
            TextPrimary = "#F1F5F9", TextSecondary = "#94A3B8", TextMuted = "#64748B",
            AccentPrimary = "#38BDF8", AccentSecondary = "#6366F1",
            Success = "#10B981", Warning = "#F59E0B", Danger = "#EF4444",
            Aurora1 = "#0EA5E9", Aurora2 = "#4F46E5", Aurora3 = "#14B8A6"
        },
        new()
        {
            Id = "kuzey-buzulu", DisplayName = "Kuzey Buzulu (Navil)",
            Subtitle = "İskandinav buz mavisi stil, sıfır göz yorgunluğu", Group = "Soft", IsLight = false,
            Canvas = "#09131F", Sidebar = "#DF0A1523", Header = "#E60B1828",
            Surface = "#CC0F1D2E", Elevated = "#D915283E",
            HeroStart = "#132942", HeroEnd = "#0C1929",
            AccentSubtleBg = "#2E60A5FA", AccentSubtleBorder = "#5560A5FA",
            BorderSubtle = "#1FFFFFFF", BorderStrong = "#36FFFFFF",
            TextPrimary = "#F0F9FF", TextSecondary = "#8FAAC8", TextMuted = "#627D9C",
            AccentPrimary = "#60A5FA", AccentSecondary = "#22D3EE",
            Success = "#34D399", Warning = "#FBBF24", Danger = "#F87171",
            Aurora1 = "#3B82F6", Aurora2 = "#06B6D4", Aurora3 = "#818CF8"
        },
        new()
        {
            Id = "kadife-lavanta", DisplayName = "Kadife Lavanta",
            Subtitle = "Yumuşak gece moru ve pastel menekşe", Group = "Soft", IsLight = false,
            Canvas = "#110D1D", Sidebar = "#DF120D20", Header = "#E6151026",
            Surface = "#CC1B152E", Elevated = "#D9241C3D",
            HeroStart = "#261B42", HeroEnd = "#161126",
            AccentSubtleBg = "#2EA78BFA", AccentSubtleBorder = "#55A78BFA",
            BorderSubtle = "#1FFFFFFF", BorderStrong = "#36FFFFFF",
            TextPrimary = "#F5F3FF", TextSecondary = "#A89EC9", TextMuted = "#786E99",
            AccentPrimary = "#A78BFA", AccentSecondary = "#EC4899",
            Success = "#34D399", Warning = "#FBBF24", Danger = "#FB7185",
            Aurora1 = "#8B5CF6", Aurora2 = "#D946EF", Aurora3 = "#6366F1"
        },
        new()
        {
            Id = "adacayi-cam", DisplayName = "Adaçayı & Çam",
            Subtitle = "Doğal yeşil çamlı dinlendirici palet", Group = "Soft", IsLight = false,
            Canvas = "#0A1512", Sidebar = "#DF0B1713", Header = "#E60D1C17",
            Surface = "#CC11221D", Elevated = "#D9172E27",
            HeroStart = "#14332A", HeroEnd = "#0D1D18",
            AccentSubtleBg = "#2E34D399", AccentSubtleBorder = "#5534D399",
            BorderSubtle = "#1FFFFFFF", BorderStrong = "#36FFFFFF",
            TextPrimary = "#ECFDF5", TextSecondary = "#8CB5A7", TextMuted = "#5E8779",
            AccentPrimary = "#34D399", AccentSecondary = "#2DD4BF",
            Success = "#10B981", Warning = "#F59E0B", Danger = "#F87171",
            Aurora1 = "#10B981", Aurora2 = "#0D9488", Aurora3 = "#059669"
        },
        new()
        {
            Id = "inci-gun-isigi", DisplayName = "İnci Gün Işığı (Açık)",
            Subtitle = "Göz almayan mat porselen yüzeyler, keskin okunabilirlik", Group = "Soft", IsLight = true,
            Canvas = "#F2F5FA", Sidebar = "#F2F6F9FD", Header = "#F2F8FAFC",
            Surface = "#EBFFFFFF", Elevated = "#F5EEF3FA",
            HeroStart = "#E6F0FF", HeroEnd = "#F3F7FC",
            AccentSubtleBg = "#222563EB", AccentSubtleBorder = "#552563EB",
            BorderSubtle = "#FFD6DFEC", BorderStrong = "#FFB4C3D8",
            TextPrimary = "#0F172A", TextSecondary = "#475569", TextMuted = "#64748B",
            AccentPrimary = "#2563EB", AccentSecondary = "#0EA5E9",
            Success = "#059669", Warning = "#D97706", Danger = "#DC2626",
            Aurora1 = "#93C5FD", Aurora2 = "#A5F3FC", Aurora3 = "#C7D2FE"
        },

        // =========================================================================
        // BELİRGİN TEMALAR (5 Kart)
        // =========================================================================
        new()
        {
            Id = "duvar-kagidi-dinamik", DisplayName = "Duvar Kağıdı Dinamik",
            Subtitle = "Masaüstü duvar kağıdınızdan taranıp otomatik uyumlanır", Group = "Belirgin", IsLight = false,
            DynamicWallpaperSync = true,
            Canvas = "#0C111E", Sidebar = "#DF0D1422", Header = "#E60F1728",
            Surface = "#CC141D30", Elevated = "#D91B2842",
            HeroStart = "#182744", HeroEnd = "#101728",
            AccentSubtleBg = "#2E38BDF8", AccentSubtleBorder = "#5538BDF8",
            BorderSubtle = "#1FFFFFFF", BorderStrong = "#38FFFFFF",
            TextPrimary = "#F8FAFC", TextSecondary = "#94A3B8", TextMuted = "#64748B",
            AccentPrimary = "#38BDF8", AccentSecondary = "#A855F7",
            Success = "#10B981", Warning = "#F59E0B", Danger = "#EF4444",
            Aurora1 = "#0EA5E9", Aurora2 = "#8B5CF6", Aurora3 = "#EC4899"
        },
        new()
        {
            Id = "obsidyen-siber", DisplayName = "Obsidyen Siber",
            Subtitle = "Saf OLED karbon siyah ve elektrik mavisi kontrast", Group = "Belirgin", IsLight = false,
            Canvas = "#05070B", Sidebar = "#EA070A10", Header = "#EB080C14",
            Surface = "#D60D121C", Elevated = "#E0131B2A",
            HeroStart = "#0D223A", HeroEnd = "#080C14",
            AccentSubtleBg = "#2B00E5FF", AccentSubtleBorder = "#6600E5FF",
            BorderSubtle = "#22FFFFFF", BorderStrong = "#4000E5FF",
            TextPrimary = "#F8FAFC", TextSecondary = "#7E8FA6", TextMuted = "#58687E",
            AccentPrimary = "#00E5FF", AccentSecondary = "#3B82F6",
            Success = "#00E676", Warning = "#FFB300", Danger = "#FF1744",
            Aurora1 = "#00E5FF", Aurora2 = "#2563EB", Aurora3 = "#7C3AED"
        },
        new()
        {
            Id = "yakut-karbon", DisplayName = "Yakut Karbon",
            Subtitle = "Koyu volkanik karbon üzerine kıvılcım yakut vurgusu", Group = "Belirgin", IsLight = false,
            Canvas = "#11090C", Sidebar = "#E5130A0E", Header = "#EB160C10",
            Surface = "#CC1D0F14", Elevated = "#D928151C",
            HeroStart = "#30131C", HeroEnd = "#160C10",
            AccentSubtleBg = "#2EF43F5E", AccentSubtleBorder = "#66F43F5E",
            BorderSubtle = "#20FFFFFF", BorderStrong = "#42F43F5E",
            TextPrimary = "#FFF1F2", TextSecondary = "#B8939C", TextMuted = "#87646D",
            AccentPrimary = "#F43F5E", AccentSecondary = "#FB923C",
            Success = "#10B981", Warning = "#F59E0B", Danger = "#FF2E54",
            Aurora1 = "#E11D48", Aurora2 = "#F97316", Aurora3 = "#9F1239"
        },
        new()
        {
            Id = "zumrut-matris", DisplayName = "Zümrüt Matris",
            Subtitle = "Siber güvenlik konsolu estetiği, yüksek netlikli neon zümrüt", Group = "Belirgin", IsLight = false,
            Canvas = "#050E0B", Sidebar = "#E507110D", Header = "#EB081410",
            Surface = "#CC0C1B15", Elevated = "#D912281F",
            HeroStart = "#0F2E22", HeroEnd = "#081410",
            AccentSubtleBg = "#2B00F5A0", AccentSubtleBorder = "#6600F5A0",
            BorderSubtle = "#20FFFFFF", BorderStrong = "#4000F5A0",
            TextPrimary = "#ECFDF5", TextSecondary = "#7DA898", TextMuted = "#537A6B",
            AccentPrimary = "#00F5A0", AccentSecondary = "#00D9F5",
            Success = "#00F5A0", Warning = "#FBBF24", Danger = "#FB7185",
            Aurora1 = "#00F5A0", Aurora2 = "#00D9F5", Aurora3 = "#059669"
        },
        new()
        {
            Id = "kraliyet-altin", DisplayName = "Kraliyet Gece & Altın",
            Subtitle = "Lüks gece laciverti üzerinde sıcak şampanya altın detaylar", Group = "Belirgin", IsLight = false,
            Canvas = "#0B0D14", Sidebar = "#E50D0F18", Header = "#EB10131E",
            Surface = "#CC151824", Elevated = "#D91D2132",
            HeroStart = "#282015", HeroEnd = "#10131E",
            AccentSubtleBg = "#2EF5C26B", AccentSubtleBorder = "#66F5C26B",
            BorderSubtle = "#20FFFFFF", BorderStrong = "#42F5C26B",
            TextPrimary = "#FAF8F5", TextSecondary = "#A19B90", TextMuted = "#736D63",
            AccentPrimary = "#F5C26B", AccentSecondary = "#D97706",
            Success = "#34D399", Warning = "#F59E0B", Danger = "#F43F5E",
            Aurora1 = "#D97706", Aurora2 = "#F59E0B", Aurora3 = "#312E81"
        }
    ];

    private static readonly Dictionary<string, string> LegacyIdMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SoftSlate"] = "okyanus-anhrasit",
        ["SoftNord"] = "kuzey-buzulu",
        ["SoftMocha"] = "kadife-lavanta",
        ["SoftSage"] = "adacayi-cam",
        ["SoftPearl"] = "inci-gun-isigi",
        ["VibrantWallpaper"] = "duvar-kagidi-dinamik",
        ["VibrantCyber"] = "obsidyen-siber",
        ["VibrantRuby"] = "yakut-karbon",
        ["VibrantEmerald"] = "zumrut-matris",
        ["VibrantGold"] = "kraliyet-altin"
    };

    public static string NormalizeThemeId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return Themes[0].Id;
        if (LegacyIdMap.TryGetValue(id, out var mapped)) return mapped;
        return Themes.Any(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ? id : Themes[0].Id;
    }

    public static string NormalizeTitleBarMode(string? mode) => mode switch
    {
        "WallpaperVibrant" or "wallpaper-vivid" => "wallpaper-vivid",
        "ThemeUnified" or "theme-match" => "theme-match",
        _ => "wallpaper-soft"
    };

    public static AppThemePalette GetTheme(string? id)
    {
        var norm = NormalizeThemeId(id);
        return Themes.FirstOrDefault(t => t.Id.Equals(norm, StringComparison.OrdinalIgnoreCase)) ?? Themes[0];
    }

    public static MediaColor ApplyTheme(Window window, string? themeId, string? titleBarStyle)
    {
        var normId = NormalizeThemeId(themeId);
        var normMode = NormalizeTitleBarMode(titleBarStyle);
        var selectedRef = GetTheme(normId);

        foreach (var t in Themes)
            t.IsActive = t.Id.Equals(selectedRef.Id, StringComparison.OrdinalIgnoreCase);

        bool hasWp = TryExtractWallpaperHue(out double wpHue, out double wpSat, out MediaColor wpPreview);

        var palette = selectedRef.DynamicWallpaperSync && hasWp
            ? BuildDynamicWallpaperPalette(wpHue, wpSat)
            : selectedRef;

        var res = System.Windows.Application.Current.Resources;

        res["BgCanvas"] = BrushFromHex(palette.Canvas);
        res["BgSidebar"] = BrushFromHex(palette.Sidebar);
        res["BgHeader"] = BrushFromHex(palette.Header);
        res["BgSurface"] = BrushFromHex(palette.Surface);
        res["BgElevated"] = BrushFromHex(palette.Elevated);
        res["BgHover"] = BrushFromHex(palette.Elevated);
        res["BgAccentSubtle"] = BrushFromHex(palette.AccentSubtleBg);
        res["BorderAccentSubtle"] = BrushFromHex(palette.AccentSubtleBorder);
        res["BorderSubtle"] = BrushFromHex(palette.BorderSubtle);
        res["BorderStrong"] = BrushFromHex(palette.BorderStrong);
        res["TextPrimary"] = BrushFromHex(palette.TextPrimary);
        res["TextSecondary"] = BrushFromHex(palette.TextSecondary);
        res["TextMuted"] = BrushFromHex(palette.TextMuted);

        var acc1 = ParseColor(palette.AccentPrimary);
        var acc2 = ParseColor(palette.AccentSecondary);
        res["AccentBlue"] = new SolidColorBrush(acc1);
        res["AccentCyan"] = new SolidColorBrush(acc1);
        res["AccentSecondaryBrush"] = new SolidColorBrush(acc2);
        res["AccentGreen"] = BrushFromHex(palette.Success);
        res["AccentAmber"] = BrushFromHex(palette.Warning);
        res["AccentRed"] = BrushFromHex(palette.Danger);

        // Determine high-contrast foreground text on AccentPrimary buttons
        double accLum = (0.299 * acc1.R + 0.587 * acc1.G + 0.114 * acc1.B) / 255.0;
        res["OnAccentText"] = new SolidColorBrush(accLum > 0.64
            ? MediaColor.FromRgb(10, 16, 29)
            : MediaColor.FromRgb(255, 255, 255));

        var ctaGrad = new LinearGradientBrush(acc1, acc2, new System.Windows.Point(0, 0), new System.Windows.Point(1, 0.8));
        ctaGrad.Freeze();
        res["CtaGradientBrush"] = ctaGrad;

        res["Aurora1Brush"] = BrushFromHex(palette.Aurora1);
        res["Aurora2Brush"] = BrushFromHex(palette.Aurora2);
        res["Aurora3Brush"] = BrushFromHex(palette.Aurora3);

        res["HeroStartColor"] = ParseColor(palette.HeroStart);
        res["HeroEndColor"] = ParseColor(palette.HeroEnd);

        // Theme-aware warning / trust banners (guaranteed crisp readability in Light & Dark modes)
        if (palette.IsLight)
        {
            res["WarnBannerBg"] = BrushFromHex("#FEF3C7");
            res["WarnBannerBorder"] = BrushFromHex("#F59E0B");
            res["WarnBannerText"] = BrushFromHex("#92400E");
            res["TrustBannerBg"] = BrushFromHex("#DCFCE7");
            res["TrustBannerBorder"] = BrushFromHex("#10B981");
            res["TrustBannerText"] = BrushFromHex("#065F46");
            res["ModalScrimBrush"] = BrushFromHex("#780F172A");
        }
        else
        {
            res["WarnBannerBg"] = BrushFromHex("#26F59E0B");
            res["WarnBannerBorder"] = BrushFromHex("#66F59E0B");
            res["WarnBannerText"] = BrushFromHex("#FDE68A");
            res["TrustBannerBg"] = BrushFromHex("#1F10B981");
            res["TrustBannerBorder"] = BrushFromHex("#5510B981");
            res["TrustBannerText"] = BrushFromHex("#6EE7B7");
            res["ModalScrimBrush"] = BrushFromHex("#AA030712");
        }

        // Custom Frameless TitleBar Tint (design-tokens.json: 0.14 soft, 0.32 vivid, 1.0 theme-match)
        var titleBarColor = ComputeFramelessTitleBarColor(palette, normMode, hasWp, wpHue, wpSat);
        res["BgTitleBar"] = new SolidColorBrush(titleBarColor);

        ApplyDwmBackdropAndTitleBar(window, palette, normMode, titleBarColor);
        return hasWp ? wpPreview : acc1;
    }

    private static MediaColor ComputeFramelessTitleBarColor(
        AppThemePalette palette,
        string normMode,
        bool hasWallpaper,
        double wpHue,
        double wpSat)
    {
        var baseHeader = ParseColor(palette.Header);
        if (normMode == "theme-match" || !hasWallpaper)
            return baseHeader;

        double tintOpacity = normMode == "wallpaper-vivid" ? 0.32 : 0.14;
        var wpTone = ColorFromHsl(wpHue, Math.Clamp(wpSat, 0.35, 0.80), palette.IsLight ? 0.62 : 0.44);

        byte r = (byte)Math.Clamp((int)Math.Round(baseHeader.R * (1 - tintOpacity) + wpTone.R * tintOpacity), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round(baseHeader.G * (1 - tintOpacity) + wpTone.G * tintOpacity), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round(baseHeader.B * (1 - tintOpacity) + wpTone.B * tintOpacity), 0, 255);
        return MediaColor.FromArgb(240, r, g, b);
    }

    private static AppThemePalette BuildDynamicWallpaperPalette(double h, double s)
    {
        double sSurf = Math.Clamp(s * 0.38, 0.10, 0.28);
        double sAcc = Math.Clamp(Math.Max(s, 0.68), 0.58, 0.88);
        double h2 = (h + 38.0) % 360.0;

        return new AppThemePalette
        {
            Id = "duvar-kagidi-dinamik",
            DisplayName = "Duvar Kağıdı Dinamik",
            Subtitle = "Masaüstü duvar kağıdınızdan taranıp otomatik uyumlanır",
            Group = "Belirgin",
            IsLight = false,
            DynamicWallpaperSync = true,
            Canvas = HexFromHsl(h, sSurf, 0.06),
            Sidebar = HexFromHsl(h, sSurf, 0.08),
            Header = HexFromHsl(h, sSurf, 0.07),
            Surface = HexFromHsl(h, sSurf, 0.11),
            Elevated = HexFromHsl(h, sSurf, 0.15),
            HeroStart = HexFromHsl(h, Math.Clamp(sAcc * 0.55, 0.22, 0.48), 0.16),
            HeroEnd = HexFromHsl(h, sSurf, 0.09),
            AccentSubtleBg = HexFromHsl(h, Math.Clamp(sAcc * 0.5, 0.2, 0.42), 0.17),
            AccentSubtleBorder = HexFromHsl(h, sAcc * 0.72, 0.36),
            BorderSubtle = "#22FFFFFF",
            BorderStrong = HexFromHsl(h, sAcc * 0.65, 0.38),
            TextPrimary = "#F8FAFC",
            TextSecondary = "#94A3B8",
            TextMuted = "#64748B",
            AccentPrimary = HexFromHsl(h, sAcc, 0.58),
            AccentSecondary = HexFromHsl(h2, sAcc, 0.56),
            Success = "#10B981",
            Warning = "#F59E0B",
            Danger = "#EF4444",
            Aurora1 = HexFromHsl(h, sAcc, 0.52),
            Aurora2 = HexFromHsl(h2, sAcc, 0.50),
            Aurora3 = HexFromHsl((h + 320.0) % 360.0, sAcc, 0.48)
        };
    }

    private static void ApplyDwmBackdropAndTitleBar(
        Window window,
        AppThemePalette palette,
        string normMode,
        MediaColor captionColor)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        int darkMode = palette.IsLight ? 0 : 1;
        int roundPref = DWMWCP_ROUND;
        int backdrop = normMode == "wallpaper-vivid" ? DWMSBT_TRANSIENTWINDOW : DWMSBT_MAINWINDOW;
        int captionRef = ToColorRef(captionColor);
        int borderRef = ToColorRef(ParseColor(palette.IsLight ? "#D6DFEC" : "#1E293B"));

        try
        {
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref roundPref, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionRef, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderRef, sizeof(int));
        }
        catch { }
    }

    public static bool TryExtractWallpaperHue(out double dominantHue, out double dominantSat, out MediaColor previewColor)
    {
        dominantHue = 205;
        dominantSat = 0.65;
        previewColor = MediaColor.FromRgb(56, 189, 248);

        try
        {
            string? path = null;
            using (var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", writable: false))
            {
                path = key?.GetValue("WallPaper")?.ToString();
            }

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                var transcoded = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Windows\Themes\TranscodedWallpaper");
                if (File.Exists(transcoded)) path = transcoded;
            }

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return false;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var img = System.Drawing.Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: false);
            using var thumb = new Bitmap(56, 56);
            using (var g = Graphics.FromImage(thumb))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                g.DrawImage(img, 0, 0, 56, 56);
            }

            const int bins = 24;
            var binWeight = new double[bins];
            var binHueSin = new double[bins];
            var binHueCos = new double[bins];
            var binSatSum = new double[bins];
            int chromaticPixels = 0;

            for (int y = 0; y < 56; y++)
            {
                for (int x = 0; x < 56; x++)
                {
                    var px = thumb.GetPixel(x, y);
                    RgbToHsl(px.R, px.G, px.B, out double h, out double s, out double l);
                    if (l < 0.08 || l > 0.92 || s < 0.12) continue;
                    chromaticPixels++;

                    double midLumFactor = 1.0 - Math.Abs(l - 0.5) * 1.2;
                    double weight = Math.Max(0.1, s * Math.Max(0.2, midLumFactor));

                    int bin = Math.Clamp((int)(h / (360.0 / bins)), 0, bins - 1);
                    double rad = h * Math.PI / 180.0;
                    binWeight[bin] += weight;
                    binHueSin[bin] += Math.Sin(rad) * weight;
                    binHueCos[bin] += Math.Cos(rad) * weight;
                    binSatSum[bin] += s * weight;
                }
            }

            if (chromaticPixels < 35)
            {
                dominantHue = 215;
                dominantSat = 0.10;
                previewColor = ColorFromHsl(215, 0.14, 0.48);
                return true;
            }

            int bestBin = 0;
            for (int i = 1; i < bins; i++)
            {
                if (binWeight[i] > binWeight[bestBin]) bestBin = i;
            }

            double wTot = binWeight[bestBin];
            double avgRad = Math.Atan2(binHueSin[bestBin] / wTot, binHueCos[bestBin] / wTot);
            double deg = avgRad * 180.0 / Math.PI;
            if (deg < 0) deg += 360.0;

            dominantHue = deg;
            dominantSat = Math.Clamp(binSatSum[bestBin] / wTot, 0.20, 0.88);
            previewColor = ColorFromHsl(dominantHue, Math.Clamp(dominantSat, 0.50, 0.82), 0.54);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0, g = gByte / 255.0, b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) / 2.0;

        if (Math.Abs(max - min) < 0.0001)
        {
            h = 0;
            s = 0;
            return;
        }

        double d = max - min;
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);

        if (Math.Abs(max - r) < 0.0001)
            h = ((g - b) / d + (g < b ? 6.0 : 0.0)) * 60.0;
        else if (Math.Abs(max - g) < 0.0001)
            h = ((b - r) / d + 2.0) * 60.0;
        else
            h = ((r - g) / d + 4.0) * 60.0;
    }

    public static MediaColor ColorFromHsl(double h, double s, double l)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Math.Clamp(s, 0.0, 1.0);
        l = Math.Clamp(l, 0.0, 1.0);

        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c / 2.0;

        double r1, g1, b1;
        if (h < 60) { r1 = c; g1 = x; b1 = 0; }
        else if (h < 120) { r1 = x; g1 = c; b1 = 0; }
        else if (h < 180) { r1 = 0; g1 = c; b1 = x; }
        else if (h < 240) { r1 = 0; g1 = x; b1 = c; }
        else if (h < 300) { r1 = x; g1 = 0; b1 = c; }
        else { r1 = c; g1 = 0; b1 = x; }

        byte r = (byte)Math.Clamp((int)Math.Round((r1 + m) * 255.0), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round((g1 + m) * 255.0), 0, 255);
        byte b = (byte)Math.Clamp((int)Math.Round((b1 + m) * 255.0), 0, 255);
        return MediaColor.FromRgb(r, g, b);
    }

    private static string HexFromHsl(double h, double s, double l)
    {
        var c = ColorFromHsl(h, s, l);
        return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    private static int ToColorRef(MediaColor c) => c.R | (c.G << 8) | (c.B << 16);

    private static MediaColor ParseColor(string hex) =>
        (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex);

    private static SolidColorBrush BrushFromHex(string hex) => new(ParseColor(hex));
}
