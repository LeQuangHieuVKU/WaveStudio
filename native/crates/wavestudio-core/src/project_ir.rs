use serde::{Deserialize, Deserializer, Serialize};

use crate::animation::{AnimationEvaluator, ClipAnimation};
use crate::error::EngineError;
use crate::time::{compute_source_time_us, EndBehavior, FitMode, TimeUs};

pub const CURRENT_SCHEMA_VERSION: u32 = 2;

fn default_true() -> bool {
    true
}

fn default_one_f64() -> f64 {
    1.0
}

fn default_half_f64() -> f64 {
    0.5
}

fn default_tint_color() -> String {
    "#FFFFFF00".to_owned()
}

fn default_center_coord() -> ModulatedFloat {
    ModulatedFloat::constant(0.5)
}

fn default_one_mod() -> ModulatedFloat {
    ModulatedFloat::constant(1.0)
}

fn default_max_scale_mod() -> ModulatedFloat {
    ModulatedFloat::constant(1.08)
}

fn default_flash_intensity_mod() -> ModulatedFloat {
    ModulatedFloat::constant(0.35)
}

fn default_project_audio() -> String {
    "ProjectAudio".to_owned()
}

fn default_white() -> String {
    "#FFFFFF".to_owned()
}

fn default_accent() -> String {
    "#3B82F6".to_owned()
}

fn default_font_family() -> String {
    "Segoe UI".to_owned()
}

fn default_font_size() -> f64 {
    42.0
}

fn default_viz_size() -> f64 {
    0.42
}

fn default_bar_count() -> u32 {
    64
}

fn default_bar_thickness() -> f64 {
    4.0
}

fn default_bar_gap() -> f64 {
    2.0
}

fn default_corner_radius() -> f64 {
    2.0
}

fn default_freq_min() -> f64 {
    30.0
}

fn default_freq_max() -> f64 {
    12000.0
}

fn default_smoothing() -> f64 {
    0.35
}

fn default_bass_band() -> FrequencyBand {
    FrequencyBand::Bass
}

fn default_attack_ms() -> f64 {
    20.0
}

fn default_release_ms() -> f64 {
    180.0
}

fn default_beat_sensitivity() -> f64 {
    0.65
}

fn default_flash_duration_ms() -> f64 {
    140.0
}

fn default_fade_out_ms() -> f64 {
    120.0
}

fn null_to_default<'de, D, T>(deserializer: D) -> Result<T, D::Error>
where
    D: Deserializer<'de>,
    T: Default + Deserialize<'de>,
{
    Ok(Option::<T>::deserialize(deserializer)?.unwrap_or_default())
}

fn null_to_one_f64<'de, D>(deserializer: D) -> Result<f64, D::Error>
where
    D: Deserializer<'de>,
{
    Ok(Option::<f64>::deserialize(deserializer)?.unwrap_or(1.0))
}

fn null_to_half_f64<'de, D>(deserializer: D) -> Result<f64, D::Error>
where
    D: Deserializer<'de>,
{
    Ok(Option::<f64>::deserialize(deserializer)?.unwrap_or(0.5))
}

fn null_to_tint_color<'de, D>(deserializer: D) -> Result<String, D::Error>
where
    D: Deserializer<'de>,
{
    Ok(Option::<String>::deserialize(deserializer)?.unwrap_or_else(default_tint_color))
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum AspectPreset {
    #[default]
    Landscape16x9,
    Portrait9x16,
    Square1x1,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CanvasConfig {
    #[serde(default)]
    pub aspect_preset: AspectPreset,
    pub width: u32,
    pub height: u32,
    pub fps: u32,
}

impl Default for CanvasConfig {
    fn default() -> Self {
        Self {
            aspect_preset: AspectPreset::Landscape16x9,
            width: 1920,
            height: 1080,
            fps: 60,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WorkArea {
    pub start_us: TimeUs,
    pub end_us: TimeUs,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum AssetType {
    Audio,
    Image,
    Gif,
    Video,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum PathMode {
    #[default]
    Absolute,
    Relative,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MediaAsset {
    pub id: String,
    #[serde(rename = "type")]
    pub asset_type: AssetType,
    #[serde(default)]
    pub display_name: String,
    pub path: String,
    #[serde(default)]
    pub path_mode: PathMode,
    #[serde(default)]
    pub duration_us: Option<TimeUs>,
    #[serde(default)]
    pub width: Option<u32>,
    #[serde(default)]
    pub height: Option<u32>,
    #[serde(default)]
    pub file_size_bytes: Option<u64>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum TrackType {
    Audio,
    Image,
    Gif,
    Video,
    Visualizer,
    Effect,
    Text,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum TimingBehavior {
    #[default]
    FixedDuration,
    FullTrack,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ModulationEntry {
    pub source: String,
    pub amount: f64,
    #[serde(default)]
    pub min: Option<f64>,
    #[serde(default)]
    pub max: Option<f64>,
    #[serde(default)]
    pub smoothing: Option<f64>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct KeyframeEntry {
    pub time_us: TimeUs,
    pub value: f64,
    #[serde(default)]
    pub easing: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ModulatedFloat {
    pub value: f64,
    #[serde(default, deserialize_with = "null_to_default")]
    pub modulations: Vec<ModulationEntry>,
    #[serde(default, deserialize_with = "null_to_default")]
    pub keyframes: Vec<KeyframeEntry>,
}

#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct AudioSignalSnapshot {
    pub bass: f64,
    pub mid: f64,
    pub treble: f64,
    pub beat_pulse: f64,
}

impl ModulatedFloat {
    pub fn constant(value: f64) -> Self {
        Self {
            value,
            modulations: Vec::new(),
            keyframes: Vec::new(),
        }
    }

    pub fn base_value(&self) -> f64 {
        self.value
    }

    /// Applies audio-reactive `modulations` onto a base/keyframed value deterministically.
    pub fn apply_modulations(&self, base_value: f64, audio: AudioSignalSnapshot) -> f64 {
        let mut out = base_value;
        for m in &self.modulations {
            let sig = match m.source.as_str() {
                "AudioBass" | "Bass" => audio.bass,
                "AudioMid" | "Mid" => audio.mid,
                "AudioTreble" | "Treble" => audio.treble,
                "FullSpectrum" => (audio.bass + audio.mid + audio.treble) / 3.0,
                "Beat" => audio.beat_pulse,
                _ => 0.0,
            };
            out += sig * m.amount;
            if let (Some(lo), Some(hi)) = (m.min, m.max) {
                if lo <= hi {
                    out = out.clamp(lo, hi);
                }
            }
        }
        out
    }

    /// Evaluates keyframed value plus any audio-reactive `modulations` deterministically
    /// so Preview(T) == Export(T) for universal audio-bound numeric properties.
    pub fn evaluate_modulated(&self, clip_local_us: TimeUs, audio: AudioSignalSnapshot) -> f64 {
        let base = self.evaluate_at(clip_local_us);
        self.apply_modulations(base, audio)
    }

    /// Evaluates this parameter at `clip_local_us` using sorted keyframes and cubic easing.
    /// Falls back to `self.value` when `keyframes` is empty.
    pub fn evaluate_at(&self, clip_local_us: TimeUs) -> f64 {
        if self.keyframes.is_empty() {
            return self.value;
        }
        if self.keyframes.len() == 1 {
            return self.keyframes[0].value;
        }

        // ponytail: keyframes are typically <32 per clip; small stack-friendly sort avoids maintaining invariants on deserialize
        let mut sorted: Vec<&KeyframeEntry> = self.keyframes.iter().collect();
        sorted.sort_by_key(|k| k.time_us);

        if clip_local_us <= sorted[0].time_us {
            return sorted[0].value;
        }
        let last = sorted[sorted.len() - 1];
        if clip_local_us >= last.time_us {
            return last.value;
        }

        let idx = sorted.partition_point(|k| k.time_us <= clip_local_us);
        let a = sorted[idx - 1];
        let b = sorted[idx];
        let span = (b.time_us - a.time_us) as f64;
        if span <= 0.0 {
            return b.value;
        }
        let t = ((clip_local_us - a.time_us) as f64 / span).clamp(0.0, 1.0);
        let eased = apply_easing(t, b.easing.as_deref().or(a.easing.as_deref()));
        a.value + (b.value - a.value) * eased
    }
}

fn apply_easing(t: f64, easing: Option<&str>) -> f64 {
    match easing.unwrap_or("EaseInOut") {
        "Linear" => t,
        "EaseIn" => t * t * t,
        "EaseOut" => {
            let inv = 1.0 - t;
            1.0 - inv * inv * inv
        }
        _ => {
            // Cubic EaseInOut
            if t < 0.5 {
                4.0 * t * t * t
            } else {
                let inv = -2.0 * t + 2.0;
                1.0 - (inv * inv * inv) / 2.0
            }
        }
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Transform {
    #[serde(default = "default_center_coord")]
    pub x: ModulatedFloat,
    #[serde(default = "default_center_coord")]
    pub y: ModulatedFloat,
    #[serde(default = "default_one_mod")]
    pub scale: ModulatedFloat,
    #[serde(default)]
    pub scale_y: Option<ModulatedFloat>,
    #[serde(default, deserialize_with = "null_to_default")]
    pub rotation: ModulatedFloat,
    #[serde(default = "default_half_f64", deserialize_with = "null_to_half_f64")]
    pub anchor_x: f64,
    #[serde(default = "default_half_f64", deserialize_with = "null_to_half_f64")]
    pub anchor_y: f64,
    #[serde(default, deserialize_with = "null_to_default")]
    pub skew_x: f64,
    #[serde(default, deserialize_with = "null_to_default")]
    pub skew_y: f64,
    #[serde(default = "default_one_mod")]
    pub opacity: ModulatedFloat,
}

impl Default for Transform {
    fn default() -> Self {
        Self {
            x: default_center_coord(),
            y: default_center_coord(),
            scale: default_one_mod(),
            scale_y: None,
            rotation: ModulatedFloat::constant(0.0),
            anchor_x: 0.5,
            anchor_y: 0.5,
            skew_x: 0.0,
            skew_y: 0.0,
            opacity: default_one_mod(),
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Crop {
    #[serde(default)]
    pub top: f64,
    #[serde(default)]
    pub right: f64,
    #[serde(default)]
    pub bottom: f64,
    #[serde(default)]
    pub left: f64,
}

#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct VideoAudioConfig {
    #[serde(default)]
    pub enabled: bool,
    #[serde(default = "default_one_f64", deserialize_with = "null_to_one_f64")]
    pub volume: f64,
    #[serde(default)]
    pub include_in_analysis_mix: bool,
}

impl Default for VideoAudioConfig {
    fn default() -> Self {
        Self {
            enabled: false,
            volume: 1.0,
            include_in_analysis_mix: false,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum VisualizerStyle {
    #[default]
    Circle,
    Spectrum,
    Waveform,
    Particles,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum FrequencyBand {
    Bass,
    Mid,
    Treble,
    #[default]
    FullSpectrum,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct VisualizerConfig {
    #[serde(default)]
    pub style: VisualizerStyle,
    #[serde(default = "default_white")]
    pub primary_color: String,
    #[serde(default = "default_accent")]
    pub secondary_color: String,
    #[serde(default = "default_viz_size")]
    pub size: f64,
    #[serde(default = "default_bar_count")]
    pub bar_count: u32,
    #[serde(default = "default_bar_thickness")]
    pub bar_thickness: f64,
    #[serde(default = "default_bar_gap")]
    pub bar_gap: f64,
    #[serde(default = "default_corner_radius")]
    pub corner_radius: f64,
    #[serde(default)]
    pub mirrored: bool,
    #[serde(default)]
    pub flip_input: bool,
    #[serde(default)]
    pub linear_frequency: bool,
    #[serde(default)]
    pub hollow: bool,
    #[serde(default)]
    pub filled: bool,
    #[serde(default)]
    pub radius: Option<f64>,
    #[serde(default)]
    pub baseline: Option<f64>,
    #[serde(default)]
    pub line_thickness: Option<f64>,
    #[serde(default)]
    pub amplitude: Option<f64>,
    #[serde(default = "default_project_audio")]
    pub audio_source: String,
    #[serde(default)]
    pub frequency_band: FrequencyBand,
    #[serde(default = "default_freq_min")]
    pub frequency_min_hz: f64,
    #[serde(default = "default_freq_max")]
    pub frequency_max_hz: f64,
    #[serde(default = "default_one_mod")]
    pub sensitivity: ModulatedFloat,
    #[serde(default = "default_smoothing")]
    pub smoothing: f64,
    #[serde(default = "default_one_mod")]
    pub intensity: ModulatedFloat,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum EffectTargetingMode {
    #[default]
    AllBelow,
    SpecificTrack,
}

#[derive(Debug, Clone, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct EffectTargeting {
    #[serde(default)]
    pub mode: EffectTargetingMode,
    #[serde(default, deserialize_with = "null_to_default")]
    pub target_track_ids: Vec<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum FadeOutCurve {
    Linear,
    #[default]
    EaseOut,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum EffectBlendMode {
    #[default]
    Add,
    Screen,
    Normal,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(tag = "kind")]
pub enum EffectConfig {
    #[serde(rename_all = "camelCase")]
    BassPulse {
        #[serde(default)]
        targeting: EffectTargeting,
        #[serde(default = "default_project_audio")]
        audio_source: String,
        #[serde(default = "default_bass_band")]
        frequency_band: FrequencyBand,
        #[serde(default = "default_one_mod")]
        sensitivity: ModulatedFloat,
        #[serde(default = "default_one_mod")]
        intensity: ModulatedFloat,
        #[serde(default = "default_one_mod")]
        min_scale: ModulatedFloat,
        #[serde(default = "default_max_scale_mod")]
        max_scale: ModulatedFloat,
        #[serde(default = "default_attack_ms")]
        attack_ms: f64,
        #[serde(default = "default_release_ms")]
        release_ms: f64,
        #[serde(default = "default_smoothing")]
        smoothing: f64,
    },
    #[serde(rename_all = "camelCase")]
    BeatFlash {
        #[serde(default)]
        targeting: EffectTargeting,
        #[serde(default = "default_project_audio")]
        audio_source: String,
        #[serde(default = "default_beat_sensitivity")]
        beat_sensitivity: f64,
        #[serde(default = "default_flash_duration_ms")]
        flash_duration_ms: f64,
        #[serde(default = "default_flash_intensity_mod")]
        flash_intensity: ModulatedFloat,
        #[serde(default = "default_fade_out_ms")]
        fade_out_ms: f64,
        #[serde(default)]
        fade_out_curve: FadeOutCurve,
        #[serde(default = "default_white")]
        color: String,
        #[serde(default)]
        blend_mode: EffectBlendMode,
    },
    #[serde(rename_all = "camelCase")]
    Glow {
        #[serde(default)]
        targeting: EffectTargeting,
        #[serde(default = "default_one_mod")]
        intensity: ModulatedFloat,
        #[serde(default = "default_glow_radius")]
        radius_px: f64,
        #[serde(default = "default_glow_threshold")]
        threshold: f64,
    },
    #[serde(rename_all = "camelCase")]
    Vignette {
        #[serde(default)]
        targeting: EffectTargeting,
        #[serde(default = "default_vignette_intensity")]
        intensity: ModulatedFloat,
        #[serde(default = "default_vignette_softness")]
        softness: f64,
    },
}

fn default_glow_radius() -> f64 {
    6.0
}

fn default_glow_threshold() -> f64 {
    0.35
}

fn default_vignette_intensity() -> ModulatedFloat {
    ModulatedFloat::constant(0.55)
}

fn default_vignette_softness() -> f64 {
    0.55
}

impl EffectConfig {
    pub fn targeting(&self) -> &EffectTargeting {
        match self {
            EffectConfig::BassPulse { targeting, .. }
            | EffectConfig::BeatFlash { targeting, .. }
            | EffectConfig::Glow { targeting, .. }
            | EffectConfig::Vignette { targeting, .. } => targeting,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum TextWeight {
    #[default]
    Regular,
    Medium,
    SemiBold,
    Bold,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum TextAlignment {
    Left,
    #[default]
    Center,
    Right,
}

fn default_black() -> String {
    "#000000".to_owned()
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TextConfig {
    #[serde(default)]
    pub content: String,
    #[serde(default = "default_font_family")]
    pub font_family: String,
    #[serde(default = "default_font_size")]
    pub font_size: f64,
    #[serde(default)]
    pub font_weight: TextWeight,
    #[serde(default)]
    pub is_italic: bool,
    #[serde(default)]
    pub uppercase: bool,
    #[serde(default)]
    pub alignment: TextAlignment,
    #[serde(default = "default_white")]
    pub color: String,
    #[serde(default)]
    pub stroke_width_px: f64,
    #[serde(default = "default_black")]
    pub stroke_color: String,
    #[serde(default)]
    pub shadow_enabled: bool,
    #[serde(default = "default_black")]
    pub shadow_color: String,
}

fn default_blend_normal() -> EffectBlendMode {
    EffectBlendMode::Normal
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ImageFilterConfig {
    #[serde(default)]
    pub brightness: f64,
    #[serde(default = "default_one_f64", deserialize_with = "null_to_one_f64")]
    pub contrast: f64,
    #[serde(default = "default_one_f64", deserialize_with = "null_to_one_f64")]
    pub saturation: f64,
    #[serde(default)]
    pub blur_radius_px: f64,
    #[serde(default)]
    pub circular_mask: bool,
    #[serde(default)]
    pub corner_radius: f64,
    #[serde(default)]
    pub black_key_alpha: bool,
    #[serde(default = "default_blend_normal")]
    pub blend_mode: EffectBlendMode,
    #[serde(default, deserialize_with = "null_to_default")]
    pub hue_degrees: f64,
    #[serde(default = "default_tint_color", deserialize_with = "null_to_tint_color")]
    pub tint_color: String,
}

impl Default for ImageFilterConfig {
    fn default() -> Self {
        Self {
            brightness: 0.0,
            contrast: 1.0,
            saturation: 1.0,
            blur_radius_px: 0.0,
            circular_mask: false,
            corner_radius: 0.0,
            black_key_alpha: false,
            blend_mode: EffectBlendMode::Normal,
            hue_degrees: 0.0,
            tint_color: default_tint_color(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Clip {
    pub id: String,
    #[serde(default)]
    pub name: String,
    #[serde(rename = "type")]
    pub clip_type: TrackType,
    #[serde(default)]
    pub asset_id: Option<String>,
    #[serde(default = "default_true")]
    pub enabled: bool,
    pub start_us: TimeUs,
    pub duration_us: TimeUs,
    #[serde(default)]
    pub source_in_us: TimeUs,
    #[serde(default)]
    pub source_out_us: TimeUs,
    #[serde(default)]
    pub timing_behavior: TimingBehavior,
    #[serde(default)]
    pub end_behavior: EndBehavior,
    #[serde(default)]
    pub fit_mode: Option<FitMode>,
    #[serde(default)]
    pub crop: Option<Crop>,
    #[serde(default = "default_one_f64", deserialize_with = "null_to_one_f64")]
    pub playback_speed: f64,
    #[serde(default = "default_one_f64", deserialize_with = "null_to_one_f64")]
    pub volume: f64,
    #[serde(default)]
    pub video_audio: Option<VideoAudioConfig>,
    #[serde(default)]
    pub transform: Option<Transform>,
    #[serde(default)]
    pub visualizer: Option<VisualizerConfig>,
    #[serde(default)]
    pub effect: Option<EffectConfig>,
    #[serde(default)]
    pub text: Option<TextConfig>,
    #[serde(default)]
    pub image_filter: Option<ImageFilterConfig>,
    #[serde(default)]
    pub animation: Option<ClipAnimation>,
}

impl Clip {
    pub fn end_us(&self) -> TimeUs {
        self.start_us.saturating_add(self.duration_us)
    }

    pub fn is_active_at(&self, time_us: TimeUs) -> bool {
        self.enabled && self.duration_us > 0 && time_us >= self.start_us && time_us < self.end_us()
    }

    pub fn source_time_at(&self, time_us: TimeUs) -> Option<TimeUs> {
        if !self.enabled {
            return None;
        }
        compute_source_time_us(
            time_us,
            self.start_us,
            self.duration_us,
            self.source_in_us,
            self.source_out_us,
            self.playback_speed,
            self.end_behavior,
        )
    }

    pub fn has_animation_track_prefix(&self, prefix: &str) -> bool {
        self.animation
            .as_ref()
            .is_some_and(|a| a.has_prefix(prefix))
    }

    /// Deterministic composition order:
    /// Static Base -> `ClipAnimation` track (or legacy `ModulatedFloat.keyframes`) -> Audio-Reactive `ModulatedFloat.modulations`.
    pub fn eval_float_prop(
        &self,
        prop_id: &str,
        clip_local_us: TimeUs,
        fallback: f64,
        audio_mods: Option<(&ModulatedFloat, AudioSignalSnapshot)>,
    ) -> f64 {
        let animated = self
            .animation
            .as_ref()
            .and_then(|anim| anim.find_track(prop_id))
            .and_then(|track| AnimationEvaluator::evaluate_track(track, clip_local_us))
            .and_then(|val| val.float_value.or(val.x));

        let base = match animated {
            Some(v) => v,
            None => match audio_mods {
                Some((mf, _)) => mf.evaluate_at(clip_local_us),
                None => fallback,
            },
        };

        match audio_mods {
            Some((mf, audio)) => mf.apply_modulations(base, audio),
            None => base,
        }
    }

    pub fn eval_vec2_prop(
        &self,
        prop_id: &str,
        clip_local_us: TimeUs,
        fallback_x: f64,
        fallback_y: f64,
    ) -> (f64, f64) {
        let animated = self
            .animation
            .as_ref()
            .and_then(|anim| anim.find_track(prop_id))
            .and_then(|track| AnimationEvaluator::evaluate_track(track, clip_local_us));

        match animated {
            Some(val) => {
                if let (Some(x), Some(y)) = (val.x, val.y) {
                    (x, y)
                } else if let Some(f) = val.float_value {
                    (f, f)
                } else {
                    (val.x.unwrap_or(fallback_x), val.y.unwrap_or(fallback_y))
                }
            }
            None => (fallback_x, fallback_y),
        }
    }

    pub fn eval_color_prop(
        &self,
        prop_id: &str,
        clip_local_us: TimeUs,
        fallback_hex: &str,
    ) -> String {
        self.animation
            .as_ref()
            .and_then(|anim| anim.find_track(prop_id))
            .and_then(|track| AnimationEvaluator::evaluate_track(track, clip_local_us))
            .and_then(|val| val.color_hex)
            .unwrap_or_else(|| fallback_hex.to_owned())
    }

    pub fn eval_bool_prop(&self, prop_id: &str, clip_local_us: TimeUs, fallback: bool) -> bool {
        self.animation
            .as_ref()
            .and_then(|anim| anim.find_track(prop_id))
            .and_then(|track| AnimationEvaluator::evaluate_track(track, clip_local_us))
            .and_then(|val| val.bool_value)
            .unwrap_or(fallback)
    }

    pub fn eval_enum_prop(
        &self,
        prop_id: &str,
        clip_local_us: TimeUs,
        fallback: &str,
    ) -> String {
        self.animation
            .as_ref()
            .and_then(|anim| anim.find_track(prop_id))
            .and_then(|track| AnimationEvaluator::evaluate_track(track, clip_local_us))
            .and_then(|val| val.enum_value)
            .unwrap_or_else(|| fallback.to_owned())
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Track {
    pub id: String,
    #[serde(default)]
    pub name: String,
    #[serde(rename = "type")]
    pub track_type: TrackType,
    #[serde(default)]
    pub z_order: i32,
    #[serde(default = "default_true")]
    pub is_visible: bool,
    #[serde(default)]
    pub is_muted: bool,
    #[serde(default)]
    pub is_locked: bool,
    #[serde(default, deserialize_with = "null_to_default")]
    pub clips: Vec<Clip>,
}

/// Native engine representation of `project.json` v1 (Spec Section 8.2).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct EngineProjectState {
    pub schema_version: u32,
    #[serde(default)]
    pub project_id: String,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub created_at_utc: String,
    #[serde(default)]
    pub updated_at_utc: String,
    pub canvas: CanvasConfig,
    #[serde(default)]
    pub work_area: WorkArea,
    #[serde(default)]
    pub primary_audio_asset_id: Option<String>,
    #[serde(default, deserialize_with = "null_to_default")]
    pub assets: Vec<MediaAsset>,
    #[serde(default, deserialize_with = "null_to_default")]
    pub tracks: Vec<Track>,
}

impl EngineProjectState {
    /// Parses and validates a `project.json` v1 UTF-8 JSON payload.
    pub fn from_json_str(json: &str) -> Result<Self, EngineError> {
        let state: Self =
            serde_json::from_str(json).map_err(|e| EngineError::ProjectParse(e.to_string()))?;

        if state.schema_version == 0 || state.schema_version > CURRENT_SCHEMA_VERSION {
            return Err(EngineError::UnsupportedSchemaVersion {
                version: state.schema_version,
                max_supported: CURRENT_SCHEMA_VERSION,
            });
        }

        if state.canvas.width == 0 || state.canvas.height == 0 || state.canvas.fps == 0 {
            return Err(EngineError::ProjectParse(format!(
                "invalid canvas dimensions or fps: {}x{} @ {} fps",
                state.canvas.width, state.canvas.height, state.canvas.fps
            )));
        }

        Ok(state)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const SPEC_8_2_PROJECT_JSON: &str = r##"{
      "schemaVersion": 1,
      "projectId": "8f2b9d1e-4b3a-4c11-9e12-5a7f8c2d1001",
      "name": "Midnight Echo Visualizer",
      "createdAtUtc": "2026-12-26T08:00:00Z",
      "updatedAtUtc": "2026-12-26T08:45:12Z",
      "canvas": {
        "aspectPreset": "Landscape16x9",
        "width": 1920,
        "height": 1080,
        "fps": 60
      },
      "workArea": {
        "startUs": 0,
        "endUs": 208000000
      },
      "primaryAudioAssetId": "asset_audio_01",
      "assets": [
        {
          "id": "asset_audio_01",
          "type": "Audio",
          "displayName": "midnight-echo.mp3",
          "path": "D:\\Music\\midnight-echo.mp3",
          "pathMode": "Absolute",
          "durationUs": 208000000,
          "width": null,
          "height": null,
          "fileSizeBytes": 8412904
        },
        {
          "id": "asset_video_01",
          "type": "Video",
          "displayName": "neon-rain-loop.mp4",
          "path": "Assets\\neon-rain-loop.mp4",
          "pathMode": "Relative",
          "durationUs": 15000000,
          "width": 1920,
          "height": 1080,
          "fileSizeBytes": 42110220
        }
      ],
      "tracks": [
        {
          "id": "track_text_01",
          "name": "Title & Artist",
          "type": "Text",
          "zOrder": 40,
          "isVisible": true,
          "isMuted": false,
          "isLocked": false,
          "clips": [
            {
              "id": "clip_text_01",
              "name": "Track Title",
              "type": "Text",
              "enabled": true,
              "startUs": 0,
              "durationUs": 208000000,
              "sourceInUs": 0,
              "sourceOutUs": 208000000,
              "timingBehavior": "FullTrack",
              "endBehavior": "HoldLastFrame",
              "transform": {
                "x": { "value": 0.5, "modulations": [], "keyframes": [] },
                "y": { "value": 0.84, "modulations": [], "keyframes": [] },
                "scale": { "value": 1.0, "modulations": [], "keyframes": [] },
                "opacity": { "value": 1.0, "modulations": [], "keyframes": [] }
              },
              "text": {
                "content": "MIDNIGHT ECHO\nArtist Name",
                "fontFamily": "Segoe UI",
                "fontSize": 42,
                "fontWeight": "SemiBold",
                "alignment": "Center",
                "color": "#FFFFFF"
              }
            }
          ]
        },
        {
          "id": "track_fx_01",
          "name": "Main Effects",
          "type": "Effect",
          "zOrder": 30,
          "isVisible": true,
          "isMuted": false,
          "isLocked": false,
          "clips": [
            {
              "id": "clip_fx_bass",
              "name": "Bass Pulse",
              "type": "Effect",
              "enabled": true,
              "startUs": 0,
              "durationUs": 100000000,
              "sourceInUs": 0,
              "sourceOutUs": 100000000,
              "timingBehavior": "FullTrack",
              "endBehavior": "HoldLastFrame",
              "effect": {
                "kind": "BassPulse",
                "targeting": { "mode": "AllBelow", "targetTrackIds": [] },
                "audioSource": "ProjectAudio",
                "frequencyBand": "Bass",
                "sensitivity": { "value": 1.2, "modulations": [], "keyframes": [] },
                "intensity": { "value": 0.85, "modulations": [], "keyframes": [] },
                "minScale": { "value": 1.0, "modulations": [], "keyframes": [] },
                "maxScale": { "value": 1.08, "modulations": [], "keyframes": [] },
                "attackMs": 20,
                "releaseMs": 180,
                "smoothing": 0.35
              }
            },
            {
              "id": "clip_fx_flash",
              "name": "Beat Flash",
              "type": "Effect",
              "enabled": true,
              "startUs": 100000000,
              "durationUs": 108000000,
              "sourceInUs": 0,
              "sourceOutUs": 108000000,
              "timingBehavior": "FixedDuration",
              "endBehavior": "HoldLastFrame",
              "effect": {
                "kind": "BeatFlash",
                "targeting": { "mode": "SpecificTrack", "targetTrackIds": ["track_viz_01"] },
                "audioSource": "ProjectAudio",
                "beatSensitivity": 0.65,
                "flashDurationMs": 140,
                "flashIntensity": { "value": 0.35, "modulations": [], "keyframes": [] },
                "fadeOutMs": 120,
                "fadeOutCurve": "EaseOut",
                "color": "#FFFFFF",
                "blendMode": "Add"
              }
            }
          ]
        },
        {
          "id": "track_viz_01",
          "name": "Circle Visualizer",
          "type": "Visualizer",
          "zOrder": 20,
          "isVisible": true,
          "isMuted": false,
          "isLocked": false,
          "clips": [
            {
              "id": "clip_viz_01",
              "name": "Center Circle",
              "type": "Visualizer",
              "enabled": true,
              "startUs": 0,
              "durationUs": 208000000,
              "sourceInUs": 0,
              "sourceOutUs": 208000000,
              "timingBehavior": "FullTrack",
              "endBehavior": "HoldLastFrame",
              "transform": {
                "x": { "value": 0.5, "modulations": [], "keyframes": [] },
                "y": { "value": 0.48, "modulations": [], "keyframes": [] },
                "scale": { "value": 1.0, "modulations": [], "keyframes": [] },
                "opacity": { "value": 1.0, "modulations": [], "keyframes": [] }
              },
              "visualizer": {
                "style": "Circle",
                "primaryColor": "#FFFFFF",
                "secondaryColor": "#3B82F6",
                "size": 0.42,
                "barCount": 64,
                "barThickness": 4.0,
                "barGap": 2.0,
                "cornerRadius": 2.0,
                "mirrored": false,
                "audioSource": "ProjectAudio",
                "frequencyBand": "FullSpectrum",
                "frequencyMinHz": 30,
                "frequencyMaxHz": 12000,
                "sensitivity": { "value": 1.1, "modulations": [], "keyframes": [] },
                "smoothing": 0.45,
                "intensity": { "value": 1.0, "modulations": [], "keyframes": [] }
              }
            }
          ]
        },
        {
          "id": "track_video_01",
          "name": "Background Video",
          "type": "Video",
          "zOrder": 10,
          "isVisible": true,
          "isMuted": false,
          "isLocked": false,
          "clips": [
            {
              "id": "clip_vid_01",
              "name": "Neon Rain",
              "type": "Video",
              "assetId": "asset_video_01",
              "enabled": true,
              "startUs": 0,
              "durationUs": 208000000,
              "sourceInUs": 0,
              "sourceOutUs": 15000000,
              "timingBehavior": "FullTrack",
              "endBehavior": "Loop",
              "fitMode": "Cover",
              "crop": { "top": 0.0, "right": 0.0, "bottom": 0.0, "left": 0.0 },
              "playbackSpeed": 1.0,
              "videoAudio": {
                "enabled": false,
                "volume": 1.0,
                "includeInAnalysisMix": false
              },
              "transform": {
                "x": { "value": 0.5, "modulations": [], "keyframes": [] },
                "y": { "value": 0.5, "modulations": [], "keyframes": [] },
                "scale": { "value": 1.0, "modulations": [], "keyframes": [] },
                "opacity": { "value": 1.0, "modulations": [], "keyframes": [] }
              }
            }
          ]
        },
        {
          "id": "track_audio_01",
          "name": "Project Audio",
          "type": "Audio",
          "zOrder": 0,
          "isVisible": true,
          "isMuted": false,
          "isLocked": false,
          "clips": [
            {
              "id": "clip_audio_01",
              "name": "midnight-echo.mp3",
              "type": "Audio",
              "assetId": "asset_audio_01",
              "enabled": true,
              "startUs": 0,
              "durationUs": 208000000,
              "sourceInUs": 0,
              "sourceOutUs": 208000000,
              "timingBehavior": "FullTrack",
              "endBehavior": "StopHide",
              "volume": 1.0
            }
          ]
        }
      ]
    }"##;

    #[test]
    fn deserializes_full_spec_section_8_2_project_json_v1() {
        let state = EngineProjectState::from_json_str(SPEC_8_2_PROJECT_JSON).unwrap();
        assert_eq!(state.schema_version, 1);
        assert_eq!(state.project_id, "8f2b9d1e-4b3a-4c11-9e12-5a7f8c2d1001");
        assert_eq!(state.name, "Midnight Echo Visualizer");
        assert_eq!(state.canvas.aspect_preset, AspectPreset::Landscape16x9);
        assert_eq!(state.canvas.width, 1920);
        assert_eq!(state.canvas.height, 1080);
        assert_eq!(state.canvas.fps, 60);
        assert_eq!(state.work_area.end_us, 208_000_000);
        assert_eq!(state.primary_audio_asset_id.as_deref(), Some("asset_audio_01"));
        assert_eq!(state.assets.len(), 2);
        assert_eq!(state.assets[0].path_mode, PathMode::Absolute);
        assert_eq!(state.assets[1].path_mode, PathMode::Relative);
        assert_eq!(state.tracks.len(), 5);

        // Text track
        let text_clip = &state.tracks[0].clips[0];
        let text_cfg = text_clip.text.as_ref().unwrap();
        assert_eq!(text_cfg.font_weight, TextWeight::SemiBold);
        assert_eq!(text_cfg.alignment, TextAlignment::Center);
        assert!((text_cfg.font_size - 42.0).abs() < 1e-12);

        // Effects track (BassPulse AllBelow + BeatFlash SpecificTrack)
        match state.tracks[1].clips[0].effect.as_ref().unwrap() {
            EffectConfig::BassPulse {
                targeting,
                frequency_band,
                max_scale,
                attack_ms,
                release_ms,
                ..
            } => {
                assert_eq!(targeting.mode, EffectTargetingMode::AllBelow);
                assert_eq!(*frequency_band, FrequencyBand::Bass);
                assert!((max_scale.base_value() - 1.08).abs() < 1e-12);
                assert!((*attack_ms - 20.0).abs() < 1e-12);
                assert!((*release_ms - 180.0).abs() < 1e-12);
            }
            other => panic!("expected BassPulse, got {other:?}"),
        }

        match state.tracks[1].clips[1].effect.as_ref().unwrap() {
            EffectConfig::BeatFlash {
                targeting,
                beat_sensitivity,
                flash_intensity,
                fade_out_curve,
                blend_mode,
                ..
            } => {
                assert_eq!(targeting.mode, EffectTargetingMode::SpecificTrack);
                assert_eq!(targeting.target_track_ids, vec!["track_viz_01"]);
                assert!((*beat_sensitivity - 0.65).abs() < 1e-12);
                assert!((flash_intensity.base_value() - 0.35).abs() < 1e-12);
                assert_eq!(*fade_out_curve, FadeOutCurve::EaseOut);
                assert_eq!(*blend_mode, EffectBlendMode::Add);
            }
            other => panic!("expected BeatFlash, got {other:?}"),
        }

        // Visualizer track
        let viz_cfg = state.tracks[2].clips[0].visualizer.as_ref().unwrap();
        assert_eq!(viz_cfg.style, VisualizerStyle::Circle);
        assert_eq!(viz_cfg.bar_count, 64);
        assert_eq!(viz_cfg.frequency_band, FrequencyBand::FullSpectrum);

        // Video track (FullTrack + Loop + muted videoAudio)
        let vid_clip = &state.tracks[3].clips[0];
        assert_eq!(vid_clip.timing_behavior, TimingBehavior::FullTrack);
        assert_eq!(vid_clip.end_behavior, EndBehavior::Loop);
        assert_eq!(vid_clip.fit_mode, Some(FitMode::Cover));
        let va = vid_clip.video_audio.unwrap();
        assert!(!va.enabled);
        assert!(!va.include_in_analysis_mix);
        assert!((va.volume - 1.0).abs() < 1e-12);
        // Loop wrap check on actual Clip method
        assert_eq!(vid_clip.source_time_at(16_000_000), Some(1_000_000));

        // Audio track
        let audio_clip = &state.tracks[4].clips[0];
        assert_eq!(audio_clip.end_behavior, EndBehavior::StopHide);
    }

    #[test]
    fn rejects_future_schema_version_and_invalid_canvas() {
        let v2 = r#"{"schemaVersion": 2, "canvas": {"width": 1920, "height": 1080, "fps": 60}}"#;
        let ok_v2 = EngineProjectState::from_json_str(v2).unwrap();
        assert_eq!(ok_v2.schema_version, 2);

        let future = r#"{"schemaVersion": 3, "canvas": {"width": 1920, "height": 1080, "fps": 60}}"#;
        let err = EngineProjectState::from_json_str(future).unwrap_err();
        assert!(matches!(
            err,
            EngineError::UnsupportedSchemaVersion {
                version: 3,
                max_supported: 2
            }
        ));

        let bad_canvas = r#"{"schemaVersion": 1, "canvas": {"width": 0, "height": 1080, "fps": 60}}"#;
        let err = EngineProjectState::from_json_str(bad_canvas).unwrap_err();
        assert!(matches!(err, EngineError::ProjectParse(_)));
    }

    #[test]
    fn modulated_float_evaluates_keyframes_and_cubic_easings() {
        let mut mf = ModulatedFloat::constant(1.0);
        assert!((mf.evaluate_at(500_000) - 1.0).abs() < 1e-9);
        mf.keyframes.push(KeyframeEntry {
            time_us: 1_000_000,
            value: 2.0,
            easing: Some("Linear".to_owned()),
        });
        mf.keyframes.push(KeyframeEntry {
            time_us: 0,
            value: 1.0,
            easing: Some("Linear".to_owned()),
        });
        assert!((mf.evaluate_at(500_000) - 1.5).abs() < 1e-9);
        mf.keyframes[0].easing = Some("EaseIn".to_owned());
        assert!((mf.evaluate_at(500_000) - 1.125).abs() < 1e-9);
        mf.keyframes[0].easing = Some("EaseOut".to_owned());
        assert!((mf.evaluate_at(500_000) - 1.875).abs() < 1e-9);

        // Universal Audio Modulation parity with C# ModulatedFloat.EvaluateModulated
        mf.keyframes[0].easing = Some("Linear".to_owned());
        mf.modulations.push(ModulationEntry {
            source: "AudioBass".to_owned(),
            amount: 0.5,
            min: Some(0.5),
            max: Some(2.0),
            smoothing: None,
        });
        let sig = AudioSignalSnapshot {
            bass: 0.6,
            mid: 0.0,
            treble: 0.0,
            beat_pulse: 0.0,
        };
        assert!((mf.evaluate_modulated(500_000, sig) - 1.8).abs() < 1e-9);
    }
}
