use std::fs::File;
use std::io::{self, Read, Seek, SeekFrom};
use std::path::Path;
use std::time::UNIX_EPOCH;

pub const FINGERPRINT_WINDOW_BYTES: u64 = 64 * 1024;
pub const FINGERPRINT_FULL_HASH_THRESHOLD: u64 = 3 * FINGERPRINT_WINDOW_BYTES; // 192 KiB

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SourceFingerprint {
    pub file_size_bytes: u64,
    pub mtime_utc_ns: i64,
    pub blake3_digest: [u8; 32],
    pub pipeline_format_version: u32,
}

impl SourceFingerprint {
    pub const SERIALIZED_SIZE: usize = 8 + 8 + 32 + 4; // 52 bytes

    pub fn cache_key_hex(&self) -> String {
        use std::fmt::Write;
        let mut s = String::with_capacity(32 + 12);
        for b in &self.blake3_digest[..16] {
            let _ = write!(&mut s, "{b:02x}");
        }
        let _ = write!(&mut s, "_v{}", self.pipeline_format_version);
        s
    }

    pub fn write_to_buf(&self, out: &mut Vec<u8>) {
        out.extend_from_slice(&self.file_size_bytes.to_le_bytes());
        out.extend_from_slice(&self.mtime_utc_ns.to_le_bytes());
        out.extend_from_slice(&self.blake3_digest);
        out.extend_from_slice(&self.pipeline_format_version.to_le_bytes());
    }

    pub fn read_from_slice(bytes: &[u8]) -> io::Result<Self> {
        if bytes.len() < Self::SERIALIZED_SIZE {
            return Err(io::Error::new(
                io::ErrorKind::UnexpectedEof,
                "truncated SourceFingerprint",
            ));
        }
        let file_size_bytes = u64::from_le_bytes(bytes[0..8].try_into().unwrap());
        let mtime_utc_ns = i64::from_le_bytes(bytes[8..16].try_into().unwrap());
        let mut blake3_digest = [0u8; 32];
        blake3_digest.copy_from_slice(&bytes[16..48]);
        let pipeline_format_version = u32::from_le_bytes(bytes[48..52].try_into().unwrap());
        Ok(Self {
            file_size_bytes,
            mtime_utc_ns,
            blake3_digest,
            pipeline_format_version,
        })
    }
}

/// Computes a deterministic 3-window 64 KiB BLAKE3 fingerprint (or full file hash if `<= 192 KiB`).
pub fn compute_fingerprint(path: &Path, pipeline_version: u32) -> io::Result<SourceFingerprint> {
    let mut file = File::open(path)?;
    let meta = file.metadata()?;
    let file_size_bytes = meta.len();
    let mtime = meta.modified()?;
    let mtime_utc_ns = match mtime.duration_since(UNIX_EPOCH) {
        Ok(dur) => dur.as_nanos().min(i64::MAX as u128) as i64,
        Err(err) => -(err.duration_since_or_zero_ns()),
    };

    let mut hasher = blake3::Hasher::new();
    let mut buf = vec![0u8; FINGERPRINT_WINDOW_BYTES as usize];

    if file_size_bytes <= FINGERPRINT_FULL_HASH_THRESHOLD {
        loop {
            let n = file.read(&mut buf)?;
            if n == 0 {
                break;
            }
            hasher.update(&buf[..n]);
        }
    } else {
        let mid_offset = file_size_bytes / 2;
        let tail_offset = file_size_bytes - FINGERPRINT_WINDOW_BYTES;

        for &offset in &[0u64, mid_offset, tail_offset] {
            file.seek(SeekFrom::Start(offset))?;
            file.read_exact(&mut buf)?;
            hasher.update(&buf);
        }
    }

    let blake3_digest = *hasher.finalize().as_bytes();
    Ok(SourceFingerprint {
        file_size_bytes,
        mtime_utc_ns,
        blake3_digest,
        pipeline_format_version: pipeline_version,
    })
}

trait SystemTimeErrorExt {
    fn duration_since_or_zero_ns(&self) -> i64;
}

impl SystemTimeErrorExt for std::time::SystemTimeError {
    fn duration_since_or_zero_ns(&self) -> i64 {
        self.duration().as_nanos().min(i64::MAX as u128) as i64
    }
}
