pub mod adapters;
mod text;

use std::time::Instant;

use bytemuck::{Pod, Zeroable};
use serde::Serialize;

use crate::adapters::{create_dx12_instance, lock_dx12_init, select_adapter};
use crate::text::TextOverlayRenderer;

pub use crate::adapters::list_dx12_adapters;

const COPY_ROW_ALIGN: u32 = wgpu::COPY_BYTES_PER_ROW_ALIGNMENT;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u32)]
pub enum AdapterMode {
    Auto = 0,
    DiscreteGpu = 1,
    IntegratedGpu = 2,
    WarpSoftware = 3,
}

impl AdapterMode {
    pub fn from_u32(value: u32) -> Option<Self> {
        match value {
            0 => Some(Self::Auto),
            1 => Some(Self::DiscreteGpu),
            2 => Some(Self::IntegratedGpu),
            3 => Some(Self::WarpSoftware),
            _ => None,
        }
    }
}

#[derive(Debug, Clone, Serialize, PartialEq, Eq)]
pub struct RendererCapabilities {
    pub adapter_name: String,
    pub vendor_id: u32,
    pub device_type: String,
    pub is_software_fallback: bool,
    pub max_texture_dimension_2d: u32,
    pub backend: String,
}

#[derive(Debug, Clone, Copy, Default)]
pub struct RenderTimings {
    pub render_ms: f32,
    pub readback_ms: f32,
}

#[derive(Debug)]
pub enum RenderError {
    AdapterNotFound(String),
    DeviceInit(String),
    InvalidDimensions(String),
    BufferTooSmall { required: usize, actual: usize },
    ReadbackFailed(String),
}

impl std::fmt::Display for RenderError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::AdapterNotFound(msg) => write!(f, "DX12 adapter not found: {msg}"),
            Self::DeviceInit(msg) => write!(f, "DX12 device initialization failed: {msg}"),
            Self::InvalidDimensions(msg) => write!(f, "invalid render dimensions: {msg}"),
            Self::BufferTooSmall { required, actual } => {
                write!(f, "output buffer too small: need {required} bytes, got {actual}")
            }
            Self::ReadbackFailed(msg) => write!(f, "GPU staging readback failed: {msg}"),
        }
    }
}

impl std::error::Error for RenderError {}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct SpectrumUniforms {
    params: [f32; 4],
    bars: [[f32; 4]; 16],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct BassPulseUniforms {
    pulse_scale: f32,
    bass_energy: f32,
    _pad0: f32,
    _pad1: f32,
}

struct RenderTargets {
    width: u32,
    height: u32,
    padded_bytes_per_row: u32,
    canvas_a: wgpu::Texture,
    canvas_a_view: wgpu::TextureView,
    canvas_b: wgpu::Texture,
    canvas_b_view: wgpu::TextureView,
    canvas_bgra: wgpu::Texture,
    canvas_bgra_view: wgpu::TextureView,
    bass_pulse_bg: wgpu::BindGroup,
    bgra_readback_bg: wgpu::BindGroup,
    staging_buffer: wgpu::Buffer,
}

pub struct ProtoRenderer {
    capabilities: RendererCapabilities,
    device: wgpu::Device,
    queue: wgpu::Queue,
    spectrum_pipeline: wgpu::RenderPipeline,
    spectrum_uniform_buf: wgpu::Buffer,
    spectrum_bg: wgpu::BindGroup,
    bass_pulse_pipeline: wgpu::RenderPipeline,
    bass_pulse_bgl: wgpu::BindGroupLayout,
    bass_pulse_sampler: wgpu::Sampler,
    bass_pulse_uniform_buf: wgpu::Buffer,
    bgra_pipeline: wgpu::RenderPipeline,
    bgra_bgl: wgpu::BindGroupLayout,
    text_overlay: TextOverlayRenderer,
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

fn compute_deterministic_spectrum(time_us: i64) -> ([f32; 64], f32) {
    let t = (time_us as f64) * 1e-6;
    // 128 BPM deterministic beat envelope
    let beat_phase = (t * (128.0 / 60.0)).rem_euclid(1.0);
    let beat_env = (-beat_phase * 5.2).exp();

    let mut bars = [0.0f32; 64];
    for (i, bar) in bars.iter_mut().enumerate() {
        let u = (i as f64) / 63.0;
        let bass_weight = (1.0 - u).powf(2.0);
        let mid_weight = (-(u - 0.38).powi(2) / 0.045).exp();
        let treble_weight = (-(u - 0.78).powi(2) / 0.06).exp();

        let wave1 = 0.5 + 0.5 * (t * 3.1 + u * 11.0).sin();
        let wave2 = 0.5 + 0.5 * (t * 6.7 - u * 19.0).cos();
        let wave3 = 0.5 + 0.5 * (t * 11.3 + u * 29.0).sin();

        let energy = 0.10
            + bass_weight * (0.28 + 0.62 * beat_env)
            + mid_weight * (0.22 + 0.45 * wave1 * (0.65 + 0.35 * beat_env))
            + treble_weight * (0.12 + 0.35 * wave2 * wave3)
            + 0.14 * wave1 * wave2;

        *bar = energy.clamp(0.06, 1.0) as f32;
    }

    let bass_sum: f32 = bars[..10].iter().sum();
    let bass_energy = (bass_sum / 10.0).clamp(0.0, 1.0);
    (bars, bass_energy)
}

impl ProtoRenderer {
    pub fn new(mode: AdapterMode) -> Result<Self, RenderError> {
        let _dx12_guard = lock_dx12_init();
        let instance = create_dx12_instance();
        let (adapter, capabilities) = select_adapter(&instance, mode)?;

        let (device, queue) = pollster::block_on(adapter.request_device(
            &wgpu::DeviceDescriptor {
                label: Some("wavestudio_proto_dx12_device"),
                required_features: wgpu::Features::empty(),
                required_limits: wgpu::Limits::downlevel_defaults()
                    .using_resolution(adapter.limits()),
                memory_hints: wgpu::MemoryHints::Performance,
            },
            None,
        ))
        .map_err(|e| RenderError::DeviceInit(e.to_string()))?;

        // 1. Spectrum pipeline
        let spectrum_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("spectrum_wgsl"),
            source: wgpu::ShaderSource::Wgsl(include_str!("shaders/spectrum.wgsl").into()),
        });
        let spectrum_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("spectrum_bgl"),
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
        });
        let spectrum_uniform_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("spectrum_uniform_buf"),
            size: std::mem::size_of::<SpectrumUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let spectrum_bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("spectrum_bg"),
            layout: &spectrum_bgl,
            entries: &[wgpu::BindGroupEntry {
                binding: 0,
                resource: spectrum_uniform_buf.as_entire_binding(),
            }],
        });
        let spectrum_pipeline =
            create_fullscreen_pipeline(&device, "spectrum_pipeline", &spectrum_bgl, &spectrum_shader);

        // 2. Bass pulse pipeline
        let bass_pulse_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("bass_pulse_wgsl"),
            source: wgpu::ShaderSource::Wgsl(include_str!("shaders/bass_pulse.wgsl").into()),
        });
        let bass_pulse_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("bass_pulse_bgl"),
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
        let bass_pulse_sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("bass_pulse_sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            ..Default::default()
        });
        let bass_pulse_uniform_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("bass_pulse_uniform_buf"),
            size: std::mem::size_of::<BassPulseUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let bass_pulse_pipeline = create_fullscreen_pipeline(
            &device,
            "bass_pulse_pipeline",
            &bass_pulse_bgl,
            &bass_pulse_shader,
        );

        // 3. BGRA readback swizzle pipeline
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
        let bgra_pipeline =
            create_fullscreen_pipeline(&device, "bgra_readback_pipeline", &bgra_bgl, &bgra_shader);

        // 4. Cached cosmic-text overlay
        let text_overlay = TextOverlayRenderer::new(&device);

        Ok(Self {
            capabilities,
            device,
            queue,
            spectrum_pipeline,
            spectrum_uniform_buf,
            spectrum_bg,
            bass_pulse_pipeline,
            bass_pulse_bgl,
            bass_pulse_sampler,
            bass_pulse_uniform_buf,
            bgra_pipeline,
            bgra_bgl,
            text_overlay,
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

        let make_canvas = |label: &str, usage: wgpu::TextureUsages| {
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
                usage,
                view_formats: &[],
            });
            let view = texture.create_view(&wgpu::TextureViewDescriptor::default());
            (texture, view)
        };

        let (canvas_a, canvas_a_view) = make_canvas(
            "canvas_a",
            wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::TEXTURE_BINDING,
        );
        let (canvas_b, canvas_b_view) = make_canvas(
            "canvas_b",
            wgpu::TextureUsages::RENDER_ATTACHMENT
                | wgpu::TextureUsages::TEXTURE_BINDING
                | wgpu::TextureUsages::COPY_SRC,
        );
        let (canvas_bgra, canvas_bgra_view) = make_canvas(
            "canvas_bgra",
            wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::COPY_SRC,
        );

        let bass_pulse_bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("bass_pulse_bg"),
            layout: &self.bass_pulse_bgl,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::TextureView(&canvas_a_view),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::Sampler(&self.bass_pulse_sampler),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: self.bass_pulse_uniform_buf.as_entire_binding(),
                },
            ],
        });

        let bgra_readback_bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("bgra_readback_bg"),
            layout: &self.bgra_bgl,
            entries: &[wgpu::BindGroupEntry {
                binding: 0,
                resource: wgpu::BindingResource::TextureView(&canvas_b_view),
            }],
        });

        let unpadded_bytes_per_row = width * 4;
        let padded_bytes_per_row = align_bytes_per_row(unpadded_bytes_per_row);
        let staging_size = (padded_bytes_per_row as u64) * (height as u64);

        let staging_buffer = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("readback_staging_buffer"),
            size: staging_size,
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
            canvas_bgra,
            canvas_bgra_view,
            bass_pulse_bg,
            bgra_readback_bg,
            staging_buffer,
        });
    }

    pub fn render_frame(
        &mut self,
        time_us: i64,
        width: u32,
        height: u32,
        bgra_swizzle: bool,
        out_pixels: &mut [u8],
    ) -> Result<RenderTimings, RenderError> {
        if width == 0 || height == 0 {
            return Err(RenderError::InvalidDimensions(format!("{width}x{height}")));
        }
        let max_dim = self.capabilities.max_texture_dimension_2d;
        if width > max_dim || height > max_dim {
            return Err(RenderError::InvalidDimensions(format!(
                "{width}x{height} exceeds adapter max_texture_dimension_2d={max_dim}"
            )));
        }

        let unpadded_bytes_per_row = width
            .checked_mul(4)
            .ok_or_else(|| RenderError::InvalidDimensions(format!("width overflow: {width}")))?;
        let required_len = (unpadded_bytes_per_row as usize)
            .checked_mul(height as usize)
            .ok_or_else(|| {
                RenderError::InvalidDimensions(format!("buffer size overflow: {width}x{height}"))
            })?;

        if out_pixels.len() < required_len {
            return Err(RenderError::BufferTooSmall {
                required: required_len,
                actual: out_pixels.len(),
            });
        }

        self.ensure_targets(width, height);
        self.text_overlay
            .prepare_label(&self.device, &self.queue, width, height);

        let (bars, bass_energy) = compute_deterministic_spectrum(time_us);
        let mut packed_bars = [[0.0f32; 4]; 16];
        for i in 0..16 {
            packed_bars[i] = [
                bars[i * 4],
                bars[i * 4 + 1],
                bars[i * 4 + 2],
                bars[i * 4 + 3],
            ];
        }
        let spectrum_uniforms = SpectrumUniforms {
            params: [width as f32, height as f32, (time_us as f32) * 1e-6, bass_energy],
            bars: packed_bars,
        };
        let pulse_uniforms = BassPulseUniforms {
            pulse_scale: 1.0 + 0.08 * bass_energy,
            bass_energy,
            _pad0: 0.0,
            _pad1: 0.0,
        };

        self.queue.write_buffer(
            &self.spectrum_uniform_buf,
            0,
            bytemuck::bytes_of(&spectrum_uniforms),
        );
        self.queue.write_buffer(
            &self.bass_pulse_uniform_buf,
            0,
            bytemuck::bytes_of(&pulse_uniforms),
        );

        let targets = self.targets.as_ref().expect("targets initialized");
        let _ = &targets.canvas_a;

        // Phase 1: GPU render passes (spectrum -> bass_pulse -> cached text -> optional BGRA swizzle)
        let render_start = Instant::now();
        let mut render_encoder =
            self.device
                .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                    label: Some("proto_render_encoder"),
                });

        // Pass 1: 64-bar deterministic spectrum into canvas_a
        {
            let mut pass = render_encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("spectrum_pass"),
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
            pass.set_pipeline(&self.spectrum_pipeline);
            pass.set_bind_group(0, &self.spectrum_bg, &[]);
            pass.draw(0..3, 0..1);
        }

        // Pass 2: Bass Pulse reading canvas_a -> writing canvas_b
        {
            let mut pass = render_encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("bass_pulse_pass"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &targets.canvas_b_view,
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
            pass.set_pipeline(&self.bass_pulse_pipeline);
            pass.set_bind_group(0, &targets.bass_pulse_bg, &[]);
            pass.draw(0..3, 0..1);
        }

        // Pass 3: Cached cosmic-text label blended onto canvas_b (above Bass Pulse)
        self.text_overlay
            .encode_pass(&mut render_encoder, &targets.canvas_b_view);

        // Pass 4 (optional): GPU BGRA8 swizzle canvas_b -> canvas_bgra
        if bgra_swizzle {
            let mut pass = render_encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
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
            pass.set_bind_group(0, &targets.bgra_readback_bg, &[]);
            pass.draw(0..3, 0..1);
        }

        let render_submission = self.queue.submit(std::iter::once(render_encoder.finish()));
        self.device
            .poll(wgpu::Maintain::WaitForSubmissionIndex(render_submission));
        let render_ms = render_start.elapsed().as_secs_f32() * 1000.0;

        // Phase 2: Staging buffer copy + map + CPU copy
        let readback_start = Instant::now();
        let src_texture = if bgra_swizzle {
            &targets.canvas_bgra
        } else {
            &targets.canvas_b
        };

        let mut copy_encoder =
            self.device
                .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                    label: Some("proto_readback_encoder"),
                });
        copy_encoder.copy_texture_to_buffer(
            wgpu::TexelCopyTextureInfo {
                texture: src_texture,
                mip_level: 0,
                origin: wgpu::Origin3d::ZERO,
                aspect: wgpu::TextureAspect::All,
            },
            wgpu::TexelCopyBufferInfo {
                buffer: &targets.staging_buffer,
                layout: wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(targets.padded_bytes_per_row),
                    rows_per_image: Some(height),
                },
            },
            wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
        );
        self.queue.submit(std::iter::once(copy_encoder.finish()));

        let buffer_slice = targets.staging_buffer.slice(..);
        let (tx, rx) = std::sync::mpsc::channel();
        buffer_slice.map_async(wgpu::MapMode::Read, move |res| {
            let _ = tx.send(res);
        });
        self.device.poll(wgpu::Maintain::Wait);

        let map_result = rx
            .recv()
            .map_err(|e| RenderError::ReadbackFailed(format!("map channel closed: {e}")))?;
        if let Err(err) = map_result {
            return Err(RenderError::ReadbackFailed(format!("map_async failed: {err}")));
        }

        {
            let mapped = buffer_slice.get_mapped_range();
            let padded = targets.padded_bytes_per_row as usize;
            let unpadded = unpadded_bytes_per_row as usize;
            if padded == unpadded {
                out_pixels[..required_len].copy_from_slice(&mapped[..required_len]);
            } else {
                for row in 0..(height as usize) {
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
}

fn create_fullscreen_pipeline(
    device: &wgpu::Device,
    label: &str,
    bind_group_layout: &wgpu::BindGroupLayout,
    shader: &wgpu::ShaderModule,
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
                blend: None,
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
