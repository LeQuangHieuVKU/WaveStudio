use std::collections::HashMap;
use std::ffi::c_char;
use std::sync::{Arc, Mutex, RwLock};
use std::time::Instant;

use wavestudio_audio::{CpalMasterClock, LongFormAudioEngine};
use wavestudio_core::{EngineError, EngineProjectState, TimeUs};
use wavestudio_export::ExportJobHandle;
use wavestudio_media::encoder_probe::EncoderProbeResult;
use wavestudio_media::ffmpeg_locate::FfmpegPaths;
use wavestudio_render::{AdapterMode, UnifiedCompositor};

use crate::media_cache::EngineMediaCache;

pub const WS_ABI_VERSION: u32 = 1;

pub const BACKEND_PLACEHOLDER: u32 = 0;
pub const BACKEND_DX12_HARDWARE: u32 = 1;
pub const BACKEND_DX12_WARP: u32 = 2;

pub const FRAME_FLAG_PLACEHOLDER: u32 = 1;
pub const FRAME_FLAG_BGRA: u32 = 2;
pub const FRAME_FLAG_MISSING_MEDIA: u32 = 4;

pub const DEFAULT_PCM_LRU_BYTES: u64 = 128 * 1024 * 1024;
pub const DEFAULT_SPECTRUM_LRU_BYTES: u64 = 64 * 1024 * 1024;
pub const DEFAULT_DISK_CACHE_CAP_BYTES: u64 = 8 * 1024 * 1024 * 1024;
pub const DEFAULT_CHECKPOINT_INTERVAL_SEC: u32 = 30;

#[repr(i32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum WsStatus {
    Ok = 0,
    InvalidArgument = 1,
    NullPointer = 2,
    AbiMismatch = 3,
    InvalidHandle = 4,
    ProjectParse = 5,
    MediaNotFound = 6,
    MediaDecode = 7,
    AudioDevice = 8,
    GpuAdapter = 9,
    FfmpegNotFound = 10,
    FfmpegInvalid = 11,
    EncoderUnavailable = 12,
    EncoderFailed = 13,
    BufferTooSmall = 14,
    Cancelled = 15,
    InternalPanic = 99,
}

impl From<&EngineError> for WsStatus {
    fn from(err: &EngineError) -> Self {
        match err {
            EngineError::InvalidArgument(_) => WsStatus::InvalidArgument,
            EngineError::AbiMismatch { .. } => WsStatus::AbiMismatch,
            EngineError::ProjectParse(_) | EngineError::UnsupportedSchemaVersion { .. } => {
                WsStatus::ProjectParse
            }
            EngineError::MediaNotFound(_) => WsStatus::MediaNotFound,
            EngineError::MediaDecode(_) => WsStatus::MediaDecode,
            EngineError::AudioDevice(_) => WsStatus::AudioDevice,
            EngineError::GpuAdapter(_) => WsStatus::GpuAdapter,
            EngineError::FfmpegNotFound(_) => WsStatus::FfmpegNotFound,
            EngineError::FfmpegInvalid(_) => WsStatus::FfmpegInvalid,
            EngineError::EncoderUnavailable(_) => WsStatus::EncoderUnavailable,
            EngineError::EncoderFailed(_) => WsStatus::EncoderFailed,
            EngineError::BufferTooSmall { .. } => WsStatus::BufferTooSmall,
            EngineError::Cancelled => WsStatus::Cancelled,
        }
    }
}

#[repr(C)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct WsEngineConfig {
    pub struct_size: u32,
    pub abi_version: u32,
    pub pcm_lru_bytes: u64,
    pub spectrum_lru_bytes: u64,
    pub disk_cache_cap_bytes: u64,
    pub checkpoint_interval_sec: u32,
    pub preferred_adapter_mode: u32,
    pub _reserved: u32,
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct WsFrameMetadata {
    pub rendered_time_us: i64,
    pub backend_used: u32,
    pub render_ms: f32,
    pub readback_ms: f32,
    pub flags: u32,
}

/// Exact 48-byte C ABI v1 live playback & telemetry struct (`#96`/`#97`).
#[repr(C)]
#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct WsPlaybackState {
    pub time_us: i64,
    pub is_playing: u32,
    pub bass_level: f32,
    pub mid_level: f32,
    pub treble_level: f32,
    pub beat_active: u32,
    pub active_bass_pulse_scale: f32,
    pub active_beat_flash_alpha: f32,
    pub _reserved: u32,
    pub audio_underrun_count: u64,
}

/// Exact 64-byte C ABI v1 async export progress struct (`#112`/`#113`).
#[repr(C)]
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct WsExportProgress {
    pub state: u32,
    pub encoder_used: u32,
    pub render_backend: u32,
    pub error_code: i32,
    pub frames_rendered: u64,
    pub total_frames: u64,
    pub encoded_time_us: i64,
    pub total_duration_us: i64,
    pub eta_ms: i64,
    pub _reserved: u64,
}

pub type WsLogCallback = extern "C" fn(level: i32, target: *const c_char, message: *const c_char);

pub(crate) struct AppliedProjectSnapshot {
    pub revision: u64,
    pub state: EngineProjectState,
    pub project_dir: String,
}

/// Wrapper allowing `CpalMasterClock` to be stored inside `Mutex<PlaybackController>`.
/// On Windows WASAPI, `cpal::Stream` is only marked `!Send` because of cross-platform
/// macOS/iOS AudioUnit constraints; guarded by `Mutex`, moving across threads on Windows is safe.
pub(crate) struct SendCpalClock(pub CpalMasterClock);

// SAFETY: Exclusively accessed under `WsEngineHandle::playback` Mutex on Windows WASAPI.
unsafe impl Send for SendCpalClock {}

#[derive(Default)]
pub(crate) struct PlaybackController {
    pub is_playing: bool,
    pub position_us: TimeUs,
    pub started_at: Option<Instant>,
    pub anchor_position_us: TimeUs,
    pub cpal_clock: Option<SendCpalClock>,
    pub cpal_start_offset_us: TimeUs,
}

impl PlaybackController {
    pub fn current_time_us(&self) -> (TimeUs, u64) {
        if !self.is_playing {
            return (self.position_us, 0);
        }
        if let Some(ref clock) = self.cpal_clock {
            let tel = clock.0.telemetry();
            return (
                self.cpal_start_offset_us.saturating_add(tel.clock_us),
                tel.underruns,
            );
        }
        let elapsed_us = self
            .started_at
            .map(|t| t.elapsed().as_micros().min(i64::MAX as u128) as i64)
            .unwrap_or(0);
        (self.anchor_position_us.saturating_add(elapsed_us), 0)
    }

    pub fn pause(&mut self) {
        let (now_us, _) = self.current_time_us();
        self.cpal_clock = None;
        self.is_playing = false;
        self.position_us = now_us;
        self.anchor_position_us = now_us;
        self.started_at = None;
    }

    pub fn stop(&mut self) {
        self.cpal_clock = None;
        self.is_playing = false;
        self.position_us = 0;
        self.anchor_position_us = 0;
        self.started_at = None;
        self.cpal_start_offset_us = 0;
    }

    pub fn seek(&mut self, time_us: TimeUs) {
        let clamped = time_us.max(0);
        self.position_us = clamped;
        self.anchor_position_us = clamped;
        self.cpal_start_offset_us = clamped;
        if self.is_playing {
            self.cpal_clock = None;
            self.started_at = Some(Instant::now());
        }
    }
}

pub(crate) struct AdapterPreference {
    pub mode: AdapterMode,
    pub preferred_name: Option<String>,
}

pub struct WsEngineHandle {
    pub(crate) pcm_lru_bytes: u64,
    pub(crate) spectrum_lru_bytes: u64,
    pub(crate) disk_cache_cap_bytes: u64,
    pub(crate) checkpoint_interval_sec: u32,
    pub(crate) adapter_pref: RwLock<AdapterPreference>,
    pub(crate) snapshot: RwLock<Option<AppliedProjectSnapshot>>,
    pub(crate) ffmpeg_paths: RwLock<Option<FfmpegPaths>>,
    pub(crate) last_encoder_probe: RwLock<Option<Vec<EncoderProbeResult>>>,
    pub(crate) audio_engines: Mutex<HashMap<String, Arc<Mutex<LongFormAudioEngine>>>>,
    pub(crate) media_cache: Mutex<EngineMediaCache>,
    pub(crate) playback: Mutex<PlaybackController>,
    pub(crate) compositor: Mutex<Option<UnifiedCompositor>>,
}

pub struct WsExportJobHandle {
    pub(crate) inner: ExportJobHandle,
}

impl std::panic::UnwindSafe for WsExportJobHandle {}
impl std::panic::RefUnwindSafe for WsExportJobHandle {}

const _: () = {
    assert!(std::mem::size_of::<WsEngineConfig>() == 48);
    assert!(std::mem::size_of::<WsFrameMetadata>() == 24);
    assert!(std::mem::size_of::<WsPlaybackState>() == 48);
    assert!(std::mem::size_of::<WsExportProgress>() == 64);
};

const _: fn() = || {
    fn assert_send_sync<T: Send + Sync>() {}
    assert_send_sync::<WsEngineHandle>();
    assert_send_sync::<WsExportJobHandle>();
};
