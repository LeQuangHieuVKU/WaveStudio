# WaveStudio Pre-Release FFmpeg Licensing & Compliance Checklist

> **Status:** Decision intentionally kept **OPEN** per Spec Section 12.4. Do not bundle FFmpeg into public installers until every item below is signed off.

## 1. Software License Decision (Choose One Before Public Distribution)

| Option | CPU H.264 Fallback | HW Encoders (NVENC/QSV/AMF) | Legal / Distribution Obligations |
|---|---|---|---|
| **A. User-Supplied FFmpeg** *(Current default in `tools/build-release.ps1`)* | Depends on user's FFmpeg build | Depends on user's FFmpeg build | Zero FFmpeg redistribution obligation; first-run Settings prompt guides user to FFmpeg path. |
| **B. Bundled GPL FFmpeg (`libx264` / `libx265`)** | Reliable (`libx264`, `libx265`) | Full (`h264_nvenc`, `h264_qsv`, `h264_amf`, `hevc_*`) | Separate CLI subprocess (pipes only, no linking). Must include GPLv2/v3 text, exact FFmpeg build config, and corresponding source code offer for the bundled binary. |
| **C. Bundled LGPL FFmpeg** | `libopenh264` (baseline/constrained, limited CRF) or `h264_mf` SW MFT (`-hw_encoding 0`, OS-dependent) | `h264_mf` HW (`-hw_encoding 1`), `h264_qsv`, `h264_amf` (no GPL-only filters/codecs) | Must include LGPL text, build flags, and relink/source compliance for FFmpeg binary. Verify `h264_mf` SW reliability on clean Windows 10/11 N/KN editions. |

## 2. Patent Review (Separate From Software License)
- [ ] Review **H.264 / AVC** patent licensing obligations for your distribution volume & region (Via LA / MPEG LA).
- [ ] Review **H.265 / HEVC** patent pool obligations if shipping HEVC presets enabled by default.
- [ ] Review **AAC** encoder patent obligations (`aac` native FFmpeg encoder vs OS Media Foundation).

## 3. Release Verification Checklist
- [ ] Pin exact FFmpeg version (`7.1.1` dev reference or approved release build) and record SHA-256 hash.
- [ ] Verify runtime 12-spec probe (7 H.264 + 5 HEVC) passes on target NVIDIA, Intel iGPU, AMD, and CPU-only Windows machines.
- [ ] Run `powershell -File tools\build-release.ps1` and verify clean launch + 1080p30/60 export from `dist\WaveStudio-win-x64\`.
- [ ] Confirm zero telemetry / zero cloud asset uploads in AI Assistant (`LocalAiAssistant` local-only invariant).
