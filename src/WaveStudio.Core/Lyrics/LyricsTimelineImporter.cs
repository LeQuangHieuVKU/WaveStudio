using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Lyrics;

/// <summary>
/// Converts parsed LyricCues into a non-overlapping Text &amp; Branding track rendered identically
/// by cosmic-text in Preview and Export, wrapped in a single undoable command.
/// </summary>
public static class LyricsTimelineImporter
{
    public static IUndoableCommand? BuildImportCommand(
        Project project,
        IReadOnlyList<LyricCue> cues,
        string trackName = "Lyrics")
    {
        ArgumentNullException.ThrowIfNull(project);
        if (cues is null || cues.Count == 0)
        {
            return null;
        }

        int nextZ = project.Tracks.Count == 0 ? 10 : project.Tracks.Max(t => t.ZOrder) + 10;
        Track lyricsTrack = new()
        {
            Id = $"track_{Guid.NewGuid():N}"[..18],
            Name = string.IsNullOrWhiteSpace(trackName) ? "Lyrics" : trackName.Trim(),
            Type = TrackType.Text,
            ZOrder = nextZ
        };

        List<IUndoableCommand> cmds = [new AddTrackCommand(project, lyricsTrack)];
        long prevEndUs = 0;

        foreach (LyricCue cue in cues.OrderBy(c => c.StartUs))
        {
            long startUs = Math.Max(prevEndUs, Math.Max(0, cue.StartUs));
            long endUs = Math.Max(startUs + 200_000, cue.EndUs);
            long durUs = endUs - startUs;
            prevEndUs = endUs;

            Transform2D transform = new()
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.84),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(1.0)
            };
            // Subtle 150ms fade-in/out keyframes when cue is long enough
            if (durUs >= 600_000)
            {
                transform.Opacity.UpsertKeyframe(0, 0.0, EasingKind.EaseOut);
                transform.Opacity.UpsertKeyframe(150_000, 1.0, EasingKind.EaseOut);
                transform.Opacity.UpsertKeyframe(durUs - 150_000, 1.0, EasingKind.EaseIn);
                transform.Opacity.UpsertKeyframe(durUs, 0.0, EasingKind.EaseIn);
            }

            string firstLine = cue.Text.Split('\n')[0];
            string label = firstLine.Length <= 28 ? firstLine : firstLine[..25] + "...";

            Clip clip = new()
            {
                Id = $"clip_{Guid.NewGuid():N}"[..18],
                Name = label,
                Type = TrackType.Text,
                StartUs = startUs,
                DurationUs = durUs,
                SourceInUs = 0,
                SourceOutUs = durUs,
                TimingBehavior = TimingBehavior.FixedDuration,
                EndBehavior = EndBehavior.StopHide,
                Transform = transform,
                Text = new TextPayload
                {
                    Content = cue.Text,
                    FontFamily = "Segoe UI",
                    FontSize = 48,
                    FontWeight = TextFontWeight.Bold,
                    Alignment = TextAlignment.Center,
                    Color = "#FFFFFF"
                }
            };

            cmds.Add(new AddClipCommand(project, lyricsTrack, clip));
        }

        return new CompositeUndoableCommand($"Import {cues.Count} Lyrics Cues", cmds);
    }
}
