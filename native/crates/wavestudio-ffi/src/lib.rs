pub mod abi;
pub mod logging;

use std::ffi::{c_char, CStr, CString};
use std::mem::size_of;
use std::ptr;
use std::sync::RwLock;
use std::time::Instant;

use serde::Serialize;
use wavestudio_core::{compute_aspect_fitted_rect, EngineProjectState};

use abi::{
    AppliedProjectSnapshot, WsEngineConfig, WsEngineHandle, WsFrameMetadata, WsLogCallback,
    WsStatus, BACKEND_PLACEHOLDER, DEFAULT_CHECKPOINT_INTERVAL_SEC, DEFAULT_DISK_CACHE_CAP_BYTES,
    DEFAULT_PCM_LRU_BYTES, DEFAULT_SPECTRUM_LRU_BYTES, FRAME_FLAG_BGRA, FRAME_FLAG_PLACEHOLDER,
    WS_ABI_VERSION,
};
use logging::{
    catch_ffi_panic, clear_last_error, emit_log, last_error_ptr, sanitize_cstring, set_last_error,
    set_log_callback, LOG_LEVEL_ERROR, LOG_LEVEL_INFO,
};

const MAX_PROJECT_JSON_BYTES: u64 = 64 * 1024 * 1024;
const MAX_ADAPTER_MODE: u32 = 3;

// Spec Section 3.1 studio canvas tokens:
// Surface.CanvasStage = #0D0E11, Border.Subtle = #262930
const MATTE_RGBA: [u8; 4] = [0x0D, 0x0E, 0x11, 0xFF];
const MATTE_BGRA: [u8; 4] = [0x11, 0x0E, 0x0D, 0xFF];
const BORDER_RGBA: [u8; 4] = [0x26, 0x29, 0x30, 0xFF];
const BORDER_BGRA: [u8; 4] = [0x30, 0x29, 0x26, 0xFF];

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct EngineCapabilitiesJson {
    abi_version: u32,
    backend: &'static str,
    adapter_name: &'static str,
    device_type: &'static str,
    is_software_fallback: bool,
    preferred_adapter_mode: u32,
    max_texture_dimension_2d: u32,
    snapshot_revision: u64,
    pcm_lru_bytes: u64,
    spectrum_lru_bytes: u64,
    disk_cache_cap_bytes: u64,
    checkpoint_interval_sec: u32,
}

fn fail(status: WsStatus, target: &str, message: impl Into<String>) -> WsStatus {
    let msg = message.into();
    set_last_error(&msg);
    emit_log(LOG_LEVEL_ERROR, target, &msg);
    status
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

    // Top and bottom 1px hairline border
    for row_y in [y0, y1] {
        let row_start = row_y * stride + x0 * 4;
        let row_end = row_y * stride + (x1 + 1) * 4;
        for px in out[row_start..row_end].chunks_exact_mut(4) {
            px.copy_from_slice(&border);
        }
    }

    // Left and right 1px hairline border
    for row_y in y0..=y1 {
        let left_off = row_y * stride + x0 * 4;
        out[left_off..left_off + 4].copy_from_slice(&border);
        let right_off = row_y * stride + x1 * 4;
        out[right_off..right_off + 4].copy_from_slice(&border);
    }
}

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

        if config.preferred_adapter_mode > MAX_ADAPTER_MODE {
            return fail(
                WsStatus::InvalidArgument,
                "ws_engine_create",
                format!(
                    "invalid preferred_adapter_mode: {} (expected 0..={MAX_ADAPTER_MODE})",
                    config.preferred_adapter_mode
                ),
            );
        }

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
            preferred_adapter_mode: config.preferred_adapter_mode,
            snapshot: RwLock::new(None),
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
                handle.preferred_adapter_mode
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
        let (canvas_w, canvas_h) = {
            let guard = handle
                .snapshot
                .read()
                .unwrap_or_else(|poisoned| poisoned.into_inner());
            match guard.as_ref() {
                Some(snap) => (snap.state.canvas.width, snap.state.canvas.height),
                None => (width, height),
            }
        };

        let do_bgra = bgra_swizzle != 0;
        let start = Instant::now();
        let out_slice = unsafe { std::slice::from_raw_parts_mut(out_ptr, required_len) };
        render_studio_matte_frame(width, height, canvas_w, canvas_h, do_bgra, out_slice);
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
            let guard = handle
                .snapshot
                .read()
                .unwrap_or_else(|poisoned| poisoned.into_inner());
            guard.as_ref().map_or(0, |s| s.revision)
        };

        let caps = EngineCapabilitiesJson {
            abi_version: WS_ABI_VERSION,
            backend: "SoftwarePlaceholder",
            adapter_name: "WaveStudio Phase 1 Software Matte",
            device_type: "Cpu",
            is_software_fallback: true,
            preferred_adapter_mode: handle.preferred_adapter_mode,
            max_texture_dimension_2d: 8192,
            snapshot_revision,
            pcm_lru_bytes: handle.pcm_lru_bytes,
            spectrum_lru_bytes: handle.spectrum_lru_bytes,
            disk_cache_cap_bytes: handle.disk_cache_cap_bytes,
            checkpoint_interval_sec: handle.checkpoint_interval_sec,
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
