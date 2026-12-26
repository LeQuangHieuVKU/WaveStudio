pub mod abi;
pub mod logging;

use std::ffi::{c_char, CString};
use std::mem::size_of;
use std::ptr;
use std::sync::{Mutex, MutexGuard};
use std::time::Instant;

use abi::{
    WsEngineConfig, WsEngineHandle, WsFrameMetadata, WsLogCallback, WsStatus,
    BACKEND_DX12_HARDWARE, BACKEND_DX12_WARP, BACKEND_SENTINEL, DEFAULT_CHECKPOINT_INTERVAL_SEC,
    DEFAULT_DISK_CACHE_CAP_BYTES, DEFAULT_PCM_LRU_BYTES, DEFAULT_SPECTRUM_LRU_BYTES,
    WS_ABI_VERSION,
};
use logging::{
    catch_ffi_panic, clear_last_error, emit_log, last_error_ptr, sanitize_cstring, set_last_error,
    set_log_callback, LOG_LEVEL_ERROR, LOG_LEVEL_INFO,
};
use proto_render::{AdapterMode, ProtoRenderer, RenderError};

const FRAME_FLAG_SENTINEL: u32 = 1;
const FRAME_FLAG_BGRA: u32 = 2;

fn fail(status: WsStatus, target: &str, message: impl Into<String>) -> WsStatus {
    let msg = message.into();
    set_last_error(&msg);
    emit_log(LOG_LEVEL_ERROR, target, &msg);
    status
}

fn map_render_error(err: RenderError) -> (WsStatus, String) {
    let status = match &err {
        RenderError::InvalidDimensions(_) => WsStatus::InvalidArgument,
        RenderError::BufferTooSmall { .. } => WsStatus::BufferTooSmall,
        RenderError::AdapterNotFound(_)
        | RenderError::DeviceInit(_)
        | RenderError::ReadbackFailed(_) => WsStatus::GpuAdapter,
    };
    (status, err.to_string())
}

fn ensure_renderer<'a>(
    guard: &'a mut MutexGuard<'_, Option<ProtoRenderer>>,
    preferred_adapter_mode: u32,
    target: &str,
) -> Result<&'a mut ProtoRenderer, (WsStatus, String)> {
    if guard.is_none() {
        let mode = AdapterMode::from_u32(preferred_adapter_mode).ok_or_else(|| {
            (
                WsStatus::InvalidArgument,
                format!("invalid preferred_adapter_mode: {preferred_adapter_mode} (expected 0..=3)"),
            )
        })?;
        let renderer = ProtoRenderer::new(mode).map_err(map_render_error)?;
        let caps = renderer.capabilities();
        emit_log(
            LOG_LEVEL_INFO,
            target,
            &format!(
                "initialized DX12 renderer: adapter='{}', device_type={}, software_fallback={}, max_tex_2d={}",
                caps.adapter_name,
                caps.device_type,
                caps.is_software_fallback,
                caps.max_texture_dimension_2d
            ),
        );
        **guard = Some(renderer);
    }
    Ok(guard.as_mut().expect("renderer initialized above"))
}

fn lock_renderer<'a>(handle: &'a WsEngineHandle) -> MutexGuard<'a, Option<ProtoRenderer>> {
    match handle.renderer.lock() {
        Ok(guard) => guard,
        Err(poisoned) => {
            let mut guard = poisoned.into_inner();
            // Discard any potentially corrupted renderer state after a caught panic.
            *guard = None;
            guard
        }
    }
}

fn compute_row_checksum(time_us: i64, row: u32, row_payload: &[u8]) -> u32 {
    let mut hash: u32 = 0x811C_9DC5 ^ row ^ (time_us as u32) ^ ((time_us >> 32) as u32);
    for &b in row_payload {
        hash ^= b as u32;
        hash = hash.wrapping_mul(0x0100_0193);
    }
    hash
}

fn write_sentinel_frame(time_us: i64, width: u32, height: u32, stride: u32, out: &mut [u8]) {
    let row_len = stride as usize;
    let payload_len = row_len - 4;
    let time_mix = (time_us as u32) ^ ((time_us >> 32) as u32);

    for row in 0..height {
        let row_start = (row as usize) * row_len;
        let row_bytes = &mut out[row_start..row_start + row_len];
        let payload = &mut row_bytes[..payload_len];

        for (i, byte) in payload.iter_mut().enumerate() {
            let x = (i / 4) as u32;
            let ch = (i % 4) as u32;
            *byte = match ch {
                0 => (x.wrapping_add(time_mix) & 0xFF) as u8,
                1 => (row.wrapping_mul(3).wrapping_add(time_mix >> 8) & 0xFF) as u8,
                2 => ((x ^ row).wrapping_add(time_mix >> 16) & 0xFF) as u8,
                _ => 0xFF,
            };
        }

        let checksum = compute_row_checksum(time_us, row, payload);
        row_bytes[payload_len..].copy_from_slice(&checksum.to_le_bytes());
    }

    let _ = width;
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
            renderer: Mutex::new(None),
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

        let adapters = proto_render::list_dx12_adapters();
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
        let mut guard = lock_renderer(handle);
        let renderer = match ensure_renderer(
            &mut guard,
            handle.preferred_adapter_mode,
            "ws_engine_get_capabilities",
        ) {
            Ok(r) => r,
            Err((status, msg)) => return fail(status, "ws_engine_get_capabilities", msg),
        };

        let json = match serde_json::to_string(renderer.capabilities()) {
            Ok(s) => s,
            Err(err) => {
                return fail(
                    WsStatus::GpuAdapter,
                    "ws_engine_get_capabilities",
                    format!("failed to serialize renderer capabilities: {err}"),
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
pub extern "C" fn ws_preview_render_frame(
    engine: *mut WsEngineHandle,
    time_us: i64,
    width: u32,
    height: u32,
    out_rgba_ptr: *mut u8,
    out_rgba_len: usize,
    out_stride_bytes: *mut u32,
    out_meta: *mut WsFrameMetadata,
) -> WsStatus {
    catch_ffi_panic("ws_preview_render_frame", || {
        clear_last_error();

        if engine.is_null()
            || out_rgba_ptr.is_null()
            || out_stride_bytes.is_null()
            || out_meta.is_null()
        {
            return fail(
                WsStatus::NullPointer,
                "ws_preview_render_frame",
                "engine, out_rgba_ptr, out_stride_bytes, and out_meta must not be null",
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

        if out_rgba_len < required_len {
            return fail(
                WsStatus::BufferTooSmall,
                "ws_preview_render_frame",
                format!(
                    "output buffer too small: need {required_len} bytes for {width}x{height}, got {out_rgba_len}"
                ),
            );
        }

        let start = Instant::now();
        let out_slice = unsafe { std::slice::from_raw_parts_mut(out_rgba_ptr, required_len) };
        write_sentinel_frame(time_us, width, height, stride, out_slice);
        let elapsed_ms = start.elapsed().as_secs_f32() * 1000.0;

        unsafe {
            *out_stride_bytes = stride;
            *out_meta = WsFrameMetadata {
                rendered_time_us: time_us,
                backend_used: BACKEND_SENTINEL,
                render_ms: elapsed_ms,
                readback_ms: 0.0,
                flags: FRAME_FLAG_SENTINEL,
            };
        }

        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_preview_render_frame_ex(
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
    catch_ffi_panic("ws_preview_render_frame_ex", || {
        clear_last_error();

        if engine.is_null() || out_ptr.is_null() || out_stride.is_null() || out_meta.is_null() {
            return fail(
                WsStatus::NullPointer,
                "ws_preview_render_frame_ex",
                "engine, out_ptr, out_stride, and out_meta must not be null",
            );
        }

        if width == 0 || height == 0 {
            return fail(
                WsStatus::InvalidArgument,
                "ws_preview_render_frame_ex",
                format!("invalid frame dimensions: {width}x{height}"),
            );
        }

        let Some(stride) = width.checked_mul(4) else {
            return fail(
                WsStatus::InvalidArgument,
                "ws_preview_render_frame_ex",
                format!("frame width overflow: {width}"),
            );
        };

        let Some(required_len) = (stride as usize).checked_mul(height as usize) else {
            return fail(
                WsStatus::InvalidArgument,
                "ws_preview_render_frame_ex",
                format!("frame buffer size overflow: {width}x{height}"),
            );
        };

        if out_len < required_len {
            return fail(
                WsStatus::BufferTooSmall,
                "ws_preview_render_frame_ex",
                format!(
                    "output buffer too small: need {required_len} bytes for {width}x{height}, got {out_len}"
                ),
            );
        }

        let handle = unsafe { &*engine };
        let mut guard = lock_renderer(handle);
        let renderer = match ensure_renderer(
            &mut guard,
            handle.preferred_adapter_mode,
            "ws_preview_render_frame_ex",
        ) {
            Ok(r) => r,
            Err((status, msg)) => return fail(status, "ws_preview_render_frame_ex", msg),
        };

        let do_bgra = bgra_swizzle != 0;
        let out_slice = unsafe { std::slice::from_raw_parts_mut(out_ptr, required_len) };
        let timings = match renderer.render_frame(time_us, width, height, do_bgra, out_slice) {
            Ok(t) => t,
            Err(err) => {
                let (status, msg) = map_render_error(err);
                return fail(status, "ws_preview_render_frame_ex", msg);
            }
        };

        let backend_used = if renderer.capabilities().is_software_fallback {
            BACKEND_DX12_WARP
        } else {
            BACKEND_DX12_HARDWARE
        };

        unsafe {
            *out_stride = stride;
            *out_meta = WsFrameMetadata {
                rendered_time_us: time_us,
                backend_used,
                render_ms: timings.render_ms,
                readback_ms: timings.readback_ms,
                flags: if do_bgra { FRAME_FLAG_BGRA } else { 0 },
            };
        }

        WsStatus::Ok
    })
}

#[no_mangle]
pub extern "C" fn ws_debug_trigger_panic(engine: *mut WsEngineHandle) -> WsStatus {
    catch_ffi_panic("ws_debug_trigger_panic", || {
        clear_last_error();
        let _ = engine;
        panic!("prototype panic test");
    })
}
