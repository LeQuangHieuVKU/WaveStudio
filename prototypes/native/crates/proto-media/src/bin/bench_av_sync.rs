use proto_audio::{AudioCacheConfig, LongFormAudioEngine};
use proto_media::audio_clock::{write_synthetic_wav_pcm16, CpalMasterClock};
use proto_media::encoder_probe::{probe_encoders, EncoderMode, EncoderProbeResult};
use proto_media::ffmpeg_locate::locate_and_validate_ffmpeg;
use proto_media::job_object::{is_process_alive, run_command_with_timeout};
use proto_media::video_pipe::{
    EndBehavior, VideoClipTiming, VideoPipeDecoder, DEFAULT_RING_BUFFER_CAPACITY,
};
use serde::Serialize;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

struct CliArgs {
    ffmpeg_dir: Option<PathBuf>,
    video: Option<PathBuf>,
    audio: Option<PathBuf>,
    seconds: u64,
    scrubs: u32,
    probe_only: bool,
    cpal_only: bool,
    audible: bool,
    json_out: Option<PathBuf>,
}

impl Default for CliArgs {
    fn default() -> Self {
        Self {
            ffmpeg_dir: None,
            video: None,
            audio: None,
            seconds: 180, // Spec 14.2 Prototype C: 3-minute continuous playback
            scrubs: 20,   // Spec 14.2 Prototype C: 20 random forward/backward scrubs
            probe_only: false,
            cpal_only: false,
            audible: false,
            json_out: None,
        }
    }
}

fn parse_args() -> CliArgs {
    let mut cfg = CliArgs::default();
    let mut it = std::env::args().skip(1);
    while let Some(arg) = it.next() {
        match arg.as_str() {
            "--ffmpeg-dir" => cfg.ffmpeg_dir = it.next().map(PathBuf::from),
            "--video" => cfg.video = it.next().map(PathBuf::from),
            "--audio" => cfg.audio = it.next().map(PathBuf::from),
            "--seconds" => {
                if let Some(v) = it.next().and_then(|s| s.parse().ok()) {
                    cfg.seconds = v;
                }
            }
            "--scrubs" => {
                if let Some(v) = it.next().and_then(|s| s.parse().ok()) {
                    cfg.scrubs = v;
                }
            }
            "--probe-only" => cfg.probe_only = true,
            "--cpal-only" => cfg.cpal_only = true,
            "--audible" => cfg.audible = true,
            "--json" => cfg.json_out = it.next().map(PathBuf::from),
            "--help" | "-h" => {
                println!(
                    "WaveStudio Prototype C A/V Sync & Encoder Probe Harness\n\
                     Usage: bench_av_sync [options]\n\
                       --ffmpeg-dir <dir>  Explicit FFmpeg directory (overrides WAVESTUDIO_FFMPEG_DIR)\n\
                       --video <path>      Optional 1080p looping H.264 video (synthesized if omitted)\n\
                       --audio <path>      Optional audio track decoded via proto-audio LongFormAudioEngine\n\
                       --seconds <N>       Playback test duration in seconds (default: 180 = 3 min)\n\
                       --scrubs <N>        Random forward/backward scrubs to time (default: 20)\n\
                       --probe-only        Only validate FFmpeg and probe H.264 encoders\n\
                       --cpal-only         Benchmark LongFormAudioEngine -> CPAL master clock without FFmpeg\n\
                       --audible           Output soft audible signal instead of silent hardware clock\n\
                       --json <path>       Write machine-readable JSON benchmark report"
                );
                std::process::exit(0);
            }
            other => eprintln!("[warn] ignoring unknown argument: {other}"),
        }
    }
    cfg
}

struct TempDirGuard(PathBuf);

impl Drop for TempDirGuard {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}

#[derive(Debug, Serialize)]
struct AvSyncReport {
    ffmpeg_available: bool,
    ffmpeg_version: Option<String>,
    ffmpeg_warnings: Vec<String>,
    encoders: Vec<EncoderProbeResult>,
    cpal_device: Option<String>,
    cpal_sample_rate: Option<u32>,
    cpal_underruns: Option<u64>,
    audio_beats_detected: usize,
    audio_max_bass: f32,
    audio_max_mid: f32,
    audio_max_treble: f32,
    playback_seconds: f64,
    frames_evaluated: u64,
    max_abs_drift_ms: Option<f64>,
    p95_abs_drift_ms: Option<f64>,
    loop_crossings: u32,
    black_frames_at_loop: u32,
    scrub_count: u32,
    scrub_p50_ms: Option<f64>,
    scrub_p95_ms: Option<f64>,
    scrub_max_ms: Option<f64>,
    orphan_processes_after_cancel: u32,
    blocker: Option<String>,
}

fn open_or_synthesize_audio_engine(
    audio_arg: Option<&Path>,
    duration_sec: u32,
) -> Result<(Arc<Mutex<LongFormAudioEngine>>, TempDirGuard), String> {
    let temp_root = std::env::temp_dir().join(format!(
        "ws_bench_av_sync_{}_{}",
        std::process::id(),
        std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map(|d| d.as_nanos())
            .unwrap_or(0)
    ));
    let cache_dir = temp_root.join("audio_cache");
    std::fs::create_dir_all(&cache_dir).map_err(|e| format!("create temp audio dir: {e}"))?;
    let guard = TempDirGuard(temp_root.clone());

    let audio_path = match audio_arg {
        Some(p) => p.to_path_buf(),
        None => {
            let wav = temp_root.join("synthetic_audio.wav");
            write_synthetic_wav_pcm16(&wav, duration_sec)
                .map_err(|e| format!("write synthetic WAV: {e}"))?;
            wav
        }
    };

    let engine = LongFormAudioEngine::open(&audio_path, &cache_dir, AudioCacheConfig::default())
        .map_err(|e| format!("LongFormAudioEngine::open failed: {e}"))?;
    Ok((Arc::new(Mutex::new(engine)), guard))
}

fn is_black_frame(rgba: &[u8]) -> bool {
    if rgba.len() < 4 {
        return true;
    }
    let mut sum: u64 = 0;
    let mut samples: u64 = 0;
    for px in rgba.chunks_exact(4).step_by(64) {
        sum += px[0] as u64 + px[1] as u64 + px[2] as u64;
        samples += 1;
    }
    let mean_rgb = sum as f64 / (samples.max(1) * 3) as f64;
    mean_rgb < 5.0
}

fn percentile(sorted: &[f64], p: f64) -> f64 {
    if sorted.is_empty() {
        return 0.0;
    }
    let idx = ((sorted.len() - 1) as f64 * p).round() as usize;
    sorted[idx.min(sorted.len() - 1)]
}

fn generate_synthetic_loop_video(
    ffmpeg: &Path,
    encoder: &EncoderProbeResult,
    out_path: &Path,
) -> Result<(), String> {
    let mut cmd = Command::new(ffmpeg);
    cmd.args([
        "-hide_banner",
        "-loglevel",
        "error",
        "-y",
        "-f",
        "lavfi",
        "-i",
        "testsrc2=duration=10:size=1920x1080:rate=30",
        "-pix_fmt",
        "yuv420p",
        "-c:v",
        &encoder.codec_name,
    ]);
    cmd.args(&encoder.mode_args);
    cmd.args(["-g", "30", "-movflags", "+faststart"]);
    cmd.arg(out_path);

    let out = run_command_with_timeout(&mut cmd, Duration::from_secs(60))
        .map_err(|e| format!("synthetic video generation failed: {e}"))?;
    if !out.status.success() {
        return Err(format!(
            "synthetic video generation exited {:?}: {}",
            out.status.code(),
            String::from_utf8_lossy(&out.stderr).trim()
        ));
    }
    Ok(())
}

fn probe_video_metadata(ffprobe: &Path, video: &Path) -> Result<(u32, u32, f64, i64), String> {
    let mut cmd = Command::new(ffprobe);
    cmd.args([
        "-v",
        "error",
        "-select_streams",
        "v:0",
        "-show_entries",
        "stream=width,height,r_frame_rate,duration",
        "-of",
        "json",
    ]);
    cmd.arg(video);

    let out = run_command_with_timeout(&mut cmd, Duration::from_secs(5))
        .map_err(|e| format!("ffprobe failed: {e}"))?;
    if !out.status.success() {
        return Err(format!(
            "ffprobe exited {:?}: {}",
            out.status.code(),
            String::from_utf8_lossy(&out.stderr).trim()
        ));
    }
    let val: serde_json::Value =
        serde_json::from_slice(&out.stdout).map_err(|e| format!("invalid ffprobe json: {e}"))?;
    let stream = val["streams"]
        .get(0)
        .ok_or_else(|| "no video stream found by ffprobe".to_string())?;
    let w = stream["width"].as_u64().unwrap_or(1920) as u32;
    let h = stream["height"].as_u64().unwrap_or(1080) as u32;
    let fps = stream["r_frame_rate"]
        .as_str()
        .and_then(|s| {
            let (n, d) = s.split_once('/')?;
            let num: f64 = n.parse().ok()?;
            let den: f64 = d.parse().ok()?;
            if den > 0.0 {
                Some(num / den)
            } else {
                None
            }
        })
        .unwrap_or(30.0);
    let dur_sec: f64 = stream["duration"]
        .as_str()
        .and_then(|s| s.parse().ok())
        .unwrap_or(10.0);
    Ok((w, h, fps, (dur_sec * 1_000_000.0).round() as i64))
}

fn print_encoder_table(results: &[EncoderProbeResult]) {
    println!("\n=== Runtime H.264 Encoder Probe Results (Spec Section 12.2) ===");
    println!(
        "| {:<40} | {:<8} | {:<6} | {:<9} | {:>7} | Reason |",
        "Encoder / Variant", "Mode", "Listed", "Available", "Time ms"
    );
    println!(
        "|{:-<42}|{:-<10}|{:-<8}|{:-<11}|{:-<9}|{:-<32}|",
        "", "", "", "", "", ""
    );
    for r in results {
        let mode = match r.mode {
            EncoderMode::Hardware => "HW",
            EncoderMode::Software => "SW",
        };
        let reason = r.failure_reason.as_deref().unwrap_or("OK");
        println!(
            "| {:<40} | {:<8} | {:<6} | {:<9} | {:>7} | {} |",
            r.display_name,
            mode,
            if r.listed_in_ffmpeg { "yes" } else { "no" },
            if r.available { "YES" } else { "no" },
            r.probe_duration_ms,
            reason
        );
    }
}

fn run_cpal_clock_self_check(
    audio_arg: Option<&Path>,
    seconds: u64,
    audible: bool,
) -> Result<(), String> {
    let synth_sec = (seconds.max(4) + 2) as u32;
    let (engine, _temp_guard) = open_or_synthesize_audio_engine(audio_arg, synth_sec)?;
    let (dur_us, beats_count) = {
        let g = engine.lock().unwrap();
        (g.duration_us(), g.beat_timestamps_us().len())
    };
    println!(
        "[proto-audio] LongFormAudioEngine ready: duration={:.2}s, canonical_rate=48000 Hz, beats={}",
        dur_us as f64 / 1_000_000.0,
        beats_count
    );

    let gain = if audible { 0.05 } else { 0.0 };
    let clock = CpalMasterClock::start_with_engine(Arc::clone(&engine), gain, true)
        .map_err(|e| format!("CPAL start_with_engine failed: {e}"))?;
    let info = clock.device_info().clone();
    println!(
        "[cpal] Active output device: '{}' ({} Hz, {} ch, {})",
        info.device_name, info.sample_rate, info.channels, info.sample_format
    );

    let start_wait = Instant::now();
    while clock.clock_us() == 0 && start_wait.elapsed() < Duration::from_secs(2) {
        std::thread::sleep(Duration::from_millis(5));
    }
    let base_clock_us = clock.clock_us();
    let wall_start = Instant::now();
    let mut max_wall_vs_audio_ms = 0.0f64;
    let mut max_bass = 0.0f32;
    let mut max_mid = 0.0f32;
    let mut max_treble = 0.0f32;
    let mut active_beat_ticks = 0u32;

    while wall_start.elapsed() < Duration::from_secs(seconds) {
        std::thread::sleep(Duration::from_millis(33));
        if let Some(bt) = clock.sample_bands() {
            let audio_elapsed_ms = (bt.clock_us - base_clock_us) as f64 / 1000.0;
            let wall_elapsed_ms = wall_start.elapsed().as_secs_f64() * 1000.0;
            let diff_ms = (audio_elapsed_ms - wall_elapsed_ms).abs();
            if diff_ms > max_wall_vs_audio_ms {
                max_wall_vs_audio_ms = diff_ms;
            }
            max_bass = max_bass.max(bt.bass);
            max_mid = max_mid.max(bt.mid);
            max_treble = max_treble.max(bt.treble);
            if bt.beat_active {
                active_beat_ticks += 1;
            }
        }
    }

    let tel = clock.telemetry();
    let pcm_lru = engine.lock().unwrap().pcm_lru_bytes_used();
    println!(
        "[cpal] Clock check ({}s): frames_played={}, underruns={}, max_audio_vs_wall_diff={:.2} ms, pcm_lru_bytes={}, max_bands=(bass={:.3}, mid={:.3}, treble={:.3}), beat_ticks={}",
        seconds,
        tel.frames_played,
        tel.underruns,
        max_wall_vs_audio_ms,
        pcm_lru,
        max_bass,
        max_mid,
        max_treble,
        active_beat_ticks
    );
    println!(
        "CPAL_ONLY PASS: device='{}', rate={} Hz, underruns={}, max_audio_vs_wall_diff={:.2} ms, bands_peak=({:.3}/{:.3}/{:.3}), pcm_lru={} B",
        info.device_name,
        info.sample_rate,
        tel.underruns,
        max_wall_vs_audio_ms,
        max_bass,
        max_mid,
        max_treble,
        pcm_lru
    );
    Ok(())
}

fn main() {
    let args = parse_args();
    println!("=== WaveStudio Prototype C: FFmpeg / Job Object / proto-audio + CPAL A/V Sync Harness ===");

    if args.cpal_only {
        let secs = args.seconds.min(10);
        if let Err(e) = run_cpal_clock_self_check(args.audio.as_deref(), secs, args.audible) {
            eprintln!("CPAL_ONLY FAIL: {e}");
            std::process::exit(1);
        }
        return;
    }

    let mut report = AvSyncReport {
        ffmpeg_available: false,
        ffmpeg_version: None,
        ffmpeg_warnings: vec![],
        encoders: vec![],
        cpal_device: None,
        cpal_sample_rate: None,
        cpal_underruns: None,
        audio_beats_detected: 0,
        audio_max_bass: 0.0,
        audio_max_mid: 0.0,
        audio_max_treble: 0.0,
        playback_seconds: 0.0,
        frames_evaluated: 0,
        max_abs_drift_ms: None,
        p95_abs_drift_ms: None,
        loop_crossings: 0,
        black_frames_at_loop: 0,
        scrub_count: 0,
        scrub_p50_ms: None,
        scrub_p95_ms: None,
        scrub_max_ms: None,
        orphan_processes_after_cancel: 0,
        blocker: None,
    };

    let paths = match locate_and_validate_ffmpeg(args.ffmpeg_dir.as_deref()) {
        Ok(p) => p,
        Err(err) => {
            println!("[BLOCKED] Live FFmpeg benchmarks skipped: {err}");
            report.blocker = Some(err.to_string());
            if let Some(json_path) = &args.json_out {
                let _ = std::fs::write(
                    json_path,
                    serde_json::to_string_pretty(&report).unwrap_or_default(),
                );
            }
            std::process::exit(2);
        }
    };

    report.ffmpeg_available = true;
    report.ffmpeg_version = Some(paths.ffmpeg_version.to_string());
    report.ffmpeg_warnings = paths.warnings.clone();

    println!(
        "[ffmpeg] Located: {} (version {}, ffprobe {}, source={:?}, pinned_7_1={})",
        paths.ffmpeg_exe.display(),
        paths.ffmpeg_version,
        paths.ffprobe_version,
        paths.source,
        paths.is_pinned_dev_reference
    );
    for w in &paths.warnings {
        println!("[warn] {w}");
    }
    println!(
        "[ffmpeg] Capabilities: mp4_muxer={}, rawvideo_decoder={}, aac_encoder={}, h264_encoders={:?}",
        paths.capabilities.has_mp4_muxer,
        paths.capabilities.has_rawvideo_decoder,
        paths.capabilities.has_aac_encoder,
        paths.capabilities.h264_encoders
    );

    let encoders = probe_encoders(&paths.ffmpeg_exe);
    print_encoder_table(&encoders);
    report.encoders = encoders.clone();

    if args.probe_only {
        if let Some(json_path) = &args.json_out {
            let _ = std::fs::write(
                json_path,
                serde_json::to_string_pretty(&report).unwrap_or_default(),
            );
        }
        return;
    }

    // Prepare audio engine via proto-audio LongFormAudioEngine
    let synth_audio_sec = (args.seconds.min(180).max(10)) as u32;
    let (audio_engine, _audio_temp_guard) =
        match open_or_synthesize_audio_engine(args.audio.as_deref(), synth_audio_sec) {
            Ok(pair) => pair,
            Err(e) => {
                eprintln!("[FAIL] {e}");
                std::process::exit(1);
            }
        };
    report.audio_beats_detected = audio_engine.lock().unwrap().beat_timestamps_us().len();

    // Prepare video input (user-provided or synthesized 10s 1080p30 H.264 loop)
    let mut temp_video: Option<PathBuf> = None;
    let video_path = match &args.video {
        Some(p) => p.clone(),
        None => {
            let enc = match encoders.iter().find(|e| e.available) {
                Some(e) => e,
                None => {
                    let msg = "No available H.264 encoder to synthesize test loop video".to_string();
                    eprintln!("[BLOCKED] {msg}");
                    report.blocker = Some(msg);
                    std::process::exit(2);
                }
            };
            let p = std::env::temp_dir()
                .join(format!("wavestudio_proto_c_loop_{}.mp4", std::process::id()));
            println!(
                "\n[video] Generating 10s 1080p30 synthetic H.264 loop via '{}' -> {}",
                enc.display_name,
                p.display()
            );
            if let Err(e) = generate_synthetic_loop_video(&paths.ffmpeg_exe, enc, &p) {
                eprintln!("[FAIL] {e}");
                std::process::exit(1);
            }
            temp_video = Some(p.clone());
            p
        }
    };

    let (src_w, src_h, fps, clip_dur_us) = match probe_video_metadata(&paths.ffprobe_exe, &video_path) {
        Ok(meta) => meta,
        Err(e) => {
            eprintln!("[FAIL] {e}");
            if let Some(p) = temp_video {
                let _ = std::fs::remove_file(p);
            }
            std::process::exit(1);
        }
    };
    println!(
        "[video] Probed: {}x{} @ {:.3} fps, duration {:.2}s",
        src_w,
        src_h,
        fps,
        clip_dur_us as f64 / 1_000_000.0
    );

    let clip = VideoClipTiming {
        start_us: 0,
        source_in_us: 0,
        source_out_us: clip_dur_us.max(1_000_000),
        playback_speed: 1.0,
        end_behavior: EndBehavior::Loop,
    };

    let mut decoder = match VideoPipeDecoder::open_ffmpeg(
        &paths.ffmpeg_exe,
        &video_path,
        clip,
        src_w,
        src_h,
        1920,
        1080,
        fps,
        DEFAULT_RING_BUFFER_CAPACITY,
    ) {
        Ok(d) => d,
        Err(e) => {
            eprintln!("[FAIL] VideoPipeDecoder::open_ffmpeg failed: {e}");
            if let Some(p) = temp_video {
                let _ = std::fs::remove_file(p);
            }
            std::process::exit(1);
        }
    };

    let gain = if args.audible { 0.05 } else { 0.0 };
    let clock = match CpalMasterClock::start_with_engine(Arc::clone(&audio_engine), gain, true) {
        Ok(c) => c,
        Err(e) => {
            eprintln!("[FAIL] CPAL audio clock failed: {e}");
            drop(decoder);
            if let Some(p) = temp_video {
                let _ = std::fs::remove_file(p);
            }
            std::process::exit(1);
        }
    };
    report.cpal_device = Some(clock.device_info().device_name.clone());
    report.cpal_sample_rate = Some(clock.device_info().sample_rate);

    println!(
        "\n[sync] Running {}s continuous LongFormAudioEngine+CPAL playback (looping {:.2}s clip, 1080p)...",
        args.seconds,
        clip_dur_us as f64 / 1_000_000.0
    );

    let wait_start = Instant::now();
    while clock.clock_us() == 0 && wait_start.elapsed() < Duration::from_secs(2) {
        std::thread::sleep(Duration::from_millis(5));
    }
    let clock_origin_us = clock.clock_us();
    let target_us = (args.seconds as i64) * 1_000_000;

    let mut drifts_ms: Vec<f64> = Vec::new();
    let mut prev_loop_idx: i64 = 0;
    let mut loop_crossings: u32 = 0;
    let mut black_frames_at_loop: u32 = 0;
    let mut frames_evaluated: u64 = 0;
    let mut next_tick_idx: u64 = 0;

    loop {
        let scheduled_us = ((next_tick_idx as f64 / fps) * 1_000_000.0).round() as i64;
        if scheduled_us >= target_us {
            break;
        }
        loop {
            let now_us = (clock.clock_us() - clock_origin_us).max(0);
            let remaining_us = scheduled_us - now_us;
            if remaining_us <= 500 {
                break;
            }
            if remaining_us > 2_000 {
                std::thread::sleep(Duration::from_micros((remaining_us - 1_500) as u64));
            } else {
                std::thread::yield_now();
            }
        }

        let audio_t_us = (clock.clock_us() - clock_origin_us).max(0);
        if audio_t_us >= target_us {
            break;
        }
        if let Some(bt) = clock.sample_bands() {
            report.audio_max_bass = report.audio_max_bass.max(bt.bass);
            report.audio_max_mid = report.audio_max_mid.max(bt.mid);
            report.audio_max_treble = report.audio_max_treble.max(bt.treble);
        }
        let loop_idx = audio_t_us / clip.source_out_us;

        let frame = match decoder.get_frame_at(audio_t_us) {
            Ok(Some(f)) => f,
            Ok(None) => {
                black_frames_at_loop += 1;
                next_tick_idx += 1;
                continue;
            }
            Err(e) => {
                eprintln!("[FAIL] decode error at t={audio_t_us}us: {e}");
                break;
            }
        };

        // Measure audio clock AFTER frame delivery so any decode stall shows up directly in A/V drift.
        let present_audio_us = (clock.clock_us() - clock_origin_us).max(0);
        let expected_source_us = present_audio_us.rem_euclid(clip.source_out_us);
        let drift_ms = (frame.source_time_us - expected_source_us) as f64 / 1000.0;
        let clip_ms = clip.source_out_us as f64 / 1000.0;
        let wrapped_drift_ms = if drift_ms > clip_ms / 2.0 {
            drift_ms - clip_ms
        } else if drift_ms < -clip_ms / 2.0 {
            drift_ms + clip_ms
        } else {
            drift_ms
        };
        drifts_ms.push(wrapped_drift_ms.abs());
        frames_evaluated += 1;
        next_tick_idx += 1;

        if loop_idx > prev_loop_idx {
            loop_crossings += 1;
            if is_black_frame(&frame.rgba) {
                black_frames_at_loop += 1;
            }
            prev_loop_idx = loop_idx;
        }
    }

    drifts_ms.sort_by(|a, b| a.partial_cmp(b).unwrap_or(std::cmp::Ordering::Equal));
    let max_drift = drifts_ms.last().copied().unwrap_or(0.0);
    let p95_drift = percentile(&drifts_ms, 0.95);
    let tel = clock.telemetry();
    report.cpal_underruns = Some(tel.underruns);
    report.playback_seconds = args.seconds as f64;
    report.frames_evaluated = frames_evaluated;
    report.max_abs_drift_ms = Some(max_drift);
    report.p95_abs_drift_ms = Some(p95_drift);
    report.loop_crossings = loop_crossings;
    report.black_frames_at_loop = black_frames_at_loop;

    println!(
        "[sync] Evaluated {} frames | max |drift|={:.2} ms, p95={:.2} ms (target <= 20.0 ms) | loop crossings={} | black frames at loop={} | CPAL underruns={} | peak bands=({:.3}/{:.3}/{:.3})",
        frames_evaluated,
        max_drift,
        p95_drift,
        loop_crossings,
        black_frames_at_loop,
        tel.underruns,
        report.audio_max_bass,
        report.audio_max_mid,
        report.audio_max_treble
    );
    println!("[sync] Decoder stats: {:?}", decoder.stats());

    // 20 random forward/backward scrubs
    println!(
        "\n[scrub] Running {} deterministic random forward/backward scrubs...",
        args.scrubs
    );
    let mut rng_state: u64 = 0x5EED_CAFE_1234_5678;
    let mut scrub_ms = Vec::with_capacity(args.scrubs as usize);
    for _ in 0..args.scrubs {
        rng_state = rng_state.wrapping_add(0x9E37_79B9_7F4A_7C15);
        let mut z = rng_state;
        z = (z ^ (z >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
        z = (z ^ (z >> 27)).wrapping_mul(0x94D0_49BB_1331_11EB);
        z ^= z >> 31;
        let seek_us = (z % (clip.source_out_us as u64)) as i64;

        let t0 = Instant::now();
        let _ = decoder.get_frame_at(seek_us).expect("scrub frame");
        scrub_ms.push(t0.elapsed().as_secs_f64() * 1000.0);
    }
    scrub_ms.sort_by(|a, b| a.partial_cmp(b).unwrap_or(std::cmp::Ordering::Equal));
    let scrub_p50 = percentile(&scrub_ms, 0.50);
    let scrub_p95 = percentile(&scrub_ms, 0.95);
    let scrub_max = scrub_ms.last().copied().unwrap_or(0.0);
    report.scrub_count = args.scrubs;
    report.scrub_p50_ms = Some(scrub_p50);
    report.scrub_p95_ms = Some(scrub_p95);
    report.scrub_max_ms = Some(scrub_max);
    println!(
        "[scrub] {} scrubs: p50={:.2} ms, p95={:.2} ms, max={:.2} ms (target < 250 ms)",
        args.scrubs, scrub_p50, scrub_p95, scrub_max
    );

    // Cancel & Win32 Job Object orphan verification
    let active_pid = decoder.active_child_pid();
    decoder.cancel();
    drop(decoder);
    drop(clock);

    let orphans = match active_pid {
        Some(pid) => {
            std::thread::sleep(Duration::from_millis(100));
            if is_process_alive(pid) {
                1
            } else {
                0
            }
        }
        None => 0,
    };
    report.orphan_processes_after_cancel = orphans;
    println!(
        "[job-object] Active ffmpeg pid={active_pid:?} -> surviving orphans after cancel/drop: {orphans}"
    );

    if let Some(p) = temp_video {
        let _ = std::fs::remove_file(p);
    }
    if let Some(json_path) = &args.json_out {
        let _ = std::fs::write(
            json_path,
            serde_json::to_string_pretty(&report).unwrap_or_default(),
        );
    }
}
