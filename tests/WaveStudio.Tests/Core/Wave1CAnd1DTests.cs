using WaveStudio.Core.Commands;
using WaveStudio.Core.Export;
using WaveStudio.Core.Lyrics;
using WaveStudio.Core.Models;
using Xunit;

namespace WaveStudio.Tests.Core;

public sealed class Wave1CAnd1DTests
{
    [Fact]
    public void LyricsParser_ParsesLrcMultiTagAndSrtAndRoundTripsSrt()
    {
        string lrc = """
            [00:01.50]First line
            [00:05.00][00:15.25]Chorus repeat
            """;
        IReadOnlyList<LyricCue> lrcCues = LyricsParser.Parse("song.lrc", lrc);
        Assert.Equal(3, lrcCues.Count);
        Assert.Equal(1_500_000, lrcCues[0].StartUs);
        Assert.Equal(5_000_000, lrcCues[0].EndUs);
        Assert.Equal("First line", lrcCues[0].Text);
        Assert.Equal(5_000_000, lrcCues[1].StartUs);
        Assert.Equal(15_250_000, lrcCues[2].StartUs);
        Assert.Equal("Chorus repeat", lrcCues[2].Text);

        string srt = LyricsParser.ExportToSrt(lrcCues);
        IReadOnlyList<LyricCue> srtCues = LyricsParser.Parse("song.srt", srt);
        Assert.Equal(3, srtCues.Count);
        Assert.Equal(lrcCues[0].StartUs, srtCues[0].StartUs);
        Assert.Equal(lrcCues[0].Text, srtCues[0].Text);
        Assert.Equal(lrcCues[2].EndUs, srtCues[2].EndUs);
    }

    [Fact]
    public void LyricsTimelineImporter_CreatesSyncedTextTrackWithFadeKeyframesAndSingleUndo()
    {
        Project project = Project.CreateDefault("Lyrics Test");
        int initialTracks = project.Tracks.Count;
        IReadOnlyList<LyricCue> cues =
        [
            new(1_000_000, 3_000_000, "Line One"),
            new(3_000_000, 6_000_000, "Line Two")
        ];

        CommandHistory history = new();
        IUndoableCommand? cmd = LyricsTimelineImporter.BuildImportCommand(project, cues);
        Assert.NotNull(cmd);
        history.Execute(cmd!);

        Assert.Equal(initialTracks + 1, project.Tracks.Count);
        Track lyricsTrack = project.Tracks.Last();
        Assert.Equal("Lyrics", lyricsTrack.Name);
        Assert.Equal(TrackType.Text, lyricsTrack.Type);
        Assert.Equal(2, lyricsTrack.Clips.Count);
        Assert.Equal("Line One", lyricsTrack.Clips[0].Text?.Content);
        Assert.Equal(4, lyricsTrack.Clips[0].Transform?.Opacity.Keyframes.Count);

        history.Undo();
        Assert.Equal(initialTracks, project.Tracks.Count);
    }

    [Fact]
    public void PlatformExportPresets_And4KResolutionCalculator_ProduceExpectedOutputs()
    {
        Assert.Equal((3840, 2160), ExportResolutionCalculator.GetOutputDimensions(CanvasPreset.Landscape16x9, ExportResolutionTier.Uhd4k2160p));
        Assert.Equal((2160, 3840), ExportResolutionCalculator.GetOutputDimensions(CanvasPreset.Portrait9x16, ExportResolutionTier.Uhd4k2160p));
        Assert.Equal((2160, 2160), ExportResolutionCalculator.GetOutputDimensions(CanvasPreset.Square1x1, ExportResolutionTier.Uhd4k2160p));

        Assert.Contains(PlatformExportPresets.All, p => p.Id == "youtube_4k60" && p.VideoCodec == ExportVideoCodec.H265 && p.ResolutionTier == ExportResolutionTier.Uhd4k2160p);
        Assert.Contains(PlatformExportPresets.All, p => p.Id == "tiktok_reels" && p.RecommendedAspect == CanvasPreset.Portrait9x16);
    }
}
