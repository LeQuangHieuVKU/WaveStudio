using WaveStudio.Core.Common;

namespace WaveStudio.Core.Timeline;

public enum SnapTargetKind
{
    None,
    Playhead,
    ClipEdge,
    BeatMarker
}

public sealed record SnapOptions(
    bool IsEnabled = true,
    bool SnapToPlayhead = true,
    bool SnapToClipEdges = true,
    bool SnapToBeats = true,
    long ToleranceUs = 150_000L)
{
    public static SnapOptions FromPixels(
        double pixelThreshold,
        double pixelsPerSecond,
        bool isEnabled = true,
        bool snapToPlayhead = true,
        bool snapToClipEdges = true,
        bool snapToBeats = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelsPerSecond);
        long toleranceUs = (long)Math.Round(
            Math.Max(0, pixelThreshold) / pixelsPerSecond * TimeUs.MicrosecondsPerSecond,
            MidpointRounding.AwayFromZero);
        return new SnapOptions(isEnabled, snapToPlayhead, snapToClipEdges, snapToBeats, toleranceUs);
    }
}

public sealed record SnapResult(
    long SnappedTimeUs,
    bool DidSnap,
    SnapTargetKind TargetKind,
    string? ReadoutLabel);

public static class SnapResolver
{
    public static SnapResult Resolve(
        long proposedTimeUs,
        long playheadUs,
        IEnumerable<long> clipEdgesUs,
        IEnumerable<long> beatTimestampsUs,
        SnapOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        long clamped = Math.Max(0, proposedTimeUs);
        if (!options.IsEnabled || options.ToleranceUs <= 0)
        {
            return new SnapResult(clamped, false, SnapTargetKind.None, null);
        }

        long bestTime = clamped;
        long bestDelta = long.MaxValue;
        SnapTargetKind bestKind = SnapTargetKind.None;

        void Consider(long candidateUs, SnapTargetKind kind)
        {
            long delta = Math.Abs(candidateUs - clamped);
            if (delta <= options.ToleranceUs && delta < bestDelta)
            {
                bestDelta = delta;
                bestTime = candidateUs;
                bestKind = kind;
            }
        }

        if (options.SnapToPlayhead)
        {
            Consider(Math.Max(0, playheadUs), SnapTargetKind.Playhead);
        }

        if (options.SnapToClipEdges && clipEdgesUs is not null)
        {
            foreach (long edge in clipEdgesUs)
            {
                Consider(edge, SnapTargetKind.ClipEdge);
            }
        }

        if (options.SnapToBeats && beatTimestampsUs is not null)
        {
            foreach (long beat in beatTimestampsUs)
            {
                Consider(beat, SnapTargetKind.BeatMarker);
            }
        }

        if (bestKind == SnapTargetKind.None)
        {
            return new SnapResult(clamped, false, SnapTargetKind.None, null);
        }

        string suffix = bestKind switch
        {
            SnapTargetKind.Playhead => "Playhead",
            SnapTargetKind.ClipEdge => "Clip",
            SnapTargetKind.BeatMarker => "Beat",
            _ => string.Empty
        };

        return new SnapResult(
            bestTime,
            DidSnap: true,
            TargetKind: bestKind,
            ReadoutLabel: $"{TimeUs.Format(bestTime)} • {suffix}");
    }
}
