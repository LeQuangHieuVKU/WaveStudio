using Microsoft.Data.Sqlite;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Models;
using WaveStudio.Storage.Sqlite;
using Xunit;

namespace WaveStudio.Tests.Storage;

public sealed class SqliteStorageTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly string _templatesRoot;

    public SqliteStorageTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wavestudio-sqlite-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "wavestudio.db");
        _templatesRoot = Path.Combine(_tempDir, "Templates");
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
    public async Task SqliteBootstrapper_CreatesAll6SpecTablesAndIdempotentlyReopens()
    {
        var db = new SqliteDatabase(_dbPath);
        var bootstrapper = new SchemaBootstrapper(db, _templatesRoot);

        await bootstrapper.InitializeAsync();
        // Idempotent reopen must succeed without duplicating built-in templates or throwing.
        await bootstrapper.InitializeAsync();

        await using var conn = await db.OpenConnectionAsync();
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                tables.Add(reader.GetString(0));
            }
        }

        Assert.Equal(6, tables.Count);
        Assert.Contains("schema_migrations", tables);
        Assert.Contains("projects", tables);
        Assert.Contains("templates", tables);
        Assert.Contains("app_preferences", tables);
        Assert.Contains("workspace_layouts", tables);
        Assert.Contains("asset_metadata_cache", tables);

        // Verify projects table stores app-level metadata ONLY (no timeline/track/clip JSON columns).
        var projectColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA table_info(projects);";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                projectColumns.Add(reader.GetString(1));
            }
        }

        Assert.DoesNotContain("tracks_json", projectColumns);
        Assert.DoesNotContain("timeline_json", projectColumns);
        Assert.DoesNotContain("project_json", projectColumns);
        Assert.Contains("project_id", projectColumns);
        Assert.Contains("folder_path", projectColumns);
        Assert.Contains("project_json_path", projectColumns);

        // Verify indexes exist.
        var indexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index' AND name LIKE 'idx_%';";
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                indexes.Add(reader.GetString(0));
            }
        }

        Assert.Contains("idx_projects_last_opened", indexes);
        Assert.Contains("idx_projects_updated", indexes);

        // Verify 3 built-in starter templates seeded cleanly with valid project.json files on disk.
        var templateRepo = new TemplateRepository(db);
        IReadOnlyList<TemplateEntry> templates = await templateRepo.GetAllAsync();
        Assert.Equal(3, templates.Count);
        Assert.All(templates, t =>
        {
            Assert.True(t.IsBuiltIn);
            Assert.True(File.Exists(Path.Combine(t.FolderPath, "project.json")));
        });
        Assert.Contains(templates, t => t.AspectPreset == CanvasPreset.Landscape16x9);
        Assert.Contains(templates, t => t.AspectPreset == CanvasPreset.Portrait9x16);
        Assert.Contains(templates, t => t.AspectPreset == CanvasPreset.Square1x1);
    }

    [Fact]
    public async Task WorkspaceLayoutAndPreferences_PersistIndependentlyOfProjectJson()
    {
        var db = new SqliteDatabase(_dbPath);
        await new SchemaBootstrapper(db, _templatesRoot).InitializeAsync();

        var prefsRepo = new PreferencesRepository(db);
        AppPreferences initialPrefs = await prefsRepo.LoadAsync();
        Assert.Equal(AppTheme.Dark, initialPrefs.Theme);
        Assert.Equal(128UL * 1024 * 1024, initialPrefs.PcmLruBytes);
        Assert.Equal(64UL * 1024 * 1024, initialPrefs.SpectrumLruBytes);
        Assert.Equal(8UL * 1024 * 1024 * 1024, initialPrefs.DiskCacheCapBytes);
        Assert.Equal(30u, initialPrefs.CheckpointIntervalSeconds);

        var updatedPrefs = initialPrefs with
        {
            Theme = AppTheme.Light,
            FfmpegPath = @"C:\tools\ffmpeg\bin\ffmpeg.exe",
            FfprobePath = @"C:\tools\ffmpeg\bin\ffprobe.exe",
            RenderAdapterPreference = "WarpSoftware",
            AutoCpuEncoderFallback = true,
            AutosaveIntervalSeconds = 45,
            PreviewQualityDefault = PreviewQualityPreset.Quarter,
            PcmLruBytes = 256UL * 1024 * 1024,
            SpectrumLruBytes = 96UL * 1024 * 1024,
            DiskCacheCapBytes = 12UL * 1024 * 1024 * 1024,
            CheckpointIntervalSeconds = 60,
            ShortcutOverridesJson = """{"Preview.FitCanvas":"Ctrl+0"}"""
        };
        await prefsRepo.SaveAsync(updatedPrefs);

        AppPreferences reloadedPrefs = await prefsRepo.LoadAsync();
        Assert.Equal(AppTheme.Light, reloadedPrefs.Theme);
        Assert.Equal(updatedPrefs.FfmpegPath, reloadedPrefs.FfmpegPath);
        Assert.Equal(updatedPrefs.FfprobePath, reloadedPrefs.FfprobePath);
        Assert.Equal("WarpSoftware", reloadedPrefs.RenderAdapterPreference);
        Assert.True(reloadedPrefs.AutoCpuEncoderFallback);
        Assert.Equal(45, reloadedPrefs.AutosaveIntervalSeconds);
        Assert.Equal(PreviewQualityPreset.Quarter, reloadedPrefs.PreviewQualityDefault);
        Assert.Equal(256UL * 1024 * 1024, reloadedPrefs.PcmLruBytes);
        Assert.Equal(96UL * 1024 * 1024, reloadedPrefs.SpectrumLruBytes);
        Assert.Equal(12UL * 1024 * 1024 * 1024, reloadedPrefs.DiskCacheCapBytes);
        Assert.Equal(60u, reloadedPrefs.CheckpointIntervalSeconds);
        Assert.Equal(updatedPrefs.ShortcutOverridesJson, reloadedPrefs.ShortcutOverridesJson);

        // Workspace layout persistence & reset.
        var layoutRepo = new WorkspaceLayoutRepository(db);
        var customLayout = new WorkspaceLayoutState(
            LayoutId: "default",
            LeftPanelWidth: 340,
            RightPanelWidth: 380,
            TimelineHeight: 310,
            LeftPanelCollapsed: true,
            RightPanelCollapsed: false,
            TimelineCollapsed: false,
            LeftActiveTab: "Layers",
            WindowWidth: 1920,
            WindowHeight: 1080,
            WindowLeft: 40,
            WindowTop: 20,
            IsMaximized: true,
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        await layoutRepo.SaveAsync(customLayout);

        WorkspaceLayoutState loadedLayout = await layoutRepo.LoadAsync();
        Assert.Equal(340, loadedLayout.LeftPanelWidth);
        Assert.Equal(380, loadedLayout.RightPanelWidth);
        Assert.Equal(310, loadedLayout.TimelineHeight);
        Assert.True(loadedLayout.LeftPanelCollapsed);
        Assert.Equal("Layers", loadedLayout.LeftActiveTab);
        Assert.True(loadedLayout.IsMaximized);

        WorkspaceLayoutState resetLayout = await layoutRepo.ResetAsync();
        Assert.Equal(280, resetLayout.LeftPanelWidth);
        Assert.Equal(320, resetLayout.RightPanelWidth);
        Assert.Equal(280, resetLayout.TimelineHeight);
        Assert.False(resetLayout.LeftPanelCollapsed);
        Assert.Equal("Assets", resetLayout.LeftActiveTab);
    }

    [Fact]
    public async Task ProjectIndexRepository_UpsertsQueriesRecentAndDeletes()
    {
        var db = new SqliteDatabase(_dbPath);
        await new SchemaBootstrapper(db, _templatesRoot).InitializeAsync();

        var repo = new ProjectIndexRepository(db);
        var t1 = DateTimeOffset.UtcNow.AddMinutes(-10);
        var t2 = DateTimeOffset.UtcNow.AddMinutes(-5);

        var e1 = new ProjectIndexEntry(
            "p1", "Track One", Path.Combine(_tempDir, "TrackOne"),
            Path.Combine(_tempDir, "TrackOne", "project.json"), null,
            CanvasPreset.Landscape16x9, 60, 120_000_000, false, t1, t1, t1);
        var e2 = new ProjectIndexEntry(
            "p2", "Track Two", Path.Combine(_tempDir, "TrackTwo"),
            Path.Combine(_tempDir, "TrackTwo", "project.json"), null,
            CanvasPreset.Portrait9x16, 30, 60_000_000, true, t2, t2, t2);

        await repo.UpsertAsync(e1);
        await repo.UpsertAsync(e2);

        IReadOnlyList<ProjectIndexEntry> recent = await repo.GetRecentAsync(10);
        Assert.Equal(["p2", "p1"], recent.Select(x => x.ProjectId).ToArray());

        await repo.UpdateLastOpenedAsync("p1", DateTimeOffset.UtcNow);
        IReadOnlyList<ProjectIndexEntry> afterOpen = await repo.GetRecentAsync(10);
        Assert.Equal(["p1", "p2"], afterOpen.Select(x => x.ProjectId).ToArray());

        ProjectIndexEntry? byPath = await repo.GetByFolderPathAsync(e2.FolderPath);
        Assert.NotNull(byPath);
        Assert.True(byPath!.HasMissingMedia);

        await repo.DeleteAsync("p2");
        Assert.Null(await repo.GetByIdAsync("p2"));
        Assert.Single(await repo.GetAllAsync());
    }
}
