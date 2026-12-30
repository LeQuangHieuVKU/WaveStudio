using System.Text.Json.Nodes;
using WaveStudio.Core.Common;
using WaveStudio.Core.Migrations;
using WaveStudio.Core.Models;
using Xunit;

namespace WaveStudio.Tests.Core;

public sealed class ProjectMigrationTests
{
    [Fact]
    public void Migrator_RejectsFutureSchemaVersionAndCorruptedJsonNonDestructively()
    {
        var migrator = new ProjectMigrator();

        const string futureJson = """
        {
          "schemaVersion": 99,
          "projectId": "proj-future",
          "name": "Future Project"
        }
        """;

        bool backupCalled = false;
        Result<MigrationOutcome> futureResult = migrator.MigrateToCurrent(
            futureJson,
            (_, _) =>
            {
                backupCalled = true;
                return "should-not-run";
            });

        Assert.True(futureResult.IsFailure);
        Assert.Equal(ErrorCategory.DataCorruption, futureResult.Error!.Category);
        Assert.Equal("SCHEMA_VERSION_UNSUPPORTED", futureResult.Error.Code);
        Assert.False(backupCalled);

        const string malformedJson = """{ "schemaVersion": 1, "name": "truncated""";
        Result<MigrationOutcome> corruptedResult = migrator.MigrateToCurrent(malformedJson);
        Assert.True(corruptedResult.IsFailure);
        Assert.Equal(ErrorCategory.DataCorruption, corruptedResult.Error!.Category);
    }

    [Fact]
    public void Migrator_RunsMigrationChainAndInvokesPreMigrateBackup()
    {
        var migrator = new ProjectMigrator([new SyntheticV0ToV1Migration(), new V1ToV2AnimationMigration()]);

        const string legacyV0Json = """
        {
          "schemaVersion": 0,
          "projectId": "legacy-001",
          "title": "Legacy Song Project",
          "createdAtUtc": "2026-12-26T00:00:00Z",
          "updatedAtUtc": "2026-12-26T00:00:00Z"
        }
        """;

        int? backedUpVersion = null;
        string? backedUpPayload = null;

        Result<MigrationOutcome> result = migrator.MigrateToCurrent(
            legacyV0Json,
            (version, raw) =>
            {
                backedUpVersion = version;
                backedUpPayload = raw;
                return @"Backups\pre-migrate-v0.json";
            });

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error!.Message : string.Empty);
        Assert.Equal(0, backedUpVersion);
        Assert.Equal(legacyV0Json, backedUpPayload);

        MigrationOutcome outcome = result.Value;
        Assert.True(outcome.WasMigrated);
        Assert.Equal(0, outcome.SourceSchemaVersion);
        Assert.Equal(Project.CurrentSchemaVersion, outcome.TargetSchemaVersion);
        Assert.Equal(@"Backups\pre-migrate-v0.json", outcome.PreMigrationBackupPath);
        Assert.Equal(Project.CurrentSchemaVersion, outcome.Project.SchemaVersion);
        Assert.Equal("Legacy Song Project", outcome.Project.Name);
    }

    [Fact]
    public void Migrator_DefaultPipelineMigratesV1ProjectToV2AnimationSchemaWithBackup()
    {
        var migrator = new ProjectMigrator();

        const string v1Json = """
        {
          "schemaVersion": 1,
          "projectId": "proj-v1-anim",
          "name": "Legacy V1 Animated Project",
          "tracks": [
            {
              "id": "track_img_1",
              "name": "Cover",
              "type": "Image",
              "zOrder": 10,
              "clips": [
                {
                  "id": "clip_img_1",
                  "name": "Cover Clip",
                  "type": "Image",
                  "startUs": 0,
                  "durationUs": 5000000,
                  "transform": {
                    "x": {
                      "value": 0.5,
                      "keyframes": [
                        { "timeUs": 0, "value": 0.2, "easing": "Linear" },
                        { "timeUs": 2000000, "value": 0.8, "easing": "EaseOut" }
                      ]
                    },
                    "y": { "value": 0.5, "keyframes": [] },
                    "opacity": {
                      "value": 1.0,
                      "keyframes": [
                        { "timeUs": 0, "value": 0.0, "easing": "Linear" },
                        { "timeUs": 1000000, "value": 1.0, "easing": "EaseInOut" }
                      ]
                    }
                  }
                }
              ]
            }
          ]
        }
        """;

        int? backedUpVersion = null;
        Result<MigrationOutcome> result = migrator.MigrateToCurrent(
            v1Json,
            (version, _) =>
            {
                backedUpVersion = version;
                return @"Backups\pre-migrate-v1.json";
            });

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error!.Message : string.Empty);
        Assert.Equal(1, backedUpVersion);

        MigrationOutcome outcome = result.Value;
        Assert.True(outcome.WasMigrated);
        Assert.Equal(1, outcome.SourceSchemaVersion);
        Assert.Equal(2, outcome.TargetSchemaVersion);
        Assert.Equal(2, outcome.Project.SchemaVersion);
        Assert.Equal(@"Backups\pre-migrate-v1.json", outcome.PreMigrationBackupPath);

        Clip clip = outcome.Project.Tracks[0].Clips[0];
        Assert.NotNull(clip.Animation);
        Assert.NotNull(clip.Animation!.GetTrack("transform.position"));
        Assert.NotNull(clip.Animation.GetTrack("transform.opacity"));
        Assert.Equal(2, clip.Animation.GetTrack("transform.position")!.Keyframes.Count);
        Assert.Equal(2, clip.Animation.GetTrack("transform.opacity")!.Keyframes.Count);
    }

    private sealed class SyntheticV0ToV1Migration : IProjectMigration
    {
        public int FromVersion => 0;
        public int ToVersion => 1;

        public Result<JsonObject> Migrate(JsonObject document)
        {
            if (document["title"] is JsonNode titleNode)
            {
                document["name"] = titleNode.GetValue<string>();
                document.Remove("title");
            }

            document["schemaVersion"] = 1;
            return Result<JsonObject>.Ok(document);
        }
    }
}
