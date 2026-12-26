using System.Globalization;
using Microsoft.Data.Sqlite;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Models;

namespace WaveStudio.Storage.Sqlite;

public sealed class TemplateRepository(SqliteDatabase database) : ITemplateRepository
{
    private readonly SqliteDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<IReadOnlyList<TemplateEntry>> GetAllAsync(CancellationToken ct = default)
    {
        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT template_id, name, description, is_built_in, folder_path, thumbnail_path,
                   aspect_preset, fps, created_at_utc
            FROM templates
            ORDER BY is_built_in DESC, created_at_utc DESC;
            """;

        List<TemplateEntry> list = [];
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(MapRow(reader));
        }

        return list;
    }

    public async Task<TemplateEntry?> GetByIdAsync(string templateId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templateId);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT template_id, name, description, is_built_in, folder_path, thumbnail_path,
                   aspect_preset, fps, created_at_utc
            FROM templates
            WHERE template_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", templateId);

        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? MapRow(reader) : null;
    }

    public async Task UpsertAsync(TemplateEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO templates (
                template_id, name, description, is_built_in, folder_path, thumbnail_path,
                aspect_preset, fps, created_at_utc
            ) VALUES (
                $id, $name, $desc, $builtIn, $folder, $thumb,
                $preset, $fps, $created
            )
            ON CONFLICT(template_id) DO UPDATE SET
                name = excluded.name,
                description = excluded.description,
                is_built_in = excluded.is_built_in,
                folder_path = excluded.folder_path,
                thumbnail_path = excluded.thumbnail_path,
                aspect_preset = excluded.aspect_preset,
                fps = excluded.fps;
            """;
        cmd.Parameters.AddWithValue("$id", entry.TemplateId);
        cmd.Parameters.AddWithValue("$name", entry.Name);
        cmd.Parameters.AddWithValue("$desc", (object?)entry.Description ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$builtIn", entry.IsBuiltIn ? 1 : 0);
        cmd.Parameters.AddWithValue("$folder", Path.GetFullPath(entry.FolderPath));
        cmd.Parameters.AddWithValue("$thumb", (object?)entry.ThumbnailPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$preset", entry.AspectPreset.ToString());
        cmd.Parameters.AddWithValue("$fps", entry.Fps);
        cmd.Parameters.AddWithValue("$created", entry.CreatedAtUtc.ToUniversalTime().ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string templateId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templateId);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM templates WHERE template_id = $id;";
        cmd.Parameters.AddWithValue("$id", templateId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static TemplateEntry MapRow(SqliteDataReader r)
    {
        CanvasPreset preset = Enum.TryParse<CanvasPreset>(r.GetString(6), ignoreCase: true, out var parsed)
            ? parsed
            : CanvasPreset.Landscape16x9;

        return new TemplateEntry(
            TemplateId: r.GetString(0),
            Name: r.GetString(1),
            Description: r.IsDBNull(2) ? null : r.GetString(2),
            IsBuiltIn: r.GetInt32(3) != 0,
            FolderPath: r.GetString(4),
            ThumbnailPath: r.IsDBNull(5) ? null : r.GetString(5),
            AspectPreset: preset,
            Fps: r.GetInt32(7),
            CreatedAtUtc: DateTimeOffset.Parse(r.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }
}
