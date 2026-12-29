using WaveStudio.Core.Models;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels;
using Xunit;

namespace WaveStudio.Tests.ViewModels;

public sealed class Phase2TimelineViewModelTests
{
    [Fact]
    public void Timeline_MoveTrimSplitDuplicateDelete_RespectsNonOverlapFullTrackFlipAndUndoRedo()
    {
        Project project = Project.CreateDefault("Timeline Ops");
        MockPhase2EngineBridge engine = new();
        using StudioWorkspaceViewModel ws = CreateWorkspace(project, engine);

        MediaAsset img = new()
        {
            Id = "asset_img_1",
            DisplayName = "bg.png",
            Type = MediaAssetType.Image,
            Path = @"C:\bg.png",
            Width = 1920,
            Height = 1080
        };
        project.Assets.Add(img);

        // Drop image -> creates FullTrack clip on Image track [0..30s]
        Clip? clip1 = ws.Timeline.DropAssetAt(img, null, 0);
        Assert.NotNull(clip1);
        Assert.Equal(TimingBehavior.FullTrack, clip1!.TimingBehavior);
        Assert.Equal(30_000_000, clip1.DurationUs);

        // Split at 10s -> flips BOTH halves to FixedDuration [0..10s] and [10..30s]
        ws.PlayheadUs = 10_000_000;
        ws.Timeline.SplitAtPlayhead();

        Track imgTrack = project.Tracks.First(t => t.Type == TrackType.Image);
        Assert.Equal(2, imgTrack.Clips.Count);
        Assert.Equal(TimingBehavior.FixedDuration, imgTrack.Clips[0].TimingBehavior);
        Assert.Equal(TimingBehavior.FixedDuration, imgTrack.Clips[1].TimingBehavior);
        Assert.Equal(10_000_000, imgTrack.Clips[0].EndUs);
        Assert.Equal(10_000_000, imgTrack.Clips[1].StartUs);

        // Move right clip backward into left clip -> MUST clamp to 10_000_000 (zero overlap!)
        Clip rightClip = imgTrack.Clips[1];
        ws.Timeline.CommitClipMove(rightClip.Id, imgTrack.Id, 2_000_000);
        Assert.Equal(10_000_000, rightClip.StartUs);

        // Trim right clip end down to 20s
        ws.Timeline.CommitClipTrimEnd(rightClip.Id, imgTrack.Id, 20_000_000);
        Assert.Equal(20_000_000, rightClip.EndUs);

        // Duplicate left clip [0..10s] (blocked at 10s by rightClip) -> auto-creates track directly above at 0s!
        ws.Timeline.SelectClip(imgTrack.Clips[0].Id);
        int tracksBeforeDup = project.Tracks.Count;
        ws.Timeline.DuplicateSelectedClip();
        Assert.Equal(tracksBeforeDup + 1, project.Tracks.Count);

        // Delete duplicated clip
        ws.Timeline.DeleteSelectedClip();

        // Undo all the way back to original single FullTrack clip!
        ws.Undo(); // undo delete
        ws.Undo(); // undo duplicate (removes auto-created track)
        Assert.Equal(tracksBeforeDup, project.Tracks.Count);
        ws.Undo(); // undo trim
        ws.Undo(); // undo split -> restores FullTrack!
        Assert.Single(imgTrack.Clips);
        Assert.Equal(TimingBehavior.FullTrack, imgTrack.Clips[0].TimingBehavior);
        Assert.Equal(30_000_000, imgTrack.Clips[0].DurationUs);
    }

    [Fact]
    public void Timeline_ZoomAtCursor_AndMagneticSnapToBeatsAndPlayhead_WorkAccurately()
    {
        Project project = Project.CreateDefault("Zoom Snap");
        using StudioWorkspaceViewModel ws = CreateWorkspace(project, new MockPhase2EngineBridge());

        // Cursor-anchored zoom: timestamp at viewportX=200 must stay identical before & after zoom.
        ws.Timeline.HorizontalScrollOffset = 100;
        double cursorX = 200;
        double timeBeforeSec = (ws.Timeline.HorizontalScrollOffset + cursorX) / ws.Timeline.PixelsPerSecond;

        ws.Timeline.ZoomAtCursor(wheelDelta: 120, cursorViewportX: cursorX);
        double timeAfterSec = (ws.Timeline.HorizontalScrollOffset + cursorX) / ws.Timeline.PixelsPerSecond;
        Assert.InRange(Math.Abs(timeAfterSec - timeBeforeSec), 0, 0.01);

        // Beat marker magnetic snapping
        ws.Timeline.BeatTimestampsUs = [1_000_000, 2_000_000, 3_000_000];
        ws.Timeline.PlayheadUs = 5_000_000;
        var snap = ws.Timeline.ResolveSnap(2_040_000);
        Assert.True(snap.DidSnap);
        Assert.Equal(2_000_000, snap.SnappedTimeUs);
        Assert.Contains("Beat", snap.ReadoutLabel);
    }

    [Fact]
    public void LayersAndTransport_EffectTargetHighlightAndPlaybackSync_DriveEngineBridge()
    {
        Project project = Project.CreateDefault("Transport Effect");
        MockPhase2EngineBridge engine = new();
        using StudioWorkspaceViewModel ws = CreateWorkspace(project, engine);

        // Add Effect track above Visualizer & Background Image
        ws.Timeline.AddTrack(TrackType.Effect);
        Track fxTrack = project.Tracks.First(t => t.Type == TrackType.Effect);
        Clip fxClip = new()
        {
            Id = "fx_1",
            Name = "Bass Pulse",
            Type = TrackType.Effect,
            StartUs = 0,
            DurationUs = 10_000_000,
            Effect = new EffectPayload { Kind = EffectKind.BassPulse }
        };
        fxTrack.Clips.Add(fxClip);
        ws.Timeline.SyncFromProject();

        ws.Timeline.SelectClip(fxClip.Id);
        Assert.Contains("Bass Pulse", ws.Timeline.SelectedEffectTargetSummary);
        Assert.Contains(ws.Layers.Layers, l => l.Type == TrackType.Visualizer && l.IsTargetedBySelectedEffect);
        Assert.Contains(ws.Layers.Layers, l => l.Type == TrackType.Image && l.IsTargetedBySelectedEffect);
        Assert.DoesNotContain(ws.Layers.Layers, l => l.Type == TrackType.Audio && l.IsTargetedBySelectedEffect);

        // Playback transport drives engine bridge + polls playback state / meters
        ws.TogglePlayPause();
        Assert.True(ws.IsPlaying);
        Assert.Equal(1, engine.PlayCalls);

        engine.StateToReturn = new WsPlaybackState
        {
            TimeUs = 4_500_000,
            IsPlaying = 1,
            BassLevel = 0.82f,
            MidLevel = 0.45f,
            TrebleLevel = 0.25f,
            BeatActive = 1
        };
        ws.PollPlaybackState();
        Assert.Equal(4_500_000, ws.PlayheadUs);
        Assert.InRange(ws.BassLevel, 0.81, 0.83);
        Assert.True(ws.IsBeatActive);

        ws.StopPlayback();
        Assert.False(ws.IsPlaying);
        Assert.Equal(0, ws.PlayheadUs);
        Assert.Equal(1, engine.StopCalls);
    }

    [Theory]
    [InlineData("Circle", TrackType.Visualizer)]
    [InlineData("Spectrum", TrackType.Visualizer)]
    [InlineData("Waveform", TrackType.Visualizer)]
    [InlineData("Particles", TrackType.Visualizer)]
    [InlineData("BassPulse", TrackType.Effect)]
    [InlineData("BeatFlash", TrackType.Effect)]
    [InlineData("Glow", TrackType.Effect)]
    [InlineData("Vignette", TrackType.Effect)]
    [InlineData("Text", TrackType.Text)]
    public void Timeline_AddQuickClip_CreatesSelectsAndUndoesCleanly(string preset, TrackType expectedTrackType)
    {
        Project project = Project.CreateDefault("Quick Add");
        using StudioWorkspaceViewModel ws = CreateWorkspace(project, new MockPhase2EngineBridge());
        int initialTrackCount = project.Tracks.Count;

        int expectedTracks = project.Tracks.Any(t => t.Type == expectedTrackType)
            ? initialTrackCount
            : initialTrackCount + 1;

        ws.Timeline.AddQuickClip(preset);

        Assert.Equal(expectedTracks, project.Tracks.Count);
        Assert.NotNull(ws.Timeline.SelectedClipId);
        (Track? track, Clip? clip) = ws.Timeline.FindClip(ws.Timeline.SelectedClipId);
        Assert.NotNull(track);
        Assert.NotNull(clip);
        Assert.Equal(expectedTrackType, track!.Type);
        Assert.Equal(expectedTrackType, clip!.Type);

        // Undo removes the clip (and any auto-created track) in a single step!
        ws.Undo();
        Assert.Null(ws.Timeline.FindClip(clip.Id).Clip);
        Assert.Equal(initialTrackCount, project.Tracks.Count);
    }

    private static StudioWorkspaceViewModel CreateWorkspace(Project project, IEngineBridge engine) =>
        new(
            project,
            Path.GetTempPath(),
            new WorkspaceLayoutViewModel(),
            new FakeAtomicProjectSaver(),
            new FakeProjectIndexRepository(),
            new FakeProjectFolderService(new FakeProjectIndexRepository(), new FakeTemplateRepository()),
            new FakeDialogService(),
            new FakeFilePickerService(),
            new FakeToastService(),
            new FakeThemeController(),
            () => { },
            engineBridge: engine);
}

internal sealed class MockPhase2EngineBridge : IEngineBridge
{
    public uint AbiVersion => 1;
    public bool IsInitialized => true;
    public int PlayCalls { get; private set; }
    public int PauseCalls { get; private set; }
    public int StopCalls { get; private set; }
    public long LastSeekUs { get; private set; }
    public WsPlaybackState StateToReturn { get; set; }

    public void Initialize(WsEngineConfig config, Action<int, string, string>? logSink = null) { }
    public WsStatus ApplyProjectSnapshot(ulong revision, string projectJson, string projectDir) => WsStatus.Ok;
    public WsStatus RenderPreviewFrame(long timeUs, uint width, uint height, PreviewFramePool pool, out WsFrameMetadata meta, bool bgraSwizzle = true)
    {
        meta = default;
        return WsStatus.Ok;
    }
    public WsStatus GetCapabilities(out string capabilitiesJson) { capabilitiesJson = "{}"; return WsStatus.Ok; }
    public string GetLastError() => string.Empty;
    public WsStatus Play() { PlayCalls++; return WsStatus.Ok; }
    public WsStatus Pause() { PauseCalls++; return WsStatus.Ok; }
    public WsStatus Stop() { StopCalls++; return WsStatus.Ok; }
    public WsStatus Seek(long timeUs) { LastSeekUs = timeUs; return WsStatus.Ok; }
    public WsStatus GetPlaybackState(out WsPlaybackState state) { state = StateToReturn; return WsStatus.Ok; }
    public void Dispose() { }
}
