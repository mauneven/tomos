use crate::models::{ChapterBlock, ChapterContent, SearchMatch, TocItem};
use quick_xml::events::Event;
use quick_xml::Reader;
use std::borrow::Cow;
use std::collections::HashMap;
use std::fs::File;
use std::io::{BufReader, BufWriter, Read};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::UNIX_EPOCH;
use zip::ZipArchive;

struct ActiveEpubArchive {
    key: String,
    fingerprint: u64,
    archive: ZipArchive<BufReader<File>>,
}

static PKG_CACHE: OnceLock<Mutex<HashMap<String, (u64, Arc<ParsedPackage>)>>> = OnceLock::new();
static ACTIVE_EPUB_ARCHIVE: OnceLock<Mutex<Option<ActiveEpubArchive>>> = OnceLock::new();

fn file_fingerprint(path: &Path) -> u64 {
    std::fs::metadata(path)
        .map(|m| {
            let len = m.len();
            let mtime = m
                .modified()
                .ok()
                .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
                .map(|d| d.as_secs())
                .unwrap_or(0);
            len.wrapping_mul(31).wrapping_add(mtime)
        })
        .unwrap_or(0)
}

pub fn clear_reader_caches() {
    if let Some(m) = ACTIVE_EPUB_ARCHIVE.get() {
        if let Ok(mut guard) = m.lock() {
            *guard = None;
        }
    }
    if let Some(m) = PKG_CACHE.get() {
        if let Ok(mut guard) = m.lock() {
            guard.clear();
            guard.shrink_to_fit();
        }
    }
}

fn with_open_archive<T, F>(epub_path: &Path, fp: u64, f: F) -> Result<T, String>
where
    F: FnOnce(&mut ZipArchive<BufReader<File>>) -> Result<T, String>,
{
    let key = epub_path.to_string_lossy().to_ascii_lowercase();
    let holder = ACTIVE_EPUB_ARCHIVE.get_or_init(|| Mutex::new(None));
    let mut guard = holder.lock().unwrap_or_else(|e| e.into_inner());

    let needs_open = match guard.as_ref() {
        Some(active) => active.key != key || active.fingerprint != fp,
        None => true,
    };

    if needs_open {
        let file = File::open(epub_path).map_err(|e| format!("Cannot open EPUB: {}", e))?;
        let reader = BufReader::with_capacity(64 * 1024, file);
        let archive = ZipArchive::new(reader).map_err(|e| format!("Invalid EPUB zip: {}", e))?;
        *guard = Some(ActiveEpubArchive {
            key,
            fingerprint: fp,
            archive,
        });
    }

    let active = guard.as_mut().expect("active EPUB archive just initialized");
    f(&mut active.archive)
}

fn get_or_parse_package(
    epub_path: &Path,
    fp: u64,
    archive: &mut ZipArchive<BufReader<File>>,
) -> Result<Arc<ParsedPackage>, String> {
    let key = epub_path.to_string_lossy().to_ascii_lowercase();
    let cache = PKG_CACHE.get_or_init(|| Mutex::new(HashMap::new()));
    if let Ok(guard) = cache.lock() {
        if let Some((cached_fp, pkg)) = guard.get(&key) {
            if *cached_fp == fp {
                return Ok(Arc::clone(pkg));
            }
        }
    }
    let pkg = Arc::new(parse_package(archive)?);
    if let Ok(mut guard) = cache.lock() {
        if guard.len() >= 8 {
            guard.clear();
        }
        guard.insert(key, (fp, Arc::clone(&pkg)));
    }
    Ok(pkg)
}

#[derive(Debug, Clone)]
pub struct EpubMetadata {
    pub title: String,
    pub author: String,
    pub publisher: String,
    pub language: String,
    pub description: String,
    pub total_chapters: usize,
    pub cover_bytes: Option<(Vec<u8>, String)>, // (bytes, ext)
}

#[derive(Debug, Clone)]
struct ManifestItem {
    href: String,
    media_type: String,
    properties: String,
}

#[derive(Debug, Clone)]
struct ParsedPackage {
    title: String,
    author: String,
    publisher: String,
    language: String,
    description: String,
    spine: Vec<String>, // resolved zip paths for each spine chapter
    cover_zip_path: Option<String>,
    nav_zip_path: Option<String>,
    ncx_zip_path: Option<String>,
}

fn normalize_zip_path(base_dir: &str, href: &str) -> String {
    let clean = href
        .split('#')
        .next()
        .unwrap_or(href)
        .split('?')
        .next()
        .unwrap_or(href);
    let decoded = percent_decode(clean);
    let combined = if base_dir.is_empty() || decoded.starts_with('/') {
        decoded.trim_start_matches('/').to_string()
    } else {
        format!("{}/{}", base_dir.trim_end_matches('/'), decoded)
    };

    let mut stack: Vec<&str> = Vec::new();
    for seg in combined.split('/') {
        match seg {
            "" | "." => {}
            ".." => {
                stack.pop();
            }
            other => stack.push(other),
        }
    }
    stack.join("/")
}

fn percent_decode(input: &str) -> String {
    if !input.as_bytes().contains(&b'%') {
        return input.to_string();
    }
    let bytes = input.as_bytes();
    let mut out = Vec::with_capacity(bytes.len());
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] == b'%' && i + 2 < bytes.len() {
            if let (Some(h), Some(l)) = (hex_val(bytes[i + 1]), hex_val(bytes[i + 2])) {
                out.push((h << 4) | l);
                i += 3;
                continue;
            }
        }
        out.push(bytes[i]);
        i += 1;
    }
    String::from_utf8_lossy(&out).into_owned()
}

fn hex_val(b: u8) -> Option<u8> {
    match b {
        b'0'..=b'9' => Some(b - b'0'),
        b'a'..=b'f' => Some(b - b'a' + 10),
        b'A'..=b'F' => Some(b - b'A' + 10),
        _ => None,
    }
}

fn dir_of(zip_path: &str) -> &str {
    match zip_path.rfind('/') {
        Some(idx) => &zip_path[..idx],
        None => "",
    }
}

fn resolve_zip_name_ci(archive: &mut ZipArchive<BufReader<File>>, path: &str) -> Option<String> {
    if archive.by_name(path).is_ok() {
        return Some(path.to_string());
    }
    archive
        .file_names()
        .find(|name| name.eq_ignore_ascii_case(path))
        .map(|name| name.to_string())
}

fn read_zip_string(archive: &mut ZipArchive<BufReader<File>>, path: &str) -> Result<String, String> {
    let resolved = resolve_zip_name_ci(archive, path)
        .ok_or_else(|| format!("EPUB entry '{}' not found", path))?;
    let mut file = archive
        .by_name(&resolved)
        .map_err(|e| format!("EPUB entry '{}' open error: {}", resolved, e))?;

    let cap = (file.size() as usize).min(16 * 1024 * 1024);
    let mut bytes = Vec::with_capacity(cap);
    file.read_to_end(&mut bytes)
        .map_err(|e| format!("Failed reading '{}': {}", resolved, e))?;
    match String::from_utf8(bytes) {
        Ok(s) => Ok(s),
        Err(e) => Ok(String::from_utf8_lossy(e.as_bytes()).into_owned()),
    }
}

fn read_zip_bytes(archive: &mut ZipArchive<BufReader<File>>, path: &str) -> Result<Vec<u8>, String> {
    let mut file = archive
        .by_name(path)
        .map_err(|e| format!("EPUB binary '{}' not found: {}", path, e))?;
    let cap = (file.size() as usize).min(16 * 1024 * 1024);
    let mut bytes = Vec::with_capacity(cap);
    file.read_to_end(&mut bytes)
        .map_err(|e| format!("Failed reading binary '{}': {}", path, e))?;
    Ok(bytes)
}

/// Zero-allocation fast path for lowercase ASCII XML tag/attribute names (99.9% of EPUBs).
fn local_name(raw: &[u8]) -> Cow<'_, str> {
    let slice = match raw.iter().rposition(|&b| b == b':') {
        Some(idx) => &raw[idx + 1..],
        None => raw,
    };
    if let Ok(s) = std::str::from_utf8(slice) {
        if !s.bytes().any(|b| b.is_ascii_uppercase()) {
            return Cow::Borrowed(s);
        }
        return Cow::Owned(s.to_ascii_lowercase());
    }
    Cow::Owned(String::from_utf8_lossy(slice).to_ascii_lowercase())
}

fn parse_package(archive: &mut ZipArchive<BufReader<File>>) -> Result<ParsedPackage, String> {
    // 1. Locate OPF path from META-INF/container.xml
    let container_xml = read_zip_string(archive, "META-INF/container.xml")?;
    let mut opf_path: Option<String> = None;
    let mut reader = Reader::from_str(&container_xml);
    reader.config_mut().trim_text(true);
    let mut buf = Vec::new();
    loop {
        match reader.read_event_into(&mut buf) {
            Ok(Event::Empty(e)) | Ok(Event::Start(e)) => {
                if local_name(e.name().into_inner()) == "rootfile" {
                    for attr in e.attributes().flatten() {
                        if local_name(attr.key.into_inner()) == "full-path" {
                            opf_path = Some(String::from_utf8_lossy(&attr.value).into_owned());
                            break;
                        }
                    }
                }
            }
            Ok(Event::Eof) | Err(_) => break,
            _ => {}
        }
        buf.clear();
    }

    let opf_path = opf_path.ok_or_else(|| "Invalid EPUB: missing rootfile in container.xml".to_string())?;
    let base_dir = dir_of(&opf_path).to_string();
    let opf_xml = read_zip_string(archive, &opf_path)?;

    let mut title = String::new();
    let mut author = String::new();
    let mut publisher = String::new();
    let mut language = String::new();
    let mut description = String::new();
    let mut manifest: HashMap<String, ManifestItem> = HashMap::new();
    let mut spine_ids: Vec<String> = Vec::new();
    let mut meta_cover_id: Option<String> = None;
    let mut spine_toc_id: Option<String> = None;

    let mut r = Reader::from_str(&opf_xml);
    r.config_mut().trim_text(true);
    let mut current_tag = String::new();
    buf.clear();

    loop {
        match r.read_event_into(&mut buf) {
            Ok(Event::Start(e)) => {
                let tag = local_name(e.name().into_inner());
                current_tag.clear();
                current_tag.push_str(&tag);
                match tag.as_ref() {
                    "spine" => {
                        for attr in e.attributes().flatten() {
                            if local_name(attr.key.into_inner()) == "toc" {
                                spine_toc_id = Some(String::from_utf8_lossy(&attr.value).into_owned());
                            }
                        }
                    }
                    "meta" => {
                        let mut m_name = String::new();
                        let mut m_content = String::new();
                        for attr in e.attributes().flatten() {
                            match local_name(attr.key.into_inner()).as_ref() {
                                "name" => m_name = String::from_utf8_lossy(&attr.value).into_owned(),
                                "content" => m_content = String::from_utf8_lossy(&attr.value).into_owned(),
                                _ => {}
                            }
                        }
                        if m_name.eq_ignore_ascii_case("cover") && !m_content.is_empty() {
                            meta_cover_id = Some(m_content);
                        }
                    }
                    "item" => {
                        extract_manifest_item(&e, &mut manifest);
                    }
                    "itemref" => {
                        extract_spine_ref(&e, &mut spine_ids);
                    }
                    _ => {}
                }
            }
            Ok(Event::Empty(e)) => {
                let tag = local_name(e.name().into_inner());
                match tag.as_ref() {
                    "meta" => {
                        let mut m_name = String::new();
                        let mut m_content = String::new();
                        for attr in e.attributes().flatten() {
                            match local_name(attr.key.into_inner()).as_ref() {
                                "name" => m_name = String::from_utf8_lossy(&attr.value).into_owned(),
                                "content" => m_content = String::from_utf8_lossy(&attr.value).into_owned(),
                                _ => {}
                            }
                        }
                        if m_name.eq_ignore_ascii_case("cover") && !m_content.is_empty() {
                            meta_cover_id = Some(m_content);
                        }
                    }
                    "item" => extract_manifest_item(&e, &mut manifest),
                    "itemref" => extract_spine_ref(&e, &mut spine_ids),
                    _ => {}
                }
            }
            Ok(Event::Text(e)) => {
                let txt = decode_entities(&String::from_utf8_lossy(e.as_ref())).trim().to_string();
                if !txt.is_empty() {
                    match current_tag.as_str() {
                        "title" if title.is_empty() => title = txt,
                        "creator" => {
                            if author.is_empty() {
                                author = txt;
                            } else if !author.contains(&txt) {
                                author.push_str(", ");
                                author.push_str(&txt);
                            }
                        }
                        "publisher" if publisher.is_empty() => publisher = txt,
                        "language" if language.is_empty() => language = txt,
                        "description" if description.is_empty() => description = strip_basic_html(&txt),
                        _ => {}
                    }
                }
            }
            Ok(Event::CData(e)) => {
                let txt = String::from_utf8_lossy(e.as_ref()).trim().to_string();
                if current_tag == "description" && description.is_empty() && !txt.is_empty() {
                    description = strip_basic_html(&txt);
                }
            }
            Ok(Event::End(_)) => current_tag.clear(),
            Ok(Event::Eof) | Err(_) => break,
            _ => {}
        }
        buf.clear();
    }

    // Resolve spine paths
    let mut spine = Vec::with_capacity(spine_ids.len());
    for idref in &spine_ids {
        if let Some(item) = manifest.get(idref) {
            spine.push(normalize_zip_path(&base_dir, &item.href));
        }
    }

    // Resolve cover image path (EPUB3 properties="cover-image" -> EPUB2 meta cover -> id/href heuristic)
    let mut cover_zip_path: Option<String> = None;
    for item in manifest.values() {
        if item.properties.split_whitespace().any(|p| p == "cover-image")
            && item.media_type.starts_with("image/")
        {
            cover_zip_path = Some(normalize_zip_path(&base_dir, &item.href));
            break;
        }
    }
    if cover_zip_path.is_none() {
        if let Some(cid) = &meta_cover_id {
            if let Some(item) = manifest.get(cid) {
                if item.media_type.starts_with("image/") {
                    cover_zip_path = Some(normalize_zip_path(&base_dir, &item.href));
                }
            }
        }
    }
    if cover_zip_path.is_none() {
        for (id, item) in &manifest {
            if item.media_type.starts_with("image/")
                && (id.to_ascii_lowercase().contains("cover")
                    || item.href.to_ascii_lowercase().contains("cover"))
            {
                cover_zip_path = Some(normalize_zip_path(&base_dir, &item.href));
                break;
            }
        }
    }

    // Resolve NAV (EPUB3) and NCX (EPUB2)
    let mut nav_zip_path: Option<String> = None;
    let mut ncx_zip_path: Option<String> = None;
    for (id, item) in &manifest {
        if nav_zip_path.is_none() && item.properties.split_whitespace().any(|p| p == "nav") {
            nav_zip_path = Some(normalize_zip_path(&base_dir, &item.href));
        }
        if ncx_zip_path.is_none()
            && (item.media_type == "application/x-dtbncx+xml"
                || spine_toc_id.as_deref() == Some(id.as_str()))
        {
            ncx_zip_path = Some(normalize_zip_path(&base_dir, &item.href));
        }
    }

    Ok(ParsedPackage {
        title,
        author,
        publisher,
        language,
        description,
        spine,
        cover_zip_path,
        nav_zip_path,
        ncx_zip_path,
    })
}

fn extract_manifest_item(
    e: &quick_xml::events::BytesStart<'_>,
    manifest: &mut HashMap<String, ManifestItem>,
) {
    let mut id = String::new();
    let mut href = String::new();
    let mut media_type = String::new();
    let mut properties = String::new();
    for attr in e.attributes().flatten() {
        match local_name(attr.key.into_inner()).as_ref() {
            "id" => id = String::from_utf8_lossy(&attr.value).into_owned(),
            "href" => href = String::from_utf8_lossy(&attr.value).into_owned(),
            "media-type" => media_type = String::from_utf8_lossy(&attr.value).into_owned(),
            "properties" => properties = String::from_utf8_lossy(&attr.value).into_owned(),
            _ => {}
        }
    }
    if !id.is_empty() && !href.is_empty() {
        manifest.insert(
            id,
            ManifestItem {
                href,
                media_type,
                properties,
            },
        );
    }
}

fn extract_spine_ref(e: &quick_xml::events::BytesStart<'_>, spine_ids: &mut Vec<String>) {
    let mut idref = String::new();
    let mut linear = true;
    for attr in e.attributes().flatten() {
        match local_name(attr.key.into_inner()).as_ref() {
            "idref" => idref = String::from_utf8_lossy(&attr.value).into_owned(),
            "linear" => {
                if String::from_utf8_lossy(&attr.value).eq_ignore_ascii_case("no") {
                    linear = false;
                }
            }
            _ => {}
        }
    }
    if !idref.is_empty() && linear {
        spine_ids.push(idref);
    }
}

pub fn read_metadata(epub_path: &Path) -> Result<EpubMetadata, String> {
    let fp = file_fingerprint(epub_path);
    with_open_archive(epub_path, fp, |archive| {
        let pkg = get_or_parse_package(epub_path, fp, archive)?;

        let fallback_title = epub_path
            .file_stem()
            .map(|s| s.to_string_lossy().into_owned())
            .unwrap_or_else(|| "Untitled Book".to_string());

        let cover_bytes = if let Some(cov_path) = &pkg.cover_zip_path {
            if let Ok(bytes) = read_zip_bytes(archive, cov_path) {
                let ext = Path::new(cov_path)
                    .extension()
                    .map(|e| e.to_string_lossy().to_ascii_lowercase())
                    .filter(|e| matches!(e.as_str(), "jpg" | "jpeg" | "png" | "webp" | "gif"))
                    .unwrap_or_else(|| "jpg".to_string());
                Some((bytes, ext))
            } else {
                None
            }
        } else {
            None
        };

        Ok(EpubMetadata {
            title: if pkg.title.is_empty() { fallback_title } else { pkg.title.clone() },
            author: if pkg.author.is_empty() {
                "Unknown Author".to_string()
            } else {
                pkg.author.clone()
            },
            publisher: pkg.publisher.clone(),
            language: pkg.language.clone(),
            description: pkg.description.clone(),
            total_chapters: pkg.spine.len(),
            cover_bytes,
        })
    })
}

pub fn read_toc(epub_path: &Path) -> Result<Vec<TocItem>, String> {
    let fp = file_fingerprint(epub_path);
    with_open_archive(epub_path, fp, |archive| {
        let pkg = get_or_parse_package(epub_path, fp, archive)?;

        let mut spine_map: HashMap<String, usize> = HashMap::with_capacity(pkg.spine.len());
        for (idx, sp) in pkg.spine.iter().enumerate() {
            spine_map.insert(sp.to_ascii_lowercase(), idx);
        }

        let mut items: Vec<TocItem> = Vec::new();

        // 1. Prefer EPUB3 nav.xhtml
        if let Some(nav_path) = &pkg.nav_zip_path {
            if let Ok(nav_xml) = read_zip_string(archive, nav_path) {
                let nav_base = dir_of(nav_path);
                items = parse_nav_xhtml(&nav_xml, nav_base, &spine_map);
            }
        }

        // 2. Fallback to EPUB2 toc.ncx
        if items.is_empty() {
            if let Some(ncx_path) = &pkg.ncx_zip_path {
                if let Ok(ncx_xml) = read_zip_string(archive, ncx_path) {
                    let ncx_base = dir_of(ncx_path);
                    items = parse_ncx(&ncx_xml, ncx_base, &spine_map);
                }
            }
        }

        // 3. Fallback to spine order
        if items.is_empty() {
            items.reserve(pkg.spine.len());
            for idx in 0..pkg.spine.len() {
                items.push(TocItem {
                    title: format!("Chapter {}", idx + 1),
                    chapter_index: idx,
                    level: 0,
                });
            }
        }

        Ok(items)
    })
}

fn parse_nav_xhtml(
    xml: &str,
    nav_base: &str,
    spine_map: &HashMap<String, usize>,
) -> Vec<TocItem> {
    let mut items = Vec::new();
    let mut r = Reader::from_str(xml);
    r.config_mut().trim_text(true);
    let mut buf = Vec::new();
    let mut in_toc_nav = false;
    let mut ol_depth: usize = 0;
    let mut active_href: Option<String> = None;
    let mut active_text = String::new();

    loop {
        match r.read_event_into(&mut buf) {
            Ok(Event::Start(e)) => {
                let tag = local_name(e.name().into_inner());
                if tag == "nav" {
                    let mut is_toc = false;
                    for attr in e.attributes().flatten() {
                        let k = local_name(attr.key.into_inner());
                        let v = String::from_utf8_lossy(&attr.value).to_ascii_lowercase();
                        if (k == "type" || k == "id" || k == "role") && v.contains("toc") {
                            is_toc = true;
                        }
                    }
                    if is_toc || !in_toc_nav {
                        in_toc_nav = true;
                    }
                } else if in_toc_nav {
                    if tag == "ol" {
                        ol_depth += 1;
                    } else if tag == "a" {
                        active_text.clear();
                        for attr in e.attributes().flatten() {
                            if local_name(attr.key.into_inner()) == "href" {
                                active_href = Some(String::from_utf8_lossy(&attr.value).into_owned());
                            }
                        }
                    }
                }
            }
            Ok(Event::Text(e)) if active_href.is_some() => {
                let t = decode_entities(&String::from_utf8_lossy(e.as_ref()));
                if !active_text.is_empty() {
                    active_text.push(' ');
                }
                active_text.push_str(t.trim());
            }
            Ok(Event::End(e)) => {
                let tag = local_name(e.name().into_inner());
                if tag == "nav" && in_toc_nav && !items.is_empty() {
                    break;
                } else if in_toc_nav && tag == "ol" {
                    ol_depth = ol_depth.saturating_sub(1);
                } else if in_toc_nav && tag == "a" {
                    if let Some(href) = active_href.take() {
                        let title = normalize_whitespace(&active_text);
                        if !title.is_empty() {
                            let resolved = normalize_zip_path(nav_base, &href).to_ascii_lowercase();
                            if let Some(&idx) = spine_map.get(&resolved) {
                                items.push(TocItem {
                                    title,
                                    chapter_index: idx,
                                    level: ol_depth.saturating_sub(1),
                                });
                            }
                        }
                    }
                    active_text.clear();
                }
            }
            Ok(Event::Eof) | Err(_) => break,
            _ => {}
        }
        buf.clear();
    }

    items
}

fn parse_ncx(
    xml: &str,
    ncx_base: &str,
    spine_map: &HashMap<String, usize>,
) -> Vec<TocItem> {
    let mut items = Vec::new();
    let mut r = Reader::from_str(xml);
    r.config_mut().trim_text(true);
    let mut buf = Vec::new();

    let mut nav_depth: usize = 0;
    let mut in_text = false;
    let mut pending_label = String::new();

    loop {
        match r.read_event_into(&mut buf) {
            Ok(Event::Start(e)) => {
                let tag = local_name(e.name().into_inner());
                match tag.as_ref() {
                    "navpoint" => {
                        nav_depth += 1;
                        pending_label.clear();
                    }
                    "text" => in_text = true,
                    "content" => {
                        push_ncx_content(&e, ncx_base, spine_map, &pending_label, nav_depth, &mut items);
                    }
                    _ => {}
                }
            }
            Ok(Event::Empty(e)) => {
                if local_name(e.name().into_inner()) == "content" {
                    push_ncx_content(&e, ncx_base, spine_map, &pending_label, nav_depth, &mut items);
                }
            }
            Ok(Event::Text(e)) if in_text => {
                let t = decode_entities(&String::from_utf8_lossy(e.as_ref()));
                if !pending_label.is_empty() {
                    pending_label.push(' ');
                }
                pending_label.push_str(t.trim());
            }
            Ok(Event::End(e)) => {
                let tag = local_name(e.name().into_inner());
                match tag.as_ref() {
                    "text" => in_text = false,
                    "navpoint" => {
                        nav_depth = nav_depth.saturating_sub(1);
                        pending_label.clear();
                    }
                    _ => {}
                }
            }
            Ok(Event::Eof) | Err(_) => break,
            _ => {}
        }
        buf.clear();
    }

    items
}

fn push_ncx_content(
    e: &quick_xml::events::BytesStart<'_>,
    ncx_base: &str,
    spine_map: &HashMap<String, usize>,
    pending_label: &str,
    nav_depth: usize,
    items: &mut Vec<TocItem>,
) {
    let title = normalize_whitespace(pending_label);
    if title.is_empty() {
        return;
    }
    for attr in e.attributes().flatten() {
        if local_name(attr.key.into_inner()) == "src" {
            let src = String::from_utf8_lossy(&attr.value).into_owned();
            let resolved = normalize_zip_path(ncx_base, &src).to_ascii_lowercase();
            if let Some(&idx) = spine_map.get(&resolved) {
                items.push(TocItem {
                    title,
                    chapter_index: idx,
                    level: nav_depth.saturating_sub(1),
                });
            }
            break;
        }
    }
}

pub fn read_chapter(
    epub_path: &Path,
    chapter_index: usize,
    image_cache_dir: Option<&Path>,
) -> Result<ChapterContent, String> {
    let fp = file_fingerprint(epub_path);
    with_open_archive(epub_path, fp, |archive| {
        let pkg = get_or_parse_package(epub_path, fp, archive)?;

        if pkg.spine.is_empty() {
            return Err("EPUB contains no readable chapters.".to_string());
        }
        let idx = chapter_index.min(pkg.spine.len() - 1);
        let chapter_zip_path = &pkg.spine[idx];
        let chapter_dir = dir_of(chapter_zip_path);
        let xhtml = read_zip_string(archive, chapter_zip_path)?;

        let (title, blocks) = parse_xhtml_blocks(&xhtml, chapter_dir, archive, image_cache_dir);
        let word_count: usize = blocks
            .iter()
            .map(|b| b.text.split_whitespace().count())
            .sum();

        let final_title = if !title.is_empty() {
            title
        } else {
            format!("Chapter {}", idx + 1)
        };

        Ok(ChapterContent {
            chapter_index: idx,
            title: final_title,
            total_chapters: pkg.spine.len(),
            blocks,
            word_count,
        })
    })
}

fn parse_xhtml_blocks(
    xhtml: &str,
    chapter_dir: &str,
    archive: &mut ZipArchive<BufReader<File>>,
    image_cache_dir: Option<&Path>,
) -> (String, Vec<ChapterBlock>) {
    let mut blocks: Vec<ChapterBlock> = Vec::with_capacity(64);
    let mut r = Reader::from_str(xhtml);
    r.config_mut().trim_text(false);
    let mut buf = Vec::with_capacity(256);

    let mut page_title = String::new();
    let mut in_title = false;
    let mut in_body = false;
    let mut skip_depth: usize = 0;

    let mut block_kind: &'static str = "";
    let mut block_text = String::with_capacity(256);
    let mut in_blockquote = false;
    let mut in_pre = false;
    let mut para_counter: usize = 0;

    let flush_block = |blocks: &mut Vec<ChapterBlock>,
                       kind: &mut &'static str,
                       text: &mut String,
                       counter: &mut usize,
                       in_quote: bool,
                       in_code: bool| {
        if !text.is_empty() {
            let cleaned = if in_code || *kind == "code" {
                text.trim().to_string()
            } else {
                normalize_whitespace(text)
            };
            if !cleaned.is_empty() {
                let final_kind = if !kind.is_empty() {
                    *kind
                } else if in_code {
                    "code"
                } else if in_quote {
                    "quote"
                } else {
                    "p"
                };
                blocks.push(ChapterBlock {
                    kind: final_kind.to_string(),
                    text: cleaned,
                    image_path: None,
                    paragraph_index: *counter,
                });
                *counter += 1;
            }
            text.clear();
        }
        *kind = "";
    };

    loop {
        match r.read_event_into(&mut buf) {
            Ok(Event::Start(e)) => {
                let tag = local_name(e.name().into_inner());
                match tag.as_ref() {
                    "title" if !in_body => in_title = true,
                    "body" => {
                        in_body = true;
                        skip_depth = 0;
                    }
                    "script" | "style" | "head" | "noscript" => {
                        skip_depth += 1;
                    }
                    _ if in_body && skip_depth == 0 => {
                        match tag.as_ref() {
                            "h1" | "h2" | "h3" | "h4" | "h5" | "h6" => {
                                flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);
                                block_kind = match tag.as_ref() {
                                    "h1" => "h1",
                                    "h2" => "h2",
                                    _ => "h3",
                                };
                            }
                            "blockquote" => {
                                flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);
                                in_blockquote = true;
                                block_kind = "quote";
                            }
                            "pre" => {
                                flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);
                                in_pre = true;
                                block_kind = "code";
                            }
                            "p" | "li" | "figcaption" | "dt" | "dd" => {
                                flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);
                                block_kind = if in_blockquote { "quote" } else { "p" };
                                if tag == "li" {
                                    block_text.push_str("• ");
                                }
                            }
                            "br" => {
                                block_text.push('\n');
                            }
                            "img" | "image" => {
                                flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);
                                if let Some(img_block) = try_extract_image_block(&e, chapter_dir, archive, image_cache_dir, para_counter) {
                                    blocks.push(img_block);
                                    para_counter += 1;
                                }
                            }
                            _ => {}
                        }
                    }
                    _ => {}
                }
            }
            Ok(Event::Empty(e)) => {
                if in_body && skip_depth == 0 {
                    let tag = local_name(e.name().into_inner());
                    match tag.as_ref() {
                        "br" => block_text.push('\n'),
                        "hr" => {
                            flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);
                            blocks.push(ChapterBlock {
                                kind: "hr".to_string(),
                                text: String::new(),
                                image_path: None,
                                paragraph_index: para_counter,
                            });
                            para_counter += 1;
                        }
                        "img" | "image" => {
                            flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);
                            if let Some(img_block) = try_extract_image_block(&e, chapter_dir, archive, image_cache_dir, para_counter) {
                                blocks.push(img_block);
                                para_counter += 1;
                            }
                        }
                        _ => {}
                    }
                }
            }
            Ok(Event::Text(e)) => {
                let raw_txt = String::from_utf8_lossy(e.as_ref());
                if in_title && !in_body {
                    let decoded = decode_entities(&raw_txt);
                    page_title.push_str(&decoded);
                } else if in_body && skip_depth == 0 {
                    if !raw_txt.as_bytes().contains(&b'&') {
                        block_text.push_str(&raw_txt);
                    } else {
                        let decoded = decode_entities(&raw_txt);
                        block_text.push_str(&decoded);
                    }
                }
            }
            Ok(Event::End(e)) => {
                let tag = local_name(e.name().into_inner());
                match tag.as_ref() {
                    "title" => in_title = false,
                    "body" => {
                        flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);
                        in_body = false;
                    }
                    "script" | "style" | "head" | "noscript" => {
                        skip_depth = skip_depth.saturating_sub(1);
                    }
                    _ if in_body && skip_depth == 0 => {
                        match tag.as_ref() {
                            "h1" | "h2" | "h3" | "h4" | "h5" | "h6" | "p" | "li" | "div" | "section" | "article" | "figcaption" | "dt" | "dd" => {
                                flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);
                            }
                            "blockquote" => {
                                flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);
                                in_blockquote = false;
                            }
                            "pre" => {
                                flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);
                                in_pre = false;
                            }
                            _ => {}
                        }
                    }
                    _ => {}
                }
            }
            Ok(Event::Eof) | Err(_) => break,
            _ => {}
        }
        buf.clear();
    }

    flush_block(&mut blocks, &mut block_kind, &mut block_text, &mut para_counter, in_blockquote, in_pre);

    let mut best_title = normalize_whitespace(&page_title);
    if best_title.is_empty() {
        if let Some(h) = blocks.iter().find(|b| b.kind == "h1" || b.kind == "h2") {
            best_title = h.text.clone();
        }
    }

    (best_title, blocks)
}

fn try_extract_image_block(
    e: &quick_xml::events::BytesStart<'_>,
    chapter_dir: &str,
    archive: &mut ZipArchive<BufReader<File>>,
    image_cache_dir: Option<&Path>,
    paragraph_index: usize,
) -> Option<ChapterBlock> {
    let cache_dir = image_cache_dir?;
    let mut src = String::new();
    let mut alt = String::new();
    for attr in e.attributes().flatten() {
        let k = local_name(attr.key.into_inner());
        if k == "src" || k == "href" {
            if src.is_empty() {
                src = String::from_utf8_lossy(&attr.value).into_owned();
            }
        } else if k == "alt" {
            alt = decode_entities(&String::from_utf8_lossy(&attr.value));
        }
    }
    if src.is_empty() || src.starts_with("http://") || src.starts_with("https://") || src.starts_with("data:") {
        return None;
    }

    let zip_path = normalize_zip_path(chapter_dir, &src);
    let ext = Path::new(&zip_path)
        .extension()
        .map(|x| x.to_string_lossy().to_ascii_lowercase())
        .unwrap_or_else(|| "png".to_string());
    if !matches!(ext.as_str(), "jpg" | "jpeg" | "png" | "webp" | "gif" | "bmp") {
        return None;
    }

    let safe_name = zip_path.replace(['/', '\\', ':', '*', '?', '"', '<', '>', '|'], "_");
    let out_path: PathBuf = cache_dir.join(&safe_name);
    if !out_path.exists() {
        let mut zf = archive.by_name(&zip_path).ok()?;
        let _ = std::fs::create_dir_all(cache_dir);
        let tmp_path = cache_dir.join(format!("{}.tmp", safe_name));
        {
            let f = File::create(&tmp_path).ok()?;
            let mut writer = BufWriter::with_capacity(64 * 1024, f);
            std::io::copy(&mut zf, &mut writer).ok()?;
        }
        if std::fs::rename(&tmp_path, &out_path).is_err() {
            let _ = std::fs::remove_file(&tmp_path);
            if !out_path.exists() {
                return None;
            }
        }
    }

    Some(ChapterBlock {
        kind: "image".to_string(),
        text: alt,
        image_path: Some(out_path.to_string_lossy().into_owned()),
        paragraph_index,
    })
}

pub fn search_book(epub_path: &Path, query: &str, max_results: usize) -> Result<Vec<SearchMatch>, String> {
    let needle = query.trim().to_lowercase();
    if needle.is_empty() {
        return Ok(Vec::new());
    }

    let fp = file_fingerprint(epub_path);
    with_open_archive(epub_path, fp, |archive| {
        let pkg = get_or_parse_package(epub_path, fp, archive)?;

        let mut matches = Vec::new();
        let limit = max_results.clamp(1, 200);

        for (idx, chapter_zip_path) in pkg.spine.iter().enumerate() {
            if matches.len() >= limit {
                break;
            }
            let chapter_dir = dir_of(chapter_zip_path);
            let Ok(xhtml) = read_zip_string(archive, chapter_zip_path) else {
                continue;
            };
            let (title, blocks) = parse_xhtml_blocks(&xhtml, chapter_dir, archive, None);
            let ch_title = if title.is_empty() {
                format!("Chapter {}", idx + 1)
            } else {
                title
            };

            for block in &blocks {
                if matches.len() >= limit {
                    break;
                }
                if block.text.is_empty() {
                    continue;
                }
                let lower = block.text.to_lowercase();
                if let Some(pos) = lower.find(&needle) {
                    let snippet = make_snippet(&block.text, pos, needle.len());
                    matches.push(SearchMatch {
                        chapter_index: idx,
                        chapter_title: ch_title.clone(),
                        paragraph_index: block.paragraph_index,
                        snippet,
                    });
                }
            }
        }

        Ok(matches)
    })
}

fn make_snippet(text: &str, match_byte_pos: usize, match_byte_len: usize) -> String {
    let chars: Vec<(usize, char)> = text.char_indices().collect();
    if chars.is_empty() {
        return String::new();
    }
    let char_idx = chars
        .iter()
        .position(|(b, _)| *b >= match_byte_pos)
        .unwrap_or(0);
    let end_char_idx = chars
        .iter()
        .position(|(b, _)| *b >= match_byte_pos.saturating_add(match_byte_len))
        .unwrap_or(chars.len());

    let start = char_idx.saturating_sub(55);
    let end = (end_char_idx + 75).min(chars.len());

    let start_byte = chars[start].0;
    let end_byte = if end < chars.len() { chars[end].0 } else { text.len() };
    let mut s = String::with_capacity(end_byte.saturating_sub(start_byte) + 8);
    if start > 0 {
        s.push('…');
    }
    s.push_str(text[start_byte..end_byte].trim());
    if end < chars.len() {
        s.push('…');
    }
    s
}

fn normalize_whitespace(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut last_space = true;
    for ch in s.chars() {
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
    if out.ends_with(' ') {
        out.pop();
    }
    out
}

fn strip_basic_html(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut in_tag = false;
    for ch in s.chars() {
        match ch {
            '<' => in_tag = true,
            '>' => {
                in_tag = false;
                out.push(' ');
            }
            _ if !in_tag => out.push(ch),
            _ => {}
        }
    }
    normalize_whitespace(&decode_entities(&out))
}

pub fn decode_entities(input: &str) -> String {
    if !input.as_bytes().contains(&b'&') {
        return input.to_string();
    }
    let mut out = String::with_capacity(input.len());
    let bytes = input.as_bytes();
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] == b'&' {
            if let Some(semi_rel) = input[i..].find(';') {
                if semi_rel <= 12 {
                    let ent = &input[i + 1..i + semi_rel];
                    if let Some(decoded) = resolve_entity(ent) {
                        out.push_str(&decoded);
                        i += semi_rel + 1;
                        continue;
                    }
                }
            }
        }
        let ch = input[i..].chars().next().unwrap();
        out.push(ch);
        i += ch.len_utf8();
    }
    out
}

fn resolve_entity(ent: &str) -> Option<Cow<'static, str>> {
    match ent {
        "amp" => Some(Cow::Borrowed("&")),
        "lt" => Some(Cow::Borrowed("<")),
        "gt" => Some(Cow::Borrowed(">")),
        "quot" => Some(Cow::Borrowed("\"")),
        "apos" => Some(Cow::Borrowed("'")),
        "nbsp" => Some(Cow::Borrowed(" ")),
        "mdash" => Some(Cow::Borrowed("—")),
        "ndash" => Some(Cow::Borrowed("–")),
        "hellip" => Some(Cow::Borrowed("…")),
        "lsquo" => Some(Cow::Borrowed("‘")),
        "rsquo" => Some(Cow::Borrowed("’")),
        "ldquo" => Some(Cow::Borrowed("“")),
        "rdquo" => Some(Cow::Borrowed("”")),
        "laquo" => Some(Cow::Borrowed("«")),
        "raquo" => Some(Cow::Borrowed("»")),
        "copy" => Some(Cow::Borrowed("©")),
        "reg" => Some(Cow::Borrowed("®")),
        "trade" => Some(Cow::Borrowed("™")),
        "middot" => Some(Cow::Borrowed("·")),
        "bull" => Some(Cow::Borrowed("•")),
        _ if ent.starts_with("#x") || ent.starts_with("#X") => {
            u32::from_str_radix(&ent[2..], 16)
                .ok()
                .and_then(char::from_u32)
                .map(|c| Cow::Owned(c.to_string()))
        }
        _ if ent.starts_with('#') => ent[1..]
            .parse::<u32>()
            .ok()
            .and_then(char::from_u32)
            .map(|c| Cow::Owned(c.to_string())),
        _ => None,
    }
}
