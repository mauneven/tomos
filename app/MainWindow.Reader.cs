using Microsoft.UI;
using Microsoft.UI.Dispatching;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Collections.Concurrent;
using System.IO;
using Windows.ApplicationModel.DataTransfer;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using WinRT.Interop;

namespace Tomos;

public sealed partial class MainWindow
{
    private bool _isReaderOpen;
    private bool _isReaderContentReady;
    private bool _isFullscreen;
    private BookEntryDto? _activeBook;
    private List<TocItemDto> _activeToc = new();
    private ChapterContentDto? _activeChapter;
    private PdfDocument? _activePdf;
    private int _currentUnit;
    private int _totalUnits;
    private double _readerZoom = 1.0;
    private double _currentScrollRatio;
    private double _currentScrollOffset;
    private bool _isRestoringScroll;
    private bool _isImmersiveBarsHidden;
    private string _activeDrawerMode = "none"; // "none" | "toc" | "search" | "bookmarks" | "highlights"
    private bool _suppressReaderSlider;
    private DateTime _readingSessionStartUtc;
    private long _readerLoadGen;
    private int _pdfCoverGenRunning;
    private CancellationTokenSource? _scrollSaveCts;
    private CancellationTokenSource? _sliderJumpCts;
    private CancellationTokenSource? _pdfPrefetchCts;
    private readonly object _pdfPrefetchLock = new();
    private int _prefetchedPdfPageIdx = -1;
    private uint _prefetchedPdfRenderW;
    private byte[]? _prefetchedPdfPngBytes;
    private readonly ConcurrentDictionary<(string BookId, int Chapter), ChapterContentDto> _epubChapterCache = new();

    private static readonly SolidColorBrush BrushHlYellow = new(Color.FromArgb(72, 242, 196, 62));
    private static readonly SolidColorBrush BrushHlMint = new(Color.FromArgb(64, 52, 199, 134));
    private static readonly SolidColorBrush BrushHlSky = new(Color.FromArgb(64, 56, 158, 240));
    private static readonly SolidColorBrush BrushHlRose = new(Color.FromArgb(64, 232, 86, 128));

    private double GetWindowDpiScale()
    {
        uint dpi = 96;
        try { dpi = GetDpiForWindow(_hwnd); } catch { }
        return Math.Clamp(dpi / 96.0, 1.0, 2.5);
    }

    private void ClearPdfPrefetch()
    {
        _pdfPrefetchCts?.Cancel();
        _pdfPrefetchCts?.Dispose();
        _pdfPrefetchCts = null;
        lock (_pdfPrefetchLock)
        {
            _prefetchedPdfPageIdx = -1;
            _prefetchedPdfRenderW = 0;
            _prefetchedPdfPngBytes = null;
        }
    }

    private byte[]? TryTakePrefetchedPdfPage(int pageIdx, uint renderW)
    {
        lock (_pdfPrefetchLock)
        {
            if (_prefetchedPdfPageIdx == pageIdx && _prefetchedPdfRenderW == renderW && _prefetchedPdfPngBytes is not null)
            {
                var bytes = _prefetchedPdfPngBytes;
                _prefetchedPdfPageIdx = -1;
                _prefetchedPdfRenderW = 0;
                _prefetchedPdfPngBytes = null;
                return bytes;
            }
        }
        return null;
    }

    private void PrefetchNextPdfPage(int nextPageIdx, uint renderW, long gen)
    {
        if (_activePdf is null || nextPageIdx < 0 || nextPageIdx >= (int)_activePdf.PageCount) return;
        _pdfPrefetchCts?.Cancel();
        _pdfPrefetchCts?.Dispose();
        _pdfPrefetchCts = new CancellationTokenSource();
        var token = _pdfPrefetchCts.Token;
        var pdf = _activePdf;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, token);
                if (token.IsCancellationRequested || _isWindowClosed || !_isReaderOpen || gen != _readerLoadGen) return;
                using var page = pdf.GetPage((uint)nextPageIdx);
                using var ms = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(ms, new PdfPageRenderOptions { DestinationWidth = renderW });
                if (token.IsCancellationRequested || _isWindowClosed || !_isReaderOpen || gen != _readerLoadGen) return;
                ms.Seek(0);
                var len = (int)ms.Size;
                if (len <= 0 || len > 16 * 1024 * 1024) return;
                var buf = new byte[len];
                using var net = ms.AsStreamForRead();
                int read = 0;
                while (read < len)
                {
                    int n = await net.ReadAsync(buf.AsMemory(read, len - read), token);
                    if (n == 0) break;
                    read += n;
                }
                if (read == len && !token.IsCancellationRequested && gen == _readerLoadGen)
                {
                    lock (_pdfPrefetchLock)
                    {
                        _prefetchedPdfPageIdx = nextPageIdx;
                        _prefetchedPdfRenderW = renderW;
                        _prefetchedPdfPngBytes = buf;
                    }
                }
            }
            catch { }
        });
    }

    private async Task OpenBookInReaderAsync(BookEntryDto book)
    {
        if (!File.Exists(book.FilePath))
        {
            ShowToast($"File missing: {book.FilePath}", InfoBarSeverity.Error);
            return;
        }

        SaveActiveReadingProgressSync();
        DisposeReaderState();

        // Always fetch freshest book record from _library in case progress updated
        var fresh = _library.Books.FirstOrDefault(b => b.Id == book.Id) ?? book;

        EnsureReaderOverlayLoaded();

        _activeBook = fresh;
        _isReaderOpen = true;
        _isReaderContentReady = false;
        _isImmersiveBarsHidden = false;
        ReaderTopBar.Visibility = Visibility.Visible;
        ReaderBottomBar.Visibility = Visibility.Visible;
        ReaderTopBarRow.Height = new GridLength(44);
        _currentUnit = Math.Max(0, fresh.CurrentUnit);
        _totalUnits = Math.Max(0, fresh.TotalUnits);
        _currentScrollRatio = double.IsFinite(fresh.ScrollRatio) ? Math.Clamp(fresh.ScrollRatio, 0.0, 1.0) : 0.0;
        _currentScrollOffset = double.IsFinite(fresh.ScrollOffset) ? Math.Max(0.0, fresh.ScrollOffset) : 0.0;
        _readerZoom = (fresh.ReaderZoom > 0.1 && double.IsFinite(fresh.ReaderZoom)) ? Math.Clamp(fresh.ReaderZoom, 0.5, 2.5) : 1.0;
        _activeToc = new();
        _activeChapter = null;
        _readingSessionStartUtc = DateTime.UtcNow;

        ReaderBookTitleText.Text = fresh.Title;
        ReaderSubtitleText.Text = fresh.Author;
        ReaderOverlay!.Visibility = Visibility.Visible;
        LibraryShellGrid.Visibility = Visibility.Collapsed;
        SetTitleBar(ReaderDragRegion);

        bool isEpub = fresh.Format == "epub";
        bool isPdf = fresh.Format == "pdf";
        bool isCbz = fresh.Format == "cbz";

        if (isEpub) EnsureEpubCanvasLoaded();
        else if (isPdf) EnsurePdfCanvasLoaded();
        else if (isCbz) EnsureMangaCanvasLoaded();

        ApplyReaderPaperTheme();
        SetReaderDrawer("none");

        if (EpubScrollViewer is not null) EpubScrollViewer.Visibility = isEpub ? Visibility.Visible : Visibility.Collapsed;
        if (PdfReaderContainer is not null) PdfReaderContainer.Visibility = isPdf ? Visibility.Visible : Visibility.Collapsed;
        if (MangaReaderContainer is not null) MangaReaderContainer.Visibility = isCbz ? Visibility.Visible : Visibility.Collapsed;
        ReaderZoomPanel.Visibility = (isPdf || isCbz) ? Visibility.Visible : Visibility.Collapsed;
        ReaderTocBtn.Visibility = isEpub ? Visibility.Visible : Visibility.Collapsed;
        ReaderSearchBtn.Visibility = isEpub ? Visibility.Visible : Visibility.Collapsed;
        ReaderHighlightsBtn.Visibility = isEpub ? Visibility.Visible : Visibility.Collapsed;
        ReaderZoomText.Text = $"{Math.Round(_readerZoom * 100)}%";

        ReaderProgressRing.IsActive = true;
        ReaderProgressRing.Visibility = Visibility.Visible;

        try
        {
            double savedRatio = _currentScrollRatio;
            if (isEpub)
            {
                var (toc, _) = await CoreBridge.GetEpubTocAsync(fresh.FilePath);
                if (toc is not null) _activeToc = toc;
                await LoadEpubChapterAsync(_currentUnit, restoreScrollRatio: savedRatio);
            }
            else if (isPdf)
            {
                var storageFile = await StorageFile.GetFileFromPathAsync(fresh.FilePath);
                _activePdf = await PdfDocument.LoadFromFileAsync(storageFile);
                _totalUnits = (int)_activePdf.PageCount;
                if (_currentUnit >= _totalUnits) _currentUnit = Math.Max(0, _totalUnits - 1);

                // Persist page count & generate cached PDF cover if missing
                if (fresh.TotalUnits != _totalUnits || string.IsNullOrWhiteSpace(fresh.CoverPath))
                {
                    var covPath = await EnsurePdfCoverAsync(fresh, _activePdf);
                    await CoreBridge.UpdateBookMetaAsync(fresh.Id, coverPath: covPath, totalUnits: _totalUnits);
                }
                _isReaderContentReady = true;
                await RenderPdfViewAsync(restoreScrollRatio: savedRatio);
            }
            else if (isCbz)
            {
                _isReaderContentReady = true;
                await RenderMangaViewAsync(restoreScrollRatio: savedRatio);
            }
        }
        catch (Exception ex)
        {
            App.LogDiagnostic($"OpenBookInReader error: {ex}");
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            ReaderProgressRing.IsActive = false;
            ReaderProgressRing.Visibility = Visibility.Collapsed;
        }
    }

    private async Task<string?> EnsurePdfCoverAsync(BookEntryDto book, PdfDocument pdf)
    {
        if (pdf.PageCount == 0) return book.CoverPath;
        try
        {
            var dataDir = await CoreBridge.GetDataDirAsync();
            var coversDir = Path.Combine(dataDir, "covers");
            Directory.CreateDirectory(coversDir);
            var outPath = Path.Combine(coversDir, $"{book.Id}.png");
            if (File.Exists(outPath)) return outPath;

            using var page = pdf.GetPage(0);
            var renderOpts = new PdfPageRenderOptions { DestinationWidth = 360 };
            using var ms = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(ms, renderOpts);
            ms.Seek(0);
            using var netStream = ms.AsStreamForRead();
            using var fs = File.Create(outPath);
            await netStream.CopyToAsync(fs);
            return outPath;
        }
        catch
        {
            return book.CoverPath;
        }
    }

    private async Task GenerateMissingPdfCoversAsync()
    {
        if (_isWindowClosed) return;
        if (Interlocked.CompareExchange(ref _pdfCoverGenRunning, 1, 0) != 0) return;

        try
        {
            await Task.Delay(500);
            if (_isWindowClosed) return;

            var pending = _library.Books
                .Where(b => b.Format == "pdf" && (string.IsNullOrWhiteSpace(b.CoverPath) || !File.Exists(b.CoverPath)) && File.Exists(b.FilePath))
                .Take(6)
                .ToList();
            if (pending.Count == 0) return;

            bool changed = false;
            foreach (var b in pending)
            {
                if (_isWindowClosed) break;
                try
                {
                    var sf = await StorageFile.GetFileFromPathAsync(b.FilePath);
                    var pdf = await PdfDocument.LoadFromFileAsync(sf);
                    var cov = await EnsurePdfCoverAsync(b, pdf);
                    await CoreBridge.UpdateBookMetaAsync(b.Id, coverPath: cov, totalUnits: (int)pdf.PageCount);
                    changed = true;
                }
                catch { }
            }
            if (changed && !_isReaderOpen && !_isWindowClosed)
            {
                var (state, _) = await CoreBridge.GetLibraryAsync();
                if (state is not null && !_isWindowClosed)
                {
                    _library = state;
                    RenderBookshelf();
                }
            }
        }
        finally
        {
            Volatile.Write(ref _pdfCoverGenRunning, 0);
        }
    }

    private void DisposeReaderState()
    {
        _scrollSaveCts?.Cancel();
        _sliderJumpCts?.Cancel();
        ClearPdfPrefetch();
        _isReaderContentReady = false;
        _activePdf = null;
        _activeChapter = null;
        _epubChapterCache.Clear();
        ClearReaderImageCache();
        CoreBridge.ReleaseReaderCaches();

        if (PdfReaderContainer is not null && PdfPagesHost.Children.Count > 0)
        {
            MemoryHelper.DetachImagesRecursive(PdfPagesHost);
            PdfPagesHost.Children.Clear();
        }
        if (MangaReaderContainer is not null && MangaPagesHost.Children.Count > 0)
        {
            MemoryHelper.DetachImagesRecursive(MangaPagesHost);
            MangaPagesHost.Children.Clear();
        }
        if (EpubScrollViewer is not null && EpubBlocksPanel.Children.Count > 0)
        {
            MemoryHelper.DetachImagesRecursive(EpubBlocksPanel);
            EpubBlocksPanel.Children.Clear();
        }
        if (ReaderDrawerBorder is not null && ReaderDrawerListPanel.Children.Count > 0)
        {
            ReaderDrawerListPanel.Children.Clear();
        }
    }

    internal async void ReaderBackBtn_Click(object sender, RoutedEventArgs e)
    {
        await CloseReaderAsync();
    }

    private async Task CloseReaderAsync()
    {
        if (!_isReaderOpen) return;
        if (_isFullscreen) ToggleFullscreen(false);
        SaveActiveReadingProgressSync(blocking: true);
        DisposeReaderState();

        _isReaderOpen = false;
        _activeBook = null;
        if (ReaderOverlay is not null)
            ReaderOverlay.Visibility = Visibility.Collapsed;
        LibraryShellGrid.Visibility = Visibility.Visible;
        SetTitleBar(TitleBarDragRegion);
        SyncTitleBarColors(AppWindow, IsAppDarkTheme);

        await ReloadLibraryAsync();
        MemoryHelper.TrimMemory(aggressive: true);
    }

    private double ComputeExactBookProgress()
    {
        int safeTotal = Math.Max(1, _totalUnits);
        if (_activeBook?.Format == "epub")
        {
            // Smooth intra-chapter progress across the entire book!
            double exact = (_currentUnit + Math.Clamp(_currentScrollRatio, 0.0, 1.0)) / safeTotal;
            return Math.Clamp(exact, 0.0, 1.0);
        }
        if (safeTotal <= 1) return Math.Max(0.05, Math.Clamp(_currentScrollRatio, 0.0, 1.0));
        double pageBase = (_currentUnit + Math.Clamp(_currentScrollRatio, 0.0, 0.99) * 0.99) / safeTotal;
        if (_currentUnit >= safeTotal - 1) return Math.Max(0.99, pageBase);
        return Math.Clamp(pageBase, 0.0, 1.0);
    }

    private void SaveActiveReadingProgressSync(bool blocking = false)
    {
        if (!_isReaderOpen || !_isReaderContentReady || _activeBook is null) return;
        _scrollSaveCts?.Cancel();
        CaptureCurrentScrollMetrics();

        double progress = ComputeExactBookProgress();
        ulong secs = (ulong)Math.Max(0, (DateTime.UtcNow - _readingSessionStartUtc).TotalSeconds);
        _readingSessionStartUtc = DateTime.UtcNow;
        var id = _activeBook.Id;
        int unit = _currentUnit;
        int total = _totalUnits;
        double ratio = _currentScrollRatio;
        double offset = _currentScrollOffset;
        double zoom = _readerZoom;

        if (blocking)
        {
            CoreBridge.UpdateProgressExactBlocking(id, unit, total, progress, ratio, offset, zoom, secs);
        }
        else
        {
            _ = CoreBridge.UpdateProgressExactAsync(id, unit, total, progress, ratio, offset, zoom, secs);
        }
    }

    private void ScheduleDebouncedScrollSave()
    {
        if (!_isReaderOpen || _activeBook is null || _isRestoringScroll) return;
        _scrollSaveCts?.Cancel();
        _scrollSaveCts = new CancellationTokenSource();
        var token = _scrollSaveCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, token);
                if (token.IsCancellationRequested) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested && _isReaderOpen && _activeBook is not null)
                        SaveActiveReadingProgressSync(blocking: false);
                });
            }
            catch { }
        });
    }

    private ScrollViewer? GetActiveReaderScrollViewer() => _activeBook?.Format switch
    {
        "epub" => EpubScrollViewer,
        "pdf" => PdfScrollViewer,
        "cbz" => MangaScrollViewer,
        _ => null
    };

    private void CaptureCurrentScrollMetrics()
    {
        if (_isRestoringScroll) return;
        var sv = GetActiveReaderScrollViewer();
        if (sv is null) return;
        if (sv.ScrollableHeight > 1.0)
        {
            _currentScrollOffset = Math.Max(0.0, sv.VerticalOffset);
            _currentScrollRatio = Math.Clamp(sv.VerticalOffset / sv.ScrollableHeight, 0.0, 1.0);
        }
    }

    private void RestoreScrollPositionAsync(ScrollViewer sv, double targetRatio)
    {
        double clamped = double.IsFinite(targetRatio) ? Math.Clamp(targetRatio, 0.0, 1.0) : 0.0;
        _currentScrollRatio = clamped;
        _isRestoringScroll = true;

        void ApplyOnce()
        {
            try
            {
                sv.UpdateLayout();
                double maxH = sv.ScrollableHeight;
                double y = maxH > 1.0 ? Math.Clamp(clamped * maxH, 0.0, maxH) : 0.0;
                sv.ChangeView(null, y, null, disableAnimation: true);
                _currentScrollOffset = y;
            }
            catch { }
        }

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            ApplyOnce();
            // Second pass after images/fonts settle so exact pixel height is rock-solid
            _ = Task.Run(async () =>
            {
                await Task.Delay(80);
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (_isReaderOpen && clamped > 0.001)
                        ApplyOnce();
                    _isRestoringScroll = false;
                    UpdateLiveReadingIndicators();
                });
            });
        });
    }

    private void UpdateLiveReadingIndicators()
    {
        if (_activeBook is null) return;
        int safeTotal = Math.Max(1, _totalUnits);
        double exactProgress = ComputeExactBookProgress();
        int pct = (int)Math.Round(exactProgress * 100.0);

        ReaderLiveProgressBar.Value = exactProgress * 100.0;
        string unitLabel = _activeBook.Format == "epub" ? L10n.Get("chapter") : L10n.Get("page");
        ReaderPositionText.Text = $"{unitLabel} {_currentUnit + 1} / {safeTotal}  ({pct}%)";

        if (_activeBook.Format == "epub" && _activeChapter is not null)
        {
            double remainingWords = Math.Max(0, _activeChapter.WordCount * (1.0 - _currentScrollRatio));
            int minsLeft = Math.Max(1, (int)Math.Ceiling(remainingWords / 230.0));
            ReaderSubtitleText.Text = _activeChapter.WordCount > 60
                ? $"{_activeChapter.Title}  •  ~{minsLeft} {L10n.Get("min_left")}"
                : _activeChapter.Title;
        }

        bool hasBookmarkHere = _library.Bookmarks.Any(b => b.BookId == _activeBook.Id && b.UnitIndex == _currentUnit);
        ReaderQuickBookmarkIcon.Glyph = hasBookmarkHere ? "\uE735" : "\uE734";
    }

    private void SyncReaderNavigationChrome()
    {
        if (_activeBook is null) return;
        int safeTotal = Math.Max(1, _totalUnits);
        _currentUnit = Math.Clamp(_currentUnit, 0, safeTotal - 1);

        _suppressReaderSlider = true;
        ReaderProgressSlider.Minimum = 0;
        ReaderProgressSlider.Maximum = Math.Max(1, safeTotal - 1);
        ReaderProgressSlider.Value = _currentUnit;
        _suppressReaderSlider = false;

        UpdateLiveReadingIndicators();

        ReaderPrevBtn.IsEnabled = _currentUnit > 0;
        ReaderNextBtn.IsEnabled = _currentUnit < safeTotal - 1;

        if (_activeBook.Format == "epub" && EpubScrollViewer is not null)
        {
            EpubPrevChapterFooterBtn.Content = $"← {L10n.Get("prev")}";
            EpubNextChapterFooterBtn.Content = $"{L10n.Get("next")} →";
            EpubPrevChapterFooterBtn.Visibility = _currentUnit > 0 ? Visibility.Visible : Visibility.Collapsed;
            EpubNextChapterFooterBtn.Visibility = _currentUnit < safeTotal - 1 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ==================== 1. NATIVE EPUB READER ====================

    private void PruneEpubChapterCache(string bookId, int currentChapter)
    {
        foreach (var k in _epubChapterCache.Keys)
        {
            if (k.BookId != bookId || Math.Abs(k.Chapter - currentChapter) > 1)
                _epubChapterCache.TryRemove(k, out _);
        }
    }

    private void PrefetchAdjacentEpubChapters(string bookId, string filePath, int chapterIndex, int totalChapters)
    {
        PruneEpubChapterCache(bookId, chapterIndex);
        int[] targets = { chapterIndex + 1, chapterIndex - 1 };
        foreach (int t in targets)
        {
            if (t < 0 || t >= totalChapters) continue;
            var key = (bookId, t);
            if (_epubChapterCache.ContainsKey(key)) continue;
            _ = Task.Run(async () =>
            {
                if (_isWindowClosed || !_isReaderOpen) return;
                var (ch, _) = await CoreBridge.GetEpubChapterAsync(bookId, filePath, t);
                if (ch is not null && !_isWindowClosed && _isReaderOpen && _activeBook?.Id == bookId && Math.Abs(t - _currentUnit) <= 1)
                {
                    _epubChapterCache[key] = ch;
                }
            });
        }
    }

    private async Task LoadEpubChapterAsync(int chapterIndex, int? scrollToParagraph = null, double? restoreScrollRatio = null)
    {
        if (_activeBook is null) return;
        EnsureEpubCanvasLoaded();
        long gen = ++_readerLoadGen;
        var cacheKey = (_activeBook.Id, chapterIndex);
        bool cached = _epubChapterCache.TryGetValue(cacheKey, out var chapter);

        if (!cached)
        {
            ReaderProgressRing.IsActive = true;
            ReaderProgressRing.Visibility = Visibility.Visible;
        }

        try
        {
            string? err = null;
            if (chapter is null)
            {
                (chapter, err) = await CoreBridge.GetEpubChapterAsync(_activeBook.Id, _activeBook.FilePath, chapterIndex);
                if (chapter is not null)
                {
                    PruneEpubChapterCache(_activeBook.Id, chapterIndex);
                    _epubChapterCache[cacheKey] = chapter;
                }
            }
            if (gen != _readerLoadGen || _activeBook is null) return;
            if (chapter is null)
            {
                ShowToast(err ?? "Unable to load chapter", InfoBarSeverity.Error);
                return;
            }

            _activeChapter = chapter;
            _isReaderContentReady = true;
            _currentUnit = chapter.ChapterIndex;
            _totalUnits = Math.Max(1, chapter.TotalChapters);
            _currentScrollRatio = restoreScrollRatio.HasValue ? Math.Clamp(restoreScrollRatio.Value, 0.0, 1.0) : 0.0;
            _currentScrollOffset = 0.0;

            SyncReaderNavigationChrome();
            RenderEpubChapterBlocks(chapter, scrollToParagraph, restoreScrollRatio);
            PrefetchAdjacentEpubChapters(_activeBook.Id, _activeBook.FilePath, _currentUnit, _totalUnits);
            SaveActiveReadingProgressSync();
        }
        finally
        {
            if (gen == _readerLoadGen)
            {
                ReaderProgressRing.IsActive = false;
                ReaderProgressRing.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void RenderEpubChapterBlocks(ChapterContentDto chapter, int? scrollToParagraph = null, double? restoreScrollRatio = null)
    {
        if (EpubScrollViewer is null) return;
        if (EpubBlocksPanel.Children.Count > 0)
        {
            MemoryHelper.DetachImagesRecursive(EpubBlocksPanel);
            EpubBlocksPanel.Children.Clear();
        }
        var palette = ResolvePaperPalette();
        EnsurePaperBrushes(palette, _settings.BackdropMaterial == "acrylic");
        var fgBrush = _cachedPaperFg!;
        var secBrush = _cachedPaperSec!;
        var quoteBg = _cachedPaperQuoteBg!;
        var hrBrush = _cachedPaperHr!;
        var accentBrush = GetAccentBrush();
        var fontFamily = GetCachedReaderFontFamily();
        var align = _settings.TextAlignment == "justify" ? TextAlignment.Justify : TextAlignment.Left;
        int maxInlineImgW = (int)Math.Clamp(_settings.ColumnWidth, 420, 960);

        // Index highlights for this chapter safely (avoid duplicate-key exceptions on overlapping data)
        var chapterHighlights = new Dictionary<int, HighlightDto>();
        if (_activeBook is not null)
        {
            foreach (var h in _library.Highlights)
            {
                if (h.BookId == _activeBook.Id && h.UnitIndex == chapter.ChapterIndex)
                    chapterHighlights[h.ParagraphIndex] = h;
            }
        }

        FrameworkElement? targetElement = null;

        foreach (var blk in chapter.Blocks)
        {
            var block = blk;
            if (block.Kind == "hr")
            {
                EpubBlocksPanel.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(40, 12, 40, 12),
                    Background = hrBrush
                });
                continue;
            }

            if (block.Kind == "image" && !string.IsNullOrWhiteSpace(block.ImagePath) && File.Exists(block.ImagePath))
            {
                var img = new Image
                {
                    Source = LoadBoundedImage(block.ImagePath, maxInlineImgW, isReaderImage: true),
                    Stretch = Stretch.Uniform,
                    MaxHeight = 560,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 8, 0, 8)
                };
                EpubBlocksPanel.Children.Add(img);
                continue;
            }

            double fontSize = block.Kind switch
            {
                "h1" => _settings.FontSize * 1.55,
                "h2" => _settings.FontSize * 1.32,
                "h3" => _settings.FontSize * 1.15,
                "code" => Math.Max(13.0, _settings.FontSize - 2.5),
                _ => _settings.FontSize
            };

            var tb = new TextBlock
            {
                Text = block.Text,
                FontFamily = block.Kind == "code" ? MonoFontFamily : fontFamily,
                FontSize = fontSize,
                FontWeight = block.Kind is "h1" or "h2" or "h3" ? FontWeights.Bold : FontWeights.Normal,
                FontStyle = block.Kind == "quote" ? Windows.UI.Text.FontStyle.Italic : Windows.UI.Text.FontStyle.Normal,
                LineHeight = fontSize * _settings.LineHeight,
                Foreground = block.Kind == "quote" ? secBrush : fgBrush,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = block.Kind is "h1" or "h2" or "h3" ? TextAlignment.Left : align,
                IsTextSelectionEnabled = true
            };

            Border wrapper;
            if (block.Kind == "quote")
            {
                wrapper = new Border
                {
                    Background = quoteBg,
                    BorderBrush = accentBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(16, 12, 16, 12),
                    Child = tb
                };
            }
            else if (block.Kind == "code")
            {
                wrapper = new Border
                {
                    Background = quoteBg,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 10, 14, 10),
                    Child = tb
                };
            }
            else
            {
                wrapper = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 3, 6, 3),
                    Child = tb
                };
            }

            if (chapterHighlights.TryGetValue(block.ParagraphIndex, out var hl))
            {
                wrapper.Background = GetHighlightTintBrush(hl.Color);
                if (!string.IsNullOrWhiteSpace(hl.Note))
                    ToolTipService.SetToolTip(wrapper, $"📝 {hl.Note}");
            }

            // Lazy right-click context menu & double-tap handler (zero eager MenuFlyout allocations per paragraph!)
            wrapper.Tag = block;
            wrapper.ContextRequested += ParagraphBlock_ContextRequested;
            wrapper.DoubleTapped += ParagraphBlock_DoubleTapped;

            EpubBlocksPanel.Children.Add(wrapper);
            if (scrollToParagraph.HasValue && block.ParagraphIndex == scrollToParagraph.Value)
                targetElement = wrapper;
        }

        if (targetElement is not null)
        {
            _isRestoringScroll = true;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                try { targetElement.StartBringIntoView(); } catch { }
                _isRestoringScroll = false;
                CaptureCurrentScrollMetrics();
                UpdateLiveReadingIndicators();
            });
        }
        else if (restoreScrollRatio.HasValue && restoreScrollRatio.Value > 0.001)
        {
            RestoreScrollPositionAsync(EpubScrollViewer, restoreScrollRatio.Value);
        }
        else
        {
            _isRestoringScroll = true;
            EpubScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
            _currentScrollRatio = 0.0;
            _currentScrollOffset = 0.0;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                _isRestoringScroll = false;
                UpdateLiveReadingIndicators();
            });
        }
    }

    private void ParagraphBlock_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not ChapterBlockDto block) return;
        var pMenu = new MenuFlyout();
        var hlItem = new MenuFlyoutItem
        {
            Text = L10n.Get("highlight_paragraph"),
            Icon = new FontIcon { Glyph = "\uE7E6" }
        };
        hlItem.Click += async (_, _) => await OpenHighlightDialogAsync(block);
        pMenu.Items.Add(hlItem);

        var copyItem = new MenuFlyoutItem
        {
            Text = L10n.Get("copy_text"),
            Icon = new FontIcon { Glyph = "\uE8C8" }
        };
        copyItem.Click += (_, _) =>
        {
            var dp = new DataPackage();
            dp.SetText(block.Text);
            Clipboard.SetContent(dp);
            ShowToast(L10n.Get("copied_toast"), InfoBarSeverity.Success, 1600);
        };
        pMenu.Items.Add(copyItem);

        if (args.TryGetPosition(fe, out var pt))
            pMenu.ShowAt(fe, pt);
        else
            pMenu.ShowAt(fe);
        args.Handled = true;
    }

    private async void ParagraphBlock_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ChapterBlockDto block)
            await OpenHighlightDialogAsync(block);
    }

    private static SolidColorBrush GetHighlightTintBrush(string color) => color switch
    {
        "mint" => BrushHlMint,
        "sky"  => BrushHlSky,
        "rose" => BrushHlRose,
        _      => BrushHlYellow
    };

    private async Task OpenHighlightDialogAsync(ChapterBlockDto block)
    {
        if (_activeBook is null || _activeChapter is null || _dialogOpen) return;
        _dialogOpen = true;
        try
        {
            var existing = _library.Highlights.FirstOrDefault(h =>
                h.BookId == _activeBook.Id
                && h.UnitIndex == _activeChapter.ChapterIndex
                && h.ParagraphIndex == block.ParagraphIndex);

            var readerUi = GetReaderUiPalette();
            var readerTheme = ResolvePaperPalette().Theme;
            string chosenColor = existing?.Color ?? "yellow";
            var stack = new StackPanel { Spacing = 12 };
            stack.Children.Add(new TextBlock
            {
                Text = block.Text.Length > 220 ? block.Text[..220] + "…" : block.Text,
                TextWrapping = TextWrapping.Wrap,
                FontStyle = Windows.UI.Text.FontStyle.Italic,
                Foreground = readerUi.TextSecondary
            });

            var colorRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var swatches = new[]
            {
                ("yellow", Color.FromArgb(255, 242, 196, 62)),
                ("mint",   Color.FromArgb(255, 52, 199, 134)),
                ("sky",    Color.FromArgb(255, 56, 158, 240)),
                ("rose",   Color.FromArgb(255, 232, 86, 128)),
            };
            var swBtns = new List<(string Key, Button Btn)>();
            foreach (var (ck, col) in swatches)
            {
                var key = ck;
                var b = new Button
                {
                    Width = 28, Height = 28,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(14),
                    Background = new SolidColorBrush(col),
                    BorderThickness = new Thickness(2),
                    BorderBrush = chosenColor == key ? readerUi.SelectionRing : readerUi.UnselectedSwatchRing
                };
                b.Click += (_, _) =>
                {
                    chosenColor = key;
                    foreach (var pair in swBtns)
                        pair.Btn.BorderBrush = pair.Key == chosenColor ? readerUi.SelectionRing : readerUi.UnselectedSwatchRing;
                };
                swBtns.Add((key, b));
                colorRow.Children.Add(b);
            }
            stack.Children.Add(colorRow);

            var noteBox = new TextBox
            {
                PlaceholderText = L10n.Get("note_placeholder"),
                Text = existing?.Note ?? string.Empty,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 76
            };
            stack.Children.Add(noteBox);

            var dlg = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = readerTheme,
                Title = L10n.Get("highlight_paragraph"),
                Content = stack,
                PrimaryButtonText = L10n.Get("save"),
                SecondaryButtonText = existing is not null ? L10n.Get("delete") : null,
                CloseButtonText = L10n.Get("cancel"),
                DefaultButton = ContentDialogButton.Primary
            };

            var res = await dlg.ShowAsync();
            if (res == ContentDialogResult.Primary)
            {
                if (existing is not null)
                    await CoreBridge.UpdateHighlightAsync(existing.Id, noteBox.Text, chosenColor);
                else
                    await CoreBridge.AddHighlightAsync(_activeBook.Id, _activeChapter.ChapterIndex, block.ParagraphIndex, block.Text, noteBox.Text, chosenColor);
                var (st, _) = await CoreBridge.GetLibraryAsync();
                if (st is not null) _library = st;
                RenderEpubChapterBlocks(_activeChapter, restoreScrollRatio: _currentScrollRatio);
                if (_activeDrawerMode == "highlights") PopulateReaderDrawer("highlights");
            }
            else if (res == ContentDialogResult.Secondary && existing is not null)
            {
                await CoreBridge.RemoveHighlightAsync(existing.Id);
                var (st, _) = await CoreBridge.GetLibraryAsync();
                if (st is not null) _library = st;
                RenderEpubChapterBlocks(_activeChapter, restoreScrollRatio: _currentScrollRatio);
                if (_activeDrawerMode == "highlights") PopulateReaderDrawer("highlights");
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    internal void EpubScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_isReaderOpen || _isRestoringScroll || _activeBook?.Format != "epub") return;
        CaptureCurrentScrollMetrics();
        UpdateLiveReadingIndicators();
        ScheduleDebouncedScrollSave();
    }

    internal void PdfScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_isReaderOpen || _isRestoringScroll || _activeBook?.Format != "pdf") return;
        CaptureCurrentScrollMetrics();
        UpdateLiveReadingIndicators();
        ScheduleDebouncedScrollSave();
    }

    internal void MangaScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_isReaderOpen || _isRestoringScroll || _activeBook?.Format != "cbz") return;
        CaptureCurrentScrollMetrics();
        UpdateLiveReadingIndicators();
        ScheduleDebouncedScrollSave();
    }

    // ==================== 2. NATIVE PDF READER (WinRT Windows.Data.Pdf) ====================

    private async Task RenderPdfViewAsync(double? restoreScrollRatio = null)
    {
        if (_activePdf is null || _activeBook is null) return;
        EnsurePdfCanvasLoaded();
        long gen = ++_readerLoadGen;
        SyncReaderNavigationChrome();
        ReaderSubtitleText.Text = $"{L10n.Get("page")} {_currentUnit + 1} / {_totalUnits}";
        if (PdfPagesHost.Children.Count > 0)
        {
            MemoryHelper.DetachImagesRecursive(PdfPagesHost);
            PdfPagesHost.Children.Clear();
        }

        bool spread = _settings.PdfViewMode == "spread" && _currentUnit + 1 < _totalUnits;
        int pagesToRender = spread ? 2 : 1;

        double viewportW = Math.Max(600.0, ReaderSurfaceGrid.ActualWidth - 64.0);
        double viewportH = Math.Max(460.0, ReaderSurfaceGrid.ActualHeight - 48.0);
        double targetH = Math.Clamp(viewportH * _readerZoom, 360.0, 2400.0);
        double maxPageW = spread ? (viewportW - 24.0) / 2.0 * _readerZoom : viewportW * _readerZoom;
        double dpiScale = GetWindowDpiScale();
        var cardBorderBrush = GetReaderUiPalette().CardBorder;
        uint lastRenderW = 0;

        for (int i = 0; i < pagesToRender; i++)
        {
            uint pageIdx = (uint)(_currentUnit + i);
            if (pageIdx >= _activePdf.PageCount) break;
            if (gen != _readerLoadGen) return;

            using var page = _activePdf.GetPage(pageIdx);
            double aspect = page.Size.Width / Math.Max(1.0, page.Size.Height);
            double drawH = targetH;
            double drawW = drawH * aspect;
            if (drawW > maxPageW)
            {
                drawW = maxPageW;
                drawH = drawW / aspect;
            }

            uint renderW = (uint)Math.Clamp(Math.Round(drawW * dpiScale), 400, 2400);
            lastRenderW = renderW;
            var prefetched = TryTakePrefetchedPdfPage((int)pageIdx, renderW);
            using var ms = new InMemoryRandomAccessStream();
            if (prefetched is not null)
            {
                using (var outStream = ms.AsStreamForWrite())
                {
                    await outStream.WriteAsync(prefetched);
                    await outStream.FlushAsync();
                }
            }
            else
            {
                await page.RenderToStreamAsync(ms, new PdfPageRenderOptions { DestinationWidth = renderW });
            }
            if (gen != _readerLoadGen) return;

            ms.Seek(0);
            var bmp = new BitmapImage
            {
                DecodePixelWidth = (int)renderW,
                DecodePixelType = DecodePixelType.Physical
            };
            await bmp.SetSourceAsync(ms);

            var card = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = BrushWhite,
                BorderBrush = cardBorderBrush,
                BorderThickness = new Thickness(1),
                Child = new Image
                {
                    Source = bmp,
                    Width = drawW,
                    Height = drawH,
                    Stretch = Stretch.Uniform
                }
            };
            PdfPagesHost.Children.Add(card);
        }

        if (lastRenderW > 0)
        {
            int nextIdx = _currentUnit + pagesToRender;
            if (nextIdx < _totalUnits)
                PrefetchNextPdfPage(nextIdx, lastRenderW, gen);
        }

        if (restoreScrollRatio.HasValue && restoreScrollRatio.Value > 0.001)
        {
            RestoreScrollPositionAsync(PdfScrollViewer, restoreScrollRatio.Value);
        }
        else
        {
            _isRestoringScroll = true;
            PdfScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
            _currentScrollRatio = 0.0;
            _currentScrollOffset = 0.0;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _isRestoringScroll = false);
        }
        SaveActiveReadingProgressSync();
    }

    // ==================== 3. NATIVE CBZ / MANGA READER ====================

    private async Task RenderMangaViewAsync(double? restoreScrollRatio = null)
    {
        if (_activeBook is null) return;
        EnsureMangaCanvasLoaded();
        long gen = ++_readerLoadGen;
        if (MangaPagesHost.Children.Count > 0)
        {
            MemoryHelper.DetachImagesRecursive(MangaPagesHost);
            MangaPagesHost.Children.Clear();
        }

        if (_settings.MangaViewMode == "webtoon")
        {
            MangaPagesHost.Orientation = Orientation.Vertical;
            MangaPagesHost.Spacing = 6;
            // Render a smooth 5-page strip around current page for Webtoon scroll
            int count = _totalUnits > 0 ? Math.Min(5, _totalUnits - _currentUnit) : 1;
            double w = Math.Clamp(Math.Min(ReaderSurfaceGrid.ActualWidth - 48.0, 920.0) * _readerZoom, 320.0, 1600.0);
            int decodeW = (int)Math.Clamp(Math.Ceiling(w), 320, 1400);
            for (int i = 0; i < count; i++)
            {
                var (info, err) = await CoreBridge.GetCbzPageAsync(_activeBook.Id, _activeBook.FilePath, _currentUnit + i);
                if (gen != _readerLoadGen) return;
                if (info is null)
                {
                    if (i == 0 && !string.IsNullOrWhiteSpace(err)) ShowToast(err, InfoBarSeverity.Error);
                    break;
                }
                _totalUnits = info.TotalPages;
                MangaPagesHost.Children.Add(new Image
                {
                    Source = LoadBoundedImage(info.ImagePath, decodeW, isReaderImage: true),
                    Width = w,
                    Stretch = Stretch.Uniform
                });
            }
        }
        else
        {
            bool spread = _settings.MangaViewMode == "spread";
            MangaPagesHost.Orientation = Orientation.Horizontal;
            MangaPagesHost.Spacing = 8;

            var (p1, err1) = await CoreBridge.GetCbzPageAsync(_activeBook.Id, _activeBook.FilePath, _currentUnit);
            if (gen != _readerLoadGen) return;
            if (p1 is null)
            {
                ShowToast(err1 ?? "Failed reading CBZ page", InfoBarSeverity.Error);
                return;
            }
            _totalUnits = p1.TotalPages;

            CbzPageInfoDto? p2 = null;
            if (spread && _currentUnit + 1 < _totalUnits)
            {
                var (second, _) = await CoreBridge.GetCbzPageAsync(_activeBook.Id, _activeBook.FilePath, _currentUnit + 1);
                if (gen != _readerLoadGen) return;
                p2 = second;
            }

            double availH = Math.Max(460.0, ReaderSurfaceGrid.ActualHeight - 40.0) * _readerZoom;
            double availW = Math.Max(420.0, ReaderSurfaceGrid.ActualWidth - 48.0) * _readerZoom;
            int decodeW = spread
                ? (int)Math.Clamp(Math.Ceiling(availW * 0.5), 360, 1100)
                : (int)Math.Clamp(Math.Ceiling(Math.Min(availW, availH * 0.85)), 420, 1600);

            var ordered = new List<CbzPageInfoDto>(2);
            if (p2 is not null && _settings.MangaRtl)
            {
                // Authentic Japanese Manga RTL spread: current page on right, next page on left!
                ordered.Add(p2);
                ordered.Add(p1);
            }
            else
            {
                ordered.Add(p1);
                if (p2 is not null) ordered.Add(p2);
            }

            foreach (var pg in ordered)
            {
                MangaPagesHost.Children.Add(new Image
                {
                    Source = LoadBoundedImage(pg.ImagePath, decodeW, isReaderImage: true),
                    Height = availH,
                    Stretch = Stretch.Uniform
                });
            }

            // Quietly preload next page in background Rust cache for instant turns!
            int preloadIdx = _currentUnit + (spread ? 2 : 1);
            if (preloadIdx < _totalUnits)
            {
                var bId = _activeBook.Id;
                var bPath = _activeBook.FilePath;
                _ = CoreBridge.GetCbzPageAsync(bId, bPath, preloadIdx);
            }
        }

        ReaderSubtitleText.Text = $"{L10n.Get("page")} {_currentUnit + 1} / {Math.Max(1, _totalUnits)}";
        SyncReaderNavigationChrome();
        if (restoreScrollRatio.HasValue && restoreScrollRatio.Value > 0.001)
        {
            RestoreScrollPositionAsync(MangaScrollViewer, restoreScrollRatio.Value);
        }
        else
        {
            _isRestoringScroll = true;
            MangaScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
            _currentScrollRatio = 0.0;
            _currentScrollOffset = 0.0;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _isRestoringScroll = false);
        }
        SaveActiveReadingProgressSync();
    }

    internal async void MangaReaderContainer_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_isReaderOpen || _activeBook?.Format != "cbz" || _settings.MangaViewMode == "webtoon" || MangaReaderContainer is null) return;
        var pt = e.GetCurrentPoint(MangaReaderContainer);
        if (!pt.Properties.IsLeftButtonPressed) return;
        double w = MangaReaderContainer.ActualWidth;
        if (w <= 10) return;

        bool clickedLeft = pt.Position.X < w * 0.35;
        bool clickedRight = pt.Position.X > w * 0.65;
        if (!clickedLeft && !clickedRight) return;

        // In Manga RTL mode, clicking LEFT advances to the next page!
        bool goNext = _settings.MangaRtl ? clickedLeft : clickedRight;
        if (goNext) await StepReaderAsync(+1);
        else await StepReaderAsync(-1);
    }

    // ==================== NAVIGATION, ZOOM, DRAWERS & APPEARANCE ====================

    private async Task StepReaderAsync(int delta)
    {
        if (!_isReaderOpen || _activeBook is null) return;
        int step = delta;
        if (_activeBook.Format == "pdf" && _settings.PdfViewMode == "spread") step *= 2;
        if (_activeBook.Format == "cbz" && _settings.MangaViewMode == "spread") step *= 2;
        if (_activeBook.Format == "cbz" && _settings.MangaViewMode == "webtoon") step *= 5;

        int next = Math.Clamp(_currentUnit + step, 0, Math.Max(0, _totalUnits - 1));
        if (next == _currentUnit) return;
        await JumpToUnitAsync(next);
    }

    private async Task JumpToUnitAsync(int unit, int? paragraphIndex = null, double? restoreScrollRatio = null)
    {
        if (_activeBook is null) return;
        _currentUnit = Math.Clamp(unit, 0, Math.Max(0, _totalUnits - 1));
        if (_activeBook.Format == "epub")
            await LoadEpubChapterAsync(_currentUnit, paragraphIndex, restoreScrollRatio);
        else if (_activeBook.Format == "pdf")
            await RenderPdfViewAsync(restoreScrollRatio);
        else if (_activeBook.Format == "cbz")
            await RenderMangaViewAsync(restoreScrollRatio);
    }

    internal async void ReaderPrev_Click(object sender, RoutedEventArgs e) => await StepReaderAsync(-1);
    internal async void ReaderNext_Click(object sender, RoutedEventArgs e) => await StepReaderAsync(+1);

    internal void ReaderProgressSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressReaderSlider || !_isReaderOpen || _activeBook is null) return;
        int target = (int)Math.Round(e.NewValue);
        if (target == _currentUnit) return;

        // Debounce rapid slider scrubbing so dragging across hundreds of pages only renders the destination page
        _sliderJumpCts?.Cancel();
        _sliderJumpCts = new CancellationTokenSource();
        var token = _sliderJumpCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(60, token);
                if (token.IsCancellationRequested || _isWindowClosed) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!token.IsCancellationRequested && !_isWindowClosed && _isReaderOpen && _activeBook is not null && target != _currentUnit)
                        _ = JumpToUnitAsync(target);
                });
            }
            catch { }
        });
    }

    internal async void ReaderZoomIn_Click(object sender, RoutedEventArgs e) => await AdjustZoomAsync(+0.15);
    internal async void ReaderZoomOut_Click(object sender, RoutedEventArgs e) => await AdjustZoomAsync(-0.15);
    internal async void ReaderZoomReset_Click(object sender, RoutedEventArgs e) => await SetZoomAsync(1.0);

    private async Task AdjustZoomAsync(double delta) => await SetZoomAsync(_readerZoom + delta);

    private async Task SetZoomAsync(double zoom)
    {
        ClearPdfPrefetch();
        double savedRatio = _currentScrollRatio;
        _readerZoom = Math.Clamp(zoom, 0.5, 2.5);
        if (ReaderOverlay is not null)
            ReaderZoomText.Text = $"{Math.Round(_readerZoom * 100)}%";
        if (_activeBook?.Format == "pdf") await RenderPdfViewAsync(savedRatio);
        else if (_activeBook?.Format == "cbz") await RenderMangaViewAsync(savedRatio);
    }

    internal async void ReaderGoToBtn_Click(object sender, RoutedEventArgs e) => await OpenGoToDialogAsync();

    private async Task OpenGoToDialogAsync()
    {
        if (!_isReaderOpen || _activeBook is null || _dialogOpen || _totalUnits <= 0) return;
        _dialogOpen = true;
        try
        {
            string unitWord = _activeBook.Format == "epub" ? L10n.Get("chapter") : L10n.Get("page");
            var nb = new NumberBox
            {
                Header = $"{unitWord} (1 – {_totalUnits})",
                Minimum = 1,
                Maximum = Math.Max(1, _totalUnits),
                Value = _currentUnit + 1,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline
            };
            var dlg = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = ResolvePaperPalette().Theme,
                Title = L10n.Get("go_to_position"),
                Content = nb,
                PrimaryButtonText = L10n.Get("jump"),
                CloseButtonText = L10n.Get("cancel"),
                DefaultButton = ContentDialogButton.Primary
            };
            var res = await dlg.ShowAsync();
            if (res == ContentDialogResult.Primary && !double.IsNaN(nb.Value))
            {
                int target = Math.Clamp((int)Math.Round(nb.Value) - 1, 0, Math.Max(0, _totalUnits - 1));
                await JumpToUnitAsync(target);
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    internal async void VisualReader_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        if (!ctrl) return;
        int delta = e.GetCurrentPoint(null).Properties.MouseWheelDelta;
        e.Handled = true;
        await AdjustZoomAsync(delta > 0 ? +0.12 : -0.12);
    }

    internal void ReaderDrawerToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton btn && btn.Tag is string mode)
        {
            SetReaderDrawer(_activeDrawerMode == mode ? "none" : mode);
        }
    }

    internal void CloseReaderDrawer_Click(object sender, RoutedEventArgs e) => SetReaderDrawer("none");

    private void SetReaderDrawer(string mode)
    {
        _activeDrawerMode = mode;
        if (ReaderOverlay is null) return;
        ReaderTocBtn.IsChecked = mode == "toc";
        ReaderSearchBtn.IsChecked = mode == "search";
        ReaderBookmarksBtn.IsChecked = mode == "bookmarks";
        ReaderHighlightsBtn.IsChecked = mode == "highlights";

        bool open = mode != "none";
        ReaderDrawerColumn.Width = open ? new GridLength(320) : new GridLength(0);
        if (open)
        {
            EnsureReaderDrawerLoaded();
            ReaderDrawerBorder!.Visibility = Visibility.Visible;
            BookSearchInput.Visibility = mode == "search" ? Visibility.Visible : Visibility.Collapsed;
            ReaderExportNotesBtn.Visibility = (mode is "bookmarks" or "highlights") ? Visibility.Visible : Visibility.Collapsed;
            PopulateReaderDrawer(mode);
        }
        else if (ReaderDrawerBorder is not null)
        {
            ReaderDrawerBorder.Visibility = Visibility.Collapsed;
            BookSearchInput.Visibility = Visibility.Collapsed;
            ReaderExportNotesBtn.Visibility = Visibility.Collapsed;
            ReaderDrawerListPanel.Children.Clear();
        }
    }

    internal async void ReaderExportNotesBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeBook is null) return;
        await ExportNotesDialogAsync(_activeBook.Id, _activeBook.Title);
    }

    private async Task ExportNotesDialogAsync(string? bookId, string suggestedName)
    {
        try
        {
            var (md, err) = await CoreBridge.ExportNotesMarkdownAsync(bookId);
            if (string.IsNullOrWhiteSpace(md))
            {
                if (!string.IsNullOrWhiteSpace(err)) ShowToast(err, InfoBarSeverity.Error);
                return;
            }

            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = string.Concat(suggestedName.Split(Path.GetInvalidFileNameChars())) + "_notes"
            };
            picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
            InitializeWithWindow.Initialize(picker, _hwnd);

            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            await FileIO.WriteTextAsync(file, md);
            ShowToast(L10n.Get("export_notes_done"), InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, InfoBarSeverity.Error);
        }
    }

    private void PopulateReaderDrawer(string mode)
    {
        if (ReaderDrawerBorder is null || _activeBook is null) return;
        ReaderDrawerListPanel.Children.Clear();
        var readerUi = GetReaderUiPalette();

        if (mode == "toc")
        {
            ReaderDrawerTitleText.Text = L10n.Get("toc");
            foreach (var item in _activeToc)
            {
                var toc = item;
                bool active = toc.ChapterIndex == _currentUnit;
                var btn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = active ? readerUi.SubtleBg : BrushTransparent,
                    Foreground = active ? readerUi.TextPrimary : readerUi.TextSecondary,
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10 + toc.Level * 14, 8, 10, 8),
                    Content = new TextBlock
                    {
                        Text = toc.Title,
                        TextWrapping = TextWrapping.Wrap,
                        FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal
                    }
                };
                btn.Click += async (_, _) => await JumpToUnitAsync(toc.ChapterIndex);
                ReaderDrawerListPanel.Children.Add(btn);
            }
        }
        else if (mode == "search")
        {
            ReaderDrawerTitleText.Text = L10n.Get("search_in_book");
            BookSearchInput.Focus(FocusState.Programmatic);
        }
        else if (mode == "bookmarks")
        {
            ReaderDrawerTitleText.Text = L10n.Get("bookmarks");
            var bms = _library.Bookmarks.Where(b => b.BookId == _activeBook.Id).ToList();
            if (bms.Count == 0)
            {
                ReaderDrawerListPanel.Children.Add(new TextBlock
                {
                    Text = L10n.Get("no_bookmarks"),
                    Foreground = readerUi.TextSecondary,
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }
            foreach (var bm in bms)
            {
                var item = bm;
                var row = new Grid { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var goBtn = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = BrushTransparent,
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(6),
                    Content = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new TextBlock { Text = item.Label, FontWeight = FontWeights.SemiBold, Foreground = readerUi.TextPrimary, TextTrimming = TextTrimming.CharacterEllipsis },
                            new TextBlock
                            {
                                Text = item.ScrollRatio > 0.01
                                    ? $"{(_activeBook.Format == "epub" ? L10n.Get("chapter") : L10n.Get("page"))} {item.UnitIndex + 1}  •  {Math.Round(item.ScrollRatio * 100)}%"
                                    : $"{(_activeBook.Format == "epub" ? L10n.Get("chapter") : L10n.Get("page"))} {item.UnitIndex + 1}",
                                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                                Foreground = readerUi.TextSecondary
                            }
                        }
                    }
                };
                goBtn.Click += async (_, _) => await JumpToUnitAsync(item.UnitIndex, restoreScrollRatio: item.ScrollRatio);

                var delBtn = new Button
                {
                    Width = 28, Height = 28, Padding = new Thickness(0),
                    Background = BrushTransparent,
                    Foreground = readerUi.TextSecondary,
                    BorderThickness = new Thickness(0),
                    Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 }
                };
                delBtn.Click += async (_, _) =>
                {
                    await CoreBridge.RemoveBookmarkAsync(item.Id);
                    var (st, _) = await CoreBridge.GetLibraryAsync();
                    if (st is not null) _library = st;
                    UpdateLiveReadingIndicators();
                    PopulateReaderDrawer("bookmarks");
                };

                Grid.SetColumn(goBtn, 0);
                Grid.SetColumn(delBtn, 1);
                row.Children.Add(goBtn);
                row.Children.Add(delBtn);
                ReaderDrawerListPanel.Children.Add(row);
            }
        }
        else if (mode == "highlights")
        {
            ReaderDrawerTitleText.Text = L10n.Get("highlights");
            var hls = _library.Highlights.Where(h => h.BookId == _activeBook.Id).ToList();
            if (hls.Count == 0)
            {
                ReaderDrawerListPanel.Children.Add(new TextBlock
                {
                    Text = L10n.Get("no_highlights"),
                    Foreground = readerUi.TextSecondary,
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }
            foreach (var hl in hls)
            {
                var item = hl;
                var card = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10),
                    Background = GetHighlightTintBrush(item.Color),
                    BorderBrush = readerUi.CardBorder,
                    BorderThickness = new Thickness(1)
                };
                var sp = new StackPanel { Spacing = 4 };
                sp.Children.Add(new TextBlock
                {
                    Text = item.Quote.Length > 140 ? item.Quote[..140] + "…" : item.Quote,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = readerUi.TextPrimary,
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"]
                });
                if (!string.IsNullOrWhiteSpace(item.Note))
                {
                    sp.Children.Add(new TextBlock
                    {
                        Text = $"📝 {item.Note}",
                        TextWrapping = TextWrapping.Wrap,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = readerUi.TextPrimary,
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"]
                    });
                }
                card.Child = sp;
                card.Tapped += async (_, _) => await JumpToUnitAsync(item.UnitIndex, item.ParagraphIndex);
                ReaderDrawerListPanel.Children.Add(card);
            }
        }
    }

    internal async void BookSearchInput_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (_activeBook?.Format != "epub") return;
        string q = args.QueryText?.Trim() ?? string.Empty;
        ReaderDrawerListPanel.Children.Clear();
        if (string.IsNullOrWhiteSpace(q)) return;

        var readerUi = GetReaderUiPalette();
        var (matches, _) = await CoreBridge.SearchEpubAsync(_activeBook.FilePath, q, 60);
        if (matches is null || matches.Count == 0)
        {
            ReaderDrawerListPanel.Children.Add(new TextBlock
            {
                Text = L10n.Get("search_no_results"),
                Foreground = readerUi.TextSecondary
            });
            return;
        }

        foreach (var m in matches)
        {
            var match = m;
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = BrushTransparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8),
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = match.ChapterTitle,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = readerUi.TextPrimary,
                            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"]
                        },
                        new TextBlock
                        {
                            Text = match.Snippet,
                            TextWrapping = TextWrapping.Wrap,
                            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                            Foreground = readerUi.TextSecondary
                        }
                    }
                }
            };
            btn.Click += async (_, _) => await JumpToUnitAsync(match.ChapterIndex, match.ParagraphIndex);
            ReaderDrawerListPanel.Children.Add(btn);
        }
    }

    internal async void ReaderQuickBookmarkBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeBook is null) return;
        CaptureCurrentScrollMetrics();
        string label = _activeBook.Format == "epub"
            ? (_activeChapter?.Title ?? $"{L10n.Get("chapter")} {_currentUnit + 1}")
            : $"{L10n.Get("page")} {_currentUnit + 1}";
        var (bm, _) = await CoreBridge.AddBookmarkExactAsync(_activeBook.Id, _currentUnit, _currentScrollRatio, label);
        if (bm is not null)
        {
            var (st, _) = await CoreBridge.GetLibraryAsync();
            if (st is not null) _library = st;
            UpdateLiveReadingIndicators();
            ShowToast(L10n.Get("bookmark_added"), InfoBarSeverity.Success, 1800);
            if (_activeDrawerMode == "bookmarks") PopulateReaderDrawer("bookmarks");
        }
    }

    internal void ReaderAppearanceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeBook is null) return;
        var readerUi = GetReaderUiPalette();
        var readerTheme = ResolvePaperPalette().Theme;
        var panel = new StackPanel { Spacing = 12, Width = 316, RequestedTheme = readerTheme };
        var flyout = new Flyout();

        // Translucent Reading Background toggle (Free!)
        var transRow = new Grid { ColumnSpacing = 10 };
        transRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        transRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var transLabel = new TextBlock { Text = L10n.Get("reader_translucent"), FontWeight = FontWeights.SemiBold, Foreground = readerUi.TextPrimary, VerticalAlignment = VerticalAlignment.Center };
        var transToggle = new ToggleSwitch { IsOn = _settingsRaw.ReaderTranslucent, OnContent = "", OffContent = "", MinWidth = 0 };
        transToggle.Toggled += (_, _) =>
        {
            if (transToggle.IsOn != _settingsRaw.ReaderTranslucent)
                SaveSettingsAndApply(_settingsRaw with { ReaderTranslucent = transToggle.IsOn });
        };
        Grid.SetColumn(transLabel, 0);
        Grid.SetColumn(transToggle, 1);
        transRow.Children.Add(transLabel);
        transRow.Children.Add(transToggle);
        panel.Children.Add(transRow);

        // Paper themes (crisp rounded-square Fluent book swatches — zero clunky circles!)
        panel.Children.Add(new TextBlock { Text = L10n.Get("paper_theme"), FontWeight = FontWeights.SemiBold, Foreground = readerUi.TextPrimary });
        var paperGrid = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        bool autoDark = IsBaseThemeDark;
        var papers = new (string Key, Color Bg, Color Ink)[]
        {
            ("auto",       autoDark ? Color.FromArgb(255, 34, 36, 42) : Color.FromArgb(255, 250, 250, 252), autoDark ? Color.FromArgb(255, 232, 234, 240) : Color.FromArgb(255, 28, 28, 34)),
            ("warm_paper", Color.FromArgb(255, 247, 241, 227), Color.FromArgb(255, 42, 36, 30)),
            ("sepia",      Color.FromArgb(255, 239, 228, 206), Color.FromArgb(255, 59, 46, 30)),
            ("sage",       Color.FromArgb(255, 233, 240, 234), Color.FromArgb(255, 30, 43, 34)),
            ("nordic",     Color.FromArgb(255, 29, 36, 48),    Color.FromArgb(255, 224, 231, 242)),
            ("oled",       Color.FromArgb(255, 0, 0, 0),       Color.FromArgb(255, 234, 234, 238)),
        };
        foreach (var (pk, col, ink) in papers)
        {
            var key = pk;
            bool sel = _settings.PaperTheme == key;
            var sw = new Button
            {
                Width = 44, Height = 32, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(col),
                BorderThickness = new Thickness(sel ? 2 : 1),
                BorderBrush = sel
                    ? GetAccentBrush()
                    : readerUi.UnselectedSwatchRing,
                Content = new TextBlock
                {
                    Text = "Aa",
                    FontSize = 11.5,
                    FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = new SolidColorBrush(ink),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            sw.Click += async (_, _) =>
            {
                _appliedSurfaceKey = null;
                if (key == "auto")
                {
                    SaveSettingsAndApply(_settingsRaw with { PaperTheme = "auto" });
                    flyout.Hide();
                }
                else
                {
                    flyout.Hide();
                    await ApplyOrPreviewSupporterSettingAsync(_settingsRaw with { PaperTheme = key });
                }
            };
            paperGrid.Children.Add(sw);
        }
        panel.Children.Add(paperGrid);

        if (_activeBook.Format == "epub")
        {
            // Font Size (Free)
            var fsHeader = new TextBlock { Text = $"{L10n.Get("font_size")}: {_settings.FontSize:F0}px", FontWeight = FontWeights.SemiBold, Foreground = readerUi.TextPrimary };
            panel.Children.Add(fsHeader);
            var fsSlider = new Slider { Minimum = 14, Maximum = 32, StepFrequency = 1, Value = _settings.FontSize };
            fsSlider.ValueChanged += (_, args) =>
            {
                fsHeader.Text = $"{L10n.Get("font_size")}: {args.NewValue:F0}px";
                SaveSettingsAndApply(_settingsRaw with { FontSize = args.NewValue });
            };
            panel.Children.Add(fsSlider);

            // Line Height (Free)
            var lhHeader = new TextBlock { Text = $"{L10n.Get("line_height")}: {_settings.LineHeight:F2}", FontWeight = FontWeights.SemiBold, Foreground = readerUi.TextPrimary };
            panel.Children.Add(lhHeader);
            var lhSlider = new Slider { Minimum = 1.3, Maximum = 2.1, StepFrequency = 0.05, Value = _settings.LineHeight };
            lhSlider.ValueChanged += (_, args) =>
            {
                lhHeader.Text = $"{L10n.Get("line_height")}: {args.NewValue:F2}";
                SaveSettingsAndApply(_settingsRaw with { LineHeight = args.NewValue });
            };
            panel.Children.Add(lhSlider);

            // Typography (Georgia & Segoe UI free; Editorial pack Supporter)
            panel.Children.Add(new TextBlock { Text = L10n.Get("font_family"), FontWeight = FontWeights.SemiBold, Foreground = readerUi.TextPrimary });
            var fontCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            var fonts = new[] { "Georgia", "Segoe UI", "Sitka Text", "Palatino Linotype", "Cambria", "Book Antiqua", "Cascadia Mono" };
            int selFont = 0;
            for (int i = 0; i < fonts.Length; i++)
            {
                string label = ReadingSettingsState.IsFreeFont(fonts[i]) || _supporterStore.IsSupporter
                    ? fonts[i]
                    : $"{fonts[i]} ★";
                fontCombo.Items.Add(new ComboBoxItem { Content = label, Tag = fonts[i] });
                if (fonts[i] == _settings.FontFamily) selFont = i;
            }
            fontCombo.SelectedIndex = selFont;
            fontCombo.SelectionChanged += async (_, _) =>
            {
                if (fontCombo.SelectedItem is ComboBoxItem item && item.Tag is string f)
                {
                    if (ReadingSettingsState.IsFreeFont(f))
                        SaveSettingsAndApply(_settingsRaw with { FontFamily = f });
                    else
                    {
                        flyout.Hide();
                        await ApplyOrPreviewSupporterSettingAsync(_settingsRaw with { FontFamily = f });
                    }
                }
            };
            panel.Children.Add(fontCombo);

            // Alignment (Supporter for Justify)
            var alignRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var leftBtn = new ToggleButton { Content = L10n.Get("align_left"), IsChecked = _settings.TextAlignment == "left" };
            var justBtn = new ToggleButton { Content = $"{L10n.Get("align_justify")} ★", IsChecked = _settings.TextAlignment == "justify" };
            leftBtn.Click += (_, _) => { SaveSettingsAndApply(_settingsRaw with { TextAlignment = "left" }); flyout.Hide(); };
            justBtn.Click += async (_, _) => { flyout.Hide(); await ApplyOrPreviewSupporterSettingAsync(_settingsRaw with { TextAlignment = "justify" }); };
            alignRow.Children.Add(leftBtn);
            alignRow.Children.Add(justBtn);
            panel.Children.Add(alignRow);
        }
        else if (_activeBook.Format == "pdf")
        {
            panel.Children.Add(new TextBlock { Text = L10n.Get("view_single"), FontWeight = FontWeights.SemiBold, Foreground = readerUi.TextPrimary });
            var pdfRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var sBtn = new ToggleButton { Content = L10n.Get("view_single"), IsChecked = _settings.PdfViewMode == "single" };
            var dBtn = new ToggleButton { Content = L10n.Get("view_spread"), IsChecked = _settings.PdfViewMode == "spread" };
            sBtn.Click += async (_, _) => { SaveSettingsAndApply(_settingsRaw with { PdfViewMode = "single" }); flyout.Hide(); await RenderPdfViewAsync(); };
            dBtn.Click += async (_, _) => { SaveSettingsAndApply(_settingsRaw with { PdfViewMode = "spread" }); flyout.Hide(); await RenderPdfViewAsync(); };
            pdfRow.Children.Add(sBtn);
            pdfRow.Children.Add(dBtn);
            panel.Children.Add(pdfRow);

            panel.Children.Add(new TextBlock { Text = $"{L10n.Get("pdf_filter")} ★", FontWeight = FontWeights.SemiBold, Foreground = readerUi.TextPrimary });
            var tintRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var (fk, fl) in new[] { ("none", L10n.Get("pdf_filter_none")), ("warm", L10n.Get("pdf_filter_warm")), ("dim", L10n.Get("pdf_filter_dim")) })
            {
                var key = fk;
                var tb = new ToggleButton { Content = fl, IsChecked = _settings.PdfNightFilter == key };
                tb.Click += async (_, _) =>
                {
                    flyout.Hide();
                    if (key == "none") SaveSettingsAndApply(_settingsRaw with { PdfNightFilter = "none" });
                    else await ApplyOrPreviewSupporterSettingAsync(_settingsRaw with { PdfNightFilter = key });
                };
                tintRow.Children.Add(tb);
            }
            panel.Children.Add(tintRow);
        }
        else if (_activeBook.Format == "cbz")
        {
            panel.Children.Add(new TextBlock { Text = L10n.Get("filter_cbz"), FontWeight = FontWeights.SemiBold, Foreground = readerUi.TextPrimary });
            var modeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var (mk, ml) in new[] { ("single", L10n.Get("view_single")), ("spread", L10n.Get("view_spread")), ("webtoon", L10n.Get("view_webtoon")) })
            {
                var key = mk;
                var tb = new ToggleButton { Content = ml, IsChecked = _settings.MangaViewMode == key };
                tb.Click += async (_, _) =>
                {
                    SaveSettingsAndApply(_settingsRaw with { MangaViewMode = key });
                    flyout.Hide();
                    await RenderMangaViewAsync();
                };
                modeRow.Children.Add(tb);
            }
            panel.Children.Add(modeRow);

            var rtlToggle = new ToggleSwitch { Header = L10n.Get("manga_rtl"), IsOn = _settings.MangaRtl };
            rtlToggle.Toggled += async (_, _) =>
            {
                SaveSettingsAndApply(_settingsRaw with { MangaRtl = rtlToggle.IsOn });
                await RenderMangaViewAsync();
            };
            panel.Children.Add(rtlToggle);
        }

        flyout.Content = panel;
        flyout.ShowAt(ReaderAppearanceBtn);
    }

    internal void ReaderFullscreenBtn_Click(object sender, RoutedEventArgs e) => ToggleFullscreen(!_isFullscreen);

    private void ToggleFullscreen(bool enable)
    {
        _isFullscreen = enable;
        try
        {
            AppWindow.SetPresenter(enable ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
            if (ReaderOverlay is not null)
                ReaderFullscreenIcon.Glyph = enable ? "\uE73F" : "\uE740";
        }
        catch { }
    }

    private void ToggleImmersiveBars()
    {
        _isImmersiveBarsHidden = !_isImmersiveBarsHidden;
        ReaderTopBar.Visibility = _isImmersiveBarsHidden ? Visibility.Collapsed : Visibility.Visible;
        ReaderBottomBar.Visibility = _isImmersiveBarsHidden ? Visibility.Collapsed : Visibility.Visible;
        ReaderTopBarRow.Height = _isImmersiveBarsHidden ? new GridLength(0) : new GridLength(44);
    }

    private async void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_isReaderOpen) return;
        if (FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox) return;

        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);

        if (e.Key == VirtualKey.F11)
        {
            e.Handled = true;
            ToggleFullscreen(!_isFullscreen);
        }
        else if (e.Key == VirtualKey.H && !ctrl)
        {
            e.Handled = true;
            ToggleImmersiveBars();
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            if (_isImmersiveBarsHidden) ToggleImmersiveBars();
            else if (_activeDrawerMode != "none") SetReaderDrawer("none");
            else if (_isFullscreen) ToggleFullscreen(false);
        }
        else if (ctrl && e.Key == VirtualKey.F && _activeBook?.Format == "epub")
        {
            e.Handled = true;
            SetReaderDrawer("search");
        }
        else if (ctrl && e.Key == VirtualKey.G)
        {
            e.Handled = true;
            await OpenGoToDialogAsync();
        }
        else if (ctrl && e.Key == VirtualKey.B)
        {
            e.Handled = true;
            ReaderQuickBookmarkBtn_Click(this, new RoutedEventArgs());
        }
        else if (ctrl && (e.Key == (VirtualKey)187 || e.Key == VirtualKey.Add))
        {
            e.Handled = true;
            if (_activeBook?.Format == "epub")
                SaveSettingsAndApply(_settingsRaw with { FontSize = Math.Min(32.0, _settingsRaw.FontSize + 1.0) });
            else
                await AdjustZoomAsync(+0.15);
        }
        else if (ctrl && (e.Key == (VirtualKey)189 || e.Key == VirtualKey.Subtract))
        {
            e.Handled = true;
            if (_activeBook?.Format == "epub")
                SaveSettingsAndApply(_settingsRaw with { FontSize = Math.Max(14.0, _settingsRaw.FontSize - 1.0) });
            else
                await AdjustZoomAsync(-0.15);
        }
        else if (ctrl && (e.Key == VirtualKey.Number0 || e.Key == VirtualKey.NumberPad0))
        {
            e.Handled = true;
            if (_activeBook?.Format == "epub")
                SaveSettingsAndApply(_settingsRaw with { FontSize = 19.0 });
            else
                await SetZoomAsync(1.0);
        }
        else if (e.Key == VirtualKey.Space && _activeBook?.Format == "epub" && EpubScrollViewer is not null)
        {
            e.Handled = true;
            double pageStep = Math.Max(160.0, EpubScrollViewer.ViewportHeight * 0.86);
            if (!shift)
            {
                if (EpubScrollViewer.ScrollableHeight <= 1.0 || EpubScrollViewer.VerticalOffset >= EpubScrollViewer.ScrollableHeight - 8.0)
                    await StepReaderAsync(+1);
                else
                    EpubScrollViewer.ChangeView(null, Math.Min(EpubScrollViewer.ScrollableHeight, EpubScrollViewer.VerticalOffset + pageStep), null, disableAnimation: false);
            }
            else
            {
                if (EpubScrollViewer.VerticalOffset <= 8.0)
                    await StepReaderAsync(-1);
                else
                    EpubScrollViewer.ChangeView(null, Math.Max(0.0, EpubScrollViewer.VerticalOffset - pageStep), null, disableAnimation: false);
            }
        }
        else if (e.Key == VirtualKey.Right || e.Key == VirtualKey.PageDown)
        {
            e.Handled = true;
            bool rtl = _activeBook?.Format == "cbz" && _settings.MangaRtl;
            await StepReaderAsync(rtl ? -1 : +1);
        }
        else if (e.Key == VirtualKey.Left || e.Key == VirtualKey.PageUp)
        {
            e.Handled = true;
            bool rtl = _activeBook?.Format == "cbz" && _settings.MangaRtl;
            await StepReaderAsync(rtl ? +1 : -1);
        }
    }
}
