using System.Text.Json;
using System.Text.Json.Serialization;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Serialization;

public static class ProjectSerializer
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return JsonSerializer.Serialize(project, Options);
    }

    public static Result<Project> Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Result<Project>.Fail(
                ErrorCategory.DataCorruption,
                "PROJECT_JSON_EMPTY",
                "Project file is empty or unreadable.",
                remediation: "Restore from an automatic backup in the Backups folder.");
        }

        try
        {
            Project? project = JsonSerializer.Deserialize<Project>(json, Options);
            if (project is null)
            {
                return Result<Project>.Fail(
                    ErrorCategory.DataCorruption,
                    "PROJECT_JSON_NULL",
                    "Project file deserialized to null.",
                    remediation: "Restore from an automatic backup in the Backups folder.");
            }

            if (string.IsNullOrWhiteSpace(project.ProjectId))
            {
                return Result<Project>.Fail(
                    ErrorCategory.DataCorruption,
                    "PROJECT_ID_MISSING",
                    "Project file is missing a valid projectId.",
                    remediation: "Restore from an automatic backup in the Backups folder.");
            }

            if (project.SchemaVersion <= 0)
            {
                return Result<Project>.Fail(
                    ErrorCategory.DataCorruption,
                    "PROJECT_SCHEMA_INVALID",
                    $"Project schemaVersion ({project.SchemaVersion}) is invalid.");
            }

            return Result<Project>.Ok(project);
        }
        catch (JsonException ex)
        {
            return Result<Project>.Fail(
                ErrorCategory.DataCorruption,
                "PROJECT_JSON_MALFORMED",
                "Project file contains malformed JSON.",
                details: ex.Message,
                remediation: "Do not overwrite project.json. Restore from an automatic backup in Backups/.");
        }
    }
}
