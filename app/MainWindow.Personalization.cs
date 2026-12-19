using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace Tomos;

public sealed partial class MainWindow
{
    private readonly SupporterStore _supporterStore = new();
    private ReadingSettingsState _settingsRaw = ReadingSettingsState.Default;
    private ReadingSettingsState _settings = ReadingSettingsState.Default;
    private ResourceDictionary? _customAccentDict;
    private Brush? _activeAccentBrush;
    private Color _cachedAccentColor = Color.FromArgb(255, 234, 88, 12);
    private string? _appliedBackdropMaterial;
    private string? _appliedSurfaceKey;
    private string? _appliedAccentKey;
    private string? _lastBookshelfThemeKey;
    private bool _isUpdatingTheme;
    private bool _isWindowClosed;
    private bool _initialBackdropApplied;
    private bool _settingsRenderScheduled;
    private bool _supporterPreviewActive;
    private bool _supporterModalOpen;

    private static readonly SolidColorBrush BrushTransparent = new(Colors.Transparent);
    private static readonly SolidColorBrush BrushOledSolid = new(Color.FromArgb(255, 0, 0, 0));
    private static readonly SolidColorBrush BrushOledTranslucent = new(Color.FromArgb(204, 0, 0, 0));
    private static readonly SolidColorBrush BrushPdfWarmTint = new(Color.FromArgb(52, 232, 198, 134));
    private static readonly SolidColorBrush BrushPdfDimTint = new(Color.FromArgb(95, 12, 14, 22));

    private SolidColorBrush? _cachedAccentTextLight;
    private SolidColorBrush? _cachedAccentTextDark;
    private Color _cachedAccentTextSourceColor;

    private string? _cachedPaperBrushKey;
    private SolidColorBrush? _cachedPaperFg;
    private SolidColorBrush? _cachedPaperSec;
    private SolidColorBrush? _cachedPaperQuoteBg;
    private SolidColorBrush? _cachedPaperHr;
    private SolidColorBrush? _cachedPaperSolidBg;
    private SolidColorBrush? _cachedPaperWashBg;
    private SolidColorBrush? _cachedPaperBarBg;
    private SolidColorBrush? _cachedPaperDrawerBg;
    private string? _cachedReaderFontName;
    private FontFamily? _cachedReaderFontFamily;

    private sealed record UiThemePalette(
        bool IsDark,
        bool IsOled,
        SolidColorBrush TextPrimary,
        SolidColorBrush TextSecondary,
        SolidColorBrush TextTertiary,
        SolidColorBrush WorkspaceBgTranslucent,
        SolidColorBrush WorkspaceBgSolid,
        SolidColorBrush CardBg,
        SolidColorBrush CardBorder,
        SolidColorBrush Divider,
        SolidColorBrush SubtleBg,
        SolidColorBrush SubtleHover,
        SolidColorBrush SegmentActiveBg,
        SolidColorBrush SegmentActiveBorder,
        SolidColorBrush SelectionRing,
        SolidColorBrush UnselectedSwatchRing,
        SolidColorBrush DrawerBg,
        SolidColorBrush SuccessText,
        SolidColorBrush WarningText,
        SolidColorBrush SolidWindowBg);

    private UiThemePalette? _lightUiPalette;
    private UiThemePalette? _darkUiPalette;
    private UiThemePalette? _oledUiPalette;

    private UiThemePalette GetLightUiPalette() => _lightUiPalette ??= new UiThemePalette(
        IsDark: false,
        IsOled: false,
        TextPrimary: new SolidColorBrush(Color.FromArgb(228, 0, 0, 0)),
        TextSecondary: new SolidColorBrush(Color.FromArgb(158, 0, 0, 0)),
        TextTertiary: new SolidColorBrush(Color.FromArgb(114, 0, 0, 0)),
        WorkspaceBgTranslucent: new SolidColorBrush(Color.FromArgb(204, 255, 255, 255)),
        WorkspaceBgSolid: new SolidColorBrush(Color.FromArgb(248, 255, 255, 255)),
        CardBg: new SolidColorBrush(Color.FromArgb(236, 255, 255, 255)),
        CardBorder: new SolidColorBrush(Color.FromArgb(20, 0, 0, 0)),
        Divider: new SolidColorBrush(Color.FromArgb(20, 0, 0, 0)),
        SubtleBg: new SolidColorBrush(Color.FromArgb(12, 0, 0, 0)),
        SubtleHover: new SolidColorBrush(Color.FromArgb(20, 0, 0, 0)),
        SegmentActiveBg: new SolidColorBrush(Color.FromArgb(246, 255, 255, 255)),
        SegmentActiveBorder: new SolidColorBrush(Color.FromArgb(24, 0, 0, 0)),
        SelectionRing: new SolidColorBrush(Color.FromArgb(255, 24, 24, 27)),
        UnselectedSwatchRing: new SolidColorBrush(Color.FromArgb(44, 0, 0, 0)),
        DrawerBg: new SolidColorBrush(Color.FromArgb(238, 255, 255, 255)),
        SuccessText: new SolidColorBrush(Color.FromArgb(255, 5, 150, 105)),
        WarningText: new SolidColorBrush(Color.FromArgb(255, 180, 83, 9)),
        SolidWindowBg: new SolidColorBrush(Color.FromArgb(255, 245, 244, 242)));

    private UiThemePalette GetDarkUiPalette() => _darkUiPalette ??= new UiThemePalette(
        IsDark: true,
        IsOled: false,
        TextPrimary: new SolidColorBrush(Color.FromArgb(244, 255, 255, 255)),
        TextSecondary: new SolidColorBrush(Color.FromArgb(184, 255, 255, 255)),
        TextTertiary: new SolidColorBrush(Color.FromArgb(128, 255, 255, 255)),
        WorkspaceBgTranslucent: new SolidColorBrush(Color.FromArgb(118, 34, 34, 38)),
        WorkspaceBgSolid: new SolidColorBrush(Color.FromArgb(255, 30, 30, 34)),
        CardBg: new SolidColorBrush(Color.FromArgb(16, 255, 255, 255)),
        CardBorder: new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
        Divider: new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
        SubtleBg: new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)),
        SubtleHover: new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)),
        SegmentActiveBg: new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
        SegmentActiveBorder: new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)),
        SelectionRing: new SolidColorBrush(Colors.White),
        UnselectedSwatchRing: new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)),
        DrawerBg: new SolidColorBrush(Color.FromArgb(232, 32, 32, 36)),
        SuccessText: new SolidColorBrush(Color.FromArgb(255, 52, 211, 153)),
        WarningText: new SolidColorBrush(Color.FromArgb(255, 245, 158, 11)),
        SolidWindowBg: new SolidColorBrush(Color.FromArgb(255, 22, 22, 26)));

    private UiThemePalette GetOledUiPalette() => _oledUiPalette ??= new UiThemePalette(
        IsDark: true,
        IsOled: true,
        TextPrimary: new SolidColorBrush(Color.FromArgb(246, 245, 245, 248)),
        TextSecondary: new SolidColorBrush(Color.FromArgb(255, 178, 178, 190)),
        TextTertiary: new SolidColorBrush(Color.FromArgb(255, 128, 128, 142)),
        WorkspaceBgTranslucent: new SolidColorBrush(Color.FromArgb(212, 8, 8, 10)),
        WorkspaceBgSolid: new SolidColorBrush(Color.FromArgb(255, 8, 8, 10)),
        CardBg: new SolidColorBrush(Color.FromArgb(255, 16, 16, 20)),
        CardBorder: new SolidColorBrush(Color.FromArgb(32, 255, 255, 255)),
        Divider: new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
        SubtleBg: new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
        SubtleHover: new SolidColorBrush(Color.FromArgb(32, 255, 255, 255)),
        SegmentActiveBg: new SolidColorBrush(Color.FromArgb(255, 28, 28, 34)),
        SegmentActiveBorder: new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)),
        SelectionRing: new SolidColorBrush(Colors.White),
        UnselectedSwatchRing: new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)),
        DrawerBg: new SolidColorBrush(Color.FromArgb(242, 8, 8, 11)),
        SuccessText: new SolidColorBrush(Color.FromArgb(255, 52, 211, 153)),
        WarningText: new SolidColorBrush(Color.FromArgb(255, 245, 158, 11)),
        SolidWindowBg: new SolidColorBrush(Color.FromArgb(255, 0, 0, 0)));

    private static readonly UISettings? SharedUiSettings = CreateSharedUiSettings();

    private static UISettings? CreateSharedUiSettings()
    {
        try { return new UISettings(); }
        catch { return null; }
    }

    private static bool IsOsDarkTheme()
    {
        try
        {
            var settings = SharedUiSettings;
            if (settings is not null)
            {
                var bg = settings.GetColorValue(UIColorType.Background);
                return (0.2126 * bg.R + 0.7152 * bg.G + 0.0722 * bg.B) < 128.0;
            }
        }
        catch { }
        return Application.Current.RequestedTheme == ApplicationTheme.Dark;
    }

    private bool IsAppDarkTheme
    {
        get
        {
            if (_settings.PaperTheme == "oled") return true;
            return _settings.AppTheme switch
            {
                "dark" => true,
                "light" => false,
                _ => IsOsDarkTheme()
            };
        }
    }

    private bool IsBaseThemeDark => _settings.AppTheme switch
    {
        "dark" => true,
        "light" => false,
        _ => IsOsDarkTheme()
    };

    private ElementTheme EffectiveElementTheme => IsAppDarkTheme ? ElementTheme.Dark : ElementTheme.Light;

    private UiThemePalette GetUiPalette()
    {
        if (_settings.PaperTheme == "oled") return GetOledUiPalette();
        return IsAppDarkTheme ? GetDarkUiPalette() : GetLightUiPalette();
    }

    private bool IsReaderDarkTheme => ResolvePaperPalette().Theme == ElementTheme.Dark;

    private UiThemePalette GetReaderUiPalette()
    {
        if (_settings.PaperTheme == "oled") return GetOledUiPalette();
        return IsReaderDarkTheme ? GetDarkUiPalette() : GetLightUiPalette();
    }

    private Brush GetAccentBrush() => _activeAccentBrush ?? (_activeAccentBrush = new SolidColorBrush(_cachedAccentColor));

    private SolidColorBrush GetAccentTextBrush(bool isDark)
    {
        var c = _cachedAccentColor;
        if (_cachedAccentTextLight is null || _cachedAccentTextDark is null || _cachedAccentTextSourceColor != c)
        {
            _cachedAccentTextSourceColor = c;
            double luma = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
            _cachedAccentTextLight = luma > 0.56
                ? new SolidColorBrush(Color.FromArgb(255,
                    (byte)Math.Round(c.R * 0.72),
                    (byte)Math.Round(c.G * 0.72),
                    (byte)Math.Round(c.B * 0.72)))
                : new SolidColorBrush(c);
            _cachedAccentTextDark = luma < 0.28
                ? new SolidColorBrush(Color.FromArgb(255,
                    (byte)Math.Min(255, c.R + 68),
                    (byte)Math.Min(255, c.G + 68),
                    (byte)Math.Min(255, c.B + 68)))
                : new SolidColorBrush(c);
        }
        return isDark ? _cachedAccentTextDark : _cachedAccentTextLight;
    }

    private FontFamily GetCachedReaderFontFamily()
    {
        if (_cachedReaderFontFamily is not null && _cachedReaderFontName == _settings.FontFamily)
            return _cachedReaderFontFamily;
        _cachedReaderFontName = _settings.FontFamily;
        _cachedReaderFontFamily = string.Equals(_settings.FontFamily, "Georgia", StringComparison.OrdinalIgnoreCase)
            ? GeorgiaFontFamily
            : new FontFamily(_settings.FontFamily);
        return _cachedReaderFontFamily;
    }

    private void EnsurePaperBrushes(PaperPalette p, bool isAcrylic)
    {
        string key = $"{_settings.PaperTheme}|{p.Theme}|{isAcrylic}";
        if (_cachedPaperBrushKey == key && _cachedPaperFg is not null) return;
        _cachedPaperBrushKey = key;

        _cachedPaperFg = new SolidColorBrush(p.Foreground);
        _cachedPaperSec = new SolidColorBrush(p.Secondary);
        _cachedPaperQuoteBg = new SolidColorBrush(p.QuoteBg);
        _cachedPaperHr = new SolidColorBrush(Color.FromArgb(64, p.Secondary.R, p.Secondary.G, p.Secondary.B));
        _cachedPaperSolidBg = new SolidColorBrush(p.Background);

        byte washAlpha = _settings.PaperTheme switch
        {
            "oled" => isAcrylic ? (byte)204 : (byte)222,
            "nordic" => isAcrylic ? (byte)206 : (byte)224,
            _ => isAcrylic ? (byte)192 : (byte)214
        };
        _cachedPaperWashBg = new SolidColorBrush(Color.FromArgb(washAlpha, p.Background.R, p.Background.G, p.Background.B));
        _cachedPaperBarBg = new SolidColorBrush(Color.FromArgb((byte)Math.Min(255, washAlpha + 14), p.Background.R, p.Background.G, p.Background.B));
        _cachedPaperDrawerBg = new SolidColorBrush(Color.FromArgb(244, p.QuoteBg.R, p.QuoteBg.G, p.QuoteBg.B));
    }

    private void SyncTitleBarColors(AppWindow appWin, bool isDark)
    {
        try
        {
            if (!AppWindowTitleBar.IsCustomizationSupported()) return;
            var tb = appWin.TitleBar;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;

            if (isDark)
            {
                tb.ButtonForegroundColor = Color.FromArgb(255, 240, 240, 244);
                tb.ButtonHoverForegroundColor = Colors.White;
                tb.ButtonHoverBackgroundColor = Color.FromArgb(24, 255, 255, 255);
                tb.ButtonPressedForegroundColor = Color.FromArgb(220, 255, 255, 255);
                tb.ButtonPressedBackgroundColor = Color.FromArgb(16, 255, 255, 255);
                tb.ButtonInactiveForegroundColor = Color.FromArgb(130, 240, 240, 244);
            }
            else
            {
                tb.ButtonForegroundColor = Color.FromArgb(228, 0, 0, 0);
                tb.ButtonHoverForegroundColor = Color.FromArgb(255, 0, 0, 0);
                tb.ButtonHoverBackgroundColor = Color.FromArgb(14, 0, 0, 0);
                tb.ButtonPressedForegroundColor = Color.FromArgb(200, 0, 0, 0);
                tb.ButtonPressedBackgroundColor = Color.FromArgb(24, 0, 0, 0);
                tb.ButtonInactiveForegroundColor = Color.FromArgb(110, 0, 0, 0);
            }
        }
        catch { }
    }

    private void ScheduleRenderSettingsPage()
    {
        if (_isWindowClosed || _settingsRenderScheduled) return;
        _settingsRenderScheduled = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            _settingsRenderScheduled = false;
            if (_isWindowClosed || _activeSection != "settings") return;
            RenderSettingsPage();
        });
    }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool EnableWindow(IntPtr hWnd, bool bEnable);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    private const int GWLP_HWNDPARENT = -8;

    private sealed record PaperPalette(Color Background, Color Foreground, Color Secondary, Color QuoteBg, ElementTheme Theme);

    private SizeInt32 DipToPx(int dipW, int dipH)
    {
        uint dpi = 96;
        try { dpi = GetDpiForWindow(_hwnd); } catch { }
        double scale = Math.Max(1.0, dpi / 96.0);
        return new SizeInt32((int)Math.Round(dipW * scale), (int)Math.Round(dipH * scale));
    }

    private PaperPalette ResolvePaperPalette()
    {
        bool systemDark = IsBaseThemeDark;

        return _settings.PaperTheme switch
        {
            "warm_paper" => new PaperPalette(
                Color.FromArgb(255, 247, 241, 227),
                Color.FromArgb(255, 42, 36, 30),
                Color.FromArgb(255, 110, 96, 82),
                Color.FromArgb(255, 236, 228, 210),
                ElementTheme.Light),
            "sepia" => new PaperPalette(
                Color.FromArgb(255, 239, 228, 206),
                Color.FromArgb(255, 59, 46, 30),
                Color.FromArgb(255, 122, 100, 74),
                Color.FromArgb(255, 227, 212, 184),
                ElementTheme.Light),
            "sage" => new PaperPalette(
                Color.FromArgb(255, 233, 240, 234),
                Color.FromArgb(255, 30, 43, 34),
                Color.FromArgb(255, 84, 108, 90),
                Color.FromArgb(255, 219, 231, 221),
                ElementTheme.Light),
            "nordic" => new PaperPalette(
                Color.FromArgb(255, 29, 36, 48),
                Color.FromArgb(255, 224, 231, 242),
                Color.FromArgb(255, 148, 163, 184),
                Color.FromArgb(255, 38, 48, 64),
                ElementTheme.Dark),
            "oled" => new PaperPalette(
                Color.FromArgb(255, 0, 0, 0),
                Color.FromArgb(255, 234, 234, 238),
                Color.FromArgb(255, 154, 154, 166),
                Color.FromArgb(255, 16, 16, 20),
                ElementTheme.Dark),
            _ => systemDark
                ? new PaperPalette(
                    Color.FromArgb(255, 24, 24, 28),
                    Color.FromArgb(255, 240, 240, 244),
                    Color.FromArgb(255, 164, 164, 176),
                    Color.FromArgb(255, 36, 36, 44),
                    ElementTheme.Dark)
                : new PaperPalette(
                    Color.FromArgb(255, 252, 252, 253),
                    Color.FromArgb(255, 26, 26, 30),
                    Color.FromArgb(255, 102, 102, 114),
                    Color.FromArgb(255, 240, 241, 245),
                    ElementTheme.Light)
        };
    }

    private void InitPersonalization()
    {
        _settingsRaw = App.ConsumePrefetchedSettings();
        _settings = _settingsRaw.Effective(_supporterStore.IsSupporter);
        L10n.SetLanguage(_settings.Language);

        _supporterStore.EntitlementChanged += isSupporter =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isWindowClosed) return;
                _settings = _settingsRaw.Effective(isSupporter);
                ApplyAllVisualSettings();
                if (_activeSection == "settings") ScheduleRenderSettingsPage();
            });
        };

        ApplyAllVisualSettings();

        RootGrid.ActualThemeChanged += (_, _) =>
        {
            if (_isUpdatingTheme || _isWindowClosed) return;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
            {
                if (_isUpdatingTheme || _isWindowClosed) return;
                _appliedSurfaceKey = null;
                ApplyBackdropAndTheme();
                ApplyReaderPaperTheme();
                UpdateNavAndFilterVisuals();
                if (_isReaderOpen)
                {
                    if (_activeBook?.Format == "epub" && _activeChapter is not null)
                    {
                        CaptureCurrentScrollMetrics();
                        RenderEpubChapterBlocks(_activeChapter, restoreScrollRatio: _currentScrollRatio);
                    }
                    if (_activeDrawerMode != "none")
                        PopulateReaderDrawer(_activeDrawerMode);
                }
                else
                {
                    RenderCollectionsNav();
                    RenderBookshelf();
                }
                if (_activeSection == "settings") ScheduleRenderSettingsPage();
            });
        };

        // Defer StoreContext COM activation until after first frame paints, before post-startup trim
        _ = Task.Run(async () =>
        {
            await Task.Delay(1200);
            if (_isWindowClosed) return;
            await _supporterStore.RefreshEntitlementAsync(_hwnd);
        });
    }

    private void SaveSettingsAndApply(ReadingSettingsState next)
    {
        _settingsRaw = next.Normalize();
        SettingsStore.Save(_settingsRaw);
        _settings = _settingsRaw.Effective(_supporterStore.IsSupporter);
        ApplyAllVisualSettings();
    }

    private async Task ApplyOrPreviewSupporterSettingAsync(ReadingSettingsState candidate, bool refreshSettingsAfter = false)
    {
        var normalized = candidate.Normalize();
        if (_supporterStore.IsSupporter)
        {
            SaveSettingsAndApply(normalized);
            if (refreshSettingsAfter && _activeSection == "settings") ScheduleRenderSettingsPage();
            return;
        }

        if (_supporterPreviewActive || _supporterModalOpen) return;
        _supporterPreviewActive = true;
        var previous = _settings;
        try
        {
            _settings = normalized;
            _appliedSurfaceKey = null;
            ApplyAllVisualSettings();
            await Task.Delay(240);

            bool unlocked = await ShowSupporterDialogAsync();
            if (unlocked && _supporterStore.IsSupporter)
            {
                SaveSettingsAndApply(normalized);
            }
            else
            {
                _settings = previous;
                _appliedSurfaceKey = null;
                ApplyAllVisualSettings();
            }
        }
        finally
        {
            _supporterPreviewActive = false;
        }

        if (_activeSection == "settings") ScheduleRenderSettingsPage();
    }

    private void ApplyAllVisualSettings()
    {
        if (_isWindowClosed) return;
        ApplyAccentColor();
        ApplyBackdropAndTheme();
        ApplyReaderPaperTheme();
        UpdateNavAndFilterVisuals();

        if (_isReaderOpen)
        {
            if (_activeBook?.Format == "epub" && _activeChapter is not null)
            {
                CaptureCurrentScrollMetrics();
                RenderEpubChapterBlocks(_activeChapter, restoreScrollRatio: _currentScrollRatio);
            }
            if (_activeDrawerMode != "none")
                PopulateReaderDrawer(_activeDrawerMode);
        }
        else if (_libraryLoaded)
        {
            string shelfKey = $"{_settings.PaperTheme == "oled"}|{IsAppDarkTheme}|{_cachedAccentColor}";
            if (_lastBookshelfThemeKey != shelfKey)
            {
                _lastBookshelfThemeKey = shelfKey;
                RenderCollectionsNav();
                RenderBookshelf();
            }
        }
    }

    private void ApplyContinueHeroTheme(UiThemePalette ui, bool isDark)
    {
        if (ContinueHeroCard is null) return;
        ContinueHeroCard.Background = ui.CardBg;
        ContinueHeroCard.BorderBrush = ui.CardBorder;
        ContinueCoverBorder.Background = ui.SubtleBg;
        ContinueCoverBorder.BorderBrush = ui.CardBorder;
        ContinueSectionLabel.Foreground = GetAccentTextBrush(isDark);
        ContinueTitleText.Foreground = ui.TextPrimary;
        ContinueAuthorText.Foreground = ui.TextSecondary;
        ContinueMetaText.Foreground = ui.TextSecondary;
    }

    private void ApplyEmptyStateTheme(UiThemePalette ui)
    {
        if (EmptyLibraryState is null) return;
        EmptyLibraryState.Background = ui.CardBg;
        EmptyLibraryState.BorderBrush = ui.CardBorder;
        EmptyLibraryTitle.Foreground = ui.TextPrimary;
        EmptyLibraryDesc.Foreground = ui.TextSecondary;
    }

    private void ApplyThemeSurfaceBrushes(UiThemePalette ui, bool isDark)
    {
        TitleBarAppNameText.Foreground = ui.TextPrimary;
        SideLibraryHeader.Foreground = ui.TextTertiary;
        NavCollectionsHeader.Foreground = ui.TextTertiary;
        NavLibraryCount.Foreground = ui.TextTertiary;
        NavReadingCount.Foreground = ui.TextTertiary;
        NavFinishedCount.Foreground = ui.TextTertiary;
        NavFavoritesCount.Foreground = ui.TextTertiary;
        NewCollectionButton.Foreground = ui.TextSecondary;
        SidebarFooterDivider.Background = ui.Divider;

        MainWorkspaceBorder.BorderBrush = ui.CardBorder;
        LibraryToolbarGrid.BorderBrush = ui.Divider;

        ApplyContinueHeroTheme(ui, isDark);

        SectionTitleText.Foreground = ui.TextPrimary;
        SectionCountText.Foreground = ui.TextSecondary;

        FormatSwitcherBorder.Background = ui.SubtleBg;
        FormatSwitcherBorder.BorderBrush = ui.CardBorder;
        ViewSwitcherBorder.Background = ui.SubtleBg;
        ViewSwitcherBorder.BorderBrush = ui.CardBorder;

        ApplyEmptyStateTheme(ui);
    }

    private void ApplyBackdropAndTheme()
    {
        if (_isWindowClosed) return;

        bool isOled = _settings.PaperTheme == "oled";
        bool isDark = IsAppDarkTheme;
        var reqTheme = isOled
            ? ElementTheme.Dark
            : _settings.AppTheme switch
            {
                "light" => ElementTheme.Light,
                "dark" => ElementTheme.Dark,
                _ => ElementTheme.Default
            };

        string mat = _settings.BackdropMaterial;

        _isUpdatingTheme = true;
        try
        {
            if (RootGrid.RequestedTheme != reqTheme)
                RootGrid.RequestedTheme = reqTheme;

            var ui = GetUiPalette();
            string surfaceKey = $"{isOled}|{isDark}|{mat}";
            if (_appliedSurfaceKey != surfaceKey)
            {
                _appliedSurfaceKey = surfaceKey;

                if (isOled)
                {
                    RootGrid.Background = mat == "solid" ? BrushOledSolid : BrushOledTranslucent;
                    MainWorkspaceBorder.Background = mat == "solid" ? ui.WorkspaceBgSolid : ui.WorkspaceBgTranslucent;
                }
                else if (mat == "solid")
                {
                    RootGrid.Background = ui.SolidWindowBg;
                    MainWorkspaceBorder.Background = ui.WorkspaceBgSolid;
                }
                else
                {
                    RootGrid.Background = BrushTransparent;
                    MainWorkspaceBorder.Background = ui.WorkspaceBgTranslucent;
                }
            }

            ApplyThemeSurfaceBrushes(ui, isDark);
            SyncTitleBarColors(AppWindow, _isReaderOpen ? IsReaderDarkTheme : isDark);
        }
        finally
        {
            _isUpdatingTheme = false;
        }

        // Apply initial SystemBackdrop once before first activation; defer all subsequent material swaps
        // so SystemBackdrop is never reassigned synchronously inside a theme walk or Click handler.
        if (!_initialBackdropApplied)
        {
            _initialBackdropApplied = true;
            ApplySystemBackdropCore(mat);
        }
        else if (_appliedBackdropMaterial != mat)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_isWindowClosed) return;
                string latestMat = _settings.BackdropMaterial;
                if (_appliedBackdropMaterial == latestMat) return;
                ApplySystemBackdropCore(latestMat);
            });
        }
    }

    private void ApplySystemBackdropCore(string mat)
    {
        if (_isWindowClosed) return;
        _appliedBackdropMaterial = mat;
        try
        {
            SystemBackdrop = mat switch
            {
                "mica_alt" when MicaController.IsSupported() => new MicaBackdrop { Kind = MicaKind.BaseAlt },
                "acrylic" when DesktopAcrylicController.IsSupported() => new DesktopAcrylicBackdrop(),
                "solid" => null,
                _ => MicaController.IsSupported()
                    ? new MicaBackdrop { Kind = MicaKind.Base }
                    : (DesktopAcrylicController.IsSupported() ? new DesktopAcrylicBackdrop() : null)
            };
        }
        catch (Exception ex)
        {
            App.LogDiagnostic($"ApplySystemBackdropCore error: {ex.Message}");
        }
    }

    private void ApplyAccentColor()
    {
        string accentKey = $"{_settings.AccentPreset}|{_settings.CustomAccentHex}";
        if (_appliedAccentKey == accentKey) return;
        _appliedAccentKey = accentKey;

        if (_customAccentDict is not null)
        {
            RootGrid.Resources.MergedDictionaries.Remove(_customAccentDict);
            _customAccentDict = null;
        }

        var rgb = AccentPalettes.ResolveAccentRgb(_settings);
        if (!rgb.HasValue)
        {
            _activeAccentBrush = null;
            if (Application.Current.Resources.TryGetValue("SystemAccentColor", out var sysObj) && sysObj is Color sysC)
                _cachedAccentColor = sysC;
            else
                _cachedAccentColor = Color.FromArgb(255, 56, 189, 248);
            return;
        }

        var (r, g, b) = rgb.Value;
        var baseColor = Color.FromArgb(255, r, g, b);
        _cachedAccentColor = baseColor;
        var hoverColor = Color.FromArgb(255,
            (byte)Math.Min(255, r + 18),
            (byte)Math.Min(255, g + 18),
            (byte)Math.Min(255, b + 18));
        var pressedColor = Color.FromArgb(255,
            (byte)Math.Max(0, r - 22),
            (byte)Math.Max(0, g - 22),
            (byte)Math.Max(0, b - 22));
        double luma = (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
        var fgColor = luma > 0.58 ? Color.FromArgb(255, 16, 16, 20) : Colors.White;

        var baseBrush = new SolidColorBrush(baseColor);
        var hoverBrush = new SolidColorBrush(hoverColor);
        var pressedBrush = new SolidColorBrush(pressedColor);
        var fgBrush = new SolidColorBrush(fgColor);
        _activeAccentBrush = baseBrush;

        _customAccentDict = new ResourceDictionary
        {
            ["SystemAccentColor"] = baseColor,
            ["AccentFillColorDefaultBrush"] = baseBrush,
            ["AccentFillColorSecondaryBrush"] = hoverBrush,
            ["AccentFillColorTertiaryBrush"] = pressedBrush,
            ["AccentTextFillColorPrimaryBrush"] = baseBrush,
            ["TextOnAccentFillColorPrimaryBrush"] = fgBrush,
            ["AccentButtonBackground"] = baseBrush,
            ["AccentButtonBackgroundPointerOver"] = hoverBrush,
            ["AccentButtonBackgroundPressed"] = pressedBrush,
            ["AccentButtonForeground"] = fgBrush,
            ["SliderTrackValueFill"] = baseBrush,
            ["SliderThumbBackground"] = baseBrush,
            ["ProgressBarForegroundThemeBrush"] = baseBrush,
            ["ToggleSwitchFillOn"] = baseBrush,
            ["ToggleSwitchFillOnPointerOver"] = hoverBrush,
            ["ToggleSwitchFillOnPressed"] = pressedBrush,
            ["ToggleSwitchKnobFillOn"] = fgBrush,
        };
        RootGrid.Resources.MergedDictionaries.Add(_customAccentDict);
    }

    /// True Transparent Reading Engine:
    /// - When ReaderTranslucent is ON (default) and material != solid:
    ///   lets native Windows 11 Mica / Mica Alt / Acrylic shine directly through the reading canvas,
    ///   with a refined translucent tint wash if an editorial paper theme is selected.
    /// - When ReaderTranslucent is OFF: renders a clean 100% opaque editorial paper sheet.
    private void ApplyReaderPaperTheme()
    {
        if (_isWindowClosed || ReaderOverlay is null) return;

        var p = ResolvePaperPalette();
        bool readerDark = p.Theme == ElementTheme.Dark;
        var readerUi = GetReaderUiPalette();
        bool translucent = _settings.ReaderTranslucent && _settings.BackdropMaterial != "solid";
        bool isAcrylic = _settings.BackdropMaterial == "acrylic";
        EnsurePaperBrushes(p, isAcrylic);

        if (ReaderOverlay.RequestedTheme != p.Theme)
            ReaderOverlay.RequestedTheme = p.Theme;

        if (translucent)
        {
            if (_settings.PaperTheme == "auto")
            {
                // Pure frosted Windows 11 Mica / Acrylic reading canvas
                ReaderOverlay.Background = BrushTransparent;
                ReaderSurfaceGrid.Background = BrushTransparent;
                ReaderTopBar.Background = BrushTransparent;
                ReaderBottomBar.Background = BrushTransparent;
            }
            else
            {
                // Editorial paper / OLED mood with live desktop translucency
                ReaderOverlay.Background = BrushTransparent;
                ReaderSurfaceGrid.Background = _cachedPaperWashBg!;
                ReaderTopBar.Background = _cachedPaperBarBg!;
                ReaderBottomBar.Background = _cachedPaperBarBg!;
            }
        }
        else
        {
            // Clean 100% solid opaque paper sheet
            ReaderOverlay.Background = _cachedPaperSolidBg!;
            ReaderSurfaceGrid.Background = _cachedPaperSolidBg!;
            ReaderTopBar.Background = _cachedPaperSolidBg!;
            ReaderBottomBar.Background = _cachedPaperSolidBg!;
        }

        // Crisp paper-matched Reader chrome (bars, titles, counters, drawer)
        ReaderTopBar.BorderBrush = readerUi.Divider;
        ReaderBottomBar.BorderBrush = readerUi.Divider;
        ReaderBookTitleText.Foreground = _cachedPaperFg!;
        ReaderSubtitleText.Foreground = _cachedPaperSec!;
        ReaderPositionText.Foreground = _cachedPaperSec!;
        ReaderZoomText.Foreground = _cachedPaperFg!;
        ReaderBackBtn.Foreground = _cachedPaperFg!;

        if (ReaderDrawerBorder is not null)
        {
            ReaderDrawerTitleText.Foreground = readerUi.TextPrimary;
            ReaderDrawerBorder.BorderBrush = readerUi.Divider;
            ReaderDrawerBorder.Background = _settings.PaperTheme is "warm_paper" or "sepia" or "sage" or "nordic"
                ? _cachedPaperDrawerBg!
                : readerUi.DrawerBg;
        }

        if (_isReaderOpen)
            SyncTitleBarColors(AppWindow, readerDark);

        if (EpubScrollViewer is not null)
        {
            EpubColumnContainer.MaxWidth = _settings.ColumnWidth;
            EpubBlocksPanel.Spacing = _settings.ParagraphSpacing;
        }

        if (PdfReaderContainer is not null)
        {
            if (_settings.PdfNightFilter == "warm")
            {
                PdfTintOverlay.Background = BrushPdfWarmTint;
                PdfTintOverlay.Visibility = Visibility.Visible;
            }
            else if (_settings.PdfNightFilter == "dim")
            {
                PdfTintOverlay.Background = BrushPdfDimTint;
                PdfTintOverlay.Visibility = Visibility.Visible;
            }
            else
            {
                PdfTintOverlay.Visibility = Visibility.Collapsed;
            }
        }
    }

    // ==================== SATOR-GRADE FLOATING NATIVE SUPPORTER MODAL (REAL-TIME LIVE PREVIEW) ====================

    private async Task<bool> ShowSupporterDialogAsync()
    {
        if (_supporterModalOpen) return _supporterStore.IsSupporter;
        _supporterModalOpen = true;
        bool unlockedInDialog = false;

        try
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var modal = new Window { Title = L10n.Get("supporter_title") };

            IntPtr modalHwnd = WindowNative.GetWindowHandle(modal);
            var modalWindowId = Win32Interop.GetWindowIdFromWindow(modalHwnd);
            var modalAppWin = AppWindow.GetFromWindowId(modalWindowId);

            var presenter = OverlappedPresenter.CreateForDialog();
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            modalAppWin.SetPresenter(presenter);

            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Tomos.ico");
            if (File.Exists(iconPath))
                modalAppWin.SetIcon(iconPath);

            var modalSize = DipToPx(620, 410);
            var pPos = AppWindow.Position;
            var pSz = AppWindow.Size;
            int mx = pPos.X + (pSz.Width - modalSize.Width) / 2;
            int my = pPos.Y + (pSz.Height - modalSize.Height) / 2;

            var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            if (display is not null)
            {
                var wa = display.WorkArea;
                mx = Math.Clamp(mx, wa.X + 16, Math.Max(wa.X + 16, wa.X + wa.Width - modalSize.Width - 16));
                my = Math.Clamp(my, wa.Y + 16, Math.Max(wa.Y + 16, wa.Y + wa.Height - modalSize.Height - 16));
            }
            modalAppWin.MoveAndResize(new RectInt32(mx, my, modalSize.Width, modalSize.Height));

            if (MicaController.IsSupported())
                modal.SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
            else if (DesktopAcrylicController.IsSupported())
                modal.SystemBackdrop = new DesktopAcrylicBackdrop();

            var ui = GetUiPalette();
            bool isDark = ui.IsDark;
            SyncTitleBarColors(modalAppWin, isDark);

            var leftPanel = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            leftPanel.Children.Add(new Image
            {
                Source = GetCachedAssetLogo("ms-appx:///Assets/Store/StoreLogo300x300.png", 42),
                Width = 42,
                Height = 42,
                HorizontalAlignment = HorizontalAlignment.Left
            });
            leftPanel.Children.Add(new TextBlock
            {
                Text = L10n.Get("supporter_title"),
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = ui.TextPrimary,
                TextWrapping = TextWrapping.Wrap
            });
            leftPanel.Children.Add(new TextBlock
            {
                Text = L10n.Get("supporter_subtitle"),
                FontSize = 12.5,
                Foreground = ui.TextSecondary,
                TextWrapping = TextWrapping.Wrap
            });

            var statusText = new TextBlock
            {
                FontSize = 12,
                Foreground = ui.WarningText,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            leftPanel.Children.Add(statusText);

            var buyBtn = new Button
            {
                Content = _supporterStore.IsSupporter
                    ? L10n.Get("supporter_unlocked")
                    : $"{L10n.Get("supporter_unlock")} ({_supporterStore.FormattedPrice})",
                Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(6),
                Height = 34,
                IsEnabled = !_supporterStore.IsSupporter
            };
            var closeBtn = new Button
            {
                Content = L10n.Get("close"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(6),
                Height = 32
            };
            leftPanel.Children.Add(buyBtn);
            leftPanel.Children.Add(closeBtn);

            var perksPanel = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            var perks = new (string Glyph, string Title, string Desc)[]
            {
                ("\uE790", L10n.Get("paper_theme"), "Warm Paper, Sepia, Sage, Nordic Slate & OLED Pure Black"),
                ("\uE8D2", L10n.Get("font_family"), "Sitka Text, Palatino, Cambria, Book Antiqua & Cascadia Mono"),
                ("\uE7F4", L10n.Get("backdrop_material"), "Mica Alt, Desktop Acrylic & Solid studio finishes"),
                ("\uEF3C", L10n.Get("accent_color"), "Curated editorial accents + full RGB/Hex ColorPicker"),
                ("\uE8A5", L10n.Get("pdf_filter"), "Justified layout, column spacing & PDF Warm / Night tints"),
            };

            var perkAccentBrush = GetAccentTextBrush(isDark);
            foreach (var (glyph, title, desc) in perks)
            {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var iconBadge = new Border
                {
                    Width = 30, Height = 30,
                    CornerRadius = new CornerRadius(7),
                    Background = new SolidColorBrush(Color.FromArgb(isDark ? (byte)32 : (byte)24, _cachedAccentColor.R, _cachedAccentColor.G, _cachedAccentColor.B)),
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = new FontIcon
                    {
                        Glyph = glyph,
                        FontSize = 13,
                        Foreground = perkAccentBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                Grid.SetColumn(iconBadge, 0);
                row.Children.Add(iconBadge);

                var txt = new StackPanel { Spacing = 1 };
                txt.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = ui.TextPrimary });
                txt.Children.Add(new TextBlock { Text = desc, FontSize = 11.5, Foreground = ui.TextSecondary, TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(txt, 1);
                row.Children.Add(txt);
                perksPanel.Children.Add(row);
            }

            var root = new Grid
            {
                Padding = new Thickness(24, 22, 24, 22),
                ColumnSpacing = 24,
                RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light,
                Background = ui.IsOled
                    ? new SolidColorBrush(Color.FromArgb(232, 6, 6, 8))
                    : BrushTransparent
            };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(225) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Grid.SetColumn(leftPanel, 0);
            var rightCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 14, 16, 14),
                Background = ui.CardBg,
                BorderBrush = ui.CardBorder,
                BorderThickness = new Thickness(1),
                Child = perksPanel
            };
            Grid.SetColumn(rightCard, 1);
            root.Children.Add(leftPanel);
            root.Children.Add(rightCard);

            modal.Content = root;

            buyBtn.Click += async (_, _) =>
            {
                buyBtn.IsEnabled = false;
                statusText.Visibility = Visibility.Collapsed;
                var purchase = await _supporterStore.PurchaseAsync(modalHwnd);
                if (purchase.Outcome is SupporterPurchaseOutcome.Purchased or SupporterPurchaseOutcome.AlreadyPurchased)
                {
                    unlockedInDialog = true;
                    modal.Close();
                    return;
                }
                if (purchase.Outcome == SupporterPurchaseOutcome.NotPackaged)
                {
                    statusText.Text = L10n.Get("supporter_store_hint");
                    statusText.Visibility = Visibility.Visible;
                    try { await Launcher.LaunchUriAsync(new Uri(SupporterStore.StoreProductUrl)); } catch { }
                }
                else if (purchase.Outcome == SupporterPurchaseOutcome.Error && !string.IsNullOrWhiteSpace(purchase.Message))
                {
                    statusText.Text = purchase.Message;
                    statusText.Visibility = Visibility.Visible;
                }
                buyBtn.IsEnabled = true;
            };
            closeBtn.Click += (_, _) => modal.Close();

            modal.Closed += (_, _) =>
            {
                EnableWindow(_hwnd, true);
                tcs.TrySetResult(unlockedInDialog);
            };

            SetWindowLongPtrW(modalHwnd, GWLP_HWNDPARENT, _hwnd);
            EnableWindow(_hwnd, false);
            modal.Activate();

            return await tcs.Task;
        }
        finally
        {
            EnableWindow(_hwnd, true);
            _supporterModalOpen = false;
        }
    }

    // ==================== FULL-WIDTH FLUENT SETTINGS & PERSONALIZATION PAGE ====================

    private void RenderSettingsPage()
    {
        if (_isWindowClosed) return;
        EnsureSettingsLoaded();
        if (SettingsContentPanel.Children.Count > 0)
        {
            MemoryHelper.DetachImagesRecursive(SettingsContentPanel);
            SettingsContentPanel.Children.Clear();
        }
        bool unlocked = _supporterStore.IsSupporter;
        var accent = _cachedAccentColor;
        var ui = GetUiPalette();
        bool isDark = ui.IsDark;

        // Header Row: Settings Title + Clean Library Stats Summary Pill
        var headerGrid = new Grid { ColumnSpacing = 16, Margin = new Thickness(0, 0, 0, 2) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerTitle = new TextBlock
        {
            Text = L10n.Get("nav_settings"),
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = ui.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(headerTitle, 0);
        headerGrid.Children.Add(headerTitle);

        int totalBooks = _library.Books.Count;
        int finishedBooks = _library.Books.Count(b => b.IsFinished);
        ulong totalReadSecs = 0;
        foreach (var b in _library.Books) totalReadSecs += b.ReadingSeconds;
        int totalNotes = _library.Highlights.Count + _library.Bookmarks.Count;

        var statsPill = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 7, 14, 7),
            VerticalAlignment = VerticalAlignment.Center,
            Background = ui.CardBg,
            BorderBrush = ui.CardBorder,
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = $"{totalBooks} {L10n.Get("books_count")}  •  {finishedBooks} {L10n.Get("finished")}  •  {FormatDuration(totalReadSecs)}  •  {totalNotes} {L10n.Get("highlights")}",
                FontSize = 12,
                Foreground = ui.TextSecondary
            }
        };
        Grid.SetColumn(statsPill, 1);
        headerGrid.Children.Add(statsPill);
        SettingsContentPanel.Children.Add(headerGrid);

        // 1. General & Core Preferences (Grouped Fluent Card — Full Width)
        var generalRows = new List<UIElement>();

        // Language
        var langCombo = new ComboBox { MinWidth = 220 };
        int selLangIdx = 0;
        for (int i = 0; i < L10n.SupportedLanguages.Length; i++)
        {
            var opt = L10n.SupportedLanguages[i];
            langCombo.Items.Add(new ComboBoxItem { Content = opt.NativeName, Tag = opt.Code });
            if (string.Equals(opt.Code, _settingsRaw.Language, StringComparison.OrdinalIgnoreCase))
                selLangIdx = i;
        }
        langCombo.SelectedIndex = selLangIdx;
        langCombo.SelectionChanged += (_, _) =>
        {
            if (langCombo.SelectedItem is ComboBoxItem item && item.Tag is string code)
            {
                L10n.SetLanguage(code);
                SaveSettingsAndApply(_settingsRaw with { Language = code });
                ApplyLocalization();
                ScheduleRenderSettingsPage();
            }
        };
        generalRows.Add(MakeSettingsInnerRow(L10n.Get("language"), langCombo, ui));

        // App Theme (System / Light / Dark)
        var themeCombo = new ComboBox { MinWidth = 220 };
        var themeOpts = new[] { ("system", L10n.Get("theme_system")), ("light", L10n.Get("theme_light")), ("dark", L10n.Get("theme_dark")) };
        int selTheme = 0;
        for (int i = 0; i < themeOpts.Length; i++)
        {
            themeCombo.Items.Add(new ComboBoxItem { Content = themeOpts[i].Item2, Tag = themeOpts[i].Item1 });
            if (themeOpts[i].Item1 == _settingsRaw.AppTheme) selTheme = i;
        }
        themeCombo.SelectedIndex = selTheme;
        themeCombo.SelectionChanged += (_, _) =>
        {
            if (themeCombo.SelectedItem is ComboBoxItem item && item.Tag is string t)
            {
                _appliedSurfaceKey = null;
                var next = _settingsRaw with { AppTheme = t };
                // If user explicitly chooses Light theme while Pure OLED Black is active, return paper to Auto so Light takes effect
                if (t == "light" && _settingsRaw.PaperTheme == "oled")
                    next = next with { PaperTheme = "auto" };
                SaveSettingsAndApply(next);
                ScheduleRenderSettingsPage();
            }
        };
        generalRows.Add(MakeSettingsInnerRow(L10n.Get("app_theme"), themeCombo, ui));

        // Translucent Reading Background Toggle (Free!)
        var translucentToggle = new ToggleSwitch
        {
            IsOn = _settingsRaw.ReaderTranslucent,
            OnContent = "",
            OffContent = "",
            MinWidth = 0
        };
        translucentToggle.Toggled += (_, _) =>
        {
            if (translucentToggle.IsOn != _settingsRaw.ReaderTranslucent)
                SaveSettingsAndApply(_settingsRaw with { ReaderTranslucent = translucentToggle.IsOn });
        };
        generalRows.Add(MakeSettingsInnerRow(L10n.Get("reader_translucent"), translucentToggle, ui));

        // Default Font Size (Free!)
        var fsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        var fsValText = new TextBlock { Text = $"{_settingsRaw.FontSize:F0}px", FontSize = 12.5, Foreground = ui.TextSecondary, MinWidth = 36, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var fsSlider = new Slider { Minimum = 14, Maximum = 32, StepFrequency = 1, Value = _settingsRaw.FontSize, Width = 180, VerticalAlignment = VerticalAlignment.Center };
        fsSlider.ValueChanged += (_, args) =>
        {
            fsValText.Text = $"{args.NewValue:F0}px";
            SaveSettingsAndApply(_settingsRaw with { FontSize = args.NewValue });
        };
        fsPanel.Children.Add(fsSlider);
        fsPanel.Children.Add(fsValText);
        generalRows.Add(MakeSettingsInnerRow(L10n.Get("font_size"), fsPanel, ui));

        // Default Line Height (Free!)
        var lhPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        var lhValText = new TextBlock { Text = $"{_settingsRaw.LineHeight:F2}", FontSize = 12.5, Foreground = ui.TextSecondary, MinWidth = 36, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var lhSlider = new Slider { Minimum = 1.3, Maximum = 2.1, StepFrequency = 0.05, Value = _settingsRaw.LineHeight, Width = 180, VerticalAlignment = VerticalAlignment.Center };
        lhSlider.ValueChanged += (_, args) =>
        {
            lhValText.Text = $"{args.NewValue:F2}";
            SaveSettingsAndApply(_settingsRaw with { LineHeight = args.NewValue });
        };
        lhPanel.Children.Add(lhSlider);
        lhPanel.Children.Add(lhValText);
        generalRows.Add(MakeSettingsInnerRow(L10n.Get("line_height"), lhPanel, ui));

        SettingsContentPanel.Children.Add(MakeGroupedSettingsCard(generalRows, ui));

        // 2. Personalization & Appearance (Sator-grade Visual Tiles!)
        SettingsContentPanel.Children.Add(new TextBlock
        {
            Text = L10n.Get("appearance"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = ui.TextPrimary,
            Margin = new Thickness(0, 8, 0, 0)
        });

        // Subtle accent-tinted Supporter Banner (ONLY inside Settings — zero sidebar spam!)
        var banner = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12),
            Background = new SolidColorBrush(Color.FromArgb(isDark ? (byte)22 : (byte)18, accent.R, accent.G, accent.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(isDark ? (byte)64 : (byte)76, accent.R, accent.G, accent.B)),
            BorderThickness = new Thickness(1)
        };
        var bGrid = new Grid { ColumnSpacing = 14 };
        bGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var bText = new StackPanel { Spacing = 3 };
        bText.Children.Add(new TextBlock
        {
            Text = unlocked ? L10n.Get("supporter_unlocked") : L10n.Get("supporter_title"),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = unlocked ? ui.SuccessText : ui.TextPrimary
        });
        bText.Children.Add(new TextBlock
        {
            Text = L10n.Get("supporter_subtitle"),
            FontSize = 12,
            Foreground = ui.TextSecondary,
            TextWrapping = TextWrapping.Wrap
        });
        Grid.SetColumn(bText, 0);
        bGrid.Children.Add(bText);

        if (!unlocked)
        {
            var unlockBtn = new Button
            {
                Content = $"{L10n.Get("supporter_unlock")} ({_supporterStore.FormattedPrice})",
                Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center
            };
            unlockBtn.Click += async (_, _) =>
            {
                if (await ShowSupporterDialogAsync() && _supporterStore.IsSupporter)
                {
                    _settings = _settingsRaw.Effective(true);
                    ApplyAllVisualSettings();
                    ScheduleRenderSettingsPage();
                }
            };
            Grid.SetColumn(unlockBtn, 1);
            bGrid.Children.Add(unlockBtn);
        }
        banner.Child = bGrid;
        SettingsContentPanel.Children.Add(banner);

        // 2a. Reading Paper Surface — 6 Visual Book-Page Preview Tiles
        var paperGrid = new Grid { ColumnSpacing = 8 };
        bool autoDark = IsBaseThemeDark;
        (string Id, string Label, Color Bg, Color Ink)[] papers =
        {
            ("auto",       L10n.Get("paper_auto"),   autoDark ? Color.FromArgb(255, 32, 34, 40) : Color.FromArgb(255, 250, 250, 252), autoDark ? Color.FromArgb(255, 226, 228, 236) : Color.FromArgb(255, 34, 34, 40)),
            ("warm_paper", L10n.Get("paper_warm"),   Color.FromArgb(255, 247, 241, 227), Color.FromArgb(255, 52, 42, 32)),
            ("sepia",      L10n.Get("paper_sepia"),  Color.FromArgb(255, 239, 228, 206), Color.FromArgb(255, 68, 50, 30)),
            ("sage",       L10n.Get("paper_sage"),   Color.FromArgb(255, 233, 240, 234), Color.FromArgb(255, 32, 52, 38)),
            ("nordic",     L10n.Get("paper_nordic"), Color.FromArgb(255, 29, 36, 48),    Color.FromArgb(255, 216, 226, 240)),
            ("oled",       L10n.Get("paper_oled"),   Color.FromArgb(255, 0, 0, 0),       Color.FromArgb(255, 230, 232, 238)),
        };
        for (int i = 0; i < papers.Length; i++)
        {
            paperGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var (id, label, bg, ink) = papers[i];
            var tile = MakeVisualTile(
                BuildPaperPreview(bg, ink, accent),
                label,
                _settings.PaperTheme == id,
                accent,
                ui,
                async () =>
                {
                    _appliedSurfaceKey = null;
                    if (id == "auto")
                    {
                        SaveSettingsAndApply(_settingsRaw with { PaperTheme = "auto" });
                        ScheduleRenderSettingsPage();
                    }
                    else
                    {
                        await ApplyOrPreviewSupporterSettingAsync(_settingsRaw with { PaperTheme = id }, refreshSettingsAfter: true);
                    }
                });
            Grid.SetColumn(tile, i);
            paperGrid.Children.Add(tile);
        }
        SettingsContentPanel.Children.Add(MakeAppearanceSection(L10n.Get("paper_theme"), paperGrid, ui));

        // 2b. Window Material — 4 Visual Surface Tiles (Mica / Mica Alt / Acrylic / Solid)
        var matGrid = new Grid { ColumnSpacing = 8 };
        (string Id, string Label)[] materials =
        {
            ("mica",     L10n.Get("mat_mica")),
            ("mica_alt", L10n.Get("mat_mica_alt")),
            ("acrylic",  L10n.Get("mat_acrylic")),
            ("solid",    L10n.Get("mat_solid")),
        };
        for (int i = 0; i < materials.Length; i++)
        {
            matGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var (id, label) = materials[i];
            var tile = MakeVisualTile(
                BuildMaterialPreview(id, accent, isDark, ui.IsOled),
                label,
                _settings.BackdropMaterial == id,
                accent,
                ui,
                async () =>
                {
                    _appliedSurfaceKey = null;
                    if (id == "mica")
                    {
                        SaveSettingsAndApply(_settingsRaw with { BackdropMaterial = "mica" });
                        ScheduleRenderSettingsPage();
                    }
                    else
                    {
                        await ApplyOrPreviewSupporterSettingAsync(_settingsRaw with { BackdropMaterial = id }, refreshSettingsAfter: true);
                    }
                });
            Grid.SetColumn(tile, i);
            matGrid.Children.Add(tile);
        }
        SettingsContentPanel.Children.Add(MakeAppearanceSection(L10n.Get("backdrop_material"), matGrid, ui));

        // 2c. Editorial Typography — Visual "Aa" Font Cards
        var fontGrid = new Grid { ColumnSpacing = 8 };
        var fonts = new[] { "Georgia", "Segoe UI", "Sitka Text", "Palatino Linotype", "Cambria", "Cascadia Mono" };
        for (int i = 0; i < fonts.Length; i++)
        {
            fontGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            string f = fonts[i];
            string shortLabel = f == "Palatino Linotype" ? "Palatino" : (f == "Cascadia Mono" ? "Mono" : f);
            var preview = new Border
            {
                Height = 44,
                CornerRadius = new CornerRadius(5),
                Background = ui.SubtleBg,
                BorderBrush = ui.CardBorder,
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = "Aa",
                    FontFamily = new FontFamily(f),
                    FontSize = 22,
                    Foreground = ui.TextPrimary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            var tile = MakeVisualTile(
                preview,
                shortLabel,
                _settings.FontFamily == f,
                accent,
                ui,
                async () =>
                {
                    if (ReadingSettingsState.IsFreeFont(f))
                    {
                        SaveSettingsAndApply(_settingsRaw with { FontFamily = f });
                        ScheduleRenderSettingsPage();
                    }
                    else
                    {
                        await ApplyOrPreviewSupporterSettingAsync(_settingsRaw with { FontFamily = f }, refreshSettingsAfter: true);
                    }
                });
            Grid.SetColumn(tile, i);
            fontGrid.Children.Add(tile);
        }
        SettingsContentPanel.Children.Add(MakeAppearanceSection(L10n.Get("font_family"), fontGrid, ui));

        // 2d. Accent Color Swatches (with high-contrast selection ring & checkmark) + Custom ColorPicker
        var swatchBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

        // System accent chip
        var sysAccentBtn = new Button
        {
            Content = L10n.Get("accent_system"),
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(6),
            FontSize = 12,
            Foreground = ui.TextPrimary,
            Background = _settings.AccentPreset == "system"
                ? new SolidColorBrush(Color.FromArgb(isDark ? (byte)32 : (byte)24, accent.R, accent.G, accent.B))
                : BrushTransparent,
            BorderBrush = _settings.AccentPreset == "system"
                ? new SolidColorBrush(accent)
                : ui.CardBorder,
            BorderThickness = new Thickness(_settings.AccentPreset == "system" ? 1.5 : 1)
        };
        sysAccentBtn.Click += (_, _) =>
        {
            SaveSettingsAndApply(_settingsRaw with { AccentPreset = "system" });
            ScheduleRenderSettingsPage();
        };
        swatchBar.Children.Add(sysAccentBtn);

        foreach (var preset in AccentPalettes.Presets)
        {
            var p = preset;
            bool selected = _settings.AccentPreset == p.Key;
            var fill = Color.FromArgb(255, p.R, p.G, p.B);
            double luma = (0.2126 * fill.R + 0.7152 * fill.G + 0.0722 * fill.B) / 255.0;

            var innerDot = new Grid
            {
                Width = 22, Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = new SolidColorBrush(fill)
            };
            if (selected)
            {
                innerDot.Children.Add(new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 10,
                    Foreground = new SolidColorBrush(luma > 0.58 ? Color.FromArgb(255, 18, 18, 22) : Colors.White),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            var swBtn = new Button
            {
                Width = 30, Height = 30,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(15),
                Background = BrushTransparent,
                BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = selected ? ui.SelectionRing : ui.UnselectedSwatchRing,
                Content = innerDot
            };
            swBtn.Click += async (_, _) =>
                await ApplyOrPreviewSupporterSettingAsync(_settingsRaw with { AccentPreset = p.Key }, refreshSettingsAfter: true);
            swatchBar.Children.Add(swBtn);
        }

        // Custom RGB/Hex ColorPicker flyout button
        var customBtn = new Button
        {
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(6),
            FontSize = 12,
            Foreground = ui.TextPrimary,
            Background = _settings.AccentPreset == "custom"
                ? new SolidColorBrush(Color.FromArgb(isDark ? (byte)32 : (byte)24, accent.R, accent.G, accent.B))
                : BrushTransparent,
            BorderBrush = _settings.AccentPreset == "custom"
                ? new SolidColorBrush(accent)
                : ui.CardBorder,
            BorderThickness = new Thickness(_settings.AccentPreset == "custom" ? 1.5 : 1),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = "\uEF3C", FontSize = 12 },
                    new TextBlock { Text = L10n.Get("accent_custom"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        var picker = new ColorPicker
        {
            IsAlphaEnabled = false,
            IsHexInputVisible = true,
            IsColorChannelTextInputVisible = false,
            IsColorSliderVisible = true
        };
        if (AccentPalettes.TryParseHex(_settingsRaw.CustomAccentHex, out byte cr, out byte cg, out byte cb))
            picker.Color = Color.FromArgb(255, cr, cg, cb);
        var applyPickerBtn = new Button
        {
            Content = L10n.Get("accent_apply"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 8, 0, 0)
        };
        var flyoutStack = new StackPanel { Spacing = 8, RequestedTheme = EffectiveElementTheme };
        flyoutStack.Children.Add(picker);
        flyoutStack.Children.Add(applyPickerBtn);
        var pickerFlyout = new Flyout { Content = flyoutStack };
        applyPickerBtn.Click += async (_, _) =>
        {
            var c = picker.Color;
            string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            pickerFlyout.Hide();
            await ApplyOrPreviewSupporterSettingAsync(
                _settingsRaw with { AccentPreset = "custom", CustomAccentHex = hex },
                refreshSettingsAfter: true);
        };
        customBtn.Flyout = pickerFlyout;
        swatchBar.Children.Add(customBtn);

        SettingsContentPanel.Children.Add(MakeSettingsRow(L10n.Get("accent_color"), swatchBar, ui));

        // 3. Library & Data Tools (Rescan Watched Folders, Export Notes, Open Data Folder)
        SettingsContentPanel.Children.Add(new TextBlock
        {
            Text = L10n.Get("library_tools"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = ui.TextPrimary,
            Margin = new Thickness(0, 6, 0, 0)
        });

        var libToolRows = new List<UIElement>();

        var rescanBtn = new Button
        {
            Content = $"{L10n.Get("rescan_folders")} ({_library.WatchedFolders.Count})",
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            CornerRadius = new CornerRadius(6),
            IsEnabled = _library.WatchedFolders.Count > 0
        };
        rescanBtn.Click += async (_, _) =>
        {
            rescanBtn.IsEnabled = false;
            int totalAdded = 0;
            foreach (var folder in _library.WatchedFolders.ToList())
            {
                if (!Directory.Exists(folder)) continue;
                var (res, _) = await CoreBridge.ImportFolderAsync(folder);
                if (res is not null) totalAdded += res.Imported.Count;
            }
            await ReloadLibraryAsync();
            ShowToast($"{L10n.Get("folder_scanned")}: +{totalAdded}", InfoBarSeverity.Success);
            if (_activeSection == "settings") ScheduleRenderSettingsPage();
        };
        libToolRows.Add(MakeSettingsInnerRow(L10n.Get("watched_folders"), rescanBtn, ui));

        var exportAllBtn = new Button
        {
            Content = L10n.Get("export_notes"),
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            CornerRadius = new CornerRadius(6)
        };
        exportAllBtn.Click += async (_, _) => await ExportNotesDialogAsync(null, "Tomos_Library");
        libToolRows.Add(MakeSettingsInnerRow(L10n.Get("export_all_notes"), exportAllBtn, ui));

        var openDataBtn = new Button
        {
            Content = L10n.Get("open_folder"),
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            CornerRadius = new CornerRadius(6)
        };
        openDataBtn.Click += async (_, _) =>
        {
            try
            {
                var dir = await CoreBridge.GetDataDirAsync();
                if (Directory.Exists(dir))
                    System.Diagnostics.Process.Start("explorer.exe", dir);
            }
            catch { }
        };
        libToolRows.Add(MakeSettingsInnerRow(L10n.Get("data_folder"), openDataBtn, ui));

        SettingsContentPanel.Children.Add(MakeGroupedSettingsCard(libToolRows, ui));

        // 4. About Footer Row (with crisp new Tomos logo + keyboard shortcuts strip)
        var aboutGrid = new Grid { ColumnSpacing = 14 };
        aboutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        aboutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var aboutLogo = new Image
        {
            Source = GetCachedAssetLogo("ms-appx:///Assets/Store/StoreLogo300x300.png", 40),
            Width = 40,
            Height = 40,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(aboutLogo, 0);
        aboutGrid.Children.Add(aboutLogo);

        var aboutText = new StackPanel
        {
            Spacing = 3,
            Children =
            {
                new TextBlock { Text = $"{L10n.Get("about_title")} v1.0.2", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = ui.TextPrimary },
                new TextBlock
                {
                    Text = L10n.Get("about_desc"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ui.TextSecondary
                },
                new TextBlock
                {
                    Text = "Space • ←/→ • Ctrl+F • Ctrl+G • Ctrl+B • Ctrl +/- • H • F11",
                    FontSize = 11.5,
                    Margin = new Thickness(0, 3, 0, 0),
                    Foreground = ui.TextTertiary
                }
            }
        };
        Grid.SetColumn(aboutText, 1);
        aboutGrid.Children.Add(aboutText);

        var aboutBorder = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 14, 16, 14),
            Margin = new Thickness(0, 4, 0, 0),
            Background = ui.CardBg,
            BorderBrush = ui.CardBorder,
            BorderThickness = new Thickness(1),
            Child = aboutGrid
        };
        SettingsContentPanel.Children.Add(aboutBorder);
    }

    private static Border MakeGroupedSettingsCard(List<UIElement> rows, UiThemePalette ui)
    {
        var stack = new StackPanel();
        for (int i = 0; i < rows.Count; i++)
        {
            stack.Children.Add(rows[i]);
            if (i < rows.Count - 1)
            {
                stack.Children.Add(new Border
                {
                    Height = 1,
                    Background = ui.Divider,
                    Margin = new Thickness(14, 0, 14, 0)
                });
            }
        }
        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = ui.CardBg,
            BorderBrush = ui.CardBorder,
            BorderThickness = new Thickness(1),
            Child = stack
        };
    }

    private static Grid MakeSettingsInnerRow(string label, UIElement control, UiThemePalette ui)
    {
        var g = new Grid { ColumnSpacing = 14, Padding = new Thickness(16, 11, 16, 11) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tb = new TextBlock { Text = label, FontSize = 13, Foreground = ui.TextPrimary, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tb, 0);
        Grid.SetColumn((FrameworkElement)control, 1);
        g.Children.Add(tb);
        g.Children.Add(control);
        return g;
    }

    // ==================== VISUAL PREVIEW TILE BUILDERS (Sator Architecture) ====================

    private static Button MakeVisualTile(UIElement preview, string label, bool isSelected, Color accent, UiThemePalette ui, Func<Task> onClick)
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(preview);
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = isSelected ? ui.TextPrimary : ui.TextSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var btn = new Button
        {
            Content = stack,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(7, 7, 7, 6),
            CornerRadius = new CornerRadius(8),
            Background = isSelected
                ? new SolidColorBrush(Color.FromArgb(ui.IsDark ? (byte)28 : (byte)22, accent.R, accent.G, accent.B))
                : ui.CardBg,
            BorderBrush = isSelected
                ? new SolidColorBrush(accent)
                : ui.CardBorder,
            BorderThickness = new Thickness(isSelected ? 1.5 : 1)
        };
        btn.Click += async (_, _) => await onClick();
        return btn;
    }

    private static Border MakeAppearanceSection(string header, UIElement content, UiThemePalette ui) => new()
    {
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(14, 11, 14, 12),
        Background = ui.CardBg,
        BorderBrush = ui.CardBorder,
        BorderThickness = new Thickness(1),
        Child = new StackPanel
        {
            Spacing = 9,
            Children =
            {
                new TextBlock { Text = header, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = ui.TextPrimary },
                content
            }
        }
    };

    private static Border MakeSettingsRow(string label, UIElement control, UiThemePalette ui)
    {
        var g = new Grid { ColumnSpacing = 14 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tb = new TextBlock { Text = label, FontSize = 13, Foreground = ui.TextPrimary, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tb, 0);
        Grid.SetColumn((FrameworkElement)control, 1);
        g.Children.Add(tb);
        g.Children.Add(control);

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10, 14, 10),
            Background = ui.CardBg,
            BorderBrush = ui.CardBorder,
            BorderThickness = new Thickness(1),
            Child = g
        };
    }

    private static UIElement BuildPaperPreview(Color bg, Color ink, Color accent)
    {
        var card = new Border
        {
            Height = 46,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(bg),
            BorderBrush = new SolidColorBrush(Color.FromArgb(44, 128, 128, 128)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 7, 8, 7)
        };
        var lines = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        lines.Children.Add(new Border { Height = 3, Width = 34, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(accent) });
        lines.Children.Add(new Border { Height = 2.5, CornerRadius = new CornerRadius(1.2), Background = new SolidColorBrush(Color.FromArgb(185, ink.R, ink.G, ink.B)) });
        lines.Children.Add(new Border { Height = 2.5, Width = 54, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(1.2), Background = new SolidColorBrush(Color.FromArgb(115, ink.R, ink.G, ink.B)) });
        card.Child = lines;
        return card;
    }

    private static UIElement BuildMaterialPreview(string id, Color accent, bool isDark, bool isOled)
    {
        var container = new Grid { Height = 46, CornerRadius = new CornerRadius(5) };

        if (!isDark)
        {
            // Luminous Light Mode material previews
            if (id == "solid")
            {
                container.Background = new SolidColorBrush(Color.FromArgb(255, 239, 238, 235));
            }
            else if (id == "acrylic")
            {
                container.Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(95, accent.R, accent.G, accent.B), Offset = 0.0 },
                        new GradientStop { Color = Color.FromArgb(255, 232, 237, 246), Offset = 0.58 },
                        new GradientStop { Color = Color.FromArgb(255, 245, 246, 250), Offset = 1.0 }
                    }
                };
            }
            else if (id == "mica_alt")
            {
                container.Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(255, 224, 229, 240), Offset = 0.0 },
                        new GradientStop { Color = Color.FromArgb(255, 239, 242, 248), Offset = 1.0 }
                    }
                };
            }
            else
            {
                container.Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(1, 1),
                    GradientStops =
                    {
                        new GradientStop { Color = Color.FromArgb(255, 236, 239, 245), Offset = 0.0 },
                        new GradientStop { Color = Color.FromArgb(255, 247, 248, 251), Offset = 1.0 }
                    }
                };
            }

            container.Children.Add(new Border
            {
                Margin = new Thickness(7, 8, 7, 8),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(id == "acrylic" ? (byte)188 : (byte)228, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(28, 0, 0, 0)),
                BorderThickness = new Thickness(1)
            });

            return new Border
            {
                CornerRadius = new CornerRadius(5),
                BorderBrush = new SolidColorBrush(Color.FromArgb(24, 0, 0, 0)),
                BorderThickness = new Thickness(1),
                Child = container
            };
        }

        if (id == "solid")
        {
            container.Background = new SolidColorBrush(isOled ? Color.FromArgb(255, 0, 0, 0) : Color.FromArgb(255, 24, 26, 32));
        }
        else if (id == "acrylic")
        {
            container.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(185, accent.R, accent.G, accent.B), Offset = 0.0 },
                    new GradientStop { Color = Color.FromArgb(175, 28, 32, 46), Offset = 0.55 },
                    new GradientStop { Color = Color.FromArgb(200, 18, 22, 34), Offset = 1.0 }
                }
            };
        }
        else if (id == "mica_alt")
        {
            container.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = isOled ? Color.FromArgb(255, 18, 20, 26) : Color.FromArgb(255, 42, 46, 58), Offset = 0.0 },
                    new GradientStop { Color = isOled ? Color.FromArgb(255, 6, 6, 8) : Color.FromArgb(255, 26, 30, 38), Offset = 1.0 }
                }
            };
        }
        else
        {
            container.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = isOled ? Color.FromArgb(255, 12, 13, 18) : Color.FromArgb(255, 34, 38, 48), Offset = 0.0 },
                    new GradientStop { Color = isOled ? Color.FromArgb(255, 4, 4, 6) : Color.FromArgb(255, 24, 27, 34), Offset = 1.0 }
                }
            };
        }

        container.Children.Add(new Border
        {
            Margin = new Thickness(7, 8, 7, 8),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Color.FromArgb(id == "acrylic" ? (byte)64 : (byte)32, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(55, 255, 255, 255)),
            BorderThickness = new Thickness(1)
        });
        return container;
    }
}
