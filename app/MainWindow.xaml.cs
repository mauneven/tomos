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

    private const int MaxCoverCacheEntries = 96;
    private const int MaxReaderImageCacheEntries = 12;
    private static readonly Dictionary<string, BitmapImage> CoverImageCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> CoverImageCacheOrder = new();
    private static readonly Dictionary<string, BitmapImage> ReaderImageCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> ReaderImageCacheOrder = new();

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

        // Defer library load & startup working-set trim until AFTER first frame paints!
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
        {
            if (_isWindowClosed) return;
            _ = LoadLibraryAndInitAsync();
        });
        _ = Task.Run(async () =>
        {
            await Task.Delay(3500);
            if (!_isWindowClosed)
                MemoryHelper.TrimMemory(aggressive: true);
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
        _toastCts?.Cancel();
        _searchDebounceCts?.Cancel();
        SaveActiveReadingProgressSync(blocking: true);
        DisposeReaderState();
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

        ContinueSectionLabel.Text = L10n.Get("continue_reading").ToUpperInvariant();
        ContinueResumeLabel.Text = L10n.Get("resume");

        FilterAllBtn.Content = L10n.Get("filter_all");
        FilterEpubBtn.Content = L10n.Get("filter_epub");
        FilterPdfBtn.Content = L10n.Get("filter_pdf");
        FilterCbzBtn.Content = L10n.Get("filter_cbz");

        EmptyLibraryTitle.Text = L10n.Get("empty_library_title");
        EmptyLibraryDesc.Text = L10n.Get("empty_library_desc");
        EmptyAddBooksLabel.Text = L10n.Get("add_books");
        EmptyScanFolderLabel.Text = L10n.Get("scan_folder");

        ReaderBackLabel.Text = L10n.Get("nav_library");
        BookSearchInput.PlaceholderText = L10n.Get("search_book_placeholder");
        ToolTipService.SetToolTip(ReaderTocBtn, L10n.Get("toc"));
        ToolTipService.SetToolTip(ReaderSearchBtn, L10n.Get("search_in_book"));
        ToolTipService.SetToolTip(ReaderQuickBookmarkBtn, L10n.Get("add_bookmark"));
        ToolTipService.SetToolTip(ReaderBookmarksBtn, L10n.Get("bookmarks"));
        ToolTipService.SetToolTip(ReaderHighlightsBtn, L10n.Get("highlights"));
        ToolTipService.SetToolTip(ReaderAppearanceBtn, L10n.Get("appearance"));
        ToolTipService.SetToolTip(ReaderFullscreenBtn, L10n.Get("fullscreen"));
        ToolTipService.SetToolTip(ReaderExportNotesBtn, L10n.Get("export_notes"));
        ToolTipService.SetToolTip(ReaderGoToBtn, L10n.Get("go_to_position"));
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
        await ReloadLibraryAsync();

        // If launched by double-clicking an .epub/.pdf/.cbz file, import & open it directly!
        if (!string.IsNullOrWhiteSpace(App.InitialOpenFilePath) && File.Exists(App.InitialOpenFilePath))
        {
            var (book, err) = await CoreBridge.ImportBookAsync(App.InitialOpenFilePath);
            if (book is not null)
            {
                await ReloadLibraryAsync();
                await OpenBookInReaderAsync(book);
            }
            else if (!string.IsNullOrWhiteSpace(err))
            {
                ShowToast(err, InfoBarSeverity.Error);
            }
        }
    }

    private async Task ReloadLibraryAsync()
    {
        var (state, err) = await CoreBridge.GetLibraryAsync();
        if (_isWindowClosed) return;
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
        _toastCts?.Cancel();
        _toastCts = new CancellationTokenSource();
        var token = _toastCts.Token;

        ToastBar.Message = message;
        ToastBar.Severity = severity;
        ToastBar.IsOpen = true;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(durationMs, token);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested)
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
        _activeSection = section;
        UpdateNavAndFilterVisuals();

        if (section == "settings")
        {
            LibraryPageGrid.Visibility = Visibility.Collapsed;
            SettingsScrollViewer.Visibility = Visibility.Visible;
            RenderSettingsPage();
        }
        else
        {
            SettingsScrollViewer.Visibility = Visibility.Collapsed;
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
            ContinueHeroCard.Visibility = Visibility.Visible;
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
                ContinueCoverImage.Source = LoadBoundedImage(_continueBook.CoverPath, 220);
                ContinueCoverPlaceholder.Visibility = Visibility.Collapsed;
            }
            else
            {
                ContinueCoverImage.Source = null;
                ContinueCoverPlaceholder.Visibility = Visibility.Visible;
            }
        }
        else
        {
            ContinueHeroCard.Visibility = Visibility.Collapsed;
        }

        BooksGridView.Items.Clear();
        BooksListPanel.Children.Clear();
        if (list.Count == 0)
        {
            BooksGridView.Visibility = Visibility.Collapsed;
            BooksListPanel.Visibility = Visibility.Collapsed;
            EmptyLibraryState.Visibility = Visibility.Visible;
            EmptyLibraryTitle.Text = _library.Books.Count == 0 ? L10n.Get("empty_library_title") : headerTitle;
            EmptyLibraryDesc.Text = _library.Books.Count == 0 ? L10n.Get("empty_library_desc") : L10n.Get("empty_section");
            return;
        }

        EmptyLibraryState.Visibility = Visibility.Collapsed;
        if (_viewMode == "list")
        {
            BooksGridView.Visibility = Visibility.Collapsed;
            BooksListPanel.Visibility = Visibility.Visible;
            foreach (var book in list)
                BooksListPanel.Children.Add(BuildBookListRow(book));
        }
        else
        {
            BooksListPanel.Visibility = Visibility.Collapsed;
            BooksGridView.Visibility = Visibility.Visible;
            foreach (var book in list)
                BooksGridView.Items.Add(BuildBookCard(book));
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

    private Border BuildBookListRow(BookEntryDto book)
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
            thumb.Child = new Image { Source = LoadBoundedImage(book.CoverPath, 110), Stretch = Stretch.UniformToFill };
        }
        else
        {
            thumb.Child = new Image
            {
                Source = new BitmapImage(new Uri("ms-appx:///Assets/Store/Square150x150Logo.png")),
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
                Foreground = new SolidColorBrush(Color.FromArgb(255, 232, 82, 102)),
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
        rowCard.ContextFlyout = BuildBookContextMenu(book);
        return rowCard;
    }

    private Border BuildBookCard(BookEntryDto book)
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
            coverGrid.Children.Add(new Image
            {
                Source = LoadBoundedImage(book.CoverPath, 320),
                Stretch = Stretch.UniformToFill
            });
        }
        else
        {
            // Editorial hardcover placeholder with the crisp new Tomos emblem
            var palette = PickCoverPalette(book.Id);
            coverBorder.Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = palette.A, Offset = 0.0 },
                    new GradientStop { Color = palette.B, Offset = 1.0 }
                }
            };
            var typo = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(14),
                Spacing = 8
            };
            typo.Children.Add(new Image
            {
                Source = new BitmapImage(new Uri("ms-appx:///Assets/Store/Square150x150Logo.png")),
                Width = 34,
                Height = 34,
                Opacity = 0.9,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            typo.Children.Add(new TextBlock
            {
                Text = book.Title,
                FontFamily = new FontFamily("Georgia"),
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Colors.White),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 4,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            typo.Children.Add(new TextBlock
            {
                Text = book.Author,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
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
            Background = new SolidColorBrush(Color.FromArgb(196, 16, 16, 22)),
            Child = new TextBlock
            {
                Text = book.Format.ToUpperInvariant(),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Colors.White)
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
                Background = new SolidColorBrush(Color.FromArgb(196, 16, 16, 22)),
                Child = new FontIcon
                {
                    Glyph = "\uEB52",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 232, 82, 102)),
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
        card.ContextFlyout = BuildBookContextMenu(book);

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

    private static (Color A, Color B) PickCoverPalette(string id)
    {
        int hash = Math.Abs(id.GetHashCode(StringComparison.Ordinal));
        var palettes = new (Color, Color)[]
        {
            (Color.FromArgb(255, 138, 62, 46),  Color.FromArgb(255, 62, 26, 22)),
            (Color.FromArgb(255, 42, 86, 118),  Color.FromArgb(255, 20, 42, 66)),
            (Color.FromArgb(255, 48, 102, 78),  Color.FromArgb(255, 22, 52, 42)),
            (Color.FromArgb(255, 96, 62, 126),  Color.FromArgb(255, 46, 26, 68)),
            (Color.FromArgb(255, 146, 98, 42),  Color.FromArgb(255, 76, 46, 18)),
            (Color.FromArgb(255, 64, 74, 92),   Color.FromArgb(255, 30, 36, 48)),
        };
        return palettes[hash % palettes.Length];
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
                    ? LoadBoundedImage(book.CoverPath, 200)
                    : new BitmapImage(new Uri("ms-appx:///Assets/Store/Square150x150Logo.png")),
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
                        covImg.Source = LoadBoundedImage(f.Path, 200);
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
                            ? new SolidColorBrush(Color.FromArgb(255, 245, 180, 50))
                            : ui.TextTertiary
                    };
                }
            }
            for (int s = 1; s <= 5; s++)
            {
                int val = s;
                var sb = new Button { Width = 32, Height = 30, Padding = new Thickness(0), CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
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
                        CoverImageCacheOrder.Clear();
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
        ReaderImageCacheOrder.Clear();
    }

    private static BitmapImage LoadBoundedImage(string filePath, int decodeWidth, bool isReaderImage = false)
    {
        int clampedWidth = isReaderImage
            ? Math.Clamp(decodeWidth, 240, 2200)
            : Math.Clamp(decodeWidth, 64, 320);

        long ticks = 0;
        try { ticks = File.GetLastWriteTimeUtc(filePath).Ticks; } catch { }
        string key = $"{filePath}|{clampedWidth}|{ticks}";

        var cache = isReaderImage ? ReaderImageCache : CoverImageCache;
        var order = isReaderImage ? ReaderImageCacheOrder : CoverImageCacheOrder;
        int maxEntries = isReaderImage ? MaxReaderImageCacheEntries : MaxCoverCacheEntries;

        if (cache.TryGetValue(key, out var cached))
            return cached;

        var bmp = new BitmapImage
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = clampedWidth
        };
        bmp.UriSource = new Uri(filePath);

        while (cache.Count >= maxEntries && order.Count > 0)
        {
            var oldest = order.Dequeue();
            cache.Remove(oldest);
        }
        cache[key] = bmp;
        order.Enqueue(key);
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
