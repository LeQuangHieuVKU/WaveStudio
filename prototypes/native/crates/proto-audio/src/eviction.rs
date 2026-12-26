use std::fs;
use std::io;
use std::path::{Path, PathBuf};
use std::time::SystemTime;

struct CacheFileEntry {
    path: PathBuf,
    size: u64,
    last_used: SystemTime,
    is_pcm16: bool,
    is_active: bool,
}

fn normalize_path_for_prefix(path: &Path) -> String {
    let resolved = fs::canonicalize(path).unwrap_or_else(|_| {
        if path.is_absolute() {
            path.to_path_buf()
        } else {
            std::env::current_dir()
                .map(|cwd| cwd.join(path))
                .unwrap_or_else(|_| path.to_path_buf())
        }
    });
    let mut s = resolved.to_string_lossy().replace('/', "\\");
    if let Some(stripped) = s.strip_prefix(r"\\?\") {
        s = stripped.to_string();
    }
    while s.ends_with('\\') && s.len() > 3 {
        s.pop();
    }
    s.to_ascii_lowercase()
}

fn is_under_dir(file_norm: &str, dir_norm: &str) -> bool {
    if file_norm == dir_norm {
        return true;
    }
    file_norm.starts_with(dir_norm)
        && file_norm
            .as_bytes()
            .get(dir_norm.len())
            .copied()
            .map_or(false, |b| b == b'\\')
}

fn collect_cache_files(
    dir: &Path,
    active_norm: &str,
    out: &mut Vec<CacheFileEntry>,
) -> io::Result<()> {
    if !dir.exists() {
        return Ok(());
    }
    for entry_res in fs::read_dir(dir)? {
        let entry = entry_res?;
        let path = entry.path();
        let meta = entry.metadata()?;
        if meta.is_dir() {
            collect_cache_files(&path, active_norm, out)?;
        } else if meta.is_file() {
            let ext = path
                .extension()
                .and_then(|e| e.to_str())
                .map(|e| e.to_ascii_lowercase());
            let is_cache = matches!(ext.as_deref(), Some("pcm16") | Some("analysis") | Some("peaks"));
            if !is_cache {
                continue;
            }
            let file_norm = normalize_path_for_prefix(&path);
            let is_active = is_under_dir(&file_norm, active_norm);
            // Windows NTFS disables LastAccessTime updates by default; mtime is the reliable LRU timestamp.
            let last_used = meta.modified().unwrap_or(SystemTime::UNIX_EPOCH);
            out.push(CacheFileEntry {
                path,
                size: meta.len(),
                last_used,
                is_pcm16: ext.as_deref() == Some("pcm16"),
                is_active,
            });
        }
    }
    Ok(())
}

/// Evicts least-recently-used cross-project audio cache files under `cache_root` until total
/// cache size is `<= cap_bytes`.
///
/// Policy (Spec Section 9.4):
/// - Evicts `.pcm16` files from closed projects first (preserving lightweight `.peaks` & `.analysis` longer).
/// - Evicts `.analysis`/`.peaks` from closed projects only if still over `cap_bytes`.
/// - NEVER evicts any cache file belonging to `active_project_dir`.
pub fn evict_lru_caches(
    cache_root: &Path,
    cap_bytes: u64,
    active_project_dir: &Path,
) -> io::Result<u64> {
    let active_norm = normalize_path_for_prefix(active_project_dir);
    let mut entries = Vec::new();
    collect_cache_files(cache_root, &active_norm, &mut entries)?;

    let mut total_bytes: u64 = entries.iter().map(|e| e.size).sum();
    if total_bytes <= cap_bytes {
        return Ok(0);
    }

    let mut candidates: Vec<&CacheFileEntry> = entries.iter().filter(|e| !e.is_active).collect();
    // Tier 1: `.pcm16` first (oldest first); Tier 2: `.analysis`/`.peaks` (oldest first).
    candidates.sort_by(|a, b| {
        b.is_pcm16
            .cmp(&a.is_pcm16)
            .then_with(|| a.last_used.cmp(&b.last_used))
            .then_with(|| a.path.cmp(&b.path))
    });

    let mut freed_bytes: u64 = 0;
    for candidate in candidates {
        if total_bytes <= cap_bytes {
            break;
        }
        if fs::remove_file(&candidate.path).is_ok() {
            total_bytes = total_bytes.saturating_sub(candidate.size);
            freed_bytes += candidate.size;
        }
    }

    Ok(freed_bytes)
}
