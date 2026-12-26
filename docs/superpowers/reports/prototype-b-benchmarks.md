# Prototype B — `wgpu` DX12/WARP + WPF `WriteableBitmap` Preview Benchmarks

- **Generated (UTC):** 2026-12-26 10:44:53Z
- **Overall Spec Section 14.2 Status:** **PASS**
- **Pipeline:** Rust `wgpu` DX12/WARP (`ws_preview_render_frame_ex`, `bgra_swizzle=1`) -> `PreviewFramePool` (16B-aligned double buffer) -> WPF `Dispatcher` (`WriteableBitmapPreviewSurface.Present`, `PixelFormats.Bgra32`, `Lock`/`Buffer.MemoryCopy`/`AddDirtyRect`/`Unlock`)
- **Sampling:** `120` measured frames after `15` warmup frames per `(Adapter, Quality, Cadence)` cell
- **Host OS:** Microsoft Windows 10.0.26300 (X64)
- **Runtime:** .NET 10.0.15
- **CPU:** 12th Gen Intel(R) Core(TM) i5-12500H (16 logical processors)

## 1. Discovered DX12 Adapters (`ws_engine_list_adapters`)

| Adapter Name | Device Type | Vendor ID | Software Fallback | Max Texture 2D | Backend |
|---|---|---:|:---:|---:|---|
| `Intel(R) Iris(R) Xe Graphics` | `IntegratedGpu` | `0x8086` (32902) | No | 16384 | `DX12` |
| `NVIDIA GeForce RTX 3050 Laptop GPU` | `DiscreteGpu` | `0x10DE` (4318) | No | 16384 | `DX12` |
| `Microsoft Basic Render Driver` | `Cpu` | `0x1414` (5140) | Yes | 16384 | `DX12` |

## 2. Spec Section 14.2 Pass/Fail Summary

| Criterion (Spec Section 14.2) | Target | Measured | Status |
|---|---|---|:---:|
| Discrete GPU (`NVIDIA GeForce RTX 3050 Laptop GPU`) @ `Full` (`1920x1080`, `1080p60`) | `>= 58.0 FPS` | **179.8 FPS** (Total p50 `5.59 ms`, p95 `6.42 ms`) | **PASS** |
| Integrated GPU (`Intel(R) Iris(R) Xe Graphics`) @ `1/2` (`960x540`, `1080p60`) | `>= 55.0 FPS` | **209.3 FPS** (Total p50 `4.73 ms`, p95 `5.75 ms`) | **PASS** |
| WARP Software (`Microsoft Basic Render Driver`) clean render & ms/frame calibration | 0 crashes, exact timings logged | Full `17.59 ms` (52.5 FPS) / 1/2 `5.64 ms` (174.2 FPS) / 1/4 `2.22 ms` (445.1 FPS) | **PASS** |
| Dynamic Resize Stress (`Full -> 1/2 -> 1/4 -> Full`, 60 frames) | `0` crashes, `<= 4` grow-only pool allocs | `60/60` ok, `46` WB reallocs, `3` pool allocs, `-228.54 MB` private delta | **PASS** |
| WPF Overlay Hit-Testing & Zero Airspace Clipping | Z-order + 5/5 hit tests + live composited pixels | ZOrder=True, BoxHit=True, HandlesHit(NW=True,NE=True,SW=True,SE=True), MoveResize=True, LivePixels=179,819, AccentPixels=57,235, HandlePixels=1,901 | **PASS** |

## 3. Multi-GPU x Quality x Cadence Benchmark Matrix (`1080p60` & `1080p30`)

> **Timing Definitions:** `GPU Render` and `Staging Readback` come directly from `WsFrameMetadata.RenderMs` and `ReadbackMs` returned by `proto-render` (note: `proto-render` submits render & readback separately for clean instrumentation). `WPF Copy/Present` measures `PreviewFramePool.TryCopyFront` + `WriteableBitmap.Lock/Buffer.MemoryCopy/AddDirtyRect/Unlock` on the WPF UI thread. `Total Frame` measures full end-to-end wall time per frame including cross-thread `Dispatcher.Invoke` handoff. `Effective FPS = 1000 / mean(Total Frame ms)`.

### DiscreteGpu: `NVIDIA GeForce RTX 3050 Laptop GPU` (DX12 Hardware, `vendor=0x10DE`)

| Cadence | Quality | Resolution | GPU Render p50 / p95 (ms) | Staging Readback p50 / p95 (ms) | WPF Copy p50 / p95 (ms) | Total Frame p50 / p95 (ms) | Effective FPS | Within Budget | Gate |
|---|---|---|---:|---:|---:|---:|---:|---:|---|
| `1080p30` | `Full` | `1920x1080` | 0.59 / 0.95 | 2.74 / 3.29 | 1.63 / 2.43 | **5.43 / 6.76** | **178.6** | 100.0% (<= 33.33 ms) | PASS (cadence) |
| `1080p60` | `Full` | `1920x1080` | 0.59 / 0.93 | 2.82 / 3.30 | 1.64 / 2.23 | **5.59 / 6.42** | **179.8** | 100.0% (<= 16.67 ms) | PASS (>=58 FPS) |
| `1080p30` | `1/2` | `960x540` | 0.44 / 0.73 | 0.76 / 1.16 | 0.41 / 1.21 | **2.06 / 2.87** | **474.4** | 100.0% (<= 33.33 ms) | PASS (cadence) |
| `1080p60` | `1/2` | `960x540` | 0.43 / 0.79 | 0.78 / 1.10 | 0.38 / 0.80 | **1.97 / 2.67** | **491.1** | 100.0% (<= 16.67 ms) | PASS (cadence) |
| `1080p30` | `1/4` | `480x270` | 0.32 / 0.55 | 0.27 / 0.44 | 0.32 / 0.71 | **1.26 / 1.77** | **786.0** | 100.0% (<= 33.33 ms) | PASS (cadence) |
| `1080p60` | `1/4` | `480x270` | 0.35 / 0.78 | 0.30 / 0.63 | 0.12 / 0.28 | **1.02 / 2.19** | **826.7** | 100.0% (<= 16.67 ms) | PASS (cadence) |

### IntegratedGpu: `Intel(R) Iris(R) Xe Graphics` (DX12 Hardware, `vendor=0x8086`)

| Cadence | Quality | Resolution | GPU Render p50 / p95 (ms) | Staging Readback p50 / p95 (ms) | WPF Copy p50 / p95 (ms) | Total Frame p50 / p95 (ms) | Effective FPS | Within Budget | Gate |
|---|---|---|---:|---:|---:|---:|---:|---:|---|
| `1080p30` | `Full` | `1920x1080` | 2.17 / 3.10 | 2.86 / 3.79 | 1.70 / 2.75 | **7.83 / 9.96** | **126.1** | 100.0% (<= 33.33 ms) | PASS (cadence) |
| `1080p60` | `Full` | `1920x1080` | 1.98 / 2.76 | 2.65 / 3.52 | 1.44 / 2.32 | **7.04 / 8.80** | **138.6** | 100.0% (<= 16.67 ms) | PASS (cadence) |
| `1080p30` | `1/2` | `960x540` | 1.02 / 1.47 | 1.71 / 2.49 | 0.24 / 0.43 | **3.70 / 4.67** | **265.4** | 100.0% (<= 33.33 ms) | PASS (cadence) |
| `1080p60` | `1/2` | `960x540` | 1.16 / 1.89 | 2.47 / 3.49 | 0.26 / 0.45 | **4.73 / 5.75** | **209.3** | 100.0% (<= 16.67 ms) | PASS (>=55 FPS) |
| `1080p30` | `1/4` | `480x270` | 1.38 / 3.62 | 1.61 / 2.31 | 0.08 / 0.15 | **3.73 / 4.86** | **260.2** | 100.0% (<= 33.33 ms) | PASS (cadence) |
| `1080p60` | `1/4` | `480x270` | 1.06 / 2.92 | 1.68 / 2.42 | 0.07 / 0.16 | **3.64 / 4.65** | **271.9** | 100.0% (<= 16.67 ms) | PASS (cadence) |

### WarpSoftware: `Microsoft Basic Render Driver` (DX12 WARP, `vendor=0x1414`)

| Cadence | Quality | Resolution | GPU Render p50 / p95 (ms) | Staging Readback p50 / p95 (ms) | WPF Copy p50 / p95 (ms) | Total Frame p50 / p95 (ms) | Effective FPS | Within Budget | Gate |
|---|---|---|---:|---:|---:|---:|---:|---:|---|
| `1080p30` | `Full` | `1920x1080` | 9.57 / 18.39 | 2.37 / 4.79 | 0.81 / 1.82 | **12.82 / 24.81** | **70.2** | 99.2% (<= 33.33 ms) | PASS (clean log) |
| `1080p60` | `Full` | `1920x1080` | 12.67 / 18.31 | 3.41 / 5.49 | 1.35 / 2.75 | **17.59 / 25.16** | **52.5** | 26.7% (<= 16.67 ms) | PASS (clean log) |
| `1080p30` | `1/2` | `960x540` | 4.13 / 4.97 | 0.82 / 1.35 | 0.36 / 0.56 | **5.65 / 6.82** | **173.9** | 100.0% (<= 33.33 ms) | PASS (clean log) |
| `1080p60` | `1/2` | `960x540` | 4.07 / 4.90 | 0.87 / 1.32 | 0.37 / 0.62 | **5.64 / 6.46** | **174.2** | 100.0% (<= 16.67 ms) | PASS (clean log) |
| `1080p30` | `1/4` | `480x270` | 1.63 / 1.92 | 0.31 / 0.44 | 0.09 / 0.14 | **2.25 / 2.66** | **435.1** | 100.0% (<= 33.33 ms) | PASS (clean log) |
| `1080p60` | `1/4` | `480x270` | 1.63 / 1.79 | 0.29 / 0.40 | 0.09 / 0.15 | **2.22 / 2.54** | **445.1** | 100.0% (<= 16.67 ms) | PASS (clean log) |

## 4. Automated Resize Stress Verification (`Full -> 1/2 -> 1/4 -> Full`, 60 Frames)

- **Adapter:** `NVIDIA GeForce RTX 3050 Laptop GPU`
- **Frames Rendered & Presented:** `60 / 60` (`0` exceptions, `0` crashes)
- **`WriteableBitmap` Reallocations:** `46` (clean reallocation on every resolution change)
- **`PreviewFramePool` Native Allocations:** `3` (grow-only 16-byte-aligned Front/Back buffers pinned at 1080p max without repeated heap churn)
- **Resize Frame Latency:** p50 `14.90 ms`, p95 `33.31 ms`
- **Post-GC Private Memory Delta:** `-228.54 MB`
- **Result:** **PASS**

## 5. WPF Interactive Overlay & Zero Airspace Clipping Verification

- **Visual Tree Z-Order (`OverlayCanvas` above `PreviewImage`):** PASS
- **Selection Box Hit-Test (`VisualTreeHelper.HitTest`):** PASS
- **All 4 Corner Resize Handles Hit-Test (`NW`, `NE`, `SW`, `SE`):** PASS
- **Interactive Move & Corner Resize Bounds Clamping:** PASS
- **Composited `RenderTargetBitmap` Pixel Audit:** `179,819` live `wgpu` pixels, `57,235` `#3B82F6` overlay border/badge pixels, `1,901` `#EAECEF` corner handle pixels
- **Captured Verification Screenshot:** `C:\Users\quang\.gemini\antigravity\brain\c3b0dda9-375e-4d04-b487-057db937d2d6\preview-overlay.png`
- **Result:** **PASS**

## 6. Calibrated Default Preview Quality Recommendations (MVP Heuristic)

| Adapter Class | Recommended Default Preview Quality | Basis from Live Measurements |
|---|---|---|
| **Discrete GPU** (`NVIDIA GeForce RTX 3050 Laptop GPU`) | `Full` (`1920x1080`) | Full 1080p achieved `179.8 FPS` (p95 `6.42 ms`), meeting the `>= 58 FPS` gate with headroom for MVP layers. |
| **Integrated GPU** (`Intel(R) Iris(R) Xe Graphics`) | `1/2` (`960x540`) | Full 1080p ran at `138.6 FPS` (p95 `8.80 ms`), whereas `1/2` ran at `209.3 FPS` (p95 `5.75 ms`) with strong 60 FPS headroom for heavier MVP video/effect stacks. |
| **WARP Software** (`Microsoft Basic Render Driver`) | `1/2` (`960x540`) for simple scenes; auto-suggest `1/4` (`480x270`) when multiple effects/video layers active | Full 1080p ran at `52.5 FPS` (p95 `25.16 ms`), `1/2` at `174.2 FPS` (p95 `6.46 ms`), `1/4` at `445.1 FPS` (p95 `2.54 ms`). Export always preserves full requested resolution/FPS. |
