use crate::models::CbzPageInfo;
use std::cmp::Ordering;
use std::collections::HashMap;
use std::fs::File;
use std::io::{BufReader, BufWriter, Read};
use std::path::{Path, PathBuf};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::UNIX_EPOCH;
use zip::ZipArchive;

struct ActiveCbzArchive {
    key: String,
    fingerprint: u64,
    archive: ZipArchive<BufReader<File>>,
}

static CBZ_ENTRIES_CACHE: OnceLock<Mutex<HashMap<String, (u64, Arc<Vec<String>>)>>> = OnceLock::new();
static ACTIVE_CBZ_ARCHIVE: OnceLock<Mutex<Option<ActiveCbzArchive>>> = OnceLock::new();

const MAX_DISK_CACHE_FILES: usize = 32;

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

pub fn clear_reader_caches() {
    if let Some(m) = ACTIVE_CBZ_ARCHIVE.get() {
        if let Ok(mut guard) = m.lock() {
            *guard = None;
        }
    }
    if let Some(m) = CBZ_ENTRIES_CACHE.get() {
        if let Ok(mut guard) = m.lock() {
            guard.clear();
            guard.shrink_to_fit();
        }
    }
}

fn with_open_archive<T, F>(cbz_path: &Path, fp: u64, f: F) -> Result<T, String>
where
    F: FnOnce(&mut ZipArchive<BufReader<File>>) -> Result<T, String>,
{
    let key = cbz_path.to_string_lossy().to_ascii_lowercase();
    let holder = ACTIVE_CBZ_ARCHIVE.get_or_init(|| Mutex::new(None));
    let mut guard = holder.lock().unwrap_or_else(|e| e.into_inner());

    let needs_open = match guard.as_ref() {
        Some(active) => active.key != key || active.fingerprint != fp,
        None => true,
    };

    if needs_open {
        let file = File::open(cbz_path).map_err(|e| format!("Cannot open CBZ: {}", e))?;
        let reader = BufReader::with_capacity(64 * 1024, file);
        let archive = ZipArchive::new(reader).map_err(|e| format!("Invalid CBZ archive: {}", e))?;
        *guard = Some(ActiveCbzArchive {
            key,
            fingerprint: fp,
            archive,
        });
    }

    let active = guard.as_mut().expect("active CBZ archive just initialized");
    f(&mut active.archive)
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
        .and_then(|e| e.to_str())
        .unwrap_or("");
    ext.eq_ignore_ascii_case("jpg")
        || ext.eq_ignore_ascii_case("jpeg")
        || ext.eq_ignore_ascii_case("png")
        || ext.eq_ignore_ascii_case("webp")
        || ext.eq_ignore_ascii_case("gif")
        || ext.eq_ignore_ascii_case("bmp")
}

/// Zero-allocation natural numeric sort so "page_2.jpg" comes before "page_10.jpg"
/// and "ch1/002.png" before "ch2/001.png".
pub fn natural_cmp(a: &str, b: &str) -> Ordering {
    let ab = a.as_bytes();
    let bb = b.as_bytes();
    let mut ia = 0usize;
    let mut ib = 0usize;

    while ia < ab.len() && ib < bb.len() {
        let ca = ab[ia];
        let cb = bb[ib];
        if ca.is_ascii_digit() && cb.is_ascii_digit() {
            let start_a = ia;
            while ia < ab.len() && ab[ia].is_ascii_digit() {
                ia += 1;
            }
            let start_b = ib;
            while ib < bb.len() && bb[ib].is_ascii_digit() {
                ib += 1;
            }
            let mut ta = start_a;
            while ta < ia && ab[ta] == b'0' {
                ta += 1;
            }
            let mut tb = start_b;
            while tb < ib && bb[tb] == b'0' {
                tb += 1;
            }
            let slice_a = &ab[ta..ia];
            let slice_b = &bb[tb..ib];
            let ord = slice_a.len().cmp(&slice_b.len()).then_with(|| slice_a.cmp(slice_b));
            if ord != Ordering::Equal {
                return ord;
            }
        } else if ca < 128 && cb < 128 {
            let la = ca.to_ascii_lowercase();
            let lb = cb.to_ascii_lowercase();
            if la != lb {
                return la.cmp(&lb);
            }
            ia += 1;
            ib += 1;
        } else {
            let cha = a[ia..].chars().next().unwrap();
            let chb = b[ib..].chars().next().unwrap();
            let ord = cha.to_lowercase().cmp(chb.to_lowercase());
            if ord != Ordering::Equal {
                return ord;
            }
            ia += cha.len_utf8();
            ib += chb.len_utf8();
        }
    }

    (ab.len() - ia).cmp(&(bb.len() - ib))
}

fn list_image_entries_shared(cbz_path: &Path, fp: u64) -> Result<Arc<Vec<String>>, String> {
    let key = cbz_path.to_string_lossy().to_ascii_lowercase();
    let cache = CBZ_ENTRIES_CACHE.get_or_init(|| Mutex::new(HashMap::new()));
    if let Ok(guard) = cache.lock() {
        if let Some((cached_fp, entries)) = guard.get(&key) {
            if *cached_fp == fp {
                return Ok(Arc::clone(entries));
            }
        }
    }

    let entries = with_open_archive(cbz_path, fp, |archive| {
        let mut list: Vec<String> = archive
            .file_names()
            .filter(|name| is_image_entry(name))
            .map(|name| name.to_string())
            .collect();
        list.sort_by(|a, b| natural_cmp(a, b));
        Ok(list)
    })?;

    let arc = Arc::new(entries);
    if let Ok(mut guard) = cache.lock() {
        if guard.len() >= 8 {
            guard.clear();
        }
        guard.insert(key, (fp, Arc::clone(&arc)));
    }
    Ok(arc)
}

pub fn list_image_entries(cbz_path: &Path) -> Result<Vec<String>, String> {
    let fp = cbz_fingerprint(cbz_path);
    Ok((*list_image_entries_shared(cbz_path, fp)?).clone())
}

pub fn extract_cover(cbz_path: &Path) -> Result<(usize, Option<(Vec<u8>, String)>), String> {
    let fp = cbz_fingerprint(cbz_path);
    let entries = list_image_entries_shared(cbz_path, fp)?;
    let count = entries.len();
    if count == 0 {
        return Ok((0, None));
    }

    let first = &entries[0];
    let bytes = with_open_archive(cbz_path, fp, |archive| {
        let mut entry = archive
            .by_name(first)
            .map_err(|e| format!("Cannot read CBZ cover: {}", e))?;
        let cap = (entry.size() as usize).min(16 * 1024 * 1024);
        let mut buf = Vec::with_capacity(cap);
        entry
            .read_to_end(&mut buf)
            .map_err(|e| format!("Failed reading CBZ cover: {}", e))?;
        Ok(buf)
    })?;

    let ext = Path::new(first)
        .extension()
        .map(|e| e.to_string_lossy().to_ascii_lowercase())
        .unwrap_or_else(|| "jpg".to_string());
    Ok((count, Some((bytes, ext))))
}

fn prune_disk_cache(cache_dir: &Path, keep_file: &Path) {
    let Ok(rd) = std::fs::read_dir(cache_dir) else {
        return;
    };
    let mut files: Vec<(PathBuf, u64)> = Vec::new();
    for entry in rd.flatten() {
        let path = entry.path();
        if path == keep_file || !path.is_file() {
            continue;
        }
        let mtime = entry
            .metadata()
            .ok()
            .and_then(|m| m.modified().ok())
            .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
            .map(|d| d.as_secs())
            .unwrap_or(0);
        files.push((path, mtime));
    }
    if files.len() < MAX_DISK_CACHE_FILES {
        return;
    }
    files.sort_by_key(|(_, ts)| *ts);
    let to_remove = files.len().saturating_sub(MAX_DISK_CACHE_FILES - 4);
    for (p, _) in files.into_iter().take(to_remove) {
        let _ = std::fs::remove_file(p);
    }
}

pub fn extract_page(
    cbz_path: &Path,
    page_index: usize,
    cache_dir: &Path,
) -> Result<CbzPageInfo, String> {
    let fp = cbz_fingerprint(cbz_path);
    let entries = list_image_entries_shared(cbz_path, fp)?;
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
        let tmp_file = cache_dir.join(format!("page_{:05}.{}.tmp", idx, ext));

        with_open_archive(cbz_path, fp, |archive| {
            let mut entry = archive
                .by_name(entry_name)
                .map_err(|e| format!("Cannot read CBZ page {}: {}", idx, e))?;
            let f = File::create(&tmp_file)
                .map_err(|e| format!("Failed creating CBZ page cache: {}", e))?;
            let mut writer = BufWriter::with_capacity(64 * 1024, f);
            std::io::copy(&mut entry, &mut writer)
                .map_err(|e| format!("Failed extracting CBZ page: {}", e))?;
            Ok(())
        })?;

        if let Err(e) = std::fs::rename(&tmp_file, &out_file) {
            let _ = std::fs::remove_file(&tmp_file);
            if !out_file.exists() {
                return Err(format!("Failed committing CBZ page cache: {}", e));
            }
        }
        prune_disk_cache(cache_dir, &out_file);
    }

    Ok(CbzPageInfo {
        page_index: idx,
        total_pages: entries.len(),
        image_path: out_file.to_string_lossy().into_owned(),
        page_name: entry_name.rsplit('/').next().unwrap_or(entry_name).to_string(),
    })
}
