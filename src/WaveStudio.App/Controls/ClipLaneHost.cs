using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.App.Controls;

public sealed record TimelineClipRenderItem(
    string ClipId,
    string TrackId,
    string Label,
    long StartUs,
    long DurationUs,
    bool IsEnabled,
    bool IsMissingMedia,
    TimingBehavior TimingBehavior,
    EndBehavior EndBehavior,
    bool IsAudioMuted,
    string TrackColorToken,
    IReadOnlyList<long>? KeyframeLocalTimesUs = null)
{
    public long EndUs => StartUs + DurationUs;
}

public sealed record TimelineLaneRenderItem(
    string TrackId,
    TrackType TrackType,
    double LaneHeight,
    bool IsLocked,
    bool IsVisible,
    bool IsTargetedBySelectedEffect,
    string TrackColorToken,
    IReadOnlyList<TimelineClipRenderItem> Clips);

public sealed record ClipDragEventArgs(
    string ClipId,
    string TrackId,
    long ProposedStartUs,
    long ProposedEndUs);

public sealed record ClipContextMenuEventArgs(
    string ClipId,
    string TrackId,
    Point ViewportPosition);

public sealed record TimelineZoomWheelEventArgs(
    int WheelDelta,
    double CursorViewportX);

/// <summary>
/// Virtualized DrawingContext multi-track clip lane host.
/// Renders alternating lane rows, Track.* colored Radius.XS clip blocks, 6px trim handles,
/// FULL/LOOP/MUTED/OFF badges, missing-media diagonal hatching, selection borders,
/// effect-target highlights, vertical snap guides + timestamp readout, and Playhead hairline.
/// </summary>
public sealed class ClipLaneHost : FrameworkElement
{
    private const double TrimHandleWidthPx = 6.0;
    private const double ClipVerticalInsetPx = 4.0;
    private const double ClipCornerRadius = 2.0; // Radius.XS

    private static readonly DependencyProperty ThemeSentinelProperty = DependencyProperty.Register(
        "ThemeSentinel", typeof(Brush), typeof(ClipLaneHost),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LanesProperty = DependencyProperty.Register(
        nameof(Lanes), typeof(IReadOnlyList<TimelineLaneRenderItem>), typeof(ClipLaneHost),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PixelsPerSecondProperty = DependencyProperty.Register(
        nameof(PixelsPerSecond), typeof(double), typeof(ClipLaneHost),
        new FrameworkPropertyMetadata(50.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HorizontalScrollOffsetProperty = DependencyProperty.Register(
        nameof(HorizontalScrollOffset), typeof(double), typeof(ClipLaneHost),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VerticalScrollOffsetProperty = DependencyProperty.Register(
        nameof(VerticalScrollOffset), typeof(double), typeof(ClipLaneHost),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PlayheadUsProperty = DependencyProperty.Register(
        nameof(PlayheadUs), typeof(long), typeof(ClipLaneHost),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectedClipIdProperty = DependencyProperty.Register(
        nameof(SelectedClipId), typeof(string), typeof(ClipLaneHost),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BeatTimestampsUsProperty = DependencyProperty.Register(
        nameof(BeatTimestampsUs), typeof(IReadOnlyList<long>), typeof(ClipLaneHost),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowBeatMarkersProperty = DependencyProperty.Register(
        nameof(ShowBeatMarkers), typeof(bool), typeof(ClipLaneHost),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveSnapGuideUsProperty = DependencyProperty.Register(
        nameof(ActiveSnapGuideUs), typeof(long?), typeof(ClipLaneHost),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveSnapLabelProperty = DependencyProperty.Register(
        nameof(ActiveSnapLabel), typeof(string), typeof(ClipLaneHost),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private enum ClipInteractionMode
    {
        None,
        Move,
        TrimStart,
        TrimEnd
    }

    private ClipInteractionMode _interaction = ClipInteractionMode.None;
    private TimelineClipRenderItem? _dragClip;
    private double _dragStartX;
    private long _dragOriginalStartUs;
    private long _dragOriginalEndUs;
    private long _dragPreviewStartUs;
    private long _dragPreviewEndUs;

    public ClipLaneHost()
    {
        ClipToBounds = true;
        Focusable = true;
        SnapsToDevicePixels = true;
        SetResourceReference(ThemeSentinelProperty, "Surface.TimelineLane");
    }

    public IReadOnlyList<TimelineLaneRenderItem>? Lanes
    {
        get => (IReadOnlyList<TimelineLaneRenderItem>?)GetValue(LanesProperty);
        set => SetValue(LanesProperty, value);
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

    public double VerticalScrollOffset
    {
        get => (double)GetValue(VerticalScrollOffsetProperty);
        set => SetValue(VerticalScrollOffsetProperty, value);
    }

    public long PlayheadUs
    {
        get => (long)GetValue(PlayheadUsProperty);
        set => SetValue(PlayheadUsProperty, value);
    }

    public string? SelectedClipId
    {
        get => (string?)GetValue(SelectedClipIdProperty);
        set => SetValue(SelectedClipIdProperty, value);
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

    public long? ActiveSnapGuideUs
    {
        get => (long?)GetValue(ActiveSnapGuideUsProperty);
        set => SetValue(ActiveSnapGuideUsProperty, value);
    }

    public string? ActiveSnapLabel
    {
        get => (string?)GetValue(ActiveSnapLabelProperty);
        set => SetValue(ActiveSnapLabelProperty, value);
    }

    public event EventHandler<string?>? ClipSelected;
    public event EventHandler<long>? EmptySpaceClicked;
    public event EventHandler<ClipDragEventArgs>? ClipMovePreview;
    public event EventHandler<ClipDragEventArgs>? ClipMoveCommitted;
    public event EventHandler<ClipDragEventArgs>? ClipTrimStartCommitted;
    public event EventHandler<ClipDragEventArgs>? ClipTrimEndCommitted;
    public event EventHandler? DragCancelled;
    public event EventHandler<ClipContextMenuEventArgs>? ClipContextMenuRequested;
    public event EventHandler<TimelineZoomWheelEventArgs>? ZoomWheelRequested;

    public double TimeUsToX(long timeUs) =>
        ((timeUs / (double)TimeUs.MicrosecondsPerSecond) * Math.Max(1.0, PixelsPerSecond)) - HorizontalScrollOffset;

    public long XToTimeUs(double x)
    {
        double pps = Math.Max(1.0, PixelsPerSecond);
        return Math.Max(0L, TimeUs.FromSeconds((x + HorizontalScrollOffset) / pps).Value);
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

        Brush laneBg = ResolveBrush("Surface.TimelineLane");
        Brush laneAltBg = ResolveBrush("Surface.TimelineLaneAlt");
        Brush dividerBrush = ResolveBrush("Border.Subtle");
        Brush textPrimary = ResolveBrush("Text.Primary");
        Brush textOnAccent = ResolveBrush("Text.OnAccent");
        Brush selectedBorderBrush = ResolveBrush("Timeline.ClipSelectedBorder");
        Brush accentBrush = ResolveBrush("Accent.Primary");
        Brush effectHighlightBrush = ResolveBrush("Timeline.EffectTargetHighlight");
        Brush errorBrush = ResolveBrush("Status.Error");
        Brush badgeBg = ResolveBrush("Surface.PanelElevated");
        Brush playheadBrush = ResolveBrush("Timeline.Playhead");

        Pen dividerPen = new(dividerBrush, 1.0);
        dividerPen.Freeze();
        Pen selectedPen = new(selectedBorderBrush, 2.0);
        selectedPen.Freeze();
        Pen accentPen = new(accentBrush, 1.0);
        accentPen.Freeze();
        Pen missingHatchPen = new(errorBrush, 1.0);
        missingHatchPen.Freeze();

        FontFamily uiFont = TryFindResource("Font.Text") as FontFamily ?? new FontFamily("Segoe UI");
        FontFamily monoFont = TryFindResource("Font.Mono") as FontFamily ?? new FontFamily("Cascadia Mono, Consolas");
        Typeface labelFace = new(uiFont, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        Typeface badgeFace = new(monoFont, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        dc.DrawRectangle(laneBg, null, new Rect(0, 0, width, height));

        IReadOnlyList<TimelineLaneRenderItem>? lanes = Lanes;
        if (lanes is not null)
        {
            double y = -VerticalScrollOffset;
            for (int laneIdx = 0; laneIdx < lanes.Count; laneIdx++)
            {
                TimelineLaneRenderItem lane = lanes[laneIdx];
                double laneH = Math.Max(28.0, lane.LaneHeight);
                if (y + laneH < 0)
                {
                    y += laneH;
                    continue;
                }

                if (y > height)
                {
                    break;
                }

                Brush rowBrush = (laneIdx % 2 == 0) ? laneBg : laneAltBg;
                dc.DrawRectangle(rowBrush, null, new Rect(0, y, width, laneH));
                dc.DrawLine(dividerPen, new Point(0, Math.Floor(y + laneH) - 0.5), new Point(width, Math.Floor(y + laneH) - 0.5));

                if (lane.IsTargetedBySelectedEffect)
                {
                    dc.PushOpacity(0.10);
                    dc.DrawRectangle(effectHighlightBrush, null, new Rect(0, y, width, laneH));
                    dc.Pop();
                    dc.DrawRectangle(effectHighlightBrush, null, new Rect(0, y, 3, laneH));
                }

                // Draw clips in this lane (viewport culled)
                foreach (TimelineClipRenderItem clip in lane.Clips)
                {
                    bool isDraggingThis = _dragClip is not null &&
                                          _interaction != ClipInteractionMode.None &&
                                          string.Equals(_dragClip.ClipId, clip.ClipId, StringComparison.Ordinal);

                    long startUs = isDraggingThis ? _dragPreviewStartUs : clip.StartUs;
                    long endUs = isDraggingThis ? _dragPreviewEndUs : clip.EndUs;

                    double leftX = TimeUsToX(startUs);
                    double rightX = TimeUsToX(endUs);
                    if (rightX < 0 || leftX > width)
                    {
                        continue;
                    }

                    double drawLeft = Math.Max(-4, leftX);
                    double drawRight = Math.Min(width + 4, rightX);
                    double rectW = Math.Max(6.0, drawRight - drawLeft);
                    double rectY = y + ClipVerticalInsetPx;
                    double rectH = Math.Max(16.0, laneH - (ClipVerticalInsetPx * 2));
                    Rect clipRect = new(drawLeft, rectY, rectW, rectH);

                    Brush trackBrush = ResolveBrush(clip.TrackColorToken);
                    bool isSelected = string.Equals(clip.ClipId, SelectedClipId, StringComparison.Ordinal);

                    if (!clip.IsEnabled || !lane.IsVisible)
                    {
                        dc.PushOpacity(0.40);
                    }

                    // Base muted clip surface + top semantic color bar
                    dc.PushOpacity(0.28);
                    dc.DrawRoundedRectangle(trackBrush, null, clipRect, ClipCornerRadius, ClipCornerRadius);
                    dc.Pop();

                    dc.DrawRoundedRectangle(
                        null,
                        isSelected ? selectedPen : new Pen(trackBrush, 1.0),
                        clipRect,
                        ClipCornerRadius,
                        ClipCornerRadius);

                    // 3px semantic left stripe
                    dc.DrawRectangle(trackBrush, null, new Rect(clipRect.Left, clipRect.Top, 3, clipRect.Height));

                    // Missing media diagonal hatching
                    if (clip.IsMissingMedia)
                    {
                        dc.PushClip(new RectangleGeometry(clipRect));
                        dc.PushOpacity(0.45);
                        for (double hx = clipRect.Left - clipRect.Height; hx < clipRect.Right; hx += 10)
                        {
                            dc.DrawLine(missingHatchPen, new Point(hx, clipRect.Bottom), new Point(hx + clipRect.Height, clipRect.Top));
                        }
                        dc.Pop();
                        dc.Pop();
                    }

                    // Label & Badges
                    if (rectW >= 28)
                    {
                        dc.PushClip(new RectangleGeometry(new Rect(clipRect.Left + 6, clipRect.Top, Math.Max(0, clipRect.Width - 10), clipRect.Height)));
                        FormattedText labelText = new(
                            clip.Label,
                            CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight,
                            labelFace,
                            11.5,
                            textPrimary,
                            dpi);
                        dc.DrawText(labelText, new Point(clipRect.Left + 8, clipRect.Top + 4));

                        string? badge = BuildBadgeText(clip);
                        if (!string.IsNullOrWhiteSpace(badge) && rectW >= 96)
                        {
                            FormattedText badgeFt = new(
                                badge,
                                CultureInfo.InvariantCulture,
                                FlowDirection.LeftToRight,
                                badgeFace,
                                9.5,
                                textPrimary,
                                dpi);
                            double bx = clipRect.Right - badgeFt.Width - 12;
                            if (bx > clipRect.Left + labelText.Width + 14)
                            {
                                Rect badgeRect = new(bx - 4, clipRect.Top + 4, badgeFt.Width + 8, badgeFt.Height + 2);
                                dc.DrawRoundedRectangle(badgeBg, dividerPen, badgeRect, 2, 2);
                                dc.DrawText(badgeFt, new Point(bx, clipRect.Top + 5));
                            }
                        }

                        dc.Pop();
                    }

                    // Keyframe diamond markers along clip bottom edge
                    if (clip.KeyframeLocalTimesUs is { Count: > 0 } kfs)
                    {
                        double ky = clipRect.Bottom - 6.0;
                        foreach (long localUs in kfs)
                        {
                            double kx = TimeUsToX(clip.StartUs + localUs);
                            if (kx < clipRect.Left + 3 || kx > clipRect.Right - 3)
                            {
                                continue;
                            }

                            StreamGeometry diamond = new();
                            using (StreamGeometryContext g = diamond.Open())
                            {
                                g.BeginFigure(new Point(kx, ky - 3.5), true, true);
                                g.LineTo(new Point(kx + 3.5, ky), true, false);
                                g.LineTo(new Point(kx, ky + 3.5), true, false);
                                g.LineTo(new Point(kx - 3.5, ky), true, false);
                            }
                            diamond.Freeze();
                            dc.DrawGeometry(accentBrush, selectedPen, diamond);
                        }
                    }

                    if (!clip.IsEnabled || !lane.IsVisible)
                    {
                        dc.Pop();
                    }
                }

                y += laneH;
            }
        }

        // Beat alignment hairlines across lanes
        if (ShowBeatMarkers && BeatTimestampsUs is { Count: > 0 } beats)
        {
            Pen beatPen = new(ResolveBrush("Timeline.BeatMarker"), 1.0);
            beatPen.Freeze();
            dc.PushOpacity(0.35);
            long minVisibleUs = XToTimeUs(0);
            long maxVisibleUs = XToTimeUs(width);
            int idx = TimelineRulerControl.BinarySearchFirstGreaterOrEqual(beats, minVisibleUs);
            for (int i = idx; i < beats.Count; i++)
            {
                long beatUs = beats[i];
                if (beatUs > maxVisibleUs)
                {
                    break;
                }

                double bx = Math.Floor(TimeUsToX(beatUs)) + 0.5;
                dc.DrawLine(beatPen, new Point(bx, 0), new Point(bx, height));
            }
            dc.Pop();
        }

        // Active Snap Guide vertical line + readout pill
        if (ActiveSnapGuideUs.HasValue)
        {
            double sx = Math.Floor(TimeUsToX(ActiveSnapGuideUs.Value)) + 0.5;
            if (sx >= 0 && sx <= width)
            {
                Pen snapPen = new(accentBrush, 1.0) { DashStyle = DashStyles.Dash };
                snapPen.Freeze();
                dc.DrawLine(snapPen, new Point(sx, 0), new Point(sx, height));

                if (!string.IsNullOrWhiteSpace(ActiveSnapLabel))
                {
                    FormattedText snapFt = new(
                        ActiveSnapLabel,
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        badgeFace,
                        10.5,
                        textOnAccent,
                        dpi);
                    double pillX = Math.Min(width - snapFt.Width - 14, sx + 6);
                    Rect pillRect = new(Math.Max(4, pillX), 6, snapFt.Width + 10, snapFt.Height + 6);
                    dc.DrawRoundedRectangle(accentBrush, null, pillRect, 2, 2);
                    dc.DrawText(snapFt, new Point(pillRect.Left + 5, pillRect.Top + 3));
                }
            }
        }

        // Full-height Playhead hairline
        double playheadX = Math.Floor(TimeUsToX(PlayheadUs)) + 0.5;
        if (playheadX >= 0 && playheadX <= width)
        {
            Pen playheadPen = new(playheadBrush, 1.5);
            playheadPen.Freeze();
            dc.DrawLine(playheadPen, new Point(playheadX, 0), new Point(playheadX, height));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point pos = e.GetPosition(this);

        if (_interaction == ClipInteractionMode.None)
        {
            HitResult hit = HitTestClip(pos);
            Cursor = hit.Mode is ClipInteractionMode.TrimStart or ClipInteractionMode.TrimEnd
                ? Cursors.SizeWE
                : (hit.Clip is not null && !hit.LaneLocked ? Cursors.Hand : Cursors.Arrow);
            return;
        }

        if (_dragClip is null)
        {
            return;
        }

        double deltaPx = pos.X - _dragStartX;
        double deltaSec = deltaPx / Math.Max(1.0, PixelsPerSecond);
        long deltaUs = TimeUs.FromSeconds(deltaSec).Value;
        const long minClipDurationUs = 100_000;

        switch (_interaction)
        {
            case ClipInteractionMode.Move:
            {
                long dur = _dragOriginalEndUs - _dragOriginalStartUs;
                _dragPreviewStartUs = Math.Max(0, _dragOriginalStartUs + deltaUs);
                _dragPreviewEndUs = _dragPreviewStartUs + dur;
                break;
            }
            case ClipInteractionMode.TrimStart:
            {
                _dragPreviewStartUs = Math.Clamp(_dragOriginalStartUs + deltaUs, 0, _dragOriginalEndUs - minClipDurationUs);
                _dragPreviewEndUs = _dragOriginalEndUs;
                break;
            }
            case ClipInteractionMode.TrimEnd:
            {
                _dragPreviewStartUs = _dragOriginalStartUs;
                _dragPreviewEndUs = Math.Max(_dragOriginalStartUs + minClipDurationUs, _dragOriginalEndUs + deltaUs);
                break;
            }
        }

        ClipMovePreview?.Invoke(this, new ClipDragEventArgs(_dragClip.ClipId, _dragClip.TrackId, _dragPreviewStartUs, _dragPreviewEndUs));
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();

        Point pos = e.GetPosition(this);
        HitResult hit = HitTestClip(pos);
        SelectedClipId = hit.Clip?.ClipId;
        ClipSelected?.Invoke(this, hit.Clip?.ClipId);

        if (hit.Clip is not null && !hit.LaneLocked)
        {
            _dragClip = hit.Clip;
            _interaction = hit.Mode;
            _dragStartX = pos.X;
            _dragOriginalStartUs = hit.Clip.StartUs;
            _dragOriginalEndUs = hit.Clip.EndUs;
            _dragPreviewStartUs = hit.Clip.StartUs;
            _dragPreviewEndUs = hit.Clip.EndUs;
            CaptureMouse();
        }
        else if (hit.Clip is null)
        {
            EmptySpaceClicked?.Invoke(this, XToTimeUs(pos.X));
        }

        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_interaction == ClipInteractionMode.None || _dragClip is null)
        {
            return;
        }

        ClipInteractionMode mode = _interaction;
        TimelineClipRenderItem clip = _dragClip;
        long newStart = _dragPreviewStartUs;
        long newEnd = _dragPreviewEndUs;

        _interaction = ClipInteractionMode.None;
        _dragClip = null;
        ReleaseMouseCapture();

        if (newStart != _dragOriginalStartUs || newEnd != _dragOriginalEndUs)
        {
            ClipDragEventArgs args = new(clip.ClipId, clip.TrackId, newStart, newEnd);
            switch (mode)
            {
                case ClipInteractionMode.Move:
                    ClipMoveCommitted?.Invoke(this, args);
                    break;
                case ClipInteractionMode.TrimStart:
                    ClipTrimStartCommitted?.Invoke(this, args);
                    break;
                case ClipInteractionMode.TrimEnd:
                    ClipTrimEndCommitted?.Invoke(this, args);
                    break;
            }
        }
        else
        {
            DragCancelled?.Invoke(this, EventArgs.Empty);
        }

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        Point pos = e.GetPosition(this);
        HitResult hit = HitTestClip(pos);
        if (hit.Clip is not null)
        {
            SelectedClipId = hit.Clip.ClipId;
            ClipSelected?.Invoke(this, hit.Clip.ClipId);
            ClipContextMenuRequested?.Invoke(this, new ClipContextMenuEventArgs(hit.Clip.ClipId, hit.Clip.TrackId, pos));
            e.Handled = true;
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            Point pos = e.GetPosition(this);
            ZoomWheelRequested?.Invoke(this, new TimelineZoomWheelEventArgs(e.Delta, pos.X));
            e.Handled = true;
        }
    }

    private readonly record struct HitResult(TimelineClipRenderItem? Clip, ClipInteractionMode Mode, bool LaneLocked);

    private HitResult HitTestClip(Point pos)
    {
        IReadOnlyList<TimelineLaneRenderItem>? lanes = Lanes;
        if (lanes is null)
        {
            return new HitResult(null, ClipInteractionMode.None, false);
        }

        double y = -VerticalScrollOffset;
        foreach (TimelineLaneRenderItem lane in lanes)
        {
            double laneH = Math.Max(28.0, lane.LaneHeight);
            if (pos.Y >= y && pos.Y < y + laneH)
            {
                foreach (TimelineClipRenderItem clip in lane.Clips)
                {
                    double left = TimeUsToX(clip.StartUs);
                    double right = TimeUsToX(clip.EndUs);
                    if (pos.X >= left && pos.X <= right)
                    {
                        if (lane.IsLocked)
                        {
                            return new HitResult(clip, ClipInteractionMode.None, true);
                        }

                        if (pos.X - left <= TrimHandleWidthPx)
                        {
                            return new HitResult(clip, ClipInteractionMode.TrimStart, false);
                        }

                        if (right - pos.X <= TrimHandleWidthPx)
                        {
                            return new HitResult(clip, ClipInteractionMode.TrimEnd, false);
                        }

                        return new HitResult(clip, ClipInteractionMode.Move, false);
                    }
                }

                break;
            }

            y += laneH;
        }

        return new HitResult(null, ClipInteractionMode.None, false);
    }

    private static string? BuildBadgeText(TimelineClipRenderItem clip)
    {
        List<string> parts = [];
        if (!clip.IsEnabled)
        {
            parts.Add("OFF");
        }
        else
        {
            if (clip.TimingBehavior == TimingBehavior.FullTrack)
            {
                parts.Add("FULL");
            }

            if (clip.EndBehavior == EndBehavior.Loop)
            {
                parts.Add("LOOP");
            }

            if (clip.IsAudioMuted)
            {
                parts.Add("MUTED");
            }
        }

        return parts.Count > 0 ? string.Join(" ", parts) : null;
    }

    private Brush ResolveBrush(string key) =>
        TryFindResource(key) as Brush ?? Brushes.Transparent;
}
