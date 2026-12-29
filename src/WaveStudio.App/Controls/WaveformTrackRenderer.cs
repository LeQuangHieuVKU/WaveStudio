using System.Windows;
using System.Windows.Media;
using WaveStudio.Core.Common;

namespace WaveStudio.App.Controls;

/// <summary>
/// Viewport-culled DrawingContext audio waveform envelope renderer for 64px Audio lanes.
/// Supports multi-hour cached peak pyramids, vertical beat alignment guides, and an optional
/// compact Bass/Mid/Treble energy strip toggle.
/// </summary>
public sealed class WaveformTrackRenderer : FrameworkElement
{
    private static readonly DependencyProperty ThemeSentinelProperty = DependencyProperty.Register(
        "ThemeSentinel", typeof(Brush), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PixelsPerSecondProperty = DependencyProperty.Register(
        nameof(PixelsPerSecond), typeof(double), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(50.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HorizontalScrollOffsetProperty = DependencyProperty.Register(
        nameof(HorizontalScrollOffset), typeof(double), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AudioStartUsProperty = DependencyProperty.Register(
        nameof(AudioStartUs), typeof(long), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AudioDurationUsProperty = DependencyProperty.Register(
        nameof(AudioDurationUs), typeof(long), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PeakMinProperty = DependencyProperty.Register(
        nameof(PeakMin), typeof(IReadOnlyList<float>), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PeakMaxProperty = DependencyProperty.Register(
        nameof(PeakMax), typeof(IReadOnlyList<float>), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BeatTimestampsUsProperty = DependencyProperty.Register(
        nameof(BeatTimestampsUs), typeof(IReadOnlyList<long>), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowBeatMarkersProperty = DependencyProperty.Register(
        nameof(ShowBeatMarkers), typeof(bool), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BassEnergyProperty = DependencyProperty.Register(
        nameof(BassEnergy), typeof(IReadOnlyList<float>), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MidEnergyProperty = DependencyProperty.Register(
        nameof(MidEnergy), typeof(IReadOnlyList<float>), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrebleEnergyProperty = DependencyProperty.Register(
        nameof(TrebleEnergy), typeof(IReadOnlyList<float>), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowFrequencyEnergyStripProperty = DependencyProperty.Register(
        nameof(ShowFrequencyEnergyStrip), typeof(bool), typeof(WaveformTrackRenderer),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public WaveformTrackRenderer()
    {
        Height = 64;
        ClipToBounds = true;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        SetResourceReference(ThemeSentinelProperty, "Surface.TimelineLane");
    }

    public double PixelsPerSecond
    {
        get => (double)GetValue(PixelsPerSecondProperty);
        set => SetValue(PixelsPerSecondProperty, value);
    }

    public double HorizontalScrollOffset
    {
        get => (double)GetValue(HorizontalScrollOffsetProperty);
        set => SetValue(HorizontalScrollOffsetProperty, value);
    }

    public long AudioStartUs
    {
        get => (long)GetValue(AudioStartUsProperty);
        set => SetValue(AudioStartUsProperty, value);
    }

    public long AudioDurationUs
    {
        get => (long)GetValue(AudioDurationUsProperty);
        set => SetValue(AudioDurationUsProperty, value);
    }

    public IReadOnlyList<float>? PeakMin
    {
        get => (IReadOnlyList<float>?)GetValue(PeakMinProperty);
        set => SetValue(PeakMinProperty, value);
    }

    public IReadOnlyList<float>? PeakMax
    {
        get => (IReadOnlyList<float>?)GetValue(PeakMaxProperty);
        set => SetValue(PeakMaxProperty, value);
    }

    public IReadOnlyList<long>? BeatTimestampsUs
    {
        get => (IReadOnlyList<long>?)GetValue(BeatTimestampsUsProperty);
        set => SetValue(BeatTimestampsUsProperty, value);
    }

    public bool ShowBeatMarkers
    {
        get => (bool)GetValue(ShowBeatMarkersProperty);
        set => SetValue(ShowBeatMarkersProperty, value);
    }

    public IReadOnlyList<float>? BassEnergy
    {
        get => (IReadOnlyList<float>?)GetValue(BassEnergyProperty);
        set => SetValue(BassEnergyProperty, value);
    }

    public IReadOnlyList<float>? MidEnergy
    {
        get => (IReadOnlyList<float>?)GetValue(MidEnergyProperty);
        set => SetValue(MidEnergyProperty, value);
    }

    public IReadOnlyList<float>? TrebleEnergy
    {
        get => (IReadOnlyList<float>?)GetValue(TrebleEnergyProperty);
        set => SetValue(TrebleEnergyProperty, value);
    }

    public bool ShowFrequencyEnergyStrip
    {
        get => (bool)GetValue(ShowFrequencyEnergyStripProperty);
        set => SetValue(ShowFrequencyEnergyStripProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        double pps = Math.Max(1.0, PixelsPerSecond);
        double stripHeight = ShowFrequencyEnergyStrip ? 12.0 : 0.0;
        double waveHeight = Math.Max(16.0, height - stripHeight);
        double centerY = waveHeight * 0.5;
        double halfAmp = (waveHeight * 0.5) - 4.0;

        Brush centerBrush = ResolveBrush("Border.Subtle");
        Pen centerPen = new(centerBrush, 1.0);
        centerPen.Freeze();
        dc.DrawLine(centerPen, new Point(0, Math.Floor(centerY) + 0.5), new Point(width, Math.Floor(centerY) + 0.5));

        if (AudioDurationUs > 0 && PeakMin is { Count: > 0 } mins && PeakMax is { Count: > 0 } maxs)
        {
            int bucketCount = Math.Min(mins.Count, maxs.Count);
            double clipLeftX = ((AudioStartUs / (double)TimeUs.MicrosecondsPerSecond) * pps) - HorizontalScrollOffset;
            double clipWidthPx = (AudioDurationUs / (double)TimeUs.MicrosecondsPerSecond) * pps;
            double clipRightX = clipLeftX + clipWidthPx;

            if (clipWidthPx > 0.5 && clipRightX > 0 && clipLeftX < width)
            {
                int startPx = Math.Max(0, (int)Math.Floor(clipLeftX));
                int endPx = Math.Min((int)Math.Ceiling(width), (int)Math.Ceiling(clipRightX));

                Brush waveBrush = ResolveBrush("Timeline.WaveformFill");
                Pen wavePen = new(waveBrush, 1.0);
                wavePen.Freeze();

                for (int px = startPx; px < endPx; px++)
                {
                    double t0 = Math.Clamp((px - clipLeftX) / clipWidthPx, 0.0, 1.0);
                    double t1 = Math.Clamp(((px + 1) - clipLeftX) / clipWidthPx, 0.0, 1.0);
                    int b0 = Math.Clamp((int)(t0 * bucketCount), 0, bucketCount - 1);
                    int b1 = Math.Clamp((int)(t1 * bucketCount), b0, bucketCount - 1);

                    float minSample = mins[b0];
                    float maxSample = maxs[b0];
                    for (int b = b0 + 1; b <= b1; b++)
                    {
                        if (mins[b] < minSample) minSample = mins[b];
                        if (maxs[b] > maxSample) maxSample = maxs[b];
                    }

                    double yTop = centerY - (Math.Clamp(maxSample, -1f, 1f) * halfAmp);
                    double yBottom = centerY - (Math.Clamp(minSample, -1f, 1f) * halfAmp);
                    if (yBottom - yTop < 1.0)
                    {
                        yTop = centerY - 0.5;
                        yBottom = centerY + 0.5;
                    }

                    double x = px + 0.5;
                    dc.DrawLine(wavePen, new Point(x, yTop), new Point(x, yBottom));
                }

                if (ShowFrequencyEnergyStrip)
                {
                    DrawEnergyStrip(dc, startPx, endPx, clipLeftX, clipWidthPx, waveHeight, stripHeight);
                }
            }
        }

        // Translucent vertical beat alignment lines
        if (ShowBeatMarkers && BeatTimestampsUs is { Count: > 0 } beats)
        {
            Pen beatPen = new(ResolveBrush("Timeline.BeatMarker"), 1.0);
            beatPen.Freeze();

            long minVisibleUs = Math.Max(0L, TimeUs.FromSeconds(HorizontalScrollOffset / pps).Value);
            long maxVisibleUs = Math.Max(0L, TimeUs.FromSeconds((HorizontalScrollOffset + width) / pps).Value);
            int idx = TimelineRulerControl.BinarySearchFirstGreaterOrEqual(beats, minVisibleUs);
            for (int i = idx; i < beats.Count; i++)
            {
                long beatUs = beats[i];
                if (beatUs > maxVisibleUs)
                {
                    break;
                }

                double bx = Math.Floor(((beatUs / (double)TimeUs.MicrosecondsPerSecond) * pps) - HorizontalScrollOffset) + 0.5;
                dc.DrawLine(beatPen, new Point(bx, 0), new Point(bx, height));
            }
        }
    }

    private void DrawEnergyStrip(
        DrawingContext dc,
        int startPx,
        int endPx,
        double clipLeftX,
        double clipWidthPx,
        double stripTop,
        double stripHeight)
    {
        double bandH = stripHeight / 3.0;
        DrawBand(dc, BassEnergy, ResolveBrush("Track.Audio"), startPx, endPx, clipLeftX, clipWidthPx, stripTop, bandH);
        DrawBand(dc, MidEnergy, ResolveBrush("Accent.Primary"), startPx, endPx, clipLeftX, clipWidthPx, stripTop + bandH, bandH);
        DrawBand(dc, TrebleEnergy, ResolveBrush("Track.Visualizer"), startPx, endPx, clipLeftX, clipWidthPx, stripTop + (bandH * 2), bandH);
    }

    private static void DrawBand(
        DrawingContext dc,
        IReadOnlyList<float>? energy,
        Brush baseBrush,
        int startPx,
        int endPx,
        double clipLeftX,
        double clipWidthPx,
        double top,
        double bandHeight)
    {
        if (energy is null || energy.Count == 0 || clipWidthPx <= 0.5)
        {
            return;
        }

        const int stepPx = 3;
        for (int px = startPx; px < endPx; px += stepPx)
        {
            double t = Math.Clamp((px - clipLeftX) / clipWidthPx, 0.0, 1.0);
            int bucket = Math.Clamp((int)(t * energy.Count), 0, energy.Count - 1);
            double intensity = Math.Clamp(energy[bucket], 0f, 1f);
            if (intensity < 0.04)
            {
                continue;
            }

            dc.PushOpacity(0.25 + (intensity * 0.75));
            dc.DrawRectangle(baseBrush, null, new Rect(px, top, Math.Min(stepPx, endPx - px), bandHeight - 0.5));
            dc.Pop();
        }
    }

    private Brush ResolveBrush(string key) =>
        TryFindResource(key) as Brush ?? Brushes.Transparent;
}
