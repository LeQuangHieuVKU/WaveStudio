using System.Text;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Media;
using WaveStudio.Core.Migrations;
using WaveStudio.Core.Models;
using WaveStudio.Storage.Sqlite;

namespace WaveStudio.Storage.Persistence;

public sealed class ProjectFolderService : IProjectFolderService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string[] ProjectSubfolders = ["Assets", "Cache", "Thumbnails", "Backups"];

    private readonly IProjectIndexRepository _projectIndex;
    private readonly ITemplateRepository _templates;
    private readonly IAtomicProjectSaver _saver;
    private readonly ILockFileGuard _lockGuard;
    private readonly IFolderDeletionService _folderDeletion;
    private readonly ProjectMigrator _migrator;
    private readonly BackupRotator _backupRotator;
    private readonly string _templatesRoot;

    public ProjectFolderService(
        IProjectIndexRepository projectIndex,
        ITemplateRepository templates,
        IAtomicProjectSaver saver,
        ILockFileGuard lockGuard,
        IFolderDeletionService folderDeletion,
        string? templatesRoot = null,
        ProjectMigrator? migrator = null,
        BackupRotator? backupRotator = null)
    {
        _projectIndex = projectIndex ?? throw new ArgumentNullException(nameof(projectIndex));
        _templates = templates ?? throw new ArgumentNullException(nameof(templates));
        _saver = saver ?? throw new ArgumentNullException(nameof(saver));
        _lockGuard = lockGuard ?? throw new ArgumentNullException(nameof(lockGuard));
        _folderDeletion = folderDeletion ?? throw new ArgumentNullException(nameof(folderDeletion));
        _migrator = migrator ?? new ProjectMigrator();
        _backupRotator = backupRotator ?? new BackupRotator();
        _templatesRoot = string.IsNullOrWhiteSpace(templatesRoot)
            ? SqliteDatabase.GetDefaultTemplatesRoot()
            : Path.GetFullPath(templatesRoot);
    }

    public async Task<Result<ProjectOpenResult>> CreateProjectAsync(
        string parentDirectory,
        string name,
        CanvasPreset preset,
        int fps,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            return Result<ProjectOpenResult>.Fail(ErrorCategory.UserRecoverable, "PARENT_DIR_EMPTY", "Choose a project storage location.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<ProjectOpenResult>.Fail(ErrorCategory.UserRecoverable, "PROJECT_NAME_EMPTY", "Project name cannot be empty.");
        }

        string trimmedName = name.Trim();
        string folderName = SanitizeFolderName(trimmedName);
        string projectDir = Path.Combine(Path.GetFullPath(parentDirectory), folderName);

        if (Directory.Exists(projectDir))
        {
            return Result<ProjectOpenResult>.Fail(
                ErrorCategory.UserRecoverable,
                "PROJECT_FOLDER_EXISTS",
                $"A folder named '{folderName}' already exists in '{parentDirectory}'.");
        }

        Project project;
        try
        {
            project = Project.CreateDefault(trimmedName, preset, fps);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            return Result<ProjectOpenResult>.Fail(ErrorCategory.UserRecoverable, "CANVAS_INVALID", ex.Message);
        }

        CreateProjectSubfolders(projectDir);
        Result<string> saveRes = _saver.SaveAtomic(projectDir, project);
        if (saveRes.IsFailure)
        {
            return Result<ProjectOpenResult>.Fail(saveRes.Error!);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        ProjectIndexEntry indexEntry = BuildIndexEntry(project, projectDir, saveRes.Value, now);
        await _projectIndex.UpsertAsync(indexEntry, ct).ConfigureAwait(false);

        return Result<ProjectOpenResult>.Ok(new ProjectOpenResult(
            project,
            projectDir,
            saveRes.Value,
            WasMigrated: false,
            SourceSchemaVersion: project.SchemaVersion,
            PreMigrationBackupPath: null));
    }

    public async Task<Result<ProjectOpenResult>> OpenProjectAsync(
        string projectDir,
        bool recoverFromAutosave = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            return Result<ProjectOpenResult>.Fail(ErrorCategory.UserRecoverable, "PROJECT_DIR_EMPTY", "Project directory path is empty.");
        }

        string fullDir = Path.GetFullPath(projectDir);
        string projectJsonPath = Path.Combine(fullDir, AtomicProjectSaver.ProjectFileName);
        string autosavePath = Path.Combine(fullDir, AtomicProjectSaver.AutosaveFileName);
        string targetPath = recoverFromAutosave && File.Exists(autosavePath) ? autosavePath : projectJsonPath;

        if (!File.Exists(targetPath))
        {
            return Result<ProjectOpenResult>.Fail(
                ErrorCategory.DataCorruption,
                "PROJECT_JSON_MISSING",
                $"Project file not found at '{targetPath}'.",
                remediation: "Select a valid WaveStudio project folder or restore from Backups/.");
        }

        string rawJson;
        try
        {
            rawJson = await File.ReadAllTextAsync(targetPath, Utf8NoBom, ct).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            return Result<ProjectOpenResult>.Fail(ErrorCategory.DataCorruption, "PROJECT_READ_FAILED", ex.Message);
        }

        Result<MigrationOutcome> migrated = _migrator.MigrateToCurrent(
            rawJson,
            (oldVersion, raw) => _backupRotator.SaveRawBackup(fullDir, raw, $"pre-migrate-v{oldVersion}"));

        if (migrated.IsFailure)
        {
            return Result<ProjectOpenResult>.Fail(migrated.Error!);
        }

        Project project = migrated.Value.Project;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ProjectIndexEntry entry = BuildIndexEntry(project, fullDir, projectJsonPath, now);
        await _projectIndex.UpsertAsync(entry, ct).ConfigureAwait(false);
        await _projectIndex.UpdateLastOpenedAsync(project.ProjectId, now, ct).ConfigureAwait(false);

        return Result<ProjectOpenResult>.Ok(new ProjectOpenResult(
            project,
            fullDir,
            projectJsonPath,
            migrated.Value.WasMigrated,
            migrated.Value.SourceSchemaVersion,
            migrated.Value.PreMigrationBackupPath));
    }

    public async Task<Result<ProjectOpenResult>> DuplicateProjectAsync(
        string sourceProjectDir,
        string targetParentDirectory,
        string newName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            return Result<ProjectOpenResult>.Fail(ErrorCategory.UserRecoverable, "PROJECT_NAME_EMPTY", "New project name cannot be empty.");
        }

        Result<Project> sourceResult = await ReadProjectReadOnlyAsync(sourceProjectDir, ct).ConfigureAwait(false);
        if (sourceResult.IsFailure)
        {
            return Result<ProjectOpenResult>.Fail(sourceResult.Error!);
        }

        string trimmedName = newName.Trim();
        string folderName = SanitizeFolderName(trimmedName);
        string targetDir = Path.Combine(Path.GetFullPath(targetParentDirectory), folderName);

        if (Directory.Exists(targetDir))
        {
            return Result<ProjectOpenResult>.Fail(
                ErrorCategory.UserRecoverable,
                "PROJECT_FOLDER_EXISTS",
                $"Destination folder '{targetDir}' already exists.");
        }

        Project duplicate = sourceResult.Value;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        duplicate.ProjectId = Guid.NewGuid().ToString();
        duplicate.Name = trimmedName;
        duplicate.CreatedAtUtc = now;
        duplicate.UpdatedAtUtc = now;

        CreateProjectSubfolders(targetDir);
        CopyRelativeAssets(duplicate, sourceProjectDir, targetDir);
        CopyThumbnailIfPresent(sourceProjectDir, targetDir);

        Result<string> saveRes = _saver.SaveAtomic(targetDir, duplicate);
        if (saveRes.IsFailure)
        {
            return Result<ProjectOpenResult>.Fail(saveRes.Error!);
        }

        ProjectIndexEntry indexEntry = BuildIndexEntry(duplicate, targetDir, saveRes.Value, now);
        await _projectIndex.UpsertAsync(indexEntry, ct).ConfigureAwait(false);

        return Result<ProjectOpenResult>.Ok(new ProjectOpenResult(
            duplicate,
            targetDir,
            saveRes.Value,
            WasMigrated: false,
            SourceSchemaVersion: duplicate.SchemaVersion,
            PreMigrationBackupPath: null));
    }

    public async Task<Result<ProjectIndexEntry>> RenameProjectAsync(
        string projectDir,
        string newName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            return Result<ProjectIndexEntry>.Fail(ErrorCategory.UserRecoverable, "PROJECT_NAME_EMPTY", "Project name cannot be empty.");
        }

        Result<Project> readRes = await ReadProjectReadOnlyAsync(projectDir, ct).ConfigureAwait(false);
        if (readRes.IsFailure)
        {
            return Result<ProjectIndexEntry>.Fail(readRes.Error!);
        }

        string fullDir = Path.GetFullPath(projectDir);
        Project project = readRes.Value;
        project.Name = newName.Trim();
        project.UpdatedAtUtc = DateTimeOffset.UtcNow;

        Result<string> saveRes = _saver.SaveAtomic(fullDir, project);
        if (saveRes.IsFailure)
        {
            return Result<ProjectIndexEntry>.Fail(saveRes.Error!);
        }

        ProjectIndexEntry? existing = await _projectIndex.GetByIdAsync(project.ProjectId, ct).ConfigureAwait(false);
        ProjectIndexEntry updated = BuildIndexEntry(project, fullDir, saveRes.Value, existing?.LastOpenedAtUtc);
        await _projectIndex.UpsertAsync(updated, ct).ConfigureAwait(false);
        return Result<ProjectIndexEntry>.Ok(updated);
    }

    public async Task<Result<bool>> DeleteProjectAsync(
        string projectId,
        string projectDir,
        bool deleteFolderToRecycleBin,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(projectId))
        {
            await _projectIndex.DeleteAsync(projectId, ct).ConfigureAwait(false);
        }

        if (!deleteFolderToRecycleBin)
        {
            return Result<bool>.Ok(true);
        }

        return _folderDeletion.DeleteDirectory(projectDir, sendToRecycleBin: true);
    }

    public async Task<Result<TemplateEntry>> SaveAsTemplateAsync(
        string sourceProjectDir,
        string templateName,
        string? description = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(templateName))
        {
            return Result<TemplateEntry>.Fail(ErrorCategory.UserRecoverable, "TEMPLATE_NAME_EMPTY", "Template name cannot be empty.");
        }

        Result<Project> sourceResult = await ReadProjectReadOnlyAsync(sourceProjectDir, ct).ConfigureAwait(false);
        if (sourceResult.IsFailure)
        {
            return Result<TemplateEntry>.Fail(sourceResult.Error!);
        }

        string templateId = "tpl-" + Guid.NewGuid().ToString("N")[..12];
        string templateDir = Path.Combine(_templatesRoot, "User", templateId);
        Directory.CreateDirectory(templateDir);
        Directory.CreateDirectory(Path.Combine(templateDir, "Assets"));
        Directory.CreateDirectory(Path.Combine(templateDir, "Thumbnails"));

        Project templateProject = sourceResult.Value;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        templateProject.ProjectId = Guid.NewGuid().ToString();
        templateProject.Name = templateName.Trim();
        templateProject.CreatedAtUtc = now;
        templateProject.UpdatedAtUtc = now;

        CopyRelativeAssets(templateProject, sourceProjectDir, templateDir);
        string? thumbPath = CopyThumbnailIfPresent(sourceProjectDir, templateDir);

        Result<string> saveRes = _saver.SaveAtomic(templateDir, templateProject);
        if (saveRes.IsFailure)
        {
            return Result<TemplateEntry>.Fail(saveRes.Error!);
        }

        var entry = new TemplateEntry(
            TemplateId: templateId,
            Name: templateName.Trim(),
            Description: string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            IsBuiltIn: false,
            FolderPath: templateDir,
            ThumbnailPath: thumbPath,
            AspectPreset: templateProject.Canvas.AspectPreset,
            Fps: templateProject.Canvas.Fps,
            CreatedAtUtc: now);

        await _templates.UpsertAsync(entry, ct).ConfigureAwait(false);
        return Result<TemplateEntry>.Ok(entry);
    }

    public async Task<Result<ProjectOpenResult>> CreateFromTemplateAsync(
        string templateId,
        string targetParentDirectory,
        string projectName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(templateId))
        {
            return Result<ProjectOpenResult>.Fail(ErrorCategory.UserRecoverable, "TEMPLATE_ID_EMPTY", "Template ID is required.");
        }

        TemplateEntry? template = await _templates.GetByIdAsync(templateId, ct).ConfigureAwait(false);
        if (template is null)
        {
            return Result<ProjectOpenResult>.Fail(ErrorCategory.UserRecoverable, "TEMPLATE_NOT_FOUND", $"Template '{templateId}' was not found.");
        }

        return await DuplicateProjectAsync(template.FolderPath, targetParentDirectory, projectName, ct).ConfigureAwait(false);
    }

    public IReadOnlyList<BackupEntry> ListBackups(string projectDir) => _saver.ListBackups(projectDir);

    public async Task<Result<ProjectOpenResult>> RestoreFromBackupAsync(
        string projectDir,
        string backupFilePath,
        CancellationToken ct = default)
    {
        Result<Project> restored = _saver.RestoreFromBackup(projectDir, backupFilePath);
        if (restored.IsFailure)
        {
            return Result<ProjectOpenResult>.Fail(restored.Error!);
        }

        string fullDir = Path.GetFullPath(projectDir);
        string projectJsonPath = Path.Combine(fullDir, AtomicProjectSaver.ProjectFileName);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ProjectIndexEntry entry = BuildIndexEntry(restored.Value, fullDir, projectJsonPath, now);
        await _projectIndex.UpsertAsync(entry, ct).ConfigureAwait(false);

        return Result<ProjectOpenResult>.Ok(new ProjectOpenResult(
            restored.Value,
            fullDir,
            projectJsonPath,
            WasMigrated: false,
            SourceSchemaVersion: restored.Value.SchemaVersion,
            PreMigrationBackupPath: null));
    }

    public RecoveryState DetectRecoveryState(string projectDir) => _lockGuard.DetectRecoveryState(projectDir);

    private async Task<Result<Project>> ReadProjectReadOnlyAsync(string projectDir, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            return Result<Project>.Fail(ErrorCategory.UserRecoverable, "PROJECT_DIR_EMPTY", "Project directory path is empty.");
        }

        string projectJsonPath = Path.Combine(Path.GetFullPath(projectDir), AtomicProjectSaver.ProjectFileName);
        if (!File.Exists(projectJsonPath))
        {
            return Result<Project>.Fail(ErrorCategory.DataCorruption, "PROJECT_JSON_MISSING", $"Missing project.json at '{projectJsonPath}'.");
        }

        string rawJson = await File.ReadAllTextAsync(projectJsonPath, Utf8NoBom, ct).ConfigureAwait(false);
        Result<MigrationOutcome> migrated = _migrator.MigrateToCurrent(rawJson);
        return migrated.IsSuccess ? Result<Project>.Ok(migrated.Value.Project) : Result<Project>.Fail(migrated.Error!);
    }

    private static void CreateProjectSubfolders(string projectDir)
    {
        Directory.CreateDirectory(projectDir);
        foreach (string sub in ProjectSubfolders)
        {
            Directory.CreateDirectory(Path.Combine(projectDir, sub));
        }
    }

    private static void CopyRelativeAssets(Project project, string sourceDir, string targetDir)
    {
        foreach (MediaAsset asset in project.Assets)
        {
            if (asset.PathMode != AssetPathMode.Relative || string.IsNullOrWhiteSpace(asset.Path))
            {
                continue;
            }

            // Reject '..' traversal or rooted paths escaping sourceDir/targetDir (#76 hardening).
            if (!AssetPathResolver.TryResolveSafeRelative(asset.Path, sourceDir, out string sourcePath) ||
                !AssetPathResolver.TryResolveSafeRelative(asset.Path, targetDir, out string destPath))
            {
                continue;
            }

            if (!File.Exists(sourcePath))
            {
                continue;
            }

            string? destFolder = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(destFolder))
            {
                Directory.CreateDirectory(destFolder);
            }

            File.Copy(sourcePath, destPath, overwrite: true);
        }
    }

    private static string? CopyThumbnailIfPresent(string sourceDir, string targetDir)
    {
        string sourceThumb = Path.Combine(sourceDir, "Thumbnails", "project.png");
        if (!File.Exists(sourceThumb))
        {
            return null;
        }

        string destThumbDir = Path.Combine(targetDir, "Thumbnails");
        Directory.CreateDirectory(destThumbDir);
        string destThumb = Path.Combine(destThumbDir, "project.png");
        File.Copy(sourceThumb, destThumb, overwrite: true);
        return destThumb;
    }

    private static ProjectIndexEntry BuildIndexEntry(
        Project project,
        string projectDir,
        string projectJsonPath,
        DateTimeOffset? lastOpenedAtUtc)
    {
        string thumbCandidate = Path.Combine(projectDir, "Thumbnails", "project.png");
        string? thumbPath = File.Exists(thumbCandidate) ? thumbCandidate : null;
        bool hasMissing = AssetPathResolver.GetMissingAssets(project, projectDir).Count > 0;

        return new ProjectIndexEntry(
            ProjectId: project.ProjectId,
            Name: project.Name,
            FolderPath: Path.GetFullPath(projectDir),
            ProjectJsonPath: Path.GetFullPath(projectJsonPath),
            ThumbnailPath: thumbPath,
            AspectPreset: project.Canvas.AspectPreset,
            Fps: project.Canvas.Fps,
            DurationUs: project.ComputeEntireProjectDurationUs(),
            HasMissingMedia: hasMissing,
            CreatedAtUtc: project.CreatedAtUtc,
            UpdatedAtUtc: project.UpdatedAtUtc,
            LastOpenedAtUtc: lastOpenedAtUtc);
    }

    private static string SanitizeFolderName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }

        string cleaned = sb.ToString().Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "WaveStudioProject" : cleaned;
    }
}
