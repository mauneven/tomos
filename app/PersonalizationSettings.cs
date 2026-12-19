using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tomos;

public sealed record ReadingSettingsState(
    [property: JsonPropertyName("language")] string Language = "auto",
    // Free core settings
    [property: JsonPropertyName("app_theme")] string AppTheme = "system",              // "system" | "light" | "dark"
    [property: JsonPropertyName("reader_translucent")] bool ReaderTranslucent = true,  // Free: transparent Mica/Acrylic reading surface vs solid paper
    [property: JsonPropertyName("font_size")] double FontSize = 19.0,                  // 14..32
    [property: JsonPropertyName("line_height")] double LineHeight = 1.65,              // 1.3..2.1
    [property: JsonPropertyName("manga_rtl")] bool MangaRtl = true,
    [property: JsonPropertyName("manga_view_mode")] string MangaViewMode = "single",   // "single" | "spread" | "webtoon"
    [property: JsonPropertyName("pdf_view_mode")] string PdfViewMode = "single",       // "single" | "spread"
    // Tomos Supporter visual & editorial personalization
    [property: JsonPropertyName("paper_theme")] string PaperTheme = "auto",            // "auto" | "warm_paper" | "sepia" | "sage" | "nordic" | "oled"
    [property: JsonPropertyName("backdrop_material")] string BackdropMaterial = "mica",// "mica" | "mica_alt" | "acrylic" | "solid"
    [property: JsonPropertyName("accent_preset")] string AccentPreset = "system",      // "system" | "amber" | "terracotta" | "emerald" | "cobalt" | "plum" | "rose" | "custom"
    [property: JsonPropertyName("custom_accent_hex")] string CustomAccentHex = "#D97736",
    [property: JsonPropertyName("font_family")] string FontFamily = "Georgia",         // Free: Georgia, Segoe UI; Supporter: Sitka Text, Palatino Linotype, Cambria, Book Antiqua, Cascadia Mono
    [property: JsonPropertyName("text_alignment")] string TextAlignment = "left",      // "left" | "justify"
    [property: JsonPropertyName("column_width")] double ColumnWidth = 740.0,           // 560..980
    [property: JsonPropertyName("paragraph_spacing")] double ParagraphSpacing = 14.0,  // 8..28
    [property: JsonPropertyName("ambient_cover_glow")] bool AmbientCoverGlow = false,
    [property: JsonPropertyName("pdf_night_filter")] string PdfNightFilter = "none"    // "none" | "warm" | "dim"
)
{
    public static ReadingSettingsState Default => new();

    public static bool IsFreeFont(string font) =>
        string.Equals(font, "Georgia", StringComparison.OrdinalIgnoreCase)
        || string.Equals(font, "Segoe UI", StringComparison.OrdinalIgnoreCase);

    public ReadingSettingsState Normalize()
    {
        string lang = string.IsNullOrWhiteSpace(Language) ? "auto" : Language.Trim();
        string appTheme = AppTheme is "light" or "dark" ? AppTheme : "system";
        double fs = Math.Clamp(FontSize, 14.0, 32.0);
        double lh = Math.Clamp(LineHeight, 1.3, 2.1);
        string mangaMode = MangaViewMode is "spread" or "webtoon" ? MangaViewMode : "single";
        string pdfMode = PdfViewMode is "spread" ? "spread" : "single";
        string paper = PaperTheme is "warm_paper" or "sepia" or "sage" or "nordic" or "oled" ? PaperTheme : "auto";
        string mat = BackdropMaterial is "mica_alt" or "acrylic" or "solid" ? BackdropMaterial : "mica";
        string accent = AccentPalettes.IsValidKey(AccentPreset) ? AccentPreset : "system";
        string customHex = AccentPalettes.NormalizeHex(CustomAccentHex);
        string font = FontFamily is "Georgia" or "Segoe UI" or "Sitka Text" or "Palatino Linotype" or "Cambria" or "Book Antiqua" or "Cascadia Mono"
            ? FontFamily
            : "Georgia";
        string align = TextAlignment == "justify" ? "justify" : "left";
        double colW = Math.Clamp(ColumnWidth, 560.0, 980.0);
        double pSpace = Math.Clamp(ParagraphSpacing, 8.0, 28.0);
        string pdfFilter = PdfNightFilter is "warm" or "dim" ? PdfNightFilter : "none";

        return new ReadingSettingsState(
            Language: lang,
            AppTheme: appTheme,
            ReaderTranslucent: ReaderTranslucent,
            FontSize: fs,
            LineHeight: lh,
            MangaRtl: MangaRtl,
            MangaViewMode: mangaMode,
            PdfViewMode: pdfMode,
            PaperTheme: paper,
            BackdropMaterial: mat,
            AccentPreset: accent,
            CustomAccentHex: customHex,
            FontFamily: font,
            TextAlignment: align,
            ColumnWidth: colW,
            ParagraphSpacing: pSpace,
            AmbientCoverGlow: AmbientCoverGlow,
            PdfNightFilter: pdfFilter);
    }

    public ReadingSettingsState Effective(bool isSupporter)
    {
        var n = Normalize();
        if (isSupporter) return n;

        // Free users keep ALL core reading controls (size, line height, Light/Dark, Georgia/Segoe UI, Manga/PDF modes)
        return n with
        {
            PaperTheme = "auto",
            BackdropMaterial = "mica",
            AccentPreset = "system",
            FontFamily = IsFreeFont(n.FontFamily) ? n.FontFamily : "Georgia",
            TextAlignment = "left",
            ColumnWidth = 740.0,
            ParagraphSpacing = 14.0,
            AmbientCoverGlow = false,
            PdfNightFilter = "none"
        };
    }
}

public static class AccentPalettes
{
    public sealed record Preset(string Key, byte R, byte G, byte B);

    public static readonly Preset[] Presets =
    {
        new("amber",      217, 119,  54),
        new("terracotta", 198,  79,  69),
        new("emerald",     42, 157, 118),
        new("cobalt",      58, 124, 214),
        new("plum",       138,  86, 198),
        new("rose",       212,  74, 126),
    };

    public static bool IsValidKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        if (key is "system" or "custom") return true;
        return Presets.Any(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    public static string NormalizeHex(string? hex)
    {
        if (TryParseHex(hex, out byte r, out byte g, out byte b))
            return $"#{r:X2}{g:X2}{b:X2}";
        return "#D97736";
    }

    public static bool TryParseHex(string? hex, out byte r, out byte g, out byte b)
    {
        r = 217; g = 119; b = 54;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var clean = hex.Trim().TrimStart('#');
        if (clean.Length == 8) clean = clean[2..];
        if (clean.Length != 6) return false;
        return byte.TryParse(clean[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
            && byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
            && byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }

    public static (byte R, byte G, byte B)? ResolveAccentRgb(ReadingSettingsState state)
    {
        if (string.Equals(state.AccentPreset, "system", StringComparison.OrdinalIgnoreCase))
            return null;
        if (string.Equals(state.AccentPreset, "custom", StringComparison.OrdinalIgnoreCase))
            return TryParseHex(state.CustomAccentHex, out byte r, out byte g, out byte b) ? (r, g, b) : ((byte)217, (byte)119, (byte)54);
        var found = Presets.FirstOrDefault(p => string.Equals(p.Key, state.AccentPreset, StringComparison.OrdinalIgnoreCase));
        return found is not null ? (found.R, found.G, found.B) : null;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ReadingSettingsState))]
internal partial class SettingsJsonContext : JsonSerializerContext { }

public static class SettingsStore
{
    private static string GetPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Tomos");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "settings.json");
    }

    public static ReadingSettingsState Load()
    {
        try
        {
            var path = GetPath();
            if (File.Exists(path))
            {
                var raw = File.ReadAllBytes(path);
                var parsed = JsonSerializer.Deserialize(raw, SettingsJsonContext.Default.ReadingSettingsState);
                if (parsed is not null) return parsed.Normalize();
            }
        }
        catch { }
        return ReadingSettingsState.Default;
    }

    public static void Save(ReadingSettingsState state)
    {
        try
        {
            var path = GetPath();
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(state.Normalize(), SettingsJsonContext.Default.ReadingSettingsState));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }
}
