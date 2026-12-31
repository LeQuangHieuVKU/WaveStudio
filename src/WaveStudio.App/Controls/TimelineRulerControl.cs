using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WaveStudio.Core.Common;

namespace WaveStudio.App.Controls;

/// <summary>
/// Custom DrawingContext timeline ruler featuring zoom-adaptive time ticks (0:00, 0:30, 1:00...),
/// draggable Work Area bracket handles, beat marker ticks, and a luminous purple shield/pentagon
/// playhead handle cap with smooth drag scrubbing.
/// Consumes DynamicResource semantic tokens exclusively and auto-repaints on theme switch.
/// </summary>
public sealed class TimelineRulerControl : FrameworkElement
{
    private const double BracketHitHalfWidthPx = 7.0;
    private const long MinWorkAreaDurationUs = 100_000; // 100 ms

    private static readonly DependencyProperty ThemeSentinelProperty = DependencyProperty.Register(
        "ThemeSentinel", typeof(Brush), typeof(TimelineRulerControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PixelsPerSecondProperty = DependencyProperty.Register(
        nameof(PixelsPerSecond), typeof(double), typeof(TimelineRulerControl),
        new FrameworkPropertyMetadata(50.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HorizontalScrollOffsetProperty = DependencyProperty.Register(
        nameof(HorizontalScrollOffset), typeof(double), typeof(TimelineRulerControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DurationUsProperty = DependencyProperty.Register(
        nameof(DurationUs), typeof(long), typeof(TimelineRulerControl),
        new FrameworkPropertyMetadata(30_000_000L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PlayheadUsProperty = DependencyProperty.Register(
        nameof(PlayheadUs), typeof(long), typeof(TimelineRulerControl),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WorkAreaStartUsProperty = DependencyProperty.Register(
        nameof(WorkAreaStartUs), typeof(long), typeof(TimelineRulerControl),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WorkAreaEndUsProperty = DependencyProperty.Register(
        nameof(WorkAreaEndUs), typeof(long), typeof(TimelineRulerControl),
        new FrameworkPropertyMetadata(30_000_000L, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BeatTimestampsUsProperty = DependencyProperty.Register(
        nameof(BeatTimestampsUs), typeof(IReadOnlyList<long>), typeof(TimelineRulerControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowBeatMarkersProperty = DependencyProperty.Register(
        nameof(ShowBeatMarkers), typeof(bool), typeof(TimelineRulerControl),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly double[] TickIntervalsSec =
    [
        0.1, 0.25, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600
    ];

    private enum DragMode
    {
        None,
        Playhead,
        WorkAreaStart,
        WorkAreaEnd
    }

    private DragMode _dragMode = DragMode.None;

    public TimelineRulerControl()
    {
        Height = 28;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        SetResourceReference(ThemeSentinelProperty, "Surface.Panel");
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

    public long DurationUs
    {
        get => (long)GetValue(DurationUsProperty);
        set => SetValue(DurationUsProperty, value);
    }

    public long PlayheadUs
    {
        get => (long)GetValue(PlayheadUsProperty);
        set => SetValue(PlayheadUsProperty, value);
    }

    public long WorkAreaStartUs
    {
        get => (long)GetValue(WorkAreaStartUsProperty);
        set => SetValue(WorkAreaStartUsProperty, value);
    }

    public long WorkAreaEndUs
    {
        get => (long)GetValue(WorkAreaEndUsProperty);
        set => SetValue(WorkAreaEndUsProperty, value);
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

    public event EventHandler<long>? PlayheadScrubbed;
    public event EventHandler<(long StartUs, long EndUs)>? WorkAreaChanged;
    public event EventHandler<(long StartUs, long EndUs)>? WorkAreaDragCompleted;

    public double TimeUsToX(long timeUs) =>
        ((timeUs / (double)TimeUs.MicrosecondsPerSecond) * Math.Max(1.0, PixelsPerSecond)) - HorizontalScrollOffset;

    public long XToTimeUs(double x)
    {
        double pps = Math.Max(1.0, PixelsPerSecond);
        double sec = (x + HorizontalScrollOffset) / pps;
        return Math.Max(0L, TimeUs.FromSeconds(sec).Value);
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

        Brush bgBrush = ResolveBrush("Surface.Panel");
        Brush borderBrush = ResolveBrush("Border.Subtle");
        Brush minorTickBrush = ResolveBrush("Border.Default");
        Brush tickBrush = ResolveBrush("Text.Muted");
        Brush labelBrush = ResolveBrush("Text.Secondary");
        Brush workAreaBrush = ResolveBrush("Timeline.WorkArea");
        Brush accentBrush = ResolveBrush("Accent.Primary");
        Brush accentGlowBrush = ResolveBrush("Accent.Glow");
        Brush rimBrush = ResolveBrush("Timeline.ClipSelectedBorder");
        Brush beatBrush = ResolveBrush("Timeline.BeatMarker");
        Brush playheadBrush = ResolveBrush("Timeline.Playhead");
        FontFamily monoFont = TryFindResource("Font.Mono") as FontFamily ?? new FontFamily("Cascadia Mono, Consolas");
        Typeface monoTypeface = new(monoFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // 1. Background + bottom 1px border
        dc.DrawRectangle(bgBrush, null, new Rect(0, 0, width, height));
        Pen borderPen = new(borderBrush, 1.0);
        borderPen.Freeze();
        dc.DrawLine(borderPen, new Point(0, height - 0.5), new Point(width, height - 0.5));

        // 2. Work Area band + left/right bracket handles
        double workStartX = TimeUsToX(WorkAreaStartUs);
        double workEndX = TimeUsToX(WorkAreaEndUs);
        if (workEndX > 0 && workStartX < width && workEndX > workStartX)
        {
            double clampedLeft = Math.Max(0, workStartX);
            double clampedRight = Math.Min(width, workEndX);
            dc.DrawRectangle(workAreaBrush, null, new Rect(clampedLeft, 0, clampedRight - clampedLeft, 4));

            if (workStartX >= -4 && workStartX <= width + 4)
            {
                dc.DrawRectangle(accentBrush, null, new Rect(workStartX, 0, 3, 8));
            }

            if (workEndX >= -4 && workEndX <= width + 4)
            {
                dc.DrawRectangle(accentBrush, null, new Rect(workEndX - 3, 0, 3, 8));
            }
        }

        // 3. Adaptive time ticks + crisp labels (0:00, 0:30, 1:00...)
        double pps = Math.Max(1.0, PixelsPerSecond);
        double majorSec = ChooseMajorTickInterval(pps);
        double minorSec = majorSec / 4.0;
        double visibleStartSec = Math.Max(0, HorizontalScrollOffset / pps);
        double visibleEndSec = (HorizontalScrollOffset + width) / pps;

        Pen majorPen = new(tickBrush, 1.0);
        majorPen.Freeze();
        Pen minorPen = new(minorTickBrush, 1.0);
        minorPen.Freeze();

        long firstMinorIdx = (long)Math.Floor(visibleStartSec / minorSec);
        long lastMinorIdx = (long)Math.Ceiling(visibleEndSec / minorSec);
        for (long idx = firstMinorIdx; idx <= lastMinorIdx; idx++)
        {
            double sec = idx * minorSec;
            double x = (sec * pps) - HorizontalScrollOffset;
            if (x < -1 || x > width + 1)
            {
                continue;
            }

            bool isMajor = idx % 4 == 0;
            double snappedX = Math.Floor(x) + 0.5;
            if (isMajor)
            {
                dc.DrawLine(majorPen, new Point(snappedX, height - 7), new Point(snappedX, height));
                string label = FormatRulerTimestamp(sec, majorSec < 1.0);
                FormattedText ft = new(
                    label,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    monoTypeface,
                    10.5,
                    labelBrush,
                    dpi);
                dc.DrawText(ft, new Point(snappedX + 3, 4));
            }
            else
            {
                dc.DrawLine(minorPen, new Point(snappedX, height - 4), new Point(snappedX, height));
            }
        }

        // 4. Beat marker ticks along bottom edge
        if (ShowBeatMarkers && BeatTimestampsUs is { Count: > 0 } beats)
        {
            Pen beatPen = new(beatBrush, 1.0);
            beatPen.Freeze();
            long minVisibleUs = XToTimeUs(0);
            long maxVisibleUs = XToTimeUs(width);
            int startIdx = BinarySearchFirstGreaterOrEqual(beats, minVisibleUs);
            for (int i = startIdx; i < beats.Count; i++)
            {
                long beatUs = beats[i];
                if (beatUs > maxVisibleUs)
                {
                    break;
                }

                double bx = Math.Floor(TimeUsToX(beatUs)) + 0.5;
                dc.DrawLine(beatPen, new Point(bx, height - 5), new Point(bx, height));
            }
        }

        // 5. Signature luminous purple shield/pentagon Playhead Handle Cap + hairline stem
        double playheadX = Math.Floor(TimeUsToX(PlayheadUs)) + 0.5;
        if (playheadX >= -10 && playheadX <= width + 10)
        {
            double capTop = Math.Max(2.0, height - 15.0);
            double capShoulderY = height - 7.0;
            double capTipY = height - 1.5;
            const double capHalfW = 5.5;

            StreamGeometry cap = new();
            using (StreamGeometryContext ctx = cap.Open())
            {
                ctx.BeginFigure(new Point(playheadX - capHalfW + 1.5, capTop), isFilled: true, isClosed: true);
                ctx.LineTo(new Point(playheadX + capHalfW - 1.5, capTop), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new Point(playheadX + capHalfW, capTop + 1.5), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new Point(playheadX + capHalfW, capShoulderY), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new Point(playheadX, capTipY), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new Point(playheadX - capHalfW, capShoulderY), isStroked: true, isSmoothJoin: false);
                ctx.LineTo(new Point(playheadX - capHalfW, capTop + 1.5), isStroked: true, isSmoothJoin: false);
            }
            cap.Freeze();

            Pen glowPen = new(accentGlowBrush, 3.0);
            glowPen.Freeze();
            Pen rimPen = new(rimBrush, 1.0);
            rimPen.Freeze();
            Pen playheadPen = new(playheadBrush, 1.5);
            playheadPen.Freeze();

            dc.PushOpacity(0.28);
            dc.DrawGeometry(null, glowPen, cap);
            dc.Pop();

            dc.DrawGeometry(playheadBrush, rimPen, cap);
            dc.DrawLine(playheadPen, new Point(playheadX, capTipY), new Point(playheadX, height));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point pos = e.GetPosition(this);

        if (_dragMode == DragMode.None)
        {
            double startX = TimeUsToX(WorkAreaStartUs);
            double endX = TimeUsToX(WorkAreaEndUs);
            bool nearBracket = pos.Y <= 10 &&
                               (Math.Abs(pos.X - startX) <= BracketHitHalfWidthPx ||
                                Math.Abs(pos.X - endX) <= BracketHitHalfWidthPx);
            Cursor = nearBracket ? Cursors.SizeWE : Cursors.Hand;
            return;
        }

        ApplyDragAtX(pos.X);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Point pos = e.GetPosition(this);
        double startX = TimeUsToX(WorkAreaStartUs);
        double endX = TimeUsToX(WorkAreaEndUs);

        if (pos.Y <= 10 && Math.Abs(pos.X - startX) <= BracketHitHalfWidthPx)
        {
            _dragMode = DragMode.WorkAreaStart;
        }
        else if (pos.Y <= 10 && Math.Abs(pos.X - endX) <= BracketHitHalfWidthPx)
        {
            _dragMode = DragMode.WorkAreaEnd;
        }
        else
        {
            _dragMode = DragMode.Playhead;
        }

        CaptureMouse();
        ApplyDragAtX(pos.X);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragMode != DragMode.None)
        {
            DragMode finished = _dragMode;
            _dragMode = DragMode.None;
            ReleaseMouseCapture();

            if (finished is DragMode.WorkAreaStart or DragMode.WorkAreaEnd)
            {
                WorkAreaDragCompleted?.Invoke(this, (WorkAreaStartUs, WorkAreaEndUs));
            }

            e.Handled = true;
        }
    }

    private void ApplyDragAtX(double x)
    {
        long timeUs = XToTimeUs(x);
        switch (_dragMode)
        {
            case DragMode.Playhead:
                PlayheadUs = timeUs;
                PlayheadScrubbed?.Invoke(this, timeUs);
                break;

            case DragMode.WorkAreaStart:
            {
                long clamped = Math.Clamp(timeUs, 0, Math.Max(0, WorkAreaEndUs - MinWorkAreaDurationUs));
                if (clamped != WorkAreaStartUs)
                {
                    WorkAreaStartUs = clamped;
                    WorkAreaChanged?.Invoke(this, (WorkAreaStartUs, WorkAreaEndUs));
                }
                break;
            }

            case DragMode.WorkAreaEnd:
            {
                long maxUs = Math.Max(DurationUs, WorkAreaStartUs + MinWorkAreaDurationUs);
                long clamped = Math.Clamp(timeUs, WorkAreaStartUs + MinWorkAreaDurationUs, Math.Max(maxUs, timeUs));
                if (clamped != WorkAreaEndUs)
                {
                    WorkAreaEndUs = clamped;
                    WorkAreaChanged?.Invoke(this, (WorkAreaStartUs, WorkAreaEndUs));
                }
                break;
            }
        }
    }

    private static double ChooseMajorTickInterval(double pixelsPerSecond)
    {
        const double minMajorSpacingPx = 72.0;
        foreach (double interval in TickIntervalsSec)
        {
            if (interval * pixelsPerSecond >= minMajorSpacingPx)
            {
                return interval;
            }
        }

        return TickIntervalsSec[^1];
    }

    private static string FormatRulerTimestamp(double seconds, bool showTenths)
    {
        TimeSpan ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        if (ts.TotalHours >= 1)
        {
            return $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}";
        }

        return showTenths
            ? $"{ts.Minutes}:{ts.Seconds:D2}.{ts.Milliseconds / 100:D1}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";
    }

    internal static int BinarySearchFirstGreaterOrEqual(IReadOnlyList<long> sorted, long target)
    {
        int lo = 0;
        int hi = sorted.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (sorted[mid] < target)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private Brush ResolveBrush(string key) =>
        TryFindResource(key) as Brush ?? Brushes.Transparent;
}
