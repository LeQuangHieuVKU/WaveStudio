using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;
using WaveStudio.Core.Timeline;
using Xunit;

namespace WaveStudio.Tests.Core;

public sealed class ReplaceProjectAudioTests
{
    [Fact]
    public void ReplaceAudio_OptionA_AdjustsFullTrackClipsPreservesStartUsFlagsWarningLeavesFixedUntouchedAndUndoes()
    {
        Project project = BuildMultiTrackSongProject(oldSongDurationUs: 200_000_000);
        var newSong = new MediaAsset
        {
            Id = "asset_song_v2",
            Type = MediaAssetType.Audio,
            DisplayName = "shorter-remix.mp3",
            Path = @"D:\Music\shorter-remix.mp3",
            PathMode = AssetPathMode.Absolute,
            DurationUs = 120_000_000
        };

        ReplaceAudioPlan plan = ReplaceProjectAudioPlanner.BuildPlan(project, newSong, 120_000_000);

        Assert.True(plan.DurationChanged);
        Assert.Equal(200_000_000, plan.OldDurationUs);
        Assert.Equal(120_000_000, plan.NewDurationUs);
        Assert.Equal(120_000_000, plan.NewWorkAreaEndUs);
        Assert.Equal(2, plan.UntouchedFixedDurationClipCount); // Intro + BeatFlash drop
        Assert.True(plan.HasWarnings); // Late FullTrack clip starting at 150s >= 120s!

        FullTrackClipAdjustment lateWarning = plan.FullTrackAdjustments.Single(a => a.ClipId == "clip_late_full");
        Assert.True(lateWarning.StartsAfterNewAudioEnd);
        Assert.Equal(150_000_000, lateWarning.NewStartUs);
        Assert.Equal(16_666, lateWarning.NewDurationUs); // 1 frame at 60fps
        Assert.NotNull(lateWarning.WarningMessage);

        FullTrackClipAdjustment offsetFull = plan.FullTrackAdjustments.Single(a => a.ClipId == "clip_offset_full");
        Assert.False(offsetFull.StartsAfterNewAudioEnd);
        Assert.Equal(10_000_000, offsetFull.NewStartUs);
        Assert.Equal(110_000_000, offsetFull.NewDurationUs); // 120s - 10s

        var history = new CommandHistory();
        history.Execute(new ReplaceProjectAudioCommand(project, plan, ReplaceAudioMode.AutoAdjustFullTrackAndWorkArea));

        // Verify Option A applied cleanly.
        Assert.Equal("asset_song_v2", project.PrimaryAudioAssetId);
        Assert.Contains(project.Assets, a => a.Id == "asset_song_v2");
        Assert.Equal(120_000_000, project.WorkArea.EndUs);

        Clip audioClip = FindClip(project, "clip_audio");
        Assert.Equal("asset_song_v2", audioClip.AssetId);
        Assert.Equal("shorter-remix.mp3", audioClip.Name);
        Assert.Equal(120_000_000, audioClip.DurationUs);

        Assert.Equal(120_000_000, FindClip(project, "clip_bg_full").DurationUs);
        Assert.Equal(10_000_000, FindClip(project, "clip_offset_full").StartUs);
        Assert.Equal(110_000_000, FindClip(project, "clip_offset_full").DurationUs);
        Assert.Equal(150_000_000, FindClip(project, "clip_late_full").StartUs);
        Assert.Equal(16_666, FindClip(project, "clip_late_full").DurationUs);

        // FixedDuration clips MUST be 100% untouched!
        Clip intro = FindClip(project, "clip_intro_fixed");
        Assert.Equal(0, intro.StartUs);
        Assert.Equal(8_000_000, intro.DurationUs);
        Clip dropFx = FindClip(project, "clip_drop_fixed");
        Assert.Equal(45_000_000, dropFx.StartUs);
        Assert.Equal(20_000_000, dropFx.DurationUs);

        // Single Undo restores EVERY field to exact original state!
        Assert.True(history.Undo());
        Assert.Equal("asset_song_v1", project.PrimaryAudioAssetId);
        Assert.DoesNotContain(project.Assets, a => a.Id == "asset_song_v2");
        Assert.Equal(200_000_000, project.WorkArea.EndUs);
        Assert.Equal("asset_song_v1", audioClip.AssetId);
        Assert.Equal("original.mp3", audioClip.Name);
        Assert.Equal(200_000_000, audioClip.DurationUs);
        Assert.Equal(200_000_000, FindClip(project, "clip_bg_full").DurationUs);
        Assert.Equal(190_000_000, FindClip(project, "clip_offset_full").DurationUs);
        Assert.Equal(50_000_000, FindClip(project, "clip_late_full").DurationUs);
    }

    [Fact]
    public void ReplaceAudio_OptionB_ReplacesOnlyAudioSourceWithoutChangingClipTimingsOrWorkArea()
    {
        Project project = BuildMultiTrackSongProject(oldSongDurationUs: 200_000_000);
        var newSong = new MediaAsset
        {
            Id = "asset_song_v2",
            Type = MediaAssetType.Audio,
            DisplayName = "extended-mix.mp3",
            Path = @"D:\Music\extended-mix.mp3",
            PathMode = AssetPathMode.Absolute,
            DurationUs = 320_000_000
        };

        ReplaceAudioPlan plan = ReplaceProjectAudioPlanner.BuildPlan(project, newSong, 320_000_000);
        var history = new CommandHistory();
        history.Execute(new ReplaceProjectAudioCommand(project, plan, ReplaceAudioMode.KeepExistingTimings));

        Assert.Equal("asset_song_v2", project.PrimaryAudioAssetId);
        Assert.Equal("asset_song_v2", FindClip(project, "clip_audio").AssetId);
        Assert.Equal(320_000_000, FindClip(project, "clip_audio").SourceOutUs);

        // Option B leaves ALL timeline durations and Work Area untouched!
        Assert.Equal(200_000_000, project.WorkArea.EndUs);
        Assert.Equal(200_000_000, FindClip(project, "clip_bg_full").DurationUs);
        Assert.Equal(190_000_000, FindClip(project, "clip_offset_full").DurationUs);
        Assert.Equal(8_000_000, FindClip(project, "clip_intro_fixed").DurationUs);

        // Undo restores cleanly.
        Assert.True(history.Undo());
        Assert.Equal("asset_song_v1", project.PrimaryAudioAssetId);
        Assert.Equal("asset_song_v1", FindClip(project, "clip_audio").AssetId);
        Assert.Equal(200_000_000, FindClip(project, "clip_audio").SourceOutUs);
    }

    private static Project BuildMultiTrackSongProject(long oldSongDurationUs)
    {
        Project project = Project.CreateDefault("Replace Audio Test", CanvasPreset.Landscape16x9, 60);
        project.PrimaryAudioAssetId = "asset_song_v1";
        project.WorkArea = new WorkArea { StartUs = 0, EndUs = oldSongDurationUs };
        project.Assets.Add(new MediaAsset
        {
            Id = "asset_song_v1",
            Type = MediaAssetType.Audio,
            DisplayName = "original.mp3",
            Path = @"D:\Music\original.mp3",
            PathMode = AssetPathMode.Absolute,
            DurationUs = oldSongDurationUs
        });

        project.Tracks.Single(t => t.Type == TrackType.Audio).Clips.Add(new Clip
        {
            Id = "clip_audio",
            Name = "original.mp3",
            Type = TrackType.Audio,
            AssetId = "asset_song_v1",
            StartUs = 0,
            DurationUs = oldSongDurationUs,
            SourceInUs = 0,
            SourceOutUs = oldSongDurationUs,
            TimingBehavior = TimingBehavior.FullTrack,
            EndBehavior = EndBehavior.StopHide
        });

        project.Tracks.Single(t => t.Type == TrackType.Image).Clips.Add(new Clip
        {
            Id = "clip_bg_full",
            Name = "BG Full",
            Type = TrackType.Image,
            StartUs = 0,
            DurationUs = oldSongDurationUs,
            TimingBehavior = TimingBehavior.FullTrack
        });

        project.Tracks.Single(t => t.Type == TrackType.Visualizer).Clips.Add(new Clip
        {
            Id = "clip_offset_full",
            Name = "Offset Visualizer",
            Type = TrackType.Visualizer,
            StartUs = 10_000_000,
            DurationUs = oldSongDurationUs - 10_000_000,
            TimingBehavior = TimingBehavior.FullTrack
        });

        project.Tracks.Add(new Track
        {
            Id = "track_text",
            Name = "Outro & Intro",
            Type = TrackType.Text,
            ZOrder = 40,
            Clips =
            [
                new Clip
                {
                    Id = "clip_intro_fixed",
                    Name = "Intro Title",
                    Type = TrackType.Text,
                    StartUs = 0,
                    DurationUs = 8_000_000,
                    TimingBehavior = TimingBehavior.FixedDuration
                },
                new Clip
                {
                    Id = "clip_late_full",
                    Name = "Late Full Overlay",
                    Type = TrackType.Text,
                    StartUs = 150_000_000,
                    DurationUs = 50_000_000,
                    TimingBehavior = TimingBehavior.FullTrack
                }
            ]
        });

        project.Tracks.Add(new Track
        {
            Id = "track_fx",
            Name = "Drop Effects",
            Type = TrackType.Effect,
            ZOrder = 30,
            Clips =
            [
                new Clip
                {
                    Id = "clip_drop_fixed",
                    Name = "Beat Flash Drop",
                    Type = TrackType.Effect,
                    StartUs = 45_000_000,
                    DurationUs = 20_000_000,
                    TimingBehavior = TimingBehavior.FixedDuration
                }
            ]
        });

        return project;
    }

    private static Clip FindClip(Project project, string clipId) =>
        project.Tracks.SelectMany(t => t.Clips).Single(c => c.Id == clipId);
}
