pub mod encoder_probe;
pub mod ffmpeg_locate;
pub mod image_gif;
pub mod job_object;
pub mod validator;
pub mod video_pipe;

use std::path::PathBuf;
use thiserror::Error;
use wavestudio_core::EngineError;

/// Structured media errors aligned with Spec Section 7.2 (`WsStatus`).
#[derive(Debug, Error)]
pub enum MediaError {
    #[error("FFmpeg not found (searched: {searched:?}). {hint}")]
    FfmpegNotFound { searched: Vec<String>, hint: String },

    #[error("Invalid FFmpeg installation at {path}: {reason}")]
    FfmpegInvalid { path: PathBuf, reason: String },

    #[error("Encoder '{encoder}' unavailable: {reason}")]
    EncoderUnavailable { encoder: String, reason: String },

    #[error("Encoder '{encoder}' failed: {reason}")]
    EncoderFailed { encoder: String, reason: String },

    #[error("Media file not found: {0}")]
    MediaNotFound(PathBuf),

    #[error("Media decode error: {0}")]
    MediaDecode(String),

    #[error("Win32 Job Object error: {0}")]
    JobObject(String),

    #[error("Command '{command}' timed out after {timeout_ms} ms")]
    Timeout { command: String, timeout_ms: u64 },

    #[error("Operation cancelled")]
    Cancelled,

    #[error("I/O error: {0}")]
    Io(#[from] std::io::Error),
}

impl MediaError {
    pub fn ws_status_code(&self) -> i32 {
        match self {
            MediaError::MediaNotFound(_) => 6,
            MediaError::MediaDecode(_) => 7,
            MediaError::FfmpegNotFound { .. } => 10,
            MediaError::FfmpegInvalid { .. } => 11,
            MediaError::EncoderUnavailable { .. } => 12,
            MediaError::EncoderFailed { .. } => 13,
            MediaError::Cancelled => 15,
            MediaError::JobObject(_) | MediaError::Timeout { .. } | MediaError::Io(_) => 7,
        }
    }
}

impl From<MediaError> for EngineError {
    fn from(err: MediaError) -> Self {
        match err {
            MediaError::FfmpegNotFound { .. } => EngineError::FfmpegNotFound(err.to_string()),
            MediaError::FfmpegInvalid { .. } => EngineError::FfmpegInvalid(err.to_string()),
            MediaError::EncoderUnavailable { .. } => {
                EngineError::EncoderUnavailable(err.to_string())
            }
            MediaError::EncoderFailed { .. } => EngineError::EncoderFailed(err.to_string()),
            MediaError::MediaNotFound(p) => EngineError::MediaNotFound(p.display().to_string()),
            MediaError::Cancelled => EngineError::Cancelled,
            other => EngineError::MediaDecode(other.to_string()),
        }
    }
}
