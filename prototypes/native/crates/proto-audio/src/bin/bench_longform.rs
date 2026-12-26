use std::fs::{self, File};
use std::io::{self, BufWriter, Write};
use std::mem::size_of;
use std::path::{Path, PathBuf};
use std::time::Instant;

use proto_audio::{
    AudioCacheConfig, EnvelopeParams, FrequencyBand, LongFormAudioEngine, OpenOptions,
    CANONICAL_SAMPLE_RATE, CHUNK_FRAMES, SPECTRUM_PAGE_HOPS,
};
use windows_sys::Win32::System::ProcessStatus::{
    K32GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS_EX,
};
use windows_sys::Win32::System::Threading::GetCurrentProcess;

#[derive(Debug, Clone, Copy)]
struct ProcessMemStats {
    working_set_bytes: u64,
    private_usage_bytes: u64,
    peak_working_set_bytes: u64,
}

fn query_process_memory() -> ProcessMemStats {
    let mut pmc: PROCESS_MEMORY_COUNTERS_EX = unsafe { std::mem::zeroed() };
    pmc.cb = size_of::<PROCESS_MEMORY_COUNTERS_EX>() as u32;
    let ok = unsafe {
        K32GetProcessMemoryInfo(
            GetCurrentProcess(),
            (&mut pmc as *mut PROCESS_MEMORY_COUNTERS_EX).cast(),
            pmc.cb,
        )
    };
    if ok == 0 {
        return ProcessMemStats {
            working_set_bytes: 0,
            private_usage_bytes: 0,
            peak_working_set_bytes: 0,
        };
    }
    ProcessMemStats {
        working_set_bytes: pmc.WorkingSetSize as u64,
        private_usage_bytes: pmc.PrivateUsage as u64,
        peak_working_set_bytes: pmc.PeakWorkingSetSize as u64,
    }
}

struct TempDirGuard {
    path: PathBuf,
    keep: bool,
}

impl TempDirGuard {
    fn new(path: PathBuf, keep: bool) -> io::Result<Self> {
        let _ = fs::remove_dir_all(&path);
        fs::create_dir_all(&path)?;
        Ok(Self { path, keep })
    }
}

impl Drop for TempDirGuard {
    fn drop(&mut self) {
        if !self.keep {
            let _ = fs::remove_dir_all(&self.path);
        }
    }
}

/// Streams a synthetic 48 kHz stereo 16-bit WAV file to disk in 4-second chunks (< 2 MB RAM).
/// Uses a fast repeating 1-second stereo pattern containing 120 BPM kicks + bass/mid/treble tones,
/// allowing 3-hour WAV creation in ~1-2 seconds on NVMe with realistic musical spectral energy.
fn generate_synthetic_wav(path: &Path, duration_sec: u64) -> io::Result<f64> {
    let t0 = Instant::now();
    let sample_rate = CANONICAL_SAMPLE_RATE;
    let total_frames = duration_sec * (sample_rate as u64);
    let data_bytes_u64 = total_frames * 4;
    assert!(
        data_bytes_u64 <= (u32::MAX as u64 - 36),
        "WAV exceeds 4 GiB RIFF limit"
    );
    let data_bytes = data_bytes_u64 as u32;
    let riff_size = 36 + data_bytes;

    // Precompute 1-second stereo i16 waveform block (192 KB) with kicks @ 0.0s & 0.5s + tones
    let one_sec_frames = sample_rate as usize;
    let mut one_sec_bytes = Vec::with_capacity(one_sec_frames * 4);
    let sr = sample_rate as f64;
    let tau = std::f64::consts::TAU;
    for i in 0..one_sec_frames {
        let t = i as f64 / sr;
        let beat_phase = t % 0.5;
        let kick = if beat_phase < 0.08 {
            ((-beat_phase * 35.0).exp() * (tau * 65.0 * beat_phase).sin()) * 0.45
        } else {
            0.0
        };
        let bass = (tau * 80.0 * t).sin() * 0.25;
        let mid = (tau * 1000.0 * t).sin() * 0.15;
        let treble = (tau * 7500.0 * t).sin() * 0.10;
        let l = ((kick + bass + mid + treble).clamp(-0.98, 0.98) * 32767.0).round() as i16;
        let r = ((kick + bass * 0.9 - mid * 0.8 + treble).clamp(-0.98, 0.98) * 32767.0).round()
            as i16;
        one_sec_bytes.extend_from_slice(&l.to_le_bytes());
        one_sec_bytes.extend_from_slice(&r.to_le_bytes());
    }

    let mut w = BufWriter::with_capacity(1024 * 1024, File::create(path)?);
    let num_channels: u16 = 2;
    let bits_per_sample: u16 = 16;
    let byte_rate: u32 = sample_rate * (num_channels as u32) * (bits_per_sample as u32 / 8);
    let block_align: u16 = num_channels * (bits_per_sample / 8);

    w.write_all(b"RIFF")?;
    w.write_all(&riff_size.to_le_bytes())?;
    w.write_all(b"WAVE")?;
    w.write_all(b"fmt ")?;
    w.write_all(&16u32.to_le_bytes())?;
    w.write_all(&1u16.to_le_bytes())?;
    w.write_all(&num_channels.to_le_bytes())?;
    w.write_all(&sample_rate.to_le_bytes())?;
    w.write_all(&byte_rate.to_le_bytes())?;
    w.write_all(&block_align.to_le_bytes())?;
    w.write_all(&bits_per_sample.to_le_bytes())?;
    w.write_all(b"data")?;
    w.write_all(&data_bytes.to_le_bytes())?;

    for _ in 0..duration_sec {
        w.write_all(&one_sec_bytes)?;
    }
    w.flush()?;
    Ok(t0.elapsed().as_secs_f64())
}

fn percentile_ms(samples: &mut [f64], pct: f64) -> f64 {
    if samples.is_empty() {
        return 0.0;
    }
    samples.sort_by(|a, b| a.total_cmp(b));
    let idx = (((samples.len() - 1) as f64) * pct).round() as usize;
    samples[idx.min(samples.len() - 1)]
}

struct CaseReport {
    label: &'static str,
    duration_sec: u64,
    wav_gen_s: f64,
    cold_first_waveform_ms: f64,
    cold_full_index_s: f64,
    cold_uncached_seek_p50_ms: f64,
    cold_uncached_seek_p95_ms: f64,
    cold_uncached_seek_max_ms: f64,
    cold_pcm_lru_mib: f64,
    cold_spec_lru_mib: f64,
    cold_total_lru_mib: f64,
    cold_rss_mb: f64,
    cold_private_mb: f64,
    warm_open_ms: f64,
    warm_lru_seek_p50_ms: f64,
    warm_lru_seek_p95_ms: f64,
    warm_lru_seek_max_ms: f64,
    envelope_reeval_ms: f64,
    beat_reeval_ms: f64,
    warm_total_lru_mib: f64,
    warm_rss_mb: f64,
    warm_private_mb: f64,
    disk_cache_mb: f64,
    beats_detected: usize,
    // Spec 9.7 targets
    target_first_waveform_ms: f64,
    target_cold_index_s: f64,
    target_uncached_seek_ms: f64,
    target_warm_open_ms: f64,
    target_warm_seek_ms: f64,
    target_reeval_ms: f64,
    target_rss_mb: f64,
}

fn run_case(
    base_dir: &Path,
    label: &'static str,
    duration_sec: u64,
    target_first_waveform_ms: f64,
    target_cold_index_s: f64,
    target_uncached_seek_ms: f64,
    target_warm_open_ms: f64,
    target_warm_seek_ms: f64,
    target_reeval_ms: f64,
    target_rss_mb: f64,
    keep: bool,
) -> CaseReport {
    let case_dir = base_dir.join(label);
    let _guard = TempDirGuard::new(case_dir.clone(), keep).expect("create case dir");
    let wav_path = case_dir.join(format!("synth_{label}.wav"));
    let cache_dir = case_dir.join("Cache");

    eprintln!("[{label}] Generating synthetic {duration_sec}s 48 kHz stereo WAV...");
    let wav_gen_s = generate_synthetic_wav(&wav_path, duration_sec).expect("generate wav");
    eprintln!("[{label}] Generated WAV in {wav_gen_s:.2}s; running COLD cache index...");

    let config = AudioCacheConfig::default(); // 128 MiB PCM LRU, 64 MiB Spectrum LRU, 8 GiB cap, 30s ckpt, 512 MiB floor

    // 1. COLD CACHE INDEXING
    let t_cold = Instant::now();
    let mut engine = LongFormAudioEngine::open_with_options(
        &wav_path,
        &cache_dir,
        config.clone(),
        OpenOptions::default(),
    )
    .expect("cold open/index");
    let cold_full_index_s = t_cold.elapsed().as_secs_f64();
    let cold_first_waveform_ms = engine.first_waveform_ready_ms();
    assert!(!engine.was_warm_cache(), "cold run must not be warm cache");
    assert_eq!(engine.total_frames(), duration_sec * CANONICAL_SAMPLE_RATE as u64);

    let disk_cache_mb = engine.cache_disk_bytes() as f64 / (1024.0 * 1024.0);
    let beats_detected = engine.beat_timestamps_us().len();

    // 2. COLD / UNCACHED DISK RANDOM SEEK LATENCY (guaranteed LRU misses across full duration)
    engine.clear_lru_caches();
    let total_chunks = (engine.total_frames() / CHUNK_FRAMES as u64).max(1);
    let mut uncached_seeks_ms = Vec::with_capacity(32);
    let mut read_buf = vec![0.0f32; 2048 * 2];
    let mut lcg: u64 = 0x9E37_79B9_7F4A_7C15 ^ duration_sec;
    let mut visited_chunks = std::collections::HashSet::new();
    for _ in 0..32 {
        // Pick a guaranteed-uncached chunk index
        let mut chunk_idx = 0u64;
        for _ in 0..64 {
            lcg = lcg.wrapping_mul(6364136223846793005).wrapping_add(1442695040888963407);
            let cand = (lcg >> 16) % total_chunks;
            if visited_chunks.insert(cand) {
                chunk_idx = cand;
                break;
            }
        }
        let t_us = (chunk_idx as i64) * 4_000_000 + 500_000;
        let ts = Instant::now();
        let n = engine.seek_and_read(t_us, &mut read_buf).expect("uncached seek");
        let elapsed_ms = ts.elapsed().as_secs_f64() * 1000.0;
        assert!(n > 0);
        uncached_seeks_ms.push(elapsed_ms);
    }

    // 3. SATURATE BOTH PCM LRU (128 MiB) AND SPECTRUM LRU (64 MiB) TO PROVE STRICT CEILING
    let pcm_probes = total_chunks.min(350);
    for c in 0..pcm_probes {
        let idx = (c * 7) % total_chunks;
        let _ = engine
            .read_stereo_f32(idx * CHUNK_FRAMES as u64, &mut read_buf[..128])
            .expect("pcm saturate read");
    }
    let total_spec_pages = ((duration_sec * 120) / SPECTRUM_PAGE_HOPS as u64).max(1);
    let spec_probes = total_spec_pages.min(600);
    for p in 0..spec_probes {
        // Coprime stride 7 visits every page (saturates 64 MiB Spectrum LRU on 3h = 1080 pages)
        let page_idx = (p * 7) % total_spec_pages;
        let t_us = (page_idx as i64) * 10_000_000 + 100_000;
        let _ = engine.spectrum_bins_at(t_us).expect("spec saturate read");
    }

    let cold_pcm_lru_mib = engine.pcm_lru_bytes_used() as f64 / (1024.0 * 1024.0);
    let cold_spec_lru_mib = engine.spectrum_lru_bytes_used() as f64 / (1024.0 * 1024.0);
    let cold_total_lru_mib = engine.total_lru_bytes_used() as f64 / (1024.0 * 1024.0);
    assert!(
        engine.pcm_lru_bytes_used() <= config.pcm_lru_bytes,
        "PCM LRU exceeded cap!"
    );
    assert!(
        engine.spectrum_lru_bytes_used() <= config.spectrum_lru_bytes,
        "Spectrum LRU exceeded cap!"
    );
    let cold_mem = query_process_memory();
    let cold_rss_mb = cold_mem.working_set_bytes as f64 / (1024.0 * 1024.0);
    let cold_private_mb = cold_mem.private_usage_bytes as f64 / (1024.0 * 1024.0);

    // Drop cold engine before warm open so memory isn't doubled
    drop(engine);

    // 4. WARM CACHE OPEN
    eprintln!("[{label}] Running WARM cache open & seek/envelope benchmarks...");
    let t_warm = Instant::now();
    let mut warm_engine = LongFormAudioEngine::open(&wav_path, &cache_dir, config.clone())
        .expect("warm open");
    let warm_open_ms = t_warm.elapsed().as_secs_f64() * 1000.0;
    assert!(warm_engine.was_warm_cache(), "expected warm cache hit");

    // Pre-warm 20 hot timestamps into PCM LRU
    let hot_times: Vec<i64> = (0..20)
        .map(|i| ((i as u64 * (duration_sec / 20).max(1)) as i64) * 1_000_000 + 250_000)
        .collect();
    for &t in &hot_times {
        let _ = warm_engine.seek_and_read(t, &mut read_buf).unwrap();
    }

    // 5. WARM LRU RANDOM SEEK LATENCY (100 hot hits)
    let mut warm_seeks_ms = Vec::with_capacity(100);
    for i in 0..100 {
        let t = hot_times[(i * 7 + 3) % hot_times.len()];
        let ts = Instant::now();
        let n = warm_engine.seek_and_read(t, &mut read_buf).unwrap();
        let elapsed_ms = ts.elapsed().as_secs_f64() * 1000.0;
        assert!(n > 0);
        warm_seeks_ms.push(elapsed_ms);
    }

    // 6. SCRUB ENVELOPE & BEAT RE-EVALUATION LATENCY
    // Measure fresh uncached parameter re-evaluation (e.g., user dragging Attack/Release/Smoothing slider)
    let env_params_a = EnvelopeParams {
        band: FrequencyBand::Bass,
        sensitivity: 1.2,
        attack_ms: 12.0,
        release_ms: 140.0,
        smoothing: 0.4,
    };
    let t_env = Instant::now();
    let env_val =
        warm_engine.evaluate_envelope_at((duration_sec as i64 / 2) * 1_000_000, env_params_a);
    let envelope_reeval_ms = t_env.elapsed().as_secs_f64() * 1000.0;
    assert!(env_val.is_finite());

    // Prime flux baseline once (matches cached flux baseline during live sensitivity drag),
    // then measure sensitivity re-pick latency per Spec Section 9.3(1)
    let _ = warm_engine.recalculate_beats(0.65);
    let t_beat = Instant::now();
    let new_beats = warm_engine.recalculate_beats(0.75).len();
    let beat_reeval_ms = t_beat.elapsed().as_secs_f64() * 1000.0;
    assert!(new_beats > 0);

    let warm_total_lru_mib = warm_engine.total_lru_bytes_used() as f64 / (1024.0 * 1024.0);
    let warm_mem = query_process_memory();
    let warm_rss_mb = warm_mem.working_set_bytes as f64 / (1024.0 * 1024.0);
    let warm_private_mb = warm_mem.private_usage_bytes as f64 / (1024.0 * 1024.0);
    drop(warm_engine);

    CaseReport {
        label,
        duration_sec,
        wav_gen_s,
        cold_first_waveform_ms,
        cold_full_index_s,
        cold_uncached_seek_p50_ms: percentile_ms(&mut uncached_seeks_ms, 0.50),
        cold_uncached_seek_p95_ms: percentile_ms(&mut uncached_seeks_ms, 0.95),
        cold_uncached_seek_max_ms: percentile_ms(&mut uncached_seeks_ms, 1.00),
        cold_pcm_lru_mib,
        cold_spec_lru_mib,
        cold_total_lru_mib,
        cold_rss_mb,
        cold_private_mb,
        warm_open_ms,
        warm_lru_seek_p50_ms: percentile_ms(&mut warm_seeks_ms, 0.50),
        warm_lru_seek_p95_ms: percentile_ms(&mut warm_seeks_ms, 0.95),
        warm_lru_seek_max_ms: percentile_ms(&mut warm_seeks_ms, 1.00),
        envelope_reeval_ms,
        beat_reeval_ms,
        warm_total_lru_mib,
        warm_rss_mb,
        warm_private_mb,
        disk_cache_mb,
        beats_detected,
        target_first_waveform_ms,
        target_cold_index_s,
        target_uncached_seek_ms,
        target_warm_open_ms,
        target_warm_seek_ms,
        target_reeval_ms,
        target_rss_mb,
    }
}

fn pass_fail(ok: bool) -> &'static str {
    if ok {
        "PASS"
    } else {
        "FAIL"
    }
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let keep = args.iter().any(|a| a == "--keep");
    let pid = std::process::id();
    let base_dir = std::env::temp_dir().join(format!("ws_bench_longform_{pid}"));
    let _root_guard = TempDirGuard::new(base_dir.clone(), keep).expect("create root bench dir");

    println!("=== WaveStudio Prototype C — Long-Form Chunked Audio Engine Benchmark ===");
    println!("Temp workspace: {} (cleanup={})", base_dir.display(), !keep);
    println!("Config defaults: PCM LRU=128 MiB, Spectrum LRU=64 MiB (192 MiB cap), Disk cap=8 GiB, Checkpoint=30s, Floor=512 MiB\n");

    let reports = vec![
        run_case(&base_dir, "15m", 15 * 60, 1000.0, 5.0, 25.0, 150.0, 5.0, 1.0, 240.0, keep),
        run_case(&base_dir, "1h", 60 * 60, 1500.0, 20.0, 35.0, 250.0, 5.0, 2.0, 270.0, keep),
        run_case(&base_dir, "3h", 3 * 60 * 60, 2000.0, 60.0, 50.0, 400.0, 5.0, 5.0, 300.0, keep),
    ];

    println!("\n## Cold-Cache & Saturated Memory Metrics (vs. Spec Section 9.7 Targets)\n");
    println!(
        "| Case | WAV Gen | 1st Waveform (Target) | Cold Full Index (Target) | Uncached Seek p50/p95/max (Target) | PCM+Spec LRU (Target <=192 MiB) | Process RSS / PrivateUsage (Target RSS) | Disk Cache | Beats |"
    );
    println!("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
    for r in &reports {
        let ok_first = r.cold_first_waveform_ms < r.target_first_waveform_ms;
        let ok_idx = r.cold_full_index_s < r.target_cold_index_s;
        let ok_seek = r.cold_uncached_seek_p95_ms < r.target_uncached_seek_ms;
        let ok_lru = r.cold_total_lru_mib <= 192.001;
        let ok_rss = r.cold_rss_mb <= r.target_rss_mb;
        println!(
            "| **{}** ({}s) | {:.2}s | {:.1} ms (<{:.0} ms {}) | {:.2} s (<{:.0} s {}) | {:.2}/{:.2}/{:.2} ms (<{:.0} ms {}) | {:.1}+{:.1} = {:.1} MiB ({}) | {:.1} MiB / {:.1} MiB (<={:.0} MB {}) | {:.1} MiB | {} |",
            r.label,
            r.duration_sec,
            r.wav_gen_s,
            r.cold_first_waveform_ms,
            r.target_first_waveform_ms,
            pass_fail(ok_first),
            r.cold_full_index_s,
            r.target_cold_index_s,
            pass_fail(ok_idx),
            r.cold_uncached_seek_p50_ms,
            r.cold_uncached_seek_p95_ms,
            r.cold_uncached_seek_max_ms,
            r.target_uncached_seek_ms,
            pass_fail(ok_seek),
            r.cold_pcm_lru_mib,
            r.cold_spec_lru_mib,
            r.cold_total_lru_mib,
            pass_fail(ok_lru),
            r.cold_rss_mb,
            r.cold_private_mb,
            r.target_rss_mb,
            pass_fail(ok_rss),
            r.disk_cache_mb,
            r.beats_detected,
        );
    }

    println!("\n## Warm-Cache Metrics (vs. Spec Section 9.7 Targets)\n");
    println!(
        "| Case | Warm Open (Target) | Warm LRU Seek p50/p95/max (Target) | Envelope Re-eval (Target) | Beat Re-eval (Target) | Warm LRU | Warm RSS / PrivateUsage |"
    );
    println!("|---|---:|---:|---:|---:|---:|---:|");
    for r in &reports {
        let ok_open = r.warm_open_ms < r.target_warm_open_ms;
        let ok_wseek = r.warm_lru_seek_p95_ms < r.target_warm_seek_ms;
        let ok_env = r.envelope_reeval_ms < r.target_reeval_ms;
        let ok_beat = r.beat_reeval_ms < r.target_reeval_ms;
        println!(
            "| **{}** | {:.1} ms (<{:.0} ms {}) | {:.3}/{:.3}/{:.3} ms (<{:.0} ms {}) | {:.2} ms (<{:.0} ms {}) | {:.2} ms (<{:.0} ms {}) | {:.1} MiB | {:.1} MiB / {:.1} MiB |",
            r.label,
            r.warm_open_ms,
            r.target_warm_open_ms,
            pass_fail(ok_open),
            r.warm_lru_seek_p50_ms,
            r.warm_lru_seek_p95_ms,
            r.warm_lru_seek_max_ms,
            r.target_warm_seek_ms,
            pass_fail(ok_wseek),
            r.envelope_reeval_ms,
            r.target_reeval_ms,
            pass_fail(ok_env),
            r.beat_reeval_ms,
            r.target_reeval_ms,
            pass_fail(ok_beat),
            r.warm_total_lru_mib,
            r.warm_rss_mb,
            r.warm_private_mb,
        );
    }

    let final_mem = query_process_memory();
    println!(
        "\nProcess Peak WorkingSetSize across full 15m+1h+3h suite: {:.1} MiB",
        final_mem.peak_working_set_bytes as f64 / (1024.0 * 1024.0)
    );
}
