use std::sync::{Mutex, MutexGuard};

use serde::{Deserialize, Serialize};

use crate::RenderError;

/// Serializes DX12 `wgpu::Instance` / adapter enumeration / WARP device creation and
/// `Dx12Compiler::Fxc` (`d3dcompiler_47.dll`) shader compilation across threads in the same process
/// (Prototype B `1fe2d1c` invariant).
static DX12_INIT_LOCK: Mutex<()> = Mutex::new(());

pub(crate) fn lock_dx12_init() -> MutexGuard<'static, ()> {
    DX12_INIT_LOCK.lock().unwrap_or_else(|e| e.into_inner())
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[repr(u32)]
pub enum AdapterMode {
    #[default]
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

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct RendererCapabilities {
    pub adapter_name: String,
    pub vendor_id: u32,
    pub device_type: String,
    pub is_software_fallback: bool,
    pub max_texture_dimension_2d: u32,
    pub backend: String,
}

pub fn create_dx12_instance() -> wgpu::Instance {
    wgpu::Instance::new(&wgpu::InstanceDescriptor {
        backends: wgpu::Backends::DX12,
        backend_options: wgpu::BackendOptions {
            dx12: wgpu::Dx12BackendOptions {
                shader_compiler: wgpu::Dx12Compiler::Fxc,
            },
            ..Default::default()
        },
        ..Default::default()
    })
}

fn device_type_name(device_type: wgpu::DeviceType) -> &'static str {
    match device_type {
        wgpu::DeviceType::DiscreteGpu => "DiscreteGpu",
        wgpu::DeviceType::IntegratedGpu => "IntegratedGpu",
        wgpu::DeviceType::Cpu => "Cpu",
        wgpu::DeviceType::VirtualGpu => "VirtualGpu",
        wgpu::DeviceType::Other => "Other",
    }
}

fn is_warp_or_software(info: &wgpu::AdapterInfo) -> bool {
    if info.device_type == wgpu::DeviceType::Cpu {
        return true;
    }
    let lower = info.name.to_ascii_lowercase();
    lower.contains("basic render") || lower.contains("warp")
}

pub fn capabilities_from_adapter(adapter: &wgpu::Adapter) -> RendererCapabilities {
    let info = adapter.get_info();
    let limits = adapter.limits();
    RendererCapabilities {
        adapter_name: info.name.clone(),
        vendor_id: info.vendor,
        device_type: device_type_name(info.device_type).to_owned(),
        is_software_fallback: is_warp_or_software(&info),
        max_texture_dimension_2d: limits.max_texture_dimension_2d,
        backend: "DX12".to_owned(),
    }
}

/// Enumerates all DX12 adapters on the host (including Windows WARP fallback) under `DX12_INIT_LOCK`.
pub fn list_dx12_adapters() -> Vec<RendererCapabilities> {
    let _dx12_guard = lock_dx12_init();
    let instance = create_dx12_instance();
    let mut result: Vec<RendererCapabilities> = Vec::new();

    for adapter in instance.enumerate_adapters(wgpu::Backends::DX12) {
        let caps = capabilities_from_adapter(&adapter);
        let duplicate = result.iter().any(|existing| {
            existing.adapter_name == caps.adapter_name
                && existing.vendor_id == caps.vendor_id
                && existing.device_type == caps.device_type
        });
        if !duplicate {
            result.push(caps);
        }
    }

    if !result.iter().any(|c| c.is_software_fallback) {
        if let Some(warp) = pollster::block_on(instance.request_adapter(
            &wgpu::RequestAdapterOptions {
                power_preference: wgpu::PowerPreference::None,
                force_fallback_adapter: true,
                compatible_surface: None,
            },
        )) {
            let mut caps = capabilities_from_adapter(&warp);
            caps.is_software_fallback = true;
            result.push(caps);
        }
    }

    result
}

pub fn select_adapter(
    instance: &wgpu::Instance,
    mode: AdapterMode,
) -> Result<(wgpu::Adapter, RendererCapabilities), RenderError> {
    match mode {
        AdapterMode::WarpSoftware => {
            if let Some(adapter) = pollster::block_on(instance.request_adapter(
                &wgpu::RequestAdapterOptions {
                    power_preference: wgpu::PowerPreference::None,
                    force_fallback_adapter: true,
                    compatible_surface: None,
                },
            )) {
                let mut caps = capabilities_from_adapter(&adapter);
                caps.is_software_fallback = true;
                return Ok((adapter, caps));
            }

            for adapter in instance.enumerate_adapters(wgpu::Backends::DX12) {
                let info = adapter.get_info();
                if is_warp_or_software(&info) {
                    let mut caps = capabilities_from_adapter(&adapter);
                    caps.is_software_fallback = true;
                    return Ok((adapter, caps));
                }
            }

            Err(RenderError::AdapterNotFound(
                "Windows WARP DX12 software fallback adapter is unavailable".to_owned(),
            ))
        }
        AdapterMode::DiscreteGpu => {
            for adapter in instance.enumerate_adapters(wgpu::Backends::DX12) {
                if adapter.get_info().device_type == wgpu::DeviceType::DiscreteGpu {
                    let caps = capabilities_from_adapter(&adapter);
                    return Ok((adapter, caps));
                }
            }
            Err(RenderError::AdapterNotFound(
                "no DiscreteGpu DX12 adapter found on this host".to_owned(),
            ))
        }
        AdapterMode::IntegratedGpu => {
            for adapter in instance.enumerate_adapters(wgpu::Backends::DX12) {
                if adapter.get_info().device_type == wgpu::DeviceType::IntegratedGpu {
                    let caps = capabilities_from_adapter(&adapter);
                    return Ok((adapter, caps));
                }
            }
            Err(RenderError::AdapterNotFound(
                "no IntegratedGpu DX12 adapter found on this host".to_owned(),
            ))
        }
        AdapterMode::Auto => {
            let mut adapters = instance.enumerate_adapters(wgpu::Backends::DX12);
            adapters.sort_by_key(|a| match a.get_info().device_type {
                wgpu::DeviceType::DiscreteGpu => 0u8,
                wgpu::DeviceType::IntegratedGpu => 1u8,
                wgpu::DeviceType::VirtualGpu => 2u8,
                wgpu::DeviceType::Other => 3u8,
                wgpu::DeviceType::Cpu => 4u8,
            });
            if let Some(adapter) = adapters.into_iter().next() {
                let caps = capabilities_from_adapter(&adapter);
                return Ok((adapter, caps));
            }
            select_adapter(instance, AdapterMode::WarpSoftware)
        }
    }
}
