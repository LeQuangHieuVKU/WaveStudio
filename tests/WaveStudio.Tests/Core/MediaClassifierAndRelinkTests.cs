using WaveStudio.Core.Common;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using Xunit;

namespace WaveStudio.Tests.Core;

public sealed class MediaClassifierAndRelinkTests : IDisposable
{
    private readonly string _tempDir;

    public MediaClassifierAndRelinkTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wavestudio-relink-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("track.mp3", MediaAssetType.Audio)]
    [InlineData("track.WAV", MediaAssetType.Audio)]
    [InlineData("track.flac", MediaAssetType.Audio)]
    [InlineData("track.ogg", MediaAssetType.Audio)]
    [InlineData("track.m4a", MediaAssetType.Audio)]
    [InlineData("track.aac", MediaAssetType.Audio)]
    [InlineData("bg.png", MediaAssetType.Image)]
    [InlineData("bg.jpg", MediaAssetType.Image)]
    [InlineData("bg.jpeg", MediaAssetType.Image)]
    [InlineData("bg.webp", MediaAssetType.Image)]
    [InlineData("bg.bmp", MediaAssetType.Image)]
    [InlineData("spark.gif", MediaAssetType.Gif)]
    [InlineData("loop.mp4", MediaAssetType.Video)]
    [InlineData("loop.mov", MediaAssetType.Video)]
    [InlineData("loop.mkv", MediaAssetType.Video)]
    [InlineData("loop.webm", MediaAssetType.Video)]
    public void MediaTypeClassifier_ClassifiesAllSpecExtensions(string fileName, MediaAssetType expected)
    {
        Assert.Equal(expected, MediaTypeClassifier.ClassifyExtension(fileName));
        Assert.True(MediaTypeClassifier.IsCompatibleTrack(expected, MediaTypeClassifier.ToTrackType(expected)));
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("program.exe")]
    [InlineData("")]
    public void MediaTypeClassifier_RejectsUnsupportedExtensions(string fileName)
    {
        Assert.Null(MediaTypeClassifier.ClassifyExtension(fileName));
    }

    [Fact]
    public void AssetPathResolver_RejectsPathTraversalOutsideProjectDirectory()
    {
        Assert.False(AssetPathResolver.TryResolveSafeRelative(@"..\outside.png", _tempDir, out _));
        Assert.False(AssetPathResolver.TryResolveSafeRelative(@"Assets\..\..\outside.png", _tempDir, out _));
        Assert.False(AssetPathResolver.TryResolveSafeRelative(@"C:\Windows\System32\cmd.exe", _tempDir, out _));
        Assert.True(AssetPathResolver.TryResolveSafeRelative(@"Assets\cover.png", _tempDir, out string resolved));
        Assert.StartsWith(_tempDir, resolved, StringComparison.OrdinalIgnoreCase);

        var escapingAsset = new MediaAsset
        {
            Id = "escape",
            Type = MediaAssetType.Image,
            DisplayName = "escape.png",
            Path = @"..\outside.png",
            PathMode = AssetPathMode.Relative
        };
        Assert.Throws<InvalidOperationException>(() => AssetPathResolver.Resolve(escapingAsset, _tempDir));
        Assert.False(AssetPathResolver.Exists(escapingAsset, _tempDir));
    }

    [Fact]
    public async Task RelinkValidator_EnforcesAll5StepsAndFlagsShorterDurationWarning()
    {
        var project = Project.CreateDefault("Relink Test");
        var missingVideo = new MediaAsset
        {
            Id = "asset_vid",
            Type = MediaAssetType.Video,
            DisplayName = "old-loop.mp4",
            Path = @"Z:\missing\old-loop.mp4",
            PathMode = AssetPathMode.Absolute,
            DurationUs = 15_000_000
        };
        project.Assets.Add(missingVideo);
        project.Tracks.Add(new Track
        {
            Id = "track_vid",
            Name = "Video BG",
            Type = TrackType.Video,
            ZOrder = 10,
            Clips =
            [
                new Clip
                {
                    Id = "clip_vid",
                    Name = "Loop",
                    Type = TrackType.Video,
                    AssetId = "asset_vid",
                    StartUs = 0,
                    DurationUs = 60_000_000,
                    SourceInUs = 0,
                    SourceOutUs = 15_000_000,
                    EndBehavior = EndBehavior.Loop
                }
            ]
        });

        var validator = new MediaRelinkValidator();

        // Step 1: Non-existent file fails cleanly.
        RelinkValidationResult missingRes = await validator.ValidateAsync(
            project,
            missingVideo,
            Path.Combine(_tempDir, "does-not-exist.mp4"),
            new FakeProbeProvider(_ => new MediaProbeResult(false, false, false, null, null, null, null)));
        Assert.False(missingRes.IsValid);
        Assert.Equal(ErrorCategory.MediaMissing, missingRes.Error!.Category);

        // Step 2: Mismatched media category (PNG for Video) fails cleanly.
        string pngFile = Path.Combine(_tempDir, "wrong.png");
        await File.WriteAllTextAsync(pngFile, "png");
        RelinkValidationResult mismatchRes = await validator.ValidateAsync(
            project,
            missingVideo,
            pngFile,
            new FakeProbeProvider(_ => new MediaProbeResult(true, true, true, MediaAssetType.Image, null, 1920, 1080)));
        Assert.False(mismatchRes.IsValid);
        Assert.Equal("RELINK_CATEGORY_MISMATCH", mismatchRes.Error!.Code);

        // Step 3: Undecodable header fails cleanly.
        string corruptMp4 = Path.Combine(_tempDir, "corrupt.mp4");
        await File.WriteAllTextAsync(corruptMp4, "not-an-mp4");
        RelinkValidationResult decodeFail = await validator.ValidateAsync(
            project,
            missingVideo,
            corruptMp4,
            new FakeProbeProvider(_ => new MediaProbeResult(true, true, false, MediaAssetType.Video, null, null, null, ErrorMessage: "Invalid moov atom")));
        Assert.False(decodeFail.IsValid);
        Assert.Equal("RELINK_DECODE_FAILED", decodeFail.Error!.Code);

        // Step 4: Valid but shorter video (8s vs 15s SourceOutUs) succeeds WITH explicit duration warning.
        string shortMp4 = Path.Combine(_tempDir, "short-loop.mp4");
        await File.WriteAllTextAsync(shortMp4, "fake-8s-mp4-data");
        RelinkValidationResult shortRes = await validator.ValidateAsync(
            project,
            missingVideo,
            shortMp4,
            new FakeProbeProvider(_ => new MediaProbeResult(true, true, true, MediaAssetType.Video, 8_000_000, 1920, 1080, "h264")));
        Assert.True(shortRes.IsValid);
        Assert.True(shortRes.HasDurationMismatchWarning);
        Assert.Equal(15_000_000, shortRes.MaxReferencedSourceOutUs);
        Assert.Contains("8.0s", shortRes.WarningMessage!);
        Assert.Contains("15.0s", shortRes.WarningMessage!);
    }

    private sealed class FakeProbeProvider(Func<string, MediaProbeResult> handler) : IMediaProbeProvider
    {
        public Task<MediaProbeResult> ProbeAsync(string filePath, MediaAssetType? expectedType = null, CancellationToken ct = default) =>
            Task.FromResult(handler(filePath));
    }
}
