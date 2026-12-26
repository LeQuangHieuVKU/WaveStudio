use proto_audio::{AudioCacheConfig, LongFormAudioEngine, CANONICAL_SAMPLE_RATE};
use proto_media::audio_clock::{write_synthetic_wav_pcm16, CpalMasterClock};
use proto_media::encoder_probe::{
    build_probe_args, classify_probe_failure, default_probe_specs, probe_encoders, EncoderMode,
};
use proto_media::ffmpeg_locate::{
    locate_and_validate_ffmpeg, locate_and_validate_ffmpeg_with_sources, parse_version_output,
    validate_capabilities, FfmpegVersion, ENV_WAVESTUDIO_FFMPEG_DIR,
};
use proto_media::job_object::{is_process_alive, run_command_with_timeout, ManagedChild};
use proto_media::video_pipe::{
    build_decode_pipe_args, compute_decode_dimensions, compute_source_time_us, decide_seek_action,
    EndBehavior, FramePipeFactory, FramePipeSession, GenerationKillSwitch, SeekAction,
    SessionKillHandle, VideoClipTiming, VideoPipeDecoder, DEFAULT_RING_BUFFER_CAPACITY,
    LOOP_PREROLL_FRAMES,
};
use proto_media::MediaError;
use std::path::Path;
use std::process::{Command, Stdio};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

#[test]
fn missing_ffmpeg_returns_actionable_error() {
    let empty_dir = std::env::temp_dir().join(format!(
        "wavestudio_proto_media_missing_{}",
        std::process::id()
    ));
    let _ = std::fs::remove_dir_all(&empty_dir);
    std::fs::create_dir_all(&empty_dir).expect("create temp dir");

    let err = locate_and_validate_ffmpeg(Some(&empty_dir))
        .expect_err("empty directory must fail with FfmpegNotFound");
    assert_eq!(err.ws_status_code(), 10);

    match err {
        MediaError::FfmpegNotFound { searched, hint } => {
            assert!(!searched.is_empty(), "searched paths must be reported");
            assert!(
                searched
                    .iter()
                    .any(|p| p.contains("ffmpeg.exe") || p.contains("ffprobe.exe")),
                "searched paths should mention missing executable(s): {searched:?}"
            );
            assert!(
                hint.contains(ENV_WAVESTUDIO_FFMPEG_DIR) && hint.contains("7.1"),
                "hint must provide actionable setup guidance: {hint}"
            );
        }
        other => panic!("expected MediaError::FfmpegNotFound, got {other:?}"),
    }

    let _ = std::fs::remove_dir_all(&empty_dir);
}

#[test]
fn version_parser_enforces_floor_6_0() {
    let path = Path::new("ffmpeg.exe");

    // Below floor 6.0 -> rejected with FfmpegInvalid (status code 11)
    let err = parse_version_output(
        "ffmpeg version 5.1.4-essentials_build Copyright (c) 2000-2023 the FFmpeg developers",
        path,
    )
    .expect_err("5.1.4 must be rejected");
    assert_eq!(err.ws_status_code(), 11);
    assert!(matches!(err, MediaError::FfmpegInvalid { .. }));

    // Nightly/git build without semantic version -> rejected
    let err_git = parse_version_output(
        "ffmpeg version N-118000-gdeadbeef Copyright (c) 2000-2025 the FFmpeg developers",
        path,
    )
    .expect_err("unversioned git nightly must be rejected");
    assert!(matches!(err_git, MediaError::FfmpegInvalid { .. }));

    // Pinned dev reference 7.1.1 -> ok, no warning
    let v711 = parse_version_output(
        "ffmpeg version 7.1.1-full_build-www.gyan.dev Copyright (c) 2000-2025 the FFmpeg developers",
        path,
    )
    .expect("7.1.1 must be accepted");
    assert_eq!(
        v711.version,
        FfmpegVersion {
            major: 7,
            minor: 1,
            patch: 1
        }
    );
    assert!(v711.is_pinned_dev_reference);
    assert!(v711.warning.is_none());

    // Valid >= 6.0 but != 7.1.x -> ok WITH non-pinned warning
    let v612 = parse_version_output("ffmpeg version 6.1.2 Copyright (c) 2000-2024", path)
        .expect("6.1.2 must be accepted with warning");
    assert_eq!(
        v612.version,
        FfmpegVersion {
            major: 6,
            minor: 1,
            patch: 2
        }
    );
    assert!(!v612.is_pinned_dev_reference);
    assert!(
        v612.warning
            .as_deref()
            .is_some_and(|w| w.contains("7.1.x") && w.contains("6.1.2")),
        "expected non-pinned warning, got {:?}",
        v612.warning
    );

    // 2-component version 7.1 -> patch = 0, pinned ok
    let v71 = parse_version_output("ffprobe version n7.1-essentials Copyright", path)
        .expect("7.1 must be accepted");
    assert_eq!(
        v71.version,
        FfmpegVersion {
            major: 7,
            minor: 1,
            patch: 0
        }
    );
    assert!(v71.is_pinned_dev_reference);
}

#[test]
fn capability_parser_requires_mp4_rawvideo_aac_and_h264() {
    let formats_ok = "\
File formats:
 D. = Demuxing supported
 .E = Muxing supported
 --
  E mp4             MP4 (MPEG-4 Part 14)
 DE rawvideo        raw video
";
    let decoders_ok = "\
Decoders:
 V..... = Video
 ------
 V.F.L. rawvideo             raw video
";
    let encoders_ok = "\
Encoders:
 V..... = Video
 A..... = Audio
 ------
 V....D libx264              libx264 H.264 / AVC / MPEG-4 AVC / MPEG-4 part 10
 V....D h264_nvenc           NVIDIA NVENC H.264 encoder
 V....D h264_mf              H264 via MediaFoundation
 A....D aac                  AAC (Advanced Audio Coding)
";

    let caps = validate_capabilities(formats_ok, decoders_ok, encoders_ok, Path::new("ffmpeg.exe"))
        .expect("complete capabilities should pass");
    assert!(caps.has_mp4_muxer);
    assert!(caps.has_rawvideo_decoder);
    assert!(caps.has_aac_encoder);
    assert!(caps.h264_encoders.contains(&"libx264".to_string()));
    assert!(caps.h264_encoders.contains(&"h264_nvenc".to_string()));
    assert!(caps.h264_encoders.contains(&"h264_mf".to_string()));

    // Missing mp4 muxer (only demuxer D, not E)
    let formats_no_mp4 = " D  mp4             MP4\n";
    let err = validate_capabilities(
        formats_no_mp4,
        decoders_ok,
        encoders_ok,
        Path::new("ffmpeg.exe"),
    )
    .expect_err("missing mp4 muxer must fail");
    assert!(matches!(err, MediaError::FfmpegInvalid { .. }));

    // Missing rawvideo decoder
    let err = validate_capabilities(formats_ok, "", encoders_ok, Path::new("ffmpeg.exe"))
        .expect_err("missing rawvideo decoder must fail");
    assert!(matches!(err, MediaError::FfmpegInvalid { .. }));

    // Missing aac encoder
    let encoders_no_aac = " V....D libx264              libx264 H.264\n";
    let err = validate_capabilities(formats_ok, decoders_ok, encoders_no_aac, Path::new("ffmpeg.exe"))
        .expect_err("missing aac encoder must fail");
    assert!(matches!(err, MediaError::FfmpegInvalid { .. }));

    // Missing H.264 encoder
    let encoders_no_h264 = " A....D aac                  AAC\n";
    let err = validate_capabilities(formats_ok, decoders_ok, encoders_no_h264, Path::new("ffmpeg.exe"))
        .expect_err("missing H.264 encoder must fail");
    assert!(matches!(err, MediaError::FfmpegInvalid { .. }));
}

#[test]
fn encoder_probe_specs_include_all_candidates_and_both_h264_mf_modes() {
    let specs = default_probe_specs();
    assert_eq!(specs.len(), 7, "must probe 5 single-mode codecs + 2 h264_mf modes");

    let names: Vec<&str> = specs.iter().map(|s| s.codec_name.as_str()).collect();
    assert!(names.contains(&"h264_nvenc"));
    assert!(names.contains(&"h264_qsv"));
    assert!(names.contains(&"h264_amf"));
    assert!(names.contains(&"libx264"));
    assert!(names.contains(&"libopenh264"));

    let mf_hw = specs
        .iter()
        .find(|s| s.codec_name == "h264_mf" && s.mode == EncoderMode::Hardware)
        .expect("h264_mf hardware mode spec required");
    assert_eq!(mf_hw.mode_args, vec!["-hw_encoding", "1"]);

    let mf_sw = specs
        .iter()
        .find(|s| s.codec_name == "h264_mf" && s.mode == EncoderMode::Software)
        .expect("h264_mf software mode spec required");
    assert_eq!(mf_sw.mode_args, vec!["-hw_encoding", "0"]);

    let args = build_probe_args(mf_sw);
    assert_eq!(
        args,
        vec![
            "-hide_banner",
            "-loglevel",
            "error",
            "-f",
            "lavfi",
            "-i",
            "color=c=black:s=64x64:d=0.04",
            "-frames:v",
            "1",
            "-c:v",
            "h264_mf",
            "-hw_encoding",
            "0",
            "-f",
            "null",
            "-"
        ]
    );
}

#[test]
fn source_timestamp_loop_hold_stop_matches_spec() {
    // 10s clip trimmed to [2s, 12s) starting on timeline at 5s
    let base = VideoClipTiming {
        start_us: 5_000_000,
        source_in_us: 2_000_000,
        source_out_us: 12_000_000,
        playback_speed: 1.0,
        end_behavior: EndBehavior::Loop,
    };

    // Loop: before start clamps local to 0 -> source_in_us
    assert_eq!(compute_source_time_us(0, &base), Some(2_000_000));
    assert_eq!(compute_source_time_us(5_000_000, &base), Some(2_000_000));
    assert_eq!(compute_source_time_us(14_999_999, &base), Some(11_999_999));
    // Exact wrap boundary -> wraps cleanly to source_in_us
    assert_eq!(compute_source_time_us(15_000_000, &base), Some(2_000_000));
    // 12th wrap + 3.5s
    assert_eq!(compute_source_time_us(128_500_000, &base), Some(5_500_000));

    // Loop with 2x speed
    let fast = VideoClipTiming {
        playback_speed: 2.0,
        ..base
    };
    assert_eq!(compute_source_time_us(10_000_000, &fast), Some(2_000_000)); // 5s * 2 = 10s -> wraps to 0
    assert_eq!(compute_source_time_us(11_250_000, &fast), Some(4_500_000)); // 6.25s * 2 = 12.5s -> 2.5s

    // HoldLastFrame
    let hold = VideoClipTiming {
        end_behavior: EndBehavior::HoldLastFrame,
        ..base
    };
    assert_eq!(compute_source_time_us(14_999_999, &hold), Some(11_999_999));
    assert_eq!(compute_source_time_us(15_000_000, &hold), Some(11_999_999));
    assert_eq!(compute_source_time_us(999_000_000, &hold), Some(11_999_999));

    // StopHide
    let stop = VideoClipTiming {
        end_behavior: EndBehavior::StopHide,
        ..base
    };
    assert_eq!(compute_source_time_us(5_000_000, &stop), Some(2_000_000));
    assert_eq!(compute_source_time_us(14_999_999, &stop), Some(11_999_999));
    assert_eq!(compute_source_time_us(15_000_000, &stop), None);
    assert_eq!(compute_source_time_us(25_000_000, &stop), None);
}

#[test]
fn decode_dimensions_and_seek_hysteresis_match_spec() {
    // 4K video capped to 1080p canvas
    assert_eq!(compute_decode_dimensions(3840, 2160, 1920, 1080), (1920, 1080));
    // 720p video does not upscale beyond source
    assert_eq!(compute_decode_dimensions(1280, 720, 1920, 1080), (1280, 720));
    // Portrait 4K into portrait 1080p
    assert_eq!(compute_decode_dimensions(2160, 3840, 1080, 1920), (1080, 1920));

    let args = build_decode_pipe_args(Path::new("clip.mp4"), 2.5, 1920, 1080, 30.0);
    assert!(args.windows(2).any(|w| w == ["-f", "rawvideo"]));
    assert!(args.windows(2).any(|w| w == ["-pix_fmt", "rgba"]));
    assert!(args.windows(2).any(|w| w == ["-s", "1920x1080"]));
    assert_eq!(args.last().map(String::as_str), Some("pipe:1"));

    // Seek hysteresis boundaries:
    // Ring cache hit
    assert_eq!(
        decide_seek_action(105, Some(120), Some((100, 119)), Some((0, 7))),
        SeekAction::CacheHit
    );
    // Preroll cache hit on loop wrap
    assert_eq!(
        decide_seek_action(3, Some(295), Some((270, 294)), Some((0, 7))),
        SeekAction::CacheHit
    );
    // Forward jump <= 15 frames ahead of next_pipe_frame -> ReadAhead
    assert_eq!(
        decide_seek_action(100, Some(100), None, None),
        SeekAction::ReadAhead {
            frames_to_advance: 1
        }
    );
    assert_eq!(
        decide_seek_action(114, Some(100), None, None),
        SeekAction::ReadAhead {
            frames_to_advance: 15
        }
    );
    // Forward jump > 15 frames -> Respawn
    assert_eq!(
        decide_seek_action(115, Some(100), None, None),
        SeekAction::Respawn { seek_frame: 115 }
    );
    // Backward jump outside ring -> Respawn
    assert_eq!(
        decide_seek_action(50, Some(100), Some((80, 99)), None),
        SeekAction::Respawn { seek_frame: 50 }
    );
}

struct MockPipeSession {
    current_frame: u64,
    total_frames: u64,
    frame_bytes: usize,
    terminated: bool,
}

impl FramePipeSession for MockPipeSession {
    fn next_frame(&mut self) -> Result<Option<Vec<u8>>, MediaError> {
        if self.terminated || self.current_frame >= self.total_frames {
            return Ok(None);
        }
        let f = self.current_frame;
        self.current_frame += 1;
        // Non-black deterministic RGBA frame encoding frame index in R, G, B, A=255
        let mut buf = vec![0u8; self.frame_bytes];
        let r = ((f % 200) as u8).saturating_add(40);
        let g = (((f / 200) % 200) as u8).saturating_add(40);
        let b = ((f.wrapping_mul(7) % 200) as u8).saturating_add(40);
        for px in buf.chunks_exact_mut(4) {
            px[0] = r;
            px[1] = g;
            px[2] = b;
            px[3] = 255;
        }
        Ok(Some(buf))
    }

    fn terminate(&mut self) {
        self.terminated = true;
    }
}

struct MockPipeFactory {
    total_frames: u64,
    opens: Arc<AtomicU64>,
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
        self.opens.fetch_add(1, Ordering::SeqCst);
        Ok(Box::new(MockPipeSession {
            current_frame: seek_frame,
            total_frames: self.total_frames,
            frame_bytes: (width * height * 4) as usize,
            terminated: false,
        }))
    }
}

#[test]
fn video_pipe_ring_buffer_loop_preroll_and_seek_hysteresis() {
    let opens = Arc::new(AtomicU64::new(0));
    let factory = MockPipeFactory {
        total_frames: 300, // 10 seconds @ 30fps
        opens: Arc::clone(&opens),
    };
    let clip = VideoClipTiming {
        start_us: 0,
        source_in_us: 0,
        source_out_us: 10_000_000,
        playback_speed: 1.0,
        end_behavior: EndBehavior::Loop,
    };

    let mut decoder = VideoPipeDecoder::with_factory(
        Box::new(factory),
        clip,
        16,
        16,
        30.0,
        DEFAULT_RING_BUFFER_CAPACITY,
    )
    .expect("create mock decoder");

    // 8-frame loop preroll must be cached immediately for Loop clips
    assert_eq!(decoder.preroll_len(), LOOP_PREROLL_FRAMES);

    // Cross 12 full loops sequentially -> zero black frames, preroll serves wrap frames seamlessly
    let frame_time_us = |idx: u64| -> i64 { ((idx as i64) * 1_000_000 + 15) / 30 + 1_000 };
    for i in 0..(300u64 * 12) {
        let t_us = frame_time_us(i);
        let frame = decoder
            .get_frame_at(t_us)
            .expect("decode frame")
            .expect("Loop clip must always yield a frame");
        assert_eq!(frame.source_frame_index, i % 300);
        // Verify non-black pixel sentinel
        assert!(frame.rgba[0] >= 40 && frame.rgba[3] == 255);
    }
    let stats_after_loops = decoder.stats();
    assert!(
        stats_after_loops.preroll_hits >= 12 * LOOP_PREROLL_FRAMES as u64,
        "expected loop_preroll to serve all 12 loop starts, got {:?}",
        stats_after_loops
    );

    // Seek to frame 100 and wait briefly for forward ring buffer (24 frames) to fill cleanly
    let frame_a = decoder.get_frame_at(frame_time_us(100)).unwrap().unwrap();
    assert_eq!(frame_a.source_frame_index, 100);
    let fill_deadline = Instant::now() + Duration::from_secs(1);
    while decoder.buffered_range().map_or(0, |(lo, hi)| hi - lo + 1) < DEFAULT_RING_BUFFER_CAPACITY as u64
        && Instant::now() < fill_deadline
    {
        std::thread::sleep(Duration::from_millis(2));
    }
    let npf = decoder
        .next_pipe_frame()
        .expect("worker must have active pipe cursor");
    assert!(npf >= 124, "ring buffer should prefetch 24 frames ahead, next_pipe_frame={npf}");

    // Seek hysteresis: jump +10 frames BEYOND next_pipe_frame (11 <= 15 frames) -> ReadAhead, ZERO respawns!
    let target_ra = npf + 10;
    let respawns_before_ra = decoder.stats().respawn_count;
    let ra_before = decoder.stats().read_ahead_hits;
    let frame_b = decoder
        .get_frame_at(frame_time_us(target_ra))
        .unwrap()
        .unwrap();
    assert_eq!(frame_b.source_frame_index, target_ra);
    assert_eq!(
        decoder.stats().respawn_count,
        respawns_before_ra,
        "forward jump <= 15 frames beyond pipe cursor must read-ahead without respawning"
    );
    assert_eq!(
        decoder.stats().read_ahead_hits,
        ra_before + 1,
        "forward jump <= 15 frames beyond pipe cursor must record a read_ahead hit"
    );

    // Forward jump > 15 frames beyond pipe cursor -> MUST respawn cleanly
    let fill_deadline2 = Instant::now() + Duration::from_secs(1);
    while decoder.buffered_range().map_or(0, |(lo, hi)| hi - lo + 1) < DEFAULT_RING_BUFFER_CAPACITY as u64
        && Instant::now() < fill_deadline2
    {
        std::thread::sleep(Duration::from_millis(2));
    }
    let npf2 = decoder.next_pipe_frame().unwrap();
    let target_far = (npf2 + 25).min(295);
    let respawns_before_far = decoder.stats().respawn_count;
    let frame_far = decoder
        .get_frame_at(frame_time_us(target_far))
        .unwrap()
        .unwrap();
    assert_eq!(frame_far.source_frame_index, target_far);
    assert_eq!(
        decoder.stats().respawn_count,
        respawns_before_far + 1,
        "forward jump > 15 frames beyond pipe cursor must respawn cleanly"
    );

    // Large backward jump outside ring -> MUST respawn cleanly
    let respawns_before_back = decoder.stats().respawn_count;
    let frame_c = decoder.get_frame_at(frame_time_us(20)).unwrap().unwrap();
    assert_eq!(frame_c.source_frame_index, 20);
    assert_eq!(
        decoder.stats().respawn_count,
        respawns_before_back + 1,
        "backward seek outside ring buffer must respawn cleanly"
    );
}

#[test]
fn video_pipe_hold_last_frame_and_stop_hide_end_to_end() {
    let opens = Arc::new(AtomicU64::new(0));
    let clip_hold = VideoClipTiming {
        start_us: 0,
        source_in_us: 0,
        source_out_us: 1_000_000, // 30 frames @ 30fps
        playback_speed: 1.0,
        end_behavior: EndBehavior::HoldLastFrame,
    };
    let mut dec_hold = VideoPipeDecoder::with_factory(
        Box::new(MockPipeFactory {
            total_frames: 30,
            opens: Arc::clone(&opens),
        }),
        clip_hold,
        8,
        8,
        30.0,
        DEFAULT_RING_BUFFER_CAPACITY,
    )
    .expect("create hold decoder");
    assert_eq!(dec_hold.preroll_len(), 0);
    let last = dec_hold
        .get_frame_at(5_000_000)
        .expect("hold past end")
        .expect("HoldLastFrame must return final frame");
    assert_eq!(last.source_frame_index, 29);

    let clip_stop = VideoClipTiming {
        end_behavior: EndBehavior::StopHide,
        ..clip_hold
    };
    let mut dec_stop = VideoPipeDecoder::with_factory(
        Box::new(MockPipeFactory {
            total_frames: 30,
            opens,
        }),
        clip_stop,
        8,
        8,
        30.0,
        DEFAULT_RING_BUFFER_CAPACITY,
    )
    .expect("create stop decoder");
    assert!(dec_stop.get_frame_at(500_000).unwrap().is_some());
    assert!(
        dec_stop.get_frame_at(1_000_000).unwrap().is_none(),
        "StopHide must return None at/past source_out_us"
    );
}

#[test]
fn discovery_never_assumes_global_path_and_timeout_kills_hung_command() {
    // Even if global PATH contained binaries, passing None for bundled/configured/env must fail.
    let err = locate_and_validate_ffmpeg_with_sources(None, None, None)
        .expect_err("unset sources must not silently fall back to global PATH");
    assert!(matches!(err, MediaError::FfmpegNotFound { .. }));

    // Verify failure classifier produces meaningful diagnostics for vendor/MFT errors.
    let nv = classify_probe_failure("Cannot load nvcuda.dll", Some(1));
    assert!(nv.contains("NVENC") && nv.contains("nvcuda.dll"));
    let mf = classify_probe_failure("[h264_mf] could not find any MFT for the given media type", Some(1));
    assert!(mf.contains("Media Foundation"));

    // Verify run_command_with_timeout enforces deadline and kills child via Job Object!
    let mut hung_cmd = Command::new("cmd.exe");
    hung_cmd.args(["/C", "ping", "-n", "30", "127.0.0.1"]);
    let t0 = Instant::now();
    let timeout_err = run_command_with_timeout(&mut hung_cmd, Duration::from_millis(250))
        .expect_err("long ping must time out");
    assert!(matches!(timeout_err, MediaError::Timeout { .. }));
    assert!(
        t0.elapsed() < Duration::from_secs(3),
        "timeout must kill child promptly via JobObject, took {:?}",
        t0.elapsed()
    );
}

#[test]
fn cpal_master_clock_advances_monotonically_on_host_audio_device() {
    let clock = match CpalMasterClock::start_with_generator(0.0, |_frame, _sr| (0.0, 0.0)) {
        Ok(c) => c,
        Err(MediaError::AudioDevice(msg)) => {
            eprintln!("SKIPPED CPAL audio test (no host audio output device): {msg}");
            return;
        }
        Err(other) => panic!("unexpected CPAL error: {other:?}"),
    };

    let info = clock.device_info().clone();
    std::thread::sleep(Duration::from_millis(250));
    let t1 = clock.clock_us();
    std::thread::sleep(Duration::from_millis(250));
    let t2 = clock.clock_us();
    let tel = clock.telemetry();
    eprintln!(
        "[cpal-test] device='{}' rate={}Hz ch={} t1={}us t2={}us underruns={}",
        info.device_name, info.sample_rate, info.channels, t1, t2, tel.underruns
    );
    assert!(t1 > 0, "CPAL sample clock must advance (t1={t1}us)");
    assert!(t2 > t1, "CPAL sample clock must advance monotonically (t1={t1}us, t2={t2}us)");
    assert_eq!(tel.underruns, 0, "silent SPSC ringbuf feed should have 0 underruns");
}

#[test]
fn kill_switch_generation_guard_never_kills_newer_session() {
    struct FlagKillHandle(Arc<AtomicBool>);
    impl SessionKillHandle for FlagKillHandle {
        fn kill_now(&mut self) {
            self.0.store(true, Ordering::SeqCst);
        }
    }

    // 1. Direct GenerationKillSwitch race-order invariants:
    let ks = GenerationKillSwitch::new();
    let killed_g0 = Arc::new(AtomicBool::new(false));
    ks.install(0, Some(Box::new(FlagKillHandle(Arc::clone(&killed_g0)))));

    // Worker wins race and installs generation 1 BEFORE caller runs fire_before(1).
    let killed_g1 = Arc::new(AtomicBool::new(false));
    ks.install(1, Some(Box::new(FlagKillHandle(Arc::clone(&killed_g1)))));
    assert!(killed_g0.load(Ordering::SeqCst), "replacing gen 0 with gen 1 must kill gen 0");
    assert!(!killed_g1.load(Ordering::SeqCst), "newly installed gen 1 must remain alive");

    // Caller's delayed fire_before(1) must NOT kill gen 1!
    ks.fire_before(1);
    assert!(
        !killed_g1.load(Ordering::SeqCst),
        "fire_before(1) must never kill a session already installed at gen >= 1"
    );

    // Advancing to gen 2 kills gen 1, and a late stale install for gen 1 is killed immediately
    // without touching gen 2.
    ks.fire_before(2);
    assert!(killed_g1.load(Ordering::SeqCst), "fire_before(2) must kill gen 1");
    let killed_g2 = Arc::new(AtomicBool::new(false));
    ks.install(2, Some(Box::new(FlagKillHandle(Arc::clone(&killed_g2)))));
    let killed_late_g1 = Arc::new(AtomicBool::new(false));
    ks.install(1, Some(Box::new(FlagKillHandle(Arc::clone(&killed_late_g1)))));
    assert!(
        killed_late_g1.load(Ordering::SeqCst),
        "late install for stale gen 1 (< min_valid_gen 2) must be killed immediately"
    );
    assert!(
        !killed_g2.load(Ordering::SeqCst),
        "late stale install must never kill or overwrite active gen 2"
    );

    ks.kill_all();
    assert!(killed_g2.load(Ordering::SeqCst), "kill_all must terminate active gen 2");

    // 2. End-to-end VideoPipeDecoder check with tracked SessionKillHandles across rapid respawns:
    struct TrackedSession {
        current_frame: u64,
        total_frames: u64,
        frame_bytes: usize,
        killed: Arc<AtomicBool>,
    }

    impl FramePipeSession for TrackedSession {
        fn next_frame(&mut self) -> Result<Option<Vec<u8>>, MediaError> {
            if self.killed.load(Ordering::SeqCst) || self.current_frame >= self.total_frames {
                return Ok(None);
            }
            self.current_frame += 1;
            Ok(Some(vec![128u8; self.frame_bytes]))
        }

        fn terminate(&mut self) {
            self.killed.store(true, Ordering::SeqCst);
        }

        fn take_kill_handle(&mut self) -> Option<Box<dyn SessionKillHandle>> {
            Some(Box::new(FlagKillHandle(Arc::clone(&self.killed))))
        }
    }

    struct TrackedFactory {
        total_frames: u64,
        sessions: Arc<Mutex<Vec<Arc<AtomicBool>>>>,
    }

    impl FramePipeFactory for TrackedFactory {
        fn open_session(
            &self,
            seek_frame: u64,
            _seek_time_us: i64,
            width: u32,
            height: u32,
            _fps: f64,
        ) -> Result<Box<dyn FramePipeSession>, MediaError> {
            let flag = Arc::new(AtomicBool::new(false));
            self.sessions.lock().unwrap().push(Arc::clone(&flag));
            Ok(Box::new(TrackedSession {
                current_frame: seek_frame,
                total_frames: self.total_frames,
                frame_bytes: (width * height * 4) as usize,
                killed: flag,
            }))
        }
    }

    let sessions = Arc::new(Mutex::new(Vec::new()));
    let clip = VideoClipTiming {
        start_us: 0,
        source_in_us: 0,
        source_out_us: 10_000_000,
        playback_speed: 1.0,
        end_behavior: EndBehavior::Loop,
    };
    let mut decoder = VideoPipeDecoder::with_factory(
        Box::new(TrackedFactory {
            total_frames: 300,
            sessions: Arc::clone(&sessions),
        }),
        clip,
        8,
        8,
        30.0,
        DEFAULT_RING_BUFFER_CAPACITY,
    )
    .expect("create tracked decoder");

    // Trigger 20 rapid backward/forward respawns and verify every single seek delivers a frame
    // (proving the newly spawned session was never prematurely killed by the caller's kill switch).
    let frame_time_us = |idx: u64| -> i64 { ((idx as i64) * 1_000_000 + 15) / 30 + 1_000 };
    for step in 0..20u64 {
        let target = if step % 2 == 0 { 250 - step * 3 } else { 30 + step * 3 };
        let f = decoder
            .get_frame_at(frame_time_us(target))
            .expect("rapid respawn decode must not fail")
            .expect("rapid respawn must deliver frame");
        assert_eq!(f.source_frame_index, target);
    }

    let latest_alive = !sessions
        .lock()
        .unwrap()
        .last()
        .unwrap()
        .load(Ordering::SeqCst);
    assert!(latest_alive, "latest spawned session must remain alive before cancel/drop");

    decoder.cancel();
    assert!(
        sessions
            .lock()
            .unwrap()
            .iter()
            .all(|flag| flag.load(Ordering::SeqCst)),
        "cancel() must terminate every session handle"
    );
}

#[test]
fn longform_audio_engine_streams_to_cpal_clock_with_deterministic_bands() {
    struct TempDirCleanup(std::path::PathBuf);
    impl Drop for TempDirCleanup {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }

    let root = std::env::temp_dir().join(format!(
        "ws_proto_media_audio_cpal_{}_{}",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_nanos())
            .unwrap_or(0)
    ));
    let cache_dir = root.join("cache");
    std::fs::create_dir_all(&cache_dir).expect("create temp dir");
    let _cleanup = TempDirCleanup(root.clone());

    let wav_path = root.join("sync_tone_4s.wav");
    write_synthetic_wav_pcm16(&wav_path, 4).expect("write 4s synthetic wav");

    let engine = LongFormAudioEngine::open(&wav_path, &cache_dir, AudioCacheConfig::default())
        .expect("open LongFormAudioEngine");
    assert_eq!(engine.sample_rate(), CANONICAL_SAMPLE_RATE);
    assert!(engine.duration_us() >= 3_900_000);
    let shared_engine = Arc::new(Mutex::new(engine));

    let clock = match CpalMasterClock::start_with_engine(Arc::clone(&shared_engine), 0.0, true) {
        Ok(c) => c,
        Err(MediaError::AudioDevice(msg)) => {
            eprintln!("SKIPPED LongFormAudioEngine->CPAL test (no host audio device): {msg}");
            return;
        }
        Err(other) => panic!("unexpected CPAL start_with_engine error: {other:?}"),
    };

    let mut samples = Vec::new();
    for _ in 0..12 {
        std::thread::sleep(Duration::from_millis(50));
        let bt = clock
            .sample_bands()
            .expect("engine-backed clock must provide live band telemetry");
        samples.push(bt);
    }

    let first_t = samples.first().unwrap().clock_us;
    let last_t = samples.last().unwrap().clock_us;
    let last_underruns = samples.last().unwrap().underruns;
    let peak_bass = samples.iter().map(|s| s.bass).fold(0.0f32, f32::max);
    let peak_mid = samples.iter().map(|s| s.mid).fold(0.0f32, f32::max);
    let peak_treble = samples.iter().map(|s| s.treble).fold(0.0f32, f32::max);

    eprintln!(
        "[audio+cpal-test] first_t={}us last_t={}us underruns={} peak_bands=(bass={:.3}, mid={:.3}, treble={:.3})",
        first_t, last_t, last_underruns, peak_bass, peak_mid, peak_treble
    );

    assert!(first_t > 0, "CPAL clock must advance from LongFormAudioEngine stream");
    assert!(last_t > first_t, "CPAL clock must advance monotonically");
    assert_eq!(last_underruns, 0, "LongFormAudioEngine -> CPAL SPSC stream must have 0 underruns");
    assert!(
        peak_bass > 0.0 && peak_mid > 0.0 && peak_treble > 0.0,
        "synthetic kick+mid+treble WAV must produce non-zero live bands"
    );

    drop(clock);

    // Verify real chunk reads occurred through LongFormAudioEngine::read_stereo_f32
    // AND verify deterministic bit-exact band parity between live playback & post-playback evaluation.
    let mut eng = shared_engine.lock().unwrap();
    assert!(
        eng.pcm_lru_bytes_used() > 0,
        "streaming into CPAL must populate LongFormAudioEngine PCM LRU via read_stereo_f32"
    );
    for s in &samples {
        let offline = eng.evaluate_bands_at(s.eval_time_us);
        assert_eq!(offline.bass, s.bass);
        assert_eq!(offline.mid, s.mid);
        assert_eq!(offline.treble, s.treble);
        assert_eq!(offline.beat_active, s.beat_active);
    }
}

#[test]
fn live_ffmpeg_probe_and_validation_when_configured() {
    match locate_and_validate_ffmpeg(None) {
        Ok(paths) => {
            let results = probe_encoders(&paths.ffmpeg_exe);
            assert_eq!(results.len(), 7);
            assert!(
                results.iter().any(|r| r.available),
                "validated FFmpeg must have at least one working H.264 encoder: {results:?}"
            );
            eprintln!(
                "[live-ffmpeg] validated {} (version {}, pinned_7_1={}); {} / 7 encoders available",
                paths.ffmpeg_exe.display(),
                paths.ffmpeg_version,
                paths.is_pinned_dev_reference,
                results.iter().filter(|r| r.available).count()
            );
        }
        Err(MediaError::FfmpegNotFound { searched, .. }) => {
            eprintln!(
                "[live-ffmpeg] SKIPPED: local FFmpeg not installed/configured (searched={searched:?}). Set {ENV_WAVESTUDIO_FFMPEG_DIR} to run live FFmpeg validation."
            );
        }
        Err(other) => panic!("unexpected FFmpeg validation failure: {other:?}"),
    }
}

#[test]
fn job_object_kills_child_process_on_drop() {
    // Always genuinely verify Win32 JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE!
    // Uses real ffmpeg.exe if WAVESTUDIO_FFMPEG_DIR is configured, otherwise cmd.exe /C ping (process tree).
    let managed = if let Ok(paths) = locate_and_validate_ffmpeg(None) {
        let mut cmd = Command::new(&paths.ffmpeg_exe);
        cmd.args([
            "-hide_banner",
            "-loglevel",
            "error",
            "-f",
            "lavfi",
            "-i",
            "testsrc=duration=60:size=64x64:rate=10",
            "-f",
            "null",
            "-",
        ])
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
        ManagedChild::spawn(&mut cmd).expect("spawn real ffmpeg inside JobObject")
    } else {
        let mut cmd = Command::new("cmd.exe");
        cmd.args(["/C", "ping", "-n", "60", "127.0.0.1"])
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .stderr(Stdio::null());
        ManagedChild::spawn(&mut cmd).expect("spawn cmd+ping inside JobObject")
    };

    let pid = managed.pid();
    std::thread::sleep(Duration::from_millis(150));
    assert!(
        is_process_alive(pid),
        "child process pid={pid} must be alive before dropping JobObject"
    );

    // Drop ManagedChild -> closes Win32 Job Object handle -> kernel terminates process tree immediately
    drop(managed);

    // Verify zero surviving process within bounded grace window
    let deadline = Instant::now() + Duration::from_secs(2);
    while is_process_alive(pid) && Instant::now() < deadline {
        std::thread::sleep(Duration::from_millis(20));
    }
    assert!(
        !is_process_alive(pid),
        "child process pid={pid} survived after JobObject drop (orphan leak!)"
    );

    // Also verify dropping ManagedChild while holding a JobKillTrigger clone still closes the
    // JobObject cleanly without hanging, AND triggering kill_now() from another thread kills cleanly.
    let mut cmd2 = Command::new("cmd.exe");
    cmd2.args(["/C", "ping", "-n", "60", "127.0.0.1"])
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
    let managed2 = ManagedChild::spawn(&mut cmd2).expect("spawn second managed child");
    let pid2 = managed2.pid();
    let trigger = managed2.kill_trigger();
    std::thread::sleep(Duration::from_millis(120));
    assert!(is_process_alive(pid2), "second child pid={pid2} must be alive");
    drop(managed2);
    assert!(
        !is_process_alive(pid2),
        "dropping ManagedChild while trigger clone exists must still close JobObject and kill pid={pid2}"
    );
    trigger.kill_now(); // idempotent no-op
}
