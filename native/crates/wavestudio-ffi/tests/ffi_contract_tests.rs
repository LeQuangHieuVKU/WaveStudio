use std::ffi::{c_char, CStr, CString};
use std::mem::{offset_of, size_of};
use std::ptr;
use std::sync::{Mutex, OnceLock};

use wavestudio_engine::abi::{
    WsEngineConfig, WsEngineHandle, WsFrameMetadata, WsStatus, BACKEND_PLACEHOLDER,
    DEFAULT_CHECKPOINT_INTERVAL_SEC, DEFAULT_DISK_CACHE_CAP_BYTES, DEFAULT_PCM_LRU_BYTES,
    DEFAULT_SPECTRUM_LRU_BYTES, FRAME_FLAG_BGRA, FRAME_FLAG_PLACEHOLDER, WS_ABI_VERSION,
};
use wavestudio_engine::{
    ws_engine_apply_project_snapshot, ws_engine_create, ws_engine_destroy,
    ws_engine_get_capabilities, ws_free_string, ws_get_abi_version, ws_get_last_error,
    ws_preview_render_frame, ws_set_log_callback,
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
    assert!(!ptr.is_null(), "ws_get_last_error must never return null");
    unsafe { CStr::from_ptr(ptr) }
        .to_string_lossy()
        .into_owned()
}

fn create_engine() -> *mut WsEngineHandle {
    let cfg = default_config();
    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    let status = ws_engine_create(&cfg, &mut handle);
    assert_eq!(status, WsStatus::Ok);
    assert!(!handle.is_null());
    handle
}

const MINIMAL_VALID_PROJECT_JSON: &str = r#"{
  "schemaVersion": 1,
  "projectId": "8f2b9d1e-4b3a-4c11-9e12-5a7f8c2d1001",
  "name": "Phase 1 Smoke Project",
  "createdAtUtc": "2026-12-26T08:00:00Z",
  "updatedAtUtc": "2026-12-26T08:45:12Z",
  "canvas": {
    "aspectPreset": "Landscape16x9",
    "width": 1920,
    "height": 1080,
    "fps": 60
  },
  "workArea": { "startUs": 0, "endUs": 60000000 },
  "primaryAudioAssetId": null,
  "assets": [],
  "tracks": []
}"#;

#[test]
fn abi_version_is_v1() {
    assert_eq!(ws_get_abi_version(), 1);
    assert_eq!(WS_ABI_VERSION, 1);
}

#[test]
fn struct_sizes_and_offsets_match_abi_v1() {
    assert_eq!(size_of::<WsEngineConfig>(), 48);
    assert_eq!(offset_of!(WsEngineConfig, struct_size), 0);
    assert_eq!(offset_of!(WsEngineConfig, abi_version), 4);
    assert_eq!(offset_of!(WsEngineConfig, pcm_lru_bytes), 8);
    assert_eq!(offset_of!(WsEngineConfig, spectrum_lru_bytes), 16);
    assert_eq!(offset_of!(WsEngineConfig, disk_cache_cap_bytes), 24);
    assert_eq!(offset_of!(WsEngineConfig, checkpoint_interval_sec), 32);
    assert_eq!(offset_of!(WsEngineConfig, preferred_adapter_mode), 36);
    assert_eq!(offset_of!(WsEngineConfig, _reserved), 40);

    assert_eq!(size_of::<WsFrameMetadata>(), 24);
    assert_eq!(offset_of!(WsFrameMetadata, rendered_time_us), 0);
    assert_eq!(offset_of!(WsFrameMetadata, backend_used), 8);
    assert_eq!(offset_of!(WsFrameMetadata, render_ms), 12);
    assert_eq!(offset_of!(WsFrameMetadata, readback_ms), 16);
    assert_eq!(offset_of!(WsFrameMetadata, flags), 20);
}

#[test]
fn create_rejects_null_pointers_abi_mismatch_and_wrong_struct_size() {
    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    assert_eq!(ws_engine_create(ptr::null(), &mut handle), WsStatus::NullPointer);
    assert!(handle.is_null());
    assert!(!read_last_error().is_empty());

    let cfg = default_config();
    assert_eq!(ws_engine_create(&cfg, ptr::null_mut()), WsStatus::NullPointer);

    let mut bad_abi = default_config();
    bad_abi.abi_version = 99;
    assert_eq!(ws_engine_create(&bad_abi, &mut handle), WsStatus::AbiMismatch);
    assert!(handle.is_null());
    assert!(read_last_error().contains("ABI version mismatch"));

    let mut bad_size = default_config();
    bad_size.struct_size = 44;
    assert_eq!(
        ws_engine_create(&bad_size, &mut handle),
        WsStatus::InvalidArgument
    );
    assert!(handle.is_null());
    assert!(read_last_error().contains("struct_size"));
}

#[test]
fn null_destroy_and_free_string_are_safe_noops() {
    ws_engine_destroy(ptr::null_mut());
    ws_free_string(ptr::null_mut());
}

#[test]
fn apply_project_snapshot_valid_and_error_cases() {
    let engine = create_engine();
    let project_dir = CString::new("D:\\Projects\\Demo").unwrap();

    // Valid snapshot
    let bytes = MINIMAL_VALID_PROJECT_JSON.as_bytes();
    let status = ws_engine_apply_project_snapshot(
        engine,
        7,
        bytes.as_ptr() as *const c_char,
        bytes.len() as u64,
        project_dir.as_ptr(),
    );
    assert_eq!(status, WsStatus::Ok);
    assert!(read_last_error().is_empty());

    // Null pointer checks
    assert_eq!(
        ws_engine_apply_project_snapshot(
            ptr::null_mut(),
            8,
            bytes.as_ptr() as *const c_char,
            bytes.len() as u64,
            project_dir.as_ptr(),
        ),
        WsStatus::NullPointer
    );
    assert_eq!(
        ws_engine_apply_project_snapshot(engine, 8, ptr::null(), 10, project_dir.as_ptr()),
        WsStatus::NullPointer
    );
    assert_eq!(
        ws_engine_apply_project_snapshot(
            engine,
            8,
            bytes.as_ptr() as *const c_char,
            bytes.len() as u64,
            ptr::null(),
        ),
        WsStatus::NullPointer
    );

    // Invalid UTF-8 bytes -> ProjectParse
    let bad_utf8: [u8; 4] = [0xFF, 0xFE, 0xFD, 0x00];
    assert_eq!(
        ws_engine_apply_project_snapshot(
            engine,
            9,
            bad_utf8.as_ptr() as *const c_char,
            3,
            project_dir.as_ptr(),
        ),
        WsStatus::ProjectParse
    );
    assert!(read_last_error().contains("UTF-8"));

    // Malformed JSON -> ProjectParse
    let bad_json = b"{ not valid json";
    assert_eq!(
        ws_engine_apply_project_snapshot(
            engine,
            10,
            bad_json.as_ptr() as *const c_char,
            bad_json.len() as u64,
            project_dir.as_ptr(),
        ),
        WsStatus::ProjectParse
    );
    assert!(!read_last_error().is_empty());

    // Future schemaVersion -> ProjectParse
    let future_json = br#"{"schemaVersion": 99, "canvas": {"width": 1920, "height": 1080, "fps": 60}}"#;
    assert_eq!(
        ws_engine_apply_project_snapshot(
            engine,
            11,
            future_json.as_ptr() as *const c_char,
            future_json.len() as u64,
            project_dir.as_ptr(),
        ),
        WsStatus::ProjectParse
    );

    ws_engine_destroy(engine);
}

#[test]
fn preview_render_frame_valid_rgba_bgra_and_buffer_guards() {
    let engine = create_engine();
    let project_dir = CString::new("D:\\Projects\\Demo").unwrap();
    let bytes = MINIMAL_VALID_PROJECT_JSON.as_bytes();
    assert_eq!(
        ws_engine_apply_project_snapshot(
            engine,
            1,
            bytes.as_ptr() as *const c_char,
            bytes.len() as u64,
            project_dir.as_ptr(),
        ),
        WsStatus::Ok
    );

    let width = 320u32;
    let height = 180u32;
    let expected_len = (width * height * 4) as usize;
    let mut buf = vec![0u8; expected_len];
    let mut stride = 0u32;
    let mut meta = WsFrameMetadata::default();

    // RGBA (bgra_swizzle = 0)
    let status = ws_preview_render_frame(
        engine,
        1_500_000,
        width,
        height,
        0,
        buf.as_mut_ptr(),
        buf.len(),
        &mut stride,
        &mut meta,
    );
    assert_eq!(status, WsStatus::Ok);
    assert_eq!(stride, width * 4);
    assert_eq!(meta.rendered_time_us, 1_500_000);
    assert_eq!(meta.backend_used, BACKEND_PLACEHOLDER);
    assert_eq!(meta.flags & FRAME_FLAG_PLACEHOLDER, FRAME_FLAG_PLACEHOLDER);
    assert_eq!(meta.flags & FRAME_FLAG_BGRA, 0);

    // Top-left border pixel is Border.Subtle #262930 RGBA
    assert_eq!(&buf[0..4], &[0x26, 0x29, 0x30, 0xFF]);
    // Interior matte pixel is Surface.CanvasStage #0D0E11 RGBA
    let center_offset = (((height / 2) * width + (width / 2)) * 4) as usize;
    assert_eq!(&buf[center_offset..center_offset + 4], &[0x0D, 0x0E, 0x11, 0xFF]);

    // BGRA (bgra_swizzle = 1)
    let status = ws_preview_render_frame(
        engine,
        2_000_000,
        width,
        height,
        1,
        buf.as_mut_ptr(),
        buf.len(),
        &mut stride,
        &mut meta,
    );
    assert_eq!(status, WsStatus::Ok);
    assert_eq!(meta.rendered_time_us, 2_000_000);
    assert_eq!(meta.flags & FRAME_FLAG_BGRA, FRAME_FLAG_BGRA);
    // Border #262930 in BGRA -> [0x30, 0x29, 0x26, 0xFF]
    assert_eq!(&buf[0..4], &[0x30, 0x29, 0x26, 0xFF]);
    // Interior matte #0D0E11 in BGRA -> [0x11, 0x0E, 0x0D, 0xFF]
    assert_eq!(&buf[center_offset..center_offset + 4], &[0x11, 0x0E, 0x0D, 0xFF]);

    // BufferTooSmall must not write past provided buffer (canary check)
    let mut canary = vec![0xA5u8; 128];
    assert_eq!(
        ws_preview_render_frame(
            engine,
            0,
            width,
            height,
            1,
            canary.as_mut_ptr(),
            64,
            &mut stride,
            &mut meta,
        ),
        WsStatus::BufferTooSmall
    );
    assert!(canary.iter().all(|&b| b == 0xA5));

    // Zero dimensions -> InvalidArgument
    assert_eq!(
        ws_preview_render_frame(
            engine,
            0,
            0,
            height,
            0,
            buf.as_mut_ptr(),
            buf.len(),
            &mut stride,
            &mut meta,
        ),
        WsStatus::InvalidArgument
    );

    // Null pointer -> NullPointer
    assert_eq!(
        ws_preview_render_frame(
            engine,
            0,
            width,
            height,
            0,
            ptr::null_mut(),
            buf.len(),
            &mut stride,
            &mut meta,
        ),
        WsStatus::NullPointer
    );

    ws_engine_destroy(engine);
}

#[test]
fn get_capabilities_reports_defaults_and_revision_and_frees_string() {
    let engine = create_engine();
    let project_dir = CString::new("D:\\Projects\\Demo").unwrap();
    let bytes = MINIMAL_VALID_PROJECT_JSON.as_bytes();
    assert_eq!(
        ws_engine_apply_project_snapshot(
            engine,
            42,
            bytes.as_ptr() as *const c_char,
            bytes.len() as u64,
            project_dir.as_ptr(),
        ),
        WsStatus::Ok
    );

    let mut out_json: *mut c_char = ptr::null_mut();
    assert_eq!(ws_engine_get_capabilities(engine, &mut out_json), WsStatus::Ok);
    assert!(!out_json.is_null());

    let json_str = unsafe { CStr::from_ptr(out_json) }.to_str().unwrap().to_owned();
    ws_free_string(out_json);

    let parsed: serde_json::Value = serde_json::from_str(&json_str).unwrap();
    assert_eq!(parsed["abiVersion"], 1);
    assert_eq!(parsed["snapshotRevision"], 42);
    assert_eq!(parsed["pcmLruBytes"], DEFAULT_PCM_LRU_BYTES);
    assert_eq!(parsed["spectrumLruBytes"], DEFAULT_SPECTRUM_LRU_BYTES);
    assert_eq!(parsed["diskCacheCapBytes"], DEFAULT_DISK_CACHE_CAP_BYTES);
    assert_eq!(parsed["checkpointIntervalSec"], DEFAULT_CHECKPOINT_INTERVAL_SEC);
    assert_eq!(parsed["isSoftwareFallback"], true);

    assert_eq!(
        ws_engine_get_capabilities(ptr::null_mut(), &mut out_json),
        WsStatus::NullPointer
    );

    ws_engine_destroy(engine);
}

#[test]
fn thread_local_last_error_is_isolated_across_threads() {
    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    assert_eq!(ws_engine_create(ptr::null(), &mut handle), WsStatus::NullPointer);
    let main_err = read_last_error();
    assert!(!main_err.is_empty());

    let other_thread_err = std::thread::spawn(|| read_last_error()).join().unwrap();
    assert!(
        other_thread_err.is_empty(),
        "new thread should start with empty last error"
    );

    assert_eq!(read_last_error(), main_err);
}

static CAPTURED_LOGS: OnceLock<Mutex<Vec<(i32, String, String)>>> = OnceLock::new();

extern "C" fn test_log_callback(level: i32, target: *const c_char, message: *const c_char) {
    let t = if target.is_null() {
        String::new()
    } else {
        unsafe { CStr::from_ptr(target) }.to_string_lossy().into_owned()
    };
    let m = if message.is_null() {
        String::new()
    } else {
        unsafe { CStr::from_ptr(message) }.to_string_lossy().into_owned()
    };
    let store = CAPTURED_LOGS.get_or_init(|| Mutex::new(Vec::new()));
    store.lock().unwrap().push((level, t, m));
}

#[test]
fn log_callback_captures_engine_events_and_clears_cleanly() {
    let store = CAPTURED_LOGS.get_or_init(|| Mutex::new(Vec::new()));
    store.lock().unwrap().clear();

    assert_eq!(ws_set_log_callback(Some(test_log_callback)), WsStatus::Ok);
    let engine = create_engine();
    ws_engine_destroy(engine);
    assert_eq!(ws_set_log_callback(None), WsStatus::Ok);

    let logs = store.lock().unwrap();
    assert!(
        logs.iter().any(|(_, target, msg)| target == "ws_engine_create" && msg.contains("engine created")),
        "expected ws_engine_create log entry, got {:?}",
        *logs
    );
}
