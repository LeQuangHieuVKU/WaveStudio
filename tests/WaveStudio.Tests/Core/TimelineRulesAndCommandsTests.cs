using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;
using WaveStudio.Core.Timeline;
using Xunit;

namespace WaveStudio.Tests.Core;

public sealed class TimelineRulesAndCommandsTests
{
    [Fact]
    public void SameTrackNonOverlap_ClampsMoveAndTrimAgainstAdjacentClips()
    {
        var track = new Track
        {
            Id = "t1",
            Name = "Visual",
            Type = TrackType.Image,
            ZOrder = 10,
            Clips =
            [
                new Clip { Id = "c1", Name = "A", Type = TrackType.Image, StartUs = 0, DurationUs = 5_000_000 },
                new Clip { Id = "c2", Name = "B", Type = TrackType.Image, StartUs = 10_000_000, DurationUs = 5_000_000 },
                new Clip { Id = "c3", Name = "C", Type = TrackType.Image, StartUs = 20_000_000, DurationUs = 5_000_000 }
            ]
        };

        Clip c2 = track.Clips[1];

        // Moving c2 left into c1 clamps cleanly at c1.EndUs (5s).
        Assert.Equal(5_000_000, TimelineEditingRules.ClampMoveStartUs(track, c2, 2_000_000));
        // Moving c2 right into c3 clamps cleanly at c3.StartUs - c2.DurationUs (15s).
        Assert.Equal(15_000_000, TimelineEditingRules.ClampMoveStartUs(track, c2, 18_000_000));
        // Moving c2 to unobstructed space after c3 (26s) is allowed.
        Assert.Equal(26_000_000, TimelineEditingRules.ClampMoveStartUs(track, c2, 26_000_000));

        // Trimming c2 start past c1.EndUs clamps at 5s.
        Assert.Equal(5_000_000, TimelineEditingRules.ClampTrimStartUs(track, c2, 3_000_000));
        // Trimming c2 end past c3.StartUs clamps at 20s.
        Assert.Equal(20_000_000, TimelineEditingRules.ClampTrimEndUs(track, c2, 24_000_000));
    }

    [Fact]
    public void TrimAndSplit_ConvertFullTrackToFixedDurationAndRestoreOnUndo()
    {
        var project = Project.CreateDefault("Timing Flip Test");
        Track track = project.Tracks.Single(t => t.Type == TrackType.Image);
        var clip = new Clip
        {
            Id = "c_full",
            Name = "Full BG",
            Type = TrackType.Image,
            StartUs = 0,
            DurationUs = 60_000_000,
            SourceInUs = 0,
            SourceOutUs = 60_000_000,
            TimingBehavior = TimingBehavior.FullTrack,
            EndBehavior = EndBehavior.HoldLastFrame
        };
        track.Clips.Add(clip);

        var history = new CommandHistory();

        // Trim converts FullTrack -> FixedDuration.
        history.Execute(new TrimClipCommand(project, track, clip, proposedEndUs: 40_000_000));
        Assert.Equal(40_000_000, clip.DurationUs);
        Assert.Equal(TimingBehavior.FixedDuration, clip.TimingBehavior);

        // Undo restores FullTrack and 60s duration!
        Assert.True(history.Undo());
        Assert.Equal(60_000_000, clip.DurationUs);
        Assert.Equal(TimingBehavior.FullTrack, clip.TimingBehavior);

        // Split converts FullTrack -> FixedDuration on both contiguous halves.
        var split = new SplitClipCommand(project, track, clip, splitTimeUs: 25_000_000);
        history.Execute(split);
        Assert.Equal(2, track.Clips.Count);
        Assert.Equal(0, track.Clips[0].StartUs);
        Assert.Equal(25_000_000, track.Clips[0].EndUs);
        Assert.Equal(TimingBehavior.FixedDuration, track.Clips[0].TimingBehavior);
        Assert.Equal(25_000_000, track.Clips[1].StartUs);
        Assert.Equal(60_000_000, track.Clips[1].EndUs);
        Assert.Equal(TimingBehavior.FixedDuration, track.Clips[1].TimingBehavior);

        // Undo merges back to original FullTrack clip!
        Assert.True(history.Undo());
        Assert.Single(track.Clips);
        Assert.Equal(60_000_000, track.Clips[0].DurationUs);
        Assert.Equal(TimingBehavior.FullTrack, track.Clips[0].TimingBehavior);
    }

    [Fact]
    public void DuplicateClip_PlacesAfterEndWhenFreeOrCreatesTrackAboveWhenBlocked()
    {
        var project = Project.CreateDefault("Duplicate Test");
        Track track = project.Tracks.Single(t => t.Type == TrackType.Image);
        var c1 = new Clip { Id = "c1", Name = "Intro", Type = TrackType.Image, StartUs = 0, DurationUs = 10_000_000 };
        track.Clips.Add(c1);

        var history = new CommandHistory();

        // Free space after c1 -> placed on same lane at 10s.
        var dup1 = new DuplicateClipCommand(project, track, c1);
        history.Execute(dup1);
        Assert.Null(dup1.CreatedTrack);
        Assert.Equal(2, track.Clips.Count);
        Assert.Equal(10_000_000, dup1.DuplicatedClip.StartUs);

        // Now duplicating c1 again is blocked at 10s -> auto-creates matching track directly above at 0s!
        int trackCountBefore = project.Tracks.Count;
        var dup2 = new DuplicateClipCommand(project, track, c1);
        history.Execute(dup2);
        Assert.NotNull(dup2.CreatedTrack);
        Assert.Equal(trackCountBefore + 1, project.Tracks.Count);
        Assert.Equal(track.Type, dup2.CreatedTrack!.Type);
        Assert.True(dup2.CreatedTrack.ZOrder > track.ZOrder);
        Assert.Equal(0, dup2.DuplicatedClip.StartUs);

        // Undo removes the auto-created track cleanly.
        Assert.True(history.Undo());
        Assert.Equal(trackCountBefore, project.Tracks.Count);
    }

    [Fact]
    public void SnapResolver_SnapsToNearestPlayheadClipEdgeOrBeatMarkerWithReadout()
    {
        long[] clipEdges = [10_000_000L, 25_000_000L];
        long[] beats = [5_000_000L, 14_230_000L];
        var options = SnapOptions.FromPixels(pixelThreshold: 10, pixelsPerSecond: 50); // 200ms tolerance

        SnapResult beatSnap = SnapResolver.Resolve(14_150_000, playheadUs: 30_000_000, clipEdges, beats, options);
        Assert.True(beatSnap.DidSnap);
        Assert.Equal(SnapTargetKind.BeatMarker, beatSnap.TargetKind);
        Assert.Equal(14_230_000, beatSnap.SnappedTimeUs);
        Assert.Equal("00:14.230 • Beat", beatSnap.ReadoutLabel);

        SnapResult playheadSnap = SnapResolver.Resolve(30_050_000, playheadUs: 30_000_000, clipEdges, beats, options);
        Assert.True(playheadSnap.DidSnap);
        Assert.Equal(SnapTargetKind.Playhead, playheadSnap.TargetKind);
        Assert.Equal(30_000_000, playheadSnap.SnappedTimeUs);

        SnapResult clipSnap = SnapResolver.Resolve(10_100_000, playheadUs: 30_000_000, clipEdges, beats, options);
        Assert.True(clipSnap.DidSnap);
        Assert.Equal(SnapTargetKind.ClipEdge, clipSnap.TargetKind);
        Assert.Equal(10_000_000, clipSnap.SnappedTimeUs);

        SnapResult noSnap = SnapResolver.Resolve(18_000_000, playheadUs: 30_000_000, clipEdges, beats, options);
        Assert.False(noSnap.DidSnap);
        Assert.Equal(18_000_000, noSnap.SnappedTimeUs);
    }

    [Fact]
    public void TrackAssetAndClipCommands_AllSupportCleanUndoRedo()
    {
        var project = Project.CreateDefault("Full Command Suite");
        var history = new CommandHistory();

        var videoTrack = new Track { Id = "t_vid", Name = "BG Video", Type = TrackType.Video, ZOrder = 15 };
        history.Execute(new AddTrackCommand(project, videoTrack));
        Assert.Contains(videoTrack, project.Tracks);

        var videoAsset = new MediaAsset
        {
            Id = "a_vid",
            Type = MediaAssetType.Video,
            DisplayName = "loop.mp4",
            Path = @"D:\loop.mp4",
            PathMode = AssetPathMode.Absolute,
            DurationUs = 15_000_000
        };
        history.Execute(new ImportAssetCommand(project, videoAsset));
        Assert.Contains(videoAsset, project.Assets);

        var clip = new Clip
        {
            Id = "c_vid",
            Name = "loop.mp4",
            Type = TrackType.Video,
            AssetId = "a_vid",
            StartUs = 0,
            DurationUs = 30_000_000,
            SourceInUs = 0,
            SourceOutUs = 15_000_000,
            VideoAudio = new VideoAudioSettings()
        };
        history.Execute(new AddClipCommand(project, videoTrack, clip));
        history.Execute(new MoveClipCommand(project, videoTrack, clip, 2_000_000));
        Assert.Equal(2_000_000, clip.StartUs);

        history.Execute(new ToggleClipEnabledCommand(project, clip, false));
        Assert.False(clip.Enabled);

        history.Execute(new SetClipTimingBehaviorCommand(project, clip, TimingBehavior.FullTrack));
        Assert.Equal(TimingBehavior.FullTrack, clip.TimingBehavior);

        history.Execute(new SetClipEndBehaviorCommand(project, clip, EndBehavior.HoldLastFrame));
        Assert.Equal(EndBehavior.HoldLastFrame, clip.EndBehavior);

        // Video audio guard: disabling audio forces IncludeInAnalysisMix = false.
        history.Execute(new SetVideoAudioSettingsCommand(project, clip, enabled: false, volume: 1.5, includeInAnalysisMix: true));
        Assert.False(clip.VideoAudio!.Enabled);
        Assert.False(clip.VideoAudio.IncludeInAnalysisMix);

        history.Execute(new SetVideoAudioSettingsCommand(project, clip, enabled: true, volume: 0.8, includeInAnalysisMix: true));
        Assert.True(clip.VideoAudio.Enabled);
        Assert.True(clip.VideoAudio.IncludeInAnalysisMix);

        // Relink with shorter duration clamps clip SourceOutUs and undoes cleanly.
        history.Execute(new RelinkAssetCommand(project, videoAsset, @"D:\short.mp4", AssetPathMode.Absolute, 8_000_000, 1920, 1080, 1000));
        Assert.Equal(@"D:\short.mp4", videoAsset.Path);
        Assert.Equal(8_000_000, clip.SourceOutUs);

        history.Execute(new SetWorkAreaCommand(project, 1_000_000, 20_000_000));
        Assert.Equal(1_000_000, project.WorkArea.StartUs);
        Assert.Equal(20_000_000, project.WorkArea.EndUs);

        history.Execute(new UpdateTrackFlagsCommand(project, videoTrack, name: "Main Video", isMuted: true, isLocked: true));
        Assert.Equal("Main Video", videoTrack.Name);
        Assert.True(videoTrack.IsLocked);

        // Locked track blocks DeleteClipCommand!
        Assert.Throws<InvalidOperationException>(() => history.Execute(new DeleteClipCommand(project, videoTrack, clip)));

        // Reorder tracks & undo everything back to initial state.
        string[] reversed = project.Tracks.Select(t => t.Id).Reverse().ToArray();
        history.Execute(new ReorderTracksCommand(project, reversed));

        while (history.CanUndo)
        {
            Assert.True(history.Undo());
        }

        Assert.DoesNotContain(videoTrack, project.Tracks);
        Assert.DoesNotContain(videoAsset, project.Assets);
        Assert.Equal(0, project.WorkArea.StartUs);
        Assert.Equal(30_000_000, project.WorkArea.EndUs);
    }

    [Fact]
    public void RelinkAssetCommand_ClampsBothSourceInAndSourceOutWhenReplacementIsShorterAndUndoes()
    {
        var project = Project.CreateDefault("Relink Clamp Test");
        var videoAsset = new MediaAsset
        {
            Id = "a_vid",
            Type = MediaAssetType.Video,
            DisplayName = "long.mp4",
            Path = @"D:\long.mp4",
            PathMode = AssetPathMode.Absolute,
            DurationUs = 30_000_000
        };
        project.Assets.Add(videoAsset);
        var trimmedClip = new Clip
        {
            Id = "c_trimmed",
            Name = "Tail Slice",
            Type = TrackType.Video,
            AssetId = "a_vid",
            StartUs = 0,
            DurationUs = 10_000_000,
            SourceInUs = 15_000_000,
            SourceOutUs = 25_000_000
        };
        project.Tracks.Add(new Track { Id = "t_v", Name = "V", Type = TrackType.Video, ZOrder = 5, Clips = [trimmedClip] });

        var history = new CommandHistory();
        history.Execute(new RelinkAssetCommand(
            project,
            videoAsset,
            @"D:\short8s.mp4",
            AssetPathMode.Absolute,
            newDurationUs: 8_000_000,
            newWidth: 1920,
            newHeight: 1080,
            newFileSizeBytes: 5000));

        Assert.True(trimmedClip.SourceInUs < trimmedClip.SourceOutUs);
        Assert.Equal(8_000_000, trimmedClip.SourceOutUs);
        Assert.Equal(7_999_999, trimmedClip.SourceInUs);

        Assert.True(history.Undo());
        Assert.Equal(15_000_000, trimmedClip.SourceInUs);
        Assert.Equal(25_000_000, trimmedClip.SourceOutUs);
    }
}
