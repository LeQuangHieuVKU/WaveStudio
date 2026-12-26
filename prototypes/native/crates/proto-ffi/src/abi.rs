use std::ffi::c_char;
use std::sync::Mutex;

use proto_render::ProtoRenderer;

pub const WS_ABI_VERSION: u32 = 1;

pub const BACKEND_SENTINEL: u32 = 0;
pub const BACKEND_DX12_HARDWARE: u32 = 1;
pub const BACKEND_DX12_WARP: u32 = 2;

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

#[repr(C)]
#[derive(Debug, Clone, Copy)]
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

pub type WsLogCallback = extern "C" fn(level: i32, target: *const c_char, message: *const c_char);

pub struct WsEngineHandle {
    pub(crate) pcm_lru_bytes: u64,
    pub(crate) spectrum_lru_bytes: u64,
    pub(crate) disk_cache_cap_bytes: u64,
    pub(crate) checkpoint_interval_sec: u32,
    pub(crate) preferred_adapter_mode: u32,
    pub(crate) renderer: Mutex<Option<ProtoRenderer>>,
}
