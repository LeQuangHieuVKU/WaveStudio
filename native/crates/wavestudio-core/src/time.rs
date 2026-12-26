use serde::{Deserialize, Serialize};

/// Canonical timestamp unit across WaveStudio: signed integer microseconds.
pub type TimeUs = i64;

pub const US_PER_SECOND: TimeUs = 1_000_000;
pub const US_PER_MILLI: TimeUs = 1_000;

/// Reference canvas short edge (1080p) used for aspect-invariant scaling of
/// visualizer sizes and text font sizes (Spec Sections 8.3 & 10.4).
pub const REFERENCE_SHORT_EDGE: f64 = 1080.0;

/// Source playback end behavior when a clip's timeline span exceeds its source range.
/// Orthogonal to `TimingBehavior` (`FixedDuration` vs `FullTrack`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum EndBehavior {
    #[default]
    Loop,
    HoldLastFrame,
    StopHide,
}

/// Visual fit mode for Image, GIF, and Video layers on the canvas.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub enum FitMode {
    #[default]
    Cover,
    Contain,
    Stretch,
    Custom,
}

/// Exact integer microsecond duration of one frame at `fps` (clamps `fps == 0` to `1`).
pub fn frame_duration_us(fps: u32) -> TimeUs {
    US_PER_SECOND / i64::from(fps.max(1))
}

/// Deterministic timestamp offset for `frame_index` at `fps` using integer math (Spec Section 11.2).
pub fn frame_index_to_time_us(frame_index: u64, fps: u32) -> TimeUs {
    let denom = i128::from(fps.max(1));
    let num = i128::from(frame_index) * i128::from(US_PER_SECOND);
    (num / denom) as TimeUs
}

/// Deterministic timestamp for `frame_index` within an export/playback range starting at `range_start_us`.
pub fn range_frame_time_us(range_start_us: TimeUs, frame_index: u64, fps: u32) -> TimeUs {
    range_start_us.saturating_add(frame_index_to_time_us(frame_index, fps))
}

/// Deterministic total frame count for a duration in microseconds (Spec Section 11.2).
pub fn duration_to_total_frames(duration_us: TimeUs, fps: u32) -> u64 {
    if duration_us <= 0 || fps == 0 {
        return 0;
    }
    let num = (duration_us as u128) * u128::from(fps);
    (num / (US_PER_SECOND as u128)) as u64
}

/// Deterministic frame index for a non-negative timestamp in microseconds.
pub fn time_us_to_frame_index(time_us: TimeUs, fps: u32) -> u64 {
    duration_to_total_frames(time_us, fps)
}

/// Computes the deterministic media source timestamp given a clip-local timestamp
/// (`>= 0`), source trim range `[source_in_us, source_out_us)`, `playback_speed`, and `EndBehavior`.
///
/// Matches Spec Section 9.6 exactly.
pub fn compute_source_time_local_us(
    clip_local_us: TimeUs,
    source_in_us: TimeUs,
    source_out_us: TimeUs,
    playback_speed: f64,
    end_behavior: EndBehavior,
) -> Option<TimeUs> {
    let local_clamped = clip_local_us.max(0);
    let speed = if playback_speed.is_finite() && playback_speed > 0.0 {
        playback_speed
    } else {
        1.0
    };
    let scaled_us = ((local_clamped as f64) * speed) as i64;
    let range_us = (source_out_us - source_in_us).max(1);

    match end_behavior {
        EndBehavior::Loop => Some(source_in_us + scaled_us.rem_euclid(range_us)),
        EndBehavior::HoldLastFrame => Some(source_in_us + scaled_us.min(range_us - 1)),
        EndBehavior::StopHide => {
            if scaled_us < range_us {
                Some(source_in_us + scaled_us)
            } else {
                None
            }
        }
    }
}

/// Computes the deterministic media source timestamp for a clip at `timeline_time_us`.
/// Returns `None` if `timeline_time_us` is outside the half-open interval
/// `[clip_start_us, clip_start_us + clip_duration_us)` or if `StopHide` has elapsed.
pub fn compute_source_time_us(
    timeline_time_us: TimeUs,
    clip_start_us: TimeUs,
    clip_duration_us: TimeUs,
    source_in_us: TimeUs,
    source_out_us: TimeUs,
    playback_speed: f64,
    end_behavior: EndBehavior,
) -> Option<TimeUs> {
    if clip_duration_us <= 0 {
        return None;
    }
    let clip_end_us = clip_start_us.saturating_add(clip_duration_us);
    if timeline_time_us < clip_start_us || timeline_time_us >= clip_end_us {
        return None;
    }
    let clip_local_us = timeline_time_us - clip_start_us;
    compute_source_time_local_us(
        clip_local_us,
        source_in_us,
        source_out_us,
        playback_speed,
        end_behavior,
    )
}

/// Short-edge scale factor `min(width, height) / 1080.0` (Spec Sections 8.3 & 10.4).
pub fn short_edge_scale(width: u32, height: u32) -> f64 {
    f64::from(width.min(height)) / REFERENCE_SHORT_EDGE
}

/// Scales a 1080p-reference metric (e.g. `visualizer.size` or `text.fontSize`)
/// proportionally to the target canvas short edge.
pub fn scale_by_short_edge(reference_value: f64, width: u32, height: u32) -> f64 {
    reference_value * short_edge_scale(width, height)
}

/// Converts normalized `[0..1]` canvas coordinates into target pixel coordinates.
pub fn normalized_to_pixel(norm_x: f64, norm_y: f64, width: u32, height: u32) -> (f64, f64) {
    (norm_x * f64::from(width), norm_y * f64::from(height))
}

/// Converts pixel coordinates into normalized `[0..1]` canvas coordinates.
pub fn pixel_to_normalized(px_x: f64, px_y: f64, width: u32, height: u32) -> (f64, f64) {
    let nx = if width == 0 {
        0.0
    } else {
        px_x / f64::from(width)
    };
    let ny = if height == 0 {
        0.0
    } else {
        px_y / f64::from(height)
    };
    (nx, ny)
}

/// Computes the centered letterboxed/pillarboxed `(x, y, w, h)` rectangle preserving
/// `content_w / content_h` inside `(viewport_w, viewport_h)`.
pub fn compute_aspect_fitted_rect(
    content_w: u32,
    content_h: u32,
    viewport_w: u32,
    viewport_h: u32,
) -> (u32, u32, u32, u32) {
    if viewport_w == 0 || viewport_h == 0 {
        return (0, 0, 0, 0);
    }
    if content_w == 0 || content_h == 0 {
        return (0, 0, viewport_w, viewport_h);
    }

    let cw = u64::from(content_w);
    let ch = u64::from(content_h);
    let vw = u64::from(viewport_w);
    let vh = u64::from(viewport_h);

    let (rect_w, rect_h) = if cw * vh >= vw * ch {
        // Content is wider than or equal to viewport aspect: fit width.
        let rw = viewport_w;
        let rh = (((vw * ch) + (cw / 2)) / cw).clamp(1, vh) as u32;
        (rw, rh)
    } else {
        // Content is taller than viewport aspect: fit height.
        let rh = viewport_h;
        let rw = (((vh * cw) + (ch / 2)) / ch).clamp(1, vw) as u32;
        (rw, rh)
    };

    let x = (viewport_w - rect_w) / 2;
    let y = (viewport_h - rect_h) / 2;
    (x, y, rect_w, rect_h)
}

/// Computes rendered `(width, height)` in pixels for media of `(src_w, src_h)` fitted
/// into `(dst_w, dst_h)` using `FitMode`.
pub fn fit_dimensions(
    src_w: u32,
    src_h: u32,
    dst_w: u32,
    dst_h: u32,
    mode: FitMode,
) -> (f64, f64) {
    let dw = f64::from(dst_w);
    let dh = f64::from(dst_h);
    if src_w == 0 || src_h == 0 || dst_w == 0 || dst_h == 0 {
        return (dw, dh);
    }
    let sw = f64::from(src_w);
    let sh = f64::from(src_h);
    match mode {
        FitMode::Stretch => (dw, dh),
        FitMode::Custom => (sw, sh),
        FitMode::Cover => {
            let scale = (dw / sw).max(dh / sh);
            (sw * scale, sh * scale)
        }
        FitMode::Contain => {
            let scale = (dw / sw).min(dh / sh);
            (sw * scale, sh * scale)
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn frame_and_timestamp_conversions_are_deterministic_even_for_3h_mixes() {
        assert_eq!(frame_duration_us(60), 16_666);
        assert_eq!(frame_duration_us(30), 33_333);

        // 60 FPS exact seconds
        assert_eq!(frame_index_to_time_us(0, 60), 0);
        assert_eq!(frame_index_to_time_us(60, 60), 1_000_000);
        assert_eq!(frame_index_to_time_us(1, 60), 16_666);
        assert_eq!(frame_index_to_time_us(3, 60), 50_000);

        // 3-hour mix = 10,800 seconds = 648,000 frames at 60 FPS
        let three_hours_us: TimeUs = 3 * 3600 * US_PER_SECOND;
        assert_eq!(duration_to_total_frames(three_hours_us, 60), 648_000);
        assert_eq!(frame_index_to_time_us(648_000, 60), three_hours_us);
        assert_eq!(time_us_to_frame_index(three_hours_us, 60), 648_000);

        // Work area offset
        assert_eq!(range_frame_time_us(5_000_000, 30, 30), 6_000_000);

        // Zero/negative guards
        assert_eq!(duration_to_total_frames(0, 60), 0);
        assert_eq!(duration_to_total_frames(-100, 60), 0);
        assert_eq!(duration_to_total_frames(1_000_000, 0), 0);
    }

    #[test]
    fn end_behavior_loop_wraps_deterministically_with_rem_euclid() {
        // 15s source clip trimmed to [2s, 12s) -> range 10s, placed at [5s, 65s)
        let start = 5_000_000;
        let dur = 60_000_000;
        let src_in = 2_000_000;
        let src_out = 12_000_000;

        // Before clip start -> None
        assert_eq!(
            compute_source_time_us(4_999_999, start, dur, src_in, src_out, 1.0, EndBehavior::Loop),
            None
        );
        // At clip start -> source_in
        assert_eq!(
            compute_source_time_us(5_000_000, start, dur, src_in, src_out, 1.0, EndBehavior::Loop),
            Some(2_000_000)
        );
        // Exact loop wrap at local 10s -> back to source_in (2s)
        assert_eq!(
            compute_source_time_us(15_000_000, start, dur, src_in, src_out, 1.0, EndBehavior::Loop),
            Some(2_000_000)
        );
        // Local 23.5s -> 23.5 % 10 = 3.5s -> source 5.5s
        assert_eq!(
            compute_source_time_us(28_500_000, start, dur, src_in, src_out, 1.0, EndBehavior::Loop),
            Some(5_500_000)
        );
        // 2x playback speed: local 6s -> scaled 12s -> 12 % 10 = 2s -> source 4s
        assert_eq!(
            compute_source_time_us(11_000_000, start, dur, src_in, src_out, 2.0, EndBehavior::Loop),
            Some(4_000_000)
        );
        // At exact clip end -> None (half-open)
        assert_eq!(
            compute_source_time_us(65_000_000, start, dur, src_in, src_out, 1.0, EndBehavior::Loop),
            None
        );
    }

    #[test]
    fn end_behavior_hold_last_frame_clamps_to_source_out_minus_one() {
        let start = 0;
        let dur = 30_000_000;
        let src_in = 1_000_000;
        let src_out = 6_000_000; // 5s range

        assert_eq!(
            compute_source_time_us(
                3_000_000,
                start,
                dur,
                src_in,
                src_out,
                1.0,
                EndBehavior::HoldLastFrame
            ),
            Some(4_000_000)
        );
        // Past 5s -> holds at source_out - 1
        assert_eq!(
            compute_source_time_us(
                10_000_000,
                start,
                dur,
                src_in,
                src_out,
                1.0,
                EndBehavior::HoldLastFrame
            ),
            Some(5_999_999)
        );
    }

    #[test]
    fn end_behavior_stop_hide_returns_none_after_source_range() {
        let start = 1_000_000;
        let dur = 20_000_000;
        let src_in = 0;
        let src_out = 5_000_000;

        assert_eq!(
            compute_source_time_us(
                5_999_999,
                start,
                dur,
                src_in,
                src_out,
                1.0,
                EndBehavior::StopHide
            ),
            Some(4_999_999)
        );
        assert_eq!(
            compute_source_time_us(
                6_000_000,
                start,
                dur,
                src_in,
                src_out,
                1.0,
                EndBehavior::StopHide
            ),
            None
        );
    }

    #[test]
    fn short_edge_scaling_and_normalized_coords_have_aspect_parity() {
        // 16:9, 9:16, and 1:1 at 1080p all have short edge == 1080 -> scale == 1.0
        assert!((short_edge_scale(1920, 1080) - 1.0).abs() < 1e-12);
        assert!((short_edge_scale(1080, 1920) - 1.0).abs() < 1e-12);
        assert!((short_edge_scale(1080, 1080) - 1.0).abs() < 1e-12);

        // 720p across all 3 aspect ratios -> short edge == 720 -> scale == 2/3
        let s_16_9 = scale_by_short_edge(42.0, 1280, 720);
        let s_9_16 = scale_by_short_edge(42.0, 720, 1280);
        let s_1_1 = scale_by_short_edge(42.0, 720, 720);
        assert!((s_16_9 - 28.0).abs() < 1e-12);
        assert!((s_9_16 - 28.0).abs() < 1e-12);
        assert!((s_1_1 - 28.0).abs() < 1e-12);

        // Half-res preview (960x540) -> 0.5x
        assert!((scale_by_short_edge(42.0, 960, 540) - 21.0).abs() < 1e-12);

        // Normalized <-> pixel round-trip
        let (px, py) = normalized_to_pixel(0.5, 0.84, 1920, 1080);
        assert!((px - 960.0).abs() < 1e-12);
        assert!((py - 907.2).abs() < 1e-12);
        let (nx, ny) = pixel_to_normalized(px, py, 1920, 1080);
        assert!((nx - 0.5).abs() < 1e-12);
        assert!((ny - 0.84).abs() < 1e-12);

        // Aspect-fitted rect for 9:16 canvas inside 16:9 viewport
        let (x, y, rw, rh) = compute_aspect_fitted_rect(1080, 1920, 640, 360);
        assert_eq!(rh, 360);
        assert_eq!(rw, 203); // round(360 * 9 / 16) = 202.5 -> 203
        assert_eq!(y, 0);
        assert_eq!(x, (640 - 203) / 2);

        // FitMode Cover / Contain
        let (cw, ch) = fit_dimensions(1920, 1080, 1080, 1920, FitMode::Cover);
        assert!((ch - 1920.0).abs() < 1e-9);
        assert!(cw > 1080.0);
        let (nw, nh) = fit_dimensions(1920, 1080, 1080, 1920, FitMode::Contain);
        assert!((nw - 1080.0).abs() < 1e-9);
        assert!(nh < 1920.0);
    }
}
