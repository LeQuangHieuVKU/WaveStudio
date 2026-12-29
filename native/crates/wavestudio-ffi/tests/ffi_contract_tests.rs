use std::ffi::{c_char, CStr, CString};
use std::fs;
use std::mem::{offset_of, size_of};
use std::path::PathBuf;
use std::ptr;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Mutex, OnceLock};
use std::time::{SystemTime, UNIX_EPOCH};

use wavestudio_audio::{write_synthetic_wav_pcm16, AudioSourceReader};
use wavestudio_core::EngineProjectState;
use wavestudio_engine::abi::{
    WsEngineConfig, WsEngineHandle, WsExportJobHandle, WsExportProgress, WsFrameMetadata,
    WsPlaybackState, WsStatus, BACKEND_DX12_HARDWARE, BACKEND_DX12_WARP, BACKEND_PLACEHOLDER,
    DEFAULT_CHECKPOINT_INTERVAL_SEC, DEFAULT_DISK_CACHE_CAP_BYTES, DEFAULT_PCM_LRU_BYTES,
    DEFAULT_SPECTRUM_LRU_BYTES, FRAME_FLAG_BGRA, FRAME_FLAG_PLACEHOLDER, WS_ABI_VERSION,
};
use wavestudio_engine::export_ffi::build_export_providers;
use wavestudio_engine::{
    ws_engine_apply_project_snapshot, ws_engine_create, ws_engine_destroy,
    ws_engine_get_audio_analysis_summary, ws_engine_get_capabilities, ws_engine_list_adapters,
    ws_engine_probe_encoders, ws_engine_probe_media, ws_engine_set_adapter_preference,
    ws_engine_set_ffmpeg_paths, ws_export_cancel, ws_export_destroy, ws_export_get_error,
    ws_export_poll_progress, ws_export_start, ws_free_string, ws_get_abi_version,
    ws_get_last_error, ws_playback_get_state, ws_playback_pause, ws_playback_play,
    ws_playback_seek, ws_playback_stop, ws_preview_render_frame, ws_set_log_callback,
};
use wavestudio_export::ExportAudioFrameEvaluator;
use wavestudio_render::{AdapterMode, FrameMediaProvider, UnifiedCompositor};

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

fn create_engine_with_mode(adapter_mode: u32) -> *mut WsEngineHandle {
    let mut cfg = default_config();
    cfg.preferred_adapter_mode = adapter_mode;
    let mut handle: *mut WsEngineHandle = ptr::null_mut();
    let status = ws_engine_create(&cfg, &mut handle);
    assert_eq!(status, WsStatus::Ok);
    assert!(!handle.is_null());
    handle
}

fn create_engine() -> *mut WsEngineHandle {
    create_engine_with_mode(0)
}

fn make_temp_dir(label: &str) -> PathBuf {
    static COUNTER: AtomicU64 = AtomicU64::new(0);
    let nanos = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_nanos();
    let id = COUNTER.fetch_add(1, Ordering::Relaxed);
    let dir = std::env::temp_dir().join(format!("ws_ffi_test_{label}_{nanos}_{id}"));
    fs::create_dir_all(&dir).unwrap();
    dir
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

const LIVE_VISUALIZER_PROJECT_JSON: &str = r##"{
  "schemaVersion": 1,
  "projectId": "p3-live-viz",
  "name": "Live WGPU Preview",
  "canvas": { "aspectPreset": "Landscape16x9", "width": 1920, "height": 1080, "fps": 60 },
  "workArea": { "startUs": 0, "endUs": 10000000 },
  "tracks": [
    {
      "id": "t_viz",
      "name": "Circle",
      "type": "Visualizer",
      "zOrder": 10,
      "isVisible": true,
      "isMuted": false,
      "isLocked": false,
      "clips": [
        {
          "id": "c_viz",
          "name": "Circle",
          "type": "Visualizer",
          "enabled": true,
          "startUs": 0,
          "durationUs": 10000000,
          "sourceInUs": 0,
          "sourceOutUs": 10000000,
          "visualizer": {
            "style": "Circle",
            "primaryColor": "#3B82F6",
            "secondaryColor": "#EC4899",
            "size": 0.45,
            "barCount": 64
          }
        }
      ]
    },
    {
      "id": "t_text",
      "name": "Title",
      "type": "Text",
      "zOrder": 20,
      "isVisible": true,
      "isMuted": false,
      "isLocked": false,
      "clips": [
        {
          "id": "c_text",
          "name": "Title",
          "type": "Text",
          "enabled": true,
          "startUs": 0,
          "durationUs": 10000000,
          "sourceInUs": 0,
          "sourceOutUs": 10000000,
          "text": {
            "content": "WAVESTUDIO",
            "fontFamily": "Segoe UI",
            "fontSize": 48,
            "fontWeight": "Bold",
            "alignment": "Center",
            "color": "#FFFFFF"
          }
        }
      ]
    }
  ]
}"##;

#[test]
fn abi_version_is_v1() {
    assert_eq!(ws_get_abi_version(), 1);
    assert_eq!(WS_ABI_VERSION, 1);
}

#[test]
fn struct_sizes_and_offsets_match_abi_v1_all_phases() {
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

    // Phase 2 exact 48-byte WsPlaybackState (#96/#97)
    assert_eq!(size_of::<WsPlaybackState>(), 48);
    assert_eq!(offset_of!(WsPlaybackState, time_us), 0);
    assert_eq!(offset_of!(WsPlaybackState, is_playing), 8);
    assert_eq!(offset_of!(WsPlaybackState, bass_level), 12);
    assert_eq!(offset_of!(WsPlaybackState, mid_level), 16);
    assert_eq!(offset_of!(WsPlaybackState, treble_level), 20);
    assert_eq!(offset_of!(WsPlaybackState, beat_active), 24);
    assert_eq!(offset_of!(WsPlaybackState, active_bass_pulse_scale), 28);
    assert_eq!(offset_of!(WsPlaybackState, active_beat_flash_alpha), 32);
    assert_eq!(offset_of!(WsPlaybackState, _reserved), 36);
    assert_eq!(offset_of!(WsPlaybackState, audio_underrun_count), 40);

    // Phase 4 exact 64-byte WsExportProgress (#112/#113)
    assert_eq!(size_of::<WsExportProgress>(), 64);
    assert_eq!(offset_of!(WsExportProgress, state), 0);
    assert_eq!(offset_of!(WsExportProgress, encoder_used), 4);
    assert_eq!(offset_of!(WsExportProgress, render_backend), 8);
    assert_eq!(offset_of!(WsExportProgress, error_code), 12);
    assert_eq!(offset_of!(WsExportProgress, frames_rendered), 16);
    assert_eq!(offset_of!(WsExportProgress, total_frames), 24);
    assert_eq!(offset_of!(WsExportProgress, encoded_time_us), 32);
    assert_eq!(offset_of!(WsExportProgress, total_duration_us), 40);
    assert_eq!(offset_of!(WsExportProgress, eta_ms), 48);
    assert_eq!(offset_of!(WsExportProgress, _reserved), 56);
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
    ws_export_destroy(ptr::null_mut());
    ws_free_string(ptr::null_mut());
}

#[test]
fn apply_project_snapshot_valid_and_error_cases() {
    let engine = create_engine();
    let project_dir = CString::new("D:\\Projects\\Demo").unwrap();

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

    let future_json =
        br#"{"schemaVersion": 99, "canvas": {"width": 1920, "height": 1080, "fps": 60}}"#;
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
fn preview_render_frame_empty_matte_rgba_bgra_and_buffer_guards() {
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
    assert_eq!(&buf[0..4], &[0x26, 0x29, 0x30, 0xFF]);
    let center_offset = (((height / 2) * width + (width / 2)) * 4) as usize;
    assert_eq!(&buf[center_offset..center_offset + 4], &[0x0D, 0x0E, 0x11, 0xFF]);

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
    assert_eq!(meta.flags & FRAME_FLAG_BGRA, FRAME_FLAG_BGRA);
    assert_eq!(&buf[0..4], &[0x30, 0x29, 0x26, 0xFF]);
    assert_eq!(&buf[center_offset..center_offset + 4], &[0x11, 0x0E, 0x0D, 0xFF]);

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

    ws_engine_destroy(engine);
}

#[test]
fn preview_render_frame_live_wgpu_compositor_is_deterministic_on_warp() {
    let engine = create_engine_with_mode(3); // WarpSoftware
    let project_dir = CString::new("D:\\Projects\\Demo").unwrap();
    let bytes = LIVE_VISUALIZER_PROJECT_JSON.as_bytes();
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
    let len = (width * height * 4) as usize;
    let mut frame_a = vec![0u8; len];
    let mut frame_b = vec![0u8; len];
    let mut stride = 0u32;
    let mut meta_a = WsFrameMetadata::default();
    let mut meta_b = WsFrameMetadata::default();

    assert_eq!(
        ws_preview_render_frame(
            engine,
            500_000,
            width,
            height,
            1,
            frame_a.as_mut_ptr(),
            frame_a.len(),
            &mut stride,
            &mut meta_a,
        ),
        WsStatus::Ok
    );
    assert_eq!(
        ws_preview_render_frame(
            engine,
            500_000,
            width,
            height,
            1,
            frame_b.as_mut_ptr(),
            frame_b.len(),
            &mut stride,
            &mut meta_b,
        ),
        WsStatus::Ok
    );

    assert!(meta_a.backend_used == BACKEND_DX12_WARP || meta_a.backend_used == BACKEND_DX12_HARDWARE);
    assert_eq!(meta_a.flags & FRAME_FLAG_PLACEHOLDER, 0);
    assert_eq!(meta_a.flags & FRAME_FLAG_BGRA, FRAME_FLAG_BGRA);
    assert_eq!(frame_a, frame_b, "live wgpu preview must be bit-for-bit deterministic");
    assert!(
        frame_a.chunks_exact(4).any(|p| p[0] > 30 || p[1] > 30 || p[2] > 30),
        "live visualizer + text frame should have visible non-black pixels"
    );

    ws_engine_destroy(engine);
}

#[test]
fn list_adapters_set_preference_and_get_capabilities_match_csharp_dto_schemas() {
    // 1. ws_engine_list_adapters emits exact snake_case GpuAdapterDto fields
    let mut adapters_ptr: *mut c_char = ptr::null_mut();
    assert_eq!(ws_engine_list_adapters(&mut adapters_ptr), WsStatus::Ok);
    assert!(!adapters_ptr.is_null());
    let adapters_str = unsafe { CStr::from_ptr(adapters_ptr) }.to_str().unwrap().to_owned();
    ws_free_string(adapters_ptr);
    let adapters: Vec<serde_json::Value> = serde_json::from_str(&adapters_str).unwrap();
    assert!(!adapters.is_empty());
    assert!(adapters[0]["adapter_name"].is_string());
    assert!(adapters[0]["vendor_id"].is_u64());
    assert!(adapters[0]["device_type"].is_string());
    assert!(adapters[0]["is_software_fallback"].is_boolean());
    assert!(adapters[0]["max_texture_dimension_2d"].is_u64());
    assert_eq!(adapters[0]["backend"], "DX12");

    // 2. Capabilities + adapter preference switch to WARP
    let engine = create_engine_with_mode(3);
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

    assert_eq!(ws_engine_set_adapter_preference(engine, 0, ptr::null()), WsStatus::Ok);
    assert_eq!(ws_engine_set_adapter_preference(engine, 99, ptr::null()), WsStatus::InvalidArgument);

    ws_engine_destroy(engine);
}

#[test]
fn playback_transport_state_transitions_and_audio_analysis_and_media_probe() {
    let dir = make_temp_dir("p2_ffi");
    let wav_path = dir.join("song.wav");
    write_synthetic_wav_pcm16(&wav_path, 3).unwrap();

    let engine = create_engine();

    // Probe valid audio media
    let c_wav = CString::new(wav_path.to_string_lossy().as_ref()).unwrap();
    let c_audio = CString::new("Audio").unwrap();
    let mut probe_ptr: *mut c_char = ptr::null_mut();
    assert_eq!(
        ws_engine_probe_media(engine, c_wav.as_ptr(), c_audio.as_ptr(), &mut probe_ptr),
        WsStatus::Ok
    );
    let probe_str = unsafe { CStr::from_ptr(probe_ptr) }.to_str().unwrap().to_owned();
    ws_free_string(probe_ptr);
    let probe_val: serde_json::Value = serde_json::from_str(&probe_str).unwrap();
    assert_eq!(probe_val["exists"], true);
    assert_eq!(probe_val["readable"], true);
    assert_eq!(probe_val["categoryMatch"], true);
    assert_eq!(probe_val["mediaType"], "Audio");
    assert_eq!(probe_val["durationUs"], 3_000_000);

    // Apply project with this audio asset and fetch AudioAnalysisSummaryDto
    let project_json = serde_json::json!({
        "schemaVersion": 1,
        "projectId": "p2-audio-test",
        "name": "Audio Test",
        "canvas": { "aspectPreset": "Landscape16x9", "width": 1920, "height": 1080, "fps": 60 },
        "workArea": { "startUs": 0, "endUs": 3000000 },
        "primaryAudioAssetId": "asset_song",
        "assets": [{
            "id": "asset_song",
            "type": "Audio",
            "displayName": "song.wav",
            "path": "song.wav",
            "pathMode": "Relative",
            "durationUs": 3000000
        }],
        "tracks": []
    })
    .to_string();

    let c_dir = CString::new(dir.to_string_lossy().as_ref()).unwrap();
    assert_eq!(
        ws_engine_apply_project_snapshot(
            engine,
            1,
            project_json.as_ptr() as *const c_char,
            project_json.len() as u64,
            c_dir.as_ptr(),
        ),
        WsStatus::Ok
    );

    let c_asset = CString::new("asset_song").unwrap();
    let mut summary_ptr: *mut c_char = ptr::null_mut();
    assert_eq!(
        ws_engine_get_audio_analysis_summary(engine, c_asset.as_ptr(), 64, &mut summary_ptr),
        WsStatus::Ok
    );
    let summary_str = unsafe { CStr::from_ptr(summary_ptr) }.to_str().unwrap().to_owned();
    ws_free_string(summary_ptr);
    let summary: serde_json::Value = serde_json::from_str(&summary_str).unwrap();
    assert_eq!(summary["assetId"], "asset_song");
    assert_eq!(summary["isComplete"], true);
    assert_eq!(summary["totalDurationUs"], 3_000_000);
    assert_eq!(summary["peakMin"].as_array().unwrap().len(), 64);
    assert_eq!(summary["peakMax"].as_array().unwrap().len(), 64);

    // Playback state transitions: seek -> play -> pause -> stop
    assert_eq!(ws_playback_seek(engine, 1_250_000), WsStatus::Ok);
    let mut st = WsPlaybackState::default();
    assert_eq!(ws_playback_get_state(engine, &mut st), WsStatus::Ok);
    assert_eq!(st.time_us, 1_250_000);
    assert_eq!(st.is_playing, 0);

    assert_eq!(ws_playback_play(engine), WsStatus::Ok);
    assert_eq!(ws_playback_get_state(engine, &mut st), WsStatus::Ok);
    assert_eq!(st.is_playing, 1);

    assert_eq!(ws_playback_pause(engine), WsStatus::Ok);
    assert_eq!(ws_playback_get_state(engine, &mut st), WsStatus::Ok);
    assert_eq!(st.is_playing, 0);

    assert_eq!(ws_playback_stop(engine), WsStatus::Ok);
    assert_eq!(ws_playback_get_state(engine, &mut st), WsStatus::Ok);
    assert_eq!(st.time_us, 0);
    assert_eq!(st.is_playing, 0);

    ws_engine_destroy(engine);
    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn ffmpeg_paths_probe_encoders_and_export_ffi_error_and_null_guards() {
    let engine = create_engine();

    // Clearing FFmpeg paths succeeds cleanly
    assert_eq!(
        ws_engine_set_ffmpeg_paths(engine, ptr::null(), ptr::null()),
        WsStatus::Ok
    );

    // Non-existent explicit FFmpeg path returns FfmpegNotFound
    let bad_ff = CString::new("C:\\nonexistent_wavestudio_dir\\ffmpeg.exe").unwrap();
    let bad_fp = CString::new("C:\\nonexistent_wavestudio_dir\\ffprobe.exe").unwrap();
    assert_eq!(
        ws_engine_set_ffmpeg_paths(engine, bad_ff.as_ptr(), bad_fp.as_ptr()),
        WsStatus::FfmpegNotFound
    );

    // Probe encoders without FFmpeg returns FfmpegNotFound cleanly (or Ok if user installed FFmpeg)
    let mut enc_ptr: *mut c_char = ptr::null_mut();
    let enc_status = ws_engine_probe_encoders(engine, &mut enc_ptr);
    if enc_status == WsStatus::Ok {
        assert!(!enc_ptr.is_null());
        ws_free_string(enc_ptr);
    } else {
        assert_eq!(enc_status, WsStatus::FfmpegNotFound);
        assert!(enc_ptr.is_null());
    }

    // Export FFI guards
    let mut job: *mut WsExportJobHandle = ptr::null_mut();
    assert_eq!(
        ws_export_start(engine, ptr::null(), &mut job),
        WsStatus::NullPointer
    );
    let bad_cfg = CString::new("{ broken json").unwrap();
    assert_eq!(
        ws_export_start(engine, bad_cfg.as_ptr(), &mut job),
        WsStatus::InvalidArgument
    );
    assert!(job.is_null());

    let mut progress = WsExportProgress::default();
    assert_eq!(
        ws_export_poll_progress(ptr::null_mut(), &mut progress),
        WsStatus::NullPointer
    );
    assert_eq!(ws_export_cancel(ptr::null_mut()), WsStatus::NullPointer);
    let mut err_ptr: *mut c_char = ptr::null_mut();
    assert_eq!(
        ws_export_get_error(ptr::null_mut(), &mut err_ptr),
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

    let other_thread_err = std::thread::spawn(read_last_error).join().unwrap();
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
        logs.iter()
            .any(|(_, target, msg)| target == "ws_engine_create" && msg.contains("engine created")),
        "expected ws_engine_create log entry, got {:?}",
        *logs
    );
}

#[test]
fn export_ffi_shared_providers_match_preview_blake3_hash_with_real_wav_png_and_effects() {
    let dir = make_temp_dir("p4_export_parity");
    let wav_path = dir.join("track.wav");
    write_synthetic_wav_pcm16(&wav_path, 3).unwrap();

    // Generate a real textured 64x64 RGBA PNG image on disk.
    let png_path = dir.join("cover.png");
    let img = image::RgbaImage::from_fn(64, 64, |x, y| {
        image::Rgba([
            ((x * 4) % 256) as u8,
            ((y * 4) % 256) as u8,
            (((x + y) * 2) % 256) as u8,
            255,
        ])
    });
    img.save(&png_path).unwrap();

    let project_json = serde_json::json!({
        "schemaVersion": 1,
        "projectId": "p4-ffi-parity",
        "name": "Preview Export FFI Parity",
        "canvas": { "aspectPreset": "Landscape16x9", "width": 1920, "height": 1080, "fps": 60 },
        "workArea": { "startUs": 0, "endUs": 3000000 },
        "primaryAudioAssetId": "asset_wav",
        "assets": [
            {
                "id": "asset_wav",
                "type": "Audio",
                "displayName": "track.wav",
                "path": "track.wav",
                "pathMode": "Relative",
                "durationUs": 3000000
            },
            {
                "id": "asset_png",
                "type": "Image",
                "displayName": "cover.png",
                "path": "cover.png",
                "pathMode": "Relative",
                "width": 64,
                "height": 64
            }
        ],
        "tracks": [
            {
                "id": "t_audio",
                "name": "Audio",
                "type": "Audio",
                "zOrder": 0,
                "isVisible": true,
                "isMuted": false,
                "isLocked": false,
                "clips": [{
                    "id": "c_audio",
                    "name": "Track",
                    "type": "Audio",
                    "assetId": "asset_wav",
                    "enabled": true,
                    "startUs": 0,
                    "durationUs": 3000000,
                    "sourceInUs": 0,
                    "sourceOutUs": 3000000
                }]
            },
            {
                "id": "t_bg",
                "name": "Background Image",
                "type": "Image",
                "zOrder": 10,
                "isVisible": true,
                "isMuted": false,
                "isLocked": false,
                "clips": [{
                    "id": "c_bg",
                    "name": "Cover",
                    "type": "Image",
                    "assetId": "asset_png",
                    "enabled": true,
                    "startUs": 0,
                    "durationUs": 3000000,
                    "sourceInUs": 0,
                    "sourceOutUs": 3000000
                }]
            },
            {
                "id": "t_viz",
                "name": "Circle Visualizer",
                "type": "Visualizer",
                "zOrder": 20,
                "isVisible": true,
                "isMuted": false,
                "isLocked": false,
                "clips": [{
                    "id": "c_viz",
                    "name": "Circle",
                    "type": "Visualizer",
                    "enabled": true,
                    "startUs": 0,
                    "durationUs": 3000000,
                    "sourceInUs": 0,
                    "sourceOutUs": 3000000,
                    "visualizer": {
                        "style": "Circle",
                        "primaryColor": "#3B82F6",
                        "secondaryColor": "#EC4899",
                        "size": 0.45,
                        "barCount": 64
                    }
                }]
            },
            {
                "id": "t_fx_pulse",
                "name": "Bass Pulse",
                "type": "Effect",
                "zOrder": 30,
                "isVisible": true,
                "isMuted": false,
                "isLocked": false,
                "clips": [{
                    "id": "c_fx_pulse",
                    "name": "Bass Pulse",
                    "type": "Effect",
                    "enabled": true,
                    "startUs": 0,
                    "durationUs": 3000000,
                    "sourceInUs": 0,
                    "sourceOutUs": 3000000,
                    "effect": {
                        "kind": "BassPulse",
                        "targeting": { "mode": "AllBelow", "targetTrackIds": [] },
                        "intensity": { "value": 0.25 }
                    }
                }]
            },
            {
                "id": "t_fx_flash",
                "name": "Beat Flash",
                "type": "Effect",
                "zOrder": 40,
                "isVisible": true,
                "isMuted": false,
                "isLocked": false,
                "clips": [{
                    "id": "c_fx_flash",
                    "name": "Beat Flash",
                    "type": "Effect",
                    "enabled": true,
                    "startUs": 0,
                    "durationUs": 3000000,
                    "sourceInUs": 0,
                    "sourceOutUs": 3000000,
                    "effect": {
                        "kind": "BeatFlash",
                        "targeting": { "mode": "SpecificTrack", "targetTrackIds": ["t_bg"] },
                        "color": "#FFFFFF",
                        "flashIntensity": { "value": 0.45 }
                    }
                }]
            },
            {
                "id": "t_text",
                "name": "Title",
                "type": "Text",
                "zOrder": 50,
                "isVisible": true,
                "isMuted": false,
                "isLocked": false,
                "clips": [{
                    "id": "c_text",
                    "name": "Title",
                    "type": "Text",
                    "enabled": true,
                    "startUs": 0,
                    "durationUs": 3000000,
                    "sourceInUs": 0,
                    "sourceOutUs": 3000000,
                    "text": {
                        "content": "WAVESTUDIO",
                        "fontFamily": "Segoe UI",
                        "fontSize": 48,
                        "fontWeight": "Bold",
                        "alignment": "Center",
                        "color": "#FFFFFF"
                    }
                }]
            }
        ]
    })
    .to_string();

    let engine = create_engine_with_mode(3); // WarpSoftware for exact bit parity
    let dir_str = dir.to_string_lossy().into_owned();
    let c_dir = CString::new(dir_str.as_str()).unwrap();
    assert_eq!(
        ws_engine_apply_project_snapshot(
            engine,
            1,
            project_json.as_ptr() as *const c_char,
            project_json.len() as u64,
            c_dir.as_ptr(),
        ),
        WsStatus::Ok
    );

    let width = 320u32;
    let height = 180u32;
    let frame_len = (width * height * 4) as usize;
    let sample_time_us = 1_000_000i64;

    // 1. Render via ws_preview_render_frame (RGBA, bgra_swizzle = 0)
    let mut preview_rgba = vec![0u8; frame_len];
    let mut stride = 0u32;
    let mut meta = WsFrameMetadata::default();
    assert_eq!(
        ws_preview_render_frame(
            engine,
            sample_time_us,
            width,
            height,
            0,
            preview_rgba.as_mut_ptr(),
            preview_rgba.len(),
            &mut stride,
            &mut meta,
        ),
        WsStatus::Ok
    );
    assert_eq!(meta.flags & FRAME_FLAG_PLACEHOLDER, 0);

    // 2. Build real export providers from the exact same engine handle + project snapshot
    let project_state: EngineProjectState = serde_json::from_str(&project_json).unwrap();
    let handle_ref = unsafe { &*engine };
    let mut providers = build_export_providers(handle_ref, &project_state, &dir_str);

    // Verify real WAV PCM audio is read (non-silent) and missing assets fall back to silence
    let mut pcm_buf = vec![0.0f32; 512];
    let frames_read = providers
        .audio_sources
        .read_stereo_f32("asset_wav", 48_000, &mut pcm_buf)
        .unwrap();
    assert!(frames_read > 0);
    assert!(
        pcm_buf.iter().any(|s| s.abs() > 1e-4),
        "real project WAV audio source must deliver non-silent PCM samples"
    );

    let mut silent_buf = vec![1.0f32; 64];
    let silent_frames = providers
        .audio_sources
        .read_stereo_f32("nonexistent_asset", 0, &mut silent_buf)
        .unwrap();
    assert_eq!(silent_frames, 32);
    assert!(
        silent_buf.iter().all(|&s| s == 0.0),
        "absent audio asset must fall back cleanly to silence"
    );

    // Verify media provider resolves the real 64x64 PNG image clip
    let bg_clip = &project_state.tracks[1].clips[0];
    let resolved_img = providers
        .media_provider
        .resolve_clip_frame(bg_clip, sample_time_us)
        .expect("export media provider must resolve real PNG image clip");
    assert_eq!((resolved_img.width, resolved_img.height), (64, 64));

    // Verify deterministic audio analysis evaluator produces real WAV energy
    let export_audio_state = providers.audio_evaluator.evaluate_at(sample_time_us);
    assert!(
        export_audio_state.bass > 0.0
            || export_audio_state.mid > 0.0
            || export_audio_state.treble > 0.0
            || export_audio_state.waveform_samples.iter().any(|s| s.abs() > 1e-4),
        "export audio evaluator must produce real WAV audio analysis state"
    );

    // 3. Render export frame via an isolated WARP UnifiedCompositor (exact same path as ExportJobHandle)
    let mut export_compositor = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let mut export_rgba = vec![0u8; frame_len];
    export_compositor
        .render_export_frame(
            &project_state,
            sample_time_us,
            &export_audio_state,
            &providers.media_provider,
            width,
            height,
            &mut export_rgba,
        )
        .unwrap();

    // 4. Assert exact BLAKE3 frame hash identity: Preview(T) == Export(T)
    let preview_hash = blake3::hash(&preview_rgba);
    let export_hash = blake3::hash(&export_rgba);
    assert_eq!(
        preview_hash, export_hash,
        "ws_preview_render_frame and export_ffi shared providers must produce identical BLAKE3 frame hashes"
    );

    ws_engine_destroy(engine);
    let _ = fs::remove_dir_all(&dir);
}
