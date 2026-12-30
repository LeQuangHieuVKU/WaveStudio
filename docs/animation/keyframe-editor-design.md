# WaveStudio Hybrid Keyframe Editor — Architecture & UI Design

- **Status:** Implemented & Verified (`project.json` Schema v2)
- **Primary Components:**
  - `src/WaveStudio.ViewModels/Animation/AnimationInspectorViewModel.cs`
  - `src/WaveStudio.ViewModels/Animation/KeyframeTimelineViewModel.cs`
  - `src/WaveStudio.App/Views/InspectorPanelView.xaml`
  - `src/WaveStudio.App/Views/KeyframeTimelineView.xaml`
  - `src/WaveStudio.App/Controls/BezierCurveEditorControl.cs`
  - `src/WaveStudio.App/Controls/KeyframeTimelineCanvas.cs`
  - `src/WaveStudio.ViewModels/WorkspaceLayoutViewModel.cs`

---

## 1. Hybrid Editing Philosophy

WaveStudio uses a **two-surface hybrid keyframe workflow** designed to stay uncluttered during casual composition while offering precision multi-property timing control when needed:

1. **Compact Animation Inspector (Always Contextual, Right Panel):**
   - Embedded directly inside `InspectorPanelView` whenever a supported non-Audio clip is selected.
   - Displays a top **Hybrid Animation Bar** containing:
     - **Auto-Key ToggleButton** (`AUTO-KEY ON` vs `STATIC MODE`) with a red active record dot (`Keyframe.AutoKeyActive`).
     - **Live Playhead Timecode** (`MM:SS.mmm`) synchronized with the main transport.
     - **Timeline Drawer Toggle** (`Timeline` button) to expand or collapse the Keyframe Timeline drawer.
     - **Explicit Pre-Edit Behavior Hint** directly beneath the bar:
       - Auto-Key ON: *"Edits record/update keyframes at playhead"*
       - Auto-Key OFF: *"Edits update base value (or existing key at playhead)"*
   - Inline quick-keyframe diamond buttons sit directly beside Transform sliders (`Position`, `Scale`, `Rotation`, `Opacity`, `Anchor`, `Skew`), plus collapsible **Transform Animation**, **Appearance Animation**, **Effects Animation**, and **Easing & Curve** sections.
   - Each animated property row shows an animated indicator dot, live evaluated value at the current playhead, `<` Previous Keyframe, `◆` Add/Remove Keyframe at Playhead, `>` Next Keyframe, and `×` Clear Track.

2. **Expandable Keyframe Timeline Drawer (Dedicated Precision Surface):**
   - Sits directly above the main multi-track `TimelineView` inside `StudioWorkspaceView` (`UpperAndKeyframeGrid`, separated by a horizontal `GridSplitter`).
   - Left column is fixed at `220 px` to align vertically with the main Timeline's track headers, listing only animated property rows for the selected clip alongside live evaluated values and per-row Prev/Toggle/Next/Clear controls.
   - Right column hosts a synchronized `TimelineRulerControl` and custom `DrawingContext`-based `KeyframeTimelineCanvas`.
   - Provides clean empty states:
     - **No Clip Selected:** Prompts the user to select a clip on the timeline.
     - **Clip Selected, Zero Keyframes:** Shows one-click **Quick-Add** buttons (`+ Position`, `+ Scale`, `+ Opacity` for transformable visual clips, or top 3 clip-specific suggestions for Effect clips) plus a `+ Property` toolbar menu listing all supported properties for the clip.

---

## 2. Single Shared Clock & Bidirectional Synchronization

There is **zero duplicate clock** between the Preview transport, Main Timeline, Inspector, and Keyframe Timeline:

- `StudioWorkspaceViewModel.PlayheadUs` (canonical `Int64` microseconds) is the single source of truth.
- `KeyframeTimelineView`'s `TimelineRulerControl` binds directly to `PlayheadUs`, `Timeline.PixelsPerSecond`, `Timeline.HorizontalScrollOffset`, `Timeline.DurationUs`, `Timeline.WorkAreaStartUs/EndUs`, and `Timeline.BeatTimestampsUs`.
- Zoom (`Ctrl+Wheel`, `+`, `-`, `Fit`) and horizontal scroll propagate bidirectionally via `TimelineViewModel` (`OnTimelineSyncPropertyChanged`).
- **Selection Sync:** Selecting one or more keyframes on `KeyframeTimelineCanvas` raises `KeyframeTimelineViewModel.SelectionChanged`, which calls `Inspector.Animation.SyncSelectionFromTimeline(...)` to populate the Inspector's easing preset, interpolation mode, and Bezier handles. Committing an easing edit updates the clip model via `UpdateKeyframeEasingCommand` and refreshes both surfaces.
- **Zero-Rebuild 60 FPS Playhead Path:** `KeyframeTimelineViewModel.SetPlayheadUs(globalPlayheadUs)` and `AnimationInspectorViewModel.UpdatePlayhead(globalPlayheadUs)` update per-row `IsKeyedAtPlayhead`, `HasPrevious`, `HasNext`, and `CurrentValueDisplay` in place without rebuilding `Rows` or invalidating cached marker `StreamGeometry` objects.

---

## 3. Native WPF Bezier Curve Editor (`BezierCurveEditorControl`)

- Built with pure WPF `FrameworkElement` + `DrawingContext` (zero third-party libraries).
- Renders a 4×4 reference grid, dashed linear diagonal `(0,0) -> (1,1)`, sampled curve path (48 samples via `AnimationEvaluator.SampleBezierCurve`), fixed `P0`/`P3` endpoints, and draggable `P1`/`P2` tangent handles with dashed tangent vectors.
- Visual mode adaptation:
  - `CubicBezier` (editable): Curve stroke (`Keyframe.CurveStroke`), interactive `P1`/`P2` handles (`Keyframe.CurveHandle`), dragging updates `X1/Y1` or `X2/Y2` and automatically promotes the preset to `CustomBezier`.
  - `Linear`: Straight diagonal line (read-only handles).
  - `Hold`: Step-function polyline `(0,0) -> (1,0) -> (1,1)` stroked with `Keyframe.Hold` (read-only handles).
- Handle constraints and precision:
  - `X1`, `X2` coerced to `[0.0, 1.0]`.
  - `Y1`, `Y2` coerced to `[-2.0, 3.0]` (supporting spring overshoot and anticipation undershoot).
  - Quantized to `0.01` step by default, or `0.05` step while holding `Shift`.
  - Mouse release fires `CurveCommitted`, pushing a single coherent `UpdateKeyframeEasingCommand` onto `CommandHistory`.

---

## 4. Responsive Layout & Persistence (`WorkspaceLayoutViewModel`)

- **Drawer State:** `IsKeyframeTimelineExpanded` defaults to `false` (collapsed) so the standard 4-zone Studio layout remains clean until needed.
- **Height Clamping:** `KeyframeTimelineHeight` defaults to `200 px`, clamped strictly to `[120.0, 420.0]` px.
- **Responsive Viewport Protection:** Tested at `1280×720` and `1920×1080` (as well as narrow `< 1180 px` breakpoints). `WorkspaceLayoutViewModel.ApplyViewportSize` preserves `EstimatedPreviewWidth >= 420 px` (`MinPreviewWidth`) and caps `TimelineHeight` at `55%` of window height while maintaining the user's Keyframe Timeline drawer expansion and height.
- **SQLite Persistence:** Stored independently of `project.json` in `workspace_layouts`:
  - `is_keyframe_timeline_expanded INTEGER NOT NULL DEFAULT 0`
  - `keyframe_timeline_height REAL NOT NULL DEFAULT 200`
  - Backwards-compatible `ALTER TABLE` migration runs automatically in `SchemaBootstrapper.EnsureWorkspaceLayoutColumnsAsync`.

---

## 5. Dark & Light Semantic Design Tokens

All animation UI controls resolve brushes dynamically via `DynamicResource` (frozen `SolidColorBrush` entries), enabling instant runtime Dark/Light theme switching with 100% key-for-key parity and zero hardcoded hex colors in `Controls.xaml`:

| Semantic Token | Dark Theme (`Tokens.Dark.xaml`) | Light Theme (`Tokens.Light.xaml`) | Usage |
|---|---|---|---|
| `Keyframe.Diamond` | `#F59E0B` | `#D97706` | Active keyframe diamonds & animated property dots |
| `Keyframe.Selected` | `#3B82F6` | `#2563EB` | Selected keyframe fill highlight |
| `Keyframe.Hold` | `#A855F7` | `#9333EA` | Hold / Step square keyframe markers & hold curve stroke |
| `Keyframe.AutoKeyActive` | `#EF4444` | `#DC2626` | Auto-Keyframe ON indicator dot & active label |
| `Keyframe.CurveStroke` | `#38BDF8` | `#0284C7` | Bezier curve path & keyframe span connector lines |
| `Keyframe.CurveHandle` | `#F59E0B` | `#D97706` | Draggable Bezier `P1`/`P2` tangent handles |
| `Keyframe.RowActive` | `#1F3B82F6` | `#1A2563EB` | Highlight tint on property rows containing selected keys |

---

## 6. Keyboard, Mouse & Context Menu Interactions

### Canvas Interactions (`KeyframeTimelineCanvas`)
- **Left-Click Marker:** Select single keyframe (or `Ctrl+Click` to toggle multi-selection).
- **Horizontal Drag on Selected Marker(s):** Moves the entire selection in integer microseconds with live magnetic snapping (`ComputeSnappedDelta`) to:
  1. Current playhead (`SnapToPlayhead`, default ON, `8 px` threshold -> snaps with vertical guide + `"Playhead MM:SS.mmm"` pill).
  2. Stationary keyframes across all animated tracks on the clip (`SnapToNearbyKeyframes`, default ON -> `"Keyframe MM:SS.mmm"` pill).
  - Commits as a single atomic `MoveKeyframesCommand` on mouse-up; group-clamped at `>= 0 µs` to preserve relative spacing.
- **Drag Empty Space:** Rectangular marquee multi-select (`Ctrl+Drag` for additive marquee).
- **Click Empty Space:** Clears selection (unless `Ctrl` held) and seeks the shared playhead to the clicked timestamp.
- **Hover Marker:** Displays tooltip with Property Name, Global & Clip-Local timecodes, formatted value, and easing summary.
- **`Ctrl + Mouse Wheel`:** Zooms shared timeline centered on cursor X.
- **Mouse Wheel (no Ctrl):** Scrolls property rows vertically in sync with the left header `ScrollViewer`.

### Keyboard Shortcuts (when `KeyframeTimelineCanvas` has focus)
| Shortcut | Action | Undoable |
|---|---|---|
| `Delete` / `Backspace` | Delete all selected keyframes | Single `DeleteKeyframesCommand` |
| `Ctrl+C` | Copy selected keyframes with relative microsecond offsets | — |
| `Ctrl+V` | Paste copied keyframes starting at clip-local playhead | Single `PasteKeyframesCommand` |
| `Ctrl+D` | Duplicate selected keyframes (+250 ms offset) | Single `DuplicateKeyframesCommand` |
| `Left` / `Right` | Nudge selected keyframes by ±1 project frame | Single `MoveKeyframesCommand` |
| `Shift+Left` / `Shift+Right` | Nudge selected keyframes by ±10 project frames | Single `MoveKeyframesCommand` |
| `Escape` | Cancel active drag/marquee, or clear selection | — |

### Right-Click Context Menu
- **Easing Presets:** `Linear`, `Ease In`, `Ease Out`, `Ease In Out`, `Custom Bezier`, `Hold / Step` (applied atomically to all selected keyframes via `UpdateKeyframeEasingCommand`).
- **Clipboard & Edit:** `Copy (Ctrl+C)`, `Paste at Playhead (Ctrl+V)`, `Duplicate (Ctrl+D)`, `Delete (Delete)`.
- **Track Action:** `Clear Property Track` (removes all keyframes on the clicked row via `ClearPropertyTrackCommand`).
