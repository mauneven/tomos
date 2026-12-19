using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Diagnostics;
using System.IO;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace Tomos;

public sealed partial class MainWindow : Window
{
    private readonly IntPtr _hwnd;
    private LibraryStateDto _library = new(1, new(), new(), new(), new(), new());
    private string _activeSection = "library"; // "library" | "reading" | "finished" | "favorites" | "settings" | "collection:<id>"
    private string _formatFilter = "all";      // "all" | "epub" | "pdf" | "cbz"
    private string _sortMode = "recent";       // "recent" | "title" | "author" | "added" | "progress" | "rating" | "series"
    private string _viewMode = "grid";         // "grid" | "list"
    private string _searchQuery = string.Empty;
    private BookEntryDto? _continueBook;
    private bool _dialogOpen;
    private bool _suppressSortEvent;
    private bool _libraryLoaded;
    private CancellationTokenSource? _toastCts;
    private CancellationTokenSource? _searchDebounceCts;

    private const int MaxCoverCacheEntries = 28;
    private const int MaxReaderImageCacheEntries = 4;
    private const int EagerCoverCardLimit = 24;

    private sealed class LruBitmapCache
    {
        private readonly int _capacity;
        private readonly Dictionary<string, LinkedListNode<(string Key, BitmapImage Image)>> _map = new(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<(string Key, BitmapImage Image)> _lru = new();

        public LruBitmapCache(int capacity) => _capacity = capacity;

        public bool TryGet(string key, out BitmapImage image)
        {
            if (_map.TryGetValue(key, out var node))
            {
                if (!ReferenceEquals(node, _lru.First))
                {
                    _lru.Remove(node);
                    _lru.AddFirst(node);
                }
                image = node.Value.Image;
                return true;
            }
            image = null!;
            return false;
        }

        public void Put(string key, BitmapImage image)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                existing.Value = (key, image);
                _lru.AddFirst(existing);
                return;
            }

            while (_map.Count >= _capacity && _lru.Last is not null)
            {
                var oldest = _lru.Last;
                _lru.RemoveLast();
                _map.Remove(oldest.Value.Key);
            }

            var node = new LinkedListNode<(string, BitmapImage)>((key, image));
            _lru.AddFirst(node);
            _map[key] = node;
        }

        public void Clear()
        {
            _map.Clear();
            _lru.Clear();
        }
    }

    private static readonly LruBitmapCache CoverImageCache = new(MaxCoverCacheEntries);
    private static readonly LruBitmapCache ReaderImageCache = new(MaxReaderImageCacheEntries);
    private static readonly Dictionary<string, BitmapImage> AssetLogoCache = new(StringComparer.Ordinal);

    private static readonly SolidColorBrush BrushWhite = new(Colors.White);
    private static readonly SolidColorBrush BrushWhiteMuted = new(Color.FromArgb(200, 255, 255, 255));
    private static readonly SolidColorBrush BrushBadgePillBg = new(Color.FromArgb(196, 16, 16, 22));
    private static readonly SolidColorBrush BrushFavoriteRed = new(Color.FromArgb(255, 232, 82, 102));
    private static readonly SolidColorBrush BrushStarGold = new(Color.FromArgb(255, 245, 180, 50));
    private static readonly FontFamily GeorgiaFontFamily = new("Georgia");
    private static readonly FontFamily MonoFontFamily = new("Cascadia Mono");
    private static readonly LinearGradientBrush[] CoverPlaceholderBrushes = BuildCoverPlaceholderBrushes();

    private static LinearGradientBrush[] BuildCoverPlaceholderBrushes()
    {
        var palettes = new (Color A, Color B)[]
        {
            (Color.FromArgb(255, 138, 62, 46),  Color.FromArgb(255, 62, 26, 22)),
            (Color.FromArgb(255, 42, 86, 118),  Color.FromArgb(255, 20, 42, 66)),
            (Color.FromArgb(255, 48, 102, 78),  Color.FromArgb(255, 22, 52, 42)),
            (Color.FromArgb(255, 96, 62, 126),  Color.FromArgb(255, 46, 26, 68)),
            (Color.FromArgb(255, 146, 98, 42),  Color.FromArgb(255, 76, 46, 18)),
            (Color.FromArgb(255, 64, 74, 92),   Color.FromArgb(255, 30, 36, 48)),
        };
        var result = new LinearGradientBrush[palettes.Length];
        for (int i = 0; i < palettes.Length; i++)
        {
            result[i] = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = palettes[i].A, Offset = 0.0 },
                    new GradientStop { Color = palettes[i].B, Offset = 1.0 }
                }
            };
        }
        return result;
    }

    private static BitmapImage GetCachedAssetLogo(string uri, int decodeLogicalWidth)
    {
        string key = $"{uri}|{decodeLogicalWidth}";
        if (AssetLogoCache.TryGetValue(key, out var cached))
            return cached;
        var bmp = new BitmapImage
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = decodeLogicalWidth,
            UriSource = new Uri(uri)
        };
        AssetLogoCache[key] = bmp;
        return bmp;
    }

    // ==================== DEFERRED LAZY VISUAL SUBTREES (Zero Frame-1 Cost!) ====================

    private ReaderOverlayView? _readerView;

    private Grid? ReaderOverlay => _readerView?.ReaderOverlayRoot;
    private RowDefinition ReaderTopBarRow => _readerView!.ReaderTopBarRow;
    private Grid ReaderTopBar => _readerView!.ReaderTopBar;
    private Grid ReaderDragRegion => _readerView!.ReaderDragRegion;
    private Button ReaderBackBtn => _readerView!.ReaderBackBtn;
    private TextBlock ReaderBackLabel => _readerView!.ReaderBackLabel;
    private TextBlock ReaderBookTitleText => _readerView!.ReaderBookTitleText;
    private TextBlock ReaderSubtitleText => _readerView!.ReaderSubtitleText;
    private ToggleButton ReaderTocBtn => _readerView!.ReaderTocBtn;
    private ToggleButton ReaderSearchBtn => _readerView!.ReaderSearchBtn;
    private Button ReaderQuickBookmarkBtn => _readerView!.ReaderQuickBookmarkBtn;
    private FontIcon ReaderQuickBookmarkIcon => _readerView!.ReaderQuickBookmarkIcon;
    private ToggleButton ReaderBookmarksBtn => _readerView!.ReaderBookmarksBtn;
    private ToggleButton ReaderHighlightsBtn => _readerView!.ReaderHighlightsBtn;
    private Button ReaderAppearanceBtn => _readerView!.ReaderAppearanceBtn;
    private Button ReaderFullscreenBtn => _readerView!.ReaderFullscreenBtn;
    private FontIcon ReaderFullscreenIcon => _readerView!.ReaderFullscreenIcon;
    private ColumnDefinition ReaderDrawerColumn => _readerView!.ReaderDrawerColumn;
    private Grid ReaderSurfaceGrid => _readerView!.ReaderSurfaceGrid;
    private ProgressBar ReaderLiveProgressBar => _readerView!.ReaderLiveProgressBar;
    private ProgressRing ReaderProgressRing => _readerView!.ReaderProgressRing;
    private ScrollViewer? EpubScrollViewer => _readerView?.EpubScrollViewer;
    private StackPanel EpubColumnContainer => _readerView!.EpubColumnContainer;
    private StackPanel EpubBlocksPanel => _readerView!.EpubBlocksPanel;
    private Button EpubPrevChapterFooterBtn => _readerView!.EpubPrevChapterFooterBtn;
    private Button EpubNextChapterFooterBtn => _readerView!.EpubNextChapterFooterBtn;
    private Grid? PdfReaderContainer => _readerView?.PdfReaderContainer;
    private ScrollViewer PdfScrollViewer => _readerView!.PdfScrollViewer;
    private StackPanel PdfPagesHost => _readerView!.PdfPagesHost;
    private Border PdfTintOverlay => _readerView!.PdfTintOverlay;
    private Grid? MangaReaderContainer => _readerView?.MangaReaderContainer;
    private ScrollViewer MangaScrollViewer => _readerView!.MangaScrollViewer;
    private StackPanel MangaPagesHost => _readerView!.MangaPagesHost;
    private Border? ReaderDrawerBorder => _readerView?.ReaderDrawerBorder;
    private TextBlock ReaderDrawerTitleText => _readerView!.ReaderDrawerTitleText;
    private Button ReaderExportNotesBtn => _readerView!.ReaderExportNotesBtn;
    private AutoSuggestBox BookSearchInput => _readerView!.BookSearchInput;
    private StackPanel ReaderDrawerListPanel => _readerView!.ReaderDrawerListPanel;
    private Grid ReaderBottomBar => _readerView!.ReaderBottomBar;
    private Button ReaderPrevBtn => _readerView!.ReaderPrevBtn;
    private Button ReaderNextBtn => _readerView!.ReaderNextBtn;
    private Slider ReaderProgressSlider => _readerView!.ReaderProgressSlider;
    private StackPanel ReaderZoomPanel => _readerView!.ReaderZoomPanel;
    private TextBlock ReaderZoomText => _readerView!.ReaderZoomText;
    private Button ReaderGoToBtn => _readerView!.ReaderGoToBtn;
    private TextBlock ReaderPositionText => _readerView!.ReaderPositionText;

    private Border? ContinueHeroCard;
    private Border ContinueCoverBorder = null!;
    private Image ContinueCoverPlaceholder = null!;
    private Image ContinueCoverImage = null!;
    private TextBlock ContinueSectionLabel = null!;
    private TextBlock ContinueTitleText = null!;
    private TextBlock ContinueAuthorText = null!;
    private ProgressBar ContinueProgressBar = null!;
    private TextBlock ContinueMetaText = null!;
    private TextBlock ContinueResumeLabel = null!;

    private Border? EmptyLibraryState;
    private TextBlock EmptyLibraryTitle = null!;
    private TextBlock EmptyLibraryDesc = null!;
    private TextBlock EmptyAddBooksLabel = null!;
    private TextBlock EmptyScanFolderLabel = null!;

    private StackPanel? BooksListPanel;
    private ScrollViewer? SettingsScrollViewer;
    private StackPanel SettingsContentPanel = null!;
    private InfoBar? ToastBar;

    private void EnsureContinueHeroLoaded()
    {
        if (ContinueHeroCard is not null) return;
        var ui = GetUiPalette();

        ContinueCoverPlaceholder = new Image
        {
            Source = GetCachedAssetLogo("ms-appx:///Assets/Store/Square150x150Logo.png", 34),
            Width = 34,
            Height = 34,
            Opacity = 0.88,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        ContinueCoverImage = new Image { Stretch = Stretch.UniformToFill };
        var coverGrid = new Grid();
        coverGrid.Children.Add(ContinueCoverPlaceholder);
        coverGrid.Children.Add(ContinueCoverImage);

        ContinueCoverBorder = new Border
        {
            Width = 74,
            Height = 106,
            CornerRadius = new CornerRadius(6),
            Background = ui.SubtleBg,
            BorderBrush = ui.CardBorder,
            BorderThickness = new Thickness(1),
            Child = coverGrid
        };

        ContinueSectionLabel = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = GetAccentTextBrush(IsAppDarkTheme)
        };
        ContinueTitleText = new TextBlock
        {
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        ContinueAuthorText = new TextBlock
        {
            FontSize = 13,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        ContinueProgressBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Width = 280 };
        ContinueMetaText = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"]
        };
        var progStack = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 6, 0, 0),
            MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children = { ContinueProgressBar, ContinueMetaText }
        };
        var infoStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 4,
            Children = { ContinueSectionLabel, ContinueTitleText, ContinueAuthorText, progStack }
        };

        ContinueResumeLabel = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var resumeBtn = new Button
        {
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Height = 36,
            Padding = new Thickness(16, 0, 16, 0),
            CornerRadius = new CornerRadius(6),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 7,
                Children = { new FontIcon { Glyph = "\uE736", FontSize = 13 }, ContinueResumeLabel }
            }
        };
        resumeBtn.Click += ContinueResumeBtn_Click;

        var layout = new Grid { ColumnSpacing = 16 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(ContinueCoverBorder, 0);
        Grid.SetColumn(infoStack, 1);
        Grid.SetColumn(resumeBtn, 2);
        layout.Children.Add(ContinueCoverBorder);
        layout.Children.Add(infoStack);
        layout.Children.Add(resumeBtn);

        ContinueHeroCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 14, 16, 14),
            Background = ui.CardBg,
            BorderBrush = ui.CardBorder,
            BorderThickness = new Thickness(1),
            Child = layout
        };
        ContinueHeroSlot.Children.Add(ContinueHeroCard);
        ApplyContinueHeroLocalization();
        ApplyContinueHeroTheme(ui, IsAppDarkTheme);
    }

    private void EnsureEmptyLibraryStateLoaded()
    {
        if (EmptyLibraryState is not null) return;
        var ui = GetUiPalette();

        EmptyLibraryTitle = new TextBlock
        {
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            TextAlignment = TextAlignment.Center
        };
        EmptyLibraryDesc = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center
        };
        EmptyAddBooksLabel = new TextBlock();
        EmptyScanFolderLabel = new TextBlock();

        var addBtn = new Button
        {
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            CornerRadius = new CornerRadius(6),
            Height = 34,
            Padding = new Thickness(14, 0, 14, 0),
            Content = EmptyAddBooksLabel
        };
        addBtn.Click += AddBooksButton_Click;

        var scanBtn = new Button
        {
            CornerRadius = new CornerRadius(6),
            Height = 34,
            Padding = new Thickness(14, 0, 14, 0),
            Content = EmptyScanFolderLabel
        };
        scanBtn.Click += ScanFolderButton_Click;

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 12,
            MaxWidth = 460,
            Children =
            {
                new Image
                {
                    Source = GetCachedAssetLogo("ms-appx:///Assets/Store/Square150x150Logo.png", 56),
                    Width = 56,
                    Height = 56,
                    HorizontalAlignment = HorizontalAlignment.Center
                },
                EmptyLibraryTitle,
                EmptyLibraryDesc,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Spacing = 8,
                    Margin = new Thickness(0, 6, 0, 0),
                    Children = { addBtn, scanBtn }
                }
            }
        };

        EmptyLibraryState = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(36, 48, 36, 48),
            Background = ui.CardBg,
            BorderBrush = ui.CardBorder,
            BorderThickness = new Thickness(1),
            Child = stack
        };
        EmptyStateSlot.Children.Add(EmptyLibraryState);
        ApplyEmptyStateLocalization();
        ApplyEmptyStateTheme(ui);
    }

    private void EnsureBooksListPanelLoaded()
    {
        if (BooksListPanel is not null) return;
        BooksListPanel = new StackPanel { Spacing = 6 };
        BooksListSlot.Children.Add(BooksListPanel);
    }

    private void EnsureSettingsLoaded()
    {
        if (SettingsScrollViewer is not null) return;
        SettingsContentPanel = new StackPanel
        {
            Spacing = 18,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        SettingsScrollViewer = new ScrollViewer
        {
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(28, 22, 28, 36),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = SettingsContentPanel
        };
        WorkspaceHostGrid.Children.Add(SettingsScrollViewer);
    }

    private void EnsureToastBarLoaded()
    {
        if (ToastBar is not null) return;
        ToastBar = new InfoBar
        {
            IsOpen = false,
            IsClosable = true,
            Severity = InfoBarSeverity.Informational,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 22),
            MaxWidth = 520
        };
        Canvas.SetZIndex(ToastBar, 100);
        RootGrid.Children.Add(ToastBar);
    }

    private void EnsureReaderOverlayLoaded()
    {
        if (_readerView is not null) return;
        _readerView = new ReaderOverlayView(this);
        RootGrid.Children.Add(_readerView);
        ApplyReaderLocalization();
    }

    private void EnsureEpubCanvasLoaded()
    {
        EnsureReaderOverlayLoaded();
        _readerView!.EnsureEpubCanvasLoaded();
    }

    private void EnsurePdfCanvasLoaded()
    {
        EnsureReaderOverlayLoaded();
        _readerView!.EnsurePdfCanvasLoaded();
    }

    private void EnsureMangaCanvasLoaded()
    {
        EnsureReaderOverlayLoaded();
        _readerView!.EnsureMangaCanvasLoaded();
    }

    private void EnsureReaderDrawerLoaded()
    {
        EnsureReaderOverlayLoaded();
        if (ReaderDrawerBorder is not null) return;
        _readerView!.EnsureDrawerLoaded();
        if (BookSearchInput is not null)
            BookSearchInput.PlaceholderText = L10n.Get("search_book_placeholder");
        if (ReaderExportNotesBtn is not null)
            ToolTipService.SetToolTip(ReaderExportNotesBtn, L10n.Get("export_notes"));
        ApplyReaderPaperTheme();
    }

    public MainWindow()
    {
        this.InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        ConfigureWindowChrome();
        InitPersonalization();
        ApplyLocalization();

        this.Closed += MainWindow_Closed;
        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPresenterChange && AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized)
                MemoryHelper.TrimMemory(aggressive: true);
        };

        // Consume prefetched library immediately after first frame paints!
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            if (_isWindowClosed) return;
            _ = LoadLibraryAndInitAsync();
        });
    }

    private void ConfigureWindowChrome()
    {
        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(TitleBarDragRegion);
            Title = "Tomos";

            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Tomos.ico");
            if (File.Exists(iconPath))
                AppWindow.SetIcon(iconPath);

            AppWindow.Resize(new SizeInt32(1280, 820));
            if (AppWindow.Presenter is OverlappedPresenter p)
            {
                p.PreferredMinimumWidth = 820;
                p.PreferredMinimumHeight = 560;
            }
        }
        catch (Exception ex)
        {
            App.LogDiagnostic($"ConfigureWindowChrome error: {ex.Message}");
        }
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _isWindowClosed = true;
        MemoryHelper.CancelScheduledTrim();
        _toastCts?.Cancel();
        _searchDebounceCts?.Cancel();
        SaveActiveReadingProgressSync(blocking: true);
        DisposeReaderState();
    }

    private void ApplyContinueHeroLocalization()
    {
        if (ContinueHeroCard is null) return;
        ContinueSectionLabel.Text = L10n.Get("continue_reading").ToUpperInvariant();
        ContinueResumeLabel.Text = L10n.Get("resume");
    }

    private void ApplyEmptyStateLocalization()
    {
        if (EmptyLibraryState is null) return;
        EmptyLibraryTitle.Text = L10n.Get("empty_library_title");
        EmptyLibraryDesc.Text = L10n.Get("empty_library_desc");
        EmptyAddBooksLabel.Text = L10n.Get("add_books");
        EmptyScanFolderLabel.Text = L10n.Get("scan_folder");
    }

    private void ApplyReaderLocalization()
    {
        if (ReaderOverlay is null) return;
        ReaderBackLabel.Text = L10n.Get("nav_library");
        ToolTipService.SetToolTip(ReaderTocBtn, L10n.Get("toc"));
        ToolTipService.SetToolTip(ReaderSearchBtn, L10n.Get("search_in_book"));
        ToolTipService.SetToolTip(ReaderQuickBookmarkBtn, L10n.Get("add_bookmark"));
        ToolTipService.SetToolTip(ReaderBookmarksBtn, L10n.Get("bookmarks"));
        ToolTipService.SetToolTip(ReaderHighlightsBtn, L10n.Get("highlights"));
        ToolTipService.SetToolTip(ReaderAppearanceBtn, L10n.Get("appearance"));
        ToolTipService.SetToolTip(ReaderFullscreenBtn, L10n.Get("fullscreen"));
        ToolTipService.SetToolTip(ReaderGoToBtn, L10n.Get("go_to_position"));
        if (ReaderDrawerBorder is not null)
        {
            BookSearchInput.PlaceholderText = L10n.Get("search_book_placeholder");
            ToolTipService.SetToolTip(ReaderExportNotesBtn, L10n.Get("export_notes"));
        }
    }

    private void ApplyLocalization()
    {
        RootGrid.FlowDirection = L10n.IsRtl() ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        LibrarySearchBox.PlaceholderText = L10n.Get("search_library");
        AddBooksLabel.Text = L10n.Get("add_books");
        ScanFolderLabel.Text = L10n.Get("scan_folder");
        NavLibraryLabel.Text = L10n.Get("nav_library");
        SideLibraryHeader.Text = L10n.Get("nav_library").ToUpperInvariant();
        NavReadingLabel.Text = L10n.Get("nav_reading");
        NavFinishedLabel.Text = L10n.Get("finished");
        NavFavoritesLabel.Text = L10n.Get("nav_favorites");
        NavCollectionsHeader.Text = L10n.Get("nav_collections").ToUpperInvariant();
        NavSettingsLabel.Text = L10n.Get("nav_settings");

        ApplyContinueHeroLocalization();

        FilterAllBtn.Content = L10n.Get("filter_all");
        FilterEpubBtn.Content = L10n.Get("filter_epub");
        FilterPdfBtn.Content = L10n.Get("filter_pdf");
        FilterCbzBtn.Content = L10n.Get("filter_cbz");

        ApplyEmptyStateLocalization();
        ApplyReaderLocalization();

        ToolTipService.SetToolTip(ViewGridBtn, L10n.Get("view_grid"));
        ToolTipService.SetToolTip(ViewListBtn, L10n.Get("view_list"));
        ToolTipService.SetToolTip(NewCollectionButton, L10n.Get("new_collection"));

        RebuildSortCombo();
        UpdateNavAndFilterVisuals();
        if (_libraryLoaded) RenderBookshelf();
    }

    private void RebuildSortCombo()
    {
        _suppressSortEvent = true;
        try
        {
            SortComboBox.Items.Clear();
            var opts = new[]
            {
                ("recent",   L10n.Get("sort_recent")),
                ("title",    L10n.Get("sort_title")),
                ("author",   L10n.Get("sort_author")),
                ("added",    L10n.Get("sort_added")),
                ("progress", L10n.Get("sort_progress")),
                ("rating",   L10n.Get("sort_rating")),
                ("series",   L10n.Get("sort_series")),
            };
            int sel = 0;
            for (int i = 0; i < opts.Length; i++)
            {
                SortComboBox.Items.Add(new ComboBoxItem { Content = opts[i].Item2, Tag = opts[i].Item1 });
                if (opts[i].Item1 == _sortMode) sel = i;
            }
            SortComboBox.SelectedIndex = sel;
        }
        finally
        {
            _suppressSortEvent = false;
        }
    }

    private async Task LoadLibraryAndInitAsync()
    {
        try
        {
            var (state, err) = await App.ConsumePrefetchedLibraryAsync();
            if (_isWindowClosed) return;
            ApplyLoadedLibraryState(state, err);

            // If launched by double-clicking an .epub/.pdf/.cbz file, import & open it directly!
            if (!string.IsNullOrWhiteSpace(App.InitialOpenFilePath) && File.Exists(App.InitialOpenFilePath))
            {
                var (book, impErr) = await CoreBridge.ImportBookAsync(App.InitialOpenFilePath);
                if (book is not null)
                {
                    await ReloadLibraryAsync();
                    await OpenBookInReaderAsync(book);
                }
                else if (!string.IsNullOrWhiteSpace(impErr))
                {
                    ShowToast(impErr, InfoBarSeverity.Error);
                }
            }
        }
        catch (Exception ex)
        {
            App.LogDiagnostic($"LoadLibraryAndInitAsync error: {ex}");
        }
        finally
        {
            if (!_isWindowClosed)
                MemoryHelper.ScheduleTrim(() => _isWindowClosed, delayMs: 1800, aggressive: true);
        }
    }

    private async Task ReloadLibraryAsync()
    {
        var (state, err) = await CoreBridge.GetLibraryAsync();
        if (_isWindowClosed) return;
        ApplyLoadedLibraryState(state, err);
    }

    private void ApplyLoadedLibraryState(LibraryStateDto? state, string? err)
    {
        if (state is not null)
        {
            _library = state;
            _libraryLoaded = true;
            RenderCollectionsNav();
            RenderBookshelf();
            _ = GenerateMissingPdfCoversAsync();
        }
        else if (!string.IsNullOrWhiteSpace(err))
        {
            _libraryLoaded = true;
            ShowToast(err, InfoBarSeverity.Error);
        }
    }

    private void ShowToast(string message, InfoBarSeverity severity = InfoBarSeverity.Informational, int durationMs = 3000)
    {
        EnsureToastBarLoaded();
        _toastCts?.Cancel();
        _toastCts = new CancellationTokenSource();
        var token = _toastCts.Token;

        ToastBar!.Message = message;
        ToastBar.Severity = severity;
        ToastBar.IsOpen = true;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(durationMs, token);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested && ToastBar is not null)
                        ToastBar.IsOpen = false;
                });
            }
            catch { }
        });
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width < 900)
            NavSidebarColumn.Width = new GridLength(192);
        else
            NavSidebarColumn.Width = new GridLength(222);
    }

    private void NavSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string sec)
            SwitchSection(sec);
    }

    private void SwitchSection(string section)
    {
        bool wasSettings = _activeSection == "settings";
        _activeSection = section;
        UpdateNavAndFilterVisuals();

        if (section == "settings")
        {
            EnsureSettingsLoaded();
            LibraryPageGrid.Visibility = Visibility.Collapsed;
            SettingsScrollViewer!.Visibility = Visibility.Visible;
            RenderSettingsPage();
        }
        else
        {
            if (SettingsScrollViewer is not null)
            {
                SettingsScrollViewer.Visibility = Visibility.Collapsed;
                if (wasSettings && SettingsContentPanel is not null && SettingsContentPanel.Children.Count > 0)
                {
                    MemoryHelper.DetachImagesRecursive(SettingsContentPanel);
                    SettingsContentPanel.Children.Clear();
                }
            }
            LibraryPageGrid.Visibility = Visibility.Visible;
            RenderBookshelf();
        }
    }

    private void FormatFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string f)
        {
            _formatFilter = f;
            UpdateNavAndFilterVisuals();
            RenderBookshelf();
        }
    }

    private void ViewMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string m)
        {
            _viewMode = m;
            UpdateNavAndFilterVisuals();
            RenderBookshelf();
        }
    }

    private void UpdateNavAndFilterVisuals()
    {
        var ui = GetUiPalette();

        Button[] navButtons = { NavLibraryBtn, NavReadingBtn, NavFinishedBtn, NavFavoritesBtn, NavSettingsBtn };
        foreach (var b in navButtons)
        {
            bool active = b.Tag is string t && t == _activeSection;
            b.Background = active ? ui.SubtleBg : BrushTransparent;
            b.Foreground = active ? ui.TextPrimary : ui.TextSecondary;
            b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        foreach (var child in CollectionsNavPanel.Children)
        {
            if (child is Button cb && cb.Tag is string tag)
            {
                bool active = tag == _activeSection;
                cb.Background = active ? ui.SubtleBg : BrushTransparent;
                cb.Foreground = active ? ui.TextPrimary : ui.TextSecondary;
                cb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        // Crisp rectangular Windows 11 segmented filter styling (active elevated pill + primary text; inactive transparent + muted)
        Button[] segButtons = { FilterAllBtn, FilterEpubBtn, FilterPdfBtn, FilterCbzBtn };
        foreach (var sb in segButtons)
        {
            bool active = sb.Tag is string tag && tag == _formatFilter;
            sb.Background = active ? ui.SegmentActiveBg : BrushTransparent;
            sb.BorderBrush = active ? ui.SegmentActiveBorder : BrushTransparent;
            sb.BorderThickness = new Thickness(active ? 1 : 0);
            sb.Foreground = active ? ui.TextPrimary : ui.TextSecondary;
            sb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        Button[] viewButtons = { ViewGridBtn, ViewListBtn };
        foreach (var vb in viewButtons)
        {
            bool active = vb.Tag is string tag && tag == _viewMode;
            vb.Background = active ? ui.SegmentActiveBg : BrushTransparent;
            vb.BorderBrush = active ? ui.SegmentActiveBorder : BrushTransparent;
            vb.BorderThickness = new Thickness(active ? 1 : 0);
            vb.Foreground = active ? ui.TextPrimary : ui.TextSecondary;
        }
    }

    private void SortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSortEvent) return;
        if (SortComboBox.SelectedItem is ComboBoxItem item && item.Tag is string s)
        {
            _sortMode = s;
            RenderBookshelf();
        }
    }

    private void LibrarySearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        _searchQuery = sender.Text?.Trim() ?? string.Empty;
        _searchDebounceCts?.Cancel();
        if (_activeSection == "settings")
        {
            SwitchSection("library");
            return;
        }
        if (string.IsNullOrEmpty(_searchQuery))
        {
            RenderBookshelf();
            return;
        }

        _searchDebounceCts = new CancellationTokenSource();
        var token = _searchDebounceCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, token);
                if (token.IsCancellationRequested || _isWindowClosed) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested && !_isWindowClosed && _activeSection != "settings")
                        RenderBookshelf();
                });
            }
            catch { }
        });
    }

    private void RenderCollectionsNav()
    {
        var ui = GetUiPalette();
        CollectionsNavPanel.Children.Clear();
        foreach (var col in _library.Collections)
        {
            var c = col;
            string tag = $"collection:{c.Id}";
            bool active = _activeSection == tag;
            int count = _library.Books.Count(b => b.Collections.Contains(c.Id));
            var contentGrid = new Grid();
            contentGrid.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                Children =
                {
                    new FontIcon { Glyph = "\uE8B7", FontSize = 13 },
                    new TextBlock
                    {
                        Text = c.Name,
                        FontSize = 13,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                }
            });
            if (count > 0)
            {
                contentGrid.Children.Add(new TextBlock
                {
                    Text = count.ToString(),
                    FontSize = 11.5,
                    Foreground = ui.TextTertiary,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            var tb = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Height = 32,
                Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(0),
                Background = active ? ui.SubtleBg : BrushTransparent,
                Foreground = active ? ui.TextPrimary : ui.TextSecondary,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Tag = tag,
                Content = contentGrid
            };
            tb.Click += (_, _) => SwitchSection(tag);

            var menu = new MenuFlyout();
            var renameItem = new MenuFlyoutItem { Text = L10n.Get("rename"), Icon = new FontIcon { Glyph = "\uE8AC" } };
            renameItem.Click += async (_, _) => await RenameCollectionDialogAsync(c);
            menu.Items.Add(renameItem);

            var delItem = new MenuFlyoutItem { Text = L10n.Get("delete"), Icon = new SymbolIcon(Symbol.Delete) };
            delItem.Click += async (_, _) =>
            {
                await CoreBridge.DeleteCollectionAsync(c.Id);
                if (_activeSection == tag) SwitchSection("library");
                await ReloadLibraryAsync();
            };
            menu.Items.Add(delItem);
            tb.ContextFlyout = menu;

            CollectionsNavPanel.Children.Add(tb);
        }
    }

    private async Task RenameCollectionDialogAsync(CollectionDto col)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            var tb = new TextBox { Text = col.Name, PlaceholderText = L10n.Get("collection_name") };
            var dlg = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = EffectiveElementTheme,
                Title = L10n.Get("rename"),
                Content = tb,
                PrimaryButtonText = L10n.Get("save"),
                CloseButtonText = L10n.Get("cancel"),
                DefaultButton = ContentDialogButton.Primary
            };
            var res = await dlg.ShowAsync();
            if (res == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(tb.Text))
            {
                var (updated, err) = await CoreBridge.RenameCollectionAsync(col.Id, tb.Text.Trim());
                if (updated is not null)
                    await ReloadLibraryAsync();
                else if (!string.IsNullOrWhiteSpace(err))
                    ShowToast(err, InfoBarSeverity.Error);
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async void NewCollectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            var tb = new TextBox { PlaceholderText = L10n.Get("collection_name") };
            var dlg = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = EffectiveElementTheme,
                Title = L10n.Get("new_collection"),
                Content = tb,
                PrimaryButtonText = L10n.Get("create"),
                CloseButtonText = L10n.Get("cancel"),
                DefaultButton = ContentDialogButton.Primary
            };
            var res = await dlg.ShowAsync();
            if (res == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(tb.Text))
            {
                var (col, err) = await CoreBridge.CreateCollectionAsync(tb.Text.Trim());
                if (col is not null)
                    await ReloadLibraryAsync();
                else if (!string.IsNullOrWhiteSpace(err))
                    ShowToast(err, InfoBarSeverity.Error);
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private void UpdateSidebarCounts()
    {
        int total = _library.Books.Count;
        int reading = _library.Books.Count(b => b.LastReadUnix > 0 && !b.IsFinished);
        int finished = _library.Books.Count(b => b.IsFinished);
        int favs = _library.Books.Count(b => b.IsFavorite);

        NavLibraryCount.Text = total > 0 ? total.ToString() : string.Empty;
        NavReadingCount.Text = reading > 0 ? reading.ToString() : string.Empty;
        NavFinishedCount.Text = finished > 0 ? finished.ToString() : string.Empty;
        NavFavoritesCount.Text = favs > 0 ? favs.ToString() : string.Empty;
    }

    private void RenderBookshelf()
    {
        UpdateSidebarCounts();
        IEnumerable<BookEntryDto> query = _library.Books;

        string headerTitle = L10n.Get("nav_library");
        if (_activeSection == "reading")
        {
            headerTitle = L10n.Get("nav_reading");
            query = query.Where(b => b.LastReadUnix > 0 && !b.IsFinished);
        }
        else if (_activeSection == "finished")
        {
            headerTitle = L10n.Get("finished");
            query = query.Where(b => b.IsFinished);
        }
        else if (_activeSection == "favorites")
        {
            headerTitle = L10n.Get("nav_favorites");
            query = query.Where(b => b.IsFavorite);
        }
        else if (_activeSection.StartsWith("collection:", StringComparison.Ordinal))
        {
            var colId = _activeSection["collection:".Length..];
            var col = _library.Collections.FirstOrDefault(c => c.Id == colId);
            headerTitle = col?.Name ?? L10n.Get("nav_collections");
            query = query.Where(b => b.Collections.Contains(colId));
        }

        if (_formatFilter != "all")
            query = query.Where(b => string.Equals(b.Format, _formatFilter, StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(_searchQuery))
        {
            var q = _searchQuery;
            query = query.Where(b =>
                b.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || b.Author.Contains(q, StringComparison.OrdinalIgnoreCase)
                || b.Format.Contains(q, StringComparison.OrdinalIgnoreCase)
                || b.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase)
                || b.Series.Contains(q, StringComparison.OrdinalIgnoreCase)
                || b.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        var list = (_sortMode switch
        {
            "title"    => query.OrderBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase),
            "author"   => query.OrderBy(b => b.Author, StringComparer.CurrentCultureIgnoreCase).ThenBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase),
            "added"    => query.OrderByDescending(b => b.AddedAtUnix),
            "progress" => query.OrderByDescending(b => b.CurrentProgress).ThenByDescending(b => b.LastReadUnix),
            "rating"   => query.OrderByDescending(b => b.Rating).ThenBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase),
            "series"   => query.OrderBy(b => string.IsNullOrWhiteSpace(b.Series) ? 1 : 0)
                               .ThenBy(b => b.Series, StringComparer.CurrentCultureIgnoreCase)
                               .ThenBy(b => b.SeriesIndex ?? double.MaxValue)
                               .ThenBy(b => b.Title, StringComparer.CurrentCultureIgnoreCase),
            _          => query.OrderByDescending(b => b.LastReadUnix).ThenByDescending(b => b.AddedAtUnix),
        }).ToList();

        SectionTitleText.Text = headerTitle;
        SectionCountText.Text = $"{list.Count} {L10n.Get("books_count")}";

        // Continue Reading Hero (shown in main Library view when at least one book has been opened)
        _continueBook = _activeSection == "library" && string.IsNullOrWhiteSpace(_searchQuery)
            ? _library.Books.Where(b => b.LastReadUnix > 0).OrderByDescending(b => b.LastReadUnix).FirstOrDefault()
            : null;

        if (_continueBook is not null)
        {
            EnsureContinueHeroLoaded();
            ContinueHeroSlot.Visibility = Visibility.Visible;
            ContinueHeroCard!.Visibility = Visibility.Visible;
            ContinueTitleText.Text = _continueBook.Title;
            ContinueAuthorText.Text = string.IsNullOrWhiteSpace(_continueBook.Series)
                ? _continueBook.Author
                : $"{_continueBook.Author}  •  {FormatSeriesLabel(_continueBook)}";
            int pct = (int)Math.Round(_continueBook.CurrentProgress * 100.0);
            ContinueProgressBar.Value = pct;
            string unitWord = _continueBook.Format == "epub" ? L10n.Get("chapter") : L10n.Get("page");
            string unitInfo = _continueBook.TotalUnits > 0
                ? $"{unitWord} {_continueBook.CurrentUnit + 1} / {_continueBook.TotalUnits}  •  {pct}%"
                : $"{pct}%";
            string timePart = _continueBook.ReadingSeconds >= 60 ? $"  •  {FormatDuration(_continueBook.ReadingSeconds)}" : string.Empty;
            ContinueMetaText.Text = $"{_continueBook.Format.ToUpperInvariant()}  •  {unitInfo}{timePart}";

            if (!string.IsNullOrWhiteSpace(_continueBook.CoverPath) && File.Exists(_continueBook.CoverPath))
            {
                ContinueCoverImage.Source = LoadBoundedImage(_continueBook.CoverPath, 74);
                ContinueCoverPlaceholder.Visibility = Visibility.Collapsed;
            }
            else
            {
                ContinueCoverImage.Source = null;
                ContinueCoverPlaceholder.Visibility = Visibility.Visible;
            }
        }
        else if (ContinueHeroCard is not null)
        {
            ContinueCoverImage.Source = null;
            ContinueHeroCard.Visibility = Visibility.Collapsed;
            ContinueHeroSlot.Visibility = Visibility.Collapsed;
        }

        if (BooksGridView.Items.Count > 0)
        {
            MemoryHelper.DetachImagesRecursive(BooksGridView);
            BooksGridView.Items.Clear();
        }
        if (BooksListPanel is not null && BooksListPanel.Children.Count > 0)
        {
            MemoryHelper.DetachImagesRecursive(BooksListPanel);
            BooksListPanel.Children.Clear();
        }

        if (list.Count == 0)
        {
            BooksGridView.Visibility = Visibility.Collapsed;
            BooksListSlot.Visibility = Visibility.Collapsed;
            if (BooksListPanel is not null) BooksListPanel.Visibility = Visibility.Collapsed;
            EnsureEmptyLibraryStateLoaded();
            EmptyStateSlot.Visibility = Visibility.Visible;
            EmptyLibraryState!.Visibility = Visibility.Visible;
            EmptyLibraryTitle.Text = _library.Books.Count == 0 ? L10n.Get("empty_library_title") : headerTitle;
            EmptyLibraryDesc.Text = _library.Books.Count == 0 ? L10n.Get("empty_library_desc") : L10n.Get("empty_section");
            return;
        }

        EmptyStateSlot.Visibility = Visibility.Collapsed;
        if (EmptyLibraryState is not null)
            EmptyLibraryState.Visibility = Visibility.Collapsed;

        if (_viewMode == "list")
        {
            BooksGridView.Visibility = Visibility.Collapsed;
            EnsureBooksListPanelLoaded();
            BooksListSlot.Visibility = Visibility.Visible;
            if (BooksListPanel is not null)
            {
                BooksListPanel.Visibility = Visibility.Visible;
                for (int i = 0; i < list.Count; i++)
                    BooksListPanel.Children.Add(BuildBookListRow(list[i], eagerCover: i < EagerCoverCardLimit));
            }
        }
        else
        {
            BooksListSlot.Visibility = Visibility.Collapsed;
            if (BooksListPanel is not null) BooksListPanel.Visibility = Visibility.Collapsed;
            BooksGridView.Visibility = Visibility.Visible;
            for (int i = 0; i < list.Count; i++)
                BooksGridView.Items.Add(BuildBookCard(list[i], eagerCover: i < EagerCoverCardLimit));
        }
    }

    private static string FormatSeriesLabel(BookEntryDto book) =>
        book.SeriesIndex.HasValue ? $"{book.Series} #{book.SeriesIndex.Value:0.#}" : book.Series;

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / (1024.0 * 1024.0):0.#} MB";
    }

    private static string FormatDuration(ulong seconds)
    {
        if (seconds < 60) return $"{seconds}s";
        ulong mins = seconds / 60;
        if (mins < 60) return $"{mins}m";
        return $"{mins / 60}h {mins % 60}m";
    }

    private static void AttachLazyCoverHydration(Image img, string coverPath, int logicalDecodeWidth, bool eager)
    {
        if (eager)
        {
            img.Source = LoadBoundedImage(coverPath, logicalDecodeWidth);
        }
        img.EffectiveViewportChanged += (_, args) =>
        {
            double distY = Math.Abs(args.BringIntoViewDistanceY);
            if (distY <= 450.0)
            {
                if (img.Source is null)
                    img.Source = LoadBoundedImage(coverPath, logicalDecodeWidth);
            }
            else if (distY > 1400.0 && img.Source is not null)
            {
                img.Source = null;
            }
        };
    }

    private void AttachLazyBookContextMenu(FrameworkElement target, BookEntryDto book)
    {
        target.ContextRequested += (sender, args) =>
        {
            var menu = BuildBookContextMenu(book);
            if (args.TryGetPosition(target, out var pt))
                menu.ShowAt(target, pt);
            else
                menu.ShowAt(target);
            args.Handled = true;
        };
    }

    private Border BuildBookListRow(BookEntryDto book, bool eagerCover)
    {
        var ui = GetUiPalette();
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(136) });

        var thumb = new Border
        {
            Width = 42, Height = 60,
            CornerRadius = new CornerRadius(5),
            Background = ui.SubtleBg,
            BorderBrush = ui.CardBorder,
            BorderThickness = new Thickness(1)
        };
        if (!string.IsNullOrWhiteSpace(book.CoverPath) && File.Exists(book.CoverPath))
        {
            var thumbImg = new Image { Stretch = Stretch.UniformToFill };
            AttachLazyCoverHydration(thumbImg, book.CoverPath, 42, eagerCover);
            thumb.Child = thumbImg;
        }
        else
        {
            thumb.Child = new Image
            {
                Source = GetCachedAssetLogo("ms-appx:///Assets/Store/Square150x150Logo.png", 24),
                Width = 24, Height = 24,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        Grid.SetColumn(thumb, 0);
        grid.Children.Add(thumb);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(new TextBlock
        {
            Text = book.Title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = ui.TextPrimary,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (book.IsFavorite)
        {
            titleRow.Children.Add(new FontIcon
            {
                Glyph = "\uEB52",
                FontSize = 11,
                Foreground = BrushFavoriteRed,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        info.Children.Add(titleRow);

        var subParts = new List<string> { book.Author };
        if (!string.IsNullOrWhiteSpace(book.Series)) subParts.Add(FormatSeriesLabel(book));
        if (book.Rating > 0) subParts.Add(new string('★', book.Rating));
        info.Children.Add(new TextBlock
        {
            Text = string.Join("  •  ", subParts),
            FontSize = 12,
            Foreground = ui.TextSecondary,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (book.Tags.Count > 0)
        {
            info.Children.Add(new TextBlock
            {
                Text = string.Join("  ", book.Tags.Take(5).Select(t => $"#{t}")),
                FontSize = 11,
                Foreground = ui.TextTertiary,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        var metaCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 3 };
        metaCol.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = new CornerRadius(5),
            Background = ui.SubtleBg,
            Child = new TextBlock { Text = book.Format.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = ui.TextPrimary }
        });
        metaCol.Children.Add(new TextBlock
        {
            Text = FormatFileSize(book.FileSizeBytes),
            FontSize = 11,
            Foreground = ui.TextTertiary,
            HorizontalAlignment = HorizontalAlignment.Right
        });
        Grid.SetColumn(metaCol, 2);
        grid.Children.Add(metaCol);

        int pct = (int)Math.Round(book.CurrentProgress * 100.0);
        var progCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        progCol.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = pct });
        progCol.Children.Add(new TextBlock
        {
            Text = book.IsFinished ? $"✓ {L10n.Get("finished")}" : (pct > 0 ? $"{pct}%" : L10n.Get("unread")),
            FontSize = 11,
            Foreground = ui.TextSecondary,
            HorizontalAlignment = HorizontalAlignment.Right
        });
        Grid.SetColumn(progCol, 3);
        grid.Children.Add(progCol);

        var rowCard = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 9, 14, 9),
            Background = ui.CardBg,
            BorderBrush = ui.CardBorder,
            BorderThickness = new Thickness(1),
            Child = grid
        };
        rowCard.PointerEntered += (_, _) =>
            rowCard.Background = GetUiPalette().SubtleHover;
        rowCard.PointerExited += (_, _) =>
            rowCard.Background = GetUiPalette().CardBg;
        rowCard.Tapped += async (_, _) => await OpenBookInReaderAsync(book);
        AttachLazyBookContextMenu(rowCard, book);
        return rowCard;
    }

    private Border BuildBookCard(BookEntryDto book, bool eagerCover)
    {
        var ui = GetUiPalette();
        var coverGrid = new Grid { Width = 156, Height = 224 };
        var coverBorder = new Border
        {
            Width = 156,
            Height = 224,
            CornerRadius = new CornerRadius(10),
            BorderBrush = ui.CardBorder,
            BorderThickness = new Thickness(1),
            Child = coverGrid
        };

        if (!string.IsNullOrWhiteSpace(book.CoverPath) && File.Exists(book.CoverPath))
        {
            var covImg = new Image { Stretch = Stretch.UniformToFill };
            AttachLazyCoverHydration(covImg, book.CoverPath, 156, eagerCover);
            coverGrid.Children.Add(covImg);
        }
        else
        {
            // Editorial hardcover placeholder with cached gradient brush & logo
            coverBorder.Background = PickCoverPlaceholderBrush(book.Id);
            var typo = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(14),
                Spacing = 8
            };
            typo.Children.Add(new Image
            {
                Source = GetCachedAssetLogo("ms-appx:///Assets/Store/Square150x150Logo.png", 34),
                Width = 34,
                Height = 34,
                Opacity = 0.9,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            typo.Children.Add(new TextBlock
            {
                Text = book.Title,
                FontFamily = GeorgiaFontFamily,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushWhite,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 4,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            typo.Children.Add(new TextBlock
            {
                Text = book.Author,
                FontSize = 11,
                Foreground = BrushWhiteMuted,
                TextAlignment = TextAlignment.Center,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            coverGrid.Children.Add(typo);
        }

        // Format badge pill (top-left)
        coverGrid.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8),
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(5),
            Background = BrushBadgePillBg,
            Child = new TextBlock
            {
                Text = book.Format.ToUpperInvariant(),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushWhite
            }
        });

        // Favorite heart indicator (top-right)
        if (book.IsFavorite)
        {
            coverGrid.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8),
                Width = 24, Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = BrushBadgePillBg,
                Child = new FontIcon
                {
                    Glyph = "\uEB52",
                    FontSize = 11,
                    Foreground = BrushFavoriteRed,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
        }

        // Progress strip at bottom of cover
        if (book.CurrentProgress > 0.005)
        {
            coverGrid.Children.Add(new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = Math.Round(book.CurrentProgress * 100.0),
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(6, 0, 6, 6)
            });
        }

        var meta = new StackPanel { Spacing = 2, Width = 156, Margin = new Thickness(2, 8, 2, 0) };
        meta.Children.Add(new TextBlock
        {
            Text = book.Title,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            Foreground = ui.TextPrimary,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        meta.Children.Add(new TextBlock
        {
            Text = book.Author,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = ui.TextSecondary,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        int pctText = (int)Math.Round(book.CurrentProgress * 100.0);
        string statusText = book.IsFinished
            ? $"✓ {L10n.Get("finished")}"
            : (pctText > 0 ? $"{pctText}%" : L10n.Get("unread"));
        if (book.Rating > 0)
            statusText += $"  •  {new string('★', book.Rating)}";
        meta.Children.Add(new TextBlock
        {
            Text = statusText,
            FontSize = 11,
            Foreground = ui.TextTertiary,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var stack = new StackPanel { Children = { coverBorder, meta } };
        var card = new Border
        {
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 12, 14),
            CornerRadius = new CornerRadius(12),
            Background = BrushTransparent,
            Child = stack
        };

        card.PointerEntered += (_, _) =>
            card.Background = GetUiPalette().SubtleHover;
        card.PointerExited += (_, _) =>
            card.Background = BrushTransparent;
        card.Tapped += async (_, _) => await OpenBookInReaderAsync(book);
        AttachLazyBookContextMenu(card, book);

        return card;
    }

    private MenuFlyout BuildBookContextMenu(BookEntryDto book)
    {
        var menu = new MenuFlyout();

        var openItem = new MenuFlyoutItem { Text = L10n.Get("open_book"), Icon = new FontIcon { Glyph = "\uE736" } };
        openItem.Click += async (_, _) => await OpenBookInReaderAsync(book);
        menu.Items.Add(openItem);

        var editItem = new MenuFlyoutItem { Text = L10n.Get("book_details"), Icon = new FontIcon { Glyph = "\uE70F" } };
        editItem.Click += async (_, _) => await OpenBookDetailsDialogAsync(book);
        menu.Items.Add(editItem);

        var exportItem = new MenuFlyoutItem { Text = L10n.Get("export_notes"), Icon = new FontIcon { Glyph = "\uEDE1" } };
        exportItem.Click += async (_, _) => await ExportNotesDialogAsync(book.Id, book.Title);
        menu.Items.Add(exportItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var favItem = new MenuFlyoutItem
        {
            Text = L10n.Get(book.IsFavorite ? "unfavorite" : "favorite"),
            Icon = new FontIcon { Glyph = book.IsFavorite ? "\uEB52" : "\uEB51" }
        };
        favItem.Click += async (_, _) =>
        {
            await CoreBridge.UpdateBookMetaAsync(book.Id, isFavorite: !book.IsFavorite);
            await ReloadLibraryAsync();
        };
        menu.Items.Add(favItem);

        var finItem = new MenuFlyoutItem
        {
            Text = L10n.Get(book.IsFinished ? "mark_unread" : "mark_finished"),
            Icon = new FontIcon { Glyph = "\uE73E" }
        };
        finItem.Click += async (_, _) =>
        {
            await CoreBridge.UpdateBookMetaAsync(book.Id, isFinished: !book.IsFinished);
            await ReloadLibraryAsync();
        };
        menu.Items.Add(finItem);

        if (_library.Collections.Count > 0)
        {
            var colSub = new MenuFlyoutSubItem
            {
                Text = L10n.Get("add_to_collection"),
                Icon = new FontIcon { Glyph = "\uE8B7" }
            };
            foreach (var col in _library.Collections)
            {
                var c = col;
                bool inCol = book.Collections.Contains(c.Id);
                var toggle = new ToggleMenuFlyoutItem { Text = c.Name, IsChecked = inCol };
                toggle.Click += async (_, _) =>
                {
                    await CoreBridge.SetBookCollectionAsync(book.Id, c.Id, !inCol);
                    await ReloadLibraryAsync();
                };
                colSub.Items.Add(toggle);
            }
            menu.Items.Add(colSub);
        }

        menu.Items.Add(new MenuFlyoutSeparator());

        var revealItem = new MenuFlyoutItem { Text = L10n.Get("open_file_location"), Icon = new FontIcon { Glyph = "\uE8DA" } };
        revealItem.Click += (_, _) =>
        {
            try
            {
                if (File.Exists(book.FilePath))
                    Process.Start("explorer.exe", $"/select,\"{book.FilePath}\"");
            }
            catch { }
        };
        menu.Items.Add(revealItem);

        var delItem = new MenuFlyoutItem { Text = L10n.Get("remove_book"), Icon = new SymbolIcon(Symbol.Delete) };
        delItem.Click += async (_, _) =>
        {
            await CoreBridge.RemoveBookAsync(book.Id);
            await ReloadLibraryAsync();
        };
        menu.Items.Add(delItem);

        return menu;
    }

    private static LinearGradientBrush PickCoverPlaceholderBrush(string id)
    {
        int hash = id.GetHashCode(StringComparison.Ordinal) & 0x7FFFFFFF;
        return CoverPlaceholderBrushes[hash % CoverPlaceholderBrushes.Length];
    }

    private async Task OpenBookDetailsDialogAsync(BookEntryDto book)
    {
        if (_dialogOpen) return;
        _dialogOpen = true;
        try
        {
            int selectedRating = book.Rating;
            string? pickedCoverPath = null;

            var scroll = new ScrollViewer { MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var stack = new StackPanel { Spacing = 10, MinWidth = 440, Padding = new Thickness(0, 0, 8, 0) };

            // Top summary + cover picker
            var topGrid = new Grid { ColumnSpacing = 14 };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var covImg = new Image
            {
                Source = (!string.IsNullOrWhiteSpace(book.CoverPath) && File.Exists(book.CoverPath))
                    ? LoadBoundedImage(book.CoverPath, 68)
                    : GetCachedAssetLogo("ms-appx:///Assets/Store/Square150x150Logo.png", 48),
                Stretch = (!string.IsNullOrWhiteSpace(book.CoverPath) && File.Exists(book.CoverPath)) ? Stretch.UniformToFill : Stretch.Uniform,
                Width = 68, Height = 98
            };
            var ui = GetUiPalette();
            var covBorder = new Border
            {
                Width = 68, Height = 98,
                CornerRadius = new CornerRadius(6),
                Background = ui.SubtleBg,
                BorderBrush = ui.CardBorder,
                BorderThickness = new Thickness(1),
                Child = covImg
            };
            Grid.SetColumn(covBorder, 0);
            topGrid.Children.Add(covBorder);

            var topInfo = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            int hlCount = _library.Highlights.Count(h => h.BookId == book.Id);
            int bmCount = _library.Bookmarks.Count(b => b.BookId == book.Id);
            topInfo.Children.Add(new TextBlock
            {
                Text = $"{book.Format.ToUpperInvariant()}  •  {FormatFileSize(book.FileSizeBytes)}  •  {FormatDuration(book.ReadingSeconds)}",
                FontSize = 12,
                Foreground = ui.TextSecondary
            });
            topInfo.Children.Add(new TextBlock
            {
                Text = $"{L10n.Get("highlights")}: {hlCount}  •  {L10n.Get("bookmarks")}: {bmCount}",
                FontSize = 12,
                Foreground = ui.TextTertiary
            });

            var changeCovBtn = new Button { Content = L10n.Get("change_cover"), Height = 30, CornerRadius = new CornerRadius(6), FontSize = 12 };
            changeCovBtn.Click += async (_, _) =>
            {
                try
                {
                    var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
                    picker.FileTypeFilter.Add(".png");
                    picker.FileTypeFilter.Add(".jpg");
                    picker.FileTypeFilter.Add(".jpeg");
                    picker.FileTypeFilter.Add(".webp");
                    InitializeWithWindow.Initialize(picker, _hwnd);
                    var f = await picker.PickSingleFileAsync();
                    if (f is not null)
                    {
                        pickedCoverPath = f.Path;
                        covImg.Source = LoadBoundedImage(f.Path, 68);
                        covImg.Stretch = Stretch.UniformToFill;
                    }
                }
                catch { }
            };
            topInfo.Children.Add(changeCovBtn);
            Grid.SetColumn(topInfo, 1);
            topGrid.Children.Add(topInfo);
            stack.Children.Add(topGrid);

            var titleBox = new TextBox { Header = L10n.Get("meta_title"), Text = book.Title };
            var authorBox = new TextBox { Header = L10n.Get("meta_author"), Text = book.Author };
            stack.Children.Add(titleBox);
            stack.Children.Add(authorBox);

            // Series & Volume row
            var seriesRow = new Grid { ColumnSpacing = 10 };
            seriesRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            seriesRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var seriesBox = new TextBox { Header = L10n.Get("meta_series"), Text = book.Series };
            var seriesIdxBox = new TextBox
            {
                Header = "#",
                PlaceholderText = "1",
                Text = book.SeriesIndex.HasValue ? book.SeriesIndex.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : string.Empty
            };
            Grid.SetColumn(seriesBox, 0);
            Grid.SetColumn(seriesIdxBox, 1);
            seriesRow.Children.Add(seriesBox);
            seriesRow.Children.Add(seriesIdxBox);
            stack.Children.Add(seriesRow);

            // Rating stars selector
            var ratingStack = new StackPanel { Spacing = 4 };
            ratingStack.Children.Add(new TextBlock { Text = L10n.Get("meta_rating"), FontSize = 12 });
            var starsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var starBtns = new List<Button>();
            void RefreshStars()
            {
                for (int i = 0; i < starBtns.Count; i++)
                {
                    bool filled = (i + 1) <= selectedRating;
                    starBtns[i].Content = new FontIcon
                    {
                        Glyph = filled ? "\uE735" : "\uE734",
                        FontSize = 15,
                        Foreground = filled
                            ? BrushStarGold
                            : ui.TextTertiary
                    };
                }
            }
            for (int s = 1; s <= 5; s++)
            {
                int val = s;
                var sb = new Button { Width = 32, Height = 30, Padding = new Thickness(0), CornerRadius = new CornerRadius(6), Background = BrushTransparent, BorderThickness = new Thickness(0) };
                sb.Click += (_, _) =>
                {
                    selectedRating = selectedRating == val ? 0 : val;
                    RefreshStars();
                };
                starBtns.Add(sb);
                starsRow.Children.Add(sb);
            }
            RefreshStars();
            ratingStack.Children.Add(starsRow);
            stack.Children.Add(ratingStack);

            // Publisher & Language row
            var pubRow = new Grid { ColumnSpacing = 10 };
            pubRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            pubRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var pubBox = new TextBox { Header = L10n.Get("meta_publisher"), Text = book.Publisher };
            var langBox = new TextBox { Header = L10n.Get("language"), Text = book.Language };
            Grid.SetColumn(pubBox, 0);
            Grid.SetColumn(langBox, 1);
            pubRow.Children.Add(pubBox);
            pubRow.Children.Add(langBox);
            stack.Children.Add(pubRow);

            var tagsBox = new TextBox
            {
                Header = L10n.Get("meta_tags"),
                PlaceholderText = "sci-fi, favorites, 2026",
                Text = string.Join(", ", book.Tags)
            };
            stack.Children.Add(tagsBox);

            var descBox = new TextBox
            {
                Header = L10n.Get("meta_description"),
                Text = book.Description,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 76
            };
            stack.Children.Add(descBox);

            scroll.Content = stack;
            var dlg = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = EffectiveElementTheme,
                Title = L10n.Get("book_details"),
                Content = scroll,
                PrimaryButtonText = L10n.Get("save"),
                CloseButtonText = L10n.Get("cancel"),
                DefaultButton = ContentDialogButton.Primary
            };

            var res = await dlg.ShowAsync();
            if (res == ContentDialogResult.Primary)
            {
                double? parsedIdx = double.TryParse(seriesIdxBox.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)
                    ? v
                    : null;
                var (updated, err) = await CoreBridge.UpdateBookDetailsAsync(
                    book.Id,
                    titleBox.Text.Trim(),
                    authorBox.Text.Trim(),
                    pubBox.Text.Trim(),
                    langBox.Text.Trim(),
                    descBox.Text.Trim(),
                    seriesBox.Text.Trim(),
                    parsedIdx,
                    selectedRating,
                    tagsBox.Text,
                    pickedCoverPath);
                if (updated is not null)
                {
                    if (!string.IsNullOrWhiteSpace(pickedCoverPath))
                    {
                        CoverImageCache.Clear();
                    }
                    await ReloadLibraryAsync();
                    ShowToast(L10n.Get("saved_toast"), InfoBarSeverity.Success, 1800);
                }
                else if (!string.IsNullOrWhiteSpace(err))
                {
                    ShowToast(err, InfoBarSeverity.Error);
                }
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private static void ClearReaderImageCache()
    {
        ReaderImageCache.Clear();
    }

    private static BitmapImage LoadBoundedImage(string filePath, int decodeWidth, bool isReaderImage = false)
    {
        int clampedWidth = isReaderImage
            ? Math.Clamp(decodeWidth, 240, 1800)
            : Math.Clamp(decodeWidth, 40, 200);

        long ticks = 0;
        try { ticks = File.GetLastWriteTimeUtc(filePath).Ticks; } catch { }
        string key = $"{filePath}|{clampedWidth}|{ticks}";

        var cache = isReaderImage ? ReaderImageCache : CoverImageCache;
        if (cache.TryGet(key, out var cached))
            return cached;

        var bmp = new BitmapImage
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = clampedWidth,
            UriSource = new Uri(filePath)
        };

        cache.Put(key, bmp);
        return bmp;
    }

    private async void ContinueResumeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_continueBook is not null)
            await OpenBookInReaderAsync(_continueBook);
    }

    private async void AddBooksButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add(".epub");
            picker.FileTypeFilter.Add(".pdf");
            picker.FileTypeFilter.Add(".cbz");
            InitializeWithWindow.Initialize(picker, _hwnd);

            var files = await picker.PickMultipleFilesAsync();
            if (files is null || files.Count == 0) return;

            int imported = 0;
            BookEntryDto? lastImported = null;
            foreach (var f in files)
            {
                var (book, _) = await CoreBridge.ImportBookAsync(f.Path);
                if (book is not null)
                {
                    imported++;
                    lastImported = book;
                }
            }
            if (imported > 0)
            {
                await ReloadLibraryAsync();
                ShowToast($"{L10n.Get("imported_toast")} ({imported})", InfoBarSeverity.Success);
                if (imported == 1 && lastImported is not null && _library.Books.Count == 1)
                    await OpenBookInReaderAsync(lastImported);
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }

    private async void ScanFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary
            };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, _hwnd);

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;

            var (res, err) = await CoreBridge.ImportFolderAsync(folder.Path);
            if (res is not null)
            {
                await ReloadLibraryAsync();
                ShowToast($"{L10n.Get("folder_scanned")}: +{res.Imported.Count}", InfoBarSeverity.Success);
            }
            else if (!string.IsNullOrWhiteSpace(err))
            {
                ShowToast(err, InfoBarSeverity.Error);
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            int imported = 0;
            foreach (var item in items)
            {
                if (item is StorageFolder folder)
                {
                    var (res, _) = await CoreBridge.ImportFolderAsync(folder.Path);
                    if (res is not null) imported += res.Imported.Count;
                }
                else if (item is StorageFile file)
                {
                    var ext = Path.GetExtension(file.Path).ToLowerInvariant();
                    if (ext is ".epub" or ".pdf" or ".cbz")
                    {
                        var (book, _) = await CoreBridge.ImportBookAsync(file.Path);
                        if (book is not null) imported++;
                    }
                }
            }
            if (imported > 0)
            {
                await ReloadLibraryAsync();
                ShowToast($"{L10n.Get("imported_toast")} (+{imported})", InfoBarSeverity.Success);
            }
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }
}
