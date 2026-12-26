# WaveStudio Prototypes A–C Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build and benchmark three isolated throwaway validation prototypes (A: C#/Rust C ABI v1, B: `wgpu` DX12/WARP + WPF `WriteableBitmap` preview, C: FFmpeg streaming + `CPAL` A/V sync + 15m/1h/3h long-form audio engine) to validate WaveStudio's highest-risk technical assumptions before beginning full MVP implementation.

**Architecture:** All prototype code lives strictly under `prototypes/` (`prototypes/native/` Cargo workspace + `prototypes/dotnet/` .NET 10 solution) so production `src/` and `native/` remain untouched until prototype results are reviewed. Prototypes share one `proto_engine.dll` C ABI v1 library loaded via C# `[LibraryImport]`, keeping ownership, threading, and error boundaries identical to the approved baseline spec.

**Tech Stack:** .NET 10 LTS (`net10.0` / `net10.0-windows`, WPF), xUnit, Serilog, Rust (`stable-x86_64-pc-windows-msvc`), `wgpu` (DX12 + WARP), `cosmic-text`, `symphonia`, `rubato`, `blake3`, `crc32fast`, `rustfft`, `cpal`, `ringbuf`, user-supplied FFmpeg (`7.1.x` reference, `>= 6.0` floor).

**Spec:** [2026-12-26-wavestudio-mvp-design.md](file:///d:/File%20Code/C%23Project/Wave%20Studio/docs/superpowers/specs/2026-12-26-wavestudio-mvp-design.md)

---

## Global Constraints

- Target platform: Windows 10/11 x64, `.NET 10 LTS` (`net10.0` for libraries/tests, `net10.0-windows` for WPF), Rust `stable-x86_64-pc-windows-msvc`.
- C ABI: `WS_ABI_VERSION = 1`, `[LibraryImport("proto_engine")]`, `uint32_t struct_size; uint32_t abi_version;` header on all ABI structs, `std::panic::catch_unwind` at every `extern "C"` entry point, UTF-8 null-terminated strings, `i64` microsecond timestamps (`TimeUs`).
- Rendering: Single `wgpu` DirectX 12 pipeline (`Rgba8Unorm` internal, optional GPU BGRA8 swizzle for WPF preview) + Windows WARP fallback; text scales by `min(target_width, target_height) / 1080.0`.
- Long-form audio: **No arbitrary duration limit**; canonical `48,000 Hz` interleaved stereo `i16` disk-backed chunks (`192,000` stereo frames = `4 s`/chunk); `fft_overlap_tail_mono_f32: [f32; 2048]` (`2048` mono `f32` samples); provisional configurable defaults in `WsEngineConfig` (`128 MB` PCM LRU, `64 MB` spectrum page LRU, `8 GB` disk cache cap, `30 s` checkpoint interval).
- Source cache validation: `SourceFingerprint` (`file_size_bytes`, `mtime_utc_ns` hint, 3-window `BLAKE3` digest or full file if `<= 192 KB`, `pipeline_format_version`, header `crc32`, exact file byte length).
- FFmpeg dev workflow: User-supplied/local FFmpeg configured via `WAVESTUDIO_FFMPEG_DIR` or explicit path argument; pinned dev reference **`FFmpeg 7.1.x` (`7.1.1`)**, minimum validated floor **`>= 6.0`**. Never assume global `PATH`.
- Prototype isolation: Write all code under `prototypes/` only. Do **not** begin full MVP implementation before prototype reports are reviewed.

## Review Focus

1. **Null pointers, invalid UTF-8, and Rust panics across C ABI v1** → must return structured `WsStatus` + thread-local message without crashing the CLR *(pinned in Task 1 & Task 2)*.
2. **Preview resize mid-render / undersized caller buffer & concurrent double-buffer swaps** → must return `WS_ERR_BUFFER_TOO_SMALL`, perform zero out-of-bounds writes, and produce zero torn frames *(pinned in Task 2 & Task 4)*.
3. **Mono, 5.1 multichannel, non-48 kHz sources & VBR checkpoint seek-back mismatch** → must apply deterministic ITU-R BS.775-3 downmix / `rubato` resampling and fall back cleanly to re-index on `tail_verify_frames_i16` mismatch *(pinned in Task 5)*.
4. **Missing FFmpeg, FFmpeg `< 6.0`, or abrupt kill/cancel mid-decode** → must return `WS_ERR_FFMPEG_NOT_FOUND` / `WS_ERR_FFMPEG_INVALID` and leave **0 orphaned `ffmpeg.exe` processes** via Windows Job Object *(pinned in Task 6)*.
5. **Low disk space during 3-hour cache write & cross-project LRU eviction** → must pause cleanly before disk exhaustion and **never** evict cache files belonging to the currently active project *(pinned in Task 5)*.

## File Structure Overview

```text
.gitignore
prototypes/
├── native/
│   ├── Cargo.toml
│   └── crates/
│       ├── proto-ffi/       (cdylib -> proto_engine.dll; C ABI v1, SafeHandles, log callback)
│       ├── proto-render/    (wgpu DX12/WARP, spectrum 64-bar + bass pulse + cosmic-text)
│       ├── proto-audio/     (chunked pcm16, SourceFingerprint, downmix, rubato, FFT, checkpoints, eviction)
│       └── proto-media/     (FFmpeg 7.1.x locator, Job Object, video pipe + ring/preroll, encoder probe, CPAL sync)
└── dotnet/
    ├── WaveStudio.Prototypes.sln
    ├── WaveStudio.Proto.Interop/     (LibraryImport, ABI v1 structs, EngineSafeHandle, PreviewFramePool)
    ├── WaveStudio.Proto.Tests/       (xUnit tests for Prototype A, FFI errors, leak & double-buffer stress)
    └── WaveStudio.Proto.PreviewApp/  (WPF net10.0-windows: IPreviewSurface, overlays, multi-GPU benchmark runner)
docs/superpowers/reports/
├── prototype-b-benchmarks.md         (generated by Task 4)
└── prototype-a-b-c-report.md         (consolidated go/no-go report from Task 6)
```

---

### Task 1: Repository Init & Prototype A — Rust C ABI Library (`proto-ffi`)

**Files:**
- Create: `.gitignore`
- Create: `prototypes/native/Cargo.toml`
- Create: `prototypes/native/crates/proto-ffi/Cargo.toml`
- Create: `prototypes/native/crates/proto-ffi/src/abi.rs`
- Create: `prototypes/native/crates/proto-ffi/src/logging.rs`
- Create: `prototypes/native/crates/proto-ffi/src/lib.rs`
- Test: `prototypes/native/crates/proto-ffi/tests/abi_tests.rs`

**Interfaces:**
- Produces (exported `extern "C"` from `proto_engine.dll`):
  - `WS_ABI_VERSION: u32 = 1`
  - `#[repr(C)] pub enum WsStatus` (exact values from Spec Section 7.2: `Ok = 0` .. `InternalPanic = 99`)
  - `#[repr(C)] pub struct WsEngineConfig { pub struct_size: u32, pub abi_version: u32, pub pcm_lru_bytes: u64, pub spectrum_lru_bytes: u64, pub disk_cache_cap_bytes: u64, pub checkpoint_interval_sec: u32, pub preferred_adapter_mode: u32, pub _reserved: u32 }`
  - `#[repr(C)] pub struct WsFrameMetadata { pub rendered_time_us: i64, pub backend_used: u32, pub render_ms: f32, pub readback_ms: f32, pub flags: u32 }`
  - `ws_get_abi_version() -> u32`
  - `ws_set_log_callback(cb: Option<WsLogCallback>) -> WsStatus`
  - `ws_get_last_error() -> *const c_char`
  - `ws_free_string(ptr: *mut c_char)`
  - `ws_engine_create(cfg: *const WsEngineConfig, out_engine: *mut *mut WsEngineHandle) -> WsStatus`
  - `ws_engine_destroy(engine: *mut WsEngineHandle)`
  - `ws_preview_render_frame(engine: *mut WsEngineHandle, time_us: i64, width: u32, height: u32, out_rgba_ptr: *mut u8, out_rgba_len: usize, out_stride_bytes: *mut u32, out_meta: *mut WsFrameMetadata) -> WsStatus`
  - `ws_debug_trigger_panic(engine: *mut WsEngineHandle) -> WsStatus` *(prototype-only test hook)*

- [ ] **Step 1: Initialize `.gitignore` and git repository (committing existing approved docs)**

Create `.gitignore` ignoring `target/`, `bin/`, `obj/`, `.vs/`, `*.tmp`, `*.part`, `*.pcm16`, `*.peaks`, `*.analysis`, `*.m4a`, `*.mp4`, `*.log`. Run:
```powershell
git init
git add .gitignore docs/superpowers/specs/2026-12-26-wavestudio-mvp-design.md docs/superpowers/plans/2026-12-26-prototypes-a-b-c.md
git commit -m "docs: add approved WaveStudio MVP spec and prototypes plan"
```

- [ ] **Step 2: Create Cargo workspace & failing ABI tests**

Write `prototypes/native/Cargo.toml` (workspace members `crates/proto-ffi`) and `prototypes/native/crates/proto-ffi/tests/abi_tests.rs` asserting:
- `abi_version_matches_spec_v1`: `ws_get_abi_version() == 1`
- `create_rejects_null_and_abi_mismatch`: null `cfg` → `WsStatus::NullPointer`; `abi_version = 99` → `WsStatus::AbiMismatch`; wrong `struct_size` → `WsStatus::InvalidArgument`
- `render_rejects_undersized_buffer`: `out_rgba_len < width * height * 4` → `WsStatus::BufferTooSmall`
- `render_writes_deterministic_sentinel_checksum`: row bytes encode `time_us` + row index xor checksum (verifiable by C# double-buffer stress test)
- `panic_is_caught_and_recorded`: `ws_debug_trigger_panic` returns `WsStatus::InternalPanic` and `ws_get_last_error()` contains `"prototype panic test"`
- `destroy_null_is_safe_noop`

- [ ] **Step 3: Run tests to verify failure**

Run: `cargo test --manifest-path prototypes/native/Cargo.toml -p proto-ffi`
Expected: FAIL (unimplemented symbols / crate skeleton).

- [ ] **Step 4: Implement `abi.rs`, `logging.rs`, and `lib.rs` in `proto-ffi`**

Use `std::cell::RefCell<CString>` thread-local last-error slot, `AtomicPtr` / `Mutex<Option<WsLogCallback>>` log hook, `catch_unwind` wrapper macro around every `extern "C"` entry point, and `Box::into_raw` / `Box::from_raw` for `WsEngineHandle`. Default provisional config values when struct field is `0`: `128 MB`, `64 MB`, `8 GB`, `30 s`.

- [ ] **Step 5: Build DLL and verify tests pass**

Run: `cargo test --manifest-path prototypes/native/Cargo.toml -p proto-ffi; cargo build --manifest-path prototypes/native/Cargo.toml -p proto-ffi --release`
Expected: All 6 tests PASS; `prototypes/native/target/release/proto_engine.dll` exists.

- [ ] **Step 6: Commit**

```powershell
git add prototypes/native/Cargo.toml prototypes/native/Cargo.lock prototypes/native/crates/proto-ffi
git commit -m "proto-a: add Rust C ABI v1 engine shell and panic-safe FFI tests"
```

---

### Task 2: Prototype A — C# `LibraryImport` Interop, Double-Buffered `PreviewFramePool`, & Stress Suite

**Files:**
- Create: `prototypes/dotnet/WaveStudio.Prototypes.sln`
- Create: `prototypes/dotnet/WaveStudio.Proto.Interop/WaveStudio.Proto.Interop.csproj`
- Create: `prototypes/dotnet/WaveStudio.Proto.Interop/NativeMethods.cs`
- Create: `prototypes/dotnet/WaveStudio.Proto.Interop/NativeStructs.cs`
- Create: `prototypes/dotnet/WaveStudio.Proto.Interop/EngineSafeHandle.cs`
- Create: `prototypes/dotnet/WaveStudio.Proto.Interop/PreviewFramePool.cs`
- Create: `prototypes/dotnet/WaveStudio.Proto.Tests/WaveStudio.Proto.Tests.csproj`
- Create: `prototypes/dotnet/WaveStudio.Proto.Tests/PrototypeAFfiTests.cs`

**Interfaces:**
- Consumes: `proto_engine.dll` exports from Task 1.
- Produces:
  - `public sealed class EngineSafeHandle : SafeHandleZeroOrMinusOneIsInvalid`
  - `public sealed class PreviewFramePool : IDisposable` (`AcquireBackBuffer(int w, int h, out nint ptr, out nuint len)`, `SwapBuffers(int w, int h, int stride)`, `TryCopyFront(Action<ReadOnlySpan<byte>, int, int, int> presenter)`)
  - `public static partial class NativeMethods` (`[LibraryImport("proto_engine")]` bindings matching Task 1 signatures verbatim)

- [ ] **Step 1: Scaffold solution, Interop library (`AllowUnsafeBlocks=true`, `net10.0`), and xUnit test project (`Serilog`, `Serilog.Sinks.File`)**

Configure `.csproj` to copy `prototypes/native/target/release/proto_engine.dll` to output directory.

- [ ] **Step 2: Write failing xUnit tests in `PrototypeAFfiTests.cs`**

Tests & exact assertions:
- `AbiHandshakeAndMismatch_BehaveAsSpecified`: `GetAbiVersion() == 1`; `abi_version = 99` returns `WsStatus.AbiMismatch`.
- `CreateDestroy1000x_NoHandleOrMemoryLeak`: loop 1,000× create + dispose after 50 warmup iterations; assert `process.HandleCount` delta `<= 5` and `PrivateMemorySize64` delta `< 5 * 1024 * 1024` (5 MB).
- `DoubleBuffer1080p_Concurrent60Sec_ZeroTornFrames`: writer thread renders `1920×1080` sentinel frames continuously into `Back` and swaps; reader thread validates every row checksum on `Front` for `60 s` (allow `WAVESTUDIO_PROTO_STRESS_SEC` env override for fast CI runs, default `60` when run as prototype benchmark). Assert `tornFrames == 0 && renderedFrames > 0`.
- `ResizeMidStreamAndUndersizedBuffer_ReturnBufferTooSmall`: passing `len = 100` returns `WsStatus.BufferTooSmall`; dynamically resizing `PreviewFramePool` between `960×540` and `1920×1080` during concurrent swaps produces zero exceptions.
- `NullPointerAndRustPanic_PropagateToSerilogWithoutCrash`: invoke null `cfg` → `WsStatus.NullPointer`; invoke `ws_debug_trigger_panic` → `WsStatus.InternalPanic` and assert captured Serilog sink received `"prototype panic test"`.

- [ ] **Step 3: Run tests to verify failure**

Run: `dotnet test prototypes/dotnet/WaveStudio.Prototypes.sln`
Expected: FAIL (missing types/methods).

- [ ] **Step 4: Implement `NativeStructs.cs`, `NativeMethods.cs`, `EngineSafeHandle.cs`, and `PreviewFramePool.cs`**

Use `NativeMemory.AlignedAlloc` (16-byte aligned) for `Front` and `Back` buffers, reallocate only when requested dimensions grow, synchronize swap with a minimal `object _swapLock`, and ensure `ws_set_log_callback(null)` is called cleanly before unregistering delegate.

- [ ] **Step 5: Run tests and confirm Prototype A passes**

Run: `dotnet test prototypes/dotnet/WaveStudio.Prototypes.sln --logger "console;verbosity=normal"`
Expected: PASS (all 5 tests green, including 60s stress test with `0` torn frames and `< 5 MB` private-byte drift).

- [ ] **Step 6: Commit**

```powershell
git add prototypes/dotnet/WaveStudio.Prototypes.sln prototypes/dotnet/WaveStudio.Proto.Interop prototypes/dotnet/WaveStudio.Proto.Tests
git commit -m "proto-a: add C# LibraryImport interop, double-buffered frame pool, and stress tests"
```

---

### Task 3: Prototype B — Rust `wgpu` DX12/WARP Compositor (`proto-render`)

**Files:**
- Create: `prototypes/native/crates/proto-render/Cargo.toml`
- Create: `prototypes/native/crates/proto-render/src/lib.rs`
- Create: `prototypes/native/crates/proto-render/src/adapters.rs`
- Create: `prototypes/native/crates/proto-render/src/shaders/spectrum.wgsl`
- Create: `prototypes/native/crates/proto-render/src/shaders/bass_pulse.wgsl`
- Create: `prototypes/native/crates/proto-render/src/shaders/bgra_readback.wgsl`
- Create: `prototypes/native/crates/proto-render/src/text.rs`
- Modify: `prototypes/native/Cargo.toml` (add member `crates/proto-render`)
- Modify: `prototypes/native/crates/proto-ffi/Cargo.toml` & `src/lib.rs` (add `ws_engine_list_adapters`, `ws_engine_get_capabilities`, delegate `ws_preview_render_frame` to `proto-render` when mode selects GPU/WARP)
- Test: `prototypes/native/crates/proto-render/tests/render_tests.rs`

**Interfaces:**
- Consumes: `WsEngineConfig.preferred_adapter_mode` (`0 = Auto`, `1 = DiscreteGpu`, `2 = IntegratedGpu`, `3 = WarpSoftware`), `WsFrameMetadata`.
- Produces:
  - `pub struct RendererCapabilities { pub adapter_name: String, pub vendor_id: u32, pub device_type: String, pub is_software_fallback: bool, pub max_texture_dimension_2d: u32 }`
  - `pub struct ProtoRenderer { ... }` (`new(mode: AdapterMode) -> Result<Self>`, `capabilities(&self) -> &RendererCapabilities`, `render_frame(&mut self, time_us: i64, width: u32, height: u32, bgra_swizzle: bool, out_pixels: &mut [u8]) -> Result<RenderTimings>`)
  - Exported C ABI: `ws_engine_list_adapters(out_json: *mut *mut c_char) -> WsStatus`
  - Exported C ABI: `ws_engine_get_capabilities(engine, out_json: *mut *mut c_char) -> WsStatus`
  - Exported C ABI: `ws_preview_render_frame_ex(engine, time_us, width, height, bgra_swizzle: u32, out_ptr, out_len, out_stride, out_meta) -> WsStatus`

- [ ] **Step 1: Write failing headless WARP tests in `render_tests.rs`**

Assert:
- `warp_adapter_initializes_and_reports_software_fallback`: `AdapterMode::WarpSoftware` succeeds and `capabilities().is_software_fallback == true`.
- `render_is_deterministic_for_same_timestamp`: rendering `t_us = 1_500_000` twice yields identical pixel bytes (SHA-256 / byte equality).
- `spectrum_bars_and_text_scale_by_short_edge`: rendering `1080×1920` (portrait) vs `1920×1080` (landscape) at `t_us = 500_000` produces non-empty spectrum + text pixels with matching glyph pixel height (`min(w,h)/1080.0 = 1.0`).
- `bgra_swizzle_matches_rgba_channels`: `bgra[i]` equals `rgba[i+2]`, `bgra[i+2]` equals `rgba[i]`.

- [ ] **Step 2: Run tests to verify failure**

Run: `cargo test --manifest-path prototypes/native/Cargo.toml -p proto-render`
Expected: FAIL.

- [ ] **Step 3: Implement `adapters.rs`, WGSL shaders (`spectrum.wgsl`, `bass_pulse.wgsl`, `bgra_readback.wgsl`), `text.rs` (`cosmic-text`), and `ProtoRenderer`**

Render internally to `Rgba8Unorm` offscreen texture (`canvas_a`), apply `bass_pulse.wgsl` into `canvas_b`, draw cached `cosmic-text` label quad, optionally swizzle to BGRA8 in `bgra_readback.wgsl`, copy to 256-byte-aligned staging buffer, record exact `render_ms` and `readback_ms` into `RenderTimings`. Wire `ws_engine_get_capabilities` and `ws_preview_render_frame_ex` in `proto-ffi`.

- [ ] **Step 4: Run tests & release build**

Run: `cargo test --manifest-path prototypes/native/Cargo.toml -p proto-render -p proto-ffi; cargo build --manifest-path prototypes/native/Cargo.toml -p proto-ffi --release`
Expected: All tests PASS.

- [ ] **Step 5: Commit**

```powershell
git add prototypes/native
git commit -m "proto-b: add wgpu DX12/WARP compositor with spectrum, bass pulse, text, and BGRA readback"
```

---

### Task 4: Prototype B — WPF `WriteableBitmapPreviewSurface`, Overlay Handles, & Multi-GPU Benchmark Runner

**Files:**
- Create: `prototypes/dotnet/WaveStudio.Proto.PreviewApp/WaveStudio.Proto.PreviewApp.csproj` (`net10.0-windows`, `UseWPF=true`)
- Create: `prototypes/dotnet/WaveStudio.Proto.PreviewApp/IPreviewSurface.cs`
- Create: `prototypes/dotnet/WaveStudio.Proto.PreviewApp/WriteableBitmapPreviewSurface.cs`
- Create: `prototypes/dotnet/WaveStudio.Proto.PreviewApp/MainWindow.xaml`
- Create: `prototypes/dotnet/WaveStudio.Proto.PreviewApp/MainWindow.xaml.cs`
- Create: `prototypes/dotnet/WaveStudio.Proto.PreviewApp/BenchmarkRunner.cs`
- Modify: `prototypes/dotnet/WaveStudio.Prototypes.sln` (add project)
- Modify: `prototypes/dotnet/WaveStudio.Proto.Interop/NativeMethods.cs` (add `ws_engine_list_adapters`, `ws_engine_get_capabilities`, `ws_preview_render_frame_ex`)
- Report Output: `docs/superpowers/reports/prototype-b-benchmarks.md`

**Interfaces:**
- Consumes: `NativeMethods.ListAdapters`, `NativeMethods.GetCapabilities`, `NativeMethods.RenderFrameEx`, `PreviewFramePool`.
- Produces:
  - `public interface IPreviewSurface { void Present(ReadOnlySpan<byte> bgraPixels, int width, int height, int strideBytes); void Clear(); }`
  - `public sealed class WriteableBitmapPreviewSurface : IPreviewSurface`
  - CLI switch `--benchmark <output.md>` running 120 warmup-excluded frames per combination across `1080p30`/`1080p60` targets × (`Full 1920×1080`, `1/2 960×540`, `1/4 480×270`) × (`DiscreteGpu`, `IntegratedGpu`, `WarpSoftware`).

- [ ] **Step 1: Add WPF project with `IPreviewSurface`, `WriteableBitmapPreviewSurface` (`PixelFormats.Bgra32`), and interactive WPF `Canvas` overlay**

Overlay includes a draggable selection box + 4 corner scale handles drawn directly over the animated `Image` control (`WriteableBitmap`) to confirm zero airspace clipping, plus adapter dropdown, Preview Quality buttons (`Full` / `1/2` / `1/4`), and live FPS / Render ms / Readback ms / Copy ms readout.

- [ ] **Step 2: Implement `BenchmarkRunner.cs` (`--benchmark`)**

For each available adapter on this machine (`NVIDIA GeForce RTX 3050`, `Intel Iris Xe`, `WARP`), measure p50 & p95 for **GPU Render (ms)**, **Staging Readback (ms)**, **WPF Copy/Present (ms)**, **Total Frame (ms)**, and **Effective FPS** across `Full`, `1/2`, `1/4` at `1080p30` and `1080p60` target cadences. Record hardware metadata in markdown output.

- [ ] **Step 3: Build, run `--benchmark`, and visually verify interactive overlays**

Run:
```powershell
dotnet build prototypes/dotnet/WaveStudio.Prototypes.sln -c Release
dotnet prototypes/dotnet/WaveStudio.Proto.PreviewApp/bin/Release/net10.0-windows/WaveStudio.Proto.PreviewApp.dll --benchmark "docs/superpowers/reports/prototype-b-benchmarks.md"
```
Expected: Benchmark markdown generated with real timings for RTX 3050, Iris Xe, and WARP; no crashes. Check against Spec thresholds (`>= 58 FPS` Full dGPU, `>= 55 FPS` 1/2 iGPU, clean WARP timings logged). Launch interactively once to verify drag handles render over the live spectrum with zero clipping.

- [ ] **Step 4: Commit**

```powershell
git add prototypes/dotnet docs/superpowers/reports/prototype-b-benchmarks.md
git commit -m "proto-b: add WPF WriteableBitmap preview app, overlays, and multi-GPU benchmark report"
```

---

### Task 5: Prototype C — Long-Form Chunked Audio Engine (`proto-audio`)

**Files:**
- Create: `prototypes/native/crates/proto-audio/Cargo.toml`
- Create: `prototypes/native/crates/proto-audio/src/lib.rs`
- Create: `prototypes/native/crates/proto-audio/src/fingerprint.rs`
- Create: `prototypes/native/crates/proto-audio/src/downmix_resample.rs`
- Create: `prototypes/native/crates/proto-audio/src/cache_store.rs`
- Create: `prototypes/native/crates/proto-audio/src/analyzer.rs`
- Create: `prototypes/native/crates/proto-audio/src/eviction.rs`
- Create: `prototypes/native/crates/proto-audio/src/bin/bench_longform.rs`
- Modify: `prototypes/native/Cargo.toml` (add member `crates/proto-audio`)
- Test: `prototypes/native/crates/proto-audio/tests/audio_tests.rs`

**Interfaces:**
- Consumes: `symphonia`, `rubato`, `blake3`, `crc32fast`, `rustfft`.
- Produces:
  - `pub struct AudioCacheConfig { pub pcm_lru_bytes: usize, pub spectrum_lru_bytes: usize, pub disk_cache_cap_bytes: u64, pub checkpoint_interval_sec: u32, pub min_free_disk_floor_bytes: u64 }` (defaults: `128 MB`, `64 MB`, `8 GB`, `30 s`, `512 MB`)
  - `pub struct SourceFingerprint { pub file_size_bytes: u64, pub mtime_utc_ns: i64, pub blake3_digest: [u8; 32], pub pipeline_format_version: u32 }`
  - `pub const CHUNK_FRAMES: usize = 192_000;` (`4 s` at `48 kHz`), `pub const FFT_SIZE: usize = 2048;`, `pub const FFT_HOP: usize = 400;` (`120 Hz`)
  - `pub struct CheckpointHeader { pub fingerprint: SourceFingerprint, pub last_committed_chunk_idx: u64, pub source_preroll_seek_us: i64, pub fft_overlap_tail_mono_f32: [f32; 2048], pub tail_verify_frames_i16: [i16; 128], pub header_crc32: u32 }`
  - `pub fn compute_fingerprint(path: &Path, pipeline_version: u32) -> io::Result<SourceFingerprint>`
  - `pub fn downmix_to_stereo(layout: ChannelLayout, input: &[f32], out: &mut Vec<[f32; 2]>)`
  - `pub fn evict_lru_caches(cache_root: &Path, cap_bytes: u64, active_project_dir: &Path) -> io::Result<u64>`
  - `pub struct LongFormAudioEngine { ... }` (incremental indexing w/ `.part` checkpoints, progressive waveform availability, `seek_and_read`, deterministic Attack/Release evaluator)

- [ ] **Step 1: Write failing tests in `audio_tests.rs`**

Assert:
- `fingerprint_detects_in_place_byte_change_same_size_same_mtime`: modifying 1 byte inside head/mid/tail window with identical size and restored mtime invalidates cache.
- `downmix_mono_stereo_5_1_matches_itu_matrix`: mono duplicates `L=M, R=M`; stereo passes through; 5.1 applies `0.7071` FC/BL/BR weights and drops LFE, clamped to `[-1.0, 1.0]`.
- `resampler_44100_to_48000_chunk_boundary_matches_monolithic`: chunked decode+resample matches single-pass output within `<= 1` LSB `i16`.
- `fft_overlap_tail_mono_f32_2048_matches_monolithic`: chunked 120 Hz FFT matches monolithic FFT bit-equivalently (max float diff `< 1e-6`).
- `scrub_attack_release_is_deterministic`: evaluating timestamp `T` after jumping backward equals sequential forward pass.
- `checkpoint_resume_and_vbr_tail_mismatch_fallback`: interrupt after chunk 10 → resume produces identical final `.pcm16`/`.analysis`; corrupting `tail_verify_frames_i16` triggers clean full re-index.
- `low_disk_space_check_pauses_cleanly`: simulated free bytes below `required * 1.25 + 512 MB` returns structured `DiskSpaceLow` error without corrupting `.part`.
- `lru_eviction_never_evicts_active_project`: across 3 synthetic project cache dirs exceeding cap, oldest closed project `.pcm16` is evicted first; active project files remain untouched.

- [ ] **Step 2: Run tests to verify failure**

Run: `cargo test --manifest-path prototypes/native/Cargo.toml -p proto-audio`
Expected: FAIL.

- [ ] **Step 3: Implement `fingerprint.rs`, `downmix_resample.rs`, `cache_store.rs`, `analyzer.rs`, `eviction.rs`, `lib.rs`, and `bin/bench_longform.rs`**

Ensure `bench_longform` generates synthetic **15-minute**, **1-hour**, and **3-hour** 48 kHz stereo audio files in temp dir (cleaning up afterwards unless `--keep`), measures **both cold-cache and warm-cache** metrics matching Spec Section 9.7, and reports **Audio Cache LRU bytes separately from Total Process RSS (Windows `GetProcessMemoryInfo` / `PrivateUsage`)**.

- [ ] **Step 4: Run tests and long-form benchmarks**

Run:
```powershell
cargo test --manifest-path prototypes/native/Cargo.toml -p proto-audio
cargo run --manifest-path prototypes/native/Cargo.toml -p proto-audio --release --bin bench_longform
```
Expected: All 8 tests PASS; benchmark prints cold vs. warm tables for 15m / 1h / 3h showing LRU `<= 192 MB`, total RSS `<= 240 / 270 / 300 MB`, first progressive waveform `< 1.0 / 1.5 / 2.0 s`, cold indexing `< 5 / 20 / 60 s`, uncached NVMe seek `< 25 / 35 / 50 ms`, warm seek `< 5 ms`.

- [ ] **Step 5: Commit**

```powershell
git add prototypes/native/Cargo.toml prototypes/native/Cargo.lock prototypes/native/crates/proto-audio
git commit -m "proto-c: add chunked long-form audio engine, checkpoints, eviction, and 15m/1h/3h benchmarks"
```

---

### Task 6: Prototype C — Managed FFmpeg Video Pipe, `CPAL` A/V Sync, Encoder Probe, & Consolidated Report

**Files:**
- Create: `prototypes/native/crates/proto-media/Cargo.toml`
- Create: `prototypes/native/crates/proto-media/src/lib.rs`
- Create: `prototypes/native/crates/proto-media/src/ffmpeg_locate.rs`
- Create: `prototypes/native/crates/proto-media/src/encoder_probe.rs`
- Create: `prototypes/native/crates/proto-media/src/job_object.rs`
- Create: `prototypes/native/crates/proto-media/src/video_pipe.rs`
- Create: `prototypes/native/crates/proto-media/src/bin/bench_av_sync.rs`
- Modify: `prototypes/native/Cargo.toml` (add member `crates/proto-media`)
- Test: `prototypes/native/crates/proto-media/tests/media_tests.rs`
- Create: `docs/superpowers/reports/prototype-a-b-c-report.md`

**Interfaces:**
- Consumes: `WAVESTUDIO_FFMPEG_DIR` (or explicit path), `proto-audio` clock & chunks, `cpal`, `ringbuf`, Win32 Job Object API (`CreateJobObjectW`, `SetInformationJobObject` with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, `AssignProcessToJobObject`).
- Produces:
  - `pub fn locate_and_validate_ffmpeg(configured_dir: Option<&Path>) -> Result<FfmpegPaths, MediaError>` (requires `>= 6.0`; warns if != pinned `7.1.x`)
  - `pub fn probe_encoders(ffmpeg: &Path) -> Vec<EncoderProbeResult>` (tests `h264_nvenc`, `h264_qsv`, `h264_amf`, `libx264`, `libopenh264`, `h264_mf` with **both** `-hw_encoding 0` software and `-hw_encoding 1` hardware modes)
  - `pub struct VideoPipeDecoder { ... }` (16–32 frame ring buffer, 8-frame `loop_preroll`, seek hysteresis `15 frames`, Job Object termination)
  - Consolidated report `docs/superpowers/reports/prototype-a-b-c-report.md` covering A, B, and C metrics, encoder probe table, FFmpeg version used, and go/no-go recommendations for full MVP planning.

- [ ] **Step 1: Write failing tests in `media_tests.rs`**

Assert:
- `missing_ffmpeg_returns_actionable_error`: empty/invalid dir returns `MediaError::FfmpegNotFound` with path details.
- `version_parser_enforces_floor_6_0`: `"ffmpeg version 5.1.4"` → `MediaError::FfmpegInvalid`; `"ffmpeg version 7.1.1"` → `Ok((7, 1, 1))`; `"ffmpeg version 6.1.2"` → `Ok((6, 1, 2))` with non-pinned warning flag.
- `source_timestamp_loop_hold_stop_matches_spec`: deterministic `Loop` (`rem_euclid`), `HoldLastFrame`, and `StopHide` outputs across wrap boundaries.
- `job_object_kills_child_ffmpeg_on_drop` *(skipped cleanly if `WAVESTUDIO_FFMPEG_DIR` unset, reporting exact skip reason)*: spawning a long decode pipe and dropping the decoder leaves `0` surviving child `ffmpeg.exe` processes.

- [ ] **Step 2: Run tests to verify failure**

Run: `cargo test --manifest-path prototypes/native/Cargo.toml -p proto-media`
Expected: FAIL.

- [ ] **Step 3: Implement `ffmpeg_locate.rs`, `encoder_probe.rs`, `job_object.rs`, `video_pipe.rs`, and `bin/bench_av_sync.rs`**

In `bench_av_sync`, if `WAVESTUDIO_FFMPEG_DIR` is configured:
1. Run `probe_encoders` and print exact availability + mode (`SW` vs `HW`) + error reasons.
2. Generate a synthetic 10s 1080p30 H.264 test loop + 3-minute audio track (or use provided `--video`/`--audio` flags).
3. Drive playback with `CPAL` sample clock for 3 minutes (or `--seconds` override), recording `video_frame_ts - audio_clock_ts` drift stats, **10+ loop crossings** (checking non-black frame sentinel), **20 random forward/backward scrubs** (measuring seek recovery ms), and confirming `0` orphaned `ffmpeg.exe` processes on cancel/exit.

- [ ] **Step 4: Run tests, run `bench_av_sync` (if local FFmpeg 7.1.x is installed; otherwise report clearly what requires user's local FFmpeg path), and write `docs/superpowers/reports/prototype-a-b-c-report.md`**

Run:
```powershell
cargo test --manifest-path prototypes/native/Cargo.toml -p proto-media
cargo run --manifest-path prototypes/native/Cargo.toml -p proto-media --release --bin bench_av_sync
```
Expected: All unit tests PASS; `docs/superpowers/reports/prototype-a-b-c-report.md` records measured results for Prototypes A, B, and C (plus any skipped live-FFmpeg checks if FFmpeg is not yet installed locally) and calls out any spec adjustments needed before MVP implementation.

- [ ] **Step 5: Commit**

```powershell
git add prototypes/native/Cargo.toml prototypes/native/Cargo.lock prototypes/native/crates/proto-media docs/superpowers/reports/prototype-a-b-c-report.md
git commit -m "proto-c: add FFmpeg locator, encoder prober, Job Object video pipe, and prototype report"
```
