using Serilog;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;
using WaveStudio.Core.Shortcuts;
using WaveStudio.Engine.Interop;
using WaveStudio.Storage.Persistence;
using WaveStudio.Storage.Sqlite;
using WaveStudio.Tests.ViewModels;
using WaveStudio.ViewModels;
using Xunit;

namespace WaveStudio.Tests.Integration;

public sealed class Phase1EndToEndTests : IDisposable
{
    private readonly string _tempRoot;

    public Phase1EndToEndTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WaveStudio_E2E_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task FullPhase1Lifecycle_CreateSnapshotRenderEditUndoSaveReopenAndRustLogs()
    {
        string dbPath = Path.Combine(_tempRoot, "wavestudio.db");
        string templatesRoot = Path.Combine(_tempRoot, "Templates");
        string projectsRoot = Path.Combine(_tempRoot, "Projects");
        string logFilePath = Path.Combine(_tempRoot, "wavestudio-e2e.log");
        Directory.CreateDirectory(projectsRoot);

        // 1. Configure Serilog file sink for unified C# + Rust log bridge verification.
        using var logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(logFilePath, shared: true)
            .CreateLogger();

        // 2. Bootstrap real SQLite storage + persistence services.
        SqliteDatabase db = new(dbPath);
        SchemaBootstrapper bootstrapper = new(db, templatesRoot);
        await bootstrapper.InitializeAsync();

        ProjectIndexRepository projectIndex = new(db);
        TemplateRepository templateRepo = new(db);
        PreferencesRepository prefsRepo = new(db);
        WorkspaceLayoutRepository layoutRepo = new(db);
        AtomicProjectSaver saver = new();
        LockFileGuard lockGuard = new();
        ProjectFolderService folderService = new(
            projectIndex,
            templateRepo,
            saver,
            lockGuard,
            new TestTempFolderDeletionService(),
            templatesRoot);

        // 3. Initialize real Rust wavestudio_engine.dll with Rust -> Serilog callback.
        List<string> rustLogLines = [];
        using NativeEngineBridge engineBridge = new();
        engineBridge.Initialize(WsEngineConfig.CreateDefault(), (level, target, msg) =>
        {
            string formatted = $"[Source=RustEngine] [{target}] {msg}";
            lock (rustLogLines)
            {
                rustLogLines.Add(formatted);
            }

            logger.Information("{RustLog}", formatted);
        });
        Assert.Equal(1u, engineBridge.AbiVersion);
        Assert.True(engineBridge.IsInitialized);

        // 4. Create project through MainWindowViewModel + ProjectHubViewModel.
        FakeDialogService dialogs = new()
        {
            NewProjectHandler = vm =>
            {
                vm.ProjectName = "E2E Night Pulse";
                vm.ParentDirectory = projectsRoot;
                vm.SelectedPreset = CanvasPreset.Landscape16x9;
                vm.SelectedFps = 60;
                return true;
            }
        };

        using MainWindowViewModel mainVm = new(
            projectIndex,
            templateRepo,
            prefsRepo,
            layoutRepo,
            saver,
            folderService,
            lockGuard,
            dialogs,
            new FakeFilePickerService(),
            new FakeToastService(),
            new FakeThemeController(),
            new DefaultShortcutRegistry(),
            engineBridge);

        await mainVm.InitializeAsync();
        await mainVm.Hub.NewProjectCommand.ExecuteAsync(null);

        Assert.True(mainVm.IsEditorActive);
        StudioWorkspaceViewModel workspace = mainVm.ActiveWorkspace!;
        string projectDir = workspace.ProjectDirectory;
        Assert.True(File.Exists(Path.Combine(projectDir, "project.json")));

        // 5. Render a real 1080p placeholder BGRA frame through PreviewFramePool.
        using (PreviewFramePool pool = new())
        {
            WsStatus renderStatus = engineBridge.RenderPreviewFrame(
                timeUs: 0,
                width: 1920,
                height: 1080,
                pool: pool,
                out WsFrameMetadata meta,
                bgraSwizzle: true);

            Assert.Equal(WsStatus.Ok, renderStatus);
            Assert.Equal(0L, meta.RenderedTimeUs);

            bool copied = pool.TryCopyFront((pixels, w, h, stride) =>
            {
                Assert.Equal(1920, w);
                Assert.Equal(1080, h);
                Assert.Equal(1920 * 4, stride);
                // Center pixel must match Spec dark CanvasStage matte #0D0E11 (BGRA: 0x11, 0x0E, 0x0D, 0xFF).
                int centerOffset = ((h / 2) * stride) + ((w / 2) * 4);
                Assert.Equal(0x11, pixels[centerOffset + 0]);
                Assert.Equal(0x0E, pixels[centerOffset + 1]);
                Assert.Equal(0x0D, pixels[centerOffset + 2]);
                Assert.Equal(0xFF, pixels[centerOffset + 3]);
            });
            Assert.True(copied);
        }

        // 6. Edit canvas preset 16:9 -> 9:16 via undoable Inspector command, Undo, Redo, and Atomic Save.
        workspace.Inspector.SelectedCanvasPreset = CanvasPreset.Portrait9x16;
        Assert.Equal(CanvasPreset.Portrait9x16, workspace.Project.Canvas.AspectPreset);
        Assert.True(workspace.IsDirty);
        Assert.True(workspace.CanUndo);

        workspace.Undo();
        Assert.Equal(CanvasPreset.Landscape16x9, workspace.Project.Canvas.AspectPreset);

        workspace.Redo();
        Assert.Equal(CanvasPreset.Portrait9x16, workspace.Project.Canvas.AspectPreset);

        bool saved = await workspace.SaveAsync();
        Assert.True(saved);
        Assert.False(workspace.IsDirty);
        Assert.NotEmpty(saver.ListBackups(projectDir));

        // 7. Reopen from SQLite Hub & verify persisted state.
        mainVm.ReleaseActiveWorkspace();
        Result<ProjectOpenResult> reopened = await folderService.OpenProjectAsync(projectDir);
        Assert.True(reopened.IsSuccess);
        Assert.Equal("E2E Night Pulse", reopened.Value.Project.Name);
        Assert.Equal(CanvasPreset.Portrait9x16, reopened.Value.Project.Canvas.AspectPreset);

        // 8. Clean native shutdown & verify Rust logs landed in Serilog log file.
        engineBridge.Dispose();
        logger.Dispose();

        Assert.NotEmpty(rustLogLines);
        Assert.True(File.Exists(logFilePath));
        string logText = File.ReadAllText(logFilePath);
        Assert.Contains("[Source=RustEngine]", logText);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // Ignore transient file lock cleanup in temp dir.
        }
    }

    private sealed class TestTempFolderDeletionService : IFolderDeletionService
    {
        public Result<bool> DeleteDirectory(string directoryPath, bool sendToRecycleBin)
        {
            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, recursive: true);
            }

            return Result<bool>.Ok(true);
        }
    }
}
