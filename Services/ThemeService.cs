using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;

namespace DriverGuard.Services;

public class ThemeCategoryInfo : INotifyPropertyChanged
{
    private bool _isSelected;

    public string Id { get; init; } = "";
    public string Board { get; init; } = "";
    public string Title { get; init; } = "";
    public string ShortPillLabel { get; init; } = "";
    public string Description { get; init; } = "";
    public int Count { get; init; }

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

public class AppThemePalette : INotifyPropertyChanged
{
    private bool _isActive;

    public string Id { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string CategoryId { get; init; } = "";
    public string CategoryBoard { get; init; } = "01/10";
    public string CategoryTitle { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public bool IsLight { get; init; } = true;
    public bool DynamicWallpaperSync { get; init; }

    // 60-30-10 + WCAG AA Official Tokens (Supported for BOTH Dark & Light Themes)
    public string BgBase { get; init; } = "#F7FAFC";        // 60% Dominant Base
    public string BgSurface { get; init; } = "#E6EEF6";     // 30% Secondary Surface (Sidebar, Top Bar, Hero, Passive)
    public string CardBg { get; init; } = "#FFFFFF";        // Elevated Cards & Modals
    public string AccentPrimary { get; init; } = "#1D4ED8"; // 10% Primary CTA, Active Nav, Active Tab
    public string AccentHover { get; init; } = "#1E40AF";   // CTA & Interactive Hover
    public string AccentBadge { get; init; } = "#3B82F6";   // Secondary Badges ("2 Güncelleme", WHQL/SHA-256)
    public string TextPrimary { get; init; } = "#0F172A";   // Headings & Main Copy (Never #000000, >= 4.5:1)
    public string TextSecondary { get; init; } = "#475569"; // Subtitles, Timestamps, Passive Nav
    public string Border { get; init; } = "#CBD5E1";        // 1px Soft Separation

    public string OnAccentHex => ThemeService.GetContrastingTextHex(AccentPrimary);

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
                OnPropertyChanged(nameof(PreviewFrameBrush));
                OnPropertyChanged(nameof(PreviewFrameThickness));
            }
        }
    }

    public Visibility ActiveBadgeVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public string PreviewFrameBrush => IsActive ? AccentPrimary : Border;
    public Thickness PreviewFrameThickness => IsActive ? new Thickness(2) : new Thickness(1);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class ThemeService
{
    public const string DefaultThemeId = "nordic-cobalt";
    public const string DefaultDarkThemeId = "okyanus-anhrasit";

    // Fixed Semantic Status Colors (Common Across All Themes)
    public const string SemanticSuccess = "#10B981";
    public const string SemanticSuccessBg = "#ECFDF5";
    public const string SemanticSuccessText = "#065F46";

    public const string SemanticWarning = "#D97706";
    public const string SemanticWarningBg = "#FFFBEB";
    public const string SemanticWarningText = "#92400E";

    public const string SemanticDanger = "#DC2626";
    public const string SemanticDangerBg = "#FEF2F2";
    public const string SemanticDangerText = "#991B1B";

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_MAINWINDOW = 2;      // Mica
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static readonly Dictionary<string, string> LegacyIdMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SoftSlate"] = "okyanus-anhrasit",
        ["SoftNord"] = "kuzey-buzulu",
        ["SoftMocha"] = "kadife-lavanta",
        ["SoftSage"] = "adacayi-cam",
        ["SoftPearl"] = "nordic-cobalt",
        ["inci-gun-isigi"] = "nordic-cobalt",
        ["VibrantWallpaper"] = "duvar-kagidi-dinamik",
        ["VibrantCyber"] = "obsidyen-siber",
        ["VibrantRuby"] = "yakut-karbon",
        ["VibrantEmerald"] = "zumrut-matris",
        ["VibrantGold"] = "kraliyet-altin"
    };

    public static List<ThemeCategoryInfo> Categories { get; } = [];
    public static List<AppThemePalette> Themes { get; } = [];

    static ThemeService()
    {
        LoadThemeCatalog();
    }

    private static void LoadThemeCatalog()
    {
        Categories.Clear();
        Themes.Clear();

        // =====================================================================
        // 1. KOYU TEMALAR (10 Koyu Tema: 5 Soft Koyu + 5 Siber / Belirgin Koyu)
        // =====================================================================
        var darkSoftThemes = new List<AppThemePalette>
        {
            new()
            {
                Id = "okyanus-anhrasit", DisplayName = "Okyanus Anhrasit",
                CategoryId = "dark-soft", CategoryBoard = "KOYU 01/02", CategoryTitle = "Koyu Soft Harmoniler",
                Subtitle = "KOYU • Dengeli, sakin dokunsal okyanus antrasit tonu", IsLight = false,
                BgBase = "#0A101D", BgSurface = "#0E1729", CardBg = "#131F35",
                AccentPrimary = "#38BDF8", AccentHover = "#0EA5E9", AccentBadge = "#6366F1",
                TextPrimary = "#F1F5F9", TextSecondary = "#94A3B8", Border = "#1F304D"
            },
            new()
            {
                Id = "kuzey-buzulu", DisplayName = "Kuzey Buzulu (Navil)",
                CategoryId = "dark-soft", CategoryBoard = "KOYU 01/02", CategoryTitle = "Koyu Soft Harmoniler",
                Subtitle = "KOYU • İskandinav gece buz mavisi, sıfır göz yorgunluğu", IsLight = false,
                BgBase = "#09131F", BgSurface = "#0D1A2B", CardBg = "#112238",
                AccentPrimary = "#60A5FA", AccentHover = "#3B82F6", AccentBadge = "#22D3EE",
                TextPrimary = "#F0F9FF", TextSecondary = "#8FAAC8", Border = "#1D3450"
            },
            new()
            {
                Id = "kadife-lavanta", DisplayName = "Kadife Lavanta",
                CategoryId = "dark-soft", CategoryBoard = "KOYU 01/02", CategoryTitle = "Koyu Soft Harmoniler",
                Subtitle = "KOYU • Yumuşak gece moru ve pastel menekşe vurguları", IsLight = false,
                BgBase = "#110D1D", BgSurface = "#171128", CardBg = "#1F1735",
                AccentPrimary = "#A78BFA", AccentHover = "#8B5CF6", AccentBadge = "#EC4899",
                TextPrimary = "#F5F3FF", TextSecondary = "#A89EC9", Border = "#2F244D"
            },
            new()
            {
                Id = "adacayi-cam", DisplayName = "Adaçayı & Çam",
                CategoryId = "dark-soft", CategoryBoard = "KOYU 01/02", CategoryTitle = "Koyu Soft Harmoniler",
                Subtitle = "KOYU • Doğal koyu çam yeşili dinlendirici sistem paleti", IsLight = false,
                BgBase = "#0A1512", BgSurface = "#0E1D18", CardBg = "#132720",
                AccentPrimary = "#34D399", AccentHover = "#10B981", AccentBadge = "#2DD4BF",
                TextPrimary = "#ECFDF5", TextSecondary = "#8CB5A7", Border = "#1E3C32"
            },
            new()
            {
                Id = "gece-kobalt", DisplayName = "Gece Kobalt (Dark Nordic)",
                CategoryId = "dark-soft", CategoryBoard = "KOYU 01/02", CategoryTitle = "Koyu Soft Harmoniler",
                Subtitle = "KOYU • Nordic Cobalt'ın derin gece mavisi kurumsal karşılığı", IsLight = false,
                BgBase = "#0B1120", BgSurface = "#111827", CardBg = "#172136",
                AccentPrimary = "#3B82F6", AccentHover = "#2563EB", AccentBadge = "#0EA5E9",
                TextPrimary = "#F8FAFC", TextSecondary = "#94A3B8", Border = "#24324D"
            }
        };

        var darkVibrantThemes = new List<AppThemePalette>
        {
            new()
            {
                Id = "duvar-kagidi-dinamik", DisplayName = "Duvar Kağıdı Dinamik",
                CategoryId = "dark-vibrant", CategoryBoard = "KOYU 02/02", CategoryTitle = "Koyu Siber & Belirgin",
                Subtitle = "KOYU • Masaüstü duvar kağıdınızdan taranıp otomatik uyumlanır", IsLight = false,
                DynamicWallpaperSync = true,
                BgBase = "#0C111E", BgSurface = "#101829", CardBg = "#162038",
                AccentPrimary = "#38BDF8", AccentHover = "#0EA5E9", AccentBadge = "#A855F7",
                TextPrimary = "#F8FAFC", TextSecondary = "#94A3B8", Border = "#233250"
            },
            new()
            {
                Id = "obsidyen-siber", DisplayName = "Obsidyen Siber (OLED)",
                CategoryId = "dark-vibrant", CategoryBoard = "KOYU 02/02", CategoryTitle = "Koyu Siber & Belirgin",
                Subtitle = "KOYU • Saf OLED karbon siyah ve elektrik mavisi kontrast", IsLight = false,
                BgBase = "#05070B", BgSurface = "#0A0E17", CardBg = "#101624",
                AccentPrimary = "#00E5FF", AccentHover = "#00B8D4", AccentBadge = "#3B82F6",
                TextPrimary = "#F8FAFC", TextSecondary = "#8899B0", Border = "#1C283E"
            },
            new()
            {
                Id = "yakut-karbon", DisplayName = "Yakut Karbon",
                CategoryId = "dark-vibrant", CategoryBoard = "KOYU 02/02", CategoryTitle = "Koyu Siber & Belirgin",
                Subtitle = "KOYU • Volkanik karbon zemin üzerine kıvılcım yakut vurgusu", IsLight = false,
                BgBase = "#11090C", BgSurface = "#180D12", CardBg = "#221219",
                AccentPrimary = "#F43F5E", AccentHover = "#E11D48", AccentBadge = "#FB923C",
                TextPrimary = "#FFF1F2", TextSecondary = "#B8939C", Border = "#381D28"
            },
            new()
            {
                Id = "zumrut-matris", DisplayName = "Zümrüt Matris",
                CategoryId = "dark-vibrant", CategoryBoard = "KOYU 02/02", CategoryTitle = "Koyu Siber & Belirgin",
                Subtitle = "KOYU • Siber güvenlik konsolu estetiği, yüksek netlikli zümrüt", IsLight = false,
                BgBase = "#050E0B", BgSurface = "#091611", CardBg = "#0F221A",
                AccentPrimary = "#00F5A0", AccentHover = "#00C982", AccentBadge = "#00D9F5",
                TextPrimary = "#ECFDF5", TextSecondary = "#82AD9D", Border = "#193A2D"
            },
            new()
            {
                Id = "kraliyet-altin", DisplayName = "Kraliyet Gece & Altın",
                CategoryId = "dark-vibrant", CategoryBoard = "KOYU 02/02", CategoryTitle = "Koyu Siber & Belirgin",
                Subtitle = "KOYU • Gece laciverti üzerinde sıcak şampanya altın detaylar", IsLight = false,
                BgBase = "#0B0D14", BgSurface = "#111420", CardBg = "#181C2C",
                AccentPrimary = "#F5C26B", AccentHover = "#D99B38", AccentBadge = "#D97706",
                TextPrimary = "#FAF8F5", TextSecondary = "#A6A095", Border = "#2B3046"
            }
        };

        Themes.AddRange(darkSoftThemes);
        Themes.AddRange(darkVibrantThemes);

        int darkCount = Themes.Count; // 10

        var lightCategories = new List<ThemeCategoryInfo>();

        // =====================================================================
        // 2. 50 AÇIK TEMA (themes/aegiscore-light-themes.json — 10 Kategori)
        // =====================================================================
        string? json = null;
        try
        {
            var diskPath = Path.Combine(AppContext.BaseDirectory, "themes", "aegiscore-light-themes.json");
            if (File.Exists(diskPath))
            {
                json = File.ReadAllText(diskPath);
            }
            else
            {
                var asm = Assembly.GetExecutingAssembly();
                var resName = asm.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("aegiscore-light-themes.json", StringComparison.OrdinalIgnoreCase));
                if (resName != null)
                {
                    using var stream = asm.GetManifestResourceStream(resName);
                    if (stream != null)
                    {
                        using var reader = new StreamReader(stream);
                        json = reader.ReadToEnd();
                    }
                }
            }
        }
        catch { }

        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("categories", out var catsEl) && catsEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var catEl in catsEl.EnumerateArray())
                    {
                        var catId = GetStr(catEl, "id", "cat");
                        var board = GetStr(catEl, "board", "01/10");
                        var title = GetStr(catEl, "title", "Temalar");
                        var desc = GetStr(catEl, "description", "");
                        int count = 0;

                        if (catEl.TryGetProperty("themes", out var thArr) && thArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var tEl in thArr.EnumerateArray())
                            {
                                count++;
                                Themes.Add(new AppThemePalette
                                {
                                    Id = GetStr(tEl, "id", DefaultThemeId),
                                    DisplayName = GetStr(tEl, "name", "Nordic Cobalt"),
                                    CategoryId = catId,
                                    CategoryBoard = board,
                                    CategoryTitle = title,
                                    Subtitle = $"{board} • {title}",
                                    IsLight = true,
                                    BgBase = GetStr(tEl, "bgBase", "#F7FAFC"),
                                    BgSurface = GetStr(tEl, "bgSurface", "#E6EEF6"),
                                    CardBg = GetStr(tEl, "cardBg", "#FFFFFF"),
                                    AccentPrimary = GetStr(tEl, "accentPrimary", "#1D4ED8"),
                                    AccentHover = GetStr(tEl, "accentHover", "#1E40AF"),
                                    AccentBadge = GetStr(tEl, "accentBadge", "#3B82F6"),
                                    TextPrimary = GetStr(tEl, "textPrimary", "#0F172A"),
                                    TextSecondary = GetStr(tEl, "textSecondary", "#475569"),
                                    Border = GetStr(tEl, "border", "#CBD5E1")
                                });
                            }
                        }

                        var shortName = board.Split('/')[0] + " · " + ShortenCategoryTitle(title);
                        lightCategories.Add(new ThemeCategoryInfo
                        {
                            Id = catId,
                            Board = board,
                            Title = title,
                            ShortPillLabel = shortName,
                            Description = desc,
                            Count = count
                        });
                    }
                }
            }
            catch { }
        }

        int lightCount = Themes.Count - darkCount;

        // Build Filter Pills Bar: All (60) -> Dark (10) -> Light (50) -> 2 Dark Groups -> 10 Light Categories
        Categories.Add(new ThemeCategoryInfo
        {
            Id = "all",
            Board = $"{Themes.Count} TEMA",
            Title = $"Tüm Temalar Koleksiyonu ({darkCount} Koyu + {lightCount} Açık Tema)",
            ShortPillLabel = $"Tümü ({Themes.Count})",
            Description = "60–30–10 renk hiyerarşisi ve WCAG 2.1 AA kontrast kurallarıyla tüm koyu ve açık temalar",
            Count = Themes.Count,
            IsSelected = true
        });

        Categories.Add(new ThemeCategoryInfo
        {
            Id = "all-dark",
            Board = $"{darkCount} KOYU",
            Title = "Koyu Temalar Koleksiyonu (Soft & Siber OLED)",
            ShortPillLabel = $"Koyu Temalar ({darkCount})",
            Description = "Gece kullanımı, OLED kontrastı ve masaüstü duvar kağıdı senkronizasyonu için tasarlanmış koyu paletler",
            Count = darkCount
        });

        Categories.Add(new ThemeCategoryInfo
        {
            Id = "all-light",
            Board = $"{lightCount} AÇIK",
            Title = "Açık Temalar Koleksiyonu (10 Kategori / 50 Palet)",
            ShortPillLabel = $"Açık Temalar ({lightCount})",
            Description = "60–30–10 renk dağılımı ve WCAG 2.1 AA erişilebilirlik standartlarına göre tasarlanmış 50 açık tema",
            Count = lightCount
        });

        Categories.Add(new ThemeCategoryInfo
        {
            Id = "dark-soft",
            Board = "KOYU 01/02",
            Title = "Koyu Soft Harmoniler",
            ShortPillLabel = "Koyu · Soft",
            Description = "Göz yormayan dengeli gece mavisi, lavanta, çam yeşili ve okyanus antrasit koyu temaları",
            Count = darkSoftThemes.Count
        });

        Categories.Add(new ThemeCategoryInfo
        {
            Id = "dark-vibrant",
            Board = "KOYU 02/02",
            Title = "Koyu Siber & Belirgin",
            ShortPillLabel = "Koyu · Belirgin",
            Description = "OLED karbon siyah, dinamik duvar kağıdı uyumu, siber zümrüt, yakut ve kraliyet altını",
            Count = darkVibrantThemes.Count
        });

        Categories.AddRange(lightCategories);
    }

    private static string ShortenCategoryTitle(string title) => title switch
    {
        var s when s.Contains("Monokromatik Mavi") => "Mavi Harmoni",
        var s when s.Contains("Monokromatik Yeşil") => "Yeşil & Sağlık",
        var s when s.Contains("Analog Serin") => "Analog Serin",
        var s when s.Contains("Analog Sıcak") => "Analog Sıcak",
        var s when s.Contains("Bölünmüş") => "Tamamlayıcı",
        var s when s.Contains("Nötr & Gölge") => "Nötr & Gölge",
        var s when s.Contains("Doğal Toprak") => "Doğal Toprak",
        var s when s.Contains("Pastel") => "Pastel & Nötr",
        var s when s.Contains("Mücevher") => "Mücevher Vurgu",
        var s when s.Contains("Modern") => "Modern WCAG",
        _ => title
    };

    private static string GetStr(JsonElement el, string prop, string fallback) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : fallback;

    public static string NormalizeThemeId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return DefaultThemeId;
        if (LegacyIdMap.TryGetValue(id, out var mapped)) id = mapped;
        var match = Themes.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        return match?.Id ?? DefaultThemeId;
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
        var selectedRef = GetTheme(themeId);
        var normMode = NormalizeTitleBarMode(titleBarStyle);

        foreach (var t in Themes)
            t.IsActive = t.Id.Equals(selectedRef.Id, StringComparison.OrdinalIgnoreCase);

        bool hasWp = TryExtractWallpaperHue(out double wpHue, out double wpSat, out MediaColor wpPreview);

        var palette = selectedRef.DynamicWallpaperSync && hasWp
            ? BuildDynamicWallpaperPalette(selectedRef, wpHue, wpSat)
            : selectedRef;

        var res = System.Windows.Application.Current.Resources;

        var cBase = ParseColor(palette.BgBase);
        var cSurface = ParseColor(palette.BgSurface);
        var cCard = ParseColor(palette.CardBg);
        var cAccPrimary = ParseColor(palette.AccentPrimary);
        var cAccHover = ParseColor(palette.AccentHover);
        var cAccBadge = ParseColor(palette.AccentBadge);
        var cTextPri = ParseColor(palette.TextPrimary);
        var cTextSec = ParseColor(palette.TextSecondary);
        var cBorder = ParseColor(palette.Border);

        // 1. 60-30-10 Token Role Mapping (Works seamlessly for BOTH Dark & Light palettes)
        // 60% Dominant Base
        res["BgCanvas"] = new SolidColorBrush(cBase);

        // 30% Secondary Surface (Sidebar, Top Bar, Hero Scan Panel, Passive State Backgrounds)
        res["BgSidebar"] = new SolidColorBrush(cSurface);
        res["BgHeader"] = new SolidColorBrush(cSurface);
        res["BgElevated"] = new SolidColorBrush(palette.IsLight ? cSurface : Blend(cCard, cSurface, 0.35));
        res["BgHover"] = new SolidColorBrush(Blend(cSurface, cAccPrimary, palette.IsLight ? 0.08 : 0.16));
        res["HeroStartColor"] = Blend(cSurface, cAccPrimary, palette.IsLight ? 0.06 : 0.14);
        res["HeroEndColor"] = cSurface;

        // Elevated Cards & Modal Windows
        res["BgSurface"] = new SolidColorBrush(cCard);
        res["BgModal"] = new SolidColorBrush(cCard);

        // 10% Primary Accent, Hover & Secondary Badge
        res["AccentBlue"] = new SolidColorBrush(cAccPrimary);
        res["AccentCyan"] = new SolidColorBrush(cAccPrimary);
        res["AccentHoverBrush"] = new SolidColorBrush(cAccHover);
        res["AccentBadgeBrush"] = new SolidColorBrush(cAccBadge);
        res["AccentSecondaryBrush"] = new SolidColorBrush(cAccBadge);

        var ctaBrush = new LinearGradientBrush(
            cAccPrimary,
            palette.IsLight ? cAccPrimary : Blend(cAccPrimary, cAccHover, 0.35),
            new System.Windows.Point(0, 0),
            new System.Windows.Point(1, 0));
        ctaBrush.Freeze();
        res["CtaGradientBrush"] = ctaBrush;

        // Active menu / subtle accent surfaces & borders
        res["BgAccentSubtle"] = new SolidColorBrush(Blend(cCard, cAccPrimary, palette.IsLight ? 0.11 : 0.20));
        res["BorderAccentSubtle"] = new SolidColorBrush(Blend(cBorder, cAccPrimary, palette.IsLight ? 0.42 : 0.55));

        // 1px Soft Borders & Stronger Hover Borders
        res["BorderSubtle"] = new SolidColorBrush(cBorder);
        res["BorderStrong"] = new SolidColorBrush(Blend(cBorder, cTextSec, palette.IsLight ? 0.28 : 0.35));

        // WCAG AA Typography & Contrast-Checked Button/Badge Text
        res["TextPrimary"] = new SolidColorBrush(cTextPri);
        res["TextSecondary"] = new SolidColorBrush(cTextSec);
        res["TextMuted"] = new SolidColorBrush(Blend(cTextSec, cBase, 0.24));
        res["OnAccentText"] = new SolidColorBrush(GetContrastingTextColor(cAccPrimary));
        res["OnBadgeText"] = new SolidColorBrush(GetContrastingTextColor(cAccBadge));

        // Subtle ambient aurora harmonized with theme tokens
        res["Aurora1Brush"] = new SolidColorBrush(cAccPrimary);
        res["Aurora2Brush"] = new SolidColorBrush(cAccBadge);
        res["Aurora3Brush"] = new SolidColorBrush(cSurface);

        // 2. Fixed Semantic Status Colors (Unified semantic hues across all themes; surface-aware banner tints)
        res["AccentGreen"] = BrushFromHex(SemanticSuccess);
        res["AccentAmber"] = BrushFromHex(SemanticWarning);
        res["AccentRed"] = BrushFromHex(SemanticDanger);

        if (palette.IsLight)
        {
            res["TrustBannerBg"] = BrushFromHex(SemanticSuccessBg);
            res["TrustBannerBorder"] = BrushFromHex(SemanticSuccess);
            res["TrustBannerText"] = BrushFromHex(SemanticSuccessText);

            res["WarnBannerBg"] = BrushFromHex(SemanticWarningBg);
            res["WarnBannerBorder"] = BrushFromHex(SemanticWarning);
            res["WarnBannerText"] = BrushFromHex(SemanticWarningText);

            res["DangerBannerBg"] = BrushFromHex(SemanticDangerBg);
            res["DangerBannerBorder"] = BrushFromHex(SemanticDanger);
            res["DangerBannerText"] = BrushFromHex(SemanticDangerText);

            res["ModalScrimBrush"] = BrushFromHex("#660F172A");
        }
        else
        {
            res["TrustBannerBg"] = new SolidColorBrush(Blend(cCard, ParseColor(SemanticSuccess), 0.16));
            res["TrustBannerBorder"] = BrushFromHex(SemanticSuccess);
            res["TrustBannerText"] = BrushFromHex("#6EE7B7");

            res["WarnBannerBg"] = new SolidColorBrush(Blend(cCard, ParseColor(SemanticWarning), 0.18));
            res["WarnBannerBorder"] = BrushFromHex(SemanticWarning);
            res["WarnBannerText"] = BrushFromHex("#FCD34D");

            res["DangerBannerBg"] = new SolidColorBrush(Blend(cCard, ParseColor(SemanticDanger), 0.18));
            res["DangerBannerBorder"] = BrushFromHex(SemanticDanger);
            res["DangerBannerText"] = BrushFromHex("#FCA5A5");

            res["ModalScrimBrush"] = BrushFromHex("#9904070E");
        }

        // Top Bar background
        var titleBarColor = ComputeFramelessTitleBarColor(cSurface, palette.IsLight, normMode, hasWp, wpHue, wpSat);
        res["BgTitleBar"] = new SolidColorBrush(titleBarColor);

        ApplyDwmBackdropAndTitleBar(window, palette.IsLight, normMode, titleBarColor, cBorder);
        return hasWp ? wpPreview : cAccPrimary;
    }

    private static AppThemePalette BuildDynamicWallpaperPalette(AppThemePalette template, double hue, double sat)
    {
        double s = Math.Clamp(sat, 0.45, 0.85);
        double secHue = (hue + 38.0) % 360.0;
        return new AppThemePalette
        {
            Id = template.Id,
            DisplayName = template.DisplayName,
            CategoryId = template.CategoryId,
            CategoryBoard = template.CategoryBoard,
            CategoryTitle = template.CategoryTitle,
            Subtitle = template.Subtitle,
            IsLight = false,
            DynamicWallpaperSync = true,
            BgBase = HexFromHsl(hue, 0.34, 0.06),
            BgSurface = HexFromHsl(hue, 0.36, 0.09),
            CardBg = HexFromHsl(hue, 0.35, 0.13),
            AccentPrimary = HexFromHsl(hue, Math.Max(0.68, s), 0.58),
            AccentHover = HexFromHsl(hue, Math.Max(0.68, s), 0.48),
            AccentBadge = HexFromHsl(secHue, Math.Max(0.62, s), 0.56),
            TextPrimary = "#F8FAFC",
            TextSecondary = HexFromHsl(hue, 0.18, 0.68),
            Border = HexFromHsl(hue, 0.30, 0.22)
        };
    }

    public static string GetContrastingTextHex(string bgHex)
    {
        try
        {
            var c = ParseColor(bgHex);
            return GetRelativeLuminance(c) > 0.40 ? "#09111E" : "#FFFFFF";
        }
        catch
        {
            return "#FFFFFF";
        }
    }

    private static MediaColor GetContrastingTextColor(MediaColor bg) =>
        GetRelativeLuminance(bg) > 0.40
            ? MediaColor.FromRgb(9, 17, 30)
            : MediaColor.FromRgb(255, 255, 255);

    private static double GetRelativeLuminance(MediaColor c)
    {
        static double Chan(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Chan(c.R) + 0.7152 * Chan(c.G) + 0.0722 * Chan(c.B);
    }

    private static MediaColor Blend(MediaColor a, MediaColor b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        byte r = (byte)Math.Clamp((int)Math.Round(a.R * (1 - t) + b.R * t), 0, 255);
        byte g = (byte)Math.Clamp((int)Math.Round(a.G * (1 - t) + b.G * t), 0, 255);
        byte bl = (byte)Math.Clamp((int)Math.Round(a.B * (1 - t) + b.B * t), 0, 255);
        return MediaColor.FromRgb(r, g, bl);
    }

    private static MediaColor ComputeFramelessTitleBarColor(
        MediaColor bgSurface,
        bool isLight,
        string normMode,
        bool hasWallpaper,
        double wpHue,
        double wpSat)
    {
        if (normMode == "theme-match" || !hasWallpaper)
            return bgSurface;

        if (isLight)
        {
            double tintOpacity = normMode == "wallpaper-vivid" ? 0.20 : 0.08;
            var wpTone = ColorFromHsl(wpHue, Math.Clamp(wpSat, 0.30, 0.72), 0.78);
            return Blend(bgSurface, wpTone, tintOpacity);
        }
        else
        {
            double tintOpacity = normMode == "wallpaper-vivid" ? 0.34 : 0.16;
            var wpTone = ColorFromHsl(wpHue, Math.Clamp(wpSat, 0.38, 0.78), 0.22);
            return Blend(bgSurface, wpTone, tintOpacity);
        }
    }

    private static void ApplyDwmBackdropAndTitleBar(
        Window window,
        bool isLight,
        string normMode,
        MediaColor captionColor,
        MediaColor borderColor)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        int darkMode = isLight ? 0 : 1;
        int roundPref = DWMWCP_ROUND;
        int backdrop = normMode == "wallpaper-vivid" ? DWMSBT_TRANSIENTWINDOW : DWMSBT_MAINWINDOW;
        int captionRef = ToColorRef(captionColor);
        int borderRef = ToColorRef(borderColor);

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
        dominantHue = 215;
        dominantSat = 0.60;
        previewColor = MediaColor.FromRgb(29, 78, 216);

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
                dominantSat = 0.12;
                previewColor = ColorFromHsl(215, 0.16, 0.46);
                return true;
            }

            int bestBin = 0;
            for (int i = 1; i < bins; i++)
                if (binWeight[i] > binWeight[bestBin]) bestBin = i;

            double wTot = binWeight[bestBin];
            double avgRad = Math.Atan2(binHueSin[bestBin] / wTot, binHueCos[bestBin] / wTot);
            double deg = avgRad * 180.0 / Math.PI;
            if (deg < 0) deg += 360.0;

            dominantHue = deg;
            dominantSat = Math.Clamp(binSatSum[bestBin] / wTot, 0.20, 0.85);
            previewColor = ColorFromHsl(dominantHue, Math.Clamp(dominantSat, 0.50, 0.80), 0.50);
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

        if (Math.Abs(max - min) < 0.0001) { h = 0; s = 0; return; }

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
