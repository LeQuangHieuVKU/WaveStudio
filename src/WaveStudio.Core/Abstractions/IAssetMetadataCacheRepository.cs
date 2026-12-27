using System.Security.Cryptography;
using System.Text;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Abstractions;

public sealed record AssetMetadataCacheEntry(
    string PathHash,
    string FullPath,
    long FileSizeBytes,
    DateTimeOffset LastWriteUtc,
    MediaAssetType MediaType,
    long? DurationUs,
    int? Width,
    int? Height,
    string? CodecSummary,
    DateTimeOffset CachedAtUtc);

public interface IAssetMetadataCacheRepository
{
    Task<AssetMetadataCacheEntry?> GetValidAsync(
        string fullPath,
        long fileSizeBytes,
        DateTimeOffset lastWriteUtc,
        CancellationToken ct = default);

    Task UpsertAsync(AssetMetadataCacheEntry entry, CancellationToken ct = default);

    Task DeleteByPathAsync(string fullPath, CancellationToken ct = default);

    public static string ComputePathHash(string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        string normalized = Path.GetFullPath(fullPath).ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
