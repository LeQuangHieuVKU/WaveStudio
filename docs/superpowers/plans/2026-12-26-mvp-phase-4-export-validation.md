# WaveStudio MVP Phase 4 — Offline MP4 1080p Export, Runtime Encoder Probing, Explicit CPU Fallback, & MVP Validation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Implement WaveStudio's offline MP4 (`H.264` + `AAC`) export engine (`wavestudio-export`), chunked streaming `.m4a` audio mixdown (supporting 3-hour mixes at `<= 64 MB` peak RAM with zero 4 GB WAV limit), runtime GPU/CPU H.264 encoder probing (`h264_nvenc`, `h264_qsv`, `h264_amf`, `libx264`, `libopenh264`, `h264_mf -hw_encoding 1/0`), explicit non-degrading CPU fallback, Phase 4 C ABI v1 export job API, the native WPF Export Dialog (dual Render/Encode progress, ETA, Cancel, estimated file size), and final Preview == Export + MVP acceptance validation.

**Architecture:** `native/crates/wavestudio-export` executes deterministic offline rendering on a dedicated Rust export thread using an isolated offscreen render context sharing the immutable `wgpu::Device` + pipelines from `wavestudio-render` (guaranteeing `Preview(T) == Export(T)` pixel parity). Audio mixes in 4-second chunks from `wavestudio-audio`'s Output Audio Bus directly into `Cache/export_<job_id>.m4a` via a Win32 Job-Object-guarded `ffmpeg` process, then raw RGBA frames pipe sequentially into `ffmpeg` video encode + `-c:a copy` muxing with `-progress pipe:1` parsing. `wavestudio-ffi` exposes async job handles (`WsExportJobHandle`) wrapped in C# `ExportJobSafeHandle`. C# `WaveStudio.Core.Export` computes aspect-preserving resolutions and estimated file sizes, and `ExportDialogViewModel` + `ExportDialog.xaml` drive pre-flight validation (blocking missing media with inline Relink), live dual progress, explicit CPU retry preserving identical quality settings, and completion actions.

**Tech Stack:** Rust (`wavestudio-core`, `wavestudio-audio`, `wavestudio-media`, `wavestudio-render`, `wavestudio-export`, `wavestudio-ffi`, managed `ffmpeg`/`ffprobe` CLI pipes + Win32 Job Objects), C# / .NET 10 LTS (WPF + XAML), `CommunityToolkit.Mvvm`, `Serilog`, `xUnit`.

**Spec:** [2026-12-26-wavestudio-mvp-design.md](file:///d:/File%20Code/C%23Project/Wave%20Studio/docs/superpowers/specs/2026-12-26-wavestudio-mvp-design.md) (Sections 1.6 Flow 5, 7.3–7.4, 8.3 Rule 7, 11.2–11.3, 12, 13.1–13.4, 15)  
**Prototype Validation Report:** [prototype-a-b-c-report.md](file:///d:/File%20Code/C%23Project/Wave%20Studio/docs/superpowers/reports/prototype-a-b-c-report.md)

### Full 4-Phase MVP Roadmap (Context)
- **Phase 1 (Complete):** Foundation (`WaveStudio.sln`, `native/` ABI v1), Design System, Project Hub, & 4-Zone Studio Shell.
- **Phase 2 (Complete):** Long-Form Audio (`wavestudio-audio`), Media Assets (`wavestudio-media`), Relink, Multi-Track Timeline, & Guided Replace Project Audio.
- **Phase 3 (Complete):** Unified `wgpu` Compositor (`wavestudio-render`), Visualizers, `Bass Pulse`/`Beat Flash`, `cosmic-text`, Interactive Preview Overlays, & Live Inspector.
- **Phase 4 (This Plan):** Offline MP4 1080p Export (`wavestudio-export`), Runtime Hardware Encoder Probing & Explicit CPU Fallback, Export Dialog, & E2E Preview == Export + MVP Acceptance Report.

---

## Global Constraints

- **No Silent Quality Degradation (Spec Sections 1.3 & 12.3):** If a hardware encoder (`NVENC`/`QSV`/`AMF`/`h264_mf` HW) fails during export, NEVER silently lower resolution, FPS, CRF/bitrate, or audio bitrate. Abort cleanly, delete the partial `.mp4`, **keep** `Cache/export_<job_id>.m4a` for fast retry, and either show the exact FFmpeg error with a one-click **"Retry with CPU (<encoder>) — Same Quality"** button (`auto_cpu_encoder_fallback = false`, default) or retry automatically with identical settings + explicit warning toast (`auto_cpu_encoder_fallback = true`).
- **Chunked Temporary `.m4a` Audio Mixdown (Spec Section 11.2):** Stream 4-second `s16le` chunks from the Output Audio Bus into `Cache/export_<job_id>.m4a` (`192k`/`320k` AAC, 48 kHz) before launching video encode — eliminates the 4 GB RIFF WAV limit for 3-hour mixes, keeps export audio peak RAM `<= 64 MB`, and avoids Windows dual-pipe stdin deadlocks.
- **Win32 Job Object & Zero Orphan Processes:** Every `ffmpeg.exe`/`ffprobe.exe` spawned by export or encoder probing MUST run inside a `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` Job Object. Cancel must close `stdin`, wait up to `1 s`, terminate the process tree cleanly, and delete incomplete `.mp4` + `Cache/export_<job_id>.m4a`.
- **Entire Project vs. Work Area Duration (Spec Section 8.3 Rule 7):** `EntireProject` exports `[0, max(clip.EndUs))` across all enabled clips on visible/unmuted tracks (falling back to `workArea.EndUs`), ensuring intros/outros past `primaryAudioAssetId` are never truncated. `WorkArea` exports `[workArea.StartUs, workArea.EndUs)`.
- **SafeHandle Lifetime Rule (Spec Section 7.4):** C# MUST dispose all `ExportJobSafeHandle` instances before disposing `EngineSafeHandle`.
- **Local FFmpeg Gate (Prototype Report R-1):** Unit tests for FFmpeg command builders, `-progress pipe:1` parser, resolution/file-size math, and fallback state machines run with zero external FFmpeg requirement. Live `ffmpeg.exe` MP4 export + `ffprobe` inspection + real host encoder probing require local FFmpeg `7.1.x` (`>= 6.0`) via Settings or `WAVESTUDIO_FFMPEG_DIR`; never fabricate live FFmpeg metrics if FFmpeg is absent.

## Review Focus

1. **Zero Silent Degradation & `.m4a` Reuse on Hardware-Encoder Fallback** → when a hardware encoder exits non-zero mid-export, the partial `.mp4` must be deleted, `Cache/export_<job_id>.m4a` preserved, and retrying with CPU (`libx264` / available CPU encoder) must reuse `.m4a` and preserve exact `(W, H, FPS, Quality, AudioBitrate)` *(pinned in Task 1 & Task 4)*.
2. **Cancel Cleanup & Zero Orphan `ffmpeg.exe` Processes** → cancelling during AudioMix or Rendering must transition state to `Cancelled`, terminate `ffmpeg.exe` within `<= 1.5 s`, remove incomplete `.mp4` and `.m4a`, and leave zero orphan processes *(pinned in Task 1 & Task 2)*.
3. **Exact `Preview(T) == Export(T)` Frame Parity & Aspect-Preserving 720p/1080p** → `720p` and `1080p` must map cleanly across `16:9` (`1280×720`/`1920×1080`), `9:16` (`720×1280`/`1080×1920`), and `1:1` (`720×720`/`1080×1080`), and offline export frames must hash-match preview frames rendered at the same resolution/timestamp *(pinned in Task 1 & Task 5)*.
4. **Pre-Flight Blocking for Missing Media, Invalid FFmpeg, & Low Disk Space** → Export Dialog must block starting export when active assets are missing (offering inline **Relink**), when FFmpeg is missing/invalid (offering inline **Configure FFmpeg Path…**), or when free disk space `< estBytes * 1.25 + 512 MiB` *(pinned in Task 3 & Task 4)*.
5. **Handle & Thread Safety During Concurrent Preview + Export** → starting an export uses an isolated offscreen render target so UI interaction cannot corrupt export pixels, and closing the app cancels/disposes `ExportJobSafeHandle` before `EngineSafeHandle` *(pinned in Task 2 & Task 4)*.

## File Structure Overview

```text
native/
├── Cargo.toml                                   (add crates/wavestudio-export)
└── crates/
    ├── wavestudio-export/
    │   ├── Cargo.toml
    │   ├── src/{lib.rs,config.rs,command_builder.rs,progress.rs,audio_mixdown.rs,runner.rs}
    │   └── tests/export_tests.rs
    └── wavestudio-ffi/
        ├── Cargo.toml                           (link wavestudio-export)
        ├── src/{abi.rs,lib.rs,export_ffi.rs}    (WsExportJobHandle, WsExportProgress, ws_export_*)
        └── tests/ffi_contract_tests.rs
src/
├── WaveStudio.Core/
│   └── Export/{ExportSettings.cs,ResolutionCalculator.cs,FileSizeEstimator.cs,ExportPreflightValidator.cs}
├── WaveStudio.Engine.Interop/
│   ├── NativeStructs.cs                         (add WsExportProgress, WsExportState, WsEncoderKind)
│   ├── ExportJobSafeHandle.cs
│   ├── NativeMethods.cs                         (add ws_export_{start,poll_progress,cancel,get_error,destroy})
│   ├── IEngineBridge.cs / NativeEngineBridge.cs (add StartExport, PollExportProgress, CancelExport, GetExportError)
├── WaveStudio.ViewModels/
│   ├── Dialogs/ExportDialogViewModel.cs         (Configure -> Exporting -> Completed / Failed+CpuRetry phases)
│   └── StudioWorkspaceViewModel.cs              (wire Top Bar Export button to live ExportDialog)
└── WaveStudio.App/
    ├── Views/Dialogs/{ExportDialog.xaml,ExportDialog.xaml.cs}
    └── App.xaml.cs                              (cancel/dispose active ExportJobSafeHandle before EngineSafeHandle on exit)
tests/
└── WaveStudio.Tests/
    ├── Core/{ExportCalculatorAndValidatorTests.cs}
    ├── Interop/Phase4ExportInteropTests.cs
    ├── ViewModels/ExportDialogViewModelTests.cs
    └── Integration/Phase4EndToEndExportTests.cs
docs/superpowers/reports/
└── mvp-phase-4-validation-report.md             (final MVP automated + live FFmpeg acceptance report)
```

---

### Task 1: Offline Export Engine (`native/crates/wavestudio-export`)

**Files:**
- Modify: `native/Cargo.toml` (add `crates/wavestudio-export`)
- Create: `native/crates/wavestudio-export/Cargo.toml`
- Create: `native/crates/wavestudio-export/src/{lib.rs,config.rs,command_builder.rs,progress.rs,audio_mixdown.rs,runner.rs}`
- Create: `native/crates/wavestudio-export/tests/export_tests.rs`

**Interfaces:**
- Consumes: `wavestudio-core` (`EngineProjectState`, `TimeUs`), `wavestudio-audio` (`DualBusMixer` Output Audio Bus), `wavestudio-media` (`FfmpegPaths`, `EncoderProbeReport`, `ManagedChild` Win32 Job Object), `wavestudio-render` (shared `wgpu::Device` + isolated offscreen `CompositorContext`).
- Produces:
  - `ExportConfig` (`range_start_us`, `range_end_us`, `width`, `height`, `fps`, `quality_mode`: `Standard | High | CustomCrf(u8) | CustomBitrateKbps(u32)`, `audio_bitrate_kbps`: `192 | 320`, `encoder`: `H264Nvenc | H264Qsv | H264Amf | Libx264 | Libopenh264 | H264MfHw | H264MfSw`, `output_mp4_path`, `reuse_temp_m4a_path: Option<PathBuf>`)
  - `build_audio_mixdown_args(&ExportConfig, temp_m4a) -> Vec<String>`
  - `build_video_encode_args(&ExportConfig, temp_m4a) -> Vec<String>` (exact Spec Section 11.3 preset mapping for `libx264`, `h264_nvenc`, `h264_qsv`, `h264_amf`, plus explicit adapted args for `libopenh264` and `h264_mf -hw_encoding 1/0`)
  - `parse_ffmpeg_progress_line(line: &str, state: &mut ProgressAccum)` (`out_time_us=...`, `speed=...`, `progress=end`)
  - `ExportJob::start(...)` running async on a dedicated Rust thread with atomic `ExportProgressSnapshot`, `cancel()`, `take_error_json()`, and clean Job Object teardown + partial file cleanup.

- [ ] **Step 1: Write failing Rust tests in `native/crates/wavestudio-export/tests/export_tests.rs`**

Assert:
- Command-line snapshots across all encoders (`libx264`, `h264_nvenc`, `h264_qsv`, `h264_amf`, `libopenh264`, `h264_mf` HW & SW) × all quality presets (`Standard`, `High`, `CustomCrf`, `CustomBitrate`) verifying `-pix_fmt yuv420p`, `-c:a copy`, `-movflags +faststart`, `-progress pipe:1`.
- `-progress pipe:1` parser handles `out_time_us`, `out_time_ms`, `speed=1.50x`, `progress=continue`, `progress=end`, and malformed lines safely.
- Frame stepper math: `total_frames = ((range_end_us - range_start_us) * fps) / 1_000_000` and `t_us(i) = range_start_us + (i * 1_000_000) / fps` match Spec 11.2 identically.
- Offline frame parity test (headless WARP): `ExportStepper` produces the exact same frame SHA/FNV hash as `UnifiedCompositor` preview at identical resolution/timestamp.
- Failure & cancel cleanup test (using mock/failing child process inside Win32 Job Object): partial `.mp4` deleted, `.m4a` preserved on hardware-encoder failure for CPU retry, both deleted on explicit Cancel, 0 orphan processes.

- [ ] **Step 2: Run tests to verify failure**

Run: `cargo test --manifest-path native/Cargo.toml -p wavestudio-export`
Expected: FAIL.

- [ ] **Step 3: Implement `wavestudio-export`**

- [ ] **Step 4: Run Rust tests in Release**

Run: `cargo test --manifest-path native/Cargo.toml -p wavestudio-export --release`
Expected: PASS (0 warnings).

- [ ] **Step 5: Commit**

```powershell
git add native/Cargo.toml native/Cargo.lock native/crates/wavestudio-export
git commit -m "feat(export): add wavestudio-export chunked m4a mixdown, encoder presets, and async frame stepper"
```

---

### Task 2: Phase 4 FFI Export API & C# Interop (`wavestudio-ffi` + `WaveStudio.Engine.Interop`)

**Files:**
- Modify: `native/crates/wavestudio-ffi/{Cargo.toml,src/abi.rs,src/lib.rs}` + Create `src/export_ffi.rs`
- Modify: `src/WaveStudio.Engine.Interop/{NativeStructs.cs,NativeMethods.cs,IEngineBridge.cs,NativeEngineBridge.cs}`
- Create: `src/WaveStudio.Engine.Interop/ExportJobSafeHandle.cs`
- Create: `tests/WaveStudio.Tests/Interop/Phase4ExportInteropTests.cs`

**Interfaces:**
- Produces (Additive C ABI v1 exports, `WS_ABI_VERSION = 1`):
  - `#[repr(C)] pub struct WsExportProgress` (`64` bytes: `state: u32`, `encoder_used: u32`, `render_backend: u32`, `error_code: i32`, `frames_rendered: u64`, `total_frames: u64`, `encoded_time_us: i64`, `total_duration_us: i64`, `eta_ms: i64`, `_reserved: u64`)
  - `ws_export_start(engine, export_config_json_utf8, out_job: *mut *mut WsExportJobHandle) -> WsStatus`
  - `ws_export_poll_progress(job, out_progress: *mut WsExportProgress) -> WsStatus`
  - `ws_export_cancel(job) -> WsStatus`
  - `ws_export_get_error(job, out_json: *mut *mut c_char) -> WsStatus` (free with `ws_free_string`)
  - `ws_export_destroy(job)` (null-safe; cancels & joins export thread before freeing)
- Produces (C# `WaveStudio.Engine.Interop`):
  - `ExportJobSafeHandle : SafeHandleZeroOrMinusOneIsInvalid`
  - `IEngineBridge.StartExport(string exportConfigJson, out ExportJobSafeHandle job)`
  - `IEngineBridge.PollExportProgress(ExportJobSafeHandle job, out WsExportProgress progress)`
  - `IEngineBridge.CancelExport(ExportJobSafeHandle job)`
  - `IEngineBridge.GetExportError(ExportJobSafeHandle job, out string errorJson)`

- [ ] **Step 1: Write failing tests in `Phase4ExportInteropTests.cs`**

Assert:
- `Unsafe.SizeOf<WsExportProgress>() == 64`.
- Invalid JSON to `StartExport` returns `WsStatus.InvalidArgument` without leaking handles.
- Calling `StartExport` when FFmpeg is unconfigured returns `WsStatus.FfmpegNotFound` with structured diagnostic error.
- `ws_export_destroy(NULL)` and double-dispose of `ExportJobSafeHandle` are safe no-ops.

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~Phase4ExportInteropTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `export_ffi.rs`, rebuild `wavestudio_engine.dll`, and add `ExportJobSafeHandle` + `NativeMethods` + `NativeEngineBridge` export methods**

- [ ] **Step 4: Run Rust + .NET Interop suites in Release**

Run: `cargo test --manifest-path native/Cargo.toml --release; cargo build --manifest-path native/Cargo.toml -p wavestudio-ffi --release; dotnet test WaveStudio.sln --filter "FullyQualifiedName~WaveStudio.Tests.Interop" -c Release`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add native/crates/wavestudio-ffi src/WaveStudio.Engine.Interop tests/WaveStudio.Tests/Interop
git commit -m "feat(export-ffi): expose C ABI v1 export job lifecycle and ExportJobSafeHandle"
```

---

### Task 3: Export Domain Settings, Resolution Calculator, File-Size Estimator, & Pre-Flight Validator (`WaveStudio.Core.Export`)

**Files:**
- Create: `src/WaveStudio.Core/Export/{ExportSettings.cs,ResolutionCalculator.cs,FileSizeEstimator.cs,ExportPreflightValidator.cs}`
- Create: `tests/WaveStudio.Tests/Core/ExportCalculatorAndValidatorTests.cs`

**Interfaces:**
- Consumes: `Project`, `CanvasPreset`, `AssetPathResolver`, `Result<T>`, `AppError`.
- Produces:
  - `ResolutionCalculator.GetOutputDimensions(CanvasPreset preset, ExportResolutionTier tier) -> (int Width, int Height)` (`720p`: `1280×720`, `720×1280`, `720×720`; `1080p`: `1920×1080`, `1080×1920`, `1080×1080`).
  - `FileSizeEstimator.EstimateBytes(int width, int height, int fps, long durationUs, ExportQualityMode mode, int? customCrf, int? customBitrateKbps, int audioBitrateKbps) -> long` + `FormatEstimate(long bytes) -> string` (`"~XX.X MB (est.)"` matching Spec 11.3).
  - `ExportPreflightValidator.Validate(Project project, string projectDir, ExportSettings settings, bool ffmpegValid, bool selectedEncoderAvailable, long? availableFreeDiskBytes) -> ExportPreflightResult`:
    - Blocks on missing active assets (lists exact missing `MediaAsset`s for inline Relink), missing/invalid FFmpeg, unavailable encoder, invalid range (`endUs <= startUs`), unwritable output directory, or insufficient disk space (`< estBytes * 1.25 + 512 MiB`).

- [ ] **Step 1: Write failing tests in `ExportCalculatorAndValidatorTests.cs`**

Assert:
- All 6 `(CanvasPreset × 720p/1080p)` dimension mappings.
- `FileSizeEstimator` exact bitrate formula `(video_kbps + audio_kbps) * duration_sec / 8` and heuristic Standard (`0.08 bpp`) / High (`0.15 bpp`) ordering (`High > Standard > 0`).
- `ExportPreflightValidator` blocks missing active media, ignores missing unused assets, blocks invalid FFmpeg, and blocks low disk space (`< est * 1.25 + 512 MiB`).

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~ExportCalculatorAndValidatorTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `WaveStudio.Core.Export`**

- [ ] **Step 4: Run Core tests in Release**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~WaveStudio.Tests.Core" -c Release`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.Core/Export tests/WaveStudio.Tests/Core/ExportCalculatorAndValidatorTests.cs
git commit -m "feat(export-core): add export resolution calculator, file-size estimator, and pre-flight validator"
```

---

### Task 4: Native WPF Export Dialog, Dual Progress, & Explicit CPU Fallback (`ViewModels` + `App`)

**Files:**
- Create: `src/WaveStudio.ViewModels/Dialogs/ExportDialogViewModel.cs`
- Create: `src/WaveStudio.App/Views/Dialogs/{ExportDialog.xaml,ExportDialog.xaml.cs}`
- Modify: `src/WaveStudio.ViewModels/StudioWorkspaceViewModel.cs` (wire Top Bar **Export** button to live `ExportDialog` — replacing Phase 1 status dialog)
- Modify: `src/WaveStudio.App/Services/DialogService.cs` & `src/WaveStudio.App/App.xaml.cs` (register `ExportDialog` + guarantee active `ExportJobSafeHandle` is cancelled & disposed before `EngineSafeHandle` on app exit)
- Create: `tests/WaveStudio.Tests/ViewModels/ExportDialogViewModelTests.cs`

**Interfaces:**
- Consumes: `IEngineBridge` (`ProbeEncoders`, `StartExport`, `PollExportProgress`, `CancelExport`, `GetExportError`), `ExportPreflightValidator`, `ResolutionCalculator`, `FileSizeEstimator`, `IPreferencesRepository` (`AutoCpuEncoderFallback`), `IFilePickerService`, `IDialogService`.
- Produces:
  - `ExportDialogViewModel` with 4 explicit UI phases (`Configure`, `Exporting`, `Completed`, `Failed`):
    - **Configure:** Range (`EntireProject` / `WorkArea`), Resolution (`720p` / `1080p` showing computed `W×H`), FPS (`30` / `60`), Quality (`Standard` / `High` / `Custom CRF 10–35` / `Custom Bitrate`), Audio Bitrate (`192` / `320` kbps), Encoder list populated from runtime probe (unavailable encoders clearly marked with probe failure tooltip), Output Path picker, live estimated file size (`"~XX MB (est.)"`), inline pre-flight warnings with **Relink Missing Media** or **Configure FFmpeg…** quick actions.
    - **Exporting:** Polls `PollExportProgress` every `100 ms` on background task; shows separate **Rendering Progress** (`frames_rendered / total_frames`) and **Encoding Progress** (`encoded_time_us / total_duration_us`) bars, ETA, active Render Backend (`DX12 GPU` / `WARP CPU`), active Video Encoder, and **Cancel** button (`Danger`).
    - **Failed (Hardware Encoder):** Displays exact FFmpeg stderr excerpt; when a CPU encoder is available and `auto_cpu_encoder_fallback == false`, shows **"Retry with CPU (<encoder>) — Same Quality"** preserving identical settings & reusing `.m4a`; when `auto_cpu_encoder_fallback == true`, auto-retries once with warning toast preserving identical settings.
    - **Completed:** Shows final output file size, duration, **Open File**, and **Reveal in Explorer**.

- [ ] **Step 1: Write failing tests in `ExportDialogViewModelTests.cs`**

Assert:
- `ExportDialog_BlocksStartWhenActiveMediaMissingAndOffersRelink`
- `ExportDialog_UpdatesDimensionsAndEstimatedSizeOnPresetAndQualityChanges`
- `ExportDialog_PollsDualRenderAndEncodeProgressAndCancelsCleanly`
- `ExportDialog_HardwareEncoderFailure_ManualFallbackOffersCpuRetryWithIdenticalSettings`
- `ExportDialog_HardwareEncoderFailure_AutoFallbackRetriesOncePreservingExactQuality`

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~ExportDialogViewModelTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `ExportDialogViewModel`, `ExportDialog.xaml(.cs)`, and wire Top Bar + shutdown order**

- [ ] **Step 4: Run build & tests to verify pass**

Run: `dotnet build WaveStudio.sln -c Release; dotnet test WaveStudio.sln --filter "FullyQualifiedName~ExportDialogViewModelTests" -c Release --no-build`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.ViewModels src/WaveStudio.App tests/WaveStudio.Tests/ViewModels
git commit -m "feat(export-ui): add ExportDialog with dual progress, pre-flight checks, and explicit CPU fallback"
```

---

### Task 5: End-to-End Preview == Export Verification & MVP Acceptance Report

**Files:**
- Create: `tests/WaveStudio.Tests/Integration/Phase4EndToEndExportTests.cs`
- Create: `docs/superpowers/reports/mvp-phase-4-validation-report.md`

**Interfaces:**
- Consumes: Complete MVP stack (`Core`, `Storage`, `Engine.Interop`, `ViewModels`, `App`, `wavestudio_engine.dll`, and optional local FFmpeg `7.1.x` via `WAVESTUDIO_FFMPEG_DIR`).

- [ ] **Step 1: Write `Phase4EndToEndExportTests.cs`**

Include two clearly separated test groups:
1. **Always-Run Deterministic Tests (no external FFmpeg required):**
   - Full `ExportSettings` + `ExportPreflightValidator` + `ExportDialogViewModel` + live `wavestudio_engine.dll` ABI error/cancel/cleanup contract.
   - `Preview == Export` offline WARP pixel-hash parity verification across `16:9`, `9:16`, and `1:1`.
2. **Live FFmpeg 1080p30 & 1080p60 MP4 E2E Tests (runs automatically when `WAVESTUDIO_FFMPEG_DIR` or configured FFmpeg `>= 6.0` is present; reports explicit `R-1 BLOCKED` status if absent — never fabricated):**
   - Runs real host 7-spec encoder probe (`h264_nvenc`, `h264_qsv`, `h264_amf`, `libx264`, `libopenh264`, `h264_mf -hw_encoding 1/0`).
   - Exports a real 3-second multi-layer 1080p30 and 1080p60 MP4 (`H.264` + `AAC`, `yuv420p`) and verifies via `ffprobe` exact `width`, `height`, `r_frame_rate`, `codec_name == h264`, `pix_fmt == yuv420p`, `aac` audio stream, and duration within `±50 ms`.
   - Verifies mid-export Cancel leaves `0` orphan `ffmpeg.exe` processes and `0` leftover partial `.mp4`/`.m4a` files.

- [ ] **Step 2: Run full Rust + .NET regression suite across all 4 Phases**

Run:
```powershell
cargo test --manifest-path native/Cargo.toml --release
cargo build --manifest-path native/Cargo.toml -p wavestudio-ffi --release
dotnet build WaveStudio.sln -c Release
dotnet test WaveStudio.sln -c Release --no-build --logger "console;verbosity=normal"
```
Expected: 100% PASS, 0 warnings, 0 errors.

- [ ] **Step 3: Author `docs/superpowers/reports/mvp-phase-4-validation-report.md`**

Record exact Rust & .NET test totals across Phases 1–4, Dark & Light visual layout checks at `1920×1080`, `1280×720`, and `1024×680`, real `ffprobe` export inspection metrics (or explicit R-1 local FFmpeg status if still absent), and pre-release sign-off items (Spec Section 12.4 licensing decision).

- [ ] **Step 4: Commit**

```powershell
git add tests/WaveStudio.Tests/Integration/Phase4EndToEndExportTests.cs docs/superpowers/reports/mvp-phase-4-validation-report.md
git commit -m "test(phase4): add E2E export verification tests and final MVP validation report"
```
