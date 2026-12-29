pub mod abi;
pub mod export_ffi;
pub mod logging;
mod media_cache;

use std::collections::HashMap;
use std::ffi::{c_char, CStr, CString};
use std::mem::size_of;
use std::path::{Path, PathBuf};
use std::ptr;
use std::sync::{Arc, Mutex, RwLock};
use std::time::Instant;

use serde::Serialize;
use wavestudio_audio::{
    AudioBusKind, AudioCacheConfig, AudioMixClip, CpalMasterClock, LongFormAudioEngine,
    CANONICAL_SAMPLE_RATE,
};
use wavestudio_core::{
    compute_aspect_fitted_rect, AssetType, EffectConfig, EngineProjectState, TimeUs, TrackType,
};
use wavestudio_media::encoder_probe::{probe_encoders, EncoderMode};
use wavestudio_media::ffmpeg_locate::{
    locate_and_validate_ffmpeg, validate_explicit_paths, FfmpegPaths,
};
use wavestudio_media::validator::{classify_media_extension, MediaValidator};
use wavestudio_render::{
    evaluate_bass_pulse_scale, evaluate_beat_flash_alpha, list_dx12_adapters, AdapterMode,
    FrameAudioState, UnifiedCompositor,
};

use abi::{
    AdapterPreference, AppliedProjectSnapshot, PlaybackController, WsEngineConfig, WsEngineHandle,
    WsFrameMetadata, WsLogCallback, WsPlaybackState, WsStatus, BACKEND_DX12_HARDWARE,
    BACKEND_DX12_WARP, BACKEND_PLACEHOLDER, DEFAULT_CHECKPOINT_INTERVAL_SEC,
    DEFAULT_DISK_CACHE_CAP_BYTES, DEFAULT_PCM_LRU_BYTES, DEFAULT_SPECTRUM_LRU_BYTES,
    FRAME_FLAG_BGRA, FRAME_FLAG_MISSING_MEDIA, FRAME_FLAG_PLACEHOLDER, WS_ABI_VERSION,
};
pub use export_ffi::{
    ws_export_cancel, ws_export_destroy, ws_export_get_error, ws_export_poll_progress,
    ws_export_start,
};
use logging::{
    catch_ffi_panic, clear_last_error, emit_log, last_error_ptr, sanitize_cstring, set_last_error,
    set_log_callback, LOG_LEVEL_ERROR, LOG_LEVEL_INFO,
};
use media_cache::{resolve_asset_path, EngineMediaCache};

const MAX_PROJECT_JSON_BYTES: u64 = 64 * 1024 * 1024;
const MAX_ADAPTER_MODE: u32 = 3;

// Spec Section 3.1 studio canvas tokens (Surface.CanvasStage = #0D0E11, Border.Subtle = #262930)
const MATTE_RGBA: [u8; 4] = [0x0D, 0x0E, 0x11, 0xFF];
const MATTE_BGRA: [u8; 4] = [0x11, 0x0E, 0x0D, 0xFF];
const BORDER_RGBA: [u8; 4] = [0x26, 0x29, 0x30, 0xFF];
const BORDER_BGRA: [u8; 4] = [0x30, 0x29, 0x26, 0xFF];

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct EngineCapabilitiesJson {
    abi_version: u32,
    backend: String,
    adapter_name: String,
    device_type: String,
    is_software_fallback: bool,
    preferred_adapter_mode: u32,
    preferred_adapter_name: Option<String>,
    max_texture_dimension_2d: u32,
    snapshot_revision: u64,
    pcm_lru_bytes: u64,
    spectrum_lru_bytes: u64,
    disk_cache_cap_bytes: u64,
    checkpoint_interval_sec: u32,
    ffmpeg_configured: bool,
    ffmpeg_version: Option<String>,
    encoders: Option<Vec<EncoderProbeItemJson>>,
}

/// Exact `snake_case` schema matching `WaveStudio.Engine.Interop.GpuAdapterDto` (`NativeDtos.cs`).
#[derive(Debug, Serialize)]
struct GpuAdapterDtoJson {
    adapter_name: String,
    vendor_id: u32,
    device_type: String,
    is_software_fallback: bool,
    max_texture_dimension_2d: u32,
    backend: String,
    dedicated_video_memory_bytes: u64,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct EncoderProbeItemJson {
    name: String,
    mode: &'static str,
    is_hardware: bool,
    available: bool,
    reason: Option<String>,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct EncoderProbeReportJson {
    ffmpeg_version: Option<String>,
    encoders: Vec<EncoderProbeItemJson>,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct MediaProbeDtoJson {
    exists: bool,
    readable: bool,
    category_match: bool,
    media_type: Option<&'static str>,
    duration_us: Option<TimeUs>,
    width: Option<u32>,
    height: Option<u32>,
    codec_summary: Option<String>,
    error_message: Option<String>,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct AudioAnalysisSummaryJson {
    asset_id: String,
    is_complete: bool,
    analyzed_us: TimeUs,
    total_duration_us: TimeUs,
    peak_min: Vec<f32>,
    peak_max: Vec<f32>,
    beat_timestamps_us: Vec<TimeUs>,
    bass_energy: Vec<f32>,
    mid_energy: Vec<f32>,
    treble_energy: Vec<f32>,
}

fn fail(status: WsStatus, target: &str, message: impl Into<String>) -> WsStatus {
    let msg = message.into();
    set_last_error(&msg);
    emit_log(LOG_LEVEL_ERROR, target, &msg);
    status
}

fn asset_type_str(t: AssetType) -> &'static str {
    match t {
        AssetType::Audio => "Audio",
        AssetType::Image => "Image",
        AssetType::Gif => "Gif",
        AssetType::Video => "Video",
    }
}

fn parse_expected_asset_type(raw: &str) -> Option<AssetType> {
    match raw.trim().to_ascii_lowercase().as_str() {
        "audio" => Some(AssetType::Audio),
        "image" => Some(AssetType::Image),
        "gif" => Some(AssetType::Gif),
        "video" => Some(AssetType::Video),
        _ => None,
    }
}

fn has_active_visual_or_effect_clip(state: &EngineProjectState, time_us: TimeUs) -> bool {
    state.tracks.iter().any(|track| {
        track.is_visible
            && track.track_type != TrackType::Audio
            && track.clips.iter().any(|c| c.is_active_at(time_us))
    })
}

fn render_studio_matte_frame(
    width: u32,
    height: u32,
    canvas_w: u32,
    canvas_h: u32,
    do_bgra: bool,
    out: &mut [u8],
) {
    let matte = if do_bgra { MATTE_BGRA } else { MATTE_RGBA };
    let border = if do_bgra { BORDER_BGRA } else { BORDER_RGBA };

    for px in out.chunks_exact_mut(4) {
        px.copy_from_slice(&matte);
    }

    let (rx, ry, rw, rh) = compute_aspect_fitted_rect(canvas_w, canvas_h, width, height);
    if rw == 0 || rh == 0 {
        return;
    }

    let stride = (width as usize) * 4;
    let x0 = rx as usize;
    let y0 = ry as usize;
    let x1 = (rx + rw - 1) as usize;
    let y1 = (ry + rh - 1) as usize;

    for row_y in [y0, y1] {
        let row_start = row_y * stride + x0 * 4;
        let row_end = row_y * stride + (x1 + 1) * 4;
        for px in out[row_start..row_end].chunks_exact_mut(4) {
            px.copy_from_slice(&border);
        }
    }

    for row_y in y0..=y1 {
        let left_off = row_y * stride + x0 * 4;
        out[left_off..left_off + 4].copy_from_slice(&border);
        let right_off = row_y * stride + x1 * 4;
        out[right_off..right_off + 4].copy_from_slice(&border);
    }
}

pub(crate) fn get_or_open_audio_engine(
    handle: &WsEngineHandle,
    asset_id: &str,
    asset_path: &Path,
    project_dir: &str,
) -> Result<Arc<Mutex<LongFormAudioEngine>>, WsStatus> {
    let key = format!("{asset_id}|{}", asset_path.display());
    {
        let map = handle
            .audio_engines
            .lock()
            .unwrap_or_else(|e| e.into_inner());
        if let Some(existing) = map.get(&key) {
            return Ok(Arc::clone(existing));
        }
    }

    if !asset_path.is_file() {
        return Err(WsStatus::MediaNotFound);
    }

    let cache_dir = if project_dir.trim().is_empty() {
        std::env::temp_dir().join("wavestudio_audio_cache")
    } else {
        PathBuf::from(project_dir).join("Cache")
    };

    let cfg = AudioCacheConfig {
        pcm_lru_bytes: handle.pcm_lru_bytes as usize,
        spectrum_lru_bytes: handle.spectrum_lru_bytes as usize,
        disk_cache_cap_bytes: handle.disk_cache_cap_bytes,
        checkpoint_interval_sec: handle.checkpoint_interval_sec,
        ..AudioCacheConfig::default()
    };

    let engine = LongFormAudioEngine::open(asset_path, &cache_dir, cfg).map_err(|e| {
        set_last_error(format!("failed to open audio asset '{asset_id}': {e}"));
        WsStatus::MediaDecode
    })?;
    let shared = Arc::new(Mutex::new(engine));

    let mut map = handle
        .audio_engines
        .lock()
        .unwrap_or_else(|e| e.into_inner());
    map.insert(key, Arc::clone(&shared));
    Ok(shared)
}

/// Single deterministic audio-analysis evaluator shared by BOTH `ws_preview_render_frame`
/// and `export_ffi::ProjectExportAudioEvaluator` to guarantee `Preview(T) == Export(T)`.
pub(crate) fn evaluate_audio_engine_state_at(
    audio_engine: &mut LongFormAudioEngine,
    time_us: TimeUs,
) -> FrameAudioState {
    let bands = audio_engine.evaluate_bands_at(time_us);
    let spectrum_bins = audio_engine
        .spectrum_bins_smoothed_at(time_us, 16)
        .unwrap_or([0.0; 128]);
    // Read a full ~21 ms (1024-frame) stereo window downsampled into 128 Hann-tapered points
    // so Waveform renders a smooth, musical studio curve instead of chaotic 2.6 ms raw PCM jitter.
    let mut pcm_stereo = vec![0.0f32; 2048];
    let read = audio_engine
        .seek_and_read(time_us, &mut pcm_stereo)
        .unwrap_or(0);
    let mut raw_wave = [0.0f32; 128];
    if read > 0 {
        let stride = (read as f32) / 128.0;
        for (i, slot) in raw_wave.iter_mut().enumerate() {
            let start = ((i as f32) * stride).floor() as usize;
            let end = ((((i + 1) as f32) * stride).ceil() as usize).clamp(start + 1, read);
            let mut sum = 0.0f32;
            for f in start..end {
                sum += 0.5 * (pcm_stereo[f * 2] + pcm_stereo[f * 2 + 1]);
            }
            let avg = sum / ((end - start) as f32);
            let hann = 0.5 * (1.0 - (std::f32::consts::TAU * (i as f32) / 127.0).cos());
            *slot = (avg * hann).clamp(-1.0, 1.0);
        }
    }
    let mut waveform_samples = [0.0f32; 128];
    for i in 0..128usize {
        let prev = raw_wave[i.saturating_sub(1)];
        let cur = raw_wave[i];
        let next = raw_wave[(i + 1).min(127)];
        waveform_samples[i] = (0.22 * prev + 0.56 * cur + 0.22 * next).clamp(-1.0, 1.0);
    }
    let beats = audio_engine.beat_timestamps_us().to_vec();
    FrameAudioState {
        bass: bands.bass,
        mid: bands.mid,
        treble: bands.treble,
        spectrum_bins,
        waveform_samples,
        beat_timestamps_us: beats,
    }
}

/// Evaluates the deterministic Dual Audio Bus (`AudioBusKind::Analysis`) at `time_us` across
/// all active Audio clips AND Video clips with `video_audio_enabled && include_in_analysis_mix`.
/// Shared by BOTH `ws_preview_render_frame` and `export_ffi::ProjectExportAudioEvaluator` so
/// `Preview(T) == Export(T)` holds identically even when reacting to Video Background audio.
pub(crate) fn evaluate_analysis_bus_state_at(
    clips: &[AudioMixClip],
    engines: &HashMap<String, Arc<Mutex<LongFormAudioEngine>>>,
    primary_fallback: Option<&Arc<Mutex<LongFormAudioEngine>>>,
    time_us: TimeUs,
) -> FrameAudioState {
    let mut combined = FrameAudioState::default();
    let mut any_clip_contributed = false;

    for clip in clips {
        if !clip.is_active_on_bus(AudioBusKind::Analysis) {
            continue;
        }
        if time_us < clip.start_us || time_us >= clip.start_us.saturating_add(clip.duration_us) {
            continue;
        }
        let Some(audio_arc) = engines.get(&clip.asset_id) else {
            continue;
        };
        let Some(src_time_us) = wavestudio_core::compute_source_time_us(
            time_us,
            clip.start_us,
            clip.duration_us,
            clip.source_in_us,
            clip.source_out_us,
            clip.playback_speed,
            clip.end_behavior,
        ) else {
            continue;
        };

        let part = {
            let mut guard = audio_arc.lock().unwrap_or_else(|e| e.into_inner());
            evaluate_audio_engine_state_at(&mut guard, src_time_us)
        };
        let gain = clip.volume.clamp(0.0, 2.0);
        combined.bass = (combined.bass + part.bass * gain).clamp(0.0, 1.0);
        combined.mid = (combined.mid + part.mid * gain).clamp(0.0, 1.0);
        combined.treble = (combined.treble + part.treble * gain).clamp(0.0, 1.0);
        for i in 0..128 {
            combined.spectrum_bins[i] =
                (combined.spectrum_bins[i] + part.spectrum_bins[i] * gain).clamp(0.0, 1.0);
            combined.waveform_samples[i] =
                (combined.waveform_samples[i] + part.waveform_samples[i] * gain).clamp(-1.0, 1.0);
        }
        if combined.beat_timestamps_us.is_empty() && !part.beat_timestamps_us.is_empty() {
            let offset = clip.start_us.saturating_sub(clip.source_in_us);
            combined.beat_timestamps_us = part
                .beat_timestamps_us
                .into_iter()
                .map(|b| b.saturating_add(offset))
                .collect();
        }
        any_clip_contributed = true;
    }

    if any_clip_contributed {
        return combined;
    }

    if let Some(audio_arc) = primary_fallback {
        let mut guard = audio_arc.lock().unwrap_or_else(|e| e.into_inner());
        return evaluate_audio_engine_state_at(&mut guard, time_us);
    }

    FrameAudioState::default()
}

fn evaluate_frame_audio_state(
    handle: &WsEngineHandle,
    state: &EngineProjectState,
    project_dir: &str,
    time_us: TimeUs,
) -> FrameAudioState {
    let clips = AudioMixClip::from_project_state(state);
    let (sources, primary_audio) = export_ffi::open_project_audio_sources(handle, state, project_dir);
    evaluate_analysis_bus_state_at(&clips, &sources.engines, primary_audio.as_ref(), time_us)
}

fn ensure_compositor<'a>(
    guard: &'a mut std::sync::MutexGuard<'_, Option<UnifiedCompositor>>,
    mode: AdapterMode,
    target: &str,
) -> Result<&'a mut UnifiedCompositor, (WsStatus, String)> {
    if guard.is_none() {
        let comp = UnifiedCompositor::new(mode)
            .or_else(|_| UnifiedCompositor::new(AdapterMode::WarpSoftware))
            .map_err(|e| (WsStatus::GpuAdapter, e.to_string()))?;
        let caps = comp.capabilities();
        emit_log(
            LOG_LEVEL_INFO,
            target,
            &format!(
                "initialized DX12 compositor: adapter='{}', device_type={}, software_fallback={}, max_tex_2d={}",
                caps.adapter_name,
                caps.device_type,
                caps.is_software_fallback,
                caps.max_texture_dimension_2d
            ),
        );
        **guard = Some(comp);
    }
    Ok(guard.as_mut().expect("compositor initialized above"))
}

// ============================================================================
// 1. Versioning, Logging & Diagnostics
// ============================================================================

#[no_mangle]
pub extern "C" fn ws_get_abi_version() -> u32 {
    WS_ABI_VERSION
}

#[no_mangle]
pub extern "C" fn ws_set_log_callback(cb: Option<WsLogCallback>) -> WsStatus {
    catch_ffi_panic("ws_set_log_callback", || {
        clear_last_error();
        set_log_callback(cb);
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_get_last_error() -> *const c_char {
    last_error_ptr()
}

#[no_mangle]
pub extern "C" fn ws_free_string(ptr: *mut c_char) {
    if ptr.is_null() {
        return;
    }
    let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| unsafe {
        let _ = CString::from_raw(ptr);
    }));
}

// ============================================================================
// 2. Engine Lifecycle, Adapters, Capabilities, & FFmpeg
// ============================================================================

#[no_mangle]
pub extern "C" fn ws_engine_create(
    cfg: *const WsEngineConfig,
    out_engine: *mut *mut WsEngineHandle,
) -> WsStatus {
    catch_ffi_panic("ws_engine_create", || {
        clear_last_error();

        if out_engine.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_engine_create",
                "out_engine pointer must not be null",
            );
        }
        unsafe {
            *out_engine = ptr::null_mut();
        }

        if cfg.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_engine_create",
                "cfg pointer must not be null",
            );
        }

        let config = unsafe { *cfg };
        if config.abi_version != WS_ABI_VERSION {
            return fail(
                WsStatus::AbiMismatch,
                "ws_engine_create",
                format!(
                    "ABI version mismatch: expected {WS_ABI_VERSION}, got {}",
                    config.abi_version
                ),
            );
        }

        let expected_size = size_of::<WsEngineConfig>() as u32;
        if config.struct_size != expected_size {
            return fail(
                WsStatus::InvalidArgument,
                "ws_engine_create",
                format!(
                    "WsEngineConfig struct_size mismatch: expected {expected_size}, got {}",
                    config.struct_size
                ),
            );
        }

        let Some(adapter_mode) = AdapterMode::from_u32(config.preferred_adapter_mode) else {
            return fail(
                WsStatus::InvalidArgument,
                "ws_engine_create",
                format!(
                    "invalid preferred_adapter_mode: {} (expected 0..={MAX_ADAPTER_MODE})",
                    config.preferred_adapter_mode
                ),
            );
        };

        // Lazy GPU initialization invariant (Prototype A/B): NEVER eagerly construct DX12 devices here.
        let handle = WsEngineHandle {
            pcm_lru_bytes: if config.pcm_lru_bytes == 0 {
                DEFAULT_PCM_LRU_BYTES
            } else {
                config.pcm_lru_bytes
            },
            spectrum_lru_bytes: if config.spectrum_lru_bytes == 0 {
                DEFAULT_SPECTRUM_LRU_BYTES
            } else {
                config.spectrum_lru_bytes
            },
            disk_cache_cap_bytes: if config.disk_cache_cap_bytes == 0 {
                DEFAULT_DISK_CACHE_CAP_BYTES
            } else {
                config.disk_cache_cap_bytes
            },
            checkpoint_interval_sec: if config.checkpoint_interval_sec == 0 {
                DEFAULT_CHECKPOINT_INTERVAL_SEC
            } else {
                config.checkpoint_interval_sec
            },
            adapter_pref: RwLock::new(AdapterPreference {
                mode: adapter_mode,
                preferred_name: None,
            }),
            snapshot: RwLock::new(None),
            ffmpeg_paths: RwLock::new(None),
            last_encoder_probe: RwLock::new(None),
            audio_engines: Mutex::new(HashMap::new()),
            media_cache: Mutex::new(EngineMediaCache::default()),
            playback: Mutex::new(PlaybackController::default()),
            compositor: Mutex::new(None),
        };

        emit_log(
            LOG_LEVEL_INFO,
            "ws_engine_create",
            &format!(
                "engine created (pcm_lru={}, spectrum_lru={}, disk_cap={}, checkpoint_sec={}, adapter_mode={})",
                handle.pcm_lru_bytes,
                handle.spectrum_lru_bytes,
                handle.disk_cache_cap_bytes,
                handle.checkpoint_interval_sec,
                config.preferred_adapter_mode
            ),
        );

        unsafe {
            *out_engine = Box::into_raw(Box::new(handle));
        }
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_engine_destroy(engine: *mut WsEngineHandle) {
    if engine.is_null() {
        return;
    }
    let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| unsafe {
        let _ = Box::from_raw(engine);
    }));
}

#[no_mangle]
pub extern "C" fn ws_engine_list_adapters(out_json: *mut *mut c_char) -> WsStatus {
    catch_ffi_panic("ws_engine_list_adapters", || {
        clear_last_error();

        if out_json.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_engine_list_adapters",
                "out_json pointer must not be null",
            );
        }
        unsafe {
            *out_json = ptr::null_mut();
        }

        let adapters: Vec<GpuAdapterDtoJson> = list_dx12_adapters()
            .into_iter()
            .map(|c| GpuAdapterDtoJson {
                adapter_name: c.adapter_name,
                vendor_id: c.vendor_id,
                device_type: c.device_type,
                is_software_fallback: c.is_software_fallback,
                max_texture_dimension_2d: c.max_texture_dimension_2d,
                backend: c.backend,
                dedicated_video_memory_bytes: 0,
            })
            .collect();

        let json = match serde_json::to_string(&adapters) {
            Ok(s) => s,
            Err(err) => {
                return fail(
                    WsStatus::GpuAdapter,
                    "ws_engine_list_adapters",
                    format!("failed to serialize DX12 adapter list: {err}"),
                );
            }
        };

        let cstr = sanitize_cstring(&json);
        unsafe {
            *out_json = cstr.into_raw();
        }
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_engine_set_adapter_preference(
    engine: *mut WsEngineHandle,
    adapter_mode: u32,
    adapter_name_utf8: *const c_char,
) -> WsStatus {
    catch_ffi_panic("ws_engine_set_adapter_preference", || {
        clear_last_error();

        if engine.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_engine_set_adapter_preference",
                "engine must not be null",
            );
        }

        let Some(mode) = AdapterMode::from_u32(adapter_mode) else {
            return fail(
                WsStatus::InvalidArgument,
                "ws_engine_set_adapter_preference",
                format!("invalid adapter_mode: {adapter_mode} (expected 0..={MAX_ADAPTER_MODE})"),
            );
        };

        let preferred_name = if adapter_name_utf8.is_null() {
            None
        } else {
            match unsafe { CStr::from_ptr(adapter_name_utf8) }.to_str() {
                Ok(s) if !s.trim().is_empty() => Some(s.trim().to_owned()),
                Ok(_) => None,
                Err(err) => {
                    return fail(
                        WsStatus::InvalidArgument,
                        "ws_engine_set_adapter_preference",
                        format!("invalid UTF-8 in adapter_name_utf8: {err}"),
                    );
                }
            }
        };

        let handle = unsafe { &*engine };
        {
            let mut pref = handle
                .adapter_pref
                .write()
                .unwrap_or_else(|e| e.into_inner());
            pref.mode = mode;
            pref.preferred_name = preferred_name;
        }
        // Reset lazy compositor so next frame initializes using the updated adapter preference.
        {
            let mut comp = handle.compositor.lock().unwrap_or_else(|e| e.into_inner());
            *comp = None;
        }

        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_engine_get_capabilities(
    engine: *mut WsEngineHandle,
    out_json: *mut *mut c_char,
) -> WsStatus {
    catch_ffi_panic("ws_engine_get_capabilities", || {
        clear_last_error();

        if !out_json.is_null() {
            unsafe {
                *out_json = ptr::null_mut();
            }
        }
        if engine.is_null() || out_json.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_engine_get_capabilities",
                "engine and out_json must not be null",
            );
        }

        let handle = unsafe { &*engine };
        let snapshot_revision = {
            let guard = handle.snapshot.read().unwrap_or_else(|e| e.into_inner());
            guard.as_ref().map_or(0, |s| s.revision)
        };
        let (pref_mode, pref_name) = {
            let guard = handle
                .adapter_pref
                .read()
                .unwrap_or_else(|e| e.into_inner());
            (guard.mode, guard.preferred_name.clone())
        };

        // Read active compositor capabilities if initialized; otherwise enumerate adapters without
        // eagerly constructing a DX12 device (preserving lazy GPU init invariant).
        let active_caps = {
            let comp_guard = handle.compositor.lock().unwrap_or_else(|e| e.into_inner());
            comp_guard.as_ref().map(|c| c.capabilities().clone())
        };

        let selected_caps = active_caps.or_else(|| {
            let adapters = list_dx12_adapters();
            match pref_mode {
                AdapterMode::WarpSoftware => {
                    adapters.into_iter().find(|a| a.is_software_fallback)
                }
                AdapterMode::DiscreteGpu => adapters
                    .into_iter()
                    .find(|a| a.device_type == "DiscreteGpu"),
                AdapterMode::IntegratedGpu => adapters
                    .into_iter()
                    .find(|a| a.device_type == "IntegratedGpu"),
                AdapterMode::Auto => adapters.into_iter().next(),
            }
        });

        let (backend, adapter_name, device_type, is_software_fallback, max_tex_2d) =
            match selected_caps {
                Some(c) => (
                    c.backend,
                    c.adapter_name,
                    c.device_type,
                    c.is_software_fallback,
                    c.max_texture_dimension_2d,
                ),
                None => (
                    "SoftwarePlaceholder".to_owned(),
                    "WaveStudio Software Fallback".to_owned(),
                    "Cpu".to_owned(),
                    true,
                    8192,
                ),
            };

        let (ffmpeg_configured, ffmpeg_version) = {
            let guard = handle
                .ffmpeg_paths
                .read()
                .unwrap_or_else(|e| e.into_inner());
            match guard.as_ref() {
                Some(p) => (true, Some(p.ffmpeg_version.to_string())),
                None => (false, None),
            }
        };

        let encoders = {
            let guard = handle
                .last_encoder_probe
                .read()
                .unwrap_or_else(|e| e.into_inner());
            guard.as_ref().map(|list| {
                list.iter()
                    .map(|item| EncoderProbeItemJson {
                        name: item.codec_name.clone(),
                        mode: match item.mode {
                            EncoderMode::Hardware => "Hardware",
                            EncoderMode::Software => "Software",
                        },
                        is_hardware: item.mode == EncoderMode::Hardware,
                        available: item.available,
                        reason: item.failure_reason.clone(),
                    })
                    .collect()
            })
        };

        let caps = EngineCapabilitiesJson {
            abi_version: WS_ABI_VERSION,
            backend,
            adapter_name,
            device_type,
            is_software_fallback,
            preferred_adapter_mode: pref_mode as u32,
            preferred_adapter_name: pref_name,
            max_texture_dimension_2d: max_tex_2d,
            snapshot_revision,
            pcm_lru_bytes: handle.pcm_lru_bytes,
            spectrum_lru_bytes: handle.spectrum_lru_bytes,
            disk_cache_cap_bytes: handle.disk_cache_cap_bytes,
            checkpoint_interval_sec: handle.checkpoint_interval_sec,
            ffmpeg_configured,
            ffmpeg_version,
            encoders,
        };

        let json = match serde_json::to_string(&caps) {
            Ok(s) => s,
            Err(err) => {
                return fail(
                    WsStatus::GpuAdapter,
                    "ws_engine_get_capabilities",
                    format!("failed to serialize engine capabilities: {err}"),
                );
            }
        };

        let cstr = sanitize_cstring(&json);
        unsafe {
            *out_json = cstr.into_raw();
        }
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_engine_set_ffmpeg_paths(
    engine: *mut WsEngineHandle,
    ffmpeg_exe_utf8: *const c_char,
    ffprobe_exe_utf8: *const c_char,
) -> WsStatus {
    catch_ffi_panic("ws_engine_set_ffmpeg_paths", || {
        clear_last_error();

        if engine.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_engine_set_ffmpeg_paths",
                "engine must not be null",
            );
        }

        let ffmpeg_str = if ffmpeg_exe_utf8.is_null() {
            ""
        } else {
            match unsafe { CStr::from_ptr(ffmpeg_exe_utf8) }.to_str() {
                Ok(s) => s.trim(),
                Err(err) => {
                    return fail(
                        WsStatus::InvalidArgument,
                        "ws_engine_set_ffmpeg_paths",
                        format!("invalid UTF-8 in ffmpeg_exe_utf8: {err}"),
                    );
                }
            }
        };

        let ffprobe_str = if ffprobe_exe_utf8.is_null() {
            ""
        } else {
            match unsafe { CStr::from_ptr(ffprobe_exe_utf8) }.to_str() {
                Ok(s) => s.trim(),
                Err(err) => {
                    return fail(
                        WsStatus::InvalidArgument,
                        "ws_engine_set_ffmpeg_paths",
                        format!("invalid UTF-8 in ffprobe_exe_utf8: {err}"),
                    );
                }
            }
        };

        let handle = unsafe { &*engine };

        // Clearing configured paths is allowed (returns Ok and falls back to auto-discovery).
        if ffmpeg_str.is_empty() && ffprobe_str.is_empty() {
            let mut guard = handle
                .ffmpeg_paths
                .write()
                .unwrap_or_else(|e| e.into_inner());
            *guard = None;
            return WsStatus::Ok;
        }

        let ff_path = PathBuf::from(ffmpeg_str);
        let fp_path = if ffprobe_str.is_empty() {
            ff_path
                .parent()
                .map(|p| p.join(if cfg!(windows) { "ffprobe.exe" } else { "ffprobe" }))
                .unwrap_or_else(|| PathBuf::from("ffprobe.exe"))
        } else {
            PathBuf::from(ffprobe_str)
        };

        let validated = if ff_path.is_dir() {
            locate_and_validate_ffmpeg(Some(&ff_path))
        } else {
            validate_explicit_paths(&ff_path, &fp_path)
        };

        match validated {
            Ok(paths) => {
                emit_log(
                    LOG_LEVEL_INFO,
                    "ws_engine_set_ffmpeg_paths",
                    &format!("configured FFmpeg {}", paths.ffmpeg_version),
                );
                let mut guard = handle
                    .ffmpeg_paths
                    .write()
                    .unwrap_or_else(|e| e.into_inner());
                *guard = Some(paths);
                WsStatus::Ok
            }
            Err(err) => {
                let status = match err.ws_status_code() {
                    10 => WsStatus::FfmpegNotFound,
                    11 => WsStatus::FfmpegInvalid,
                    _ => WsStatus::FfmpegInvalid,
                };
                fail(status, "ws_engine_set_ffmpeg_paths", err.to_string())
            }
        }
    })
}

/// Returns configured FFmpeg paths or lazily discovers & caches bundled/env FFmpeg paths.
pub(crate) fn ensure_ffmpeg_paths(
    handle: &WsEngineHandle,
    target: &str,
) -> Result<FfmpegPaths, WsStatus> {
    {
        let guard = handle
            .ffmpeg_paths
            .read()
            .unwrap_or_else(|e| e.into_inner());
        if let Some(ref p) = *guard {
            return Ok(p.clone());
        }
    }

    match locate_and_validate_ffmpeg(None) {
        Ok(paths) => {
            let mut guard = handle
                .ffmpeg_paths
                .write()
                .unwrap_or_else(|e| e.into_inner());
            *guard = Some(paths.clone());
            Ok(paths)
        }
        Err(err) => {
            let status = match err.ws_status_code() {
                10 => WsStatus::FfmpegNotFound,
                11 => WsStatus::FfmpegInvalid,
                _ => WsStatus::FfmpegNotFound,
            };
            Err(fail(status, target, err.to_string()))
        }
    }
}

#[no_mangle]
pub extern "C" fn ws_engine_probe_encoders(
    engine: *mut WsEngineHandle,
    out_json: *mut *mut c_char,
) -> WsStatus {
    catch_ffi_panic("ws_engine_probe_encoders", || {
        clear_last_error();

        if !out_json.is_null() {
            unsafe {
                *out_json = ptr::null_mut();
            }
        }
        if engine.is_null() || out_json.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_engine_probe_encoders",
                "engine and out_json must not be null",
            );
        }

        let handle = unsafe { &*engine };
        let resolved = match ensure_ffmpeg_paths(handle, "ws_engine_probe_encoders") {
            Ok(p) => p,
            Err(status) => return status,
        };

        let results = probe_encoders(&resolved.ffmpeg_exe);
        {
            let mut cache = handle
                .last_encoder_probe
                .write()
                .unwrap_or_else(|e| e.into_inner());
            *cache = Some(results.clone());
        }

        let report = EncoderProbeReportJson {
            ffmpeg_version: Some(resolved.ffmpeg_version.to_string()),
            encoders: results
                .into_iter()
                .map(|r| EncoderProbeItemJson {
                    name: r.codec_name,
                    mode: match r.mode {
                        EncoderMode::Hardware => "Hardware",
                        EncoderMode::Software => "Software",
                    },
                    is_hardware: r.mode == EncoderMode::Hardware,
                    available: r.available,
                    reason: r.failure_reason,
                })
                .collect(),
        };

        let json = match serde_json::to_string(&report) {
            Ok(s) => s,
            Err(err) => {
                return fail(
                    WsStatus::EncoderFailed,
                    "ws_engine_probe_encoders",
                    format!("failed to serialize encoder probe report: {err}"),
                );
            }
        };

        let cstr = sanitize_cstring(&json);
        unsafe {
            *out_json = cstr.into_raw();
        }
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_engine_probe_media(
    engine: *mut WsEngineHandle,
    file_path_utf8: *const c_char,
    expected_category_utf8: *const c_char,
    out_json: *mut *mut c_char,
) -> WsStatus {
    catch_ffi_panic("ws_engine_probe_media", || {
        clear_last_error();

        if !out_json.is_null() {
            unsafe {
                *out_json = ptr::null_mut();
            }
        }
        if engine.is_null() || file_path_utf8.is_null() || out_json.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_engine_probe_media",
                "engine, file_path_utf8, and out_json must not be null",
            );
        }

        let file_path_str = match unsafe { CStr::from_ptr(file_path_utf8) }.to_str() {
            Ok(s) => s,
            Err(err) => {
                return fail(
                    WsStatus::InvalidArgument,
                    "ws_engine_probe_media",
                    format!("invalid UTF-8 in file_path_utf8: {err}"),
                );
            }
        };

        let expected_type = if expected_category_utf8.is_null() {
            None
        } else {
            match unsafe { CStr::from_ptr(expected_category_utf8) }.to_str() {
                Ok(s) if !s.trim().is_empty() => parse_expected_asset_type(s),
                Ok(_) => None,
                Err(err) => {
                    return fail(
                        WsStatus::InvalidArgument,
                        "ws_engine_probe_media",
                        format!("invalid UTF-8 in expected_category_utf8: {err}"),
                    );
                }
            }
        };

        let handle = unsafe { &*engine };
        let path = Path::new(file_path_str);
        let exists = path.is_file();
        let detected = classify_media_extension(path);

        let ffprobe_exe = {
            let guard = handle
                .ffmpeg_paths
                .read()
                .unwrap_or_else(|e| e.into_inner());
            guard.as_ref().map(|p| p.ffprobe_exe.clone())
        }
        .or_else(|| {
            if detected == Some(AssetType::Video) {
                ensure_ffmpeg_paths(handle, "ws_engine_probe_media")
                    .ok()
                    .map(|p| p.ffprobe_exe)
            } else {
                None
            }
        });

        let (status, dto) = match MediaValidator::validate(
            path,
            expected_type,
            ffprobe_exe.as_deref(),
            None,
        ) {
            Ok(info) => (
                WsStatus::Ok,
                MediaProbeDtoJson {
                    exists: true,
                    readable: true,
                    category_match: true,
                    media_type: Some(asset_type_str(info.asset_type)),
                    duration_us: info.duration_us,
                    width: info.width,
                    height: info.height,
                    codec_summary: info.codec_summary,
                    error_message: None,
                },
            ),
            Err(err) => {
                let st = match err.ws_status_code() {
                    6 => WsStatus::MediaNotFound,
                    10 => WsStatus::FfmpegNotFound,
                    11 => WsStatus::FfmpegInvalid,
                    _ => WsStatus::MediaDecode,
                };
                let category_match = match (expected_type, detected) {
                    (Some(exp), Some(det)) => exp == det,
                    (None, Some(_)) => true,
                    _ => false,
                };
                let msg = err.to_string();
                set_last_error(&msg);
                (
                    st,
                    MediaProbeDtoJson {
                        exists,
                        readable: exists && !matches!(st, WsStatus::MediaNotFound),
                        category_match,
                        media_type: detected.map(asset_type_str),
                        duration_us: None,
                        width: None,
                        height: None,
                        codec_summary: None,
                        error_message: Some(msg),
                    },
                )
            }
        };

        if let Ok(json) = serde_json::to_string(&dto) {
            let cstr = sanitize_cstring(&json);
            unsafe {
                *out_json = cstr.into_raw();
            }
        }
        status
    })
}

// ============================================================================
// 3. Project State & Audio Analysis Summary
// ============================================================================

#[no_mangle]
pub extern "C" fn ws_engine_apply_project_snapshot(
    engine: *mut WsEngineHandle,
    revision: u64,
    project_json_utf8: *const c_char,
    json_len_bytes: u64,
    project_dir_utf8: *const c_char,
) -> WsStatus {
    catch_ffi_panic("ws_engine_apply_project_snapshot", || {
        clear_last_error();

        if engine.is_null() || project_json_utf8.is_null() || project_dir_utf8.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_engine_apply_project_snapshot",
                "engine, project_json_utf8, and project_dir_utf8 must not be null",
            );
        }

        if json_len_bytes == 0 {
            return fail(
                WsStatus::ProjectParse,
                "ws_engine_apply_project_snapshot",
                "project_json_utf8 length must be greater than zero",
            );
        }

        if json_len_bytes > MAX_PROJECT_JSON_BYTES {
            return fail(
                WsStatus::InvalidArgument,
                "ws_engine_apply_project_snapshot",
                format!(
                    "project JSON payload too large: {json_len_bytes} bytes (max {MAX_PROJECT_JSON_BYTES})"
                ),
            );
        }

        let json_bytes = unsafe {
            std::slice::from_raw_parts(project_json_utf8 as *const u8, json_len_bytes as usize)
        };
        let json_str = match std::str::from_utf8(json_bytes) {
            Ok(s) => s,
            Err(err) => {
                return fail(
                    WsStatus::ProjectParse,
                    "ws_engine_apply_project_snapshot",
                    format!("invalid UTF-8 in project_json_utf8: {err}"),
                );
            }
        };

        let project_dir = match unsafe { CStr::from_ptr(project_dir_utf8) }.to_str() {
            Ok(s) => s.to_owned(),
            Err(err) => {
                return fail(
                    WsStatus::ProjectParse,
                    "ws_engine_apply_project_snapshot",
                    format!("invalid UTF-8 in project_dir_utf8: {err}"),
                );
            }
        };

        let state = match EngineProjectState::from_json_str(json_str) {
            Ok(s) => s,
            Err(err) => {
                let status = WsStatus::from(&err);
                return fail(status, "ws_engine_apply_project_snapshot", err.to_string());
            }
        };

        let handle = unsafe { &*engine };
        let track_count = state.tracks.len();
        let canvas_w = state.canvas.width;
        let canvas_h = state.canvas.height;
        let canvas_fps = state.canvas.fps;

        {
            let mut guard = handle
                .snapshot
                .write()
                .unwrap_or_else(|poisoned| poisoned.into_inner());
            *guard = Some(AppliedProjectSnapshot {
                revision,
                state,
                project_dir,
            });
        }

        emit_log(
            LOG_LEVEL_INFO,
            "ws_engine_apply_project_snapshot",
            &format!(
                "applied project snapshot rev={revision} ({canvas_w}x{canvas_h}@{canvas_fps}fps, tracks={track_count})"
            ),
        );

        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_engine_get_audio_analysis_summary(
    engine: *mut WsEngineHandle,
    asset_id_utf8: *const c_char,
    peak_bucket_count: i32,
    out_json: *mut *mut c_char,
) -> WsStatus {
    catch_ffi_panic("ws_engine_get_audio_analysis_summary", || {
        clear_last_error();

        if !out_json.is_null() {
            unsafe {
                *out_json = ptr::null_mut();
            }
        }
        if engine.is_null() || asset_id_utf8.is_null() || out_json.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_engine_get_audio_analysis_summary",
                "engine, asset_id_utf8, and out_json must not be null",
            );
        }

        if peak_bucket_count <= 0 {
            return fail(
                WsStatus::InvalidArgument,
                "ws_engine_get_audio_analysis_summary",
                format!("peak_bucket_count must be > 0, got {peak_bucket_count}"),
            );
        }

        let asset_id = match unsafe { CStr::from_ptr(asset_id_utf8) }.to_str() {
            Ok(s) if !s.trim().is_empty() => s.trim().to_owned(),
            _ => {
                return fail(
                    WsStatus::InvalidArgument,
                    "ws_engine_get_audio_analysis_summary",
                    "asset_id_utf8 must be valid non-empty UTF-8",
                );
            }
        };

        let handle = unsafe { &*engine };
        let (resolved_path, project_dir) = {
            let guard = handle.snapshot.read().unwrap_or_else(|e| e.into_inner());
            let Some(snap) = guard.as_ref() else {
                return fail(
                    WsStatus::MediaNotFound,
                    "ws_engine_get_audio_analysis_summary",
                    "no project snapshot applied",
                );
            };
            let Some(asset) = snap.state.assets.iter().find(|a| a.id == asset_id) else {
                return fail(
                    WsStatus::MediaNotFound,
                    "ws_engine_get_audio_analysis_summary",
                    format!("audio asset '{asset_id}' not found in project snapshot"),
                );
            };
            (
                resolve_asset_path(asset, &snap.project_dir),
                snap.project_dir.clone(),
            )
        };

        let audio_arc = match get_or_open_audio_engine(handle, &asset_id, &resolved_path, &project_dir)
        {
            Ok(a) => a,
            Err(status) => {
                return fail(
                    status,
                    "ws_engine_get_audio_analysis_summary",
                    format!(
                        "failed to load audio asset '{}' at '{}'",
                        asset_id,
                        resolved_path.display()
                    ),
                );
            }
        };

        let buckets = (peak_bucket_count as usize).clamp(1, 16_384);
        let summary = {
            let mut guard = audio_arc.lock().unwrap_or_else(|e| e.into_inner());
            let duration_us = guard.duration_us();
            let raw_peaks = guard.waveform_peaks(0);
            let mut peak_min = Vec::with_capacity(buckets);
            let mut peak_max = Vec::with_capacity(buckets);

            if raw_peaks.is_empty() {
                peak_min.resize(buckets, 0.0);
                peak_max.resize(buckets, 0.0);
            } else {
                for i in 0..buckets {
                    let lo = (i * raw_peaks.len()) / buckets;
                    let hi = (((i + 1) * raw_peaks.len()) / buckets)
                        .max(lo + 1)
                        .min(raw_peaks.len());
                    let mut mn = i16::MAX;
                    let mut mx = i16::MIN;
                    for &(a, b) in &raw_peaks[lo..hi] {
                        mn = mn.min(a);
                        mx = mx.max(b);
                    }
                    peak_min.push(f32::from(mn) / 32768.0);
                    peak_max.push(f32::from(mx) / 32768.0);
                }
            }

            let mut bass_energy = Vec::with_capacity(buckets);
            let mut mid_energy = Vec::with_capacity(buckets);
            let mut treble_energy = Vec::with_capacity(buckets);
            for i in 0..buckets {
                let t_us = if duration_us <= 0 {
                    0
                } else {
                    ((i as i128 * duration_us as i128) / (buckets as i128)) as TimeUs
                };
                let b = guard.evaluate_bands_at(t_us);
                bass_energy.push(b.bass);
                mid_energy.push(b.mid);
                treble_energy.push(b.treble);
            }

            AudioAnalysisSummaryJson {
                asset_id: asset_id.clone(),
                is_complete: true,
                analyzed_us: duration_us,
                total_duration_us: duration_us,
                peak_min,
                peak_max,
                beat_timestamps_us: guard.beat_timestamps_us().to_vec(),
                bass_energy,
                mid_energy,
                treble_energy,
            }
        };

        let json = match serde_json::to_string(&summary) {
            Ok(s) => s,
            Err(err) => {
                return fail(
                    WsStatus::MediaDecode,
                    "ws_engine_get_audio_analysis_summary",
                    format!("failed to serialize audio analysis summary: {err}"),
                );
            }
        };

        let cstr = sanitize_cstring(&json);
        unsafe {
            *out_json = cstr.into_raw();
        }
        WsStatus::Ok
    })
}

// ============================================================================
// 4. Transport & Live Telemetry (48B WsPlaybackState)
// ============================================================================

fn start_live_cpal_clock(handle: &WsEngineHandle, start_us: TimeUs) -> Option<CpalMasterClock> {
    let snap_clone = {
        let guard = handle.snapshot.read().unwrap_or_else(|e| e.into_inner());
        guard
            .as_ref()
            .map(|s| (s.state.clone(), s.project_dir.clone()))
    };

    if let Some((state, project_dir)) = snap_clone {
        let clips = AudioMixClip::from_project_state(&state);
        let has_active_output = clips.iter().any(|c| c.is_active_on_bus(AudioBusKind::Output));
        if has_active_output {
            let (sources, primary_audio) =
                export_ffi::open_project_audio_sources(handle, &state, &project_dir);
            if let Ok(clock) =
                CpalMasterClock::start_with_mixer_at(clips, sources, primary_audio, start_us, 1.0)
            {
                return Some(clock);
            }
        }
        // Fallback when primary_audio_asset_id is loaded without timeline clips yet.
        if let Some(id) = state.primary_audio_asset_id.as_deref() {
            if let Some(asset) = state.assets.iter().find(|a| a.id == id) {
                let resolved = resolve_asset_path(asset, &project_dir);
                if let Ok(audio_arc) = get_or_open_audio_engine(handle, id, &resolved, &project_dir)
                {
                    return CpalMasterClock::start_with_engine_at(audio_arc, start_us, 1.0, false)
                        .ok();
                }
            }
        }
    }

    None
}

#[no_mangle]
pub extern "C" fn ws_playback_play(engine: *mut WsEngineHandle) -> WsStatus {
    catch_ffi_panic("ws_playback_play", || {
        clear_last_error();

        if engine.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_playback_play",
                "engine must not be null",
            );
        }

        let handle = unsafe { &*engine };

        let start_us = {
            let pb = handle.playback.lock().unwrap_or_else(|e| e.into_inner());
            if pb.is_playing {
                return WsStatus::Ok;
            }
            pb.position_us
        };

        // Mix all active Audio + audio-enabled Video clips through DualBusMixer (Output bus)
        // so live Preview matches Export audio mixing; falls back to wall-clock if silent/headless.
        let clock = start_live_cpal_clock(handle, start_us);

        let mut pb = handle.playback.lock().unwrap_or_else(|e| e.into_inner());
        if pb.is_playing {
            return WsStatus::Ok;
        }

        pb.is_playing = true;
        pb.anchor_position_us = pb.position_us;
        pb.started_at = Some(Instant::now());
        pb.cpal_start_offset_us = pb.position_us;
        pb.cpal_clock = clock.map(abi::SendCpalClock);

        let _ = CANONICAL_SAMPLE_RATE;
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_playback_pause(engine: *mut WsEngineHandle) -> WsStatus {
    catch_ffi_panic("ws_playback_pause", || {
        clear_last_error();
        if engine.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_playback_pause",
                "engine must not be null",
            );
        }
        let handle = unsafe { &*engine };
        let mut pb = handle.playback.lock().unwrap_or_else(|e| e.into_inner());
        pb.pause();
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_playback_stop(engine: *mut WsEngineHandle) -> WsStatus {
    catch_ffi_panic("ws_playback_stop", || {
        clear_last_error();
        if engine.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_playback_stop",
                "engine must not be null",
            );
        }
        let handle = unsafe { &*engine };
        let mut pb = handle.playback.lock().unwrap_or_else(|e| e.into_inner());
        pb.stop();
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_playback_seek(engine: *mut WsEngineHandle, time_us: i64) -> WsStatus {
    catch_ffi_panic("ws_playback_seek", || {
        clear_last_error();
        if engine.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_playback_seek",
                "engine must not be null",
            );
        }
        let handle = unsafe { &*engine };
        let (was_playing, target_pos) = {
            let mut pb = handle.playback.lock().unwrap_or_else(|e| e.into_inner());
            pb.seek(time_us);
            if pb.is_playing {
                pb.cpal_clock = None;
                pb.cpal_start_offset_us = pb.position_us;
                pb.anchor_position_us = pb.position_us;
                pb.started_at = Some(Instant::now());
            }
            (pb.is_playing, pb.position_us)
        };
        if was_playing {
            let clock = start_live_cpal_clock(handle, target_pos);
            let mut pb = handle.playback.lock().unwrap_or_else(|e| e.into_inner());
            if pb.is_playing && pb.position_us == target_pos {
                pb.cpal_clock = clock.map(abi::SendCpalClock);
            }
        }
        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_playback_get_state(
    engine: *mut WsEngineHandle,
    out_state: *mut WsPlaybackState,
) -> WsStatus {
    catch_ffi_panic("ws_playback_get_state", || {
        clear_last_error();
        if engine.is_null() || out_state.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_playback_get_state",
                "engine and out_state must not be null",
            );
        }

        let handle = unsafe { &*engine };
        let (time_us, is_playing, underruns) = {
            let pb = handle.playback.lock().unwrap_or_else(|e| e.into_inner());
            let (t, u) = pb.current_time_us();
            (t, pb.is_playing, u)
        };

        let mut bass = 0.0f32;
        let mut mid = 0.0f32;
        let mut treble = 0.0f32;
        let mut beat_active = false;
        let mut pulse_scale = 1.0f32;
        let mut flash_alpha = 0.0f32;

        let snap_opt = {
            let guard = handle.snapshot.read().unwrap_or_else(|e| e.into_inner());
            guard
                .as_ref()
                .map(|s| (s.state.clone(), s.project_dir.clone()))
        };

        if let Some((project, project_dir)) = snap_opt {
            let audio = evaluate_frame_audio_state(handle, &project, &project_dir, time_us);
            bass = audio.bass;
            mid = audio.mid;
            treble = audio.treble;
            beat_active = wavestudio_audio::analyzer::is_beat_active_at(
                &audio.beat_timestamps_us,
                time_us,
            );

            for track in &project.tracks {
                if !track.is_visible || track.track_type != TrackType::Effect {
                    continue;
                }
                for clip in &track.clips {
                    if !clip.is_active_at(time_us) {
                        continue;
                    }
                    if let Some(ref fx) = clip.effect {
                        match fx {
                            EffectConfig::BassPulse { .. } => {
                                let (sc, _) = evaluate_bass_pulse_scale(fx, &audio);
                                pulse_scale = pulse_scale.max(sc);
                            }
                            EffectConfig::BeatFlash { .. } => {
                                let al = evaluate_beat_flash_alpha(fx, time_us, &audio);
                                flash_alpha = flash_alpha.max(al);
                            }
                            _ => {}
                        }
                    }
                }
            }
        }

        unsafe {
            *out_state = WsPlaybackState {
                time_us,
                is_playing: u32::from(is_playing),
                bass_level: bass,
                mid_level: mid,
                treble_level: treble,
                beat_active: u32::from(beat_active),
                active_bass_pulse_scale: pulse_scale,
                active_beat_flash_alpha: flash_alpha,
                _reserved: 0,
                audio_underrun_count: underruns,
            };
        }

        WsStatus::Ok
    })
}

// ============================================================================
// 5. Preview Rendering (Unified DX12/WARP Compositor + Studio Matte for Empty Projects)
// ============================================================================

#[no_mangle]
pub extern "C" fn ws_preview_render_frame(
    engine: *mut WsEngineHandle,
    time_us: i64,
    width: u32,
    height: u32,
    bgra_swizzle: u32,
    out_ptr: *mut u8,
    out_len: usize,
    out_stride: *mut u32,
    out_meta: *mut WsFrameMetadata,
) -> WsStatus {
    catch_ffi_panic("ws_preview_render_frame", || {
        clear_last_error();

        if engine.is_null() || out_ptr.is_null() || out_stride.is_null() || out_meta.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_preview_render_frame",
                "engine, out_ptr, out_stride, and out_meta must not be null",
            );
        }

        if width == 0 || height == 0 {
            return fail(
                WsStatus::InvalidArgument,
                "ws_preview_render_frame",
                format!("invalid frame dimensions: {width}x{height}"),
            );
        }

        let Some(stride) = width.checked_mul(4) else {
            return fail(
                WsStatus::InvalidArgument,
                "ws_preview_render_frame",
                format!("frame width overflow: {width}"),
            );
        };

        let Some(required_len) = (stride as usize).checked_mul(height as usize) else {
            return fail(
                WsStatus::InvalidArgument,
                "ws_preview_render_frame",
                format!("frame buffer size overflow: {width}x{height}"),
            );
        };

        if out_len < required_len {
            return fail(
                WsStatus::BufferTooSmall,
                "ws_preview_render_frame",
                format!(
                    "output buffer too small: need {required_len} bytes for {width}x{height}, got {out_len}"
                ),
            );
        }

        let handle = unsafe { &*engine };
        let snap_opt = {
            let guard = handle
                .snapshot
                .read()
                .unwrap_or_else(|poisoned| poisoned.into_inner());
            guard
                .as_ref()
                .map(|s| (s.state.clone(), s.project_dir.clone()))
        };

        let do_bgra = bgra_swizzle != 0;
        let out_slice = unsafe { std::slice::from_raw_parts_mut(out_ptr, required_len) };

        // Render clean dark studio matte (#0D0E11 + #262930 hairline border) when no active visual,
        // visualizer, effect, or text clips exist at `time_us` (preserves Phase 1 empty-canvas
        // aesthetics and keeps DX12 device strictly lazy until real layers render).
        let Some((project, project_dir)) = snap_opt else {
            let start = Instant::now();
            render_studio_matte_frame(width, height, width, height, do_bgra, out_slice);
            let render_ms = start.elapsed().as_secs_f32() * 1000.0;
            let mut flags = FRAME_FLAG_PLACEHOLDER;
            if do_bgra {
                flags |= FRAME_FLAG_BGRA;
            }
            unsafe {
                *out_stride = stride;
                *out_meta = WsFrameMetadata {
                    rendered_time_us: time_us,
                    backend_used: BACKEND_PLACEHOLDER,
                    render_ms,
                    readback_ms: 0.0,
                    flags,
                };
            }
            return WsStatus::Ok;
        };

        if !has_active_visual_or_effect_clip(&project, time_us) {
            let start = Instant::now();
            render_studio_matte_frame(
                width,
                height,
                project.canvas.width,
                project.canvas.height,
                do_bgra,
                out_slice,
            );
            let render_ms = start.elapsed().as_secs_f32() * 1000.0;
            let mut flags = FRAME_FLAG_PLACEHOLDER;
            if do_bgra {
                flags |= FRAME_FLAG_BGRA;
            }
            unsafe {
                *out_stride = stride;
                *out_meta = WsFrameMetadata {
                    rendered_time_us: time_us,
                    backend_used: BACKEND_PLACEHOLDER,
                    render_ms,
                    readback_ms: 0.0,
                    flags,
                };
            }
            return WsStatus::Ok;
        }

        // Live UnifiedCompositor DX12/WARP render!
        let has_any_audio = project.primary_audio_asset_id.is_some()
            || project.tracks.iter().any(|t| {
                t.track_type == TrackType::Audio && t.clips.iter().any(|c| c.enabled)
            });
        let audio = if has_any_audio {
            evaluate_frame_audio_state(handle, &project, &project_dir, time_us)
        } else {
            // Live demo preview wave when no MP3/WAV has been added yet, so imported .viz/.aep
            // visualizers are immediately visible and editable instead of flat 0px invisible bars.
            FrameAudioState::deterministic_synthetic(time_us)
        };
        let has_active_video = project.tracks.iter().any(|t| {
            t.is_visible
                && t.clips
                    .iter()
                    .any(|c| c.clip_type == TrackType::Video && c.is_active_at(time_us))
        });
        let ffmpeg_exe = if has_active_video {
            ensure_ffmpeg_paths(handle, "ws_preview_render_frame")
                .ok()
                .map(|p| p.ffmpeg_exe)
        } else {
            None
        };
        let mut media_guard = handle
            .media_cache
            .lock()
            .unwrap_or_else(|e| e.into_inner());
        let any_missing_media = media_guard.prepare_for_frame(
            &project,
            &project_dir,
            time_us,
            ffmpeg_exe.as_deref(),
        );
        let media_view = media_guard.view_for_project(&project, &project_dir);

        let adapter_mode = {
            handle
                .adapter_pref
                .read()
                .unwrap_or_else(|e| e.into_inner())
                .mode
        };

        let mut comp_guard = handle
            .compositor
            .lock()
            .unwrap_or_else(|poisoned| {
                let mut g = poisoned.into_inner();
                *g = None;
                g
            });

        let compositor = match ensure_compositor(&mut comp_guard, adapter_mode, "ws_preview_render_frame")
        {
            Ok(c) => c,
            Err((status, msg)) => return fail(status, "ws_preview_render_frame", msg),
        };

        let timings = match compositor.render_preview_frame(
            &project,
            time_us,
            &audio,
            &media_view,
            width,
            height,
            do_bgra,
            out_slice,
        ) {
            Ok(t) => t,
            Err(err) => {
                let status = WsStatus::from(&wavestudio_core::EngineError::from(err));
                return fail(status, "ws_preview_render_frame", "GPU preview render failed");
            }
        };

        let backend_used = if compositor.capabilities().is_software_fallback {
            BACKEND_DX12_WARP
        } else {
            BACKEND_DX12_HARDWARE
        };

        let mut flags = 0u32;
        if do_bgra {
            flags |= FRAME_FLAG_BGRA;
        }
        if any_missing_media {
            flags |= FRAME_FLAG_MISSING_MEDIA;
        }

        unsafe {
            *out_stride = stride;
            *out_meta = WsFrameMetadata {
                rendered_time_us: time_us,
                backend_used,
                render_ms: timings.render_ms,
                readback_ms: timings.readback_ms,
                flags,
            };
        }

        WsStatus::Ok
    })
}
