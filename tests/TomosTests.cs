using Xunit;

namespace Tomos.Tests;

public sealed class TomosCoreLogicTests
{
    [Fact]
    public void Localization_All20StoreLanguages_CompleteAndNormalized()
    {
        var tables = L10n.AllTables;
        Assert.Equal(20, tables.Count);
        var enKeys = tables["en"].Keys.ToHashSet();
        Assert.True(enKeys.Count >= 70);

        foreach (var (lang, map) in tables)
        {
            foreach (var key in enKeys)
            {
                Assert.True(map.ContainsKey(key), $"Missing key '{key}' in language '{lang}'");
                Assert.False(string.IsNullOrWhiteSpace(map[key]), $"Blank value for '{key}' in language '{lang}'");
            }
        }

        L10n.SetLanguage("ar");
        Assert.True(L10n.IsRtl());
        L10n.SetLanguage("es-CO");
        Assert.Equal("es", L10n.CurrentLanguage);
        Assert.False(L10n.IsRtl());
        L10n.SetLanguage("zh-TW");
        Assert.Equal("zh-Hant", L10n.CurrentLanguage);
    }

    [Fact]
    public void ReadingSettings_NormalizeAndSupporterGating_WorksCleanly()
    {
        var raw = new ReadingSettingsState(
            Language: "es",
            AppTheme: "dark",
            FontSize: 48.0,
            LineHeight: 0.5,
            MangaRtl: false,
            MangaViewMode: "webtoon",
            PdfViewMode: "spread",
            PaperTheme: "sepia",
            BackdropMaterial: "acrylic",
            AccentPreset: "custom",
            CustomAccentHex: "3a7cd6",
            FontFamily: "Palatino Linotype",
            TextAlignment: "justify",
            ColumnWidth: 1500.0,
            ParagraphSpacing: 4.0,
            AmbientCoverGlow: true,
            PdfNightFilter: "warm"
        ).Normalize();

        Assert.Equal(32.0, raw.FontSize);
        Assert.Equal(1.3, raw.LineHeight);
        Assert.Equal("#3A7CD6", raw.CustomAccentHex);
        Assert.Equal(980.0, raw.ColumnWidth);
        Assert.Equal(8.0, raw.ParagraphSpacing);

        var free = raw.Effective(isSupporter: false);
        Assert.Equal("auto", free.PaperTheme);
        Assert.Equal("mica", free.BackdropMaterial);
        Assert.Equal("system", free.AccentPreset);
        Assert.Equal("Georgia", free.FontFamily);
        Assert.Equal("left", free.TextAlignment);
        Assert.Equal("none", free.PdfNightFilter);
        // Core free settings remain untouched!
        Assert.Equal(32.0, free.FontSize);
        Assert.Equal("webtoon", free.MangaViewMode);
        Assert.Equal("spread", free.PdfViewMode);

        var supporter = raw.Effective(isSupporter: true);
        Assert.Equal("sepia", supporter.PaperTheme);
        Assert.Equal("acrylic", supporter.BackdropMaterial);
        Assert.Equal("Palatino Linotype", supporter.FontFamily);
        Assert.Equal("justify", supporter.TextAlignment);
        Assert.Equal("warm", supporter.PdfNightFilter);
    }

    [Fact]
    public void AccentPalettes_ResolveCustomAndPresetRgb()
    {
        var custom = new ReadingSettingsState(AccentPreset: "custom", CustomAccentHex: "#D97736");
        Assert.Equal(((byte)217, (byte)119, (byte)54), AccentPalettes.ResolveAccentRgb(custom));

        var preset = new ReadingSettingsState(AccentPreset: "emerald");
        Assert.Equal(((byte)42, (byte)157, (byte)118), AccentPalettes.ResolveAccentRgb(preset));

        var sys = new ReadingSettingsState(AccentPreset: "system");
        Assert.Null(AccentPalettes.ResolveAccentRgb(sys));
    }
}
