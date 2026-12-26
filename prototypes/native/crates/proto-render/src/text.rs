use bytemuck::{Pod, Zeroable};
use cosmic_text::{Attrs, Buffer, Color, Family, FontSystem, Metrics, Shaping, SwashCache, Weight};

const BASE_FONT_SIZE_1080: f32 = 44.0;
const LABEL_TEXT: &str = "WAVESTUDIO  SPECTRUM 64";
const TEXT_COLOR: [u8; 4] = [238, 242, 248, 255];

const TEXT_BLIT_WGSL: &str = r#"
struct TextRectUniforms {
    // Normalized destination rect on target canvas: (x0, y0, x1, y1) in [0..1]
    rect_uv: vec4<f32>,
};

@group(0) @binding(0)
var text_tex: texture_2d<f32>;

@group(0) @binding(1)
var text_sampler: sampler;

@group(0) @binding(2)
var<uniform> u: TextRectUniforms;

struct VsOut {
    @builtin(position) clip_pos: vec4<f32>,
    @location(0) tex_uv: vec2<f32>,
};

@vertex
fn vs_main(@builtin(vertex_index) vid: u32) -> VsOut {
    var corners = array<vec2<f32>, 6>(
        vec2<f32>(0.0, 0.0),
        vec2<f32>(1.0, 0.0),
        vec2<f32>(0.0, 1.0),
        vec2<f32>(1.0, 0.0),
        vec2<f32>(1.0, 1.0),
        vec2<f32>(0.0, 1.0),
    );
    let c = corners[vid];
    let sx = mix(u.rect_uv.x, u.rect_uv.z, c.x);
    let sy = mix(u.rect_uv.y, u.rect_uv.w, c.y);

    var out: VsOut;
    out.clip_pos = vec4<f32>(sx * 2.0 - 1.0, 1.0 - sy * 2.0, 0.0, 1.0);
    out.tex_uv = c;
    return out;
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    return textureSample(text_tex, text_sampler, in.tex_uv);
}
"#;

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct TextRectUniforms {
    rect_uv: [f32; 4],
}

#[derive(Debug, Clone, PartialEq, Eq)]
struct TextCacheKey {
    text: String,
    font_size_bits: u32,
    color_rgba: [u8; 4],
}

struct CachedTextTexture {
    key: TextCacheKey,
    width: u32,
    height: u32,
    _texture: wgpu::Texture,
    bind_group: wgpu::BindGroup,
}

pub struct TextOverlayRenderer {
    font_system: FontSystem,
    swash_cache: SwashCache,
    pipeline: wgpu::RenderPipeline,
    bind_group_layout: wgpu::BindGroupLayout,
    sampler: wgpu::Sampler,
    uniform_buffer: wgpu::Buffer,
    cached: Option<CachedTextTexture>,
}

impl TextOverlayRenderer {
    pub fn new(device: &wgpu::Device) -> Self {
        let font_system = FontSystem::new();
        let swash_cache = SwashCache::new();

        let shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("text_blit_shader"),
            source: wgpu::ShaderSource::Wgsl(TEXT_BLIT_WGSL.into()),
        });

        let bind_group_layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("text_blit_bgl"),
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
                    visibility: wgpu::ShaderStages::VERTEX,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
            ],
        });

        let pipeline_layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("text_blit_pipeline_layout"),
            bind_group_layouts: &[&bind_group_layout],
            push_constant_ranges: &[],
        });

        let pipeline = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some("text_blit_pipeline"),
            layout: Some(&pipeline_layout),
            vertex: wgpu::VertexState {
                module: &shader,
                entry_point: Some("vs_main"),
                buffers: &[],
                compilation_options: wgpu::PipelineCompilationOptions::default(),
            },
            fragment: Some(wgpu::FragmentState {
                module: &shader,
                entry_point: Some("fs_main"),
                targets: &[Some(wgpu::ColorTargetState {
                    format: wgpu::TextureFormat::Rgba8Unorm,
                    blend: Some(wgpu::BlendState::ALPHA_BLENDING),
                    write_mask: wgpu::ColorWrites::ALL,
                })],
                compilation_options: wgpu::PipelineCompilationOptions::default(),
            }),
            primitive: wgpu::PrimitiveState::default(),
            depth_stencil: None,
            multisample: wgpu::MultisampleState::default(),
            multiview: None,
            cache: None,
        });

        let sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("text_blit_sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Nearest,
            min_filter: wgpu::FilterMode::Nearest,
            ..Default::default()
        });

        let uniform_buffer = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("text_rect_uniform"),
            size: std::mem::size_of::<TextRectUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });

        Self {
            font_system,
            swash_cache,
            pipeline,
            bind_group_layout,
            sampler,
            uniform_buffer,
            cached: None,
        }
    }

    pub fn prepare_label(
        &mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        target_width: u32,
        target_height: u32,
    ) {
        let short_edge = target_width.min(target_height) as f32;
        let scale = short_edge / 1080.0;
        let font_size = (BASE_FONT_SIZE_1080 * scale).max(6.0);
        let key = TextCacheKey {
            text: LABEL_TEXT.to_owned(),
            font_size_bits: font_size.to_bits(),
            color_rgba: TEXT_COLOR,
        };

        let cache_hit = self
            .cached
            .as_ref()
            .is_some_and(|entry| entry.key == key);

        if !cache_hit {
            let (tex_w, tex_h, rgba_pixels) = self.rasterize_label(LABEL_TEXT, font_size, TEXT_COLOR);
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
            let bind_group = device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("cached_text_bg"),
                layout: &self.bind_group_layout,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::TextureView(&view),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::Sampler(&self.sampler),
                    },
                    wgpu::BindGroupEntry {
                        binding: 2,
                        resource: self.uniform_buffer.as_entire_binding(),
                    },
                ],
            });

            self.cached = Some(CachedTextTexture {
                key,
                width: tex_w,
                height: tex_h,
                _texture: texture,
                bind_group,
            });
        }

        if let Some(entry) = &self.cached {
            // Integer pixel destination rect matching tex_w x tex_h 1:1 so short-edge glyph
            // height is identical across portrait (1080x1920) and landscape (1920x1080).
            let tw = target_width as f32;
            let th = target_height as f32;
            let ew = entry.width as f32;
            let eh = entry.height as f32;
            let x0 = ((tw - ew) * 0.5).round();
            let y0 = (th * 0.08).round();
            let rect = TextRectUniforms {
                rect_uv: [x0 / tw, y0 / th, (x0 + ew) / tw, (y0 + eh) / th],
            };
            queue.write_buffer(&self.uniform_buffer, 0, bytemuck::bytes_of(&rect));
        }
    }

    pub fn encode_pass<'a>(&'a self, encoder: &'a mut wgpu::CommandEncoder, target_view: &'a wgpu::TextureView) {
        let Some(entry) = &self.cached else {
            return;
        };

        let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
            label: Some("text_overlay_pass"),
            color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                view: target_view,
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
        pass.set_pipeline(&self.pipeline);
        pass.set_bind_group(0, &entry.bind_group, &[]);
        pass.draw(0..6, 0..1);
    }

    fn rasterize_label(&mut self, text: &str, font_size: f32, rgba: [u8; 4]) -> (u32, u32, Vec<u8>) {
        let line_height = (font_size * 1.35).ceil().max(font_size + 2.0);
        let mut buffer = Buffer::new(&mut self.font_system, Metrics::new(font_size, line_height));

        let max_w = (font_size * text.len() as f32 * 1.2).ceil().max(64.0);
        let max_h = (line_height * 2.0).ceil().max(32.0);
        buffer.set_size(&mut self.font_system, Some(max_w), Some(max_h));

        let attrs = Attrs::new()
            .family(Family::SansSerif)
            .weight(Weight::SEMIBOLD);
        buffer.set_text(&mut self.font_system, text, attrs, Shaping::Advanced);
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
                let (_, _, _, a) = color.as_rgba_tuple();
                if a == 0 {
                    return;
                }
                let (r, g, b, a) = color.as_rgba_tuple();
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
                        let src_a = a as f32 / 255.0;
                        let dst_a = scratch[idx + 3] as f32 / 255.0;
                        let out_a = src_a + dst_a * (1.0 - src_a);
                        if out_a > 0.0 {
                            let blend = |s: u8, d: u8| -> u8 {
                                let v = ((s as f32 * src_a) + (d as f32 * dst_a * (1.0 - src_a)))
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
            // Fallback 4x4 opaque bar if a stripped headless environment has no system fonts.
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
