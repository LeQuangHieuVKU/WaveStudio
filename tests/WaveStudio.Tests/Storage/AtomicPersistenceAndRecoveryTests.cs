using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;
using WaveStudio.Storage.Persistence;
using Xunit;

namespace WaveStudio.Tests.Storage;

public sealed class AtomicPersistenceAndRecoveryTests : IDisposable
{
    private readonly string _tempDir;

    public AtomicPersistenceAndRecoveryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wavestudio-atomic-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void AtomicSave_RotatesBackupsAtMax10AndClearsAutosave()
    {
        var saver = new AtomicProjectSaver();
        Project project = Project.CreateDefault("Atomic Save Test", CanvasPreset.Landscape16x9, 60);

        // Initial save establishes project.json (0 backups yet).
        Result<string> first = saver.SaveAtomic(_tempDir, project, maxBackups: 10);
        Assert.True(first.IsSuccess);

        // Write a dirty autosave and verify it exists without touching project.json.
        project.Name = "Dirty Autosave Draft";
        Result<string> auto = saver.SaveAutosave(_tempDir, project);
        Assert.True(auto.IsSuccess);
        Assert.True(File.Exists(Path.Combine(_tempDir, "project.autosave.json")));

        // Save 12 more times -> rotates backups and prunes cleanly to exact max 10, deleting autosave.
        for (int i = 1; i <= 12; i++)
        {
            project.Name = $"Revision {i}";
            Result<string> res = saver.SaveAtomic(_tempDir, project, maxBackups: 10);
            Assert.True(res.IsSuccess, res.IsFailure ? res.Error!.Message : string.Empty);
        }

        IReadOnlyList<BackupEntry> backups = saver.ListBackups(_tempDir);
        Assert.Equal(10, backups.Count);
        Assert.False(File.Exists(Path.Combine(_tempDir, "project.autosave.json")));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));

        string savedJson = File.ReadAllText(Path.Combine(_tempDir, "project.json"));
        Result<Project> reloaded = ProjectSerializer.Deserialize(savedJson);
        Assert.True(reloaded.IsSuccess);
        Assert.Equal("Revision 12", reloaded.Value.Name);
    }

    [Fact]
    public void CrashRecovery_DetectsStaleLockAndNewerAutosaveWithoutOverwritingProjectJson()
    {
        var saver = new AtomicProjectSaver();
        var lockGuard = new LockFileGuard();

        Project project = Project.CreateDefault("Clean Saved Version", CanvasPreset.Landscape16x9, 60);
        Assert.True(saver.SaveAtomic(_tempDir, project).IsSuccess);

        // Second save ensures at least 1 backup exists in Backups/.
        project.Name = "Saved v2";
        Assert.True(saver.SaveAtomic(_tempDir, project).IsSuccess);

        // Simulate active editing crash: stale .lock + newer project.autosave.json.
        Result<LockFileInfo> lockRes = lockGuard.AcquireLock(_tempDir, "0.1.0");
        Assert.True(lockRes.IsSuccess);

        project.Name = "Recovered Autosave v3";
        Assert.True(saver.SaveAutosave(_tempDir, project).IsSuccess);

        // Ensure autosave timestamp is strictly newer than project.json.
        File.SetLastWriteTimeUtc(Path.Combine(_tempDir, "project.autosave.json"), DateTime.UtcNow.AddSeconds(5));

        RecoveryState state = lockGuard.DetectRecoveryState(_tempDir);
        Assert.Equal(RecoveryStatus.AutosaveAvailable, state.Status);
        Assert.True(state.HasStaleLock);
        Assert.True(state.HasAutosave);
        Assert.NotNull(state.LockInfo);
        Assert.NotEmpty(state.AvailableBackups);

        // Verify project.json was NOT silently overwritten.
        string unchanged = File.ReadAllText(Path.Combine(_tempDir, "project.json"));
        Assert.Contains("Saved v2", unchanged);

        // Now corrupt project.json and verify DetectRecoveryState reports ProjectCorrupted
        // non-destructively and allows RestoreFromBackup().
        const string corruptedText = """{ "schemaVersion": 1, "name": "TRUNCATED_CRASH""";
        File.WriteAllText(Path.Combine(_tempDir, "project.json"), corruptedText);

        RecoveryState corruptedState = lockGuard.DetectRecoveryState(_tempDir);
        Assert.Equal(RecoveryStatus.ProjectCorrupted, corruptedState.Status);
        Assert.NotNull(corruptedState.ProjectError);
        Assert.Equal(ErrorCategory.DataCorruption, corruptedState.ProjectError!.Category);
        Assert.NotEmpty(corruptedState.AvailableBackups);

        // Corrupted project.json MUST remain untouched on disk after detection.
        Assert.Equal(corruptedText, File.ReadAllText(Path.Combine(_tempDir, "project.json")));

        // Restoring from newest backup succeeds cleanly.
        BackupEntry newestBackup = corruptedState.AvailableBackups[0];
        Result<Project> restored = saver.RestoreFromBackup(_tempDir, newestBackup.FilePath);
        Assert.True(restored.IsSuccess, restored.IsFailure ? restored.Error!.Message : string.Empty);
        Assert.Equal("Clean Saved Version", restored.Value.Name);

        lockGuard.ReleaseLock(_tempDir);
        Assert.False(File.Exists(Path.Combine(_tempDir, ".lock")));
    }

    [Fact]
    public void AutosaveCoordinator_WritesOnlyWhenDirtyAndNeverModifiesProjectJson()
    {
        var saver = new AtomicProjectSaver();
        Project project = Project.CreateDefault("Coordinator Project");
        Assert.True(saver.SaveAtomic(_tempDir, project).IsSuccess);

        bool isDirty = false;
        using var coordinator = new AutosaveCoordinator(
            saver,
            () => isDirty,
            () => (_tempDir, project),
            TimeSpan.FromSeconds(30));

        // Clean state: must NOT write autosave.
        Assert.False(coordinator.TryAutosaveNow());
        Assert.False(File.Exists(Path.Combine(_tempDir, "project.autosave.json")));

        // Dirty state: writes project.autosave.json without modifying project.json.
        project.Name = "Unsaved Edit";
        isDirty = true;
        Assert.True(coordinator.TryAutosaveNow());
        Assert.True(File.Exists(Path.Combine(_tempDir, "project.autosave.json")));
        Assert.Contains("Coordinator Project", File.ReadAllText(Path.Combine(_tempDir, "project.json")));
        Assert.Contains("Unsaved Edit", File.ReadAllText(Path.Combine(_tempDir, "project.autosave.json")));
    }
}
