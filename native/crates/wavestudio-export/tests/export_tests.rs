use std::fs;
use std::io::{self, BufRead, Cursor};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use wavestudio_audio::{
    AudioMixClip, AudioSourceReader, CANONICAL_SAMPLE_RATE, CHUNK_FRAMES,
};
use wavestudio_core::{
    AspectPreset, CanvasConfig, Clip, EffectBlendMode, EffectConfig, EffectTargeting, EndBehavior,
    EngineProjectState, FadeOutCurve, FrequencyBand, ModulatedFloat, TextAlignment, TextConfig,
    TextWeight, TimingBehavior, Track, TrackType, Transform, VisualizerConfig, VisualizerStyle,
    WorkArea, CURRENT_SCHEMA_VERSION,
};
use wavestudio_export::{
    build_audio_mixdown_args, build_video_encode_args, compute_eta_ms, parse_ffmpeg_progress_line,
    stream_chunked_audio_mixdown, verify_preview_export_frame_parity_blake3, AudioBitrateKbps,
    EncoderChoice, ExportConfig, ExportError, ExportJobHandle, ExportProcessFactory,
    ExportProcessSession, ExportQuality, ExportRange, ExportState, FfmpegProgressState,
    ProcessExit, SyntheticAudioFrameEvaluator,
};
use wavestudio_render::{AdapterMode, EmptyMediaProvider, FrameAudioState, UnifiedCompositor};

fn make_temp_dir(label: &str) -> PathBuf {
    static COUNTER: AtomicU64 = AtomicU64::new(0);
    let nanos = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_nanos();
    let id = COUNTER.fetch_add(1, Ordering::Relaxed);
    let dir = std::env::temp_dir().join(format!("ws_export_test_{label}_{nanos}_{id}"));
    fs::create_dir_all(&dir).unwrap();
    dir
}

fn sample_export_config(dir: &Path, encoder: EncoderChoice, quality: ExportQuality) -> ExportConfig {
    ExportConfig {
        job_id: "test_job_01".to_owned(),
        range: ExportRange::WorkArea,
        range_start_us: 0,
        range_end_us: 500_000, // 0.5s -> 15 frames @ 30fps
        width: 1920,
        height: 1080,
        fps: 30,
        quality,
        audio_bitrate: AudioBitrateKbps::Kbps320,
        encoder,
        output_mp4_path: dir.join("output.mp4"),
        cache_dir: dir.join("Cache"),
        reuse_temp_m4a_path: None,
    }
}

fn sample_project(w: u32, h: u32) -> EngineProjectState {
    EngineProjectState {
        schema_version: CURRENT_SCHEMA_VERSION,
        project_id: "exp-test".to_owned(),
        name: "Export Parity Test".to_owned(),
        created_at_utc: String::new(),
        updated_at_utc: String::new(),
        canvas: CanvasConfig {
            aspect_preset: if w > h {
                AspectPreset::Landscape16x9
            } else if h > w {
                AspectPreset::Portrait9x16
            } else {
                AspectPreset::Square1x1
            },
            width: w,
            height: h,
            fps: 30,
        },
        work_area: WorkArea {
            start_us: 0,
            end_us: 500_000,
        },
        primary_audio_asset_id: None,
        assets: Vec::new(),
        tracks: vec![
            Track {
                id: "t_viz".to_owned(),
                name: "Spectrum".to_owned(),
                track_type: TrackType::Visualizer,
                z_order: 10,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![Clip {
                    id: "c_viz".to_owned(),
                    name: "Spectrum".to_owned(),
                    clip_type: TrackType::Visualizer,
                    asset_id: None,
                    enabled: true,
                    start_us: 0,
                    duration_us: 2_000_000,
                    source_in_us: 0,
                    source_out_us: 2_000_000,
                    timing_behavior: TimingBehavior::FullTrack,
                    end_behavior: EndBehavior::HoldLastFrame,
                    fit_mode: None,
                    crop: None,
                    playback_speed: 1.0,
                    volume: 1.0,
                    video_audio: None,
                    transform: Some(Transform::default()),
                    visualizer: Some(VisualizerConfig {
                        style: VisualizerStyle::Circle,
                        primary_color: "#3B82F6".to_owned(),
                        secondary_color: "#EC4899".to_owned(),
                        size: 0.42,
                        bar_count: 64,
                        bar_thickness: 4.0,
                        bar_gap: 2.0,
                        corner_radius: 2.0,
                        mirrored: false,
                        flip_input: false,
                        linear_frequency: false,
                        hollow: false,
                        filled: false,
                        radius: None,
                        baseline: None,
                        line_thickness: None,
                        amplitude: None,
                        audio_source: "ProjectAudio".to_owned(),
                        frequency_band: FrequencyBand::FullSpectrum,
                        frequency_min_hz: 30.0,
                        frequency_max_hz: 12000.0,
                        sensitivity: ModulatedFloat::constant(1.2),
                        smoothing: 0.35,
                        intensity: ModulatedFloat::constant(1.0),
                    }),
                    effect: None,
                    text: None,
                    image_filter: None,
                    animation: None,
                }],
            },
            Track {
                id: "t_pulse".to_owned(),
                name: "Bass Pulse".to_owned(),
                track_type: TrackType::Effect,
                z_order: 20,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![Clip {
                    id: "c_pulse".to_owned(),
                    name: "Pulse".to_owned(),
                    clip_type: TrackType::Effect,
                    asset_id: None,
                    enabled: true,
                    start_us: 0,
                    duration_us: 2_000_000,
                    source_in_us: 0,
                    source_out_us: 2_000_000,
                    timing_behavior: TimingBehavior::FullTrack,
                    end_behavior: EndBehavior::HoldLastFrame,
                    fit_mode: None,
                    crop: None,
                    playback_speed: 1.0,
                    volume: 1.0,
                    video_audio: None,
                    transform: None,
                    visualizer: None,
                    effect: Some(EffectConfig::BassPulse {
                        targeting: EffectTargeting::default(),
                        audio_source: "ProjectAudio".to_owned(),
                        frequency_band: FrequencyBand::Bass,
                        sensitivity: ModulatedFloat::constant(1.2),
                        intensity: ModulatedFloat::constant(0.85),
                        min_scale: ModulatedFloat::constant(1.0),
                        max_scale: ModulatedFloat::constant(1.08),
                        attack_ms: 20.0,
                        release_ms: 180.0,
                        smoothing: 0.35,
                    }),
                    text: None,
                    image_filter: None,
                    animation: None,
                }],
            },
            Track {
                id: "t_flash".to_owned(),
                name: "Beat Flash".to_owned(),
                track_type: TrackType::Effect,
                z_order: 25,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![Clip {
                    id: "c_flash".to_owned(),
                    name: "Flash".to_owned(),
                    clip_type: TrackType::Effect,
                    asset_id: None,
                    enabled: true,
                    start_us: 0,
                    duration_us: 2_000_000,
                    source_in_us: 0,
                    source_out_us: 2_000_000,
                    timing_behavior: TimingBehavior::FullTrack,
                    end_behavior: EndBehavior::HoldLastFrame,
                    fit_mode: None,
                    crop: None,
                    playback_speed: 1.0,
                    volume: 1.0,
                    video_audio: None,
                    transform: None,
                    visualizer: None,
                    effect: Some(EffectConfig::BeatFlash {
                        targeting: EffectTargeting::default(),
                        audio_source: "ProjectAudio".to_owned(),
                        beat_sensitivity: 0.65,
                        flash_duration_ms: 140.0,
                        flash_intensity: ModulatedFloat::constant(0.35),
                        fade_out_ms: 120.0,
                        fade_out_curve: FadeOutCurve::EaseOut,
                        color: "#FFFFFF".to_owned(),
                        blend_mode: EffectBlendMode::Add,
                    }),
                    text: None,
                    image_filter: None,
                    animation: None,
                }],
            },
            Track {
                id: "t_text".to_owned(),
                name: "Title".to_owned(),
                track_type: TrackType::Text,
                z_order: 30,
                is_visible: true,
                is_muted: false,
                is_locked: false,
                clips: vec![Clip {
                    id: "c_text".to_owned(),
                    name: "Title".to_owned(),
                    clip_type: TrackType::Text,
                    asset_id: None,
                    enabled: true,
                    start_us: 0,
                    duration_us: 2_000_000,
                    source_in_us: 0,
                    source_out_us: 2_000_000,
                    timing_behavior: TimingBehavior::FullTrack,
                    end_behavior: EndBehavior::HoldLastFrame,
                    fit_mode: None,
                    crop: None,
                    playback_speed: 1.0,
                    volume: 1.0,
                    video_audio: None,
                    transform: Some(Transform {
                        x: ModulatedFloat::constant(0.5),
                        y: ModulatedFloat::constant(0.84),
                        scale: ModulatedFloat::constant(1.0),
                        opacity: ModulatedFloat::constant(1.0),
                        ..Transform::default()
                    }),
                    visualizer: None,
                    effect: None,
                    text: Some(TextConfig {
                        content: "WAVESTUDIO EXPORT".to_owned(),
                        font_family: "Segoe UI".to_owned(),
                        font_size: 42.0,
                        font_weight: TextWeight::SemiBold,
                        is_italic: false,
                        uppercase: false,
                        alignment: TextAlignment::Center,
                        color: "#FFFFFF".to_owned(),
                        stroke_width_px: 0.0,
                        stroke_color: "#000000".to_owned(),
                        shadow_enabled: false,
                        shadow_color: "#000000".to_owned(),
                    }),
                    image_filter: None,
                    animation: None,
                }],
            },
        ],
    }
}

#[test]
fn command_builder_generates_spec_flags_for_all_encoders_and_quality_modes() {
    let dir = make_temp_dir("cmd");
    let m4a = dir.join("Cache").join("export_test_job_01.m4a");

    // Pass 1 audio mixdown args
    let cfg = sample_export_config(&dir, EncoderChoice::Libx264, ExportQuality::High);
    let audio_args = build_audio_mixdown_args(&cfg, &m4a);
    assert!(audio_args.windows(2).any(|w| w == ["-f", "s16le"]));
    assert!(audio_args.windows(2).any(|w| w == ["-ar", "48000"]));
    assert!(audio_args.windows(2).any(|w| w == ["-c:a", "aac"]));
    assert!(audio_args.windows(2).any(|w| w == ["-b:a", "320k"]));

    // Every encoder x every quality mode must preserve common Spec 11.2 flags
    let encoders = [
        EncoderChoice::H264Nvenc,
        EncoderChoice::H264Qsv,
        EncoderChoice::H264Amf,
        EncoderChoice::Libx264,
        EncoderChoice::Libopenh264,
        EncoderChoice::H264MfHw,
        EncoderChoice::H264MfSw,
    ];
    let qualities = [
        ExportQuality::Standard,
        ExportQuality::High,
        ExportQuality::CustomCrf(20),
        ExportQuality::CustomBitrateKbps(8000),
    ];

    for enc in encoders {
        for q in qualities {
            let c = sample_export_config(&dir, enc, q);
            let args = build_video_encode_args(&c, enc, &m4a);
            assert!(args.windows(2).any(|w| w == ["-c:v", enc.codec_name()]));
            assert!(args.windows(2).any(|w| w == ["-pix_fmt", "yuv420p"]));
            assert!(args.windows(2).any(|w| w == ["-c:a", "copy"]));
            assert!(args.windows(2).any(|w| w == ["-movflags", "+faststart"]));
            assert!(args.windows(2).any(|w| w == ["-progress", "pipe:1"]));
            assert!(args.windows(2).any(|w| w == ["-s", "1920x1080"]));
            assert!(args.windows(2).any(|w| w == ["-r", "30"]));

            if enc == EncoderChoice::H264MfHw {
                assert!(args.windows(2).any(|w| w == ["-hw_encoding", "1"]));
            }
            if enc == EncoderChoice::H264MfSw {
                assert!(args.windows(2).any(|w| w == ["-hw_encoding", "0"]));
            }
        }
    }

    // Spot-check Spec 11.3 exact preset flags
    let x264_hi = build_video_encode_args(
        &sample_export_config(&dir, EncoderChoice::Libx264, ExportQuality::High),
        EncoderChoice::Libx264,
        &m4a,
    );
    assert!(x264_hi.windows(2).any(|w| w == ["-preset", "slow"]));
    assert!(x264_hi.windows(2).any(|w| w == ["-crf", "18"]));

    let nvenc_std = build_video_encode_args(
        &sample_export_config(&dir, EncoderChoice::H264Nvenc, ExportQuality::Standard),
        EncoderChoice::H264Nvenc,
        &m4a,
    );
    assert!(nvenc_std.windows(2).any(|w| w == ["-preset", "p4"]));
    assert!(nvenc_std.windows(2).any(|w| w == ["-cq", "24"]));

    // WebM container switches cleanly to libvpx-vp9 + libopus
    let mut webm_cfg = sample_export_config(&dir, EncoderChoice::Libx264, ExportQuality::High);
    webm_cfg.output_mp4_path = dir.join("out.webm");
    let webm_args = build_video_encode_args(&webm_cfg, EncoderChoice::Libx264, &m4a);
    assert!(webm_args.windows(2).any(|w| w == ["-c:v", "libvpx-vp9"]));
    assert!(webm_args.windows(2).any(|w| w == ["-c:a", "libopus"]));

    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn progress_parser_and_eta_math_handle_na_and_progress_end() {
    let mut state = FfmpegProgressState::default();
    parse_ffmpeg_progress_line("frame=120", &mut state);
    parse_ffmpeg_progress_line("out_time_us=4000000", &mut state);
    parse_ffmpeg_progress_line("speed=2.00x", &mut state);
    parse_ffmpeg_progress_line("progress=continue", &mut state);
    assert_eq!(state.frame, 120);
    assert_eq!(state.out_time_us, 4_000_000);
    assert_eq!(state.speed, Some(2.0));
    assert!(!state.progress_end);

    // Remaining 6s at 2.0x speed -> 3000ms ETA
    let eta = compute_eta_ms(10_000_000, state.out_time_us, state.speed, 2000, 120, 300);
    assert_eq!(eta, 3000);

    // speed=N/A falls back cleanly to frame rate ETA
    parse_ffmpeg_progress_line("speed=N/A", &mut state);
    assert_eq!(state.speed, None);
    let fallback_eta = compute_eta_ms(10_000_000, 4_000_000, state.speed, 2000, 150, 300);
    assert_eq!(fallback_eta, 2000);

    // progress=end
    parse_ffmpeg_progress_line("progress=end", &mut state);
    assert!(state.progress_end);
    assert_eq!(
        compute_eta_ms(10_000_000, 10_000_000, Some(2.0), 5000, 300, 300),
        0
    );
}

struct SilentSourceReader;
impl AudioSourceReader for SilentSourceReader {
    fn read_stereo_f32(
        &mut self,
        _asset_id: &str,
        _source_frame: u64,
        out_interleaved: &mut [f32],
    ) -> Result<usize, wavestudio_audio::AudioError> {
        out_interleaved.fill(0.25);
        Ok(out_interleaved.len() / 2)
    }
}

#[test]
fn chunked_audio_mixdown_streams_exact_non_multiple_duration_in_4s_chunks() {
    // 9.5 seconds = 2 full 4s chunks (192,000 * 2) + 1.5s remainder (72,000) = 456,000 stereo frames
    let clips = vec![AudioMixClip {
        clip_id: "c1".to_owned(),
        asset_id: "a1".to_owned(),
        is_video_audio: false,
        start_us: 0,
        duration_us: 9_500_000,
        source_in_us: 0,
        source_out_us: 9_500_000,
        playback_speed: 1.0,
        end_behavior: EndBehavior::StopHide,
        enabled: true,
        track_muted: false,
        volume: 1.0,
        video_audio_enabled: false,
        include_in_analysis_mix: false,
    }];

    struct CountingWriter {
        bytes: usize,
        writes: usize,
        max_chunk_bytes: usize,
    }
    impl io::Write for CountingWriter {
        fn write(&mut self, buf: &[u8]) -> io::Result<usize> {
            self.bytes += buf.len();
            self.writes += 1;
            self.max_chunk_bytes = self.max_chunk_bytes.max(buf.len());
            Ok(buf.len())
        }
        fn flush(&mut self) -> io::Result<()> {
            Ok(())
        }
    }

    let cancel = AtomicBool::new(false);
    let mut reader = SilentSourceReader;
    let mut writer = CountingWriter {
        bytes: 0,
        writes: 0,
        max_chunk_bytes: 0,
    };

    let frames = stream_chunked_audio_mixdown(
        &clips,
        &mut reader,
        0,
        9_500_000,
        &cancel,
        &mut writer,
    )
    .unwrap();

    let expected_frames = (CANONICAL_SAMPLE_RATE as u64 * 95) / 10; // 456,000
    assert_eq!(frames, expected_frames);
    assert_eq!(writer.bytes, (expected_frames as usize) * 4);
    assert_eq!(writer.writes, 3, "9.5s should stream in 3 bounded <=4s chunks");
    assert_eq!(writer.max_chunk_bytes, CHUNK_FRAMES * 4);
}

#[derive(Clone, Copy)]
enum MockBehavior {
    Succeed,
    FailHardwareVideoEncode,
    SlowForCancel,
}

struct MockFactory {
    behavior: MockBehavior,
    spawn_log: Arc<Mutex<Vec<Vec<String>>>>,
}

struct MockSession {
    output_path: PathBuf,
    is_video_pass: bool,
    behavior: MockBehavior,
    progress_payload: Option<String>,
}

impl ExportProcessSession for MockSession {
    fn write_stdin(&mut self, _data: &[u8]) -> io::Result<()> {
        if !self.output_path.exists() {
            if let Some(p) = self.output_path.parent() {
                let _ = fs::create_dir_all(p);
            }
            let _ = fs::write(&self.output_path, b"partial-mock-bytes");
        }
        if matches!(self.behavior, MockBehavior::SlowForCancel) && self.is_video_pass {
            std::thread::sleep(Duration::from_millis(40));
        }
        Ok(())
    }

    fn close_stdin(&mut self) {}

    fn take_progress_reader(&mut self) -> Option<Box<dyn BufRead + Send>> {
        self.progress_payload
            .take()
            .map(|s| Box::new(Cursor::new(s.into_bytes())) as Box<dyn BufRead + Send>)
    }

    fn wait_with_cancel(&mut self, cancel: &AtomicBool) -> Result<ProcessExit, ExportError> {
        if cancel.load(Ordering::Relaxed) {
            return Err(ExportError::Cancelled);
        }
        if self.is_video_pass && matches!(self.behavior, MockBehavior::FailHardwareVideoEncode) {
            return Ok(ProcessExit {
                success: false,
                exit_code: Some(1),
                stderr: "Error initializing output stream: Cannot load nvcuda.dll".to_owned(),
            });
        }
        Ok(ProcessExit {
            success: true,
            exit_code: Some(0),
            stderr: String::new(),
        })
    }

    fn terminate(&mut self) {}
}

impl ExportProcessFactory for MockFactory {
    fn spawn_ffmpeg(
        &self,
        args: &[String],
        capture_stdout: bool,
    ) -> Result<Box<dyn ExportProcessSession>, ExportError> {
        self.spawn_log.lock().unwrap().push(args.to_vec());
        let out_path = PathBuf::from(args.last().unwrap());
        let progress_payload = if capture_stdout {
            Some("frame=15\nout_time_us=500000\nspeed=2.50x\nprogress=end\n".to_owned())
        } else {
            None
        };
        Ok(Box::new(MockSession {
            output_path: out_path,
            is_video_pass: capture_stdout,
            behavior: self.behavior,
            progress_payload,
        }))
    }
}

#[test]
fn hw_encoder_failure_preserves_m4a_for_cpu_retry_while_cancel_cleans_both() {
    let dir = make_temp_dir("fallback_cancel");
    let project = sample_project(160, 90);

    // 1. Hardware encoder failure: partial .mp4 deleted, temp .m4a PRESERVED for CPU retry!
    let mut hw_cfg = sample_export_config(&dir, EncoderChoice::H264Nvenc, ExportQuality::High);
    hw_cfg.width = 160;
    hw_cfg.height = 90;
    let m4a_path = hw_cfg.temp_m4a_path();
    let mp4_path = hw_cfg.output_mp4_path.clone();

    let spawn_log = Arc::new(Mutex::new(Vec::new()));
    let fail_factory = Arc::new(MockFactory {
        behavior: MockBehavior::FailHardwareVideoEncode,
        spawn_log: Arc::clone(&spawn_log),
    });

    let mut hw_job = ExportJobHandle::start(
        hw_cfg.clone(),
        project.clone(),
        AdapterMode::WarpSoftware,
        fail_factory,
        SilentSourceReader,
        EmptyMediaProvider,
        SyntheticAudioFrameEvaluator,
    )
    .unwrap();

    let snap = hw_job.wait_finished();
    assert_eq!(snap.state, ExportState::Failed);
    assert!(!mp4_path.exists(), "partial .mp4 must be deleted on HW failure");
    assert!(
        m4a_path.exists(),
        "temp .m4a MUST be preserved on HW encoder failure for explicit CPU fallback retry"
    );

    let err_info = hw_job.error_info().expect("error info populated");
    assert!(err_info.was_hardware_encoder);
    assert!(err_info.stderr_excerpt.contains("nvcuda"));
    assert_eq!(
        err_info.preserved_temp_m4a_path.as_deref(),
        Some(m4a_path.to_string_lossy().as_ref())
    );

    // 2. Explicit CPU fallback retry reusing preserved .m4a with identical quality -> skips Pass 1!
    let mut cpu_cfg = hw_cfg.clone();
    cpu_cfg.encoder = EncoderChoice::Libx264;
    cpu_cfg.reuse_temp_m4a_path = Some(m4a_path.clone());

    let retry_log = Arc::new(Mutex::new(Vec::new()));
    let ok_factory = Arc::new(MockFactory {
        behavior: MockBehavior::Succeed,
        spawn_log: Arc::clone(&retry_log),
    });
    let mut cpu_job = ExportJobHandle::start(
        cpu_cfg,
        project.clone(),
        AdapterMode::WarpSoftware,
        ok_factory,
        SilentSourceReader,
        EmptyMediaProvider,
        SyntheticAudioFrameEvaluator,
    )
    .unwrap();
    let cpu_snap = cpu_job.wait_finished();
    assert_eq!(cpu_snap.state, ExportState::Done);
    assert_eq!(
        retry_log.lock().unwrap().len(),
        1,
        "CPU retry reusing .m4a should skip Pass 1 and invoke FFmpeg only once"
    );
    assert!(mp4_path.exists(), "final .mp4 must exist after CPU retry");
    assert!(!m4a_path.exists(), "temp .m4a must be cleaned up after Done");

    // 3. Cancel removes BOTH partial .mp4 and temp .m4a!
    let dir_cancel = make_temp_dir("cancel_clean");
    let mut cancel_cfg =
        sample_export_config(&dir_cancel, EncoderChoice::Libx264, ExportQuality::Standard);
    cancel_cfg.width = 160;
    cancel_cfg.height = 90;
    cancel_cfg.range_end_us = 2_000_000; // 60 frames
    let cancel_m4a = cancel_cfg.temp_m4a_path();
    let cancel_mp4 = cancel_cfg.output_mp4_path.clone();

    let slow_factory = Arc::new(MockFactory {
        behavior: MockBehavior::SlowForCancel,
        spawn_log: Arc::new(Mutex::new(Vec::new())),
    });
    let mut cancel_job = ExportJobHandle::start(
        cancel_cfg,
        project,
        AdapterMode::WarpSoftware,
        slow_factory,
        SilentSourceReader,
        EmptyMediaProvider,
        SyntheticAudioFrameEvaluator,
    )
    .unwrap();
    std::thread::sleep(Duration::from_millis(60));
    cancel_job.cancel();
    let c_snap = cancel_job.wait_finished();
    assert_eq!(c_snap.state, ExportState::Cancelled);
    assert!(!cancel_mp4.exists(), "partial .mp4 must be deleted on cancel");
    assert!(!cancel_m4a.exists(), "temp .m4a must be deleted on cancel");

    let _ = fs::remove_dir_all(&dir);
    let _ = fs::remove_dir_all(&dir_cancel);
}

#[test]
fn headless_warp_preview_and_export_produce_identical_blake3_hashes_across_all_aspects() {
    let mut compositor = UnifiedCompositor::new(AdapterMode::WarpSoftware).unwrap();
    let audio = FrameAudioState::deterministic_synthetic(500_000);

    for (w, h) in [(320u32, 180u32), (180u32, 320u32), (240u32, 240u32)] {
        let project = sample_project(w, h);
        let (preview_hash, export_hash) = verify_preview_export_frame_parity_blake3(
            &mut compositor,
            &project,
            500_000,
            &audio,
            &EmptyMediaProvider,
            w,
            h,
        )
        .unwrap();
        assert_eq!(
            preview_hash, export_hash,
            "Preview(T) == Export(T) BLAKE3 parity failed for {w}x{h}"
        );
    }
}
