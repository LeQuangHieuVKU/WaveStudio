# WaveStudio — MVP Design Specification

**Document Status:** Draft for Review & Approval  
**Date:** 2026-12-26  
**Architecture Baseline:** Approach A — Unified Rust `wgpu` Compositor + `WriteableBitmap` Preview Bridge + Managed FFmpeg CLI Pipes  
**Target Platform:** Windows 10/11 (x64), .NET 10 LTS (WPF + XAML, MVVM), Rust (`stable-x86_64-pc-windows-msvc`)

> [!IMPORTANT]
> Nothing is scaffolded or implemented until this specification is approved. Following approval, **Prototypes A, B, and C** (Section 14) validate the primary technical risks before full MVP implementation plans are executed.

---

## 1. Document Overview & Product Vision

### 1.1 Purpose & Target Audience
**WaveStudio** is an integrated Windows desktop creative studio for producing audio-reactive music visualizers and music videos.

Primary users:
- Independent music visualizer creators.
- YouTube music channel owners publishing long-form visualizers and mixes.
- TikTok, YouTube Shorts, Reels, and Facebook creators producing portrait/square music clips.
- Content creators and editors who combine music, images, GIFs, video backgrounds, lyrics, and branding assets and want studio-quality output without mastering a heavyweight NLE.

### 1.2 Seven Core Frustrations Solved
1. **Fragmented workflows:** Replace jumping across audio editors, visualizer generators, and NLEs with one import → design → preview → export workspace.
2. **Limited customization:** Replace locked preset generators with multi-layer tracks, clip ranges, customizable visualizers, and adjustment-layer effects.
3. **Difficult audio synchronization:** Automate deterministic Bass, Mid, Treble, Full Spectrum, and Beat Detection with timeline beat markers and snapping.
4. **Limited editing capabilities:** Combine audio, images, GIFs, video backgrounds, visualizers, effects, and text/branding in a single clip-based timeline.
5. **Export limitations:** Provide explicit control over canvas aspect ratio, resolution (720p/1080p), FPS (30/60), quality mode (Standard/High/Custom CRF or bitrate), audio bitrate (192/320 kbps), and Work Area range.
6. **Repetitive production:** Support Project Hub templates and a one-flow **Duplicate Project → Replace Project Audio** workflow that preserves visual identity.
7. **Lack of an integrated creative workflow:** Provide real-time preview with GPU/CPU fallback, undoable editing, autosave/recovery, and validated missing-media relinking.

### 1.3 Non-Goals & Anti-Goals
- **Not a closed preset generator:** Users must own tracks, clips, effect targeting, and visualizer parameters.
- **Not a bloated full-scale NLE:** Avoid unneeded scopes, color-grading rooms, nested timelines, and dense menus in MVP.
- **No silent quality degradation:** Neither preview performance optimizations nor hardware-encoder failures may silently reduce export resolution, FPS, bitrate, or quality.
- **AI governance (post-MVP module):** AI must never directly mutate `project.json` without going through `AI proposal → Schema validation → User approval → Action execution → Undo history`. User assets are never automatically uploaded to cloud AI services.
- **No fake UI controls:** Every visible button, menu item, and inspector control in MVP must be functional or explicitly omitted until its module ships.

### 1.4 Chosen Architecture & Rejected Alternatives

| Approach | Summary | Decision & Rationale |
|---|---|---|
| **Approach A: Unified Rust `wgpu` Compositor + `WriteableBitmap` Preview Bridge + Managed FFmpeg CLI Pipes** | C# WPF owns UI, MVVM, SQLite, JSON persistence, Undo/Redo, and overlays. Rust owns audio, media decoding, `wgpu`/WGSL rendering (GPU + DX12 WARP fallback), text rasterization, and FFmpeg export. Preview frames transfer via C#-owned double-buffered RGBA8 memory into `WriteableBitmap` behind `IPreviewSurface`. | **Selected.** Guarantees Preview = Export parity (including shaders, effects, text), eliminates WPF `HwndHost` airspace bugs, uses one WGSL pipeline for GPU + software fallback, avoids brittle Windows C/FFmpeg linker setup, and maintains a clean LGPL/GPL process boundary for FFmpeg. |
| **Approach B: Native `HwndHost` Swapchain + In-Process `ffmpeg-next`** | Rust binds `wgpu` directly to a Win32 child `HWND` and links `libavcodec`/`libavformat` directly in-process. | **Rejected for MVP.** Introduces severe WPF airspace clipping (blocking selection handles, guides, and popovers over preview), heavy LLVM/vcpkg build complexity on Windows, and tighter FFmpeg dynamic-linking licensing obligations. (`IPreviewSurface` preserves a future GPU-direct path if 4K60 preview requires it.) |
| **Approach C: WPF/SkiaSharp Preview + Rust `wgpu` Export** | Separate C# preview renderer and Rust export renderer. | **Rejected.** Guarantees visual drift in shader math, blend modes, text metrics, and effect timing—directly violating deterministic Preview = Export parity. |

### 1.5 MVP vs. Post-MVP Scope Matrix (All 15 Product Modules)

| # | Product Module | MVP Scope (Ships First) | Post-MVP — Near Term (After Core Stability) | Post-MVP — Deferred |
|---|---|---|---|---|
| 1 | **Project Management** | `project.json` v1 folder structure, linked media, missing-media detection, manual Relink, SQLite Project Hub, Recent/All Projects, Duplicate Project, Rename, Delete, Basic Templates, guided Replace Project Audio, autosave, backup rotation, crash recovery, schema versioning/migrations | Batch relinking; **Collect Media into Project** (copy to `Assets/`, deduplicate, copied/skipped/failed report) | Cloud sync, collaborative versioning |
| 2 | **Audio Engine** | Symphonia chunked decode (MP3, WAV, FLAC, OGG, M4A/AAC), disk-backed 48 kHz stereo `pcm16` cache with bounded LRU RAM cache (no arbitrary duration limit; supports 1–3+ hr mixes), CPAL live playback, incremental 120 Hz FFT analysis (Bass/Mid/Treble/Full Spectrum), deterministic onset-flux beat detection, waveform peak pyramid, checkpoint recovery, Output Bus vs. Analysis Bus mixing | Equalizer/gain automation, multi-audio-track stem solo/mixing curves | Stem separation, spatial audio, VST plugins |
| 3 | **Visualizer Engine** | **Circle**, **Spectrum**, and **Waveform** visualizers with audio source, frequency band, frequency range (Hz), sensitivity, smoothing, intensity, geometry, color, opacity | Additional visualizer families (Radial Dots, Bars Mirrored, Tunnel, Oscilloscope), gradient palettes | 3D WebGL/raymarched scenes, shader graph editor |
| 4 | **Media Engine** | Image (`PNG, JPG/JPEG, WebP, BMP`), Animated `GIF`, Video (`MP4, MOV, MKV, WebM` via managed FFmpeg pipes), mute-by-default video audio + mix/analysis toggles, `Loop` (default) / `Hold Last Frame` / `Stop/Hide`, frame ring buffer + loop pre-roll | Hardware-accelerated video decoding (`d3d11va`) into pipe, proxy generation for high-bitrate video | Camera raw, ProRes/DNxHR editing workflows |
| 5 | **Effect Engine** | Adjustment-layer **Bass Pulse** and **Beat Flash**; `All Below` (default) and `Specific Track` targeting; unified modulation-ready data model; deterministic timestamp evaluation | Vignette, Chromatic Aberration, Glow/Bloom, Shake, Blur, Hue Shift; **universal property audio-binding** | Custom WGSL shader effects, modulation node graphs, expressions |
| 6 | **Composition & Timeline Editor** | Clip-based multi-layer timeline (no keyframes); 7 track types (Audio, Image, GIF, Video, Visualizer, Effect, Text & Branding); move, trim, split, duplicate, delete, enable/disable, reorder, visibility, mute, lock; snap (playhead, clip edges, beat markers); zoom, scroll, scrub, Work Area markers; Undo/Redo | **Property keyframes**, **easing curves**, track folders/grouping, timeline markers with notes | Nested compositions, motion tracking, advanced masking/rotoscoping |
| 7 | **Image Designer** | Basic image transform (position, scale, opacity, fit mode, crop) and text/branding layer inside Timeline/Inspector | Layered cover-art composer, shape primitives, vector SVG logo import | Full raster/vector design suite |
| 8 | **AI Assistant** | Architecture & validation rule only (no AI calls in MVP) | Proposal-only assistant (`proposal → schema validation → approval → execute → undo`) | Local ONNX Runtime models (auto-beat-tagging, style suggestions, lyric alignment) |
| 9 | **Lyrics Editor** | Basic static Text & Branding clips (`cosmic-text` rendering) | LRC/SRT import, timed lyric clip generator | Automated speech-to-lyric alignment, karaoke word-highlight animations |
| 10 | **Branding & Asset Manager** | Project-scoped Assets panel with filters, thumbnails, drag-to-timeline, missing-media status, Text & Branding track | Global cross-project brand kit (watermarks, logos, font palettes, reusable intros) | Team asset libraries |
| 11 | **Intro & Outro Designer** | Manual clip placement on timeline + reusable Project Templates | Dedicated intro/outro template snippets with auto-stitching | Parametric motion-graphics builder |
| 12 | **Export Engine** | MP4 (`H.264` + `AAC`), `720p` / `1080p` matching canvas aspect ratio, `30` / `60` FPS, Standard / High / Custom (CRF or bitrate), `192` / `320` kbps AAC, Entire Project or Work Area, dual progress (Render + Encode), ETA, Cancel, estimated file size, runtime GPU/CPU encoder detection | Export queue, background batch rendering, post-export notification/open folder | `4K`/`8K`, `H.265`, `AV1`, `WebM`, `MOV`, alpha-channel export |
| 13 | **Platform Export Presets** | Canvas presets (`16:9` 1920×1080, `9:16` 1080×1920, `1:1` 1080×1080) | Curated presets (YouTube 1080p60, TikTok 9:16, Reels, Facebook, Shorts) | Multi-platform simultaneous batch export |
| 14 | **AEP and VIZ Conversion** | Deferred | Research & feasibility spike | After Effects (`.aep`) and `.viz` importer/converter |
| 15 | **System & Hardware Management** | DX12 GPU + WARP fallback detection, FFmpeg/ffprobe discovery & validation, NVENC/QSV/AMF/libx264 probing, explicit fallback settings, theme & workspace layout persistence, unified Serilog diagnostics | Cache manager (disk usage & cleanup), GPU memory monitor, crash report exporter | Distributed/remote render nodes |

### 1.6 Core User Interaction Flows

#### Flow 1 — First Launch → Project Hub → New Project → Studio Editor
1. User launches WaveStudio. App initializes Serilog, SQLite (`wavestudio.db`), `ShortcutRegistry`, Theme (`Dark` default), and Rust engine (`ws_engine_create` + hardware capability probe + async FFmpeg/encoder probe).
2. App opens **Project Hub** displaying Recent Projects, All Projects, and Basic Templates (empty state offers clear "Create Your First Project" and "Open Existing Folder" actions).
3. User clicks **New Project**, chooses Project Name, Storage Location, Canvas Preset (`16:9` / `9:16` / `1:1`), and FPS (`30` / `60`).
4. App creates project folder structure (`project.json`, `Assets/`, `Cache/`, `Thumbnails/`, `Backups/`), records index entry in SQLite, opens **Studio Workspace** with default starter tracks (`Background Image`, `Spectrum Visualizer`, `Audio`).

#### Flow 2 — Import, Compose, Preview, & Scrub
1. User drags an MP3/WAV into **Assets** (or directly onto the Timeline). Audio is linked by path, decoded by `Symphonia`, analyzed on the fixed 120 Hz FFT grid, waveform peaks & beat markers appear, and Work Area initializes to the song duration.
2. User drops an Image/GIF/Video background onto a background track (video audio starts **muted** and **excluded from analysis mix**; end behavior defaults to **Loop**).
3. User adds/selects a **Visualizer** clip (Circle/Spectrum/Waveform) and/or drops a **Bass Pulse** / **Beat Flash** clip onto an **Effect** track above the background and visualizer but below **Text & Branding**.
4. Selecting an Effect clip highlights every affected track header/layer below it (or explicitly selected tracks in `Specific Track` mode).
5. User scrubs playhead (snapping to beat markers/clip edges) and toggles playback (`Space`). Rust evaluates deterministic state at each `time_us`, renders via `wgpu`, and swaps RGBA8 frames to WPF `WriteableBitmap`.

#### Flow 3 — Repeat Production: Duplicate Project → Guided Replace Project Audio
1. In Project Hub, user right-clicks a finished project → **Duplicate Project** (copies project folder config, preserves linked media paths, creates new UUID and SQLite entry).
2. In Studio Editor, user triggers **Replace Project Audio** (from Project menu or Assets panel) and selects a new song file.
3. App validates the new audio file via Symphonia and reads its duration.
4. If the new duration differs from the current Project Audio duration, a **Replace Project Audio Dialog** appears with:
   - **Option A (Default):** *Auto-adjust Full-track layers and Work Area to match new song length* — displays a concrete change summary listing exactly which `Full-track` clips will expand/contract, the old vs. new Work Area end timestamp, and confirms that all `Fixed Duration` / manually positioned clips, timed effects, intros, and outros remain untouched.
   - **Option B:** *Keep existing clip timings untouched* — replaces only the Project Audio source and recalculates waveform/beat/analysis data.
5. Operation runs inside a single atomic Undo transaction (`ReplaceProjectAudioCommand`). If decoding or analysis fails, the original project state and audio remain completely intact.

#### Flow 4 — Missing Media Detection & Validated Manual Relink
1. On project open (or file watcher check), any asset whose resolved path does not exist is flagged with a red/amber warning badge in **Assets**, a diagonal hatched warning overlay on affected timeline clips, and a non-blocking missing-media banner in Preview.
2. User clicks **Relink** on the asset → opens file picker filtered to matching media category.
3. App validates the candidate file (readable, matching type, decodable header/duration via Symphonia / `image` / `ffprobe`). If the duration is shorter than a clip's `sourceOutUs`, warns the user before applying.
4. Applying relink updates `assets[id].path` (undoable), preserves all clip settings/timing/effects, clears warning indicators, and triggers media cache refresh (and audio re-analysis if audio asset).

#### Flow 5 — MP4 1080p Export with Hardware Encoder Detection
1. User clicks **Export** in Top Bar. Export Dialog validates FFmpeg availability and checks for missing assets (blocking export with an inline "Relink Missing Media" action if any active asset is missing).
2. User selects Range (`Entire Project` / `Work Area`), Resolution (`720p` / `1080p` matching canvas aspect), FPS (`30` / `60`), Quality (`Standard` / `High` / `Custom` CRF or Bitrate), Audio Bitrate (`192` / `320` kbps), Encoder (detected hardware `NVENC` / `QSV` / `AMF` or `CPU libx264`), and Output Path. Estimated file size updates immediately.
3. User clicks **Start Export**. Dialog transitions to live progress view displaying preview thumbnail, active GPU/CPU encode backend, separate **Rendering Progress** and **Encoding Progress** bars, ETA, and **Cancel**.
4. If a hardware encoder fails at runtime, WaveStudio aborts cleanly, shows the exact FFmpeg error, and offers to retry with `libx264` CPU encoding preserving **identical** resolution, FPS, and quality settings (or auto-retries only if explicitly enabled in Settings).

#### Flow 6 — Autosave & Crash Recovery
1. On opening a project, app creates `.lock` with PID and UTC timestamp.
2. While dirty, every 30 seconds app atomically writes `project.autosave.json` without overwriting `project.json` or rotating `Backups/`.
3. On clean save (`Ctrl+S`), app atomically replaces `project.json`, rotates a timestamped backup into `Backups/`, and deletes `project.autosave.json`. On clean close, `.lock` is removed.
4. On next launch/open, if a stale `.lock` and/or newer `project.autosave.json` exist, a **Recover Unsaved Changes** dialog lets the user compare timestamps and choose *Recover Autosave*, *Open Last Saved*, or *Keep Both (Save Recovered as Copy)*.

---

## 2. Studio Workspace Specification & WPF Component Hierarchy

### 2.1 Application Navigation
- App launches directly into **Project Hub** (`ProjectHubView`).
- Clicking **← Hub** in the Studio Top Bar switches to Project Hub **without closing or discarding** the active project in memory (shows an "Active Project" resume pill in the Hub).
- Opening a *different* project while the active project has unsaved changes triggers a standard confirmation (`Save` / `Don't Save` / `Cancel`).
- Navigating between Hub and Editor preserves the Editor's scroll positions, zoom level, playhead, selection, and Undo/Redo history while the same project remains active.

### 2.2 Project Hub Specification
- **Header:** WaveStudio mark, global search input (`Search projects…`), Sort selector (`Last Modified`, `Name`, `Created`), View toggle (`Grid` / `List`), **New Project** primary button, **Open Folder…** secondary button, Settings gear (FFmpeg path, GPU/CPU adapter, CPU fallback policy, Theme).
- **Navigation Tabs:** `Recent Projects` | `All Projects` | `Templates`.
- **Active Project Resume Bar (when returning from Editor):** Compact bar with project name, unsaved indicator, and **Return to Editor** button.
- **Project Card / Row Metadata:** Thumbnail (`Thumbnails/project.png` or neutral placeholder), Name, Canvas badge (`16:9 • 60fps`), Last Modified (relative + tooltip absolute), truncated folder path (tooltip full path), Missing-media warning dot (if last known check flagged missing files).
- **Card Context Actions:** Open, Duplicate (copies project-local `Assets/` files into the new folder and keeps external `Absolute` linked paths intact), Rename (inline or dialog), Reveal in File Explorer, Save as Template (copies project-local `Assets/` into template folder; preserves external `Absolute` links), Delete (confirmation dialog offering *Remove from Project Hub only* vs. *Move project folder to Recycle Bin* — safe because duplicates/templates own copies of any relative `Assets/` files).
- **Templates Tab:** Bundled starter templates (e.g., *16:9 Night Spectrum*, *9:16 TikTok Pulse*, *1:1 Minimal Circle*) + user-saved templates. Creating from a template copies its configuration into a brand-new project folder—never mutating the template source.
- **States:** Loading skeleton shimmer (neutral flat pulse), Empty state (distinct copy for zero projects vs. zero search matches with "Clear Search"), Error banner (unreadable/corrupted `project.json` with "Open Folder" and "Restore from Backup…").

### 2.3 Four-Zone Studio Editor Layout

```text
┌─────────────────────────────────────────────────────────────────────────┐
│ Top Bar (40px): [← Hub] [MyTrack *] [File ▾] [↶][↷] │ 16:9 1080p 60fps │
│                 [Preview: 1/2 ▾] [● DX12: RTX 4060] [◐] [ Export ]      │
├───────────────┬─┬───────────────────────────────────┬─┬─────────────────┤
│ Assets/Layers │║│       Real-Time Preview Stage     │║│ Contextual      │
│ (280px def,   │║│   ┌───────────────────────────┐   │║│ Inspector       │
│  220–440px,   │║│   │  WriteableBitmap Surface  │   │║│ (320px def,     │
│  collapsible) │║│   │  + WPF Overlay Canvas     │   │║│  260–480px,     │
│ [Assets|Layer]│║│   └───────────────────────────┘   │║│  collapsible)   │
│               │║│  [⏮][▶][■][🔁] 01:12.450/03:28.0  │║│ Clip / Track /  │
│               │║│           [● Beat] [Fit (F) ▾]    │║│ Project Props   │
├───────────────┴─┴───────────────────────────────────┴─┴─────────────────┤
│ ════════════════════ Horizontal GridSplitter (4px) ════════════════════ │
├─────────────────────────────────────────────────────────────────────────┤
│ Timeline Toolbar (32px): [+ Track ▾] [Split][Dup][Del] [Snap ▾] [I][O] │
│                          [Fit] [Zoom ──●──]                             │
├──────────────┬──────────────────────────────────────────────────────────┤
│ Track Header │ Time & Beat Ruler  |  [=== Work Area ===]  |  ▼ Playhead│
│ (220px)      │ [Audio Waveforms + Beat Ticks + Optional Freq Energy]   │
│ [👁][🔇][🔒] │ [Clip Lanes: Move / Trim / Split / Drag-Drop / Badges]  │
└──────────────┴──────────────────────────────────────────────────────────┘
```

#### Exact WPF `Grid` Structure (`StudioWorkspaceView.xaml`)
- Root `Grid`:
  - `Row 0`: `Height="40"` — `TopBarControl`
  - `Row 1`: `Height="1*"` (`MinHeight="260"`) — Upper Studio `Grid`
    - `Col 0`: `Width="{Binding LeftPanelWidth, Mode=TwoWay}"` (`MinWidth="220"`, `MaxWidth="440"`, or `0` when collapsed) — `AssetsAndLayersPanel`
    - `Col 1`: `Width="4"` (collapsed when Col 0 collapsed) — vertical `GridSplitter` (`ResizeBehavior="PreviousAndNext"`)
    - `Col 2`: `Width="1*"` (`MinWidth="420"`) — `PreviewViewportControl`
    - `Col 3`: `Width="4"` (collapsed when Col 4 collapsed) — vertical `GridSplitter`
    - `Col 4`: `Width="{Binding RightPanelWidth, Mode=TwoWay}"` (`MinWidth="260"`, `MaxWidth="480"`, or `0` when collapsed) — `InspectorPanel`
  - `Row 2`: `Height="4"` — horizontal `GridSplitter` (`ResizeDirection="Rows"`)
  - `Row 3`: `Height="{Binding TimelineHeight, Mode=TwoWay}"` (`MinHeight="180"`, `MaxHeight` dynamically clamped to `55%` of window height) — `TimelineControl`
- Collapsed side panels show thin `24px` vertical edge-restore tabs (with panel icon + tooltip) or toggle buttons inside the Top Bar / Preview header so users can always reopen a collapsed panel with one click.

#### Zone 1 — Top Bar (40px)
- Left cluster: `← Hub` button, Project Name (editable rename on double-click) + dirty dot `*`, `File/Project` dropdown (`New Project`, `Open Project`, `Save`, `Save As Template`, `Project Settings`, `Replace Project Audio`, `Reset Workspace Layout`, `Reveal Folder`), `Undo` (`Ctrl+Z`) & `Redo` (`Ctrl+Y`) icon buttons whose tooltips show exact command label (e.g., *Undo: Trim Clip*).
- Center cluster: Canvas Badge (`16:9 • 1920×1080 • 60 FPS`, click opens Project Settings in Inspector).
- Right cluster: Preview Quality selector (`Full`, `1/2`, `1/4`), Render Backend status pill (`DX12 GPU: <Short Adapter>` with green dot or `CPU Fallback: WARP` with amber dot; click opens Hardware Info popover), Panel toggle icons (Assets, Inspector, Timeline), Theme toggle (Dark/Light), **Export** primary button.

#### Zone 2 — Assets & Layers Panel (Left, Collapsible)
- Segmented switcher: **Assets** | **Layers**.
- **Assets Tab:** `Import Media…` button, `Replace Project Audio` button, filter chips (`All`, `Audio`, `Image`, `GIF`, `Video`), search input, list/thumbnail rows showing asset icon/thumb, filename, duration/dimensions, usage count, missing-media warning icon, drag-to-timeline source, context menu (`Add to Timeline`, `Replace Project Audio` [audio only], `Relink…`, `Reveal in Explorer`, `Remove Unused`).
- **Layers Tab:** Vertical Z-order stack (top layer rendered on top) synchronized with Timeline tracks. Each row shows track color stripe, type icon, name, `Visibility`, `Mute` (audio/video), `Lock`, drag handle to reorder Z-order, and an accent left indicator bar whenever the currently selected Effect clip targets that layer.

#### Zone 3 — Real-Time Preview Stage (Center)
- Outer neutral matte surface (`Surface.CanvasStage`) framing the centered letterboxed/pillarboxed canvas with a crisp 1px border (and optional subtle checkerboard behind transparent areas).
- **Rendering Layer:** `WriteableBitmapPreviewSurface` implementing `IPreviewSurface` (receives double-buffered RGBA8 frame swap).
- **WPF Overlay Canvas (above preview, zero airspace clipping):**
  - Selected clip interactive bounding box (corner scale handles, center position drag handle, optional rotation deferred to post-MVP).
  - Center & rule-of-thirds snap guides shown dynamically while dragging.
  - Aspect-ratio crop/frame boundary & subtle missing-media warning banner with quick **Relink** button.
  - When an Effect clip is selected: compact top-left pill badge summarizing target scope (e.g., `Bass Pulse → 3 layers below` or `Beat Flash → 1 specific track`).
- **Bottom Transport Bar (36px):** `Go to Start (Home)`, `Play/Pause (Space)`, `Stop`, `Loop Work Area` toggle, monospace tabular timecode (`00:00.000 / 00:00.000`), live beat-flash indicator LED, Preview Zoom selector (`Fit`, `50%`, `100%`, `200%`), `Fit (F)` button.

#### Zone 4 — Contextual Inspector (Right, Collapsible)
Displays a clear header naming the selection context (`Clip`, `Track`, or `Project Settings`) and collapsible property sections. Shows a clean empty state (*"Select a clip or track to inspect properties"*, with a quick button to view *Project Settings*) when nothing is selected.

| Selection Type | Inspector Sections & Exact MVP Properties |
|---|---|
| **Image Clip** | **Transform:** Position (X, Y normalized 0–1), Scale (%), Fit Mode (`Cover` / `Contain` / `Stretch` / `Custom`), Opacity (%). **Crop:** Top, Right, Bottom, Left (%). **Timing:** Behavior (`Fixed Duration` / `Full-track`), Start, End, Duration (read/write numeric). |
| **GIF Clip** | **Transform & Crop:** Same as Image. **Playback:** Speed (`0.25×`–`4.0×`), End Behavior (`Loop` default / `Hold Last Frame` / `Stop/Hide`). **Timing:** `Fixed Duration` / `Full-track`, Start, End, Duration. |
| **Video Clip** | **Transform & Crop:** Same as Image. **Playback:** Speed (`0.25×`–`4.0×`), End Behavior (`Loop` default / `Hold Last Frame` / `Stop/Hide`). **Audio:** Enable Video Audio toggle (default `OFF`), Volume (`0%`–`200%`, default `100%`), Include in Project Audio Analysis Mix toggle (default `OFF`, disabled if audio disabled). **Timing:** `Fixed Duration` / `Full-track`, Start, End, Duration. |
| **Visualizer Clip** | **Style & Geometry:** Style (`Circle` / `Spectrum` / `Waveform`), Size, Position (X, Y), Style-specific params (Circle: Radius, Bar Count, Bar Thickness, Mirror; Spectrum: Bar Count, Bar Gap, Corner Radius, Baseline; Waveform: Line Thickness, Amplitude, Mirrored). **Appearance:** Primary Color, Secondary Color, Opacity. **Audio Reactivity:** Audio Source (default `Project Audio`), Frequency Band (`Bass` / `Mid` / `Treble` / `Full Spectrum`), Frequency Range (`Hz Min`–`Hz Max`), Sensitivity, Smoothing, Intensity. **Timing:** `Fixed Duration` / `Full-track`, Start, End, Duration. |
| **Effect: Bass Pulse** | **Targeting:** Mode (`All Below` default / `Specific Track`), Track checklist (only tracks below this Effect track in MVP), affected-layer summary count. **Audio Reactivity:** Audio Source (default `Project Audio`), Frequency Band (`Bass` default / `Mid` / `Treble` / `Full Spectrum`), Sensitivity, Intensity, Minimum Scale (`1.00×` default), Maximum Scale (`1.08×` default), Attack (`ms`), Release (`ms`), Smoothing (`0–1`). **Live Preview:** Real-time mini response meter bar showing current pulse scale. **Timing:** `Fixed Duration` / `Full-track`, Start, End, Duration. |
| **Effect: Beat Flash** | **Targeting:** Mode (`All Below` default / `Specific Track`), Track checklist, affected-layer summary count. **Beat Reactivity:** Audio Source (default `Project Audio`), Beat Detection Sensitivity, Flash Duration (`ms`), Flash Intensity (`0–100%`), Fade Out (`ms` + Linear/EaseOut), Color, Blend Mode (`Add` default / `Screen` / `Normal`). **Live Preview:** Beat trigger pulse indicator. **Timing:** `Fixed Duration` / `Full-track`, Start, End, Duration. |
| **Text & Branding Clip** | **Content:** Multi-line UTF-8 text box. **Typography:** Font Family (installed Windows fonts + project fonts), Font Size (`px` normalized to 1080p reference height), Font Weight (`Regular` / `Medium` / `SemiBold` / `Bold`), Alignment (`Left` / `Center` / `Right`). **Appearance:** Color, Opacity. **Transform:** Position (X, Y), Scale. **Timing:** `Fixed Duration` / `Full-track`, Start, End, Duration. |
| **Track Selected** | Track Name, Track Type (read-only), Visibility, Lock, Mute (if Audio/Video), Z-Order index (Move Up / Down), Default Note/Color. |
| **Project Settings** | Project Name, Canvas Preset (`16:9` 1920×1080 / `9:16` 1080×1920 / `1:1` 1080×1080), FPS (`30` / `60`), Primary Audio Asset (display + **Replace Project Audio…** button), Work Area In/Out, Aspect-change preservation hint. |

#### Zone 5 — Multi-Track Timeline (Bottom, Vertically Resizable)
- **Timeline Toolbar (32px):** `+ Add Track ▾` (Audio, Image, GIF, Video, Visualizer, Effect, Text & Branding), `Split` (at playhead), `Duplicate` (`Ctrl+D`), `Delete` (`Delete`), `Snap ▾` (master toggle + Playhead / Clip Boundaries / Beat Markers), `Set Work Area In` / `Set Work Area Out`, `Fit Timeline`, Zoom Slider (`10%`–`1000%`, also `Ctrl+MouseWheel`).
- **Track Header Column (220px fixed width):** Track type icon, 3px semantic color stripe, editable name (double-click), Visibility (eye), Mute (speaker, shown on Audio & Video tracks), Lock (padlock), drag grip for Z-order reordering, affected-by-selected-effect highlight bar.
- **Timeline Canvas (Custom WPF virtualized drawing surface using `DrawingContext` / `DrawingVisual` for smooth 60 FPS panning/zooming):**
  - Top **Time & Beat Ruler (28px):** Tick marks adaptive to zoom level (`ms`, `s`, `MM:SS`), draggable **Work Area** bar with left/right handle brackets, subtle beat ticks along bottom edge of ruler, draggable **Playhead** handle with full-height hairline cursor.
  - **Audio Track Lanes (64px default height):** Min/max waveform envelope rendered from cached peak pyramid matching zoom level, vertical translucent beat marker lines (togglable), optional compact Bass/Mid/Treble energy strip toggle for easy drop alignment.
  - **Visual/Effect/Text Track Lanes (40px default height):** Colored rounded-xs (`2px`) clip blocks displaying label, thumbnail strip (image/video), trim handles on left/right edges (6px hit zone, `SizeWE` cursor), subtle timing badge (`FULL`, `LOOP`, `MUTED`, `OFF`), missing-media diagonal hatching, and active selection border (`Timeline.ClipSelectedBorder`).
  - **Direct Manipulation:** Drag-and-drop asset import onto compatible lane (auto-creating track if dropped on empty space below lanes), move horizontally along lane, trim start/end, split at playhead, right-click context menu (`Split at Playhead`, `Duplicate`, `Toggle Enable`, `Toggle Timing: Fixed / Full-track`, `Delete`, `Show in Assets`).
  - **Drag Feedback:** Vertical snap guide lines appear when snapping to Playhead, neighboring clip edges, or Beat Markers, with a small tooltip readout showing exact snapped timestamp (`01:14.230 • Beat`).

### 2.4 WPF Visual Tree & Custom Controls

```text
MainWindow (Window — custom chrome optional; standard Windows titlebar with dark DWM attribute for MVP)
└── RootContentHost (ContentControl bound to ActiveShellViewModel)
    ├── ProjectHubView
    │   ├── HubHeaderBar (Search, Sort, ViewToggle, New, Open, Settings)
    │   ├── ActiveProjectBanner (visible when returning from Editor)
    │   ├── HubTabBar (Recent | All | Templates)
    │   └── ProjectItemsHost (WrapPanel Cards / DataGrid ListView)
    └── StudioWorkspaceView
        ├── TopBarControl
        ├── UpperWorkspaceGrid (with native vertical GridSplitters)
        │   ├── AssetsAndLayersPanel
        │   │   ├── AssetsBrowserView
        │   │   └── LayersStackView
        │   ├── PreviewViewportControl
        │   │   ├── PreviewSurfaceHost (WriteableBitmapPreviewSurface : IPreviewSurface)
        │   │   ├── PreviewOverlayCanvas (handles, snap guides, Effect badge, missing-media banner)
        │   │   └── TransportBarControl
        │   └── InspectorPanel (DataTemplateSelector → per-type Inspector Views)
        ├── HorizontalGridSplitter
        └── TimelineControl
            ├── TimelineToolbar
            ├── TrackHeadersScrollViewer (synced vertically with lanes)
            └── TimelineCanvasScrollViewer
                ├── TimelineRulerControl (Time ticks, Work Area, Beat markers)
                ├── WaveformTrackRenderer (cached peak pyramid + energy strip)
                ├── ClipLaneHost (virtualized DrawingVisual/ItemsControl)
                └── PlayheadOverlay
└── DialogOverlayHost (Modal dialogs: New Project, Replace Audio, Relink Media, Export, Settings, Recovery, Confirm Delete)
└── ToastNotificationHost (Non-blocking Info/Success/Warning/Error toasts)
```

Reusable custom controls in `WaveStudio.App/Controls/`:
- `PreviewViewportControl`
- `TimelineControl` & `WaveformTrackRenderer`
- `ScrubbableNumberBox` (click-drag horizontal scrubbing + double-click direct numeric typing + Shift for fine 0.1× precision + unit suffix `px`, `%`, `ms`, `Hz`, `dB`)
- `AudioMeterControl` (lightweight `DrawingVisual` peak/RMS bar for Bass Pulse & live beat LED)
- `ColorSwatchPicker` (hex input + HSV/RGB popover)
- `PanelHeaderControl` (title, optional badge, collapse button)

### 2.5 Workspace Layout Persistence & Docking Boundary
- Workspace state (left width, right width, timeline height, left collapsed, right collapsed, timeline collapsed, active left tab, active theme, window bounds/maximized) is stored in SQLite (`workspace_layouts` + `app_preferences`)—**never** inside `project.json`.
- Layout auto-saves debounced (`500 ms`) after resize/collapse/close and restores when reopening the Editor.
- `Ctrl+Shift+R` executes **Reset Workspace Layout**, restoring default zone sizes (`Left 280px`, `Right 320px`, `Timeline 280px`, all expanded) clamped safely to the current display size.

| Feature | MVP (Native WPF `GridSplitter`) | Post-MVP (Optional Docking Upgrade) |
|---|---|---|
| Resize 4 main workspace zones | Yes — native `GridSplitter` | Yes |
| Collapse / expand Assets & Inspector | Yes — animated toggle + thin restore tab | Yes |
| Persist layout independently of project | Yes — SQLite `workspace_layouts` | Yes — serialized layout tree |
| Reset Workspace Layout (`Ctrl+Shift+R`) | Yes | Yes |
| Floating / tear-off panels | **No (deferred)** | Yes — multi-window panel detach |
| Multi-monitor Preview pop-out | **No (deferred)** | Yes — dedicated fullscreen monitor output |
| Arbitrary tab drag-rearrangement | **No (deferred)** | Yes |
| Third-party docking dependency | **None** | Evaluate only if multi-monitor demand justifies it |

---

## 3. Design System — Dark & Light Semantic Tokens & Component Rules

All UI elements must consume `DynamicResource` semantic tokens loaded from `Tokens.Dark.xaml` (default) or `Tokens.Light.xaml`. Switching themes swaps the merged `ResourceDictionary` instantly with zero restart.

### 3.1 Color Token Table

| Semantic Token Key | Dark Theme (Default) | Light Theme | Usage |
|---|---|---|---|
| `Surface.Window` | `#121316` | `#F3F4F6` | Outer window background / chrome gaps |
| `Surface.Panel` | `#1A1C21` | `#FFFFFF` | Assets, Layers, Inspector, Track Headers |
| `Surface.PanelElevated` | `#22252C` | `#F9FAFB` | Top bar, toolbars, popovers, dialogs, cards |
| `Surface.CanvasStage` | `#0D0E11` | `#E5E7EB` | Matte backdrop behind Preview canvas |
| `Surface.TimelineLane` | `#16181D` | `#FAFAFB` | Primary timeline lane row |
| `Surface.TimelineLaneAlt` | `#191C22` | `#F3F4F6` | Alternating timeline lane row |
| `Surface.Input` | `#111317` | `#FFFFFF` | Text boxes, numeric boxes, dropdown fields |
| `Surface.OverlayScrim` | `#B3000000` | `#66111827` | Modal backdrop scrim (selective subtle blur where supported) |
| `Border.Subtle` | `#262930` | `#E5E7EB` | 1px structural dividers & panel borders |
| `Border.Default` | `#343944` | `#D1D5DB` | Input borders, secondary button borders |
| `Border.Focus` | `#3B82F6` | `#2563EB` | Active focus rings & active input border |
| `Border.Splitter` | `#1F2228` | `#D1D5DB` | `GridSplitter` resting line (highlights to `Accent.Primary` on hover/drag) |
| `Text.Primary` | `#EAECEF` | `#111827` | Primary labels, headings, active controls |
| `Text.Secondary` | `#9CA3AF` | `#4B5563` | Field labels, metadata, inactive icons |
| `Text.Muted` | `#6B7280` | `#6B7280` | Placeholders, disabled text, minor ruler ticks |
| `Text.OnAccent` | `#FFFFFF` | `#FFFFFF` | Text/icons over primary accent buttons |
| `Accent.Primary` | `#3B82F6` | `#2563EB` | Single restrained studio accent (CTA, active tab, selected clip outline) |
| `Accent.Hover` | `#60A5FA` | `#1D4ED8` | Primary accent hover |
| `Accent.Pressed` | `#2563EB` | `#1E40AF` | Primary accent pressed |
| `Accent.SubtleFill` | `#263B82F6` | `#1A2563EB` | Active item background tint |
| `Status.Success` | `#22C55E` | `#16A34A` | GPU active indicator, export completed, valid relink |
| `Status.Warning` | `#F59E0B` | `#D97706` | CPU fallback notice, autosave recovery, duration mismatch |
| `Status.Error` | `#EF4444` | `#DC2626` | Missing media, invalid input, export/FFmpeg error |
| `Status.Info` | `#38BDF8` | `#0284C7` | Informational banners & sync notices |
| `Track.Audio` | `#0EA5A4` | `#0F766E` | Audio track stripe & clip base |
| `Track.Image` | `#64748B` | `#475569` | Image background track stripe & clip base |
| `Track.Gif` | `#8B5CF6` | `#7C3AED` | GIF background track stripe & clip base |
| `Track.Video` | `#3B82F6` | `#2563EB` | Video background track stripe & clip base |
| `Track.Visualizer` | `#EC4899` | `#DB2777` | Visualizer track stripe & clip base |
| `Track.Effect` | `#F59E0B` | `#D97706` | Adjustment-layer Effect track stripe & clip base |
| `Track.Text` | `#10B981` | `#059669` | Text & Branding track stripe & clip base |
| `Timeline.WaveformFill` | `#662DD4BF` | `#660D9488` | Audio waveform fill envelope |
| `Timeline.BeatMarker` | `#99F59E0B` | `#B3B45309` | Beat tick & lane alignment lines |
| `Timeline.Playhead` | `#EF4444` | `#DC2626` | Playhead indicator & hairline cursor |
| `Timeline.WorkArea` | `#333B82F6` | `#262563EB` | Active Work Area ruler highlight band |
| `Timeline.ClipSelectedBorder` | `#FFFFFF` | `#111827` | High-contrast selected clip border (paired with `Accent.Primary` outer glow/1px) |
| `Timeline.EffectTargetHighlight` | `#F59E0B` | `#D97706` | Affected-layer bar when an Effect clip is selected |

### 3.2 Typography Scale

| Token | Font Family | Size | Weight | Line Height | Usage |
|---|---|---|---|---|---|
| `Type.Display` | `Segoe UI Variable Display, Segoe UI` | 20px | SemiBold | 28px | Project Hub title, major modal titles |
| `Type.Heading` | `Segoe UI Variable Text, Segoe UI` | 15px | SemiBold | 22px | Dialog titles, empty-state titles |
| `Type.Section` | `Segoe UI Variable Text, Segoe UI` | 11px | SemiBold | 16px | Uppercase inspector/panel section headers (letter-spacing `+0.04em`) |
| `Type.Body` | `Segoe UI Variable Text, Segoe UI` | 13px | Regular | 18px | Menus, list items, body copy, buttons |
| `Type.Label` | `Segoe UI Variable Text, Segoe UI` | 12px | Regular | 16px | Inspector field labels, track names, badges |
| `Type.Caption` | `Segoe UI Variable Text, Segoe UI` | 11px | Regular | 14px | Tooltips, metadata, hints, timeline clip subtext |
| `Type.MonoTimecode` | `Cascadia Mono, Consolas` (Tabular) | 12px | Medium | 16px | Transport timecode, Export ETA, FPS badges |
| `Type.MonoSmall` | `Cascadia Mono, Consolas` (Tabular) | 11px | Regular | 14px | Numeric boxes, ruler ticks, Hz/dB/bitrate values |

### 3.3 Spacing, Borders, Radius, & Motion Rules
- **4px Base Spacing Scale:** `Space.1 = 4`, `Space.2 = 8`, `Space.3 = 12`, `Space.4 = 16`, `Space.5 = 20`, `Space.6 = 24`.
- **Border Weight:** Strictly `1px` (`BorderThickness="1"`) for structural dividers, inputs, and buttons. No thick outlines except 2px selected-clip border in timeline.
- **Corner Radius (Sharp Creative-Studio Geometry):**
  - `Radius.None = 0` — Docked panels, splitters, preview frame, timeline tracks.
  - `Radius.XS = 2px` — Timeline clips, badges, scrollbar thumbs, color swatches.
  - `Radius.SM = 4px` — Buttons, text/numeric inputs, combo boxes, context menu items.
  - `Radius.MD = 6px` — Dialogs, popovers, Project Hub cards.
- **Explicit Bans:** No pill buttons, no oversized rounded cards (`>= 12px`), no decorative gradients, no heavy drop shadows, no gratuitous glassmorphism (subtle backdrop translucency only on modal scrims/popovers where it improves visual hierarchy).
- **Subtle Transitions:** `120–160 ms` `CubicEase` (`EaseOut`) for panel expand/collapse, hover fills, and selection highlights; automatically disabled when `SystemParameters.ClientAreaAnimation` is `false`.

### 3.4 Icon System
- Monochrome geometric vector icons (`PathGeometry` in `Icons.xaml`), pixel-snapped on `16×16` (toolbar, track headers, inspector) and `20×20` (top bar, Hub) viewboxes, bound to `Text.Primary` / `Text.Secondary` (or semantic status brush). Zero mixed raster icons or emojis.

### 3.5 Core Reusable Component Specs
- **Buttons:**
  - `Primary`: `Accent.Primary` fill, `Text.OnAccent` text (used sparingly: `Export`, `Create Project`, `Start Export`, `Apply`).
  - `Secondary`: `Surface.PanelElevated` fill, `Border.Default` 1px, `Text.Primary`.
  - `Ghost`: Transparent resting, `Border.Subtle` fill on hover (Top Bar & toolbars).
  - `Danger`: `Status.Error` fill or outline for destructive confirmations (`Delete Project`, `Cancel Export`).
  - `Icon` / `Toggle`: Fixed `28×28` (toolbars/transport) or `24×24` (track headers); active toggle uses `Accent.SubtleFill` + `Accent.Primary` icon.
  - All variants define `Default`, `Hover`, `Pressed`, `Disabled` (`Opacity 0.45`), and keyboard `FocusVisualStyle` (`1px` `Border.Focus` with `2px` offset).
- **Inputs:** `ScrubbableNumberBox`, `Slider` (4px track, 12px crisp handle + aligned numeric box), `ComboBox` (flat theme-matched dropdown popup), `ToggleSwitch` (compact `32×18` studio switch), `CheckBox`, `SearchBox` (with inline clear `×`), `ColorSwatchPicker` (swatch + hex box + popover).
- **Dialogs & Popovers (Complete MVP List):**
  1. `NewProjectDialog` (Name, Location, Canvas Preset, FPS — `Enter` confirms, `Escape` cancels).
  2. `ConfirmDeleteProjectDialog` (Remove from Hub vs. Move folder to Recycle Bin).
  3. `ReplaceAudioDialog` (Option A summary with affected `Full-track` clips vs. Option B audio-only).
  4. `RelinkMediaDialog` (Missing asset info, file browser, live validation status, duration warning).
  5. `ExportDialog` (Configuration phase → Live dual-progress/ETA/Cancel phase → Complete/Error summary with Open File / Reveal in Explorer).
  6. `SettingsDialog` (Theme, FFmpeg custom path + Validate button, GPU/CPU render adapter override, CPU encoder fallback policy, Autosave interval).
  7. `CrashRecoveryDialog` (Recover Autosave / Open Last Saved / Save Recovered as Copy).
  8. `SaveAsTemplateDialog` (Template name, description, thumbnail preview).
  9. `UnsavedChangesDialog` (Save / Don't Save / Cancel).
  10. `HardwareInfoPopover` (Click Render Backend pill in Top Bar).
- **System States (Every Major View):** Explicit **Loading** (non-blocking progress bar/indicator), **Empty** (clear explanation + primary action), **Error** (cause + actionable fix button), and **Success** (brief toast notification or status confirmation).

---

## 4. Responsive Layout Behavior & Keyboard Shortcut Architecture

### 4.1 Resolution Breakpoints & Minimum Sizes
Window minimum supported size: **`1024×680`** (DIPs, DPI-aware `PerMonitorV2`).

| Window Width Class | Default Left (`Assets/Layers`) | Default Right (`Inspector`) | Default Bottom (`Timeline`) | Adaptive Behavior |
|---|---|---|---|---|
| **Desktop (`>= 1600px`, incl. `1920×1080`)** | `280px` (open) | `320px` (open) | `280px` | Full text labels in Top Bar and Timeline Toolbar; generous Preview Stage (`>= 980px`). |
| **Laptop (`1280px–1599px`, incl. `1280×720`)** | `240px` (open) | `280px` (open) | `230px` (`210px` if height `< 760px`) | Compact spacing in Top Bar (collapse secondary label text on Preview Quality/Backend pills to concise tokens with tooltips). Preview remains `>= 500px` wide. |
| **Compact (`1024px–1279px`)** | Auto-collapsed (`0px` + restore strip) below `1180px` | `260px` (open) | `200px` | Protects Preview minimum width (`420px`). Opening Assets while window `< 1180px` automatically collapses Inspector (and vice versa) so Preview is never crushed. |

Restoring the window above `1280px` remembers whether panels were collapsed by the user explicitly vs. auto-collapsed due to narrow width.

### 4.2 MVP Keyboard Shortcut Map

| Shortcut | Action ID | Scope | Behavior |
|---|---|---|---|
| `Ctrl + N` | `Project.New` | Global | Opens New Project dialog. |
| `Ctrl + O` | `Project.Open` | Global | Opens Project folder picker (checks unsaved changes first). |
| `Ctrl + S` | `Project.Save` | Global | Commits any focused Inspector field, then saves `project.json` atomically. |
| `Ctrl + Z` | `Edit.Undo` | Editor | Undoes last command in `CommandHistory`. (Routed natively to `TextBox` when typing text.) |
| `Ctrl + Y` | `Edit.Redo` | Editor | Redoes last undone command. (Routed natively to `TextBox` when typing text.) |
| `Space` | `Transport.PlayPause` | Editor | Toggles playback. Suppressed when text input or modal button has focus. |
| `Delete` | `Timeline.DeleteClip` | Editor / Timeline | Deletes selected clip(s). Suppressed when typing in text inputs. |
| `Ctrl + D` | `Timeline.DuplicateClip` | Editor / Timeline | Duplicates selected clip immediately after its `endUs` on the same lane if space fits without overlap; otherwise places it on a new matching track directly above at the same `startUs`. |
| `Ctrl + Mouse Wheel` | `Timeline.Zoom` | Timeline | Zooms timeline horizontally anchored at mouse cursor timestamp. |
| `Home` | `Transport.GoToStart` | Editor | Moves playhead to `00:00.000` (or Work Area start if Shift held in future). Suppressed in text inputs. |
| `F` | `Preview.FitCanvas` | Editor / Preview | Resets Preview zoom/pan to Fit Canvas. Suppressed in text inputs. |
| `Ctrl + Shift + R` | `Workspace.ResetLayout` | Editor | Resets all panel sizes and visibility to resolution-appropriate defaults. |

### 4.3 Text-Input Focus Guard & Extensible `ShortcutRegistry`
- **`KeyboardShortcutService`** attaches to `MainWindow.PreviewKeyDown` and `TimelineControl.PreviewMouseWheel`.
- **Focus guard rule:**
  - If a modal dialog is open: block all Editor/Timeline/Preview shortcuts; allow only dialog navigation (`Enter`, `Escape`, `Tab`).
  - If `Keyboard.FocusedElement` is `TextBoxBase`, `PasswordBox`, or an editable `ComboBox`: suppress `Space`, `Delete`, `Home`, `F`, `Ctrl+D`; route `Ctrl+Z` / `Ctrl+Y` to the text control's native undo buffer; allow `Ctrl+S` (explicitly committing the field's binding source first).
- **Extensible Registry (`IShortcutRegistry`):** Maps string `ActionId` → `ShortcutBinding { KeyGesture, Scope, AllowInTextInput, IsUserCustomizable }` backed by JSON overrides in SQLite `app_preferences` so user-customizable keybindings and future shortcuts (e.g., `S` for Split, `I`/`O` for Work Area) require zero XAML rewrites post-MVP.

---

## 5. C# Application Architecture (.NET 10 LTS, WPF, MVVM)

### 5.1 Solution Structure (`src/`)

```text
WaveStudio.sln
├── src/WaveStudio.Core/                (net10.0 — zero WPF/OS UI dependencies)
│   ├── Models/                         (Project, Canvas, Track, Clip, Asset, Effect, Visualizer, Modulation)
│   ├── Serialization/                  (project.json System.Text.Json DTOs, schema validator)
│   ├── Migrations/                     (IProjectMigration, ProjectMigrator v1→vN)
│   ├── Commands/                       (IUndoableCommand, CommandHistory, composite commands)
│   ├── Export/                         (ExportSettings, ResolutionCalculator, FileSizeEstimator)
│   ├── Media/                          (AssetPathResolver, MediaTypeClassifier)
│   ├── Shortcuts/                      (IShortcutRegistry, ShortcutBinding, DefaultShortcuts)
│   └── Common/                         (Result<T>, AppError, TimeUs helpers)
├── src/WaveStudio.Storage/             (net10.0)
│   ├── Sqlite/                         (SqliteDatabase, SchemaBootstrapper, ProjectIndexRepo, TemplateRepo, PreferencesRepo, WorkspaceLayoutRepo)
│   └── Persistence/                    (AtomicProjectSaver, BackupRotator, AutosaveCoordinator, LockFileGuard)
├── src/WaveStudio.Engine.Interop/      (net10.0)
│   ├── NativeMethods.cs                ([LibraryImport("wavestudio_engine")] bindings)
│   ├── NativeStructs.cs                (StructLayout Sequential ABI v1 structs)
│   ├── SafeHandles.cs                  (EngineSafeHandle, ExportJobSafeHandle)
│   ├── IEngineBridge.cs                (Testable abstraction over native engine)
│   ├── NativeEngineBridge.cs           (Production implementation + error translation)
│   └── PreviewFramePool.cs             (C#-owned double-buffered unmanaged RGBA8 pool)
├── src/WaveStudio.ViewModels/          (net10.0 — unit-testable without WPF Dispatcher)
│   ├── MainWindowViewModel.cs
│   ├── ProjectHubViewModel.cs
│   ├── StudioWorkspaceViewModel.cs
│   ├── AssetsPanelViewModel.cs
│   ├── LayersPanelViewModel.cs
│   ├── PreviewViewModel.cs
│   ├── TimelineViewModel.cs
│   ├── InspectorViewModel.cs
│   └── Dialogs/                        (NewProject, ReplaceAudio, RelinkMedia, Export, Settings, Recovery)
├── src/WaveStudio.App/                 (net10.0-windows, UseWPF=true)
│   ├── App.xaml / App.xaml.cs          (DI container, Serilog init, native log callback wiring)
│   ├── Themes/                         (Tokens.Dark.xaml, Tokens.Light.xaml, Icons.xaml, Controls.xaml)
│   ├── Views/                          (ProjectHubView, StudioWorkspaceView, Dialogs/*)
│   ├── Controls/                       (PreviewViewportControl, TimelineControl, ScrubbableNumberBox, etc.)
│   └── Services/                       (IPreviewSurface, WriteableBitmapPreviewSurface, PreviewRenderLoop, KeyboardShortcutService, FileDialogService, DispatcherService)
└── tests/WaveStudio.Tests/             (net10.0, xUnit)
```

### 5.2 Minimal Dependency Justification Table

| Package | Project | Justification |
|---|---|---|
| `Microsoft.Data.Sqlite` | `WaveStudio.Storage` | Official, lightweight SQLite driver required for local app database. |
| `Serilog` + `Serilog.Sinks.File` | `WaveStudio.App` | Mandated structured logging framework with rolling file output. |
| `Microsoft.Extensions.DependencyInjection` | `WaveStudio.App` | Lightweight official DI container for clean MVVM wiring and testability. |
| `CommunityToolkit.Mvvm` | `WaveStudio.ViewModels` | Official Microsoft MVVM helper (`[ObservableProperty]`, `[RelayCommand]`, source generators); eliminates boilerplate with zero UI control lock-in. |
| `xunit` + `Microsoft.NET.Test.Sdk` | `WaveStudio.Tests` | Mandated automated unit testing framework. |

**Explicitly excluded in MVP:** Third-party WPF UI kits (MahApps, HandyControl, WPF-UI), docking libraries (AvalonDock), and SkiaSharp/DirectX C# wrappers.

### 5.3 C# Threading Model
- **WPF UI / Dispatcher Thread:** Owns Views, ViewModels, `CommandHistory`, `WriteableBitmap` back-buffer copy + `AddDirtyRect`, keyboard/mouse input. **Never** calls blocking FFI rendering, FFmpeg probing, or heavy disk IO synchronously.
- **Dedicated Preview Render Worker Thread (single thread):** Owns the `Back` unmanaged buffer, polls latest requested `(project_revision, time_us, preview_width, preview_height)`, calls `ws_preview_render_frame`, signals `PreviewFramePool.SwapBuffers()`, and schedules a single coalesced `Dispatcher.BeginInvoke(Render)` frame presentation (drops intermediate frames automatically if UI is busy).
- **Background Task Pool:** SQLite queries, atomic project saves, autosave timer ticks, `project.json` snapshot serialization, audio analysis summary fetches, encoder probing, and export progress polling (`100 ms` interval).
- **Snapshot Versioning:** Every Undo/Redo or property edit increments a monotonic `uint64 projectRevision`. Edits debounce-push JSON snapshots to Rust (`~30 ms` coalescing during continuous slider dragging, immediate on mouse-up / structural edits).

---

## 6. Rust Native Engine Architecture & Crate Responsibilities

### 6.1 Cargo Workspace (`native/`)

```text
native/Cargo.toml (workspace)
├── crates/wavestudio-core/      (pure types, TimeUs, IR, math, deterministic eval, errors)
├── crates/wavestudio-audio/     (Symphonia, resampler, FFT, beat detect, peaks, CPAL, Mixer)
├── crates/wavestudio-media/     (FFmpeg locator, image/GIF decoder, video pipe + ring cache)
├── crates/wavestudio-render/    (wgpu DX12/WARP, WGSL shaders, cosmic-text, compositor, readback)
├── crates/wavestudio-export/    (offline stepper, chunked M4A audio pre-encode, ffmpeg encode, encoder probe)
└── crates/wavestudio-ffi/       (cdylib -> wavestudio_engine.dll, C ABI v1, catch_unwind)
```

### 6.2 Architecture Diagram

```mermaid
flowchart TB
    subgraph CS["C# / .NET 10 WPF Application"]
        UI["WaveStudio.App (WPF + XAML, Design System, Overlays)"]
        VM["WaveStudio.ViewModels (MVVM, Selection, Dialogs)"]
        CORE_CS["WaveStudio.Core (JSON v1, Migrations, Undo/Redo, Shortcuts)"]
        STORE["WaveStudio.Storage (SQLite, Atomic Save, Autosave, Backups)"]
        INTEROP["WaveStudio.Engine.Interop (LibraryImport, SafeHandles, PreviewFramePool)"]
        UI --> VM
        VM --> CORE_CS
        VM --> STORE
        VM --> INTEROP
    end

    FFI["Versioned C ABI v1 (wavestudio_engine.dll)"]
    INTEROP <-->|"Opaque handles, JSON snapshots, C#-owned RGBA8 buffers"| FFI

    subgraph RS["Rust Native Engine"]
        W_FFI["wavestudio-ffi (catch_unwind, error slot, log callback)"]
        W_CORE["wavestudio-core (TimeUs, IR, canvas math, clip evaluator)"]
        W_AUDIO["wavestudio-audio (Symphonia, rustfft, beat detect, CPAL, Mixer)"]
        W_MEDIA["wavestudio-media (image/GIF, FFmpeg locator, video ring cache)"]
        W_RENDER["wavestudio-render (wgpu DX12/WARP, WGSL, cosmic-text compositor)"]
        W_EXPORT["wavestudio-export (frame stepper, M4A audio pre-encode, encoder probe)"]
        FFI --- W_FFI
        W_FFI --> W_CORE
        W_FFI --> W_AUDIO
        W_FFI --> W_MEDIA
        W_FFI --> W_RENDER
        W_FFI --> W_EXPORT
        W_RENDER --> W_CORE
        W_RENDER --> W_AUDIO
        W_RENDER --> W_MEDIA
        W_EXPORT --> W_RENDER
        W_EXPORT --> W_AUDIO
        W_EXPORT --> W_MEDIA
    end

    OS_GPU["GPU (DirectX 12) / WARP Software Fallback"]
    OS_AUD["Windows Audio Output (CPAL / WASAPI)"]
    OS_FF["Managed ffmpeg.exe / ffprobe.exe (Child Process Pipes)"]

    W_RENDER <--> OS_GPU
    W_AUDIO <--> OS_AUD
    W_MEDIA <--> OS_FF
    W_EXPORT <--> OS_FF
```

### 6.3 Key Rust Crate Responsibilities & Crates Used
- **`wavestudio-core`:** `serde`, `serde_json`, `thiserror`. Defines `type TimeUs = i64;`, normalized canvas transforms, aspect-ratio conversion helpers, `EngineProjectState`, clip active/source-time evaluation functions, and unified modulation evaluation structs.
- **`wavestudio-audio`:** `symphonia` (MP3, WAV, FLAC, OGG, AAC/M4A), `rustfft` (Hann-windowed 2048 FFT), `cpal` (WASAPI live output), `ringbuf` (lock-free audio callback FIFO). Owns chunked 4-second canonical 48 kHz stereo `pcm16` disk-backed decoding, bounded LRU in-memory chunk & analysis page caches, incremental overlap-preserving 120 Hz FFT/beat/waveform generation with checkpoint recovery, deterministic IIR envelope cache, and Output vs. Analysis mixing buses.
- **`wavestudio-media`:** `image` (PNG/JPEG/WebP/BMP + animated GIF decoding with frame delays), `std::process::Command` (managed `ffmpeg`/`ffprobe` discovery, validation, raw RGBA stdout decode pipes), LRU + forward ring-buffer cache with loop-boundary pre-roll frames.
- **`wavestudio-render`:** `wgpu` (DirectX 12 backend), `bytemuck` (zero-copy uniform structs), `cosmic-text` + `fontdb` (pure-Rust font loading, shaping, and glyph rasterization into cached RGBA textures), `pollster` (sync adapter/buffer mapping inside worker thread). Single WGSL compositor shared identically by Preview and Export.
- **`wavestudio-export`:** Deterministic offline frame loop, chunked streaming audio mixdown to temporary AAC/M4A (`Cache/export_<job_id>.m4a`, eliminating the 4 GB RIFF WAV limit for 3-hour mixes), FFmpeg child supervisor with `-progress pipe:1` parsing, Job Object / process-tree termination on cancel, runtime encoder prober (`h264_nvenc`, `h264_qsv`, `h264_amf`, `libx264` / available CPU encoders).
- **`wavestudio-ffi`:** `cdylib` output (`wavestudio_engine.dll`), zero leaked panics, strict `#[repr(C)]` ABI v1.

---

## 7. Versioned C ABI (`LibraryImport`) & Memory Ownership Contract

### 7.1 ABI Versioning & Conventions
- `WS_ABI_VERSION = 1`.
- On startup, C# calls `ws_get_abi_version()` and refuses to load with a clear error dialog if mismatched.
- Every config/info C struct begins with:
  ```c
  uint32_t struct_size;
  uint32_t abi_version;
  ```
- All strings across ABI are **UTF-8 null-terminated** (`const char*` / `char*`).
- All timestamps across ABI are **`int64_t` microseconds (`TimeUs`)**.
- Complex project state transfers via **UTF-8 JSON snapshots** (`ws_engine_apply_project_snapshot`) so the C ABI stays small, stable, and decoupled from internal Rust structs.

### 7.2 Status & Error Codes (`WsStatus`)

```c
typedef enum WsStatus : int32_t {
    WS_OK                         = 0,
    WS_ERR_INVALID_ARGUMENT       = 1,
    WS_ERR_NULL_POINTER           = 2,
    WS_ERR_ABI_MISMATCH           = 3,
    WS_ERR_INVALID_HANDLE         = 4,
    WS_ERR_PROJECT_PARSE          = 5,
    WS_ERR_MEDIA_NOT_FOUND        = 6,
    WS_ERR_MEDIA_DECODE           = 7,
    WS_ERR_AUDIO_DEVICE           = 8,
    WS_ERR_GPU_ADAPTER            = 9,
    WS_ERR_FFMPEG_NOT_FOUND       = 10,
    WS_ERR_FFMPEG_INVALID         = 11,
    WS_ERR_ENCODER_UNAVAILABLE    = 12,
    WS_ERR_ENCODER_FAILED         = 13,
    WS_ERR_BUFFER_TOO_SMALL       = 14,
    WS_ERR_CANCELLED              = 15,
    WS_ERR_INTERNAL_PANIC         = 99
} WsStatus;
```

### 7.3 Core C ABI Functions

```c
// 1. Versioning, Logging & Diagnostics
uint32_t ws_get_abi_version(void);
typedef void (*WsLogCallback)(int32_t level, const char* target, const char* message);
WsStatus ws_set_log_callback(WsLogCallback cb); // pass NULL to clear before shutdown
const char* ws_get_last_error(void);            // thread-local UTF-8 message; valid until next call on same thread
void ws_free_string(char* ptr);                 // frees Rust-allocated UTF-8 strings ONLY

// 2. Engine Lifecycle & Capabilities
WsStatus ws_engine_create(const WsEngineConfig* cfg, WsEngineHandle** out_engine);
void     ws_engine_destroy(WsEngineHandle* engine);
WsStatus ws_engine_get_capabilities(WsEngineHandle* engine, char** out_json); // free with ws_free_string
WsStatus ws_engine_set_ffmpeg_paths(WsEngineHandle* engine, const char* ffmpeg_exe, const char* ffprobe_exe);
WsStatus ws_engine_probe_encoders(WsEngineHandle* engine, char** out_json);   // free with ws_free_string

// 3. Project State & Audio Analysis
WsStatus ws_engine_apply_project_snapshot(
    WsEngineHandle* engine,
    uint64_t revision,
    const char* project_json_utf8,
    uint64_t json_len_bytes,
    const char* project_dir_utf8);

WsStatus ws_engine_get_audio_analysis_summary(
    WsEngineHandle* engine,
    const char* asset_id_utf8,
    int32_t peak_bucket_count,
    char** out_json); // waveform peaks, beat_timestamps_us[], band energies; free with ws_free_string

// 4. Transport & Live Telemetry
WsStatus ws_playback_play(WsEngineHandle* engine);
WsStatus ws_playback_pause(WsEngineHandle* engine);
WsStatus ws_playback_stop(WsEngineHandle* engine);
WsStatus ws_playback_seek(WsEngineHandle* engine, int64_t time_us);
WsStatus ws_playback_get_state(WsEngineHandle* engine, WsPlaybackState* out_state);
// WsPlaybackState: time_us, is_playing, bass_level, mid_level, treble_level, beat_active,
//                  active_bass_pulse_scale, active_beat_flash_alpha, audio_underrun_count

// 5. Preview Rendering (C#-owned double buffer — zero cross-ABI pixel freeing)
WsStatus ws_preview_render_frame(
    WsEngineHandle* engine,
    int64_t time_us,
    uint32_t width,
    uint32_t height,
    uint8_t* out_rgba_ptr,     // Caller-allocated RGBA8 buffer (length >= width * height * 4)
    size_t   out_rgba_len,
    uint32_t* out_stride_bytes,
    WsFrameMetadata* out_meta  // rendered_time_us, backend_used, render_ms, readback_ms, missing_media_flag
);

// 6. Export Lifecycle (runs async on dedicated Rust export thread)
WsStatus ws_export_start(WsEngineHandle* engine, const char* export_config_json, WsExportJobHandle** out_job);
WsStatus ws_export_poll_progress(WsExportJobHandle* job, WsExportProgress* out_progress);
// WsExportProgress: state (0=Prep,1=AudioMix,2=Rendering,3=Finalizing,4=Done,5=Cancelled,6=Failed),
//                   frames_rendered, total_frames, encoded_time_us, total_duration_us,
//                   eta_ms, encoder_used_enum, render_backend_enum, error_code
WsStatus ws_export_cancel(WsExportJobHandle* job);
WsStatus ws_export_get_error(WsExportJobHandle* job, char** out_json); // free with ws_free_string
void     ws_export_destroy(WsExportJobHandle* job);
```

### 7.4 Ownership, Lifetime, Thread-Safety, & Panic Rules

| Rule | Contract |
|---|---|
| **Handles** | Rust allocates opaque handles; C# wraps them in `SafeHandle` (`EngineSafeHandle`, `ExportJobSafeHandle`). Calling `destroy(NULL)` is a safe no-op. C# must dispose all `ExportJobSafeHandle`s before disposing `EngineSafeHandle`. |
| **JSON Strings** | Functions outputting `char** out_json` allocate via `CString::into_raw`; C# reads UTF-8 and **must** call `ws_free_string(ptr)` in a `finally` block. Input `const char*` strings are borrowed only for the duration of the call. |
| **Preview Frame Buffers** | C# allocates both **Front** and **Back** buffers (`NativeMemory.AlignedAlloc`, sized `max_width * max_height * 4`, reallocated only when preview dimensions grow). Rust writes only into the provided `out_rgba_ptr` during `ws_preview_render_frame` and **never retains** the pointer after return. C# swaps Front/Back under a lightweight lock before copying Front into `WriteableBitmap` on the UI thread. |
| **Thread Safety** | `WsEngineHandle` is `Send + Sync` internally via fine-grained locks (snapshot `RwLock`, GPU compositor `Mutex`, playback atomic state). **Export jobs** create their own isolated offscreen render context sharing immutable GPU device/shader resources so an active preview cannot corrupt export pixels. `ws_get_last_error()` uses thread-local storage. |
| **Panic Safety** | Every `extern "C"` function wraps its body in `std::panic::catch_unwind`. Panics never unwind into the CLR; they log via the log callback, store the panic message in thread-local last-error, and return `WS_ERR_INTERNAL_PANIC`. |
| **Log Callback Lifetime** | C# registers a pinned unmanaged delegate (`[UnmanagedCallersOnly]` or `GC.KeepAlive` delegate) before `ws_engine_create` and calls `ws_set_log_callback(NULL)` before process exit. |

---

## 8. Project JSON (`project.json`) & SQLite Data Models

### 8.1 Project Folder Structure

```text
<ProjectRoot>/<ProjectName>/
├── project.json                # Single source of truth for composition, timeline, assets, effects
├── project.autosave.json       # Present only when dirty unsaved state exists (deleted on clean save)
├── .lock                       # Crash-detection file containing { pid, startedAtUtc, appVersion }
├── Assets/                     # Reserved for Collect Media (near-term post-MVP) & generated assets
├── Cache/                      # Disk-backed <hash>.pcm16, .analysis, .peaks, .part checkpoints, export_<job_id>.m4a
├── Thumbnails/                 # Project Hub preview thumbnail (project.png) & asset thumbs
└── Backups/                    # Rotated timestamped backups (project-YYYYMMDD-HHMMSS.json, max 10)
```

### 8.2 `project.json` v1 Schema (Annotated Example)

```json
{
  "schemaVersion": 1,
  "projectId": "8f2b9d1e-4b3a-4c11-9e12-5a7f8c2d1001",
  "name": "Midnight Echo Visualizer",
  "createdAtUtc": "2026-12-26T08:00:00Z",
  "updatedAtUtc": "2026-12-26T08:45:12Z",
  "canvas": {
    "aspectPreset": "Landscape16x9",
    "width": 1920,
    "height": 1080,
    "fps": 60
  },
  "workArea": {
    "startUs": 0,
    "endUs": 208000000
  },
  "primaryAudioAssetId": "asset_audio_01",
  "assets": [
    {
      "id": "asset_audio_01",
      "type": "Audio",
      "displayName": "midnight-echo.mp3",
      "path": "D:\\Music\\midnight-echo.mp3",
      "pathMode": "Absolute",
      "durationUs": 208000000,
      "width": null,
      "height": null,
      "fileSizeBytes": 8412904
    },
    {
      "id": "asset_video_01",
      "type": "Video",
      "displayName": "neon-rain-loop.mp4",
      "path": "Assets\\neon-rain-loop.mp4",
      "pathMode": "Relative",
      "durationUs": 15000000,
      "width": 1920,
      "height": 1080,
      "fileSizeBytes": 42110220
    }
  ],
  "tracks": [
    {
      "id": "track_text_01",
      "name": "Title & Artist",
      "type": "Text",
      "zOrder": 40,
      "isVisible": true,
      "isMuted": false,
      "isLocked": false,
      "clips": [
        {
          "id": "clip_text_01",
          "name": "Track Title",
          "type": "Text",
          "enabled": true,
          "startUs": 0,
          "durationUs": 208000000,
          "sourceInUs": 0,
          "sourceOutUs": 208000000,
          "timingBehavior": "FullTrack",
          "endBehavior": "HoldLastFrame",
          "transform": {
            "x": { "value": 0.5, "modulations": [], "keyframes": [] },
            "y": { "value": 0.84, "modulations": [], "keyframes": [] },
            "scale": { "value": 1.0, "modulations": [], "keyframes": [] },
            "opacity": { "value": 1.0, "modulations": [], "keyframes": [] }
          },
          "text": {
            "content": "MIDNIGHT ECHO\nArtist Name",
            "fontFamily": "Segoe UI",
            "fontSize": 42,
            "fontWeight": "SemiBold",
            "alignment": "Center",
            "color": "#FFFFFF"
          }
        }
      ]
    },
    {
      "id": "track_fx_01",
      "name": "Main Effects",
      "type": "Effect",
      "zOrder": 30,
      "isVisible": true,
      "isMuted": false,
      "isLocked": false,
      "clips": [
        {
          "id": "clip_fx_bass",
          "name": "Bass Pulse",
          "type": "Effect",
          "enabled": true,
          "startUs": 0,
          "durationUs": 208000000,
          "sourceInUs": 0,
          "sourceOutUs": 208000000,
          "timingBehavior": "FullTrack",
          "endBehavior": "HoldLastFrame",
          "effect": {
            "kind": "BassPulse",
            "targeting": { "mode": "AllBelow", "targetTrackIds": [] },
            "audioSource": "ProjectAudio",
            "frequencyBand": "Bass",
            "sensitivity": { "value": 1.2, "modulations": [], "keyframes": [] },
            "intensity": { "value": 0.85, "modulations": [], "keyframes": [] },
            "minScale": { "value": 1.0, "modulations": [], "keyframes": [] },
            "maxScale": { "value": 1.08, "modulations": [], "keyframes": [] },
            "attackMs": 20,
            "releaseMs": 180,
            "smoothing": 0.35
          }
        }
      ]
    },
    {
      "id": "track_viz_01",
      "name": "Circle Visualizer",
      "type": "Visualizer",
      "zOrder": 20,
      "isVisible": true,
      "isMuted": false,
      "isLocked": false,
      "clips": [
        {
          "id": "clip_viz_01",
          "name": "Center Circle",
          "type": "Visualizer",
          "enabled": true,
          "startUs": 0,
          "durationUs": 208000000,
          "sourceInUs": 0,
          "sourceOutUs": 208000000,
          "timingBehavior": "FullTrack",
          "endBehavior": "HoldLastFrame",
          "transform": {
            "x": { "value": 0.5, "modulations": [], "keyframes": [] },
            "y": { "value": 0.48, "modulations": [], "keyframes": [] },
            "scale": { "value": 1.0, "modulations": [], "keyframes": [] },
            "opacity": { "value": 1.0, "modulations": [], "keyframes": [] }
          },
          "visualizer": {
            "style": "Circle",
            "primaryColor": "#FFFFFF",
            "secondaryColor": "#3B82F6",
            "size": 0.42,
            "barCount": 64,
            "barThickness": 4.0,
            "barGap": 2.0,
            "cornerRadius": 2.0,
            "mirrored": false,
            "audioSource": "ProjectAudio",
            "frequencyBand": "FullSpectrum",
            "frequencyMinHz": 30,
            "frequencyMaxHz": 12000,
            "sensitivity": { "value": 1.1, "modulations": [], "keyframes": [] },
            "smoothing": 0.45,
            "intensity": { "value": 1.0, "modulations": [], "keyframes": [] }
          }
        }
      ]
    },
    {
      "id": "track_video_01",
      "name": "Background Video",
      "type": "Video",
      "zOrder": 10,
      "isVisible": true,
      "isMuted": false,
      "isLocked": false,
      "clips": [
        {
          "id": "clip_vid_01",
          "name": "Neon Rain",
          "type": "Video",
          "assetId": "asset_video_01",
          "enabled": true,
          "startUs": 0,
          "durationUs": 208000000,
          "sourceInUs": 0,
          "sourceOutUs": 15000000,
          "timingBehavior": "FullTrack",
          "endBehavior": "Loop",
          "fitMode": "Cover",
          "crop": { "top": 0.0, "right": 0.0, "bottom": 0.0, "left": 0.0 },
          "playbackSpeed": 1.0,
          "videoAudio": {
            "enabled": false,
            "volume": 1.0,
            "includeInAnalysisMix": false
          },
          "transform": {
            "x": { "value": 0.5, "modulations": [], "keyframes": [] },
            "y": { "value": 0.5, "modulations": [], "keyframes": [] },
            "scale": { "value": 1.0, "modulations": [], "keyframes": [] },
            "opacity": { "value": 1.0, "modulations": [], "keyframes": [] }
          }
        }
      ]
    },
    {
      "id": "track_audio_01",
      "name": "Project Audio",
      "type": "Audio",
      "zOrder": 0,
      "isVisible": true,
      "isMuted": false,
      "isLocked": false,
      "clips": [
        {
          "id": "clip_audio_01",
          "name": "midnight-echo.mp3",
          "type": "Audio",
          "assetId": "asset_audio_01",
          "enabled": true,
          "startUs": 0,
          "durationUs": 208000000,
          "sourceInUs": 0,
          "sourceOutUs": 208000000,
          "timingBehavior": "FullTrack",
          "endBehavior": "StopHide",
          "volume": 1.0
        }
      ]
    }
  ]
}
```

#### Additional `BeatFlash` Effect Payload
```json
"effect": {
  "kind": "BeatFlash",
  "targeting": { "mode": "AllBelow", "targetTrackIds": [] },
  "audioSource": "ProjectAudio",
  "beatSensitivity": 0.65,
  "flashDurationMs": 140,
  "flashIntensity": { "value": 0.35, "modulations": [], "keyframes": [] },
  "fadeOutMs": 120,
  "fadeOutCurve": "EaseOut",
  "color": "#FFFFFF",
  "blendMode": "Add"
}
```

### 8.3 Key Schema Design Rules
3. **Same-Track Non-Overlap Invariant (MVP Design Call):** Clips on the same timeline track **may not overlap**. Dragging or trimming clamps cleanly against adjacent clip edges on that lane. Splitting at the playhead partitions one clip into two contiguous clips (`[start, playhead]` and `[playhead, end]`). Overlapping visual/audio elements belong on separate tracks.
4. **Orthogonal Timing vs. Source End Behavior:**
   - `timingBehavior`: `FixedDuration` (preserves clip's timeline duration) | `FullTrack` (explicitly follows Project Audio duration during Replace Audio Option A).
   - **Edit transitions:** Manually trimming or splitting a `FullTrack` clip automatically converts it to `FixedDuration` (undoable) so manual edits are never silently overwritten by a later Replace Audio. During Replace Audio Option A, any `FullTrack` clip with `startUs > 0` preserves its `startUs` and sets `durationUs = max(1 frame, new_audio_end_us - startUs)` (flagging a warning in the confirmation summary if `startUs >= new_audio_end_us`).
   - `endBehavior`: `Loop` (default for Video/GIF) | `HoldLastFrame` | `StopHide`.
   - This lets a 15-second video clip simultaneously be `FullTrack` (covers the entire song timeline) **and** `Loop` (repeats seamlessly inside that span).
5. **Coordinate & Aspect-Change Preservation:**
   - Visual `transform.x` and `transform.y` are normalized `[0..1]` canvas fractions (`0.5, 0.5` = center).
   - `visualizer.size` and `text.fontSize` scale relative to the **canvas short edge** (`min(width, height) / 1080.0`).
   - When switching `16:9 ↔ 9:16 ↔ 1:1`, **zero layer properties are reset**: `Cover` backgrounds refill edge-to-edge without black bars; `Contain` assets remain uncropped; centered visualizers and text remain centered and proportionally readable.
6. **Modulation-Ready & Keyframe-Ready Properties:**
   - Every numeric parameter likely to be animated or audio-bound uses `ModulatedFloat`:
     ```json
     { "value": 1.0, "modulations": [], "keyframes": [] }
     ```
   - Post-MVP modulation entries attach `{ "source": "AudioBass | AudioMid | AudioTreble | FullSpectrum | Beat", "amount": 0.25, "min": 0.8, "max": 1.2, "smoothing": 0.3 }`.
   - Post-MVP keyframe entries attach `{ "timeUs": 5000000, "value": 1.5, "easing": "EaseInOut" }`.
   - Neither requires rewriting tracks, clips, or the timeline UI.
7. **Audio Source References & `ProjectAudio` Definition:**
   - `primaryAudioAssetId` identifies the **main song asset** targeted by *Replace Project Audio* and serves as the duration anchor for `FullTrack` layers and the default Work Area.
   - `audioSource: "ProjectAudio"` (default) reads from the **Analysis Audio Bus** (sum of all enabled, unmuted Audio track clips + any Video clips with `includeInAnalysisMix = true`). For standard single-song projects, this matches `primaryAudioAssetId` identically. Specific `trackId` references can be selected when multiple audio-producing tracks exist.
   - **Entire Project Export Duration:** Defined as `max(clip.endUs)` across all enabled clips on visible/unmuted tracks (falling back to `workArea.endUs` / primary audio duration if empty), ensuring intros/outros extending past `primaryAudioAssetId` are never truncated.
8. **Relative vs. Absolute Paths:** Media imported outside the project folder stores `pathMode: "Absolute"`; media inside the project folder (e.g., template assets or future Collect Media) stores `pathMode: "Relative"`. `AssetPathResolver` always resolves relative paths against the `project.json` directory. **Duplicate Project** and **Create from Template** copy any `Relative` files inside `Assets/` into the new project's `Assets/` folder (leaving `Absolute` links untouched). **Save as Template** copies `Relative` files into the template folder and preserves `Absolute` links.

### 8.4 SQLite Database Schema (`%LocalAppData%\WaveStudio\wavestudio.db`)

SQLite stores **application-level data only**—never duplicating tracks, clips, or timeline JSON.

```sql
CREATE TABLE schema_migrations (
    version INTEGER PRIMARY KEY,
    applied_at_utc TEXT NOT NULL
);

CREATE TABLE projects (
    project_id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    folder_path TEXT NOT NULL UNIQUE,
    project_json_path TEXT NOT NULL,
    thumbnail_path TEXT,
    aspect_preset TEXT NOT NULL,
    fps INTEGER NOT NULL,
    duration_us INTEGER NOT NULL DEFAULT 0,
    has_missing_media INTEGER NOT NULL DEFAULT 0,
    created_at_utc TEXT NOT NULL,
    updated_at_utc TEXT NOT NULL,
    last_opened_at_utc TEXT
);

CREATE INDEX idx_projects_last_opened ON projects(last_opened_at_utc DESC);
CREATE INDEX idx_projects_updated ON projects(updated_at_utc DESC);

CREATE TABLE templates (
    template_id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    description TEXT,
    is_built_in INTEGER NOT NULL DEFAULT 0,
    folder_path TEXT NOT NULL UNIQUE,
    thumbnail_path TEXT,
    aspect_preset TEXT NOT NULL,
    fps INTEGER NOT NULL,
    created_at_utc TEXT NOT NULL
);

CREATE TABLE app_preferences (
    key TEXT PRIMARY KEY,
    value_json TEXT NOT NULL,
    updated_at_utc TEXT NOT NULL
);
-- Keys: theme ("Dark"|"Light"), ffmpeg_path, ffprobe_path, render_adapter_pref,
--       auto_cpu_encoder_fallback (bool), autosave_interval_sec (30),
--       preview_quality_default ("Half"|"Full"|"Quarter"), shortcut_overrides_json

CREATE TABLE workspace_layouts (
    layout_id TEXT PRIMARY KEY, -- "default" in MVP
    left_panel_width REAL NOT NULL DEFAULT 280,
    right_panel_width REAL NOT NULL DEFAULT 320,
    timeline_height REAL NOT NULL DEFAULT 280,
    left_panel_collapsed INTEGER NOT NULL DEFAULT 0,
    right_panel_collapsed INTEGER NOT NULL DEFAULT 0,
    timeline_collapsed INTEGER NOT NULL DEFAULT 0,
    left_active_tab TEXT NOT NULL DEFAULT 'Assets',
    window_width REAL,
    window_height REAL,
    window_left REAL,
    window_top REAL,
    is_maximized INTEGER NOT NULL DEFAULT 0,
    updated_at_utc TEXT NOT NULL
);

CREATE TABLE asset_metadata_cache (
    path_hash TEXT PRIMARY KEY,
    full_path TEXT NOT NULL,
    file_size_bytes INTEGER NOT NULL,
    last_write_utc TEXT NOT NULL,
    media_type TEXT NOT NULL,
    duration_us INTEGER,
    width INTEGER,
    height INTEGER,
    codec_summary TEXT,
    cached_at_utc TEXT NOT NULL
);
```

### 8.5 Atomic Saving, Backups, Autosave, & Migrations
- **Atomic Save:** Serialize UTF-8 JSON → write to `project.json.tmp` → `Flush(flushToDisk: true)` → copy existing `project.json` to `Backups/project-YYYYMMDD-HHMMSS.json` (retain newest 10, prune oldest) → `File.Replace("project.json.tmp", "project.json", null)` → delete `project.autosave.json`.
- **Autosave:** Runs every `30s` (configurable) only when `IsDirty == true`, writes atomically to `project.autosave.json` without touching `project.json`.
- **Schema Migration Strategy:** `ProjectMigrator` checks `schemaVersion`.
  - If `fileVersion > CURRENT_SCHEMA_VERSION`: refuse to load destructively; show actionable upgrade warning.
  - If `fileVersion < CURRENT_SCHEMA_VERSION`: back up original file to `Backups/pre-migrate-v{old}-*.json`, run sequential pure transforms (`v1 → v2 → ...`), validate result, and prompt to save.
- **Corrupted JSON Handling:** Catch parse/validation errors, offer *"Restore from Backup…"* listing timestamped files from `Backups/`, and never silently overwrite the corrupted file.

---

## 9. Audio & Media Processing Pipelines

### 9.1 Supported MVP Formats
- **Audio:** `MP3`, `WAV`, `FLAC`, `OGG` (Vorbis), `M4A/AAC` (via `Symphonia`).
- **Image:** `PNG`, `JPG/JPEG`, `WebP`, `BMP` (via `image` crate).
- **Animated:** `GIF` (decoded into indexed frame sequence with per-frame durations).
- **Video:** `MP4`, `MOV`, `MKV`, `WebM` (probed via `ffprobe`, decoded via `ffmpeg` stdout raw RGBA pipe).

> **Long-Form Support Requirement:** WaveStudio imposes **no arbitrary MVP audio duration limit**. Both typical 3–10 minute tracks and **1–3+ hour mixes** are supported architecturally from day one via chunked decoding, disk-backed PCM caching, bounded in-memory LRU caches, and incremental analysis—never requiring an entire decoded PCM file to stay in RAM.

### 9.2 Chunked Decoding, Downmix/Resampling, Source Verification, & Memory Budgets
1. **Canonical Storage & Channel Layout:**
   - Disk-backed `Cache/<asset_hash>.pcm16` stores **interleaved stereo `i16`** (`[L0, R0, L1, R1, ...]`, 4 bytes per stereo frame, `48,000 Hz`).
   - Fixed **4-second chunks** = **`192,000` stereo frames** = exact integer multiple of both `256`-frame waveform peak buckets (`750` buckets/chunk) and `400`-frame 120 Hz FFT hops (`480` hops/chunk), preventing chunk-boundary remainder drift.
2. **Deterministic Downmix Policy (applied before resampling):**
   - **Mono (1.0):** Duplicate to stereo (`L = M`, `R = M`) to preserve unity loudness.
   - **Stereo (2.0):** Pass through bit-exactly (`L = L`, `R = R`).
   - **Multichannel (2.1, 3.0, 4.0, 5.1, 7.1):** Standard **ITU-R BS.775-3 / SMPTE** fold-down matrix:
     `L_out = FL + 0.7071 * FC + 0.7071 * BL + 0.7071 * SL`
     `R_out = FR + 0.7071 * FC + 0.7071 * BR + 0.7071 * SR`
     (LFE omitted from standard stereo fold-down; unrecognized `N > 2` layouts deterministically sum even channels → `L`, odd channels → `R` scaled by `1 / sqrt(N / 2)`), followed by deterministic clamp to `[-1.0, 1.0]` before `i16` quantization.
3. **Deterministic Resampling Policy:**
   - Canonical sample rate = **`48,000 Hz`**. If `source_rate == 48,000 Hz`, bypass the resampler bit-exactly.
   - Otherwise resample stereo `f32` via a deterministic stateful sinc resampler (`rubato::SincFixedIn`, `sinc_len = 64`, `oversampling = 128`, Blackman-Harris window).
4. **Source Verification & Cache Invalidation (`SourceFingerprint` — never size/mtime alone):**
   - Cache validity requires matching all of:
     - `file_size_bytes: u64`
     - `mtime_utc_ns: i64` *(fast hint only — never sole validity check)*
     - **Sampled `BLAKE3` content digest** across three 64 KB windows: head `[0..64 KB]`, midpoint `[size/2..+64 KB]`, tail `[size-64 KB..size]` (or the **entire file** if `size <= 192 KB`)
     - **`pipeline_format_version: u32`** (bumped on any downmix/resampler/FFT/peak algorithm change)
     - Header `magic`, `cache_format_version`, header `crc32`, and exact file byte length (`HEADER_SIZE + total_frames * 4`).
   - Any mismatch invalidates the cache cleanly, discards stale `.pcm16`/`.analysis`/`.peaks`, and triggers re-indexing.
5. **Disk-Backed `pcm16` Cache Footprint:** `192 KB/s` ≈ `11.52 MB/min` ≈ `691 MB/hr` ≈ `2.07 GB` for 3 hours. Audio converts `i16 → f32` on read inside the mixer/playback callback. Full decoded PCM is **never** required in RAM.
6. **Separate Memory Budgets (Provisional Starting Defaults, Configurable via `WsEngineConfig`):**
   - **Audio Cache LRU Budget (`192 MB` combined provisional ceiling):**
     - PCM Chunk LRU Cache: **`128 MB`** (~11 minutes of hot stereo `i16` chunks; short songs fit completely in RAM while 1–3+ hour mixes stream around the playhead).
     - Spectrum Analysis Page LRU Cache: **`64 MB`** (`10`-second pages of 128 log-spaced bins ≈ `172 KB/page`, holding `> 60` minutes of detailed spectrum frames hot).
   - **Total Audio Engine Process Memory (RSS / Private Bytes, measured separately):** Includes the `192 MB` LRU ceiling **plus** the compact coarse band/flux stream (`bass`, `mid`, `treble`, `onset_flux` = `16 B/frame` at 120 Hz ≈ `6.9 MB/hr` ≈ `20.7 MB` for 3h), waveform peak pyramid (`Cache/<asset_hash>.peaks`, 256-sample base + 4× levels ≈ `3.6 MB/hr` ≈ `10.8 MB` for 3h), `Symphonia` decode buffers, `rubato` resampler state, and `CPAL` ring buffers.

### 9.3 Incremental Analysis, Random Seeking, & Deterministic Evaluation
1. **Overlap-Preserving Incremental FFT Analysis:**
   - A background indexing worker decodes 4-second chunks sequentially, carrying the decoder and stateful `rubato` resampler filter history continuously across every chunk boundary.
   - Chunks append to `Cache/<asset_hash>.pcm16.part` and feed the **2048-sample Hann FFT analyzer** on a **fixed 120 Hz hop grid** (`hop = 400 samples`, `dt = 8.333 ms`).
   - **Exact `fft_overlap_tail` Definition:** `fft_overlap_tail_mono_f32: [f32; 2048]` stores **`2048` mono `f32` samples (`2048` time-domain frames = `8,192 bytes`, `42.67 ms` at 48 kHz)** derived from canonical stereo via `mono[i] = 0.5 * (L[i] + R[i])` prior to Hann windowing and the 2048-point FFT (NOT stereo interleaved samples). Carrying this exact tail across every chunk boundary guarantees bit-identical FFT output compared to monolithic single-pass analysis.
   - Band extraction per frame: `Bass` (`20–250 Hz`), `Mid` (`250–4000 Hz`), `Treble` (`4000–16000 Hz`), `Full Spectrum` (`128` log-spaced bins normalized `[0..1]`), and custom `frequencyMinHz–frequencyMaxHz` ranges.
   - Deterministic beat detection runs half-wave rectified spectral flux on `20–200 Hz` bins with local adaptive thresholding (`moving_median + k * std_dev`) and a `180 ms` refractory period → sorted `beat_timestamps_us: Vec<i64>`. Beat Sensitivity adjustments re-run only the lightweight peak-pick step over the cached flux curve.
   - Incremental progress (`analyzed_us / total_duration_us`) streams to the UI so waveforms and beat markers appear progressively and already-indexed segments are immediately playable and scrubbable.
2. **Efficient Random Seeking & Timeline Scrubbing:**
   - Once indexed, seeking to any timestamp `t_us` performs an $O(1)$ byte offset lookup into `Cache/<asset_hash>.pcm16` (`HEADER_SIZE + frame_idx * 4`) and loads the containing 4-second chunk into the LRU cache (`< 2 ms` on SSD).
   - While background indexing is still in progress, seeking past the indexed frontier falls back to `Symphonia` packet seek seamlessly.
3. **Deterministic Attack / Release / Smoothing Evaluator (`Preview(T) == Scrub(T) == Export(T)`):**
   - **Bass Pulse & Visualizer Smoothing:** Evaluates the asymmetric Attack/Release + Smoothing IIR pass over the compact 120 Hz band/flux stream (cached by `(analysis_rev, band, freq_range, sensitivity, attack_ms, release_ms, smoothing)` — `< 5 ms` even for a 3-hour mix) and **linearly interpolates at `t_us`**.
   - **Beat Flash:** Binary-searches sorted `beat_timestamps_us` for the greatest `beat_us <= t_us` in $O(\log N)$ and evaluates `decay(t_us - beat_us, fade_out_ms, curve) * flash_intensity` within `[startUs, endUs)`.
   - Scrubbing backward/forward or rendering Export frames in any order produces the exact same deterministic value at timestamp `T`.

### 9.4 Cache Eviction, Disk-Space Monitoring, & Interrupted Analysis Recovery
1. **Disk-Space Monitoring:**
   - Before indexing or exporting, estimate required space (`duration_sec × 192 KB` + `.analysis` + `.peaks` overhead for indexing; estimated output + temp `.m4a` for export) and verify available disk space `>= required × 1.25 + 512 MB` safety floor.
   - Monitor remaining free space periodically during long writes. If space runs low, pause indexing/export cleanly and show an actionable warning (free disk space / clear old cache / choose another drive) rather than corrupting project files.
   - WaveStudio **never** rejects a project solely because its duration exceeds an arbitrary limit.
2. **Cross-Project Cache Eviction Policy:**
   - Configurable total disk cache budget (provisional default **`8 GB`** in Settings, adjustable by user and `WsEngineConfig`).
   - When the budget is exceeded, evict least-recently-used **`.pcm16`** files from closed projects first (preserving lightweight `.peaks` and `.analysis` caches longer so Project Hub/timeline reopening stays fast).
   - **Never** evict cache files belonging to the currently open project.
3. **Interrupted Analysis Recovery & Complete Boundary State:**
   - Active indexing writes to `.pcm16.part`, `.analysis.part`, and `.peaks.part` with periodic checkpoint headers flushed every **30 seconds of decoded audio** (provisional default, configurable via `WsEngineConfig`), recording:
     - `source_fingerprint: SourceFingerprint` (size, mtime hint, 3-window BLAKE3, `pipeline_format_version`)
     - `last_committed_chunk_idx: u64` (aligned to `192,000`-frame boundary)
     - `source_preroll_seek_us: i64` (`>= 2 s` before checkpoint to prime compressed codec state and `rubato` sinc filter history)
     - `fft_overlap_tail_mono_f32: [f32; 2048]` (`2048` mono `f32` frames = `8,192 bytes`)
     - `tail_verify_frames_i16: [i16; 128]` (last 64 canonical stereo frames committed)
     - `header_crc32: u32`
   - **Resume Procedure:** On reopen after a crash or early exit, validate `SourceFingerprint` + `header_crc32`, seek `Symphonia` to `source_preroll_seek_us`, decode & resample through the pre-roll discarding output until `canonical_frame == last_committed_chunk_idx * 192_000`, and verify exact sample match against `tail_verify_frames_i16[128]`. If VBR seek drift causes any mismatch, safely discard `.part` files and perform a clean re-index. Otherwise resume seamlessly with the saved `fft_overlap_tail_mono_f32[2048]`.
   - Upon completion, atomically rename `.part → final` cache files.

### 9.5 Dual Audio Bus Architecture (Output Bus vs. Analysis Bus)

| Source | Output Audio Bus (Heard & Exported) | Analysis Audio Bus (Drives Visualizers/Effects) |
|---|---|---|
| **Audio Track Clip** (enabled, track unmuted) | Included × `volume` | Included × `volume` (default `ProjectAudio` source) |
| **Video Background Clip** (default) | **Excluded** (`videoAudio.enabled = false`) | **Excluded** (`includeInAnalysisMix = false`) |
| **Video Background Clip** (user enables audio only) | Included × `videoAudio.volume` | **Excluded** |
| **Video Background Clip** (user enables audio + analysis mix) | Included × `videoAudio.volume` | Included × `videoAudio.volume` (triggers chunked deterministic Analysis Bus recompute) |

When multiple clips overlap across tracks in the Output or Analysis Bus, mixing operates strictly in **4-second chunks** using disk-backed `.pcm16` reads so RAM remains bounded regardless of project duration.

### 9.6 Video Decoding, Seeking, & Seamless Looping
- **Deterministic Source Timestamp:**
  ```rust
  let clip_local_us = (t_us - clip.start_us).max(0);
  let scaled_us = (clip_local_us as f64 * clip.playback_speed) as i64;
  let range_us = (clip.source_out_us - clip.source_in_us).max(1);
  let source_time_us = match clip.end_behavior {
      EndBehavior::Loop => Some(clip.source_in_us + scaled_us.rem_euclid(range_us)),
      EndBehavior::HoldLastFrame => Some(clip.source_in_us + scaled_us.min(range_us - 1)),
      EndBehavior::StopHide => if scaled_us < range_us { Some(clip.source_in_us + scaled_us) } else { None },
  };
  ```
- **Decode Pipe Session:** `ffmpeg -ss <seek_sec> -i <path> -f rawvideo -pix_fmt rgba -s <dec_w>x<dec_h> -r <src_fps> pipe:1`. Note: decode dimensions cap at project canvas size (never wasting CPU/RAM decoding 4K video for a 1080p canvas during Preview, while Export uses full requested export resolution).
- **Ring Buffer & Loop Pre-Roll:** Keep a forward ring buffer of `16–32` decoded frames ahead of the playhead. For `Loop` clips, cache the **first 8 frames** at `source_in_us` in RAM (`loop_preroll`) so wrap-around crosses zero with zero black frame or stall while a fresh `ffmpeg` seek catches up behind the scenes.
- **Seek Hysteresis:** Forward jumps `<= 15 frames` read through the open pipe; backward jumps or jumps `> 15 frames` terminate the old pipe cleanly and open a new seeked session.

### 9.7 Measurable Long-Form Audio Performance & Memory Targets
**Reference Hardware & SSD Configuration:**
- **CPU:** 12th Gen Intel Core i5-12500H (12 cores / 16 threads)
- **RAM:** 24 GB
- **GPUs:** NVIDIA GeForce RTX 3050 Laptop GPU (4 GB VRAM) + Intel Iris Xe Graphics + Windows WARP
- **OS:** Windows 11 x64
- **Storage:** NVMe PCIe SSD (`GIGABYTE AG4512G-SI B10 SSD`, 512 GB, `>= 500 MB/s` sequential R/W); allow up to `1.5×` on cold indexing and uncached seek for SATA SSDs.

> **Metric Clarification:** *"Time to First Progressive Waveform & Playable Preview"* measures when the initial waveform segment (first 1–2 chunks = 4–8 s) renders and playback begins from `t = 0`—**not** completion of full background indexing. All targets below are **mandatory validation cases** in Prototype C.

| Metric (Cache State) | 15-Minute Track | 1-Hour Mix | 3-Hour Mix |
|---|---|---|---|
| **Audio Cache LRU Budget** (`pcm16` + spectrum LRU, configurable) | `<= 192 MB` | `<= 192 MB` | **`<= 192 MB` (strictly capped)** |
| **Total Audio Engine Process Memory** (RSS incl. LRU + coarse + peaks + decode/resampler/CPAL) | `<= 240 MB` | `<= 270 MB` | **`<= 300 MB`** |
| **Cold Cache — Time to First Progressive Waveform & Playable Preview** | `< 1.0 s` | `< 1.5 s` | `< 2.0 s` |
| **Cold Cache — Full Background Indexing & Analysis Time (NVMe)** | `< 5 s` | `< 20 s` | `< 60 s` |
| **Cold / Uncached Disk — Random Seek Latency (NVMe)** | `< 25 ms` | `< 35 ms` | `< 50 ms` |
| **Warm Cache — Project Open to Waveform Ready & Playable** | `< 150 ms` | `< 250 ms` | `< 400 ms` |
| **Warm LRU — Random Seek Latency (Hot Chunk Hit)** | `< 5 ms` | `< 5 ms` | `< 5 ms` |
| **Scrub Envelope / Beat Re-evaluation Latency** | `< 1 ms` | `< 2 ms` | `< 5 ms` |
| **On-Disk Cache Footprint** (`.pcm16` + `.analysis` + `.peaks`) | `~190 MB` | `~760 MB` | `~2.28 GB` |
| **Export Audio Mixdown Peak RAM** (chunked `.m4a` stream) | `<= 64 MB` | `<= 64 MB` | `<= 64 MB` |

---

## 10. Unified Compositor & Effects Architecture (`wgpu` + WGSL)

### 10.1 Adapter Selection & Hardware Fallback Strategy
1. Create `wgpu::Instance` configured for **DirectX 12** (`Backends::DX12`).
2. Enumerate all available adapters; classify as:
   - `DiscreteGpu` (preferred: NVIDIA / AMD dGPU).
   - `IntegratedGpu` (Intel Iris Xe / UHD / AMD APU).
   - `Cpu` / **WARP** (`force_fallback_adapter: true`, Windows software DX12 rasterizer).
3. Respect user adapter preference override in Settings (`Auto` / specific adapter / `Force Software WARP`).
4. Report structured `RendererCapabilities` (`adapterName`, `vendorId`, `deviceType`, `isSoftwareFallback`, `maxTextureDimension2D`, `backend: "DX12"`) to C# Top Bar & Export Dialog.
5. **Fallback Policy:** Never assume WARP hits 60 FPS at Full 1080p—Prototypes B benchmarks actual frame times across NVIDIA, Intel iGPU, and WARP so we can recommend sensible default Preview Quality (e.g., `1/2` on iGPU/WARP) while keeping Export at full requested quality.

### 10.2 Shared Frame Compositing Algorithm
Executed identically by Preview (`width × height = preview_res`) and Export (`width × height = export_res`):

```text
Inputs: EngineProjectState, time_us, target_width, target_height
Output: Final RGBA8 frame in target_texture

1. Clear canvas_a to opaque black (0, 0, 0, 1).
2. Gather all visible tracks sorted ascending by zOrder (bottom → top).
3. Identify all active Effect clips at time_us (enabled && startUs <= time_us < endUs).
   (Because clips on the same track cannot overlap, each track has at most one active clip at time_us.)
4. Determine for each track below an active Effect clip whether it is targeted by
   any SpecificTrack effect (pre-pass grouping, preserving Z-order).
5. For each track T in ascending zOrder:
   - If T is a Visual/Visualizer/Text track:
       - Render T's active clip (Image/GIF/Video quad with crop/fit/transform,
         Visualizer WGSL shader, or cached cosmic-text quad) into:
           * scratch_target if targeted by a SpecificTrack effect above it
             (apply those targeted effect passes in ascending Effect zOrder, then
             alpha-blend scratch_target → canvas_a),
           * otherwise directly onto canvas_a.
   - If T is an Effect track with active Effect clip E:
       - If E.targeting.mode == AllBelow:
           * Run E's WGSL pass reading canvas_a → writing canvas_b.
           * Swap (canvas_a, canvas_b).
       - If E.targeting.mode == SpecificTrack:
           * Already applied to its targeted track(s) in step 5 above when they composited.
6. Note: Any track stacked ABOVE E executes after E and remains completely unaffected.
7. Copy canvas_a → staging readback buffer (aligned to COPY_BYTES_PER_ROW_ALIGNMENT = 256).
```

*Edge-case Design Calls (MVP):*
- If a single track below is targeted by multiple overlapping `SpecificTrack` Effect clips, apply those effects sequentially in ascending Effect `zOrder` to `scratch_target` before compositing into `canvas_a`. `SpecificTrack` effects only allow selecting tracks strictly below them in Z-order (enforced by UI and validator).
- **Intervening `AllBelow` Effect:** In MVP, `SpecificTrack` effects apply to the isolated target track *before* it composites onto `canvas_a`, so an intervening `AllBelow` effect above that target will subsequently process the already-flashed/pulsed layer. The Inspector shows a brief info note if an `AllBelow` effect sits between a `SpecificTrack` effect and its target (full DAG render graphs deferred to post-MVP).
- **`BeatFlash` Alpha Masking:** When `BeatFlash` runs as `AllBelow`, it flashes the full `canvas_a` frame. When it runs as `SpecificTrack` on a layer with alpha (e.g., Visualizer or Text), the shader **masks the flash by the layer's own alpha** (`flash_alpha * src.a`) so only the visible bars/glyphs flash instead of producing a solid rectangle behind them.

### 10.3 MVP WGSL Shader Inventory
1. `blit_transform.wgsl` — Textured quad sampling with normalized transform, crop rect UV bounds, `Cover`/`Contain`/`Stretch` fitting, opacity, alpha blending.
2. `visualizer_spectrum.wgsl` — Vertical spectrum bars driven by `N` log-spaced frequency uniform values (rounded corners, gap, baseline, primary→secondary color ramp).
3. `visualizer_circle.wgsl` — Polar radial spectrum bars / ring around configurable inner radius (`mirrored` optional, smooth anti-aliased SDF edges).
4. `visualizer_waveform.wgsl` — Time-domain PCM waveform line/mirrored ribbon sampled from a 1D waveform slice centered on `time_us` (anti-aliased SDF stroke).
5. `effect_bass_pulse.wgsl` — Center-anchored UV scale zoom driven by deterministic `pulse_scale` uniform (`minScale..maxScale`) with clamped edge sampling to prevent black border tears during inward/outward motion.
6. `effect_beat_flash.wgsl` — Full-frame flash tint using deterministic `flash_alpha` and `color` uniform supporting `Add`, `Screen`, and `Normal` blend modes.

### 10.4 Text & Branding Rendering (`cosmic-text`)
- Loaded fonts: Windows system fonts via `fontdb::Database::load_system_fonts()` + optional fonts in project folder.
- Shaping & rasterization keyed by `(content, font_family, font_size_scaled, font_weight, alignment, color_rgba)`.
- Cache hit rate is near 100% during playback; text rasterizes straight into a tightly-sized `wgpu::Texture` uploaded once and rendered via `blit_transform.wgsl`.
- Font size scales proportionally by the **canvas short edge** (`min(target_width, target_height) / 1080.0`) — matching Section 8.3 — so Preview (`1/2`, `1/4`, `Full`), Export (`720p`, `1080p`), and aspect switches (`16:9 ↔ 9:16 ↔ 1:1`) keep layout and glyph proportions consistent and pixel-for-pixel deterministic.

---

## 11. Preview & Export Pipelines

### 11.1 Real-Time Preview Pipeline (`IPreviewSurface`)
- **Clock Master:** During playback, `CPAL` output sample counter drives `playback_time_us` (`sample_pos / 48000.0 * 1_000_000`). While paused or scrubbing, UI explicitly requests `time_us`.
- **Preview Quality:** `Full` (`1.0×` canvas), `1/2` (`0.5×` canvas, recommended default for laptop/iGPU), `1/4` (`0.25×` canvas). Rounded to even dimensions.
- **Frame-Drop Policy:** If the previous frame render is still running when a new playback tick fires, intermediate ticks are coalesced to the latest `time_us`—audio **never** stalls, and project/export data are **never** altered.
- **Presentation Abstraction (`IPreviewSurface`):**
  ```csharp
  public interface IPreviewSurface
  {
      void Present(ReadOnlySpan<byte> rgbaPixels, int width, int height, int strideBytes);
      void Clear();
  }
  ```
  - MVP implements `WriteableBitmapPreviewSurface` (converts or writes `RGBA8 → BGRA32` or direct `PixelFormats.Bgra32` output — *Design Call: have Rust export `BGRA8` swizzle in the final blit shader or readback when requested by Preview so WPF `WriteableBitmap(PixelFormats.Bgra32)` copies with zero CPU channel-swizzle loop!*).
  - Post-MVP can implement `D3DImagePreviewSurface` (DXGI shared texture) behind the same `IPreviewSurface` without modifying the Rust compositor.

### 11.2 Offline MP4 Export Pipeline
1. **Validation & Pre-flight:** Check FFmpeg validity, active encoder availability, zero missing active assets, output directory writable, sufficient disk space estimate (`est_bytes × 1.25`), valid Work Area (`endUs > startUs`).
2. **Chunked Audio Mixdown to Temporary AAC/M4A:** Stream 4-second mixed `s16le` stereo chunks from the Output Audio Bus (Project Audio + enabled Video Background Audio) for `[range_start_us, range_end_us)` into `ffmpeg`:
   ```text
   ffmpeg -y -hide_banner -loglevel error \
     -f s16le -ar 48000 -ac 2 -i pipe:0 \
     -c:a aac -b:a {192k|320k} -ar 48000 \
     "{temp_m4a_path}"   # Cache/export_<job_id>.m4a
   ```
   *Why temp `.m4a` instead of `.wav`:* eliminates the **4 GB RIFF WAV size limit** (critical for 3-hour mixes), reduces temp disk usage by ~10× (`~260–430 MB` vs. `2–4 GB` for 3 hours), keeps export audio RAM `<= 64 MB`, avoids Windows dual-pipe stdin deadlocks, and allows reusing the encoded audio file directly if video encoding retries on CPU.
3. **FFmpeg Video Encode & Mux Process Launch:**
   ```text
   ffmpeg -y -hide_banner -loglevel error \
     -f rawvideo -pix_fmt rgba -s {W}x{H} -r {FPS} -i pipe:0 \
     -i "{temp_m4a_path}" \
     -map 0:v:0 -map 1:a:0 \
     -c:v {encoder} {encoder_quality_args} -pix_fmt yuv420p \
     -c:a copy \
     -movflags +faststart \
     -progress pipe:1 \
     "{output_mp4_path}"
   ```
4. **Deterministic Frame Loop:**
   - `total_frames = ((range_end_us - range_start_us) * fps) / 1_000_000` (exact integer division/rounding).
   - For `i in 0..total_frames`: `t_us = range_start_us + (i * 1_000_000) / fps`.
   - Render via shared `wgpu` compositor at exact Export `W × H` (720p or 1080p preserving canvas aspect ratio: `1280×720` / `1920×1080`, `720×1280` / `1080×1920`, `720×720` / `1080×1080`).
   - Write frame bytes synchronously to `ffmpeg` `stdin`. Update `frames_rendered` atomic counter.
5. **Progress & Cancel:**
   - Dedicated stdout reader parses `ffmpeg -progress pipe:1` (`out_time_us=...`, `speed=...`, `progress=end`).
   - UI displays separate **Rendering Progress** (`frames_rendered / total_frames`), **Encoding Progress** (`out_time_us / total_duration_us`), **ETA**, active **Render Backend** (`DX12 GPU` / `WARP CPU`), and active **Video Encoder** (`NVENC` / `QSV` / `AMF` / active CPU encoder such as `libx264`).
   - On **Cancel**: signal cancel flag → close `stdin` → wait 1s → forcefully terminate FFmpeg process tree → delete incomplete `.mp4` and `Cache/export_<job_id>.m4a`.

### 11.3 Export Quality Preset Mapping Table

> **Note:** The CPU column below applies when `libx264` is available in the active FFmpeg build. If an LGPL build without `libx264` is chosen later (see Section 12.4), CPU preset mapping must be adapted separately for `libopenh264` vs. `h264_mf` (neither provides `libx264` CRF parity).

| Quality Preset | CPU (`libx264`) | NVIDIA (`h264_nvenc`) | Intel (`h264_qsv`) | AMD (`h264_amf`) |
|---|---|---|---|---|
| **Standard** | `-preset medium -crf 23` | `-preset p4 -rc vbr -cq 24 -b:v 0` | `-preset medium -global_quality 24` | `-quality balanced -rc cqp -qp_i 24 -qp_p 26` |
| **High** | `-preset slow -crf 18` | `-preset p6 -rc vbr -cq 19 -b:v 0` | `-preset veryslow -global_quality 19` | `-quality quality -rc cqp -qp_i 19 -qp_p 21` |
| **Custom (CRF/CQ)** | `-crf {10..35}` | `-cq {10..35} -b:v 0` | `-global_quality {10..35}` | `-rc cqp -qp_i {q} -qp_p {q+2}` |
| **Custom (Bitrate)** | `-b:v {kbps}k -maxrate {1.5×}k -bufsize {2×}k` | `-b:v {kbps}k -maxrate {1.5×}k -bufsize {2×}k` | `-b:v {kbps}k -maxrate {1.5×}k` | `-rc vbr_peak -b:v {kbps}k -maxrate {1.5×}k` |

**Estimated File Size:** For CBR/VBR bitrate mode: `(video_kbps + audio_kbps) * duration_sec / 8` (bytes). For CRF/Standard/High mode: heuristic band based on `(width × height × fps)` × preset bits-per-pixel factor (`0.08` Standard, `0.15` High) + `audio_kbps`, labeled clearly as `"~XX MB (est.)"`.

---

## 12. FFmpeg Integration, Hardware Encoder Detection, & Licensing

### 12.1 Discovery, Dev Pinning, & Validation Priority
- **Development Workflow (Approved):** Prototypes A–C and MVP development use **user-supplied / local FFmpeg**, configured via Settings (or `WAVESTUDIO_FFMPEG_DIR` env var in prototype harnesses).
- **Pinned Dev Reference Version:** **`FFmpeg 7.1.x`** (reference build `7.1.1`) is pinned for reproducible development and benchmark reporting. Runtime validation enforces a minimum floor of **`>= 6.0`**.
- **Discovery Priority:**
  1. **Bundled App Directory:** `<AppBaseDir>\tools\ffmpeg\ffmpeg.exe` and `ffprobe.exe` (when distributed with a bundled build later).
  2. **User-Configured Path:** `ffmpeg_path` / `ffprobe_path` saved in SQLite `app_preferences` (configured via Settings Dialog).
  3. *(Optional fallback notice: do not silently assume global `PATH` without validating; if absent in steps 1–2, show actionable Missing FFmpeg Dialog with "Locate ffmpeg.exe…" and setup instructions.)*
- **Validation Checks (cached per binary fingerprint):**
  - Run `ffmpeg -version` & `ffprobe -version` (5s timeout). Require version `>= 6.0` (log warning if != pinned `7.1.x` dev reference during development).
  - Parse `ffmpeg -formats`, `-encoders`, `-decoders`: require `mp4` muxer, `rawvideo` decoder, `aac` encoder, and at least one H.264 encoder.

### 12.2 Runtime Hardware & Software Encoder Probing
For each candidate in `["h264_nvenc", "h264_qsv", "h264_amf", "libx264", "libopenh264", "h264_mf"]`:
1. Confirm encoder appears in `ffmpeg -encoders`.
2. Run a tiny synthetic test encode (3s timeout, parallelized at startup on background thread):
   ```text
   ffmpeg -hide_banner -loglevel error -f lavfi -i color=c=black:s=64x64:d=0.04 -frames:v 1 -c:v <enc> [mode_args] -f null -
   ```
   - For **`h264_mf`**, probe **both** modes separately: hardware (`-hw_encoding 1`) and software (`-hw_encoding 0`) — never assume `h264_mf` is hardware-only.
3. Only mark an encoder/mode **Available** if exit code is `0`. Record human-readable failure reason (e.g., *"Driver outdated / no NVENC session"*, *"Media Feature Pack missing"*) for the diagnostics popover.

### 12.3 Explicit Fallback Policy
- If a selected hardware encoder fails during export:
  - Abort the failing video encode cleanly and delete the partial `.mp4` (keep `Cache/export_<job_id>.m4a` so retrying avoids re-mixing/re-encoding audio).
  - If a CPU H.264 encoder is present in the active FFmpeg build (e.g., `libx264`):
    - If user preference `auto_cpu_encoder_fallback` is **`false` (default)**: display Export Error Dialog with exact FFmpeg error details and a one-click **"Retry with CPU (<encoder>) — Same Quality"** button.
    - If `auto_cpu_encoder_fallback` is **`true`**: log a warning, toast the user *"Hardware encoder failed — retrying with CPU (<encoder>) (requested quality preserved)"*, and re-run with identical resolution, FPS, quality, and audio bitrate.
  - If no compatible CPU H.264 encoder exists in the active FFmpeg build, report the exact missing-encoder error and offer locating a build that includes H.264 CPU encoding—never silently downgrading output settings.

### 12.4 FFmpeg Distribution & Licensing Comparison (**OPEN / UNDECIDED**)

> [!WARNING]
> **Decision Status: Not Yet Finalized.** The engine architecture remains FFmpeg-build-agnostic (`Bundled → User-Configured → Runtime Encoder Probe`). The comparison below informs final packaging and compliance review before public distribution; it is not legal advice.

#### Comparison Matrix (Software Copyright & Technical Capabilities)

| Criterion | Option 1: Bundled GPL FFmpeg (`libx264`) | Option 2A: Bundled LGPL FFmpeg (`libopenh264`) | Option 2B: Bundled LGPL FFmpeg (`h264_mf` — Windows MFT) | Option 3: User-Supplied FFmpeg |
|---|---|---|---|---|
| **H.264 CPU Encoding Availability** | **Full:** `libx264` (CRF, CBR/VBR, High profile, B-frames, mature 1080p60 quality). | **CPU-only, Limited:** BSD-licensed OpenH264 software encoder. No true CRF mode (bitrate/QP only), Constrained Baseline / limited Main profile (no High profile or B-frames), weaker efficiency on sharp visualizer edges. | **Software + Hardware MFT:** Uses Windows Media Foundation (`-hw_encoding 0` = Microsoft H.264 **software** MFT, `-hw_encoding 1` = **hardware** MFT). **Not hardware-only.** Coarser rate control than `libx264`; output quality/profiles vary by Windows build & driver; absent on Windows N/KN without Media Feature Pack. | **Depends on user's build** (typically GPL with `libx264` from standard Windows builds). |
| **NVENC / QSV / AMF Support** | **Yes** (`h264_nvenc`, `h264_qsv`, `h264_amf` built with MIT/BSD headers). | **Yes** (when compiled in LGPL build). | **Yes** (native vendor encoders remain available alongside `h264_mf`, which can also route via vendor MFTs). | **Depends on user's build** (verified via Section 12.2 probe). |
| **First-Run UX** | **Best (zero setup):** Export works immediately out of the box. | **Good (zero setup)** for HW-capable PCs; weaker quality on CPU-only PCs. | **Good (zero setup)** on standard Windows 10/11; fails without Media Feature Pack on Windows N/KN. | **Poor:** Requires creators to find, download, extract, and configure `ffmpeg.exe`/`ffprobe.exe` before exporting or playing video backgrounds. |
| **Installer Size & Distribution Complexity** | **~80–150 MB** added payload. Easy reproducible builds; must host/provide corresponding source archive. | **~60–120 MB** payload. **High CI complexity:** strict LGPL-only build flags + OpenH264 binary redistribution setup. | **~60–100 MB** payload. **Moderate–High CI complexity:** strict LGPL-only build flags with `--enable-mediafoundation` (no external OpenH264 binary). | **0 MB** added payload. Simplest installer; higher support burden from mismatched user builds. |
| **Software Licensing Obligations (FFmpeg Binary)** | **GPL v2/v3:** License text, notices, build config, and **corresponding source code** (or written offer) for FFmpeg + `libx264`. | **LGPL v2.1/v3:** License text, notices, build config, corresponding FFmpeg source / relinking rights + OpenH264 BSD notices (if bundled). | **LGPL v2.1/v3:** License text, notices, build config, corresponding FFmpeg source / relinking rights. | **None for FFmpeg binary** (WaveStudio does not distribute FFmpeg). |
| **Effect on WaveStudio Proprietary Code (Approach A)** | Separate-process CLI/pipe (`std::process::Command`, never linked into C#/Rust) keeps WaveStudio proprietary as aggregation — *confirm with legal counsel prior to release*. | Separate-process CLI/pipe keeps WaveStudio proprietary — *confirm with legal counsel prior to release*. | Separate-process CLI/pipe keeps WaveStudio proprietary — *confirm with legal counsel prior to release*. | WaveStudio is wholly unaffected by FFmpeg's license. |
| **CPU Fallback Reliability (No Supported HW Encoder)** | **High (Best):** Consistent, high-quality CRF/rate-control H.264 CPU encoding across every Windows 10/11 machine including VMs. | **Weak / Limited:** Do **not** assume OpenH264 provides `libx264`-equivalent CRF or High-profile quality parity. | **Moderate / Variable:** Software MFT exists on standard Windows 10/11, but lacks `libx264` CRF fidelity and fails on Windows N/KN without Media Feature Pack. Must benchmark both `-hw_encoding 0` & `1`. | **Unpredictable:** Depends entirely on which build the user installed. |

#### Separate Pre-Release Review Items (Do Not Conflate)
1. **Software Copyright Licensing (GPL vs. LGPL vs. User-Supplied):** Governs source availability, notices, and distribution rules for FFmpeg and bundled encoder libraries (`libx264`, `libopenh264`, etc.).
2. **H.264 / AVC & AAC Codec Patent Licensing:** Independent of GPL/LGPL copyright. Review commercial H.264/AVC and AAC patent licensing obligations separately with legal counsel (and note Cisco's specific binary-download terms if evaluating OpenH264) before commercial release.
3. **Final Distribution Decision:** Remains **explicitly OPEN / UNDECIDED** until pre-release compliance review.

#### Practical Recommendation *(Non-Final)*
- **During Prototyping (A–C) & MVP Development:** Use **Option 3** (local developer-installed FFmpeg pointed to via Settings) so licensing review never blocks engineering progress.
- **For Public Distribution of a Proprietary Windows Creative Studio:** **Option 1 (Bundled standalone GPL FFmpeg CLI with `libx264`)** is the most practical technical choice because it delivers zero-setup UX and the only truly reliable, CRF-accurate CPU fallback across all user hardware — **provided** WaveStudio ships full GPL source/notice compliance for the bundled executable and legal review confirms the separate-process boundary and codec patent posture.
- *Before finalizing Option 1 vs. 2 vs. 3:* verify bundled font/template licenses as well.

---

## 13. Error Handling, Recovery, Logging, & Testing Strategy

### 13.1 Structured Error Taxonomy

| Category | Example | UX Treatment |
|---|---|---|
| `UserRecoverable` | Invalid numeric input, empty project name, disk full | Inline field validation or modal dialog with exact remediation. |
| `MediaMissing` | Moved/deleted audio, image, GIF, or video | Warning badge in Assets + hatched timeline clip + Preview banner + **Relink** button. Blocks export until resolved. |
| `HardwareUnavailable` | No DX12 GPU, NVENC unsupported | Non-blocking amber status pill (`WARP CPU` / encoder hidden or marked unavailable with tooltip). |
| `ExternalToolError` | Missing/invalid FFmpeg, encoder runtime failure | Actionable modal dialog showing stderr excerpt + Configure Path / Retry CPU actions. |
| `DataCorruption` | Malformed `project.json` or bad SQLite schema | Non-destructive refusal to overwrite + **Restore from Backup…** selector. |
| `InternalBug` | Caught Rust panic (`WS_ERR_INTERNAL_PANIC`), unhandled CLR exception | Log full stack trace to Serilog, preserve unsaved autosave if possible, show safe error dialog with "Open Log Folder". |

### 13.2 Unified Serilog Diagnostics
- Logs write to `%LocalAppData%\WaveStudio\Logs\wavestudio-YYYYMMDD.log` (rolling daily, 14-day retention, structured key-value template).
- Rust's `log`/`tracing` output forwards across `WsLogCallback` straight into Serilog with `[Source=RustEngine]` property so both C# and Rust events appear chronologically in one log file.
- Never log raw user media contents, credentials, or sensitive paths unnecessarily in crash exports.

### 13.3 Missing Media Relink Validation
Before applying a Relink replacement:
1. File exists and is readable.
2. Media category matches original asset (`Audio` → audio; `Video` → video; `Image` → static image; `GIF` → animated/static GIF).
3. Header decodes cleanly (`Symphonia`, `image`, or `ffprobe`).
4. If new media duration `< max(clip.sourceOutUs)` referencing it, show warning (*"New video is 8s; clip references 0–15s and will clamp/loop"*) and require confirmation.
5. Apply as an undoable command; re-run audio analysis if audio asset.

### 13.4 Automated TDD Testing Strategy

| Layer | Runner | Key Automated Test Suites |
|---|---|---|
| **Rust Core (`wavestudio-core`)** | `cargo test` | `TimeUs` arithmetic, aspect-ratio preservation (`16:9 ↔ 9:16 ↔ 1:1`), `Loop`/`HoldLastFrame`/`StopHide` source-time edge cases, `FixedDuration` vs `FullTrack` clip evaluation, modulation-ready property defaults. |
| **Rust Audio (`wavestudio-audio`)** | `cargo test` | Synthetic sine wave FFT peak accuracy (40 Hz → Bass, 1 kHz → Mid, 8 kHz → Treble), synthetic kick-drum beat detection accuracy, **scrub-vs-sequential Attack/Release determinism** (exact float parity), Output vs. Analysis bus mixing isolation (muted video audio excluded). |
| **Rust Render (`wavestudio-render`)** | `cargo test` | Headless `wgpu` (WARP) golden-frame tests: adjustment-layer `AllBelow` preserves Text above `BassPulse`; `SpecificTrack` isolates only targeted track; **Preview(t) == Export(t) pixel hash** at matching resolution; Beat Flash timing boundaries (`startUs`, `endUs`, `flashDurationMs`). |
| **Rust Media/Export (`wavestudio-media`, `wavestudio-export`)** | `cargo test` | FFmpeg discovery priority, version/capability parser, `-progress pipe:1` parser, command-line builder snapshots (all 4 encoders × presets × aspect ratios), file-size estimator sanity checks. |
| **C# Core & Storage** | `dotnet test` (xUnit) | `project.json` v1 round-trip serialization, schema migration v1→vN, atomic save & backup rotation (max 10), autosave + crash-recovery detection, SQLite Project Hub CRUD, Undo/Redo composite commands (including **Replace Project Audio Option A & B** undo). |
| **C# ViewModels & Shortcuts** | `dotnet test` (xUnit) | `IEngineBridge` mock tests for Preview/Timeline/Inspector/Export ViewModels, `ReplaceAudioDialog` change-summary accuracy, `ShortcutRegistry` text-input focus guard (`Space`, `Delete`, `Home`, `F` suppressed in TextBox). |
| **C# / Rust FFI Integration** | `dotnet test` (Integration) | Loads real `wavestudio_engine.dll`, ABI version check, error propagation, double-buffer frame transfer (see Prototype A). |
| **End-to-End UI & Export Check** | Manual / Scripted | Dark & Light theme visual inspection at `1920×1080`, `1280×720`, `1024×680`; real 1080p30 & 1080p60 MP4 export inspected via `ffprobe` for exact dimensions, FPS, `h264`, `yuv420p`, `aac`, and duration. |

---

## 14. Technical Risks & Prototype Validation Plan

Before committing to full MVP implementation plans, three **throwaway validation prototypes** must be built, run, benchmarked, and reported back. *(Keeping prototype code requires explicit review.)*

### 14.1 Risk Register

| Risk | Severity | Impact | Mitigation / Validation |
|---|---|---|---|
| `WriteableBitmap` RGBA→CPU readback latency at 1080p60 | **High** | Choppy Full-res preview on mid-range/laptop GPUs | Benchmark in **Prototype B**; default Preview Quality to `1/2` on iGPU; swizzle BGRA in GPU shader; keep `IPreviewSurface` ready for future `D3DImage`. |
| WARP software fallback speed on complex shaders | **Medium** | Slow preview on GPU-less VMs / legacy laptops | Benchmark in **Prototype B**; auto-suggest `1/4` Preview on WARP; warn user clearly in Export UI about slower software rendering while preserving quality. |
| FFmpeg stdout pipe seek & loop latency on H.264 backgrounds | **High** | Stutter/black frame on video loop wrap-around or scrubbing | Validate ring buffer + 8-frame `loop_preroll` + seek hysteresis in **Prototype C**. |
| C# / Rust FFI buffer races, leaks, or unhandled panics | **High** | Native crash bringing down WPF app | Stress-test C#-owned double buffers, `SafeHandle`, and `catch_unwind` in **Prototype A**. |
| A/V clock drift between `CPAL` audio and rendered video frames | **High** | Out-of-sync beats on 3–5+ min tracks | Drive preview frame clock from `CPAL` sample position and verify drift in **Prototype C**. |
| Orphaned `ffmpeg.exe` child processes on cancel/crash | **Medium** | Locked files / leaked CPU/RAM | Validate Windows Job Object / process-tree kill in **Prototype C**. |

### 14.2 Prototype Specifications & Pass/Fail Criteria

#### Prototype A — C# / Rust FFI Bridge & Ownership
- **Scope:** Minimal `wavestudio_engine.dll` + console/WPF harness loading via `[LibraryImport]`.
- **Tests:**
  1. ABI handshake (`ws_get_abi_version() == 1`) + deliberate mismatch error handling.
  2. Create & destroy `EngineSafeHandle` **1,000 times** — verify zero handle growth and flat private-byte memory plateau (`< 5 MB` variance after warmup).
  3. Transfer double-buffered `1920×1080` RGBA8 frames continuously across a worker thread and UI thread for 60 seconds — verify zero torn frames, zero access violations, zero race conditions (verified with sentinel row checksums).
  4. Trigger deliberate Rust `panic!()` and error returns — verify `WS_ERR_INTERNAL_PANIC` + exact thread-local message reaches Serilog without terminating the CLR.
- **Pass Criteria:** 100% pass across all 4 tests with zero crashes or leaks.

#### Prototype B — `wgpu` / WPF Preview Bridge & Benchmarks
- **Scope:** Rust renders an animated audio-reactive **Spectrum** visualizer (64 bars + Bass Pulse pass + text label) via DX12 `wgpu` → C# `WriteableBitmapPreviewSurface` → interactive WPF selection rectangle + drag handles overlaid on top.
- **Tests & Benchmarks:**
  1. Verify WPF overlays/handles render cleanly over the animated surface with zero airspace clipping, and dragging handles stays responsive.
  2. Capture separate timings: **GPU Render (ms)**, **Staging Readback (ms)**, **WPF Copy/Present (ms)**, **Total Frame (ms)**, and **Effective FPS** across:
     - Resolutions: `1080p30` and `1080p60` targets.
     - Preview Qualities: `Full` (`1920×1080`), `1/2` (`960×540`), `1/4` (`480×270`).
     - Hardware matrix: **NVIDIA dGPU**, **Intel iGPU**, and **Windows WARP software fallback** *(note: report whichever GPUs are physically present on the test machine and note unavailable hardware for follow-up).*
- **Pass Criteria:** Zero visual artifacts or airspace clipping; `>= 58 FPS` at `Full` on discrete GPU (or measured ceiling documented), `>= 55 FPS` at `1/2` on iGPU; WARP renders cleanly without crash and logs exact `ms/frame` to calibrate default Preview Quality heuristics.

#### Prototype C — FFmpeg / Audio / Video Sync & Looping
- **Scope:** Managed `ffmpeg.exe` pipe decodes a 1080p 10–15s H.264 looping video background while `Symphonia` + `CPAL` play a 3-minute audio track, computing live Bass/Mid/Treble + beat markers.
- **Tests:**
  1. Run continuous 3-minute playback measuring `video_frame_ts - audio_clock_ts`.
  2. Cross the video loop boundary **10+ times** — inspect for black frames or freezes.
  3. Perform 20 random forward/backward scrubs — measure time from seek request to first accurate synced frame.
  4. Force-cancel decode sessions and kill the app — verify zero orphan `ffmpeg.exe` processes remain.
  5. **Long-Form Chunked Audio & Cache Validation:** Validate provisional defaults (`128 MB` PCM LRU, `64 MB` spectrum LRU, `8 GB` disk cache cap, `30 s` checkpoint interval — all configurable via `WsEngineConfig`) across **15-minute, 1-hour, and 3-hour** audio test cases (both **cold-cache** and **warm-cache**), plus mono/stereo/5.1 downmix & non-48 kHz resampling, multiple projects, low-disk-space pause, cross-project LRU eviction protecting the active project, interrupted indexing + 2s pre-roll checkpoint resume (including VBR mismatch fallback), and cancellation.
  6. **Runtime Encoder Probing:** Probe `h264_nvenc`, `h264_qsv`, `h264_amf`, `libx264`, `libopenh264`, and `h264_mf` (both `-hw_encoding 0` software and `-hw_encoding 1` hardware modes) against pinned dev FFmpeg `7.1.x`.
- **Pass Criteria:** A/V drift within **`±20 ms`** over 3 minutes; **0 black frames** at loop boundaries; video seek recovery **`< 250 ms`**; **0 orphaned `ffmpeg.exe` processes**; long-form audio meets Section 9.7 cold & warm targets (LRU cache `<= 192 MB`, total Audio Engine RSS `<= 240/270/300 MB`, uncached NVMe seek `< 50 ms`, warm seek `< 5 ms`, clean checkpoint resume from `.part` headers).

---

## 15. Design Calls Made (For Quick Review)

The following minor engineering calls were settled directly while authoring this specification so a builder can plan without unnecessary ambiguity. Adjust any item if you prefer a different trade-off:

1. **BGRA8 Preview Readback Optimization:** Preview renders internally in `Rgba8Unorm` (identical to Export) and optionally performs a GPU BGRA swizzle during preview copy so WPF `WriteableBitmap(PixelFormats.Bgra32)` copies without a CPU channel-swizzle loop.
2. **Chunked Temporary M4A Audio for Export:** Streaming 4-second mixed `s16le` chunks into `Cache/export_<job_id>.m4a` before spawning the video encode eliminates Windows dual-pipe stdin deadlocks, bypasses the **4 GB RIFF WAV limit** on 3-hour mixes, keeps export audio RAM `<= 64 MB`, and lets CPU fallback retries reuse the already-encoded audio track.
3. **120 Hz Fixed FFT Analysis Grid (Paged + Compact Band Stream):** Guarantees mathematically identical Attack/Release/Smoothing values between sequential playback, arbitrary scrubbing, and offline export (`< 5 ms` envelope recompute even on 3-hour mixes).
4. **`SpecificTrack` Effect Ordering Rule (MVP):** Multiple `SpecificTrack` effects targeting the same track apply in ascending Effect `zOrder`; `SpecificTrack` selectors only list tracks stacked strictly below the Effect track.
5. **Chunked Disk-Backed `pcm16` + Bounded LRU Caches:** Stores decoded 48 kHz stereo audio as `i16` chunks on disk (`691 MB/hr`, `2.07 GB` for 3 hours) with bounded in-memory LRU caches (`128 MB` PCM + `64 MB` spectrum pages) and 30s `.part` checkpoints—removing any arbitrary MVP duration limit without loading multi-hour PCM into RAM.
6. **Direct-to-Dark Window Title Bar:** Use standard Windows window chrome with DWM dark-mode attribute (`DWMWA_USE_IMMUTABLE_DARK_MODE`) matching the active theme rather than building custom non-client hit-testing chrome in MVP.
7. **CommunityToolkit.Mvvm:** Adopted for source-generated `[ObservableProperty]` / `[RelayCommand]` to keep ViewModels concise and testable without pulling in any UI component suite.
8. **Project JSON Snapshots Across FFI:** Passing UTF-8 JSON snapshots (`ws_engine_apply_project_snapshot`) keeps the C ABI surface tiny and version-stable instead of mirroring deep C struct pointer graphs.
9. **Autosave Separation:** `project.autosave.json` writes separately from `project.json` so a crash mid-autosave can never corrupt the last clean saved project.
10. **FFmpeg Missing-Path Behavior:** Prototype C and MVP check bundled `<AppDir>\tools\ffmpeg\` first and SQLite user-configured path second; developers without bundled FFmpeg can point Settings directly at a local install, and `ffprobe`/`ffmpeg` are validated explicitly (>= 6.0) rather than assumed on `PATH`.
11. **Same-Track Non-Overlap & `FullTrack` Edit Rules:** Clips cannot overlap on a single track (simplifies collision handling, compositor Z-order, and audio mixing). Trimming or splitting a `FullTrack` clip converts it to `FixedDuration`; Replace Audio Option A preserves `startUs` on remaining `FullTrack` clips.
12. **Relative Asset Isolation on Duplicate / Template:** Duplicate Project and Create/Save Template copy `Relative` project-local `Assets/` files so deleting one project folder never breaks another project or template, while keeping external `Absolute` linked paths intact.
13. **Alpha-Masked `SpecificTrack` Beat Flash & Unified Short-Edge Text Scaling:** `SpecificTrack` Beat Flash masks to layer alpha so text/visualizers flash cleanly without solid boxes; text uses `min(target_width, target_height) / 1080.0` everywhere for aspect-switch and Preview/Export parity.
14. **`ProjectAudio` vs. `Entire Project` Duration:** `primaryAudioAssetId` anchors Replace Project Audio and `FullTrack` timing; `"ProjectAudio"` audio reactivity reads the summed Analysis Audio Bus; `"Entire Project"` export spans `max(clip.endUs)` across enabled clips on visible/unmuted tracks.

> [!NOTE]
> **Baseline Approval Status (2026-12-26):**
> - **APPROVED MVP BASELINE:** Architecture (Approach A), Workspace & Design System, C ABI v1, JSON/SQLite models, Long-Form Chunked Audio (with `SourceFingerprint`, deterministic ITU-R downmix & `rubato` resampling, mono `fft_overlap_tail_mono_f32[2048]`, separate LRU vs. RSS budgets, cold/warm reference targets, and provisional `128 MB`/`64 MB`/`8 GB`/`30 s` configurable defaults).
> - **DEV FFmpeg WORKFLOW APPROVED:** User-supplied/local FFmpeg (pinned dev reference `7.1.x`, floor `>= 6.0`) via Settings / `WAVESTUDIO_FFMPEG_DIR`.
> - **OPEN (Pre-Release):** Final FFmpeg distribution licensing (GPL vs. LGPL `libopenh264` vs. LGPL `h264_mf` vs. User-Supplied) and separate H.264/AAC patent review remain intentionally open.
> - **NEXT STEP:** Execute **Prototypes A–C** plan ([2026-12-26-prototypes-a-b-c.md](file:///d:/File%20Code/C%23Project/Wave%20Studio/docs/superpowers/plans/2026-12-26-prototypes-a-b-c.md)) before beginning full MVP implementation.
