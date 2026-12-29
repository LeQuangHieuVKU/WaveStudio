using WaveStudio.Core.Common;
using WaveStudio.Core.Export;
using WaveStudio.Core.Models;
using Xunit;

namespace WaveStudio.Tests.Core;

public sealed class ExportCalculatorAndValidatorTests : IDisposable
{
    private readonly string _tempDir;

    public ExportCalculatorAndValidatorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wavestudio-export-core-test-" + Guid.NewGuid().ToString("N"));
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
    [InlineData(CanvasPreset.Landscape16x9, ExportResolutionTier.Hd720p, 1280, 720)]
    [InlineData(CanvasPreset.Landscape16x9, ExportResolutionTier.FullHd1080p, 1920, 1080)]
    [InlineData(CanvasPreset.Portrait9x16, ExportResolutionTier.Hd720p, 720, 1280)]
    [InlineData(CanvasPreset.Portrait9x16, ExportResolutionTier.FullHd1080p, 1080, 1920)]
    [InlineData(CanvasPreset.Square1x1, ExportResolutionTier.Hd720p, 720, 720)]
    [InlineData(CanvasPreset.Square1x1, ExportResolutionTier.FullHd1080p, 1080, 1080)]
    public void ResolutionCalculator_ReturnsExactEvenDimensionsForAllPresets(
        CanvasPreset preset,
        ExportResolutionTier tier,
        int expectedW,
        int expectedH)
    {
        (int w, int h) = ExportResolutionCalculator.GetOutputDimensions(preset, tier);
        Assert.Equal(expectedW, w);
        Assert.Equal(expectedH, h);
        Assert.Equal(0, w % 2);
        Assert.Equal(0, h % 2);
    }

    [Fact]
    public void FileSizeEstimator_MatchesSpecBitrateAndPresetOrdering()
    {
        // Custom bitrate: (8000 + 192) kbps * 60s / 8 = 61,440,000 bytes
        long custom = ExportFileSizeEstimator.EstimateBytes(
            1920, 1080, 60, 60_000_000, ExportQualityMode.CustomBitrate, customBitrateKbps: 8000, audioBitrateKbps: 192);
        Assert.Equal(61_440_000L, custom);

        long standard = ExportFileSizeEstimator.EstimateBytes(1920, 1080, 60, 60_000_000, ExportQualityMode.Standard);
        long high = ExportFileSizeEstimator.EstimateBytes(1920, 1080, 60, 60_000_000, ExportQualityMode.High);
        long crf18 = ExportFileSizeEstimator.EstimateBytes(1920, 1080, 60, 60_000_000, ExportQualityMode.CustomCrf, customCrf: 18);
        long crf28 = ExportFileSizeEstimator.EstimateBytes(1920, 1080, 60, 60_000_000, ExportQualityMode.CustomCrf, customCrf: 28);

        Assert.True(standard > 0);
        Assert.True(high > standard);
        Assert.True(crf18 > crf28);
        Assert.Contains("MB (est.)", ExportFileSizeEstimator.FormatEstimate(custom));
        Assert.Contains("GB (est.)", ExportFileSizeEstimator.FormatEstimate(2L * 1024 * 1024 * 1024));
    }

    [Fact]
    public void ExportPreflightValidator_BlocksMissingActiveMediaFfmpegAndLowDiskSpace()
    {
        var project = Project.CreateDefault("Export Preflight", CanvasPreset.Landscape16x9, 60);
        project.WorkArea = new WorkArea { StartUs = 0, EndUs = 30_000_000 };

        string existingImg = Path.Combine(_tempDir, "bg.png");
        File.WriteAllText(existingImg, "png");

        var okAsset = new MediaAsset
        {
            Id = "a_ok",
            Type = MediaAssetType.Image,
            DisplayName = "bg.png",
            Path = existingImg,
            PathMode = AssetPathMode.Absolute
        };
        var missingActive = new MediaAsset
        {
            Id = "a_missing_active",
            Type = MediaAssetType.Audio,
            DisplayName = "missing-song.mp3",
            Path = Path.Combine(_tempDir, "missing-song.mp3"),
            PathMode = AssetPathMode.Absolute
        };
        var missingUnused = new MediaAsset
        {
            Id = "a_missing_unused",
            Type = MediaAssetType.Video,
            DisplayName = "unused.mp4",
            Path = Path.Combine(_tempDir, "unused.mp4"),
            PathMode = AssetPathMode.Absolute
        };

        project.Assets.AddRange([okAsset, missingActive, missingUnused]);
        project.Tracks.Single(t => t.Type == TrackType.Image).Clips.Add(new Clip
        {
            Id = "c_img",
            Type = TrackType.Image,
            AssetId = "a_ok",
            StartUs = 0,
            DurationUs = 30_000_000
        });
        project.Tracks.Single(t => t.Type == TrackType.Audio).Clips.Add(new Clip
        {
            Id = "c_aud",
            Type = TrackType.Audio,
            AssetId = "a_missing_active",
            StartUs = 0,
            DurationUs = 30_000_000
        });

        var settings = new ExportSettings(
            OutputPath: Path.Combine(_tempDir, "out.mp4"),
            Fps: 60,
            AudioBitrateKbps: 192);

        // Missing active audio + missing FFmpeg + low disk space all reported clearly.
        ExportPreflightResult blocked = ExportPreflightValidator.Validate(
            project,
            _tempDir,
            settings,
            isFfmpegValid: false,
            isSelectedEncoderAvailable: false,
            availableFreeDiskBytes: 100L * 1024 * 1024);

        Assert.False(blocked.CanExport);
        Assert.Single(blocked.MissingActiveAssets);
        Assert.Equal("a_missing_active", blocked.MissingActiveAssets[0].Id);
        Assert.Contains(blocked.Errors, e => e.Code == "FFMPEG_MISSING_OR_INVALID");
        Assert.Contains(blocked.Errors, e => e.Code == "EXPORT_MISSING_MEDIA" && e.Category == ErrorCategory.MediaMissing);
        Assert.Contains(blocked.Errors, e => e.Code == "DISK_SPACE_LOW");

        // Once active media exists, FFmpeg is valid, encoder is available, and disk space suffices -> CanExport == true
        // (even though missingUnused is still missing!).
        File.WriteAllText(missingActive.Path, "mp3");
        ExportPreflightResult ready = ExportPreflightValidator.Validate(
            project,
            _tempDir,
            settings,
            isFfmpegValid: true,
            isSelectedEncoderAvailable: true,
            availableFreeDiskBytes: 10L * 1024 * 1024 * 1024);

        Assert.True(ready.CanExport);
        Assert.Empty(ready.Errors);
        Assert.Empty(ready.MissingActiveAssets);
    }
}
