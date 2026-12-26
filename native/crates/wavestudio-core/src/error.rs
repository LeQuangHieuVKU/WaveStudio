use thiserror::Error;

/// Structured engine error enum mapping 1:1 to `WsStatus` in `wavestudio-ffi`.
#[derive(Debug, Error)]
pub enum EngineError {
    #[error("invalid argument: {0}")]
    InvalidArgument(String),

    #[error("ABI version mismatch: expected {expected}, got {actual}")]
    AbiMismatch { expected: u32, actual: u32 },

    #[error("project parse error: {0}")]
    ProjectParse(String),

    #[error("unsupported project schemaVersion {version} (max supported: {max_supported})")]
    UnsupportedSchemaVersion { version: u32, max_supported: u32 },

    #[error("media not found: {0}")]
    MediaNotFound(String),

    #[error("media decode error: {0}")]
    MediaDecode(String),

    #[error("audio device error: {0}")]
    AudioDevice(String),

    #[error("GPU adapter error: {0}")]
    GpuAdapter(String),

    #[error("FFmpeg not found: {0}")]
    FfmpegNotFound(String),

    #[error("FFmpeg invalid: {0}")]
    FfmpegInvalid(String),

    #[error("encoder unavailable: {0}")]
    EncoderUnavailable(String),

    #[error("encoder failed: {0}")]
    EncoderFailed(String),

    #[error("output buffer too small: need {required} bytes, got {actual}")]
    BufferTooSmall { required: usize, actual: usize },

    #[error("operation cancelled")]
    Cancelled,
}
