using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using Xunit;

namespace WaveStudio.Tests.Core;

public sealed class Wave1AAnd1BTests : IDisposable
{
    private readonly string _tempDir;

    public Wave1AAnd1BTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ws_w1ab_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void MediaCollector_CopiesDeduplicatesSkipsAndPreservesOriginals()
    {
        string extDir = Path.Combine(_tempDir, "external");
        string projDir = Path.Combine(_tempDir, "project");
        Directory.CreateDirectory(extDir);
        Directory.CreateDirectory(projDir);

        string imgA = Path.Combine(extDir, "cover.png");
        string imgDup = Path.Combine(extDir, "cover_copy.png");
        byte[] bytes = [137, 80, 78, 71, 1, 2, 3, 4];
        File.WriteAllBytes(imgA, bytes);
        File.WriteAllBytes(imgDup, bytes);

        Project project = Project.CreateDefault("Collect Test");
        MediaAsset a1 = new() { Id = "a1", DisplayName = "cover.png", Type = MediaAssetType.Image, PathMode = AssetPathMode.Absolute, Path = imgA };
        MediaAsset a2 = new() { Id = "a2", DisplayName = "cover_copy.png", Type = MediaAssetType.Image, PathMode = AssetPathMode.Absolute, Path = imgDup };
        MediaAsset aMissing = new() { Id = "a3", DisplayName = "gone.png", Type = MediaAssetType.Image, PathMode = AssetPathMode.Absolute, Path = Path.Combine(extDir, "gone.png") };
        project.Assets.AddRange([a1, a2, aMissing]);

        MediaCollectionReport r1 = MediaCollector.CollectIntoProject(project, projDir);
        Assert.Equal(1, r1.CopiedCount);
        Assert.Equal(1, r1.DeduplicatedCount);
        Assert.Equal(0, r1.SkippedCount);
        Assert.Equal(1, r1.FailedCount);
        Assert.Equal(AssetPathMode.Relative, a1.PathMode);
        Assert.Equal(AssetPathMode.Relative, a2.PathMode);
        Assert.Equal(a1.Path, a2.Path);
        Assert.True(File.Exists(imgA));
        Assert.True(File.Exists(AssetPathResolver.Resolve(a1, projDir)));

        // Second run skips already-collected relative assets cleanly
        MediaCollectionReport r2 = MediaCollector.CollectIntoProject(project, projDir);
        Assert.Equal(0, r2.CopiedCount);
        Assert.Equal(2, r2.SkippedCount);
        Assert.Equal(1, r2.FailedCount);
    }

    [Fact]
    public async Task BatchRelinkPlanner_MatchesByFilenameAndRelinksInSingleUndo()
    {
        string projDir = Path.Combine(_tempDir, "proj_batch");
        string movedDir = Path.Combine(_tempDir, "moved_media", "nested");
        Directory.CreateDirectory(projDir);
        Directory.CreateDirectory(movedDir);

        string newPng = Path.Combine(movedDir, "bg.png");
        string newWav = Path.Combine(movedDir, "song.wav");
        File.WriteAllBytes(newPng, [137, 80, 78, 71]);
        File.WriteAllBytes(newWav, [82, 73, 70, 70]);

        Project project = Project.CreateDefault("Batch Relink");
        MediaAsset img = new() { Id = "a_img", DisplayName = "bg.png", Type = MediaAssetType.Image, PathMode = AssetPathMode.Absolute, Path = @"Z:\old\bg.png" };
        MediaAsset aud = new() { Id = "a_aud", DisplayName = "song.wav", Type = MediaAssetType.Audio, PathMode = AssetPathMode.Absolute, Path = @"Z:\old\song.wav" };
        MediaAsset miss = new() { Id = "a_miss", DisplayName = "other.png", Type = MediaAssetType.Image, PathMode = AssetPathMode.Absolute, Path = @"Z:\old\other.png" };
        project.Assets.AddRange([img, aud, miss]);

        BatchRelinkPlan plan = await BatchRelinkPlanner.ScanFolderAsync(
            project, projDir, Path.Combine(_tempDir, "moved_media"),
            new MediaRelinkValidator(), new FakeProbeProvider());

        Assert.Equal(2, plan.Matches.Count);
        Assert.Single(plan.Unmatched);

        CommandHistory history = new();
        IUndoableCommand? cmd = BatchRelinkPlanner.BuildUndoableCommand(project, projDir, plan);
        Assert.NotNull(cmd);
        history.Execute(cmd!);
        Assert.Equal(newPng, img.Path);
        Assert.Equal(newWav, aud.Path);

        history.Undo();
        Assert.Equal(@"Z:\old\bg.png", img.Path);
        Assert.Equal(@"Z:\old\song.wav", aud.Path);
    }

    [Fact]
    public void ModulatedFloat_EvaluatesKeyframesAndCubicEasingsDeterministically()
    {
        ModulatedFloat scale = ModulatedFloat.From(1.0);
        Assert.Equal(1.0, scale.EvaluateAt(500_000));

        scale.UpsertKeyframe(0, 1.0, EasingKind.Linear);
        scale.UpsertKeyframe(1_000_000, 2.0, EasingKind.Linear);
        Assert.Equal(1.0, scale.EvaluateAt(-100), precision: 6);
        Assert.Equal(1.5, scale.EvaluateAt(500_000), precision: 6);
        Assert.Equal(2.0, scale.EvaluateAt(2_000_000), precision: 6);

        // EaseIn cubic at t=0.5 -> 0.5^3 = 0.125
        scale.UpsertKeyframe(1_000_000, 2.0, EasingKind.EaseIn);
        Assert.Equal(1.125, scale.EvaluateAt(500_000), precision: 6);

        // EaseOut cubic at t=0.5 -> 1 - 0.5^3 = 0.875
        scale.UpsertKeyframe(1_000_000, 2.0, EasingKind.EaseOut);
        Assert.Equal(1.875, scale.EvaluateAt(500_000), precision: 6);

        // Remove keyframe cleanly
        Assert.True(scale.RemoveKeyframe(1_000_000));
        Assert.Single(scale.Keyframes);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
    }

    private sealed class FakeProbeProvider : IMediaProbeProvider
    {
        public Task<MediaProbeResult> ProbeAsync(string path, MediaAssetType? expectedType = null, CancellationToken ct = default) =>
            Task.FromResult(new MediaProbeResult(
                Exists: File.Exists(path),
                Readable: File.Exists(path),
                IsDecodable: File.Exists(path),
                DetectedType: expectedType ?? MediaAssetType.Image,
                DurationUs: 10_000_000,
                Width: 1920,
                Height: 1080,
                CodecSummary: "fake",
                ErrorMessage: null));
    }
}
