using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Common;
using WaveStudio.ViewModels.Animation;

namespace WaveStudio.App.Controls;

/// <summary>
/// High-performance custom WPF DrawingContext canvas for multi-property keyframe editing.
/// Caches frozen pens and marker geometries so 60 FPS playhead ticks incur zero heap allocations.
/// Supports click/Ctrl+click selection, horizontal group drag with live magnetic snap guides,
/// empty-space marquee multi-select, right-click easing/clipboard context menu, Ctrl+Wheel zoom,
/// keyboard shortcuts (Delete, Ctrl+C/V/D, Left/Right nudge, Escape), and hover tooltips.
/// </summary>
public sealed class KeyframeTimelineCanvas : FrameworkElement
{
    private const double MarkerRadiusPx = 5.0;
    private const double HoldHalfSizePx = 4.25;
    private const double HitRadiusPx = 8.0;
    private const double DragStartThresholdPx = 3.0;

    private static readonly DependencyProperty ThemeSentinelProperty = DependencyProperty.Register(
        "ThemeSentinel", typeof(Brush), typeof(KeyframeTimelineCanvas),
        new FrameworkPropertyMetadata(null, OnThemeSentinelChanged));

    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(KeyframeTimelineViewModel), typeof(KeyframeTimelineCanvas),
        new FrameworkPropertyMetadata(null, OnViewModelChanged));

    public static readonly DependencyProperty PixelsPerSecondProperty = DependencyProperty.Register(
        nameof(PixelsPerSecond), typeof(double), typeof(KeyframeTimelineCanvas),
        new FrameworkPropertyMetadata(50.0, OnGeometryAffectingPropertyChanged));

    public static readonly DependencyProperty HorizontalScrollOffsetProperty = DependencyProperty.Register(
        nameof(HorizontalScrollOffset), typeof(double), typeof(KeyframeTimelineCanvas),
        new FrameworkPropertyMetadata(0.0, OnGeometryAffectingPropertyChanged));

    public static readonly DependencyProperty VerticalScrollOffsetProperty = DependencyProperty.Register(
        nameof(VerticalScrollOffset), typeof(double), typeof(KeyframeTimelineCanvas),
        new FrameworkPropertyMetadata(0.0, OnGeometryAffectingPropertyChanged));

    public static readonly DependencyProperty GlobalPlayheadUsProperty = DependencyProperty.Register(
        nameof(GlobalPlayheadUs), typeof(long), typeof(KeyframeTimelineCanvas),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveSnapGuideUsProperty = DependencyProperty.Register(
        nameof(ActiveSnapGuideUs), typeof(long?), typeof(KeyframeTimelineCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveSnapLabelProperty = DependencyProperty.Register(
        nameof(ActiveSnapLabel), typeof(string), typeof(KeyframeTimelineCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private enum InteractionMode
    {
        None,
        PendingMarkerDrag,
        DraggingMarkers,
        PendingMarquee,
        MarqueeSelecting
    }

    private sealed class CachedThemeResources
    {
        public required Brush LaneBg { get; init; }
        public required Brush LaneAltBg { get; init; }
        public required Brush RowActiveBg { get; init; }
        public required Brush OutOfClipScrim { get; init; }
        public required Brush KeyframeDiamondFill { get; init; }
        public required Brush KeyframeSelectedFill { get; init; }
        public required Brush KeyframeHoldFill { get; init; }
        public required Brush AccentBrush { get; init; }
        public required Brush MarqueeFill { get; init; }
        public required Brush TextOnAccent { get; init; }
        public required Pen DividerPen { get; init; }
        public required Pen ClipBoundPen { get; init; }
        public required Pen MarkerOutlinePen { get; init; }
        public required Pen MarkerSelectedOutlinePen { get; init; }
        public required Pen CurveSpanPen { get; init; }
        public required Pen PlayheadPen { get; init; }
        public required Pen SnapGuidePen { get; init; }
        public required Pen MarqueeBorderPen { get; init; }
        public required Typeface BadgeTypeface { get; init; }
    }

    private CachedThemeResources? _themeCache;
    private bool _markerGeometryDirty = true;
    private double _lastGeometryWidth;
    private double _lastGeometryHeight;
    private StreamGeometry? _cachedSpanGeometry;
    private StreamGeometry? _cachedDiamondGeometry;
    private StreamGeometry? _cachedHoldGeometry;
    private StreamGeometry? _cachedSelectedDiamondGeometry;
    private StreamGeometry? _cachedSelectedHoldGeometry;

    private InteractionMode _interaction = InteractionMode.None;
    private Point _mouseDownPos;
    private long _dragSnappedDeltaUs;
    private bool _marqueeAdditive;
    private Rect _marqueeRect;
    private KeyframeRef? _hoveredRef;

    public KeyframeTimelineCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        SetResourceReference(ThemeSentinelProperty, "Surface.TimelineLane");
    }

    public KeyframeTimelineViewModel? ViewModel
    {
        get => (KeyframeTimelineViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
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

    public long GlobalPlayheadUs
    {
        get => (long)GetValue(GlobalPlayheadUsProperty);
        set => SetValue(GlobalPlayheadUsProperty, value);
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

    public event EventHandler<long>? EmptySpaceClicked;
    public event EventHandler<TimelineZoomWheelEventArgs>? ZoomWheelRequested;

    public double TimeUsToX(long globalTimeUs) =>
        ((globalTimeUs / (double)TimeUs.MicrosecondsPerSecond) * Math.Max(1.0, PixelsPerSecond)) - HorizontalScrollOffset;

    public long XToTimeUs(double x)
    {
        double pps = Math.Max(1.0, PixelsPerSecond);
        double sec = (x + HorizontalScrollOffset) / pps;
        return Math.Max(0L, TimeUs.FromSeconds(sec).Value);
    }

    private static void OnThemeSentinelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KeyframeTimelineCanvas canvas)
        {
            canvas._themeCache = null;
            canvas.InvalidateVisual();
        }
    }

    private static void OnGeometryAffectingPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KeyframeTimelineCanvas canvas)
        {
            canvas._markerGeometryDirty = true;
            canvas.InvalidateVisual();
        }
    }

    private static void OnViewModelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not KeyframeTimelineCanvas canvas)
        {
            return;
        }

        if (e.OldValue is KeyframeTimelineViewModel oldVm)
        {
            oldVm.VisualsInvalidated -= canvas.OnViewModelVisualsInvalidated;
        }

        if (e.NewValue is KeyframeTimelineViewModel newVm)
        {
            newVm.VisualsInvalidated += canvas.OnViewModelVisualsInvalidated;
        }

        canvas._markerGeometryDirty = true;
        canvas.InvalidateVisual();
    }

    private void OnViewModelVisualsInvalidated(object? sender, EventArgs e)
    {
        _markerGeometryDirty = true;
        InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        _markerGeometryDirty = true;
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

        CachedThemeResources res = EnsureThemeResources();
        KeyframeTimelineViewModel? vm = ViewModel;

        // 1. Base background
        dc.DrawRectangle(res.LaneBg, null, new Rect(0, 0, width, height));

        if (vm is not null && vm.Rows.Count > 0)
        {
            // 2. Alternating property lanes + active selection tint + 1px row dividers
            double y = -VerticalScrollOffset;
            for (int i = 0; i < vm.Rows.Count; i++)
            {
                KeyframeTimelineRowViewModel row = vm.Rows[i];
                double rowH = row.RowHeight;
                if (y + rowH < 0)
                {
                    y += rowH;
                    continue;
                }

                if (y > height)
                {
                    break;
                }

                Brush rowBrush = (i % 2 == 0) ? res.LaneBg : res.LaneAltBg;
                dc.DrawRectangle(rowBrush, null, new Rect(0, y, width, rowH));

                if (row.HasSelectedKeyframes)
                {
                    dc.DrawRectangle(res.RowActiveBg, null, new Rect(0, y, width, rowH));
                }

                double dividerY = Math.Floor(y + rowH) - 0.5;
                dc.DrawLine(res.DividerPen, new Point(0, dividerY), new Point(width, dividerY));
                y += rowH;
            }

            // 3. Clip range highlight ([ClipStartUs, ClipStartUs + ClipDurationUs])
            if (vm.ClipDurationUs > 0)
            {
                double clipLeftX = TimeUsToX(vm.ClipStartUs);
                double clipRightX = TimeUsToX(vm.ClipStartUs + vm.ClipDurationUs);

                if (clipLeftX > 0)
                {
                    dc.DrawRectangle(res.OutOfClipScrim, null, new Rect(0, 0, Math.Min(width, clipLeftX), height));
                }

                if (clipRightX < width)
                {
                    double startShadeX = Math.Max(0, clipRightX);
                    dc.DrawRectangle(res.OutOfClipScrim, null, new Rect(startShadeX, 0, width - startShadeX, height));
                }

                if (clipLeftX >= 0 && clipLeftX <= width)
                {
                    double lx = Math.Floor(clipLeftX) + 0.5;
                    dc.DrawLine(res.ClipBoundPen, new Point(lx, 0), new Point(lx, height));
                }

                if (clipRightX >= 0 && clipRightX <= width)
                {
                    double rx = Math.Floor(clipRightX) + 0.5;
                    dc.DrawLine(res.ClipBoundPen, new Point(rx, 0), new Point(rx, height));
                }
            }

            // 4. Cached keyframe spans & markers (rebuilt only on data/scroll/zoom/selection/drag change)
            if (_markerGeometryDirty ||
                Math.Abs(width - _lastGeometryWidth) > 0.5 ||
                Math.Abs(height - _lastGeometryHeight) > 0.5)
            {
                RebuildMarkerGeometries(vm, width, height);
            }

            if (_cachedSpanGeometry is not null)
            {
                dc.DrawGeometry(null, res.CurveSpanPen, _cachedSpanGeometry);
            }

            if (_cachedDiamondGeometry is not null)
            {
                dc.DrawGeometry(res.KeyframeDiamondFill, res.MarkerOutlinePen, _cachedDiamondGeometry);
            }

            if (_cachedHoldGeometry is not null)
            {
                dc.DrawGeometry(res.KeyframeHoldFill, res.MarkerOutlinePen, _cachedHoldGeometry);
            }

            if (_cachedSelectedDiamondGeometry is not null)
            {
                dc.DrawGeometry(res.KeyframeSelectedFill, res.MarkerSelectedOutlinePen, _cachedSelectedDiamondGeometry);
            }

            if (_cachedSelectedHoldGeometry is not null)
            {
                dc.DrawGeometry(res.KeyframeSelectedFill, res.MarkerSelectedOutlinePen, _cachedSelectedHoldGeometry);
            }
        }

        // 5. Active snap guide line + pill (only allocated while actively snapped during drag)
        if (ActiveSnapGuideUs.HasValue)
        {
            double sx = Math.Floor(TimeUsToX(ActiveSnapGuideUs.Value)) + 0.5;
            if (sx >= 0 && sx <= width)
            {
                dc.DrawLine(res.SnapGuidePen, new Point(sx, 0), new Point(sx, height));

                if (!string.IsNullOrWhiteSpace(ActiveSnapLabel))
                {
                    double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                    FormattedText snapFt = new(
                        ActiveSnapLabel,
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        res.BadgeTypeface,
                        10.0,
                        res.TextOnAccent,
                        dpi);
                    double pillX = Math.Clamp(sx + 6, 4, Math.Max(4, width - snapFt.Width - 14));
                    Rect pillRect = new(pillX, 4, snapFt.Width + 10, snapFt.Height + 4);
                    dc.DrawRoundedRectangle(res.AccentBrush, null, pillRect, 2, 2);
                    dc.DrawText(snapFt, new Point(pillRect.Left + 5, pillRect.Top + 2));
                }
            }
        }

        // 6. Vertical Playhead line (zero allocations per tick!)
        double playheadX = Math.Floor(TimeUsToX(GlobalPlayheadUs)) + 0.5;
        if (playheadX >= 0 && playheadX <= width)
        {
            dc.DrawLine(res.PlayheadPen, new Point(playheadX, 0), new Point(playheadX, height));
        }

        // 7. Marquee selection box
        if (_interaction == InteractionMode.MarqueeSelecting && _marqueeRect.Width > 0 && _marqueeRect.Height > 0)
        {
            dc.DrawRectangle(res.MarqueeFill, res.MarqueeBorderPen, _marqueeRect);
        }
    }

    private void RebuildMarkerGeometries(KeyframeTimelineViewModel vm, double width, double height)
    {
        _markerGeometryDirty = false;
        _lastGeometryWidth = width;
        _lastGeometryHeight = height;

        StreamGeometry spans = new();
        StreamGeometry diamonds = new();
        StreamGeometry holds = new();
        StreamGeometry selectedDiamonds = new();
        StreamGeometry selectedHolds = new();

        bool hasSpans = false;
        bool hasDiamonds = false;
        bool hasHolds = false;
        bool hasSelDiamonds = false;
        bool hasSelHolds = false;

        bool isDragging = _interaction == InteractionMode.DraggingMarkers && _dragSnappedDeltaUs != 0L;
        long clipStartUs = vm.ClipStartUs;

        using StreamGeometryContext spanCtx = spans.Open();
        using StreamGeometryContext diamondCtx = diamonds.Open();
        using StreamGeometryContext holdCtx = holds.Open();
        using StreamGeometryContext selDiamondCtx = selectedDiamonds.Open();
        using StreamGeometryContext selHoldCtx = selectedHolds.Open();

        double y = -VerticalScrollOffset;
        for (int r = 0; r < vm.Rows.Count; r++)
        {
            KeyframeTimelineRowViewModel row = vm.Rows[r];
            double rowH = row.RowHeight;
            if (y + rowH < 0)
            {
                y += rowH;
                continue;
            }

            if (y > height)
            {
                break;
            }

            double cy = Math.Floor(y + (rowH * 0.5)) + 0.5;
            IReadOnlyList<Keyframe> kfs = row.Keyframes;

            double minVisibleX = double.PositiveInfinity;
            double maxVisibleX = double.NegativeInfinity;

            for (int k = 0; k < kfs.Count; k++)
            {
                Keyframe kf = kfs[k];
                var kref = new KeyframeRef(row.PropertyId, kf.Id);
                bool isSelected = vm.SelectedKeyframes.Contains(kref);

                long localUs = isDragging && isSelected
                    ? Math.Max(0L, kf.TimeUs + _dragSnappedDeltaUs)
                    : kf.TimeUs;

                double kx = Math.Floor(TimeUsToX(clipStartUs + localUs)) + 0.5;
                if (kx < minVisibleX) minVisibleX = kx;
                if (kx > maxVisibleX) maxVisibleX = kx;

                if (kx < -12 || kx > width + 12)
                {
                    continue;
                }

                bool isHold = kf.Interpolation == InterpolationMode.Hold || kf.Easing.Preset == EasingPreset.Hold;
                if (isHold)
                {
                    if (isSelected)
                    {
                        AppendSquare(selHoldCtx, kx, cy, HoldHalfSizePx);
                        hasSelHolds = true;
                    }
                    else
                    {
                        AppendSquare(holdCtx, kx, cy, HoldHalfSizePx);
                        hasHolds = true;
                    }
                }
                else
                {
                    if (isSelected)
                    {
                        AppendDiamond(selDiamondCtx, kx, cy, MarkerRadiusPx);
                        hasSelDiamonds = true;
                    }
                    else
                    {
                        AppendDiamond(diamondCtx, kx, cy, MarkerRadiusPx);
                        hasDiamonds = true;
                    }
                }
            }

            if (kfs.Count >= 2 && maxVisibleX >= 0 && minVisibleX <= width)
            {
                double x0 = Math.Max(0, minVisibleX);
                double x1 = Math.Min(width, maxVisibleX);
                if (x1 > x0)
                {
                    spanCtx.BeginFigure(new Point(x0, cy), isFilled: false, isClosed: false);
                    spanCtx.LineTo(new Point(x1, cy), isStroked: true, isSmoothJoin: false);
                    hasSpans = true;
                }
            }

            y += rowH;
        }

        spans.Freeze();
        diamonds.Freeze();
        holds.Freeze();
        selectedDiamonds.Freeze();
        selectedHolds.Freeze();

        _cachedSpanGeometry = hasSpans ? spans : null;
        _cachedDiamondGeometry = hasDiamonds ? diamonds : null;
        _cachedHoldGeometry = hasHolds ? holds : null;
        _cachedSelectedDiamondGeometry = hasSelDiamonds ? selectedDiamonds : null;
        _cachedSelectedHoldGeometry = hasSelHolds ? selectedHolds : null;
    }

    private static void AppendDiamond(StreamGeometryContext ctx, double cx, double cy, double r)
    {
        ctx.BeginFigure(new Point(cx, cy - r), isFilled: true, isClosed: true);
        ctx.LineTo(new Point(cx + r, cy), isStroked: true, isSmoothJoin: false);
        ctx.LineTo(new Point(cx, cy + r), isStroked: true, isSmoothJoin: false);
        ctx.LineTo(new Point(cx - r, cy), isStroked: true, isSmoothJoin: false);
    }

    private static void AppendSquare(StreamGeometryContext ctx, double cx, double cy, double r)
    {
        ctx.BeginFigure(new Point(cx - r, cy - r), isFilled: true, isClosed: true);
        ctx.LineTo(new Point(cx + r, cy - r), isStroked: true, isSmoothJoin: false);
        ctx.LineTo(new Point(cx + r, cy + r), isStroked: true, isSmoothJoin: false);
        ctx.LineTo(new Point(cx - r, cy + r), isStroked: true, isSmoothJoin: false);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();

        KeyframeTimelineViewModel? vm = ViewModel;
        if (vm is null)
        {
            return;
        }

        Point pos = e.GetPosition(this);
        _mouseDownPos = pos;
        bool ctrlHeld = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        MarkerHit? hit = HitTestMarker(vm, pos);
        if (hit is not null)
        {
            if (ctrlHeld)
            {
                vm.ToggleSelect(hit.Value.Ref);
            }
            else if (!vm.SelectedKeyframes.Contains(hit.Value.Ref))
            {
                vm.SelectSingle(hit.Value.Ref);
            }

            if (vm.SelectedKeyframes.Contains(hit.Value.Ref) && !vm.IsTrackLocked)
            {
                _interaction = InteractionMode.PendingMarkerDrag;
                _dragSnappedDeltaUs = 0L;
                CaptureMouse();
            }

            e.Handled = true;
            return;
        }

        _interaction = InteractionMode.PendingMarquee;
        _marqueeAdditive = ctrlHeld;
        _marqueeRect = new Rect(pos, new Size(0, 0));
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        KeyframeTimelineViewModel? vm = ViewModel;
        if (vm is null)
        {
            return;
        }

        Point pos = e.GetPosition(this);

        switch (_interaction)
        {
            case InteractionMode.None:
            {
                MarkerHit? hit = HitTestMarker(vm, pos);
                Cursor = hit is not null ? Cursors.Hand : Cursors.Arrow;
                UpdateHoverTooltip(vm, hit);
                return;
            }

            case InteractionMode.PendingMarkerDrag:
            {
                if (Math.Abs(pos.X - _mouseDownPos.X) >= DragStartThresholdPx)
                {
                    _interaction = InteractionMode.DraggingMarkers;
                    Cursor = Cursors.SizeWE;
                    UpdateMarkerDrag(vm, pos.X);
                }
                return;
            }

            case InteractionMode.DraggingMarkers:
            {
                UpdateMarkerDrag(vm, pos.X);
                return;
            }

            case InteractionMode.PendingMarquee:
            {
                if (Math.Abs(pos.X - _mouseDownPos.X) >= DragStartThresholdPx ||
                    Math.Abs(pos.Y - _mouseDownPos.Y) >= DragStartThresholdPx)
                {
                    _interaction = InteractionMode.MarqueeSelecting;
                    UpdateMarqueeRect(pos);
                }
                return;
            }

            case InteractionMode.MarqueeSelecting:
            {
                UpdateMarqueeRect(pos);
                return;
            }
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        KeyframeTimelineViewModel? vm = ViewModel;
        InteractionMode mode = _interaction;
        long deltaUs = _dragSnappedDeltaUs;
        Rect marquee = _marqueeRect;
        bool additive = _marqueeAdditive;

        _interaction = InteractionMode.None;
        _dragSnappedDeltaUs = 0L;
        _marqueeRect = Rect.Empty;
        Cursor = Cursors.Arrow;

        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        if (vm is null)
        {
            return;
        }

        switch (mode)
        {
            case InteractionMode.DraggingMarkers:
                if (deltaUs != 0L)
                {
                    vm.CommitMoveSelected(deltaUs);
                }
                else
                {
                    vm.ClearSnapGuide();
                }

                _markerGeometryDirty = true;
                InvalidateVisual();
                e.Handled = true;
                break;

            case InteractionMode.PendingMarkerDrag:
                vm.ClearSnapGuide();
                e.Handled = true;
                break;

            case InteractionMode.MarqueeSelecting:
            {
                List<KeyframeRef> enclosed = CollectMarkersInRect(vm, marquee);
                vm.SelectRange(enclosed, additive);
                InvalidateVisual();
                e.Handled = true;
                break;
            }

            case InteractionMode.PendingMarquee:
            {
                if (!additive)
                {
                    vm.ClearSelection();
                }

                Point pos = e.GetPosition(this);
                EmptySpaceClicked?.Invoke(this, XToTimeUs(pos.X));
                e.Handled = true;
                break;
            }
        }
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        Focus();

        KeyframeTimelineViewModel? vm = ViewModel;
        if (vm is null)
        {
            return;
        }

        Point pos = e.GetPosition(this);
        MarkerHit? hit = HitTestMarker(vm, pos);
        if (hit is not null && !vm.SelectedKeyframes.Contains(hit.Value.Ref))
        {
            vm.SelectSingle(hit.Value.Ref);
        }

        string? hitPropertyId = hit?.Ref.PropertyId ?? HitTestRowPropertyId(vm, pos.Y);
        OpenContextMenu(vm, hitPropertyId);
        e.Handled = true;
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

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        KeyframeTimelineViewModel? vm = ViewModel;
        if (vm is null)
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;

        if (e.Key == Key.Escape)
        {
            if (_interaction != InteractionMode.None)
            {
                CancelActiveInteraction(vm);
            }
            else
            {
                vm.ClearSelection();
            }

            e.Handled = true;
            return;
        }

        if (e.Key is Key.Delete or Key.Back && mods == ModifierKeys.None)
        {
            if (vm.DeleteSelectedCommand.CanExecute(null))
            {
                vm.DeleteSelectedCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.C:
                    if (vm.CopySelectedCommand.CanExecute(null))
                    {
                        vm.CopySelectedCommand.Execute(null);
                    }
                    e.Handled = true;
                    return;

                case Key.V:
                    if (vm.PasteAtPlayheadCommand.CanExecute(null))
                    {
                        vm.PasteAtPlayheadCommand.Execute(null);
                    }
                    e.Handled = true;
                    return;

                case Key.D:
                    if (vm.DuplicateSelectedCommand.CanExecute(null))
                    {
                        vm.DuplicateSelectedCommand.Execute(null);
                    }
                    e.Handled = true;
                    return;
            }
        }

        if ((mods & ~ModifierKeys.Shift) == ModifierKeys.None && e.Key is Key.Left or Key.Right && vm.HasSelection)
        {
            long frames = mods.HasFlag(ModifierKeys.Shift) ? 10L : 1L;
            long delta = (e.Key == Key.Right ? 1L : -1L) * frames * vm.FrameDurationUs;
            vm.NudgeSelected(delta);
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_interaction != InteractionMode.None && ViewModel is { } vm)
        {
            CancelActiveInteraction(vm);
        }
    }

    private void CancelActiveInteraction(KeyframeTimelineViewModel vm)
    {
        _interaction = InteractionMode.None;
        _dragSnappedDeltaUs = 0L;
        _marqueeRect = Rect.Empty;
        Cursor = Cursors.Arrow;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        vm.ClearSnapGuide();
        _markerGeometryDirty = true;
        InvalidateVisual();
    }

    private void UpdateMarkerDrag(KeyframeTimelineViewModel vm, double currentX)
    {
        double deltaPx = currentX - _mouseDownPos.X;
        double deltaSec = deltaPx / Math.Max(1.0, PixelsPerSecond);
        long rawDeltaUs = (long)Math.Round(deltaSec * TimeUs.MicrosecondsPerSecond);

        long snappedDelta = vm.ComputeSnappedDelta(rawDeltaUs, vm.SelectedKeyframes);
        if (snappedDelta != _dragSnappedDeltaUs)
        {
            _dragSnappedDeltaUs = snappedDelta;
            _markerGeometryDirty = true;
            InvalidateVisual();
        }
    }

    private void UpdateMarqueeRect(Point currentPos)
    {
        double x = Math.Min(_mouseDownPos.X, currentPos.X);
        double y = Math.Min(_mouseDownPos.Y, currentPos.Y);
        double w = Math.Abs(currentPos.X - _mouseDownPos.X);
        double h = Math.Abs(currentPos.Y - _mouseDownPos.Y);
        _marqueeRect = new Rect(x, y, w, h);
        InvalidateVisual();
    }

    private void OpenContextMenu(KeyframeTimelineViewModel vm, string? hitPropertyId)
    {
        bool canEditEasing = vm.HasSelection && !vm.IsTrackLocked;

        ContextMenu menu = new();
        menu.Items.Add(CreateEasingMenuItem("Linear", EasingPreset.Linear, vm, canEditEasing));
        menu.Items.Add(CreateEasingMenuItem("Ease In", EasingPreset.EaseIn, vm, canEditEasing));
        menu.Items.Add(CreateEasingMenuItem("Ease Out", EasingPreset.EaseOut, vm, canEditEasing));
        menu.Items.Add(CreateEasingMenuItem("Ease In Out", EasingPreset.EaseInOut, vm, canEditEasing));
        menu.Items.Add(CreateEasingMenuItem("Custom Bezier", EasingPreset.CustomBezier, vm, canEditEasing));
        menu.Items.Add(CreateEasingMenuItem("Hold / Step", EasingPreset.Hold, vm, canEditEasing));
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem
        {
            Header = "Copy",
            InputGestureText = "Ctrl+C",
            Command = vm.CopySelectedCommand
        });
        menu.Items.Add(new MenuItem
        {
            Header = "Paste at Playhead",
            InputGestureText = "Ctrl+V",
            Command = vm.PasteAtPlayheadCommand
        });
        menu.Items.Add(new MenuItem
        {
            Header = "Duplicate",
            InputGestureText = "Ctrl+D",
            Command = vm.DuplicateSelectedCommand
        });
        menu.Items.Add(new MenuItem
        {
            Header = "Delete",
            InputGestureText = "Delete",
            Command = vm.DeleteSelectedCommand
        });
        menu.Items.Add(new Separator());

        MenuItem clearTrackItem = new()
        {
            Header = "Clear Property Track",
            IsEnabled = !string.IsNullOrWhiteSpace(hitPropertyId) && !vm.IsTrackLocked
        };
        if (!string.IsNullOrWhiteSpace(hitPropertyId))
        {
            string propToClear = hitPropertyId;
            clearTrackItem.Click += (_, _) => vm.ClearPropertyTrack(propToClear);
        }

        menu.Items.Add(clearTrackItem);
        menu.PlacementTarget = this;
        menu.IsOpen = true;
    }

    private static MenuItem CreateEasingMenuItem(
        string header,
        EasingPreset preset,
        KeyframeTimelineViewModel vm,
        bool isEnabled) => new()
    {
        Header = header,
        Command = vm.SetSelectedEasingCommand,
        CommandParameter = preset,
        IsEnabled = isEnabled
    };

    private readonly record struct MarkerHit(
        KeyframeRef Ref,
        KeyframeTimelineRowViewModel Row,
        Keyframe Keyframe);

    private MarkerHit? HitTestMarker(KeyframeTimelineViewModel vm, Point pos)
    {
        long clipStartUs = vm.ClipStartUs;
        double y = -VerticalScrollOffset;
        MarkerHit? closest = null;
        double bestDistSq = HitRadiusPx * HitRadiusPx;

        for (int r = 0; r < vm.Rows.Count; r++)
        {
            KeyframeTimelineRowViewModel row = vm.Rows[r];
            double rowH = row.RowHeight;
            if (pos.Y >= y - 2 && pos.Y <= y + rowH + 2)
            {
                double cy = y + (rowH * 0.5);
                for (int k = 0; k < row.Keyframes.Count; k++)
                {
                    Keyframe kf = row.Keyframes[k];
                    double kx = TimeUsToX(clipStartUs + kf.TimeUs);
                    double dx = pos.X - kx;
                    double dy = pos.Y - cy;
                    double distSq = (dx * dx) + (dy * dy);
                    if (distSq <= bestDistSq)
                    {
                        bestDistSq = distSq;
                        closest = new MarkerHit(new KeyframeRef(row.PropertyId, kf.Id), row, kf);
                    }
                }
            }

            y += rowH;
        }

        return closest;
    }

    private string? HitTestRowPropertyId(KeyframeTimelineViewModel vm, double posY)
    {
        double y = -VerticalScrollOffset;
        for (int r = 0; r < vm.Rows.Count; r++)
        {
            KeyframeTimelineRowViewModel row = vm.Rows[r];
            if (posY >= y && posY < y + row.RowHeight)
            {
                return row.PropertyId;
            }

            y += row.RowHeight;
        }

        return null;
    }

    private List<KeyframeRef> CollectMarkersInRect(KeyframeTimelineViewModel vm, Rect rect)
    {
        var results = new List<KeyframeRef>();
        long clipStartUs = vm.ClipStartUs;
        double y = -VerticalScrollOffset;

        for (int r = 0; r < vm.Rows.Count; r++)
        {
            KeyframeTimelineRowViewModel row = vm.Rows[r];
            double cy = y + (row.RowHeight * 0.5);
            if (cy >= rect.Top && cy <= rect.Bottom)
            {
                for (int k = 0; k < row.Keyframes.Count; k++)
                {
                    Keyframe kf = row.Keyframes[k];
                    double kx = TimeUsToX(clipStartUs + kf.TimeUs);
                    if (kx >= rect.Left && kx <= rect.Right)
                    {
                        results.Add(new KeyframeRef(row.PropertyId, kf.Id));
                    }
                }
            }

            y += row.RowHeight;
        }

        return results;
    }

    private void UpdateHoverTooltip(KeyframeTimelineViewModel vm, MarkerHit? hit)
    {
        KeyframeRef? nextRef = hit?.Ref;
        if (Equals(_hoveredRef, nextRef))
        {
            return;
        }

        _hoveredRef = nextRef;
        if (hit is null)
        {
            ToolTip = null;
            return;
        }

        MarkerHit h = hit.Value;
        long globalTimeUs = vm.ClipStartUs + h.Keyframe.TimeUs;
        string valStr = KeyframeTimelineViewModel.FormatAnimationValue(h.Row.Definition, h.Keyframe.Value);
        string easingStr = KeyframeTimelineViewModel.FormatEasingSummary(h.Keyframe);
        ToolTip = $"{h.Row.DisplayName}\nTime: {TimeUs.Format(globalTimeUs)} (Local {TimeUs.Format(h.Keyframe.TimeUs)})\nValue: {valStr}\nEasing: {easingStr}";
    }

    private CachedThemeResources EnsureThemeResources()
    {
        if (_themeCache is not null)
        {
            return _themeCache;
        }

        Brush laneBg = ResolveBrush("Surface.TimelineLane", Brushes.Black);
        Brush laneAltBg = ResolveBrush("Surface.TimelineLaneAlt", laneBg);
        Brush rowActiveBg = ResolveBrush("Keyframe.RowActive", ResolveBrush("Accent.SubtleFill", Brushes.Transparent));
        Brush dividerBrush = ResolveBrush("Border.Subtle", Brushes.Gray);
        Brush borderDefault = ResolveBrush("Border.Default", dividerBrush);
        Brush accentBrush = ResolveBrush("Accent.Primary", Brushes.DodgerBlue);
        Brush marqueeFill = ResolveBrush("Accent.SubtleFill", Brushes.Transparent);
        Brush textOnAccent = ResolveBrush("Text.OnAccent", Brushes.White);
        Brush playheadBrush = ResolveBrush("Timeline.Playhead", Brushes.Red);
        Brush selectedBorderBrush = ResolveBrush("Timeline.ClipSelectedBorder", Brushes.White);
        Brush windowBrush = ResolveBrush("Surface.Window", Brushes.Black);

        Brush diamondFill = ResolveBrush("Keyframe.Diamond", accentBrush);
        Brush selectedFill = ResolveBrush("Keyframe.Selected", Brushes.Orange);
        Brush holdFill = ResolveBrush("Keyframe.Hold", Brushes.MediumPurple);
        Brush curveStroke = ResolveBrush("Keyframe.CurveStroke", accentBrush);

        SolidColorBrush outOfClipScrim = new(Color.FromArgb(42, 0, 0, 0));
        outOfClipScrim.Freeze();

        Brush spanBrush = curveStroke.CloneCurrentValue();
        spanBrush.Opacity = 0.35;
        spanBrush.Freeze();

        Pen dividerPen = CreateFrozenPen(dividerBrush, 1.0);
        Pen clipBoundPen = CreateFrozenPen(borderDefault, 1.0);
        Pen markerOutlinePen = CreateFrozenPen(windowBrush, 1.0);
        Pen markerSelectedOutlinePen = CreateFrozenPen(selectedBorderBrush, 1.25);
        Pen curveSpanPen = CreateFrozenPen(spanBrush, 1.5);
        Pen playheadPen = CreateFrozenPen(playheadBrush, 1.5);
        Pen snapGuidePen = new(accentBrush, 1.0) { DashStyle = DashStyles.Dash };
        snapGuidePen.Freeze();
        Pen marqueeBorderPen = CreateFrozenPen(accentBrush, 1.0);

        FontFamily monoFont = TryFindResource("Font.Mono") as FontFamily ?? new FontFamily("Cascadia Mono, Consolas");
        Typeface badgeFace = new(monoFont, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);

        _themeCache = new CachedThemeResources
        {
            LaneBg = laneBg,
            LaneAltBg = laneAltBg,
            RowActiveBg = rowActiveBg,
            OutOfClipScrim = outOfClipScrim,
            KeyframeDiamondFill = diamondFill,
            KeyframeSelectedFill = selectedFill,
            KeyframeHoldFill = holdFill,
            AccentBrush = accentBrush,
            MarqueeFill = marqueeFill,
            TextOnAccent = textOnAccent,
            DividerPen = dividerPen,
            ClipBoundPen = clipBoundPen,
            MarkerOutlinePen = markerOutlinePen,
            MarkerSelectedOutlinePen = markerSelectedOutlinePen,
            CurveSpanPen = curveSpanPen,
            PlayheadPen = playheadPen,
            SnapGuidePen = snapGuidePen,
            MarqueeBorderPen = marqueeBorderPen,
            BadgeTypeface = badgeFace
        };

        return _themeCache;
    }

    private static Pen CreateFrozenPen(Brush brush, double thickness)
    {
        Pen pen = new(brush, thickness);
        pen.Freeze();
        return pen;
    }

    private Brush ResolveBrush(string key, Brush fallback) =>
        TryFindResource(key) as Brush ?? fallback;
}
