using WaveStudio.Core.Models;

namespace WaveStudio.Core.Timeline;

public sealed record DuplicatePlacement(
    bool NeedsNewTrackAbove,
    Track? TargetTrack,
    long StartUs,
    int NewTrackZOrder);

/// <summary>
/// Pure domain invariants for WaveStudio's clip-based multi-track timeline (Spec Section 8.3 &amp; 4.2):
/// same-track non-overlap clamping, split bounds, Ctrl+D duplicate placement, and effect target resolution.
/// </summary>
public static class TimelineEditingRules
{
    public const long DefaultMinClipDurationUs = 16_667L; // ~1 frame at 60 FPS

    public static bool CanPlaceClip(Track track, long startUs, long durationUs, string? ignoreClipId = null)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (startUs < 0 || durationUs <= 0)
        {
            return false;
        }

        long endUs = checked(startUs + durationUs);
        foreach (Clip other in track.Clips)
        {
            if (ignoreClipId is not null && string.Equals(other.Id, ignoreClipId, StringComparison.Ordinal))
            {
                continue;
            }

            if (startUs < other.EndUs && endUs > other.StartUs)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Clamps a proposed move <paramref name="proposedStartUs"/> for <paramref name="clip"/> on <paramref name="track"/>
    /// against 0 and adjacent clips so clips on the same lane NEVER overlap.
    /// </summary>
    public static long ClampMoveStartUs(Track track, Clip clip, long proposedStartUs)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(clip);

        long clamped = Math.Max(0, proposedStartUs);
        long duration = clip.DurationUs;
        if (duration <= 0)
        {
            return clamped;
        }

        List<Clip> others = track.Clips
            .Where(c => !string.Equals(c.Id, clip.Id, StringComparison.Ordinal))
            .OrderBy(c => c.StartUs)
            .ToList();

        if (others.Count == 0)
        {
            return clamped;
        }

        // If the proposed interval fits cleanly without overlapping any clip, accept directly.
        if (CanPlaceClip(track, clamped, duration, clip.Id))
        {
            return clamped;
        }

        // Determine nearest previous and next clip boundaries relative to clip's original position.
        long minAllowed = 0;
        long maxAllowed = long.MaxValue - duration;
        foreach (Clip other in others)
        {
            if (other.EndUs <= clip.StartUs)
            {
                minAllowed = Math.Max(minAllowed, other.EndUs);
            }
            else if (other.StartUs >= clip.EndUs)
            {
                maxAllowed = Math.Min(maxAllowed, other.StartUs - duration);
                break;
            }
        }

        if (minAllowed <= maxAllowed)
        {
            return Math.Clamp(clamped, minAllowed, maxAllowed);
        }

        return clip.StartUs;
    }

    public static long ClampTrimStartUs(
        Track track,
        Clip clip,
        long proposedStartUs,
        long minDurationUs = DefaultMinClipDurationUs)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minDurationUs);

        long minStart = 0;
        foreach (Clip other in track.Clips)
        {
            if (string.Equals(other.Id, clip.Id, StringComparison.Ordinal))
            {
                continue;
            }

            if (other.EndUs <= clip.StartUs && other.EndUs > minStart)
            {
                minStart = other.EndUs;
            }
        }

        long maxStart = Math.Max(minStart, clip.EndUs - minDurationUs);
        return Math.Clamp(proposedStartUs, minStart, maxStart);
    }

    public static long ClampTrimEndUs(
        Track track,
        Clip clip,
        long proposedEndUs,
        long minDurationUs = DefaultMinClipDurationUs)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minDurationUs);

        long minEnd = checked(clip.StartUs + minDurationUs);
        long maxEnd = long.MaxValue;
        foreach (Clip other in track.Clips)
        {
            if (string.Equals(other.Id, clip.Id, StringComparison.Ordinal))
            {
                continue;
            }

            if (other.StartUs >= clip.EndUs && other.StartUs < maxEnd)
            {
                maxEnd = other.StartUs;
            }
        }

        if (maxEnd < minEnd)
        {
            return clip.EndUs;
        }

        return Math.Clamp(proposedEndUs, minEnd, maxEnd);
    }

    public static bool CanSplitClipAt(
        Clip clip,
        long splitTimeUs,
        long minPieceDurationUs = DefaultMinClipDurationUs)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minPieceDurationUs);

        return splitTimeUs >= checked(clip.StartUs + minPieceDurationUs) &&
               splitTimeUs <= checked(clip.EndUs - minPieceDurationUs);
    }

    /// <summary>
    /// Spec Section 4.2 Ctrl+D rule: places duplicate immediately after sourceClip.EndUs on the same lane
    /// if space fits without overlap; otherwise creates a matching track directly above at sourceClip.StartUs.
    /// </summary>
    public static DuplicatePlacement FindDuplicatePlacement(Project project, Track sourceTrack, Clip sourceClip)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(sourceTrack);
        ArgumentNullException.ThrowIfNull(sourceClip);

        if (CanPlaceClip(sourceTrack, sourceClip.EndUs, sourceClip.DurationUs))
        {
            return new DuplicatePlacement(
                NeedsNewTrackAbove: false,
                TargetTrack: sourceTrack,
                StartUs: sourceClip.EndUs,
                NewTrackZOrder: sourceTrack.ZOrder);
        }

        int newZOrder = sourceTrack.ZOrder + 1;
        return new DuplicatePlacement(
            NeedsNewTrackAbove: true,
            TargetTrack: null,
            StartUs: sourceClip.StartUs,
            NewTrackZOrder: newZOrder);
    }

    /// <summary>
    /// Spec Section 10.2 rule: Effect clips only affect tracks strictly below the Effect track in Z-order.
    /// </summary>
    public static IReadOnlyList<Track> GetAffectedTracksForEffect(
        Project project,
        Track effectTrack,
        EffectPayload effect)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(effectTrack);
        ArgumentNullException.ThrowIfNull(effect);

        IEnumerable<Track> tracksBelow = project.Tracks
            .Where(t => t.ZOrder < effectTrack.ZOrder && t.Type != TrackType.Audio)
            .OrderByDescending(t => t.ZOrder);

        if (effect.Targeting.Mode == EffectTargetMode.SpecificTrack)
        {
            HashSet<string> targetSet = new(effect.Targeting.TargetTrackIds, StringComparer.Ordinal);
            tracksBelow = tracksBelow.Where(t => targetSet.Contains(t.Id));
        }

        return tracksBelow.ToArray();
    }
}
