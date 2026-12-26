using System.Globalization;
using Microsoft.Data.Sqlite;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Models;

namespace WaveStudio.Storage.Sqlite;

public sealed class ProjectIndexRepository(SqliteDatabase database) : IProjectIndexRepository
{
    private readonly SqliteDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<ProjectIndexEntry>> GetAllAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT project_id, name, folder_path, project_json_path, thumbnail_path,
                   aspect_preset, fps, duration_us, has_missing_media,
                   created_at_utc, updated_at_utc, last_opened_at_utc
            FROM projects
            ORDER BY updated_at_utc DESC;
            """;

        return await ReadListAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ProjectIndexEntry>> GetRecentAsync(int limit = 20, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT project_id, name, folder_path, project_json_path, thumbnail_path,
                   aspect_preset, fps, duration_us, has_missing_media,
                   created_at_utc, updated_at_utc, last_opened_at_utc
            FROM projects
            ORDER BY COALESCE(last_opened_at_utc, updated_at_utc) DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);

        return await ReadListAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task<ProjectIndexEntry?> GetByIdAsync(string projectId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT project_id, name, folder_path, project_json_path, thumbnail_path,
                   aspect_preset, fps, duration_us, has_missing_media,
                   created_at_utc, updated_at_utc, last_opened_at_utc
            FROM projects
            WHERE project_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", projectId);

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapRow(reader) : null;
    }

    public async Task<ProjectIndexEntry?> GetByFolderPathAsync(string folderPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        string normalized = NormalizeFolderPath(folderPath);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT project_id, name, folder_path, project_json_path, thumbnail_path,
                   aspect_preset, fps, duration_us, has_missing_media,
                   created_at_utc, updated_at_utc, last_opened_at_utc
            FROM projects
            WHERE folder_path = $folder COLLATE NOCASE;
            """;
        cmd.Parameters.AddWithValue("$folder", normalized);

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapRow(reader) : null;
    }

    public async Task UpsertAsync(ProjectIndexEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string normalizedFolder = NormalizeFolderPath(entry.FolderPath);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO projects (
                project_id, name, folder_path, project_json_path, thumbnail_path,
                aspect_preset, fps, duration_us, has_missing_media,
                created_at_utc, updated_at_utc, last_opened_at_utc
            ) VALUES (
                $id, $name, $folder, $jsonPath, $thumb,
                $preset, $fps, $durationUs, $missing,
                $created, $updated, $lastOpened
            )
            ON CONFLICT(project_id) DO UPDATE SET
                name = excluded.name,
                folder_path = excluded.folder_path,
                project_json_path = excluded.project_json_path,
                thumbnail_path = excluded.thumbnail_path,
                aspect_preset = excluded.aspect_preset,
                fps = excluded.fps,
                duration_us = excluded.duration_us,
                has_missing_media = excluded.has_missing_media,
                updated_at_utc = excluded.updated_at_utc,
                last_opened_at_utc = COALESCE(excluded.last_opened_at_utc, projects.last_opened_at_utc);
            """;
        cmd.Parameters.AddWithValue("$id", entry.ProjectId);
        cmd.Parameters.AddWithValue("$name", entry.Name);
        cmd.Parameters.AddWithValue("$folder", normalizedFolder);
        cmd.Parameters.AddWithValue("$jsonPath", Path.GetFullPath(entry.ProjectJsonPath));
        cmd.Parameters.AddWithValue("$thumb", (object?)entry.ThumbnailPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$preset", entry.AspectPreset.ToString());
        cmd.Parameters.AddWithValue("$fps", entry.Fps);
        cmd.Parameters.AddWithValue("$durationUs", entry.DurationUs);
        cmd.Parameters.AddWithValue("$missing", entry.HasMissingMedia ? 1 : 0);
        cmd.Parameters.AddWithValue("$created", entry.CreatedAtUtc.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue("$updated", entry.UpdatedAtUtc.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue(
            "$lastOpened",
            entry.LastOpenedAtUtc.HasValue
                ? entry.LastOpenedAtUtc.Value.ToUniversalTime().ToString("O")
                : DBNull.Value);

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateLastOpenedAsync(string projectId, DateTimeOffset openedAtUtc, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE projects SET last_opened_at_utc = $opened WHERE project_id = $id;";
        cmd.Parameters.AddWithValue("$opened", openedAtUtc.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue("$id", projectId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string projectId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM projects WHERE project_id = $id;";
        cmd.Parameters.AddWithValue("$id", projectId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<ProjectIndexEntry>> ReadListAsync(SqliteCommand cmd, CancellationToken ct)
    {
        List<ProjectIndexEntry> list = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(MapRow(reader));
        }

        return list;
    }

    private static ProjectIndexEntry MapRow(SqliteDataReader r)
    {
        CanvasPreset preset = Enum.TryParse<CanvasPreset>(r.GetString(5), ignoreCase: true, out var parsed)
            ? parsed
            : CanvasPreset.Landscape16x9;

        return new ProjectIndexEntry(
            ProjectId: r.GetString(0),
            Name: r.GetString(1),
            FolderPath: r.GetString(2),
            ProjectJsonPath: r.GetString(3),
            ThumbnailPath: r.IsDBNull(4) ? null : r.GetString(4),
            AspectPreset: preset,
            Fps: r.GetInt32(6),
            DurationUs: r.GetInt64(7),
            HasMissingMedia: r.GetInt32(8) != 0,
            CreatedAtUtc: DateTimeOffset.Parse(r.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            UpdatedAtUtc: DateTimeOffset.Parse(r.GetString(10), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            LastOpenedAtUtc: r.IsDBNull(11)
                ? null
                : DateTimeOffset.Parse(r.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }

    private static string NormalizeFolderPath(string folderPath) =>
        Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
