using Microsoft.Data.Sqlite;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Models;
using WaveStudio.Storage.Sqlite;
using Xunit;

namespace WaveStudio.Tests.Storage;

public sealed class AssetMetadataCacheTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public AssetMetadataCacheTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wavestudio-meta-cache-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "wavestudio.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AssetMetadataCache_RoundTripsAndInvalidatesOnSizeOrMtimeChange()
    {
        var db = new SqliteDatabase(_dbPath);
        await new SchemaBootstrapper(db, Path.Combine(_tempDir, "Templates")).InitializeAsync();

        var repo = new AssetMetadataCacheRepository(db);
        string mediaPath = Path.Combine(_tempDir, "song.mp3");
        DateTimeOffset writeUtc = DateTimeOffset.Parse("2026-12-26T10:00:00Z");

        var entry = new AssetMetadataCacheEntry(
            PathHash: IAssetMetadataCacheRepository.ComputePathHash(mediaPath),
            FullPath: mediaPath,
            FileSizeBytes: 8_412_904,
            LastWriteUtc: writeUtc,
            MediaType: MediaAssetType.Audio,
            DurationUs: 208_000_000,
            Width: null,
            Height: null,
            CodecSummary: "mp3 48000Hz stereo",
            CachedAtUtc: DateTimeOffset.UtcNow);

        await repo.UpsertAsync(entry);

        // Exact size & mtime hits cache.
        AssetMetadataCacheEntry? hit = await repo.GetValidAsync(mediaPath, 8_412_904, writeUtc);
        Assert.NotNull(hit);
        Assert.Equal(208_000_000, hit!.DurationUs);
        Assert.Equal("mp3 48000Hz stereo", hit.CodecSummary);

        // Size change invalidates cleanly.
        Assert.Null(await repo.GetValidAsync(mediaPath, 8_412_905, writeUtc));

        // Mtime change invalidates cleanly.
        Assert.Null(await repo.GetValidAsync(mediaPath, 8_412_904, writeUtc.AddSeconds(1)));

        await repo.DeleteByPathAsync(mediaPath);
        Assert.Null(await repo.GetValidAsync(mediaPath, 8_412_904, writeUtc));
    }
}
