use std::fmt;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::Duration;

use serde::{Deserialize, Serialize};

use crate::job_object::run_command_with_timeout;
use crate::MediaError;

pub const ENV_WAVESTUDIO_FFMPEG_DIR: &str = "WAVESTUDIO_FFMPEG_DIR";
pub const MIN_FFMPEG_MAJOR: u32 = 6;
pub const MIN_FFMPEG_MINOR: u32 = 0;
pub const PINNED_DEV_MAJOR: u32 = 7;
pub const PINNED_DEV_MINOR: u32 = 1;
pub const PINNED_DEV_REFERENCE: &str = "7.1.1";
const VALIDATION_TIMEOUT: Duration = Duration::from_secs(5);

#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
pub struct FfmpegVersion {
    pub major: u32,
    pub minor: u32,
    pub patch: u32,
}

impl fmt::Display for FfmpegVersion {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "{}.{}.{}", self.major, self.minor, self.patch)
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ParsedVersion {
    pub version: FfmpegVersion,
    pub is_pinned_dev_reference: bool,
    pub warning: Option<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum DiscoverySource {
    BundledDir,
    ConfiguredDir,
    EnvVar,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct FfmpegCapabilities {
    pub has_mp4_muxer: bool,
    pub has_rawvideo_decoder: bool,
    pub has_aac_encoder: bool,
    pub h264_encoders: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct FfmpegPaths {
    pub ffmpeg_exe: PathBuf,
    pub ffprobe_exe: PathBuf,
    pub source: DiscoverySource,
    pub ffmpeg_version: FfmpegVersion,
    pub ffprobe_version: FfmpegVersion,
    pub is_pinned_dev_reference: bool,
    pub warnings: Vec<String>,
    pub capabilities: FfmpegCapabilities,
}

/// Parses `ffmpeg -version` or `ffprobe -version` output, enforcing floor `>= 6.0`
/// and emitting a warning whenever the version differs from pinned dev reference `7.1.x`.
pub fn parse_version_output(output: &str, binary_path: &Path) -> Result<ParsedVersion, MediaError> {
    let first_line = output
        .lines()
        .find(|line| !line.trim().is_empty())
        .ok_or_else(|| MediaError::FfmpegInvalid {
            path: binary_path.to_path_buf(),
            reason: "empty output from -version".to_string(),
        })?;

    let mut tokens = first_line.split_whitespace();
    let version_token = loop {
        match tokens.next() {
            Some(tok) if tok.eq_ignore_ascii_case("version") => {
                break tokens.next().ok_or_else(|| MediaError::FfmpegInvalid {
                    path: binary_path.to_path_buf(),
                    reason: format!("missing version token in line: {first_line}"),
                })?;
            }
            Some(_) => continue,
            None => {
                return Err(MediaError::FfmpegInvalid {
                    path: binary_path.to_path_buf(),
                    reason: format!("could not find 'version' header in output: {first_line}"),
                });
            }
        }
    };

    let trimmed = version_token
        .strip_prefix('n')
        .or_else(|| version_token.strip_prefix('v'))
        .unwrap_or(version_token);

    let numeric_prefix: String = trimmed
        .chars()
        .take_while(|c| c.is_ascii_digit() || *c == '.')
        .collect();

    let parts: Vec<&str> = numeric_prefix
        .split('.')
        .filter(|s| !s.is_empty())
        .collect();

    if parts.len() < 2 {
        return Err(MediaError::FfmpegInvalid {
            path: binary_path.to_path_buf(),
            reason: format!(
                "unrecognized release version '{version_token}' (requires semantic FFmpeg release >= {MIN_FFMPEG_MAJOR}.{MIN_FFMPEG_MINOR}, pinned dev reference {PINNED_DEV_REFERENCE})"
            ),
        });
    }

    let major = parts[0]
        .parse::<u32>()
        .map_err(|_| MediaError::FfmpegInvalid {
            path: binary_path.to_path_buf(),
            reason: format!("invalid major version in '{version_token}'"),
        })?;
    let minor = parts[1]
        .parse::<u32>()
        .map_err(|_| MediaError::FfmpegInvalid {
            path: binary_path.to_path_buf(),
            reason: format!("invalid minor version in '{version_token}'"),
        })?;
    let patch = if parts.len() >= 3 {
        parts[2]
            .parse::<u32>()
            .map_err(|_| MediaError::FfmpegInvalid {
                path: binary_path.to_path_buf(),
                reason: format!("invalid patch version in '{version_token}'"),
            })?
    } else {
        0
    };

    let version = FfmpegVersion {
        major,
        minor,
        patch,
    };

    if (major, minor) < (MIN_FFMPEG_MAJOR, MIN_FFMPEG_MINOR) {
        return Err(MediaError::FfmpegInvalid {
            path: binary_path.to_path_buf(),
            reason: format!(
                "FFmpeg version {version} is below minimum validated floor >= {MIN_FFMPEG_MAJOR}.{MIN_FFMPEG_MINOR}"
            ),
        });
    }

    let is_pinned_dev_reference = major == PINNED_DEV_MAJOR && minor == PINNED_DEV_MINOR;
    let warning = if is_pinned_dev_reference {
        None
    } else {
        Some(format!(
            "FFmpeg {version} meets minimum floor (>= {MIN_FFMPEG_MAJOR}.{MIN_FFMPEG_MINOR}) but differs from pinned dev reference 7.1.x ({PINNED_DEV_REFERENCE})"
        ))
    };

    Ok(ParsedVersion {
        version,
        is_pinned_dev_reference,
        warning,
    })
}

pub fn parse_formats_has_mp4_muxer(formats_out: &str) -> bool {
    for line in formats_out.lines() {
        let trimmed = line.trim();
        if trimmed.is_empty()
            || trimmed.starts_with("File formats")
            || trimmed.contains('=')
            || trimmed == "--"
        {
            continue;
        }
        let mut parts = trimmed.split_whitespace();
        let (Some(flags), Some(names)) = (parts.next(), parts.next()) else {
            continue;
        };
        let valid_flags = flags.chars().all(|c| matches!(c, 'D' | 'E' | 'd'));
        if valid_flags && flags.contains('E') && names.split(',').any(|name| name == "mp4") {
            return true;
        }
    }
    false
}

pub fn parse_decoders_has_rawvideo(decoders_out: &str) -> bool {
    for line in decoders_out.lines() {
        let trimmed = line.trim();
        if trimmed.is_empty() || trimmed.contains('=') || trimmed.starts_with("------") {
            continue;
        }
        let mut parts = trimmed.split_whitespace();
        let (Some(flags), Some(name)) = (parts.next(), parts.next()) else {
            continue;
        };
        if flags.len() == 6 && flags.starts_with('V') && name == "rawvideo" {
            return true;
        }
    }
    false
}

fn is_h264_encoder_name(name: &str) -> bool {
    matches!(
        name,
        "h264_nvenc"
            | "h264_qsv"
            | "h264_amf"
            | "libx264"
            | "libopenh264"
            | "h264_mf"
            | "libx264rgb"
    ) || name.starts_with("h264_")
}

pub fn parse_encoders_capabilities(encoders_out: &str) -> (bool, Vec<String>) {
    let mut has_aac = false;
    let mut h264_encoders = Vec::new();

    for line in encoders_out.lines() {
        let trimmed = line.trim();
        if trimmed.is_empty() || trimmed.contains('=') || trimmed.starts_with("------") {
            continue;
        }
        let mut parts = trimmed.split_whitespace();
        let (Some(flags), Some(name)) = (parts.next(), parts.next()) else {
            continue;
        };
        if flags.len() != 6 {
            continue;
        }
        if flags.starts_with('A') && name == "aac" {
            has_aac = true;
        } else if flags.starts_with('V')
            && is_h264_encoder_name(name)
            && !h264_encoders.iter().any(|existing| existing == name)
        {
            h264_encoders.push(name.to_string());
        }
    }

    (has_aac, h264_encoders)
}

pub fn validate_capabilities(
    formats_out: &str,
    decoders_out: &str,
    encoders_out: &str,
    ffmpeg_path: &Path,
) -> Result<FfmpegCapabilities, MediaError> {
    let has_mp4_muxer = parse_formats_has_mp4_muxer(formats_out);
    let has_rawvideo_decoder = parse_decoders_has_rawvideo(decoders_out);
    let (has_aac_encoder, h264_encoders) = parse_encoders_capabilities(encoders_out);

    let mut missing = Vec::new();
    if !has_mp4_muxer {
        missing.push("mp4 muxer");
    }
    if !has_rawvideo_decoder {
        missing.push("rawvideo decoder");
    }
    if !has_aac_encoder {
        missing.push("aac encoder");
    }
    if h264_encoders.is_empty() {
        missing.push("H.264 video encoder");
    }

    if !missing.is_empty() {
        return Err(MediaError::FfmpegInvalid {
            path: ffmpeg_path.to_path_buf(),
            reason: format!("missing required capabilities: {}", missing.join(", ")),
        });
    }

    Ok(FfmpegCapabilities {
        has_mp4_muxer,
        has_rawvideo_decoder,
        has_aac_encoder,
        h264_encoders,
    })
}

fn exe_names() -> (&'static str, &'static str) {
    if cfg!(windows) {
        ("ffmpeg.exe", "ffprobe.exe")
    } else {
        ("ffmpeg", "ffprobe")
    }
}

fn find_pair_in_dir(dir: &Path, searched: &mut Vec<String>) -> Option<(PathBuf, PathBuf)> {
    let (ffmpeg_name, ffprobe_name) = exe_names();
    let direct_ffmpeg = dir.join(ffmpeg_name);
    let direct_ffprobe = dir.join(ffprobe_name);
    searched.push(direct_ffmpeg.display().to_string());
    searched.push(direct_ffprobe.display().to_string());
    if direct_ffmpeg.is_file() && direct_ffprobe.is_file() {
        return Some((direct_ffmpeg, direct_ffprobe));
    }

    let bin_dir = dir.join("bin");
    if bin_dir.is_dir() {
        let bin_ffmpeg = bin_dir.join(ffmpeg_name);
        let bin_ffprobe = bin_dir.join(ffprobe_name);
        searched.push(bin_ffmpeg.display().to_string());
        searched.push(bin_ffprobe.display().to_string());
        if bin_ffmpeg.is_file() && bin_ffprobe.is_file() {
            return Some((bin_ffmpeg, bin_ffprobe));
        }
    }

    None
}

fn missing_hint() -> String {
    format!(
        "Install FFmpeg >= {MIN_FFMPEG_MAJOR}.{MIN_FFMPEG_MINOR} (pinned dev reference 7.1.x / {PINNED_DEV_REFERENCE}) and place it in <AppBaseDir>\\tools\\ffmpeg, configure it in Settings, or set {ENV_WAVESTUDIO_FFMPEG_DIR}. Global PATH is intentionally never assumed without explicit validation."
    )
}

/// Discovers and validates FFmpeg & ffprobe in strict Spec Section 12.1 priority order:
/// `bundled (<AppBaseDir>\tools\ffmpeg) -> configured_dir -> WAVESTUDIO_FFMPEG_DIR`.
pub fn locate_and_validate_ffmpeg(configured_dir: Option<&Path>) -> Result<FfmpegPaths, MediaError> {
    let bundled_dir = std::env::current_exe()
        .ok()
        .and_then(|exe| exe.parent().map(|p| p.join("tools").join("ffmpeg")));
    let env_dir = std::env::var_os(ENV_WAVESTUDIO_FFMPEG_DIR)
        .filter(|v| !v.is_empty())
        .map(PathBuf::from);

    locate_and_validate_ffmpeg_with_sources(
        bundled_dir.as_deref(),
        configured_dir,
        env_dir.as_deref(),
    )
}

/// Explicit-source discovery strictly following `bundled -> configured -> WAVESTUDIO_FFMPEG_DIR`.
pub fn locate_and_validate_ffmpeg_with_sources(
    bundled_dir: Option<&Path>,
    configured_dir: Option<&Path>,
    env_dir: Option<&Path>,
) -> Result<FfmpegPaths, MediaError> {
    let mut searched = Vec::new();

    let located = bundled_dir
        .and_then(|dir| find_pair_in_dir(dir, &mut searched))
        .map(|pair| (pair, DiscoverySource::BundledDir))
        .or_else(|| {
            configured_dir
                .and_then(|dir| find_pair_in_dir(dir, &mut searched))
                .map(|pair| (pair, DiscoverySource::ConfiguredDir))
        })
        .or_else(|| {
            if let Some(dir) = env_dir {
                find_pair_in_dir(dir, &mut searched).map(|pair| (pair, DiscoverySource::EnvVar))
            } else {
                searched.push(format!("env:{ENV_WAVESTUDIO_FFMPEG_DIR}=<unset>"));
                None
            }
        });

    let ((ffmpeg_exe, ffprobe_exe), source) = located.ok_or_else(|| MediaError::FfmpegNotFound {
        searched,
        hint: missing_hint(),
    })?;

    validate_binary_pair(ffmpeg_exe, ffprobe_exe, source)
}

/// Validates an explicit pair of `ffmpeg` and `ffprobe` executable paths (e.g. from Settings).
pub fn validate_explicit_paths(
    ffmpeg_exe: &Path,
    ffprobe_exe: &Path,
) -> Result<FfmpegPaths, MediaError> {
    if !ffmpeg_exe.is_file() || !ffprobe_exe.is_file() {
        return Err(MediaError::FfmpegNotFound {
            searched: vec![
                ffmpeg_exe.display().to_string(),
                ffprobe_exe.display().to_string(),
            ],
            hint: missing_hint(),
        });
    }
    validate_binary_pair(
        ffmpeg_exe.to_path_buf(),
        ffprobe_exe.to_path_buf(),
        DiscoverySource::ConfiguredDir,
    )
}

fn run_ffmpeg_text(binary: &Path, args: &[&str]) -> Result<String, MediaError> {
    let mut cmd = Command::new(binary);
    cmd.args(args);
    let output = run_command_with_timeout(&mut cmd, VALIDATION_TIMEOUT)?;
    if !output.status.success() {
        let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
        return Err(MediaError::FfmpegInvalid {
            path: binary.to_path_buf(),
            reason: format!(
                "command {:?} exited with {:?}: {}",
                args,
                output.status.code(),
                stderr
            ),
        });
    }
    Ok(String::from_utf8_lossy(&output.stdout).into_owned())
}

fn validate_binary_pair(
    ffmpeg_exe: PathBuf,
    ffprobe_exe: PathBuf,
    source: DiscoverySource,
) -> Result<FfmpegPaths, MediaError> {
    let ffmpeg_ver_raw = run_ffmpeg_text(&ffmpeg_exe, &["-version"])?;
    let ffprobe_ver_raw = run_ffmpeg_text(&ffprobe_exe, &["-version"])?;

    let parsed_ffmpeg = parse_version_output(&ffmpeg_ver_raw, &ffmpeg_exe)?;
    let parsed_ffprobe = parse_version_output(&ffprobe_ver_raw, &ffprobe_exe)?;

    let formats_out = run_ffmpeg_text(&ffmpeg_exe, &["-hide_banner", "-formats"])?;
    let decoders_out = run_ffmpeg_text(&ffmpeg_exe, &["-hide_banner", "-decoders"])?;
    let encoders_out = run_ffmpeg_text(&ffmpeg_exe, &["-hide_banner", "-encoders"])?;

    let capabilities =
        validate_capabilities(&formats_out, &decoders_out, &encoders_out, &ffmpeg_exe)?;

    let mut warnings = Vec::new();
    if let Some(w) = parsed_ffmpeg.warning {
        warnings.push(w);
    }
    if let Some(w) = parsed_ffprobe.warning {
        if !warnings.contains(&w) {
            warnings.push(w);
        }
    }

    Ok(FfmpegPaths {
        ffmpeg_exe,
        ffprobe_exe,
        source,
        ffmpeg_version: parsed_ffmpeg.version,
        ffprobe_version: parsed_ffprobe.version,
        is_pinned_dev_reference: parsed_ffmpeg.is_pinned_dev_reference
            && parsed_ffprobe.is_pinned_dev_reference,
        warnings,
        capabilities,
    })
}
