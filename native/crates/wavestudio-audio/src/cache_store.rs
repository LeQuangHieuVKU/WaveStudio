use std::collections::HashMap;
use std::fs::{self, File};
use std::io::{self, Read, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};

use crate::{
    CoarseFrame, CoarseStream, SourceFingerprint, CACHE_FORMAT_VERSION, CANONICAL_SAMPLE_RATE,
    FFT_SIZE, SPECTRUM_BINS, SPECTRUM_PAGE_HOPS,
};

pub const PCM_MAGIC: [u8; 8] = *b"WSPCM16\0";
pub const PEAKS_MAGIC: [u8; 8] = *b"WSPEAKS\0";
pub const ANALYSIS_MAGIC: [u8; 8] = *b"WSANLYS\0";
pub const CHECKPOINT_MAGIC: [u8; 8] = *b"WSCKPT1\0";

pub const PCM_HEADER_SIZE: usize = 96;
pub const PEAKS_HEADER_SIZE: usize = 96;
pub const ANALYSIS_HEADER_SIZE: usize = 128;

pub const CHECKPOINT_PREROLL_US: i64 = 2_000_000;
pub const TAIL_VERIFY_SAMPLES: usize = 128; // 64 canonical stereo frames (interleaved i16)

// ============================================================================
// Disk Space Provider (Windows GetDiskFreeSpaceExW + injectable test seam)
// ============================================================================

pub trait DiskSpaceProvider: Send + Sync {
    fn available_bytes(&self, path: &Path) -> io::Result<u64>;
}

pub struct WindowsDiskSpaceProvider;

#[cfg(windows)]
impl DiskSpaceProvider for WindowsDiskSpaceProvider {
    fn available_bytes(&self, path: &Path) -> io::Result<u64> {
        use std::os::windows::ffi::OsStrExt;
        use windows_sys::Win32::Storage::FileSystem::GetDiskFreeSpaceExW;

        let query_path = if path.exists() {
            path.to_path_buf()
        } else if let Some(parent) = path.parent() {
            if parent.exists() {
                parent.to_path_buf()
            } else {
                std::env::current_dir()?
            }
        } else {
            std::env::current_dir()?
        };

        let mut wide: Vec<u16> = query_path.as_os_str().encode_wide().collect();
        wide.push(0);

        let mut free_bytes_available: u64 = 0;
        let mut total_bytes: u64 = 0;
        let mut total_free_bytes: u64 = 0;

        let ok = unsafe {
            GetDiskFreeSpaceExW(
                wide.as_ptr(),
                &mut free_bytes_available,
                &mut total_bytes,
                &mut total_free_bytes,
            )
        };
        if ok == 0 {
            return Err(io::Error::last_os_error());
        }
        Ok(free_bytes_available)
    }
}

#[cfg(not(windows))]
impl DiskSpaceProvider for WindowsDiskSpaceProvider {
    fn available_bytes(&self, _path: &Path) -> io::Result<u64> {
        Ok(u64::MAX / 2)
    }
}

// ============================================================================
// Cache File Paths (with R-3 separate `.peaks.final.tmp` for crash-safe finalize)
// ============================================================================

pub struct CachePaths {
    pub pcm_final: PathBuf,
    pub pcm_part: PathBuf,
    pub peaks_final: PathBuf,
    pub peaks_final_tmp: PathBuf,
    pub peaks_part: PathBuf,
    pub analysis_final: PathBuf,
    pub analysis_part: PathBuf,
    pub coarse_part: PathBuf,
    pub checkpoint_part: PathBuf,
}

impl CachePaths {
    pub fn for_fingerprint(cache_dir: &Path, fp: &SourceFingerprint) -> Self {
        let key = fp.cache_key_hex();
        Self {
            pcm_final: cache_dir.join(format!("{key}.pcm16")),
            pcm_part: cache_dir.join(format!("{key}.pcm16.part")),
            peaks_final: cache_dir.join(format!("{key}.peaks")),
            peaks_final_tmp: cache_dir.join(format!("{key}.peaks.final.tmp")),
            peaks_part: cache_dir.join(format!("{key}.peaks.part")),
            analysis_final: cache_dir.join(format!("{key}.analysis")),
            analysis_part: cache_dir.join(format!("{key}.analysis.part")),
            coarse_part: cache_dir.join(format!("{key}.coarse.part")),
            checkpoint_part: cache_dir.join(format!("{key}.checkpoint.part")),
        }
    }

    pub fn remove_parts(&self) {
        let _ = fs::remove_file(&self.pcm_part);
        let _ = fs::remove_file(&self.peaks_final_tmp);
        let _ = fs::remove_file(&self.peaks_part);
        let _ = fs::remove_file(&self.analysis_part);
        let _ = fs::remove_file(&self.coarse_part);
        let _ = fs::remove_file(&self.checkpoint_part);
    }

    pub fn remove_finals(&self) {
        let _ = fs::remove_file(&self.pcm_final);
        let _ = fs::remove_file(&self.peaks_final);
        let _ = fs::remove_file(&self.analysis_final);
    }
}

pub fn checkpoint_path_for(cache_dir: &Path, fp: &SourceFingerprint) -> PathBuf {
    CachePaths::for_fingerprint(cache_dir, fp).checkpoint_part
}

// ============================================================================
// CheckpointHeader (.checkpoint.part)
// ============================================================================

#[derive(Debug, Clone, PartialEq)]
pub struct CheckpointHeader {
    pub fingerprint: SourceFingerprint,
    pub last_committed_chunk_idx: u64,
    pub source_preroll_seek_us: i64,
    pub fft_overlap_tail_mono_f32: [f32; FFT_SIZE],
    pub tail_verify_frames_i16: [i16; TAIL_VERIFY_SAMPLES],
    pub header_crc32: u32,
}

impl CheckpointHeader {
    pub const SERIALIZED_SIZE: usize = 8
        + 4
        + SourceFingerprint::SERIALIZED_SIZE
        + 8
        + 8
        + (FFT_SIZE * 4)
        + (TAIL_VERIFY_SAMPLES * 2)
        + 4;

    fn payload_bytes(&self) -> Vec<u8> {
        let mut buf = Vec::with_capacity(Self::SERIALIZED_SIZE - 4);
        buf.extend_from_slice(&CHECKPOINT_MAGIC);
        buf.extend_from_slice(&CACHE_FORMAT_VERSION.to_le_bytes());
        self.fingerprint.write_to_buf(&mut buf);
        buf.extend_from_slice(&self.last_committed_chunk_idx.to_le_bytes());
        buf.extend_from_slice(&self.source_preroll_seek_us.to_le_bytes());
        for &s in &self.fft_overlap_tail_mono_f32 {
            buf.extend_from_slice(&s.to_le_bytes());
        }
        for &s in &self.tail_verify_frames_i16 {
            buf.extend_from_slice(&s.to_le_bytes());
        }
        buf
    }

    pub fn compute_crc32(&self) -> u32 {
        let payload = self.payload_bytes();
        crc32fast::hash(&payload)
    }

    pub fn verify_crc32(&self) -> bool {
        self.header_crc32 == self.compute_crc32()
    }

    pub fn to_bytes(&self) -> Vec<u8> {
        let mut buf = self.payload_bytes();
        buf.extend_from_slice(&self.header_crc32.to_le_bytes());
        debug_assert_eq!(buf.len(), Self::SERIALIZED_SIZE);
        buf
    }

    pub fn from_bytes(bytes: &[u8]) -> io::Result<Self> {
        if bytes.len() != Self::SERIALIZED_SIZE {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "invalid checkpoint byte length",
            ));
        }
        if bytes[0..8] != CHECKPOINT_MAGIC {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "invalid checkpoint magic",
            ));
        }
        let ver = u32::from_le_bytes(bytes[8..12].try_into().unwrap());
        if ver != CACHE_FORMAT_VERSION {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "unsupported checkpoint format version",
            ));
        }
        let mut pos = 12;
        let fingerprint = SourceFingerprint::read_from_slice(&bytes[pos..])?;
        pos += SourceFingerprint::SERIALIZED_SIZE;

        let last_committed_chunk_idx =
            u64::from_le_bytes(bytes[pos..pos + 8].try_into().unwrap());
        pos += 8;
        let source_preroll_seek_us = i64::from_le_bytes(bytes[pos..pos + 8].try_into().unwrap());
        pos += 8;

        let mut fft_overlap_tail_mono_f32 = [0.0f32; FFT_SIZE];
        for slot in &mut fft_overlap_tail_mono_f32 {
            *slot = f32::from_le_bytes(bytes[pos..pos + 4].try_into().unwrap());
            pos += 4;
        }

        let mut tail_verify_frames_i16 = [0i16; TAIL_VERIFY_SAMPLES];
        for slot in &mut tail_verify_frames_i16 {
            *slot = i16::from_le_bytes(bytes[pos..pos + 2].try_into().unwrap());
            pos += 2;
        }

        let header_crc32 = u32::from_le_bytes(bytes[pos..pos + 4].try_into().unwrap());
        Ok(Self {
            fingerprint,
            last_committed_chunk_idx,
            source_preroll_seek_us,
            fft_overlap_tail_mono_f32,
            tail_verify_frames_i16,
            header_crc32,
        })
    }
}

pub fn write_checkpoint(path: &Path, header: &CheckpointHeader) -> io::Result<()> {
    let tmp = path.with_extension("part.tmp");
    let bytes = header.to_bytes();
    {
        let mut f = File::create(&tmp)?;
        f.write_all(&bytes)?;
        f.flush()?;
    }
    atomic_replace(&tmp, path)
}

pub fn read_checkpoint(path: &Path) -> io::Result<CheckpointHeader> {
    let bytes = fs::read(path)?;
    CheckpointHeader::from_bytes(&bytes)
}

pub fn atomic_replace(src: &Path, dst: &Path) -> io::Result<()> {
    if dst.exists() {
        let _ = fs::remove_file(dst);
    }
    fs::rename(src, dst)
}

// ============================================================================
// Binary Headers for .pcm16, .peaks, .analysis
// ============================================================================

#[derive(Debug, Clone)]
pub struct PcmHeader {
    pub fingerprint: SourceFingerprint,
    pub sample_rate: u32,
    pub channels: u32,
    pub total_frames: u64,
}

impl PcmHeader {
    pub fn to_bytes(&self) -> [u8; PCM_HEADER_SIZE] {
        let mut buf = Vec::with_capacity(PCM_HEADER_SIZE);
        buf.extend_from_slice(&PCM_MAGIC);
        buf.extend_from_slice(&CACHE_FORMAT_VERSION.to_le_bytes());
        self.fingerprint.write_to_buf(&mut buf);
        buf.extend_from_slice(&self.sample_rate.to_le_bytes());
        buf.extend_from_slice(&self.channels.to_le_bytes());
        buf.extend_from_slice(&self.total_frames.to_le_bytes());
        buf.resize(PCM_HEADER_SIZE - 4, 0);
        let crc = crc32fast::hash(&buf);
        buf.extend_from_slice(&crc.to_le_bytes());
        buf.try_into().unwrap()
    }

    pub fn from_bytes(bytes: &[u8; PCM_HEADER_SIZE]) -> io::Result<Self> {
        if bytes[0..8] != PCM_MAGIC {
            return Err(io::Error::new(io::ErrorKind::InvalidData, "bad pcm16 magic"));
        }
        let ver = u32::from_le_bytes(bytes[8..12].try_into().unwrap());
        if ver != CACHE_FORMAT_VERSION {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "bad pcm16 format version",
            ));
        }
        let expected_crc = u32::from_le_bytes(bytes[PCM_HEADER_SIZE - 4..].try_into().unwrap());
        let actual_crc = crc32fast::hash(&bytes[..PCM_HEADER_SIZE - 4]);
        if expected_crc != actual_crc {
            return Err(io::Error::new(io::ErrorKind::InvalidData, "bad pcm16 crc32"));
        }
        let fingerprint = SourceFingerprint::read_from_slice(&bytes[12..])?;
        let sample_rate = u32::from_le_bytes(bytes[64..68].try_into().unwrap());
        let channels = u32::from_le_bytes(bytes[68..72].try_into().unwrap());
        let total_frames = u64::from_le_bytes(bytes[72..80].try_into().unwrap());
        if sample_rate != CANONICAL_SAMPLE_RATE || channels != 2 {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "unexpected pcm16 rate/channels",
            ));
        }
        Ok(Self {
            fingerprint,
            sample_rate,
            channels,
            total_frames,
        })
    }
}

#[derive(Debug, Clone)]
pub struct PeaksHeader {
    pub fingerprint: SourceFingerprint,
    pub total_frames: u64,
    pub level_count: u32,
    pub base_buckets: u64,
}

impl PeaksHeader {
    pub fn to_bytes(&self) -> [u8; PEAKS_HEADER_SIZE] {
        let mut buf = Vec::with_capacity(PEAKS_HEADER_SIZE);
        buf.extend_from_slice(&PEAKS_MAGIC);
        buf.extend_from_slice(&CACHE_FORMAT_VERSION.to_le_bytes());
        self.fingerprint.write_to_buf(&mut buf);
        buf.extend_from_slice(&self.total_frames.to_le_bytes());
        buf.extend_from_slice(&self.level_count.to_le_bytes());
        buf.extend_from_slice(&self.base_buckets.to_le_bytes());
        buf.resize(PEAKS_HEADER_SIZE - 4, 0);
        let crc = crc32fast::hash(&buf);
        buf.extend_from_slice(&crc.to_le_bytes());
        buf.try_into().unwrap()
    }

    pub fn from_bytes(bytes: &[u8; PEAKS_HEADER_SIZE]) -> io::Result<Self> {
        if bytes[0..8] != PEAKS_MAGIC {
            return Err(io::Error::new(io::ErrorKind::InvalidData, "bad peaks magic"));
        }
        let ver = u32::from_le_bytes(bytes[8..12].try_into().unwrap());
        if ver != CACHE_FORMAT_VERSION {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "bad peaks format version",
            ));
        }
        let expected_crc = u32::from_le_bytes(bytes[PEAKS_HEADER_SIZE - 4..].try_into().unwrap());
        let actual_crc = crc32fast::hash(&bytes[..PEAKS_HEADER_SIZE - 4]);
        if expected_crc != actual_crc {
            return Err(io::Error::new(io::ErrorKind::InvalidData, "bad peaks crc32"));
        }
        let fingerprint = SourceFingerprint::read_from_slice(&bytes[12..])?;
        let total_frames = u64::from_le_bytes(bytes[64..72].try_into().unwrap());
        let level_count = u32::from_le_bytes(bytes[72..76].try_into().unwrap());
        let base_buckets = u64::from_le_bytes(bytes[76..84].try_into().unwrap());
        Ok(Self {
            fingerprint,
            total_frames,
            level_count,
            base_buckets,
        })
    }
}

pub fn write_peaks_file(
    path: &Path,
    fp: &SourceFingerprint,
    total_frames: u64,
    levels: &[Vec<(i16, i16)>],
) -> io::Result<()> {
    let hdr = PeaksHeader {
        fingerprint: fp.clone(),
        total_frames,
        level_count: levels.len() as u32,
        base_buckets: levels.first().map_or(0, |l| l.len() as u64),
    };
    let mut f = io::BufWriter::with_capacity(256 * 1024, File::create(path)?);
    f.write_all(&hdr.to_bytes())?;
    for lvl in levels {
        f.write_all(&(lvl.len() as u64).to_le_bytes())?;
        for &(mn, mx) in lvl {
            f.write_all(&mn.to_le_bytes())?;
            f.write_all(&mx.to_le_bytes())?;
        }
    }
    f.flush()?;
    Ok(())
}

pub fn read_peaks_file(
    path: &Path,
    expected_fp: &SourceFingerprint,
) -> io::Result<(PeaksHeader, Vec<Vec<(i16, i16)>>)> {
    let mut f = io::BufReader::with_capacity(256 * 1024, File::open(path)?);
    let mut hdr_bytes = [0u8; PEAKS_HEADER_SIZE];
    f.read_exact(&mut hdr_bytes)?;
    let hdr = PeaksHeader::from_bytes(&hdr_bytes)?;
    if &hdr.fingerprint != expected_fp {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "peaks fingerprint mismatch",
        ));
    }
    let mut levels = Vec::with_capacity(hdr.level_count as usize);
    let mut chunk_buf = [0u8; 16 * 1024];
    for _ in 0..hdr.level_count {
        let mut len_buf = [0u8; 8];
        f.read_exact(&mut len_buf)?;
        let len = u64::from_le_bytes(len_buf) as usize;
        let mut lvl = Vec::with_capacity(len);
        let mut rem_items = len;
        while rem_items > 0 {
            let take_items = rem_items.min(chunk_buf.len() / 4);
            let slice = &mut chunk_buf[..take_items * 4];
            f.read_exact(slice)?;
            for c in slice.chunks_exact(4) {
                let mn = i16::from_le_bytes([c[0], c[1]]);
                let mx = i16::from_le_bytes([c[2], c[3]]);
                lvl.push((mn, mx));
            }
            rem_items -= take_items;
        }
        levels.push(lvl);
    }
    Ok((hdr, levels))
}

#[derive(Debug, Clone)]
pub struct AnalysisHeader {
    pub fingerprint: SourceFingerprint,
    pub total_frames: u64,
    pub total_hops: u64,
    pub spectrum_offset: u64,
    pub coarse_offset: u64,
    pub beats_offset: u64,
    pub beats_count: u64,
}

impl AnalysisHeader {
    pub fn to_bytes(&self) -> [u8; ANALYSIS_HEADER_SIZE] {
        let mut buf = Vec::with_capacity(ANALYSIS_HEADER_SIZE);
        buf.extend_from_slice(&ANALYSIS_MAGIC);
        buf.extend_from_slice(&CACHE_FORMAT_VERSION.to_le_bytes());
        self.fingerprint.write_to_buf(&mut buf);
        buf.extend_from_slice(&self.total_frames.to_le_bytes());
        buf.extend_from_slice(&self.total_hops.to_le_bytes());
        buf.extend_from_slice(&self.spectrum_offset.to_le_bytes());
        buf.extend_from_slice(&self.coarse_offset.to_le_bytes());
        buf.extend_from_slice(&self.beats_offset.to_le_bytes());
        buf.extend_from_slice(&self.beats_count.to_le_bytes());
        buf.resize(ANALYSIS_HEADER_SIZE - 4, 0);
        let crc = crc32fast::hash(&buf);
        buf.extend_from_slice(&crc.to_le_bytes());
        buf.try_into().unwrap()
    }

    pub fn from_bytes(bytes: &[u8; ANALYSIS_HEADER_SIZE]) -> io::Result<Self> {
        if bytes[0..8] != ANALYSIS_MAGIC {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "bad analysis magic",
            ));
        }
        let ver = u32::from_le_bytes(bytes[8..12].try_into().unwrap());
        if ver != CACHE_FORMAT_VERSION {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "bad analysis format version",
            ));
        }
        let expected_crc =
            u32::from_le_bytes(bytes[ANALYSIS_HEADER_SIZE - 4..].try_into().unwrap());
        let actual_crc = crc32fast::hash(&bytes[..ANALYSIS_HEADER_SIZE - 4]);
        if expected_crc != actual_crc {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "bad analysis crc32",
            ));
        }
        let fingerprint = SourceFingerprint::read_from_slice(&bytes[12..])?;
        let total_frames = u64::from_le_bytes(bytes[64..72].try_into().unwrap());
        let total_hops = u64::from_le_bytes(bytes[72..80].try_into().unwrap());
        let spectrum_offset = u64::from_le_bytes(bytes[80..88].try_into().unwrap());
        let coarse_offset = u64::from_le_bytes(bytes[88..96].try_into().unwrap());
        let beats_offset = u64::from_le_bytes(bytes[96..104].try_into().unwrap());
        let beats_count = u64::from_le_bytes(bytes[104..112].try_into().unwrap());
        Ok(Self {
            fingerprint,
            total_frames,
            total_hops,
            spectrum_offset,
            coarse_offset,
            beats_offset,
            beats_count,
        })
    }

    pub fn expected_file_len(&self) -> u64 {
        self.beats_offset + self.beats_count * 8
    }
}

pub fn read_analysis_metadata_and_coarse(
    path: &Path,
    expected_fp: &SourceFingerprint,
) -> io::Result<(AnalysisHeader, CoarseStream, Vec<i64>)> {
    let mut f = File::open(path)?;
    let actual_len = f.metadata()?.len();
    let mut hdr_bytes = [0u8; ANALYSIS_HEADER_SIZE];
    f.read_exact(&mut hdr_bytes)?;
    let hdr = AnalysisHeader::from_bytes(&hdr_bytes)?;
    if &hdr.fingerprint != expected_fp {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "analysis fingerprint mismatch",
        ));
    }
    if actual_len != hdr.expected_file_len() {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "analysis file length mismatch",
        ));
    }

    f.seek(SeekFrom::Start(hdr.coarse_offset))?;
    let mut reader = io::BufReader::with_capacity(256 * 1024, f);
    let total_hops = hdr.total_hops as usize;
    let mut coarse = CoarseStream::with_capacity(total_hops);
    let mut chunk_buf = [0u8; 64 * 1024];
    let items_per_buf = chunk_buf.len() / CoarseFrame::SERIALIZED_SIZE;
    let mut rem_hops = total_hops;
    while rem_hops > 0 {
        let take = rem_hops.min(items_per_buf);
        let slice = &mut chunk_buf[..take * CoarseFrame::SERIALIZED_SIZE];
        reader.read_exact(slice)?;
        for c in slice.chunks_exact(CoarseFrame::SERIALIZED_SIZE) {
            coarse.push(CoarseFrame::read_le(c));
        }
        rem_hops -= take;
    }

    let mut beats = Vec::with_capacity(hdr.beats_count as usize);
    let mut beat_buf = [0u8; 8];
    for _ in 0..hdr.beats_count {
        reader.read_exact(&mut beat_buf)?;
        beats.push(i64::from_le_bytes(beat_buf));
    }

    Ok((hdr, coarse, beats))
}

// ============================================================================
// O(1) Strictly Byte-Bounded LRU Cache (Zero Unsafe)
// ============================================================================

struct LruNode<V> {
    key: u64,
    value: Option<V>,
    byte_size: usize,
    prev: Option<usize>,
    next: Option<usize>,
}

pub struct DroppingByteLru<V> {
    cap_bytes: usize,
    used_bytes: usize,
    map: HashMap<u64, usize>,
    nodes: Vec<LruNode<V>>,
    free_slots: Vec<usize>,
    head: Option<usize>,
    tail: Option<usize>,
}

impl<V> DroppingByteLru<V> {
    pub fn new(cap_bytes: usize) -> Self {
        Self {
            cap_bytes,
            used_bytes: 0,
            map: HashMap::new(),
            nodes: Vec::new(),
            free_slots: Vec::new(),
            head: None,
            tail: None,
        }
    }

    pub fn used_bytes(&self) -> usize {
        self.used_bytes
    }

    pub fn capacity_bytes(&self) -> usize {
        self.cap_bytes
    }

    pub fn clear(&mut self) {
        self.map.clear();
        self.nodes.clear();
        self.free_slots.clear();
        self.head = None;
        self.tail = None;
        self.used_bytes = 0;
    }

    pub fn get(&mut self, key: u64) -> Option<&V> {
        let &idx = self.map.get(&key)?;
        self.move_to_front(idx);
        self.nodes[idx].value.as_ref()
    }

    pub fn insert(&mut self, key: u64, value: V, byte_size: usize) -> Option<&V> {
        if byte_size > self.cap_bytes {
            return None;
        }
        if let Some(&idx) = self.map.get(&key) {
            self.used_bytes = self.used_bytes.saturating_sub(self.nodes[idx].byte_size);
            self.nodes[idx].value = Some(value);
            self.nodes[idx].byte_size = byte_size;
            self.used_bytes += byte_size;
            self.move_to_front(idx);
            while self.used_bytes > self.cap_bytes {
                if !self.evict_tail() {
                    break;
                }
            }
            return self.map.get(&key).and_then(|&i| self.nodes[i].value.as_ref());
        }

        while self.used_bytes + byte_size > self.cap_bytes {
            if !self.evict_tail() {
                break;
            }
        }

        let idx = if let Some(slot) = self.free_slots.pop() {
            self.nodes[slot] = LruNode {
                key,
                value: Some(value),
                byte_size,
                prev: None,
                next: self.head,
            };
            slot
        } else {
            let slot = self.nodes.len();
            self.nodes.push(LruNode {
                key,
                value: Some(value),
                byte_size,
                prev: None,
                next: self.head,
            });
            slot
        };

        if let Some(old_head) = self.head {
            self.nodes[old_head].prev = Some(idx);
        } else {
            self.tail = Some(idx);
        }
        self.head = Some(idx);
        self.map.insert(key, idx);
        self.used_bytes += byte_size;
        self.nodes[idx].value.as_ref()
    }

    fn move_to_front(&mut self, idx: usize) {
        if self.head == Some(idx) {
            return;
        }
        let prev = self.nodes[idx].prev;
        let next = self.nodes[idx].next;
        if let Some(p) = prev {
            self.nodes[p].next = next;
        }
        if let Some(n) = next {
            self.nodes[n].prev = prev;
        } else {
            self.tail = prev;
        }
        self.nodes[idx].prev = None;
        self.nodes[idx].next = self.head;
        if let Some(old_head) = self.head {
            self.nodes[old_head].prev = Some(idx);
        }
        self.head = Some(idx);
        if self.tail.is_none() {
            self.tail = Some(idx);
        }
    }

    fn evict_tail(&mut self) -> bool {
        let Some(idx) = self.tail else {
            return false;
        };
        let key = self.nodes[idx].key;
        let prev = self.nodes[idx].prev;
        let bytes = self.nodes[idx].byte_size;

        self.tail = prev;
        if let Some(p) = prev {
            self.nodes[p].next = None;
        } else {
            self.head = None;
        }
        self.map.remove(&key);
        self.used_bytes = self.used_bytes.saturating_sub(bytes);
        self.nodes[idx].value = None;
        self.nodes[idx].prev = None;
        self.nodes[idx].next = None;
        self.free_slots.push(idx);
        true
    }
}

pub const SPECTRUM_PAGE_BYTES: usize = SPECTRUM_PAGE_HOPS * SPECTRUM_BINS;
