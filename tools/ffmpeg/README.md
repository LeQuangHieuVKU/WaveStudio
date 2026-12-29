# Local FFmpeg Tool Directory (`tools/ffmpeg/`)

WaveStudio uses a managed external FFmpeg CLI process (`ffmpeg.exe` + `ffprobe.exe`) for video background decoding and offline MP4 (`H.264` + `AAC`) export.

## Pinned Dev Reference & Minimum Version
- **Pinned Development Reference:** `FFmpeg 7.1.1` (`7.1.x`)
- **Runtime Minimum Floor:** `FFmpeg >= 6.0` (required capabilities: `mp4` muxer, `rawvideo` decoder, `aac` encoder, and at least one H.264 encoder).

## Quick Setup
Run from the repository root:
```powershell
powershell -ExecutionPolicy Bypass -File .\tools\install-ffmpeg.ps1
```
This idempotently installs `ffmpeg.exe` and `ffprobe.exe` into `tools/ffmpeg/`. Both `.exe` binaries are `.gitignore`d so local builds stay inside the workspace without exceeding GitHub's 100 MB file limit.

## Discovery Priority (Spec Section 12.1)
1. **Bundled App Directory:** `<AppBaseDir>\tools\ffmpeg\` (`WaveStudio.App.csproj` and `WaveStudio.Tests.csproj` automatically copy `tools/ffmpeg/{ffmpeg,ffprobe}.exe` here when present).
2. **User-Configured Path:** `ffmpeg_path` / `ffprobe_path` saved in SQLite `app_preferences` via WaveStudio **Settings**.
3. **Environment Override (CLI / CI):** `WAVESTUDIO_FFMPEG_DIR`.

WaveStudio never silently assumes global `PATH` without explicit validation.

## Licensing Notice (Spec Section 12.4 — Open Pre-Release Decision)
The local dev install script fetches an official GyanD `7.1.1` essentials build for development and verification. The final public distribution choice (Bundled GPL `libx264` vs. Bundled LGPL `libopenh264`/`h264_mf` vs. User-Supplied FFmpeg) and separate commercial H.264/AVC & AAC patent review remain **explicitly open** prior to public release.
