use std::collections::HashMap;

use cosmic_text::{
    Align, Attrs, Buffer, Color, Family, FontSystem, Metrics, Shaping, Style, SwashCache, Weight,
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
    is_italic: bool,
    uppercase: bool,
    alignment: u8,
    color_rgba: [u8; 4],
    stroke_width_bits: u32,
    stroke_rgba: [u8; 4],
    shadow_enabled: bool,
    shadow_rgba: [u8; 4],
}

pub(crate) struct CachedTextEntry {
    pub width: u32,
    pub height: u32,
    pub _texture: wgpu::Texture,
    pub view: wgpu::TextureView,
}

/// Cached `cosmic-text` + `fontdb` glyph texture rasterizer scaled strictly by
/// `min(target_width, target_height) / 1080.0` (Spec Sections 8.3 & 10.4).
/// Supports Bold/Weight, Italic, Uppercase, crisp Stroke/Outline, and Drop Shadow.
pub(crate) struct TextRasterizer {
    font_system: FontSystem,
    swash_cache: SwashCache,
    cache: HashMap<TextCacheKey, CachedTextEntry>,
}

impl TextRasterizer {
    pub fn new() -> Self {
        let mut font_system = FontSystem::new();
        Self::load_bundled_fonts(&mut font_system);
        Self {
            font_system,
            swash_cache: SwashCache::new(),
            cache: HashMap::new(),
        }
    }

    fn load_bundled_fonts(font_system: &mut FontSystem) {
        let mut candidates = Vec::new();
        if let Ok(exe) = std::env::current_exe() {
            if let Some(exe_dir) = exe.parent() {
                candidates.push(exe_dir.join("Assets").join("Fonts"));
                // Also probe workspace root during cargo test / dev runs
                for ancestor in exe_dir.ancestors().take(6) {
                    let dev_fonts = ancestor
                        .join("src")
                        .join("WaveStudio.App")
                        .join("Assets")
                        .join("Fonts");
                    if dev_fonts.is_dir() {
                        candidates.push(dev_fonts);
                        break;
                    }
                }
            }
        }
        if let Ok(cwd) = std::env::current_dir() {
            candidates.push(cwd.join("Assets").join("Fonts"));
            candidates.push(cwd.join("src").join("WaveStudio.App").join("Assets").join("Fonts"));
        }

        for dir in candidates {
            if dir.is_dir() {
                font_system.db_mut().load_fonts_dir(&dir);
                break;
            }
        }
    }

    fn build_key(cfg: &TextConfig, target_width: u32, target_height: u32) -> (TextCacheKey, f32, f32) {
        let scaled_font_size =
            (scale_by_short_edge(cfg.font_size.max(4.0), target_width, target_height) as f32)
                .max(6.0);
        let scaled_stroke =
            (scale_by_short_edge(cfg.stroke_width_px.clamp(0.0, 12.0), target_width, target_height)
                as f32)
                .max(0.0);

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
            is_italic: cfg.is_italic,
            uppercase: cfg.uppercase,
            alignment: match cfg.alignment {
                TextAlignment::Left => 0,
                TextAlignment::Center => 1,
                TextAlignment::Right => 2,
            },
            color_rgba: parse_hex_rgba_u8(&cfg.color),
            stroke_width_bits: scaled_stroke.to_bits(),
            stroke_rgba: parse_hex_rgba_u8(&cfg.stroke_color),
            shadow_enabled: cfg.shadow_enabled,
            shadow_rgba: parse_hex_rgba_u8(&cfg.shadow_color),
        };
        (key, scaled_font_size, scaled_stroke)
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

        let (key, scaled_font_size, scaled_stroke) = Self::build_key(cfg, target_width, target_height);

        if !self.cache.contains_key(&key) {
            if self.cache.len() >= MAX_CACHED_TEXT_ENTRIES {
                self.cache.clear();
            }

            let (tex_w, tex_h, rgba_pixels) = self.rasterize_text(
                cfg,
                scaled_font_size,
                key.color_rgba,
                scaled_stroke,
                key.stroke_rgba,
                key.shadow_rgba,
            );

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
        cfg: &TextConfig,
        target_width: u32,
        target_height: u32,
    ) -> Option<&CachedTextEntry> {
        let (key, _, _) = Self::build_key(cfg, target_width, target_height);
        self.cache.get(&key)
    }

    fn rasterize_text(
        &mut self,
        cfg: &TextConfig,
        font_size: f32,
        rgba: [u8; 4],
        stroke_px: f32,
        stroke_rgba: [u8; 4],
        shadow_rgba: [u8; 4],
    ) -> (u32, u32, Vec<u8>) {
        let display_text = if cfg.uppercase {
            cfg.content.to_uppercase()
        } else {
            cfg.content.clone()
        };

        let line_height = (font_size * 1.35).ceil().max(font_size + 2.0);
        let mut buffer = Buffer::new(&mut self.font_system, Metrics::new(font_size, line_height));

        let line_count = display_text.lines().count().max(1);
        let longest_line_chars = display_text
            .lines()
            .map(|l| l.chars().count())
            .max()
            .unwrap_or(1)
            .max(1);
        let max_w = (font_size * longest_line_chars as f32 * 1.2)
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
        let style = if cfg.is_italic {
            Style::Italic
        } else {
            Style::Normal
        };
        let family = if cfg.font_family.trim().is_empty() {
            Family::SansSerif
        } else {
            Family::Name(cfg.font_family.trim())
        };
        let attrs = Attrs::new().family(family).weight(weight).style(style);
        let align = match cfg.alignment {
            TextAlignment::Left => Align::Left,
            TextAlignment::Center => Align::Center,
            TextAlignment::Right => Align::Right,
        };

        buffer.set_text(&mut self.font_system, &display_text, attrs, Shaping::Advanced);
        for line in buffer.lines.iter_mut() {
            line.set_align(Some(align));
        }
        buffer.shape_until_scroll(&mut self.font_system, false);

        let stroke_i = stroke_px.round() as i32;
        let shadow_dx = if cfg.shadow_enabled {
            (font_size * 0.055).round().clamp(2.0, 12.0) as i32
        } else {
            0
        };
        let shadow_dy = if cfg.shadow_enabled {
            (font_size * 0.065).round().clamp(2.0, 14.0) as i32
        } else {
            0
        };
        let pad: i32 = 8 + stroke_i + shadow_dx.max(shadow_dy);
        let scratch_w = (max_w as i32 + pad * 2).max(16) as usize;
        let scratch_h = (max_h as i32 + pad * 2).max(16) as usize;

        // First rasterize clean glyph alpha mask
        let mut mask = vec![0u8; scratch_w * scratch_h];
        let mut min_x = scratch_w;
        let mut max_x = 0usize;
        let mut min_y = scratch_h;
        let mut max_y = 0usize;
        let mut any_pixel = false;

        let white_color = Color::rgba(255, 255, 255, 255);
        buffer.draw(
            &mut self.font_system,
            &mut self.swash_cache,
            white_color,
            |x, y, w, h, color| {
                let (_, _, _, a) = color.as_rgba_tuple();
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
                        let idx = py_u * scratch_w + px_u;
                        if a > mask[idx] {
                            mask[idx] = a;
                        }
                        any_pixel = true;
                        min_x = min_x.min(px_u);
                        max_x = max_x.max(px_u);
                        min_y = min_y.min(py_u);
                        max_y = max_y.max(py_u);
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

        // Expand tight crop bounds to encompass stroke + drop shadow
        let expand = stroke_i.max(0) as usize;
        let crop_min_x = min_x.saturating_sub(expand);
        let crop_min_y = min_y.saturating_sub(expand);
        let crop_max_x = (max_x + expand + shadow_dx.max(0) as usize).min(scratch_w - 1);
        let crop_max_y = (max_y + expand + shadow_dy.max(0) as usize).min(scratch_h - 1);

        let crop_w = (crop_max_x - crop_min_x + 1) as u32;
        let crop_h = (crop_max_y - crop_min_y + 1) as u32;
        let mut out = vec![0u8; (crop_w * crop_h * 4) as usize];

        let composite_pixel = |dst: &mut [u8], col: [u8; 4], alpha_scale: f32| {
            let src_a = (f32::from(col[3]) / 255.0) * alpha_scale;
            if src_a <= 0.001 {
                return;
            }
            let dst_a = f32::from(dst[3]) / 255.0;
            let out_a = src_a + dst_a * (1.0 - src_a);
            if out_a > 0.0 {
                for c in 0..3 {
                    let v = (f32::from(col[c]) * src_a + f32::from(dst[c]) * dst_a * (1.0 - src_a))
                        / out_a;
                    dst[c] = v.round().clamp(0.0, 255.0) as u8;
                }
                dst[3] = (out_a * 255.0).round().clamp(0.0, 255.0) as u8;
            }
        };

        let r_sq = (stroke_px * stroke_px).max(0.0);

        for ry in 0..(crop_h as usize) {
            let sy = crop_min_y + ry;
            for rx in 0..(crop_w as usize) {
                let sx = crop_min_x + rx;
                let dst = &mut out[((ry * crop_w as usize + rx) * 4)..][..4];

                // 1. Drop Shadow behind everything
                if cfg.shadow_enabled {
                    let sh_x = sx as i32 - shadow_dx;
                    let sh_y = sy as i32 - shadow_dy;
                    if sh_x >= 0 && sh_x < scratch_w as i32 && sh_y >= 0 && sh_y < scratch_h as i32 {
                        let sa = mask[sh_y as usize * scratch_w + sh_x as usize];
                        if sa > 0 {
                            composite_pixel(dst, shadow_rgba, (f32::from(sa) / 255.0) * 0.72);
                        }
                    }
                }

                // 2. Crisp circular Stroke / Outline
                if stroke_i > 0 {
                    let mut max_a = 0u8;
                    for oy in -stroke_i..=stroke_i {
                        let ny = sy as i32 + oy;
                        if ny < 0 || ny >= scratch_h as i32 {
                            continue;
                        }
                        let row_off = ny as usize * scratch_w;
                        for ox in -stroke_i..=stroke_i {
                            if (ox * ox + oy * oy) as f32 > r_sq + 0.5 {
                                continue;
                            }
                            let nx = sx as i32 + ox;
                            if nx < 0 || nx >= scratch_w as i32 {
                                continue;
                            }
                            let a = mask[row_off + nx as usize];
                            if a > max_a {
                                max_a = a;
                                if max_a == 255 {
                                    break;
                                }
                            }
                        }
                        if max_a == 255 {
                            break;
                        }
                    }
                    if max_a > 0 {
                        composite_pixel(dst, stroke_rgba, f32::from(max_a) / 255.0);
                    }
                }

                // 3. Main foreground glyph fill
                let fa = mask[sy * scratch_w + sx];
                if fa > 0 {
                    composite_pixel(dst, rgba, f32::from(fa) / 255.0);
                }
            }
        }

        (crop_w, crop_h, out)
    }
}
