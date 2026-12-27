# WaveStudio MVP Phase 3 — Unified `wgpu` Compositor, Visualizers, Adjustment-Layer Effects, Interactive Overlays, & Live Inspector Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Deliver WaveStudio's unified GPU/WARP `wgpu` compositor (`wavestudio-render`), Circle/Spectrum/Waveform visualizers, adjustment-layer `Bass Pulse` and `Beat Flash` effects (`AllBelow` & alpha-masked `SpecificTrack`), `cosmic-text` short-edge-scaled text rendering, zero-airspace WPF interactive preview overlays (selection box, scale handles, snap guides, Effect target pill), and the complete Contextual Inspector for all 7 clip types with live audio-reactivity meters and `Preview(T) == Scrub(T)` determinism.

**Architecture:** `native/crates/wavestudio-render` hosts a single shared `wgpu::Device` + precompiled WGSL pipelines (serialized DX12/FXC init via `DX12_INIT_LOCK` per Prototype B `1fe2d1c`), driving both Preview (with optional GPU BGRA swizzle) and Phase 4 Export through the exact same Z-order compositing pass (`canvas_a`/`canvas_b` ping-pong + `scratch_target` for `SpecificTrack`). `wavestudio-ffi` wires live `UnifiedCompositor` into `ws_preview_render_frame`, `ws_engine_get_capabilities`, and `ws_engine_list_adapters`. C# `WaveStudio.App` renders frames via `PreviewRenderLoop` (`Stop -> Join -> Dispose`) into `WriteableBitmapPreviewSurface` (`PixelFormats.Bgra32`, `RenderOptions.BitmapScalingMode="Linear"`), layers `PreviewOverlayCanvas` directly above with zero airspace clipping, and binds the full Contextual Inspector + `AudioMeterControl` to undoable property commands with 30 ms coalesced JSON snapshot pushes.

**Tech Stack:** Rust (`wgpu` DX12 + WARP, `bytemuck`, `cosmic-text`, `fontdb`, `pollster`, WGSL), C# / .NET 10 LTS (WPF + XAML, `DrawingVisual`), `CommunityToolkit.Mvvm`, `Serilog`, `xUnit`.

**Spec:** [2026-12-26-wavestudio-mvp-design.md](file:///d:/File%20Code/C%23Project/Wave%20Studio/docs/superpowers/specs/2026-12-26-wavestudio-mvp-design.md) (Sections 2.3, 3.5, 5.3, 7.3–7.4, 8.2–8.3, 10, 11.1, 13.4)  
**Prototype Validation Report:** [prototype-a-b-c-report.md](file:///d:/File%20Code/C%23Project/Wave%20Studio/docs/superpowers/reports/prototype-a-b-c-report.md)

### Full 4-Phase MVP Roadmap (Context)
- **Phase 1 (Complete):** Foundation (`WaveStudio.sln`, `native/` ABI v1), Design System, Project Hub, & 4-Zone Studio Shell.
- **Phase 2 (Complete):** Long-Form Audio (`wavestudio-audio`), Media Assets (`wavestudio-media`), Relink, Multi-Track Timeline, & Guided Replace Project Audio.
- **Phase 3 (This Plan):** Unified `wgpu` Compositor (`wavestudio-render`), Circle/Spectrum/Waveform Visualizers, `Bass Pulse` & `Beat Flash`, `cosmic-text`, Interactive Preview Overlays, & Live Contextual Inspector.
- **Phase 4:** Offline MP4 1080p Export (`wavestudio-export`), Runtime Hardware Encoder Detection & Explicit CPU Fallback, Export Dialog, & E2E Preview == Export Verification.

---

## Global Constraints

- **Single Shared `wgpu::Device` + `DX12_INIT_LOCK`:** Enforce Prototype B `1fe2d1c` / Spec Section 7.4: serialize DX12/WARP/FXC initialization with `static DX12_INIT_LOCK: Mutex<()>` and share immutable `wgpu::Device` + precompiled pipelines across Preview and Export contexts. Never initialize DX12 inside `ws_engine_create` (lazy init on first render/capabilities query).
- **Mandatory Preview Surface Invariants:** WPF Preview `Image` MUST set `RenderOptions.BitmapScalingMode="Linear"` (Prototype B finding: `1.64 ms` vs `12.71 ms` Fant stall); `PreviewRenderLoop` MUST strictly execute `Stop -> Join -> Dispose` before freeing `PreviewFramePool`.
- **Calibrated Preview Quality Defaults (Prototype B Report Section 8):** Auto-select `Full` on `DiscreteGpu`, `1/2` on `IntegratedGpu`, and `1/2` (suggesting `1/4` on heavy scenes) on `Cpu`/WARP. Changing Preview Quality NEVER mutates `project.json` or Export resolution.
- **Short-Edge Scaling & Aspect-Change Preservation:** `visualizer.size` and `text.fontSize` scale by `min(target_width, target_height) / 1080.0`. Visual `transform.x`/`y` stay normalized `[0..1]`. Switching `16:9 ↔ 9:16 ↔ 1:1` resets zero layer properties.
- **Adjustment-Layer Semantics (Spec Section 10.2):** `AllBelow` processes `canvas_a -> canvas_b` for all visible tracks strictly below the Effect track; layers stacked ABOVE remain 100% unaffected. `SpecificTrack` restricts selection strictly to tracks below the Effect track, applies multiple effects in ascending Effect `zOrder` on `scratch_target`, and masks `BeatFlash` by `flash_alpha * src.a`.
- **Zero NuGet Additions & Zero Airspace Clipping:** Keep Spec Section 5.2 dependencies only; all selection boxes, handles, guides, and badges render in native WPF `PreviewOverlayCanvas` above `WriteableBitmap`. Never modify `prototypes/`.

## Review Focus

1. **DX12/WARP Parallel Init Safety & Clean `Stop -> Join -> Dispose` Shutdown** → 3+ consecutive parallel headless WARP test runs must pass with zero access violations (`0xc0000005`), and resizing preview rapidly (`Full -> 1/2 -> 1/4 -> Full`) while worker thread renders must never race or tear frames *(pinned in Task 1 & Task 3)*.
2. **Adjustment-Layer Isolation & Alpha-Masked `SpecificTrack` Beat Flash** → Text stacked above `AllBelow` `BassPulse` must match un-pulsed pixels identically; `SpecificTrack` `BeatFlash` on transparent Visualizer/Text must produce zero solid flash rectangle outside `src.a > 0`; intervening `AllBelow` note must appear in Inspector when applicable *(pinned in Task 1 & Task 4)*.
3. **Deterministic `Preview(T) == Scrub(T)` & `Preview(1080p) == Export(1080p)` Pixel Hash** → scrubbing backward/forward to timestamp `T` or rendering offline Export at `T` must evaluate identical Attack/Release/Smoothing envelopes, beat decay, GIF/Video `source_time_us`, and pixel hashes *(pinned in Task 1 & Task 5)*.
4. **Coalesced Slider Dragging & Atomic Undo Grouping** → dragging a numeric slider or Preview overlay handle must push debounced `~30 ms` preview updates during drag while committing a **single** undoable command on pointer release (`Ctrl+Z` reverts the entire drag in one step) *(pinned in Task 3 & Task 4)*.
5. **Short-Edge Text/Visualizer Scaling & Missing-Media Fallback** → `cosmic-text` glyphs and visualizers must remain proportionally readable across `16:9`, `9:16`, `1:1` and across `Full`/`1/2`/`1/4` preview resolutions; missing Image/GIF/Video assets must render non-crashing placeholder quads and set `WsFrameMetadata.Flags` missing-media bit *(pinned in Task 1 & Task 2)*.

## File Structure Overview

```text
native/crates/
├── wavestudio-render/                           (Phase 3A: UnifiedCompositor, DX12/WARP adapters, 7 WGSL shaders, cosmic-text)
│   ├── Cargo.toml
│   ├── src/{lib.rs,adapters.rs,compositor.rs,text.rs,textures.rs,uniforms.rs}
│   ├── shaders/{blit_transform.wgsl,visualizer_spectrum.wgsl,visualizer_circle.wgsl,visualizer_waveform.wgsl,effect_bass_pulse.wgsl,effect_beat_flash.wgsl,bgra_readback.wgsl}
│   └── tests/compositor_tests.rs
└── wavestudio-ffi/
    ├── Cargo.toml                               (link wavestudio-render)
    ├── src/{abi.rs,lib.rs,render_ffi.rs}        (live UnifiedCompositor in ws_preview_render_frame + ws_engine_get_capabilities + ws_engine_list_adapters)
    └── tests/ffi_contract_tests.rs
src/
├── WaveStudio.Core/
│   └── Commands/Properties/{UpdateClipPropertyCommand.cs,UpdateTransformCommand.cs,UpdateVisualizerCommand.cs,UpdateEffectCommand.cs,UpdateTextCommand.cs}
├── WaveStudio.Engine.Interop/
│   ├── NativeDtos.cs                            (add RendererCapabilitiesDto)
│   ├── NativeMethods.cs                         (add ws_engine_list_adapters)
│   ├── IEngineBridge.cs / NativeEngineBridge.cs (add ListAdapters, typed GetCapabilities)
├── WaveStudio.ViewModels/
│   ├── PreviewViewModel.cs                      (overlay bounds, snap guides, Effect target pill, zoom/fit, quality heuristic)
│   ├── InspectorViewModel.cs                    (contextual sub-VMs for all 7 clip types + Track + Project Settings + live meters)
│   └── HardwareInfoViewModel.cs                 (Top Bar Backend pill popover)
└── WaveStudio.App/
    ├── Services/PreviewRenderLoop.cs            (dedicated worker thread, coalesced Dispatcher present, strict Stop -> Join -> Dispose)
    ├── Controls/{PreviewViewportControl.xaml(.cs),PreviewOverlayCanvas.cs,AudioMeterControl.cs}
    └── Views/Inspector/{InspectorPanelView.xaml(.cs),ImageClipInspectorView.xaml,GifClipInspectorView.xaml,VideoClipInspectorView.xaml,VisualizerClipInspectorView.xaml,EffectClipInspectorView.xaml,TextClipInspectorView.xaml,TrackInspectorView.xaml,ProjectSettingsInspectorView.xaml,HardwareInfoPopover.xaml(.cs)}
tests/
└── WaveStudio.Tests/
    ├── Interop/Phase3RenderInteropTests.cs
    ├── ViewModels/{PreviewOverlayTests.cs,InspectorViewModelTests.cs}
    └── Integration/Phase3DeterminismTests.cs
```

---

### Task 1: Unified `wgpu` DX12/WARP Compositor (`wavestudio-render`)

**Files:**
- Modify: `native/Cargo.toml` (add `crates/wavestudio-render`)
- Create: `native/crates/wavestudio-render/Cargo.toml`
- Create: `native/crates/wavestudio-render/src/{lib.rs,adapters.rs,compositor.rs,text.rs,textures.rs,uniforms.rs}`
- Create: `native/crates/wavestudio-render/shaders/{blit_transform.wgsl,visualizer_spectrum.wgsl,visualizer_circle.wgsl,visualizer_waveform.wgsl,effect_bass_pulse.wgsl,effect_beat_flash.wgsl,bgra_readback.wgsl}`
- Create: `native/crates/wavestudio-render/tests/compositor_tests.rs`

**Interfaces:**
- Consumes: `wavestudio-core` (`EngineProjectState`, `Track`, `Clip`, `Transform`, `Crop`, `VisualizerConfig`, `EffectConfig`, `TextConfig`, short-edge scaling), `wavestudio-audio` (deterministic `AudioFrameEval`: 128 log bins, PCM waveform slice, Bass/Mid/Treble envelope, beat decay), `wavestudio-media` (cached RGBA8 still/GIF/video frame lookup).
- Produces:
  - `list_dx12_adapters() -> Vec<RendererCapabilities>`
  - `UnifiedCompositor::new(preferred_mode: AdapterMode) -> Result<Self, EngineError>` (guarded by `DX12_INIT_LOCK`)
  - `UnifiedCompositor::render_frame(&mut self, state, audio_eval, media_frames, time_us, width, height, bgra_swizzle, out_buf) -> Result<RenderTimings, EngineError>` (shared identically by Preview and Export!)
  - `TextRasterCache` (`cosmic-text` + `fontdb` keyed by `(content, font_family, font_size_scaled, font_weight, alignment, color_rgba)`, scaled by `min(w, h) / 1080.0`).

- [ ] **Step 1: Write failing headless WARP golden-frame tests in `native/crates/wavestudio-render/tests/compositor_tests.rs`**

Assert all 7 mandatory invariants: `warp_adapter_and_parallel_init_safety`, `all_below_bass_pulse_leaves_text_above_unaffected`, `specific_track_beat_flash_is_alpha_masked_and_isolates_target`, `all_three_visualizers_render_deterministically`, `preview_and_export_produce_identical_pixel_hash_at_same_resolution`, `short_edge_text_scaling_matches_across_aspect_ratios`, and `effect_respects_timeline_start_end_boundaries`.

- [ ] **Step 2: Run tests to verify failure**

Run: `cargo test --manifest-path native/Cargo.toml -p wavestudio-render`
Expected: FAIL.

- [ ] **Step 3: Implement `wavestudio-render` adapters, 7 WGSL shaders, `cosmic-text` cache, and Z-order adjustment-layer compositor**

- [ ] **Step 4: Run 3 consecutive parallel Release test runs**

Run: `1..3 | ForEach-Object { cargo test --manifest-path native/Cargo.toml -p wavestudio-render --release; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE } }`
Expected: PASS 3/3 (0 warnings, 0 DX12/FXC access violations).

- [ ] **Step 5: Commit**

```powershell
git add native/Cargo.toml native/Cargo.lock native/crates/wavestudio-render
git commit -m "feat(render): add unified wgpu DX12/WARP compositor, 7 WGSL shaders, and cosmic-text cache"
```

---

### Task 2: Phase 3 FFI & C# Interop Wiring (`wavestudio-ffi` + `WaveStudio.Engine.Interop`)

**Files:**
- Modify: `native/crates/wavestudio-ffi/{Cargo.toml,src/abi.rs,src/lib.rs}` + Create `src/render_ffi.rs`
- Modify: `src/WaveStudio.Engine.Interop/{NativeDtos.cs,NativeMethods.cs,IEngineBridge.cs,NativeEngineBridge.cs}`
- Create: `tests/WaveStudio.Tests/Interop/Phase3RenderInteropTests.cs`

**Interfaces:**
- Consumes: `UnifiedCompositor`, `list_dx12_adapters`, `LongFormAudioEngine`, `VideoPipeDecoder`, `decode_still_image`, `decode_animated_gif`.
- Produces:
  - Additive C ABI v1 export `ws_engine_list_adapters(out_json: *mut *mut c_char) -> WsStatus`
  - Live `ws_engine_get_capabilities` returning actual `RendererCapabilitiesDto` (`adapter_name`, `vendor_id`, `device_type`, `is_software_fallback`, `max_texture_dimension_2d`, `backend: "DX12"`)
  - Live `ws_preview_render_frame` lazily initializing `UnifiedCompositor` on first call, evaluating audio/media/visualizers/effects/text at `time_us`, setting `WsFrameFlags.MissingMedia (bit 2)` if any active clip lacks media, and writing real GPU/WARP `render_ms` + `readback_ms` into `WsFrameMetadata`.
  - C# `IEngineBridge.ListAdapters(out IReadOnlyList<RendererCapabilitiesDto>)` and `GetCapabilities(out RendererCapabilitiesDto?)`.

- [ ] **Step 1: Write failing tests in `Phase3RenderInteropTests.cs`**

Assert:
- `ListAdapters` returns >= 1 DX12 adapter (including WARP fallback).
- `NativeEngineBridge.Initialize(WsEngineConfig.CreateDefault(WsAdapterMode.WarpSoftware))` remains lazy until first `RenderPreviewFrame` / `GetCapabilities`, then reports `IsSoftwareFallback == true` and `Backend == "DX12"`.
- Rendering a `project.json` containing Background Image + Circle Visualizer + `BassPulse` + Text at `timeUs = 1_000_000` twice (scrub forward then scrub back to `1_000_000`) yields bit-identical BGRA pixels and non-zero visualizer/text coverage.
- Rendering a project with a missing Image path succeeds without crashing and sets `WsFrameFlags.MissingMedia`.

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~Phase3RenderInteropTests"`
Expected: FAIL.

- [ ] **Step 3: Wire `wavestudio-render` into `wavestudio-ffi`, rebuild `wavestudio_engine.dll`, and extend `WaveStudio.Engine.Interop`**

- [ ] **Step 4: Run Rust + .NET Interop suites in Release**

Run: `cargo test --manifest-path native/Cargo.toml --release; cargo build --manifest-path native/Cargo.toml -p wavestudio-ffi --release; dotnet test WaveStudio.sln --filter "FullyQualifiedName~WaveStudio.Tests.Interop" -c Release`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add native/crates/wavestudio-ffi src/WaveStudio.Engine.Interop tests/WaveStudio.Tests/Interop
git commit -m "feat(render-ffi): wire unified wgpu compositor and adapter capabilities through C ABI v1"
```

---

### Task 3: Preview Render Loop & Interactive WPF Overlays (`PreviewViewModel` + `PreviewViewportControl`)

**Files:**
- Create: `src/WaveStudio.Core/Commands/Properties/UpdateTransformCommand.cs`
- Create: `src/WaveStudio.ViewModels/{PreviewViewModel.cs,HardwareInfoViewModel.cs}`
- Create: `src/WaveStudio.App/Services/PreviewRenderLoop.cs`
- Create: `src/WaveStudio.App/Controls/{PreviewViewportControl.xaml,PreviewViewportControl.xaml.cs,PreviewOverlayCanvas.cs}`
- Create: `src/WaveStudio.App/Views/Inspector/HardwareInfoPopover.xaml(.cs)`
- Create: `tests/WaveStudio.Tests/ViewModels/PreviewOverlayTests.cs`

**Interfaces:**
- Consumes: `IEngineBridge`, `PreviewFramePool`, `IPreviewSurface` (`WriteableBitmapPreviewSurface` with `BitmapScalingMode="Linear"`), `CommandHistory`, `StudioWorkspaceViewModel`.
- Produces:
  - `PreviewRenderLoop`: single dedicated background render thread polling latest `(revision, timeUs, width, height)`, coalescing UI `Dispatcher.BeginInvoke(Render)` presents (drops intermediate frames automatically so audio never stalls), enforcing strict `Stop -> Join -> Dispose` before releasing `PreviewFramePool`.
  - `PreviewViewModel`: auto-calibrates initial `PreviewQuality` (`Full` dGPU / `1/2` iGPU / `1/2` WARP), computes canvas letterbox/pillarbox transform, manages Zoom (`Fit | 50% | 100% | 200%`, shortcut `F`), exposes interactive selection bounds + center/rule-of-thirds snap guides + Effect target badge (`"Bass Pulse → 3 layers below"` / `"Beat Flash → 1 specific track"`), and emits 1 atomic `UpdateTransformCommand` on drag end.
  - `PreviewOverlayCanvas`: renders selection rectangle, `NW/NE/SW/SE` scale handles, center/thirds snap guides, Effect target pill, and missing-media Relink banner directly over `WriteableBitmap` with zero airspace clipping.

- [ ] **Step 1: Write failing tests in `tests/WaveStudio.Tests/ViewModels/PreviewOverlayTests.cs`**

Assert:
- `PreviewQualityHeuristic_SelectsFullForDiscreteAndHalfForIntegratedOrWarp`
- `OverlayDragAndScale_SnapsToCenterAndRuleOfThirdsAndCommitsSingleUndoCommand`
- `EffectSelection_ComputesAffectedLayerBadgeForAllBelowAndSpecificTrack`
- `PreviewRenderLoop_StopJoinDispose_CompletesCleanlyUnderRapidQualitySwitches`

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~PreviewOverlayTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `PreviewRenderLoop`, `PreviewViewModel`, `PreviewViewportControl`, `PreviewOverlayCanvas`, and `HardwareInfoPopover`**

- [ ] **Step 4: Run build & tests to verify pass**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~PreviewOverlayTests" -c Release`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.Core src/WaveStudio.ViewModels src/WaveStudio.App tests/WaveStudio.Tests/ViewModels
git commit -m "feat(preview): add coalesced PreviewRenderLoop, interactive WPF overlays, and hardware info popover"
```

---

### Task 4: Complete Contextual Inspector & Live Audio Reactivity Meters (`ViewModels` + `App`)

**Files:**
- Create: `src/WaveStudio.Core/Commands/Properties/{UpdateClipPropertyCommand.cs,UpdateVisualizerCommand.cs,UpdateEffectCommand.cs,UpdateTextCommand.cs}`
- Create: `src/WaveStudio.ViewModels/InspectorViewModel.cs` (replaces Phase 1 `InspectorShellViewModel` stub or extends it with per-selection ViewModels for all 7 clip types + Track + Project Settings)
- Create: `src/WaveStudio.App/Controls/AudioMeterControl.cs` (`DrawingVisual` live Bass Pulse scale meter & Beat Flash trigger LED)
- Create: `src/WaveStudio.App/Views/Inspector/{InspectorPanelView.xaml(.cs),ImageClipInspectorView.xaml,GifClipInspectorView.xaml,VideoClipInspectorView.xaml,VisualizerClipInspectorView.xaml,EffectClipInspectorView.xaml,TextClipInspectorView.xaml,TrackInspectorView.xaml,ProjectSettingsInspectorView.xaml}`
- Modify: `src/WaveStudio.App/Views/StudioWorkspaceView.xaml` (host `InspectorPanelView` via `DataTemplateSelector` + `PreviewViewportControl`)
- Create: `tests/WaveStudio.Tests/ViewModels/InspectorViewModelTests.cs`

**Interfaces:**
- Consumes: `Project`, `Track`, `Clip`, `CommandHistory`, `ScrubbableNumberBox`, `ColorSwatchPicker`, `IEngineBridge.GetPlaybackState`.
- Produces:
  - Complete Inspector property coverage matching Spec Section 2.3 table:
    - **Image:** Transform (`X/Y`, `Scale`, `FitMode`, `Opacity`), Crop (`T/R/B/L`), Timing (`FixedDuration`/`FullTrack`, `Start/End/Duration`).
    - **GIF:** Transform + Crop + Playback (`Speed 0.25x–4.0x`, `EndBehavior`) + Timing.
    - **Video:** Transform + Crop + Playback + Audio (`Enabled` default OFF, `Volume 0–200%`, `IncludeInAnalysisMix` disabled when Audio OFF) + Timing.
    - **Visualizer:** Style (`Circle`/`Spectrum`/`Waveform`), geometry params, Primary/Secondary Color, Opacity, Audio Source, Frequency Band & Hz Range, Sensitivity, Smoothing, Intensity, Timing.
    - **Effect (`BassPulse` & `BeatFlash`):** Targeting (`AllBelow` / `SpecificTrack` listing **only tracks strictly below** Effect `zOrder`, plus intervening `AllBelow` info note), reactivity parameters, live `AudioMeterControl`, Timing.
    - **Text:** Multi-line UTF-8 content, Font Family (enumerated Windows fonts), Font Size (1080p ref), Weight, Alignment, Color, Opacity, Transform, Timing.
    - **Track & Project Settings:** Name, Visibility/Lock/Mute, Z-order; Canvas Preset (`16:9`/`9:16`/`1:1`), FPS (`30`/`60`), Primary Audio + Replace Audio button, Work Area.
  - 30 ms coalesced snapshot publisher during continuous scrub/drag; atomic Undo commit on drag finish; `Ctrl+S` commits focused Inspector binding before saving.

- [ ] **Step 1: Write failing tests in `tests/WaveStudio.Tests/ViewModels/InspectorViewModelTests.cs`**

Assert:
- `VideoInspector_DisablesAnalysisMixToggleWhenVideoAudioIsOff`
- `EffectInspector_SpecificTrackChecklistIncludesOnlyTracksStrictlyBelowEffectTrack`
- `EffectInspector_ShowsInterveningAllBelowHintWhenApplicable`
- `InspectorEdits_PushCoalescedSnapshotsAndUndoCleanlyAcrossAll7ClipTypes`
- `CanvasPresetSwitchInInspector_UpdatesDimensionsWithoutResettingLayerTransforms`

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~InspectorViewModelTests"`
Expected: FAIL.

- [ ] **Step 3: Implement property commands, `InspectorViewModel`, `AudioMeterControl`, and all 9 Inspector XAML views**

- [ ] **Step 4: Run build & tests to verify pass**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~InspectorViewModelTests" -c Release`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.Core src/WaveStudio.ViewModels src/WaveStudio.App tests/WaveStudio.Tests/ViewModels
git commit -m "feat(inspector): add contextual inspectors for all 7 clip types and live audio reactivity meters"
```

---

### Task 5: Phase 3 End-to-End Determinism & Visual Parity Verification

**Files:**
- Create: `tests/WaveStudio.Tests/Integration/Phase3DeterminismTests.cs`

**Interfaces:**
- Consumes: Full production stack (`Core`, `Storage`, `Engine.Interop`, `ViewModels`, live `wavestudio_engine.dll` with `wavestudio-render`).

- [ ] **Step 1: Write `Phase3DeterminismTests.cs`**

Assert against real `wavestudio_engine.dll` (WARP software adapter for CI-reproducible pixel hashing):
1. Build a multi-layer project with synthetic Audio WAV + PNG background + Spectrum Visualizer + `BassPulse` (`AllBelow`) + `BeatFlash` (`SpecificTrack` targeting Visualizer) + Text stacked ABOVE both effects.
2. Render sequence `t = 0 -> 2.0s` forward, then scrub backward to `t = 0.75s` and `t = 1.25s`, asserting **exact byte-for-byte frame hash parity** between sequential and scrubbed renders at identical timestamps.
3. Verify switching Canvas Preset `16:9 -> 9:16 -> 1:1` renders cleanly at `1920x1080`, `1080x1920`, and `1080x1080` with zero layer resets and zero crashes.
4. Verify live `PreviewRenderLoop` `Stop -> Join -> Dispose` + `NativeEngineBridge.Dispose()` completes with zero leaks or hangs.

- [ ] **Step 2: Run full Rust + .NET suites and interactive smoke-check**

Run:
```powershell
cargo test --manifest-path native/Cargo.toml --release
cargo build --manifest-path native/Cargo.toml -p wavestudio-ffi --release
dotnet build WaveStudio.sln -c Release
dotnet test WaveStudio.sln -c Release --no-build --logger "console;verbosity=normal"
```
Expected: 100% PASS, 0 warnings, 0 errors. Verify `WaveStudio.App.exe` renders live audio-reactive Circle/Spectrum/Waveform visualizers, pulses background & visualizer under `BassPulse` while keeping Text above static, drags overlay handles smoothly with snap guides, and responds live to Inspector edits in both Dark and Light themes.

- [ ] **Step 3: Commit**

```powershell
git add tests/WaveStudio.Tests/Integration/Phase3DeterminismTests.cs
git commit -m "test(phase3): add end-to-end compositor determinism and aspect-switch integration tests"
```
