use std::collections::{HashMap, HashSet};
use std::ffi::{c_char, CStr};
use std::path::PathBuf;
use std::ptr;
use std::sync::{Arc, Mutex};

use serde::Deserialize;
use wavestudio_audio::{AudioError, AudioMixClip, AudioSourceReader, LongFormAudioEngine};
use wavestudio_core::{EngineProjectState, TimeUs, TrackType};
use wavestudio_export::{
    AudioBitrateKbps, EncoderChoice, ExportAudioFrameEvaluator, ExportConfig, ExportJobHandle,
    ExportQuality, ExportRange, FfmpegProcessFactory,
};
use wavestudio_media::encoder_probe::{probe_encoders, recommend_encoder, EncoderMode};
use wavestudio_render::FrameAudioState;

use crate::abi::{WsEngineHandle, WsExportJobHandle, WsExportProgress, WsStatus};
use crate::logging::{
    catch_ffi_panic, clear_last_error, emit_log, sanitize_cstring, set_last_error, LOG_LEVEL_ERROR,
    LOG_LEVEL_INFO,
};
pub use crate::media_cache::OwnedExportMediaProvider;
use crate::media_cache::resolve_asset_path;

fn fail(status: WsStatus, target: &str, message: impl Into<String>) -> WsStatus {
    let msg = message.into();
    set_last_error(&msg);
    emit_log(LOG_LEVEL_ERROR, target, &msg);
    status
}

/// Flexible export configuration JSON accepted from C# `ExportSettings` or Rust `ExportConfig`.
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct FfiExportConfigPayload {
    #[serde(default)]
    job_id: Option<String>,
    #[serde(default)]
    range: Option<String>,
    #[serde(default)]
    range_mode: Option<String>,
    #[serde(default)]
    range_start_us: Option<TimeUs>,
    #[serde(default)]
    range_end_us: Option<TimeUs>,
    #[serde(default)]
    width: Option<u32>,
    #[serde(default)]
    height: Option<u32>,
    #[serde(default)]
    fps: Option<u32>,
    #[serde(default)]
    quality_mode: Option<String>,
    #[serde(default)]
    custom_crf: Option<u8>,
    #[serde(default)]
    custom_bitrate_kbps: Option<u32>,
    #[serde(default)]
    audio_bitrate_kbps: Option<u32>,
    #[serde(default)]
    encoder: Option<String>,
    #[serde(default)]
    output_mp4_path: Option<String>,
    #[serde(default)]
    output_path: Option<String>,
    #[serde(default)]
    cache_dir: Option<String>,
    #[serde(default)]
    reuse_temp_m4a_path: Option<String>,
    #[serde(default)]
    reuse_temp_audio_path: Option<String>,
}

fn parse_encoder(name: Option<&str>) -> EncoderChoice {
    match name
        .unwrap_or("Auto")
        .trim()
        .to_ascii_lowercase()
        .as_str()
    {
        "nvenc" | "h264_nvenc" | "h264nvenc" => EncoderChoice::H264Nvenc,
        "qsv" | "h264_qsv" | "h264qsv" => EncoderChoice::H264Qsv,
        "amf" | "h264_amf" | "h264amf" => EncoderChoice::H264Amf,
        "libx264" | "x264" => EncoderChoice::Libx264,
        "h264_mf_hw" | "h264mfhw" => EncoderChoice::H264MfHw,
        "h264_mf_sw" | "h264mfsw" => EncoderChoice::H264MfSw,
        "libopenh264" | "openh264" => EncoderChoice::Libopenh264,
        "hevc_nvenc" | "hevcnvenc" => EncoderChoice::HevcNvenc,
        "hevc_qsv" | "hevcqsv" => EncoderChoice::HevcQsv,
        "hevc_amf" | "hevcamf" => EncoderChoice::HevcAmf,
        "libx265" | "x265" | "hevc" | "h265" => EncoderChoice::Libx265,
        _ => EncoderChoice::Auto,
    }
}

fn parse_quality(payload: &FfiExportConfigPayload) -> ExportQuality {
    match payload
        .quality_mode
        .as_deref()
        .unwrap_or("Standard")
        .trim()
        .to_ascii_lowercase()
        .as_str()
    {
        "high" => ExportQuality::High,
        "customcrf" | "custom_crf" => ExportQuality::CustomCrf(payload.custom_crf.unwrap_or(20)),
        "custombitrate" | "custom_bitrate" | "custombitratekbps" => {
            ExportQuality::CustomBitrateKbps(payload.custom_bitrate_kbps.unwrap_or(8000))
        }
        _ => ExportQuality::Standard,
    }
}

fn parse_range(payload: &FfiExportConfigPayload) -> ExportRange {
    let raw = payload
        .range_mode
        .as_deref()
        .or(payload.range.as_deref())
        .unwrap_or("EntireProject");
    if raw.eq_ignore_ascii_case("WorkArea") {
        ExportRange::WorkArea
    } else {
        ExportRange::EntireProject
    }
}

/// Real project audio source reader backed by `WsEngineHandle`'s cached `LongFormAudioEngine`
/// instances (Project Audio + any enabled Video Audio clips). Falls back to deterministic
/// silence ONLY when no audio engine exists for the requested asset ID.
pub struct ProjectExportAudioSources {
    pub(crate) engines: HashMap<String, Arc<Mutex<LongFormAudioEngine>>>,
}

impl AudioSourceReader for ProjectExportAudioSources {
    fn read_stereo_f32(
        &mut self,
        asset_id: &str,
        source_frame: u64,
        out_interleaved: &mut [f32],
    ) -> Result<usize, AudioError> {
        if let Some(audio_arc) = self.engines.get(asset_id) {
            let mut guard = audio_arc.lock().unwrap_or_else(|e| e.into_inner());
            return guard.read_stereo_f32(source_frame, out_interleaved);
        }
        out_interleaved.fill(0.0);
        Ok(out_interleaved.len() / 2)
    }
}

/// Deterministic audio-analysis evaluator for offline export sharing the exact same
/// `evaluate_analysis_bus_state_at` computation as `ws_preview_render_frame`.
pub struct ProjectExportAudioEvaluator {
    clips: Vec<AudioMixClip>,
    engines: HashMap<String, Arc<Mutex<LongFormAudioEngine>>>,
    primary_audio: Option<Arc<Mutex<LongFormAudioEngine>>>,
}

impl ExportAudioFrameEvaluator for ProjectExportAudioEvaluator {
    fn evaluate_at(&mut self, time_us: TimeUs) -> FrameAudioState {
        crate::evaluate_analysis_bus_state_at(
            &self.clips,
            &self.engines,
            self.primary_audio.as_ref(),
            time_us,
        )
    }
}

/// Bundled real audio sources, decoded media provider, and deterministic audio-analysis evaluator
/// constructed from `WsEngineHandle` for offline export and Preview==Export parity verification.
pub struct ExportSceneProviders {
    pub audio_sources: ProjectExportAudioSources,
    pub media_provider: OwnedExportMediaProvider,
    pub audio_evaluator: ProjectExportAudioEvaluator,
}

/// Opens cached `LongFormAudioEngine` instances for all enabled Audio and audio-enabled Video
/// clips in `project_state`. Shared by both live preview mixing (`ws_playback_play`/`seek`)
/// and offline export (`build_export_providers`).
pub(crate) fn open_project_audio_sources(
    handle: &WsEngineHandle,
    project_state: &EngineProjectState,
    project_dir: &str,
) -> (
    ProjectExportAudioSources,
    Option<Arc<Mutex<LongFormAudioEngine>>>,
) {
    let mut referenced_audio_ids: HashSet<String> = HashSet::new();

    if let Some(primary_id) = project_state.primary_audio_asset_id.as_deref() {
        referenced_audio_ids.insert(primary_id.to_owned());
    }

    for track in &project_state.tracks {
        for clip in &track.clips {
            if !clip.enabled {
                continue;
            }
            let Some(asset_id) = clip.asset_id.as_deref() else {
                continue;
            };
            match clip.clip_type {
                TrackType::Audio => {
                    referenced_audio_ids.insert(asset_id.to_owned());
                }
                TrackType::Video => {
                    if clip
                        .video_audio
                        .as_ref()
                        .is_some_and(|va| va.enabled || va.include_in_analysis_mix)
                    {
                        referenced_audio_ids.insert(asset_id.to_owned());
                    }
                }
                _ => {}
            }
        }
    }

    let mut engines: HashMap<String, Arc<Mutex<LongFormAudioEngine>>> = HashMap::new();
    for asset_id in &referenced_audio_ids {
        let Some(asset) = project_state.assets.iter().find(|a| &a.id == asset_id) else {
            continue;
        };
        let resolved = resolve_asset_path(asset, project_dir);
        if let Ok(audio_arc) =
            crate::get_or_open_audio_engine(handle, asset_id, &resolved, project_dir)
        {
            engines.insert(asset_id.clone(), audio_arc);
        }
    }

    let primary_audio = project_state
        .primary_audio_asset_id
        .as_deref()
        .and_then(|id| engines.get(id).cloned());

    (ProjectExportAudioSources { engines }, primary_audio)
}

/// Builds the real audio reader(s), deterministic audio evaluator, and `EngineMediaCache`-backed
/// media provider for a project snapshot on `handle`.
pub fn build_export_providers(
    handle: &WsEngineHandle,
    project_state: &EngineProjectState,
    project_dir: &str,
) -> ExportSceneProviders {
    let (audio_sources, primary_audio) =
        open_project_audio_sources(handle, project_state, project_dir);

    let has_visible_video = project_state.tracks.iter().any(|t| {
        t.is_visible
            && t.clips
                .iter()
                .any(|c| c.enabled && c.clip_type == TrackType::Video)
    });
    let ffmpeg_exe = if has_visible_video {
        crate::ensure_ffmpeg_paths(handle, "ws_export_start")
            .ok()
            .map(|p| p.ffmpeg_exe)
    } else {
        None
    };

    let media_provider = {
        let mut media_guard = handle
            .media_cache
            .lock()
            .unwrap_or_else(|e| e.into_inner());
        media_guard.build_owned_export_provider(project_state, project_dir, ffmpeg_exe)
    };

    let analysis_engines = audio_sources.engines.clone();
    let analysis_clips = AudioMixClip::from_project_state(project_state);

    ExportSceneProviders {
        audio_sources,
        media_provider,
        audio_evaluator: ProjectExportAudioEvaluator {
            clips: analysis_clips,
            engines: analysis_engines,
            primary_audio,
        },
    }
}

fn resolve_auto_encoder(handle: &WsEngineHandle, ffmpeg_exe: &std::path::Path) -> EncoderChoice {
    let cached = {
        let guard = handle
            .last_encoder_probe
            .read()
            .unwrap_or_else(|e| e.into_inner());
        guard.clone()
    };

    let results = match cached {
        Some(r) => r,
        None => {
            let probed = probe_encoders(ffmpeg_exe);
            let mut guard = handle
                .last_encoder_probe
                .write()
                .unwrap_or_else(|e| e.into_inner());
            *guard = Some(probed.clone());
            probed
        }
    };

    match recommend_encoder(&results) {
        Some(r) if r.codec_name == "h264_nvenc" => EncoderChoice::H264Nvenc,
        Some(r) if r.codec_name == "h264_qsv" => EncoderChoice::H264Qsv,
        Some(r) if r.codec_name == "h264_amf" => EncoderChoice::H264Amf,
        Some(r) if r.codec_name == "h264_mf" && r.mode == EncoderMode::Hardware => {
            EncoderChoice::H264MfHw
        }
        Some(r) if r.codec_name == "libx264" => EncoderChoice::Libx264,
        Some(r) if r.codec_name == "h264_mf" && r.mode == EncoderMode::Software => {
            EncoderChoice::H264MfSw
        }
        Some(r) if r.codec_name == "libopenh264" => EncoderChoice::Libopenh264,
        _ => EncoderChoice::Libx264,
    }
}

#[no_mangle]
pub extern "C" fn ws_export_start(
    engine: *mut WsEngineHandle,
    export_config_json_utf8: *const c_char,
    out_job: *mut *mut WsExportJobHandle,
) -> WsStatus {
    catch_ffi_panic("ws_export_start", || {
        clear_last_error();

        if !out_job.is_null() {
            unsafe {
                *out_job = ptr::null_mut();
            }
        }
        if engine.is_null() || export_config_json_utf8.is_null() || out_job.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_export_start",
                "engine, export_config_json_utf8, and out_job must not be null",
            );
        }

        let cfg_str = match unsafe { CStr::from_ptr(export_config_json_utf8) }.to_str() {
            Ok(s) => s,
            Err(err) => {
                return fail(
                    WsStatus::InvalidArgument,
                    "ws_export_start",
                    format!("invalid UTF-8 in export_config_json_utf8: {err}"),
                );
            }
        };

        let payload: FfiExportConfigPayload = match serde_json::from_str(cfg_str) {
            Ok(p) => p,
            Err(err) => {
                return fail(
                    WsStatus::InvalidArgument,
                    "ws_export_start",
                    format!("invalid export config JSON: {err}"),
                );
            }
        };

        let output_path = payload
            .output_mp4_path
            .as_deref()
            .or(payload.output_path.as_deref())
            .unwrap_or("")
            .trim();
        if output_path.is_empty() {
            return fail(
                WsStatus::InvalidArgument,
                "ws_export_start",
                "export config missing outputPath / outputMp4Path",
            );
        }

        let handle = unsafe { &*engine };

        // Ensure FFmpeg is configured or auto-discovered & cached before starting export.
        let ffmpeg_exe = match crate::ensure_ffmpeg_paths(handle, "ws_export_start") {
            Ok(paths) => paths.ffmpeg_exe,
            Err(status) => return status,
        };

        let (project_state, project_dir) = {
            let guard = handle.snapshot.read().unwrap_or_else(|e| e.into_inner());
            match guard.as_ref() {
                Some(snap) => (snap.state.clone(), snap.project_dir.clone()),
                None => {
                    return fail(
                        WsStatus::InvalidArgument,
                        "ws_export_start",
                        "no project snapshot applied; call ws_engine_apply_project_snapshot first",
                    );
                }
            }
        };

        let cache_dir = payload
            .cache_dir
            .as_deref()
            .filter(|s| !s.trim().is_empty())
            .map(PathBuf::from)
            .unwrap_or_else(|| PathBuf::from(&project_dir).join("Cache"));

        let reuse_m4a = payload
            .reuse_temp_m4a_path
            .as_deref()
            .or(payload.reuse_temp_audio_path.as_deref())
            .filter(|s| !s.trim().is_empty())
            .map(PathBuf::from);

        let requested_encoder = parse_encoder(payload.encoder.as_deref());
        let resolved_encoder = if requested_encoder == EncoderChoice::Auto {
            resolve_auto_encoder(handle, &ffmpeg_exe)
        } else {
            requested_encoder
        };

        let export_cfg = ExportConfig {
            job_id: payload.job_id.clone().unwrap_or_else(|| "export".to_owned()),
            range: parse_range(&payload),
            range_start_us: payload.range_start_us.unwrap_or(0),
            range_end_us: payload.range_end_us.unwrap_or(0),
            width: payload.width.unwrap_or(project_state.canvas.width),
            height: payload.height.unwrap_or(project_state.canvas.height),
            fps: payload.fps.unwrap_or(project_state.canvas.fps),
            quality: parse_quality(&payload),
            audio_bitrate: if payload.audio_bitrate_kbps.unwrap_or(192) >= 320 {
                AudioBitrateKbps::Kbps320
            } else {
                AudioBitrateKbps::Kbps192
            },
            encoder: resolved_encoder,
            output_mp4_path: PathBuf::from(output_path),
            cache_dir,
            reuse_temp_m4a_path: reuse_m4a,
        };

        let adapter_mode = {
            handle
                .adapter_pref
                .read()
                .unwrap_or_else(|e| e.into_inner())
                .mode
        };

        let providers = build_export_providers(handle, &project_state, &project_dir);

        let factory = Arc::new(FfmpegProcessFactory::new(ffmpeg_exe));
        let job = match ExportJobHandle::start(
            export_cfg,
            project_state,
            adapter_mode,
            factory,
            providers.audio_sources,
            providers.media_provider,
            providers.audio_evaluator,
        ) {
            Ok(j) => j,
            Err(err) => {
                let status = match err.ws_status_code() {
                    1 => WsStatus::InvalidArgument,
                    9 => WsStatus::GpuAdapter,
                    10 => WsStatus::FfmpegNotFound,
                    11 => WsStatus::FfmpegInvalid,
                    15 => WsStatus::Cancelled,
                    _ => WsStatus::EncoderFailed,
                };
                return fail(status, "ws_export_start", err.to_string());
            }
        };

        emit_log(
            LOG_LEVEL_INFO,
            "ws_export_start",
            &format!("started export job -> {output_path}"),
        );

        unsafe {
            *out_job = Box::into_raw(Box::new(WsExportJobHandle { inner: job }));
        }
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_export_poll_progress(
    job: *mut WsExportJobHandle,
    out_progress: *mut WsExportProgress,
) -> WsStatus {
    catch_ffi_panic("ws_export_poll_progress", || {
        clear_last_error();

        if job.is_null() || out_progress.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_export_poll_progress",
                "job and out_progress must not be null",
            );
        }

        let handle = unsafe { &*job };
        let snap = handle.inner.poll_progress();

        unsafe {
            *out_progress = WsExportProgress {
                state: snap.state as u32,
                encoder_used: snap.encoder_used.abi_code(),
                render_backend: snap.render_backend,
                error_code: snap.error_code,
                frames_rendered: snap.frames_rendered,
                total_frames: snap.total_frames,
                encoded_time_us: snap.encoded_time_us,
                total_duration_us: snap.total_duration_us,
                eta_ms: snap.eta_ms,
                _reserved: 0,
            };
        }

        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_export_cancel(job: *mut WsExportJobHandle) -> WsStatus {
    catch_ffi_panic("ws_export_cancel", || {
        clear_last_error();

        if job.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_export_cancel",
                "job must not be null",
            );
        }

        let handle = unsafe { &*job };
        handle.inner.cancel();
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_export_get_error(
    job: *mut WsExportJobHandle,
    out_json: *mut *mut c_char,
) -> WsStatus {
    catch_ffi_panic("ws_export_get_error", || {
        clear_last_error();

        if !out_json.is_null() {
            unsafe {
                *out_json = ptr::null_mut();
            }
        }
        if job.is_null() || out_json.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_export_get_error",
                "job and out_json must not be null",
            );
        }

        let handle = unsafe { &*job };
        let json = handle.inner.error_json().unwrap_or_else(|| "{}".to_owned());
        let cstr = sanitize_cstring(&json);
        unsafe {
            *out_json = cstr.into_raw();
        }
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_export_destroy(job: *mut WsExportJobHandle) {
    if job.is_null() {
        return;
    }
    let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| unsafe {
        let _ = Box::from_raw(job);
    }));
}
