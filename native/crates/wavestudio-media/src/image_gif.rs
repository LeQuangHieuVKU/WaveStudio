use std::fs::File;
use std::io::BufReader;
use std::path::Path;

use image::codecs::gif::GifDecoder;
use image::{AnimationDecoder, ImageFormat, ImageReader};
use wavestudio_core::{compute_source_time_us, EndBehavior, TimeUs};

use crate::MediaError;

/// Default frame delay used when a GIF frame encodes a 0 ms delay (standard 100 ms fallback).
pub const DEFAULT_ZERO_GIF_DELAY_US: TimeUs = 100_000;
/// Minimum non-zero GIF frame delay (10 ms = 1 centisecond, GIF89a resolution).
pub const MIN_GIF_DELAY_US: TimeUs = 10_000;

/// Decoded RGBA8 still image (PNG, JPEG, WebP, BMP).
#[derive(Debug, Clone)]
pub struct DecodedImage {
    pub width: u32,
    pub height: u32,
    pub rgba: Vec<u8>,
}

/// Decodes a still image (`PNG`, `JPG/JPEG`, `WebP`, `BMP`) into tightly-packed RGBA8 pixels.
pub fn decode_still_image(path: &Path) -> Result<DecodedImage, MediaError> {
    if !path.is_file() {
        return Err(MediaError::MediaNotFound(path.to_path_buf()));
    }

    let reader = ImageReader::open(path)?
        .with_guessed_format()
        .map_err(MediaError::Io)?;

    let fmt = reader.format().ok_or_else(|| {
        MediaError::MediaDecode(format!("unrecognized image format: {}", path.display()))
    })?;
    if !matches!(
        fmt,
        ImageFormat::Png | ImageFormat::Jpeg | ImageFormat::WebP | ImageFormat::Bmp
    ) {
        return Err(MediaError::MediaDecode(format!(
            "unsupported still image format {fmt:?} for {}",
            path.display()
        )));
    }

    let rgba_img = reader
        .decode()
        .map_err(|e| MediaError::MediaDecode(format!("image decode failed: {e}")))?
        .to_rgba8();

    let (width, height) = rgba_img.dimensions();
    Ok(DecodedImage {
        width,
        height,
        rgba: rgba_img.into_raw(),
    })
}

/// Single composited RGBA8 frame of an animated GIF with exact timing metadata.
#[derive(Debug, Clone)]
pub struct GifFrame {
    pub delay_us: TimeUs,
    pub cumulative_start_us: TimeUs,
    pub rgba: Vec<u8>,
}

/// Decoded animated GIF frame sequence with O(log N) deterministic timestamp lookup.
#[derive(Debug, Clone)]
pub struct DecodedGif {
    pub width: u32,
    pub height: u32,
    pub total_duration_us: TimeUs,
    pub frames: Vec<GifFrame>,
}

impl DecodedGif {
    /// Resolves the deterministic frame index at `timeline_time_us` respecting `source_in_us`,
    /// `source_out_us`, `playback_speed`, and `EndBehavior` (`Loop` / `HoldLastFrame` / `StopHide`).
    #[allow(clippy::too_many_arguments)]
    pub fn frame_index_at(
        &self,
        timeline_time_us: TimeUs,
        clip_start_us: TimeUs,
        clip_duration_us: TimeUs,
        source_in_us: TimeUs,
        source_out_us: TimeUs,
        playback_speed: f64,
        end_behavior: EndBehavior,
    ) -> Option<usize> {
        if self.frames.is_empty() || self.total_duration_us <= 0 {
            return None;
        }
        let effective_in = source_in_us.clamp(0, self.total_duration_us - 1);
        let effective_out = if source_out_us > effective_in {
            source_out_us.min(self.total_duration_us)
        } else {
            self.total_duration_us
        };

        let source_t_us = compute_source_time_us(
            timeline_time_us,
            clip_start_us,
            clip_duration_us,
            effective_in,
            effective_out,
            playback_speed,
            end_behavior,
        )?;

        let idx = self
            .frames
            .partition_point(|f| f.cumulative_start_us <= source_t_us);
        Some(idx.saturating_sub(1).min(self.frames.len() - 1))
    }

    #[allow(clippy::too_many_arguments)]
    pub fn frame_at(
        &self,
        timeline_time_us: TimeUs,
        clip_start_us: TimeUs,
        clip_duration_us: TimeUs,
        source_in_us: TimeUs,
        source_out_us: TimeUs,
        playback_speed: f64,
        end_behavior: EndBehavior,
    ) -> Option<&GifFrame> {
        let idx = self.frame_index_at(
            timeline_time_us,
            clip_start_us,
            clip_duration_us,
            source_in_us,
            source_out_us,
            playback_speed,
            end_behavior,
        )?;
        self.frames.get(idx)
    }
}

/// Decodes an animated GIF into its indexed RGBA8 frame sequence with per-frame durations.
pub fn decode_animated_gif(path: &Path) -> Result<DecodedGif, MediaError> {
    if !path.is_file() {
        return Err(MediaError::MediaNotFound(path.to_path_buf()));
    }

    let file = File::open(path)?;
    let decoder = GifDecoder::new(BufReader::new(file))
        .map_err(|e| MediaError::MediaDecode(format!("GIF header decode failed: {e}")))?;

    let mut frames = Vec::new();
    let mut cumulative_us: TimeUs = 0;
    let mut width = 0u32;
    let mut height = 0u32;

    for frame_res in decoder.into_frames() {
        let frame = frame_res
            .map_err(|e| MediaError::MediaDecode(format!("GIF frame decode failed: {e}")))?;
        let (numer, denom) = frame.delay().numer_denom_ms();
        let delay_us = if numer == 0 {
            DEFAULT_ZERO_GIF_DELAY_US
        } else {
            let us = (i128::from(numer) * 1_000) / i128::from(denom.max(1));
            (us as TimeUs).max(MIN_GIF_DELAY_US)
        };

        let buf = frame.into_buffer();
        if width == 0 {
            let (w, h) = buf.dimensions();
            width = w;
            height = h;
        }
        frames.push(GifFrame {
            delay_us,
            cumulative_start_us: cumulative_us,
            rgba: buf.into_raw(),
        });
        cumulative_us = cumulative_us.saturating_add(delay_us);
    }

    if frames.is_empty() {
        return Err(MediaError::MediaDecode(format!(
            "GIF contains zero frames: {}",
            path.display()
        )));
    }

    Ok(DecodedGif {
        width,
        height,
        total_duration_us: cumulative_us,
        frames,
    })
}
