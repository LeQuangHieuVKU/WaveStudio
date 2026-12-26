# WaveStudio Prototypes A–C Consolidated Validation Report

- **Date (UTC):** 2026-12-26
- **Specification Baseline:** [2026-12-26-wavestudio-mvp-design.md](../specs/2026-12-26-wavestudio-mvp-design.md)
- **Implementation Plan:** [2026-12-26-prototypes-a-b-c.md](../plans/2026-12-26-prototypes-a-b-c.md)
- **Detailed Prototype B Benchmark Data:** [prototype-b-benchmarks.md](prototype-b-benchmarks.md)
- **Reference Host Environment:** Windows 11 x64 (`Microsoft Windows 10.0.26300`), Intel Core i5-12500H (12C/16T), NVIDIA GeForce RTX 3050 Laptop GPU (`0x10DE`), Intel Iris Xe Graphics (`0x8086`), Microsoft Basic Render Driver / WARP (`0x1414`), Realtek High Definition Audio (WASAPI `48,000 Hz`, 2 ch, `F32`), NVMe SSD, `.NET 10.0.15`, `rustc 1.100.1` (`stable-x86_64-pc-windows-msvc`).
- **FFmpeg Local Status:** **NOT INSTALLED / BLOCKED** (`WAVESTUDIO_FFMPEG_DIR` unset; 0 `ffmpeg.exe`/`ffprobe.exe` binaries found on `PATH` or standard Windows locations). Zero live FFmpeg numbers were fabricated.

---

## 1. Executive Summary & Overall Go/No-Go Recommendation

**Recommendation: CONDITIONAL GO for MVP Production Architecture & Planning.**

- **Prototype A (C#/Rust C ABI v1, SafeHandles, Double-Buffered 1080p Transfer, Panic Boundary): PASS.** All 5 C# interop/stress tests (including the real 60-second concurrent 1080p double-buffer stress run with 0 torn frames and 1,000× create/dispose with 0 handle growth) and all 12 Rust `proto-ffi` ABI tests passed with zero crashes or leaks.
- **Prototype B (`wgpu` DX12/WARP Compositor + WPF `WriteableBitmapPreviewSurface` + Overlays): PASS.** All 3 host adapters (RTX 3050 dGPU, Intel Iris Xe iGPU, WARP CPU) passed Spec Section 14.2 with substantial headroom: RTX 3050 Full 1080p60 achieved **179.8 FPS** (`>= 58 FPS` gate), Intel Iris Xe 1/2 1080p60 achieved **209.3 FPS** (`>= 55 FPS` gate), WARP Full/1/2/1/4 logged clean timings (**52.5 / 174.2 / 445.1 FPS**) with zero crashes, and WPF interactive overlays rendered above `WriteableBitmap` with zero airspace clipping. A critical WPF tuning discovery (`RenderOptions.BitmapScalingMode="Linear"` vs WPF's `HighQuality` Fant CPU resampler) eliminated a `~10–13 ms/frame` 1080p UI copy stall.
- **Prototype C — Long-Form Chunked Audio Engine (`proto-audio`): PASS.** 8/8 unit tests and **100% of Spec Section 9.7 cold-cache and warm-cache targets across 15-minute, 1-hour, and 3-hour tracks** passed (3h cold index `10.20s` vs `< 60s`, 3h saturated LRU `191.3 MiB <= 192 MiB`, total process RSS `227.9 MiB <= 300 MB`, warm seek p95 `0.001 ms < 5 ms`).
- **Prototype C — Managed FFmpeg, Encoder Probing, Win32 Job Object, & CPAL A/V Sync (`proto-media` + `proto-audio` integration): PARTIAL (Unit/Job-Object/CPAL PASS; Live FFmpeg BLOCKED).** All 14/14 `proto-media` tests passed (including live Win32 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` 0-orphan verification, live `LongFormAudioEngine` → `CpalMasterClock` streaming with `0` underruns and bit-exact band parity, and mock 12-loop `loop_preroll` + seek hysteresis verification). Live FFmpeg runtime encoder probing (`h264_nvenc`, `h264_qsv`, `h264_amf`, `libx264`, `libopenh264`, `h264_mf -hw_encoding 0/1`) and 3-minute live FFmpeg decode-pipe A/V sync are **explicitly blocked** until a local FFmpeg `7.1.x` (`>= 6.0`) build is provided via `WAVESTUDIO_FFMPEG_DIR`.

**Conditions to lift Conditional GO → Full GO (before locking final export/packaging defaults):**
1. Install local FFmpeg `7.1.x` (`7.1.1` reference) and run the single-command live `bench_av_sync` harness (Section 6.4) to capture real encoder probe availability (`h264_nvenc`, `h264_qsv`, `libx264`, `h264_mf` SW vs HW) and live 3-minute video-pipe A/V drift (`<= ±20 ms`), 10+ loop crossings (`0` black frames), 20 scrubs (`< 250 ms`), and `ffmpeg.exe` 0-orphan confirmation.
2. Enforce the Spec Section 7.4 single shared `wgpu::Device` + precompiled pipelines rule in production MVP (prototype-level DX12/FXC concurrent init crash `#42` is already fixed via `DX12_INIT_LOCK` in `#45`, 5/5 parallel runs passing).

---

## 2. Task-by-Task Status Table

| Task | Scope | Status | Commit Hash | Tests Verified | Spec Acceptance Gates |
|---|---|---:|---|---|---|
| **Task 1** | Prototype A — Rust C ABI v1 Shell (`proto-ffi`) | **PASS** | `17b8a4b` | `12/12` Rust (`proto-ffi`, incl. Task 3 additions) | `WS_ABI_VERSION=1`, `WsEngineConfig` 48B, `WsFrameMetadata` 24B, `catch_unwind` panic boundary, thread-local `ws_get_last_error` |
| **Task 2** | Prototype A — C# `LibraryImport`, `PreviewFramePool`, Stress Suite | **PASS** | `1e8ff58` | `5/5` .NET (`PrototypeAFfiTests`) | 0 handle growth (`1,000×`), `-0.223 MB` private delta (`< 5 MB`), `60.03s` 1080p double-buffer `0` torn frames, `0xA5` canary intact, Serilog panic capture |
| **Task 3** | Prototype B — Rust `wgpu` DX12/WARP Compositor (`proto-render` + `proto-ffi` ex) | **PASS** | `52678a6`, `1fe2d1c` | `4/4` Rust (`proto-render`, 5/5 parallel runs) + `12/12` (`proto-ffi`) | DX12 RTX 3050 / Iris Xe / WARP init, deterministic pixels, short-edge `cosmic-text` scaling, GPU BGRA swizzle, `DX12_INIT_LOCK` parallel safety (`1fe2d1c`) |
| **Task 4** | Prototype B — WPF `WriteableBitmapPreviewSurface`, Overlays, Multi-GPU Benchmarks | **PASS** | `ca538bc` | `9/9` .NET (`5/5` Task 2 + `4/4` `PrototypeBInteropTests`) | RTX 3050 Full `179.8 FPS >= 58`, Iris Xe 1/2 `209.3 FPS >= 55`, WARP calibrated, `60/60` resize stress, 0 airspace clipping |
| **Task 5** | Prototype C — Long-Form Chunked Audio Engine (`proto-audio`) | **PASS** | `f488374` | `8/8` Rust (`proto-audio`) + `bench_longform` 15m/1h/3h | 100% PASS on all Spec Section 9.7 cold & warm targets (`LRU <= 192 MiB`, `RSS <= 240/270/300 MB`, seek `< 50 ms` cold / `< 5 ms` warm) |
| **Task 6** | Prototype C — Managed FFmpeg, Encoder Probe, Job Object, CPAL A/V Sync (`proto-media`) | **PARTIAL (Live FFmpeg BLOCKED)** | `f488374` | `14/14` Rust (`proto-media`) + `--cpal-only` | Unit tests, Win32 Job Object 0-orphan kill, `LongFormAudioEngine` → `CpalMasterClock` (`0` underruns) **PASS**; live FFmpeg encoder probe & 3-min video-pipe sync **BLOCKED** (FFmpeg absent) |

**Unified Automated Test Totals:** **`9/9` .NET tests PASS** (`WaveStudio.Prototypes.sln`, Release, 0 warnings) + **`38/38` Rust tests PASS** (`prototypes/native/Cargo.toml`: `8/8 proto-audio` + `12/12 proto-ffi` + `14/14 proto-media` + `4/4 proto-render`, Release, 0 warnings). Production `src/` and `native/` remain completely untouched.

---

## 3. Prototype A — C# / Rust FFI Bridge & Ownership (`PASS`)

Verified independently by `@verifier` (`#12`, `#21`) on `17b8a4b` + `1e8ff58`:

- **ABI v1 Handshake & Struct Layout:** `ws_get_abi_version() == 1`; `sizeof(WsEngineConfig) == 48` (offsets `0, 4, 8, 16, 24, 32, 36, 40`); `sizeof(WsFrameMetadata) == 24` (offsets `0, 8, 12, 16, 20`); `abi_version = 99` returns `WsStatus.AbiMismatch (3)`; wrong `struct_size = 44` returns `WsStatus.InvalidArgument (1)`.
- **1,000× Create/Destroy Leak Test (50 warmup + 1,000 iterations):**
  - Author run: HandleCount `359 -> 359` (**delta `0`**, target `<= 5`), PrivateMemorySize64 `-233,472 B` (**`-0.223 MB`**, target `< 5 MB`).
  - Independent `@verifier` re-run: HandleCount `359 -> 359` (**delta `0`**), PrivateMemorySize64 **`-0.211 MB`**.
  - Post-Task 3 lazy DX12 regression check: completed in `15 ms`, confirming `ws_engine_create` never eagerly constructs DX12 devices.
- **60-Second Concurrent 1080p Double-Buffer Stress (`PreviewFramePool` 16-byte aligned `NativeMemory.AlignedAlloc`):**
  - Author run (`60.03 s`): `2,171` rendered / `2,171` verified frames (`36.2 FPS`), every row FNV-1a checksum verified, **`0` torn frames**, `2` total allocations.
  - Independent `@verifier` re-run (`60.04 s`): `1,815` rendered / `1,815` verified (`30.2 FPS`), **`0` torn frames**, `2` allocations.
- **Mid-Stream Resize & Undersized Buffer Safety:** `len = 100` returns `WsStatus.BufferTooSmall (14)` with `128-byte 0xA5` guard canary 100% intact (`0` OOB writes); live concurrent `960x540 <-> 1920x1080` swaps produced `0` torn frames and `4` grow-only allocations.
- **Null Pointer & Rust Panic Boundary:** `ws_engine_create(null, ...)` returns `WsStatus.NullPointer (2)`; `ws_debug_trigger_panic` returns `WsStatus.InternalPanic (99)` without terminating the CLR, and `"prototype panic test"` was captured in `ws_get_last_error()`, Serilog memory sink, and `Serilog.Sinks.File`. Unregistering via `ws_set_log_callback(null)` succeeded cleanly.

---

## 4. Prototype B — `wgpu` DX12/WARP Compositor & WPF Preview (`PASS`)

### 4.1 Native Rust `wgpu` DX12/WARP Timings (`proto-render`, BGRA, `52678a6`)
Measured directly on `proto_engine.dll` (30 frames after 5 warmup; 10 frames for WARP 1080p):
- **`NVIDIA GeForce RTX 3050 Laptop GPU` (`DiscreteGpu`, `0x10DE`, `backend_used=1`):** `1920x1080` = `0.46 ms` render + `1.78 ms` readback (`2.24 ms` / ~445.5 FPS); `960x540` = `0.79 ms` (~1273.3 FPS); `480x270` = `0.40 ms` (~2506.5 FPS).
- **`Intel(R) Iris(R) Xe Graphics` (`IntegratedGpu`, `0x8086`, `backend_used=1`):** `1920x1080` = `3.24 ms` render + `4.13 ms` readback (`7.37 ms` / ~135.7 FPS); `960x540` = `2.78 ms` (~359.6 FPS); `480x270` = `1.48 ms` (~674.7 FPS).
- **`Microsoft Basic Render Driver` (`Cpu` / WARP, `0x1414`, `backend_used=2`):** `1920x1080` = `10.18 ms` render + `2.34 ms` readback (`12.51 ms` / ~79.9 FPS); `960x540` = `3.58 ms` (~279.2 FPS); `480x270` = `1.46 ms` (~684.2 FPS).

### 4.2 End-to-End WPF `WriteableBitmapPreviewSurface` Multi-GPU Benchmark Matrix (`ca538bc`)
Full end-to-end measurements (`120` measured frames after `15` warmup, `bgra_swizzle=1`, `PreviewFramePool` double buffer → WPF Dispatcher `WriteableBitmap.Lock/Buffer.MemoryCopy/AddDirtyRect/Unlock`, from [prototype-b-benchmarks.md](prototype-b-benchmarks.md)):

| Adapter | Cadence | Quality | GPU Render p50 / p95 (ms) | Staging Readback p50 / p95 (ms) | WPF Copy p50 / p95 (ms) | Total Frame p50 / p95 (ms) | Effective FPS | Gate |
|---|---|---|---:|---:|---:|---:|---:|---|
| **RTX 3050** (`DiscreteGpu`) | `1080p30` | `Full 1920x1080` | 0.59 / 0.95 | 2.74 / 3.29 | 1.63 / 2.43 | 5.43 / 6.76 | **178.6** | PASS (100% <= 33.33 ms) |
| **RTX 3050** (`DiscreteGpu`) | `1080p60` | `Full 1920x1080` | 0.59 / 0.93 | 2.82 / 3.30 | 1.64 / 2.23 | 5.59 / 6.42 | **179.8** | **PASS (>= 58 FPS)** |
| **RTX 3050** (`DiscreteGpu`) | `1080p30` | `1/2 960x540` | 0.44 / 0.73 | 0.76 / 1.16 | 0.41 / 1.21 | 2.06 / 2.87 | **474.4** | PASS |
| **RTX 3050** (`DiscreteGpu`) | `1080p60` | `1/2 960x540` | 0.43 / 0.79 | 0.78 / 1.10 | 0.38 / 0.80 | 1.97 / 2.67 | **491.1** | PASS |
| **RTX 3050** (`DiscreteGpu`) | `1080p30` | `1/4 480x270` | 0.32 / 0.55 | 0.27 / 0.44 | 0.32 / 0.71 | 1.26 / 1.77 | **786.0** | PASS |
| **RTX 3050** (`DiscreteGpu`) | `1080p60` | `1/4 480x270` | 0.35 / 0.78 | 0.30 / 0.63 | 0.12 / 0.28 | 1.02 / 2.19 | **826.7** | PASS |
| **Intel Iris Xe** (`IntegratedGpu`) | `1080p30` | `Full 1920x1080` | 2.17 / 3.10 | 2.86 / 3.79 | 1.70 / 2.75 | 7.83 / 9.96 | **126.1** | PASS |
| **Intel Iris Xe** (`IntegratedGpu`) | `1080p60` | `Full 1920x1080` | 1.98 / 2.76 | 2.65 / 3.52 | 1.44 / 2.32 | 7.04 / 8.80 | **138.6** | PASS |
| **Intel Iris Xe** (`IntegratedGpu`) | `1080p30` | `1/2 960x540` | 1.02 / 1.47 | 1.71 / 2.49 | 0.24 / 0.43 | 3.70 / 4.67 | **265.4** | PASS |
| **Intel Iris Xe** (`IntegratedGpu`) | `1080p60` | `1/2 960x540` | 1.16 / 1.89 | 2.47 / 3.49 | 0.26 / 0.45 | 4.73 / 5.75 | **209.3** | **PASS (>= 55 FPS)** |
| **Intel Iris Xe** (`IntegratedGpu`) | `1080p30` | `1/4 480x270` | 1.38 / 3.62 | 1.61 / 2.31 | 0.08 / 0.15 | 3.73 / 4.86 | **260.2** | PASS |
| **Intel Iris Xe** (`IntegratedGpu`) | `1080p60` | `1/4 480x270` | 1.06 / 2.92 | 1.68 / 2.42 | 0.07 / 0.16 | 3.64 / 4.65 | **271.9** | PASS |
| **WARP** (`Microsoft Basic Render Driver`) | `1080p30` | `Full 1920x1080` | 9.57 / 18.39 | 2.37 / 4.79 | 0.81 / 1.82 | 12.82 / 24.81 | **70.2** | PASS (99.2% <= 33.33 ms) |
| **WARP** (`Microsoft Basic Render Driver`) | `1080p60` | `Full 1920x1080` | 12.67 / 18.31 | 3.41 / 5.49 | 1.35 / 2.75 | 17.59 / 25.16 | **52.5** | PASS (logged) |
| **WARP** (`Microsoft Basic Render Driver`) | `1080p30` | `1/2 960x540` | 4.13 / 4.97 | 0.82 / 1.35 | 0.36 / 0.56 | 5.65 / 6.82 | **173.9** | PASS (logged) |
| **WARP** (`Microsoft Basic Render Driver`) | `1080p60` | `1/2 960x540` | 4.07 / 4.90 | 0.87 / 1.32 | 0.37 / 0.62 | 5.64 / 6.46 | **174.2** | PASS (logged) |
| **WARP** (`Microsoft Basic Render Driver`) | `1080p30` | `1/4 480x270` | 1.63 / 1.92 | 0.31 / 0.44 | 0.09 / 0.14 | 2.25 / 2.66 | **435.1** | PASS (logged) |
| **WARP** (`Microsoft Basic Render Driver`) | `1080p60` | `1/4 480x270` | 1.63 / 1.79 | 0.29 / 0.40 | 0.09 / 0.15 | 2.22 / 2.54 | **445.1** | PASS (logged) |

*(Independent `@verifier` live re-run under active background swarm load also passed all gates: RTX 3050 Full 1080p60 `78.8 FPS`, Iris Xe 1/2 1080p60 `155.6 FPS`, WARP Full/1/2/1/4 `50.2 / 150.6 / 359.5 FPS`.)*

### 4.3 Critical Prototype B Engineering Findings
- **WPF `BitmapScalingMode` Discovery:** Using `RenderOptions.BitmapScalingMode="HighQuality"` triggered WPF's CPU Fant resampler during `WriteableBitmap.Lock()`, stalling 1080p UI copy for `~10–13 ms/frame` (`12.71 ms`, capping RTX 3050 at `56.7 FPS`). Switching `PreviewImage` to `RenderOptions.BitmapScalingMode="Linear"` (GPU bilinear) cut 1080p WPF Copy to **`1.64 ms`** and tripled effective throughput to **`179.8 FPS`**. This setting is mandatory for MVP.
- **Resize Stress & Zero Airspace Clipping:** `60/60` rapid `Full -> 1/2 -> 1/4 -> Full` switches succeeded with `0` crashes (`46` `WriteableBitmap` reallocations, `3` grow-only `PreviewFramePool` allocations, `-228.54 MB` post-GC private delta). Visual tree Z-order, 5/5 `VisualTreeHelper.HitTest` checks (selection box + `NW/NE/SW/SE` handles), interactive move/resize clamping, and `RenderTargetBitmap` pixel inspection (`179,819` live `wgpu` pixels + `57,235` `#3B82F6` overlay pixels + `1,901` `#EAECEF` handle pixels) confirmed zero airspace clipping.
- **Separate Readback Phase Headroom:** `proto-render` currently submits render and staging readback in two `queue.submit`+`poll` phases for clean instrumentation; merging into one submission in MVP will reduce per-frame latency further.

---

## 5. Prototype C — Long-Form Chunked Audio Engine (`PASS`)

Verified across `8/8` unit tests (`proto-audio`) and live `bench_longform` execution on real synthetic 15-minute, 1-hour, and 3-hour 48 kHz stereo WAVs (`#31`, independently re-run by `@verifier` in `#32`):

### 5.1 Cold-Cache & Saturated LRU Memory Benchmarks (vs. Spec Section 9.7)

| Case | 1st Progressive Waveform (Target) | Cold Full Indexing (Target) | Uncached Seek p50 / p95 / max (Target) | PCM + Spectrum LRU (Target `<= 192 MiB`) | Total Process RSS / PrivateUsage (Target RSS) | On-Disk Cache |
|---|---:|---:|---:|---:|---:|---:|
| **15m** (`900 s`) | `19.8 ms` (`< 1000 ms` **PASS**) | `0.83 s` (`< 5 s` **PASS**) | `0.52 / 0.64 / 0.72 ms` (`< 25 ms` **PASS**) | `127.4 + 13.2 = 140.6 MiB` (**PASS**) | `149.1 / 146.2 MiB` (`<= 240 MB` **PASS**) | `180.5 MiB` |
| **1h** (`3600 s`) | `16.5 ms` (`< 1500 ms` **PASS**) | `3.33 s` (`< 20 s` **PASS**) | `0.51 / 0.70 / 0.80 ms` (`< 35 ms` **PASS**) | `127.4 + 52.7 = 180.2 MiB` (**PASS**) | `196.2 / 195.3 MiB` (`<= 270 MB` **PASS**) | `722.0 MiB` |
| **3h** (`10800 s`) | `12.8 ms` (`< 2000 ms` **PASS**) | `10.20 s` (`< 60 s` **PASS**) | `0.53 / 0.71 / 0.88 ms` (`< 50 ms` **PASS**) | `127.4 + 63.9 = 191.3 MiB` (**PASS**) | `227.9 / 230.7 MiB` (`<= 300 MB` **PASS**) | `2166.0 MiB` |

*(Independent `@verifier` re-run under load also passed 100% of targets: 3h 1st waveform `241.4 ms`, cold index `21.12 s`, uncached seek p95 `0.82 ms`, LRU `191.3 MiB`, RSS `227.9 MiB` / Private `230.9 MiB`, peak WorkingSet `227.9 MiB`.)*

### 5.2 Warm-Cache Benchmarks (vs. Spec Section 9.7)

| Case | Warm Open (Target) | Warm LRU Seek p50 / p95 / max (Target) | Envelope Re-eval (Target) | Beat Re-eval | Warm LRU | Warm RSS / PrivateUsage |
|---|---:|---:|---:|---:|---:|---:|
| **15m** | `2.3 ms` (`< 150 ms` **PASS**) | `0.000 / 0.001 / 0.001 ms` (`< 5 ms` **PASS**) | `0.37 ms` (`< 1 ms` **PASS**) | `0.06 ms` | `14.6 MiB` | `23.6 / 20.9 MiB` |
| **1h** | `6.6 ms` (`< 250 ms` **PASS**) | `0.001 / 0.001 / 0.002 ms` (`< 5 ms` **PASS**) | `1.55 ms` (`< 2 ms` **PASS**) | `0.24 ms` | `14.6 MiB` | `33.9 / 31.1 MiB` |
| **3h** | `213.0 ms` (`< 400 ms` **PASS**) | `0.001 / 0.001 / 0.001 ms` (`< 5 ms` **PASS**) | `4.68 ms` (`< 5 ms` **PASS**) | `0.78 ms` | `14.6 MiB` | `61.6 / 58.9 MiB` |

### 5.3 Verified Functional Invariants (`8/8` Unit Tests)
- `SourceFingerprint`: 3-window 64 KiB `BLAKE3` (or full file if `<= 192 KiB`) detects single-byte in-place edits with identical file size and restored `mtime`, plus `pipeline_format_version` bumps.
- Deterministic ITU-R BS.775-3 downmix (Mono, Stereo, 5.1 omitting LFE, clamped `[-1.0, 1.0]`) executed strictly before deterministic `rubato::SincFixedIn` (`sinc_len=64`, `oversampling=128`, Blackman-Harris; 48 kHz bit-exact bypass; 44.1→48 kHz chunk boundary `<= 1 LSB` vs monolithic).
- Packed 2048-pt 120 Hz (`hop=400`) FFT with `[f32; 2048]` mono overlap tail matches monolithic within `< 1e-6`; scrub Attack/Release envelope is bit-identical to sequential evaluation.
- 2-second pre-roll `.part` checkpoint resume matches full index (`0 LSB` at 48 kHz, `<= 1 LSB` at 44.1 kHz); corrupted `tail_verify_frames_i16[128]` cleanly triggers full re-index fallback.
- Low-disk-space pre-flight and mid-stream checks (`required * 1.25 + 512 MiB` floor) return structured `DiskSpaceLow` without corrupting `.part`; cross-project LRU eviction removes oldest closed `.pcm16` first and never evicts active project caches.

---

## 6. Prototype C — Managed FFmpeg, Encoder Probing, Win32 Job Object, & CPAL A/V Sync (`PARTIAL / LIVE FFMPEG BLOCKED`)

### 6.1 Verified Automated Suite (`14/14` Rust Tests in `proto-media`, `#28`, `#37`, `#42`)
- **FFmpeg Discovery & Validation (`ffmpeg_locate.rs`):** Enforces explicit priority (`<AppBaseDir>\tools\ffmpeg` → configured dir / `WAVESTUDIO_FFMPEG_DIR`), never silently assumes global `PATH`, returns `MediaError::FfmpegNotFound` (`WsStatus=10`) with searched paths & setup guidance when missing, enforces floor `>= 6.0` (rejects `5.1.4` and unversioned git nightlies with `WsStatus=11`), accepts `7.1.1`/`n7.1` cleanly, warns when `>= 6.0` differs from pinned `7.1.x` (`6.1.2`), and validates `mp4` muxer (`E`), `rawvideo` decoder (`V`), `aac` encoder (`A`), and H.264 encoder presence.
- **Runtime Encoder Probe Architecture (`encoder_probe.rs`):** Configured for parallel 3s-timeout synthetic `64x64` 1-frame null probes inside Win32 Job Objects covering all 6 Spec Section 12.2 codecs — `h264_nvenc`, `h264_qsv`, `h264_amf`, `libx264`, `libopenh264`, and `h264_mf` probed **separately** in both hardware (`-hw_encoding 1`) and software (`-hw_encoding 0`) MFT modes (7 total probe specs).
- **Win32 Job Object 0-Orphan Verification (`job_object.rs`):** Genuine Win32 `CreateJobObjectW` + `SetInformationJobObject(JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE)` + `AssignProcessToJobObject` verified on live Windows process trees (`cmd.exe /C ping -n 60 127.0.0.1`) across both direct `ManagedChild` drop, `JobKillTrigger` clone drop, and `run_command_with_timeout` 250 ms deadline expiry — **`0` surviving child processes**.
- **Video Pipe Ring Buffer, `loop_preroll`, Seek Hysteresis, & Generation Kill Switch (`video_pipe.rs`):** Verified deterministic `compute_source_time_us` (`Loop` `rem_euclid`, `HoldLastFrame`, `StopHide`), aspect-preserving decode dimension capping (`4K -> 1080p`), 16–32 frame async forward ring buffer, 8-frame `loop_preroll` RAM cache across 12 sequential loop crossings (`0` black frames), seek hysteresis (`<= 15` frames read-ahead with `0` respawns vs `> 15` forward / backward respawn), and `GenerationKillSwitch` preventing a stale respawn kill trigger from terminating a newly spawned replacement session.

### 6.2 Verified Live `LongFormAudioEngine` → `CpalMasterClock` Integration (`#37`, `#42`)
- `longform_audio_engine_streams_to_cpal_clock_with_deterministic_bands` (unit/integration test): streams canonical 48 kHz stereo `f32` chunks via `LongFormAudioEngine::read_stereo_f32` into the lock-free SPSC `ringbuf` driving host WASAPI output (`Speakers (Realtek(R) Audio)`, `48,000 Hz`, 2 ch, `F32`) with **`0` underruns**, monotonic hardware sample clock, populated PCM LRU (`read_stereo_f32`), and **bit-exact** parity between live `sample_bands()` and offline `evaluate_bands_at(time_us)`.
- Live `cargo run --manifest-path "prototypes/native/Cargo.toml" -p proto-media --release --bin bench_av_sync -- --cpal-only --seconds 3`:
  - Author run: `device='Speakers (Realtek(R) Audio)', rate=48000 Hz, frames_played=145056, underruns=0, max_audio_vs_wall_diff=8.61 ms, pcm_lru=768000 B, bands_peak=(0.566/0.291/0.184), beat_ticks=24`.
  - Independent `@verifier` re-run: `underruns=0, max_audio_vs_wall_diff=7.77 ms, pcm_lru=768000 B, bands_peak=(0.566/0.291/0.184), beat_ticks=24`.

### 6.3 Exact Live FFmpeg Blocker (No Fabricated Metrics)
- Exhaustive host search confirmed `$env:WAVESTUDIO_FFMPEG_DIR` is unset, `where.exe ffmpeg` / `where.exe ffprobe` exit with code `1`, and 0 binaries exist under `C:\ffmpeg`, `D:\ffmpeg`, `C:\tools`, `D:\tools`, `C:\Program Files*`, `%LOCALAPPDATA%\Microsoft\WinGet`, `%LOCALAPPDATA%\Programs`, `%LOCALAPPDATA%`, `%APPDATA%`, Scoop, Chocolatey, Downloads, or `D:\` (depth 5).
- Running `bench_av_sync --probe-only` exited cleanly with `PROBE_RC=2` (`[BLOCKED] Live FFmpeg benchmarks skipped: FFmpeg not found`).
- **Pending live validation items (require local FFmpeg `7.1.x`):**
  1. Runtime encoder availability table on this host (`h264_nvenc` on RTX 3050, `h264_qsv` on i5-12500H Iris Xe, `h264_amf`, `libx264`, `libopenh264`, `h264_mf -hw_encoding 1` HW vs `-hw_encoding 0` SW).
  2. Live 3-minute CPAL-clocked 1080p30 FFmpeg decode-pipe playback drift (`<= ±20 ms`), 10+ loop crossings (`0` black frames), 20 random scrubs (`< 250 ms`), and live `ffmpeg.exe` PID 0-orphan check after cancel/drop.

### 6.4 One-Command Verification Once Local FFmpeg `7.1.x` Is Installed
```powershell
$env:WAVESTUDIO_FFMPEG_DIR = "C:\path\to\ffmpeg-7.1.1\bin"
cargo test --manifest-path "prototypes/native/Cargo.toml" -p proto-media --release -- --nocapture
cargo run --manifest-path "prototypes/native/Cargo.toml" -p proto-media --release --bin bench_av_sync -- --seconds 180 --json "docs/superpowers/reports/proto-c-live-ffmpeg.json"
```

---

## 7. Unresolved Bugs, Blockers, & Architectural Risks Register

| ID | Severity | Component | Finding / Blocker | Status & Required MVP Action |
|---|---|---|---|---|
| **R-1** | **High (Blocker for Full GO)** | `proto-media` / Export | Local FFmpeg `7.1.x` (`>= 6.0`) is not installed on this host, blocking live encoder probing (`h264_nvenc`/`qsv`/`amf`/`libx264`/`libopenh264`/`h264_mf` SW & HW) and live 3-minute FFmpeg decode-pipe A/V sync measurements. | Install FFmpeg `7.1.1` locally, set `WAVESTUDIO_FFMPEG_DIR`, and run Section 6.4 command before finalizing export defaults and licensing choice (Spec Section 12.4). |
| **R-2** | **Resolved in Prototype (`1fe2d1c`) / MVP Rule** | `proto-render` (DX12 / FXC) | `@verifier` (`#42`) caught `0xc0000005 (STATUS_ACCESS_VIOLATION)` 2/2 times when 4 `proto-render` tests concurrently initialized `wgpu::Instance(DX12)` + `Dx12Compiler::Fxc` (`d3dcompiler_47.dll`) + WARP devices in parallel (`--test-threads=1` passed 4/4). | **Fixed in `1fe2d1c`** (`#45`): `static DX12_INIT_LOCK: Mutex<()>` in `proto-render/src/{adapters.rs,lib.rs}` serializes DX12/WARP/FXC init (`5/5` consecutive parallel Release runs PASS, `proto_engine.dll` rebuilt at `7,186,432` bytes). Validates Spec Section 7.4: **MVP MUST share a single `wgpu::Device` + precompiled pipelines** rather than concurrently compiling DX12/FXC pipelines on separate threads. |
| **R-3** | **Medium** | `proto-audio` (`lib.rs`) | `@verifier` (`#32`) noted `write_peaks_file(&paths.peaks_part, ...)` overwrites raw base peaks before `checkpoint_part` is removed, leaving a sub-ms crash window during finalization. | In production MVP, write final peak pyramid to a separate temp file (`.peaks.final.tmp`) before atomic rename. |
| **R-4** | **Medium** | `WaveStudio.Proto.Interop` (`PreviewFramePool`) | `@verifier` (`#12`) noted `PreviewFramePool.Dispose()` requires the render worker thread to be stopped and joined first (because `AcquireBackBuffer` returns an unmanaged pointer used outside `_swapLock`). | Task 4 enforced strict `Stop -> Join -> Dispose` ordering (`#39`); codify this lifecycle invariant inside MVP `PreviewController` / `RenderLoop`. |
| **R-5** | **Low** | `proto-media` (`job_object.rs`) | `@verifier` (`#28`) noted `ManagedChild::spawn` calls `AssignProcessToJobObject` immediately after `Command::spawn()`. | Sufficient for direct `ffmpeg.exe` invocation; for production MVP, optionally spawn with `CREATE_SUSPENDED` → `AssignProcessToJobObject` → `ResumeThread` to eliminate even a microsecond pre-assignment window for wrapper processes. |
| **R-6** | **Low** | `proto-audio` (Benchmarks) | `@verifier` (`#32`) noted `bench_longform` 3h test used uncompressed 48 kHz WAV (and uncached seek ran with warm Windows OS page cache after fresh write). Compressed MP3/AAC 44.1 kHz cold indexing will be slower than `10–21 s` while remaining chunk-streamed and RAM-bounded (`<= 192 MiB` LRU). | Add a real compressed 3h MP3/AAC 44.1 kHz benchmark case during MVP audio milestones. |

---

## 8. Recommended MVP Defaults Calibrated from Prototypes

1. **Preview Quality Default Heuristic (calibrated from Prototype B live measurements):**
   - **Discrete GPU (`DiscreteGpu`, e.g., RTX 3050):** Default **`Full` (`1920x1080`)** — measured `179.8 FPS` (p95 `6.42 ms`), ample headroom for multi-layer MVP compositing.
   - **Integrated GPU (`IntegratedGpu`, e.g., Intel Iris Xe):** Default **`1/2` (`960x540`)** — measured `209.3 FPS` (p95 `5.75 ms`); `Full` also ran at `138.6 FPS` (p95 `8.80 ms`), so users can safely toggle to `Full` on lighter scenes.
   - **Software Fallback (`Cpu` / WARP):** Default **`1/2` (`960x540`)** for simple scenes (`174.2 FPS`, p95 `6.46 ms`), auto-suggesting **`1/4` (`480x270`)** (`445.1 FPS`, p95 `2.54 ms`) when heavy effects or video backgrounds are active; Export always renders at full requested output resolution/FPS.
2. **WPF Preview Surface Scaling:** Mandate `RenderOptions.BitmapScalingMode="Linear"` on the WPF `Image` displaying `WriteableBitmapPreviewSurface` (eliminates `~10–13 ms/frame` Fant CPU resampling stall; keep `IPreviewSurface` abstraction clean for optional post-MVP `D3DImage` zero-copy).
3. **Long-Form Audio Cache Defaults (`WsEngineConfig`):** Provisional Spec defaults are **validated with strong headroom** and recommended as MVP defaults:
   - `pcm_lru_bytes`: **`128 MiB`** (configurable)
   - `spectrum_lru_bytes`: **`64 MiB`** (configurable; total audio LRU strictly `<= 192 MiB`, keeping 3-hour total process RSS at `227.9 MiB <= 300 MB`)
   - `disk_cache_cap_bytes`: **`8 GiB`** (configurable; active project strictly protected from LRU eviction)
   - `checkpoint_interval_sec`: **`30 s`** (with 2-second pre-roll + `tail_verify_frames_i16[128]` CRC32 validation)
   - `min_free_disk_floor_bytes`: **`512 MiB`** (`required * 1.25 + 512 MiB` pre-flight & mid-stream guard)
4. **FFmpeg & Video Pipe Defaults:** Keep `WAVESTUDIO_FFMPEG_DIR` / explicit configured discovery (`>= 6.0` floor, `7.1.x` dev reference, never silent global `PATH`), Win32 Job Object `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` mandatory for every child `ffmpeg`/`ffprobe` process, `24`-frame forward ring buffer (`16–32` range), `8`-frame `loop_preroll` RAM cache, `15`-frame forward seek hysteresis, and `GenerationKillSwitch` guarding async pipe respawns.
