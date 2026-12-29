using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using WaveStudio.Core.Shortcuts;
using WaveStudio.Core.Timeline;
using WaveStudio.ViewModels;
using WaveStudio.ViewModels.Dialogs;
using Xunit;

namespace WaveStudio.Tests.ViewModels;

public sealed class Phase2AssetsRelinkReplaceAudioTests : IDisposable
{
    private readonly string _tempDir;

    public Phase2AssetsRelinkReplaceAudioTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WaveStudio_P2VM_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task VideoBackgroundImport_DefaultsToMutedExcludedFromAnalysisAndLoopEndBehavior()
    {
        string videoPath = CreateTempFile("bg_loop.mp4", 64);
        StubProbeProvider probe = new();
        probe.SetResult(videoPath, new MediaProbeResult(true, true, true, MediaAssetType.Video, 12_000_000, 1920, 1080, "H264"));

        StudioTestRig rig = CreateRig(probe);
        IReadOnlyList<MediaAsset> imported = await rig.Workspace.Assets.ImportFilesAsync([videoPath], addToTimeline: true);

        Assert.Single(imported);
        Track videoTrack = Assert.Single(rig.Workspace.Project.Tracks, t => t.Type == TrackType.Video);
        Clip videoClip = Assert.Single(videoTrack.Clips);

        Assert.NotNull(videoClip.VideoAudio);
        Assert.False(videoClip.VideoAudio!.Enabled);
        Assert.Equal(1.0, videoClip.VideoAudio.Volume);
        Assert.False(videoClip.VideoAudio.IncludeInAnalysisMix);
        Assert.Equal(EndBehavior.Loop, videoClip.EndBehavior);
        Assert.Equal(TimingBehavior.FixedDuration, videoClip.TimingBehavior);
    }

    [Fact]
    public async Task MissingMediaDetection_AndValidatedManualRelink_EnforcesCategoryAndDurationWarningAndUndoes()
    {
        string origVideo = CreateTempFile("clip_orig.mp4", 64);
        string wrongImage = CreateTempFile("wrong_type.png", 64);
        string shorterVideo = CreateTempFile("clip_short.mp4", 64);

        StubProbeProvider probe = new();
        probe.SetResult(origVideo, new MediaProbeResult(true, true, true, MediaAssetType.Video, 15_000_000, 1920, 1080, "H264"));
        probe.SetResult(wrongImage, new MediaProbeResult(true, true, true, MediaAssetType.Image, null, 1920, 1080, "PNG"));
        probe.SetResult(shorterVideo, new MediaProbeResult(true, true, true, MediaAssetType.Video, 8_000_000, 1920, 1080, "H264"));

        StudioTestRig rig = CreateRig(probe);
        await rig.Workspace.Assets.ImportFilesAsync([origVideo], addToTimeline: true);
        Assert.False(rig.Workspace.Assets.HasMissingMedia);

        // Delete original file to trigger Missing Media detection.
        File.Delete(origVideo);
        rig.Workspace.Assets.Refresh();
        Assert.True(rig.Workspace.Assets.HasMissingMedia);
        Assert.Equal(1, rig.Workspace.Assets.MissingAssetCount);
        AssetRowViewModel missingRow = Assert.Single(rig.Workspace.Assets.FilteredAssets);
        Assert.True(missingRow.IsMissing);

        // Open Relink dialog: verify category mismatch is rejected, shorter duration warns and blocks Confirm until acknowledged.
        rig.Dialogs.RelinkMediaHandler = async vm =>
        {
            // Step A: wrong category -> invalid
            vm.CandidatePath = wrongImage;
            await vm.ValidateCandidateAsync();
            Assert.False(vm.IsValid);
            Assert.False(vm.ConfirmCommand.CanExecute(null));

            // Step B: shorter video -> valid with warning; Confirm disabled until checkbox checked
            vm.CandidatePath = shorterVideo;
            await vm.ValidateCandidateAsync();
            Assert.True(vm.IsValid);
            Assert.True(vm.HasDurationMismatchWarning);
            Assert.False(vm.ConfirmCommand.CanExecute(null));

            vm.AcknowledgeDurationWarning = true;
            Assert.True(vm.ConfirmCommand.CanExecute(null));
            vm.ConfirmCommand.Execute(null);
            return vm.IsConfirmed;
        };

        await rig.Workspace.Assets.RelinkAssetCommand.ExecuteAsync(missingRow);

        Assert.False(rig.Workspace.Assets.HasMissingMedia);
        Assert.Equal(shorterVideo, rig.Workspace.Project.Assets[0].Path);

        // Undo restores missing original path cleanly.
        rig.Workspace.Undo();
        Assert.Equal(origVideo, rig.Workspace.Project.Assets[0].Path);
        Assert.True(rig.Workspace.Assets.HasMissingMedia);
    }

    [Fact]
    public async Task ReplaceProjectAudio_OptionA_AdjustsFullTrackAndWorkArea_LeavesFixedAndEffectsUntouched_UndoesAtomically()
    {
        string song1 = CreateTempFile("song1.wav", 128);
        string song2 = CreateTempFile("song2.wav", 128);
        string bgImg = CreateTempFile("cover.png", 64);

        StubProbeProvider probe = new();
        probe.SetResult(song1, new MediaProbeResult(true, true, true, MediaAssetType.Audio, 120_000_000, null, null, "WAV"));
        probe.SetResult(song2, new MediaProbeResult(true, true, true, MediaAssetType.Audio, 90_000_000, null, null, "WAV"));
        probe.SetResult(bgImg, new MediaProbeResult(true, true, true, MediaAssetType.Image, null, 1920, 1080, "PNG"));

        StudioTestRig rig = CreateRig(probe);
        await rig.Workspace.Assets.ImportFilesAsync([song1], addToTimeline: true);
        await rig.Workspace.Assets.ImportFilesAsync([bgImg], addToTimeline: true);

        // Add a FixedDuration effect clip that must remain completely untouched.
        rig.Workspace.Timeline.AddTrack(TrackType.Effect);
        Track fxTrack = rig.Workspace.Project.Tracks.First(t => t.Type == TrackType.Effect);
        Clip fxClip = new()
        {
            Id = "clip_fx_01",
            Name = "Drop Bass Pulse",
            Type = TrackType.Effect,
            StartUs = 10_000_000,
            DurationUs = 15_000_000,
            TimingBehavior = TimingBehavior.FixedDuration,
            Effect = new EffectPayload { Kind = EffectKind.BassPulse }
        };
        fxTrack.Clips.Add(fxClip);

        Clip bgClip = rig.Workspace.Project.Tracks.First(t => t.Type == TrackType.Image).Clips[0];
        Assert.Equal(TimingBehavior.FullTrack, bgClip.TimingBehavior);
        Assert.Equal(120_000_000, bgClip.DurationUs);

        // Confirm Option A in ReplaceAudioDialog
        bool dialogOpened = false;
        rig.Dialogs.ReplaceAudioHandler = vm =>
        {
            dialogOpened = true;
            Assert.True(vm.IsOptionASelected);
            Assert.True(vm.HasAdjustments);
            vm.ConfirmCommand.Execute(null);
            return true;
        };

        bool replaced = await rig.Workspace.Assets.ReplaceProjectAudioWithFileAsync(song2);
        Assert.True(replaced);
        Assert.True(dialogOpened);

        Assert.Equal(90_000_000, rig.Workspace.Project.WorkArea.EndUs);
        Assert.Equal(90_000_000, bgClip.DurationUs);
        Assert.Equal(10_000_000, fxClip.StartUs);
        Assert.Equal(15_000_000, fxClip.DurationUs);

        // Single Undo restores original audio, FullTrack clip duration, and Work Area.
        rig.Workspace.Undo();
        Assert.Equal(120_000_000, rig.Workspace.Project.WorkArea.EndUs);
        Assert.Equal(120_000_000, bgClip.DurationUs);
        Assert.Equal(song1, rig.Workspace.Project.Assets.First(a => a.Id == rig.Workspace.Project.PrimaryAudioAssetId).Path);
    }

    [Fact]
    public async Task ReplaceProjectAudio_OptionB_AndFailedDecode_PreserveExistingTimingsAndProjectState()
    {
        string song1 = CreateTempFile("s1.wav", 128);
        string song2 = CreateTempFile("s2.wav", 128);
        string badSong = CreateTempFile("corrupt.wav", 16);

        StubProbeProvider probe = new();
        probe.SetResult(song1, new MediaProbeResult(true, true, true, MediaAssetType.Audio, 60_000_000, null, null, "WAV"));
        probe.SetResult(song2, new MediaProbeResult(true, true, true, MediaAssetType.Audio, 45_000_000, null, null, "WAV"));
        probe.SetResult(badSong, new MediaProbeResult(true, true, false, MediaAssetType.Audio, null, null, null, null, "Corrupt audio header."));

        StudioTestRig rig = CreateRig(probe);
        await rig.Workspace.Assets.ImportFilesAsync([song1], addToTimeline: true);
        string origPrimaryId = rig.Workspace.Project.PrimaryAudioAssetId!;

        // Failed decode leaves project completely untouched.
        bool failedResult = await rig.Workspace.Assets.ReplaceProjectAudioWithFileAsync(badSong);
        Assert.False(failedResult);
        Assert.Equal(origPrimaryId, rig.Workspace.Project.PrimaryAudioAssetId);
        Assert.Equal(60_000_000, rig.Workspace.Project.WorkArea.EndUs);

        // Option B replaces primary audio source without changing Work Area or clip timings.
        rig.Dialogs.ReplaceAudioHandler = vm =>
        {
            vm.IsOptionBSelected = true;
            vm.ConfirmCommand.Execute(null);
            return true;
        };

        bool ok = await rig.Workspace.Assets.ReplaceProjectAudioWithFileAsync(song2);
        Assert.True(ok);
        Assert.NotEqual(origPrimaryId, rig.Workspace.Project.PrimaryAudioAssetId);
        Assert.Equal(60_000_000, rig.Workspace.Project.WorkArea.EndUs);
    }

    private StudioTestRig CreateRig(IMediaProbeProvider probe)
    {
        Project project = Project.CreateDefault("Phase 2 Test");
        FakeDialogService dialogs = new();
        FakeToastService toasts = new();
        StudioWorkspaceViewModel ws = new(
            project,
            _tempDir,
            new WorkspaceLayoutViewModel(),
            new FakeAtomicProjectSaver(),
            new FakeProjectIndexRepository(),
            new FakeProjectFolderService(new FakeProjectIndexRepository(), new FakeTemplateRepository()),
            dialogs,
            new FakeFilePickerService(),
            toasts,
            new FakeThemeController(),
            () => { },
            engineBridge: null,
            mediaProbeProvider: probe,
            metadataCache: null,
            relinkValidator: new MediaRelinkValidator());
        return new StudioTestRig(ws, dialogs, toasts);
    }

    private string CreateTempFile(string name, int sizeBytes)
    {
        string path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, new byte[sizeBytes]);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException) { }
    }

    private sealed record StudioTestRig(
        StudioWorkspaceViewModel Workspace,
        FakeDialogService Dialogs,
        FakeToastService Toasts);
}

internal sealed class StubProbeProvider : IMediaProbeProvider
{
    private readonly Dictionary<string, MediaProbeResult> _results = new(StringComparer.OrdinalIgnoreCase);

    public void SetResult(string path, MediaProbeResult result) => _results[Path.GetFullPath(path)] = result;

    public Task<MediaProbeResult> ProbeAsync(string filePath, MediaAssetType? expectedType = null, CancellationToken ct = default)
    {
        if (_results.TryGetValue(Path.GetFullPath(filePath), out MediaProbeResult? res))
        {
            return Task.FromResult(res);
        }

        return Task.FromResult(new MediaProbeResult(false, false, false, null, null, null, null, null, "Not stubbed."));
    }
}
