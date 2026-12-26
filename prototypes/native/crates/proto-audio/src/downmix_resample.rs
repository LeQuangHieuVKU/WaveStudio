use rubato::{
    Resampler, SincFixedIn, SincInterpolationParameters, SincInterpolationType, WindowFunction,
};
use symphonia::core::audio::Channels;

use crate::CANONICAL_SAMPLE_RATE;

/// ITU-R BS.775-3 center/surround fold-down weight (-3 dB = 1 / sqrt(2) ~= 0.70710678).
pub const ITU_FOLD_GAIN: f32 = std::f32::consts::FRAC_1_SQRT_2;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ChannelLayout {
    Mono,
    Stereo,
    Layout2_1,
    Layout3_0,
    Quad,
    Surround5_1,
    Surround7_1,
    Generic(usize),
}

#[inline]
fn sanitize(v: f32) -> f32 {
    if v.is_finite() {
        v
    } else {
        0.0
    }
}

#[inline]
pub fn stereo_f32_to_i16(sample: f32) -> i16 {
    let clamped = sanitize(sample).clamp(-1.0, 1.0);
    (clamped * 32768.0).round().clamp(-32768.0, 32767.0) as i16
}

#[inline]
pub fn i16_to_f32(sample: i16) -> f32 {
    (sample as f32) * (1.0 / 32768.0)
}

/// Deterministic downmix to stereo `f32` clamped to `[-1.0, 1.0]`, applied before resampling.
/// - Mono: L = M, R = M
/// - Stereo: passthrough
/// - 2.1 / 3.0 / 4.0 / 5.1 / 7.1: ITU-R BS.775-3 fold-down omitting LFE
/// - Generic N > 2: even channels -> L, odd channels -> R, scaled by 1 / sqrt(N / 2)
pub fn downmix_to_stereo(layout: ChannelLayout, input: &[f32], out: &mut Vec<[f32; 2]>) {
    match layout {
        ChannelLayout::Mono => {
            out.reserve(input.len());
            for &m in input {
                let s = sanitize(m).clamp(-1.0, 1.0);
                out.push([s, s]);
            }
        }
        ChannelLayout::Stereo => {
            let frames = input.len() / 2;
            out.reserve(frames);
            for c in input.chunks_exact(2) {
                out.push([
                    sanitize(c[0]).clamp(-1.0, 1.0),
                    sanitize(c[1]).clamp(-1.0, 1.0),
                ]);
            }
        }
        ChannelLayout::Layout2_1 => {
            // [FL, FR, LFE] — LFE omitted
            let frames = input.len() / 3;
            out.reserve(frames);
            for c in input.chunks_exact(3) {
                out.push([
                    sanitize(c[0]).clamp(-1.0, 1.0),
                    sanitize(c[1]).clamp(-1.0, 1.0),
                ]);
            }
        }
        ChannelLayout::Layout3_0 => {
            // [FL, FR, FC]
            let frames = input.len() / 3;
            out.reserve(frames);
            for c in input.chunks_exact(3) {
                let fc = sanitize(c[2]) * ITU_FOLD_GAIN;
                let l = (sanitize(c[0]) + fc).clamp(-1.0, 1.0);
                let r = (sanitize(c[1]) + fc).clamp(-1.0, 1.0);
                out.push([l, r]);
            }
        }
        ChannelLayout::Quad => {
            // [FL, FR, BL, BR]
            let frames = input.len() / 4;
            out.reserve(frames);
            for c in input.chunks_exact(4) {
                let l = (sanitize(c[0]) + ITU_FOLD_GAIN * sanitize(c[2])).clamp(-1.0, 1.0);
                let r = (sanitize(c[1]) + ITU_FOLD_GAIN * sanitize(c[3])).clamp(-1.0, 1.0);
                out.push([l, r]);
            }
        }
        ChannelLayout::Surround5_1 => {
            // SMPTE/WAV 5.1 order: [FL, FR, FC, LFE, BL, BR] (LFE omitted)
            let frames = input.len() / 6;
            out.reserve(frames);
            for c in input.chunks_exact(6) {
                let fc = ITU_FOLD_GAIN * sanitize(c[2]);
                let l = (sanitize(c[0]) + fc + ITU_FOLD_GAIN * sanitize(c[4])).clamp(-1.0, 1.0);
                let r = (sanitize(c[1]) + fc + ITU_FOLD_GAIN * sanitize(c[5])).clamp(-1.0, 1.0);
                out.push([l, r]);
            }
        }
        ChannelLayout::Surround7_1 => {
            // SMPTE/WAV 7.1 order: [FL, FR, FC, LFE, BL, BR, SL, SR] (LFE omitted)
            let frames = input.len() / 8;
            out.reserve(frames);
            for c in input.chunks_exact(8) {
                let fc = ITU_FOLD_GAIN * sanitize(c[2]);
                let l = (sanitize(c[0])
                    + fc
                    + ITU_FOLD_GAIN * sanitize(c[4])
                    + ITU_FOLD_GAIN * sanitize(c[6]))
                .clamp(-1.0, 1.0);
                let r = (sanitize(c[1])
                    + fc
                    + ITU_FOLD_GAIN * sanitize(c[5])
                    + ITU_FOLD_GAIN * sanitize(c[7]))
                .clamp(-1.0, 1.0);
                out.push([l, r]);
            }
        }
        ChannelLayout::Generic(n) => {
            if n == 0 {
                return;
            }
            if n == 1 {
                downmix_to_stereo(ChannelLayout::Mono, input, out);
                return;
            }
            if n == 2 {
                downmix_to_stereo(ChannelLayout::Stereo, input, out);
                return;
            }
            let scale = 1.0 / (n as f32 * 0.5).sqrt();
            let frames = input.len() / n;
            out.reserve(frames);
            for c in input.chunks_exact(n) {
                let mut l = 0.0f32;
                let mut r = 0.0f32;
                for (idx, &v) in c.iter().enumerate() {
                    if idx % 2 == 0 {
                        l += sanitize(v);
                    } else {
                        r += sanitize(v);
                    }
                }
                out.push([(l * scale).clamp(-1.0, 1.0), (r * scale).clamp(-1.0, 1.0)]);
            }
        }
    }
}

/// Downmixes interleaved `f32` samples using Symphonia's exact channel bitmask,
/// respecting container channel order (e.g. WAV vs AAC/FLAC surround order).
pub fn downmix_symphonia_channels(
    channels: Channels,
    interleaved: &[f32],
    out: &mut Vec<[f32; 2]>,
) {
    let count = channels.count();
    if count == 0 {
        return;
    }
    if count == 1 {
        downmix_to_stereo(ChannelLayout::Mono, interleaved, out);
        return;
    }
    if count == 2 && channels == (Channels::FRONT_LEFT | Channels::FRONT_RIGHT) {
        downmix_to_stereo(ChannelLayout::Stereo, interleaved, out);
        return;
    }

    // Build deterministic per-channel (left_gain, right_gain) table from Symphonia's channel mask
    let mut gains: Vec<(f32, f32)> = Vec::with_capacity(count);
    let mut known_any = false;
    for ch in channels.iter() {
        let g = if ch == Channels::FRONT_LEFT {
            known_any = true;
            (1.0, 0.0)
        } else if ch == Channels::FRONT_RIGHT {
            known_any = true;
            (0.0, 1.0)
        } else if ch == Channels::FRONT_CENTRE || ch == Channels::REAR_CENTRE {
            known_any = true;
            (ITU_FOLD_GAIN, ITU_FOLD_GAIN)
        } else if ch == Channels::REAR_LEFT
            || ch == Channels::SIDE_LEFT
            || ch == Channels::FRONT_LEFT_CENTRE
        {
            known_any = true;
            (ITU_FOLD_GAIN, 0.0)
        } else if ch == Channels::REAR_RIGHT
            || ch == Channels::SIDE_RIGHT
            || ch == Channels::FRONT_RIGHT_CENTRE
        {
            known_any = true;
            (0.0, ITU_FOLD_GAIN)
        } else if ch == Channels::LFE1 || ch == Channels::LFE2 {
            known_any = true;
            (0.0, 0.0) // LFE omitted per ITU-R BS.775-3
        } else {
            (0.0, 0.0)
        };
        gains.push(g);
    }

    if !known_any {
        downmix_to_stereo(ChannelLayout::Generic(count), interleaved, out);
        return;
    }

    let frames = interleaved.len() / count;
    out.reserve(frames);
    for frame in interleaved.chunks_exact(count) {
        let mut l = 0.0f32;
        let mut r = 0.0f32;
        for (idx, &sample) in frame.iter().enumerate() {
            let s = sanitize(sample);
            let (gl, gr) = gains[idx];
            l += s * gl;
            r += s * gr;
        }
        out.push([l.clamp(-1.0, 1.0), r.clamp(-1.0, 1.0)]);
    }
}

fn gcd_u32(mut a: u32, mut b: u32) -> u32 {
    while b != 0 {
        let r = a % b;
        a = b;
        b = r;
    }
    a
}

/// Deterministic stateful stereo resampler targeting canonical 48,000 Hz.
/// - Bypasses bit-exactly when `source_rate == 48_000`.
/// - Otherwise uses `rubato::SincFixedIn` (`sinc_len = 64`, `oversampling = 128`, Blackman-Harris).
pub struct StereoResampler {
    source_rate: u32,
    inner: Option<SincResamplerState>,
}

struct SincResamplerState {
    resampler: SincFixedIn<f32>,
    in_chunk_size: usize,
    pending_l: Vec<f32>,
    pending_r: Vec<f32>,
    out_bufs: Vec<Vec<f32>>,
    delay_remaining: usize,
    total_in_frames: u64,
    total_out_frames: u64,
}

impl StereoResampler {
    pub fn new(source_rate: u32) -> Result<Self, String> {
        if source_rate == 0 {
            return Err("source_rate must be > 0".to_string());
        }
        if source_rate == CANONICAL_SAMPLE_RATE {
            return Ok(Self {
                source_rate,
                inner: None,
            });
        }

        // Choose fixed input chunk size as a multiple of `source_rate / gcd(source_rate, 48_000)`
        // around ~1024 frames when small, so fractional phase resets cleanly across chunk & pre-roll boundaries.
        let g = gcd_u32(source_rate, CANONICAL_SAMPLE_RATE);
        let in_period = (source_rate / g) as usize;
        let in_chunk_size = if in_period <= 2048 {
            let mult = (1024 + in_period - 1) / in_period;
            (mult * in_period).max(in_period)
        } else {
            1024
        };

        let params = SincInterpolationParameters {
            sinc_len: 64,
            f_cutoff: 0.95,
            interpolation: SincInterpolationType::Linear,
            oversampling_factor: 128,
            window: WindowFunction::BlackmanHarris,
        };

        let ratio = (CANONICAL_SAMPLE_RATE as f64) / (source_rate as f64);
        let resampler = SincFixedIn::<f32>::new(ratio, 1.0, params, in_chunk_size, 2)
            .map_err(|e| format!("failed to construct SincFixedIn: {e}"))?;
        let delay_remaining = resampler.output_delay();
        let out_bufs = resampler.output_buffer_allocate(true);

        Ok(Self {
            source_rate,
            inner: Some(SincResamplerState {
                resampler,
                in_chunk_size,
                pending_l: Vec::with_capacity(in_chunk_size * 2),
                pending_r: Vec::with_capacity(in_chunk_size * 2),
                out_bufs,
                delay_remaining,
                total_in_frames: 0,
                total_out_frames: 0,
            }),
        })
    }

    pub fn is_bypass(&self) -> bool {
        self.inner.is_none()
    }

    pub fn source_rate(&self) -> u32 {
        self.source_rate
    }

    /// Returns the source-frame alignment quantum for bit-exact pre-roll resume.
    /// Starting a fresh resampler on a multiple of `align_step()` produces an exact integer
    /// canonical frame offset with identical chunk-boundary sinc phase.
    pub fn align_step(&self) -> u64 {
        match &self.inner {
            None => 1,
            Some(st) => {
                let g = gcd_u32(self.source_rate, CANONICAL_SAMPLE_RATE);
                let in_period = (self.source_rate / g) as u64;
                if (st.in_chunk_size as u64) % in_period == 0 {
                    st.in_chunk_size as u64
                } else {
                    in_period
                }
            }
        }
    }

    pub fn push_stereo(
        &mut self,
        frames: &[[f32; 2]],
        out: &mut Vec<[f32; 2]>,
    ) -> Result<(), String> {
        let Some(st) = &mut self.inner else {
            out.extend_from_slice(frames);
            return Ok(());
        };

        st.pending_l.reserve(frames.len());
        st.pending_r.reserve(frames.len());
        for &[l, r] in frames {
            st.pending_l.push(l);
            st.pending_r.push(r);
        }
        st.total_in_frames += frames.len() as u64;

        let mut offset = 0usize;
        while st.pending_l.len() - offset >= st.in_chunk_size {
            let end = offset + st.in_chunk_size;
            let input_slices = [&st.pending_l[offset..end], &st.pending_r[offset..end]];
            let (_in_used, out_written) = st
                .resampler
                .process_into_buffer(&input_slices, &mut st.out_bufs, None)
                .map_err(|e| format!("SincFixedIn process error: {e}"))?;

            Self::emit_output(st, out_written, None, out);
            offset = end;
        }

        if offset > 0 {
            st.pending_l.drain(0..offset);
            st.pending_r.drain(0..offset);
        }
        Ok(())
    }

    pub fn finish(&mut self, out: &mut Vec<[f32; 2]>) -> Result<(), String> {
        let Some(st) = &mut self.inner else {
            return Ok(());
        };

        let expected_total_out = ((st.total_in_frames as u128 * CANONICAL_SAMPLE_RATE as u128)
            / (self.source_rate as u128)) as u64;

        // Pad any partial pending block to `in_chunk_size` with zeros, then push zero blocks
        // until all delayed samples up to `expected_total_out` have been emitted.
        while st.total_out_frames < expected_total_out {
            if st.pending_l.len() < st.in_chunk_size {
                st.pending_l.resize(st.in_chunk_size, 0.0);
                st.pending_r.resize(st.in_chunk_size, 0.0);
            }
            let input_slices = [
                &st.pending_l[..st.in_chunk_size],
                &st.pending_r[..st.in_chunk_size],
            ];
            let (_in_used, out_written) = st
                .resampler
                .process_into_buffer(&input_slices, &mut st.out_bufs, None)
                .map_err(|e| format!("SincFixedIn flush error: {e}"))?;
            st.pending_l.clear();
            st.pending_r.clear();

            Self::emit_output(st, out_written, Some(expected_total_out), out);
            if out_written == 0 {
                break;
            }
        }
        Ok(())
    }

    fn emit_output(
        st: &mut SincResamplerState,
        out_written: usize,
        limit_total_out: Option<u64>,
        out: &mut Vec<[f32; 2]>,
    ) {
        let start = if st.delay_remaining >= out_written {
            st.delay_remaining -= out_written;
            return;
        } else {
            let skip = st.delay_remaining;
            st.delay_remaining = 0;
            skip
        };

        let mut available = out_written - start;
        if let Some(limit) = limit_total_out {
            let rem = limit.saturating_sub(st.total_out_frames) as usize;
            available = available.min(rem);
        }

        out.reserve(available);
        let l_slice = &st.out_bufs[0][start..start + available];
        let r_slice = &st.out_bufs[1][start..start + available];
        for i in 0..available {
            out.push([l_slice[i].clamp(-1.0, 1.0), r_slice[i].clamp(-1.0, 1.0)]);
        }
        st.total_out_frames += available as u64;
    }
}
