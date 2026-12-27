use std::collections::HashMap;
use std::fs::{self, File, OpenOptions as FsOpenOptions};
use std::io::{self, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use wavestudio_audio::{
    checkpoint_path_for, compute_fingerprint, downmix_to_stereo, evict_lru_caches,
    probe_audio_file, read_checkpoint, write_checkpoint, write_synthetic_wav_pcm16,
    write_synthetic_wav_pcm16_rate, AudioBusKind, AudioCacheConfig, AudioError, AudioMixClip,
    AudioSourceReader, ChannelLayout, ChunkedFftAnalyzer, CpalMasterClock, DiskSpaceProvider,
    DualBusMixer, EnvelopeParams, FrequencyBand, LongFormAudioEngine, OpenOptions, StereoResampler,
    CANONICAL_SAMPLE_RATE, CHUNK_FRAMES, ITU_FOLD_GAIN, PIPELINE_FORMAT_VERSION,
};
use wavestudio_core::EngineProjectState;

fn make_temp_dir(label: &str) -> PathBuf {
    static COUNTER: AtomicU64 = AtomicU64::new(0);
    let nanos = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_nanos();
    let id = COUNTER.fetch_add(1, Ordering::Relaxed);
    let dir = std::env::temp_dir().join(format!("ws_audio_test_{label}_{nanos}_{id}"));
    fs::create_dir_all(&dir).unwrap();
    dir
}

struct MockDiskSpace {
    available: AtomicU64,
}

impl DiskSpaceProvider for MockDiskSpace {
    fn available_bytes(&self, _path: &Path) -> io::Result<u64> {
        Ok(self.available.load(Ordering::Relaxed))
    }
}

#[test]
fn source_fingerprint_detects_in_place_edit_and_pipeline_version_bump() {
    let dir = make_temp_dir("fp");
    let path = dir.join("large.bin");
    let mut data = vec![0x22u8; 300 * 1024];
    fs::write(&path, &data).unwrap();

    let fp1 = compute_fingerprint(&path, PIPELINE_FORMAT_VERSION).unwrap();
    let fp_v2 = compute_fingerprint(&path, PIPELINE_FORMAT_VERSION + 1).unwrap();
    assert_ne!(fp1, fp_v2);
    assert_ne!(fp1.cache_key_hex(), fp_v2.cache_key_hex());

    // Flip 1 byte in the middle 64 KiB window with identical file size
    data[150 * 1024 + 7] ^= 0xFF;
    let mut f = FsOpenOptions::new().write(true).open(&path).unwrap();
    f.seek(SeekFrom::Start(0)).unwrap();
    f.write_all(&data).unwrap();
    f.flush().unwrap();
    drop(f);

    let fp2 = compute_fingerprint(&path, PIPELINE_FORMAT_VERSION).unwrap();
    assert_eq!(fp1.file_size_bytes, fp2.file_size_bytes);
    assert_ne!(fp1.blake3_digest, fp2.blake3_digest);

    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn itu_downmix_omits_lfe_and_sinc_resampler_is_deterministic() {
    // 5.1: [FL, FR, FC, LFE, BL, BR]
    let input_5_1 = [0.4f32, 0.2, 0.3, 0.99, 0.1, 0.2];
    let mut out = Vec::new();
    downmix_to_stereo(ChannelLayout::Surround5_1, &input_5_1, &mut out);
    assert_eq!(out.len(), 1);
    let expected_l = 0.4 + ITU_FOLD_GAIN * 0.3 + ITU_FOLD_GAIN * 0.1;
    let expected_r = 0.2 + ITU_FOLD_GAIN * 0.3 + ITU_FOLD_GAIN * 0.2;
    assert!((out[0][0] - expected_l).abs() < 1e-6);
    assert!((out[0][1] - expected_r).abs() < 1e-6);

    // 48 kHz bypass is bit-exact
    let mut bypass = StereoResampler::new(CANONICAL_SAMPLE_RATE).unwrap();
    assert!(bypass.is_bypass());
    let src = vec![[0.25f32, -0.5f32]; 1024];
    let mut res = Vec::new();
    bypass.push_stereo(&src, &mut res).unwrap();
    bypass.finish(&mut res).unwrap();
    assert_eq!(res, src);

    // 44.1 kHz -> 48 kHz chunked matches monolithic
    let total_in = 44_100usize;
    let mut sine = Vec::with_capacity(total_in);
    for i in 0..total_in {
        let t = i as f32 / 44_100.0;
        let v = (std::f32::consts::TAU * 440.0 * t).sin() * 0.5;
        sine.push([v, -v]);
    }
    let mut mono_r = StereoResampler::new(44_100).unwrap();
    let mut mono_out = Vec::new();
    mono_r.push_stereo(&sine, &mut mono_out).unwrap();
    mono_r.finish(&mut mono_out).unwrap();

    let mut chunk_r = StereoResampler::new(44_100).unwrap();
    let mut chunk_out = Vec::new();
    for piece in sine.chunks(1000) {
        chunk_r.push_stereo(piece, &mut chunk_out).unwrap();
    }
    chunk_r.finish(&mut chunk_out).unwrap();

    assert_eq!(mono_out.len(), chunk_out.len());
    for (a, b) in mono_out.iter().zip(chunk_out.iter()) {
        assert!((a[0] - b[0]).abs() < 1e-6);
        assert!((a[1] - b[1]).abs() < 1e-6);
    }
}

#[test]
fn chunked_fft_matches_monolithic_and_scrub_envelope_is_order_independent() {
    let total = CHUNK_FRAMES * 2;
    let mut mono = Vec::with_capacity(total);
    for i in 0..total {
        let t = i as f32 / CANONICAL_SAMPLE_RATE as f32;
        mono.push(0.5 * (std::f32::consts::TAU * 80.0 * t).sin());
    }

    let mut monolithic = ChunkedFftAnalyzer::new();
    let mono_frames = monolithic.process_mono_chunk(&mono);

    let mut chunked = ChunkedFftAnalyzer::new();
    let mut chunked_frames = chunked.process_mono_chunk(&mono[..CHUNK_FRAMES]);
    let mut resumed = ChunkedFftAnalyzer::from_overlap_tail(chunked.overlap_tail());
    chunked_frames.extend(resumed.process_mono_chunk(&mono[CHUNK_FRAMES..]));

    assert_eq!(mono_frames.len(), chunked_frames.len());
    for (a, b) in mono_frames.iter().zip(chunked_frames.iter()) {
        assert!((a.coarse.bass - b.coarse.bass).abs() < 1e-5);
        assert!((a.coarse.onset_flux - b.coarse.onset_flux).abs() < 1e-5);
    }

    // Order-independent scrub envelope parity on LongFormAudioEngine
    let dir = make_temp_dir("scrub");
    let wav = dir.join("song.wav");
    let cache = dir.join("cache");
    write_synthetic_wav_pcm16(&wav, 10).unwrap();

    let mut engine = LongFormAudioEngine::open(&wav, &cache, AudioCacheConfig::default()).unwrap();
    let params = EnvelopeParams {
        band: FrequencyBand::Bass,
        sensitivity: 1.2,
        attack_ms: 20.0,
        release_ms: 180.0,
        smoothing: 0.35,
    };
    let forward = engine.evaluate_envelope_at(4_500_000, params);
    let _ = engine.evaluate_envelope_at(9_000_000, params);
    let _ = engine.evaluate_envelope_at(1_000_000, params);
    let backward = engine.evaluate_envelope_at(4_500_000, params);
    assert_eq!(forward.to_bits(), backward.to_bits());

    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn checkpoint_resume_r3_atomic_peaks_and_corrupt_tail_fallback() {
    let dir = make_temp_dir("ckpt");
    let wav = dir.join("track_44k.wav");
    let cache_full = dir.join("cache_full");
    let cache_resume = dir.join("cache_resume");
    write_synthetic_wav_pcm16_rate(&wav, 44_100, 12).unwrap();

    let cfg = AudioCacheConfig {
        checkpoint_interval_sec: 4,
        ..AudioCacheConfig::default()
    };

    // Baseline clean full index
    let mut full = LongFormAudioEngine::open(&wav, &cache_full, cfg.clone()).unwrap();
    assert!(!full.was_warm_cache());
    assert!(!full.resumed_from_checkpoint());

    // Confirm zero leftover .part / .peaks.final.tmp files (R-3 check)
    for entry in fs::read_dir(&cache_full).unwrap() {
        let name = entry.unwrap().file_name().to_string_lossy().into_owned();
        assert!(!name.ends_with(".part"), "unexpected leftover part file: {name}");
        assert!(
            !name.ends_with(".peaks.final.tmp"),
            "unexpected leftover R-3 temp file: {name}"
        );
    }

    // Cancel after first checkpoint chunk
    let cancel = Arc::new(AtomicBool::new(false));
    let cancel_cb = Arc::clone(&cancel);
    let interrupted = LongFormAudioEngine::open_with_options(
        &wav,
        &cache_resume,
        cfg.clone(),
        OpenOptions {
            cancel: Some(cancel),
            on_progress: Some(Box::new(move |p| {
                if p.committed_chunks >= 1 {
                    cancel_cb.store(true, Ordering::Relaxed);
                }
            })),
            ..OpenOptions::default()
        },
    );
    assert!(matches!(interrupted, Err(AudioError::Cancelled)));

    // Resume from checkpoint -> must match full index within <= 1 LSB
    let mut resumed = LongFormAudioEngine::open(&wav, &cache_resume, cfg.clone()).unwrap();
    assert!(resumed.resumed_from_checkpoint());
    assert_eq!(resumed.total_frames(), full.total_frames());

    let mut a = vec![0.0f32; 4096];
    let mut b = vec![0.0f32; 4096];
    full.seek_and_read(6_000_000, &mut a).unwrap();
    resumed.seek_and_read(6_000_000, &mut b).unwrap();
    for (&x, &y) in a.iter().zip(b.iter()) {
        assert!((x - y).abs() <= (1.0 / 32768.0) + 1e-6);
    }

    // Warm reopen
    let warm = LongFormAudioEngine::open(&wav, &cache_resume, cfg.clone()).unwrap();
    assert!(warm.was_warm_cache());

    // Corrupt checkpoint tail_verify_frames_i16 -> must fall back cleanly to full re-index
    let cache_corrupt = dir.join("cache_corrupt");
    let cancel2 = Arc::new(AtomicBool::new(false));
    let cancel2_cb = Arc::clone(&cancel2);
    let _ = LongFormAudioEngine::open_with_options(
        &wav,
        &cache_corrupt,
        cfg.clone(),
        OpenOptions {
            cancel: Some(cancel2),
            on_progress: Some(Box::new(move |p| {
                if p.committed_chunks >= 1 {
                    cancel2_cb.store(true, Ordering::Relaxed);
                }
            })),
            ..OpenOptions::default()
        },
    );
    let fp = compute_fingerprint(&wav, PIPELINE_FORMAT_VERSION).unwrap();
    let ckpt_path = checkpoint_path_for(&cache_corrupt, &fp);
    let mut ckpt = read_checkpoint(&ckpt_path).unwrap();
    ckpt.tail_verify_frames_i16[0] ^= 0x3FFF;
    ckpt.header_crc32 = ckpt.compute_crc32();
    write_checkpoint(&ckpt_path, &ckpt).unwrap();

    let fallback = LongFormAudioEngine::open(&wav, &cache_corrupt, cfg).unwrap();
    assert!(fallback.fell_back_to_clean_reindex());
    assert!(!fallback.resumed_from_checkpoint());

    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn disk_space_monitor_and_cross_project_eviction_protect_active_project() {
    let dir = make_temp_dir("evict");
    let wav = dir.join("tiny.wav");
    write_synthetic_wav_pcm16(&wav, 2).unwrap();

    // Low disk space pre-flight guard
    let mock_disk = Arc::new(MockDiskSpace {
        available: AtomicU64::new(100 * 1024 * 1024), // < 512 MiB floor
    });
    let res = LongFormAudioEngine::open_with_options(
        &wav,
        &dir.join("cache_low"),
        AudioCacheConfig::default(),
        OpenOptions {
            disk_space_provider: Some(mock_disk),
            ..OpenOptions::default()
        },
    );
    assert!(matches!(res, Err(AudioError::DiskSpaceLow { .. })));

    // Cross-project eviction: active project protected, old closed .pcm16 evicted before .peaks
    let root = dir.join("projects");
    let active = root.join("proj_active").join("Cache");
    let closed = root.join("proj_closed").join("Cache");
    fs::create_dir_all(&active).unwrap();
    fs::create_dir_all(&closed).unwrap();

    let active_pcm = active.join("a.pcm16");
    let closed_pcm = closed.join("b.pcm16");
    let closed_peaks = closed.join("b.peaks");
    File::create(&active_pcm)
        .unwrap()
        .write_all(&vec![1u8; 4096])
        .unwrap();
    File::create(&closed_pcm)
        .unwrap()
        .write_all(&vec![2u8; 4096])
        .unwrap();
    File::create(&closed_peaks)
        .unwrap()
        .write_all(&vec![3u8; 1024])
        .unwrap();

    let freed = evict_lru_caches(&root, 5120, &root.join("proj_active")).unwrap();
    assert_eq!(freed, 4096);
    assert!(active_pcm.exists(), "active project cache must never be evicted");
    assert!(!closed_pcm.exists(), "closed .pcm16 should be evicted first");
    assert!(closed_peaks.exists(), "lightweight .peaks preserved when cap satisfied");

    let _ = fs::remove_dir_all(&dir);
}

struct ConstantSourceReader {
    samples: HashMap<String, Vec<[f32; 2]>>,
}

impl AudioSourceReader for ConstantSourceReader {
    fn read_stereo_f32(
        &mut self,
        asset_id: &str,
        source_frame: u64,
        out_interleaved: &mut [f32],
    ) -> Result<usize, AudioError> {
        let Some(data) = self.samples.get(asset_id) else {
            return Ok(0);
        };
        let req = out_interleaved.len() / 2;
        let start = source_frame as usize;
        if start >= data.len() {
            return Ok(0);
        }
        let take = req.min(data.len() - start);
        for i in 0..take {
            out_interleaved[i * 2] = data[start + i][0];
            out_interleaved[i * 2 + 1] = data[start + i][1];
        }
        Ok(take)
    }
}

#[test]
fn dual_bus_mixer_isolates_output_and_analysis_buses_and_loops_cleanly() {
    let project_json = r#"{
      "schemaVersion": 1,
      "canvas": { "width": 1920, "height": 1080, "fps": 60 },
      "tracks": [
        {
          "id": "track_audio",
          "name": "Song",
          "type": "Audio",
          "zOrder": 0,
          "isVisible": true,
          "isMuted": false,
          "isLocked": false,
          "clips": [
            {
              "id": "clip_song",
              "name": "Song",
              "type": "Audio",
              "assetId": "song",
              "enabled": true,
              "startUs": 0,
              "durationUs": 2000000,
              "sourceInUs": 0,
              "sourceOutUs": 2000000,
              "endBehavior": "StopHide",
              "volume": 0.4
            }
          ]
        },
        {
          "id": "track_vid_default",
          "name": "Bg Video Muted Default",
          "type": "Video",
          "zOrder": 10,
          "isVisible": true,
          "isMuted": false,
          "isLocked": false,
          "clips": [
            {
              "id": "clip_vid_muted",
              "name": "Vid Muted",
              "type": "Video",
              "assetId": "vid_muted",
              "enabled": true,
              "startUs": 0,
              "durationUs": 2000000,
              "sourceInUs": 0,
              "sourceOutUs": 1000000,
              "endBehavior": "Loop",
              "videoAudio": { "enabled": false, "volume": 1.0, "includeInAnalysisMix": false }
            }
          ]
        },
        {
          "id": "track_vid_output_only",
          "name": "Bg Video Output Only",
          "type": "Video",
          "zOrder": 11,
          "isVisible": true,
          "isMuted": false,
          "isLocked": false,
          "clips": [
            {
              "id": "clip_vid_out",
              "name": "Vid Out",
              "type": "Video",
              "assetId": "vid_out",
              "enabled": true,
              "startUs": 0,
              "durationUs": 2000000,
              "sourceInUs": 0,
              "sourceOutUs": 1000000,
              "endBehavior": "Loop",
              "videoAudio": { "enabled": true, "volume": 0.3, "includeInAnalysisMix": false }
            }
          ]
        },
        {
          "id": "track_vid_both",
          "name": "Bg Video Output+Analysis",
          "type": "Video",
          "zOrder": 12,
          "isVisible": true,
          "isMuted": false,
          "isLocked": false,
          "clips": [
            {
              "id": "clip_vid_both",
              "name": "Vid Both",
              "type": "Video",
              "assetId": "vid_both",
              "enabled": true,
              "startUs": 0,
              "durationUs": 2000000,
              "sourceInUs": 0,
              "sourceOutUs": 1000000,
              "endBehavior": "Loop",
              "videoAudio": { "enabled": true, "volume": 0.2, "includeInAnalysisMix": true }
            }
          ]
        }
      ]
    }"#;

    let state = EngineProjectState::from_json_str(project_json).unwrap();
    let clips = AudioMixClip::from_project_state(&state);
    assert_eq!(clips.len(), 4);

    let mut sources = ConstantSourceReader {
        samples: HashMap::from([
            ("song".to_owned(), vec![[1.0f32, 1.0f32]; 96_000]),
            ("vid_muted".to_owned(), vec![[0.5f32, 0.5f32]; 48_000]),
            ("vid_out".to_owned(), vec![[1.0f32, 1.0f32]; 48_000]),
            ("vid_both".to_owned(), vec![[1.0f32, 1.0f32]; 48_000]),
        ]),
    };

    // Sample at 1.5s (frame 72_000) to also test 1s Loop wrap on vid_out and vid_both!
    let mut out_bus = vec![0.0f32; 256 * 2];
    DualBusMixer::mix_range_f32(AudioBusKind::Output, &clips, &mut sources, 72_000, &mut out_bus)
        .unwrap();
    // Output bus = song(0.4) + vid_out(0.3) + vid_both(0.2) = 0.9 (vid_muted excluded!)
    assert!((out_bus[0] - 0.9).abs() < 1e-5, "got {}", out_bus[0]);

    let mut analysis_bus = vec![0.0f32; 256 * 2];
    DualBusMixer::mix_range_f32(
        AudioBusKind::Analysis,
        &clips,
        &mut sources,
        72_000,
        &mut analysis_bus,
    )
    .unwrap();
    // Analysis bus = song(0.4) + vid_both(0.2) = 0.6 (vid_muted AND vid_out excluded!)
    assert!(
        (analysis_bus[0] - 0.6).abs() < 1e-5,
        "got {}",
        analysis_bus[0]
    );
}

#[test]
fn probe_audio_file_reads_wav_header_and_rejects_corrupt_bytes() {
    let dir = make_temp_dir("probe");
    let wav = dir.join("valid.wav");
    write_synthetic_wav_pcm16(&wav, 3).unwrap();

    let info = probe_audio_file(&wav).unwrap();
    assert_eq!(info.sample_rate, CANONICAL_SAMPLE_RATE);
    assert_eq!(info.channels, 2);
    assert_eq!(info.duration_us, Some(3_000_000));

    let bad = dir.join("corrupt.wav");
    fs::write(&bad, b"not a wav file").unwrap();
    assert!(probe_audio_file(&bad).is_err());

    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn cpal_master_clock_streams_from_longform_engine_with_deterministic_bands() {
    let dir = make_temp_dir("cpal");
    let wav = dir.join("clock.wav");
    let cache = dir.join("cache");
    write_synthetic_wav_pcm16(&wav, 4).unwrap();

    let engine = LongFormAudioEngine::open(&wav, &cache, AudioCacheConfig::default()).unwrap();
    let shared = Arc::new(Mutex::new(engine));

    match CpalMasterClock::start_with_engine(Arc::clone(&shared), 0.0, true) {
        Ok(clock) => {
            std::thread::sleep(Duration::from_millis(250));
            let snap = clock.sample_bands().expect("engine attached");
            assert!(snap.frames_played > 0, "CPAL clock should advance");
            assert_eq!(snap.underruns, 0, "expected 0 underruns");

            // Bit-exact deterministic band parity between live CPAL sample and offline eval
            let offline = clock.evaluate_bands_at(snap.eval_time_us).unwrap();
            assert_eq!(snap.bass.to_bits(), offline.bass.to_bits());
            assert_eq!(snap.mid.to_bits(), offline.mid.to_bits());
            assert_eq!(snap.treble.to_bits(), offline.treble.to_bits());
            assert_eq!(snap.beat_active, offline.beat_active);
            drop(clock);
        }
        Err(AudioError::AudioDevice(_)) => {
            // Gracefully tolerate headless environments with no WASAPI output device.
        }
        Err(other) => panic!("unexpected CPAL error: {other}"),
    }

    let _ = fs::remove_dir_all(&dir);
}
