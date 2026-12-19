use crate::cbz;
use crate::epub;
use crate::models::{
    BookEntry, BookFormat, Bookmark, Collection, Highlight, ImportFolderResult, LibraryState,
};
use directories::ProjectDirs;
use sha2::{Digest, Sha256};
use std::fs;
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::{SystemTime, UNIX_EPOCH};
use walkdir::WalkDir;

static STATE_CACHE: OnceLock<Mutex<Option<(PathBuf, Arc<LibraryState>)>>> = OnceLock::new();
static STATE_WRITE_LOCK: OnceLock<Mutex<()>> = OnceLock::new();

fn lock_state_write() -> std::sync::MutexGuard<'static, ()> {
    STATE_WRITE_LOCK
        .get_or_init(|| Mutex::new(()))
        .lock()
        .unwrap_or_else(|e| e.into_inner())
}

pub fn data_dir() -> PathBuf {
    if let Ok(override_dir) = std::env::var("TOMOS_DATA_DIR") {
        if !override_dir.trim().is_empty() {
            let p = PathBuf::from(override_dir);
            let _ = fs::create_dir_all(&p);
            return p;
        }
    }
    if let Some(pd) = ProjectDirs::from("com", "tomos", "Tomos") {
        let p = pd.data_local_dir().to_path_buf();
        let _ = fs::create_dir_all(&p);
        return p;
    }
    let fallback = PathBuf::from(".tomos_data");
    let _ = fs::create_dir_all(&fallback);
    fallback
}

pub fn covers_dir() -> PathBuf {
    let p = data_dir().join("covers");
    let _ = fs::create_dir_all(&p);
    p
}

pub fn book_cache_dir(book_id: &str) -> PathBuf {
    let p = data_dir().join("cache").join(book_id);
    let _ = fs::create_dir_all(&p);
    p
}

fn library_file() -> PathBuf {
    data_dir().join("library.json")
}

pub fn now_unix() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs() as i64)
        .unwrap_or(0)
}

pub fn load_state_shared() -> Arc<LibraryState> {
    let path = library_file();
    let cache = STATE_CACHE.get_or_init(|| Mutex::new(None));
    if let Ok(guard) = cache.lock() {
        if let Some((cached_path, cached_state)) = guard.as_ref() {
            if cached_path == &path {
                return Arc::clone(cached_state);
            }
        }
    }

    let loaded = Arc::new(if let Ok(raw) = fs::read_to_string(&path) {
        serde_json::from_str::<LibraryState>(&raw).unwrap_or_default()
    } else {
        LibraryState::default()
    });

    if let Ok(mut guard) = cache.lock() {
        *guard = Some((path, Arc::clone(&loaded)));
    }
    loaded
}

pub fn load_state() -> LibraryState {
    (*load_state_shared()).clone()
}

pub fn save_state(state: &LibraryState) -> Result<(), String> {
    let path = library_file();
    if let Some(parent) = path.parent() {
        fs::create_dir_all(parent).map_err(|e| format!("Cannot create data dir: {}", e))?;
    }
    let tmp = path.with_extension("json.tmp");
    let json = serde_json::to_string(state)
        .map_err(|e| format!("Serialize library error: {}", e))?;
    fs::write(&tmp, json).map_err(|e| format!("Write temp library error: {}", e))?;
    if path.exists() {
        let _ = fs::remove_file(&path);
    }
    fs::rename(&tmp, &path).map_err(|e| format!("Commit library error: {}", e))?;

    let cache = STATE_CACHE.get_or_init(|| Mutex::new(None));
    if let Ok(mut guard) = cache.lock() {
        *guard = Some((path, Arc::new(state.clone())));
    }
    Ok(())
}

fn push_hex_bytes(out: &mut String, bytes: &[u8]) {
    const HEX: &[u8; 16] = b"0123456789abcdef";
    for &b in bytes {
        out.push(HEX[(b >> 4) as usize] as char);
        out.push(HEX[(b & 0x0f) as usize] as char);
    }
}

fn compute_book_id(canonical_path: &str) -> String {
    let mut hasher = Sha256::new();
    hasher.update(canonical_path.to_ascii_lowercase().as_bytes());
    let digest = hasher.finalize();
    let mut hex = String::with_capacity(16);
    push_hex_bytes(&mut hex, &digest[..8]);
    hex
}

fn make_unique_id(prefix: &str, seed: &str) -> String {
    let mut hasher = Sha256::new();
    hasher.update(seed.as_bytes());
    hasher.update(now_unix().to_le_bytes());
    let digest = hasher.finalize();
    let mut hex = String::with_capacity(prefix.len() + 13);
    hex.push_str(prefix);
    hex.push('_');
    push_hex_bytes(&mut hex, &digest[..6]);
    hex
}

pub fn import_book(path: &Path) -> Result<BookEntry, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let (entry, is_new) = import_book_into_state(path, &mut state)?;
    if is_new {
        save_state(&state)?;
    }
    Ok(entry)
}

fn import_book_into_state(path: &Path, state: &mut LibraryState) -> Result<(BookEntry, bool), String> {
    if !path.exists() || !path.is_file() {
        return Err(format!("File not found: {}", path.display()));
    }

    let ext = path
        .extension()
        .map(|e| e.to_string_lossy().into_owned())
        .unwrap_or_default();
    let format = BookFormat::from_extension(&ext)
        .ok_or_else(|| format!("Unsupported format '.{}'. Supported: EPUB, PDF, CBZ.", ext))?;

    let abs_path = fs::canonicalize(path).unwrap_or_else(|_| path.to_path_buf());
    let clean_path = abs_path
        .to_string_lossy()
        .trim_start_matches(r"\\?\")
        .to_string();

    let id = compute_book_id(&clean_path);
    if let Some(existing) = state.books.iter().find(|b| b.id == id) {
        return Ok((existing.clone(), false));
    }

    let file_size = fs::metadata(&abs_path).map(|m| m.len()).unwrap_or(0);
    let stem = path
        .file_stem()
        .map(|s| s.to_string_lossy().into_owned())
        .unwrap_or_else(|| "Untitled".to_string());

    let (title, author, publisher, language, description, total_units, cover_path) = match format {
        BookFormat::Epub => {
            let meta = epub::read_metadata(&abs_path)?;
            let cov = if let Some((bytes, cext)) = meta.cover_bytes {
                let out = covers_dir().join(format!("{}.{}", id, cext));
                if fs::write(&out, bytes).is_ok() {
                    Some(out.to_string_lossy().into_owned())
                } else {
                    None
                }
            } else {
                None
            };
            (
                meta.title,
                meta.author,
                meta.publisher,
                meta.language,
                meta.description,
                meta.total_chapters,
                cov,
            )
        }
        BookFormat::Cbz => {
            let (pages, cov_opt) = cbz::extract_cover(&abs_path)?;
            let cov = if let Some((bytes, cext)) = cov_opt {
                let out = covers_dir().join(format!("{}.{}", id, cext));
                if fs::write(&out, bytes).is_ok() {
                    Some(out.to_string_lossy().into_owned())
                } else {
                    None
                }
            } else {
                None
            };
            (
                clean_title_from_filename(&stem),
                "Manga / Comic".to_string(),
                String::new(),
                String::new(),
                String::new(),
                pages,
                cov,
            )
        }
        BookFormat::Pdf => (
            clean_title_from_filename(&stem),
            "PDF Document".to_string(),
            String::new(),
            String::new(),
            String::new(),
            0,
            None,
        ),
    };

    let entry = BookEntry {
        id,
        file_path: clean_path,
        format,
        title,
        author,
        publisher,
        language,
        description,
        cover_path,
        total_units,
        current_unit: 0,
        current_progress: 0.0,
        scroll_ratio: 0.0,
        scroll_offset: 0.0,
        reader_zoom: 1.0,
        file_size_bytes: file_size,
        added_at_unix: now_unix(),
        last_read_unix: 0,
        is_favorite: false,
        is_finished: false,
        reading_seconds: 0,
        collections: Vec::new(),
        series: String::new(),
        series_index: None,
        rating: 0,
        tags: Vec::new(),
    };

    state.books.insert(0, entry.clone());
    Ok((entry, true))
}

fn clean_title_from_filename(stem: &str) -> String {
    let replaced = stem.replace('_', " ").replace('.', " ");
    let mut out = String::new();
    let mut last_space = true;
    for ch in replaced.chars() {
        if ch.is_whitespace() {
            if !last_space {
                out.push(' ');
                last_space = true;
            }
        } else {
            out.push(ch);
            last_space = false;
        }
    }
    let trimmed = out.trim();
    if trimmed.is_empty() {
        stem.to_string()
    } else {
        trimmed.to_string()
    }
}

pub fn import_folder(folder: &Path) -> Result<ImportFolderResult, String> {
    if !folder.exists() || !folder.is_dir() {
        return Err(format!("Folder not found: {}", folder.display()));
    }

    let abs_folder = fs::canonicalize(folder)
        .unwrap_or_else(|_| folder.to_path_buf())
        .to_string_lossy()
        .trim_start_matches(r"\\?\")
        .to_string();

    let _guard = lock_state_write();
    let mut state = load_state();
    let mut imported = Vec::new();
    let mut skipped_existing = 0usize;
    let mut failed = 0usize;

    for entry in WalkDir::new(folder).max_depth(6).into_iter().flatten() {
        if !entry.file_type().is_file() {
            continue;
        }
        let ext = entry
            .path()
            .extension()
            .map(|e| e.to_string_lossy().into_owned())
            .unwrap_or_default();
        if BookFormat::from_extension(&ext).is_none() {
            continue;
        }
        match import_book_into_state(entry.path(), &mut state) {
            Ok((book, is_new)) => {
                if is_new {
                    imported.push(book);
                } else {
                    skipped_existing += 1;
                }
            }
            Err(_) => failed += 1,
        }
    }

    // Remember watched folder & commit once
    let mut dirty = !imported.is_empty();
    if !state
        .watched_folders
        .iter()
        .any(|f| f.eq_ignore_ascii_case(&abs_folder))
    {
        state.watched_folders.push(abs_folder);
        dirty = true;
    }
    if dirty {
        save_state(&state)?;
    }

    Ok(ImportFolderResult {
        imported,
        skipped_existing,
        failed,
    })
}

pub fn remove_book(book_id: &str) -> Result<bool, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let before = state.books.len();
    if let Some(book) = state.books.iter().find(|b| b.id == book_id) {
        if let Some(cov) = &book.cover_path {
            let _ = fs::remove_file(cov);
        }
    }
    let _ = fs::remove_dir_all(book_cache_dir(book_id));

    state.books.retain(|b| b.id != book_id);
    state.bookmarks.retain(|bm| bm.book_id != book_id);
    state.highlights.retain(|hl| hl.book_id != book_id);
    let removed = state.books.len() < before;
    save_state(&state)?;
    Ok(removed)
}

pub fn update_progress(
    book_id: &str,
    current_unit: usize,
    total_units: Option<usize>,
    progress: f64,
    add_seconds: u64,
) -> Result<BookEntry, String> {
    update_progress_exact(book_id, current_unit, total_units, progress, -1.0, -1.0, -1.0, add_seconds)
}

#[allow(clippy::too_many_arguments)]
pub fn update_progress_exact(
    book_id: &str,
    current_unit: usize,
    total_units: Option<usize>,
    progress: f64,
    scroll_ratio: f64,
    scroll_offset: f64,
    reader_zoom: f64,
    add_seconds: u64,
) -> Result<BookEntry, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let book = state
        .books
        .iter_mut()
        .find(|b| b.id == book_id)
        .ok_or_else(|| format!("Book '{}' not found", book_id))?;

    if let Some(tu) = total_units {
        if tu > 0 {
            book.total_units = tu;
        }
    }
    book.current_unit = current_unit;
    book.current_progress = progress.clamp(0.0, 1.0);
    if scroll_ratio >= 0.0 && scroll_ratio.is_finite() {
        book.scroll_ratio = scroll_ratio.clamp(0.0, 1.0);
    }
    if scroll_offset >= 0.0 && scroll_offset.is_finite() {
        book.scroll_offset = scroll_offset;
    }
    if reader_zoom > 0.1 && reader_zoom.is_finite() {
        book.reader_zoom = reader_zoom.clamp(0.5, 3.0);
    }
    book.last_read_unix = now_unix();
    book.reading_seconds = book.reading_seconds.saturating_add(add_seconds);
    if book.current_progress >= 0.985 {
        book.is_finished = true;
    }

    let cloned = book.clone();
    save_state(&state)?;
    Ok(cloned)
}

#[allow(clippy::too_many_arguments)]
pub fn update_book_details(
    book_id: &str,
    title: Option<String>,
    author: Option<String>,
    publisher: Option<String>,
    language: Option<String>,
    description: Option<String>,
    series: Option<String>,
    series_index: Option<Option<f64>>,
    rating: Option<u8>,
    tags: Option<Vec<String>>,
    cover_source_path: Option<String>,
) -> Result<BookEntry, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let book = state
        .books
        .iter_mut()
        .find(|b| b.id == book_id)
        .ok_or_else(|| format!("Book '{}' not found", book_id))?;

    if let Some(t) = title {
        if !t.trim().is_empty() {
            book.title = t.trim().to_string();
        }
    }
    if let Some(a) = author {
        if !a.trim().is_empty() {
            book.author = a.trim().to_string();
        }
    }
    if let Some(p) = publisher {
        book.publisher = p.trim().to_string();
    }
    if let Some(l) = language {
        book.language = l.trim().to_string();
    }
    if let Some(d) = description {
        book.description = d.trim().to_string();
    }
    if let Some(s) = series {
        book.series = s.trim().to_string();
    }
    if let Some(si) = series_index {
        book.series_index = si.filter(|v| v.is_finite() && *v >= 0.0);
    }
    if let Some(r) = rating {
        book.rating = r.min(5);
    }
    if let Some(tgs) = tags {
        let mut clean = Vec::new();
        for t in tgs {
            let trimmed = t.trim();
            if !trimmed.is_empty() && !clean.iter().any(|x: &String| x.eq_ignore_ascii_case(trimmed)) {
                clean.push(trimmed.to_string());
            }
        }
        book.tags = clean;
    }
    if let Some(src) = cover_source_path {
        let trimmed = src.trim();
        if !trimmed.is_empty() {
            let src_path = Path::new(trimmed);
            if src_path.exists() && src_path.is_file() {
                let ext = src_path
                    .extension()
                    .map(|e| e.to_string_lossy().to_ascii_lowercase())
                    .filter(|e| matches!(e.as_str(), "jpg" | "jpeg" | "png" | "webp" | "bmp"))
                    .unwrap_or_else(|| "png".to_string());
                let dest = covers_dir().join(format!("{}_custom_{}.{}", book.id, now_unix(), ext));
                if fs::copy(src_path, &dest).is_ok() {
                    if let Some(old_cov) = &book.cover_path {
                        if old_cov != trimmed {
                            let _ = fs::remove_file(old_cov);
                        }
                    }
                    book.cover_path = Some(dest.to_string_lossy().into_owned());
                }
            }
        }
    }

    let cloned = book.clone();
    save_state(&state)?;
    Ok(cloned)
}

pub fn update_book_meta(
    book_id: &str,
    title: Option<String>,
    author: Option<String>,
    cover_path: Option<String>,
    total_units: Option<usize>,
    is_favorite: Option<bool>,
    is_finished: Option<bool>,
) -> Result<BookEntry, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let book = state
        .books
        .iter_mut()
        .find(|b| b.id == book_id)
        .ok_or_else(|| format!("Book '{}' not found", book_id))?;

    if let Some(t) = title {
        if !t.trim().is_empty() {
            book.title = t.trim().to_string();
        }
    }
    if let Some(a) = author {
        if !a.trim().is_empty() {
            book.author = a.trim().to_string();
        }
    }
    if let Some(c) = cover_path {
        if !c.trim().is_empty() {
            book.cover_path = Some(c);
        }
    }
    if let Some(tu) = total_units {
        if tu > 0 {
            book.total_units = tu;
        }
    }
    if let Some(fav) = is_favorite {
        book.is_favorite = fav;
    }
    if let Some(fin) = is_finished {
        book.is_finished = fin;
    }

    let cloned = book.clone();
    save_state(&state)?;
    Ok(cloned)
}

pub fn add_bookmark(book_id: &str, unit_index: usize, label: &str) -> Result<Bookmark, String> {
    add_bookmark_exact(book_id, unit_index, 0.0, label)
}

pub fn add_bookmark_exact(
    book_id: &str,
    unit_index: usize,
    scroll_ratio: f64,
    label: &str,
) -> Result<Bookmark, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let clamped_ratio = if scroll_ratio.is_finite() {
        scroll_ratio.clamp(0.0, 1.0)
    } else {
        0.0
    };
    let bm = Bookmark {
        id: make_unique_id("bm", &format!("{}:{}:{:.4}", book_id, unit_index, clamped_ratio)),
        book_id: book_id.to_string(),
        unit_index,
        scroll_ratio: clamped_ratio,
        label: if label.trim().is_empty() {
            format!("Position {}", unit_index + 1)
        } else {
            label.trim().to_string()
        },
        created_at_unix: now_unix(),
    };
    state.bookmarks.insert(0, bm.clone());
    save_state(&state)?;
    Ok(bm)
}

pub fn remove_bookmark(bookmark_id: &str) -> Result<bool, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let before = state.bookmarks.len();
    state.bookmarks.retain(|b| b.id != bookmark_id);
    save_state(&state)?;
    Ok(state.bookmarks.len() < before)
}

pub fn add_highlight(
    book_id: &str,
    unit_index: usize,
    paragraph_index: usize,
    quote: &str,
    note: &str,
    color: &str,
) -> Result<Highlight, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let clean_color = match color.trim().to_ascii_lowercase().as_str() {
        "mint" | "sky" | "rose" => color.trim().to_ascii_lowercase(),
        _ => "yellow".to_string(),
    };
    let hl = Highlight {
        id: make_unique_id("hl", &format!("{}:{}:{}:{}", book_id, unit_index, paragraph_index, quote)),
        book_id: book_id.to_string(),
        unit_index,
        paragraph_index,
        quote: quote.trim().to_string(),
        note: note.trim().to_string(),
        color: clean_color,
        created_at_unix: now_unix(),
    };
    state.highlights.insert(0, hl.clone());
    save_state(&state)?;
    Ok(hl)
}

pub fn update_highlight(highlight_id: &str, note: &str, color: &str) -> Result<Highlight, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let hl = state
        .highlights
        .iter_mut()
        .find(|h| h.id == highlight_id)
        .ok_or_else(|| format!("Highlight '{}' not found", highlight_id))?;
    hl.note = note.trim().to_string();
    hl.color = match color.trim().to_ascii_lowercase().as_str() {
        "mint" | "sky" | "rose" => color.trim().to_ascii_lowercase(),
        _ => "yellow".to_string(),
    };
    let cloned = hl.clone();
    save_state(&state)?;
    Ok(cloned)
}

pub fn remove_highlight(highlight_id: &str) -> Result<bool, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let before = state.highlights.len();
    state.highlights.retain(|h| h.id != highlight_id);
    save_state(&state)?;
    Ok(state.highlights.len() < before)
}

pub fn create_collection(name: &str) -> Result<Collection, String> {
    let clean = name.trim();
    if clean.is_empty() {
        return Err("Collection name cannot be empty.".to_string());
    }
    let _guard = lock_state_write();
    let mut state = load_state();
    if let Some(existing) = state
        .collections
        .iter()
        .find(|c| c.name.eq_ignore_ascii_case(clean))
    {
        return Ok(existing.clone());
    }
    let col = Collection {
        id: make_unique_id("col", clean),
        name: clean.to_string(),
        created_at_unix: now_unix(),
    };
    state.collections.push(col.clone());
    save_state(&state)?;
    Ok(col)
}

pub fn delete_collection(collection_id: &str) -> Result<bool, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let before = state.collections.len();
    state.collections.retain(|c| c.id != collection_id);
    for book in &mut state.books {
        book.collections.retain(|cid| cid != collection_id);
    }
    save_state(&state)?;
    Ok(state.collections.len() < before)
}

pub fn rename_collection(collection_id: &str, new_name: &str) -> Result<Collection, String> {
    let clean = new_name.trim();
    if clean.is_empty() {
        return Err("Collection name cannot be empty.".to_string());
    }
    let _guard = lock_state_write();
    let mut state = load_state();
    let col = state
        .collections
        .iter_mut()
        .find(|c| c.id == collection_id)
        .ok_or_else(|| format!("Collection '{}' not found", collection_id))?;
    col.name = clean.to_string();
    let cloned = col.clone();
    save_state(&state)?;
    Ok(cloned)
}

pub fn export_notes_markdown(book_id: Option<&str>) -> Result<String, String> {
    let state = load_state_shared();
    let mut out = String::new();
    let target_books: Vec<&BookEntry> = match book_id {
        Some(id) if !id.trim().is_empty() => state.books.iter().filter(|b| b.id == id).collect(),
        _ => state.books.iter().collect(),
    };

    for book in target_books {
        let hls: Vec<&Highlight> = state.highlights.iter().filter(|h| h.book_id == book.id).collect();
        let bms: Vec<&Bookmark> = state.bookmarks.iter().filter(|b| b.book_id == book.id).collect();
        if hls.is_empty() && bms.is_empty() && book_id.is_none() {
            continue;
        }
        out.push_str(&format!("# {}\n", book.title));
        if !book.author.is_empty() {
            out.push_str(&format!("*{}*\n", book.author));
        }
        out.push('\n');

        if !hls.is_empty() {
            out.push_str("## Highlights & Notes\n\n");
            for hl in hls {
                out.push_str(&format!("> {}\n", hl.quote.replace('\n', "\n> ")));
                if !hl.note.is_empty() {
                    out.push_str(&format!("\n**Note:** {}\n", hl.note));
                }
                out.push_str(&format!(
                    "\n*Unit {} • {}*\n\n---\n\n",
                    hl.unit_index + 1,
                    hl.color
                ));
            }
        }

        if !bms.is_empty() {
            out.push_str("## Bookmarks\n\n");
            for bm in bms {
                let pct = (bm.scroll_ratio * 100.0).round() as u32;
                out.push_str(&format!(
                    "- **{}** (Unit {}, {}%)\n",
                    bm.label,
                    bm.unit_index + 1,
                    pct
                ));
            }
            out.push('\n');
        }
    }

    if out.trim().is_empty() {
        out.push_str("# Tomos Notes\n\nNo highlights or bookmarks yet.\n");
    }
    Ok(out)
}

pub fn set_book_collection(book_id: &str, collection_id: &str, included: bool) -> Result<BookEntry, String> {
    let _guard = lock_state_write();
    let mut state = load_state();
    let book = state
        .books
        .iter_mut()
        .find(|b| b.id == book_id)
        .ok_or_else(|| format!("Book '{}' not found", book_id))?;

    if included {
        if !book.collections.iter().any(|c| c == collection_id) {
            book.collections.push(collection_id.to_string());
        }
    } else {
        book.collections.retain(|c| c != collection_id);
    }

    let cloned = book.clone();
    save_state(&state)?;
    Ok(cloned)
}
