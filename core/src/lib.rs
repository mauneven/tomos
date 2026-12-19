pub mod cbz;
pub mod epub;
pub mod library;
pub mod models;

use serde::Serialize;
use std::ffi::{CStr, CString};
use std::os::raw::c_char;
use std::panic::catch_unwind;
use std::path::Path;

#[derive(Serialize)]
struct FfiEnvelope<T: Serialize> {
    ok: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    data: Option<T>,
    #[serde(skip_serializing_if = "Option::is_none")]
    error: Option<String>,
}

fn to_c_json<T: Serialize>(res: Result<T, String>) -> *mut c_char {
    let env = match res {
        Ok(v) => FfiEnvelope {
            ok: true,
            data: Some(v),
            error: None,
        },
        Err(e) => FfiEnvelope {
            ok: false,
            data: None,
            error: Some(e),
        },
    };
    let s = serde_json::to_string(&env)
        .unwrap_or_else(|_| r#"{"ok":false,"error":"Serialization failure"}"#.to_string());
    CString::new(s)
        .unwrap_or_else(|_| CString::new(r#"{"ok":false,"error":"Invalid CString"}"#).unwrap())
        .into_raw()
}

fn ffi_guard<T, F>(f: F) -> *mut c_char
where
    T: Serialize,
    F: FnOnce() -> Result<T, String> + std::panic::UnwindSafe,
{
    match catch_unwind(f) {
        Ok(res) => to_c_json(res),
        Err(_) => to_c_json::<serde_json::Value>(Err("Internal Rust core panic caught safely".to_string())),
    }
}

unsafe fn read_cstr(ptr: *const c_char) -> String {
    if ptr.is_null() {
        return String::new();
    }
    CStr::from_ptr(ptr).to_string_lossy().into_owned()
}

#[no_mangle]
pub extern "C" fn tomos_free_string(ptr: *mut c_char) {
    if !ptr.is_null() {
        unsafe {
            let _ = CString::from_raw(ptr);
        }
    }
}

#[no_mangle]
pub extern "C" fn tomos_get_data_dir() -> *mut c_char {
    ffi_guard(|| Ok(library::data_dir().to_string_lossy().into_owned()))
}

#[no_mangle]
pub extern "C" fn tomos_get_library() -> *mut c_char {
    match catch_unwind(|| {
        let state = library::load_state_shared();
        to_c_json(Ok(state.as_ref()))
    }) {
        Ok(ptr) => ptr,
        Err(_) => to_c_json::<serde_json::Value>(Err("Internal Rust core panic caught safely".to_string())),
    }
}

#[no_mangle]
pub extern "C" fn tomos_release_reader_caches() {
    let _ = catch_unwind(|| {
        epub::clear_reader_caches();
        cbz::clear_reader_caches();
    });
}

#[no_mangle]
pub extern "C" fn tomos_import_book(path_ptr: *const c_char) -> *mut c_char {
    let path_str = unsafe { read_cstr(path_ptr) };
    ffi_guard(move || library::import_book(Path::new(&path_str)))
}

#[no_mangle]
pub extern "C" fn tomos_import_folder(folder_ptr: *const c_char) -> *mut c_char {
    let folder_str = unsafe { read_cstr(folder_ptr) };
    ffi_guard(move || library::import_folder(Path::new(&folder_str)))
}

#[no_mangle]
pub extern "C" fn tomos_remove_book(book_id_ptr: *const c_char) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    ffi_guard(move || library::remove_book(&book_id))
}

#[no_mangle]
pub extern "C" fn tomos_update_progress(
    book_id_ptr: *const c_char,
    current_unit: u32,
    total_units: u32,
    progress: f64,
    add_seconds: u64,
) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    ffi_guard(move || {
        let tu = if total_units > 0 { Some(total_units as usize) } else { None };
        library::update_progress(&book_id, current_unit as usize, tu, progress, add_seconds)
    })
}

#[no_mangle]
pub extern "C" fn tomos_update_progress_exact(
    book_id_ptr: *const c_char,
    current_unit: u32,
    total_units: u32,
    progress: f64,
    scroll_ratio: f64,
    scroll_offset: f64,
    reader_zoom: f64,
    add_seconds: u64,
) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    ffi_guard(move || {
        let tu = if total_units > 0 { Some(total_units as usize) } else { None };
        library::update_progress_exact(
            &book_id,
            current_unit as usize,
            tu,
            progress,
            scroll_ratio,
            scroll_offset,
            reader_zoom,
            add_seconds,
        )
    })
}

#[no_mangle]
pub extern "C" fn tomos_update_book_details(
    book_id_ptr: *const c_char,
    title_ptr: *const c_char,
    author_ptr: *const c_char,
    publisher_ptr: *const c_char,
    language_ptr: *const c_char,
    description_ptr: *const c_char,
    series_ptr: *const c_char,
    series_index: f64, // < 0 means clear
    rating: i32,       // -1 unchanged, 0..5 set
    tags_csv_ptr: *const c_char,
    cover_source_ptr: *const c_char,
) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    let title = unsafe { read_cstr(title_ptr) };
    let author = unsafe { read_cstr(author_ptr) };
    let publisher = unsafe { read_cstr(publisher_ptr) };
    let language = unsafe { read_cstr(language_ptr) };
    let description = unsafe { read_cstr(description_ptr) };
    let series = unsafe { read_cstr(series_ptr) };
    let tags_csv = unsafe { read_cstr(tags_csv_ptr) };
    let cover_src = unsafe { read_cstr(cover_source_ptr) };
    ffi_guard(move || {
        let tags: Vec<String> = tags_csv
            .split([',', ';'])
            .map(|s| s.trim().to_string())
            .filter(|s| !s.is_empty())
            .collect();
        library::update_book_details(
            &book_id,
            if title.is_empty() { None } else { Some(title) },
            if author.is_empty() { None } else { Some(author) },
            Some(publisher),
            Some(language),
            Some(description),
            Some(series),
            Some(if series_index >= 0.0 && series_index.is_finite() {
                Some(series_index)
            } else {
                None
            }),
            if rating >= 0 { Some(rating as u8) } else { None },
            Some(tags),
            if cover_src.is_empty() { None } else { Some(cover_src) },
        )
    })
}

#[no_mangle]
pub extern "C" fn tomos_update_book_meta(
    book_id_ptr: *const c_char,
    title_ptr: *const c_char,
    author_ptr: *const c_char,
    cover_path_ptr: *const c_char,
    total_units: u32,
    favorite_tri: i32, // -1 unchanged, 0 false, 1 true
    finished_tri: i32, // -1 unchanged, 0 false, 1 true
) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    let title = unsafe { read_cstr(title_ptr) };
    let author = unsafe { read_cstr(author_ptr) };
    let cover = unsafe { read_cstr(cover_path_ptr) };
    ffi_guard(move || {
        library::update_book_meta(
            &book_id,
            if title.is_empty() { None } else { Some(title) },
            if author.is_empty() { None } else { Some(author) },
            if cover.is_empty() { None } else { Some(cover) },
            if total_units > 0 { Some(total_units as usize) } else { None },
            match favorite_tri {
                0 => Some(false),
                1 => Some(true),
                _ => None,
            },
            match finished_tri {
                0 => Some(false),
                1 => Some(true),
                _ => None,
            },
        )
    })
}

#[no_mangle]
pub extern "C" fn tomos_epub_get_toc(path_ptr: *const c_char) -> *mut c_char {
    let path_str = unsafe { read_cstr(path_ptr) };
    ffi_guard(move || epub::read_toc(Path::new(&path_str)))
}

#[no_mangle]
pub extern "C" fn tomos_epub_get_chapter(
    book_id_ptr: *const c_char,
    path_ptr: *const c_char,
    chapter_index: u32,
) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    let path_str = unsafe { read_cstr(path_ptr) };
    ffi_guard(move || {
        let cache = library::book_cache_dir(&book_id);
        epub::read_chapter(Path::new(&path_str), chapter_index as usize, Some(&cache))
    })
}

#[no_mangle]
pub extern "C" fn tomos_epub_search(
    path_ptr: *const c_char,
    query_ptr: *const c_char,
    max_results: u32,
) -> *mut c_char {
    let path_str = unsafe { read_cstr(path_ptr) };
    let query = unsafe { read_cstr(query_ptr) };
    ffi_guard(move || epub::search_book(Path::new(&path_str), &query, max_results as usize))
}

#[no_mangle]
pub extern "C" fn tomos_cbz_get_page(
    book_id_ptr: *const c_char,
    path_ptr: *const c_char,
    page_index: u32,
) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    let path_str = unsafe { read_cstr(path_ptr) };
    ffi_guard(move || {
        let cache = library::book_cache_dir(&book_id);
        cbz::extract_page(Path::new(&path_str), page_index as usize, &cache)
    })
}

#[no_mangle]
pub extern "C" fn tomos_add_bookmark(
    book_id_ptr: *const c_char,
    unit_index: u32,
    label_ptr: *const c_char,
) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    let label = unsafe { read_cstr(label_ptr) };
    ffi_guard(move || library::add_bookmark(&book_id, unit_index as usize, &label))
}

#[no_mangle]
pub extern "C" fn tomos_add_bookmark_exact(
    book_id_ptr: *const c_char,
    unit_index: u32,
    scroll_ratio: f64,
    label_ptr: *const c_char,
) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    let label = unsafe { read_cstr(label_ptr) };
    ffi_guard(move || library::add_bookmark_exact(&book_id, unit_index as usize, scroll_ratio, &label))
}

#[no_mangle]
pub extern "C" fn tomos_remove_bookmark(bookmark_id_ptr: *const c_char) -> *mut c_char {
    let bm_id = unsafe { read_cstr(bookmark_id_ptr) };
    ffi_guard(move || library::remove_bookmark(&bm_id))
}

#[no_mangle]
pub extern "C" fn tomos_add_highlight(
    book_id_ptr: *const c_char,
    unit_index: u32,
    paragraph_index: u32,
    quote_ptr: *const c_char,
    note_ptr: *const c_char,
    color_ptr: *const c_char,
) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    let quote = unsafe { read_cstr(quote_ptr) };
    let note = unsafe { read_cstr(note_ptr) };
    let color = unsafe { read_cstr(color_ptr) };
    ffi_guard(move || {
        library::add_highlight(
            &book_id,
            unit_index as usize,
            paragraph_index as usize,
            &quote,
            &note,
            &color,
        )
    })
}

#[no_mangle]
pub extern "C" fn tomos_update_highlight(
    highlight_id_ptr: *const c_char,
    note_ptr: *const c_char,
    color_ptr: *const c_char,
) -> *mut c_char {
    let hl_id = unsafe { read_cstr(highlight_id_ptr) };
    let note = unsafe { read_cstr(note_ptr) };
    let color = unsafe { read_cstr(color_ptr) };
    ffi_guard(move || library::update_highlight(&hl_id, &note, &color))
}

#[no_mangle]
pub extern "C" fn tomos_remove_highlight(highlight_id_ptr: *const c_char) -> *mut c_char {
    let hl_id = unsafe { read_cstr(highlight_id_ptr) };
    ffi_guard(move || library::remove_highlight(&hl_id))
}

#[no_mangle]
pub extern "C" fn tomos_create_collection(name_ptr: *const c_char) -> *mut c_char {
    let name = unsafe { read_cstr(name_ptr) };
    ffi_guard(move || library::create_collection(&name))
}

#[no_mangle]
pub extern "C" fn tomos_delete_collection(collection_id_ptr: *const c_char) -> *mut c_char {
    let col_id = unsafe { read_cstr(collection_id_ptr) };
    ffi_guard(move || library::delete_collection(&col_id))
}

#[no_mangle]
pub extern "C" fn tomos_rename_collection(
    collection_id_ptr: *const c_char,
    new_name_ptr: *const c_char,
) -> *mut c_char {
    let col_id = unsafe { read_cstr(collection_id_ptr) };
    let new_name = unsafe { read_cstr(new_name_ptr) };
    ffi_guard(move || library::rename_collection(&col_id, &new_name))
}

#[no_mangle]
pub extern "C" fn tomos_export_notes_markdown(book_id_ptr: *const c_char) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    ffi_guard(move || {
        library::export_notes_markdown(if book_id.is_empty() {
            None
        } else {
            Some(book_id.as_str())
        })
    })
}

#[no_mangle]
pub extern "C" fn tomos_set_book_collection(
    book_id_ptr: *const c_char,
    collection_id_ptr: *const c_char,
    included: i32,
) -> *mut c_char {
    let book_id = unsafe { read_cstr(book_id_ptr) };
    let col_id = unsafe { read_cstr(collection_id_ptr) };
    ffi_guard(move || library::set_book_collection(&book_id, &col_id, included != 0))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;
    use std::path::PathBuf;
    use zip::write::SimpleFileOptions;
    use zip::ZipWriter;

    fn build_sample_epub(dest: &Path) {
        let file = std::fs::File::create(dest).unwrap();
        let mut zip = ZipWriter::new(file);
        let opts = SimpleFileOptions::default();

        zip.start_file("mimetype", opts).unwrap();
        zip.write_all(b"application/epub+zip").unwrap();

        zip.start_file("META-INF/container.xml", opts).unwrap();
        zip.write_all(
            br#"<?xml version="1.0"?>
<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
  <rootfiles>
    <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
  </rootfiles>
</container>"#,
        )
        .unwrap();

        zip.start_file("OEBPS/content.opf", opts).unwrap();
        zip.write_all(
            br#"<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://www.idpf.org/2007/opf" version="3.0">
  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
    <dc:title>Meditations &amp; Notes</dc:title>
    <dc:creator>Marcus Aurelius</dc:creator>
    <dc:publisher>Tomos Press</dc:publisher>
    <dc:language>en</dc:language>
    <dc:description>Timeless reflections on clarity &mdash; and resilience.</dc:description>
  </metadata>
  <manifest>
    <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
    <item id="cover" href="cover.png" media-type="image/png" properties="cover-image"/>
    <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml"/>
    <item id="ch2" href="ch2.xhtml" media-type="application/xhtml+xml"/>
  </manifest>
  <spine>
    <itemref idref="ch1"/>
    <itemref idref="ch2"/>
  </spine>
</package>"#,
        )
        .unwrap();

        zip.start_file("OEBPS/nav.xhtml", opts).unwrap();
        zip.write_all(
            br#"<?xml version="1.0" encoding="utf-8"?>
<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
<body>
  <nav epub:type="toc">
    <ol>
      <li><a href="ch1.xhtml">Book I: Debts and Lessons</a></li>
      <li><a href="ch2.xhtml">Book II: On the River Gran</a></li>
    </ol>
  </nav>
</body>
</html>"#,
        )
        .unwrap();

        // 1x1 PNG pixel as cover
        let tiny_png: [u8; 67] = [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48,
            0x44, 0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00,
            0x00, 0x1F, 0x15, 0xC4, 0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41, 0x54, 0x78,
            0x9C, 0x63, 0x00, 0x01, 0x00, 0x00, 0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
            0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
        ];
        zip.start_file("OEBPS/cover.png", opts).unwrap();
        zip.write_all(&tiny_png).unwrap();

        zip.start_file("OEBPS/ch1.xhtml", opts).unwrap();
        zip.write_all(
            br#"<html xmlns="http://www.w3.org/1999/xhtml"><head><title>Book I</title></head><body>
<h1>Book I: Debts and Lessons</h1>
<p>From my grandfather Verus I learned good morals and the government of my temper.</p>
<blockquote>Waste no more time arguing about what a good man should be. Be one.</blockquote>
</body></html>"#,
        )
        .unwrap();

        zip.start_file("OEBPS/ch2.xhtml", opts).unwrap();
        zip.write_all(
            br#"<html xmlns="http://www.w3.org/1999/xhtml"><body>
<h1>Book II: On the River Gran</h1>
<p>You have power over your mind &mdash; not outside events. Realize this, and you will find strength.</p>
</body></html>"#,
        )
        .unwrap();

        zip.finish().unwrap();
    }

    fn build_sample_cbz(dest: &Path) {
        let file = std::fs::File::create(dest).unwrap();
        let mut zip = ZipWriter::new(file);
        let opts = SimpleFileOptions::default();
        for name in ["page_10.jpg", "page_2.jpg", "page_1.jpg", "__MACOSX/._page_1.jpg"] {
            zip.start_file(name, opts).unwrap();
            zip.write_all(name.as_bytes()).unwrap();
        }
        zip.finish().unwrap();
    }

    #[test]
    fn epub_metadata_toc_chapter_and_search() {
        let tmp = std::env::temp_dir().join("tomos_test_epub");
        let _ = std::fs::remove_dir_all(&tmp);
        std::fs::create_dir_all(&tmp).unwrap();
        let epub_path = tmp.join("meditations.epub");
        build_sample_epub(&epub_path);

        let meta = epub::read_metadata(&epub_path).unwrap();
        assert_eq!(meta.title, "Meditations & Notes");
        assert_eq!(meta.author, "Marcus Aurelius");
        assert_eq!(meta.total_chapters, 2);
        assert!(meta.cover_bytes.is_some());

        let toc = epub::read_toc(&epub_path).unwrap();
        assert_eq!(toc.len(), 2);
        assert_eq!(toc[0].title, "Book I: Debts and Lessons");
        assert_eq!(toc[1].chapter_index, 1);

        let ch1 = epub::read_chapter(&epub_path, 0, None).unwrap();
        assert_eq!(ch1.blocks.len(), 3);
        assert_eq!(ch1.blocks[0].kind, "h1");
        assert_eq!(ch1.blocks[2].kind, "quote");

        let hits = epub::search_book(&epub_path, "power over your mind", 10).unwrap();
        assert_eq!(hits.len(), 1);
        assert_eq!(hits[0].chapter_index, 1);
        assert!(hits[0].snippet.contains("power over your mind"));

        epub::clear_reader_caches();
        let _ = std::fs::remove_dir_all(&tmp);
    }

    #[test]
    fn cbz_natural_sort_and_extraction() {
        let tmp = std::env::temp_dir().join("tomos_test_cbz");
        let _ = std::fs::remove_dir_all(&tmp);
        std::fs::create_dir_all(&tmp).unwrap();
        let cbz_path = tmp.join("manga_vol1.cbz");
        build_sample_cbz(&cbz_path);

        let entries = cbz::list_image_entries(&cbz_path).unwrap();
        assert_eq!(entries, vec!["page_1.jpg", "page_2.jpg", "page_10.jpg"]);

        let cache = tmp.join("cache");
        let p2 = cbz::extract_page(&cbz_path, 1, &cache).unwrap();
        assert_eq!(p2.page_index, 1);
        assert_eq!(p2.total_pages, 3);
        assert_eq!(p2.page_name, "page_2.jpg");
        assert!(PathBuf::from(&p2.image_path).exists());

        cbz::clear_reader_caches();
        let _ = std::fs::remove_dir_all(&tmp);
    }

    #[test]
    fn cbz_natural_sort_leading_zeros_and_case() {
        let mut names = vec!["ch2/001.png", "ch1/010.png", "ch1/002.png", "Ch1/1.png"];
        names.sort_by(|a, b| cbz::natural_cmp(a, b));
        assert_eq!(names, vec!["Ch1/1.png", "ch1/002.png", "ch1/010.png", "ch2/001.png"]);
    }

    #[test]
    fn library_crud_bookmarks_highlights_collections() {
        let tmp = std::env::temp_dir().join("tomos_test_lib");
        let _ = std::fs::remove_dir_all(&tmp);
        std::fs::create_dir_all(&tmp).unwrap();
        std::env::set_var("TOMOS_DATA_DIR", &tmp);

        let epub_path = tmp.join("sample.epub");
        build_sample_epub(&epub_path);

        let book = library::import_book(&epub_path).unwrap();
        assert_eq!(book.title, "Meditations & Notes");
        assert!(book.cover_path.as_ref().map(|p| Path::new(p).exists()).unwrap_or(false));

        let updated = library::update_progress_exact(&book.id, 1, Some(2), 0.72, 0.44, 620.0, 1.25, 120).unwrap();
        assert_eq!(updated.current_unit, 1);
        assert_eq!(updated.reading_seconds, 120);
        assert!((updated.scroll_ratio - 0.44).abs() < 1e-6);
        assert!((updated.scroll_offset - 620.0).abs() < 1e-6);
        assert!((updated.reader_zoom - 1.25).abs() < 1e-6);

        let detailed = library::update_book_details(
            &book.id,
            Some("Meditations (Annotated)".to_string()),
            Some("Marcus Aurelius".to_string()),
            Some("Stoic Press".to_string()),
            Some("en".to_string()),
            Some("Classic reflections.".to_string()),
            Some("Ancient Philosophy".to_string()),
            Some(Some(1.0)),
            Some(5),
            Some(vec!["stoicism".to_string(), "classics".to_string()]),
            None,
        )
        .unwrap();
        assert_eq!(detailed.title, "Meditations (Annotated)");
        assert_eq!(detailed.series, "Ancient Philosophy");
        assert_eq!(detailed.series_index, Some(1.0));
        assert_eq!(detailed.rating, 5);
        assert_eq!(detailed.tags.len(), 2);

        let bm = library::add_bookmark_exact(&book.id, 1, 0.44, "Favorite passage").unwrap();
        assert!((bm.scroll_ratio - 0.44).abs() < 1e-6);
        let hl = library::add_highlight(&book.id, 0, 2, "Be one.", "Great stoic reminder", "mint").unwrap();
        let md = library::export_notes_markdown(Some(&book.id)).unwrap();
        assert!(md.contains("Be one."));
        assert!(md.contains("Favorite passage"));

        let col = library::create_collection("Philosophy").unwrap();
        let renamed_col = library::rename_collection(&col.id, "Stoic Classics").unwrap();
        assert_eq!(renamed_col.name, "Stoic Classics");
        let book_in_col = library::set_book_collection(&book.id, &col.id, true).unwrap();
        assert!(book_in_col.collections.contains(&col.id));

        let state = library::load_state();
        assert_eq!(state.books.len(), 1);
        assert_eq!(state.bookmarks.len(), 1);
        assert_eq!(state.highlights.len(), 1);
        assert_eq!(state.collections.len(), 1);

        assert!(library::remove_bookmark(&bm.id).unwrap());
        assert!(library::remove_highlight(&hl.id).unwrap());
        assert!(library::remove_book(&book.id).unwrap());
        assert_eq!(library::load_state().books.len(), 0);

        std::env::remove_var("TOMOS_DATA_DIR");
        epub::clear_reader_caches();
        cbz::clear_reader_caches();
        let _ = std::fs::remove_dir_all(&tmp);
    }

    #[test]
    fn ffi_guard_catches_panic_safely() {
        let ptr = ffi_guard::<String, _>(|| panic!("boom"));
        let json = unsafe { CStr::from_ptr(ptr).to_string_lossy().into_owned() };
        tomos_free_string(ptr);
        assert!(json.contains("\"ok\":false"));
    }
}
