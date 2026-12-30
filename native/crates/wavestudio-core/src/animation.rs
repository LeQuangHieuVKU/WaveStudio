use std::collections::BTreeMap;

use serde::{Deserialize, Deserializer, Serialize};

use crate::time::TimeUs;

fn default_one_f64() -> f64 {
    1.0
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

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum PropertyValueType {
    #[default]
    Float,
    Vector2,
    Color,
    Bool,
    Enum,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum InterpolationMode {
    #[default]
    Linear,
    CubicBezier,
    Hold,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum EasingPreset {
    #[default]
    Linear,
    EaseIn,
    EaseOut,
    EaseInOut,
    CustomBezier,
    Hold,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum ExtrapolationMode {
    #[default]
    Hold,
    Loop,
    PingPong,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct EasingDefinition {
    #[serde(default, deserialize_with = "null_to_default")]
    pub preset: EasingPreset,
    #[serde(default, deserialize_with = "null_to_default")]
    pub x1: f64,
    #[serde(default, deserialize_with = "null_to_default")]
    pub y1: f64,
    #[serde(default = "default_one_f64", deserialize_with = "null_to_one_f64")]
    pub x2: f64,
    #[serde(default = "default_one_f64", deserialize_with = "null_to_one_f64")]
    pub y2: f64,
    #[serde(default, flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

impl Default for EasingDefinition {
    fn default() -> Self {
        Self::from_preset(EasingPreset::Linear)
    }
}

impl EasingDefinition {
    pub fn from_preset(preset: EasingPreset) -> Self {
        let (x1, y1, x2, y2) = match preset {
            EasingPreset::Linear | EasingPreset::Hold => (0.0, 0.0, 1.0, 1.0),
            EasingPreset::EaseIn => (0.42, 0.0, 1.0, 1.0),
            EasingPreset::EaseOut => (0.0, 0.0, 0.58, 1.0),
            EasingPreset::EaseInOut => (0.42, 0.0, 0.58, 1.0),
            EasingPreset::CustomBezier => (0.25, 0.1, 0.25, 1.0),
        };
        Self {
            preset,
            x1,
            y1,
            x2,
            y2,
            extra: BTreeMap::new(),
        }
    }

    pub fn custom_bezier(x1: f64, y1: f64, x2: f64, y2: f64) -> Self {
        Self {
            preset: EasingPreset::CustomBezier,
            x1: sanitize_clamp(x1, 0.0, 1.0, 0.0),
            y1: sanitize_clamp(y1, -2.0, 3.0, 0.0),
            x2: sanitize_clamp(x2, 0.0, 1.0, 1.0),
            y2: sanitize_clamp(y2, -2.0, 3.0, 1.0),
            extra: BTreeMap::new(),
        }
    }

    /// Returns clamped `(x1, y1, x2, y2)` control points matching standard CSS/C# presets.
    pub fn resolved_control_points(&self) -> (f64, f64, f64, f64) {
        match self.preset {
            EasingPreset::Linear | EasingPreset::Hold => (0.0, 0.0, 1.0, 1.0),
            EasingPreset::EaseIn => (0.42, 0.0, 1.0, 1.0),
            EasingPreset::EaseOut => (0.0, 0.0, 0.58, 1.0),
            EasingPreset::EaseInOut => (0.42, 0.0, 0.58, 1.0),
            EasingPreset::CustomBezier => (
                sanitize_clamp(self.x1, 0.0, 1.0, 0.0),
                sanitize_clamp(self.y1, -2.0, 3.0, 0.0),
                sanitize_clamp(self.x2, 0.0, 1.0, 1.0),
                sanitize_clamp(self.y2, -2.0, 3.0, 1.0),
            ),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AnimationValue {
    #[serde(rename = "type", default, deserialize_with = "null_to_default")]
    pub value_type: PropertyValueType,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub float_value: Option<f64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub x: Option<f64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub y: Option<f64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub color_hex: Option<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub bool_value: Option<bool>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub enum_value: Option<String>,
    #[serde(default, flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

impl AnimationValue {
    pub fn float(value: f64) -> Self {
        Self {
            value_type: PropertyValueType::Float,
            float_value: Some(value),
            ..Self::default()
        }
    }

    pub fn vec2(x: f64, y: f64) -> Self {
        Self {
            value_type: PropertyValueType::Vector2,
            x: Some(x),
            y: Some(y),
            ..Self::default()
        }
    }

    pub fn color(hex: impl Into<String>) -> Self {
        Self {
            value_type: PropertyValueType::Color,
            color_hex: Some(hex.into()),
            ..Self::default()
        }
    }

    pub fn bool_val(value: bool) -> Self {
        Self {
            value_type: PropertyValueType::Bool,
            bool_value: Some(value),
            ..Self::default()
        }
    }

    pub fn enum_val(value: impl Into<String>) -> Self {
        Self {
            value_type: PropertyValueType::Enum,
            enum_value: Some(value.into()),
            ..Self::default()
        }
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Keyframe {
    #[serde(default, deserialize_with = "null_to_default")]
    pub id: String,
    pub time_us: TimeUs,
    pub value: AnimationValue,
    #[serde(default, deserialize_with = "null_to_default")]
    pub interpolation: InterpolationMode,
    #[serde(default, deserialize_with = "null_to_default")]
    pub easing: EasingDefinition,
    #[serde(default, flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

#[derive(Debug, Clone, PartialEq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AnimationTrack {
    #[serde(default, deserialize_with = "null_to_default")]
    pub id: String,
    #[serde(default, deserialize_with = "null_to_default")]
    pub property_id: String,
    #[serde(default, deserialize_with = "null_to_default")]
    pub value_type: PropertyValueType,
    #[serde(default, deserialize_with = "null_to_default")]
    pub extrapolation_before: ExtrapolationMode,
    #[serde(default, deserialize_with = "null_to_default")]
    pub extrapolation_after: ExtrapolationMode,
    #[serde(default, deserialize_with = "null_to_default")]
    pub keyframes: Vec<Keyframe>,
    #[serde(default, flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

#[derive(Debug, Clone, PartialEq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ClipAnimation {
    #[serde(default, deserialize_with = "null_to_default")]
    pub tracks: Vec<AnimationTrack>,
    #[serde(default, flatten)]
    pub extra: BTreeMap<String, serde_json::Value>,
}

impl ClipAnimation {
    pub fn find_track(&self, property_id: &str) -> Option<&AnimationTrack> {
        self.tracks.iter().find(|t| t.property_id == property_id)
    }

    pub fn has_prefix(&self, prefix: &str) -> bool {
        self.tracks
            .iter()
            .any(|t| !t.keyframes.is_empty() && t.property_id.starts_with(prefix))
    }
}

/// Deterministic keyframe animation evaluator shared identically across Preview and Export.
pub struct AnimationEvaluator;

impl AnimationEvaluator {
    /// Solves cubic Bezier easing `P0=(0,0), P1=(x1,y1), P2=(x2,y2), P3=(1,1)` at progress `t`.
    /// Uses 8-iteration Newton-Raphson with `< 1e-7` bisection fallback in `f64` (matches C# 1:1).
    pub fn solve_cubic_bezier(t: f64, x1: f64, y1: f64, x2: f64, y2: f64) -> f64 {
        if !t.is_finite() || t <= 0.0 {
            return 0.0;
        }
        if t >= 1.0 {
            return 1.0;
        }

        let x1 = sanitize_clamp(x1, 0.0, 1.0, 0.0);
        let x2 = sanitize_clamp(x2, 0.0, 1.0, 1.0);
        let y1 = sanitize_clamp(y1, -2.0, 3.0, 0.0);
        let y2 = sanitize_clamp(y2, -2.0, 3.0, 1.0);

        if (x1 - y1).abs() < 1e-12 && (x2 - y2).abs() < 1e-12 {
            return t;
        }

        let cx = 3.0 * x1;
        let bx = 3.0 * (x2 - x1) - cx;
        let ax = 1.0 - cx - bx;

        let cy = 3.0 * y1;
        let by = 3.0 * (y2 - y1) - cy;
        let ay = 1.0 - cy - by;

        let sample_x = |u: f64| ((ax * u + bx) * u + cx) * u;
        let sample_dx = |u: f64| (3.0 * ax * u + 2.0 * bx) * u + cx;
        let sample_y = |u: f64| ((ay * u + by) * u + cy) * u;

        let mut u = t;
        let mut solved = false;
        for _ in 0..8 {
            let err = sample_x(u) - t;
            if err.abs() < 1e-7 {
                solved = true;
                break;
            }
            let d = sample_dx(u);
            if d.abs() < 1e-7 {
                break;
            }
            u = (u - err / d).clamp(0.0, 1.0);
        }

        if !solved {
            let mut lo = 0.0f64;
            let mut hi = 1.0f64;
            u = t;
            for _ in 0..48 {
                let x = sample_x(u);
                if (x - t).abs() < 1e-7 {
                    break;
                }
                if x < t {
                    lo = u;
                } else {
                    hi = u;
                }
                u = 0.5 * (lo + hi);
                if (hi - lo) < 1e-9 {
                    break;
                }
            }
        }

        sample_y(u)
    }

    /// Interpolates two hex colors in linear-light RGB space (sRGB -> linear -> lerp -> sRGB),
    /// with linear alpha interpolation. Returns sRGB `[r, g, b, a]` in `[0.0, 1.0]`.
    pub fn interpolate_color_hex(a: &str, b: &str, t: f64) -> [f32; 4] {
        let ([ar, ag, ab, aa], _) = parse_hex_rgba_f64(a);
        let ([br, bg, bb, ba], _) = parse_hex_rgba_f64(b);

        let lr = srgb_to_linear(ar) + (srgb_to_linear(br) - srgb_to_linear(ar)) * t;
        let lg = srgb_to_linear(ag) + (srgb_to_linear(bg) - srgb_to_linear(ag)) * t;
        let lb = srgb_to_linear(ab) + (srgb_to_linear(bb) - srgb_to_linear(ab)) * t;

        let r = linear_to_srgb(lr.clamp(0.0, 1.0));
        let g = linear_to_srgb(lg.clamp(0.0, 1.0));
        let b_out = linear_to_srgb(lb.clamp(0.0, 1.0));
        let alpha = (aa + (ba - aa) * t).clamp(0.0, 1.0);

        [r as f32, g as f32, b_out as f32, alpha as f32]
    }

    /// Interpolates two hex colors in linear-light RGB space and formats as `#RRGGBB` or `#RRGGBBAA`.
    pub fn interpolate_color_hex_string(a: &str, b: &str, t: f64) -> String {
        let (_, a_has_alpha) = parse_hex_rgba_f64(a);
        let (_, b_has_alpha) = parse_hex_rgba_f64(b);
        let [r, g, b_ch, alpha] = Self::interpolate_color_hex(a, b, t);

        let ru = (f64::from(r) * 255.0).round().clamp(0.0, 255.0) as u8;
        let gu = (f64::from(g) * 255.0).round().clamp(0.0, 255.0) as u8;
        let bu = (f64::from(b_ch) * 255.0).round().clamp(0.0, 255.0) as u8;
        let au = (f64::from(alpha) * 255.0).round().clamp(0.0, 255.0) as u8;

        if au < 255 || a_has_alpha || b_has_alpha {
            format!("#{ru:02X}{gu:02X}{bu:02X}{au:02X}")
        } else {
            format!("#{ru:02X}{gu:02X}{bu:02X}")
        }
    }

    /// Deterministically evaluates `track` at `clip_local_us`.
    /// Zero heap allocation when `track.keyframes` is already sorted ascending by `time_us`.
    pub fn evaluate_track(track: &AnimationTrack, clip_local_us: TimeUs) -> Option<AnimationValue> {
        let kfs = &track.keyframes;
        if kfs.is_empty() {
            return None;
        }
        if kfs.len() == 1 {
            return Some(kfs[0].value.clone());
        }

        let is_sorted = kfs.windows(2).all(|w| w[0].time_us <= w[1].time_us);
        if is_sorted {
            Some(evaluate_ordered(
                kfs.len(),
                |i| &kfs[i],
                track.value_type,
                track.extrapolation_before,
                track.extrapolation_after,
                clip_local_us,
            ))
        } else {
            let mut sorted: Vec<&Keyframe> = kfs.iter().collect();
            sorted.sort_by_key(|k| k.time_us);
            Some(evaluate_ordered(
                sorted.len(),
                |i| sorted[i],
                track.value_type,
                track.extrapolation_before,
                track.extrapolation_after,
                clip_local_us,
            ))
        }
    }
}

fn evaluate_ordered<'a, F>(
    len: usize,
    get: F,
    value_type: PropertyValueType,
    extrap_before: ExtrapolationMode,
    extrap_after: ExtrapolationMode,
    clip_local_us: TimeUs,
) -> AnimationValue
where
    F: Fn(usize) -> &'a Keyframe,
{
    let first = get(0);
    let last = get(len - 1);
    let t0 = first.time_us;
    let t1 = last.time_us;
    let span = t1.saturating_sub(t0);

    if span <= 0 {
        return if clip_local_us < t0 {
            first.value.clone()
        } else {
            last.value.clone()
        };
    }

    let t = if clip_local_us < t0 {
        match extrap_before {
            ExtrapolationMode::Hold => return first.value.clone(),
            ExtrapolationMode::Loop => t0 + (clip_local_us - t0).rem_euclid(span),
            ExtrapolationMode::PingPong => map_ping_pong(clip_local_us, t0, t1, span),
        }
    } else if clip_local_us > t1 {
        match extrap_after {
            ExtrapolationMode::Hold => return last.value.clone(),
            ExtrapolationMode::Loop => t0 + (clip_local_us - t0).rem_euclid(span),
            ExtrapolationMode::PingPong => map_ping_pong(clip_local_us, t0, t1, span),
        }
    } else {
        clip_local_us
    };

    if t <= t0 {
        return first.value.clone();
    }
    if t >= t1 {
        return last.value.clone();
    }

    // Binary search for first index where time_us > t
    let mut lo = 0usize;
    let mut hi = len;
    while lo < hi {
        let mid = lo + (hi - lo) / 2;
        if get(mid).time_us <= t {
            lo = mid + 1;
        } else {
            hi = mid;
        }
    }
    let idx = lo;
    if idx == 0 {
        return first.value.clone();
    }
    if idx >= len {
        return last.value.clone();
    }

    let a = get(idx - 1);
    let b = get(idx);
    if t == a.time_us {
        return a.value.clone();
    }
    let seg_span = (b.time_us - a.time_us) as f64;
    if seg_span <= 0.0 {
        return b.value.clone();
    }

    // Discrete types ALWAYS force Hold semantics.
    if matches!(
        value_type,
        PropertyValueType::Bool | PropertyValueType::Enum
    ) {
        return a.value.clone();
    }

    if a.interpolation == InterpolationMode::Hold || a.easing.preset == EasingPreset::Hold {
        return a.value.clone();
    }

    let u = ((t - a.time_us) as f64 / seg_span).clamp(0.0, 1.0);
    let eased = match a.interpolation {
        InterpolationMode::Hold => 0.0,
        InterpolationMode::Linear => u,
        InterpolationMode::CubicBezier => {
            let (x1, y1, x2, y2) = a.easing.resolved_control_points();
            AnimationEvaluator::solve_cubic_bezier(u, x1, y1, x2, y2)
        }
    };

    match value_type {
        PropertyValueType::Float => {
            let av = a.value.float_value.unwrap_or(0.0);
            let bv = b.value.float_value.unwrap_or(av);
            AnimationValue::float(av + (bv - av) * eased)
        }
        PropertyValueType::Vector2 => {
            let ax = a.value.x.or(a.value.float_value).unwrap_or(0.0);
            let ay = a.value.y.or(a.value.float_value).unwrap_or(ax);
            let bx = b.value.x.or(b.value.float_value).unwrap_or(ax);
            let by = b.value.y.or(b.value.float_value).unwrap_or(ay);
            AnimationValue::vec2(ax + (bx - ax) * eased, ay + (by - ay) * eased)
        }
        PropertyValueType::Color => {
            let ac = a.value.color_hex.as_deref().unwrap_or("#FFFFFF");
            let bc = b.value.color_hex.as_deref().unwrap_or(ac);
            AnimationValue::color(AnimationEvaluator::interpolate_color_hex_string(
                ac, bc, eased,
            ))
        }
        PropertyValueType::Bool | PropertyValueType::Enum => a.value.clone(),
    }
}

fn map_ping_pong(time_us: TimeUs, t0: TimeUs, t1: TimeUs, span: TimeUs) -> TimeUs {
    let cycle = (span as i128) * 2;
    let pos = ((time_us as i128) - (t0 as i128)).rem_euclid(cycle);
    let span128 = span as i128;
    if pos <= span128 {
        (t0 as i128 + pos) as TimeUs
    } else {
        (t1 as i128 - (pos - span128)) as TimeUs
    }
}

fn sanitize_clamp(v: f64, lo: f64, hi: f64, fallback: f64) -> f64 {
    if v.is_finite() {
        v.clamp(lo, hi)
    } else {
        fallback
    }
}

fn srgb_to_linear(c: f64) -> f64 {
    let c = c.clamp(0.0, 1.0);
    if c <= 0.04045 {
        c / 12.92
    } else {
        ((c + 0.055) / 1.055).powf(2.4)
    }
}

fn linear_to_srgb(c: f64) -> f64 {
    let c = c.clamp(0.0, 1.0);
    if c <= 0.0031308 {
        c * 12.92
    } else {
        1.055 * c.powf(1.0 / 2.4) - 0.055
    }
}

fn parse_hex_rgba_f64(hex: &str) -> ([f64; 4], bool) {
    let trimmed = hex.trim().trim_start_matches('#');
    match trimmed.len() {
        3 => {
            let r = u8::from_str_radix(&trimmed[0..1], 16).ok();
            let g = u8::from_str_radix(&trimmed[1..2], 16).ok();
            let b = u8::from_str_radix(&trimmed[2..3], 16).ok();
            if let (Some(r), Some(g), Some(b)) = (r, g, b) {
                return (
                    [
                        f64::from(r * 17) / 255.0,
                        f64::from(g * 17) / 255.0,
                        f64::from(b * 17) / 255.0,
                        1.0,
                    ],
                    false,
                );
            }
            ([1.0, 1.0, 1.0, 1.0], false)
        }
        6 => {
            let r = u8::from_str_radix(&trimmed[0..2], 16).ok();
            let g = u8::from_str_radix(&trimmed[2..4], 16).ok();
            let b = u8::from_str_radix(&trimmed[4..6], 16).ok();
            if let (Some(r), Some(g), Some(b)) = (r, g, b) {
                return (
                    [
                        f64::from(r) / 255.0,
                        f64::from(g) / 255.0,
                        f64::from(b) / 255.0,
                        1.0,
                    ],
                    false,
                );
            }
            ([1.0, 1.0, 1.0, 1.0], false)
        }
        8 => {
            let r = u8::from_str_radix(&trimmed[0..2], 16).ok();
            let g = u8::from_str_radix(&trimmed[2..4], 16).ok();
            let b = u8::from_str_radix(&trimmed[4..6], 16).ok();
            let a = u8::from_str_radix(&trimmed[6..8], 16).ok();
            if let (Some(r), Some(g), Some(b), Some(a)) = (r, g, b, a) {
                return (
                    [
                        f64::from(r) / 255.0,
                        f64::from(g) / 255.0,
                        f64::from(b) / 255.0,
                        f64::from(a) / 255.0,
                    ],
                    true,
                );
            }
            ([1.0, 1.0, 1.0, 1.0], true)
        }
        _ => ([1.0, 1.0, 1.0, 1.0], false),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::project_ir::{AudioSignalSnapshot, Clip, ModulatedFloat, ModulationEntry, TrackType};
    use crate::time::EndBehavior;

    fn kf_float(
        time_us: TimeUs,
        v: f64,
        interp: InterpolationMode,
        easing: EasingDefinition,
    ) -> Keyframe {
        Keyframe {
            id: format!("kf_{time_us}"),
            time_us,
            value: AnimationValue::float(v),
            interpolation: interp,
            easing,
            extra: BTreeMap::new(),
        }
    }

    #[test]
    fn cubic_bezier_solver_matches_linear_presets_and_overshoot() {
        // Linear diagonal
        for i in 0..=10 {
            let t = f64::from(i) / 10.0;
            let y = AnimationEvaluator::solve_cubic_bezier(t, 0.0, 0.0, 1.0, 1.0);
            assert!((y - t).abs() < 1e-7);
        }

        // Standard CSS EaseIn (0.42, 0.0, 1.0, 1.0): slower than linear at t=0.5
        let ei = AnimationEvaluator::solve_cubic_bezier(0.5, 0.42, 0.0, 1.0, 1.0);
        assert!(ei > 0.30 && ei < 0.33, "expected ~0.3154, got {ei}");

        // Standard CSS EaseOut (0.0, 0.0, 0.58, 1.0): faster than linear at t=0.5
        let eo = AnimationEvaluator::solve_cubic_bezier(0.5, 0.0, 0.0, 0.58, 1.0);
        assert!(eo > 0.67 && eo < 0.70, "expected ~0.6846, got {eo}");

        // Standard CSS EaseInOut (0.42, 0.0, 0.58, 1.0): symmetric 0.5 at t=0.5
        let eio = AnimationEvaluator::solve_cubic_bezier(0.5, 0.42, 0.0, 0.58, 1.0);
        assert!((eio - 0.5).abs() < 1e-6, "expected 0.5, got {eio}");

        // Custom overshoot Bezier (y2 = 1.6) exceeds 1.0 cleanly in mid-flight
        let over = AnimationEvaluator::solve_cubic_bezier(0.65, 0.2, 0.0, 0.4, 1.8);
        assert!(over > 1.0, "expected overshoot > 1.0, got {over}");

        // Degenerate zero-slope endpoint triggers bisection fallback cleanly
        let steep = AnimationEvaluator::solve_cubic_bezier(0.5, 0.0, 0.0, 0.0, 1.0);
        assert!(steep.is_finite() && steep > 0.5 && steep < 1.0);

        // Boundaries
        assert_eq!(AnimationEvaluator::solve_cubic_bezier(-0.5, 0.42, 0.0, 0.58, 1.0), 0.0);
        assert_eq!(AnimationEvaluator::solve_cubic_bezier(1.5, 0.42, 0.0, 0.58, 1.0), 1.0);
    }

    #[test]
    fn evaluates_linear_presets_custom_bezier_and_hold() {
        let track_lin = AnimationTrack {
            id: "t_lin".to_owned(),
            property_id: "transform.rotation".to_owned(),
            value_type: PropertyValueType::Float,
            keyframes: vec![
                kf_float(0, 0.0, InterpolationMode::Linear, EasingDefinition::default()),
                kf_float(1_000_000, 90.0, InterpolationMode::Linear, EasingDefinition::default()),
            ],
            ..AnimationTrack::default()
        };
        assert!((AnimationEvaluator::evaluate_track(&track_lin, 0).unwrap().float_value.unwrap() - 0.0).abs() < 1e-9);
        assert!((AnimationEvaluator::evaluate_track(&track_lin, 500_000).unwrap().float_value.unwrap() - 45.0).abs() < 1e-9);
        assert!((AnimationEvaluator::evaluate_track(&track_lin, 1_000_000).unwrap().float_value.unwrap() - 90.0).abs() < 1e-9);

        let track_hold = AnimationTrack {
            id: "t_hold".to_owned(),
            property_id: "transform.rotation".to_owned(),
            value_type: PropertyValueType::Float,
            keyframes: vec![
                kf_float(0, 10.0, InterpolationMode::Hold, EasingDefinition::from_preset(EasingPreset::Hold)),
                kf_float(1_000_000, 90.0, InterpolationMode::Linear, EasingDefinition::default()),
            ],
            ..AnimationTrack::default()
        };
        assert_eq!(AnimationEvaluator::evaluate_track(&track_hold, 999_999).unwrap().float_value, Some(10.0));
        assert_eq!(AnimationEvaluator::evaluate_track(&track_hold, 1_000_000).unwrap().float_value, Some(90.0));

        // EaseIn / EaseOut / EaseInOut / CustomBezier
        for (preset, expected_cmp) in [
            (EasingPreset::EaseIn, -1i32),
            (EasingPreset::EaseOut, 1i32),
            (EasingPreset::EaseInOut, 0i32),
        ] {
            let tr = AnimationTrack {
                property_id: "p".to_owned(),
                value_type: PropertyValueType::Float,
                keyframes: vec![
                    kf_float(0, 0.0, InterpolationMode::CubicBezier, EasingDefinition::from_preset(preset)),
                    kf_float(1_000_000, 100.0, InterpolationMode::Linear, EasingDefinition::default()),
                ],
                ..AnimationTrack::default()
            };
            let mid = AnimationEvaluator::evaluate_track(&tr, 500_000).unwrap().float_value.unwrap();
            match expected_cmp {
                -1 => assert!(mid < 40.0, "EaseIn mid={mid}"),
                1 => assert!(mid > 60.0, "EaseOut mid={mid}"),
                _ => assert!((mid - 50.0).abs() < 1e-4, "EaseInOut mid={mid}"),
            }
        }
    }

    #[test]
    fn evaluates_vector2_linear_rgb_color_and_discrete_bool_enum_hold() {
        // Vector2 (unsorted keyframes test too!)
        let v2_track = AnimationTrack {
            property_id: "transform.position".to_owned(),
            value_type: PropertyValueType::Vector2,
            keyframes: vec![
                Keyframe {
                    id: "k2".to_owned(),
                    time_us: 2_000_000,
                    value: AnimationValue::vec2(0.8, 0.2),
                    interpolation: InterpolationMode::Linear,
                    easing: EasingDefinition::default(),
                    extra: BTreeMap::new(),
                },
                Keyframe {
                    id: "k1".to_owned(),
                    time_us: 0,
                    value: AnimationValue::vec2(0.2, 0.8),
                    interpolation: InterpolationMode::Linear,
                    easing: EasingDefinition::default(),
                    extra: BTreeMap::new(),
                },
            ],
            ..AnimationTrack::default()
        };
        let v_mid = AnimationEvaluator::evaluate_track(&v2_track, 1_000_000).unwrap();
        assert!((v_mid.x.unwrap() - 0.5).abs() < 1e-9);
        assert!((v_mid.y.unwrap() - 0.5).abs() < 1e-9);

        // Linear-light RGB color interpolation: #000000 -> #FFFFFF at t=0.5 in linear space is ~0.7353 sRGB (0xBC), NOT 0x80!
        let mid_rgba = AnimationEvaluator::interpolate_color_hex("#000000", "#FFFFFF", 0.5);
        assert!(mid_rgba[0] > 0.72 && mid_rgba[0] < 0.75, "expected linear-RGB midpoint ~0.735, got {}", mid_rgba[0]);
        let mid_hex = AnimationEvaluator::interpolate_color_hex_string("#00000000", "#FFFFFF80", 0.5);
        assert_eq!(mid_hex, "#BCBCBC40");

        // Bool forced Hold even when InterpolationMode::Linear is specified
        let bool_track = AnimationTrack {
            property_id: "appearance.circularMask".to_owned(),
            value_type: PropertyValueType::Bool,
            keyframes: vec![
                Keyframe {
                    id: "b1".to_owned(),
                    time_us: 0,
                    value: AnimationValue::bool_val(false),
                    interpolation: InterpolationMode::Linear,
                    easing: EasingDefinition::default(),
                    extra: BTreeMap::new(),
                },
                Keyframe {
                    id: "b2".to_owned(),
                    time_us: 1_000_000,
                    value: AnimationValue::bool_val(true),
                    interpolation: InterpolationMode::Linear,
                    easing: EasingDefinition::default(),
                    extra: BTreeMap::new(),
                },
            ],
            ..AnimationTrack::default()
        };
        assert_eq!(AnimationEvaluator::evaluate_track(&bool_track, 750_000).unwrap().bool_value, Some(false));
        assert_eq!(AnimationEvaluator::evaluate_track(&bool_track, 1_000_000).unwrap().bool_value, Some(true));

        // Enum forced Hold even when CubicBezier is specified
        let enum_track = AnimationTrack {
            property_id: "effect.beatFlash.blendMode".to_owned(),
            value_type: PropertyValueType::Enum,
            keyframes: vec![
                Keyframe {
                    id: "e1".to_owned(),
                    time_us: 0,
                    value: AnimationValue::enum_val("Add"),
                    interpolation: InterpolationMode::CubicBezier,
                    easing: EasingDefinition::from_preset(EasingPreset::EaseInOut),
                    extra: BTreeMap::new(),
                },
                Keyframe {
                    id: "e2".to_owned(),
                    time_us: 1_000_000,
                    value: AnimationValue::enum_val("Screen"),
                    interpolation: InterpolationMode::Linear,
                    easing: EasingDefinition::default(),
                    extra: BTreeMap::new(),
                },
            ],
            ..AnimationTrack::default()
        };
        assert_eq!(AnimationEvaluator::evaluate_track(&enum_track, 900_000).unwrap().enum_value.as_deref(), Some("Add"));
        assert_eq!(AnimationEvaluator::evaluate_track(&enum_track, 1_000_000).unwrap().enum_value.as_deref(), Some("Screen"));
    }

    #[test]
    fn evaluates_extrapolation_hold_loop_and_ping_pong() {
        let make_track = |before: ExtrapolationMode, after: ExtrapolationMode| AnimationTrack {
            property_id: "p".to_owned(),
            value_type: PropertyValueType::Float,
            extrapolation_before: before,
            extrapolation_after: after,
            keyframes: vec![
                kf_float(1_000_000, 0.0, InterpolationMode::Linear, EasingDefinition::default()),
                kf_float(2_000_000, 100.0, InterpolationMode::Linear, EasingDefinition::default()),
            ],
            ..AnimationTrack::default()
        };

        // Hold
        let hold = make_track(ExtrapolationMode::Hold, ExtrapolationMode::Hold);
        assert_eq!(AnimationEvaluator::evaluate_track(&hold, 0).unwrap().float_value, Some(0.0));
        assert_eq!(AnimationEvaluator::evaluate_track(&hold, 5_000_000).unwrap().float_value, Some(100.0));

        // Loop
        let looped = make_track(ExtrapolationMode::Loop, ExtrapolationMode::Loop);
        assert!((AnimationEvaluator::evaluate_track(&looped, 750_000).unwrap().float_value.unwrap() - 75.0).abs() < 1e-9);
        assert!((AnimationEvaluator::evaluate_track(&looped, 2_250_000).unwrap().float_value.unwrap() - 25.0).abs() < 1e-9);

        // PingPong
        let pp = make_track(ExtrapolationMode::PingPong, ExtrapolationMode::PingPong);
        assert!((AnimationEvaluator::evaluate_track(&pp, 750_000).unwrap().float_value.unwrap() - 25.0).abs() < 1e-9);
        assert!((AnimationEvaluator::evaluate_track(&pp, 2_250_000).unwrap().float_value.unwrap() - 75.0).abs() < 1e-9);
        assert!((AnimationEvaluator::evaluate_track(&pp, 3_000_000).unwrap().float_value.unwrap() - 0.0).abs() < 1e-9);
        assert!((AnimationEvaluator::evaluate_track(&pp, 3_250_000).unwrap().float_value.unwrap() - 25.0).abs() < 1e-9);
    }

    #[test]
    fn json_v2_round_trip_preserves_unknown_extra_fields() {
        let json = r##"{
          "tracks": [
            {
              "id": "trk_1",
              "propertyId": "transform.rotation",
              "valueType": "Float",
              "extrapolationBefore": "Hold",
              "extrapolationAfter": "PingPong",
              "futureTrackMeta": 42,
              "keyframes": [
                {
                  "id": "kf_1",
                  "timeUs": 0,
                  "value": { "type": "Float", "floatValue": 0.0, "futureValTag": "ok" },
                  "interpolation": "CubicBezier",
                  "easing": { "preset": "CustomBezier", "x1": 0.2, "y1": 0.0, "x2": 0.3, "y2": 1.4, "futureEase": true },
                  "futureKf": "keep"
                },
                {
                  "id": "kf_2",
                  "timeUs": 1000000,
                  "value": { "type": "Float", "floatValue": 180.0 },
                  "interpolation": "Linear",
                  "easing": { "preset": "Linear", "x1": 0.0, "y1": 0.0, "x2": 1.0, "y2": 1.0 }
                }
              ]
            }
          ],
          "futureRoot": "v3_data"
        }"##;

        let parsed: ClipAnimation = serde_json::from_str(json).unwrap();
        assert_eq!(parsed.extra.get("futureRoot"), Some(&serde_json::json!("v3_data")));
        assert_eq!(parsed.tracks[0].extra.get("futureTrackMeta"), Some(&serde_json::json!(42)));
        assert_eq!(parsed.tracks[0].keyframes[0].extra.get("futureKf"), Some(&serde_json::json!("keep")));
        assert_eq!(parsed.tracks[0].keyframes[0].value.extra.get("futureValTag"), Some(&serde_json::json!("ok")));
        assert_eq!(parsed.tracks[0].keyframes[0].easing.extra.get("futureEase"), Some(&serde_json::json!(true)));

        let serialized = serde_json::to_string(&parsed).unwrap();
        let reparsed: ClipAnimation = serde_json::from_str(&serialized).unwrap();
        assert_eq!(parsed, reparsed);
    }

    #[test]
    fn clip_composition_order_static_then_animation_then_audio_modulation() {
        let mut mf = ModulatedFloat::constant(10.0);
        mf.modulations.push(ModulationEntry {
            source: "AudioBass".to_owned(),
            amount: 20.0,
            min: None,
            max: None,
            smoothing: None,
        });
        let clip = Clip {
            id: "c1".to_owned(),
            name: "c1".to_owned(),
            clip_type: TrackType::Image,
            asset_id: None,
            enabled: true,
            start_us: 0,
            duration_us: 2_000_000,
            source_in_us: 0,
            source_out_us: 2_000_000,
            timing_behavior: crate::TimingBehavior::FixedDuration,
            end_behavior: EndBehavior::HoldLastFrame,
            fit_mode: None,
            crop: None,
            playback_speed: 1.0,
            volume: 1.0,
            video_audio: None,
            transform: None,
            visualizer: None,
            effect: None,
            text: None,
            image_filter: None,
            animation: Some(ClipAnimation {
                tracks: vec![AnimationTrack {
                    property_id: "transform.rotation".to_owned(),
                    value_type: PropertyValueType::Float,
                    keyframes: vec![
                        kf_float(0, 0.0, InterpolationMode::Linear, EasingDefinition::default()),
                        kf_float(1_000_000, 100.0, InterpolationMode::Linear, EasingDefinition::default()),
                    ],
                    ..AnimationTrack::default()
                }],
                extra: BTreeMap::new(),
            }),
        };

        let audio = AudioSignalSnapshot {
            bass: 0.5,
            mid: 0.0,
            treble: 0.0,
            beat_pulse: 0.0,
        };
        // Track at 500_000us -> 50.0, plus AudioBass 0.5 * 20.0 = 10.0 -> 60.0!
        let val = clip.eval_float_prop("transform.rotation", 500_000, 10.0, Some((&mf, audio)));
        assert!((val - 60.0).abs() < 1e-9);
    }
}
