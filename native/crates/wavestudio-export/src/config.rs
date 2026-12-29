use std::path::PathBuf;

use serde::{Deserialize, Serialize};
use wavestudio_core::{EngineProjectState, TimeUs, TrackType};

use crate::ExportError;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum ExportRange {
    #[default]
    EntireProject,
    WorkArea,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "mode", content = "value")]
pub enum ExportQuality {
    Standard,
    High,
    CustomCrf(u8),
    CustomBitrateKbps(u32),
}

impl Default for ExportQuality {
    fn default() -> Self {
        Self::Standard
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum AudioBitrateKbps {
    #[default]
    Kbps192,
    Kbps320,
}

impl AudioBitrateKbps {
    pub fn as_u32(self) -> u32 {
        match self {
            Self::Kbps192 => 192,
            Self::Kbps320 => 320,
        }
    }

    pub fn as_ffmpeg_arg(self) -> &'static str {
        match self {
            Self::Kbps192 => "192k",
            Self::Kbps320 => "320k",
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum EncoderChoice {
    #[default]
    Auto,
    H264Nvenc,
    H264Qsv,
    H264Amf,
    Libx264,
    Libopenh264,
    H264MfHw,
    H264MfSw,
    HevcNvenc,
    HevcQsv,
    HevcAmf,
    Libx265,
}

impl EncoderChoice {
    pub fn is_hardware(self) -> bool {
        matches!(
            self,
            Self::H264Nvenc
                | Self::H264Qsv
                | Self::H264Amf
                | Self::H264MfHw
                | Self::HevcNvenc
                | Self::HevcQsv
                | Self::HevcAmf
        )
    }

    pub fn is_hevc(self) -> bool {
        matches!(
            self,
            Self::HevcNvenc | Self::HevcQsv | Self::HevcAmf | Self::Libx265
        )
    }

    pub fn codec_name(self) -> &'static str {
        match self {
            Self::Auto | Self::Libx264 => "libx264",
            Self::H264Nvenc => "h264_nvenc",
            Self::H264Qsv => "h264_qsv",
            Self::H264Amf => "h264_amf",
            Self::Libopenh264 => "libopenh264",
            Self::H264MfHw | Self::H264MfSw => "h264_mf",
            Self::HevcNvenc => "hevc_nvenc",
            Self::HevcQsv => "hevc_qsv",
            Self::HevcAmf => "hevc_amf",
            Self::Libx265 => "libx265",
        }
    }

    /// Stable C ABI v1 numeric enum for `WsExportProgress.encoder_used`.
    pub fn abi_code(self) -> u32 {
        match self {
            Self::Auto => 0,
            Self::H264Nvenc => 1,
            Self::H264Qsv => 2,
            Self::H264Amf => 3,
            Self::Libx264 => 4,
            Self::H264MfHw => 5,
            Self::H264MfSw => 6,
            Self::Libopenh264 => 7,
            Self::HevcNvenc => 8,
            Self::HevcQsv => 9,
            Self::HevcAmf => 10,
            Self::Libx265 => 11,
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ExportConfig {
    pub job_id: String,
    #[serde(default)]
    pub range: ExportRange,
    #[serde(default)]
    pub range_start_us: TimeUs,
    #[serde(default)]
    pub range_end_us: TimeUs,
    pub width: u32,
    pub height: u32,
    pub fps: u32,
    #[serde(default)]
    pub quality: ExportQuality,
    #[serde(default)]
    pub audio_bitrate: AudioBitrateKbps,
    #[serde(default)]
    pub encoder: EncoderChoice,
    pub output_mp4_path: PathBuf,
    pub cache_dir: PathBuf,
    #[serde(default)]
    pub reuse_temp_m4a_path: Option<PathBuf>,
}

impl ExportConfig {
    /// Computes effective export `[start_us, end_us)` according to Spec Section 8.3 Rule 7:
    /// - `EntireProject`: `[0, max(clip.end_us()))` across enabled clips on visible/unmuted tracks
    ///   (falling back to `work_area.end_us` if empty).
    /// - `WorkArea`: `[work_area.start_us, work_area.end_us)`.
    /// Explicit positive `range_end_us > range_start_us` overrides take precedence when supplied.
    pub fn resolve_effective_range(&self, state: &EngineProjectState) -> (TimeUs, TimeUs) {
        if self.range_end_us > self.range_start_us {
            return (self.range_start_us.max(0), self.range_end_us);
        }
        match self.range {
            ExportRange::WorkArea => (state.work_area.start_us.max(0), state.work_area.end_us),
            ExportRange::EntireProject => {
                let mut max_end_us: TimeUs = 0;
                for track in &state.tracks {
                    let active_track = if track.track_type == TrackType::Audio {
                        !track.is_muted
                    } else {
                        track.is_visible
                    };
                    if !active_track {
                        continue;
                    }
                    for clip in &track.clips {
                        if clip.enabled {
                            max_end_us = max_end_us.max(clip.end_us());
                        }
                    }
                }
                if max_end_us <= 0 {
                    max_end_us = state.work_area.end_us;
                }
                (0, max_end_us)
            }
        }
    }

    pub fn temp_m4a_path(&self) -> PathBuf {
        if let Some(ref reused) = self.reuse_temp_m4a_path {
            return reused.clone();
        }
        let safe_id = if self.job_id.is_empty() {
            "job".to_owned()
        } else {
            self.job_id
                .chars()
                .map(|c| {
                    if c.is_ascii_alphanumeric() || c == '-' || c == '_' {
                        c
                    } else {
                        '_'
                    }
                })
                .collect()
        };
        self.cache_dir.join(format!("export_{safe_id}.m4a"))
    }

    pub fn validate(&self, range_start_us: TimeUs, range_end_us: TimeUs) -> Result<(), ExportError> {
        if self.width == 0 || self.height == 0 || self.width % 2 != 0 || self.height % 2 != 0 {
            return Err(ExportError::InvalidConfig(format!(
                "export dimensions must be positive even integers (got {}x{})",
                self.width, self.height
            )));
        }
        if self.fps == 0 {
            return Err(ExportError::InvalidConfig("export fps must be > 0".into()));
        }
        if range_end_us <= range_start_us {
            return Err(ExportError::InvalidConfig(format!(
                "invalid export range: start={range_start_us}us, end={range_end_us}us"
            )));
        }
        if self.output_mp4_path.as_os_str().is_empty() {
            return Err(ExportError::InvalidConfig(
                "output_mp4_path must not be empty".into(),
            ));
        }
        Ok(())
    }
}
