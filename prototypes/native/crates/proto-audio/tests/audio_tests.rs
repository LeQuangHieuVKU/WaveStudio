use std::fs::{self, File, OpenOptions as FsOpenOptions};
use std::io::{Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::Arc;
use std::time::{Duration, SystemTime};

use proto_audio::{
    checkpoint_path_for, compute_fingerprint, downmix_to_stereo, evict_lru_caches, read_checkpoint,
    stereo_f32_to_i16, write_checkpoint, AudioCacheConfig, AudioError, ChannelLayout,
    ChunkedFftAnalyzer, DiskSpaceProvider, EnvelopeParams, FrequencyBand, LongFormAudioEngine,
    OpenOptions, StereoResampler, CHUNK_FRAMES, FFT_SIZE, ITU_FOLD_GAIN, PIPELINE_FORMAT_VERSION,
};

struct TempTestDir {
    path: PathBuf,
}

impl TempTestDir {
    fn new(label: &str) -> Self {
        static COUNTER: AtomicU64 = AtomicU64::new(0);
        let id = COUNTER.fetch_add(1, Ordering::Relaxed);
        let pid = std::process::id();
        let path = std::env::temp_dir().join(format!("ws_proto_audio_test_{pid}_{id}_{label}"));
        let _ = fs::remove_dir_all(&path);
        fs::create_dir_all(&path).expect("create temp test dir");
        Self { path }
    }

    fn path(&self) -> &Path {
        &self.path
    }
}

impl Drop for TempTestDir {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.path);
    }
}

fn write_stereo_wav_i16(path: &Path, sample_rate: u32, samples: &[[i16; 2]]) {
    let num_channels: u16 = 2;
    let bits_per_sample: u16 = 16;
    let byte_rate: u32 = sample_rate * num_channels as u32 * (bits_per_sample as u32 / 8);
    let block_align: u16 = num_channels * (bits_per_sample / 8);
    let data_bytes: u32 = (samples.len() * 4) as u32;
    let riff_size: u32 = 36 + data_bytes;

    let mut f = File::create(path).expect("create wav");
    f.write_all(b"RIFF").unwrap();
    f.write_all(&riff_size.to_le_bytes()).unwrap();
    f.write_all(b"WAVE").unwrap();
    f.write_all(b"fmt ").unwrap();
    f.write_all(&16u32.to_le_bytes()).unwrap();
    f.write_all(&1u16.to_le_bytes()).unwrap(); // PCM
    f.write_all(&num_channels.to_le_bytes()).unwrap();
    f.write_all(&sample_rate.to_le_bytes()).unwrap();
    f.write_all(&byte_rate.to_le_bytes()).unwrap();
    f.write_all(&block_align.to_le_bytes()).unwrap();
    f.write_all(&bits_per_sample.to_le_bytes()).unwrap();
    f.write_all(b"data").unwrap();
    f.write_all(&data_bytes.to_le_bytes()).unwrap();

    let mut buf = Vec::with_capacity(samples.len() * 4);
    for &[l, r] in samples {
        buf.extend_from_slice(&l.to_le_bytes());
        buf.extend_from_slice(&r.to_le_bytes());
    }
    f.write_all(&buf).unwrap();
    f.flush().unwrap();
}

fn synth_multitone_stereo_f32(sample_rate: u32, num_frames: usize) -> Vec<[f32; 2]> {
    let sr = sample_rate as f64;
    let two_pi = std::f64::consts::TAU;
    let mut out = Vec::with_capacity(num_frames);
    for i in 0..num_frames {
        let t = i as f64 / sr;
        // Kick impulse every 0.5s + bass + mid + treble
        let beat_phase = t % 0.5;
        let kick = if beat_phase < 0.08 {
            ((-beat_phase * 35.0).exp() * (two_pi * 65.0 * beat_phase).sin()) as f32 * 0.45
        } else {
            0.0
        };
        let bass = (two_pi * 80.0 * t).sin() as f32 * 0.25;
        let mid = (two_pi * 1000.0 * t).sin() as f32 * 0.15;
        let treble = (two_pi * 7500.0 * t).sin() as f32 * 0.10;
        let l = (kick + bass + mid + treble).clamp(-0.98, 0.98);
        let r = (kick + bass * 0.9 - mid * 0.8 + treble).clamp(-0.98, 0.98);
        out.push([l, r]);
    }
    out
}

fn synth_multitone_wav(path: &Path, sample_rate: u32, duration_sec: f64) -> Vec<[f32; 2]> {
    let num_frames = (sample_rate as f64 * duration_sec).round() as usize;
    let f32_frames = synth_multitone_stereo_f32(sample_rate, num_frames);
    let i16_frames: Vec<[i16; 2]> = f32_frames
        .iter()
        .map(|&[l, r]| [stereo_f32_to_i16(l), stereo_f32_to_i16(r)])
        .collect();
    write_stereo_wav_i16(path, sample_rate, &i16_frames);
    f32_frames
}

#[test]
fn fingerprint_detects_in_place_byte_change_same_size_same_mtime() {
    let tmp = TempTestDir::new("fp");

    // Case 1: Small file (<= 192 KiB -> full file BLAKE3)
    let small_path = tmp.path().join("small.bin");
    let small_data = vec![0x5Au8; 64 * 1024];
    fs::write(&small_path, &small_data).unwrap();
    let orig_mtime = fs::metadata(&small_path).unwrap().modified().unwrap();
    let fp_small_1 = compute_fingerprint(&small_path, PIPELINE_FORMAT_VERSION).unwrap();

    {
        let mut f = FsOpenOptions::new().write(true).open(&small_path).unwrap();
        f.seek(SeekFrom::Start(12_345)).unwrap();
        f.write_all(&[0x5B]).unwrap();
        f.flush().unwrap();
        f.set_modified(orig_mtime).unwrap();
    }
    let fp_small_2 = compute_fingerprint(&small_path, PIPELINE_FORMAT_VERSION).unwrap();
    assert_eq!(fp_small_1.file_size_bytes, fp_small_2.file_size_bytes);
    assert_eq!(fp_small_1.mtime_utc_ns, fp_small_2.mtime_utc_ns);
    assert_ne!(fp_small_1.blake3_digest, fp_small_2.blake3_digest);
    assert_ne!(fp_small_1, fp_small_2);

    // Case 2: Large file (> 192 KiB -> 3-window 64 KiB head/mid/tail BLAKE3)
    let large_size: u64 = 512 * 1024;
    let large_path = tmp.path().join("large.bin");
    fs::write(&large_path, vec![0x33u8; large_size as usize]).unwrap();
    let large_mtime = fs::metadata(&large_path).unwrap().modified().unwrap();
    let base_fp = compute_fingerprint(&large_path, PIPELINE_FORMAT_VERSION).unwrap();

    // Flip 1 byte in head, midpoint, and tail windows while keeping identical size & mtime
    for &offset in &[1024u64, large_size / 2 + 2048, large_size - 1024] {
        fs::write(&large_path, vec![0x33u8; large_size as usize]).unwrap();
        {
            let mut f = FsOpenOptions::new().write(true).open(&large_path).unwrap();
            f.seek(SeekFrom::Start(offset)).unwrap();
            f.write_all(&[0x34]).unwrap();
            f.flush().unwrap();
            f.set_modified(large_mtime).unwrap();
        }
        let edited_fp = compute_fingerprint(&large_path, PIPELINE_FORMAT_VERSION).unwrap();
        assert_eq!(base_fp.file_size_bytes, edited_fp.file_size_bytes);
        assert_eq!(base_fp.mtime_utc_ns, edited_fp.mtime_utc_ns);
        assert_ne!(
            base_fp.blake3_digest, edited_fp.blake3_digest,
            "byte flip at offset {offset} must change BLAKE3 digest"
        );
    }

    // Pipeline version bump also invalidates fingerprint
    let fp_v2 = compute_fingerprint(&large_path, PIPELINE_FORMAT_VERSION + 1).unwrap();
    assert_ne!(base_fp.pipeline_format_version, fp_v2.pipeline_format_version);
    assert_ne!(base_fp, fp_v2);
}

#[test]
fn downmix_mono_stereo_5_1_matches_itu_matrix() {
    // Mono: L = M, R = M
    let mut mono_out = Vec::new();
    downmix_to_stereo(ChannelLayout::Mono, &[0.5, -0.25, 1.5, -1.5], &mut mono_out);
    assert_eq!(
        mono_out,
        vec![[0.5, 0.5], [-0.25, -0.25], [1.0, 1.0], [-1.0, -1.0]]
    );

    // Stereo: passthrough (bit-exact in [-1, 1])
    let mut stereo_out = Vec::new();
    downmix_to_stereo(ChannelLayout::Stereo, &[0.125, -0.75, -1.2, 1.4], &mut stereo_out);
    assert_eq!(stereo_out, vec![[0.125, -0.75], [-1.0, 1.0]]);

    // 5.1 (FL, FR, FC, LFE, BL, BR): ITU-R BS.775-3 omitting LFE, clamped to [-1, 1]
    let fl = 0.2f32;
    let fr = 0.3f32;
    let fc = 0.4f32;
    let lfe = 1.0f32; // must be dropped completely
    let bl = 0.25f32;
    let br = -0.15f32;

    let mut out_51 = Vec::new();
    // Frame 1: normal range; Frame 2: overflow clamp check
    let input_51 = [
        fl, fr, fc, lfe, bl, br, // frame 0: exact ITU matrix check
        0.9, 0.9, 0.8, 1.0, 0.5, 0.6, // frame 1: positive overflow clamps to [1.0, 1.0]
        -0.9, -0.9, -0.8, 1.0, -0.5, -0.6, // frame 2: negative overflow clamps to [-1.0, -1.0]
    ];
    downmix_to_stereo(ChannelLayout::Surround5_1, &input_51, &mut out_51);
    assert_eq!(out_51.len(), 3);

    let expected_l = fl + ITU_FOLD_GAIN * fc + ITU_FOLD_GAIN * bl;
    let expected_r = fr + ITU_FOLD_GAIN * fc + ITU_FOLD_GAIN * br;
    assert!((out_51[0][0] - expected_l).abs() < 1e-6);
    assert!((out_51[0][1] - expected_r).abs() < 1e-6);
    assert_eq!(out_51[1], [1.0, 1.0]);
    assert_eq!(out_51[2], [-1.0, -1.0]);
}

#[test]
fn resampler_44100_to_48000_chunk_boundary_matches_monolithic() {
    let tmp = TempTestDir::new("resample");
    let wav_441 = tmp.path().join("tone_44100.wav");
    let cache_dir = tmp.path().join("cache");

    // 10 seconds at 44.1 kHz (> 2 canonical 4-second chunks at 48 kHz)
    let source_f32 = synth_multitone_wav(&wav_441, 44_100, 10.0);

    // Monolithic single-pass resample of the exact quantized source samples
    let mono_input: Vec<[f32; 2]> = source_f32
        .iter()
        .map(|&[l, r]| {
            let li = stereo_f32_to_i16(l) as f32 / 32768.0;
            let ri = stereo_f32_to_i16(r) as f32 / 32768.0;
            [li, ri]
        })
        .collect();
    let mut monolithic_resampler = StereoResampler::new(44_100).unwrap();
    let mut monolithic_out = Vec::new();
    monolithic_resampler
        .push_stereo(&mono_input, &mut monolithic_out)
        .unwrap();
    monolithic_resampler.finish(&mut monolithic_out).unwrap();

    // Chunked decode + resample via LongFormAudioEngine
    let mut engine = LongFormAudioEngine::open(&wav_441, &cache_dir, AudioCacheConfig::default())
        .expect("open 44.1kHz wav");
    assert_eq!(engine.sample_rate(), 48_000);

    let total_frames = engine.total_frames() as usize;
    assert!(
        total_frames > CHUNK_FRAMES * 2,
        "expected > 2 canonical chunks, got {total_frames} frames"
    );
    assert!(
        (total_frames as isize - monolithic_out.len() as isize).abs() <= 4,
        "frame count mismatch: engine={total_frames}, monolithic={}",
        monolithic_out.len()
    );

    let compare_len = total_frames.min(monolithic_out.len());
    let mut engine_interleaved = vec![0.0f32; compare_len * 2];
    let read_frames = engine.read_stereo_f32(0, &mut engine_interleaved).unwrap();
    assert_eq!(read_frames, compare_len);

    let mut max_lsb_diff: i32 = 0;
    for i in 0..compare_len {
        let eng_l = stereo_f32_to_i16(engine_interleaved[i * 2]);
        let eng_r = stereo_f32_to_i16(engine_interleaved[i * 2 + 1]);
        let ref_l = stereo_f32_to_i16(monolithic_out[i][0]);
        let ref_r = stereo_f32_to_i16(monolithic_out[i][1]);
        max_lsb_diff = max_lsb_diff.max((eng_l as i32 - ref_l as i32).abs());
        max_lsb_diff = max_lsb_diff.max((eng_r as i32 - ref_r as i32).abs());
    }
    assert!(
        max_lsb_diff <= 1,
        "chunked vs monolithic 44.1->48 kHz max LSB diff was {max_lsb_diff} (must be <= 1)"
    );

    // Also confirm 48 kHz bypasses resampler bit-exactly (0 LSB diff)
    let wav_48 = tmp.path().join("tone_48000.wav");
    let src_48 = synth_multitone_wav(&wav_48, 48_000, 5.0);
    let mut eng_48 = LongFormAudioEngine::open(&wav_48, &cache_dir, AudioCacheConfig::default())
        .expect("open 48kHz wav");
    let mut buf_48 = vec![0.0f32; src_48.len() * 2];
    let n48 = eng_48.read_stereo_f32(0, &mut buf_48).unwrap();
    assert_eq!(n48, src_48.len());
    for i in 0..src_48.len() {
        assert_eq!(
            stereo_f32_to_i16(buf_48[i * 2]),
            stereo_f32_to_i16(src_48[i][0])
        );
        assert_eq!(
            stereo_f32_to_i16(buf_48[i * 2 + 1]),
            stereo_f32_to_i16(src_48[i][1])
        );
    }
}

#[test]
fn fft_overlap_tail_mono_f32_2048_matches_monolithic() {
    // 3 full canonical chunks = 12 seconds @ 48 kHz
    let total_samples = CHUNK_FRAMES * 3;
    let stereo = synth_multitone_stereo_f32(48_000, total_samples);
    let mono: Vec<f32> = stereo.iter().map(|&[l, r]| 0.5 * (l + r)).collect();

    // Monolithic pass
    let mut monolithic_analyzer = ChunkedFftAnalyzer::new();
    let monolithic_frames = monolithic_analyzer.process_mono_chunk(&mono);

    // Chunked pass with explicit [f32; 2048] overlap tail handoff across every chunk boundary
    let mut chunked_frames = Vec::with_capacity(monolithic_frames.len());
    let mut tail = [0.0f32; FFT_SIZE];
    for c in 0..3 {
        let mut chunk_analyzer = if c == 0 {
            ChunkedFftAnalyzer::new()
        } else {
            ChunkedFftAnalyzer::from_overlap_tail(tail)
        };
        let slice = &mono[c * CHUNK_FRAMES..(c + 1) * CHUNK_FRAMES];
        chunked_frames.extend(chunk_analyzer.process_mono_chunk(slice));
        tail = chunk_analyzer.overlap_tail();
    }

    assert_eq!(monolithic_frames.len(), chunked_frames.len());
    assert_eq!(monolithic_frames.len(), 3 * 480);

    let mut max_diff: f32 = 0.0;
    for (idx, (m, c)) in monolithic_frames.iter().zip(chunked_frames.iter()).enumerate() {
        max_diff = max_diff.max((m.coarse.bass - c.coarse.bass).abs());
        max_diff = max_diff.max((m.coarse.mid - c.coarse.mid).abs());
        max_diff = max_diff.max((m.coarse.treble - c.coarse.treble).abs());
        max_diff = max_diff.max((m.coarse.onset_flux - c.coarse.onset_flux).abs());
        for b in 0..128 {
            max_diff = max_diff.max((m.spectrum_bins[b] - c.spectrum_bins[b]).abs());
        }
        assert!(
            max_diff < 1e-6,
            "FFT mismatch at hop {idx}: max_diff={max_diff}"
        );
    }
    assert!(max_diff < 1e-6, "max FFT diff was {max_diff}");
}

#[test]
fn scrub_attack_release_is_deterministic() {
    let tmp = TempTestDir::new("scrub");
    let wav_path = tmp.path().join("beats.wav");
    let cache_dir = tmp.path().join("cache");
    synth_multitone_wav(&wav_path, 48_000, 8.0);

    let mut engine = LongFormAudioEngine::open(&wav_path, &cache_dir, AudioCacheConfig::default())
        .expect("open beats wav");

    let params = EnvelopeParams {
        band: FrequencyBand::Bass,
        sensitivity: 1.25,
        attack_ms: 12.0,
        release_ms: 140.0,
        smoothing: 0.4,
    };

    let timestamps: Vec<i64> = (0..=16).map(|i| i * 475_000).collect();

    // Forward sequential evaluation
    let forward_bands: Vec<_> = timestamps
        .iter()
        .map(|&t| engine.evaluate_bands_at(t))
        .collect();
    let forward_env: Vec<_> = timestamps
        .iter()
        .map(|&t| engine.evaluate_envelope_at(t, params))
        .collect();

    // Reverse and scrambled scrub evaluation
    let scrub_order = [16, 2, 11, 0, 15, 7, 1, 14, 9, 4, 16, 6, 3, 12, 8, 5, 10, 13];
    for &idx in &scrub_order {
        let t = timestamps[idx];
        let b = engine.evaluate_bands_at(t);
        let e = engine.evaluate_envelope_at(t, params);
        assert_eq!(b, forward_bands[idx], "bands diverged on scrub at t={t}");
        assert!(
            (e - forward_env[idx]).abs() < 1e-7,
            "envelope diverged on scrub at t={t}: {e} vs {}",
            forward_env[idx]
        );
    }
    assert!(
        forward_env.iter().any(|&v| v > 0.01),
        "expected non-zero bass envelope energy"
    );
}

#[test]
fn checkpoint_resume_and_vbr_tail_mismatch_fallback() {
    let tmp = TempTestDir::new("ckpt");
    let cfg = AudioCacheConfig {
        checkpoint_interval_sec: 4, // checkpoint every chunk so chunk 10 is guaranteed committed
        ..AudioCacheConfig::default()
    };

    // Case A: Canonical 48 kHz track -> bit-exact (0 LSB) resume + VBR tail mismatch fallback
    {
        let wav_48 = tmp.path().join("long_50s_48k.wav");
        let ref_cache = tmp.path().join("cache_ref_48");
        let resume_cache = tmp.path().join("cache_resume_48");
        let mismatch_cache = tmp.path().join("cache_mismatch_48");
        synth_multitone_wav(&wav_48, 48_000, 50.0);

        let mut ref_engine = LongFormAudioEngine::open(&wav_48, &ref_cache, cfg.clone()).unwrap();
        let total_frames = ref_engine.total_frames() as usize;
        let mut ref_pcm = vec![0.0f32; total_frames * 2];
        ref_engine.read_stereo_f32(0, &mut ref_pcm).unwrap();
        let ref_bands: Vec<_> = (0..50)
            .map(|s| ref_engine.evaluate_bands_at(s * 1_000_000))
            .collect();

        // Interrupt after chunk 10
        let cancel = Arc::new(AtomicBool::new(false));
        let cancel_cb = Arc::clone(&cancel);
        let interrupt_res = LongFormAudioEngine::open_with_options(
            &wav_48,
            &resume_cache,
            cfg.clone(),
            OpenOptions {
                cancel: Some(cancel),
                on_progress: Some(Box::new(move |p| {
                    if p.committed_chunks >= 10 {
                        cancel_cb.store(true, Ordering::SeqCst);
                    }
                })),
                ..Default::default()
            },
        );
        assert!(matches!(interrupt_res, Err(AudioError::Cancelled)));

        let fp = compute_fingerprint(&wav_48, PIPELINE_FORMAT_VERSION).unwrap();
        let ckpt_path = checkpoint_path_for(&resume_cache, &fp);
        assert!(ckpt_path.exists());
        let ckpt = read_checkpoint(&ckpt_path).unwrap();
        assert_eq!(ckpt.last_committed_chunk_idx, 10);
        assert!(
            ckpt.source_preroll_seek_us <= 38_000_000,
            "preroll seek must be >= 2s before 40s checkpoint, got {}",
            ckpt.source_preroll_seek_us
        );
        assert!(ckpt.verify_crc32());

        let mut resumed = LongFormAudioEngine::open(&wav_48, &resume_cache, cfg.clone()).unwrap();
        assert!(resumed.resumed_from_checkpoint());
        assert!(!resumed.fell_back_to_clean_reindex());
        assert_eq!(resumed.total_frames(), ref_engine.total_frames());

        let mut resumed_pcm = vec![0.0f32; total_frames * 2];
        resumed.read_stereo_f32(0, &mut resumed_pcm).unwrap();
        assert_eq!(resumed_pcm, ref_pcm, "48 kHz resumed PCM must be bit-exact");
        for s in 0..50 {
            assert_eq!(resumed.evaluate_bands_at(s as i64 * 1_000_000), ref_bands[s]);
        }

        // Corrupt tail_verify_frames_i16 (recomputing CRC32) -> VBR mismatch fallback
        let cancel2 = Arc::new(AtomicBool::new(false));
        let cancel2_cb = Arc::clone(&cancel2);
        let interrupt2 = LongFormAudioEngine::open_with_options(
            &wav_48,
            &mismatch_cache,
            cfg.clone(),
            OpenOptions {
                cancel: Some(cancel2),
                on_progress: Some(Box::new(move |p| {
                    if p.committed_chunks >= 10 {
                        cancel2_cb.store(true, Ordering::SeqCst);
                    }
                })),
                ..Default::default()
            },
        );
        assert!(matches!(interrupt2, Err(AudioError::Cancelled)));

        let ckpt_path2 = checkpoint_path_for(&mismatch_cache, &fp);
        let mut tampered = read_checkpoint(&ckpt_path2).unwrap();
        tampered.tail_verify_frames_i16[0] = tampered.tail_verify_frames_i16[0].wrapping_add(1000);
        tampered.header_crc32 = tampered.compute_crc32();
        write_checkpoint(&ckpt_path2, &tampered).unwrap();

        let mut recovered = LongFormAudioEngine::open(&wav_48, &mismatch_cache, cfg.clone())
            .expect("fallback reindex on tail mismatch");
        assert!(recovered.fell_back_to_clean_reindex());
        let mut recovered_pcm = vec![0.0f32; total_frames * 2];
        recovered.read_stereo_f32(0, &mut recovered_pcm).unwrap();
        assert_eq!(recovered_pcm, ref_pcm);
    }

    // Case B: Resampled 44.1 kHz track -> 2s pre-roll primes SincFixedIn filter within <= 1 LSB + fallback
    {
        let wav_441 = tmp.path().join("long_50s_441.wav");
        let ref_cache = tmp.path().join("cache_ref_441");
        let resume_cache = tmp.path().join("cache_resume_441");
        synth_multitone_wav(&wav_441, 44_100, 50.0);

        let mut ref_engine = LongFormAudioEngine::open(&wav_441, &ref_cache, cfg.clone()).unwrap();
        let total_frames = ref_engine.total_frames() as usize;
        let mut ref_pcm = vec![0.0f32; total_frames * 2];
        ref_engine.read_stereo_f32(0, &mut ref_pcm).unwrap();

        let cancel = Arc::new(AtomicBool::new(false));
        let cancel_cb = Arc::clone(&cancel);
        let interrupt_res = LongFormAudioEngine::open_with_options(
            &wav_441,
            &resume_cache,
            cfg.clone(),
            OpenOptions {
                cancel: Some(cancel),
                on_progress: Some(Box::new(move |p| {
                    if p.committed_chunks >= 10 {
                        cancel_cb.store(true, Ordering::SeqCst);
                    }
                })),
                ..Default::default()
            },
        );
        assert!(matches!(interrupt_res, Err(AudioError::Cancelled)));

        let mut resumed = LongFormAudioEngine::open(&wav_441, &resume_cache, cfg).unwrap();
        assert!(resumed.resumed_from_checkpoint());
        assert!(!resumed.fell_back_to_clean_reindex());
        assert_eq!(resumed.total_frames(), ref_engine.total_frames());

        let mut resumed_pcm = vec![0.0f32; total_frames * 2];
        resumed.read_stereo_f32(0, &mut resumed_pcm).unwrap();
        let max_lsb = resumed_pcm
            .iter()
            .zip(ref_pcm.iter())
            .map(|(&a, &b)| (stereo_f32_to_i16(a) as i32 - stereo_f32_to_i16(b) as i32).abs())
            .max()
            .unwrap_or(0);
        assert!(
            max_lsb <= 1,
            "44.1 kHz pre-roll resumed PCM max LSB diff was {max_lsb} (must be <= 1)"
        );
        for s in 0..50 {
            let b_ref = ref_engine.evaluate_bands_at(s * 1_000_000);
            let b_res = resumed.evaluate_bands_at(s * 1_000_000);
            assert!((b_ref.bass - b_res.bass).abs() < 1e-4);
            assert!((b_ref.mid - b_res.mid).abs() < 1e-4);
            assert!((b_ref.treble - b_res.treble).abs() < 1e-4);
            assert_eq!(b_ref.beat_active, b_res.beat_active);
        }
    }
}

struct MockDiskSpace {
    free_bytes: Arc<AtomicU64>,
}

impl DiskSpaceProvider for MockDiskSpace {
    fn available_bytes(&self, _path: &Path) -> std::io::Result<u64> {
        Ok(self.free_bytes.load(Ordering::SeqCst))
    }
}

#[test]
fn low_disk_space_check_pauses_cleanly() {
    let tmp = TempTestDir::new("disklow");
    let wav_path = tmp.path().join("track_16s.wav");
    let cache_dir = tmp.path().join("cache");
    synth_multitone_wav(&wav_path, 48_000, 16.0);

    let cfg = AudioCacheConfig {
        checkpoint_interval_sec: 4,
        ..AudioCacheConfig::default()
    };

    // Case 1: Pre-flight disk space below required * 1.25 + 512 MiB
    let low_free = Arc::new(AtomicU64::new(100 * 1024 * 1024)); // 100 MiB < 512 MiB floor
    let res = LongFormAudioEngine::open_with_options(
        &wav_path,
        &cache_dir,
        cfg.clone(),
        OpenOptions {
            disk_space_provider: Some(Arc::new(MockDiskSpace {
                free_bytes: Arc::clone(&low_free),
            })),
            ..Default::default()
        },
    );
    assert!(
        matches!(res, Err(AudioError::DiskSpaceLow { .. })),
        "expected DiskSpaceLow pre-flight error"
    );

    // Case 2: Mid-stream space drops after chunk 2 -> pauses cleanly without corrupting .part
    let dynamic_free = Arc::new(AtomicU64::new(4 * 1024 * 1024 * 1024)); // 4 GiB initially
    let free_for_cb = Arc::clone(&dynamic_free);
    let mid_res = LongFormAudioEngine::open_with_options(
        &wav_path,
        &cache_dir,
        cfg.clone(),
        OpenOptions {
            disk_space_provider: Some(Arc::new(MockDiskSpace {
                free_bytes: Arc::clone(&dynamic_free),
            })),
            on_progress: Some(Box::new(move |p| {
                if p.committed_chunks >= 2 {
                    free_for_cb.store(200 * 1024 * 1024, Ordering::SeqCst);
                }
            })),
            ..Default::default()
        },
    );
    assert!(
        matches!(mid_res, Err(AudioError::DiskSpaceLow { .. })),
        "expected DiskSpaceLow mid-stream pause"
    );

    // Verify checkpoint .part remained uncorrupted and resumable once disk space returns
    let fp = compute_fingerprint(&wav_path, PIPELINE_FORMAT_VERSION).unwrap();
    let ckpt_path = checkpoint_path_for(&cache_dir, &fp);
    assert!(ckpt_path.exists());
    let ckpt = read_checkpoint(&ckpt_path).unwrap();
    assert!(ckpt.verify_crc32());
    assert!(ckpt.last_committed_chunk_idx >= 2);

    dynamic_free.store(4 * 1024 * 1024 * 1024, Ordering::SeqCst);
    let resumed = LongFormAudioEngine::open_with_options(
        &wav_path,
        &cache_dir,
        cfg,
        OpenOptions {
            disk_space_provider: Some(Arc::new(MockDiskSpace {
                free_bytes: dynamic_free,
            })),
            ..Default::default()
        },
    )
    .expect("resume after freeing disk space");
    assert!(resumed.resumed_from_checkpoint());
}

#[test]
fn lru_eviction_never_evicts_active_project() {
    let tmp = TempTestDir::new("evict");
    let root = tmp.path();

    let proj_old = root.join("proj_old").join("Cache");
    let proj_mid = root.join("proj_mid").join("Cache");
    let proj_active = root.join("proj_active").join("Cache");
    fs::create_dir_all(&proj_old).unwrap();
    fs::create_dir_all(&proj_mid).unwrap();
    fs::create_dir_all(&proj_active).unwrap();

    let now = SystemTime::now();
    let write_with_age = |path: &Path, size: usize, age_secs: u64| {
        fs::write(path, vec![0xAAu8; size]).unwrap();
        let f = FsOpenOptions::new().write(true).open(path).unwrap();
        f.set_modified(now - Duration::from_secs(age_secs)).unwrap();
    };

    let mb = 1024 * 1024;
    // Create proj_mid BEFORE proj_old on disk, then backdate proj_old's mtime so LRU must use timestamps
    write_with_age(&proj_mid.join("b.pcm16"), 2 * mb, 1800);
    write_with_age(&proj_mid.join("b.peaks"), 256 * 1024, 1800);
    write_with_age(&proj_mid.join("b.analysis"), 256 * 1024, 1800);

    write_with_age(&proj_old.join("a.pcm16"), 2 * mb, 3600);
    write_with_age(&proj_old.join("a.peaks"), 256 * 1024, 3600);
    write_with_age(&proj_old.join("a.analysis"), 256 * 1024, 3600);

    write_with_age(&proj_active.join("c.pcm16"), 2 * mb, 60);
    write_with_age(&proj_active.join("c.peaks"), 256 * 1024, 60);
    write_with_age(&proj_active.join("c.analysis"), 256 * 1024, 60);

    // Cap at 6 MiB -> must evict proj_old/a.pcm16 (2 MiB) first, keeping proj_old peaks/analysis & proj_mid & proj_active
    let freed = evict_lru_caches(root, (6 * mb) as u64, &proj_active).unwrap();
    assert_eq!(freed, (2 * mb) as u64);
    assert!(!proj_old.join("a.pcm16").exists());
    assert!(proj_old.join("a.peaks").exists());
    assert!(proj_old.join("a.analysis").exists());
    assert!(proj_mid.join("b.pcm16").exists());
    assert!(proj_active.join("c.pcm16").exists());

    // Now set an extreme tiny cap (1 KiB) -> evicts all closed-project files, NEVER touches active project!
    let freed2 = evict_lru_caches(root, 1024, &proj_active).unwrap();
    assert!(freed2 > 0);
    assert!(!proj_mid.join("b.pcm16").exists());
    assert!(!proj_mid.join("b.peaks").exists());
    assert!(!proj_old.join("a.peaks").exists());
    assert!(proj_active.join("c.pcm16").exists());
    assert!(proj_active.join("c.peaks").exists());
    assert!(proj_active.join("c.analysis").exists());
}
