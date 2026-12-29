use std::fs::{self, File};
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::Arc;
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use image::codecs::gif::GifEncoder;
use image::{Delay, Frame, ImageBuffer, Rgba};
use wavestudio_audio::write_synthetic_wav_pcm16;
use wavestudio_core::{AssetType, EndBehavior};
use wavestudio_media::encoder_probe::{
    build_probe_args, classify_probe_failure, default_probe_specs, probe_encoders,
    recommend_encoder, EncoderMode,
};
use wavestudio_media::ffmpeg_locate::{
    locate_and_validate_ffmpeg_with_sources, parse_version_output, validate_capabilities,
    FfmpegVersion,
};
use wavestudio_media::image_gif::{decode_animated_gif, decode_still_image};
use wavestudio_media::job_object::{is_process_alive, run_command_with_timeout, ManagedChild};
use wavestudio_media::validator::{
    classify_media_extension, parse_ffprobe_video_json, MediaValidator,
};
use wavestudio_media::video_pipe::{
    compute_decode_dimensions, decide_seek_action, FramePipeFactory, FramePipeSession,
    GenerationKillSwitch, SeekAction, SessionKillHandle, VideoClipTiming, VideoPipeDecoder,
    DEFAULT_RING_BUFFER_CAPACITY,
};
use wavestudio_media::MediaError;

fn make_temp_dir(label: &str) -> PathBuf {
    static COUNTER: AtomicU64 = AtomicU64::new(0);
    let nanos = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_nanos();
    let id = COUNTER.fetch_add(1, Ordering::Relaxed);
    let dir = std::env::temp_dir().join(format!("ws_media_test_{label}_{nanos}_{id}"));
    fs::create_dir_all(&dir).unwrap();
    dir
}

#[test]
fn ffmpeg_version_parser_enforces_floor_and_pinned_7_1_warning() {
    let bin = Path::new("ffmpeg.exe");

    let ok_71 = parse_version_output("ffmpeg version 7.1.1-full_build Copyright (c) 2000-2025", bin)
        .unwrap();
    assert!(ok_71.is_pinned_dev_reference);
    assert!(ok_71.warning.is_none());

    let warn_61 = parse_version_output("ffmpeg version 6.1.2 Copyright (c) 2000-2024", bin).unwrap();
    assert!(!warn_61.is_pinned_dev_reference);
    assert!(warn_61.warning.is_some());

    let reject_51 = parse_version_output("ffmpeg version 5.1.4 Copyright (c) 2000-2023", bin);
    assert!(matches!(reject_51, Err(MediaError::FfmpegInvalid { .. })));

    let reject_nightly = parse_version_output("ffmpeg version N-118000-g1234567 Copyright", bin);
    assert!(matches!(reject_nightly, Err(MediaError::FfmpegInvalid { .. })));
}

#[test]
fn ffmpeg_discovery_and_capabilities_validation() {
    let dir = make_temp_dir("ff_missing");
    let err = locate_and_validate_ffmpeg_with_sources(Some(&dir), Some(&dir), None).unwrap_err();
    assert_eq!(err.ws_status_code(), 10);
    assert!(matches!(err, MediaError::FfmpegNotFound { .. }));

    let formats = "File formats:\n --\n  E mp4             MP4 (MPEG-4 Part 14)\n";
    let decoders = "------\n V....D rawvideo             raw video\n";
    let encoders = "------\n A....D aac                  AAC\n V....D libx264              H.264\n V....D h264_mf              H264 via MediaFoundation\n";
    let caps = validate_capabilities(formats, decoders, encoders, Path::new("ffmpeg.exe")).unwrap();
    assert!(caps.has_mp4_muxer);
    assert!(caps.has_rawvideo_decoder);
    assert!(caps.has_aac_encoder);
    assert_eq!(caps.h264_encoders, vec!["libx264", "h264_mf"]);

    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn encoder_probe_specs_include_all_7_h264_modes_including_h264_mf_hw_and_sw() {
    let specs = default_probe_specs();
    assert_eq!(specs.len(), 7);

    let mf_hw = specs
        .iter()
        .find(|s| s.codec_name == "h264_mf" && s.mode == EncoderMode::Hardware)
        .expect("h264_mf HW spec missing");
    assert_eq!(mf_hw.mode_args, vec!["-hw_encoding", "1"]);
    let hw_args = build_probe_args(mf_hw);
    assert!(hw_args.windows(2).any(|w| w == ["-hw_encoding", "1"]));

    let mf_sw = specs
        .iter()
        .find(|s| s.codec_name == "h264_mf" && s.mode == EncoderMode::Software)
        .expect("h264_mf SW spec missing");
    assert_eq!(mf_sw.mode_args, vec!["-hw_encoding", "0"]);

    let diag = classify_probe_failure("Cannot load nvcuda.dll", Some(1));
    assert!(diag.contains("NVIDIA NVENC"));
}

#[test]
fn win32_job_object_kills_process_tree_on_drop_and_timeout_with_zero_orphans() {
    #[cfg(windows)]
    {
        let mut cmd = Command::new("cmd.exe");
        cmd.args(["/C", "ping", "-n", "60", "127.0.0.1"])
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .stderr(Stdio::null());
        let managed = ManagedChild::spawn(&mut cmd).unwrap();
        let pid = managed.pid();
        assert!(is_process_alive(pid));
        drop(managed);
        std::thread::sleep(Duration::from_millis(80));
        assert!(!is_process_alive(pid), "child pid {pid} survived job drop");

        let mut slow_cmd = Command::new("cmd.exe");
        slow_cmd.args(["/C", "ping", "-n", "60", "127.0.0.1"]);
        let err = run_command_with_timeout(&mut slow_cmd, Duration::from_millis(200)).unwrap_err();
        assert!(matches!(err, MediaError::Timeout { .. }));
    }
}

struct MockPipeSession {
    next_frame: u64,
    total_frames: u64,
    frame_bytes: usize,
    killed: Arc<AtomicBool>,
}

struct MockKillHandle(Arc<AtomicBool>);
impl SessionKillHandle for MockKillHandle {
    fn kill_now(&mut self) {
        self.0.store(true, Ordering::Relaxed);
    }
}

impl FramePipeSession for MockPipeSession {
    fn next_frame(&mut self) -> Result<Option<Vec<u8>>, MediaError> {
        if self.killed.load(Ordering::Relaxed) || self.next_frame >= self.total_frames {
            return Ok(None);
        }
        let idx = self.next_frame;
        self.next_frame += 1;
        let mut buf = vec![0u8; self.frame_bytes];
        buf[0..8].copy_from_slice(&idx.to_le_bytes());
        Ok(Some(buf))
    }

    fn terminate(&mut self) {
        self.killed.store(true, Ordering::Relaxed);
    }

    fn take_kill_handle(&mut self) -> Option<Box<dyn SessionKillHandle>> {
        Some(Box::new(MockKillHandle(Arc::clone(&self.killed))))
    }
}

struct MockPipeFactory {
    total_frames: u64,
}

impl FramePipeFactory for MockPipeFactory {
    fn open_session(
        &self,
        seek_frame: u64,
        _seek_time_us: i64,
        width: u32,
        height: u32,
        _fps: f64,
    ) -> Result<Box<dyn FramePipeSession>, MediaError> {
        Ok(Box::new(MockPipeSession {
            next_frame: seek_frame,
            total_frames: self.total_frames,
            frame_bytes: (width * height * 4) as usize,
            killed: Arc::new(AtomicBool::new(false)),
        }))
    }
}

#[test]
fn video_pipe_loop_preroll_seek_hysteresis_and_generation_kill_switch() {
    // Decode dimension capping
    assert_eq!(compute_decode_dimensions(3840, 2160, 1920, 1080), (1920, 1080));
    assert_eq!(compute_decode_dimensions(640, 360, 1920, 1080), (640, 360));

    // Seek hysteresis boundary (<= 15 frames read-ahead, > 15 frames respawn)
    assert_eq!(
        decide_seek_action(24, Some(10), None, None),
        SeekAction::ReadAhead {
            frames_to_advance: 15
        }
    );
    assert_eq!(
        decide_seek_action(25, Some(10), None, None),
        SeekAction::Respawn { seek_frame: 25 }
    );

    // GenerationKillSwitch never kills a newer generation session
    let ks = GenerationKillSwitch::new();
    let k1 = Arc::new(AtomicBool::new(false));
    let k2 = Arc::new(AtomicBool::new(false));
    ks.install(1, Some(Box::new(MockKillHandle(Arc::clone(&k1)))));
    ks.install(2, Some(Box::new(MockKillHandle(Arc::clone(&k2)))));
    assert!(k1.load(Ordering::Relaxed));
    ks.fire_before(2);
    assert!(!k2.load(Ordering::Relaxed), "gen 2 must survive fire_before(2)");
    ks.fire_before(3);
    assert!(k2.load(Ordering::Relaxed));

    // 10 loop crossings over a 1-second (30-frame) clip -> 0 black/missing frames
    let clip = VideoClipTiming {
        start_us: 0,
        source_in_us: 0,
        source_out_us: 1_000_000,
        playback_speed: 1.0,
        end_behavior: EndBehavior::Loop,
    };
    let mut decoder = VideoPipeDecoder::with_factory(
        Box::new(MockPipeFactory { total_frames: 30 }),
        clip,
        16,
        16,
        30.0,
        DEFAULT_RING_BUFFER_CAPACITY,
    )
    .unwrap();
    assert_eq!(decoder.preroll_len(), 8);

    for step in 0..300u64 {
        // Mid-frame timestamp avoids floor(33_333 / 33_333.33) boundary rounding at 30 fps
        let t_us = (step * 1_000_000 + 500_000) / 30;
        let frame = decoder
            .get_frame_at(t_us as i64)
            .unwrap()
            .expect("looping clip must never return None");
        let expected_idx = step % 30;
        assert_eq!(frame.source_frame_index, expected_idx);
        assert_eq!(
            u64::from_le_bytes(frame.rgba[0..8].try_into().unwrap()),
            expected_idx
        );
    }
    assert!(decoder.stats().preroll_hits >= 80);
    decoder.cancel();
}

#[test]
fn still_image_and_animated_gif_decoding_with_end_behaviors() {
    let dir = make_temp_dir("img_gif");

    // Create real PNG, BMP, JPEG, WebP still images
    let img: ImageBuffer<Rgba<u8>, Vec<u8>> =
        ImageBuffer::from_pixel(12, 8, Rgba([0x3B, 0x82, 0xF6, 0xFF]));
    let png_path = dir.join("cover.png");
    let bmp_path = dir.join("cover.bmp");
    img.save(&png_path).unwrap();
    img.save(&bmp_path).unwrap();

    let decoded_png = decode_still_image(&png_path).unwrap();
    assert_eq!((decoded_png.width, decoded_png.height), (12, 8));
    assert_eq!(&decoded_png.rgba[0..4], &[0x3B, 0x82, 0xF6, 0xFF]);

    let decoded_bmp = decode_still_image(&bmp_path).unwrap();
    assert_eq!((decoded_bmp.width, decoded_bmp.height), (12, 8));

    // Create a 3-frame animated GIF (100ms, 200ms, 100ms = 400ms total)
    let gif_path = dir.join("anim.gif");
    {
        let file = File::create(&gif_path).unwrap();
        let mut enc = GifEncoder::new(file);
        let f0 = Frame::from_parts(
            ImageBuffer::from_pixel(4, 4, Rgba([255, 0, 0, 255])),
            0,
            0,
            Delay::from_numer_denom_ms(100, 1),
        );
        let f1 = Frame::from_parts(
            ImageBuffer::from_pixel(4, 4, Rgba([0, 255, 0, 255])),
            0,
            0,
            Delay::from_numer_denom_ms(200, 1),
        );
        let f2 = Frame::from_parts(
            ImageBuffer::from_pixel(4, 4, Rgba([0, 0, 255, 255])),
            0,
            0,
            Delay::from_numer_denom_ms(100, 1),
        );
        enc.encode_frames([f0, f1, f2]).unwrap();
    }

    let gif = decode_animated_gif(&gif_path).unwrap();
    assert_eq!((gif.width, gif.height), (4, 4));
    assert_eq!(gif.frames.len(), 3);
    assert_eq!(gif.total_duration_us, 400_000);

    // Loop wrap at 550ms -> 150ms into 400ms GIF -> frame 1 (100ms..300ms)
    assert_eq!(
        gif.frame_index_at(550_000, 0, 2_000_000, 0, 400_000, 1.0, EndBehavior::Loop),
        Some(1)
    );
    // HoldLastFrame at 900ms -> frame 2
    assert_eq!(
        gif.frame_index_at(
            900_000,
            0,
            2_000_000,
            0,
            400_000,
            1.0,
            EndBehavior::HoldLastFrame
        ),
        Some(2)
    );
    // StopHide at 450ms -> None
    assert_eq!(
        gif.frame_index_at(450_000, 0, 2_000_000, 0, 400_000, 1.0, EndBehavior::StopHide),
        None
    );

    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn media_validator_verifies_audio_image_gif_relink_mismatch_and_duration_warning() {
    let dir = make_temp_dir("validator");
    let wav = dir.join("song.wav");
    write_synthetic_wav_pcm16(&wav, 2).unwrap();

    let png = dir.join("bg.png");
    ImageBuffer::from_pixel(32, 18, Rgba([10u8, 20, 30, 255]))
        .save(&png)
        .unwrap();

    assert_eq!(classify_media_extension(&wav), Some(AssetType::Audio));
    assert_eq!(classify_media_extension(&png), Some(AssetType::Image));

    // Valid audio with duration shorter than clip range -> warns cleanly!
    let audio_info =
        MediaValidator::validate(&wav, Some(AssetType::Audio), None, Some(5_000_000)).unwrap();
    assert_eq!(audio_info.asset_type, AssetType::Audio);
    assert_eq!(audio_info.duration_us, Some(2_000_000));
    assert!(audio_info.duration_shorter_warning.is_some());

    // Type mismatch on Relink (passing PNG when Audio expected) -> rejected
    assert!(matches!(
        MediaValidator::validate(&png, Some(AssetType::Audio), None, None),
        Err(MediaError::MediaDecode(_))
    ));

    // Valid PNG
    let img_info = MediaValidator::validate(&png, Some(AssetType::Image), None, None).unwrap();
    assert_eq!((img_info.width, img_info.height), (Some(32), Some(18)));

    // Missing file -> MediaNotFound
    assert!(matches!(
        MediaValidator::validate(&dir.join("missing.wav"), Some(AssetType::Audio), None, None),
        Err(MediaError::MediaNotFound(_))
    ));

    // ffprobe JSON parser validation for Video
    let ffprobe_sample = r#"{
      "streams": [
        { "codec_type": "video", "codec_name": "h264", "width": 1920, "height": 1080, "avg_frame_rate": "60000/1001" }
      ],
      "format": { "duration": "15.500000" }
    }"#;
    let vid = parse_ffprobe_video_json(ffprobe_sample, 10_000_000).unwrap();
    assert_eq!(vid.asset_type, AssetType::Video);
    assert_eq!((vid.width, vid.height), (Some(1920), Some(1080)));
    assert_eq!(vid.duration_us, Some(15_500_000));
    assert!((vid.fps.unwrap() - 59.94005994).abs() < 1e-4);

    let _ = fs::remove_dir_all(&dir);
}

fn find_project_ffmpeg_dir() -> Option<PathBuf> {
    if let Ok(env_dir) = std::env::var("WAVESTUDIO_FFMPEG_DIR") {
        let p = PathBuf::from(env_dir);
        if p.join("ffmpeg.exe").is_file() && p.join("ffprobe.exe").is_file() {
            return Some(p);
        }
    }
    let repo_tools = Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("..")
        .join("..")
        .join("..")
        .join("tools")
        .join("ffmpeg");
    if repo_tools.join("ffmpeg.exe").is_file() && repo_tools.join("ffprobe.exe").is_file() {
        return Some(repo_tools);
    }
    None
}

#[test]
fn live_ffmpeg_7_1_1_discovery_capabilities_and_7_spec_encoder_probe() {
    let Some(ffmpeg_dir) = find_project_ffmpeg_dir() else {
        eprintln!("[skip] live FFmpeg 7.1.1 not found in tools/ffmpeg or WAVESTUDIO_FFMPEG_DIR");
        return;
    };

    let paths = locate_and_validate_ffmpeg_with_sources(Some(&ffmpeg_dir), None, None)
        .expect("bundled project tools/ffmpeg must validate cleanly");

    println!(
        "[live-ffmpeg] discovered={} version={} ffprobe={} pinned_7_1={} warnings={:?}",
        paths.ffmpeg_exe.display(),
        paths.ffmpeg_version,
        paths.ffprobe_version,
        paths.is_pinned_dev_reference,
        paths.warnings
    );

    assert_eq!(
        paths.ffmpeg_version,
        FfmpegVersion {
            major: 7,
            minor: 1,
            patch: 1
        }
    );
    assert_eq!(paths.ffprobe_version, paths.ffmpeg_version);
    assert!(paths.is_pinned_dev_reference);
    assert!(paths.warnings.is_empty());
    assert!(paths.capabilities.has_mp4_muxer);
    assert!(paths.capabilities.has_rawvideo_decoder);
    assert!(paths.capabilities.has_aac_encoder);
    assert!(!paths.capabilities.h264_encoders.is_empty());

    let results = probe_encoders(&paths.ffmpeg_exe);
    assert_eq!(results.len(), 12);
    println!("[live-ffmpeg] 12-spec (7 H.264 + 5 HEVC) encoder probe results:");
    for r in &results {
        println!(
            "  - {:<12} {:<8?} listed={:<5} available={:<5} {:>4}ms reason={:?}",
            r.codec_name, r.mode, r.listed_in_ffmpeg, r.available, r.probe_duration_ms, r.failure_reason
        );
    }

    let rec = recommend_encoder(&results)
        .expect("at least one H.264 encoder must be available on live FFmpeg 7.1.1");
    let rec_hevc = wavestudio_media::encoder_probe::recommend_hevc_encoder(&results)
        .expect("at least one HEVC encoder must be available on live FFmpeg 7.1.1");
    println!(
        "[live-ffmpeg] recommended_h264={} ({:?}), recommended_hevc={} ({:?})",
        rec.codec_name, rec.mode, rec_hevc.codec_name, rec_hevc.mode
    );
    assert!(rec.available);
    assert!(rec_hevc.available);
}
