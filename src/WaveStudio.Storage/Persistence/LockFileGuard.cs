using System.Text;
using System.Text.Json;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Migrations;

namespace WaveStudio.Storage.Persistence;

public sealed class LockFileGuard : ILockFileGuard
{
    public const string LockFileName = ".lock";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly BackupRotator _backupRotator;
    private readonly ProjectMigrator _migrator;

    public LockFileGuard(BackupRotator? backupRotator = null, ProjectMigrator? migrator = null)
    {
        _backupRotator = backupRotator ?? new BackupRotator();
        _migrator = migrator ?? new ProjectMigrator();
    }

    public Result<LockFileInfo> AcquireLock(string projectDir, string appVersion = "0.1.0")
    {
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            return Result<LockFileInfo>.Fail(ErrorCategory.UserRecoverable, "PROJECT_DIR_EMPTY", "Project directory path is empty.");
        }

        try
        {
            Directory.CreateDirectory(projectDir);
            var info = new LockFileInfo(Environment.ProcessId, DateTimeOffset.UtcNow, appVersion);
            string lockPath = Path.Combine(projectDir, LockFileName);
            string json = JsonSerializer.Serialize(info, JsonOptions);
            File.WriteAllText(lockPath, json, Utf8NoBom);
            return Result<LockFileInfo>.Ok(info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<LockFileInfo>.Fail(
                ErrorCategory.UserRecoverable,
                "LOCK_ACQUIRE_FAILED",
                $"Failed to create .lock file: {ex.Message}");
        }
    }

    public void ReleaseLock(string projectDir)
    {
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            return;
        }

        string lockPath = Path.Combine(projectDir, LockFileName);
        try
        {
            if (File.Exists(lockPath))
            {
                File.Delete(lockPath);
            }
        }
        catch (IOException)
        {
        }
    }

    public RecoveryState DetectRecoveryState(string projectDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDir);

        string lockPath = Path.Combine(projectDir, LockFileName);
        string projectJsonPath = Path.Combine(projectDir, AtomicProjectSaver.ProjectFileName);
        string autosavePath = Path.Combine(projectDir, AtomicProjectSaver.AutosaveFileName);

        bool hasStaleLock = File.Exists(lockPath);
        LockFileInfo? lockInfo = hasStaleLock ? TryReadLockInfo(lockPath) : null;

        bool hasAutosave = File.Exists(autosavePath);
        DateTimeOffset? autosaveUpdatedUtc = hasAutosave
            ? new DateTimeOffset(File.GetLastWriteTimeUtc(autosavePath), TimeSpan.Zero)
            : null;

        DateTimeOffset? projectSavedUtc = File.Exists(projectJsonPath)
            ? new DateTimeOffset(File.GetLastWriteTimeUtc(projectJsonPath), TimeSpan.Zero)
            : null;

        IReadOnlyList<BackupEntry> backups = _backupRotator.ListBackups(projectDir);

        // Non-destructively validate project.json without ever modifying it.
        AppError? projectError = ValidateProjectJsonReadOnly(projectJsonPath);
        if (projectError is not null)
        {
            return new RecoveryState(
                Status: RecoveryStatus.ProjectCorrupted,
                ProjectDirectory: projectDir,
                HasStaleLock: hasStaleLock,
                LockInfo: lockInfo,
                HasAutosave: hasAutosave,
                AutosavePath: hasAutosave ? autosavePath : null,
                AutosaveUpdatedAtUtc: autosaveUpdatedUtc,
                ProjectSavedAtUtc: projectSavedUtc,
                AvailableBackups: backups,
                ProjectError: projectError);
        }

        bool autosaveIsNewer = hasAutosave &&
            (!projectSavedUtc.HasValue || autosaveUpdatedUtc >= projectSavedUtc);

        RecoveryStatus status = (hasAutosave && (autosaveIsNewer || hasStaleLock))
            ? RecoveryStatus.AutosaveAvailable
            : hasStaleLock
                ? RecoveryStatus.StaleLockOnly
                : RecoveryStatus.Clean;

        return new RecoveryState(
            Status: status,
            ProjectDirectory: projectDir,
            HasStaleLock: hasStaleLock,
            LockInfo: lockInfo,
            HasAutosave: hasAutosave,
            AutosavePath: hasAutosave ? autosavePath : null,
            AutosaveUpdatedAtUtc: autosaveUpdatedUtc,
            ProjectSavedAtUtc: projectSavedUtc,
            AvailableBackups: backups,
            ProjectError: null);
    }

    private AppError? ValidateProjectJsonReadOnly(string projectJsonPath)
    {
        if (!File.Exists(projectJsonPath))
        {
            return AppError.DataCorruption(
                "PROJECT_JSON_MISSING",
                $"Project file not found: {projectJsonPath}",
                remediation: "Restore from an automatic backup in the Backups folder.");
        }

        try
        {
            string raw = File.ReadAllText(projectJsonPath, Utf8NoBom);
            Result<MigrationOutcome> outcome = _migrator.MigrateToCurrent(raw);
            return outcome.IsFailure ? outcome.Error : null;
        }
        catch (IOException ex)
        {
            return AppError.DataCorruption(
                "PROJECT_JSON_UNREADABLE",
                $"Unable to read project.json: {ex.Message}",
                remediation: "Check file permissions or restore from a backup.");
        }
    }

    private static LockFileInfo? TryReadLockInfo(string lockPath)
    {
        try
        {
            string json = File.ReadAllText(lockPath, Utf8NoBom);
            return JsonSerializer.Deserialize<LockFileInfo>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return null;
        }
    }
}
