pub mod adapters;
pub mod color;
mod text;

use std::borrow::Cow;
use std::collections::HashMap;
use std::time::Instant;

use bytemuck::{Pod, Zeroable};
use thiserror::Error;
use wavestudio_core::{
    fit_dimensions, scale_by_short_edge, AudioSignalSnapshot, Clip, Crop, EffectBlendMode,
    EffectConfig, EffectTargetingMode, EngineError, EngineProjectState, FadeOutCurve, FitMode,
    FrequencyBand, ImageFilterConfig, TextConfig, TimeUs, TrackType, Transform, VisualizerConfig,
    VisualizerStyle,
};

use crate::adapters::{create_dx12_instance, lock_dx12_init, select_adapter};
use crate::color::parse_hex_rgba_f32;
use crate::text::TextRasterizer;

pub use crate::adapters::{list_dx12_adapters, AdapterMode, RendererCapabilities};

const COPY_ROW_ALIGN: u32 = wgpu::COPY_BYTES_PER_ROW_ALIGNMENT;
const MAX_CACHED_MEDIA_TEXTURES: usize = 32;

#[derive(Debug, Clone, Copy, Default)]
pub struct RenderTimings {
    pub render_ms: f32,
    pub readback_ms: f32,
}

#[derive(Debug, Error)]
pub enum RenderError {
    #[error("DX12 adapter not found: {0}")]
    AdapterNotFound(String),

    #[error("DX12 device initialization failed: {0}")]
    DeviceInit(String),

    #[error("invalid render dimensions: {0}")]
    InvalidDimensions(String),

    #[error("output buffer too small: need {required} bytes, got {actual}")]
    BufferTooSmall { required: usize, actual: usize },

    #[error("GPU staging readback failed: {0}")]
    ReadbackFailed(String),
}

impl From<RenderError> for EngineError {
    fn from(err: RenderError) -> Self {
        match err {
            RenderError::InvalidDimensions(msg) => EngineError::InvalidArgument(msg),
            RenderError::BufferTooSmall { required, actual } => {
                EngineError::BufferTooSmall { required, actual }
            }
            other => EngineError::GpuAdapter(other.to_string()),
        }
    }
}

/// Deterministic audio snapshot for a single frame timestamp `time_us`.
#[derive(Debug, Clone)]
pub struct FrameAudioState {
    pub bass: f32,
    pub mid: f32,
    pub treble: f32,
    pub spectrum_bins: [f32; 128],
    pub waveform_samples: [f32; 128],
    pub beat_timestamps_us: Vec<TimeUs>,
}

impl Default for FrameAudioState {
    fn default() -> Self {
        Self {
            bass: 0.0,
            mid: 0.0,
            treble: 0.0,
            spectrum_bins: [0.0; 128],
            waveform_samples: [0.0; 128],
            beat_timestamps_us: Vec::new(),
        }
    }
}

impl FrameAudioState {
    /// Deterministic synthetic audio state for smoke tests and audio-less preview.
    pub fn deterministic_synthetic(time_us: TimeUs) -> Self {
        let t = (time_us as f64) * 1e-6;
        let beat_phase = (t * 2.0).rem_euclid(1.0);
        let beat_env = (-beat_phase * 5.0).exp();

        let mut spectrum_bins = [0.0f32; 128];
        for (i, slot) in spectrum_bins.iter_mut().enumerate() {
            let u = i as f64 / 127.0;
            // Realistic multi-band music spectrum (sub-bass kick + vocal/snare clusters + crisp harmonic detail)
            // so both silky ribbons (filterRadius=20) and sharp individual bars (filterRadius=1) look musical!
            let kick = (-((u - 0.16) / 0.075).powi(2)).exp() * (0.35 + 0.60 * beat_env);
            let low_mid = 0.48
                * (-((u - 0.30) / 0.065).powi(2)).exp()
                * (0.60 + 0.40 * (t * 2.3 + 0.8).sin());
            let vocal = 0.34
                * (-((u - 0.46) / 0.08).powi(2)).exp()
                * (0.55 + 0.45 * (t * 3.1 + 1.9).cos());
            let hi = 0.24
                * (-((u - 0.68) / 0.09).powi(2)).exp()
                * (0.50 + 0.50 * (t * 4.7 + 0.4).sin());
            // Deterministic harmonic ripple gives realistic per-bar variation on sharp spectrums
            let ripple = 0.52
                + 0.48
                    * ((i as f64 * 1.37 + t * 2.6).sin() * 0.6
                        + (i as f64 * 2.91 - t * 1.9).cos() * 0.4)
                        .abs();
            *slot = (0.012 + (kick + low_mid + vocal + hi) * ripple).clamp(0.01, 0.96) as f32;
        }

        let mut waveform_samples = [0.0f32; 128];
        for (i, slot) in waveform_samples.iter_mut().enumerate() {
            let u = i as f64 / 127.0;
            let hann = 0.5 * (1.0 - (std::f64::consts::TAU * u).cos());
            let s = hann
                * (0.55 * (std::f64::consts::TAU * (1.5 * u + t * 1.2)).sin()
                    + 0.25 * (std::f64::consts::TAU * (3.0 * u - t * 2.0)).cos());
            *slot = s.clamp(-1.0, 1.0) as f32;
        }

        let bass = (spectrum_bins[..16].iter().sum::<f32>() / 16.0).clamp(0.0, 1.0);
        let mid = (spectrum_bins[16..64].iter().sum::<f32>() / 48.0).clamp(0.0, 1.0);
        let treble = (spectrum_bins[64..].iter().sum::<f32>() / 64.0).clamp(0.0, 1.0);

        Self {
            bass,
            mid,
            treble,
            spectrum_bins,
            waveform_samples,
            beat_timestamps_us: vec![0, 500_000, 1_000_000, 1_500_000, 2_000_000],
        }
    }

    pub fn band_level(&self, band: FrequencyBand) -> f32 {
        match band {
            FrequencyBand::Bass => self.bass,
            FrequencyBand::Mid => self.mid,
            FrequencyBand::Treble => self.treble,
            FrequencyBand::FullSpectrum => (self.bass + self.mid + self.treble) / 3.0,
        }
    }
}

/// Borrowed or owned decoded RGBA8 media frame supplied by `FrameMediaProvider`.
pub struct MediaFrameRef<'a> {
    pub width: u32,
    pub height: u32,
    pub rgba: Cow<'a, [u8]>,
    pub content_key: u64,
}

/// Media texture provider trait decoupling `wavestudio-render` from disk/FFmpeg I/O.
pub trait FrameMediaProvider {
    fn resolve_clip_frame<'a>(
        &'a self,
        clip: &Clip,
        time_us: TimeUs,
    ) -> Option<MediaFrameRef<'a>>;
}

pub struct EmptyMediaProvider;

impl FrameMediaProvider for EmptyMediaProvider {
    fn resolve_clip_frame<'a>(
        &'a self,
        _clip: &Clip,
        _time_us: TimeUs,
    ) -> Option<MediaFrameRef<'a>> {
        None
    }
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct BlitTransformUniforms {
    affine_a: [f32; 4],
    affine_b: [f32; 4],
    uv_rect: [f32; 4],
    params: [f32; 4],
    filter_a: [f32; 4],
    filter_b: [f32; 4],
    tint_color: [f32; 4],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct SpectrumUniforms {
    canvas_and_pos: [f32; 4],
    layout: [f32; 4],
    style_params: [f32; 4],
    primary_color: [f32; 4],
    secondary_color: [f32; 4],
    bars: [[f32; 4]; 32],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct CircleUniforms {
    canvas_and_pos: [f32; 4],
    layout: [f32; 4],
    style_params: [f32; 4],
    primary_color: [f32; 4],
    secondary_color: [f32; 4],
    bars: [[f32; 4]; 32],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct WaveformUniforms {
    canvas_and_pos: [f32; 4],
    layout: [f32; 4],
    style_params: [f32; 4],
    primary_color: [f32; 4],
    secondary_color: [f32; 4],
    samples: [[f32; 4]; 32],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct BassPulseUniforms {
    pulse_scale: f32,
    bass_energy: f32,
    preserve_alpha: f32,
    _pad0: f32,
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct ParticleUniforms {
    canvas_and_pos: [f32; 4],
    sim: [f32; 4],
    style: [f32; 4],
    primary_color: [f32; 4],
    secondary_color: [f32; 4],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct PostFxUniforms {
    params: [f32; 4],
    info: [f32; 4],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct BeatFlashUniforms {
    color: [f32; 4],
    params: [f32; 4],
}

struct CachedMediaTexture {
    width: u32,
    height: u32,
    content_key: u64,
    _texture: wgpu::Texture,
    view: wgpu::TextureView,
}

struct RenderTargets {
    width: u32,
    height: u32,
    padded_bytes_per_row: u32,
    canvas_a: wgpu::Texture,
    canvas_a_view: wgpu::TextureView,
    canvas_b: wgpu::Texture,
    canvas_b_view: wgpu::TextureView,
    _scratch_a: wgpu::Texture,
    scratch_a_view: wgpu::TextureView,
    _scratch_b: wgpu::Texture,
    scratch_b_view: wgpu::TextureView,
    canvas_bgra: wgpu::Texture,
    canvas_bgra_view: wgpu::TextureView,
    staging_buffer: wgpu::Buffer,
}

/// Unified `wgpu` DX12 + WARP compositor shared identically by Preview and Export (Spec Section 10).
/// Holds ONE `wgpu::Device` and all 7 precompiled WGSL pipelines guarded by `DX12_INIT_LOCK`.
pub struct UnifiedCompositor {
    capabilities: RendererCapabilities,
    device: wgpu::Device,
    queue: wgpu::Queue,
    linear_sampler: wgpu::Sampler,
    nearest_sampler: wgpu::Sampler,
    blit_bgl: wgpu::BindGroupLayout,
    blit_straight_pipeline: wgpu::RenderPipeline,
    blit_premul_pipeline: wgpu::RenderPipeline,
    blit_add_pipeline: wgpu::RenderPipeline,
    blit_screen_pipeline: wgpu::RenderPipeline,
    _solid_white_tex: wgpu::Texture,
    solid_white_view: wgpu::TextureView,
    spectrum_bgl: wgpu::BindGroupLayout,
    spectrum_pipeline: wgpu::RenderPipeline,
    circle_bgl: wgpu::BindGroupLayout,
    circle_pipeline: wgpu::RenderPipeline,
    waveform_bgl: wgpu::BindGroupLayout,
    waveform_pipeline: wgpu::RenderPipeline,
    particles_bgl: wgpu::BindGroupLayout,
    particles_pipeline: wgpu::RenderPipeline,
    bass_pulse_bgl: wgpu::BindGroupLayout,
    bass_pulse_pipeline: wgpu::RenderPipeline,
    post_fx_pipeline: wgpu::RenderPipeline,
    beat_flash_bgl: wgpu::BindGroupLayout,
    beat_flash_pipeline: wgpu::RenderPipeline,
    bgra_bgl: wgpu::BindGroupLayout,
    bgra_pipeline: wgpu::RenderPipeline,
    text_rasterizer: TextRasterizer,
    media_textures: HashMap<String, CachedMediaTexture>,
    targets: Option<RenderTargets>,
}

fn align_bytes_per_row(unpadded: u32) -> u32 {
    let rem = unpadded % COPY_ROW_ALIGN;
    if rem == 0 {
        unpadded
    } else {
        unpadded + (COPY_ROW_ALIGN - rem)
    }
}

fn create_uniform_buffer<T: Pod>(device: &wgpu::Device, label: &str, data: &T) -> wgpu::Buffer {
    let bytes = bytemuck::bytes_of(data);
    let buf = device.create_buffer(&wgpu::BufferDescriptor {
        label: Some(label),
        size: bytes.len() as u64,
        usage: wgpu::BufferUsages::UNIFORM,
        mapped_at_creation: true,
    });
    buf.slice(..).get_mapped_range_mut().copy_from_slice(bytes);
    buf.unmap();
    buf
}

fn pack_128_floats(src: &[f32; 128]) -> [[f32; 4]; 32] {
    let mut out = [[0.0f32; 4]; 32];
    for i in 0..32 {
        out[i] = [
            src[i * 4],
            src[i * 4 + 1],
            src[i * 4 + 2],
            src[i * 4 + 3],
        ];
    }
    out
}

fn hz_to_log_bin(hz: f64) -> f64 {
    let f = hz.clamp(20.0, 16_000.0);
    let ratio = (16_000.0f64 / 20.0).ln();
    ((f / 20.0).ln() / ratio) * 127.0
}

fn resample_bars_for_visualizer(
    audio: &FrameAudioState,
    viz: &VisualizerConfig,
    sensitivity: f32,
    mirrored: bool,
) -> [[f32; 4]; 32] {
    let count = viz.bar_count.clamp(1, 128) as usize;
    let sens = sensitivity.max(0.0);

    // 1. Honor exact frequency_min_hz .. frequency_max_hz (critical for Avee .viz 30-350Hz bass waves!)
    //    intersected with FrequencyBand preset when non-FullSpectrum.
    let (band_lo, band_hi) = match viz.frequency_band {
        FrequencyBand::Bass => (0.0f64, 34.0f64),
        FrequencyBand::Mid => (30.0f64, 84.0f64),
        FrequencyBand::Treble => (80.0f64, 127.0f64),
        FrequencyBand::FullSpectrum => (0.0f64, 127.0f64),
    };
    let req_lo = if viz.frequency_min_hz > 20.0 {
        hz_to_log_bin(viz.frequency_min_hz)
    } else {
        band_lo
    };
    let req_hi = if viz.frequency_max_hz > viz.frequency_min_hz + 10.0 && viz.frequency_max_hz < 15_500.0 {
        hz_to_log_bin(viz.frequency_max_hz)
    } else {
        band_hi
    };
    let lo_f = req_lo.max(band_lo).min(126.0);
    let hi_f = req_hi.min(band_hi).max(lo_f + 1.0);
    let span = hi_f - lo_f;

    // 2. Linear-interpolated sampling + perceptual compression + noise gate (eliminates staircase jitter)
    let mut bars = [0.0f32; 128];
    let sample_count = if mirrored && count >= 4 {
        (count + 1) / 2
    } else {
        count
    };
    let lin_lo_hz = viz.frequency_min_hz.clamp(0.0, 15_000.0);
    let lin_hi_hz = viz.frequency_max_hz.clamp(lin_lo_hz + 20.0, 22_000.0);
    for i in 0..sample_count {
        let mut t = if sample_count > 1 {
            (i as f64) / ((sample_count - 1) as f64)
        } else {
            0.0
        };
        if viz.flip_input && !mirrored {
            t = 1.0 - t;
        }
        let raw = if viz.linear_frequency {
            // Avee Player `hzLinearFactor=1`: linear Hz axis (e.g. 0..300 Hz) with natural <20Hz DC rolloff
            // so 55-95 Hz kick/bass peaks cleanly on left-center and tapers into a sleek horizon line!
            let hz = lin_lo_hz + t * (lin_hi_hz - lin_lo_hz);
            if hz < 20.0 {
                let dc_roll = (hz / 20.0).clamp(0.0, 1.0).powf(1.5) as f32;
                audio.spectrum_bins[0] * dc_roll
            } else {
                let pos = hz_to_log_bin(hz).clamp(0.0, 127.0);
                let i0 = pos.floor() as usize;
                let i1 = (i0 + 1).min(127);
                let frac = (pos - (i0 as f64)) as f32;
                audio.spectrum_bins[i0] * (1.0 - frac) + audio.spectrum_bins[i1] * frac
            }
        } else {
            let pos = (lo_f + t * span).clamp(0.0, 127.0);
            let i0 = pos.floor() as usize;
            let i1 = (i0 + 1).min(127);
            let frac = (pos - (i0 as f64)) as f32;
            audio.spectrum_bins[i0] * (1.0 - frac) + audio.spectrum_bins[i1] * frac
        };
        let gated = (raw - 0.012).max(0.0);
        let shaped = (gated * sens).clamp(0.0, 1.0).powf(0.78);
        if mirrored && count >= 4 {
            // Symmetric mirror from center outward (like Avee Player mirrorSamples)
            let left = (sample_count - 1).saturating_sub(i);
            let right = (count - 1).saturating_sub(left);
            bars[left] = shaped;
            bars[right] = shaped;
        } else {
            bars[i] = shaped;
        }
    }

    // 3. Spatial Gaussian smoothing controlled by `viz.smoothing`
    //    (skip when <= 0.15 so sharp individual Avee Bars with filterRadius=0/1 stay crisp!)
    let smooth = viz.smoothing.clamp(0.0, 0.98) as f32;
    if smooth > 0.15 && count >= 3 {
        let passes = if smooth > 0.82 {
            8
        } else if smooth > 0.65 {
            4
        } else if smooth > 0.32 {
            2
        } else {
            1
        };
        let side_w = (0.28 * smooth).clamp(0.05, 0.27);
        let center_w = 1.0 - 2.0 * side_w;
        let mut tmp = [0.0f32; 128];
        for _ in 0..passes {
            for i in 0..count {
                let prev = bars[i.saturating_sub(1)];
                let cur = bars[i];
                let next = bars[(i + 1).min(count - 1)];
                tmp[i] = (side_w * prev + center_w * cur + side_w * next).clamp(0.0, 1.0);
            }
            bars[..count].copy_from_slice(&tmp[..count]);
        }
        // Taper the very first and last 3 bars gently toward 0 on high-smoothing wave curves
        // so silk ribbons anchor cleanly to the horizon edges without sharp end cliffs.
        if smooth > 0.72 && count >= 12 {
            for edge in 0..3 {
                let w_edge = (edge as f32 + 0.5) / 3.5;
                bars[edge] *= w_edge;
                bars[count - 1 - edge] *= w_edge;
            }
        }
    }

    pack_128_floats(&bars)
}

/// Evaluates deterministic BassPulse scale factor at `time_us`.
pub fn evaluate_bass_pulse_scale(cfg: &EffectConfig, audio: &FrameAudioState) -> (f32, f32) {
    evaluate_bass_pulse_scale_at(cfg, 0, audio)
}

pub fn evaluate_bass_pulse_scale_at(
    cfg: &EffectConfig,
    clip_local_us: TimeUs,
    audio: &FrameAudioState,
) -> (f32, f32) {
    match cfg {
        EffectConfig::BassPulse {
            frequency_band,
            sensitivity,
            intensity,
            min_scale,
            max_scale,
            ..
        } => {
            let level = audio.band_level(*frequency_band);
            let driven =
                (level * sensitivity.evaluate_at(clip_local_us).max(0.0) as f32).clamp(0.0, 1.0);
            let inten = intensity.evaluate_at(clip_local_us).clamp(0.0, 2.0) as f32;
            let lo = min_scale.evaluate_at(clip_local_us).max(0.1) as f32;
            let hi = max_scale.evaluate_at(clip_local_us).max(f64::from(lo)) as f32;
            let scale = lo + (hi - lo) * (driven * inten).clamp(0.0, 1.0);
            (scale, driven)
        }
        _ => (1.0, 0.0),
    }
}

/// Evaluates deterministic BeatFlash alpha at `time_us` via O(log N) binary search over beats
/// (Spec Section 9.3).
pub fn evaluate_beat_flash_alpha(
    cfg: &EffectConfig,
    time_us: TimeUs,
    audio: &FrameAudioState,
) -> f32 {
    evaluate_beat_flash_alpha_at(cfg, time_us, 0, audio)
}

pub fn evaluate_beat_flash_alpha_at(
    cfg: &EffectConfig,
    time_us: TimeUs,
    clip_local_us: TimeUs,
    audio: &FrameAudioState,
) -> f32 {
    let EffectConfig::BeatFlash {
        flash_duration_ms,
        flash_intensity,
        fade_out_ms,
        fade_out_curve,
        ..
    } = cfg
    else {
        return 0.0;
    };

    if audio.beat_timestamps_us.is_empty() || time_us < 0 {
        return 0.0;
    }
    let idx = audio.beat_timestamps_us.partition_point(|&b| b <= time_us);
    if idx == 0 {
        return 0.0;
    }
    let elapsed_ms = (time_us - audio.beat_timestamps_us[idx - 1]) as f64 / 1000.0;
    let total_ms = flash_duration_ms.max(*fade_out_ms).max(1.0);
    if elapsed_ms < 0.0 || elapsed_ms >= total_ms {
        return 0.0;
    }

    let fade_ms = fade_out_ms.max(1.0);
    let hold_ms = (total_ms - fade_ms).max(0.0);
    let decay = if elapsed_ms <= hold_ms {
        1.0
    } else {
        let u = ((elapsed_ms - hold_ms) / fade_ms).clamp(0.0, 1.0);
        match fade_out_curve {
            FadeOutCurve::Linear => 1.0 - u,
            FadeOutCurve::EaseOut => (1.0 - u) * (1.0 - u),
        }
    };

    (decay * flash_intensity.evaluate_at(clip_local_us).clamp(0.0, 1.0)) as f32
}

fn audio_signals_at(audio: &FrameAudioState, time_us: TimeUs) -> AudioSignalSnapshot {
    let beat_pulse = audio
        .beat_timestamps_us
        .iter()
        .filter(|&&b| b <= time_us)
        .map(|&b| time_us - b)
        .min()
        .map(|dt| (1.0 - (dt as f64 / 140_000.0)).clamp(0.0, 1.0))
        .unwrap_or(0.0);
    AudioSignalSnapshot {
        bass: f64::from(audio.bass).clamp(0.0, 1.0),
        mid: f64::from(audio.mid).clamp(0.0, 1.0),
        treble: f64::from(audio.treble).clamp(0.0, 1.0),
        beat_pulse,
    }
}

#[derive(Debug, Clone, Copy)]
struct EvaluatedTransform {
    x: f64,
    y: f64,
    scale_x: f64,
    scale_y: f64,
    rotation_deg: f64,
    anchor_x: f64,
    anchor_y: f64,
    skew_x_deg: f64,
    skew_y_deg: f64,
    opacity: f64,
}

impl EvaluatedTransform {
    fn is_axis_aligned_uniform(&self) -> bool {
        self.rotation_deg.abs() < 1e-6
            && self.skew_x_deg.abs() < 1e-6
            && self.skew_y_deg.abs() < 1e-6
            && (self.anchor_x - 0.5).abs() < 1e-6
            && (self.anchor_y - 0.5).abs() < 1e-6
            && (self.scale_x - self.scale_y).abs() < 1e-6
    }
}

fn evaluate_clip_transform(
    clip: &Clip,
    clip_local_us: TimeUs,
    sig: AudioSignalSnapshot,
) -> EvaluatedTransform {
    let default_tr = Transform::default();
    let tr = clip.transform.as_ref().unwrap_or(&default_tr);

    let x_base = tr.x.evaluate_at(clip_local_us);
    let y_base = tr.y.evaluate_at(clip_local_us);
    let (px, py) = clip.eval_vec2_prop("transform.position", clip_local_us, x_base, y_base);
    let x = tr.x.apply_modulations(px, sig);
    let y = tr.y.apply_modulations(py, sig);

    let sx_base = tr.scale.evaluate_at(clip_local_us);
    let sy_base = tr
        .scale_y
        .as_ref()
        .map(|s| s.evaluate_at(clip_local_us))
        .unwrap_or(sx_base);
    let (sx_anim, sy_anim) =
        clip.eval_vec2_prop("transform.scale", clip_local_us, sx_base, sy_base);
    let scale_x = tr.scale.apply_modulations(sx_anim, sig).max(0.01);
    let scale_y = tr
        .scale_y
        .as_ref()
        .unwrap_or(&tr.scale)
        .apply_modulations(sy_anim, sig)
        .max(0.01);

    let rotation_deg = clip.eval_float_prop(
        "transform.rotation",
        clip_local_us,
        tr.rotation.base_value(),
        Some((&tr.rotation, sig)),
    );
    let opacity = clip
        .eval_float_prop(
            "transform.opacity",
            clip_local_us,
            tr.opacity.base_value(),
            Some((&tr.opacity, sig)),
        )
        .clamp(0.0, 1.0);
    let (anchor_x, anchor_y) =
        clip.eval_vec2_prop("transform.anchor", clip_local_us, tr.anchor_x, tr.anchor_y);
    let (skew_x_deg, skew_y_deg) =
        clip.eval_vec2_prop("transform.skew", clip_local_us, tr.skew_x, tr.skew_y);

    EvaluatedTransform {
        x,
        y,
        scale_x,
        scale_y,
        rotation_deg,
        anchor_x,
        anchor_y,
        skew_x_deg,
        skew_y_deg,
        opacity,
    }
}

fn evaluate_image_filter(clip: &Clip, clip_local_us: TimeUs) -> Option<ImageFilterConfig> {
    if clip.image_filter.is_none() && !clip.has_animation_track_prefix("appearance.") {
        return None;
    }
    let base = clip.image_filter.clone().unwrap_or_default();
    Some(ImageFilterConfig {
        brightness: clip.eval_float_prop("appearance.brightness", clip_local_us, base.brightness, None),
        contrast: clip.eval_float_prop("appearance.contrast", clip_local_us, base.contrast, None),
        saturation: clip.eval_float_prop("appearance.saturation", clip_local_us, base.saturation, None),
        blur_radius_px: clip.eval_float_prop("appearance.blur", clip_local_us, base.blur_radius_px, None),
        circular_mask: clip.eval_bool_prop("appearance.circularMask", clip_local_us, base.circular_mask),
        corner_radius: base.corner_radius,
        black_key_alpha: base.black_key_alpha,
        blend_mode: base.blend_mode,
        hue_degrees: clip.eval_float_prop("appearance.hue", clip_local_us, base.hue_degrees, None),
        tint_color: clip.eval_color_prop("appearance.tintColor", clip_local_us, &base.tint_color),
    })
}

fn compute_project_duration_us(state: &EngineProjectState) -> TimeUs {
    // Prefer primary audio track/clip duration, then longest enabled clip end, then work_area.end_us.
    let mut audio_end: TimeUs = 0;
    let mut max_end: TimeUs = 0;
    for track in &state.tracks {
        for clip in &track.clips {
            if !clip.enabled {
                continue;
            }
            let end_us = clip.start_us.saturating_add(clip.duration_us);
            if track.track_type == TrackType::Audio && end_us > audio_end {
                audio_end = end_us;
            }
            if end_us > max_end {
                max_end = end_us;
            }
        }
    }
    if audio_end > 0 {
        audio_end
    } else if state.work_area.end_us > 0 {
        state.work_area.end_us
    } else {
        max_end
    }
}

fn format_clock_mm_ss(time_us: TimeUs) -> String {
    let total_secs = (time_us.max(0) / 1_000_000) as u64;
    let hours = total_secs / 3600;
    let mins = (total_secs % 3600) / 60;
    let secs = total_secs % 60;
    if hours > 0 {
        format!("{hours}:{mins:02}:{secs:02}")
    } else {
        format!("{mins}:{secs:02}")
    }
}

fn resolve_dynamic_text_tokens(
    raw: &str,
    time_us: TimeUs,
    total_duration_us: TimeUs,
    project_name: &str,
) -> String {
    if !raw.contains('{') {
        return raw.to_owned();
    }
    let current = format_clock_mm_ss(time_us);
    let remaining = format_clock_mm_ss(total_duration_us.saturating_sub(time_us));
    let total = format_clock_mm_ss(total_duration_us);

    // Case-insensitive token replacement matching Avee Player live clock tokens
    let mut out = raw.to_owned();
    for (needle, replacement) in [
        ("{timecurrent}", current.as_str()),
        ("{timeremaining}", remaining.as_str()),
        ("{timelength}", total.as_str()),
        ("{timetotal}", total.as_str()),
        ("{duration}", total.as_str()),
        ("{title}", project_name),
        ("{tracktitle}", project_name),
        ("{artistortitle}", project_name),
    ] {
        loop {
            let lower = out.to_ascii_lowercase();
            let Some(idx) = lower.find(needle) else {
                break;
            };
            out.replace_range(idx..idx + needle.len(), replacement);
        }
    }
    out
}

fn evaluate_text_config(
    clip: &Clip,
    clip_local_us: TimeUs,
    time_us: TimeUs,
    project_duration_us: TimeUs,
    project_name: &str,
) -> Option<TextConfig> {
    let base = clip.text.as_ref()?;
    let resolved_content =
        resolve_dynamic_text_tokens(&base.content, time_us, project_duration_us, project_name);
    if !clip.has_animation_track_prefix("text.") {
        if resolved_content == base.content {
            return Some(base.clone());
        }
        let mut cloned = base.clone();
        cloned.content = resolved_content;
        return Some(cloned);
    }
    Some(TextConfig {
        content: resolved_content,
        font_family: base.font_family.clone(),
        font_size: clip.eval_float_prop("text.fontSize", clip_local_us, base.font_size, None),
        font_weight: base.font_weight,
        is_italic: base.is_italic,
        uppercase: base.uppercase,
        alignment: base.alignment,
        color: clip.eval_color_prop("text.color", clip_local_us, &base.color),
        stroke_width_px: clip.eval_float_prop("text.strokeWidth", clip_local_us, base.stroke_width_px, None),
        stroke_color: clip.eval_color_prop("text.strokeColor", clip_local_us, &base.stroke_color),
        shadow_enabled: clip.eval_bool_prop("text.shadowEnabled", clip_local_us, base.shadow_enabled),
        shadow_color: clip.eval_color_prop("text.shadowColor", clip_local_us, &base.shadow_color),
    })
}

fn affine_from_rect(rect: [f32; 4]) -> ([f32; 4], [f32; 2]) {
    (
        [rect[0], rect[1], rect[2] - rect[0], 0.0],
        [0.0, rect[3] - rect[1]],
    )
}

#[allow(clippy::too_many_arguments)]
fn compute_affine_quad(
    draw_w: f64,
    draw_h: f64,
    dst_w: u32,
    dst_h: u32,
    cx: f64,
    cy: f64,
    anchor_x: f64,
    anchor_y: f64,
    rotation_deg: f64,
    skew_x_deg: f64,
    skew_y_deg: f64,
) -> ([f32; 4], [f32; 2]) {
    let w = f64::from(dst_w);
    let h = f64::from(dst_h);

    if rotation_deg.abs() < 1e-6 && skew_x_deg.abs() < 1e-6 && skew_y_deg.abs() < 1e-6 {
        let x0 = ((cx - draw_w * anchor_x) / w) as f32;
        let y0 = ((cy - draw_h * anchor_y) / h) as f32;
        let x1 = ((cx + draw_w * (1.0 - anchor_x)) / w) as f32;
        let y1 = ((cy + draw_h * (1.0 - anchor_y)) / h) as f32;
        return affine_from_rect([x0, y0, x1, y1]);
    }

    let rot_rad = rotation_deg.to_radians();
    let cos_r = rot_rad.cos();
    let sin_r = rot_rad.sin();
    let tan_kx = skew_x_deg.clamp(-85.0, 85.0).to_radians().tan();
    let tan_ky = skew_y_deg.clamp(-85.0, 85.0).to_radians().tan();

    let map_pt = |u: f64, v: f64| -> (f64, f64) {
        let lx = (u - anchor_x) * draw_w;
        let ly = (v - anchor_y) * draw_h;
        let skx = lx + tan_kx * ly;
        let sky = tan_ky * lx + ly;
        let rx = cos_r * skx - sin_r * sky;
        let ry = sin_r * skx + cos_r * sky;
        ((cx + rx) / w, (cy + ry) / h)
    };

    let (p00x, p00y) = map_pt(0.0, 0.0);
    let (p10x, p10y) = map_pt(1.0, 0.0);
    let (p01x, p01y) = map_pt(0.0, 1.0);

    (
        [
            p00x as f32,
            p00y as f32,
            (p10x - p00x) as f32,
            (p10y - p00y) as f32,
        ],
        [(p01x - p00x) as f32, (p01y - p00y) as f32],
    )
}

#[allow(clippy::too_many_arguments)]
fn compute_media_affine_and_uv(
    src_w: u32,
    src_h: u32,
    dst_w: u32,
    dst_h: u32,
    tr: &EvaluatedTransform,
    fit_mode: FitMode,
    crop: Crop,
) -> (([f32; 4], [f32; 2]), [f32; 4]) {
    let u0 = crop.left.clamp(0.0, 0.99);
    let u1 = (1.0 - crop.right.clamp(0.0, 0.99)).max(u0 + 0.01);
    let v0 = crop.top.clamp(0.0, 0.99);
    let v1 = (1.0 - crop.bottom.clamp(0.0, 0.99)).max(v0 + 0.01);

    let eff_src_w = ((f64::from(src_w) * (u1 - u0)).round() as u32).max(1);
    let eff_src_h = ((f64::from(src_h) * (v1 - v0)).round() as u32).max(1);

    let (base_w, base_h) = fit_dimensions(eff_src_w, eff_src_h, dst_w, dst_h, fit_mode);
    let draw_w = base_w * tr.scale_x;
    let draw_h = base_h * tr.scale_y;

    let cx = tr.x * f64::from(dst_w);
    let cy = tr.y * f64::from(dst_h);

    let affine = compute_affine_quad(
        draw_w,
        draw_h,
        dst_w,
        dst_h,
        cx,
        cy,
        tr.anchor_x,
        tr.anchor_y,
        tr.rotation_deg,
        tr.skew_x_deg,
        tr.skew_y_deg,
    );

    (affine, [u0 as f32, v0 as f32, u1 as f32, v1 as f32])
}

fn evaluate_bass_pulse_for_clip(
    clip: &Clip,
    cfg: &EffectConfig,
    clip_local_us: TimeUs,
    sig: AudioSignalSnapshot,
    audio: &FrameAudioState,
) -> (f32, f32) {
    match cfg {
        EffectConfig::BassPulse {
            frequency_band,
            sensitivity,
            intensity,
            min_scale,
            max_scale,
            ..
        } => {
            let level = audio.band_level(*frequency_band);
            let sens = clip
                .eval_float_prop(
                    "effect.bassPulse.sensitivity",
                    clip_local_us,
                    sensitivity.base_value(),
                    Some((sensitivity, sig)),
                )
                .max(0.0) as f32;
            let driven = (level * sens).clamp(0.0, 1.0);
            let inten = clip
                .eval_float_prop(
                    "effect.bassPulse.intensity",
                    clip_local_us,
                    intensity.base_value(),
                    Some((intensity, sig)),
                )
                .clamp(0.0, 2.0) as f32;
            let lo = clip
                .eval_float_prop(
                    "effect.bassPulse.minScale",
                    clip_local_us,
                    min_scale.base_value(),
                    Some((min_scale, sig)),
                )
                .max(0.1) as f32;
            let hi = clip
                .eval_float_prop(
                    "effect.bassPulse.maxScale",
                    clip_local_us,
                    max_scale.base_value(),
                    Some((max_scale, sig)),
                )
                .max(f64::from(lo)) as f32;
            let scale = lo + (hi - lo) * (driven * inten).clamp(0.0, 1.0);
            (scale, driven)
        }
        _ => (1.0, 0.0),
    }
}

fn evaluate_beat_flash_for_clip(
    clip: &Clip,
    cfg: &EffectConfig,
    time_us: TimeUs,
    clip_local_us: TimeUs,
    sig: AudioSignalSnapshot,
    audio: &FrameAudioState,
) -> (f32, [f32; 4], EffectBlendMode) {
    let EffectConfig::BeatFlash {
        flash_duration_ms,
        flash_intensity,
        fade_out_ms,
        fade_out_curve,
        color,
        blend_mode,
        ..
    } = cfg
    else {
        return (0.0, [1.0, 1.0, 1.0, 1.0], EffectBlendMode::Add);
    };

    let eval_color = clip.eval_color_prop("effect.beatFlash.color", clip_local_us, color);
    let default_blend_str = match blend_mode {
        EffectBlendMode::Add => "Add",
        EffectBlendMode::Screen => "Screen",
        EffectBlendMode::Normal => "Normal",
    };
    let eval_blend_str =
        clip.eval_enum_prop("effect.beatFlash.blendMode", clip_local_us, default_blend_str);
    let eval_blend = match eval_blend_str.to_ascii_lowercase().as_str() {
        "add" => EffectBlendMode::Add,
        "screen" => EffectBlendMode::Screen,
        "normal" => EffectBlendMode::Normal,
        _ => *blend_mode,
    };

    if audio.beat_timestamps_us.is_empty() || time_us < 0 {
        return (0.0, parse_hex_rgba_f32(&eval_color), eval_blend);
    }
    let idx = audio.beat_timestamps_us.partition_point(|&b| b <= time_us);
    if idx == 0 {
        return (0.0, parse_hex_rgba_f32(&eval_color), eval_blend);
    }
    let elapsed_ms = (time_us - audio.beat_timestamps_us[idx - 1]) as f64 / 1000.0;
    let total_ms = flash_duration_ms.max(*fade_out_ms).max(1.0);
    if elapsed_ms < 0.0 || elapsed_ms >= total_ms {
        return (0.0, parse_hex_rgba_f32(&eval_color), eval_blend);
    }

    let fade_ms = fade_out_ms.max(1.0);
    let hold_ms = (total_ms - fade_ms).max(0.0);
    let decay = if elapsed_ms <= hold_ms {
        1.0
    } else {
        let u = ((elapsed_ms - hold_ms) / fade_ms).clamp(0.0, 1.0);
        match fade_out_curve {
            FadeOutCurve::Linear => 1.0 - u,
            FadeOutCurve::EaseOut => (1.0 - u) * (1.0 - u),
        }
    };

    let inten = clip
        .eval_float_prop(
            "effect.beatFlash.intensity",
            clip_local_us,
            flash_intensity.base_value(),
            Some((flash_intensity, sig)),
        )
        .clamp(0.0, 1.0);
    ((decay * inten) as f32, parse_hex_rgba_f32(&eval_color), eval_blend)
}

impl UnifiedCompositor {
    pub fn new(mode: AdapterMode) -> Result<Self, RenderError> {
        let _dx12_guard = lock_dx12_init();
        let instance = create_dx12_instance();
        let (adapter, capabilities) = select_adapter(&instance, mode)?;

        let (device, queue) = pollster::block_on(adapter.request_device(
            &wgpu::DeviceDescriptor {
                label: Some("wavestudio_unified_dx12_device"),
                required_features: wgpu::Features::empty(),
                required_limits: wgpu::Limits::downlevel_defaults()
                    .using_resolution(adapter.limits()),
                memory_hints: wgpu::MemoryHints::Performance,
            },
            None,
        ))
        .map_err(|e| RenderError::DeviceInit(e.to_string()))?;

        let linear_sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("ws_linear_sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            ..Default::default()
        });
        let nearest_sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("ws_nearest_sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Nearest,
            min_filter: wgpu::FilterMode::Nearest,
            ..Default::default()
        });

        // 1. Blit Transform pipelines (straight alpha + premultiplied scratch merge)
        let blit_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("blit_transform_wgsl"),
            source: wgpu::ShaderSource::Wgsl(include_str!("shaders/blit_transform.wgsl").into()),
        });
        let blit_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("blit_transform_bgl"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 2,
                    visibility: wgpu::ShaderStages::VERTEX_FRAGMENT,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
            ],
        });
        let blit_straight_pipeline = create_pipeline(
            &device,
            "blit_straight_pipeline",
            &blit_bgl,
            &blit_shader,
            Some(wgpu::BlendState::ALPHA_BLENDING),
        );
        let blit_premul_pipeline = create_pipeline(
            &device,
            "blit_premul_pipeline",
            &blit_bgl,
            &blit_shader,
            Some(wgpu::BlendState::PREMULTIPLIED_ALPHA_BLENDING),
        );
        let blit_add_pipeline = create_pipeline(
            &device,
            "blit_add_pipeline",
            &blit_bgl,
            &blit_shader,
            Some(wgpu::BlendState {
                color: wgpu::BlendComponent {
                    src_factor: wgpu::BlendFactor::SrcAlpha,
                    dst_factor: wgpu::BlendFactor::One,
                    operation: wgpu::BlendOperation::Add,
                },
                alpha: wgpu::BlendComponent {
                    src_factor: wgpu::BlendFactor::One,
                    dst_factor: wgpu::BlendFactor::OneMinusSrcAlpha,
                    operation: wgpu::BlendOperation::Add,
                },
            }),
        );
        let blit_screen_pipeline = create_pipeline(
            &device,
            "blit_screen_pipeline",
            &blit_bgl,
            &blit_shader,
            Some(wgpu::BlendState {
                color: wgpu::BlendComponent {
                    src_factor: wgpu::BlendFactor::OneMinusDst,
                    dst_factor: wgpu::BlendFactor::One,
                    operation: wgpu::BlendOperation::Add,
                },
                alpha: wgpu::BlendComponent {
                    src_factor: wgpu::BlendFactor::One,
                    dst_factor: wgpu::BlendFactor::OneMinusSrcAlpha,
                    operation: wgpu::BlendOperation::Add,
                },
            }),
        );

        // 1×1 opaque white texture for procedural UI solids (Avee progress bars, dashes, frames)
        let solid_white_tex = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("ws_solid_white_1x1"),
            size: wgpu::Extent3d {
                width: 1,
                height: 1,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
            view_formats: &[],
        });
        queue.write_texture(
            wgpu::TexelCopyTextureInfo {
                texture: &solid_white_tex,
                mip_level: 0,
                origin: wgpu::Origin3d::ZERO,
                aspect: wgpu::TextureAspect::All,
            },
            &[255u8, 255, 255, 255],
            wgpu::TexelCopyBufferLayout {
                offset: 0,
                bytes_per_row: Some(4),
                rows_per_image: Some(1),
            },
            wgpu::Extent3d {
                width: 1,
                height: 1,
                depth_or_array_layers: 1,
            },
        );
        let solid_white_view = solid_white_tex.create_view(&wgpu::TextureViewDescriptor::default());

        // 2. Visualizer Spectrum pipeline
        let spectrum_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("visualizer_spectrum_wgsl"),
            source: wgpu::ShaderSource::Wgsl(
                include_str!("shaders/visualizer_spectrum.wgsl").into(),
            ),
        });
        let spectrum_bgl = create_single_uniform_bgl(&device, "visualizer_spectrum_bgl");
        let spectrum_pipeline = create_pipeline(
            &device,
            "visualizer_spectrum_pipeline",
            &spectrum_bgl,
            &spectrum_shader,
            Some(wgpu::BlendState::ALPHA_BLENDING),
        );

        // 3. Visualizer Circle pipeline
        let circle_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("visualizer_circle_wgsl"),
            source: wgpu::ShaderSource::Wgsl(
                include_str!("shaders/visualizer_circle.wgsl").into(),
            ),
        });
        let circle_bgl = create_single_uniform_bgl(&device, "visualizer_circle_bgl");
        let circle_pipeline = create_pipeline(
            &device,
            "visualizer_circle_pipeline",
            &circle_bgl,
            &circle_shader,
            Some(wgpu::BlendState::ALPHA_BLENDING),
        );

        // 4. Visualizer Waveform pipeline
        let waveform_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("visualizer_waveform_wgsl"),
            source: wgpu::ShaderSource::Wgsl(
                include_str!("shaders/visualizer_waveform.wgsl").into(),
            ),
        });
        let waveform_bgl = create_single_uniform_bgl(&device, "visualizer_waveform_bgl");
        let waveform_pipeline = create_pipeline(
            &device,
            "visualizer_waveform_pipeline",
            &waveform_bgl,
            &waveform_shader,
            Some(wgpu::BlendState::ALPHA_BLENDING),
        );

        // 4b. Visualizer Particles pipeline (stateless deterministic GPU bokeh field)
        let particles_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("visualizer_particles_wgsl"),
            source: wgpu::ShaderSource::Wgsl(
                include_str!("shaders/visualizer_particles.wgsl").into(),
            ),
        });
        let particles_bgl = create_single_uniform_bgl(&device, "visualizer_particles_bgl");
        let particles_pipeline = create_pipeline(
            &device,
            "visualizer_particles_pipeline",
            &particles_bgl,
            &particles_shader,
            Some(wgpu::BlendState::ALPHA_BLENDING),
        );

        // 5. Effect Bass Pulse pipeline
        let bass_pulse_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("effect_bass_pulse_wgsl"),
            source: wgpu::ShaderSource::Wgsl(
                include_str!("shaders/effect_bass_pulse.wgsl").into(),
            ),
        });
        let bass_pulse_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("effect_bass_pulse_bgl"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 2,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
            ],
        });
        let bass_pulse_pipeline = create_pipeline(
            &device,
            "effect_bass_pulse_pipeline",
            &bass_pulse_bgl,
            &bass_pulse_shader,
            None,
        );

        // 5b. Effect Post-FX pipeline (Glow / Vignette — reuses bass_pulse_bgl)
        let post_fx_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("effect_post_fx_wgsl"),
            source: wgpu::ShaderSource::Wgsl(include_str!("shaders/effect_post_fx.wgsl").into()),
        });
        let post_fx_pipeline = create_pipeline(
            &device,
            "effect_post_fx_pipeline",
            &bass_pulse_bgl,
            &post_fx_shader,
            None,
        );

        // 6. Effect Beat Flash pipeline
        let beat_flash_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("effect_beat_flash_wgsl"),
            source: wgpu::ShaderSource::Wgsl(
                include_str!("shaders/effect_beat_flash.wgsl").into(),
            ),
        });
        let beat_flash_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("effect_beat_flash_bgl"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: false },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
            ],
        });
        let beat_flash_pipeline = create_pipeline(
            &device,
            "effect_beat_flash_pipeline",
            &beat_flash_bgl,
            &beat_flash_shader,
            None,
        );

        // 7. BGRA Readback swizzle pipeline
        let bgra_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("bgra_readback_wgsl"),
            source: wgpu::ShaderSource::Wgsl(include_str!("shaders/bgra_readback.wgsl").into()),
        });
        let bgra_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("bgra_readback_bgl"),
            entries: &[wgpu::BindGroupLayoutEntry {
                binding: 0,
                visibility: wgpu::ShaderStages::FRAGMENT,
                ty: wgpu::BindingType::Texture {
                    sample_type: wgpu::TextureSampleType::Float { filterable: false },
                    view_dimension: wgpu::TextureViewDimension::D2,
                    multisampled: false,
                },
                count: None,
            }],
        });
        let bgra_pipeline = create_pipeline(
            &device,
            "bgra_readback_pipeline",
            &bgra_bgl,
            &bgra_shader,
            None,
        );

        Ok(Self {
            capabilities,
            device,
            queue,
            linear_sampler,
            nearest_sampler,
            blit_bgl,
            blit_straight_pipeline,
            blit_premul_pipeline,
            blit_add_pipeline,
            blit_screen_pipeline,
            _solid_white_tex: solid_white_tex,
            solid_white_view,
            spectrum_bgl,
            spectrum_pipeline,
            circle_bgl,
            circle_pipeline,
            waveform_bgl,
            waveform_pipeline,
            particles_bgl,
            particles_pipeline,
            bass_pulse_bgl,
            bass_pulse_pipeline,
            post_fx_pipeline,
            beat_flash_bgl,
            beat_flash_pipeline,
            bgra_bgl,
            bgra_pipeline,
            text_rasterizer: TextRasterizer::new(),
            media_textures: HashMap::new(),
            targets: None,
        })
    }

    pub fn capabilities(&self) -> &RendererCapabilities {
        &self.capabilities
    }

    fn ensure_targets(&mut self, width: u32, height: u32) {
        let needs_alloc = match &self.targets {
            Some(t) => t.width != width || t.height != height,
            None => true,
        };
        if !needs_alloc {
            return;
        }

        let make_rt = |label: &str| {
            let texture = self.device.create_texture(&wgpu::TextureDescriptor {
                label: Some(label),
                size: wgpu::Extent3d {
                    width,
                    height,
                    depth_or_array_layers: 1,
                },
                mip_level_count: 1,
                sample_count: 1,
                dimension: wgpu::TextureDimension::D2,
                format: wgpu::TextureFormat::Rgba8Unorm,
                usage: wgpu::TextureUsages::RENDER_ATTACHMENT
                    | wgpu::TextureUsages::TEXTURE_BINDING
                    | wgpu::TextureUsages::COPY_SRC,
                view_formats: &[],
            });
            let view = texture.create_view(&wgpu::TextureViewDescriptor::default());
            (texture, view)
        };

        let (canvas_a, canvas_a_view) = make_rt("ws_canvas_a");
        let (canvas_b, canvas_b_view) = make_rt("ws_canvas_b");
        let (scratch_a, scratch_a_view) = make_rt("ws_scratch_a");
        let (scratch_b, scratch_b_view) = make_rt("ws_scratch_b");
        let (canvas_bgra, canvas_bgra_view) = make_rt("ws_canvas_bgra");

        let padded_bytes_per_row = align_bytes_per_row(width * 4);
        let staging_buffer = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ws_readback_staging"),
            size: u64::from(padded_bytes_per_row) * u64::from(height),
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });

        self.targets = Some(RenderTargets {
            width,
            height,
            padded_bytes_per_row,
            canvas_a,
            canvas_a_view,
            canvas_b,
            canvas_b_view,
            _scratch_a: scratch_a,
            scratch_a_view,
            _scratch_b: scratch_b,
            scratch_b_view,
            canvas_bgra,
            canvas_bgra_view,
            staging_buffer,
        });
    }

    fn upload_or_get_media_texture(
        &mut self,
        clip_id: &str,
        frame: &MediaFrameRef<'_>,
    ) -> Option<(u32, u32)> {
        if frame.width == 0 || frame.height == 0 {
            return None;
        }
        let expected_len = (frame.width as usize) * (frame.height as usize) * 4;
        if frame.rgba.len() < expected_len {
            return None;
        }

        let needs_upload = match self.media_textures.get(clip_id) {
            Some(entry) => {
                entry.width != frame.width
                    || entry.height != frame.height
                    || entry.content_key != frame.content_key
            }
            None => true,
        };

        if needs_upload {
            if self.media_textures.len() >= MAX_CACHED_MEDIA_TEXTURES {
                self.media_textures.clear();
            }
            let texture = self.device.create_texture(&wgpu::TextureDescriptor {
                label: Some("ws_media_texture"),
                size: wgpu::Extent3d {
                    width: frame.width,
                    height: frame.height,
                    depth_or_array_layers: 1,
                },
                mip_level_count: 1,
                sample_count: 1,
                dimension: wgpu::TextureDimension::D2,
                format: wgpu::TextureFormat::Rgba8Unorm,
                usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
                view_formats: &[],
            });
            self.queue.write_texture(
                wgpu::TexelCopyTextureInfo {
                    texture: &texture,
                    mip_level: 0,
                    origin: wgpu::Origin3d::ZERO,
                    aspect: wgpu::TextureAspect::All,
                },
                &frame.rgba[..expected_len],
                wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(frame.width * 4),
                    rows_per_image: Some(frame.height),
                },
                wgpu::Extent3d {
                    width: frame.width,
                    height: frame.height,
                    depth_or_array_layers: 1,
                },
            );
            let view = texture.create_view(&wgpu::TextureViewDescriptor::default());
            self.media_textures.insert(
                clip_id.to_owned(),
                CachedMediaTexture {
                    width: frame.width,
                    height: frame.height,
                    content_key: frame.content_key,
                    _texture: texture,
                    view,
                },
            );
        }

        Some((frame.width, frame.height))
    }

    /// Preview entry point — routes identically through `render_frame`.
    #[allow(clippy::too_many_arguments)]
    pub fn render_preview_frame(
        &mut self,
        state: &EngineProjectState,
        time_us: TimeUs,
        audio: &FrameAudioState,
        media: &dyn FrameMediaProvider,
        width: u32,
        height: u32,
        bgra_swizzle: bool,
        out_pixels: &mut [u8],
    ) -> Result<RenderTimings, RenderError> {
        self.render_frame(
            state,
            time_us,
            audio,
            media,
            width,
            height,
            bgra_swizzle,
            out_pixels,
        )
    }

    /// Export entry point — routes identically through `render_frame` (RGBA8 for FFmpeg pipe).
    #[allow(clippy::too_many_arguments)]
    pub fn render_export_frame(
        &mut self,
        state: &EngineProjectState,
        time_us: TimeUs,
        audio: &FrameAudioState,
        media: &dyn FrameMediaProvider,
        width: u32,
        height: u32,
        out_rgba: &mut [u8],
    ) -> Result<RenderTimings, RenderError> {
        self.render_frame(state, time_us, audio, media, width, height, false, out_rgba)
    }

    /// Core unified Spec Section 10.2 Z-order layer stack & adjustment-layer compositor.
    #[allow(clippy::too_many_arguments)]
    pub fn render_frame(
        &mut self,
        state: &EngineProjectState,
        time_us: TimeUs,
        audio: &FrameAudioState,
        media: &dyn FrameMediaProvider,
        target_width: u32,
        target_height: u32,
        bgra_swizzle: bool,
        out_pixels: &mut [u8],
    ) -> Result<RenderTimings, RenderError> {
        if target_width == 0 || target_height == 0 {
            return Err(RenderError::InvalidDimensions(format!(
                "{target_width}x{target_height}"
            )));
        }
        let max_dim = self.capabilities.max_texture_dimension_2d;
        if target_width > max_dim || target_height > max_dim {
            return Err(RenderError::InvalidDimensions(format!(
                "{target_width}x{target_height} exceeds adapter max_texture_dimension_2d={max_dim}"
            )));
        }

        let unpadded_bytes_per_row = target_width.checked_mul(4).ok_or_else(|| {
            RenderError::InvalidDimensions(format!("width overflow: {target_width}"))
        })?;
        let required_len = (unpadded_bytes_per_row as usize)
            .checked_mul(target_height as usize)
            .ok_or_else(|| {
                RenderError::InvalidDimensions(format!(
                    "buffer size overflow: {target_width}x{target_height}"
                ))
            })?;

        if out_pixels.len() < required_len {
            return Err(RenderError::BufferTooSmall {
                required: required_len,
                actual: out_pixels.len(),
            });
        }

        self.ensure_targets(target_width, target_height);
        let project_duration_us = compute_project_duration_us(state);
        let project_name = state.name.as_str();

        // 1. Sort visible tracks ascending by zOrder (bottom -> top) with deterministic tie-breaker.
        let mut sorted_tracks: Vec<(usize, &wavestudio_core::Track)> = state
            .tracks
            .iter()
            .enumerate()
            .filter(|(_, t)| t.is_visible)
            .collect();
        sorted_tracks.sort_by_key(|&(orig_idx, t)| (t.z_order, orig_idx));

        // 2. Pre-upload any active media/text textures before opening the CommandEncoder.
        for &(_, track) in &sorted_tracks {
            let Some(clip) = track.clips.iter().find(|c| c.is_active_at(time_us)) else {
                continue;
            };
            match clip.clip_type {
                TrackType::Image | TrackType::Gif | TrackType::Video => {
                    if let Some(frame_ref) = media.resolve_clip_frame(clip, time_us) {
                        let _ = self.upload_or_get_media_texture(&clip.id, &frame_ref);
                    }
                }
                TrackType::Text => {
                    let clip_local_us = (time_us - clip.start_us).max(0);
                    if let Some(text_cfg) = evaluate_text_config(
                        clip,
                        clip_local_us,
                        time_us,
                        project_duration_us,
                        project_name,
                    ) {
                        let _ = self.text_rasterizer.get_or_rasterize(
                            &self.device,
                            &self.queue,
                            &text_cfg,
                            target_width,
                            target_height,
                        );
                    }
                }
                _ => {}
            }
        }

        // 3. Collect SpecificTrack effects per targeted track (strictly below the Effect track).
        let mut specific_effects_by_track: HashMap<&str, Vec<(&Clip, &EffectConfig, TimeUs)>> =
            HashMap::new();
        for &(_, track) in &sorted_tracks {
            if track.track_type != TrackType::Effect {
                continue;
            }
            let Some(clip) = track.clips.iter().find(|c| c.is_active_at(time_us)) else {
                continue;
            };
            let Some(effect_cfg) = clip.effect.as_ref() else {
                continue;
            };
            let fx_local_us = (time_us - clip.start_us).max(0);
            let targeting = effect_cfg.targeting();
            if targeting.mode == EffectTargetingMode::SpecificTrack {
                for target_id in &targeting.target_track_ids {
                    // Enforce Spec Section 10.2: only target tracks strictly below this Effect track.
                    let is_strictly_below = sorted_tracks
                        .iter()
                        .any(|&(_, cand)| cand.id == *target_id && cand.z_order < track.z_order);
                    if is_strictly_below {
                        specific_effects_by_track
                            .entry(target_id.as_str())
                            .or_default()
                            .push((clip, effect_cfg, fx_local_us));
                    }
                }
            }
        }

        let render_start = Instant::now();
        let targets = self.targets.as_ref().expect("targets initialized");
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ws_unified_compositor_encoder"),
            });

        // Step 1: Clear canvas_a to opaque black (0, 0, 0, 1).
        {
            let _clear = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("clear_canvas_a"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &targets.canvas_a_view,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Clear(wgpu::Color::BLACK),
                        store: wgpu::StoreOp::Store,
                    },
                })],
                depth_stencil_attachment: None,
                timestamp_writes: None,
                occlusion_query_set: None,
            });
        }

        let mut active_is_a = true;
        let frame_sig = audio_signals_at(audio, time_us);

        // Keep per-pass bind groups alive until encoder finishes.
        for &(_, track) in &sorted_tracks {
            let Some(clip) = track.clips.iter().find(|c| c.is_active_at(time_us)) else {
                continue;
            };

            if track.track_type == TrackType::Effect {
                let Some(effect_cfg) = clip.effect.as_ref() else {
                    continue;
                };
                if effect_cfg.targeting().mode == EffectTargetingMode::AllBelow {
                    let (src_view, dst_view) = if active_is_a {
                        (&targets.canvas_a_view, &targets.canvas_b_view)
                    } else {
                        (&targets.canvas_b_view, &targets.canvas_a_view)
                    };
                    let fx_local_us = (time_us - clip.start_us).max(0);
                    self.encode_effect_pass(
                        &mut encoder,
                        clip,
                        effect_cfg,
                        time_us,
                        fx_local_us,
                        frame_sig,
                        audio,
                        target_width,
                        target_height,
                        src_view,
                        dst_view,
                        false,
                    );
                    active_is_a = !active_is_a;
                }
                continue;
            }

            if track.track_type == TrackType::Audio {
                continue;
            }

            let cur_canvas_view = if active_is_a {
                &targets.canvas_a_view
            } else {
                &targets.canvas_b_view
            };

            let targeted_effects = specific_effects_by_track
                .get(track.id.as_str())
                .map(Vec::as_slice)
                .unwrap_or(&[]);

            if targeted_effects.is_empty() {
                self.encode_clip_pass(
                    &mut encoder,
                    clip,
                    time_us,
                    project_duration_us,
                    project_name,
                    audio,
                    target_width,
                    target_height,
                    cur_canvas_view,
                    &targets.scratch_a_view,
                );
            } else {
                // Render isolated track into transparent scratch_a, apply SpecificTrack effects
                // in ascending zOrder with alpha masking, then premultiplied-blend onto canvas.
                {
                    let _clear_scratch = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                        label: Some("clear_scratch_a"),
                        color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                            view: &targets.scratch_a_view,
                            resolve_target: None,
                            ops: wgpu::Operations {
                                load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                                store: wgpu::StoreOp::Store,
                            },
                        })],
                        depth_stencil_attachment: None,
                        timestamp_writes: None,
                        occlusion_query_set: None,
                    });
                }

                self.encode_clip_pass(
                    &mut encoder,
                    clip,
                    time_us,
                    project_duration_us,
                    project_name,
                    audio,
                    target_width,
                    target_height,
                    &targets.scratch_a_view,
                    &targets.scratch_b_view,
                );

                let mut scratch_is_a = true;
                for &(fx_clip, fx, fx_local_us) in targeted_effects {
                    let (src_view, dst_view) = if scratch_is_a {
                        (&targets.scratch_a_view, &targets.scratch_b_view)
                    } else {
                        (&targets.scratch_b_view, &targets.scratch_a_view)
                    };
                    self.encode_effect_pass(
                        &mut encoder,
                        fx_clip,
                        fx,
                        time_us,
                        fx_local_us,
                        frame_sig,
                        audio,
                        target_width,
                        target_height,
                        src_view,
                        dst_view,
                        true,
                    );
                    scratch_is_a = !scratch_is_a;
                }

                let final_scratch_view = if scratch_is_a {
                    &targets.scratch_a_view
                } else {
                    &targets.scratch_b_view
                };
                let (aff_a, aff_v) = affine_from_rect([0.0, 0.0, 1.0, 1.0]);
                self.encode_blit_pass(
                    &mut encoder,
                    final_scratch_view,
                    &self.nearest_sampler,
                    cur_canvas_view,
                    aff_a,
                    aff_v,
                    [0.0, 0.0, 1.0, 1.0],
                    1.0,
                    true,
                    None,
                );
            }
        }

        let final_rgba_tex = if active_is_a {
            &targets.canvas_a
        } else {
            &targets.canvas_b
        };
        let final_rgba_view = if active_is_a {
            &targets.canvas_a_view
        } else {
            &targets.canvas_b_view
        };

        if bgra_swizzle {
            let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("bgra_swizzle_bg"),
                layout: &self.bgra_bgl,
                entries: &[wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::TextureView(final_rgba_view),
                }],
            });
            let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("bgra_swizzle_pass"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &targets.canvas_bgra_view,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Clear(wgpu::Color::BLACK),
                        store: wgpu::StoreOp::Store,
                    },
                })],
                depth_stencil_attachment: None,
                timestamp_writes: None,
                occlusion_query_set: None,
            });
            pass.set_pipeline(&self.bgra_pipeline);
            pass.set_bind_group(0, &bg, &[]);
            pass.draw(0..3, 0..1);
        }

        let render_sub = self.queue.submit(std::iter::once(encoder.finish()));
        self.device
            .poll(wgpu::Maintain::WaitForSubmissionIndex(render_sub));
        let render_ms = render_start.elapsed().as_secs_f32() * 1000.0;

        // Staging readback
        let readback_start = Instant::now();
        let src_tex = if bgra_swizzle {
            &targets.canvas_bgra
        } else {
            final_rgba_tex
        };
        let mut copy_encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ws_readback_encoder"),
            });
        copy_encoder.copy_texture_to_buffer(
            wgpu::TexelCopyTextureInfo {
                texture: src_tex,
                mip_level: 0,
                origin: wgpu::Origin3d::ZERO,
                aspect: wgpu::TextureAspect::All,
            },
            wgpu::TexelCopyBufferInfo {
                buffer: &targets.staging_buffer,
                layout: wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(targets.padded_bytes_per_row),
                    rows_per_image: Some(target_height),
                },
            },
            wgpu::Extent3d {
                width: target_width,
                height: target_height,
                depth_or_array_layers: 1,
            },
        );
        self.queue.submit(std::iter::once(copy_encoder.finish()));

        let slice = targets.staging_buffer.slice(..);
        let (tx, rx) = std::sync::mpsc::channel();
        slice.map_async(wgpu::MapMode::Read, move |res| {
            let _ = tx.send(res);
        });
        self.device.poll(wgpu::Maintain::Wait);

        let map_res = rx
            .recv()
            .map_err(|e| RenderError::ReadbackFailed(format!("map channel closed: {e}")))?;
        if let Err(err) = map_res {
            return Err(RenderError::ReadbackFailed(format!(
                "map_async failed: {err}"
            )));
        }

        {
            let mapped = slice.get_mapped_range();
            let padded = targets.padded_bytes_per_row as usize;
            let unpadded = unpadded_bytes_per_row as usize;
            if padded == unpadded {
                out_pixels[..required_len].copy_from_slice(&mapped[..required_len]);
            } else {
                for row in 0..(target_height as usize) {
                    let src_start = row * padded;
                    let dst_start = row * unpadded;
                    out_pixels[dst_start..dst_start + unpadded]
                        .copy_from_slice(&mapped[src_start..src_start + unpadded]);
                }
            }
        }
        targets.staging_buffer.unmap();
        let readback_ms = readback_start.elapsed().as_secs_f32() * 1000.0;

        Ok(RenderTimings {
            render_ms,
            readback_ms,
        })
    }

    #[allow(clippy::too_many_arguments)]
    fn encode_blit_pass(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        src_view: &wgpu::TextureView,
        sampler: &wgpu::Sampler,
        dst_view: &wgpu::TextureView,
        affine_a: [f32; 4],
        affine_v: [f32; 2],
        uv_rect: [f32; 4],
        opacity: f32,
        premultiplied: bool,
        image_filter: Option<(&ImageFilterConfig, u32, u32)>,
    ) {
        let (filter_a, filter_b, hue_rad, corner_radius, tint_color, blend_mode) = match image_filter {
            Some((f, tex_w, tex_h)) => (
                [
                    f.brightness.clamp(-1.0, 1.0) as f32,
                    f.contrast.clamp(0.0, 3.0) as f32,
                    f.saturation.clamp(0.0, 3.0) as f32,
                    if f.circular_mask { 1.0 } else { 0.0 },
                ],
                [
                    f.blur_radius_px.clamp(0.0, 24.0) as f32,
                    1.0 / (tex_w.max(1) as f32),
                    1.0 / (tex_h.max(1) as f32),
                    if f.black_key_alpha { 1.0 } else { 0.0 },
                ],
                (f.hue_degrees.clamp(-180.0, 180.0).to_radians()) as f32,
                f.corner_radius.clamp(0.0, 0.5) as f32,
                parse_hex_rgba_f32(&f.tint_color),
                f.blend_mode,
            ),
            None => (
                [0.0, 1.0, 1.0, 0.0],
                [0.0, 0.0, 0.0, 0.0],
                0.0,
                0.0,
                [0.0, 0.0, 0.0, 0.0],
                EffectBlendMode::Normal,
            ),
        };
        let is_screen = !premultiplied && blend_mode == EffectBlendMode::Screen;
        let uniforms = BlitTransformUniforms {
            affine_a,
            affine_b: [affine_v[0], affine_v[1], hue_rad, corner_radius],
            uv_rect,
            params: [
                opacity,
                if premultiplied { 1.0 } else { 0.0 },
                if is_screen { 1.0 } else { 0.0 },
                0.0,
            ],
            filter_a,
            filter_b,
            tint_color,
        };
        let ubuf = create_uniform_buffer(&self.device, "blit_u", &uniforms);
        let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("blit_bg"),
            layout: &self.blit_bgl,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::TextureView(src_view),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::Sampler(sampler),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: ubuf.as_entire_binding(),
                },
            ],
        });

        let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
            label: Some("blit_transform_pass"),
            color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                view: dst_view,
                resolve_target: None,
                ops: wgpu::Operations {
                    load: wgpu::LoadOp::Load,
                    store: wgpu::StoreOp::Store,
                },
            })],
            depth_stencil_attachment: None,
            timestamp_writes: None,
            occlusion_query_set: None,
        });
        pass.set_pipeline(if premultiplied {
            &self.blit_premul_pipeline
        } else {
            match blend_mode {
                EffectBlendMode::Add => &self.blit_add_pipeline,
                EffectBlendMode::Screen => &self.blit_screen_pipeline,
                EffectBlendMode::Normal => &self.blit_straight_pipeline,
            }
        });
        pass.set_bind_group(0, &bg, &[]);
        pass.draw(0..6, 0..1);
    }

    #[allow(clippy::too_many_arguments)]
    fn encode_clip_pass(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        clip: &Clip,
        time_us: TimeUs,
        project_duration_us: TimeUs,
        project_name: &str,
        audio: &FrameAudioState,
        target_width: u32,
        target_height: u32,
        dst_view: &wgpu::TextureView,
        aux_scratch_view: &wgpu::TextureView,
    ) {
        let clip_local_us = (time_us - clip.start_us).max(0);
        let sig = audio_signals_at(audio, time_us);
        let tr = evaluate_clip_transform(clip, clip_local_us, sig);
        let opacity = tr.opacity as f32;
        if opacity <= 0.0001 {
            return;
        }

        match clip.clip_type {
            TrackType::Image | TrackType::Gif | TrackType::Video => {
                let is_solid_white = clip.asset_id.as_deref() == Some("__ws_solid_white__");
                let is_solid_black = clip.asset_id.as_deref() == Some("__ws_solid_black__");
                if is_solid_white || is_solid_black {
                    let fit = clip.fit_mode.unwrap_or(FitMode::Stretch);
                    let crop = clip.crop.unwrap_or_default();
                    let ((aff_a, aff_v), uv_rect) = compute_media_affine_and_uv(
                        target_width,
                        target_height,
                        target_width,
                        target_height,
                        &tr,
                        fit,
                        crop,
                    );
                    let mut eval_filter = evaluate_image_filter(clip, clip_local_us)
                        .unwrap_or_default();
                    if is_solid_black && eval_filter.tint_color == "#FFFFFF00" {
                        eval_filter.tint_color = "#000000FF".to_owned();
                    }
                    self.encode_blit_pass(
                        encoder,
                        &self.solid_white_view,
                        &self.nearest_sampler,
                        dst_view,
                        aff_a,
                        aff_v,
                        uv_rect,
                        opacity,
                        false,
                        Some((&eval_filter, 1, 1)),
                    );
                } else if let Some(entry) = self.media_textures.get(&clip.id) {
                    let fit = clip.fit_mode.unwrap_or(FitMode::Cover);
                    let crop = clip.crop.unwrap_or_default();
                    let ((aff_a, aff_v), uv_rect) = compute_media_affine_and_uv(
                        entry.width,
                        entry.height,
                        target_width,
                        target_height,
                        &tr,
                        fit,
                        crop,
                    );
                    let eval_filter = evaluate_image_filter(clip, clip_local_us);
                    self.encode_blit_pass(
                        encoder,
                        &entry.view,
                        &self.linear_sampler,
                        dst_view,
                        aff_a,
                        aff_v,
                        uv_rect,
                        opacity,
                        false,
                        eval_filter.as_ref().map(|f| (f, entry.width, entry.height)),
                    );
                }
            }
            TrackType::Text => {
                if let Some(text_cfg) = evaluate_text_config(
                    clip,
                    clip_local_us,
                    time_us,
                    project_duration_us,
                    project_name,
                ) {
                    if let Some(entry) =
                        self.lookup_cached_text(&text_cfg, target_width, target_height)
                    {
                        let tw = f64::from(target_width);
                        let th = f64::from(target_height);
                        let ew = f64::from(entry.width) * tr.scale_x;
                        let eh = f64::from(entry.height) * tr.scale_y;
                        let cx = tr.x * tw;
                        let cy = tr.y * th;
                        let ((aff_a, aff_v), sampler) = if tr.is_axis_aligned_uniform() {
                            let x0 = match text_cfg.alignment {
                                wavestudio_core::TextAlignment::Left => (cx as f32).round(),
                                wavestudio_core::TextAlignment::Right => ((cx - ew) as f32).round(),
                                wavestudio_core::TextAlignment::Center => {
                                    ((cx - ew * 0.5) as f32).round()
                                }
                            };
                            let y0 = ((cy - eh * 0.5) as f32).round();
                            let tw_f = target_width as f32;
                            let th_f = target_height as f32;
                            let dst_rect = [
                                x0 / tw_f,
                                y0 / th_f,
                                (x0 + ew as f32) / tw_f,
                                (y0 + eh as f32) / th_f,
                            ];
                            (affine_from_rect(dst_rect), &self.nearest_sampler)
                        } else {
                            let eff_anchor_x = if (tr.anchor_x - 0.5).abs() < 1e-6 {
                                match text_cfg.alignment {
                                    wavestudio_core::TextAlignment::Left => 0.0,
                                    wavestudio_core::TextAlignment::Right => 1.0,
                                    wavestudio_core::TextAlignment::Center => 0.5,
                                }
                            } else {
                                tr.anchor_x
                            };
                            let quad = compute_affine_quad(
                                ew,
                                eh,
                                target_width,
                                target_height,
                                cx,
                                cy,
                                eff_anchor_x,
                                tr.anchor_y,
                                tr.rotation_deg,
                                tr.skew_x_deg,
                                tr.skew_y_deg,
                            );
                            let use_linear = tr.rotation_deg.abs() > 1e-4
                                || tr.skew_x_deg.abs() > 1e-4
                                || tr.skew_y_deg.abs() > 1e-4;
                            (
                                quad,
                                if use_linear {
                                    &self.linear_sampler
                                } else {
                                    &self.nearest_sampler
                                },
                            )
                        };
                        self.encode_blit_pass(
                            encoder,
                            &entry.view,
                            sampler,
                            dst_view,
                            aff_a,
                            aff_v,
                            [0.0, 0.0, 1.0, 1.0],
                            opacity,
                            false,
                            None,
                        );
                    }
                }
            }
            TrackType::Visualizer => {
                if let Some(viz) = clip.visualizer.as_ref() {
                    if tr.is_axis_aligned_uniform() {
                        self.encode_visualizer_pass(
                            encoder,
                            clip,
                            viz,
                            tr.x,
                            tr.y,
                            tr.scale_x,
                            opacity,
                            clip_local_us,
                            sig,
                            audio,
                            target_width,
                            target_height,
                            dst_view,
                        );
                    } else {
                        // Render centered unrotated visualizer to transparent aux scratch,
                        // then blit premultiplied with full 2D affine transform (scaleXY/rot/skew/anchor).
                        {
                            let _clear_aux =
                                encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                                    label: Some("clear_viz_aux_scratch"),
                                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                                        view: aux_scratch_view,
                                        resolve_target: None,
                                        ops: wgpu::Operations {
                                            load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                                            store: wgpu::StoreOp::Store,
                                        },
                                    })],
                                    depth_stencil_attachment: None,
                                    timestamp_writes: None,
                                    occlusion_query_set: None,
                                });
                        }
                        self.encode_visualizer_pass(
                            encoder,
                            clip,
                            viz,
                            0.5,
                            0.5,
                            1.0,
                            1.0,
                            clip_local_us,
                            sig,
                            audio,
                            target_width,
                            target_height,
                            aux_scratch_view,
                        );
                        let (aff_a, aff_v) = compute_affine_quad(
                            f64::from(target_width) * tr.scale_x,
                            f64::from(target_height) * tr.scale_y,
                            target_width,
                            target_height,
                            tr.x * f64::from(target_width),
                            tr.y * f64::from(target_height),
                            tr.anchor_x,
                            tr.anchor_y,
                            tr.rotation_deg,
                            tr.skew_x_deg,
                            tr.skew_y_deg,
                        );
                        self.encode_blit_pass(
                            encoder,
                            aux_scratch_view,
                            &self.linear_sampler,
                            dst_view,
                            aff_a,
                            aff_v,
                            [0.0, 0.0, 1.0, 1.0],
                            opacity,
                            true,
                            None,
                        );
                    }
                }
            }
            TrackType::Audio | TrackType::Effect => {}
        }
    }

    fn lookup_cached_text(
        &self,
        cfg: &wavestudio_core::TextConfig,
        target_width: u32,
        target_height: u32,
    ) -> Option<&crate::text::CachedTextEntry> {
        self.text_rasterizer.get_cached(cfg, target_width, target_height)
    }

    #[allow(clippy::too_many_arguments)]
    fn encode_visualizer_pass(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        clip: &Clip,
        viz: &VisualizerConfig,
        pos_x: f64,
        pos_y: f64,
        scale_factor: f64,
        opacity: f32,
        clip_local_us: TimeUs,
        sig: AudioSignalSnapshot,
        audio: &FrameAudioState,
        target_width: u32,
        target_height: u32,
        dst_view: &wgpu::TextureView,
    ) {
        let short_edge = f64::from(target_width.min(target_height));
        let scale_factor = scale_factor.max(0.05);
        let short_scale = scale_by_short_edge(1.0, target_width, target_height);
        let primary_hex =
            clip.eval_color_prop("visualizer.primaryColor", clip_local_us, &viz.primary_color);
        let secondary_hex = clip.eval_color_prop(
            "visualizer.secondaryColor",
            clip_local_us,
            &viz.secondary_color,
        );
        let primary = parse_hex_rgba_f32(&primary_hex);
        let secondary = parse_hex_rgba_f32(&secondary_hex);
        let cx = pos_x as f32;
        let cy = pos_y as f32;
        let viz_size = clip.eval_float_prop("visualizer.size", clip_local_us, viz.size, None);
        let sensitivity = clip
            .eval_float_prop(
                "visualizer.sensitivity",
                clip_local_us,
                viz.sensitivity.base_value(),
                Some((&viz.sensitivity, sig)),
            )
            .max(0.0) as f32;
        let intensity = clip
            .eval_float_prop(
                "visualizer.intensity",
                clip_local_us,
                viz.intensity.base_value(),
                Some((&viz.intensity, sig)),
            )
            .max(0.0) as f32;
        let mirrored = clip.eval_bool_prop("visualizer.mirrored", clip_local_us, viz.mirrored);

        match viz.style {
            VisualizerStyle::Spectrum => {
                let region_h = (short_edge * viz_size.clamp(0.05, 1.5) * scale_factor) as f32;
                let region_w = (f64::from(target_width) * 0.82 * scale_factor)
                    .min(f64::from(target_width)) as f32;
                let uniforms = SpectrumUniforms {
                    canvas_and_pos: [target_width as f32, target_height as f32, cx, cy],
                    layout: [
                        region_w,
                        region_h,
                        viz.bar_count.clamp(1, 128) as f32,
                        (viz.bar_gap * short_scale) as f32,
                    ],
                    style_params: [
                        (viz.corner_radius * short_scale) as f32,
                        opacity,
                        ((if mirrored { 1u32 } else { 0u32 })
                            | (if viz.hollow { 2u32 } else { 0u32 })) as f32,
                        intensity,
                    ],
                    primary_color: primary,
                    secondary_color: secondary,
                    bars: resample_bars_for_visualizer(audio, viz, sensitivity, mirrored),
                };
                let ubuf = create_uniform_buffer(&self.device, "spectrum_u", &uniforms);
                let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("spectrum_bg"),
                    layout: &self.spectrum_bgl,
                    entries: &[wgpu::BindGroupEntry {
                        binding: 0,
                        resource: ubuf.as_entire_binding(),
                    }],
                });
                let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("visualizer_spectrum_pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: dst_view,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: None,
                    timestamp_writes: None,
                    occlusion_query_set: None,
                });
                pass.set_pipeline(&self.spectrum_pipeline);
                pass.set_bind_group(0, &bg, &[]);
                pass.draw(0..3, 0..1);
            }
            VisualizerStyle::Circle => {
                let base_r = short_edge * viz_size.clamp(0.05, 1.0) * 0.5 * scale_factor;
                let inner_r = viz
                    .radius
                    .map(|r| short_edge * r.clamp(0.02, 0.8) * scale_factor)
                    .unwrap_or(base_r * 0.65) as f32;
                let max_bar_len = (base_r * 0.65).max(8.0) as f32;
                let uniforms = CircleUniforms {
                    canvas_and_pos: [target_width as f32, target_height as f32, cx, cy],
                    layout: [
                        inner_r,
                        max_bar_len,
                        viz.bar_count.clamp(4, 128) as f32,
                        (viz.bar_thickness * short_scale).max(1.5) as f32,
                    ],
                    style_params: [
                        opacity,
                        if mirrored { 1.0 } else { 0.0 },
                        intensity,
                        (2.5 * short_scale).max(1.5) as f32,
                    ],
                    primary_color: primary,
                    secondary_color: secondary,
                    bars: resample_bars_for_visualizer(audio, viz, sensitivity, mirrored),
                };
                let ubuf = create_uniform_buffer(&self.device, "circle_u", &uniforms);
                let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("circle_bg"),
                    layout: &self.circle_bgl,
                    entries: &[wgpu::BindGroupEntry {
                        binding: 0,
                        resource: ubuf.as_entire_binding(),
                    }],
                });
                let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("visualizer_circle_pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: dst_view,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: None,
                    timestamp_writes: None,
                    occlusion_query_set: None,
                });
                pass.set_pipeline(&self.circle_pipeline);
                pass.set_bind_group(0, &bg, &[]);
                pass.draw(0..3, 0..1);
            }
            VisualizerStyle::Waveform => {
                let use_spectrum_curve =
                    viz.linear_frequency || viz.frequency_max_hz < 15_500.0 || viz.smoothing >= 0.65;
                let region_h = (short_edge
                    * viz_size.clamp(0.05, 1.5)
                    * if use_spectrum_curve {
                        scale_factor.min(1.0)
                    } else {
                        scale_factor
                    }) as f32;
                let width_ratio = if use_spectrum_curve { 1.0 } else { 0.88 };
                let region_w = (f64::from(target_width) * width_ratio * scale_factor)
                    .min(f64::from(target_width) * 1.45) as f32;
                let line_thick = (viz.line_thickness.unwrap_or(2.6) * short_scale).max(1.5) as f32;
                let amplitude = viz.amplitude.unwrap_or(1.0).max(0.1) as f32;
                let (sample_count, packed_samples) = if use_spectrum_curve {
                    (
                        viz.bar_count.clamp(16, 128) as f32,
                        resample_bars_for_visualizer(audio, viz, sensitivity, mirrored),
                    )
                } else {
                    (128.0f32, pack_128_floats(&audio.waveform_samples))
                };
                let uniforms = WaveformUniforms {
                    canvas_and_pos: [target_width as f32, target_height as f32, cx, cy],
                    layout: [region_w, region_h, line_thick, amplitude],
                    style_params: [
                        opacity,
                        ((if mirrored { 1u32 } else { 0u32 })
                            | (if viz.filled { 2u32 } else { 0u32 })) as f32,
                        sample_count,
                        intensity,
                    ],
                    primary_color: primary,
                    secondary_color: secondary,
                    samples: packed_samples,
                };
                let ubuf = create_uniform_buffer(&self.device, "waveform_u", &uniforms);
                let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("waveform_bg"),
                    layout: &self.waveform_bgl,
                    entries: &[wgpu::BindGroupEntry {
                        binding: 0,
                        resource: ubuf.as_entire_binding(),
                    }],
                });
                let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("visualizer_waveform_pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: dst_view,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: None,
                    timestamp_writes: None,
                    occlusion_query_set: None,
                });
                pass.set_pipeline(&self.waveform_pipeline);
                pass.set_bind_group(0, &bg, &[]);
                pass.draw(0..3, 0..1);
            }
            VisualizerStyle::Particles => {
                let uniforms = ParticleUniforms {
                    canvas_and_pos: [target_width as f32, target_height as f32, cx, cy],
                    sim: [
                        (clip_local_us as f64 * 1e-6) as f32,
                        audio.band_level(viz.frequency_band) * sensitivity,
                        viz.bar_count.clamp(8, 96) as f32,
                        (viz.bar_thickness.max(2.0) * 1.8 * short_scale) as f32,
                    ],
                    style: [
                        opacity,
                        intensity,
                        (viz_size.clamp(0.15, 1.5) * scale_factor) as f32,
                        0.0,
                    ],
                    primary_color: primary,
                    secondary_color: secondary,
                };
                let ubuf = create_uniform_buffer(&self.device, "particles_u", &uniforms);
                let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("particles_bg"),
                    layout: &self.particles_bgl,
                    entries: &[wgpu::BindGroupEntry {
                        binding: 0,
                        resource: ubuf.as_entire_binding(),
                    }],
                });
                let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("visualizer_particles_pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: dst_view,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: None,
                    timestamp_writes: None,
                    occlusion_query_set: None,
                });
                pass.set_pipeline(&self.particles_pipeline);
                pass.set_bind_group(0, &bg, &[]);
                pass.draw(0..3, 0..1);
            }
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn encode_effect_pass(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        clip: &Clip,
        effect: &EffectConfig,
        time_us: TimeUs,
        clip_local_us: TimeUs,
        sig: AudioSignalSnapshot,
        audio: &FrameAudioState,
        target_width: u32,
        target_height: u32,
        src_view: &wgpu::TextureView,
        dst_view: &wgpu::TextureView,
        is_specific_track: bool,
    ) {
        let clear_color = if is_specific_track {
            wgpu::Color::TRANSPARENT
        } else {
            wgpu::Color::BLACK
        };

        match effect {
            EffectConfig::BassPulse { .. } => {
                let (pulse_scale, bass_energy) =
                    evaluate_bass_pulse_for_clip(clip, effect, clip_local_us, sig, audio);
                let uniforms = BassPulseUniforms {
                    pulse_scale,
                    bass_energy,
                    preserve_alpha: if is_specific_track { 1.0 } else { 0.0 },
                    _pad0: 0.0,
                };
                let ubuf = create_uniform_buffer(&self.device, "bass_pulse_u", &uniforms);
                let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("bass_pulse_bg"),
                    layout: &self.bass_pulse_bgl,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::TextureView(src_view),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::Sampler(&self.linear_sampler),
                        },
                        wgpu::BindGroupEntry {
                            binding: 2,
                            resource: ubuf.as_entire_binding(),
                        },
                    ],
                });

                let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("effect_bass_pulse_pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: dst_view,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Clear(clear_color),
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: None,
                    timestamp_writes: None,
                    occlusion_query_set: None,
                });
                pass.set_pipeline(&self.bass_pulse_pipeline);
                pass.set_bind_group(0, &bg, &[]);
                pass.draw(0..3, 0..1);
            }
            EffectConfig::BeatFlash { .. } => {
                let (flash_alpha, flash_color, blend_mode) = evaluate_beat_flash_for_clip(
                    clip,
                    effect,
                    time_us,
                    clip_local_us,
                    sig,
                    audio,
                );
                let mode_f32 = match blend_mode {
                    EffectBlendMode::Add => 0.0,
                    EffectBlendMode::Screen => 1.0,
                    EffectBlendMode::Normal => 2.0,
                };
                let uniforms = BeatFlashUniforms {
                    color: flash_color,
                    params: [
                        flash_alpha,
                        mode_f32,
                        if is_specific_track { 1.0 } else { 0.0 },
                        0.0,
                    ],
                };
                let ubuf = create_uniform_buffer(&self.device, "beat_flash_u", &uniforms);
                let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("beat_flash_bg"),
                    layout: &self.beat_flash_bgl,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::TextureView(src_view),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: ubuf.as_entire_binding(),
                        },
                    ],
                });

                let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("effect_beat_flash_pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: dst_view,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Clear(clear_color),
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: None,
                    timestamp_writes: None,
                    occlusion_query_set: None,
                });
                pass.set_pipeline(&self.beat_flash_pipeline);
                pass.set_bind_group(0, &bg, &[]);
                pass.draw(0..3, 0..1);
            }
            EffectConfig::Glow {
                intensity,
                radius_px,
                threshold,
                ..
            } => {
                let eval_intensity = clip
                    .eval_float_prop(
                        "effect.glow.intensity",
                        clip_local_us,
                        intensity.base_value(),
                        Some((intensity, sig)),
                    )
                    .clamp(0.0, 3.0) as f32;
                let eval_radius = clip
                    .eval_float_prop("effect.glow.radius", clip_local_us, *radius_px, None)
                    .clamp(1.0, 32.0) as f32;
                let eval_threshold = clip
                    .eval_float_prop("effect.glow.threshold", clip_local_us, *threshold, None)
                    .clamp(0.0, 0.99) as f32;
                let uniforms = PostFxUniforms {
                    params: [0.0, eval_intensity, eval_radius, eval_threshold],
                    info: [
                        target_width as f32,
                        target_height as f32,
                        if is_specific_track { 1.0 } else { 0.0 },
                        0.0,
                    ],
                };
                let ubuf = create_uniform_buffer(&self.device, "post_fx_glow_u", &uniforms);
                let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("post_fx_glow_bg"),
                    layout: &self.bass_pulse_bgl,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::TextureView(src_view),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::Sampler(&self.linear_sampler),
                        },
                        wgpu::BindGroupEntry {
                            binding: 2,
                            resource: ubuf.as_entire_binding(),
                        },
                    ],
                });
                let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("effect_glow_pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: dst_view,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Clear(clear_color),
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: None,
                    timestamp_writes: None,
                    occlusion_query_set: None,
                });
                pass.set_pipeline(&self.post_fx_pipeline);
                pass.set_bind_group(0, &bg, &[]);
                pass.draw(0..3, 0..1);
            }
            EffectConfig::Vignette {
                intensity,
                softness,
                ..
            } => {
                let eval_intensity = clip
                    .eval_float_prop(
                        "effect.vignette.intensity",
                        clip_local_us,
                        intensity.base_value(),
                        Some((intensity, sig)),
                    )
                    .clamp(0.0, 1.0) as f32;
                let eval_softness = clip
                    .eval_float_prop("effect.vignette.softness", clip_local_us, *softness, None)
                    .clamp(0.05, 1.0) as f32;
                let uniforms = PostFxUniforms {
                    params: [1.0, eval_intensity, eval_softness, 0.0],
                    info: [
                        target_width as f32,
                        target_height as f32,
                        if is_specific_track { 1.0 } else { 0.0 },
                        0.0,
                    ],
                };
                let ubuf = create_uniform_buffer(&self.device, "post_fx_vignette_u", &uniforms);
                let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("post_fx_vignette_bg"),
                    layout: &self.bass_pulse_bgl,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 0,
                            resource: wgpu::BindingResource::TextureView(src_view),
                        },
                        wgpu::BindGroupEntry {
                            binding: 1,
                            resource: wgpu::BindingResource::Sampler(&self.linear_sampler),
                        },
                        wgpu::BindGroupEntry {
                            binding: 2,
                            resource: ubuf.as_entire_binding(),
                        },
                    ],
                });
                let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("effect_vignette_pass"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: dst_view,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Clear(clear_color),
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: None,
                    timestamp_writes: None,
                    occlusion_query_set: None,
                });
                pass.set_pipeline(&self.post_fx_pipeline);
                pass.set_bind_group(0, &bg, &[]);
                pass.draw(0..3, 0..1);
            }
        }
    }
}

fn create_single_uniform_bgl(device: &wgpu::Device, label: &str) -> wgpu::BindGroupLayout {
    device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
        label: Some(label),
        entries: &[wgpu::BindGroupLayoutEntry {
            binding: 0,
            visibility: wgpu::ShaderStages::FRAGMENT,
            ty: wgpu::BindingType::Buffer {
                ty: wgpu::BufferBindingType::Uniform,
                has_dynamic_offset: false,
                min_binding_size: None,
            },
            count: None,
        }],
    })
}

fn create_pipeline(
    device: &wgpu::Device,
    label: &str,
    bind_group_layout: &wgpu::BindGroupLayout,
    shader: &wgpu::ShaderModule,
    blend: Option<wgpu::BlendState>,
) -> wgpu::RenderPipeline {
    let layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
        label: Some(&format!("{label}_layout")),
        bind_group_layouts: &[bind_group_layout],
        push_constant_ranges: &[],
    });

    device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
        label: Some(label),
        layout: Some(&layout),
        vertex: wgpu::VertexState {
            module: shader,
            entry_point: Some("vs_main"),
            buffers: &[],
            compilation_options: wgpu::PipelineCompilationOptions::default(),
        },
        fragment: Some(wgpu::FragmentState {
            module: shader,
            entry_point: Some("fs_main"),
            targets: &[Some(wgpu::ColorTargetState {
                format: wgpu::TextureFormat::Rgba8Unorm,
                blend,
                write_mask: wgpu::ColorWrites::ALL,
            })],
            compilation_options: wgpu::PipelineCompilationOptions::default(),
        }),
        primitive: wgpu::PrimitiveState::default(),
        depth_stencil: None,
        multisample: wgpu::MultisampleState::default(),
        multiview: None,
        cache: None,
    })
}
