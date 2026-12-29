# WaveStudio MVP Phase 4 — Offline MP4 1080p Export, Encoder Probing & Fallback Completion Report

- **Date:** 2026-12-29
- **Plan Baseline:** [2026-12-26-mvp-phase-4-export-validation.md](../plans/2026-12-26-mvp-phase-4-export-validation.md)
- **Design Specification:** [2026-12-26-wavestudio-mvp-design.md](../specs/2026-12-26-wavestudio-mvp-design.md)
- **Overall Gate Status:** **PASS** *(R-1 **100% CLOSED** on live project FFmpeg `7.1.1` across both Rust `49/49` and `.NET 100/100` = **149/149** production Release tests; 0 warnings, 0 errors).*

---

## 1. Deliverable & Commit History

| Area | Scope | Commit Hash | Status | Independent Verification |
|---|---|---:|---|---|
| Plan | MVP Phase 4 Export & Validation Implementation Plan | `8b47b6f` | **PASS** | 5-task TDD plan |
| Rust Export Engine | `native/crates/wavestudio-export`: Pass 1 chunked `<= 4s` `s16le` Output Audio Bus mixdown → `Cache/export_<job_id>.m4a` AAC (eliminating 4 GB WAV limit), Pass 2 piped `rawvideo` `rgba` + `-c:a copy` MP4 H.264/AAC `-pix_fmt yuv420p -movflags +faststart`, all 7 encoder modes × 4 quality presets, `-progress pipe:1` parser + ETA, Win32 Job Object cancel cleanup, HW failure `.m4a` preservation + CPU retry reuse, headless WARP `Preview == Export` BLAKE3 parity | `67e6e06` | **PASS** | `5/5` export tests + `7/7` media tests, 0 warnings (`#115`) |
| Phase 4 Core & Interop | `ExportSettings`, `ExportResolutionCalculator` (even dims for 16:9/9:16/1:1 × 720p/1080p), `ExportFileSizeEstimator`, `ExportPreflightValidator` (missing active media, FFmpeg, encoder, range, output path, `1.25× + 512 MiB` disk floor), `WsExportProgress` (exact 64B), `ExportJobSafeHandle`, additive `ws_export_*` C ABI v1 bindings | `2d8bd9a` | **PASS** | Verified in `56/56` Core/Interop tests (`#121`) |
| Shared Real Export FFI Providers | `native/crates/wavestudio-ffi/src/export_ffi.rs`: wired real `ProjectExportAudioSources`, shared `ProjectExportAudioEvaluator`, and zero-copy `OwnedExportMediaProvider` into `ExportJobHandle::start` + live `StartExport` FFI guard tests | `4ea40bf`, `6d5cc75` | **PASS** | 32B BLAKE3 `Preview == Export` on real WAV + PNG + visualizers + effects + text (`#138`, `#142`) |
| WPF Export Dialog & Fallback UI | `ExportDialogViewModel` + `ExportDialog.xaml(.cs)` wired to Top Bar **Export** button: 720p/1080p, 30/60 FPS, Standard/High/Custom CRF/Bitrate, 192/320 kbps AAC, Entire Project/Work Area, live estimated size, pre-flight missing-media blocker w/ direct **Relink Missing Media...**, dual Render & Encode progress bars + ETA + Cancel, explicit non-degrading CPU fallback preserving `.m4a` | `f430e30` | **PASS** | `#140` FFI JSON (`width`/`height`, string enums, `preservedTempM4aPath`) fixed & verified (`#142`) |
| Live FFmpeg `7.1.1` Verification & Project Auto-Copy | Spec 12.2 `recommend_encoder()`, lazy `ensure_ffmpeg_paths`, `EncoderChoice::Auto` HW resolution, project-local `tools/ffmpeg/` auto-copy (`tools/install-ffmpeg.ps1`, `.csproj`), and live Rust + `.NET` MP4 H.264/AAC export & `ffprobe` validation | `09c4483`, `f2754e0` | **PASS** | **49/49** Rust + **100/100** .NET = **149/149** Release PASS, live `WaveStudio.App.exe` `ExitCode=0` (`#152`, `#154`) |

---

## 2. Live FFmpeg `7.1.1` Hardware Verification Evidence (R-1 Closed)

Verified independently by `@verifier` (`#152`, `#154`) against project-local `tools/ffmpeg/ffmpeg.exe` (`87,429,632 B`) and `tools/ffmpeg/ffprobe.exe` (`87,291,904 B`) — `ffmpeg 7.1.1`, `is_pinned_dev_reference == true`, `warnings == []`, `mp4` muxer + `rawvideo` decoder + `aac` + H.264 encoders present:

### 2.1 Live 7-Spec Runtime Encoder Probe Table (Spec Section 12.2)

| Encoder | Mode | Listed | Available | Probe Time | Host Diagnostic / Result |
|---|---|---:|---:|---:|---|
| `h264_nvenc` | HW (NVIDIA) | `true` | `false` | `561 ms` | Driver API `11.1 < 13.0` required by FFmpeg 7.1.1 *(proves runtime probe prevents broken HW export)* |
| `h264_qsv` | HW (Intel Iris Xe) | `true` | **`true`** | `641 ms` | **Selected as `Auto` Recommended HW Encoder** |
| `h264_amf` | HW (AMD) | `true` | `false` | `579 ms` | `amfrt64.dll` absent on host |
| `libx264` | SW (CPU) | `true` | **`true`** | `84 ms` | Primary CPU fallback encoder |
| `libopenh264` | SW (CPU) | `false` | `false` | `0 ms` | Not compiled into GyanD essentials build |
| `h264_mf` | HW (`-hw_encoding 1`) | `true` | `false` | `596 ms` | `format negotiation failed` *(proves Spec 12.2 separate HW/SW probe)* |
| `h264_mf` | SW (`-hw_encoding 0`) | `true` | **`true`** | `171 ms` | Software MFT available |

### 2.2 Live Two-Pass MP4 Exports, `VideoPipeDecoder`, & Cancel Cleanup

- **1080p30 `Auto` (`h264_qsv` HW `encoder_code=2`, DX12 HW GPU `backend=1`):** `60/60` frames in **`1,890 ms`**, `226,626 B`, `ffprobe` verified `h264 / yuv420p / 1920×1080` + `aac / 48000 Hz / 2 ch`, duration `2.000000s`, temp `Cache/export_*.m4a` deleted, `ws_engine_probe_media` verified as `Video`.
- **720p60 `Libx264` CPU (`encoder_code=4`, DX12 HW GPU `backend=1`, High + 320 kbps AAC):** `120/120` frames in **`1,674 ms`**, `480,580 B`, `ffprobe` verified `h264 / yuv420p / 1280×720` + `aac / 48000 Hz / 2 ch`, duration `2.000000s`, temp `.m4a` deleted.
- **Live `.NET <-> wavestudio_engine.dll <-> FFmpeg 7.1.1` E2E (`LiveEngine_WithBundledFfmpeg711_ExportsRealMp4H264AacAndPassesFfprobeValidation`):** Exported real 2s 720p30 multi-layer MP4 H.264/AAC via `NativeEngineBridge.StartExport` (`Auto` HW `h264_qsv`) in **`2s`**, verified `framesRendered == totalFrames`, `.mp4 > 10 KB`, `.m4a` cleaned up, and `ProbeMedia("Video")` validated `1280×720` + duration.
- **Live `VideoPipeDecoder` Visual Parity:** Opened real exported 720p60 `.mp4`, decoded `t=0` and sought to `t=1.0s`, visual match vs. `ws_preview_render_frame(1.0s)` **MAD = `1.299 / 255.0`** (~0.5%), clean Win32 Job Object PID teardown (`is_process_alive == false`).
- **Live Mid-Export Cancel:** `ws_export_cancel` transitioned cleanly to `Cancelled (5)`, deleted partial `.mp4` + temp `.m4a`, and left **`0` lingering `ffmpeg.exe`** processes.
