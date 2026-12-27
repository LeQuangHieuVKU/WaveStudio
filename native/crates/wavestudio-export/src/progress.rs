use serde::{Deserialize, Serialize};
use wavestudio_core::TimeUs;

use crate::config::EncoderChoice;

/// Export job lifecycle states matching Spec Section 7.3 `WsExportProgress.state`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[repr(u32)]
pub enum ExportState {
    #[default]
    Prep = 0,
    AudioMix = 1,
    Rendering = 2,
    Finalizing = 3,
    Done = 4,
    Cancelled = 5,
    Failed = 6,
}

#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct FfmpegProgressState {
    pub frame: u64,
    pub out_time_us: TimeUs,
    pub speed: Option<f64>,
    pub progress_end: bool,
    seen_out_time_us: bool,
}

/// Parses a single `key=value` line from `ffmpeg -progress pipe:1`.
/// Safely ignores malformed or `N/A` lines.
pub fn parse_ffmpeg_progress_line(line: &str, state: &mut FfmpegProgressState) {
    let trimmed = line.trim();
    let Some((key, raw_val)) = trimmed.split_once('=') else {
        return;
    };
    let val = raw_val.trim();
    if val.is_empty() || val.eq_ignore_ascii_case("N/A") {
        if key == "speed" {
            state.speed = None;
        }
        return;
    }

    match key {
        "frame" => {
            if let Ok(v) = val.parse::<u64>() {
                state.frame = v;
            }
        }
        "out_time_us" => {
            if let Ok(v) = val.parse::<i64>() {
                state.out_time_us = v.max(0);
                state.seen_out_time_us = true;
            }
        }
        "out_time_ms" => {
            // Note: FFmpeg's `out_time_ms` is actually reported in microseconds in modern builds;
            // only use it as fallback when `out_time_us` has not been emitted.
            if !state.seen_out_time_us {
                if let Ok(v) = val.parse::<i64>() {
                    state.out_time_us = v.max(0);
                }
            }
        }
        "speed" => {
            let cleaned = val.trim_end_matches(['x', 'X']).trim();
            if let Ok(s) = cleaned.parse::<f64>() {
                if s.is_finite() && s > 0.0 {
                    state.speed = Some(s);
                } else {
                    state.speed = None;
                }
            }
        }
        "progress" => {
            if val.eq_ignore_ascii_case("end") {
                state.progress_end = true;
            } else if val.eq_ignore_ascii_case("continue") {
                state.progress_end = false;
            }
        }
        _ => {}
    }
}

/// Computes remaining ETA in milliseconds (`-1` if insufficient signal, `0` when complete).
pub fn compute_eta_ms(
    total_duration_us: TimeUs,
    encoded_time_us: TimeUs,
    speed: Option<f64>,
    elapsed_ms: u64,
    frames_rendered: u64,
    total_frames: u64,
) -> i64 {
    if total_duration_us <= 0 {
        return -1;
    }
    if encoded_time_us >= total_duration_us && frames_rendered >= total_frames {
        return 0;
    }

    if let Some(spd) = speed {
        if spd.is_finite() && spd > 0.001 {
            let remaining_us = (total_duration_us - encoded_time_us).max(0) as f64;
            let eta_ms = (remaining_us / 1000.0) / spd;
            return eta_ms.round().clamp(0.0, i64::MAX as f64) as i64;
        }
    }

    if frames_rendered > 0 && total_frames > 0 && elapsed_ms > 0 {
        let rem_frames = total_frames.saturating_sub(frames_rendered) as f64;
        let ms_per_frame = (elapsed_ms as f64) / (frames_rendered as f64);
        return (rem_frames * ms_per_frame).round().clamp(0.0, i64::MAX as f64) as i64;
    }

    -1
}

/// Thread-safe progress snapshot polled by UI / C ABI `ws_export_poll_progress`.
#[derive(Debug, Clone, Copy, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ExportProgressSnapshot {
    pub state: ExportState,
    pub frames_rendered: u64,
    pub total_frames: u64,
    pub encoded_time_us: TimeUs,
    pub total_duration_us: TimeUs,
    pub render_progress: f64,
    pub encode_progress: f64,
    pub eta_ms: i64,
    pub encoder_used: EncoderChoice,
    pub render_backend: u32,
    pub error_code: i32,
}

impl ExportProgressSnapshot {
    pub fn recompute_ratios(&mut self) {
        self.render_progress = if self.total_frames == 0 {
            0.0
        } else {
            (self.frames_rendered as f64 / self.total_frames as f64).clamp(0.0, 1.0)
        };
        self.encode_progress = if self.total_duration_us <= 0 {
            0.0
        } else {
            (self.encoded_time_us.max(0) as f64 / self.total_duration_us as f64).clamp(0.0, 1.0)
        };
    }
}
