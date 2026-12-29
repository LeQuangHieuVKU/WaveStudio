using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;
using WaveStudio.Core.Shortcuts;
using WaveStudio.ViewModels;
using WaveStudio.ViewModels.Dialogs;
using WaveStudio.ViewModels.Services;
using Xunit;

namespace WaveStudio.Tests.ViewModels;

public sealed class ProjectHubViewModelTests
{
    [Fact]
    public async Task Hub_FiltersBySearchAndSortsByLastModifiedNameCreated()
    {
        TestHubHarness harness = new();
        DateTimeOffset t0 = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

        harness.SeedProject("p1", "Zeta Mix", t0.AddDays(1), t0.AddDays(3));
        harness.SeedProject("p2", "Alpha Visualizer", t0.AddDays(2), t0.AddDays(2));
        harness.SeedProject("p3", "Beta LoFi", t0.AddDays(3), t0.AddDays(1));

        await harness.MainVm.InitializeAsync();
        harness.MainVm.Hub.ActiveTab = ProjectHubTab.All;

        // Default: LastModified descending -> p1, p2, p3
        Assert.Equal(["Zeta Mix", "Alpha Visualizer", "Beta LoFi"], harness.MainVm.Hub.Projects.Select(p => p.Name));

        // Sort by Name ascending -> Alpha, Beta, Zeta
        harness.MainVm.Hub.SortMode = ProjectSortMode.Name;
        Assert.Equal(["Alpha Visualizer", "Beta LoFi", "Zeta Mix"], harness.MainVm.Hub.Projects.Select(p => p.Name));

        // Sort by Created descending -> Beta, Alpha, Zeta
        harness.MainVm.Hub.SortMode = ProjectSortMode.Created;
        Assert.Equal(["Beta LoFi", "Alpha Visualizer", "Zeta Mix"], harness.MainVm.Hub.Projects.Select(p => p.Name));

        // Search filter
        harness.MainVm.Hub.SearchQuery = "lofi";
        Assert.Single(harness.MainVm.Hub.Projects);
        Assert.Equal("Beta LoFi", harness.MainVm.Hub.Projects[0].Name);
        Assert.False(harness.MainVm.Hub.IsSearchEmpty);

        // Non-matching search
        harness.MainVm.Hub.SearchQuery = "nonexistent";
        Assert.Empty(harness.MainVm.Hub.Projects);
        Assert.True(harness.MainVm.Hub.IsSearchEmpty);

        harness.MainVm.Hub.ClearSearchCommand.Execute(null);
        Assert.Equal(3, harness.MainVm.Hub.Projects.Count);
    }

    [Fact]
    public async Task CreateProject_CreatesFolderIndexesInSqliteAndOpensEditor()
    {
        TestHubHarness harness = new();
        harness.Dialogs.NewProjectHandler = vm =>
        {
            vm.ProjectName = "Neon Bass Drop";
            vm.ParentDirectory = @"C:\Projects";
            vm.SelectedPreset = CanvasPreset.Portrait9x16;
            vm.SelectedFps = 60;
            return true;
        };

        await harness.MainVm.InitializeAsync();
        await harness.MainVm.Hub.NewProjectCommand.ExecuteAsync(null);

        Assert.True(harness.MainVm.IsEditorActive);
        Assert.NotNull(harness.MainVm.ActiveWorkspace);
        Assert.Equal("Neon Bass Drop", harness.MainVm.ActiveWorkspace!.ProjectName);
        Assert.Equal(CanvasPreset.Portrait9x16, harness.MainVm.ActiveWorkspace.Project.Canvas.AspectPreset);
        Assert.Equal(60, harness.MainVm.ActiveWorkspace.Project.Canvas.Fps);

        IReadOnlyList<ProjectIndexEntry> indexed = await harness.ProjectIndex.GetAllAsync();
        Assert.Single(indexed);
        Assert.Equal("Neon Bass Drop", indexed[0].Name);
    }

    [Fact]
    public async Task ReturnToHub_PreservesActiveProjectStateAndUnsavedDirtyFlag()
    {
        TestHubHarness harness = new();
        harness.Dialogs.NewProjectHandler = vm =>
        {
            vm.ProjectName = "Midnight Synth";
            vm.ParentDirectory = @"C:\Projects";
            return true;
        };

        await harness.MainVm.InitializeAsync();
        await harness.MainVm.Hub.NewProjectCommand.ExecuteAsync(null);

        StudioWorkspaceViewModel workspace = harness.MainVm.ActiveWorkspace!;
        workspace.Inspector.SelectedCanvasPreset = CanvasPreset.Square1x1;
        workspace.TimelineZoomPercent = 240;

        Assert.True(workspace.IsDirty);
        Assert.True(workspace.CanUndo);

        // Return to Hub without closing active project
        harness.MainVm.NavigateToHub();

        Assert.True(harness.MainVm.IsHubActive);
        Assert.True(harness.MainVm.ShowActiveProjectResumeBar);
        Assert.True(harness.MainVm.ActiveProjectIsDirty);
        Assert.Equal("Midnight Synth", harness.MainVm.ActiveProjectName);

        // Resume Editor -> exact same instance, zoom, dirty flag, Undo stack preserved
        harness.MainVm.ReturnToEditor();
        Assert.True(harness.MainVm.IsEditorActive);
        Assert.Same(workspace, harness.MainVm.ActiveWorkspace);
        Assert.Equal(240, harness.MainVm.ActiveWorkspace!.TimelineZoomPercent);
        Assert.True(harness.MainVm.ActiveWorkspace.IsDirty);
        Assert.True(harness.MainVm.ActiveWorkspace.CanUndo);
    }

    [Fact]
    public async Task OpenDifferentProjectWhileDirty_PromptsUnsavedChangesDialog()
    {
        TestHubHarness harness = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        harness.SeedProject("p1", "Track One", now, now);
        harness.SeedProject("p2", "Track Two", now, now);
        await harness.MainVm.InitializeAsync();

        ProjectCardViewModel card1 = harness.MainVm.Hub.Projects.First(p => p.ProjectId == "p1");
        ProjectCardViewModel card2 = harness.MainVm.Hub.Projects.First(p => p.ProjectId == "p2");

        await harness.MainVm.Hub.OpenProjectCommand.ExecuteAsync(card1);
        harness.MainVm.ActiveWorkspace!.Inspector.SelectedFps = 30;
        Assert.True(harness.MainVm.ActiveWorkspace.IsDirty);

        // Case 1: Cancel keeps Track One open
        harness.Dialogs.UnsavedChangesChoice = UnsavedChangesChoice.Cancel;
        harness.MainVm.NavigateToHub();
        await harness.MainVm.Hub.OpenProjectCommand.ExecuteAsync(card2);

        Assert.Equal(1, harness.Dialogs.UnsavedDialogCalls);
        Assert.Equal("Track One", harness.MainVm.ActiveWorkspace!.ProjectName);

        // Case 2: Save persists Track One and opens Track Two
        harness.Dialogs.UnsavedChangesChoice = UnsavedChangesChoice.Save;
        await harness.MainVm.Hub.OpenProjectCommand.ExecuteAsync(card2);

        Assert.Equal(2, harness.Dialogs.UnsavedDialogCalls);
        Assert.Equal(1, harness.Saver.SaveCount);
        Assert.Equal("Track Two", harness.MainVm.ActiveWorkspace!.ProjectName);
        Assert.True(harness.MainVm.IsEditorActive);
    }

    [Fact]
    public async Task DuplicateAndCreateFromTemplate_DoNotMutateSourceProjectOrTemplate()
    {
        TestHubHarness harness = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        harness.SeedProject("src1", "Original Beat", now, now);
        harness.SeedTemplate("tpl1", "16:9 Night Spectrum", CanvasPreset.Landscape16x9, 60);
        await harness.MainVm.InitializeAsync();

        ProjectCardViewModel sourceCard = harness.MainVm.Hub.Projects.First(p => p.ProjectId == "src1");
        await harness.MainVm.Hub.DuplicateProjectCommand.ExecuteAsync(sourceCard);

        IReadOnlyList<ProjectIndexEntry> afterDup = await harness.ProjectIndex.GetAllAsync();
        Assert.Equal(2, afterDup.Count);
        ProjectIndexEntry original = afterDup.First(p => p.ProjectId == "src1");
        ProjectIndexEntry duplicate = afterDup.First(p => p.ProjectId != "src1");
        Assert.Equal("Original Beat", original.Name);
        Assert.NotEqual(original.FolderPath, duplicate.FolderPath);

        // Create from template
        harness.Dialogs.NewProjectHandler = vm =>
        {
            vm.ProjectName = "Night Mix Ep 1";
            vm.ParentDirectory = @"C:\Projects";
            return true;
        };
        TemplateCardViewModel templateCard = harness.MainVm.Hub.Templates.First(t => t.TemplateId == "tpl1");
        await harness.MainVm.Hub.CreateFromTemplateCommand.ExecuteAsync(templateCard);

        Assert.Equal("Night Mix Ep 1", harness.MainVm.ActiveWorkspace!.ProjectName);
        TemplateEntry? templateAfter = await harness.Templates.GetByIdAsync("tpl1");
        Assert.NotNull(templateAfter);
        Assert.Equal("16:9 Night Spectrum", templateAfter!.Name);
        Assert.NotEqual(templateAfter.FolderPath, harness.MainVm.ActiveWorkspace.ProjectDirectory);
    }

    [Fact]
    public async Task CrashRecovery_OffersRecoverAutosaveOrOpenLastSaved()
    {
        TestHubHarness harness = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ProjectIndexEntry entry = harness.SeedProject("p_crash", "Recovered Song", now, now);
        harness.FolderService.RecoveryStates[entry.FolderPath] = new RecoveryState(
            Status: RecoveryStatus.AutosaveAvailable,
            ProjectDirectory: entry.FolderPath,
            HasStaleLock: true,
            LockInfo: new LockFileInfo(9999, now.AddMinutes(-5), "0.1.0"),
            HasAutosave: true,
            AutosavePath: Path.Combine(entry.FolderPath, "project.autosave.json"),
            AutosaveUpdatedAtUtc: now,
            ProjectSavedAtUtc: now.AddMinutes(-10),
            AvailableBackups: []);

        await harness.MainVm.InitializeAsync();
        ProjectCardViewModel card = harness.MainVm.Hub.Projects.First();

        // Choose RecoverAutosave
        harness.Dialogs.CrashRecoveryChoice = CrashRecoveryChoice.RecoverAutosave;
        await harness.MainVm.Hub.OpenProjectCommand.ExecuteAsync(card);

        Assert.Equal(1, harness.Dialogs.CrashRecoveryDialogCalls);
        Assert.True(harness.FolderService.LastOpenRecoveredFromAutosave);
        Assert.True(harness.MainVm.IsEditorActive);

        // Choose OpenLastSaved on second open
        harness.MainVm.ReleaseActiveWorkspace();
        harness.Dialogs.CrashRecoveryChoice = CrashRecoveryChoice.OpenLastSaved;
        await harness.MainVm.Hub.OpenProjectCommand.ExecuteAsync(card);

        Assert.Equal(2, harness.Dialogs.CrashRecoveryDialogCalls);
        Assert.False(harness.FolderService.LastOpenRecoveredFromAutosave);
    }

    [Fact]
    public async Task CrashRecovery_SaveRecoveredAsCopy_OpensNewCopyWithAutosaveStateLeavingOriginalUntouched()
    {
        TestHubHarness harness = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ProjectIndexEntry entry = harness.SeedProject("p_orig", "Original Track", now, now);

        // Autosave has Portrait 9:16 30fps while original project.json stays Landscape 16:9 60fps.
        Project autosaveProject = Project.CreateDefault("Original Track", CanvasPreset.Portrait9x16, 30);
        autosaveProject.ProjectId = entry.ProjectId;
        harness.FolderService.AutosaveProjects[entry.FolderPath] = autosaveProject;
        harness.FolderService.RecoveryStates[entry.FolderPath] = new RecoveryState(
            Status: RecoveryStatus.AutosaveAvailable,
            ProjectDirectory: entry.FolderPath,
            HasStaleLock: true,
            LockInfo: new LockFileInfo(9999, now.AddMinutes(-2), "0.1.0"),
            HasAutosave: true,
            AutosavePath: Path.Combine(entry.FolderPath, "project.autosave.json"),
            AutosaveUpdatedAtUtc: now,
            ProjectSavedAtUtc: now.AddMinutes(-10),
            AvailableBackups: []);

        await harness.MainVm.InitializeAsync();
        ProjectCardViewModel card = harness.MainVm.Hub.Projects.First();

        harness.Dialogs.CrashRecoveryChoice = CrashRecoveryChoice.SaveRecoveredAsCopy;
        await harness.MainVm.Hub.OpenProjectCommand.ExecuteAsync(card);

        Assert.True(harness.MainVm.IsEditorActive);
        StudioWorkspaceViewModel opened = harness.MainVm.ActiveWorkspace!;

        // Opened project MUST be the new copy folder (never original), carrying recovered autosave edits.
        Assert.NotEqual(entry.FolderPath, opened.ProjectDirectory);
        Assert.Equal("Original Track (Recovered)", opened.ProjectName);
        Assert.Equal(CanvasPreset.Portrait9x16, opened.Project.Canvas.AspectPreset);
        Assert.Equal(30, opened.Project.Canvas.Fps);
        Assert.Equal(opened.ProjectDirectory, harness.Saver.LastSavedDirectory);

        // Original saved project remains completely untouched.
        Assert.Equal(CanvasPreset.Landscape16x9, harness.FolderService.Projects[entry.FolderPath].Canvas.AspectPreset);
        Assert.Equal(60, harness.FolderService.Projects[entry.FolderPath].Canvas.Fps);
    }

    [Fact]
    public void SettingsDialog_RevertThemePreview_RestoresOriginalThemeWhenClosedWithoutConfirm()
    {
        FakeThemeController theme = new();
        Assert.Equal(AppTheme.Dark, theme.CurrentTheme);

        SettingsDialogViewModel vm = new(AppPreferences.Default, themeController: theme);
        vm.SelectedTheme = AppTheme.Light;
        Assert.Equal(AppTheme.Light, theme.CurrentTheme);

        // Simulates closing window via X / Alt+F4 without confirming.
        vm.RevertThemePreview();
        Assert.Equal(AppTheme.Dark, theme.CurrentTheme);
    }

    [Fact]
    public void ProjectCardViewModel_HasThumbnail_ReflectsThumbnailFileOnDisk()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ws_thumb_{Guid.NewGuid():N}");
        string thumbPath = Path.Combine(tempDir, "Thumbnails", "project.png");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(thumbPath)!);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            ProjectIndexEntry entry = new(
                ProjectId: "p_thumb",
                Name: "Thumb Test",
                FolderPath: tempDir,
                ProjectJsonPath: Path.Combine(tempDir, "project.json"),
                ThumbnailPath: thumbPath,
                AspectPreset: CanvasPreset.Landscape16x9,
                Fps: 60,
                DurationUs: 10_000_000,
                HasMissingMedia: false,
                CreatedAtUtc: now,
                UpdatedAtUtc: now,
                LastOpenedAtUtc: now);

            ProjectCardViewModel card = new(entry);
            Assert.False(card.HasThumbnail);

            File.WriteAllBytes(thumbPath, [137, 80, 78, 71]);
            Assert.True(card.HasThumbnail);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}

internal sealed class TestHubHarness
{
    public FakeProjectIndexRepository ProjectIndex { get; } = new();
    public FakeTemplateRepository Templates { get; } = new();
    public FakePreferencesRepository Preferences { get; } = new();
    public FakeWorkspaceLayoutRepository LayoutRepo { get; } = new();
    public FakeAtomicProjectSaver Saver { get; } = new();
    public FakeLockFileGuard LockGuard { get; } = new();
    public FakeProjectFolderService FolderService { get; }
    public FakeDialogService Dialogs { get; } = new();
    public FakeFilePickerService FilePicker { get; } = new();
    public FakeToastService Toasts { get; } = new();
    public FakeThemeController Theme { get; } = new();
    public DefaultShortcutRegistry Shortcuts { get; } = new();
    public MainWindowViewModel MainVm { get; }

    public TestHubHarness()
    {
        FolderService = new FakeProjectFolderService(ProjectIndex, Templates);
        MainVm = new MainWindowViewModel(
            ProjectIndex,
            Templates,
            Preferences,
            LayoutRepo,
            Saver,
            FolderService,
            LockGuard,
            Dialogs,
            FilePicker,
            Toasts,
            Theme,
            Shortcuts);
    }

    public ProjectIndexEntry SeedProject(string id, string name, DateTimeOffset created, DateTimeOffset updated)
    {
        string folder = $@"C:\Projects\{id}";
        ProjectIndexEntry entry = new(
            ProjectId: id,
            Name: name,
            FolderPath: folder,
            ProjectJsonPath: Path.Combine(folder, "project.json"),
            ThumbnailPath: null,
            AspectPreset: CanvasPreset.Landscape16x9,
            Fps: 60,
            DurationUs: 30_000_000,
            HasMissingMedia: false,
            CreatedAtUtc: created,
            UpdatedAtUtc: updated,
            LastOpenedAtUtc: updated);
        ProjectIndex.Entries[id] = entry;
        FolderService.Projects[folder] = Project.CreateDefault(name);
        FolderService.Projects[folder].ProjectId = id;
        return entry;
    }

    public TemplateEntry SeedTemplate(string id, string name, CanvasPreset preset, int fps)
    {
        TemplateEntry entry = new(
            TemplateId: id,
            Name: name,
            Description: "Built-in test template",
            IsBuiltIn: true,
            FolderPath: $@"C:\Templates\{id}",
            ThumbnailPath: null,
            AspectPreset: preset,
            Fps: fps,
            CreatedAtUtc: DateTimeOffset.UtcNow);
        Templates.Entries[id] = entry;
        return entry;
    }
}

internal sealed class FakeProjectIndexRepository : IProjectIndexRepository
{
    public Dictionary<string, ProjectIndexEntry> Entries { get; } = new(StringComparer.Ordinal);

    public Task<IReadOnlyList<ProjectIndexEntry>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ProjectIndexEntry>>(Entries.Values.ToArray());

    public Task<IReadOnlyList<ProjectIndexEntry>> GetRecentAsync(int limit = 20, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ProjectIndexEntry>>(
            Entries.Values.OrderByDescending(e => e.LastOpenedAtUtc ?? e.UpdatedAtUtc).Take(limit).ToArray());

    public Task<ProjectIndexEntry?> GetByIdAsync(string projectId, CancellationToken ct = default) =>
        Task.FromResult(Entries.GetValueOrDefault(projectId));

    public Task<ProjectIndexEntry?> GetByFolderPathAsync(string folderPath, CancellationToken ct = default) =>
        Task.FromResult(Entries.Values.FirstOrDefault(e => e.FolderPath.Equals(folderPath, StringComparison.OrdinalIgnoreCase)));

    public Task UpsertAsync(ProjectIndexEntry entry, CancellationToken ct = default)
    {
        Entries[entry.ProjectId] = entry;
        return Task.CompletedTask;
    }

    public Task UpdateLastOpenedAsync(string projectId, DateTimeOffset openedAtUtc, CancellationToken ct = default)
    {
        if (Entries.TryGetValue(projectId, out ProjectIndexEntry? existing))
        {
            Entries[projectId] = existing with { LastOpenedAtUtc = openedAtUtc };
        }
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string projectId, CancellationToken ct = default)
    {
        Entries.Remove(projectId);
        return Task.CompletedTask;
    }
}

internal sealed class FakeTemplateRepository : ITemplateRepository
{
    public Dictionary<string, TemplateEntry> Entries { get; } = new(StringComparer.Ordinal);

    public Task<IReadOnlyList<TemplateEntry>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TemplateEntry>>(Entries.Values.ToArray());

    public Task<TemplateEntry?> GetByIdAsync(string templateId, CancellationToken ct = default) =>
        Task.FromResult(Entries.GetValueOrDefault(templateId));

    public Task UpsertAsync(TemplateEntry entry, CancellationToken ct = default)
    {
        Entries[entry.TemplateId] = entry;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string templateId, CancellationToken ct = default)
    {
        Entries.Remove(templateId);
        return Task.CompletedTask;
    }
}

internal sealed class FakePreferencesRepository : IPreferencesRepository
{
    public AppPreferences Current { get; set; } = AppPreferences.Default;
    private readonly Dictionary<string, string> _raw = new(StringComparer.Ordinal);

    public Task<AppPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);

    public Task SaveAsync(AppPreferences preferences, CancellationToken ct = default)
    {
        Current = preferences;
        return Task.CompletedTask;
    }

    public Task<string?> GetRawAsync(string key, CancellationToken ct = default) =>
        Task.FromResult(_raw.GetValueOrDefault(key));

    public Task SetRawAsync(string key, string valueJson, CancellationToken ct = default)
    {
        _raw[key] = valueJson;
        return Task.CompletedTask;
    }
}

internal sealed class FakeWorkspaceLayoutRepository : IWorkspaceLayoutRepository
{
    public WorkspaceLayoutState SavedState { get; private set; } = WorkspaceLayoutState.CreateDefault();
    public int SaveCount { get; private set; }
    public int ResetCount { get; private set; }

    public Task<WorkspaceLayoutState> LoadAsync(string layoutId = "default", CancellationToken ct = default) =>
        Task.FromResult(SavedState);

    public Task SaveAsync(WorkspaceLayoutState state, CancellationToken ct = default)
    {
        SavedState = state;
        SaveCount++;
        return Task.CompletedTask;
    }

    public Task<WorkspaceLayoutState> ResetAsync(string layoutId = "default", CancellationToken ct = default)
    {
        SavedState = WorkspaceLayoutState.CreateDefault(layoutId);
        ResetCount++;
        return Task.FromResult(SavedState);
    }
}

internal sealed class FakeAtomicProjectSaver : IAtomicProjectSaver
{
    public int SaveCount { get; private set; }
    public string? LastSavedDirectory { get; private set; }

    public Result<string> SaveAtomic(string projectDir, Project project, int maxBackups = 10)
    {
        SaveCount++;
        LastSavedDirectory = projectDir;
        return Result<string>.Ok(Path.Combine(projectDir, "project.json"));
    }

    public Result<string> SaveAutosave(string projectDir, Project project) =>
        Result<string>.Ok(Path.Combine(projectDir, "project.autosave.json"));

    public IReadOnlyList<BackupEntry> ListBackups(string projectDir) => [];

    public Result<Project> RestoreFromBackup(string projectDir, string backupFilePath) =>
        Result<Project>.Ok(Project.CreateDefault("Restored"));
}

internal sealed class FakeLockFileGuard : ILockFileGuard
{
    public Result<LockFileInfo> AcquireLock(string projectDir, string appVersion = "0.1.0") =>
        Result<LockFileInfo>.Ok(new LockFileInfo(Environment.ProcessId, DateTimeOffset.UtcNow, appVersion));

    public void ReleaseLock(string projectDir)
    {
    }

    public RecoveryState DetectRecoveryState(string projectDir) =>
        new(RecoveryStatus.Clean, projectDir, false, null, false, null, null, null, []);
}

internal sealed class FakeProjectFolderService : IProjectFolderService
{
    private readonly FakeProjectIndexRepository _index;
    private readonly FakeTemplateRepository _templates;

    public FakeProjectFolderService(FakeProjectIndexRepository index, FakeTemplateRepository templates)
    {
        _index = index;
        _templates = templates;
    }

    public Dictionary<string, Project> Projects { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Project> AutosaveProjects { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RecoveryState> RecoveryStates { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool LastOpenRecoveredFromAutosave { get; private set; }

    public async Task<Result<ProjectOpenResult>> CreateProjectAsync(
        string parentDirectory,
        string name,
        CanvasPreset preset,
        int fps,
        CancellationToken ct = default)
    {
        string folder = Path.Combine(parentDirectory, name);
        Project project = Project.CreateDefault(name, preset, fps);
        Projects[folder] = project;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        await _index.UpsertAsync(new ProjectIndexEntry(
            project.ProjectId, name, folder, Path.Combine(folder, "project.json"),
            null, preset, fps, 30_000_000, false, now, now, now), ct);

        return Result<ProjectOpenResult>.Ok(new ProjectOpenResult(
            project, folder, Path.Combine(folder, "project.json"), false, 1, null));
    }

    public Task<Result<ProjectOpenResult>> OpenProjectAsync(
        string projectDir,
        bool recoverFromAutosave = false,
        CancellationToken ct = default)
    {
        LastOpenRecoveredFromAutosave = recoverFromAutosave;
        Project project = recoverFromAutosave && AutosaveProjects.TryGetValue(projectDir, out Project? autosave)
            ? autosave
            : Projects.TryGetValue(projectDir, out Project? existing)
                ? existing
                : Project.CreateDefault(Path.GetFileName(projectDir));

        return Task.FromResult(Result<ProjectOpenResult>.Ok(new ProjectOpenResult(
            project, projectDir, Path.Combine(projectDir, "project.json"), false, 1, null)));
    }

    public async Task<Result<ProjectOpenResult>> DuplicateProjectAsync(
        string sourceProjectDir,
        string targetParentDirectory,
        string newName,
        CancellationToken ct = default)
    {
        Project source = Projects.TryGetValue(sourceProjectDir, out Project? existing)
            ? existing
            : Project.CreateDefault("Source");

        return await CreateProjectAsync(targetParentDirectory, newName, source.Canvas.AspectPreset, source.Canvas.Fps, ct);
    }

    public async Task<Result<ProjectIndexEntry>> RenameProjectAsync(
        string projectDir,
        string newName,
        CancellationToken ct = default)
    {
        ProjectIndexEntry? existing = await _index.GetByFolderPathAsync(projectDir, ct);
        if (existing is null)
        {
            return Result<ProjectIndexEntry>.Fail(ErrorCategory.UserRecoverable, "NOT_FOUND", "Project not found.");
        }

        ProjectIndexEntry updated = existing with { Name = newName, UpdatedAtUtc = DateTimeOffset.UtcNow };
        await _index.UpsertAsync(updated, ct);
        return Result<ProjectIndexEntry>.Ok(updated);
    }

    public async Task<Result<bool>> DeleteProjectAsync(
        string projectId,
        string projectDir,
        bool deleteFolderToRecycleBin,
        CancellationToken ct = default)
    {
        await _index.DeleteAsync(projectId, ct);
        Projects.Remove(projectDir);
        return Result<bool>.Ok(true);
    }

    public async Task<Result<TemplateEntry>> SaveAsTemplateAsync(
        string sourceProjectDir,
        string templateName,
        string? description = null,
        CancellationToken ct = default)
    {
        Project source = Projects.TryGetValue(sourceProjectDir, out Project? existing)
            ? existing
            : Project.CreateDefault(templateName);

        TemplateEntry entry = new(
            Guid.NewGuid().ToString(),
            templateName,
            description,
            false,
            $@"C:\Templates\{templateName}",
            null,
            source.Canvas.AspectPreset,
            source.Canvas.Fps,
            DateTimeOffset.UtcNow);
        await _templates.UpsertAsync(entry, ct);
        return Result<TemplateEntry>.Ok(entry);
    }

    public async Task<Result<ProjectOpenResult>> CreateFromTemplateAsync(
        string templateId,
        string targetParentDirectory,
        string projectName,
        CancellationToken ct = default)
    {
        TemplateEntry? tpl = await _templates.GetByIdAsync(templateId, ct);
        if (tpl is null)
        {
            return Result<ProjectOpenResult>.Fail(ErrorCategory.UserRecoverable, "TPL_MISSING", "Template missing.");
        }

        return await CreateProjectAsync(targetParentDirectory, projectName, tpl.AspectPreset, tpl.Fps, ct);
    }

    public IReadOnlyList<BackupEntry> ListBackups(string projectDir) => [];

    public Task<Result<ProjectOpenResult>> RestoreFromBackupAsync(
        string projectDir,
        string backupFilePath,
        CancellationToken ct = default) =>
        OpenProjectAsync(projectDir, false, ct);

    public RecoveryState DetectRecoveryState(string projectDir) =>
        RecoveryStates.TryGetValue(projectDir, out RecoveryState? state)
            ? state
            : new RecoveryState(RecoveryStatus.Clean, projectDir, false, null, false, null, null, null, []);
}

internal sealed class FakeDialogService : IDialogService
{
    public bool IsModalOpen { get; set; }
    public event EventHandler<bool>? ModalStateChanged;

    public Func<NewProjectDialogViewModel, bool>? NewProjectHandler { get; set; }
    public UnsavedChangesChoice UnsavedChangesChoice { get; set; } = UnsavedChangesChoice.Save;
    public CrashRecoveryChoice CrashRecoveryChoice { get; set; } = CrashRecoveryChoice.OpenLastSaved;
    public int UnsavedDialogCalls { get; private set; }
    public int CrashRecoveryDialogCalls { get; private set; }

    public void SetModalOpen(bool open)
    {
        IsModalOpen = open;
        ModalStateChanged?.Invoke(this, open);
    }

    public Task<bool> ShowNewProjectDialogAsync(NewProjectDialogViewModel viewModel) =>
        Task.FromResult(NewProjectHandler?.Invoke(viewModel) ?? false);

    public Task<bool> ShowConfirmDeleteProjectDialogAsync(ConfirmDeleteProjectViewModel viewModel) =>
        Task.FromResult(true);

    public Task<bool> ShowSaveAsTemplateDialogAsync(SaveAsTemplateDialogViewModel viewModel) =>
        Task.FromResult(true);

    public Task<CrashRecoveryChoice> ShowCrashRecoveryDialogAsync(CrashRecoveryDialogViewModel viewModel)
    {
        CrashRecoveryDialogCalls++;
        return Task.FromResult(CrashRecoveryChoice);
    }

    public Task<UnsavedChangesChoice> ShowUnsavedChangesDialogAsync(UnsavedChangesDialogViewModel viewModel)
    {
        UnsavedDialogCalls++;
        return Task.FromResult(UnsavedChangesChoice);
    }

    public Task<bool> ShowSettingsDialogAsync(SettingsDialogViewModel viewModel) =>
        Task.FromResult(true);

    public Func<RelinkMediaDialogViewModel, Task<bool>>? RelinkMediaHandler { get; set; }
    public Func<ReplaceAudioDialogViewModel, bool>? ReplaceAudioHandler { get; set; }

    public Task<bool> ShowRelinkMediaDialogAsync(RelinkMediaDialogViewModel viewModel) =>
        RelinkMediaHandler is not null ? RelinkMediaHandler(viewModel) : Task.FromResult(false);

    public Task<bool> ShowReplaceAudioDialogAsync(ReplaceAudioDialogViewModel viewModel) =>
        Task.FromResult(ReplaceAudioHandler?.Invoke(viewModel) ?? true);

    public Task<bool> ShowExportDialogAsync(ExportDialogViewModel viewModel) =>
        Task.FromResult(false);

    public Task<bool> ShowAiAssistantDialogAsync(AiAssistantDialogViewModel viewModel) =>
        Task.FromResult(false);

    public Task<bool> ShowLyricsEditorDialogAsync(LyricsEditorDialogViewModel viewModel) =>
        Task.FromResult(false);

    public Task<string?> ShowRenameProjectDialogAsync(string currentName) =>
        Task.FromResult<string?>($"{currentName} Renamed");

    public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;
}

internal sealed class FakeFilePickerService : IFilePickerService
{
    public string? PickFolder(string title, string? initialDirectory = null) => null;
    public string? PickFile(string title, string filter, string? initialDirectory = null) => null;
    public string? PickSaveFile(string title, string filter, string? defaultFileName = null, string? initialDirectory = null) => null;
    public void RevealInExplorer(string path) { }
}

internal sealed class FakeToastService : IToastService
{
    public event EventHandler<ToastMessage>? ToastPublished;
    public List<ToastMessage> Messages { get; } = [];

    public void ShowInfo(string title, string? details = null) => Publish(ToastSeverity.Info, title, details);
    public void ShowSuccess(string title, string? details = null) => Publish(ToastSeverity.Success, title, details);
    public void ShowWarning(string title, string? details = null) => Publish(ToastSeverity.Warning, title, details);
    public void ShowError(string title, string? details = null) => Publish(ToastSeverity.Error, title, details);

    private void Publish(ToastSeverity severity, string title, string? details)
    {
        ToastMessage msg = new(Guid.NewGuid(), severity, title, details, DateTimeOffset.UtcNow);
        Messages.Add(msg);
        ToastPublished?.Invoke(this, msg);
    }
}

internal sealed class FakeThemeController : IThemeController
{
    public AppTheme CurrentTheme { get; private set; } = AppTheme.Dark;
    public void ApplyTheme(AppTheme theme) => CurrentTheme = theme;
}
