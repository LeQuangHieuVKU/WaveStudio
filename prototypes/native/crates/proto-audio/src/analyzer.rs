use std::sync::Arc;

use rustfft::num_complex::Complex;
use rustfft::{Fft, FftPlanner};

use crate::{CANONICAL_SAMPLE_RATE, FFT_HOP, FFT_SIZE, PEAK_BUCKET_FRAMES, SPECTRUM_BINS};

const HALF_SPECTRUM: usize = FFT_SIZE / 2 + 1; // 1025 bins
const HANN_NORM_SCALE: f32 = 1.0 / 512.0; // Normalizes a full-scale sine wave to 1.0
const BASS_BIN_LO: usize = 1; // 23.4 Hz
const BASS_BIN_HI: usize = 11; // 257.8 Hz
const MID_BIN_LO: usize = 11; // 257.8 Hz
const MID_BIN_HI: usize = 171; // 4007.8 Hz
const TREBLE_BIN_LO: usize = 171; // 4007.8 Hz
const TREBLE_BIN_HI: usize = 683; // 16007.8 Hz
const FLUX_BIN_LO: usize = 1; // 23.4 Hz
const FLUX_BIN_HI: usize = 9; // 210.9 Hz (20-200 Hz band)
const FLUX_BINS: usize = FLUX_BIN_HI - FLUX_BIN_LO + 1; // 9 bins
const BEAT_REFRACTORY_US: i64 = 180_000; // 180 ms
const BEAT_FLASH_DEFAULT_US: i64 = 140_000; // 140 ms default active beat pulse window

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct AudioBands {
    pub bass: f32,
    pub mid: f32,
    pub treble: f32,
    pub beat_active: bool,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct CoarseFrame {
    pub bass: f32,
    pub mid: f32,
    pub treble: f32,
    pub onset_flux: f32,
}

impl CoarseFrame {
    pub const SERIALIZED_SIZE: usize = 16;

    #[inline]
    pub fn write_le(&self, out: &mut Vec<u8>) {
        out.extend_from_slice(&self.bass.to_le_bytes());
        out.extend_from_slice(&self.mid.to_le_bytes());
        out.extend_from_slice(&self.treble.to_le_bytes());
        out.extend_from_slice(&self.onset_flux.to_le_bytes());
    }

    #[inline]
    pub fn read_le(bytes: &[u8]) -> Self {
        Self {
            bass: f32::from_le_bytes(bytes[0..4].try_into().unwrap()),
            mid: f32::from_le_bytes(bytes[4..8].try_into().unwrap()),
            treble: f32::from_le_bytes(bytes[8..12].try_into().unwrap()),
            onset_flux: f32::from_le_bytes(bytes[12..16].try_into().unwrap()),
        }
    }
}

#[derive(Debug, Clone)]
pub struct FftFrame {
    pub coarse: CoarseFrame,
    pub spectrum_bins: [f32; SPECTRUM_BINS],
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum FrequencyBand {
    Bass,
    Mid,
    Treble,
    FullSpectrum,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct EnvelopeParams {
    pub band: FrequencyBand,
    pub sensitivity: f32,
    pub attack_ms: f32,
    pub release_ms: f32,
    pub smoothing: f32,
}

impl Default for EnvelopeParams {
    fn default() -> Self {
        Self {
            band: FrequencyBand::Bass,
            sensitivity: 1.0,
            attack_ms: 15.0,
            release_ms: 120.0,
            smoothing: 0.35,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct EnvelopeCacheKey {
    pub band: FrequencyBand,
    pub sensitivity_bits: u32,
    pub attack_bits: u32,
    pub release_bits: u32,
    pub smoothing_bits: u32,
}

impl EnvelopeParams {
    pub fn cache_key(&self) -> EnvelopeCacheKey {
        EnvelopeCacheKey {
            band: self.band,
            sensitivity_bits: self.sensitivity.to_bits(),
            attack_bits: self.attack_ms.to_bits(),
            release_bits: self.release_ms.to_bits(),
            smoothing_bits: self.smoothing.to_bits(),
        }
    }
}

fn build_hann_window() -> [f32; FFT_SIZE] {
    let mut w = [0.0f32; FFT_SIZE];
    let scale = std::f64::consts::TAU / (FFT_SIZE as f64);
    for (i, slot) in w.iter_mut().enumerate() {
        *slot = (0.5 * (1.0 - (scale * i as f64).cos())) as f32;
    }
    w
}

fn build_log_bin_ranges() -> [(usize, usize); SPECTRUM_BINS] {
    let f_min = 20.0f64;
    let f_max = 16_000.0f64;
    let bin_hz = (CANONICAL_SAMPLE_RATE as f64) / (FFT_SIZE as f64);
    let ratio = f_max / f_min;
    let mut ranges = [(1usize, 1usize); SPECTRUM_BINS];
    for (b, slot) in ranges.iter_mut().enumerate() {
        let lo_hz = f_min * ratio.powf(b as f64 / SPECTRUM_BINS as f64);
        let hi_hz = f_min * ratio.powf((b + 1) as f64 / SPECTRUM_BINS as f64);
        let k0 = ((lo_hz / bin_hz).floor() as usize).clamp(1, HALF_SPECTRUM - 1);
        let k1 = ((hi_hz / bin_hz).ceil() as usize).clamp(k0, HALF_SPECTRUM - 1);
        *slot = (k0, k1);
    }
    ranges
}

/// Incremental overlap-preserving 120 Hz Hann FFT analyzer.
///
/// Each hop `h` evaluates the causal 2048-sample mono window ending at `(h + 1) * 400`,
/// carrying `overlap_tail: [f32; 2048]` seamlessly across every 192,000-frame chunk boundary
/// (480 hops per 4-second chunk with zero remainder drift).
pub struct ChunkedFftAnalyzer {
    fft: Arc<dyn Fft<f32>>,
    hann: [f32; FFT_SIZE],
    log_bin_ranges: [(usize, usize); SPECTRUM_BINS],
    overlap_tail: [f32; FFT_SIZE],
    prev_flux_mag: [f32; FLUX_BINS],
    work_buf: Vec<Complex<f32>>,
    scratch: Vec<Complex<f32>>,
    mag_a: Vec<f32>,
    mag_b: Vec<f32>,
    windowed_chunk: Vec<f32>,
}

impl Default for ChunkedFftAnalyzer {
    fn default() -> Self {
        Self::new()
    }
}

impl ChunkedFftAnalyzer {
    pub fn new() -> Self {
        let mut planner = FftPlanner::<f32>::new();
        let fft = planner.plan_fft_forward(FFT_SIZE);
        let scratch_len = fft.get_inplace_scratch_len();
        Self {
            fft,
            hann: build_hann_window(),
            log_bin_ranges: build_log_bin_ranges(),
            overlap_tail: [0.0f32; FFT_SIZE],
            prev_flux_mag: [0.0f32; FLUX_BINS],
            work_buf: vec![Complex::new(0.0, 0.0); FFT_SIZE],
            scratch: vec![Complex::new(0.0, 0.0); scratch_len],
            mag_a: vec![0.0f32; HALF_SPECTRUM],
            mag_b: vec![0.0f32; HALF_SPECTRUM],
            windowed_chunk: Vec::new(),
        }
    }

    /// Reconstructs analyzer state bit-equivalently from a saved 2048-sample mono overlap tail.
    /// Because `tail` IS the exact 2048-sample window of the last committed hop, running one FFT
    /// over `tail` restores `prev_flux_mag` without needing extra checkpoint fields.
    pub fn from_overlap_tail(tail: [f32; FFT_SIZE]) -> Self {
        let mut me = Self::new();
        me.overlap_tail = tail;
        // Reconstruct prev_flux_mag from the last committed hop window (`tail`)
        for i in 0..FFT_SIZE {
            me.work_buf[i] = Complex::new(tail[i] * me.hann[i], 0.0);
        }
        me.fft
            .process_with_scratch(&mut me.work_buf, &mut me.scratch);
        for (idx, k) in (FLUX_BIN_LO..=FLUX_BIN_HI).enumerate() {
            let c = me.work_buf[k];
            me.prev_flux_mag[idx] = (c.re * c.re + c.im * c.im).sqrt() * HANN_NORM_SCALE;
        }
        me
    }

    pub fn overlap_tail(&self) -> [f32; FFT_SIZE] {
        self.overlap_tail
    }

    /// Process a chunk of canonical mono `f32` samples (`0.5 * (L + R)`), producing exact
    /// `f32` 120 Hz FFT frames (480 frames per full 192,000-sample chunk).
    pub fn process_mono_chunk(&mut self, mono: &[f32]) -> Vec<FftFrame> {
        if mono.is_empty() {
            return Vec::new();
        }
        let num_hops = (mono.len() + FFT_HOP - 1) / FFT_HOP;
        let mut frames = Vec::with_capacity(num_hops);
        self.process_mono_chunk_streaming(mono, |coarse, bins| {
            frames.push(FftFrame {
                coarse,
                spectrum_bins: *bins,
            });
        });
        frames
    }

    /// Zero-allocation streaming chunk FFT processor used by the indexing pipeline.
    /// Packs two consecutive real 2048-point FFTs into one complex 2048-point FFT (2x throughput,
    /// mathematically exact for real signals).
    pub fn process_mono_chunk_streaming<F>(&mut self, mono: &[f32], mut emit: F)
    where
        F: FnMut(CoarseFrame, &[f32; SPECTRUM_BINS]),
    {
        if mono.is_empty() {
            return;
        }

        let num_hops = (mono.len() + FFT_HOP - 1) / FFT_HOP;
        let padded_mono_len = num_hops * FFT_HOP;

        // Build contiguous [overlap_tail (2048) | mono | optional tail zero-pad]
        self.windowed_chunk.clear();
        self.windowed_chunk
            .reserve(FFT_SIZE + padded_mono_len);
        self.windowed_chunk.extend_from_slice(&self.overlap_tail);
        self.windowed_chunk.extend_from_slice(mono);
        if padded_mono_len > mono.len() {
            self.windowed_chunk
                .resize(FFT_SIZE + padded_mono_len, 0.0);
        }

        // Hop h covers window starting at `h * FFT_HOP + FFT_HOP` in `windowed_chunk`
        // (i.e. ending at `FFT_SIZE + (h + 1) * FFT_HOP`).
        let mut h = 0usize;
        let mut bins_a = [0.0f32; SPECTRUM_BINS];
        let mut bins_b = [0.0f32; SPECTRUM_BINS];

        while h + 1 < num_hops {
            let start_a = (h + 1) * FFT_HOP;
            let start_b = (h + 2) * FFT_HOP;
            let win_a = &self.windowed_chunk[start_a..start_a + FFT_SIZE];
            let win_b = &self.windowed_chunk[start_b..start_b + FFT_SIZE];

            for i in 0..FFT_SIZE {
                let w = self.hann[i];
                self.work_buf[i] = Complex::new(win_a[i] * w, win_b[i] * w);
            }
            self.fft
                .process_with_scratch(&mut self.work_buf, &mut self.scratch);

            // Unpack X_a[k] and X_b[k] from Z = FFT(x_a + i * x_b)
            self.mag_a[0] = self.work_buf[0].re.abs() * HANN_NORM_SCALE;
            self.mag_b[0] = self.work_buf[0].im.abs() * HANN_NORM_SCALE;
            let half = FFT_SIZE / 2;
            self.mag_a[half] = self.work_buf[half].re.abs() * HANN_NORM_SCALE;
            self.mag_b[half] = self.work_buf[half].im.abs() * HANN_NORM_SCALE;

            for k in 1..half {
                let zk = self.work_buf[k];
                let zn = self.work_buf[FFT_SIZE - k];
                let xa_re = 0.5 * (zk.re + zn.re);
                let xa_im = 0.5 * (zk.im - zn.im);
                let xb_re = 0.5 * (zk.im + zn.im);
                let xb_im = 0.5 * (zn.re - zk.re);
                self.mag_a[k] = (xa_re * xa_re + xa_im * xa_im).sqrt() * HANN_NORM_SCALE;
                self.mag_b[k] = (xb_re * xb_re + xb_im * xb_im).sqrt() * HANN_NORM_SCALE;
            }

            let coarse_a = Self::extract_frame(
                &self.mag_a,
                &self.log_bin_ranges,
                &mut self.prev_flux_mag,
                &mut bins_a,
            );
            emit(coarse_a, &bins_a);

            let coarse_b = Self::extract_frame(
                &self.mag_b,
                &self.log_bin_ranges,
                &mut self.prev_flux_mag,
                &mut bins_b,
            );
            emit(coarse_b, &bins_b);

            h += 2;
        }

        // Trailing odd hop (only possible on the final partial chunk at EOF)
        if h < num_hops {
            let start_a = (h + 1) * FFT_HOP;
            let win_a = &self.windowed_chunk[start_a..start_a + FFT_SIZE];
            for i in 0..FFT_SIZE {
                self.work_buf[i] = Complex::new(win_a[i] * self.hann[i], 0.0);
            }
            self.fft
                .process_with_scratch(&mut self.work_buf, &mut self.scratch);
            for k in 0..HALF_SPECTRUM {
                let c = self.work_buf[k];
                self.mag_a[k] = (c.re * c.re + c.im * c.im).sqrt() * HANN_NORM_SCALE;
            }
            let coarse_a = Self::extract_frame(
                &self.mag_a,
                &self.log_bin_ranges,
                &mut self.prev_flux_mag,
                &mut bins_a,
            );
            emit(coarse_a, &bins_a);
        }

        // Update overlap_tail to exact last 2048 mono samples
        let total_valid = FFT_SIZE + mono.len();
        self.overlap_tail
            .copy_from_slice(&self.windowed_chunk[total_valid - FFT_SIZE..total_valid]);
    }

    #[inline]
    fn extract_frame(
        mag: &[f32],
        log_bin_ranges: &[(usize, usize); SPECTRUM_BINS],
        prev_flux_mag: &mut [f32; FLUX_BINS],
        out_bins: &mut [f32; SPECTRUM_BINS],
    ) -> CoarseFrame {
        let mut bass_sq = 0.0f32;
        for &m in &mag[BASS_BIN_LO..=BASS_BIN_HI] {
            bass_sq += m * m;
        }
        let bass = bass_sq.sqrt().clamp(0.0, 1.0);

        let mut mid_sq = 0.0f32;
        for &m in &mag[MID_BIN_LO..=MID_BIN_HI] {
            mid_sq += m * m;
        }
        let mid = mid_sq.sqrt().clamp(0.0, 1.0);

        let mut treble_sq = 0.0f32;
        for &m in &mag[TREBLE_BIN_LO..=TREBLE_BIN_HI] {
            treble_sq += m * m;
        }
        let treble = treble_sq.sqrt().clamp(0.0, 1.0);

        let mut flux = 0.0f32;
        for (idx, k) in (FLUX_BIN_LO..=FLUX_BIN_HI).enumerate() {
            let m = mag[k];
            let diff = m - prev_flux_mag[idx];
            if diff > 0.0 {
                flux += diff;
            }
            prev_flux_mag[idx] = m;
        }

        for (b, &(k0, k1)) in log_bin_ranges.iter().enumerate() {
            let mut peak = 0.0f32;
            for &m in &mag[k0..=k1] {
                if m > peak {
                    peak = m;
                }
            }
            out_bins[b] = peak.clamp(0.0, 1.0);
        }

        CoarseFrame {
            bass,
            mid,
            treble,
            onset_flux: flux,
        }
    }
}

#[inline]
pub fn quantize_spectrum_u8(bins: &[f32; SPECTRUM_BINS], out: &mut [u8; SPECTRUM_BINS]) {
    for i in 0..SPECTRUM_BINS {
        out[i] = (bins[i].clamp(0.0, 1.0) * 255.0).round() as u8;
    }
}

#[inline]
pub fn dequantize_spectrum_u8(bytes: &[u8], out: &mut [f32; SPECTRUM_BINS]) {
    for i in 0..SPECTRUM_BINS {
        out[i] = (bytes[i] as f32) * (1.0 / 255.0);
    }
}

/// Computes base-level 256-frame waveform min/max peak buckets from interleaved stereo `i16`.
pub fn compute_base_peaks(interleaved_i16: &[i16], out: &mut Vec<(i16, i16)>) {
    let total_frames = interleaved_i16.len() / 2;
    let bucket_count = (total_frames + PEAK_BUCKET_FRAMES - 1) / PEAK_BUCKET_FRAMES;
    out.reserve(bucket_count);

    let mut frame_idx = 0usize;
    while frame_idx < total_frames {
        let end = (frame_idx + PEAK_BUCKET_FRAMES).min(total_frames);
        let mut min_v = i16::MAX;
        let mut max_v = i16::MIN;
        for f in frame_idx..end {
            let l = interleaved_i16[f * 2] as i32;
            let r = interleaved_i16[f * 2 + 1] as i32;
            let m = ((l + r) >> 1) as i16;
            if m < min_v {
                min_v = m;
            }
            if m > max_v {
                max_v = m;
            }
        }
        out.push((min_v, max_v));
        frame_idx = end;
    }
}

/// Builds 4x mipmap pyramid levels from Level 0 base peak buckets.
pub fn build_peak_pyramid(level0: Vec<(i16, i16)>) -> Vec<Vec<(i16, i16)>> {
    let mut levels = vec![level0];
    while levels.last().map_or(0, |l| l.len()) > 64 {
        let prev = levels.last().unwrap();
        let mut next = Vec::with_capacity((prev.len() + 3) / 4);
        for chunk in prev.chunks(4) {
            let mut mn = i16::MAX;
            let mut mx = i16::MIN;
            for &(a, b) in chunk {
                if a < mn {
                    mn = a;
                }
                if b > mx {
                    mx = b;
                }
            }
            next.push((mn, mx));
        }
        levels.push(next);
    }
    levels
}

/// Precomputed local flux baseline `(median, std_dev)` for O(N) `< 2 ms` beat sensitivity re-evaluation.
#[derive(Debug, Clone, Copy)]
pub struct FluxBaseline {
    pub median_q: u16,
    pub std_q: u16,
}

const FLUX_Q_SCALE: f32 = 4096.0; // represents [0.0 .. ~16.0] with 2.4e-4 precision

impl FluxBaseline {
    #[inline]
    pub fn from_f32(median: f32, std_dev: f32) -> Self {
        Self {
            median_q: (median.clamp(0.0, 15.999) * FLUX_Q_SCALE).round() as u16,
            std_q: (std_dev.clamp(0.0, 15.999) * FLUX_Q_SCALE).round() as u16,
        }
    }

    #[inline]
    pub fn median(&self) -> f32 {
        self.median_q as f32 * (1.0 / FLUX_Q_SCALE)
    }

    #[inline]
    pub fn std_dev(&self) -> f32 {
        self.std_q as f32 * (1.0 / FLUX_Q_SCALE)
    }
}

/// Structure-of-Arrays storage for the 120 Hz coarse band/flux stream.
/// Identical memory footprint (`16 B/hop`, `20.7 MB` for 3h) to `Vec<CoarseFrame>`,
/// with 4x lower memory bandwidth during single-band envelope & beat re-evaluation.
#[derive(Debug, Clone, Default)]
pub struct CoarseStream {
    pub bass: Vec<f32>,
    pub mid: Vec<f32>,
    pub treble: Vec<f32>,
    pub onset_flux: Vec<f32>,
}

impl CoarseStream {
    pub fn with_capacity(cap: usize) -> Self {
        Self {
            bass: Vec::with_capacity(cap),
            mid: Vec::with_capacity(cap),
            treble: Vec::with_capacity(cap),
            onset_flux: Vec::with_capacity(cap),
        }
    }

    #[inline]
    pub fn len(&self) -> usize {
        self.bass.len()
    }

    #[inline]
    pub fn is_empty(&self) -> bool {
        self.bass.is_empty()
    }

    #[inline]
    pub fn push(&mut self, f: CoarseFrame) {
        self.bass.push(f.bass);
        self.mid.push(f.mid);
        self.treble.push(f.treble);
        self.onset_flux.push(f.onset_flux);
    }

    #[inline]
    pub fn get(&self, idx: usize) -> CoarseFrame {
        CoarseFrame {
            bass: self.bass[idx],
            mid: self.mid[idx],
            treble: self.treble[idx],
            onset_flux: self.onset_flux[idx],
        }
    }
}

/// Computes local moving median and std_dev over a centered 15-hop window (~125 ms).
pub fn compute_flux_baseline(onset_flux: &[f32]) -> Vec<FluxBaseline> {
    const HALF_WIN: usize = 7;
    const WIN: usize = HALF_WIN * 2 + 1; // 15
    let n = onset_flux.len();
    let mut out = Vec::with_capacity(n);
    if n == 0 {
        return out;
    }

    let mut scratch = [0.0f32; WIN];
    for i in 0..n {
        let lo = i.saturating_sub(HALF_WIN);
        let hi = (i + HALF_WIN + 1).min(n);
        let len = hi - lo;

        let mut sum = 0.0f32;
        let mut sum_sq = 0.0f32;
        for (j, slot) in scratch[..len].iter_mut().enumerate() {
            let v = onset_flux[lo + j];
            *slot = v;
            sum += v;
            sum_sq += v * v;
        }
        let slice = &mut scratch[..len];
        let mid = len / 2;
        slice.select_nth_unstable_by(mid, |a, b| a.total_cmp(b));
        let median = slice[mid];

        let mean = sum / (len as f32);
        let var = (sum_sq / (len as f32) - mean * mean).max(0.0);
        let std_dev = var.sqrt();
        out.push(FluxBaseline::from_f32(median, std_dev));
    }
    out
}

/// Lightweight deterministic peak-pick beat detector using adaptive threshold
/// `moving_median + k * std_dev` and a `180 ms` refractory period.
pub fn pick_beats_from_baseline(
    onset_flux: &[f32],
    baseline: &[FluxBaseline],
    sensitivity: f32,
) -> Vec<i64> {
    let n = onset_flux.len().min(baseline.len());
    if n < 3 {
        return Vec::new();
    }
    let sens = sensitivity.clamp(0.0, 1.0);
    let k = 2.6 - 1.8 * sens; // sensitivity 0.0 -> k=2.6 (strict), 1.0 -> k=0.8 (sensitive)
    let noise_floor = 0.03f32;
    let mut beats = Vec::new();
    let mut last_beat_us: i64 = -BEAT_REFRACTORY_US;

    for i in 1..(n - 1) {
        let f = onset_flux[i];
        if f <= noise_floor {
            continue;
        }
        if f < onset_flux[i - 1] || f <= onset_flux[i + 1] {
            continue;
        }
        let b = baseline[i];
        let thresh = b.median() + k * b.std_dev();
        if f > thresh {
            let t_us = ((i as i64) * 1_000_000) / 120;
            if t_us - last_beat_us >= BEAT_REFRACTORY_US {
                beats.push(t_us);
                last_beat_us = t_us;
            }
        }
    }
    beats
}

/// Evaluates causal asymmetric Attack/Release + Smoothing IIR curve across the entire
/// 120 Hz SoA stream into `out_curve` (reusing existing capacity to avoid OS page-fault overhead),
/// guaranteeing `Preview(T) == Scrub(T) == Export(T)`.
pub fn compute_envelope_curve_into(
    coarse: &CoarseStream,
    params: EnvelopeParams,
    out_curve: &mut Vec<f32>,
) {
    let n = coarse.len();
    out_curve.resize(n, 0.0);
    if n == 0 {
        return;
    }

    let dt_ms = 1000.0f32 / 120.0;
    let attack_alpha = if params.attack_ms <= 0.0 {
        1.0
    } else {
        1.0 - (-dt_ms / params.attack_ms).exp()
    };
    let release_alpha = if params.release_ms <= 0.0 {
        1.0
    } else {
        1.0 - (-dt_ms / params.release_ms).exp()
    };
    let smooth_beta = params.smoothing.clamp(0.0, 0.99);
    let smooth_one_minus = 1.0 - smooth_beta;
    let sens = params.sensitivity.max(0.0);
    let one_minus_a = 1.0 - attack_alpha;
    let one_minus_r = 1.0 - release_alpha;
    let fast_attack = attack_alpha >= release_alpha;

    let mut env = 0.0f32;
    let mut smoothed = 0.0f32;

    match params.band {
        FrequencyBand::Bass | FrequencyBand::Mid | FrequencyBand::Treble => {
            let src: &[f32] = match params.band {
                FrequencyBand::Bass => &coarse.bass,
                FrequencyBand::Mid => &coarse.mid,
                FrequencyBand::Treble => &coarse.treble,
                FrequencyBand::FullSpectrum => unreachable!(),
            };
            if fast_attack {
                for (&v, dst) in src.iter().zip(out_curve.iter_mut()) {
                    let s = v * sens;
                    let target = if s < 1.0 { s } else { 1.0 };
                    let e_up = env * one_minus_a + target * attack_alpha;
                    let e_dn = env * one_minus_r + target * release_alpha;
                    env = if e_up > e_dn { e_up } else { e_dn };
                    smoothed = smooth_beta * smoothed + smooth_one_minus * env;
                    *dst = smoothed;
                }
            } else {
                for (&v, dst) in src.iter().zip(out_curve.iter_mut()) {
                    let s = v * sens;
                    let target = if s < 1.0 { s } else { 1.0 };
                    let e_up = env * one_minus_a + target * attack_alpha;
                    let e_dn = env * one_minus_r + target * release_alpha;
                    env = if e_up < e_dn { e_up } else { e_dn };
                    smoothed = smooth_beta * smoothed + smooth_one_minus * env;
                    *dst = smoothed;
                }
            }
        }
        FrequencyBand::FullSpectrum => {
            let scale = sens * (1.0 / 3.0);
            if fast_attack {
                for i in 0..n {
                    let s = (coarse.bass[i] + coarse.mid[i] + coarse.treble[i]) * scale;
                    let target = if s < 1.0 { s } else { 1.0 };
                    let e_up = env * one_minus_a + target * attack_alpha;
                    let e_dn = env * one_minus_r + target * release_alpha;
                    env = if e_up > e_dn { e_up } else { e_dn };
                    smoothed = smooth_beta * smoothed + smooth_one_minus * env;
                    out_curve[i] = smoothed;
                }
            } else {
                for i in 0..n {
                    let s = (coarse.bass[i] + coarse.mid[i] + coarse.treble[i]) * scale;
                    let target = if s < 1.0 { s } else { 1.0 };
                    let e_up = env * one_minus_a + target * attack_alpha;
                    let e_dn = env * one_minus_r + target * release_alpha;
                    env = if e_up < e_dn { e_up } else { e_dn };
                    smoothed = smooth_beta * smoothed + smooth_one_minus * env;
                    out_curve[i] = smoothed;
                }
            }
        }
    }
}

/// Linearly interpolates a 120 Hz curve at `time_us`.
#[inline]
pub fn sample_curve_at(curve: &[f32], time_us: i64) -> f32 {
    if curve.is_empty() {
        return 0.0;
    }
    let pos = (time_us.max(0) as f64) * 120.0 / 1_000_000.0;
    let idx0 = (pos.floor() as usize).min(curve.len() - 1);
    let idx1 = (idx0 + 1).min(curve.len() - 1);
    let frac = (pos - idx0 as f64).clamp(0.0, 1.0) as f32;
    curve[idx0] + (curve[idx1] - curve[idx0]) * frac
}

/// Binary searches sorted `beat_timestamps_us` in O(log N) to determine if a beat is active at `time_us`.
#[inline]
pub fn is_beat_active_at(beats: &[i64], time_us: i64) -> bool {
    if beats.is_empty() || time_us < 0 {
        return false;
    }
    let idx = beats.partition_point(|&b| b <= time_us);
    if idx == 0 {
        return false;
    }
    let latest_beat = beats[idx - 1];
    time_us - latest_beat < BEAT_FLASH_DEFAULT_US
}
