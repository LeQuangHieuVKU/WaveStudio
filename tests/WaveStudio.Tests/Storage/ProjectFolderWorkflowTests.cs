using Microsoft.Data.Sqlite;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using WaveStudio.Storage.Persistence;
using WaveStudio.Storage.Sqlite;
using Xunit;

namespace WaveStudio.Tests.Storage;

public sealed class ProjectFolderWorkflowTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _projectsRoot;
    private readonly string _templatesRoot;
    private readonly string _externalMediaDir;
    private readonly string _dbPath;

    public ProjectFolderWorkflowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wavestudio-workflow-test-" + Guid.NewGuid().ToString("N"));
        _projectsRoot = Path.Combine(_tempDir, "Projects");
        _templatesRoot = Path.Combine(_tempDir, "Templates");
        _externalMediaDir = Path.Combine(_tempDir, "ExternalMedia");
        Directory.CreateDirectory(_projectsRoot);
        Directory.CreateDirectory(_templatesRoot);
        Directory.CreateDirectory(_externalMediaDir);
        _dbPath = Path.Combine(_tempDir, "wavestudio.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DuplicateAndTemplate_CopyRelativeAssetsAndKeepAbsoluteLinks()
    {
        var db = new SqliteDatabase(_dbPath);
        await new SchemaBootstrapper(db, _templatesRoot).InitializeAsync();

        var projectRepo = new ProjectIndexRepository(db);
        var templateRepo = new TemplateRepository(db);
        var saver = new AtomicProjectSaver();
        var lockGuard = new LockFileGuard();
        var deletionService = new TestFolderDeletionService();
        var service = new ProjectFolderService(
            projectRepo,
            templateRepo,
            saver,
            lockGuard,
            deletionService,
            _templatesRoot);

        // 1. Create source project with 1 Relative file inside Assets/ and 1 external Absolute file.
        Result<ProjectOpenResult> created = await service.CreateProjectAsync(
            _projectsRoot,
            "Original Visualizer",
            CanvasPreset.Landscape16x9,
            60);
        Assert.True(created.IsSuccess, created.IsFailure ? created.Error!.Message : string.Empty);

        string sourceDir = created.Value.ProjectDirectory;
        Project sourceProject = created.Value.Project;

        string relativeFile = Path.Combine(sourceDir, "Assets", "cover-art.png");
        await File.WriteAllTextAsync(relativeFile, "relative-png-payload");

        string externalFile = Path.Combine(_externalMediaDir, "song.mp3");
        await File.WriteAllTextAsync(externalFile, "external-audio-payload");

        sourceProject.Assets.Add(new MediaAsset
        {
            Id = "asset_rel_img",
            Type = MediaAssetType.Image,
            DisplayName = "cover-art.png",
            Path = @"Assets\cover-art.png",
            PathMode = AssetPathMode.Relative
        });
        sourceProject.Assets.Add(new MediaAsset
        {
            Id = "asset_abs_audio",
            Type = MediaAssetType.Audio,
            DisplayName = "song.mp3",
            Path = externalFile,
            PathMode = AssetPathMode.Absolute
        });
        Assert.True(saver.SaveAtomic(sourceDir, sourceProject).IsSuccess);

        // 2. Duplicate project.
        Result<ProjectOpenResult> duplicated = await service.DuplicateProjectAsync(
            sourceDir,
            _projectsRoot,
            "Duplicated Visualizer");
        Assert.True(duplicated.IsSuccess, duplicated.IsFailure ? duplicated.Error!.Message : string.Empty);
        Assert.NotEqual(sourceProject.ProjectId, duplicated.Value.Project.ProjectId);

        // 3. Save as template and create a brand-new project from that template.
        Result<TemplateEntry> savedTemplate = await service.SaveAsTemplateAsync(
            sourceDir,
            "My Reusable Template",
            "Template with mixed relative/absolute assets");
        Assert.True(savedTemplate.IsSuccess, savedTemplate.IsFailure ? savedTemplate.Error!.Message : string.Empty);

        Result<ProjectOpenResult> fromTemplate = await service.CreateFromTemplateAsync(
            savedTemplate.Value.TemplateId,
            _projectsRoot,
            "Project From Template");
        Assert.True(fromTemplate.IsSuccess, fromTemplate.IsFailure ? fromTemplate.Error!.Message : string.Empty);
        Assert.NotEqual(sourceProject.ProjectId, fromTemplate.Value.Project.ProjectId);

        // 4. Delete original project (with folder deletion via IFolderDeletionService).
        Result<bool> deleted = await service.DeleteProjectAsync(
            sourceProject.ProjectId,
            sourceDir,
            deleteFolderToRecycleBin: true);
        Assert.True(deleted.IsSuccess);
        Assert.True(deletionService.LastSendToRecycleBin);
        Assert.False(Directory.Exists(sourceDir));

        // 5. Verify duplicate and template-created project STILL resolve BOTH relative & absolute assets!
        foreach (ProjectOpenResult derived in new[] { duplicated.Value, fromTemplate.Value })
        {
            MediaAsset relAsset = derived.Project.Assets.Single(a => a.Id == "asset_rel_img");
            MediaAsset absAsset = derived.Project.Assets.Single(a => a.Id == "asset_abs_audio");

            Assert.Equal(AssetPathMode.Relative, relAsset.PathMode);
            Assert.Equal(AssetPathMode.Absolute, absAsset.PathMode);
            Assert.Equal(externalFile, absAsset.Path);

            Assert.True(AssetPathResolver.Exists(relAsset, derived.ProjectDirectory));
            Assert.True(AssetPathResolver.Exists(absAsset, derived.ProjectDirectory));
            Assert.Equal("relative-png-payload", File.ReadAllText(AssetPathResolver.Resolve(relAsset, derived.ProjectDirectory)));
            Assert.Empty(AssetPathResolver.GetMissingAssets(derived.Project, derived.ProjectDirectory));
        }

        // 6. Verify external absolute file was NOT copied into duplicate's Assets/.
        Assert.False(File.Exists(Path.Combine(duplicated.Value.ProjectDirectory, "Assets", "song.mp3")));

        // 7. Verify RenameProject updates both project.json and SQLite index.
        Result<ProjectIndexEntry> renamed = await service.RenameProjectAsync(
            duplicated.Value.ProjectDirectory,
            "Renamed Duplicate");
        Assert.True(renamed.IsSuccess);
        Assert.Equal("Renamed Duplicate", renamed.Value.Name);

        Result<ProjectOpenResult> reopened = await service.OpenProjectAsync(duplicated.Value.ProjectDirectory);
        Assert.True(reopened.IsSuccess);
        Assert.Equal("Renamed Duplicate", reopened.Value.Project.Name);
    }

    [Fact]
    public async Task BuiltInTemplateAndAutosaveRecovery_WorkWithoutMutatingSourceOrProjectJson()
    {
        var db = new SqliteDatabase(_dbPath);
        await new SchemaBootstrapper(db, _templatesRoot).InitializeAsync();

        var projectRepo = new ProjectIndexRepository(db);
        var templateRepo = new TemplateRepository(db);
        var saver = new AtomicProjectSaver();
        var lockGuard = new LockFileGuard();
        var deletionService = new TestFolderDeletionService();
        var service = new ProjectFolderService(
            projectRepo,
            templateRepo,
            saver,
            lockGuard,
            deletionService,
            _templatesRoot);

        // Create from seeded built-in 16:9 template.
        Result<ProjectOpenResult> fromBuiltIn = await service.CreateFromTemplateAsync(
            "builtin-16x9-night-spectrum",
            _projectsRoot,
            "My First Night Spectrum");
        Assert.True(fromBuiltIn.IsSuccess, fromBuiltIn.IsFailure ? fromBuiltIn.Error!.Message : string.Empty);
        Assert.Equal("My First Night Spectrum", fromBuiltIn.Value.Project.Name);
        Assert.Equal(CanvasPreset.Landscape16x9, fromBuiltIn.Value.Project.Canvas.AspectPreset);
        Assert.Equal(60, fromBuiltIn.Value.Project.Canvas.Fps);

        // Built-in template project.json remains unmodified.
        TemplateEntry? builtIn = await templateRepo.GetByIdAsync("builtin-16x9-night-spectrum");
        Assert.NotNull(builtIn);
        string builtInJson = await File.ReadAllTextAsync(Path.Combine(builtIn!.FolderPath, "project.json"));
        Assert.Contains("16:9 Night Spectrum", builtInJson);

        // Open with recoverFromAutosave=true loads autosave content without overwriting project.json.
        Project draft = fromBuiltIn.Value.Project;
        draft.Name = "Recovered Unsaved Title";
        Assert.True(saver.SaveAutosave(fromBuiltIn.Value.ProjectDirectory, draft).IsSuccess);

        Result<ProjectOpenResult> recovered = await service.OpenProjectAsync(
            fromBuiltIn.Value.ProjectDirectory,
            recoverFromAutosave: true);
        Assert.True(recovered.IsSuccess);
        Assert.Equal("Recovered Unsaved Title", recovered.Value.Project.Name);
        Assert.Contains("My First Night Spectrum", await File.ReadAllTextAsync(fromBuiltIn.Value.ProjectJsonPath));

        // Future schemaVersion > 1 fails non-destructively.
        string futureDir = Path.Combine(_projectsRoot, "FutureProj");
        Directory.CreateDirectory(futureDir);
        const string futurePayload = """{"schemaVersion":99,"projectId":"p-future","name":"Future"}""";
        string futureJsonPath = Path.Combine(futureDir, "project.json");
        await File.WriteAllTextAsync(futureJsonPath, futurePayload);

        Result<ProjectOpenResult> futureRes = await service.OpenProjectAsync(futureDir);
        Assert.True(futureRes.IsFailure);
        Assert.Equal(ErrorCategory.DataCorruption, futureRes.Error!.Category);
        Assert.Equal("SCHEMA_VERSION_UNSUPPORTED", futureRes.Error.Code);
        Assert.Equal(futurePayload, await File.ReadAllTextAsync(futureJsonPath));
    }

    private sealed class TestFolderDeletionService : IFolderDeletionService
    {
        public bool LastSendToRecycleBin { get; private set; }

        public Result<bool> DeleteDirectory(string directoryPath, bool sendToRecycleBin)
        {
            LastSendToRecycleBin = sendToRecycleBin;
            if (!Directory.Exists(directoryPath))
            {
                return Result<bool>.Ok(false);
            }

            Directory.Delete(directoryPath, recursive: true);
            return Result<bool>.Ok(true);
        }
    }
}
