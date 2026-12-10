using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tomos;

public sealed record BookEntryDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("file_path")] string FilePath,
    [property: JsonPropertyName("format")] string Format,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("author")] string Author,
    [property: JsonPropertyName("publisher")] string Publisher,
    [property: JsonPropertyName("language")] string Language,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("cover_path")] string? CoverPath,
    [property: JsonPropertyName("total_units")] int TotalUnits,
    [property: JsonPropertyName("current_unit")] int CurrentUnit,
    [property: JsonPropertyName("current_progress")] double CurrentProgress,
    [property: JsonPropertyName("scroll_ratio")] double ScrollRatio,
    [property: JsonPropertyName("scroll_offset")] double ScrollOffset,
    [property: JsonPropertyName("reader_zoom")] double ReaderZoom,
    [property: JsonPropertyName("file_size_bytes")] long FileSizeBytes,
    [property: JsonPropertyName("added_at_unix")] long AddedAtUnix,
    [property: JsonPropertyName("last_read_unix")] long LastReadUnix,
    [property: JsonPropertyName("is_favorite")] bool IsFavorite,
    [property: JsonPropertyName("is_finished")] bool IsFinished,
    [property: JsonPropertyName("reading_seconds")] ulong ReadingSeconds,
    [property: JsonPropertyName("collections")] List<string> Collections,
    [property: JsonPropertyName("series")] string Series,
    [property: JsonPropertyName("series_index")] double? SeriesIndex,
    [property: JsonPropertyName("rating")] int Rating,
    [property: JsonPropertyName("tags")] List<string> Tags
);

public sealed record TocItemDto(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("chapter_index")] int ChapterIndex,
    [property: JsonPropertyName("level")] int Level
);

public sealed record ChapterBlockDto(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("image_path")] string? ImagePath,
    [property: JsonPropertyName("paragraph_index")] int ParagraphIndex
);

public sealed record ChapterContentDto(
    [property: JsonPropertyName("chapter_index")] int ChapterIndex,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("total_chapters")] int TotalChapters,
    [property: JsonPropertyName("blocks")] List<ChapterBlockDto> Blocks,
    [property: JsonPropertyName("word_count")] int WordCount
);

public sealed record SearchMatchDto(
    [property: JsonPropertyName("chapter_index")] int ChapterIndex,
    [property: JsonPropertyName("chapter_title")] string ChapterTitle,
    [property: JsonPropertyName("paragraph_index")] int ParagraphIndex,
    [property: JsonPropertyName("snippet")] string Snippet
);

public sealed record BookmarkDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("book_id")] string BookId,
    [property: JsonPropertyName("unit_index")] int UnitIndex,
    [property: JsonPropertyName("scroll_ratio")] double ScrollRatio,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("created_at_unix")] long CreatedAtUnix
);

public sealed record HighlightDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("book_id")] string BookId,
    [property: JsonPropertyName("unit_index")] int UnitIndex,
    [property: JsonPropertyName("paragraph_index")] int ParagraphIndex,
    [property: JsonPropertyName("quote")] string Quote,
    [property: JsonPropertyName("note")] string Note,
    [property: JsonPropertyName("color")] string Color,
    [property: JsonPropertyName("created_at_unix")] long CreatedAtUnix
);

public sealed record CollectionDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("created_at_unix")] long CreatedAtUnix
);

public sealed record LibraryStateDto(
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("books")] List<BookEntryDto> Books,
    [property: JsonPropertyName("bookmarks")] List<BookmarkDto> Bookmarks,
    [property: JsonPropertyName("highlights")] List<HighlightDto> Highlights,
    [property: JsonPropertyName("collections")] List<CollectionDto> Collections,
    [property: JsonPropertyName("watched_folders")] List<string> WatchedFolders
);

public sealed record ImportFolderResultDto(
    [property: JsonPropertyName("imported")] List<BookEntryDto> Imported,
    [property: JsonPropertyName("skipped_existing")] int SkippedExisting,
    [property: JsonPropertyName("failed")] int Failed
);

public sealed record CbzPageInfoDto(
    [property: JsonPropertyName("page_index")] int PageIndex,
    [property: JsonPropertyName("total_pages")] int TotalPages,
    [property: JsonPropertyName("image_path")] string ImagePath,
    [property: JsonPropertyName("page_name")] string PageName
);

internal sealed record FfiEnvelopeDto<T>(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("data")] T? Data,
    [property: JsonPropertyName("error")] string? Error
);

public static partial class CoreBridge
{
    private const string DllName = "tomos_core.dll";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    [LibraryImport(DllName)]
    private static partial void tomos_free_string(IntPtr ptr);

    [LibraryImport(DllName)]
    private static partial IntPtr tomos_get_data_dir();

    [LibraryImport(DllName)]
    private static partial IntPtr tomos_get_library();

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_import_book(string path);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_import_folder(string folder);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_remove_book(string bookId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_update_progress(string bookId, uint currentUnit, uint totalUnits, double progress, ulong addSeconds);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_update_progress_exact(string bookId, uint currentUnit, uint totalUnits, double progress, double scrollRatio, double scrollOffset, double readerZoom, ulong addSeconds);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_update_book_details(string bookId, string title, string author, string publisher, string language, string description, string series, double seriesIndex, int rating, string tagsCsv, string coverSource);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_update_book_meta(string bookId, string title, string author, string coverPath, uint totalUnits, int favoriteTri, int finishedTri);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_epub_get_toc(string path);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_epub_get_chapter(string bookId, string path, uint chapterIndex);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_epub_search(string path, string query, uint maxResults);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_cbz_get_page(string bookId, string path, uint pageIndex);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_add_bookmark(string bookId, uint unitIndex, string label);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_add_bookmark_exact(string bookId, uint unitIndex, double scrollRatio, string label);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_remove_bookmark(string bookmarkId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_add_highlight(string bookId, uint unitIndex, uint paragraphIndex, string quote, string note, string color);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_update_highlight(string highlightId, string note, string color);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_remove_highlight(string highlightId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_create_collection(string name);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_delete_collection(string collectionId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_rename_collection(string collectionId, string newName);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_export_notes_markdown(string bookId);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr tomos_set_book_collection(string bookId, string collectionId, int included);

    private static (T? Data, string? Error) ParseAndFree<T>(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return (default, "Null FFI pointer returned by tomos_core.dll");
        try
        {
            var json = Marshal.PtrToStringUTF8(ptr);
            if (string.IsNullOrWhiteSpace(json)) return (default, "Empty FFI JSON response");
            var env = JsonSerializer.Deserialize<FfiEnvelopeDto<T>>(json, JsonOpts);
            if (env is null) return (default, "Malformed FFI JSON");
            return env.Ok ? (env.Data, null) : (default, env.Error ?? "Unknown core error");
        }
        catch (Exception ex)
        {
            return (default, ex.Message);
        }
        finally
        {
            tomos_free_string(ptr);
        }
    }

    public static Task<string> GetDataDirAsync() => Task.Run(() =>
    {
        var (d, _) = ParseAndFree<string>(tomos_get_data_dir());
        return d ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tomos");
    });

    public static Task<(LibraryStateDto? State, string? Error)> GetLibraryAsync() =>
        Task.Run(() => ParseAndFree<LibraryStateDto>(tomos_get_library()));

    public static Task<(BookEntryDto? Book, string? Error)> ImportBookAsync(string path) =>
        Task.Run(() => ParseAndFree<BookEntryDto>(tomos_import_book(path)));

    public static Task<(ImportFolderResultDto? Result, string? Error)> ImportFolderAsync(string folder) =>
        Task.Run(() => ParseAndFree<ImportFolderResultDto>(tomos_import_folder(folder)));

    public static Task<(bool Removed, string? Error)> RemoveBookAsync(string bookId) =>
        Task.Run(() => ParseAndFree<bool>(tomos_remove_book(bookId)));

    public static Task<(BookEntryDto? Book, string? Error)> UpdateProgressAsync(
        string bookId, int currentUnit, int totalUnits, double progress, ulong addSeconds = 0) =>
        Task.Run(() => ParseAndFree<BookEntryDto>(tomos_update_progress(
            bookId,
            (uint)Math.Max(0, currentUnit),
            (uint)Math.Max(0, totalUnits),
            Math.Clamp(progress, 0.0, 1.0),
            addSeconds)));

    public static Task<(BookEntryDto? Book, string? Error)> UpdateProgressExactAsync(
        string bookId, int currentUnit, int totalUnits, double progress, double scrollRatio, double scrollOffset, double readerZoom, ulong addSeconds = 0) =>
        Task.Run(() => ParseAndFree<BookEntryDto>(tomos_update_progress_exact(
            bookId,
            (uint)Math.Max(0, currentUnit),
            (uint)Math.Max(0, totalUnits),
            Math.Clamp(progress, 0.0, 1.0),
            Math.Clamp(scrollRatio, 0.0, 1.0),
            Math.Max(0.0, scrollOffset),
            Math.Clamp(readerZoom, 0.5, 3.0),
            addSeconds)));

    public static void UpdateProgressExactBlocking(
        string bookId, int currentUnit, int totalUnits, double progress, double scrollRatio, double scrollOffset, double readerZoom, ulong addSeconds = 0)
    {
        ParseAndFree<BookEntryDto>(tomos_update_progress_exact(
            bookId,
            (uint)Math.Max(0, currentUnit),
            (uint)Math.Max(0, totalUnits),
            Math.Clamp(progress, 0.0, 1.0),
            Math.Clamp(scrollRatio, 0.0, 1.0),
            Math.Max(0.0, scrollOffset),
            Math.Clamp(readerZoom, 0.5, 3.0),
            addSeconds));
    }

    public static Task<(BookEntryDto? Book, string? Error)> UpdateBookDetailsAsync(
        string bookId,
        string title,
        string author,
        string publisher,
        string language,
        string description,
        string series,
        double? seriesIndex,
        int rating,
        string tagsCsv,
        string? coverSource = null) =>
        Task.Run(() => ParseAndFree<BookEntryDto>(tomos_update_book_details(
            bookId,
            title,
            author,
            publisher,
            language,
            description,
            series,
            seriesIndex.HasValue ? seriesIndex.Value : -1.0,
            rating,
            tagsCsv,
            coverSource ?? string.Empty)));

    public static Task<(BookEntryDto? Book, string? Error)> UpdateBookMetaAsync(
        string bookId,
        string? title = null,
        string? author = null,
        string? coverPath = null,
        int totalUnits = 0,
        bool? isFavorite = null,
        bool? isFinished = null) =>
        Task.Run(() => ParseAndFree<BookEntryDto>(tomos_update_book_meta(
            bookId,
            title ?? string.Empty,
            author ?? string.Empty,
            coverPath ?? string.Empty,
            (uint)Math.Max(0, totalUnits),
            isFavorite.HasValue ? (isFavorite.Value ? 1 : 0) : -1,
            isFinished.HasValue ? (isFinished.Value ? 1 : 0) : -1)));

    public static Task<(List<TocItemDto>? Toc, string? Error)> GetEpubTocAsync(string path) =>
        Task.Run(() => ParseAndFree<List<TocItemDto>>(tomos_epub_get_toc(path)));

    public static Task<(ChapterContentDto? Chapter, string? Error)> GetEpubChapterAsync(string bookId, string path, int chapterIndex) =>
        Task.Run(() => ParseAndFree<ChapterContentDto>(tomos_epub_get_chapter(bookId, path, (uint)Math.Max(0, chapterIndex))));

    public static Task<(List<SearchMatchDto>? Matches, string? Error)> SearchEpubAsync(string path, string query, int maxResults = 80) =>
        Task.Run(() => ParseAndFree<List<SearchMatchDto>>(tomos_epub_search(path, query, (uint)Math.Clamp(maxResults, 1, 200))));

    public static Task<(CbzPageInfoDto? Page, string? Error)> GetCbzPageAsync(string bookId, string path, int pageIndex) =>
        Task.Run(() => ParseAndFree<CbzPageInfoDto>(tomos_cbz_get_page(bookId, path, (uint)Math.Max(0, pageIndex))));

    public static Task<(BookmarkDto? Bookmark, string? Error)> AddBookmarkAsync(string bookId, int unitIndex, string label) =>
        Task.Run(() => ParseAndFree<BookmarkDto>(tomos_add_bookmark(bookId, (uint)Math.Max(0, unitIndex), label)));

    public static Task<(BookmarkDto? Bookmark, string? Error)> AddBookmarkExactAsync(string bookId, int unitIndex, double scrollRatio, string label) =>
        Task.Run(() => ParseAndFree<BookmarkDto>(tomos_add_bookmark_exact(bookId, (uint)Math.Max(0, unitIndex), Math.Clamp(scrollRatio, 0.0, 1.0), label)));

    public static Task<(bool Removed, string? Error)> RemoveBookmarkAsync(string bookmarkId) =>
        Task.Run(() => ParseAndFree<bool>(tomos_remove_bookmark(bookmarkId)));

    public static Task<(HighlightDto? Highlight, string? Error)> AddHighlightAsync(
        string bookId, int unitIndex, int paragraphIndex, string quote, string note, string color) =>
        Task.Run(() => ParseAndFree<HighlightDto>(tomos_add_highlight(
            bookId, (uint)Math.Max(0, unitIndex), (uint)Math.Max(0, paragraphIndex), quote, note, color)));

    public static Task<(HighlightDto? Highlight, string? Error)> UpdateHighlightAsync(string highlightId, string note, string color) =>
        Task.Run(() => ParseAndFree<HighlightDto>(tomos_update_highlight(highlightId, note, color)));

    public static Task<(bool Removed, string? Error)> RemoveHighlightAsync(string highlightId) =>
        Task.Run(() => ParseAndFree<bool>(tomos_remove_highlight(highlightId)));

    public static Task<(CollectionDto? Collection, string? Error)> CreateCollectionAsync(string name) =>
        Task.Run(() => ParseAndFree<CollectionDto>(tomos_create_collection(name)));

    public static Task<(bool Removed, string? Error)> DeleteCollectionAsync(string collectionId) =>
        Task.Run(() => ParseAndFree<bool>(tomos_delete_collection(collectionId)));

    public static Task<(CollectionDto? Collection, string? Error)> RenameCollectionAsync(string collectionId, string newName) =>
        Task.Run(() => ParseAndFree<CollectionDto>(tomos_rename_collection(collectionId, newName)));

    public static Task<(string? Markdown, string? Error)> ExportNotesMarkdownAsync(string? bookId = null) =>
        Task.Run(() => ParseAndFree<string>(tomos_export_notes_markdown(bookId ?? string.Empty)));

    public static Task<(BookEntryDto? Book, string? Error)> SetBookCollectionAsync(string bookId, string collectionId, bool included) =>
        Task.Run(() => ParseAndFree<BookEntryDto>(tomos_set_book_collection(bookId, collectionId, included ? 1 : 0)));
}
