# WaveStudio MVP Phase 2 — Long-Form Audio, Media Assets, Missing-Media Relink, Multi-Track Timeline, & Guided Replace Audio Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Wire WaveStudio's long-form chunked audio engine (`wavestudio-audio`) and media/FFmpeg pipeline (`wavestudio-media`) through C ABI v1 into C#, deliver Media Asset Import, Missing Media Detection & Validated Manual Relink, the custom virtualized Multi-Track Timeline Editor (waveforms, beat markers, snapping, Work Area, all 7 track types), and the atomic undoable Guided Replace Project Audio workflow (`Option A` & `Option B`).

**Architecture:** `wavestudio-audio` (disk-backed 4s `pcm16` chunks, bounded `128 MiB`/`64 MiB` LRU caches, 120 Hz FFT/beat/peaks, Dual Output vs. Analysis Bus mixer, `CpalMasterClock`) and `wavestudio-media` (FFmpeg discovery/validation, 7-spec encoder prober, Win32 Job Object, `VideoPipeDecoder` with `loop_preroll`, Image/GIF decoding, `MediaValidator`) expose additive C ABI v1 functions (`WS_ABI_VERSION = 1`) through `wavestudio-ffi`. C# `WaveStudio.Core` owns pure timeline editing invariants (same-track non-overlap, `FullTrack -> FixedDuration` transition on trim/split, atomic `IUndoableCommand`s, `ReplaceProjectAudioPlanner` & `ReplaceProjectAudioCommand`), `WaveStudio.Engine.Interop` extends `IEngineBridge` + `[LibraryImport]`, `WaveStudio.ViewModels` drives Assets/Layers/Timeline/Relink/Replace Audio without WPF dependencies, and `WaveStudio.App` renders the 60 FPS virtualized `TimelineControl` + `WaveformTrackRenderer` + dialogs using only `DynamicResource` design tokens.

**Tech Stack:** Rust (`stable-x86_64-pc-windows-msvc`, `symphonia`, `rubato`, `rustfft`, `blake3`, `cpal`, `ringbuf`, `image`, `serde`, `serde_json`, `windows-sys`), C# / .NET 10 LTS (`net10.0`, `net10.0-windows`, WPF + XAML, `DrawingVisual`/`DrawingContext`), `CommunityToolkit.Mvvm`, `Microsoft.Data.Sqlite`, `Serilog`, `xUnit`.

**Spec:** [2026-12-26-wavestudio-mvp-design.md](file:///d:/File%20Code/C%23Project/Wave%20Studio/docs/superpowers/specs/2026-12-26-wavestudio-mvp-design.md) (Sections 1.6, 2.3, 4.2–4.3, 7, 8.2–8.4, 9, 12.1–12.2, 13.3–13.4)  
**Phase 1 Plan:** [2026-12-26-mvp-phase-1-foundation-project-hub.md](file:///d:/File%20Code/C%23Project/Wave%20Studio/docs/superpowers/plans/2026-12-26-mvp-phase-1-foundation-project-hub.md)  
**Prototype Validation Report:** [prototype-a-b-c-report.md](file:///d:/File%20Code/C%23Project/Wave%20Studio/docs/superpowers/reports/prototype-a-b-c-report.md)

### Full 4-Phase MVP Roadmap (Context)
- **Phase 1 (Complete):** Foundation (`WaveStudio.sln`, `native/` ABI v1), Design System (Dark/Light), Project Hub (SQLite + JSON v1 + Autosave/Recovery + Templates), & 4-Zone Studio Shell + 12 Shortcuts.
- **Phase 2 (This Plan):** Long-Form Audio Engine (`wavestudio-audio`), Media Assets (`wavestudio-media`), Phase 2 C ABI v1 + Interop Bridge, Missing Media Detection & Validated Manual Relink, Multi-Track Timeline Editor, & Guided Replace Project Audio.
- **Phase 3:** Unified `wgpu` Compositor (`wavestudio-render`), Circle/Spectrum/Waveform Visualizers, Adjustment-Layer Effects (`Bass Pulse`, `Beat Flash`), `cosmic-text`, Interactive Preview Overlays, & Live Inspector.
- **Phase 4:** Offline MP4 1080p Export (`wavestudio-export`), Runtime Hardware Encoder Detection & Explicit CPU Fallback, Export Dialog, & E2E Preview == Export Verification *(requires local FFmpeg 7.1.x to close live R-1 gate)*.

---

## Global Constraints

- **ABI v1 Backward Compatibility:** Keep `WS_ABI_VERSION = 1`. Every new `extern "C"` export in `wavestudio-ffi` is purely additive, wraps its body in `std::panic::catch_unwind`, records errors in thread-local `ws_get_last_error()`, and frees Rust-allocated JSON strings exclusively via `ws_free_string`.
- **Zero NuGet Additions:** NuGet dependencies remain strictly locked to Spec Section 5.2 (`Microsoft.Data.Sqlite`, `Serilog`, `Serilog.Sinks.File`, `Microsoft.Extensions.DependencyInjection`, `CommunityToolkit.Mvvm`, `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`). Zero third-party WPF controls or audio/video C# wrappers.
- **Long-Form Audio Invariants (Spec Section 9):** No arbitrary duration cap; 4s (`192,000`-frame) canonical 48 kHz stereo `i16` `.pcm16` cache; `128 MiB` PCM + `64 MiB` spectrum LRU defaults (`<= 192 MiB`); `fft_overlap_tail_mono_f32: [f32; 2048]`; `.peaks.final.tmp` atomic rename (Prototype C R-3 fix); Output Audio Bus vs. Analysis Audio Bus isolation (`videoAudio.enabled = false` & `includeInAnalysisMix = false` by default).
- **Same-Track Non-Overlap Invariant (Spec Section 8.3):** Clips on the same track may NEVER overlap. Move and trim clamp cleanly to adjacent clip edges; Split partitions `[start, playhead]` and `[playhead, end]` contiguously; `Ctrl+D` places the duplicate immediately after `endUs` on the same lane if unobstructed, otherwise creates a matching track directly above at the same `startUs`.
- **Orthogonal Timing vs. End Behavior (Spec Section 8.3):** Manually trimming or splitting a `FullTrack` clip converts it to `FixedDuration` (undoable). `ReplaceProjectAudio` Option A updates `FullTrack` clips (preserving `startUs > 0` with `durationUs = max(1 frame, new_audio_end_us - startUs)` and flagging clips with `startUs >= new_audio_end_us`) while leaving all `FixedDuration` clips untouched.
- **Managed FFmpeg & Win32 Job Objects:** Never silently assume global `PATH`; discover bundled `<AppDir>\tools\ffmpeg` → user-configured path (`app_preferences`) → `WAVESTUDIO_FFMPEG_DIR`; enforce floor `>= 6.0`; assign every `ffmpeg`/`ffprobe` child process to a `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` Win32 Job Object.
- **UI & Threading Discipline:** UI thread NEVER calls blocking Symphonia/FFmpeg/disk decoding synchronously; custom `TimelineControl` uses virtualized `DrawingContext`/`DrawingVisual` bound strictly to `DynamicResource` semantic tokens (`Track.*`, `Timeline.*`, `Surface.TimelineLane*`); zero emojis, zero fake controls, never modify `prototypes/`.

## Review Focus

1. **FFI Ownership, Null/Panic Safety, & CPAL Shutdown Ordering** → `ws_engine_destroy` must stop and join audio indexing/CPAL feeder threads cleanly without deadlock or dangling pointers; `ws_playback_get_state` struct layout must match `#[repr(C)]` size & field offsets identically in Rust and C# *(pinned in Task 1 & Task 2)*.
2. **Same-Track Non-Overlap & `FullTrack -> FixedDuration` Conversion** → dragging/trimming clips must never produce overlapping intervals on one lane, splitting at playhead outside `(startUs, endUs)` must be a safe no-op, and trimming/splitting a `FullTrack` clip must convert it to `FixedDuration` and restore `FullTrack` on `Undo()` *(pinned in Task 3 & Task 5)*.
3. **Validated Manual Relink (Spec Section 13.3)** → rejecting mismatched media category (e.g., Audio relinked to PNG) or undecodable files must leave project state intact; relinking to a shorter clip than `max(clip.sourceOutUs)` must surface an explicit duration-mismatch warning requiring user confirmation; applying relink must be undoable and trigger cache/analysis refresh *(pinned in Task 4)*.
4. **Guided Replace Project Audio Failure Atomicity & `startUs > 0` Edge Case** → if decoding/probing the replacement song fails, the existing project audio, clips, and Work Area must remain 100% unchanged; Option A must accurately report and adjust `FullTrack` clips (warning when `startUs >= newAudioEndUs`), leave `FixedDuration` clips untouched, and revert cleanly in ONE `Ctrl+Z` *(pinned in Task 6)*.
5. **Timeline Hit-Testing, Snapping, & `Ctrl+MouseWheel` Cursor-Anchored Zoom** → zooming via `Ctrl+MouseWheel` must keep the timestamp under the cursor visually anchored; snapping must respect toggleable targets (Playhead, Clip Edges, Beat Markers) and never snap across locked tracks; `TimelineControl` must remain responsive with 100+ clips and 3-hour peak pyramids *(pinned in Task 5)*.

## File Structure Overview

```text
native/
├── Cargo.toml                                   (already includes wavestudio-{core,audio,media,ffi})
└── crates/
    ├── wavestudio-audio/                        (Phase 2A: Symphonia, rubato, FFT, beat, peaks, Dual Bus mixer, CPAL)
    ├── wavestudio-media/                        (Phase 2A: FFmpeg locator, encoder probe, Job Object, VideoPipe, Image/GIF, MediaValidator)
    └── wavestudio-ffi/
        ├── Cargo.toml                           (link wavestudio-audio + wavestudio-media)
        ├── src/{abi.rs,lib.rs,media_ffi.rs,playback_ffi.rs}
        └── tests/ffi_contract_tests.rs
src/
├── WaveStudio.Core/
│   ├── Abstractions/{IMediaImportService.cs,IMediaRelinkValidator.cs,IAssetMetadataCacheRepository.cs}
│   ├── Media/{MediaTypeClassifier.cs,MediaProbeModels.cs}
│   ├── Timeline/{TimelineEditingRules.cs,ReplaceProjectAudioPlanner.cs}
│   └── Commands/Timeline/{AddTrackCommand.cs,RemoveTrackCommand.cs,ReorderTrackCommand.cs,AddClipCommand.cs,MoveClipCommand.cs,TrimClipCommand.cs,SplitClipCommand.cs,DuplicateClipCommand.cs,DeleteClipCommand.cs,ToggleClipEnabledCommand.cs,ToggleClipTimingCommand.cs,SetWorkAreaCommand.cs,ImportAssetCommand.cs,RelinkMediaCommand.cs,ReplaceProjectAudioCommand.cs}
├── WaveStudio.Storage/
│   └── Sqlite/AssetMetadataCacheRepository.cs   (populates Spec 8.4 asset_metadata_cache table)
├── WaveStudio.Engine.Interop/
│   ├── NativeStructs.cs                         (add WsPlaybackState)
│   ├── NativeMethods.cs                         (add Phase 2 [LibraryImport] bindings)
│   ├── NativeDtos.cs                            (AudioAnalysisSummaryDto, MediaProbeDto, EncoderProbeResultDto)
│   ├── IEngineBridge.cs                         (add Phase 2 audio/media/playback methods)
│   └── NativeEngineBridge.cs
├── WaveStudio.ViewModels/
│   ├── AssetsPanelViewModel.cs
│   ├── LayersPanelViewModel.cs
│   ├── TimelineViewModel.cs
│   ├── TrackViewModel.cs
│   ├── ClipViewModel.cs
│   ├── StudioWorkspaceViewModel.cs              (wire playback transport, Assets, Layers, Timeline, Replace Audio, Relink)
│   └── Dialogs/{RelinkMediaDialogViewModel.cs,ReplaceAudioDialogViewModel.cs}
└── WaveStudio.App/
    ├── Services/{MediaImportService.cs,MediaRelinkValidator.cs}
    ├── Controls/{TimelineControl.xaml(.cs),TimelineRulerControl.cs,WaveformTrackRenderer.cs,ClipLaneHost.cs}
    └── Views/{AssetsBrowserView.xaml(.cs),LayersStackView.xaml(.cs),Dialogs/RelinkMediaDialog.xaml(.cs),Dialogs/ReplaceAudioDialog.xaml(.cs)}
tests/
└── WaveStudio.Tests/
    ├── Core/{TimelineEditingRulesTests.cs,TimelineCommandsTests.cs,ReplaceProjectAudioTests.cs,MediaTypeClassifierTests.cs}
    ├── Interop/Phase2AudioMediaInteropTests.cs
    ├── Storage/AssetMetadataCacheTests.cs
    ├── ViewModels/{AssetsAndRelinkViewModelTests.cs,TimelineViewModelTests.cs,ReplaceAudioDialogViewModelTests.cs}
    └── Integration/Phase2EndToEndTests.cs
```

---

### Task 1: Phase 2 Rust FFI Exports (`wavestudio-ffi` Wiring `wavestudio-audio` & `wavestudio-media`)

> **Prerequisite:** Phase 2A Rust crates `native/crates/wavestudio-audio` and `native/crates/wavestudio-media` pass `cargo test --manifest-path native/Cargo.toml -p wavestudio-audio -p wavestudio-media --release` (0 warnings).

**Files:**
- Modify: `native/crates/wavestudio-ffi/Cargo.toml` (add dependencies on `wavestudio-audio` and `wavestudio-media`)
- Modify: `native/crates/wavestudio-ffi/src/abi.rs` (add `WsPlaybackState` `#[repr(C)]`, extend `WsEngineHandle` with audio engine store, FFmpeg config, and `CpalMasterClock` controller)
- Create: `native/crates/wavestudio-ffi/src/playback_ffi.rs`
- Create: `native/crates/wavestudio-ffi/src/media_ffi.rs`
- Modify: `native/crates/wavestudio-ffi/src/lib.rs` (re-export additive C ABI v1 functions + clean Drop shutdown)
- Modify: `native/crates/wavestudio-ffi/tests/ffi_contract_tests.rs`

**Interfaces:**
- Consumes: `wavestudio_audio` (`LongFormAudioEngine`, `AudioCacheConfig`, `DualBusMixer`, `CpalMasterClock`), `wavestudio_media` (`FfmpegPaths`, `locate_ffmpeg`, `probe_encoders`, `MediaValidator`, `probe_media_metadata`), `wavestudio_core` (`EngineProjectState`, `TimeUs`, `EngineError`).
- Produces (Additive C ABI v1 exports on `wavestudio_engine.dll`, `WS_ABI_VERSION = 1`):
  - `#[repr(C)] pub struct WsPlaybackState` (`48` bytes: `time_us: i64`, `is_playing: u32`, `beat_active: u32`, `bass_level: f32`, `mid_level: f32`, `treble_level: f32`, `active_bass_pulse_scale: f32`, `active_beat_flash_alpha: f32`, `_pad: u32`, `audio_underrun_count: u64`)
  - `ws_engine_set_ffmpeg_paths(engine, ffmpeg_exe_utf8, ffprobe_exe_utf8) -> WsStatus`
  - `ws_engine_probe_encoders(engine, out_json: *mut *mut c_char) -> WsStatus`
  - `ws_engine_probe_media(engine, file_path_utf8, expected_category_utf8, out_json: *mut *mut c_char) -> WsStatus` (returns `{ "exists", "readable", "categoryMatch", "mediaType", "durationUs", "width", "height", "codecSummary", "errorMessage" }`)
  - `ws_engine_get_audio_analysis_summary(engine, asset_id_utf8, peak_bucket_count: i32, out_json: *mut *mut c_char) -> WsStatus` (returns `{ "assetId", "isComplete", "analyzedUs", "totalDurationUs", "peakMin": [...], "peakMax": [...], "beatTimestampsUs": [...], "bassEnergy": [...], "midEnergy": [...], "trebleEnergy": [...] }`)
  - `ws_playback_play(engine) -> WsStatus`
  - `ws_playback_pause(engine) -> WsStatus`
  - `ws_playback_stop(engine) -> WsStatus`
  - `ws_playback_seek(engine, time_us: i64) -> WsStatus`
  - `ws_playback_get_state(engine, out_state: *mut WsPlaybackState) -> WsStatus`

- [ ] **Step 1: Write failing Rust FFI contract tests in `native/crates/wavestudio-ffi/tests/ffi_contract_tests.rs`**

Assert:
- `size_of::<WsPlaybackState>() == 48` and exact field offsets.
- `ws_engine_probe_media` validates a generated synthetic 48 kHz WAV as `Audio` (`durationUs > 0`, `categoryMatch == true`), rejects a PNG when `expected_category = "Audio"` (`categoryMatch == false`), and returns `WsStatus::MediaNotFound` for missing paths.
- `ws_engine_apply_project_snapshot` with a real synthetic WAV asset + `ws_engine_get_audio_analysis_summary` returns non-empty `peakMin`/`peakMax` arrays matching `peak_bucket_count`, deterministic `beatTimestampsUs`, and `totalDurationUs`.
- `ws_playback_seek` + `ws_playback_get_state` reports exact `time_us` and deterministic `bass_level`/`mid_level`/`treble_level` without requiring live audio hardware when paused.
- `ws_engine_set_ffmpeg_paths` rejects non-existent paths (`WsStatus::FfmpegNotFound`) and accepts null/empty to clear custom overrides.
- `ws_engine_destroy` cleans up active indexing/playback threads with zero hangs or panics.

- [ ] **Step 2: Run Rust tests to verify failure**

Run: `cargo test --manifest-path native/Cargo.toml -p wavestudio-ffi`
Expected: FAIL (missing symbols).

- [ ] **Step 3: Implement `playback_ffi.rs`, `media_ffi.rs`, and wire `WsEngineHandle` in `wavestudio-ffi`**

Ensure every `extern "C"` function wraps in `catch_unwind`, uses poison-safe locks, and never blocks `ws_engine_create` with eager GPU or FFmpeg startup.

- [ ] **Step 4: Run Rust tests & build release `wavestudio_engine.dll`**

Run: `cargo test --manifest-path native/Cargo.toml --release; cargo build --manifest-path native/Cargo.toml -p wavestudio-ffi --release`
Expected: PASS (0 warnings); updated `native/target/release/wavestudio_engine.dll` produced.

- [ ] **Step 5: Commit**

```powershell
git add native/crates/wavestudio-ffi native/Cargo.lock
git commit -m "feat(ffi): expose Phase 2 audio analysis, media probe, FFmpeg config, and playback C ABI v1"
```

---

### Task 2: C# Interop Phase 2 Extensions (`WaveStudio.Engine.Interop`)

**Files:**
- Modify: `src/WaveStudio.Engine.Interop/NativeStructs.cs` (add `WsPlaybackState` 48B)
- Create: `src/WaveStudio.Engine.Interop/NativeDtos.cs` (`AudioAnalysisSummaryDto`, `MediaProbeDto`, `EncoderProbeItemDto`, `EncoderProbeReportDto`)
- Modify: `src/WaveStudio.Engine.Interop/NativeMethods.cs` (add all 9 Phase 2 `[LibraryImport("wavestudio_engine")]` bindings + safe UTF-8 wrappers calling `ConsumeOwnedUtf8String`)
- Modify: `src/WaveStudio.Engine.Interop/IEngineBridge.cs`
- Modify: `src/WaveStudio.Engine.Interop/NativeEngineBridge.cs`
- Create: `tests/WaveStudio.Tests/Interop/Phase2AudioMediaInteropTests.cs`

**Interfaces:**
- Consumes: Updated `wavestudio_engine.dll` (Task 1).
- Produces (on `IEngineBridge` & `NativeEngineBridge`):
  - `WsStatus SetFfmpegPaths(string? ffmpegExePath, string? ffprobeExePath)`
  - `WsStatus ProbeEncoders(out EncoderProbeReportDto? report)`
  - `WsStatus ProbeMedia(string filePath, string? expectedCategory, out MediaProbeDto? probe)`
  - `WsStatus GetAudioAnalysisSummary(string assetId, int peakBucketCount, out AudioAnalysisSummaryDto? summary)`
  - `WsStatus Play()`
  - `WsStatus Pause()`
  - `WsStatus Stop()`
  - `WsStatus Seek(long timeUs)`
  - `WsStatus GetPlaybackState(out WsPlaybackState state)`

- [ ] **Step 1: Write failing live Interop tests in `tests/WaveStudio.Tests/Interop/Phase2AudioMediaInteropTests.cs`**

Assert:
- `Unsafe.SizeOf<WsPlaybackState>() == 48`.
- Generating a temp 2-second 48 kHz stereo kick-drum WAV → `ProbeMedia(wavPath, "Audio", out probe)` succeeds with `DurationUs ~ 2_000_000` and `CategoryMatch == true`; probing a temp PNG with `expectedCategory: "Audio"` returns `CategoryMatch == false`.
- Pushing a `project.json` v1 referencing that WAV → `GetAudioAnalysisSummary(assetId, 128, out summary)` returns `128` peak buckets, valid `TotalDurationUs`, and deterministic `BeatTimestampsUs`.
- `Seek(500_000)` → `GetPlaybackState(out state)` returns `TimeUs == 500_000`, `IsPlaying == false`.
- `SetFfmpegPaths(@"Z:\nonexistent\ffmpeg.exe", null)` returns `WsStatus.FfmpegNotFound` with non-empty `GetLastError()`.

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test tests/WaveStudio.Tests/WaveStudio.Tests.csproj --filter "FullyQualifiedName~Phase2AudioMediaInteropTests"`
Expected: FAIL.

- [ ] **Step 3: Implement Phase 2 `NativeStructs`, `NativeDtos`, `NativeMethods`, `IEngineBridge`, and `NativeEngineBridge`**

- [ ] **Step 4: Run full Interop test suite in Release**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~WaveStudio.Tests.Interop" -c Release --logger "console;verbosity=normal"`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.Engine.Interop tests/WaveStudio.Tests/Interop
git commit -m "feat(interop): add Phase 2 audio analysis, media probe, and playback C# bindings"
```

---

### Task 3: Timeline Editing Rules, Media Classifier, & Undoable Core Commands (`WaveStudio.Core` + `AssetMetadataCacheRepository`)

**Files:**
- Create: `src/WaveStudio.Core/Media/{MediaTypeClassifier.cs,MediaProbeModels.cs}`
- Create: `src/WaveStudio.Core/Abstractions/{IMediaImportService.cs,IMediaRelinkValidator.cs,IAssetMetadataCacheRepository.cs}`
- Create: `src/WaveStudio.Core/Timeline/TimelineEditingRules.cs`
- Create: `src/WaveStudio.Core/Commands/Timeline/{AddTrackCommand.cs,RemoveTrackCommand.cs,ReorderTrackCommand.cs,AddClipCommand.cs,MoveClipCommand.cs,TrimClipCommand.cs,SplitClipCommand.cs,DuplicateClipCommand.cs,DeleteClipCommand.cs,ToggleClipEnabledCommand.cs,ToggleClipTimingCommand.cs,SetWorkAreaCommand.cs,ImportAssetCommand.cs,RelinkMediaCommand.cs}`
- Create: `src/WaveStudio.Storage/Sqlite/AssetMetadataCacheRepository.cs` (implements `IAssetMetadataCacheRepository` against Spec 8.4 `asset_metadata_cache` table)
- Create: `tests/WaveStudio.Tests/Core/{MediaTypeClassifierTests.cs,TimelineEditingRulesTests.cs,TimelineCommandsTests.cs}`
- Create: `tests/WaveStudio.Tests/Storage/AssetMetadataCacheTests.cs`

**Interfaces:**
- Consumes: `WaveStudio.Core.Models` (`Project`, `Track`, `Clip`, `MediaAsset`, `TimingBehavior`, `EndBehavior`, `VideoAudioSettings`), `WaveStudio.Core.Commands` (`IUndoableCommand`, `CompositeCommand`, `CommandHistory`), `WaveStudio.Storage.Sqlite` (`SqliteDatabase`).
- Produces:
  - `MediaTypeClassifier.ClassifyExtension(string path) -> MediaAssetType?` (exact Spec 9.1 sets: Audio `mp3,wav,flac,ogg,m4a,aac`, Image `png,jpg,jpeg,webp,bmp`, Gif `gif`, Video `mp4,mov,mkv,webm`), `IsCompatibleTrack(MediaAssetType, TrackType) -> bool`.
  - `TimelineEditingRules`:
    - `ClampMoveStartUs(Track track, Clip clip, long proposedStartUs) -> long` (clamps strictly against `0` and adjacent clips on the same track — NEVER overlaps)
    - `ClampTrimStartUs(Track track, Clip clip, long proposedStartUs, long minDurationUs) -> long`
    - `ClampTrimEndUs(Track track, Clip clip, long proposedEndUs, long minDurationUs) -> long`
    - `FindDuplicatePlacement(Project project, Track sourceTrack, Clip sourceClip) -> DuplicatePlacement` (same lane at `sourceClip.EndUs` if unobstructed, else new matching track directly above at `sourceClip.StartUs` per Spec 4.2 `Ctrl+D`)
    - `ComputeSnap(long proposedUs, long toleranceUs, long playheadUs, IReadOnlyList<long> clipEdgesUs, IReadOnlyList<long> beatTimestampsUs, SnapOptions options) -> SnapResult`
  - All 14 atomic `IUndoableCommand`s in `WaveStudio.Core.Commands.Timeline`:
    - `TrimClipCommand` & `SplitClipCommand` automatically convert `FullTrack` clips to `FixedDuration` on `Execute()` and restore `FullTrack` on `Undo()` (Spec 8.3 Rule 4).
    - `ImportAssetCommand` links external files as `AssetPathMode.Absolute` (or `Relative` if already inside `Assets/`), creates video clips with `VideoAudio = new VideoAudioSettings()` (`Enabled = false`, `Volume = 1.0`, `IncludeInAnalysisMix = false`) and `EndBehavior = EndBehavior.Loop`.
    - `RelinkMediaCommand` updates `asset.Path`, `asset.PathMode`, `asset.DisplayName`, `asset.DurationUs`, `asset.Width`, `asset.Height`, `asset.FileSizeBytes`, and optionally clamps `clip.SourceOutUs` if confirmed — 100% undoable.
  - `IAssetMetadataCacheRepository` + `AssetMetadataCacheRepository` (caches `(path_hash, full_path, file_size_bytes, last_write_utc, media_type, duration_us, width, height, codec_summary)` with size + mtime invalidation).

- [ ] **Step 1: Write failing tests in `MediaTypeClassifierTests.cs`, `TimelineEditingRulesTests.cs`, `TimelineCommandsTests.cs`, and `AssetMetadataCacheTests.cs`**

Assert:
- `MediaTypeClassifier` accepts all 15 Spec 9.1 extensions and rejects unsupported files (`.exe`, `.txt`).
- `ClampMoveStartUs`, `ClampTrimStartUs`, `ClampTrimEndUs` never allow overlap on the same track.
- `TrimClipCommand` and `SplitClipCommand` convert `FullTrack -> FixedDuration` on execute and restore `FullTrack` on undo; splitting outside `(startUs, endUs)` is rejected cleanly; split produces contiguous `[start, split]` + `[split, end]`.
- `DuplicateClipCommand` places duplicate at `EndUs` on the same track when free, and creates a new matching track directly above at `StartUs` when blocked — and undoing removes the auto-created track cleanly.
- `ComputeSnap` prioritizes nearest candidate within tolerance across Playhead, Clip Edges, and Beat Markers, returning `SnapTargetKind` + exact snapped timestamp.
- `AssetMetadataCacheRepository` caches & invalidates metadata when file size or `last_write_utc` changes.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~MediaTypeClassifierTests|FullyQualifiedName~TimelineEditingRulesTests|FullyQualifiedName~TimelineCommandsTests|FullyQualifiedName~AssetMetadataCacheTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `WaveStudio.Core` Media/Timeline/Commands and `AssetMetadataCacheRepository`**

- [ ] **Step 4: Run tests to verify pass**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~WaveStudio.Tests.Core|FullyQualifiedName~WaveStudio.Tests.Storage" -c Release`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.Core src/WaveStudio.Storage tests/WaveStudio.Tests/Core tests/WaveStudio.Tests/Storage
git commit -m "feat(timeline-core): add non-overlap timeline rules, undoable clip/track commands, and metadata cache"
```

---

### Task 4: Media Import, Missing Media Detection, Validated Manual Relink, & Assets/Layers Panel (`ViewModels` + `App`)

**Files:**
- Create: `src/WaveStudio.App/Services/{MediaImportService.cs,MediaRelinkValidator.cs}`
- Create: `src/WaveStudio.ViewModels/{AssetsPanelViewModel.cs,LayersPanelViewModel.cs,Dialogs/RelinkMediaDialogViewModel.cs}`
- Create: `src/WaveStudio.App/Views/{AssetsBrowserView.xaml,AssetsBrowserView.xaml.cs,LayersStackView.xaml,LayersStackView.xaml.cs}`
- Create: `src/WaveStudio.App/Views/Dialogs/{RelinkMediaDialog.xaml,RelinkMediaDialog.xaml.cs}`
- Create: `tests/WaveStudio.Tests/ViewModels/AssetsAndRelinkViewModelTests.cs`

**Interfaces:**
- Consumes: `IEngineBridge.ProbeMedia`, `IAssetMetadataCacheRepository`, `AssetPathResolver`, `CommandHistory`, `ImportAssetCommand`, `RelinkMediaCommand`, `ReorderTrackCommand`, `IFilePickerService`, `IDialogService`.
- Produces:
  - `IMediaImportService`: `ImportFilesAsync(Project, string projectDir, IReadOnlyList<string> filePaths, CancellationToken)` — checks metadata cache, falls back to `IEngineBridge.ProbeMedia`, rejects unsupported/corrupted files cleanly with structured `AppError`, returns validated `MediaAsset`s.
  - `IMediaRelinkValidator`: `ValidateCandidateAsync(Project, MediaAsset missingAsset, string candidatePath, CancellationToken) -> RelinkValidationResult` enforcing all 5 Spec 13.3 checks:
    1. File exists & readable.
    2. Media category matches `missingAsset.Type`.
    3. Header decodes cleanly via `IEngineBridge.ProbeMedia`.
    4. Checks `max(clip.SourceOutUs)` across all clips referencing `missingAsset.Id`; if `newDurationUs < maxSourceOutUs`, sets `HasDurationMismatchWarning = true` with human-readable explanation (*"New video is 8.0s; clip references 0–15.0s and will clamp/loop"*) requiring explicit confirmation checkbox before Apply enables.
    5. Ready for undoable `RelinkMediaCommand` + engine snapshot/re-analysis refresh.
  - `AssetsPanelViewModel`: filter chips (`All | Audio | Image | GIF | Video`), live search, usage counts, missing-media status badge per asset, `ImportMediaCommand`, `RelinkAssetCommand`, `AddToTimelineCommand`, `ReplaceProjectAudioCommand`, `RevealInExplorerCommand`, `RemoveUnusedAssetCommand`.
  - `LayersPanelViewModel`: Z-order synchronized list (highest `ZOrder` at top), visibility/mute/lock toggles, drag/button Z-order reorder via `ReorderTrackCommand`, `IsTargetedBySelectedEffect` highlight bar.
  - `RelinkMediaDialogViewModel` + `RelinkMediaDialog.xaml(.cs)` (`Enter` confirms only when valid & any duration warning acknowledged; `Escape` cancels).

- [ ] **Step 1: Write failing ViewModel tests in `tests/WaveStudio.Tests/ViewModels/AssetsAndRelinkViewModelTests.cs`**

Assert:
- `AssetsPanel_FiltersByMediaTypeAndSearchAndComputesMissingMediaAndUsageCounts`
- `RelinkValidator_RejectsCategoryMismatchAndUndecodableFile`
- `RelinkDialog_WarnsOnShorterDurationAndRequiresExplicitConfirmationBeforeApply`
- `RelinkApply_UpdatesAssetPreservesClipsClearsMissingFlagAndUndoesCleanly`
- `LayersPanel_ReordersTracksViaUndoableCommandAndHighlightsEffectTargets`

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~AssetsAndRelinkViewModelTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `MediaImportService`, `MediaRelinkValidator`, `AssetsPanelViewModel`, `LayersPanelViewModel`, `RelinkMediaDialogViewModel`, and WPF views**

Bind every view strictly to `DynamicResource` design tokens and `Icons.xaml` vector geometries (zero emojis).

- [ ] **Step 4: Run build & tests to verify pass**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~AssetsAndRelinkViewModelTests" -c Release`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.ViewModels src/WaveStudio.App tests/WaveStudio.Tests/ViewModels
git commit -m "feat(media-ui): add media import, missing-media detection, validated relink dialog, and Assets/Layers views"
```

---

### Task 5: Multi-Track Timeline Editor ViewModel & Virtualized WPF `TimelineControl`

**Files:**
- Create: `src/WaveStudio.ViewModels/{TimelineViewModel.cs,TrackViewModel.cs,ClipViewModel.cs}`
- Create: `src/WaveStudio.App/Controls/{TimelineControl.xaml,TimelineControl.xaml.cs,TimelineRulerControl.cs,WaveformTrackRenderer.cs,ClipLaneHost.cs}`
- Modify: `src/WaveStudio.ViewModels/StudioWorkspaceViewModel.cs` (connect `AssetsPanelViewModel`, `LayersPanelViewModel`, `TimelineViewModel`, live CPAL playback transport `Play/Pause/Stop/Seek/LoopWorkArea`, missing-media Preview banner, snapshot revision push on `CommandHistory.StateChanged`)
- Modify: `src/WaveStudio.App/Views/{StudioWorkspaceView.xaml,StudioWorkspaceView.xaml.cs}` (replace Phase 1 Timeline/Assets/Layers placeholders with live `AssetsBrowserView`, `LayersStackView`, `TimelineControl`, and missing-media Preview banner)
- Create: `tests/WaveStudio.Tests/ViewModels/TimelineViewModelTests.cs`

**Interfaces:**
- Consumes: `TimelineEditingRules`, all 14 Timeline `IUndoableCommand`s, `CommandHistory`, `IEngineBridge` (`ApplyProjectSnapshot`, `GetAudioAnalysisSummary`, `Play/Pause/Stop/Seek/GetPlaybackState`), `IShortcutRegistry` (`Space`, `Delete`, `Ctrl+D`, `Ctrl+MouseWheel`, `Home`).
- Produces:
  - `TimelineViewModel`:
    - `PixelsPerSecond` (`Zoom` 10%–1000%), `HorizontalScrollOffsetPx`, `PlayheadUs`, `WorkAreaStartUs`, `WorkAreaEndUs`, `IsSnapEnabled`, `SnapToPlayhead`, `SnapToClipEdges`, `SnapToBeats`, `ShowBeatMarkers`, `ShowFrequencyEnergyStrip`, `ActiveSnapGuideUs`, `ActiveSnapLabel` (e.g. `"01:14.230 • Beat"`).
    - Commands: `AddTrackCommand(TrackType)`, `SplitAtPlayheadCommand`, `DuplicateSelectedClipCommand` (`Ctrl+D`), `DeleteSelectedClipCommand` (`Delete`), `ToggleSelectedClipEnabledCommand`, `ToggleSelectedClipTimingCommand`, `SetWorkAreaInCommand`, `SetWorkAreaOutCommand`, `FitTimelineCommand`, `ZoomAtCursor(double delta, double cursorViewportX)` (cursor-anchored horizontal zoom!).
    - Drag/Drop entry point: `DropAssetAtAsync(MediaAsset asset, string? targetTrackId, long dropTimeUs)` — drops on compatible lane or auto-creates matching track when dropped on empty area.
    - Progressive audio analysis loader: fetches `GetAudioAnalysisSummary` on background task when Audio asset is imported/changed, updates waveform peaks + beat markers + initializes `WorkArea` on first primary audio import.
  - `TimelineControl` (WPF custom virtualized drawing surface):
    - `TimelineRulerControl` (`28px` height): zoom-adaptive ticks (`ms`/`s`/`MM:SS`), draggable Work Area bar with left/right brackets (`Timeline.WorkArea`), beat ticks (`Timeline.BeatMarker`), draggable playhead handle (`Timeline.Playhead`).
    - `WaveformTrackRenderer` (`64px` Audio lane): `DrawingVisual` min/max peak envelope (`Timeline.WaveformFill`), vertical translucent beat lines, optional compact Bass/Mid/Treble energy strip toggle.
    - `ClipLaneHost` (`40px` Visual/Effect/Text lanes): `Radius.XS (2px)` clip blocks colored by `Track.*` tokens, `6px` left/right trim hit zones (`SizeWE` cursor), badges (`FULL`, `LOOP`, `MUTED`, `OFF`), missing-media diagonal hatch, `Timeline.ClipSelectedBorder`, `Timeline.EffectTargetHighlight` on affected track headers when an Effect clip is selected, vertical snap guide hairline + timestamp readout tooltip.
    - Respects locked tracks (`IsLocked == true` blocks move/trim/split/delete on that lane).

- [ ] **Step 1: Write failing ViewModel tests in `tests/WaveStudio.Tests/ViewModels/TimelineViewModelTests.cs`**

Assert:
- `Timeline_MoveAndTrimClampAgainstAdjacentClipsAndRespectLockedTracks`
- `Timeline_SplitAtPlayhead_ConvertsFullTrackToFixedDurationAndUndoesCleanly`
- `Timeline_DuplicateClip_UsesSameLaneWhenFreeOrAutoCreatesTrackAboveWhenBlocked`
- `Timeline_ZoomAtCursor_PreservesTimestampUnderMousePointer`
- `Timeline_SnapsToPlayheadClipEdgesAndBeatMarkersWithReadoutLabel`
- `Timeline_DropAssetOnEmptyArea_AutoCreatesMatchingTrackAndInitializesVideoMutedLoop`
- `StudioWorkspace_TransportPlayPauseStopSeekAndLoopWorkArea_DrivesEngineBridge`

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~TimelineViewModelTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `TimelineViewModel`, `TrackViewModel`, `ClipViewModel`, custom virtualized WPF `TimelineControl` + `WaveformTrackRenderer`, and wire into `StudioWorkspaceView`**

- [ ] **Step 4: Run build & tests to verify pass**

Run: `dotnet build WaveStudio.sln -c Release; dotnet test WaveStudio.sln --filter "FullyQualifiedName~TimelineViewModelTests" -c Release --no-build`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.ViewModels src/WaveStudio.App tests/WaveStudio.Tests/ViewModels
git commit -m "feat(timeline): add multi-track timeline editor, waveform/beat renderer, snapping, and playback sync"
```

---

### Task 6: Guided Replace Project Audio (`Option A` & `Option B`), DI Wiring, & Phase 2 E2E Integration

**Files:**
- Create: `src/WaveStudio.Core/Timeline/ReplaceProjectAudioPlanner.cs`
- Create: `src/WaveStudio.Core/Commands/Timeline/ReplaceProjectAudioCommand.cs`
- Create: `src/WaveStudio.ViewModels/Dialogs/ReplaceAudioDialogViewModel.cs`
- Create: `src/WaveStudio.App/Views/Dialogs/{ReplaceAudioDialog.xaml,ReplaceAudioDialog.xaml.cs}`
- Modify: `src/WaveStudio.ViewModels/StudioWorkspaceViewModel.cs` & `src/WaveStudio.App/Services/DialogService.cs` & `src/WaveStudio.App/App.xaml.cs` (register `AssetMetadataCacheRepository`, `MediaImportService`, `MediaRelinkValidator`, `ReplaceAudioDialog`, `RelinkMediaDialog`)
- Create: `tests/WaveStudio.Tests/Core/ReplaceProjectAudioTests.cs`
- Create: `tests/WaveStudio.Tests/ViewModels/ReplaceAudioDialogViewModelTests.cs`
- Create: `tests/WaveStudio.Tests/Integration/Phase2EndToEndTests.cs`

**Interfaces:**
- Consumes: `Project`, `MediaAsset`, `Clip`, `TimingBehavior`, `WorkArea`, `CompositeCommand`, `CommandHistory`, `IMediaImportService`, `IEngineBridge`.
- Produces:
  - `ReplaceProjectAudioPlanner.BuildPlan(Project project, MediaAsset newAudioAsset, long newDurationUs) -> ReplaceAudioPlan`:
    - Lists every `FullTrack` clip with `OldStartUs`, `OldDurationUs`, `NewStartUs`, `NewDurationUs`, and `StartsAfterNewAudioEnd` warning flag (Spec 8.3 Rule 4: preserves `startUs > 0`, sets `durationUs = max(1 frame, newAudioEndUs - startUs)`).
    - Lists count of untouched `FixedDuration` clips.
    - Reports `OldWorkAreaEndUs` vs. `NewWorkAreaEndUs` and `DurationChanged`.
  - `ReplaceProjectAudioCommand : IUndoableCommand` (wrapping atomic `CompositeCommand`):
    - Supports `ReplaceAudioMode.AutoAdjustFullTrackAndWorkArea` (Option A, default) and `ReplaceAudioMode.KeepExistingTimings` (Option B).
    - Executed ONLY after new audio file passes Symphonia probe/decode validation (if validation fails, original project & audio remain 100% untouched).
    - Reverts every modified asset reference, primary audio ID, `FullTrack` clip duration, and Work Area in a single `CommandHistory.Undo()`.
  - `ReplaceAudioDialogViewModel` + `ReplaceAudioDialog.xaml(.cs)` showing concrete Option A change summary list, warning badges for any `startUs >= newAudioEndUs` clips, Option B radio choice, `Enter`/`Escape`.

- [ ] **Step 1: Write failing tests in `ReplaceProjectAudioTests.cs`, `ReplaceAudioDialogViewModelTests.cs`, and `Phase2EndToEndTests.cs`**

Assert:
- `ReplaceAudio_OptionA_AdjustsFullTrackClipsAndWorkAreaLeavesFixedDurationUntouchedAndUndoesAtomically`: verifies `FullTrack` clips at `startUs == 0` and `startUs > 0`, flags clip with `startUs >= newAudioEndUs` (clamping to 1 frame), leaves `FixedDuration` intro/outro/effect clips untouched, and restores exact prior state on single `Undo()`.
- `ReplaceAudio_OptionB_ReplacesAudioSourceOnlyWithoutMutatingClipTimingsOrWorkArea`.
- `ReplaceAudio_FailedAudioDecode_LeavesOriginalProjectAndAudioCompletelyIntact`.
- `Phase2EndToEnd_ImportAudioVideoRelinkTimelineEditAndReplaceAudioAgainstLiveNativeDll`: runs full workflow against real `wavestudio_engine.dll` + real temp SQLite + synthetic 48 kHz WAV & PNG files (create project → import WAV & PNG → verify `GetAudioAnalysisSummary` peaks & beats → add clips → split & trim verifying `FullTrack -> FixedDuration` → move PNG to trigger Missing Media → validate & relink PNG → Replace Project Audio Option A with a shorter synthetic WAV → single Undo → atomic save & reopen → clean `Dispose()`).

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~ReplaceProjectAudioTests|FullyQualifiedName~ReplaceAudioDialogViewModelTests|FullyQualifiedName~Phase2EndToEndTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `ReplaceProjectAudioPlanner`, `ReplaceProjectAudioCommand`, `ReplaceAudioDialogViewModel`, `ReplaceAudioDialog.xaml(.cs)`, and DI wiring**

- [ ] **Step 4: Run full Rust + .NET test suites and smoke-verify Phase 2**

Run:
```powershell
cargo test --manifest-path native/Cargo.toml --release
cargo build --manifest-path native/Cargo.toml -p wavestudio-ffi --release
dotnet build WaveStudio.sln -c Release
dotnet test WaveStudio.sln -c Release --no-build --logger "console;verbosity=normal"
```
Expected: 100% PASS, 0 warnings, 0 errors. Verify `WaveStudio.App.exe` opens a project, imports an MP3/WAV, renders progressive waveform peaks and beat markers in the Timeline, snaps clips to beats, plays/seeks via CPAL, detects and relinks a moved image, and runs Guided Replace Project Audio with single-step Undo.

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.Core src/WaveStudio.ViewModels src/WaveStudio.App tests/WaveStudio.Tests
git commit -m "feat(phase2): add guided Replace Project Audio, DI wiring, and Phase 2 E2E integration tests"
```
