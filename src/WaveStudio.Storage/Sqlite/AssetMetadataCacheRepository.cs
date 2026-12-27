using System.Globalization;
using Microsoft.Data.Sqlite;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Models;

namespace WaveStudio.Storage.Sqlite;

public sealed class AssetMetadataCacheRepository(SqliteDatabase database) : IAssetMetadataCacheRepository
{
    private readonly SqliteDatabase _database = database ?? throw new ArgumentNullException(nameof(database));

    public async Task<AssetMetadataCacheEntry?> GetValidAsync(
        string fullPath,
        long fileSizeBytes,
        DateTimeOffset lastWriteUtc,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        string hash = IAssetMetadataCacheRepository.ComputePathHash(fullPath);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT path_hash, full_path, file_size_bytes, last_write_utc,
                   media_type, duration_us, width, height, codec_summary, cached_at_utc
            FROM asset_metadata_cache
            WHERE path_hash = $hash;
            """;
        cmd.Parameters.AddWithValue("$hash", hash);

        await using SqliteDataReader r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        long cachedSize = r.GetInt64(2);
        DateTimeOffset cachedWriteUtc = DateTimeOffset.Parse(
            r.GetString(3),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind);

        if (cachedSize != fileSizeBytes || cachedWriteUtc.ToUniversalTime() != lastWriteUtc.ToUniversalTime())
        {
            return null;
        }

        if (!Enum.TryParse<MediaAssetType>(r.GetString(4), ignoreCase: true, out MediaAssetType mediaType))
        {
            return null;
        }

        return new AssetMetadataCacheEntry(
            PathHash: r.GetString(0),
            FullPath: r.GetString(1),
            FileSizeBytes: cachedSize,
            LastWriteUtc: cachedWriteUtc,
            MediaType: mediaType,
            DurationUs: r.IsDBNull(5) ? null : r.GetInt64(5),
            Width: r.IsDBNull(6) ? null : r.GetInt32(6),
            Height: r.IsDBNull(7) ? null : r.GetInt32(7),
            CodecSummary: r.IsDBNull(8) ? null : r.GetString(8),
            CachedAtUtc: DateTimeOffset.Parse(r.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }

    public async Task UpsertAsync(AssetMetadataCacheEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string hash = string.IsNullOrWhiteSpace(entry.PathHash)
            ? IAssetMetadataCacheRepository.ComputePathHash(entry.FullPath)
            : entry.PathHash;

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO asset_metadata_cache (
                path_hash, full_path, file_size_bytes, last_write_utc,
                media_type, duration_us, width, height, codec_summary, cached_at_utc
            ) VALUES (
                $hash, $path, $size, $writeUtc,
                $type, $durationUs, $width, $height, $codec, $cachedUtc
            )
            ON CONFLICT(path_hash) DO UPDATE SET
                full_path = excluded.full_path,
                file_size_bytes = excluded.file_size_bytes,
                last_write_utc = excluded.last_write_utc,
                media_type = excluded.media_type,
                duration_us = excluded.duration_us,
                width = excluded.width,
                height = excluded.height,
                codec_summary = excluded.codec_summary,
                cached_at_utc = excluded.cached_at_utc;
            """;
        cmd.Parameters.AddWithValue("$hash", hash);
        cmd.Parameters.AddWithValue("$path", Path.GetFullPath(entry.FullPath));
        cmd.Parameters.AddWithValue("$size", entry.FileSizeBytes);
        cmd.Parameters.AddWithValue("$writeUtc", entry.LastWriteUtc.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue("$type", entry.MediaType.ToString());
        cmd.Parameters.AddWithValue("$durationUs", (object?)entry.DurationUs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$width", (object?)entry.Width ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$height", (object?)entry.Height ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$codec", (object?)entry.CodecSummary ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cachedUtc", (entry.CachedAtUtc == default ? DateTimeOffset.UtcNow : entry.CachedAtUtc).ToUniversalTime().ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteByPathAsync(string fullPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        string hash = IAssetMetadataCacheRepository.ComputePathHash(fullPath);

        await using SqliteConnection conn = await _database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM asset_metadata_cache WHERE path_hash = $hash;";
        cmd.Parameters.AddWithValue("$hash", hash);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
