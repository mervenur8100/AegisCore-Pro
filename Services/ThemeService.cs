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
    string Group, // "Soft" or "Belirgin"
    string Canvas,
    string Sidebar,
    string Header,
    string Surface,
    string Elevated,
    string BorderSubtle,
    string BorderStrong,
    string TextPrimary,
    string TextSecondary,
    string TextMuted,
    string AccentPrimary,
    string AccentHover,
    string PreviewSwatch);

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
        // --- SOFT TEMALAR (Göz yormayan, sakin) ---
        new("SoftNavy", "Gece Mavisi (Soft)", "Soft",
            Canvas: "#0B1120", Sidebar: "#0F172A", Header: "#0D1526",
            Surface: "#131C31", Elevated: "#1A263E", BorderSubtle: "#1F2D45", BorderStrong: "#334155",
            TextPrimary: "#F1F5F9", TextSecondary: "#94A3B8", TextMuted: "#64748B",
            AccentPrimary: "#2563EB", AccentHover: "#3B82F6", PreviewSwatch: "#38BDF8"),

        new("SoftLavender", "Yumuşak Lavanta (Soft)", "Soft",
            Canvas: "#13111C", Sidebar: "#181525", Header: "#161321",
            Surface: "#1D192B", Elevated: "#262138", BorderSubtle: "#2D2742", BorderStrong: "#433A63",
            TextPrimary: "#F5F3FF", TextSecondary: "#A79EC4", TextMuted: "#766D94",
            AccentPrimary: "#7C3AED", AccentHover: "#8B5CF6", PreviewSwatch: "#C084FC"),

        new("SoftSage", "Adaçayı Orman (Soft)", "Soft",
            Canvas: "#0C1411", Sidebar: "#101B17", Header: "#0E1814",
            Surface: "#14221D", Elevated: "#1B2E27", BorderSubtle: "#213830", BorderStrong: "#315246",
            TextPrimary: "#ECFDF5", TextSecondary: "#94B8A8", TextMuted: "#648577",
            AccentPrimary: "#059669", AccentHover: "#10B981", PreviewSwatch: "#34D399"),

        new("SoftLight", "Sıcak Gün Işığı (Soft Açık)", "Soft",
            Canvas: "#F1F5F9", Sidebar: "#FFFFFF", Header: "#F8FAFC",
            Surface: "#FFFFFF", Elevated: "#E2E8F0", BorderSubtle: "#CBD5E1", BorderStrong: "#94A3B8",
            TextPrimary: "#0F172A", TextSecondary: "#475569", TextMuted: "#64748B",
            AccentPrimary: "#2563EB", AccentHover: "#1D4ED8", PreviewSwatch: "#E2E8F0"),

        // --- BELİRGİN TEMALAR (Keskin kontrast, güçlü vurgu) ---
        new("VibrantCyber", "Siber Neon (Belirgin)", "Belirgin",
            Canvas: "#05070E", Sidebar: "#080C18", Header: "#070B16",
            Surface: "#0D1326", Elevated: "#141E3A", BorderSubtle: "#1B2B52", BorderStrong: "#0EA5E9",
            TextPrimary: "#F8FAFC", TextSecondary: "#93C5FD", TextMuted: "#60A5FA",
            AccentPrimary: "#0284C7", AccentHover: "#06B6D4", PreviewSwatch: "#00E5FF"),

        new("VibrantCrimson", "Kızıl Zırh (Belirgin)", "Belirgin",
            Canvas: "#12090B", Sidebar: "#190C10", Header: "#160A0E",
            Surface: "#211015", Elevated: "#2D161D", BorderSubtle: "#3D1D27", BorderStrong: "#E11D48",
            TextPrimary: "#FFF1F2", TextSecondary: "#FDA4AF", TextMuted: "#FB7185",
            AccentPrimary: "#E11D48", AccentHover: "#F43F5E", PreviewSwatch: "#F43F5E"),

        new("VibrantAmber", "Altın Kehribar (Belirgin)", "Belirgin",
            Canvas: "#110E08", Sidebar: "#18140B", Header: "#151109",
            Surface: "#201A0F", Elevated: "#2C2415", BorderSubtle: "#3D311B", BorderStrong: "#D97706",
            TextPrimary: "#FFFBEB", TextSecondary: "#FCD34D", TextMuted: "#D97706",
            AccentPrimary: "#D97706", AccentHover: "#F59E0B", PreviewSwatch: "#F59E0B")
    ];

    public static AppThemePalette GetTheme(string? id) =>
        Themes.FirstOrDefault(t => t.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? Themes[0];

    public static void ApplyTheme(Window window, string themeId, bool matchTitleBarToWallpaper)
    {
        var palette = GetTheme(themeId);
        var res = System.Windows.Application.Current.Resources;

        res["BgCanvas"] = BrushFromHex(palette.Canvas);
        res["BgSidebar"] = BrushFromHex(palette.Sidebar);
        res["BgHeader"] = BrushFromHex(palette.Header);
        res["BgSurface"] = BrushFromHex(palette.Surface);
        res["BgElevated"] = BrushFromHex(palette.Elevated);
        res["BorderSubtle"] = BrushFromHex(palette.BorderSubtle);
        res["BorderStrong"] = BrushFromHex(palette.BorderStrong);
        res["TextPrimary"] = BrushFromHex(palette.TextPrimary);
        res["TextSecondary"] = BrushFromHex(palette.TextSecondary);
        res["TextMuted"] = BrushFromHex(palette.TextMuted);
        res["AccentBlue"] = BrushFromHex(palette.AccentPrimary);
        res["AccentCyan"] = BrushFromHex(palette.AccentHover);

        ApplyTitleBarColor(window, palette, matchTitleBarToWallpaper);
    }

    public static void ApplyTitleBarColor(Window window, AppThemePalette palette, bool matchWallpaper)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        MediaColor captionColor;
        if (matchWallpaper && TryExtractWallpaperColor(out var wpColor))
        {
            captionColor = wpColor;
        }
        else
        {
            captionColor = (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(palette.Header);
        }

        // Compute optimal high-contrast text color (white vs dark charcoal)
        double luminance = (0.299 * captionColor.R + 0.587 * captionColor.G + 0.114 * captionColor.B) / 255.0;
        bool isDarkBar = luminance < 0.56;
        var textColor = isDarkBar
            ? MediaColor.FromRgb(248, 250, 252)
            : MediaColor.FromRgb(15, 23, 42);

        int darkMode = isDarkBar ? 1 : 0;
        int captionColorRef = ToColorRef(captionColor);
        int textColorRef = ToColorRef(textColor);
        int borderColorRef = ToColorRef(captionColor);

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
    /// Reads the user's current Windows desktop wallpaper safely (read-only) and extracts its dominant harmonious color.
    /// </summary>
    public static bool TryExtractWallpaperColor(out MediaColor color)
    {
        color = default;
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
            using var thumb = new Bitmap(48, 48);
            using (var g = Graphics.FromImage(thumb))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Low;
                g.DrawImage(img, 0, 0, 48, 48);
            }

            double rSum = 0, gSum = 0, bSum = 0, weightSum = 0;
            for (int y = 0; y < 48; y++)
            {
                for (int x = 0; x < 48; x++)
                {
                    var px = thumb.GetPixel(x, y);
                    // Prefer colorful/mid-tone pixels over pure black/white so the wallpaper's real color shines through
                    int max = Math.Max(px.R, Math.Max(px.G, px.B));
                    int min = Math.Min(px.R, Math.Min(px.G, px.B));
                    double sat = max > 0 ? (max - min) / (double)max : 0;
                    double w = 0.25 + (sat * 2.5);

                    rSum += px.R * w;
                    gSum += px.G * w;
                    bSum += px.B * w;
                    weightSum += w;
                }
            }

            if (weightSum <= 0) return false;

            byte r = (byte)Math.Clamp((int)Math.Round(rSum / weightSum), 0, 255);
            byte gCol = (byte)Math.Clamp((int)Math.Round(gSum / weightSum), 0, 255);
            byte b = (byte)Math.Clamp((int)Math.Round(bSum / weightSum), 0, 255);

            color = MediaColor.FromRgb(r, gCol, b);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int ToColorRef(MediaColor c) => c.R | (c.G << 8) | (c.B << 16);

    private static SolidColorBrush BrushFromHex(string hex) =>
        new((MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(hex));
}
