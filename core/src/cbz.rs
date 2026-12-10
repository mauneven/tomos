use crate::models::CbzPageInfo;
use std::cmp::Ordering;
use std::collections::HashMap;
use std::fs::File;
use std::io::Read;
use std::path::Path;
use std::sync::{Mutex, OnceLock};
use std::time::UNIX_EPOCH;
use zip::ZipArchive;

static CBZ_ENTRIES_CACHE: OnceLock<Mutex<HashMap<String, (u64, Vec<String>)>>> = OnceLock::new();

fn cbz_fingerprint(path: &Path) -> u64 {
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

fn is_image_entry(name: &str) -> bool {
    if name.ends_with('/') || name.contains("__MACOSX/") {
        return false;
    }
    let file_name = name.rsplit('/').next().unwrap_or(name);
    if file_name.starts_with("._") || file_name.starts_with('.') {
        return false;
    }
    let ext = Path::new(file_name)
        .extension()
        .map(|e| e.to_string_lossy().to_ascii_lowercase())
        .unwrap_or_default();
    matches!(ext.as_str(), "jpg" | "jpeg" | "png" | "webp" | "gif" | "bmp")
}

/// Natural numeric sort so "page_2.jpg" comes before "page_10.jpg" and "ch1/002.png" before "ch2/001.png".
pub fn natural_cmp(a: &str, b: &str) -> Ordering {
    let mut ia = a.chars().peekable();
    let mut ib = b.chars().peekable();

    loop {
        match (ia.peek(), ib.peek()) {
            (None, None) => return Ordering::Equal,
            (None, Some(_)) => return Ordering::Less,
            (Some(_), None) => return Ordering::Greater,
            (Some(&ca), Some(&cb)) => {
                if ca.is_ascii_digit() && cb.is_ascii_digit() {
                    let mut na = String::new();
                    while let Some(&c) = ia.peek() {
                        if c.is_ascii_digit() {
                            na.push(c);
                            ia.next();
                        } else {
                            break;
                        }
                    }
                    let mut nb = String::new();
                    while let Some(&c) = ib.peek() {
                        if c.is_ascii_digit() {
                            nb.push(c);
                            ib.next();
                        } else {
                            break;
                        }
                    }
                    let ta = na.trim_start_matches('0');
                    let tb = nb.trim_start_matches('0');
                    let ord = ta.len().cmp(&tb.len()).then_with(|| ta.cmp(tb));
                    if ord != Ordering::Equal {
                        return ord;
                    }
                } else {
                    let la = ca.to_ascii_lowercase();
                    let lb = cb.to_ascii_lowercase();
                    if la != lb {
                        return la.cmp(&lb);
                    }
                    ia.next();
                    ib.next();
                }
            }
        }
    }
}

pub fn list_image_entries(cbz_path: &Path) -> Result<Vec<String>, String> {
    let key = cbz_path.to_string_lossy().to_ascii_lowercase();
    let fp = cbz_fingerprint(cbz_path);
    let cache = CBZ_ENTRIES_CACHE.get_or_init(|| Mutex::new(HashMap::new()));
    if let Ok(guard) = cache.lock() {
        if let Some((cached_fp, entries)) = guard.get(&key) {
            if *cached_fp == fp {
                return Ok(entries.clone());
            }
        }
    }

    let file = File::open(cbz_path).map_err(|e| format!("Cannot open CBZ: {}", e))?;
    let archive = ZipArchive::new(file).map_err(|e| format!("Invalid CBZ archive: {}", e))?;
    let mut entries: Vec<String> = archive
        .file_names()
        .filter(|name| is_image_entry(name))
        .map(|name| name.to_string())
        .collect();
    entries.sort_by(|a, b| natural_cmp(a, b));

    if let Ok(mut guard) = cache.lock() {
        if guard.len() >= 16 {
            guard.clear();
        }
        guard.insert(key, (fp, entries.clone()));
    }
    Ok(entries)
}

pub fn extract_cover(cbz_path: &Path) -> Result<(usize, Option<(Vec<u8>, String)>), String> {
    let entries = list_image_entries(cbz_path)?;
    let count = entries.len();
    if count == 0 {
        return Ok((0, None));
    }

    let file = File::open(cbz_path).map_err(|e| format!("Cannot open CBZ: {}", e))?;
    let mut archive = ZipArchive::new(file).map_err(|e| format!("Invalid CBZ archive: {}", e))?;
    let first = &entries[0];
    let mut entry = archive
        .by_name(first)
        .map_err(|e| format!("Cannot read CBZ cover: {}", e))?;
    let mut bytes = Vec::new();
    entry
        .read_to_end(&mut bytes)
        .map_err(|e| format!("Failed reading CBZ cover: {}", e))?;
    let ext = Path::new(first)
        .extension()
        .map(|e| e.to_string_lossy().to_ascii_lowercase())
        .unwrap_or_else(|| "jpg".to_string());
    Ok((count, Some((bytes, ext))))
}

pub fn extract_page(
    cbz_path: &Path,
    page_index: usize,
    cache_dir: &Path,
) -> Result<CbzPageInfo, String> {
    let entries = list_image_entries(cbz_path)?;
    if entries.is_empty() {
        return Err("CBZ archive contains no readable images.".to_string());
    }
    let idx = page_index.min(entries.len() - 1);
    let entry_name = &entries[idx];
    let ext = Path::new(entry_name)
        .extension()
        .map(|e| e.to_string_lossy().to_ascii_lowercase())
        .unwrap_or_else(|| "jpg".to_string());

    let out_file = cache_dir.join(format!("page_{:05}.{}", idx, ext));
    if !out_file.exists() {
        std::fs::create_dir_all(cache_dir)
            .map_err(|e| format!("Cannot create page cache dir: {}", e))?;
        let file = File::open(cbz_path).map_err(|e| format!("Cannot open CBZ: {}", e))?;
        let mut archive = ZipArchive::new(file).map_err(|e| format!("Invalid CBZ: {}", e))?;
        let mut entry = archive
            .by_name(entry_name)
            .map_err(|e| format!("Cannot read CBZ page {}: {}", idx, e))?;
        let mut bytes = Vec::new();
        entry
            .read_to_end(&mut bytes)
            .map_err(|e| format!("Failed extracting CBZ page: {}", e))?;
        std::fs::write(&out_file, bytes)
            .map_err(|e| format!("Failed writing CBZ page cache: {}", e))?;
    }

    Ok(CbzPageInfo {
        page_index: idx,
        total_pages: entries.len(),
        image_path: out_file.to_string_lossy().into_owned(),
        page_name: entry_name.rsplit('/').next().unwrap_or(entry_name).to_string(),
    })
}
