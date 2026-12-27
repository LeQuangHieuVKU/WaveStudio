use std::collections::HashMap;

use cosmic_text::{
    Align, Attrs, Buffer, Color, Family, FontSystem, Metrics, Shaping, SwashCache, Weight,
};
use wavestudio_core::{scale_by_short_edge, TextAlignment, TextConfig, TextWeight};

use crate::color::parse_hex_rgba_u8;

const MAX_CACHED_TEXT_ENTRIES: usize = 64;

#[derive(Debug, Clone, PartialEq, Eq, Hash)]
struct TextCacheKey {
    content: String,
    font_family: String,
    font_size_bits: u32,
    weight: u8,
    alignment: u8,
    color_rgba: [u8; 4],
}

pub(crate) struct CachedTextEntry {
    pub width: u32,
    pub height: u32,
    pub _texture: wgpu::Texture,
    pub view: wgpu::TextureView,
}

/// Cached `cosmic-text` + `fontdb` glyph texture rasterizer scaled strictly by
/// `min(target_width, target_height) / 1080.0` (Spec Sections 8.3 & 10.4).
pub(crate) struct TextRasterizer {
    font_system: FontSystem,
    swash_cache: SwashCache,
    cache: HashMap<TextCacheKey, CachedTextEntry>,
}

impl TextRasterizer {
    pub fn new() -> Self {
        Self {
            font_system: FontSystem::new(),
            swash_cache: SwashCache::new(),
            cache: HashMap::new(),
        }
    }

    pub fn get_or_rasterize(
        &mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        cfg: &TextConfig,
        target_width: u32,
        target_height: u32,
    ) -> Option<&CachedTextEntry> {
        if cfg.content.is_empty() {
            return None;
        }

        let scaled_font_size =
            (scale_by_short_edge(cfg.font_size.max(4.0), target_width, target_height) as f32)
                .max(6.0);
        let color_rgba = parse_hex_rgba_u8(&cfg.color);

        let key = TextCacheKey {
            content: cfg.content.clone(),
            font_family: cfg.font_family.clone(),
            font_size_bits: scaled_font_size.to_bits(),
            weight: match cfg.font_weight {
                TextWeight::Regular => 0,
                TextWeight::Medium => 1,
                TextWeight::SemiBold => 2,
                TextWeight::Bold => 3,
            },
            alignment: match cfg.alignment {
                TextAlignment::Left => 0,
                TextAlignment::Center => 1,
                TextAlignment::Right => 2,
            },
            color_rgba,
        };

        if !self.cache.contains_key(&key) {
            if self.cache.len() >= MAX_CACHED_TEXT_ENTRIES {
                self.cache.clear();
            }

            let (tex_w, tex_h, rgba_pixels) =
                self.rasterize_text(cfg, scaled_font_size, color_rgba);

            let texture = device.create_texture(&wgpu::TextureDescriptor {
                label: Some("cached_text_texture"),
                size: wgpu::Extent3d {
                    width: tex_w,
                    height: tex_h,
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
                    texture: &texture,
                    mip_level: 0,
                    origin: wgpu::Origin3d::ZERO,
                    aspect: wgpu::TextureAspect::All,
                },
                &rgba_pixels,
                wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(tex_w * 4),
                    rows_per_image: Some(tex_h),
                },
                wgpu::Extent3d {
                    width: tex_w,
                    height: tex_h,
                    depth_or_array_layers: 1,
                },
            );

            let view = texture.create_view(&wgpu::TextureViewDescriptor::default());
            self.cache.insert(
                key.clone(),
                CachedTextEntry {
                    width: tex_w,
                    height: tex_h,
                    _texture: texture,
                    view,
                },
            );
        }

        self.cache.get(&key)
    }

    pub fn get_cached(
        &self,
        content: &str,
        font_family: &str,
        font_size_bits: u32,
        weight: u8,
        alignment: u8,
        color_rgba: [u8; 4],
    ) -> Option<&CachedTextEntry> {
        let key = TextCacheKey {
            content: content.to_owned(),
            font_family: font_family.to_owned(),
            font_size_bits,
            weight,
            alignment,
            color_rgba,
        };
        self.cache.get(&key)
    }

    fn rasterize_text(
        &mut self,
        cfg: &TextConfig,
        font_size: f32,
        rgba: [u8; 4],
    ) -> (u32, u32, Vec<u8>) {
        let line_height = (font_size * 1.35).ceil().max(font_size + 2.0);
        let mut buffer = Buffer::new(&mut self.font_system, Metrics::new(font_size, line_height));

        let line_count = cfg.content.lines().count().max(1);
        let longest_line_chars = cfg
            .content
            .lines()
            .map(|l| l.chars().count())
            .max()
            .unwrap_or(1)
            .max(1);
        let max_w = (font_size * longest_line_chars as f32 * 1.15)
            .ceil()
            .clamp(64.0, 4096.0);
        let max_h = (line_height * (line_count as f32 + 1.0))
            .ceil()
            .clamp(32.0, 2048.0);
        buffer.set_size(&mut self.font_system, Some(max_w), Some(max_h));

        let weight = match cfg.font_weight {
            TextWeight::Regular => Weight::NORMAL,
            TextWeight::Medium => Weight::MEDIUM,
            TextWeight::SemiBold => Weight::SEMIBOLD,
            TextWeight::Bold => Weight::BOLD,
        };
        let family = if cfg.font_family.trim().is_empty() {
            Family::SansSerif
        } else {
            Family::Name(cfg.font_family.trim())
        };
        let attrs = Attrs::new().family(family).weight(weight);
        let align = match cfg.alignment {
            TextAlignment::Left => Align::Left,
            TextAlignment::Center => Align::Center,
            TextAlignment::Right => Align::Right,
        };

        buffer.set_text(&mut self.font_system, &cfg.content, attrs, Shaping::Advanced);
        for line in buffer.lines.iter_mut() {
            line.set_align(Some(align));
        }
        buffer.shape_until_scroll(&mut self.font_system, false);

        let pad: i32 = 8;
        let scratch_w = (max_w as i32 + pad * 2).max(16) as usize;
        let scratch_h = (max_h as i32 + pad * 2).max(16) as usize;
        let mut scratch = vec![0u8; scratch_w * scratch_h * 4];

        let mut min_x = scratch_w;
        let mut max_x = 0usize;
        let mut min_y = scratch_h;
        let mut max_y = 0usize;
        let mut any_pixel = false;

        let text_color = Color::rgba(rgba[0], rgba[1], rgba[2], rgba[3]);
        buffer.draw(
            &mut self.font_system,
            &mut self.swash_cache,
            text_color,
            |x, y, w, h, color| {
                let (r, g, b, a) = color.as_rgba_tuple();
                if a == 0 {
                    return;
                }
                for dy in 0..(h as i32) {
                    let py = y + dy + pad;
                    if py < 0 || py >= scratch_h as i32 {
                        continue;
                    }
                    let py_u = py as usize;
                    for dx in 0..(w as i32) {
                        let px = x + dx + pad;
                        if px < 0 || px >= scratch_w as i32 {
                            continue;
                        }
                        let px_u = px as usize;
                        let idx = (py_u * scratch_w + px_u) * 4;
                        let src_a = f32::from(a) / 255.0;
                        let dst_a = f32::from(scratch[idx + 3]) / 255.0;
                        let out_a = src_a + dst_a * (1.0 - src_a);
                        if out_a > 0.0 {
                            let blend = |s: u8, d: u8| -> u8 {
                                let v = ((f32::from(s) * src_a)
                                    + (f32::from(d) * dst_a * (1.0 - src_a)))
                                    / out_a;
                                v.round().clamp(0.0, 255.0) as u8
                            };
                            scratch[idx] = blend(r, scratch[idx]);
                            scratch[idx + 1] = blend(g, scratch[idx + 1]);
                            scratch[idx + 2] = blend(b, scratch[idx + 2]);
                            scratch[idx + 3] = (out_a * 255.0).round().clamp(0.0, 255.0) as u8;
                            any_pixel = true;
                            min_x = min_x.min(px_u);
                            max_x = max_x.max(px_u);
                            min_y = min_y.min(py_u);
                            max_y = max_y.max(py_u);
                        }
                    }
                }
            },
        );

        if !any_pixel {
            let fallback_h = (font_size * 0.72).round().max(4.0) as u32;
            let fallback_w = (fallback_h * 6).max(16);
            let mut pixels = vec![0u8; (fallback_w * fallback_h * 4) as usize];
            for px in pixels.chunks_exact_mut(4) {
                px.copy_from_slice(&rgba);
            }
            return (fallback_w, fallback_h, pixels);
        }

        let crop_w = (max_x - min_x + 1) as u32;
        let crop_h = (max_y - min_y + 1) as u32;
        let mut cropped = vec![0u8; (crop_w * crop_h * 4) as usize];
        for row in 0..(crop_h as usize) {
            let src_start = ((min_y + row) * scratch_w + min_x) * 4;
            let dst_start = row * (crop_w as usize) * 4;
            let row_bytes = (crop_w as usize) * 4;
            cropped[dst_start..dst_start + row_bytes]
                .copy_from_slice(&scratch[src_start..src_start + row_bytes]);
        }

        (crop_w, crop_h, cropped)
    }
}
