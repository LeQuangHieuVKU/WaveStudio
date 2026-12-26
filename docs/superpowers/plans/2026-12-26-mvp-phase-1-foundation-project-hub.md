# WaveStudio MVP Phase 1 — Foundation, Design System, Project Hub & Studio Shell Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build WaveStudio's production foundation (`WaveStudio.sln` + `native/` Rust ABI v1 workspace), complete `project.json` v1 persistence/migrations/autosave/crash-recovery, SQLite Project Hub, Dark & Light Design System, and the native 4-zone Studio Editor shell with responsive resizing and all 12 MVP shortcuts.

**Architecture:** Clean layered .NET 10 LTS WPF MVVM application (`Core`, `Storage`, `Engine.Interop`, `ViewModels`, `App`, `Tests`) backed by the versioned C ABI v1 `wavestudio_engine.dll` (`native/crates/wavestudio-core` + `wavestudio-ffi`). `project.json` is the sole source of truth for project composition/timeline data; SQLite (`wavestudio.db`) stores strictly app-level catalog, templates, preferences, and workspace layouts. All Prototype A–C validated invariants (lazy DX12 init, `BitmapScalingMode="Linear"`, `Stop -> Join -> Dispose` shutdown order, `128 MiB`/`64 MiB`/`8 GiB`/`30 s` cache config defaults) are codified from day one.

**Tech Stack:** C# / .NET 10 LTS (`net10.0`, `net10.0-windows`, WPF + XAML), `CommunityToolkit.Mvvm`, `Microsoft.Data.Sqlite`, `Microsoft.Extensions.DependencyInjection`, `Serilog` + `Serilog.Sinks.File`, `xUnit`, Rust (`stable-x86_64-pc-windows-msvc`, `serde`, `serde_json`, `thiserror`).

**Spec:** [2026-12-26-wavestudio-mvp-design.md](file:///d:/File%20Code/C%23Project/Wave%20Studio/docs/superpowers/specs/2026-12-26-wavestudio-mvp-design.md)  
**Prototype Validation Report:** [prototype-a-b-c-report.md](file:///d:/File%20Code/C%23Project/Wave%20Studio/docs/superpowers/reports/prototype-a-b-c-report.md)

### Full 4-Phase MVP Roadmap (Context)
- **Phase 1 (This Plan):** Foundation (`src/` + `native/`), Design System (Dark/Light), Project Hub (SQLite + JSON v1 + Autosave/Recovery + Templates), & 4-Zone Studio Shell + 12 Shortcuts.
- **Phase 2:** Long-Form Audio Engine (`wavestudio-audio`), Media Assets (`wavestudio-media`), Missing Media Relink, Multi-Track Timeline Editor, & Guided Replace Project Audio.
- **Phase 3:** Unified `wgpu` Compositor (`wavestudio-render`), Circle/Spectrum/Waveform Visualizers, Adjustment-Layer Effects (`Bass Pulse`, `Beat Flash`), `cosmic-text`, Interactive Preview Overlays, & Live Inspector.
- **Phase 4:** Offline MP4 1080p Export (`wavestudio-export`), Runtime Hardware Encoder Detection & Explicit CPU Fallback, Export Dialog, & E2E Preview == Export Verification *(requires local FFmpeg 7.1.x to close live R-1 gate)*.

---

## Global Constraints

- Target platform: Windows 10/11 x64, `.NET 10 LTS` (`net10.0` / `net10.0-windows`), Rust `stable-x86_64-pc-windows-msvc`.
- NuGet dependencies strictly limited to Spec Section 5.2 (`Microsoft.Data.Sqlite`, `Serilog`, `Serilog.Sinks.File`, `Microsoft.Extensions.DependencyInjection`, `CommunityToolkit.Mvvm`, `xunit`, `Microsoft.NET.Test.Sdk`). Zero third-party WPF UI kits or docking libraries.
- C ABI v1: `WS_ABI_VERSION = 1`, `[LibraryImport("wavestudio_engine")]`, `struct_size` + `abi_version` headers, `catch_unwind` at every `extern "C"` boundary, `ws_free_string` for Rust-allocated UTF-8 strings, `ws_set_log_callback(null)` on shutdown.
- All timestamps use integer `i64` microseconds (`TimeUs`). All visual positions use normalized `[0..1]` coordinates; `visualizer.size` and `text.fontSize` scale by `min(w, h) / 1080.0`.
- `project.json` v1 is sole source of truth for timeline/tracks/clips; SQLite stores app-level metadata only (`projects`, `templates`, `app_preferences`, `workspace_layouts`, `asset_metadata_cache`, `schema_migrations`).
- Workspace layout, panel visibility, and Dark/Light theme persist in SQLite independently of `project.json`.
- Design system strictly follows Spec Section 3: Dark theme default, full Light parity via `DynamicResource` semantic tokens, 4px spacing scale, 1px structural borders, sharp radii (`0/2/4/6px`), monochrome vector icons (zero emojis, zero decorative gradients, zero fake/non-functional buttons).
- WPF Preview `Image` MUST set `RenderOptions.BitmapScalingMode="Linear"` (Prototype B finding); render worker threads MUST stop and `Join()` before disposing `PreviewFramePool` (Prototype A/B finding).
- Never modify or break `prototypes/` (leave existing validation artifacts intact).

## Review Focus

1. **Corrupted, truncated, or future-version (`schemaVersion > 1`) `project.json` on open** → must never overwrite the file; must return structured error and offer Backup restoration *(pinned in Task 2 & Task 3)*.
2. **Crash mid-save or mid-autosave (`.lock` + newer `project.autosave.json`)** → atomic `File.Replace` preserves `project.json`, `Backups/` rotates at max 10, and startup recovery dialog lets user recover without silent overwrite *(pinned in Task 3 & Task 5)*.
3. **Duplicate Project / Create from Template / Delete Project with mixed `Relative` (`Assets/`) and `Absolute` paths** → `Relative` files are copied cleanly into duplicates/templates so Recycle Bin deletion of one project never breaks another, while external `Absolute` links remain uncopied *(pinned in Task 3)*.
4. **Single-key shortcuts (`Space`, `Delete`, `Home`, `F`) & `Ctrl+Z/Y` while typing inside a `TextBox` or when a modal dialog is open** → single-key/editor shortcuts must be suppressed in text inputs and modals, `Ctrl+Z/Y` routed to native TextBox undo, and `Ctrl+S` commits focused binding before saving *(pinned in Task 6)*.
5. **Narrow window resize (`1920×1080` → `1024×680`) and manual vs. auto panel collapse** → Preview width must stay `>= 420px`, Assets auto-collapses below `1180px`, and restoring above `1280px` distinguishes user-collapsed from auto-collapsed state *(pinned in Task 6)*.

## File Structure Overview

```text
.gitignore                                       (add !src/bin/)
WaveStudio.sln
native/
├── Cargo.toml
└── crates/
    ├── wavestudio-core/                         (TimeUs, normalized coords, EngineProjectState IR, errors)
    └── wavestudio-ffi/                          (cdylib -> wavestudio_engine.dll, C ABI v1, log bridge)
src/
├── WaveStudio.Core/                             (Models, Serialization, Migrations, Commands, Shortcuts, Common)
├── WaveStudio.Storage/                          (Sqlite/*, Persistence/*, ProjectFolderService)
├── WaveStudio.Engine.Interop/                   (LibraryImport, SafeHandles, IEngineBridge, PreviewFramePool)
├── WaveStudio.ViewModels/                       (MainWindow, ProjectHub, StudioWorkspace, Dialogs/*)
└── WaveStudio.App/                              (App, Themes/*, Controls/*, Views/*, Services/*)
tests/
└── WaveStudio.Tests/                            (xUnit suites for Core, Storage, Interop, ViewModels, Shortcuts)
```

---

### Task 1: Production Solution, Rust ABI v1 Foundation, & Interop Bridge

**Files:**
- Modify: `.gitignore` (add `!src/bin/` below `bin/`)
- Create: `native/Cargo.toml`
- Create: `native/crates/wavestudio-core/Cargo.toml`, `src/{lib.rs,time.rs,error.rs,project_ir.rs}`
- Create: `native/crates/wavestudio-ffi/Cargo.toml`, `src/{lib.rs,abi.rs,logging.rs}`
- Create: `WaveStudio.sln`
- Create: `src/WaveStudio.Core/WaveStudio.Core.csproj`
- Create: `src/WaveStudio.Storage/WaveStudio.Storage.csproj`
- Create: `src/WaveStudio.Engine.Interop/WaveStudio.Engine.Interop.csproj`, `{NativeStructs.cs,NativeMethods.cs,EngineSafeHandle.cs,PreviewFramePool.cs,IEngineBridge.cs,NativeEngineBridge.cs}`
- Create: `src/WaveStudio.ViewModels/WaveStudio.ViewModels.csproj`
- Create: `src/WaveStudio.App/WaveStudio.App.csproj`
- Create: `tests/WaveStudio.Tests/WaveStudio.Tests.csproj`, `Interop/EngineBridgeContractTests.cs`

**Interfaces:**
- Produces (Rust `wavestudio_engine.dll` C ABI v1):
  - `WS_ABI_VERSION = 1`, `WsStatus` (`0..15`, `99`), `WsEngineConfig` (48 B with defaults `128 MiB`/`64 MiB`/`8 GiB`/`30 s`), `WsFrameMetadata` (24 B), `WsLogCallback`
  - `ws_get_abi_version`, `ws_set_log_callback`, `ws_get_last_error`, `ws_free_string`, `ws_engine_create`, `ws_engine_destroy`, `ws_engine_apply_project_snapshot(engine, revision, json_utf8, json_len, project_dir_utf8) -> WsStatus`, `ws_preview_render_frame(engine, time_us, width, height, out_ptr, out_len, out_stride, out_meta) -> WsStatus`
- Produces (C# `WaveStudio.Engine.Interop`):
  - `public interface IEngineBridge : IDisposable` (`uint AbiVersion`, `bool IsInitialized`, `void Initialize(WsEngineConfig config, Action<int, string, string>? logSink = null)`, `WsStatus ApplyProjectSnapshot(ulong revision, string projectJson, string projectDir)`, `WsStatus RenderPreviewFrame(long timeUs, uint width, uint height, PreviewFramePool pool, out WsFrameMetadata meta)`, `string GetLastError()`)
  - `public sealed class NativeEngineBridge : IEngineBridge`
  - `public sealed class PreviewFramePool : IDisposable` (16-byte aligned Front/Back grow-only buffers; requires worker join before `Dispose`)

- [ ] **Step 1: Update `.gitignore` with `!src/bin/` and scaffold `native/` workspace + failing Rust ABI tests**

Write `native/crates/wavestudio-ffi/tests/ffi_contract_tests.rs` asserting `ws_get_abi_version() == 1`, `WsEngineConfig` validation, `ws_engine_apply_project_snapshot` accepting valid JSON and rejecting invalid UTF-8/JSON (`WsStatus::ProjectParse`), and null-safe destroy/free.

- [ ] **Step 2: Run Rust tests to verify failure**

Run: `cargo test --manifest-path native/Cargo.toml`
Expected: FAIL.

- [ ] **Step 3: Implement `wavestudio-core` and `wavestudio-ffi`, then build release `wavestudio_engine.dll`**

Implement canonical `TimeUs` helpers, minimal `EngineProjectState` JSON deserialization (`schemaVersion`, `canvas`, `workArea`, `tracks`), `catch_unwind` FFI wrappers, and solid dark-canvas placeholder render in `ws_preview_render_frame`.

Run: `cargo test --manifest-path native/Cargo.toml --release; cargo build --manifest-path native/Cargo.toml -p wavestudio-ffi --release`
Expected: PASS (0 warnings); `native/target/release/wavestudio_engine.dll` produced.

- [ ] **Step 4: Scaffold `WaveStudio.sln`, 6 C# projects, and failing `EngineBridgeContractTests.cs`**

Assert ABI handshake, `sizeof(WsEngineConfig) == 48`, `sizeof(WsFrameMetadata) == 24`, `ApplyProjectSnapshot` round-trip, `PreviewFramePool` 1080p render & undersized buffer `BufferTooSmall`, and clean log callback registration/teardown.

- [ ] **Step 5: Implement `WaveStudio.Engine.Interop` and run tests**

Run: `dotnet test WaveStudio.sln -c Release`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 6: Commit**

```powershell
git add .gitignore WaveStudio.sln native/Cargo.toml native/Cargo.lock native/crates src tests
git commit -m "feat(foundation): scaffold production solution, Rust ABI v1 engine, and C# interop bridge"
```

---

### Task 2: Domain Models, `project.json` v1, Migrations, Undo/Redo, & Shortcut Registry (`WaveStudio.Core`)

**Files:**
- Create: `src/WaveStudio.Core/Common/{TimeUs.cs,AppError.cs,Result.cs}`
- Create: `src/WaveStudio.Core/Models/{CanvasSettings.cs,ModulatedFloat.cs,MediaAsset.cs,Track.cs,Clip.cs,EffectPayloads.cs,VisualizerPayload.cs,TextPayload.cs,Project.cs}`
- Create: `src/WaveStudio.Core/Media/AssetPathResolver.cs`
- Create: `src/WaveStudio.Core/Serialization/ProjectSerializer.cs`
- Create: `src/WaveStudio.Core/Migrations/{IProjectMigration.cs,ProjectMigrator.cs}`
- Create: `src/WaveStudio.Core/Commands/{IUndoableCommand.cs,CompositeCommand.cs,CommandHistory.cs}`
- Create: `src/WaveStudio.Core/Shortcuts/{ShortcutBinding.cs,IShortcutRegistry.cs,DefaultShortcutRegistry.cs}`
- Test: `tests/WaveStudio.Tests/Core/{ProjectSerializationTests.cs,ProjectMigrationTests.cs,CommandHistoryTests.cs,ShortcutRegistryTests.cs}`

**Interfaces:**
- Consumes: .NET 10 BCL (`System.Text.Json`).
- Produces:
  - `Project` (`CurrentSchemaVersion = 1`), `CanvasPreset` (`Landscape16x9`, `Portrait9x16`, `Square1x1`), `TimingBehavior` (`FixedDuration`, `FullTrack`), `EndBehavior` (`Loop`, `HoldLastFrame`, `StopHide`), `ModulatedFloat`, `VideoAudioSettings` (defaults: `Enabled = false`, `Volume = 1.0`, `IncludeInAnalysisMix = false`)
  - `ProjectSerializer.Serialize(Project) -> string`, `ProjectSerializer.Deserialize(string json) -> Result<Project>`
  - `ProjectMigrator.MigrateToCurrent(string rawJson, Func<int, string, string>? onPreMigrateBackup = null) -> Result<MigrationOutcome>` (refuses `schemaVersion > CurrentSchemaVersion` without modifying input; runs forward-only `IProjectMigration` chain when `< Current`)
  - `CommandHistory` (`Execute`, `Undo`, `Redo`, `CanUndo`, `CanRedo`, `UndoDescription`, `RedoDescription`, `StateChanged`)
  - `IShortcutRegistry` (all 12 MVP shortcuts from Spec Section 4.2, `LoadOverridesJson`, `ExportOverridesJson`, `TryResolve(KeyGesture, ShortcutScope, bool isTextInputFocused, bool isModalOpen)`)
  - `AssetPathResolver.Resolve(MediaAsset, string projectDir) -> string`

- [ ] **Step 1: Write failing xUnit tests in `tests/WaveStudio.Tests/Core/`**

Assert:
- `ProjectJsonV1_RoundTripsAll7TrackTypesAndDefaults`: round-trips Spec Section 8.2 annotated JSON preserving `TimeUs`, `ModulatedFloat`, `VideoAudioSettings` muted + excluded from analysis by default, `BassPulse` & `BeatFlash` targeting, and normalized coordinates.
- `CanvasPresetSwitch_PreservesNormalizedLayoutWithoutResettingLayers`: switching `16:9 -> 9:16 -> 1:1` updates dimensions (`1920x1080 -> 1080x1920 -> 1080x1080`) while preserving clip transforms, crop, and `FitMode`.
- `Migrator_RejectsFutureSchemaVersionAndCorruptedJsonNonDestructively`: `schemaVersion: 99` returns `DataCorruption` / unsupported-version error; malformed JSON returns structured error without throwing.
- `Migrator_RunsMigrationChainAndInvokesPreMigrateBackup`: synthetic `v0 -> v1` migration calls backup hook before transforming.
- `CommandHistory_ExecutesUndoesRedoesAndClearsRedoOnNewAction`: verifies composite command atomicity and descriptions.
- `ShortcutRegistry_ContainsAll12MvpShortcutsAndRespectsTextInputAndModalGuards`: `Space`/`Delete`/`Home`/`F` suppressed when `isTextInputFocused == true`; all editor shortcuts blocked when `isModalOpen == true`; `Ctrl+S` allowed in text input (flags commit-first); JSON overrides round-trip cleanly.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~WaveStudio.Tests.Core"`
Expected: FAIL.

- [ ] **Step 3: Implement `WaveStudio.Core` models, serializer, migrator, `CommandHistory`, `AssetPathResolver`, and `DefaultShortcutRegistry`**

- [ ] **Step 4: Run tests to verify pass**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~WaveStudio.Tests.Core" -c Release`
Expected: PASS (0 warnings).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.Core tests/WaveStudio.Tests/Core
git commit -m "feat(core): add project.json v1 models, migrations, undo/redo, and shortcut registry"
```

---

### Task 3: SQLite Workspace Catalog, Atomic Saving, Backups, Autosave & Crash Recovery (`WaveStudio.Storage`)

**Files:**
- Create: `src/WaveStudio.Storage/Sqlite/{SqliteDatabase.cs,SchemaBootstrapper.cs,ProjectIndexRepository.cs,TemplateRepository.cs,PreferencesRepository.cs,WorkspaceLayoutRepository.cs}`
- Create: `src/WaveStudio.Storage/Persistence/{AtomicProjectSaver.cs,BackupRotator.cs,AutosaveCoordinator.cs,LockFileGuard.cs,ProjectFolderService.cs}`
- Test: `tests/WaveStudio.Tests/Storage/{SqliteStorageTests.cs,AtomicPersistenceAndRecoveryTests.cs,ProjectFolderWorkflowTests.cs}`

**Interfaces:**
- Consumes: `WaveStudio.Core` (`Project`, `ProjectSerializer`, `ProjectMigrator`, `AssetPathResolver`, `Result<T>`).
- Produces:
  - `SqliteDatabase` + `SchemaBootstrapper` (exact 6 tables from Spec Section 8.4: `schema_migrations`, `projects`, `templates`, `app_preferences`, `workspace_layouts`, `asset_metadata_cache`, seeded with 3 built-in starter templates)
  - `IProjectIndexRepository`, `ITemplateRepository`, `IPreferencesRepository`, `IWorkspaceLayoutRepository`
  - `AtomicProjectSaver.SaveAtomic(string projectDir, Project project, int maxBackups = 10) -> Result<string>` (`project.json.tmp` → `Flush(true)` → rotate `Backups/project-YYYYMMDD-HHMMSS.json` max 10 → `File.Replace` → delete `project.autosave.json`)
  - `AutosaveCoordinator` (writes `project.autosave.json` only when dirty; never modifies `project.json`)
  - `LockFileGuard` (`AcquireLock`, `ReleaseLock`, `DetectRecoveryState(projectDir) -> RecoveryState`)
  - `ProjectFolderService` (`CreateProject`, `OpenProject`, `DuplicateProject`, `RenameProject`, `DeleteProject(bool deleteFolderToRecycleBin)`, `SaveAsTemplate`, `CreateFromTemplate`, `ListBackups`, `RestoreFromBackup`)

- [ ] **Step 1: Write failing tests in `tests/WaveStudio.Tests/Storage/`**

Assert:
- `SqliteBootstrapper_CreatesAll6SpecTablesAndIdempotentlyReopens`: verifies all 6 tables, indexes, and 3 built-in templates; verifies `projects` table contains metadata only (no timeline JSON).
- `WorkspaceLayoutAndPreferences_PersistIndependentlyOfProjectJson`: saving/resetting layout & theme (`Dark`/`Light`), FFmpeg path, and provisional cache budgets (`128 MiB`/`64 MiB`/`8 GiB`/`30 s`) round-trips cleanly.
- `AtomicSave_RotatesBackupsAtMax10AndClearsAutosave`: saving 12 times keeps exactly 10 newest backups in `Backups/`, deletes `project.autosave.json`, and leaves zero `.tmp` files.
- `CrashRecovery_DetectsStaleLockAndNewerAutosaveWithoutOverwritingProjectJson`: simulates crash (`.lock` + newer `project.autosave.json`), confirms `DetectRecoveryState` returns `AutosaveAvailable`, and confirms corrupted `project.json` offers `ListBackups()` + `RestoreFromBackup()` without overwriting the corrupted file.
- `DuplicateAndTemplate_CopyRelativeAssetsAndKeepAbsoluteLinks`: creates project with 1 `Relative` file inside `Assets/` and 1 external `Absolute` file; duplicates project and creates template; deletes original project folder; verifies duplicate and template still resolve both assets cleanly.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~WaveStudio.Tests.Storage"`
Expected: FAIL.

- [ ] **Step 3: Implement `WaveStudio.Storage` SQLite repositories, atomic saver, lock/recovery guard, and `ProjectFolderService`**

Use `Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(..., RecycleOption.SendToRecycleBin)` (or Win32 `SHFileOperation` / `IFileOperation`) for safe Recycle Bin deletion with a test-safe abstraction `IFolderDeletionService`.

- [ ] **Step 4: Run tests to verify pass**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~WaveStudio.Tests.Storage" -c Release`
Expected: PASS (0 warnings).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.Storage tests/WaveStudio.Tests/Storage
git commit -m "feat(storage): add SQLite hub catalog, atomic project save, backups, and crash recovery"
```

---

### Task 4: Design System — Dark & Light Semantic Tokens, Icons, & Reusable Controls (`WaveStudio.App`)

**Files:**
- Create: `src/WaveStudio.App/Themes/Tokens.Dark.xaml`
- Create: `src/WaveStudio.App/Themes/Tokens.Light.xaml`
- Create: `src/WaveStudio.App/Themes/TypographyAndSpacing.xaml`
- Create: `src/WaveStudio.App/Themes/Icons.xaml`
- Create: `src/WaveStudio.App/Themes/Controls.xaml`
- Create: `src/WaveStudio.App/Services/{IThemeService.cs,ThemeService.cs,DwmTitleBarHelper.cs}`
- Create: `src/WaveStudio.App/Controls/{ScrubbableNumberBox.cs,PanelHeaderControl.xaml,PanelHeaderControl.xaml.cs,ColorSwatchPicker.xaml,ColorSwatchPicker.xaml.cs}`
- Test: `tests/WaveStudio.Tests/App/DesignSystemTokenParityTests.cs`

**Interfaces:**
- Consumes: Spec Section 3.1–3.5 exact hex values, typography, 4px spacing, sharp radii (`0/2/4/6px`).
- Produces:
  - `Tokens.Dark.xaml` & `Tokens.Light.xaml` defining 100% identical semantic key sets (`Surface.*`, `Border.*`, `Text.*`, `Accent.*`, `Status.*`, `Track.*`, `Timeline.*`).
  - `IThemeService` (`AppTheme CurrentTheme`, `void ApplyTheme(AppTheme theme, Window? window = null)`, swaps merged `ResourceDictionary` at runtime + sets `DWMWA_USE_IMMUTABLE_DARK_MODE`).
  - Reusable controls: `ScrubbableNumberBox` (drag scrub, Shift `0.1×` fine mode, double-click direct edit, unit suffix), `PanelHeaderControl`, `ColorSwatchPicker`.

- [ ] **Step 1: Write failing token-parity test `DesignSystemTokenParityTests.cs`**

Parse `Tokens.Dark.xaml` and `Tokens.Light.xaml` via `XDocument` and assert:
- Exact key parity (zero keys present in Dark missing in Light or vice versa).
- All 34 mandatory Spec Section 3.1 semantic keys exist (`Surface.Window`, `Surface.Panel`, `Surface.PanelElevated`, `Surface.CanvasStage`, `Surface.TimelineLane`, `Surface.TimelineLaneAlt`, `Surface.Input`, `Surface.OverlayScrim`, `Border.Subtle`, `Border.Default`, `Border.Focus`, `Border.Splitter`, `Text.Primary`, `Text.Secondary`, `Text.Muted`, `Text.OnAccent`, `Accent.Primary`, `Accent.Hover`, `Accent.Pressed`, `Accent.SubtleFill`, `Status.Success`, `Status.Warning`, `Status.Error`, `Status.Info`, `Track.Audio`, `Track.Image`, `Track.Gif`, `Track.Video`, `Track.Visualizer`, `Track.Effect`, `Track.Text`, `Timeline.WaveformFill`, `Timeline.BeatMarker`, `Timeline.Playhead`, `Timeline.WorkArea`, `Timeline.ClipSelectedBorder`, `Timeline.EffectTargetHighlight`).
- Zero emoji characters in `Icons.xaml` and `Controls.xaml`.

- [ ] **Step 2: Run test to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~DesignSystemTokenParityTests"`
Expected: FAIL.

- [ ] **Step 3: Implement all Theme XAML dictionaries, `ThemeService`, `DwmTitleBarHelper`, and custom controls**

Style every button variant (`Primary`, `Secondary`, `Ghost`, `Danger`, `Icon`, `Toggle`) with Default/Hover/Pressed/Disabled/Focus states, crisp 1px borders, sharp radii (`0/2/4/6px`), and `120–160 ms` transitions gated on `SystemParameters.ClientAreaAnimation`.

- [ ] **Step 4: Run build & tests to verify pass**

Run: `dotnet build WaveStudio.sln -c Release; dotnet test WaveStudio.sln --filter "FullyQualifiedName~DesignSystemTokenParityTests" -c Release --no-build`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.App/Themes src/WaveStudio.App/Services src/WaveStudio.App/Controls tests/WaveStudio.Tests/App
git commit -m "feat(ui): add Dark/Light semantic design tokens, vector icons, and reusable studio controls"
```

---

### Task 5: Project Hub ViewModels, Views, & Core Dialogs (`WaveStudio.ViewModels` + `WaveStudio.App`)

**Files:**
- Create: `src/WaveStudio.ViewModels/{MainWindowViewModel.cs,ProjectHubViewModel.cs,ProjectCardViewModel.cs,TemplateCardViewModel.cs}`
- Create: `src/WaveStudio.ViewModels/Dialogs/{NewProjectDialogViewModel.cs,ConfirmDeleteProjectViewModel.cs,SaveAsTemplateDialogViewModel.cs,CrashRecoveryDialogViewModel.cs,UnsavedChangesDialogViewModel.cs,SettingsDialogViewModel.cs}`
- Create: `src/WaveStudio.ViewModels/Services/{IDialogService.cs,IFilePickerService.cs,IToastService.cs}`
- Create: `src/WaveStudio.App/Views/{ProjectHubView.xaml,ProjectHubView.xaml.cs}`
- Create: `src/WaveStudio.App/Views/Dialogs/{NewProjectDialog.xaml,ConfirmDeleteProjectDialog.xaml,SaveAsTemplateDialog.xaml,CrashRecoveryDialog.xaml,UnsavedChangesDialog.xaml,SettingsDialog.xaml}` (+ `.xaml.cs`)
- Test: `tests/WaveStudio.Tests/ViewModels/ProjectHubViewModelTests.cs`

**Interfaces:**
- Consumes: `WaveStudio.Storage` (`IProjectIndexRepository`, `ITemplateRepository`, `IPreferencesRepository`, `ProjectFolderService`), `WaveStudio.Core` (`Project`, `CanvasPreset`).
- Produces:
  - `MainWindowViewModel` (switches `ActiveShell` between `ProjectHub` and `StudioWorkspace` while keeping active project live in memory; exposes `HasActiveProject`, `ReturnToEditorCommand`, `NavigateToHubCommand`)
  - `ProjectHubViewModel` (Tabs: `Recent | All | Templates`, live search filter, sort `LastModified | Name | Created`, Grid/List view toggle, Create/Open/Duplicate/Rename/Delete/SaveAsTemplate/CreateFromTemplate commands, explicit `IsLoading`, `IsEmpty`, `ErrorMessage` states)
  - `SettingsDialogViewModel` (Theme `Dark|Light`, user-configured FFmpeg/ffprobe paths, GPU/CPU render adapter preference, `auto_cpu_encoder_fallback`, autosave interval, disk cache cap)

- [ ] **Step 1: Write failing ViewModel tests in `ProjectHubViewModelTests.cs`**

Assert:
- `Hub_FiltersBySearchAndSortsByLastModifiedNameCreated`
- `CreateProject_CreatesFolderIndexesInSqliteAndOpensEditor`
- `ReturnToHub_PreservesActiveProjectStateAndUnsavedDirtyFlag`
- `OpenDifferentProjectWhileDirty_PromptsUnsavedChangesDialog`
- `DuplicateAndCreateFromTemplate_DoNotMutateSourceProjectOrTemplate`
- `CrashRecovery_OffersRecoverAutosaveOrOpenLastSaved`

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~ProjectHubViewModelTests"`
Expected: FAIL.

- [ ] **Step 3: Implement Project Hub ViewModels, Dialog ViewModels, and WPF Views**

Ensure every dialog binds `Enter` (IsDefault) and `Escape` (IsCancel), displays clear inline validation errors, and uses only `DynamicResource` design tokens.

- [ ] **Step 4: Run build & tests to verify pass**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~ProjectHubViewModelTests" -c Release`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.ViewModels src/WaveStudio.App/Views tests/WaveStudio.Tests/ViewModels
git commit -m "feat(hub): add Project Hub, templates, crash recovery, and settings dialogs"
```

---

### Task 6: Four-Zone Studio Editor Shell, Responsive Layout, & 12-Shortcut System

**Files:**
- Create: `src/WaveStudio.ViewModels/{StudioWorkspaceViewModel.cs,WorkspaceLayoutViewModel.cs,InspectorShellViewModel.cs}`
- Create: `src/WaveStudio.App/Services/{IPreviewSurface.cs,WriteableBitmapPreviewSurface.cs,KeyboardShortcutService.cs,DialogService.cs,FilePickerService.cs,ToastService.cs}`
- Create: `src/WaveStudio.App/Views/{StudioWorkspaceView.xaml,StudioWorkspaceView.xaml.cs,MainWindow.xaml,MainWindow.xaml.cs}`
- Test: `tests/WaveStudio.Tests/ViewModels/{WorkspaceLayoutTests.cs,KeyboardShortcutGuardTests.cs}`

**Interfaces:**
- Consumes: `IWorkspaceLayoutRepository`, `IShortcutRegistry`, `CommandHistory`, `IEngineBridge`, `IThemeService`, `MainWindowViewModel`.
- Produces:
  - `StudioWorkspaceView` implementing exact Spec Section 2.3 4-Zone WPF `Grid` + native `GridSplitter`s:
    - Top Bar (`40px`): `← Hub`, Project Name + `*`, File menu, Undo/Redo with tooltips, Canvas badge (`16:9 • 1920×1080 • 60 FPS`, opens Project Settings), Preview Quality (`Full | 1/2 | 1/4`), Render Backend status pill, Panel toggles, Theme toggle, Export button (shows honest Phase 4 status tooltip/dialog — zero silent dead clicks!).
    - Left Panel (`Assets | Layers` tabs, default `280px`, min `220`, max `440`, collapsible to `24px` restore strip).
    - Center Preview Stage (`*`, min `420×260`) hosting `WriteableBitmapPreviewSurface` with **`RenderOptions.BitmapScalingMode="Linear"`** + Transport Bar (`Home`, `Space`, Stop, Loop, monospace `MM:SS.mmm / MM:SS.mmm`, Fit `F`).
    - Right Contextual Inspector (default `320px`, min `260`, max `480`, collapsible to `24px` restore strip; live Project Settings editing for Canvas Preset `16:9`/`9:16`/`1:1` + FPS `30`/`60` + clean Empty state for unselected clips).
    - Bottom Timeline Zone (default `280px`, min `180`, max `55%` window height, vertically resizable via horizontal `GridSplitter`, toolbar + track list + zoom/snap/Work Area shell ready for Phase 2).
  - `WorkspaceLayoutViewModel` (debounced `500 ms` SQLite persistence, `ResetLayoutCommand` `Ctrl+Shift+R`, responsive breakpoints `>= 1600`, `1280–1599`, `1024–1279` auto-collapse distinguishing user-collapsed vs. auto-collapsed).
  - `KeyboardShortcutService` wiring all 12 MVP shortcuts with strict focus guard.

- [ ] **Step 1: Write failing tests in `WorkspaceLayoutTests.cs` and `KeyboardShortcutGuardTests.cs`**

Assert:
- `ResponsiveBreakpoints_AutoCollapseAssetsBelow1180AndRestoreOnlyAutoCollapsed`: shrinking `1920 -> 1100` auto-collapses Assets while keeping Preview `>= 420px`; expanding back to `1600` reopens Assets unless user manually collapsed it.
- `ResetLayout_RestoresDefaultZoneProportionsAndPersistsToSqlite`: `280 / 320 / 280` restored & saved.
- `FocusGuard_BlocksSingleKeyShortcutsInTextBoxAndAllEditorShortcutsInModal`: verifies all 12 shortcuts across `Editor`, `TextInputFocused`, and `ModalOpen` states; verifies `Ctrl+S` triggers binding commit before save.

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test WaveStudio.sln --filter "FullyQualifiedName~WorkspaceLayoutTests|FullyQualifiedName~KeyboardShortcutGuardTests"`
Expected: FAIL.

- [ ] **Step 3: Implement `StudioWorkspaceViewModel`, `WorkspaceLayoutViewModel`, `WriteableBitmapPreviewSurface`, `KeyboardShortcutService`, `StudioWorkspaceView.xaml`, and `MainWindow.xaml`**

- [ ] **Step 4: Run build & tests to verify pass**

Run: `dotnet test WaveStudio.sln -c Release`
Expected: PASS (0 warnings, 0 errors).

- [ ] **Step 5: Commit**

```powershell
git add src/WaveStudio.ViewModels src/WaveStudio.App tests/WaveStudio.Tests/ViewModels
git commit -m "feat(studio): add 4-zone WPF workspace shell, responsive layout persistence, and 12 shortcuts"
```

---

### Task 7: DI Composition, Unified Serilog + Rust Log Bridge, & End-to-End Phase 1 Verification

**Files:**
- Modify: `src/WaveStudio.App/App.xaml` & `src/WaveStudio.App/App.xaml.cs`
- Modify: `src/WaveStudio.App/WaveStudio.App.csproj` (copy `native/target/release/wavestudio_engine.dll` to output via `CopyToOutputDirectory="PreserveNewest"`)
- Test: `tests/WaveStudio.Tests/Integration/Phase1EndToEndTests.cs`

**Interfaces:**
- Consumes: All Phase 1 modules (`Core`, `Storage`, `Engine.Interop`, `ViewModels`, `App`, `wavestudio_engine.dll`).
- Produces: Complete launchable `WaveStudio.App.exe` wired via `Microsoft.Extensions.DependencyInjection`, rolling Serilog log file (`%LocalAppData%\WaveStudio\Logs\wavestudio-YYYYMMDD.log`) receiving `[Source=RustEngine]` callbacks, and strict `Stop -> Join -> Dispose` + `ws_set_log_callback(null)` shutdown.

- [ ] **Step 1: Write failing integration test `Phase1EndToEndTests.cs`**

Assert full lifecycle against real `wavestudio_engine.dll` + temp SQLite + temp project folder: create project → serialize & push snapshot to Rust (`WsStatus.Ok`) → render placeholder 1080p frame into `PreviewFramePool` → edit canvas preset `16:9 -> 9:16` via Undoable command → undo → atomic save + backup rotation → reopen from SQLite Hub → clean shutdown with Rust log lines captured in Serilog.

- [ ] **Step 2: Implement DI container, Serilog + Rust log bridge, and shutdown hook in `App.xaml.cs`**

- [ ] **Step 3: Run full Rust + .NET test suites and smoke-launch `WaveStudio.App.exe`**

Run:
```powershell
cargo test --manifest-path native/Cargo.toml --release
cargo build --manifest-path native/Cargo.toml -p wavestudio-ffi --release
dotnet build WaveStudio.sln -c Release
dotnet test WaveStudio.sln -c Release --no-build --logger "console;verbosity=normal"
```
Expected: 100% PASS, 0 warnings, 0 errors. Verify `WaveStudio.App.exe` launches cleanly to Project Hub, switches Dark ↔ Light theme smoothly, creates & opens a project into the 4-zone Studio shell, resizes smoothly from `1920×1080` down to `1024×680`, and closes with exit code `0` and structured Serilog logs on disk.

- [ ] **Step 4: Commit**

```powershell
git add src/WaveStudio.App tests/WaveStudio.Tests/Integration
git commit -m "feat(app): wire DI, unified Serilog/Rust logging, and Phase 1 integration tests"
```
