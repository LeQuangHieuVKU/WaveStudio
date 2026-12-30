using System.Text.Json;
using System.Text.Json.Nodes;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;

namespace WaveStudio.Core.Migrations;

public sealed class ProjectMigrator
{
    private readonly Dictionary<int, IProjectMigration> _migrationsByFromVersion;
    private readonly int _currentSchemaVersion;

    public ProjectMigrator(
        IEnumerable<IProjectMigration>? migrations = null,
        int currentSchemaVersion = Project.CurrentSchemaVersion)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(currentSchemaVersion);

        _currentSchemaVersion = currentSchemaVersion;
        _migrationsByFromVersion = new Dictionary<int, IProjectMigration>();

        IEnumerable<IProjectMigration> resolvedMigrations = migrations ?? [new V1ToV2AnimationMigration()];
        foreach (IProjectMigration migration in resolvedMigrations)
        {
            if (migration.ToVersion <= migration.FromVersion)
            {
                throw new ArgumentException(
                    $"Migration from v{migration.FromVersion} to v{migration.ToVersion} must be strictly forward-only.",
                    nameof(migrations));
            }

            _migrationsByFromVersion[migration.FromVersion] = migration;
        }
    }

    public Result<MigrationOutcome> MigrateToCurrent(
        string rawJson,
        Func<int, string, string>? onPreMigrateBackup = null)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return Result<MigrationOutcome>.Fail(
                ErrorCategory.DataCorruption,
                "PROJECT_JSON_EMPTY",
                "Project JSON content is empty.",
                remediation: "Restore from an automatic backup in the Backups folder.");
        }

        JsonObject document;
        try
        {
            JsonNode? parsed = JsonNode.Parse(rawJson);
            if (parsed is not JsonObject obj)
            {
                return Result<MigrationOutcome>.Fail(
                    ErrorCategory.DataCorruption,
                    "PROJECT_JSON_NOT_OBJECT",
                    "Project JSON root must be a JSON object.",
                    remediation: "Restore from an automatic backup in the Backups folder.");
            }

            document = obj;
        }
        catch (JsonException ex)
        {
            return Result<MigrationOutcome>.Fail(
                ErrorCategory.DataCorruption,
                "PROJECT_JSON_MALFORMED",
                "Project JSON is corrupted or truncated.",
                details: ex.Message,
                remediation: "Restore from an automatic backup in the Backups folder without overwriting project.json.");
        }

        if (!TryReadSchemaVersion(document, out int sourceVersion))
        {
            return Result<MigrationOutcome>.Fail(
                ErrorCategory.DataCorruption,
                "SCHEMA_VERSION_MISSING",
                "Project file is missing a valid integer schemaVersion.",
                remediation: "Restore from an automatic backup in the Backups folder.");
        }

        if (sourceVersion > _currentSchemaVersion)
        {
            return Result<MigrationOutcome>.Fail(
                ErrorCategory.DataCorruption,
                "SCHEMA_VERSION_UNSUPPORTED",
                $"Project schemaVersion {sourceVersion} is newer than supported version {_currentSchemaVersion}.",
                remediation: "Upgrade WaveStudio to a newer version to open this project without data loss.");
        }

        if (sourceVersion == _currentSchemaVersion)
        {
            return ProjectSerializer.Deserialize(rawJson).Map(project =>
                new MigrationOutcome(
                    project,
                    SourceSchemaVersion: sourceVersion,
                    TargetSchemaVersion: _currentSchemaVersion,
                    WasMigrated: false,
                    PreMigrationBackupPath: null));
        }

        // Verify a complete forward migration chain exists before invoking backup or transforming.
        List<IProjectMigration> chain = [];
        int cursor = sourceVersion;
        while (cursor < _currentSchemaVersion)
        {
            if (!_migrationsByFromVersion.TryGetValue(cursor, out IProjectMigration? step))
            {
                return Result<MigrationOutcome>.Fail(
                    ErrorCategory.DataCorruption,
                    "SCHEMA_MIGRATION_MISSING",
                    $"No migration path found from schemaVersion {sourceVersion} to {_currentSchemaVersion} (stopped at v{cursor}).");
            }

            chain.Add(step);
            cursor = step.ToVersion;
        }

        if (cursor != _currentSchemaVersion)
        {
            return Result<MigrationOutcome>.Fail(
                ErrorCategory.DataCorruption,
                "SCHEMA_MIGRATION_OVERSHOT",
                $"Migration chain ended at schemaVersion {cursor} instead of expected {_currentSchemaVersion}.");
        }

        string? backupPath = onPreMigrateBackup?.Invoke(sourceVersion, rawJson);

        JsonObject currentDoc = document;
        foreach (IProjectMigration step in chain)
        {
            Result<JsonObject> stepResult = step.Migrate(currentDoc);
            if (stepResult.IsFailure)
            {
                return Result<MigrationOutcome>.Fail(stepResult.Error!);
            }

            currentDoc = stepResult.Value;
            currentDoc["schemaVersion"] = step.ToVersion;
        }

        string migratedJson = currentDoc.ToJsonString(ProjectSerializer.Options);
        return ProjectSerializer.Deserialize(migratedJson).Map(project =>
            new MigrationOutcome(
                project,
                SourceSchemaVersion: sourceVersion,
                TargetSchemaVersion: _currentSchemaVersion,
                WasMigrated: true,
                PreMigrationBackupPath: backupPath));
    }

    private static bool TryReadSchemaVersion(JsonObject document, out int version)
    {
        version = 0;
        if (document["schemaVersion"] is not JsonValue value)
        {
            return false;
        }

        if (value.TryGetValue(out int parsed) && parsed >= 0)
        {
            version = parsed;
            return true;
        }

        return false;
    }
}
