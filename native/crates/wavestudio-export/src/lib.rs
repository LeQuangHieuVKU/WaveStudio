pub mod audio_mixdown;
pub mod command_builder;
pub mod config;
pub mod progress;
pub mod runner;

use thiserror::Error;
use wavestudio_audio::AudioError;
use wavestudio_core::EngineError;
use wavestudio_media::MediaError;
use wavestudio_render::RenderError;

pub use audio_mixdown::{range_to_canonical_audio_frames, stream_chunked_audio_mixdown};
pub use command_builder::{build_audio_mixdown_args, build_video_encode_args};
pub use config::{AudioBitrateKbps, EncoderChoice, ExportConfig, ExportQuality, ExportRange};
pub use progress::{
    compute_eta_ms, parse_ffmpeg_progress_line, ExportProgressSnapshot, ExportState,
    FfmpegProgressState,
};
pub use runner::{
    verify_preview_export_frame_parity_blake3, ExportAudioFrameEvaluator, ExportErrorInfo,
    ExportJobHandle, ExportProcessFactory, ExportProcessSession, FfmpegProcessFactory,
    ProcessExit, SyntheticAudioFrameEvaluator,
};

#[derive(Debug, Error)]
pub enum ExportError {
    #[error("invalid export configuration: {0}")]
    InvalidConfig(String),

    #[error("audio error during export: {0}")]
    Audio(#[from] AudioError),

    #[error("media/process error during export: {0}")]
    Media(#[from] MediaError),

    #[error("render error during export: {0}")]
    Render(#[from] RenderError),

    #[error("I/O error during export: {0}")]
    Io(#[from] std::io::Error),

    #[error("export cancelled")]
    Cancelled,
}

impl ExportError {
    pub fn ws_status_code(&self) -> i32 {
        match self {
            ExportError::InvalidConfig(_) => 1,
            ExportError::Audio(_) => 7,
            ExportError::Media(m) => m.ws_status_code(),
            ExportError::Render(_) => 9,
            ExportError::Io(_) => 13,
            ExportError::Cancelled => 15,
        }
    }
}

impl From<ExportError> for EngineError {
    fn from(err: ExportError) -> Self {
        match err {
            ExportError::InvalidConfig(m) => EngineError::InvalidArgument(m),
            ExportError::Audio(a) => EngineError::from(a),
            ExportError::Media(m) => EngineError::from(m),
            ExportError::Render(r) => EngineError::from(r),
            ExportError::Io(e) => EngineError::EncoderFailed(e.to_string()),
            ExportError::Cancelled => EngineError::Cancelled,
        }
    }
}
