using System.Text;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Migrations;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;

namespace WaveStudio.Storage.Persistence;

public sealed class AtomicProjectSaver : IAtomicProjectSaver
{
    public const string ProjectFileName = "project.json";
    public const string AutosaveFileName = "project.autosave.json";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly BackupRotator _backupRotator;
    private readonly ProjectMigrator _migrator;

    public AtomicProjectSaver(BackupRotator? backupRotator = null, ProjectMigrator? migrator = null)
    {
        _backupRotator = backupRotator ?? new BackupRotator();
        _migrator = migrator ?? new ProjectMigrator();
    }

    public Result<string> SaveAtomic(string projectDir, Project project, int maxBackups = 10)
    {
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            return Result<string>.Fail(ErrorCategory.UserRecoverable, "PROJECT_DIR_EMPTY", "Project directory path is empty.");
        }

        ArgumentNullException.ThrowIfNull(project);

        string projectJsonPath = Path.Combine(projectDir, ProjectFileName);
        string tempPath = Path.Combine(projectDir, $"{ProjectFileName}.tmp");
        string autosavePath = Path.Combine(projectDir, AutosaveFileName);

        try
        {
            Directory.CreateDirectory(projectDir);
            project.UpdatedAtUtc = DateTimeOffset.UtcNow;

            string json = ProjectSerializer.Serialize(project);
            WriteFlushedTempFile(tempPath, json);

            if (File.Exists(projectJsonPath))
            {
                _backupRotator.CreateBackup(projectDir, projectJsonPath, maxBackups, prefix: "project");
                File.Replace(tempPath, projectJsonPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, projectJsonPath);
            }

            if (File.Exists(autosavePath))
            {
                File.Delete(autosavePath);
            }

            return Result<string>.Ok(projectJsonPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteQuietly(tempPath);
            return Result<string>.Fail(
                ErrorCategory.UserRecoverable,
                "PROJECT_SAVE_FAILED",
                $"Failed to save project.json atomically: {ex.Message}",
                details: ex.ToString(),
                remediation: "Verify disk space and folder write permissions, then retry saving.");
        }
    }

    public Result<string> SaveAutosave(string projectDir, Project project)
    {
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            return Result<string>.Fail(ErrorCategory.UserRecoverable, "PROJECT_DIR_EMPTY", "Project directory path is empty.");
        }

        ArgumentNullException.ThrowIfNull(project);

        string autosavePath = Path.Combine(projectDir, AutosaveFileName);
        string tempPath = Path.Combine(projectDir, $"{AutosaveFileName}.tmp");

        try
        {
            Directory.CreateDirectory(projectDir);
            string json = ProjectSerializer.Serialize(project);
            WriteFlushedTempFile(tempPath, json);

            if (File.Exists(autosavePath))
            {
                File.Replace(tempPath, autosavePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, autosavePath);
            }

            return Result<string>.Ok(autosavePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteQuietly(tempPath);
            return Result<string>.Fail(
                ErrorCategory.UserRecoverable,
                "PROJECT_AUTOSAVE_FAILED",
                $"Failed to write autosave: {ex.Message}",
                details: ex.ToString());
        }
    }

    public IReadOnlyList<BackupEntry> ListBackups(string projectDir) => _backupRotator.ListBackups(projectDir);

    public Result<Project> RestoreFromBackup(string projectDir, string backupFilePath)
    {
        if (string.IsNullOrWhiteSpace(projectDir) || string.IsNullOrWhiteSpace(backupFilePath))
        {
            return Result<Project>.Fail(ErrorCategory.UserRecoverable, "BACKUP_PATH_INVALID", "Backup file path is required.");
        }

        if (!File.Exists(backupFilePath))
        {
            return Result<Project>.Fail(ErrorCategory.DataCorruption, "BACKUP_NOT_FOUND", $"Backup file not found: {backupFilePath}");
        }

        string rawJson;
        try
        {
            rawJson = File.ReadAllText(backupFilePath, Utf8NoBom);
        }
        catch (IOException ex)
        {
            return Result<Project>.Fail(ErrorCategory.DataCorruption, "BACKUP_READ_FAILED", $"Could not read backup file: {ex.Message}");
        }

        Result<MigrationOutcome> migration = _migrator.MigrateToCurrent(rawJson);
        if (migration.IsFailure)
        {
            return Result<Project>.Fail(migration.Error!);
        }

        string projectJsonPath = Path.Combine(projectDir, ProjectFileName);
        string tempPath = Path.Combine(projectDir, $"{ProjectFileName}.restore.tmp");

        try
        {
            // Preserve the previous (possibly corrupted) project.json under Backups/corrupted-* before replacing.
            if (File.Exists(projectJsonPath))
            {
                _backupRotator.CreateBackup(projectDir, projectJsonPath, maxBackups: 10, prefix: "corrupted");
            }

            string restoredJson = ProjectSerializer.Serialize(migration.Value.Project);
            WriteFlushedTempFile(tempPath, restoredJson);

            if (File.Exists(projectJsonPath))
            {
                File.Replace(tempPath, projectJsonPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, projectJsonPath);
            }

            return Result<Project>.Ok(migration.Value.Project);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteQuietly(tempPath);
            return Result<Project>.Fail(
                ErrorCategory.UserRecoverable,
                "BACKUP_RESTORE_FAILED",
                $"Failed to restore backup: {ex.Message}");
        }
    }

    private static void WriteFlushedTempFile(string tempPath, string utf8Content)
    {
        byte[] bytes = Utf8NoBom.GetBytes(utf8Content);
        using var stream = new FileStream(
            tempPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 16384,
            FileOptions.WriteThrough);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
    }
}
