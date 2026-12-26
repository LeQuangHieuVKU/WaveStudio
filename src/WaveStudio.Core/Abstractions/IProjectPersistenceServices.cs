using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Abstractions;

public interface IAtomicProjectSaver
{
    Result<string> SaveAtomic(string projectDir, Project project, int maxBackups = 10);
    Result<string> SaveAutosave(string projectDir, Project project);
    IReadOnlyList<BackupEntry> ListBackups(string projectDir);
    Result<Project> RestoreFromBackup(string projectDir, string backupFilePath);
}

public interface ILockFileGuard
{
    Result<LockFileInfo> AcquireLock(string projectDir, string appVersion = "0.1.0");
    void ReleaseLock(string projectDir);
    RecoveryState DetectRecoveryState(string projectDir);
}

public interface IFolderDeletionService
{
    Result<bool> DeleteDirectory(string directoryPath, bool sendToRecycleBin);
}

public interface IProjectFolderService
{
    Task<Result<ProjectOpenResult>> CreateProjectAsync(
        string parentDirectory,
        string name,
        CanvasPreset preset,
        int fps,
        CancellationToken ct = default);

    Task<Result<ProjectOpenResult>> OpenProjectAsync(
        string projectDir,
        bool recoverFromAutosave = false,
        CancellationToken ct = default);

    Task<Result<ProjectOpenResult>> DuplicateProjectAsync(
        string sourceProjectDir,
        string targetParentDirectory,
        string newName,
        CancellationToken ct = default);

    Task<Result<ProjectIndexEntry>> RenameProjectAsync(
        string projectDir,
        string newName,
        CancellationToken ct = default);

    Task<Result<bool>> DeleteProjectAsync(
        string projectId,
        string projectDir,
        bool deleteFolderToRecycleBin,
        CancellationToken ct = default);

    Task<Result<TemplateEntry>> SaveAsTemplateAsync(
        string sourceProjectDir,
        string templateName,
        string? description = null,
        CancellationToken ct = default);

    Task<Result<ProjectOpenResult>> CreateFromTemplateAsync(
        string templateId,
        string targetParentDirectory,
        string projectName,
        CancellationToken ct = default);

    IReadOnlyList<BackupEntry> ListBackups(string projectDir);

    Task<Result<ProjectOpenResult>> RestoreFromBackupAsync(
        string projectDir,
        string backupFilePath,
        CancellationToken ct = default);

    RecoveryState DetectRecoveryState(string projectDir);
}
