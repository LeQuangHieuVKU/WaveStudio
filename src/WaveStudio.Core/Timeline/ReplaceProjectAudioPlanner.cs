using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Timeline;

public enum ReplaceAudioMode
{
    /// <summary>Option A (Default): auto-adjust FullTrack clips and Work Area to new song duration; keep FixedDuration clips untouched.</summary>
    AutoAdjustFullTrackAndWorkArea,
    /// <summary>Option B: replace only the project audio source; keep all clip timings and Work Area untouched.</summary>
    KeepExistingTimings
}

public sealed record FullTrackClipAdjustment(
    string TrackId,
    string TrackName,
    string ClipId,
    string ClipName,
    long OldStartUs,
    long OldDurationUs,
    long NewStartUs,
    long NewDurationUs,
    bool StartsAfterNewAudioEnd,
    string? WarningMessage);

public sealed record ReplaceAudioPlan(
    MediaAsset NewAudioAsset,
    long OldDurationUs,
    long NewDurationUs,
    bool DurationChanged,
    long OldWorkAreaStartUs,
    long OldWorkAreaEndUs,
    long NewWorkAreaStartUs,
    long NewWorkAreaEndUs,
    IReadOnlyList<FullTrackClipAdjustment> FullTrackAdjustments,
    int UntouchedFixedDurationClipCount,
    bool HasWarnings);

/// <summary>
/// Computes the concrete pre-apply diff summary for Guided Replace Project Audio (Spec Section 1.6 Flow 3 &amp; 8.3 Rule 4).
/// </summary>
public static class ReplaceProjectAudioPlanner
{
    public static ReplaceAudioPlan BuildPlan(Project project, MediaAsset newAudioAsset, long newDurationUs)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(newAudioAsset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(newDurationUs);

        int fps = project.Canvas.Fps > 0 ? project.Canvas.Fps : 60;
        long oneFrameUs = Math.Max(1L, TimeUs.FrameToUs(1, fps));

        long oldDurationUs = ResolveCurrentPrimaryAudioDurationUs(project);
        bool durationChanged = oldDurationUs != newDurationUs;

        List<FullTrackClipAdjustment> adjustments = [];
        int fixedDurationCount = 0;

        foreach (Track track in project.Tracks)
        {
            foreach (Clip clip in track.Clips)
            {
                if (clip.TimingBehavior == TimingBehavior.FullTrack)
                {
                    // Spec 8.3 Rule 4: preserve startUs; clamp durationUs = max(1 frame, newAudioEndUs - startUs).
                    bool startsAfter = clip.StartUs >= newDurationUs;
                    long newClipDurationUs = startsAfter
                        ? oneFrameUs
                        : Math.Max(oneFrameUs, newDurationUs - clip.StartUs);

                    string? warning = startsAfter
                        ? $"Clip '{clip.Name}' starts at {TimeUs.Format(clip.StartUs)}, which is at or after the new song end ({TimeUs.Format(newDurationUs)}); clamped to 1 frame."
                        : null;

                    adjustments.Add(new FullTrackClipAdjustment(
                        TrackId: track.Id,
                        TrackName: track.Name,
                        ClipId: clip.Id,
                        ClipName: clip.Name,
                        OldStartUs: clip.StartUs,
                        OldDurationUs: clip.DurationUs,
                        NewStartUs: clip.StartUs,
                        NewDurationUs: newClipDurationUs,
                        StartsAfterNewAudioEnd: startsAfter,
                        WarningMessage: warning));
                }
                else
                {
                    fixedDurationCount++;
                }
            }
        }

        long newWorkAreaEndUs = newDurationUs;
        long newWorkAreaStartUs = project.WorkArea.StartUs >= newWorkAreaEndUs ? 0 : project.WorkArea.StartUs;

        return new ReplaceAudioPlan(
            NewAudioAsset: newAudioAsset,
            OldDurationUs: oldDurationUs,
            NewDurationUs: newDurationUs,
            DurationChanged: durationChanged,
            OldWorkAreaStartUs: project.WorkArea.StartUs,
            OldWorkAreaEndUs: project.WorkArea.EndUs,
            NewWorkAreaStartUs: newWorkAreaStartUs,
            NewWorkAreaEndUs: newWorkAreaEndUs,
            FullTrackAdjustments: adjustments,
            UntouchedFixedDurationClipCount: fixedDurationCount,
            HasWarnings: adjustments.Any(a => a.StartsAfterNewAudioEnd));
    }

    private static long ResolveCurrentPrimaryAudioDurationUs(Project project)
    {
        if (!string.IsNullOrWhiteSpace(project.PrimaryAudioAssetId))
        {
            MediaAsset? current = project.Assets.FirstOrDefault(
                a => string.Equals(a.Id, project.PrimaryAudioAssetId, StringComparison.Ordinal));
            if (current?.DurationUs is > 0)
            {
                return current.DurationUs.Value;
            }
        }

        return project.WorkArea.EndUs;
    }
}
