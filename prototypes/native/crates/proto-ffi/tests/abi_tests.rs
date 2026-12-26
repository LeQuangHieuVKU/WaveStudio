use std::ffi::{c_char, CStr};
use std::mem::size_of;
use std::ptr;
use std::sync::{Mutex, OnceLock};

use proto_engine::abi::{WsEngineConfig, WsEngineHandle, WsFrameMetadata, WsStatus, WS_ABI_VERSION};
use proto_engine::{
    ws_debug_trigger_panic, ws_engine_create, ws_engine_destroy, ws_engine_get_capabilities,
    ws_engine_list_adapters, ws_free_string, ws_get_abi_version, ws_get_last_error,
    ws_preview_render_frame, ws_preview_render_frame_ex, ws_set_log_callback,
};

fn default_config() -> WsEngineConfig {
    WsEngineConfig {
        struct_size: size_of::<WsEngineConfig>() as u32,
        abi_version: WS_ABI_VERSION,
        pcm_lru_bytes: 0,
        spectrum_lru_bytes: 0,
        disk_cache_cap_bytes: 0,
        checkpoint_interval_sec: 0,
        preferred_adapter_mode: 0,
        _reserved: 0,
    }
}

fn read_last_error() -> String {
    let ptr = ws_get_last_error();
    assert!(!ptr.is_null(), "ws_get_last_error() must never return null");
    unsafe { CStr::from_ptr(ptr).to_string_lossy().into_owned() }
}

fn compute_row_checksum(time_us: i64, row: u32, row_payload: &[u8]) -> u32 {
    let mut hash: u32 = 0x811C_9DC5 ^ row ^ (time_us as u32) ^ ((time_us >> 32) as u32);
    for &b in row_payload {
        hash ^= b as u32;
        hash = hash.wrapping_mul(0x0100_0193);
    }
    hash
}

fn captured_logs() -> &'static Mutex<Vec<(i32, String, String)>> {
    static LOGS: OnceLock<Mutex<Vec<(i32, String, String)>>> = OnceLock::new();
    LOGS.get_or_init(|| Mutex::new(Vec::new()))
}

extern "C" fn test_log_callback(level: i32, target: *const c_char, message: *const c_char) {
    let t = if target.is_null() {
        String::new()
    } else {
        unsafe { CStr::from_ptr(target).to_string_lossy().into_owned() }
    };
    let m = if message.is_null() {
        String::new()
    } else {
        unsafe { CStr::from_ptr(message).to_string_lossy().into_owned() }
    };
    captured_logs().lock().unwrap().push((level, t, m));
}

#[test]
fn abi_version_matches_spec_v1() {
    assert_eq!(ws_get_abi_version(), 1);
}

#[test]
fn create_rejects_null_and_abi_mismatch() {
    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    let cfg = default_config();

    assert_eq!(ws_engine_create(ptr::null(), &mut handle), WsStatus::NullPointer);
    assert!(handle.is_null());

    assert_eq!(ws_engine_create(&cfg, ptr::null_mut()), WsStatus::NullPointer);

    let mut bad_abi = cfg;
    bad_abi.abi_version = 99;
    assert_eq!(ws_engine_create(&bad_abi, &mut handle), WsStatus::AbiMismatch);
    assert!(handle.is_null());
    assert!(!read_last_error().is_empty());

    let mut bad_size = cfg;
    bad_size.struct_size = (size_of::<WsEngineConfig>() - 4) as u32;
    assert_eq!(ws_engine_create(&bad_size, &mut handle), WsStatus::InvalidArgument);
    assert!(handle.is_null());
}

#[test]
fn create_applies_provisional_cache_defaults_when_zero() {
    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    let cfg = default_config();
    let status = ws_engine_create(&cfg, &mut handle);
    assert_eq!(status, WsStatus::Ok);
    assert!(!handle.is_null());
    ws_engine_destroy(handle);
}

#[test]
fn render_rejects_null_zero_dims_and_undersized_buffer() {
    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    let cfg = default_config();
    assert_eq!(ws_engine_create(&cfg, &mut handle), WsStatus::Ok);

    let mut stride: u32 = 0;
    let mut meta = WsFrameMetadata::default();
    let mut buf = vec![0u8; 64 * 32 * 4];

    assert_eq!(
        ws_preview_render_frame(
            ptr::null_mut(),
            0,
            64,
            32,
            buf.as_mut_ptr(),
            buf.len(),
            &mut stride,
            &mut meta
        ),
        WsStatus::NullPointer
    );

    assert_eq!(
        ws_preview_render_frame(
            handle,
            0,
            64,
            32,
            ptr::null_mut(),
            buf.len(),
            &mut stride,
            &mut meta
        ),
        WsStatus::NullPointer
    );

    assert_eq!(
        ws_preview_render_frame(
            handle,
            0,
            0,
            100,
            buf.as_mut_ptr(),
            buf.len(),
            &mut stride,
            &mut meta
        ),
        WsStatus::InvalidArgument
    );

    let mut small = vec![0u8; 64 * 32 * 4 - 1];
    assert_eq!(
        ws_preview_render_frame(
            handle,
            0,
            64,
            32,
            small.as_mut_ptr(),
            small.len(),
            &mut stride,
            &mut meta
        ),
        WsStatus::BufferTooSmall
    );

    ws_engine_destroy(handle);
}

#[test]
fn render_writes_deterministic_sentinel_checksum() {
    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    let cfg = default_config();
    assert_eq!(ws_engine_create(&cfg, &mut handle), WsStatus::Ok);

    let width: u32 = 64;
    let height: u32 = 32;
    let time_us: i64 = 1_234_567;
    let mut buf1 = vec![0u8; (width * height * 4) as usize];
    let mut buf2 = vec![0u8; (width * height * 4) as usize];
    let mut stride: u32 = 0;
    let mut meta = WsFrameMetadata::default();

    assert_eq!(
        ws_preview_render_frame(
            handle,
            time_us,
            width,
            height,
            buf1.as_mut_ptr(),
            buf1.len(),
            &mut stride,
            &mut meta
        ),
        WsStatus::Ok
    );
    assert_eq!(stride, width * 4);
    assert_eq!(meta.rendered_time_us, time_us);

    for row in 0..height {
        let start = (row * stride) as usize;
        let end = start + stride as usize;
        let row_bytes = &buf1[start..end];
        let payload = &row_bytes[..row_bytes.len() - 4];
        let stored_checksum = u32::from_le_bytes(row_bytes[row_bytes.len() - 4..].try_into().unwrap());
        let expected_checksum = compute_row_checksum(time_us, row, payload);
        assert_eq!(stored_checksum, expected_checksum, "checksum mismatch on row {row}");
    }

    assert_eq!(
        ws_preview_render_frame(
            handle,
            time_us,
            width,
            height,
            buf2.as_mut_ptr(),
            buf2.len(),
            &mut stride,
            &mut meta
        ),
        WsStatus::Ok
    );
    assert_eq!(buf1, buf2);

    ws_engine_destroy(handle);
}

#[test]
fn panic_is_caught_logged_and_recorded_in_last_error() {
    captured_logs().lock().unwrap().clear();
    assert_eq!(ws_set_log_callback(Some(test_log_callback)), WsStatus::Ok);

    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    let cfg = default_config();
    assert_eq!(ws_engine_create(&cfg, &mut handle), WsStatus::Ok);

    let status = ws_debug_trigger_panic(handle);
    assert_eq!(status, WsStatus::InternalPanic);

    let err = read_last_error();
    assert!(
        err.contains("prototype panic test"),
        "expected panic text in last error, got: {err}"
    );

    let logs = captured_logs().lock().unwrap();
    assert!(
        logs.iter().any(|(_, _, msg)| msg.contains("prototype panic test")),
        "expected panic log message, got: {:?}",
        *logs
    );
    drop(logs);

    assert_eq!(ws_set_log_callback(None), WsStatus::Ok);
    ws_engine_destroy(handle);
}

#[test]
fn destroy_null_and_free_null_string_are_safe_noops() {
    ws_engine_destroy(ptr::null_mut());
    ws_free_string(ptr::null_mut());
}

#[test]
fn last_error_is_thread_local() {
    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    let mut bad_cfg = default_config();
    bad_cfg.abi_version = 42;
    assert_eq!(ws_engine_create(&bad_cfg, &mut handle), WsStatus::AbiMismatch);
    let main_err = read_last_error();
    assert!(!main_err.is_empty());

    let worker_err = std::thread::spawn(|| {
        let mut h: *mut WsEngineHandle = ptr::null_mut();
        assert_eq!(ws_engine_create(ptr::null(), &mut h), WsStatus::NullPointer);
        read_last_error()
    })
    .join()
    .unwrap();

    assert_ne!(main_err, worker_err);
    assert_eq!(read_last_error(), main_err);
}

#[test]
fn list_adapters_returns_valid_json_with_dx12_warp() {
    assert_eq!(ws_engine_list_adapters(ptr::null_mut()), WsStatus::NullPointer);

    let mut json_ptr: *mut c_char = ptr::null_mut();
    assert_eq!(ws_engine_list_adapters(&mut json_ptr), WsStatus::Ok);
    assert!(!json_ptr.is_null());

    let json = unsafe { CStr::from_ptr(json_ptr).to_string_lossy().into_owned() };
    ws_free_string(json_ptr);

    let parsed: serde_json::Value =
        serde_json::from_str(&json).expect("ws_engine_list_adapters must return valid JSON");
    let arr = parsed
        .as_array()
        .expect("adapter list JSON must be an array");
    assert!(!arr.is_empty(), "adapter list must not be empty");
    assert!(
        arr.iter().any(|entry| {
            entry["backend"].as_str() == Some("DX12")
                && entry["is_software_fallback"].as_bool() == Some(true)
                && entry["adapter_name"].as_str().is_some_and(|s| !s.is_empty())
                && entry["vendor_id"].is_u64()
                && entry["device_type"].is_string()
                && entry["max_texture_dimension_2d"].as_u64().unwrap_or(0) >= 4096
        }),
        "expected valid DX12 WARP entry in adapter list: {json}"
    );
}

#[test]
fn get_capabilities_lazily_initializes_warp_and_validates_args() {
    let mut json_ptr: *mut c_char = ptr::null_mut();
    assert_eq!(
        ws_engine_get_capabilities(ptr::null_mut(), &mut json_ptr),
        WsStatus::NullPointer
    );
    assert!(json_ptr.is_null());

    let mut cfg = default_config();
    cfg.preferred_adapter_mode = 3; // WarpSoftware
    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    assert_eq!(ws_engine_create(&cfg, &mut handle), WsStatus::Ok);

    assert_eq!(
        ws_engine_get_capabilities(handle, ptr::null_mut()),
        WsStatus::NullPointer
    );

    assert_eq!(ws_engine_get_capabilities(handle, &mut json_ptr), WsStatus::Ok);
    assert!(!json_ptr.is_null());
    let json = unsafe { CStr::from_ptr(json_ptr).to_string_lossy().into_owned() };
    ws_free_string(json_ptr);

    let caps: serde_json::Value =
        serde_json::from_str(&json).expect("capabilities must be valid JSON");
    assert_eq!(caps["backend"].as_str(), Some("DX12"));
    assert_eq!(caps["is_software_fallback"].as_bool(), Some(true));
    assert!(caps["adapter_name"].as_str().is_some_and(|s| !s.is_empty()));
    assert!(caps["vendor_id"].is_u64());
    assert!(caps["device_type"].is_string());
    assert!(caps["max_texture_dimension_2d"].as_u64().unwrap_or(0) >= 4096);

    ws_engine_destroy(handle);

    // Invalid adapter mode rejected cleanly on lazy GPU init
    let mut bad_mode_cfg = default_config();
    bad_mode_cfg.preferred_adapter_mode = 99;
    let mut bad_handle: *mut WsEngineHandle = ptr::null_mut();
    assert_eq!(ws_engine_create(&bad_mode_cfg, &mut bad_handle), WsStatus::Ok);
    assert_eq!(
        ws_engine_get_capabilities(bad_handle, &mut json_ptr),
        WsStatus::InvalidArgument
    );
    assert!(json_ptr.is_null());
    ws_engine_destroy(bad_handle);
}

#[test]
fn render_frame_ex_supports_warp_rgba_bgra_and_preserves_sentinel_api() {
    let mut cfg = default_config();
    cfg.preferred_adapter_mode = 3; // WarpSoftware
    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    assert_eq!(ws_engine_create(&cfg, &mut handle), WsStatus::Ok);

    let width = 320u32;
    let height = 180u32;
    let len = (width * height * 4) as usize;
    let mut rgba = vec![0u8; len];
    let mut bgra = vec![0u8; len];
    let mut small = vec![0u8; len - 1];
    let mut stride: u32 = 0;
    let mut meta = WsFrameMetadata::default();

    assert_eq!(
        ws_preview_render_frame_ex(
            ptr::null_mut(),
            0,
            width,
            height,
            0,
            rgba.as_mut_ptr(),
            rgba.len(),
            &mut stride,
            &mut meta
        ),
        WsStatus::NullPointer
    );
    assert_eq!(
        ws_preview_render_frame_ex(
            handle,
            0,
            0,
            height,
            0,
            rgba.as_mut_ptr(),
            rgba.len(),
            &mut stride,
            &mut meta
        ),
        WsStatus::InvalidArgument
    );
    assert_eq!(
        ws_preview_render_frame_ex(
            handle,
            0,
            width,
            height,
            0,
            small.as_mut_ptr(),
            small.len(),
            &mut stride,
            &mut meta
        ),
        WsStatus::BufferTooSmall
    );

    let t_us = 1_000_000i64;
    assert_eq!(
        ws_preview_render_frame_ex(
            handle,
            t_us,
            width,
            height,
            0,
            rgba.as_mut_ptr(),
            rgba.len(),
            &mut stride,
            &mut meta
        ),
        WsStatus::Ok
    );
    assert_eq!(stride, width * 4);
    assert_eq!(meta.rendered_time_us, t_us);
    assert_eq!(meta.backend_used, 2, "expected backend_used=2 (Dx12Warp)");
    assert!(meta.render_ms >= 0.0);
    assert!(meta.readback_ms >= 0.0);

    assert_eq!(
        ws_preview_render_frame_ex(
            handle,
            t_us,
            width,
            height,
            1,
            bgra.as_mut_ptr(),
            bgra.len(),
            &mut stride,
            &mut meta
        ),
        WsStatus::Ok
    );
    assert_eq!(meta.backend_used, 2);
    for (r_px, b_px) in rgba.chunks_exact(4).zip(bgra.chunks_exact(4)) {
        assert_eq!(b_px[0], r_px[2]);
        assert_eq!(b_px[1], r_px[1]);
        assert_eq!(b_px[2], r_px[0]);
        assert_eq!(b_px[3], r_px[3]);
    }

    // Verify Task 1 sentinel ws_preview_render_frame stays 100% intact on same handle
    let mut sentinel = vec![0u8; (64 * 32 * 4) as usize];
    let mut sentinel_stride = 0u32;
    let mut sentinel_meta = WsFrameMetadata::default();
    assert_eq!(
        ws_preview_render_frame(
            handle,
            999_999,
            64,
            32,
            sentinel.as_mut_ptr(),
            sentinel.len(),
            &mut sentinel_stride,
            &mut sentinel_meta
        ),
        WsStatus::Ok
    );
    assert_eq!(sentinel_meta.backend_used, 0);
    assert_eq!(sentinel_meta.flags, 1);

    ws_engine_destroy(handle);
}

#[test]
fn create_destroy_is_lazy_and_does_not_eagerly_init_dx12() {
    let start = std::time::Instant::now();
    let cfg = default_config();
    for _ in 0..200 {
        let mut handle: *mut WsEngineHandle = ptr::null_mut();
        assert_eq!(ws_engine_create(&cfg, &mut handle), WsStatus::Ok);
        ws_engine_destroy(handle);
    }
    let elapsed_ms = start.elapsed().as_millis();
    assert!(
        elapsed_ms < 500,
        "200x create/destroy without GPU calls took {elapsed_ms}ms; DX12 must be lazily initialized"
    );
}
