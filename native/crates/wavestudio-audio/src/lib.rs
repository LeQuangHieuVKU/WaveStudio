pub mod analyzer;
pub mod cache_store;
pub mod clock;
pub mod downmix_resample;
pub mod eviction;
pub mod fingerprint;
pub mod mixer;

use std::collections::HashMap;
use std::fs::{self, File, OpenOptions as FsOpenOptions};
use std::io::{self, BufWriter, Read, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
use std::time::Instant;

use symphonia::core::audio::{AudioBufferRef, Channels, SampleBuffer, Signal};
use symphonia::core::codecs::{DecoderOptions, CODEC_TYPE_NULL};
use symphonia::core::errors::Error as SymphoniaError;
use symphonia::core::formats::{FormatOptions, SeekMode, SeekTo};
use symphonia::core::io::MediaSourceStream;
use symphonia::core::meta::MetadataOptions;
use symphonia::core::probe::Hint;
use symphonia::core::units::{Time, TimeBase};
use thiserror::Error;
use wavestudio_core::{EngineError, TimeUs};

pub use analyzer::{
    AudioBands, ChunkedFftAnalyzer, CoarseFrame, CoarseStream, EnvelopeCacheKey, EnvelopeParams,
    FftFrame, FluxBaseline, FrequencyBand,
};
pub use cache_store::{
    checkpoint_path_for, read_checkpoint, write_checkpoint, CheckpointHeader, DiskSpaceProvider,
    WindowsDiskSpaceProvider, CHECKPOINT_PREROLL_US, PCM_HEADER_SIZE, TAIL_VERIFY_SAMPLES,
};
pub use clock::{
    write_synthetic_wav_pcm16, write_synthetic_wav_pcm16_rate, AudioBandTelemetry,
    AudioClockDeviceInfo, AudioTelemetry, CpalMasterClock,
};
pub use downmix_resample::{
    downmix_to_stereo, i16_to_f32, stereo_f32_to_i16, ChannelLayout, StereoResampler,
    ITU_FOLD_GAIN,
};
pub use eviction::evict_lru_caches;
pub use fingerprint::{compute_fingerprint, SourceFingerprint};
pub use mixer::{AudioBusKind, AudioMixClip, AudioSourceReader, DualBusMixer};

use analyzer::{
    build_peak_pyramid, compute_base_peaks, compute_envelope_curve_into, compute_flux_baseline,
    dequantize_spectrum_u8, is_beat_active_at, pick_beats_from_baseline, quantize_spectrum_u8,
    sample_curve_at,
};
use cache_store::{
    atomic_replace, read_analysis_metadata_and_coarse, read_peaks_file, write_peaks_file,
    AnalysisHeader, CachePaths, DroppingByteLru, PcmHeader, ANALYSIS_HEADER_SIZE,
    SPECTRUM_PAGE_BYTES,
};
use downmix_resample::downmix_symphonia_channels;

pub const CANONICAL_SAMPLE_RATE: u32 = 48_000;
pub const CHUNK_FRAMES: usize = 192_000; // 4 s @ 48 kHz
pub const CHUNK_BYTES: usize = CHUNK_FRAMES * 4; // 768,000 bytes (interleaved stereo i16)
pub const FFT_SIZE: usize = 2048;
pub const FFT_HOP: usize = 400; // 120 Hz @ 48 kHz (480 hops / chunk)
pub const HOPS_PER_CHUNK: usize = CHUNK_FRAMES / FFT_HOP; // 480
pub const SPECTRUM_BINS: usize = 128;
pub const SPECTRUM_PAGE_HOPS: usize = 1200; // 10 s per spectrum page
pub const PEAK_BUCKET_FRAMES: usize = 256; // 750 buckets / chunk
pub const BASE_PEAKS_PER_CHUNK: usize = CHUNK_FRAMES / PEAK_BUCKET_FRAMES; // 750
pub const PIPELINE_FORMAT_VERSION: u32 = 1;
pub const CACHE_FORMAT_VERSION: u32 = 1;
const DEFAULT_BEAT_SENSITIVITY: f32 = 0.65;
const MAX_CACHED_ENVELOPES: usize = 4;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AudioCacheConfig {
    pub pcm_lru_bytes: usize,
    pub spectrum_lru_bytes: usize,
    pub disk_cache_cap_bytes: u64,
    pub checkpoint_interval_sec: u32,
    pub min_free_disk_floor_bytes: u64,
}

impl Default for AudioCacheConfig {
    fn default() -> Self {
        Self {
            pcm_lru_bytes: 128 * 1024 * 1024,
            spectrum_lru_bytes: 64 * 1024 * 1024,
            disk_cache_cap_bytes: 8 * 1024 * 1024 * 1024,
            checkpoint_interval_sec: 30,
            min_free_disk_floor_bytes: 512 * 1024 * 1024,
        }
    }
}

#[derive(Debug, Error)]
pub enum AudioError {
    #[error("I/O error: {0}")]
    Io(#[from] io::Error),

    #[error("audio decode error: {0}")]
    Decode(String),

    #[error("audio device error: {0}")]
    AudioDevice(String),

    #[error("insufficient disk space: available={available_bytes} bytes, required={required_bytes} bytes")]
    DiskSpaceLow {
        available_bytes: u64,
        required_bytes: u64,
    },

    #[error("audio indexing cancelled")]
    Cancelled,

    #[error("invalid audio cache: {0}")]
    InvalidCache(String),

    #[error("unsupported audio format: {0}")]
    UnsupportedFormat(String),
}

impl From<AudioError> for EngineError {
    fn from(err: AudioError) -> Self {
        match err {
            AudioError::AudioDevice(msg) => EngineError::AudioDevice(msg),
            AudioError::Cancelled => EngineError::Cancelled,
            AudioError::Io(e) if e.kind() == io::ErrorKind::NotFound => {
                EngineError::MediaNotFound(e.to_string())
            }
            other => EngineError::MediaDecode(other.to_string()),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AudioFileProbe {
    pub sample_rate: u32,
    pub channels: usize,
    pub duration_us: Option<TimeUs>,
    pub codec_summary: String,
}

/// Fast Symphonia header probe used by Import and Relink MediaValidator without full indexing.
pub fn probe_audio_file(source_path: &Path) -> Result<AudioFileProbe, AudioError> {
    let src_file = File::open(source_path)?;
    let mss = MediaSourceStream::new(Box::new(src_file), Default::default());

    let mut hint = Hint::new();
    if let Some(ext) = source_path.extension().and_then(|e| e.to_str()) {
        hint.with_extension(ext);
    }

    let probed = symphonia::default::get_probe()
        .format(
            &hint,
            mss,
            &FormatOptions {
                enable_gapless: true,
                ..Default::default()
            },
            &MetadataOptions::default(),
        )
        .map_err(|e| AudioError::UnsupportedFormat(format!("audio probe failed: {e}")))?;

    let format = probed.format;
    let track = format
        .default_track()
        .or_else(|| {
            format
                .tracks()
                .iter()
                .find(|t| t.codec_params.codec != CODEC_TYPE_NULL)
        })
        .ok_or_else(|| AudioError::UnsupportedFormat("no audio track found".into()))?;

    let params = &track.codec_params;
    // Validate that a decoder can actually be instantiated for this codec.
    let _decoder = symphonia::default::get_codecs()
        .make(params, &DecoderOptions::default())
        .map_err(|e| AudioError::UnsupportedFormat(format!("codec init failed: {e}")))?;

    let sample_rate = params
        .sample_rate
        .ok_or_else(|| AudioError::UnsupportedFormat("unknown sample rate".into()))?;
    let channels = params.channels.map_or(2, |c| c.count());
    let duration_us = params
        .n_frames
        .map(|n| ((u128::from(n) * 1_000_000) / u128::from(sample_rate)) as TimeUs);

    Ok(AudioFileProbe {
        sample_rate,
        channels,
        duration_us,
        codec_summary: format!("{:?} {}Hz {}ch", params.codec, sample_rate, channels),
    })
}

#[derive(Debug, Clone, Copy)]
pub struct IndexingProgress {
    pub committed_chunks: u64,
    pub analyzed_us: i64,
    pub total_duration_us: i64,
    pub first_playable_ready: bool,
    pub resumed_from_checkpoint: bool,
}

pub struct OpenOptions {
    pub cancel: Option<Arc<AtomicBool>>,
    pub disk_space_provider: Option<Arc<dyn DiskSpaceProvider>>,
    pub on_progress: Option<Box<dyn FnMut(IndexingProgress) + Send>>,
    pub force_reindex: bool,
}

impl Default for OpenOptions {
    fn default() -> Self {
        Self {
            cancel: None,
            disk_space_provider: None,
            on_progress: None,
            force_reindex: false,
        }
    }
}

pub fn estimate_required_cache_bytes(duration_us: i64) -> u64 {
    let sec = (duration_us.max(0) as f64) / 1_000_000.0;
    (sec * 210_280.0).ceil() as u64 + 65_536
}

fn required_free_disk_bytes(remaining_cache_bytes: u64, floor_bytes: u64) -> u64 {
    let with_margin = ((remaining_cache_bytes as f64) * 1.25).ceil() as u64;
    with_margin.saturating_add(floor_bytes)
}

fn check_disk_space(
    provider: &dyn DiskSpaceProvider,
    cache_dir: &Path,
    remaining_cache_bytes: u64,
    floor_bytes: u64,
) -> Result<(), AudioError> {
    let available = provider.available_bytes(cache_dir)?;
    let required = required_free_disk_bytes(remaining_cache_bytes, floor_bytes);
    if available < required {
        return Err(AudioError::DiskSpaceLow {
            available_bytes: available,
            required_bytes: required,
        });
    }
    Ok(())
}

fn packet_ts_to_source_frame(ts: u64, time_base: Option<TimeBase>, sample_rate: u32) -> u64 {
    if let Some(tb) = time_base {
        if tb.numer == 1 && tb.denom == sample_rate {
            return ts;
        }
        let num = (ts as u128) * (tb.numer as u128) * (sample_rate as u128);
        let den = (tb.denom as u128).max(1);
        ((num + den / 2) / den) as u64
    } else {
        ts
    }
}

pub struct LongFormAudioEngine {
    fingerprint: SourceFingerprint,
    pcm_path: PathBuf,
    analysis_path: PathBuf,
    peaks_path: PathBuf,
    pcm_file: File,
    analysis_file: File,
    analysis_header: AnalysisHeader,
    total_frames: u64,
    duration_us: i64,
    coarse: CoarseStream,
    flux_baseline: Option<Vec<FluxBaseline>>,
    beats: Vec<i64>,
    peak_pyramid: Vec<Vec<(i16, i16)>>,
    pcm_lru: DroppingByteLru<Vec<i16>>,
    spectrum_lru: DroppingByteLru<Vec<u8>>,
    envelope_cache: HashMap<EnvelopeCacheKey, Vec<f32>>,
    envelope_lru_order: Vec<EnvelopeCacheKey>,
    envelope_pool: Vec<Vec<f32>>,
    was_warm_cache: bool,
    resumed_from_checkpoint: bool,
    fell_back_to_clean_reindex: bool,
    first_waveform_ready_ms: f64,
}

impl LongFormAudioEngine {
    pub fn open(
        source_path: &Path,
        cache_dir: &Path,
        config: AudioCacheConfig,
    ) -> Result<Self, AudioError> {
        Self::open_with_options(source_path, cache_dir, config, OpenOptions::default())
    }

    pub fn open_with_options(
        source_path: &Path,
        cache_dir: &Path,
        config: AudioCacheConfig,
        mut options: OpenOptions,
    ) -> Result<Self, AudioError> {
        let t_start = Instant::now();
        fs::create_dir_all(cache_dir)?;

        let fp = compute_fingerprint(source_path, PIPELINE_FORMAT_VERSION)?;
        let paths = CachePaths::for_fingerprint(cache_dir, &fp);

        if !options.force_reindex {
            if let Ok(engine) = Self::try_open_warm(&paths, &fp, &config, t_start) {
                return Ok(engine);
            }
        } else {
            paths.remove_finals();
            paths.remove_parts();
        }

        let disk_provider: Arc<dyn DiskSpaceProvider> = options
            .disk_space_provider
            .take()
            .unwrap_or_else(|| Arc::new(WindowsDiskSpaceProvider));

        let (resumed_from_checkpoint, fell_back_to_clean_reindex, first_ready_ms) =
            Self::index_source_to_cache(
                source_path,
                cache_dir,
                &paths,
                &fp,
                &config,
                disk_provider.as_ref(),
                options.cancel.as_deref(),
                &mut options.on_progress,
                t_start,
            )?;

        let mut engine = Self::try_open_warm(&paths, &fp, &config, t_start)?;
        engine.was_warm_cache = false;
        engine.resumed_from_checkpoint = resumed_from_checkpoint;
        engine.fell_back_to_clean_reindex = fell_back_to_clean_reindex;
        engine.first_waveform_ready_ms = first_ready_ms;
        Ok(engine)
    }

    fn try_open_warm(
        paths: &CachePaths,
        fp: &SourceFingerprint,
        config: &AudioCacheConfig,
        t_start: Instant,
    ) -> Result<Self, AudioError> {
        if !paths.pcm_final.exists() || !paths.peaks_final.exists() || !paths.analysis_final.exists()
        {
            return Err(AudioError::InvalidCache("missing cache files".into()));
        }

        let mut pcm_file = File::open(&paths.pcm_final)?;
        let pcm_len = pcm_file.metadata()?.len();
        let mut pcm_hdr_bytes = [0u8; PCM_HEADER_SIZE];
        pcm_file.read_exact(&mut pcm_hdr_bytes)?;
        let pcm_hdr = PcmHeader::from_bytes(&pcm_hdr_bytes)
            .map_err(|e| AudioError::InvalidCache(e.to_string()))?;

        if &pcm_hdr.fingerprint != fp {
            return Err(AudioError::InvalidCache("pcm16 fingerprint mismatch".into()));
        }
        let expected_pcm_len = (PCM_HEADER_SIZE as u64) + pcm_hdr.total_frames * 4;
        if pcm_len != expected_pcm_len {
            return Err(AudioError::InvalidCache(format!(
                "pcm16 byte length mismatch: actual={pcm_len}, expected={expected_pcm_len}"
            )));
        }

        let (peaks_hdr, peak_pyramid) = read_peaks_file(&paths.peaks_final, fp)
            .map_err(|e| AudioError::InvalidCache(e.to_string()))?;
        if peaks_hdr.total_frames != pcm_hdr.total_frames {
            return Err(AudioError::InvalidCache("peaks total_frames mismatch".into()));
        }

        let (analysis_header, coarse, beats) =
            read_analysis_metadata_and_coarse(&paths.analysis_final, fp)
                .map_err(|e| AudioError::InvalidCache(e.to_string()))?;
        if analysis_header.total_frames != pcm_hdr.total_frames {
            return Err(AudioError::InvalidCache(
                "analysis total_frames mismatch".into(),
            ));
        }

        let analysis_file = File::open(&paths.analysis_final)?;
        let duration_us =
            ((pcm_hdr.total_frames as u128 * 1_000_000) / (CANONICAL_SAMPLE_RATE as u128)) as i64;
        let ready_ms = t_start.elapsed().as_secs_f64() * 1000.0;

        let coarse_len = coarse.len();
        Ok(Self {
            fingerprint: fp.clone(),
            pcm_path: paths.pcm_final.clone(),
            analysis_path: paths.analysis_final.clone(),
            peaks_path: paths.peaks_final.clone(),
            pcm_file,
            analysis_file,
            analysis_header,
            total_frames: pcm_hdr.total_frames,
            duration_us,
            coarse,
            flux_baseline: None,
            beats,
            peak_pyramid,
            pcm_lru: DroppingByteLru::new(config.pcm_lru_bytes),
            spectrum_lru: DroppingByteLru::new(config.spectrum_lru_bytes),
            envelope_cache: HashMap::new(),
            envelope_lru_order: Vec::new(),
            envelope_pool: vec![vec![0.0f32; coarse_len]],
            was_warm_cache: true,
            resumed_from_checkpoint: false,
            fell_back_to_clean_reindex: false,
            first_waveform_ready_ms: ready_ms,
        })
    }

    #[allow(clippy::too_many_arguments)]
    fn index_source_to_cache(
        source_path: &Path,
        cache_dir: &Path,
        paths: &CachePaths,
        fp: &SourceFingerprint,
        config: &AudioCacheConfig,
        disk_provider: &dyn DiskSpaceProvider,
        cancel: Option<&AtomicBool>,
        on_progress: &mut Option<Box<dyn FnMut(IndexingProgress) + Send>>,
        t_start: Instant,
    ) -> Result<(bool, bool, f64), AudioError> {
        let mut fell_back_to_clean = false;
        if paths.checkpoint_part.exists() {
            match Self::try_index_from_checkpoint(
                source_path,
                cache_dir,
                paths,
                fp,
                config,
                disk_provider,
                cancel,
                on_progress,
                t_start,
            ) {
                Ok(first_ready_ms) => return Ok((true, false, first_ready_ms)),
                Err(ResumeOutcome::Fatal(err)) => return Err(err),
                Err(ResumeOutcome::FallbackToCleanReindex) => {
                    paths.remove_parts();
                    fell_back_to_clean = true;
                }
            }
        }

        paths.remove_parts();
        let first_ready_ms = Self::run_indexing_pass(
            source_path,
            cache_dir,
            paths,
            fp,
            config,
            disk_provider,
            cancel,
            on_progress,
            t_start,
            None,
        )?;
        Ok((false, fell_back_to_clean, first_ready_ms))
    }

    #[allow(clippy::too_many_arguments)]
    fn try_index_from_checkpoint(
        source_path: &Path,
        cache_dir: &Path,
        paths: &CachePaths,
        fp: &SourceFingerprint,
        config: &AudioCacheConfig,
        disk_provider: &dyn DiskSpaceProvider,
        cancel: Option<&AtomicBool>,
        on_progress: &mut Option<Box<dyn FnMut(IndexingProgress) + Send>>,
        t_start: Instant,
    ) -> Result<f64, ResumeOutcome> {
        let ckpt = match read_checkpoint(&paths.checkpoint_part) {
            Ok(c) => c,
            Err(_) => return Err(ResumeOutcome::FallbackToCleanReindex),
        };
        if !ckpt.verify_crc32() || &ckpt.fingerprint != fp || ckpt.last_committed_chunk_idx == 0 {
            return Err(ResumeOutcome::FallbackToCleanReindex);
        }

        let committed = ckpt.last_committed_chunk_idx;
        let expected_pcm_bytes = (PCM_HEADER_SIZE as u64) + committed * (CHUNK_BYTES as u64);
        let expected_peaks_bytes = committed * (BASE_PEAKS_PER_CHUNK as u64) * 4;
        let expected_spec_bytes = (ANALYSIS_HEADER_SIZE as u64)
            + committed * (HOPS_PER_CHUNK as u64) * (SPECTRUM_BINS as u64);
        let expected_coarse_bytes =
            committed * (HOPS_PER_CHUNK as u64) * (CoarseFrame::SERIALIZED_SIZE as u64);

        let check_min_len = |p: &Path, min_len: u64| -> bool {
            fs::metadata(p).map_or(false, |m| m.len() >= min_len)
        };
        if !check_min_len(&paths.pcm_part, expected_pcm_bytes)
            || !check_min_len(&paths.peaks_part, expected_peaks_bytes)
            || !check_min_len(&paths.analysis_part, expected_spec_bytes)
            || !check_min_len(&paths.coarse_part, expected_coarse_bytes)
        {
            return Err(ResumeOutcome::FallbackToCleanReindex);
        }

        Self::run_indexing_pass(
            source_path,
            cache_dir,
            paths,
            fp,
            config,
            disk_provider,
            cancel,
            on_progress,
            t_start,
            Some(ckpt),
        )
        .map_err(|e| match e {
            AudioError::InvalidCache(_) => ResumeOutcome::FallbackToCleanReindex,
            other => ResumeOutcome::Fatal(other),
        })
    }

    #[allow(clippy::too_many_arguments)]
    fn run_indexing_pass(
        source_path: &Path,
        cache_dir: &Path,
        paths: &CachePaths,
        fp: &SourceFingerprint,
        config: &AudioCacheConfig,
        disk_provider: &dyn DiskSpaceProvider,
        cancel: Option<&AtomicBool>,
        on_progress: &mut Option<Box<dyn FnMut(IndexingProgress) + Send>>,
        t_start: Instant,
        resume_ckpt: Option<CheckpointHeader>,
    ) -> Result<f64, AudioError> {
        let src_file = File::open(source_path)?;
        let mss = MediaSourceStream::new(Box::new(src_file), Default::default());

        let mut hint = Hint::new();
        if let Some(ext) = source_path.extension().and_then(|e| e.to_str()) {
            hint.with_extension(ext);
        }

        let probed = symphonia::default::get_probe()
            .format(
                &hint,
                mss,
                &FormatOptions {
                    enable_gapless: true,
                    ..Default::default()
                },
                &MetadataOptions::default(),
            )
            .map_err(|e| AudioError::UnsupportedFormat(format!("probe failed: {e}")))?;

        let mut format = probed.format;
        let track = format
            .default_track()
            .or_else(|| {
                format
                    .tracks()
                    .iter()
                    .find(|t| t.codec_params.codec != CODEC_TYPE_NULL)
            })
            .ok_or_else(|| AudioError::UnsupportedFormat("no audio track found".into()))?;

        let track_id = track.id;
        let codec_params = track.codec_params.clone();
        let source_rate = codec_params
            .sample_rate
            .ok_or_else(|| AudioError::UnsupportedFormat("unknown sample rate".into()))?;
        let time_base = codec_params.time_base;
        let est_duration_us = codec_params
            .n_frames
            .map(|n| ((n as u128 * 1_000_000) / (source_rate as u128)) as i64)
            .unwrap_or(0);

        let mut decoder = symphonia::default::get_codecs()
            .make(&codec_params, &DecoderOptions::default())
            .map_err(|e| AudioError::UnsupportedFormat(format!("codec init failed: {e}")))?;

        let mut resampler = StereoResampler::new(source_rate).map_err(AudioError::Decode)?;
        let checkpoint_chunks = ((config.checkpoint_interval_sec.max(4) + 3) / 4) as u64;

        let committed_start_chunks = resume_ckpt
            .as_ref()
            .map_or(0, |c| c.last_committed_chunk_idx);
        let already_written_us = (committed_start_chunks as i64) * 4_000_000;
        let remaining_est_us = (est_duration_us - already_written_us).max(0);
        let remaining_est_bytes = estimate_required_cache_bytes(remaining_est_us);
        check_disk_space(
            disk_provider,
            cache_dir,
            remaining_est_bytes,
            config.min_free_disk_floor_bytes,
        )?;

        let mut pending_i16: Vec<i16> = Vec::with_capacity(CHUNK_FRAMES * 2 + 16_384);
        let mut chunk_mono_f32: Vec<f32> = Vec::with_capacity(CHUNK_FRAMES);
        let mut stereo_f32_scratch: Vec<[f32; 2]> = Vec::with_capacity(16_384);
        let mut resampled_f32_scratch: Vec<[f32; 2]> = Vec::with_capacity(16_384);
        let mut sample_buf: Option<SampleBuffer<f32>> = None;

        let mut resumed = false;
        let mut eof_reached = false;
        if let Some(ckpt) = &resume_ckpt {
            let target_canonical = ckpt.last_committed_chunk_idx * (CHUNK_FRAMES as u64);
            let seek_us = ckpt.source_preroll_seek_us.max(0) as u64;
            let seek_time =
                Time::new(seek_us / 1_000_000, (seek_us % 1_000_000) as f64 / 1_000_000.0);

            if format
                .seek(
                    SeekMode::Accurate,
                    SeekTo::Time {
                        time: seek_time,
                        track_id: Some(track_id),
                    },
                )
                .is_err()
                && format
                    .seek(
                        SeekMode::Coarse,
                        SeekTo::Time {
                            time: seek_time,
                            track_id: Some(track_id),
                        },
                    )
                    .is_err()
            {
                return Err(AudioError::InvalidCache("checkpoint seek failed".into()));
            }
            decoder.reset();

            let align_step = resampler.align_step();
            let mut started_resampler = false;
            let mut canonical_pos: u64 = 0;
            let mut verify_tail = [0i16; TAIL_VERIFY_SAMPLES];
            let mut verify_filled: usize = 0;
            let mut verified = false;

            loop {
                if let Some(flag) = cancel {
                    if flag.load(Ordering::Relaxed) {
                        return Err(AudioError::Cancelled);
                    }
                }
                let packet = match format.next_packet() {
                    Ok(p) => p,
                    Err(SymphoniaError::IoError(e))
                        if e.kind() == io::ErrorKind::UnexpectedEof =>
                    {
                        eof_reached = true;
                        break;
                    }
                    Err(SymphoniaError::ResetRequired) => {
                        decoder.reset();
                        continue;
                    }
                    Err(e) => return Err(AudioError::Decode(e.to_string())),
                };
                if packet.track_id() != track_id {
                    continue;
                }
                let pkt_src_frame = packet_ts_to_source_frame(packet.ts(), time_base, source_rate);
                let decoded = match decoder.decode(&packet) {
                    Ok(d) => d,
                    Err(SymphoniaError::DecodeError(_)) => continue,
                    Err(e) => return Err(AudioError::Decode(e.to_string())),
                };

                stereo_f32_scratch.clear();
                decode_buffer_to_stereo_f32(decoded, &mut sample_buf, &mut stereo_f32_scratch);
                let pkt_frames = stereo_f32_scratch.len() as u64;
                if pkt_frames == 0 {
                    continue;
                }

                let feed_slice = if !started_resampler {
                    let rem = pkt_src_frame % align_step;
                    let skip = if rem == 0 { 0 } else { (align_step - rem) as usize };
                    if skip >= stereo_f32_scratch.len() {
                        continue;
                    }
                    let aligned_src = pkt_src_frame + skip as u64;
                    let start_canon = ((aligned_src as u128 * CANONICAL_SAMPLE_RATE as u128)
                        / (source_rate as u128)) as u64;
                    if start_canon + (TAIL_VERIFY_SAMPLES as u64 / 2) > target_canonical {
                        return Err(AudioError::InvalidCache(
                            "pre-roll seek landed too close to checkpoint".into(),
                        ));
                    }
                    canonical_pos = start_canon;
                    started_resampler = true;
                    &stereo_f32_scratch[skip..]
                } else {
                    &stereo_f32_scratch[..]
                };

                resampled_f32_scratch.clear();
                resampler
                    .push_stereo(feed_slice, &mut resampled_f32_scratch)
                    .map_err(AudioError::Decode)?;

                for &[l, r] in &resampled_f32_scratch {
                    let li = stereo_f32_to_i16(l);
                    let ri = stereo_f32_to_i16(r);
                    if canonical_pos < target_canonical {
                        let dist_to_target = (target_canonical - canonical_pos) as usize;
                        if dist_to_target <= TAIL_VERIFY_SAMPLES / 2 {
                            let idx = (TAIL_VERIFY_SAMPLES / 2 - dist_to_target) * 2;
                            verify_tail[idx] = li;
                            verify_tail[idx + 1] = ri;
                            verify_filled += 2;
                        }
                        canonical_pos += 1;
                    } else {
                        pending_i16.push(li);
                        pending_i16.push(ri);
                    }
                }

                if canonical_pos >= target_canonical {
                    let tail_ok = if verify_filled != TAIL_VERIFY_SAMPLES {
                        false
                    } else if resampler.is_bypass() {
                        verify_tail == ckpt.tail_verify_frames_i16
                    } else {
                        verify_tail
                            .iter()
                            .zip(ckpt.tail_verify_frames_i16.iter())
                            .all(|(&a, &b)| (a as i32 - b as i32).abs() <= 1)
                    };
                    if !tail_ok {
                        return Err(AudioError::InvalidCache(
                            "VBR tail_verify_frames_i16 mismatch on checkpoint resume".into(),
                        ));
                    }
                    verified = true;
                    break;
                }
            }

            if !verified {
                return Err(AudioError::InvalidCache(
                    "reached EOF before checkpoint verification".into(),
                ));
            }
            resumed = true;
        }

        let mut committed_chunks: u64 = committed_start_chunks;
        let mut total_frames: u64 = committed_start_chunks * (CHUNK_FRAMES as u64);
        let mut coarse: Vec<CoarseFrame>;
        let mut base_peaks: Vec<(i16, i16)>;
        let mut analyzer: ChunkedFftAnalyzer;
        let mut pcm_writer: BufWriter<File>;
        let mut peaks_part_writer: BufWriter<File>;
        let mut analysis_writer: BufWriter<File>;
        let mut coarse_part_writer: BufWriter<File>;

        if let Some(ckpt) = &resume_ckpt {
            let pcm_off = (PCM_HEADER_SIZE as u64) + committed_chunks * (CHUNK_BYTES as u64);
            let peaks_off = committed_chunks * (BASE_PEAKS_PER_CHUNK as u64) * 4;
            let spec_off = (ANALYSIS_HEADER_SIZE as u64)
                + committed_chunks * (HOPS_PER_CHUNK as u64) * (SPECTRUM_BINS as u64);
            let coarse_off = committed_chunks
                * (HOPS_PER_CHUNK as u64)
                * (CoarseFrame::SERIALIZED_SIZE as u64);

            {
                let mut cf = File::open(&paths.coarse_part)?;
                let mut raw = vec![0u8; coarse_off as usize];
                cf.read_exact(&mut raw)?;
                coarse = Vec::with_capacity(
                    (coarse_off as usize / CoarseFrame::SERIALIZED_SIZE) + 1024,
                );
                for c in raw.chunks_exact(CoarseFrame::SERIALIZED_SIZE) {
                    coarse.push(CoarseFrame::read_le(c));
                }
            }
            {
                let mut pf = File::open(&paths.peaks_part)?;
                let mut raw = vec![0u8; peaks_off as usize];
                pf.read_exact(&mut raw)?;
                base_peaks = Vec::with_capacity((peaks_off as usize / 4) + 1024);
                for c in raw.chunks_exact(4) {
                    base_peaks.push((
                        i16::from_le_bytes([c[0], c[1]]),
                        i16::from_le_bytes([c[2], c[3]]),
                    ));
                }
            }

            let open_trunc_append = |p: &Path, len: u64| -> io::Result<BufWriter<File>> {
                let mut f = FsOpenOptions::new().read(true).write(true).open(p)?;
                f.set_len(len)?;
                f.seek(SeekFrom::Start(len))?;
                Ok(BufWriter::with_capacity(1024 * 1024, f))
            };
            pcm_writer = open_trunc_append(&paths.pcm_part, pcm_off)?;
            peaks_part_writer = open_trunc_append(&paths.peaks_part, peaks_off)?;
            analysis_writer = open_trunc_append(&paths.analysis_part, spec_off)?;
            coarse_part_writer = open_trunc_append(&paths.coarse_part, coarse_off)?;

            analyzer = ChunkedFftAnalyzer::from_overlap_tail(ckpt.fft_overlap_tail_mono_f32);
        } else {
            coarse = Vec::new();
            base_peaks = Vec::new();
            analyzer = ChunkedFftAnalyzer::new();

            let mut pf = File::create(&paths.pcm_part)?;
            let placeholder_pcm_hdr = PcmHeader {
                fingerprint: fp.clone(),
                sample_rate: CANONICAL_SAMPLE_RATE,
                channels: 2,
                total_frames: 0,
            };
            pf.write_all(&placeholder_pcm_hdr.to_bytes())?;
            pcm_writer = BufWriter::with_capacity(1024 * 1024, pf);

            peaks_part_writer =
                BufWriter::with_capacity(256 * 1024, File::create(&paths.peaks_part)?);

            let mut af = File::create(&paths.analysis_part)?;
            af.write_all(&[0u8; ANALYSIS_HEADER_SIZE])?;
            analysis_writer = BufWriter::with_capacity(1024 * 1024, af);

            coarse_part_writer =
                BufWriter::with_capacity(256 * 1024, File::create(&paths.coarse_part)?);
        }

        let mut chunk_pcm_bytes = vec![0u8; CHUNK_BYTES];
        let mut chunk_peaks_bytes: Vec<u8> = Vec::with_capacity(BASE_PEAKS_PER_CHUNK * 4);
        let mut chunk_spec_bytes: Vec<u8> = Vec::with_capacity(HOPS_PER_CHUNK * SPECTRUM_BINS);
        let mut chunk_coarse_bytes: Vec<u8> =
            Vec::with_capacity(HOPS_PER_CHUNK * CoarseFrame::SERIALIZED_SIZE);
        let mut spec_u8 = [0u8; SPECTRUM_BINS];
        let mut last_checkpoint_chunk = committed_chunks;
        let mut first_ready_ms: Option<f64> = if resumed {
            Some(t_start.elapsed().as_secs_f64() * 1000.0)
        } else {
            None
        };
        let mut last_tail_i16 = [0i16; TAIL_VERIFY_SAMPLES];

        let mut commit_chunk = |frames_i16: &[i16], is_full_chunk: bool| -> Result<(), AudioError> {
            let num_frames = frames_i16.len() / 2;
            if num_frames == 0 {
                return Ok(());
            }

            chunk_pcm_bytes.clear();
            for &s in frames_i16 {
                chunk_pcm_bytes.extend_from_slice(&s.to_le_bytes());
            }
            pcm_writer.write_all(&chunk_pcm_bytes)?;

            if frames_i16.len() >= TAIL_VERIFY_SAMPLES {
                last_tail_i16
                    .copy_from_slice(&frames_i16[frames_i16.len() - TAIL_VERIFY_SAMPLES..]);
            }

            let peaks_before = base_peaks.len();
            compute_base_peaks(frames_i16, &mut base_peaks);
            chunk_peaks_bytes.clear();
            for &(mn, mx) in &base_peaks[peaks_before..] {
                chunk_peaks_bytes.extend_from_slice(&mn.to_le_bytes());
                chunk_peaks_bytes.extend_from_slice(&mx.to_le_bytes());
            }
            peaks_part_writer.write_all(&chunk_peaks_bytes)?;

            chunk_mono_f32.clear();
            chunk_mono_f32.reserve(num_frames);
            for pair in frames_i16.chunks_exact(2) {
                let m = ((pair[0] as f32) + (pair[1] as f32)) * (0.5 / 32768.0);
                chunk_mono_f32.push(m);
            }

            chunk_spec_bytes.clear();
            chunk_coarse_bytes.clear();
            analyzer.process_mono_chunk_streaming(&chunk_mono_f32, |cframe, bins| {
                coarse.push(cframe);
                cframe.write_le(&mut chunk_coarse_bytes);
                quantize_spectrum_u8(bins, &mut spec_u8);
                chunk_spec_bytes.extend_from_slice(&spec_u8);
            });
            analysis_writer.write_all(&chunk_spec_bytes)?;
            coarse_part_writer.write_all(&chunk_coarse_bytes)?;

            total_frames += num_frames as u64;
            if is_full_chunk {
                committed_chunks += 1;
            }

            let first_ready_now = committed_chunks >= 2 || !is_full_chunk;
            if first_ready_now && first_ready_ms.is_none() {
                first_ready_ms = Some(t_start.elapsed().as_secs_f64() * 1000.0);
            }

            if is_full_chunk && committed_chunks - last_checkpoint_chunk >= checkpoint_chunks {
                pcm_writer.flush()?;
                peaks_part_writer.flush()?;
                analysis_writer.flush()?;
                coarse_part_writer.flush()?;

                let ckpt_time_us = (committed_chunks as i64) * 4_000_000;
                let preroll_us = (ckpt_time_us - (CHECKPOINT_PREROLL_US + 200_000)).max(0);
                let mut hdr = CheckpointHeader {
                    fingerprint: fp.clone(),
                    last_committed_chunk_idx: committed_chunks,
                    source_preroll_seek_us: preroll_us,
                    fft_overlap_tail_mono_f32: analyzer.overlap_tail(),
                    tail_verify_frames_i16: last_tail_i16,
                    header_crc32: 0,
                };
                hdr.header_crc32 = hdr.compute_crc32();
                write_checkpoint(&paths.checkpoint_part, &hdr)?;
                last_checkpoint_chunk = committed_chunks;
            }

            let analyzed_us =
                ((total_frames as u128 * 1_000_000) / (CANONICAL_SAMPLE_RATE as u128)) as i64;
            if let Some(cb) = on_progress.as_deref_mut() {
                cb(IndexingProgress {
                    committed_chunks,
                    analyzed_us,
                    total_duration_us: est_duration_us.max(analyzed_us),
                    first_playable_ready: first_ready_now,
                    resumed_from_checkpoint: resumed,
                });
            }

            if is_full_chunk && committed_chunks == last_checkpoint_chunk {
                let rem_us = (est_duration_us - analyzed_us).max(0);
                let rem_bytes = estimate_required_cache_bytes(rem_us);
                check_disk_space(
                    disk_provider,
                    cache_dir,
                    rem_bytes,
                    config.min_free_disk_floor_bytes,
                )?;
            }

            if let Some(flag) = cancel {
                if flag.load(Ordering::Relaxed) {
                    if is_full_chunk && committed_chunks > last_checkpoint_chunk {
                        pcm_writer.flush()?;
                        peaks_part_writer.flush()?;
                        analysis_writer.flush()?;
                        coarse_part_writer.flush()?;
                        let ckpt_time_us = (committed_chunks as i64) * 4_000_000;
                        let preroll_us =
                            (ckpt_time_us - (CHECKPOINT_PREROLL_US + 200_000)).max(0);
                        let mut hdr = CheckpointHeader {
                            fingerprint: fp.clone(),
                            last_committed_chunk_idx: committed_chunks,
                            source_preroll_seek_us: preroll_us,
                            fft_overlap_tail_mono_f32: analyzer.overlap_tail(),
                            tail_verify_frames_i16: last_tail_i16,
                            header_crc32: 0,
                        };
                        hdr.header_crc32 = hdr.compute_crc32();
                        write_checkpoint(&paths.checkpoint_part, &hdr)?;
                    }
                    return Err(AudioError::Cancelled);
                }
            }

            Ok(())
        };

        let fast_48k_bypass = resampler.is_bypass();
        while !eof_reached {
            if let Some(flag) = cancel {
                if flag.load(Ordering::Relaxed) {
                    return Err(AudioError::Cancelled);
                }
            }

            let packet = match format.next_packet() {
                Ok(p) => p,
                Err(SymphoniaError::IoError(e)) if e.kind() == io::ErrorKind::UnexpectedEof => {
                    break;
                }
                Err(SymphoniaError::ResetRequired) => {
                    decoder.reset();
                    continue;
                }
                Err(e) => return Err(AudioError::Decode(e.to_string())),
            };

            if packet.track_id() != track_id {
                continue;
            }

            let decoded = match decoder.decode(&packet) {
                Ok(d) => d,
                Err(SymphoniaError::DecodeError(_)) => continue,
                Err(e) => return Err(AudioError::Decode(e.to_string())),
            };

            if fast_48k_bypass
                && decoded.spec().channels == (Channels::FRONT_LEFT | Channels::FRONT_RIGHT)
            {
                if let AudioBufferRef::S16(buf) = &decoded {
                    let l = buf.chan(0);
                    let r = buf.chan(1);
                    let n = l.len();
                    pending_i16.reserve(n * 2);
                    for i in 0..n {
                        pending_i16.push(l[i]);
                        pending_i16.push(r[i]);
                    }
                } else {
                    stereo_f32_scratch.clear();
                    decode_buffer_to_stereo_f32(decoded, &mut sample_buf, &mut stereo_f32_scratch);
                    pending_i16.reserve(stereo_f32_scratch.len() * 2);
                    for &[l, r] in &stereo_f32_scratch {
                        pending_i16.push(stereo_f32_to_i16(l));
                        pending_i16.push(stereo_f32_to_i16(r));
                    }
                }
            } else {
                stereo_f32_scratch.clear();
                decode_buffer_to_stereo_f32(decoded, &mut sample_buf, &mut stereo_f32_scratch);
                resampled_f32_scratch.clear();
                resampler
                    .push_stereo(&stereo_f32_scratch, &mut resampled_f32_scratch)
                    .map_err(AudioError::Decode)?;
                pending_i16.reserve(resampled_f32_scratch.len() * 2);
                for &[l, r] in &resampled_f32_scratch {
                    pending_i16.push(stereo_f32_to_i16(l));
                    pending_i16.push(stereo_f32_to_i16(r));
                }
            }

            let chunk_samples = CHUNK_FRAMES * 2;
            let mut offset = 0usize;
            while pending_i16.len() - offset >= chunk_samples {
                commit_chunk(&pending_i16[offset..offset + chunk_samples], true)?;
                offset += chunk_samples;
            }
            if offset > 0 {
                pending_i16.drain(0..offset);
            }
        }

        resampled_f32_scratch.clear();
        resampler
            .finish(&mut resampled_f32_scratch)
            .map_err(AudioError::Decode)?;
        for &[l, r] in &resampled_f32_scratch {
            pending_i16.push(stereo_f32_to_i16(l));
            pending_i16.push(stereo_f32_to_i16(r));
        }

        let chunk_samples = CHUNK_FRAMES * 2;
        let mut offset = 0usize;
        while pending_i16.len() - offset >= chunk_samples {
            commit_chunk(&pending_i16[offset..offset + chunk_samples], true)?;
            offset += chunk_samples;
        }
        if offset < pending_i16.len() {
            commit_chunk(&pending_i16[offset..], false)?;
        }

        // Finalize .pcm16.part header
        pcm_writer.flush()?;
        let mut pcm_file = pcm_writer.into_inner().map_err(|e| e.into_error())?;
        pcm_file.seek(SeekFrom::Start(0))?;
        let final_pcm_hdr = PcmHeader {
            fingerprint: fp.clone(),
            sample_rate: CANONICAL_SAMPLE_RATE,
            channels: 2,
            total_frames,
        };
        pcm_file.write_all(&final_pcm_hdr.to_bytes())?;
        pcm_file.flush()?;
        drop(pcm_file);

        // R-3 FIX: Write final 4x mipmap peak pyramid to a separate temp file
        // (`.peaks.final.tmp`) so `.peaks.part` + `.checkpoint.part` remain intact
        // until atomic rename succeeds.
        drop(peaks_part_writer);
        let pyramid = build_peak_pyramid(base_peaks);
        write_peaks_file(&paths.peaks_final_tmp, fp, total_frames, &pyramid)?;

        // Compute deterministic beat timestamps and finalize .analysis.part
        drop(coarse_part_writer);
        let flux_only: Vec<f32> = coarse.iter().map(|c| c.onset_flux).collect();
        let flux_baseline = compute_flux_baseline(&flux_only);
        let beats = pick_beats_from_baseline(&flux_only, &flux_baseline, DEFAULT_BEAT_SENSITIVITY);
        drop(flux_only);

        let total_hops = coarse.len() as u64;
        let spectrum_offset = ANALYSIS_HEADER_SIZE as u64;
        let coarse_offset = spectrum_offset + total_hops * (SPECTRUM_BINS as u64);
        let beats_offset = coarse_offset + total_hops * (CoarseFrame::SERIALIZED_SIZE as u64);

        let mut coarse_buf = [0u8; CoarseFrame::SERIALIZED_SIZE];
        for c in &coarse {
            coarse_buf[0..4].copy_from_slice(&c.bass.to_le_bytes());
            coarse_buf[4..8].copy_from_slice(&c.mid.to_le_bytes());
            coarse_buf[8..12].copy_from_slice(&c.treble.to_le_bytes());
            coarse_buf[12..16].copy_from_slice(&c.onset_flux.to_le_bytes());
            analysis_writer.write_all(&coarse_buf)?;
        }
        for &b in &beats {
            analysis_writer.write_all(&b.to_le_bytes())?;
        }
        analysis_writer.flush()?;

        let mut analysis_file = analysis_writer.into_inner().map_err(|e| e.into_error())?;
        analysis_file.seek(SeekFrom::Start(0))?;
        let final_analysis_hdr = AnalysisHeader {
            fingerprint: fp.clone(),
            total_frames,
            total_hops,
            spectrum_offset,
            coarse_offset,
            beats_offset,
            beats_count: beats.len() as u64,
        };
        analysis_file.write_all(&final_analysis_hdr.to_bytes())?;
        analysis_file.flush()?;
        drop(analysis_file);

        // Atomically rename final files, THEN clean up intermediate .part files.
        atomic_replace(&paths.pcm_part, &paths.pcm_final)?;
        atomic_replace(&paths.peaks_final_tmp, &paths.peaks_final)?;
        atomic_replace(&paths.analysis_part, &paths.analysis_final)?;
        let _ = fs::remove_file(&paths.peaks_part);
        let _ = fs::remove_file(&paths.coarse_part);
        let _ = fs::remove_file(&paths.checkpoint_part);

        let ready_ms = first_ready_ms.unwrap_or_else(|| t_start.elapsed().as_secs_f64() * 1000.0);
        Ok(ready_ms)
    }

    pub fn duration_us(&self) -> i64 {
        self.duration_us
    }

    pub fn total_frames(&self) -> u64 {
        self.total_frames
    }

    pub fn sample_rate(&self) -> u32 {
        CANONICAL_SAMPLE_RATE
    }

    pub fn fingerprint(&self) -> &SourceFingerprint {
        &self.fingerprint
    }

    pub fn was_warm_cache(&self) -> bool {
        self.was_warm_cache
    }

    pub fn resumed_from_checkpoint(&self) -> bool {
        self.resumed_from_checkpoint
    }

    pub fn fell_back_to_clean_reindex(&self) -> bool {
        self.fell_back_to_clean_reindex
    }

    pub fn first_waveform_ready_ms(&self) -> f64 {
        self.first_waveform_ready_ms
    }

    pub fn beat_timestamps_us(&self) -> &[i64] {
        &self.beats
    }

    pub fn waveform_peaks(&self, level: usize) -> &[(i16, i16)] {
        self.peak_pyramid
            .get(level)
            .map(|v| v.as_slice())
            .unwrap_or(&[])
    }

    pub fn pcm_lru_bytes_used(&self) -> usize {
        self.pcm_lru.used_bytes()
    }

    pub fn spectrum_lru_bytes_used(&self) -> usize {
        self.spectrum_lru.used_bytes()
    }

    pub fn total_lru_bytes_used(&self) -> usize {
        self.pcm_lru.used_bytes() + self.spectrum_lru.used_bytes()
    }

    pub fn clear_lru_caches(&mut self) {
        self.pcm_lru.clear();
        self.spectrum_lru.clear();
    }

    pub fn cache_disk_bytes(&self) -> u64 {
        let sz = |p: &Path| fs::metadata(p).map_or(0, |m| m.len());
        sz(&self.pcm_path) + sz(&self.analysis_path) + sz(&self.peaks_path)
    }

    pub fn read_stereo_f32(
        &mut self,
        start_frame: u64,
        out_interleaved: &mut [f32],
    ) -> Result<usize, AudioError> {
        let req_frames = out_interleaved.len() / 2;
        if req_frames == 0 || start_frame >= self.total_frames {
            return Ok(0);
        }
        let available_frames = (self.total_frames - start_frame).min(req_frames as u64) as usize;
        let mut written = 0usize;

        while written < available_frames {
            let cur_frame = start_frame + written as u64;
            let chunk_idx = cur_frame / (CHUNK_FRAMES as u64);
            let frame_in_chunk = (cur_frame % (CHUNK_FRAMES as u64)) as usize;

            let chunk = self.get_or_load_pcm_chunk(chunk_idx)?;
            let chunk_frames_avail = chunk.len() / 2;
            if frame_in_chunk >= chunk_frames_avail {
                break;
            }
            let take = (available_frames - written).min(chunk_frames_avail - frame_in_chunk);
            let src_start = frame_in_chunk * 2;
            let dst_start = written * 2;
            for i in 0..(take * 2) {
                out_interleaved[dst_start + i] = i16_to_f32(chunk[src_start + i]);
            }
            written += take;
        }
        Ok(written)
    }

    pub fn seek_and_read(
        &mut self,
        time_us: i64,
        out_interleaved: &mut [f32],
    ) -> Result<usize, AudioError> {
        let start_frame =
            ((time_us.max(0) as u128 * CANONICAL_SAMPLE_RATE as u128) / 1_000_000) as u64;
        self.read_stereo_f32(start_frame, out_interleaved)
    }

    fn get_or_load_pcm_chunk(&mut self, chunk_idx: u64) -> Result<&[i16], AudioError> {
        if self.pcm_lru.get(chunk_idx).is_some() {
            return Ok(self.pcm_lru.get(chunk_idx).unwrap().as_slice());
        }

        let start_frame = chunk_idx * (CHUNK_FRAMES as u64);
        let frames_in_chunk = (self.total_frames.saturating_sub(start_frame))
            .min(CHUNK_FRAMES as u64) as usize;
        let byte_offset = (PCM_HEADER_SIZE as u64) + start_frame * 4;
        let byte_len = frames_in_chunk * 4;

        let mut samples = Vec::with_capacity(frames_in_chunk * 2);
        self.pcm_file.seek(SeekFrom::Start(byte_offset))?;
        let mut io_buf = [0u8; 64 * 1024];
        let mut remaining_bytes = byte_len;
        while remaining_bytes > 0 {
            let take = remaining_bytes.min(io_buf.len());
            self.pcm_file.read_exact(&mut io_buf[..take])?;
            for pair in io_buf[..take].chunks_exact(2) {
                samples.push(i16::from_le_bytes([pair[0], pair[1]]));
            }
            remaining_bytes -= take;
        }

        let slot = self
            .pcm_lru
            .insert(chunk_idx, samples, byte_len)
            .ok_or_else(|| {
                AudioError::InvalidCache("PCM LRU capacity smaller than single chunk".into())
            })?;
        Ok(slot.as_slice())
    }

    pub fn evaluate_bands_at(&mut self, time_us: i64) -> AudioBands {
        if self.coarse.is_empty() {
            return AudioBands {
                bass: 0.0,
                mid: 0.0,
                treble: 0.0,
                beat_active: false,
            };
        }
        let pos = (time_us.max(0) as f64) * 120.0 / 1_000_000.0;
        let idx0 = (pos.floor() as usize).min(self.coarse.len() - 1);
        let idx1 = (idx0 + 1).min(self.coarse.len() - 1);
        let frac = (pos - idx0 as f64).clamp(0.0, 1.0) as f32;

        let a = self.coarse.get(idx0);
        let b = self.coarse.get(idx1);
        AudioBands {
            bass: a.bass + (b.bass - a.bass) * frac,
            mid: a.mid + (b.mid - a.mid) * frac,
            treble: a.treble + (b.treble - a.treble) * frac,
            beat_active: is_beat_active_at(&self.beats, time_us),
        }
    }

    pub fn evaluate_envelope_at(&mut self, time_us: i64, params: EnvelopeParams) -> f32 {
        let key = params.cache_key();
        if !self.envelope_cache.contains_key(&key) {
            let mut curve = if self.envelope_lru_order.len() >= MAX_CACHED_ENVELOPES {
                let oldest = self.envelope_lru_order.remove(0);
                self.envelope_cache.remove(&oldest).unwrap_or_default()
            } else {
                self.envelope_pool.pop().unwrap_or_default()
            };
            compute_envelope_curve_into(&self.coarse, params, &mut curve);
            self.envelope_cache.insert(key, curve);
            self.envelope_lru_order.push(key);
        }
        let curve = &self.envelope_cache[&key];
        sample_curve_at(curve, time_us)
    }

    pub fn recalculate_beats(&mut self, sensitivity: f32) -> &[i64] {
        let baseline = self
            .flux_baseline
            .get_or_insert_with(|| compute_flux_baseline(&self.coarse.onset_flux));
        self.beats = pick_beats_from_baseline(&self.coarse.onset_flux, baseline, sensitivity);
        &self.beats
    }

    pub fn spectrum_bins_at(&mut self, time_us: i64) -> Result<[f32; SPECTRUM_BINS], AudioError> {
        let total_hops = self.analysis_header.total_hops as usize;
        if total_hops == 0 {
            return Ok([0.0f32; SPECTRUM_BINS]);
        }
        let hop_idx = (((time_us.max(0) as f64) * 120.0 / 1_000_000.0).floor() as usize)
            .min(total_hops - 1);
        let page_idx = (hop_idx / SPECTRUM_PAGE_HOPS) as u64;
        let hop_in_page = hop_idx % SPECTRUM_PAGE_HOPS;

        let page = self.get_or_load_spectrum_page(page_idx)?;
        let off = hop_in_page * SPECTRUM_BINS;
        let mut out = [0.0f32; SPECTRUM_BINS];
        if off + SPECTRUM_BINS <= page.len() {
            dequantize_spectrum_u8(&page[off..off + SPECTRUM_BINS], &mut out);
        }
        Ok(out)
    }

    /// Deterministic causal attack/release temporal envelope over the preceding `lookback_hops`
    /// 120 Hz FFT frames (default 16 hops ≈ 133 ms). Produces smooth, musical visualizer motion
    /// instead of raw single-hop FFT jitter while remaining 100% order-independent (Preview == Export).
    pub fn spectrum_bins_smoothed_at(
        &mut self,
        time_us: i64,
        lookback_hops: usize,
    ) -> Result<[f32; SPECTRUM_BINS], AudioError> {
        let total_hops = self.analysis_header.total_hops as usize;
        if total_hops == 0 {
            return Ok([0.0f32; SPECTRUM_BINS]);
        }
        let target_hop = (((time_us.max(0) as f64) * 120.0 / 1_000_000.0).floor() as usize)
            .min(total_hops - 1);
        let start_hop = target_hop.saturating_sub(lookback_hops.min(36));

        let mut env = [0.0f32; SPECTRUM_BINS];
        let mut raw = [0.0f32; SPECTRUM_BINS];
        const ATTACK: f32 = 0.52;
        const RELEASE: f32 = 0.16;

        for hop in start_hop..=target_hop {
            let page_idx = (hop / SPECTRUM_PAGE_HOPS) as u64;
            let hop_in_page = hop % SPECTRUM_PAGE_HOPS;
            let page = self.get_or_load_spectrum_page(page_idx)?;
            let off = hop_in_page * SPECTRUM_BINS;
            if off + SPECTRUM_BINS <= page.len() {
                dequantize_spectrum_u8(&page[off..off + SPECTRUM_BINS], &mut raw);
                if hop == start_hop {
                    env = raw;
                } else {
                    for i in 0..SPECTRUM_BINS {
                        let coeff = if raw[i] >= env[i] { ATTACK } else { RELEASE };
                        env[i] += coeff * (raw[i] - env[i]);
                    }
                }
            }
        }
        Ok(env)
    }

    fn get_or_load_spectrum_page(&mut self, page_idx: u64) -> Result<&[u8], AudioError> {
        if self.spectrum_lru.get(page_idx).is_some() {
            return Ok(self.spectrum_lru.get(page_idx).unwrap().as_slice());
        }

        let start_hop = page_idx * (SPECTRUM_PAGE_HOPS as u64);
        let hops_in_page = (self.analysis_header.total_hops.saturating_sub(start_hop))
            .min(SPECTRUM_PAGE_HOPS as u64) as usize;
        let byte_len = hops_in_page * SPECTRUM_BINS;
        let byte_offset =
            self.analysis_header.spectrum_offset + start_hop * (SPECTRUM_BINS as u64);

        let mut page_bytes = vec![0u8; byte_len];
        self.analysis_file.seek(SeekFrom::Start(byte_offset))?;
        self.analysis_file.read_exact(&mut page_bytes)?;

        let slot = self
            .spectrum_lru
            .insert(page_idx, page_bytes, byte_len.min(SPECTRUM_PAGE_BYTES))
            .ok_or_else(|| {
                AudioError::InvalidCache("Spectrum LRU capacity smaller than single page".into())
            })?;
        Ok(slot.as_slice())
    }
}

enum ResumeOutcome {
    FallbackToCleanReindex,
    Fatal(AudioError),
}

const _: fn() = || {
    fn assert_send<T: Send>() {}
    assert_send::<LongFormAudioEngine>();
};

fn decode_buffer_to_stereo_f32(
    decoded: AudioBufferRef<'_>,
    sample_buf: &mut Option<SampleBuffer<f32>>,
    out_stereo: &mut Vec<[f32; 2]>,
) {
    let spec = *decoded.spec();
    let capacity = decoded.capacity() as u64;
    let buf = match sample_buf {
        Some(b) if b.capacity() >= decoded.frames() * spec.channels.count() => b,
        slot => {
            *slot = Some(SampleBuffer::<f32>::new(capacity, spec));
            slot.as_mut().unwrap()
        }
    };
    buf.copy_interleaved_ref(decoded);
    downmix_symphonia_channels(spec.channels, buf.samples(), out_stereo);
}
