use std::collections::HashSet;
use std::path::Path;
use std::process::Command;
use std::time::{Duration, Instant};

use serde::{Deserialize, Serialize};

use crate::job_object::run_command_with_timeout;
use crate::MediaError;

const ENCODER_LIST_TIMEOUT: Duration = Duration::from_secs(5);
const ENCODER_PROBE_TIMEOUT: Duration = Duration::from_secs(3);

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum EncoderMode {
    Hardware,
    Software,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct EncoderProbeSpec {
    pub codec_name: String,
    pub display_name: String,
    pub mode: EncoderMode,
    pub mode_args: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct EncoderProbeResult {
    pub codec_name: String,
    pub display_name: String,
    pub mode: EncoderMode,
    pub mode_args: Vec<String>,
    pub listed_in_ffmpeg: bool,
    pub available: bool,
    pub probe_duration_ms: u64,
    pub failure_reason: Option<String>,
}

/// Returns the 7 mandatory runtime H.264 probe specifications from Spec Section 12.2,
/// probing `h264_mf` separately in both hardware (`-hw_encoding 1`) and software
/// (`-hw_encoding 0`) MFT modes.
pub fn default_probe_specs() -> Vec<EncoderProbeSpec> {
    vec![
        EncoderProbeSpec {
            codec_name: "h264_nvenc".to_string(),
            display_name: "h264_nvenc (NVIDIA NVENC)".to_string(),
            mode: EncoderMode::Hardware,
            mode_args: vec![],
        },
        EncoderProbeSpec {
            codec_name: "h264_qsv".to_string(),
            display_name: "h264_qsv (Intel Quick Sync)".to_string(),
            mode: EncoderMode::Hardware,
            mode_args: vec![],
        },
        EncoderProbeSpec {
            codec_name: "h264_amf".to_string(),
            display_name: "h264_amf (AMD AMF)".to_string(),
            mode: EncoderMode::Hardware,
            mode_args: vec![],
        },
        EncoderProbeSpec {
            codec_name: "libx264".to_string(),
            display_name: "libx264 (CPU Software)".to_string(),
            mode: EncoderMode::Software,
            mode_args: vec![],
        },
        EncoderProbeSpec {
            codec_name: "libopenh264".to_string(),
            display_name: "libopenh264 (CPU Software)".to_string(),
            mode: EncoderMode::Software,
            mode_args: vec![],
        },
        EncoderProbeSpec {
            codec_name: "h264_mf".to_string(),
            display_name: "h264_mf (Windows MFT HW: -hw_encoding 1)".to_string(),
            mode: EncoderMode::Hardware,
            mode_args: vec!["-hw_encoding".to_string(), "1".to_string()],
        },
        EncoderProbeSpec {
            codec_name: "h264_mf".to_string(),
            display_name: "h264_mf (Windows MFT SW: -hw_encoding 0)".to_string(),
            mode: EncoderMode::Software,
            mode_args: vec!["-hw_encoding".to_string(), "0".to_string()],
        },
    ]
}

/// Runtime HEVC/H.265 probe specifications (Wave 3A: 4K/HEVC hardware + software probing).
pub fn hevc_probe_specs() -> Vec<EncoderProbeSpec> {
    vec![
        EncoderProbeSpec {
            codec_name: "hevc_nvenc".to_string(),
            display_name: "hevc_nvenc (NVIDIA HEVC)".to_string(),
            mode: EncoderMode::Hardware,
            mode_args: vec![],
        },
        EncoderProbeSpec {
            codec_name: "hevc_qsv".to_string(),
            display_name: "hevc_qsv (Intel Quick Sync HEVC)".to_string(),
            mode: EncoderMode::Hardware,
            mode_args: vec![],
        },
        EncoderProbeSpec {
            codec_name: "hevc_amf".to_string(),
            display_name: "hevc_amf (AMD AMF HEVC)".to_string(),
            mode: EncoderMode::Hardware,
            mode_args: vec![],
        },
        EncoderProbeSpec {
            codec_name: "hevc_mf".to_string(),
            display_name: "hevc_mf (Windows MFT HEVC HW: -hw_encoding 1)".to_string(),
            mode: EncoderMode::Hardware,
            mode_args: vec!["-hw_encoding".to_string(), "1".to_string()],
        },
        EncoderProbeSpec {
            codec_name: "libx265".to_string(),
            display_name: "libx265 (CPU Software HEVC)".to_string(),
            mode: EncoderMode::Software,
            mode_args: vec![],
        },
    ]
}

pub fn all_probe_specs() -> Vec<EncoderProbeSpec> {
    let mut specs = default_probe_specs();
    specs.extend(hevc_probe_specs());
    specs
}

pub fn build_probe_args(spec: &EncoderProbeSpec) -> Vec<String> {
    let mut args = vec![
        "-hide_banner".to_string(),
        "-loglevel".to_string(),
        "error".to_string(),
        "-f".to_string(),
        "lavfi".to_string(),
        "-i".to_string(),
        "color=c=black:s=64x64:d=0.04".to_string(),
        "-frames:v".to_string(),
        "1".to_string(),
        "-c:v".to_string(),
        spec.codec_name.clone(),
    ];
    args.extend(spec.mode_args.iter().cloned());
    args.push("-f".to_string());
    args.push("null".to_string());
    args.push("-".to_string());
    args
}

pub fn parse_listed_video_encoders(encoders_out: &str) -> HashSet<String> {
    let mut set = HashSet::new();
    for line in encoders_out.lines() {
        let trimmed = line.trim();
        if trimmed.is_empty() || trimmed.contains('=') || trimmed.starts_with("------") {
            continue;
        }
        let mut parts = trimmed.split_whitespace();
        let (Some(flags), Some(name)) = (parts.next(), parts.next()) else {
            continue;
        };
        if flags.len() == 6 && flags.starts_with('V') {
            set.insert(name.to_string());
        }
    }
    set
}

pub fn classify_probe_failure(stderr: &str, exit_code: Option<i32>) -> String {
    let excerpt = stderr
        .lines()
        .map(str::trim)
        .filter(|l| !l.is_empty())
        .take(3)
        .collect::<Vec<_>>()
        .join(" | ");
    let lower = excerpt.to_ascii_lowercase();

    let category = if lower.contains("nvcuda")
        || lower.contains("nvenc")
        || lower.contains("cannot load nvcuda")
        || lower.contains("driver does not support")
    {
        "NVIDIA NVENC unavailable (driver/GPU/session)"
    } else if lower.contains("mfx") || lower.contains("qsv") {
        "Intel Quick Sync unavailable"
    } else if lower.contains("amf") {
        "AMD AMF unavailable"
    } else if lower.contains("mediafoundation")
        || lower.contains("could not find any mft")
        || lower.contains("mfplat")
    {
        "Windows Media Foundation MFT unavailable (check Media Feature Pack / HW MFT)"
    } else if lower.contains("unknown encoder") {
        "Encoder not compiled into FFmpeg build"
    } else {
        "Runtime probe failed"
    };

    if excerpt.is_empty() {
        format!("{category} (exit code: {exit_code:?})")
    } else {
        format!("{category}: {excerpt}")
    }
}

/// Runs runtime synthetic 64x64 1-frame null probes in parallel for all 7 H.264 + 5 HEVC
/// encoder specs inside Win32 Job Objects.
pub fn probe_encoders(ffmpeg: &Path) -> Vec<EncoderProbeResult> {
    let specs = all_probe_specs();

    let listed = {
        let mut cmd = Command::new(ffmpeg);
        cmd.args(["-hide_banner", "-encoders"]);
        match run_command_with_timeout(&mut cmd, ENCODER_LIST_TIMEOUT) {
            Ok(out) if out.status.success() => {
                parse_listed_video_encoders(&String::from_utf8_lossy(&out.stdout))
            }
            Ok(out) => {
                let err_msg = format!(
                    "ffmpeg -encoders exited with {:?}: {}",
                    out.status.code(),
                    String::from_utf8_lossy(&out.stderr).trim()
                );
                return specs
                    .into_iter()
                    .map(|spec| EncoderProbeResult {
                        codec_name: spec.codec_name,
                        display_name: spec.display_name,
                        mode: spec.mode,
                        mode_args: spec.mode_args,
                        listed_in_ffmpeg: false,
                        available: false,
                        probe_duration_ms: 0,
                        failure_reason: Some(err_msg.clone()),
                    })
                    .collect();
            }
            Err(err) => {
                let err_msg = err.to_string();
                return specs
                    .into_iter()
                    .map(|spec| EncoderProbeResult {
                        codec_name: spec.codec_name,
                        display_name: spec.display_name,
                        mode: spec.mode,
                        mode_args: spec.mode_args,
                        listed_in_ffmpeg: false,
                        available: false,
                        probe_duration_ms: 0,
                        failure_reason: Some(err_msg.clone()),
                    })
                    .collect();
            }
        }
    };

    std::thread::scope(|scope| {
        let handles: Vec<_> = specs
            .into_iter()
            .map(|spec| {
                let is_listed = listed.contains(&spec.codec_name);
                scope.spawn(move || probe_single(ffmpeg, spec, is_listed))
            })
            .collect();

        handles
            .into_iter()
            .map(|h| h.join().expect("encoder probe worker panicked"))
            .collect()
    })
}

fn probe_single(ffmpeg: &Path, spec: EncoderProbeSpec, is_listed: bool) -> EncoderProbeResult {
    if !is_listed {
        return EncoderProbeResult {
            codec_name: spec.codec_name,
            display_name: spec.display_name,
            mode: spec.mode,
            mode_args: spec.mode_args,
            listed_in_ffmpeg: false,
            available: false,
            probe_duration_ms: 0,
            failure_reason: Some("Encoder not listed in `ffmpeg -encoders`".to_string()),
        };
    }

    let args = build_probe_args(&spec);
    let mut cmd = Command::new(ffmpeg);
    cmd.args(&args);

    let started = Instant::now();
    let result = run_command_with_timeout(&mut cmd, ENCODER_PROBE_TIMEOUT);
    let elapsed_ms = started.elapsed().as_millis() as u64;

    match result {
        Ok(out) if out.status.success() => EncoderProbeResult {
            codec_name: spec.codec_name,
            display_name: spec.display_name,
            mode: spec.mode,
            mode_args: spec.mode_args,
            listed_in_ffmpeg: true,
            available: true,
            probe_duration_ms: elapsed_ms,
            failure_reason: None,
        },
        Ok(out) => {
            let stderr = String::from_utf8_lossy(&out.stderr);
            EncoderProbeResult {
                codec_name: spec.codec_name,
                display_name: spec.display_name,
                mode: spec.mode,
                mode_args: spec.mode_args,
                listed_in_ffmpeg: true,
                available: false,
                probe_duration_ms: elapsed_ms,
                failure_reason: Some(classify_probe_failure(&stderr, out.status.code())),
            }
        }
        Err(MediaError::Timeout { timeout_ms, .. }) => EncoderProbeResult {
            codec_name: spec.codec_name,
            display_name: spec.display_name,
            mode: spec.mode,
            mode_args: spec.mode_args,
            listed_in_ffmpeg: true,
            available: false,
            probe_duration_ms: elapsed_ms,
            failure_reason: Some(format!("Probe timed out after {timeout_ms} ms")),
        },
        Err(err) => EncoderProbeResult {
            codec_name: spec.codec_name,
            display_name: spec.display_name,
            mode: spec.mode,
            mode_args: spec.mode_args,
            listed_in_ffmpeg: true,
            available: false,
            probe_duration_ms: elapsed_ms,
            failure_reason: Some(err.to_string()),
        },
    }
}

/// Selects the highest-priority available H.264 encoder per Spec Section 12.2:
/// `h264_nvenc -> h264_qsv -> h264_amf -> h264_mf (HW) -> libx264 -> h264_mf (SW) -> libopenh264`.
pub fn recommend_encoder(results: &[EncoderProbeResult]) -> Option<&EncoderProbeResult> {
    const PRIORITY: &[(&str, EncoderMode)] = &[
        ("h264_nvenc", EncoderMode::Hardware),
        ("h264_qsv", EncoderMode::Hardware),
        ("h264_amf", EncoderMode::Hardware),
        ("h264_mf", EncoderMode::Hardware),
        ("libx264", EncoderMode::Software),
        ("h264_mf", EncoderMode::Software),
        ("libopenh264", EncoderMode::Software),
    ];

    for &(codec, mode) in PRIORITY {
        if let Some(hit) = results
            .iter()
            .find(|r| r.available && r.codec_name == codec && r.mode == mode)
        {
            return Some(hit);
        }
    }
    results.iter().find(|r| r.available && !r.codec_name.starts_with("hevc") && r.codec_name != "libx265")
}

/// Selects the highest-priority available HEVC/H.265 encoder:
/// `hevc_nvenc -> hevc_qsv -> hevc_amf -> hevc_mf (HW) -> libx265`.
pub fn recommend_hevc_encoder(results: &[EncoderProbeResult]) -> Option<&EncoderProbeResult> {
    const PRIORITY: &[(&str, EncoderMode)] = &[
        ("hevc_nvenc", EncoderMode::Hardware),
        ("hevc_qsv", EncoderMode::Hardware),
        ("hevc_amf", EncoderMode::Hardware),
        ("hevc_mf", EncoderMode::Hardware),
        ("libx265", EncoderMode::Software),
    ];

    for &(codec, mode) in PRIORITY {
        if let Some(hit) = results
            .iter()
            .find(|r| r.available && r.codec_name == codec && r.mode == mode)
        {
            return Some(hit);
        }
    }
    None
}
