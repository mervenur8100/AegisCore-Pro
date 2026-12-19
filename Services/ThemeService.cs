using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using MediaColor = System.Windows.Media.Color;

namespace DriverGuard.Services;

public record AppThemePalette(
    string Id,
    string DisplayName,
    string Subtitle,
    string Group, // "Soft" or "Belirgin"
    bool IsLight,
    string Canvas,
    string Sidebar,
    string Header,
    string Surface,
    string Elevated,
    string HeroStart,
    string HeroEnd,
    string AccentSubtleBg,
    string AccentSubtleBorder,
    string BorderSubtle,
    string BorderStrong,
    string TextPrimary,
    string TextSecondary,
    string TextMuted,
    string AccentPrimary,
    string AccentBright);

public static class ThemeService
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static readonly List<AppThemePalette> Themes =
    [
        // =========================================================================
        // SOFT TEMALAR — Göz yormayan, düşük kontrastlı, uzun kullanıma uygun tonlar
        // =========================================================================
        new("SoftSlate", "Okyanus Arduvaz", "Dengeli, sakin kurumsal koyu ton", "Soft", IsLight: false,
            Canvas: "#0D1117", Sidebar: "#11161F", Header: "#0F141C",
            Surface: "#161C26", Elevated: "#1E2633",
            HeroStart: "#162235", HeroEnd: "#121822",
            AccentSubtleBg: "#16253D", AccentSubtleBorder: "#26436E",
            BorderSubtle: "#222B3A", BorderStrong: "#334155",
            TextPrimary: "#E6EDF3", TextSecondary: "#94A3B8", TextMuted: "#64748B",
            AccentPrimary: "#2563EB", AccentBright: "#60A5FA"),

        new("SoftNord", "Kuzey Buzulu (Nord)", "İskandinav mat mavi-gri, sıfır göz yorgunluğu", "Soft", IsLight: false,
            Canvas: "#1B1F27", Sidebar: "#202530", Header: "#1E222B",
            Surface: "#252B37", Elevated: "#2F3645",
            HeroStart: "#273242", HeroEnd: "#222733",
            AccentSubtleBg: "#263447", AccentSubtleBorder: "#3D5675",
            BorderSubtle: "#313847", BorderStrong: "#434C5E",
            TextPrimary: "#ECEFF4", TextSecondary: "#AEB8C8", TextMuted: "#7B8698",
            AccentPrimary: "#4C78A8", AccentBright: "#88C0D0"),

        new("SoftMocha", "Kadife Lavanta", "Yumuşak gece moru ve pastel menekşe", "Soft", IsLight: false,
            Canvas: "#15141D", Sidebar: "#1A1824", Header: "#171620",
            Surface: "#201E2C", Elevated: "#2A273A",
            HeroStart: "#27223C", HeroEnd: "#1C1A27",
            AccentSubtleBg: "#2A2344", AccentSubtleBorder: "#4A3C78",
            BorderSubtle: "#2D2A3E", BorderStrong: "#413C58",
            TextPrimary: "#EFEFF8", TextSecondary: "#A6A0C0", TextMuted: "#756F91",
            AccentPrimary: "#7C3AED", AccentBright: "#A78BFA"),

        new("SoftSage", "Adaçayı & Çam", "Doğal mat yeşil-antrasit dinlendirici palet", "Soft", IsLight: false,
            Canvas: "#111614", Sidebar: "#151C19", Header: "#131917",
            Surface: "#1A2320", Elevated: "#222E2A",
            HeroStart: "#1B2D26", HeroEnd: "#161E1B",
            AccentSubtleBg: "#193028", AccentSubtleBorder: "#2A5445",
            BorderSubtle: "#25332E", BorderStrong: "#354A42",
            TextPrimary: "#E7F0EC", TextSecondary: "#97AEA5", TextMuted: "#688077",
            AccentPrimary: "#059669", AccentBright: "#34D399"),

        new("SoftPearl", "İnci Gün Işığı (Açık)", "Yumuşak kırık beyaz yüzeyler, keskin okunabilirlik", "Soft", IsLight: true,
            Canvas: "#F3F5F8", Sidebar: "#FAFBFD", Header: "#F8FAFC",
            Surface: "#FFFFFF", Elevated: "#EEF2F7",
            HeroStart: "#EBF2FF", HeroEnd: "#F5F7FB",
            AccentSubtleBg: "#E6EFFD", AccentSubtleBorder: "#B6D0FB",
            BorderSubtle: "#DCE3EC", BorderStrong: "#B8C4D4",
            TextPrimary: "#0F172A", TextSecondary: "#475569", TextMuted: "#64748B",
            AccentPrimary: "#2563EB", AccentBright: "#1D4ED8"),

        // =========================================================================
        // BELİRGİN TEMALAR — Nötr karbon yüzeyler + keskin, yüksek kontrastlı vurgu
        // =========================================================================
        new("VibrantWallpaper", "Duvar Kağıdı Dinamik", "Masaüstü duvar kağıdınızın baskın tonuna otomatik uyum", "Belirgin", IsLight: false,
            Canvas: "#0B0E14", Sidebar: "#0F131C", Header: "#0D1119",
            Surface: "#141A26", Elevated: "#1C2434",
            HeroStart: "#16243B", HeroEnd: "#111620",
            AccentSubtleBg: "#182842", AccentSubtleBorder: "#2D4F85",
            BorderSubtle: "#212B3D", BorderStrong: "#384966",
            TextPrimary: "#F8FAFC", TextSecondary: "#94A3B8", TextMuted: "#64748B",
            AccentPrimary: "#2563EB", AccentBright: "#38BDF8"),

        new("VibrantCyber", "Obsidyen Siber", "Saf OLED siyah-karbon ve elektrik mavisi kontrastı", "Belirgin", IsLight: false,
            Canvas: "#06080D", Sidebar: "#0A0D15", Header: "#080B12",
            Surface: "#0F1420", Elevated: "#171F30",
            HeroStart: "#0E2038", HeroEnd: "#0B0F19",
            AccentSubtleBg: "#0E2540", AccentSubtleBorder: "#0284C7",
            BorderSubtle: "#1A2438", BorderStrong: "#2B3D5E",
            TextPrimary: "#F8FAFC", TextSecondary: "#94A3B8", TextMuted: "#64748B",
            AccentPrimary: "#0284C7", AccentBright: "#38BDF8"),

        new("VibrantRuby", "Yakut Karbon", "Mat antrasit karbon üzerinde keskin yakut kırmızısı", "Belirgin", IsLight: false,
            Canvas: "#0B0B0E", Sidebar: "#101014", Header: "#0D0D11",
            Surface: "#16161C", Elevated: "#202028",
            HeroStart: "#261219", HeroEnd: "#131318",
            AccentSubtleBg: "#2B141C", AccentSubtleBorder: "#9F1239",
            BorderSubtle: "#24242E", BorderStrong: "#3A3A4A",
            TextPrimary: "#F8FAFC", TextSecondary: "#A1A1AA", TextMuted: "#71717A",
            AccentPrimary: "#E11D48", AccentBright: "#FB7185"),

        new("VibrantGold", "Titanyum Kehribar", "Koyu fırçalanmış titanyum ve sıcak altın vurgular", "Belirgin", IsLight: false,
            Canvas: "#0C0C0E", Sidebar: "#111114", Header: "#0E0E11",
            Surface: "#17171B", Elevated: "#222228",
            HeroStart: "#261E10", HeroEnd: "#141418",
            AccentSubtleBg: "#2B2111", AccentSubtleBorder: "#92400E",
            BorderSubtle: "#26262E", BorderStrong: "#3F3F4A",
            TextPrimary: "#FAFAFA", TextSecondary: "#A1A1AA", TextMuted: "#71717A",
            AccentPrimary: "#D97706", AccentBright: "#FBBF24"),

        new("VibrantEmerald", "Zümrüt Grafit", "Koyu grafit yüzeyler ve yüksek görünürlüklü zümrüt", "Belirgin", IsLight: false,
            Canvas: "#080C0A", Sidebar: "#0C120F", Header: "#0A0F0D",
            Surface: "#121A16", Elevated: "#1A2620",
            HeroStart: "#11291F", HeroEnd: "#0E1512",
            AccentSubtleBg: "#122E22", AccentSubtleBorder: "#047857",
            BorderSubtle: "#1E2D26", BorderStrong: "#2E473B",
            TextPrimary: "#F8FAFC", TextSecondary: "#9CA8A2", TextMuted: "#697871",
            AccentPrimary: "#059669", AccentBright: "#34D399")
    ];

    public static AppThemePalette GetTheme(string? id) =>
        Themes.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? Themes[0];

    public static MediaColor ApplyTheme(Window window, string? themeId, string? titleBarStyle)
    {
        var palette = GetTheme(themeId);
        bool hasWp = TryExtractWallpaperHue(out double wpHue, out double wpSat, out MediaColor wpPreview);

        // If user selected Dynamic Wallpaper theme, synthesize a clean studio palette from their wallpaper hue!
        if (palette.Id.Equals("VibrantWallpaper", StringComparison.OrdinalIgnoreCase) && hasWp)
        {
            palette = BuildDynamicWallpaperPalette(wpHue, wpSat);
        }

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
        res["AccentBlue"] = BrushFromHex(palette.AccentPrimary);
        res["AccentCyan"] = BrushFromHex(palette.AccentBright);
        res["HeroStartColor"] = ParseColor(palette.HeroStart);
        res["HeroEndColor"] = ParseColor(palette.HeroEnd);

        ApplyTitleBarColor(window, palette, titleBarStyle ?? "WallpaperSoft", hasWp, wpHue, wpSat);
        return hasWp ? wpPreview : ParseColor(palette.AccentPrimary);
    }

    private static AppThemePalette BuildDynamicWallpaperPalette(double h, double s)
    {
        double sSurf = Math.Clamp(s * 0.35, 0.08, 0.26);
        double sAcc = Math.Clamp(Math.Max(s, 0.62), 0.55, 0.82);

        return new AppThemePalette(
            "VibrantWallpaper",
            "Duvar Kağıdı Dinamik",
            "Masaüstü duvar kağıdınızın baskın tonuna otomatik uyum",
            "Belirgin",
            IsLight: false,
            Canvas: HexFromHsl(h, sSurf, 0.06),
            Sidebar: HexFromHsl(h, sSurf, 0.08),
            Header: HexFromHsl(h, sSurf, 0.07),
            Surface: HexFromHsl(h, sSurf, 0.11),
            Elevated: HexFromHsl(h, sSurf, 0.15),
            HeroStart: HexFromHsl(h, Math.Clamp(sAcc * 0.55, 0.2, 0.45), 0.16),
            HeroEnd: HexFromHsl(h, sSurf, 0.09),
            AccentSubtleBg: HexFromHsl(h, Math.Clamp(sAcc * 0.5, 0.2, 0.42), 0.16),
            AccentSubtleBorder: HexFromHsl(h, sAcc * 0.7, 0.34),
            BorderSubtle: HexFromHsl(h, sSurf, 0.17),
            BorderStrong: HexFromHsl(h, sSurf * 1.1, 0.26),
            TextPrimary: "#F8FAFC",
            TextSecondary: "#94A3B8",
            TextMuted: "#64748B",
            AccentPrimary: HexFromHsl(h, sAcc, 0.46),
            AccentBright: HexFromHsl(h, Math.Min(0.90, sAcc + 0.08), 0.62));
    }

    public static void ApplyTitleBarColor(
        Window window,
        AppThemePalette palette,
        string titleBarStyle,
        bool hasWallpaper,
        double wpHue,
        double wpSat)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        MediaColor captionColor;
        if (titleBarStyle == "ThemeUnified" || !hasWallpaper)
        {
            // Seamless frameless look matching the app's top header
            captionColor = ParseColor(palette.Header);
        }
        else if (titleBarStyle == "WallpaperVibrant")
        {
            // Jewel-toned, balanced architectural accent from wallpaper hue (never muddy or neon-garish)
            double sat = Math.Clamp(wpSat * 0.75, 0.22, 0.52);
            double lum = palette.IsLight ? 0.86 : 0.22;
            captionColor = ColorFromHsl(wpHue, sat, lum);
        }
        else
        {
            // WallpaperSoft (default): subtle, executive wallpaper-tinted dark/light bar that harmonizes with the app!
            double sat = Math.Clamp(wpSat * 0.48, 0.10, 0.34);
            double lum = palette.IsLight ? 0.93 : 0.12;
            captionColor = ColorFromHsl(wpHue, sat, lum);
        }

        double luminance = (0.299 * captionColor.R + 0.587 * captionColor.G + 0.114 * captionColor.B) / 255.0;
        bool isDarkBar = luminance < 0.56;
        var textColor = isDarkBar
            ? MediaColor.FromRgb(241, 245, 249)
            : MediaColor.FromRgb(15, 23, 42);

        var borderColor = ParseColor(palette.BorderSubtle);

        int darkMode = isDarkBar ? 1 : 0;
        int captionColorRef = ToColorRef(captionColor);
        int textColorRef = ToColorRef(textColor);
        int borderColorRef = ToColorRef(borderColor);

        try
        {
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColorRef, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref textColorRef, sizeof(int));
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColorRef, sizeof(int));
        }
        catch { }
    }

    /// <summary>
    /// Extracts the clean dominant Hue (0..360) and Saturation (0..1) from the user's Desktop Wallpaper
    /// using a 24-bin HSL Hue Histogram so multi-colored photos NEVER average out into muddy brown!
    /// </summary>
    public static bool TryExtractWallpaperHue(out double dominantHue, out double dominantSat, out MediaColor previewColor)
    {
        dominantHue = 215;
        dominantSat = 0.5;
        previewColor = MediaColor.FromRgb(37, 99, 235);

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

                    // Ignore near-black, near-white, and desaturated grey noise
                    if (l < 0.08 || l > 0.92 || s < 0.12) continue;
                    chromaticPixels++;

                    // Favor rich mid-luminance & saturated colors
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

            // Monochrome / greyscale wallpaper fallback -> sleek neutral slate
            if (chromaticPixels < 35)
            {
                dominantHue = 215;
                dominantSat = 0.08;
                previewColor = ColorFromHsl(215, 0.12, 0.45);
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
            dominantSat = Math.Clamp(binSatSum[bestBin] / wTot, 0.18, 0.85);
            previewColor = ColorFromHsl(dominantHue, Math.Clamp(dominantSat, 0.45, 0.78), 0.52);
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
