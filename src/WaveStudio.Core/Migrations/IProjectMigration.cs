using System.Text.Json.Nodes;
using WaveStudio.Core.Common;

namespace WaveStudio.Core.Migrations;

public interface IProjectMigration
{
    int FromVersion { get; }
    int ToVersion { get; }
    Result<JsonObject> Migrate(JsonObject document);
}

public sealed record MigrationOutcome(
    Models.Project Project,
    int SourceSchemaVersion,
    int TargetSchemaVersion,
    bool WasMigrated,
    string? PreMigrationBackupPath);
