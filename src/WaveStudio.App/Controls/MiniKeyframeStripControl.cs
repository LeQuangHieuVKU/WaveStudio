using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace WaveStudio.App.Controls;

/// <summary>
/// Compact inline keyframe scrub strip matching the WaveStudio Pro Inspector
/// "Animation &amp; Keyframes" card: luminous purple track bar, glowing lavender/white
/// diamond keyframe markers, and vertical violet playhead indicator with circular cap.
/// Clicking a marker jumps &amp; selects; dragging the track scrubs the clip-local playhead.
/// </summary>
public sealed class MiniKeyframeStripControl : FrameworkElement
{
    private const double HorizontalPaddingPx = 10.0;
    private const double TrackHeightPx = 3.0;
    private const double DiamondRadiusPx = 4.6;
    private const double SelectedDiamondRadiusPx = 5.4;
    private const double PlayheadCapRadiusPx = 3.8;
    private const double MarkerHitRadiusPx = 9.0;
    private const long SelectionToleranceUs = 1_000L;

    private static readonly Color DefaultAccentColor = Color.FromRgb(0x8B, 0x5C, 0xF6);
    private static readonly Color DefaultPlayheadColor = Color.FromRgb(0xA8, 0x55, 0xF7);
    private static readonly Color DefaultDiamondColor = Color.FromRgb(0xC0, 0x84, 0xFC);
    private static readonly Color DefaultRailColor = Color.FromRgb(0x2A, 0x25, 0x3D);

    private static readonly SolidColorBrush FallbackAccentBrush = CreateFrozenBrush(DefaultAccentColor);
    private static readonly SolidColorBrush FallbackPlayheadBrush = CreateFrozenBrush(DefaultPlayheadColor);
    private static readonly SolidColorBrush FallbackDiamondBrush = CreateFrozenBrush(DefaultDiamondColor);
    private static readonly SolidColorBrush FallbackRailBrush = CreateFrozenBrush(DefaultRailColor);
    private static readonly SolidColorBrush WhiteBrush = CreateFrozenBrush(Colors.White);
    private static readonly SolidColorBrush LavenderGlowBrush = CreateFrozenBrush(Color.FromArgb(0x52, 0xC0, 0x84, 0xFC));
    private static readonly SolidColorBrush TrackGlowBrush = CreateFrozenBrush(Color.FromArgb(0x3D, 0x8B, 0x5C, 0xF6));
    private static readonly SolidColorBrush PlayheadHaloBrush = CreateFrozenBrush(Color.FromArgb(0x48, 0xA8, 0x55, 0xF7));

    private static readonly DependencyProperty ThemeSentinelProperty = DependencyProperty.Register(
        "ThemeSentinel", typeof(Brush), typeof(MiniKeyframeStripControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty KeyframeTimesUsProperty = DependencyProperty.Register(
        nameof(KeyframeTimesUs),
        typeof(IReadOnlyList<long>),
        typeof(MiniKeyframeStripControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnKeyframeTimesChanged));

    public static readonly DependencyProperty DurationUsProperty = DependencyProperty.Register(
        nameof(DurationUs),
        typeof(long),
        typeof(MiniKeyframeStripControl),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ClipLocalPlayheadUsProperty = DependencyProperty.Register(
        nameof(ClipLocalPlayheadUs),
        typeof(long),
        typeof(MiniKeyframeStripControl),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectedTimeUsProperty = DependencyProperty.Register(
        nameof(SelectedTimeUs),
        typeof(long?),
        typeof(MiniKeyframeStripControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    private bool _isScrubbing;
    private long _lastScrubbedUs = long.MinValue;
    private long? _hoveredKeyframeUs;

    public MiniKeyframeStripControl()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        MinHeight = 32.0;
        SetResourceReference(ThemeSentinelProperty, "Surface.Panel");
    }

    public IReadOnlyList<long>? KeyframeTimesUs
    {
        get => (IReadOnlyList<long>?)GetValue(KeyframeTimesUsProperty);
        set => SetValue(KeyframeTimesUsProperty, value);
    }

    public long DurationUs
    {
        get => (long)GetValue(DurationUsProperty);
        set => SetValue(DurationUsProperty, value);
    }

    public long ClipLocalPlayheadUs
    {
        get => (long)GetValue(ClipLocalPlayheadUsProperty);
        set => SetValue(ClipLocalPlayheadUsProperty, value);
    }

    public long? SelectedTimeUs
    {
        get => (long?)GetValue(SelectedTimeUsProperty);
        set => SetValue(SelectedTimeUsProperty, value);
    }

    public event EventHandler<long>? KeyframeClicked;
    public event EventHandler<long>? PlayheadScrubbed;

    private static void OnKeyframeTimesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not MiniKeyframeStripControl control)
        {
            return;
        }

        if (e.OldValue is INotifyCollectionChanged oldCollection)
        {
            oldCollection.CollectionChanged -= control.OnKeyframeCollectionChanged;
        }

        if (e.NewValue is INotifyCollectionChanged newCollection)
        {
            newCollection.CollectionChanged += control.OnKeyframeCollectionChanged;
        }

        control.InvalidateVisual();
    }

    private void OnKeyframeCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 16 || h < 14)
        {
            return;
        }

        // Transparent hit-test fill across entire control bounds
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        double trackLeft = HorizontalPaddingPx;
        double trackRight = Math.Max(trackLeft + 1.0, w - HorizontalPaddingPx);
        double trackW = trackRight - trackLeft;
        double cy = Math.Floor((h * 0.5) + 2.0) + 0.5;

        Brush accentBrush = ResolveBrush("Accent.Primary", FallbackAccentBrush);
        Brush playheadBrush = ResolveBrush("Timeline.Playhead", FallbackPlayheadBrush);
        Brush diamondBrush = ResolveBrush("Keyframe.Diamond", FallbackDiamondBrush);
        Brush railBrush = ResolveBrush("Border.Subtle", FallbackRailBrush);

        // 1. Subtle track rail background
        Rect railRect = new(trackLeft, cy - (TrackHeightPx * 0.5), trackW, TrackHeightPx);
        dc.DrawRoundedRectangle(railBrush, null, railRect, TrackHeightPx * 0.5, TrackHeightPx * 0.5);

        // 2. Crisp luminous purple horizontal track bar (#8B5CF6)
        Rect glowRect = new(trackLeft, cy - 3.0, trackW, 6.0);
        dc.DrawRoundedRectangle(TrackGlowBrush, null, glowRect, 3.0, 3.0);

        Rect activeTrackRect = new(trackLeft, cy - (TrackHeightPx * 0.5), trackW, TrackHeightPx);
        dc.DrawRoundedRectangle(accentBrush, null, activeTrackRect, TrackHeightPx * 0.5, TrackHeightPx * 0.5);

        // 3. Keyframe diamond markers
        IReadOnlyList<long>? times = KeyframeTimesUs;
        if (times is not null && times.Count > 0)
        {
            Pen markerOutlinePen = new(WhiteBrush, 1.1);
            markerOutlinePen.Freeze();
            Pen selectedOutlinePen = new(playheadBrush, 1.5);
            selectedOutlinePen.Freeze();

            for (int i = 0; i < times.Count; i++)
            {
                long tUs = times[i];
                double kx = TimeUsToX(tUs, trackLeft, trackW);
                bool isSelected = SelectedTimeUs.HasValue && Math.Abs(SelectedTimeUs.Value - tUs) <= SelectionToleranceUs;
                bool isHovered = _hoveredKeyframeUs.HasValue && Math.Abs(_hoveredKeyframeUs.Value - tUs) <= SelectionToleranceUs;

                double r = (isSelected || isHovered) ? SelectedDiamondRadiusPx : DiamondRadiusPx;

                // Soft lavender halo glow behind marker
                dc.DrawEllipse(LavenderGlowBrush, null, new Point(kx, cy), r + 3.2, r + 3.2);

                StreamGeometry diamond = BuildDiamondGeometry(kx, cy, r);
                if (isSelected)
                {
                    dc.DrawGeometry(WhiteBrush, selectedOutlinePen, diamond);
                }
                else
                {
                    dc.DrawGeometry(isHovered ? WhiteBrush : diamondBrush, markerOutlinePen, diamond);
                }
            }
        }

        // 4. Vertical violet playhead indicator (#A855F7) + circular top handle
        double px = Math.Floor(TimeUsToX(ClipLocalPlayheadUs, trackLeft, trackW)) + 0.5;
        double capCenterY = Math.Max(PlayheadCapRadiusPx + 1.5, 5.5);
        double lineBottomY = h - 3.0;

        Pen playheadGlowPen = new(PlayheadHaloBrush, 4.0);
        playheadGlowPen.Freeze();
        Pen playheadLinePen = new(playheadBrush, 1.6);
        playheadLinePen.Freeze();

        dc.DrawLine(playheadGlowPen, new Point(px, capCenterY), new Point(px, lineBottomY));
        dc.DrawLine(playheadLinePen, new Point(px, capCenterY), new Point(px, lineBottomY));

        Point capCenter = new(px, capCenterY);
        dc.DrawEllipse(PlayheadHaloBrush, null, capCenter, PlayheadCapRadiusPx + 2.2, PlayheadCapRadiusPx + 2.2);
        Pen capOutline = new(WhiteBrush, 1.0);
        capOutline.Freeze();
        dc.DrawEllipse(playheadBrush, capOutline, capCenter, PlayheadCapRadiusPx, PlayheadCapRadiusPx);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        Point pos = e.GetPosition(this);
        long? hitKey = HitTestKeyframe(pos);
        if (hitKey.HasValue)
        {
            long targetUs = hitKey.Value;
            SetCurrentValue(SelectedTimeUsProperty, targetUs);
            SetCurrentValue(ClipLocalPlayheadUsProperty, targetUs);
            KeyframeClicked?.Invoke(this, targetUs);
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        _isScrubbing = true;
        _lastScrubbedUs = long.MinValue;
        CaptureMouse();
        ScrubToPosition(pos.X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point pos = e.GetPosition(this);

        if (_isScrubbing)
        {
            ScrubToPosition(pos.X);
            e.Handled = true;
            return;
        }

        long? hitKey = HitTestKeyframe(pos);
        if (hitKey != _hoveredKeyframeUs)
        {
            _hoveredKeyframeUs = hitKey;
            ToolTip = hitKey.HasValue ? FormatTimecode(hitKey.Value) : null;
            InvalidateVisual();
        }

        Cursor = hitKey.HasValue ? Cursors.Hand : Cursors.SizeWE;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_isScrubbing)
        {
            return;
        }

        _isScrubbing = false;
        _lastScrubbedUs = long.MinValue;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (!_isScrubbing && _hoveredKeyframeUs.HasValue)
        {
            _hoveredKeyframeUs = null;
            ToolTip = null;
            Cursor = Cursors.Arrow;
            InvalidateVisual();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_isScrubbing)
        {
            _isScrubbing = false;
            _lastScrubbedUs = long.MinValue;
            InvalidateVisual();
        }
    }

    private void ScrubToPosition(double x)
    {
        long targetUs = XToTimeUs(x);

        // Optional precision snap to nearby keyframe while holding Shift
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            long? snap = FindNearestKeyframeWithinPx(x, 8.0);
            if (snap.HasValue)
            {
                targetUs = snap.Value;
            }
        }

        if (targetUs == _lastScrubbedUs)
        {
            return;
        }

        _lastScrubbedUs = targetUs;
        SetCurrentValue(ClipLocalPlayheadUsProperty, targetUs);
        PlayheadScrubbed?.Invoke(this, targetUs);
        InvalidateVisual();
    }

    private long? HitTestKeyframe(Point pos)
    {
        double cy = Math.Floor((ActualHeight * 0.5) + 2.0) + 0.5;
        if (Math.Abs(pos.Y - cy) > 13.0)
        {
            return null;
        }

        return FindNearestKeyframeWithinPx(pos.X, MarkerHitRadiusPx);
    }

    private long? FindNearestKeyframeWithinPx(double x, double maxDistancePx)
    {
        IReadOnlyList<long>? times = KeyframeTimesUs;
        if (times is null || times.Count == 0 || ActualWidth <= (2.0 * HorizontalPaddingPx))
        {
            return null;
        }

        double trackLeft = HorizontalPaddingPx;
        double trackW = Math.Max(1.0, ActualWidth - (2.0 * HorizontalPaddingPx));
        long? bestTime = null;
        double bestDist = maxDistancePx;

        for (int i = 0; i < times.Count; i++)
        {
            long tUs = times[i];
            double kx = TimeUsToX(tUs, trackLeft, trackW);
            double dist = Math.Abs(x - kx);
            if (dist <= bestDist)
            {
                bestDist = dist;
                bestTime = tUs;
            }
        }

        return bestTime;
    }

    private double TimeUsToX(long timeUs, double trackLeft, double trackW)
    {
        if (DurationUs <= 0L)
        {
            return trackLeft;
        }

        double norm = Math.Clamp(timeUs / (double)DurationUs, 0.0, 1.0);
        return trackLeft + (norm * trackW);
    }

    private long XToTimeUs(double x)
    {
        if (DurationUs <= 0L)
        {
            return 0L;
        }

        double trackLeft = HorizontalPaddingPx;
        double trackW = Math.Max(1.0, ActualWidth - (2.0 * HorizontalPaddingPx));
        double norm = Math.Clamp((x - trackLeft) / trackW, 0.0, 1.0);
        return (long)Math.Round(norm * DurationUs);
    }

    private static StreamGeometry BuildDiamondGeometry(double cx, double cy, double r)
    {
        StreamGeometry geom = new();
        using (StreamGeometryContext ctx = geom.Open())
        {
            ctx.BeginFigure(new Point(cx, cy - r), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(cx + r, cy), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(cx, cy + r), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(cx - r, cy), isStroked: true, isSmoothJoin: false);
        }
        geom.Freeze();
        return geom;
    }

    private static string FormatTimecode(long timeUs)
    {
        double totalSec = Math.Max(0.0, timeUs / 1_000_000.0);
        int minutes = (int)(totalSec / 60.0);
        double seconds = totalSec - (minutes * 60.0);
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00.00}", minutes, seconds);
    }

    private Brush ResolveBrush(string key, Brush fallback) =>
        TryFindResource(key) as Brush ?? fallback;

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
