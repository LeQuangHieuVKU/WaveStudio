use std::fs::{self, File};
use std::io::BufReader;
use std::path::Path;
use std::process::Command;
use std::time::Duration;

use image::codecs::gif::GifDecoder;
use image::{AnimationDecoder, ImageFormat, ImageReader};
use serde::{Deserialize, Serialize};
use wavestudio_audio::probe_audio_file;
use wavestudio_core::{AssetType, TimeUs};

use crate::image_gif::{DEFAULT_ZERO_GIF_DELAY_US, MIN_GIF_DELAY_US};
use crate::job_object::run_command_with_timeout;
use crate::MediaError;

const FFPROBE_TIMEOUT: Duration = Duration::from_secs(5);

/// Validated media metadata returned during Import and Missing-Media Relink (Spec Flow 4).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ValidatedMediaInfo {
    pub asset_type: AssetType,
    pub file_size_bytes: u64,
    pub width: Option<u32>,
    pub height: Option<u32>,
    pub duration_us: Option<TimeUs>,
    pub fps: Option<f64>,
    pub codec_summary: Option<String>,
    pub duration_shorter_warning: Option<String>,
}

/// Classifies supported MVP media files by extension (Spec Section 9.1).
pub fn classify_media_extension(path: &Path) -> Option<AssetType> {
    let ext = path
        .extension()
        .and_then(|e| e.to_str())
        .map(|s| s.to_ascii_lowercase())?;

    match ext.as_str() {
        "mp3" | "wav" | "flac" | "ogg" | "m4a" | "aac" => Some(AssetType::Audio),
        "png" | "jpg" | "jpeg" | "webp" | "bmp" => Some(AssetType::Image),
        "gif" => Some(AssetType::Gif),
        "mp4" | "mov" | "mkv" | "webm" => Some(AssetType::Video),
        _ => None,
    }
}

/// Validates file existence, media type parity, decodable header, dimensions/duration,
/// and optional minimum duration warning for Import & Relink flows.
pub struct MediaValidator;

impl MediaValidator {
    pub fn validate(
        path: &Path,
        expected_type: Option<AssetType>,
        ffprobe_exe: Option<&Path>,
        required_min_duration_us: Option<TimeUs>,
    ) -> Result<ValidatedMediaInfo, MediaError> {
        if !path.is_file() {
            return Err(MediaError::MediaNotFound(path.to_path_buf()));
        }
        let file_size_bytes = fs::metadata(path)?.len();
        if file_size_bytes == 0 {
            return Err(MediaError::MediaDecode(format!(
                "media file is empty: {}",
                path.display()
            )));
        }

        let detected_type = classify_media_extension(path).ok_or_else(|| {
            MediaError::MediaDecode(format!(
                "unsupported media file extension: {}",
                path.display()
            ))
        })?;

        if let Some(expected) = expected_type {
            if detected_type != expected {
                return Err(MediaError::MediaDecode(format!(
                    "media type mismatch: expected {expected:?}, got {detected_type:?} ({})",
                    path.display()
                )));
            }
        }

        let mut info = match detected_type {
            AssetType::Audio => validate_audio(path, file_size_bytes)?,
            AssetType::Image => validate_still_image(path, file_size_bytes)?,
            AssetType::Gif => validate_gif(path, file_size_bytes)?,
            AssetType::Video => validate_video(path, file_size_bytes, ffprobe_exe)?,
        };

        if let (Some(req_us), Some(actual_us)) = (required_min_duration_us, info.duration_us) {
            if actual_us < req_us {
                info.duration_shorter_warning = Some(format!(
                    "Selected media duration ({:.2}s) is shorter than existing clip range ({:.2}s)",
                    actual_us as f64 / 1_000_000.0,
                    req_us as f64 / 1_000_000.0
                ));
            }
        }

        Ok(info)
    }
}

fn validate_audio(path: &Path, file_size_bytes: u64) -> Result<ValidatedMediaInfo, MediaError> {
    let probe = probe_audio_file(path)
        .map_err(|e| MediaError::MediaDecode(format!("audio validation failed: {e}")))?;
    Ok(ValidatedMediaInfo {
        asset_type: AssetType::Audio,
        file_size_bytes,
        width: None,
        height: None,
        duration_us: probe.duration_us,
        fps: None,
        codec_summary: Some(probe.codec_summary),
        duration_shorter_warning: None,
    })
}

fn validate_still_image(path: &Path, file_size_bytes: u64) -> Result<ValidatedMediaInfo, MediaError> {
    let reader = ImageReader::open(path)?
        .with_guessed_format()
        .map_err(MediaError::Io)?;
    let fmt = reader.format().ok_or_else(|| {
        MediaError::MediaDecode(format!("corrupt or unrecognized image header: {}", path.display()))
    })?;
    if !matches!(
        fmt,
        ImageFormat::Png | ImageFormat::Jpeg | ImageFormat::WebP | ImageFormat::Bmp
    ) {
        return Err(MediaError::MediaDecode(format!(
            "file content is {fmt:?}, not a supported still image format"
        )));
    }
    let (width, height) = reader
        .into_dimensions()
        .map_err(|e| MediaError::MediaDecode(format!("failed to read image dimensions: {e}")))?;
    if width == 0 || height == 0 {
        return Err(MediaError::MediaDecode(format!(
            "invalid image dimensions {width}x{height}"
        )));
    }
    Ok(ValidatedMediaInfo {
        asset_type: AssetType::Image,
        file_size_bytes,
        width: Some(width),
        height: Some(height),
        duration_us: None,
        fps: None,
        codec_summary: Some(format!("{fmt:?}")),
        duration_shorter_warning: None,
    })
}

fn validate_gif(path: &Path, file_size_bytes: u64) -> Result<ValidatedMediaInfo, MediaError> {
    let file = File::open(path)?;
    let decoder = GifDecoder::new(BufReader::new(file))
        .map_err(|e| MediaError::MediaDecode(format!("invalid GIF header: {e}")))?;

    let mut total_us: TimeUs = 0;
    let mut frame_count = 0usize;
    let mut width = 0u32;
    let mut height = 0u32;

    for frame_res in decoder.into_frames() {
        let frame = frame_res
            .map_err(|e| MediaError::MediaDecode(format!("corrupt GIF frame: {e}")))?;
        let (numer, denom) = frame.delay().numer_denom_ms();
        let delay_us = if numer == 0 {
            DEFAULT_ZERO_GIF_DELAY_US
        } else {
            let us = (i128::from(numer) * 1_000) / i128::from(denom.max(1));
            (us as TimeUs).max(MIN_GIF_DELAY_US)
        };
        if width == 0 {
            let (w, h) = frame.buffer().dimensions();
            width = w;
            height = h;
        }
        total_us = total_us.saturating_add(delay_us);
        frame_count += 1;
    }

    if frame_count == 0 || width == 0 || height == 0 {
        return Err(MediaError::MediaDecode("GIF has no decodable frames".to_string()));
    }

    Ok(ValidatedMediaInfo {
        asset_type: AssetType::Gif,
        file_size_bytes,
        width: Some(width),
        height: Some(height),
        duration_us: Some(total_us),
        fps: None,
        codec_summary: Some(format!("GIF ({frame_count} frames)")),
        duration_shorter_warning: None,
    })
}

#[derive(Debug, Deserialize)]
struct FfprobeOutput {
    #[serde(default)]
    streams: Vec<FfprobeStream>,
    #[serde(default)]
    format: Option<FfprobeFormat>,
}

#[derive(Debug, Deserialize)]
struct FfprobeStream {
    #[serde(default)]
    codec_type: String,
    #[serde(default)]
    codec_name: String,
    #[serde(default)]
    width: Option<u32>,
    #[serde(default)]
    height: Option<u32>,
    #[serde(default)]
    avg_frame_rate: Option<String>,
    #[serde(default)]
    duration: Option<String>,
}

#[derive(Debug, Deserialize)]
struct FfprobeFormat {
    #[serde(default)]
    duration: Option<String>,
}

fn parse_ffprobe_rate(rate: &str) -> Option<f64> {
    if let Some((num, den)) = rate.split_once('/') {
        let n: f64 = num.parse().ok()?;
        let d: f64 = den.parse().ok()?;
        if d > 0.0 && n > 0.0 {
            return Some(n / d);
        }
        return None;
    }
    let val: f64 = rate.parse().ok()?;
    if val > 0.0 {
        Some(val)
    } else {
        None
    }
}

/// Parses `ffprobe -v error -show_entries format=duration:stream=codec_type,codec_name,width,height,avg_frame_rate,duration -of json` output.
pub fn parse_ffprobe_video_json(
    json_str: &str,
    file_size_bytes: u64,
) -> Result<ValidatedMediaInfo, MediaError> {
    let parsed: FfprobeOutput = serde_json::from_str(json_str)
        .map_err(|e| MediaError::MediaDecode(format!("invalid ffprobe JSON: {e}")))?;

    let video_stream = parsed
        .streams
        .iter()
        .find(|s| s.codec_type.eq_ignore_ascii_case("video"))
        .ok_or_else(|| MediaError::MediaDecode("no video stream found in file".to_string()))?;

    let width = video_stream.width.filter(|&w| w > 0);
    let height = video_stream.height.filter(|&h| h > 0);
    if width.is_none() || height.is_none() {
        return Err(MediaError::MediaDecode(
            "video stream has missing or zero dimensions".to_string(),
        ));
    }

    let duration_sec = parsed
        .format
        .as_ref()
        .and_then(|f| f.duration.as_deref())
        .or(video_stream.duration.as_deref())
        .and_then(|d| d.parse::<f64>().ok())
        .filter(|d| d.is_finite() && *d > 0.0);

    let duration_us = duration_sec.map(|s| (s * 1_000_000.0).round() as TimeUs);
    let fps = video_stream
        .avg_frame_rate
        .as_deref()
        .and_then(parse_ffprobe_rate);

    Ok(ValidatedMediaInfo {
        asset_type: AssetType::Video,
        file_size_bytes,
        width,
        height,
        duration_us,
        fps,
        codec_summary: if video_stream.codec_name.is_empty() {
            None
        } else {
            Some(video_stream.codec_name.clone())
        },
        duration_shorter_warning: None,
    })
}

fn validate_video(
    path: &Path,
    file_size_bytes: u64,
    ffprobe_exe: Option<&Path>,
) -> Result<ValidatedMediaInfo, MediaError> {
    let ffprobe = ffprobe_exe.ok_or_else(|| MediaError::FfmpegNotFound {
        searched: vec!["ffprobe_exe=<not configured>".to_string()],
        hint: "Configure FFmpeg/ffprobe in Settings to validate video files.".to_string(),
    })?;

    let mut cmd = Command::new(ffprobe);
    cmd.args([
        "-v",
        "error",
        "-show_entries",
        "format=duration:stream=codec_type,codec_name,width,height,avg_frame_rate,duration",
        "-of",
        "json",
    ])
    .arg(path);

    let out = run_command_with_timeout(&mut cmd, FFPROBE_TIMEOUT)?;
    if !out.status.success() {
        let stderr = String::from_utf8_lossy(&out.stderr).trim().to_string();
        return Err(MediaError::MediaDecode(format!(
            "ffprobe failed (exit {:?}): {stderr}",
            out.status.code()
        )));
    }

    let stdout = String::from_utf8_lossy(&out.stdout);
    parse_ffprobe_video_json(&stdout, file_size_bytes)
}
