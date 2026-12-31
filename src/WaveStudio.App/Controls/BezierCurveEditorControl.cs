using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WaveStudio.Core.Animation;

namespace WaveStudio.App.Controls;

/// <summary>
/// Native WPF Cubic Bezier easing curve editor with luminous violet curve glow
/// and draggable white-core, purple-ring P1/P2 control handles.
/// Zero third-party dependencies; supports runtime Dark/Light theme switching via DynamicResource tokens.
/// </summary>
public sealed class BezierCurveEditorControl : FrameworkElement
{
    private const double PadX = 14.0;
    private const double PadY = 16.0;
    private const double HandleRadius = 4.6;
    private const double HandleHitRadius = 12.0;
    private const int CurveSamples = 56;

    private static readonly Color FallbackCurveColor = Color.FromRgb(0xA8, 0x55, 0xF7);
    private static readonly Color FallbackGlowColor = Color.FromRgb(0xC0, 0x84, 0xFC);

    private int _draggingHandle; // 0 = none, 1 = P1, 2 = P2
    private int _hoveredHandle;  // 0 = none, 1 = P1, 2 = P2

    public static readonly DependencyProperty X1Property = DependencyProperty.Register(
        nameof(X1),
        typeof(double),
        typeof(BezierCurveEditorControl),
        new FrameworkPropertyMetadata(
            0.42,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender,
            null,
            CoerceX));

    public static readonly DependencyProperty Y1Property = DependencyProperty.Register(
        nameof(Y1),
        typeof(double),
        typeof(BezierCurveEditorControl),
        new FrameworkPropertyMetadata(
            0.0,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender,
            null,
            CoerceY));

    public static readonly DependencyProperty X2Property = DependencyProperty.Register(
        nameof(X2),
        typeof(double),
        typeof(BezierCurveEditorControl),
        new FrameworkPropertyMetadata(
            0.58,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender,
            null,
            CoerceX));

    public static readonly DependencyProperty Y2Property = DependencyProperty.Register(
        nameof(Y2),
        typeof(double),
        typeof(BezierCurveEditorControl),
        new FrameworkPropertyMetadata(
            1.0,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender,
            null,
            CoerceY));

    public static readonly DependencyProperty IsReadOnlyProperty = DependencyProperty.Register(
        nameof(IsReadOnly),
        typeof(bool),
        typeof(BezierCurveEditorControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InterpolationModeProperty = DependencyProperty.Register(
        nameof(InterpolationMode),
        typeof(InterpolationMode),
        typeof(BezierCurveEditorControl),
        new FrameworkPropertyMetadata(InterpolationMode.CubicBezier, FrameworkPropertyMetadataOptions.AffectsRender));

    // Theme-linked internal DPs so runtime Dark/Light theme swaps trigger automatic repaint.
    private static readonly DependencyProperty SurfaceBrushProperty = DependencyProperty.Register(
        "SurfaceBrush", typeof(Brush), typeof(BezierCurveEditorControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty BorderBrushProperty = DependencyProperty.Register(
        "BorderBrush", typeof(Brush), typeof(BezierCurveEditorControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty CurveBrushProperty = DependencyProperty.Register(
        "CurveBrush", typeof(Brush), typeof(BezierCurveEditorControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty HandleBrushProperty = DependencyProperty.Register(
        "HandleBrush", typeof(Brush), typeof(BezierCurveEditorControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty AccentGlowBrushProperty = DependencyProperty.Register(
        "AccentGlowBrush", typeof(Brush), typeof(BezierCurveEditorControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly RoutedEvent CurveCommittedEvent = EventManager.RegisterRoutedEvent(
        nameof(CurveCommitted),
        RoutingStrategy.Bubble,
        typeof(RoutedEventHandler),
        typeof(BezierCurveEditorControl));

    public BezierCurveEditorControl()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;
        MinHeight = 96;

        SetResourceReference(SurfaceBrushProperty, "Surface.Input");
        SetResourceReference(BorderBrushProperty, "Border.Subtle");
        SetResourceReference(CurveBrushProperty, "Keyframe.CurveStroke");
        SetResourceReference(HandleBrushProperty, "Keyframe.CurveHandle");
        SetResourceReference(AccentGlowBrushProperty, "Accent.Glow");
    }

    public double X1
    {
        get => (double)GetValue(X1Property);
        set => SetValue(X1Property, value);
    }

    public double Y1
    {
        get => (double)GetValue(Y1Property);
        set => SetValue(Y1Property, value);
    }

    public double X2
    {
        get => (double)GetValue(X2Property);
        set => SetValue(X2Property, value);
    }

    public double Y2
    {
        get => (double)GetValue(Y2Property);
        set => SetValue(Y2Property, value);
    }

    public bool IsReadOnly
    {
        get => (bool)GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    public InterpolationMode InterpolationMode
    {
        get => (InterpolationMode)GetValue(InterpolationModeProperty);
        set => SetValue(InterpolationModeProperty, value);
    }

    public event RoutedEventHandler CurveCommitted
    {
        add => AddHandler(CurveCommittedEvent, value);
        remove => RemoveHandler(CurveCommittedEvent, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 8 || h < 8)
        {
            return;
        }

        Brush bgBrush = ResolveBrush("Surface.Input", Brushes.Black);
        Brush borderBrush = ResolveBrush("Border.Subtle", Brushes.DimGray);
        Brush gridHighlightBrush = ResolveBrush("Border.Default", Brushes.Gray);
        Brush textMutedBrush = ResolveBrush("Text.Muted", Brushes.Gray);
        Brush curveBrush = ResolveBrush("Keyframe.CurveStroke", CreateFrozenBrush(FallbackCurveColor));
        Brush glowBaseBrush = ResolveBrush("Accent.Glow", CreateFrozenBrush(FallbackGlowColor));
        Brush holdBrush = ResolveBrush("Keyframe.Hold", Brushes.Orange);
        Brush coreWhiteBrush = ResolveBrush("Text.OnAccent", Brushes.White);

        // Background inset card
        Pen cardPen = new(borderBrush, 1.0);
        cardPen.Freeze();
        dc.DrawRoundedRectangle(bgBrush, cardPen, new Rect(0.5, 0.5, w - 1.0, h - 1.0), 6.0, 6.0);

        Rect plot = GetPlotRect(w, h);
        if (plot.Width <= 2 || plot.Height <= 2)
        {
            return;
        }

        // Crisp 4x4 fine studio grid inside [0,1]x[0,1]
        Pen gridPen = new(WithAlpha(borderBrush, 0.85), 1.0);
        gridPen.Freeze();
        for (int i = 0; i <= 4; i++)
        {
            double frac = i / 4.0;
            double gx = Math.Round(plot.Left + frac * plot.Width) + 0.5;
            double gy = Math.Round(plot.Top + frac * plot.Height) + 0.5;
            dc.DrawLine(gridPen, new Point(gx, plot.Top), new Point(gx, plot.Bottom));
            dc.DrawLine(gridPen, new Point(plot.Left, gy), new Point(plot.Right, gy));
        }

        // Subtle dashed linear diagonal reference (0,0) -> (1,1)
        Point p0 = ToPixel(plot, 0.0, 0.0);
        Point p3 = ToPixel(plot, 1.0, 1.0);
        Pen diagPen = new(WithAlpha(gridHighlightBrush, 0.55), 1.0)
        {
            DashStyle = new DashStyle([3, 3], 0)
        };
        diagPen.Freeze();
        dc.DrawLine(diagPen, p0, p3);

        // Determine active curve stroke & soft glow brushes
        bool isHold = InterpolationMode == InterpolationMode.Hold;
        Brush activeStrokeBase = isHold ? holdBrush : curveBrush;
        double strokeOpacity = (IsReadOnly && InterpolationMode == InterpolationMode.CubicBezier) ? 0.72 : 1.0;

        Brush activeCurveBrush = strokeOpacity < 0.99 ? WithAlpha(activeStrokeBase, strokeOpacity) : activeStrokeBase;
        Brush outerGlowBrush = WithAlpha(isHold ? holdBrush : glowBaseBrush, 0.16 * strokeOpacity);
        Brush innerGlowBrush = WithAlpha(activeStrokeBase, 0.34 * strokeOpacity);

        Pen outerGlowPen = CreateCurvePen(outerGlowBrush, 7.5);
        Pen innerGlowPen = CreateCurvePen(innerGlowBrush, 4.0);
        Pen curvePen = CreateCurvePen(activeCurveBrush, 2.2);

        // Build curve geometry & render with layered soft violet glow
        Geometry curveGeometry = BuildCurveGeometry(plot, p0, p3);
        dc.DrawGeometry(null, outerGlowPen, curveGeometry);
        dc.DrawGeometry(null, innerGlowPen, curveGeometry);
        dc.DrawGeometry(null, curvePen, curveGeometry);

        // Fixed endpoints P0 & P3
        Pen endpointRing = new(activeCurveBrush, 1.2);
        endpointRing.Freeze();
        dc.DrawEllipse(bgBrush, endpointRing, p0, 2.8, 2.8);
        dc.DrawEllipse(bgBrush, endpointRing, p3, 2.8, 2.8);

        // Tangent lines & P1 / P2 handles (rendered for CubicBezier; interactive when not read-only)
        if (InterpolationMode == InterpolationMode.CubicBezier)
        {
            Point p1 = ToPixel(plot, X1, Y1);
            Point p2 = ToPixel(plot, X2, Y2);

            double handleAlpha = IsReadOnly ? 0.50 : 0.85;
            Pen tangentPen = new(WithAlpha(glowBaseBrush, 0.55 * handleAlpha), 1.1)
            {
                DashStyle = new DashStyle([3, 2.5], 0)
            };
            tangentPen.Freeze();
            dc.DrawLine(tangentPen, p0, p1);
            dc.DrawLine(tangentPen, p3, p2);

            if (!IsReadOnly)
            {
                DrawHandle(dc, p1, coreWhiteBrush, curveBrush, glowBaseBrush, _draggingHandle == 1 || _hoveredHandle == 1);
                DrawHandle(dc, p2, coreWhiteBrush, curveBrush, glowBaseBrush, _draggingHandle == 2 || _hoveredHandle == 2);
            }
            else
            {
                // Non-interactive preview dots when no keyframe is selected yet
                Brush mutedRing = WithAlpha(curveBrush, 0.65);
                Pen previewPen = new(mutedRing, 1.4);
                previewPen.Freeze();
                dc.DrawEllipse(WithAlpha(coreWhiteBrush, 0.80), previewPen, p1, 3.6, 3.6);
                dc.DrawEllipse(WithAlpha(coreWhiteBrush, 0.80), previewPen, p2, 3.6, 3.6);
            }
        }
        else if (IsReadOnly)
        {
            dc.DrawEllipse(textMutedBrush, null, p0, 2.4, 2.4);
            dc.DrawEllipse(textMutedBrush, null, p3, 2.4, 2.4);
        }
    }

    private Geometry BuildCurveGeometry(Rect plot, Point p0, Point p3)
    {
        StreamGeometry geom = new();
        using (StreamGeometryContext ctx = geom.Open())
        {
            if (InterpolationMode == InterpolationMode.Hold)
            {
                Point corner = ToPixel(plot, 1.0, 0.0);
                ctx.BeginFigure(p0, isFilled: false, isClosed: false);
                ctx.LineTo(corner, isStroked: true, isSmoothJoin: false);
                ctx.LineTo(p3, isStroked: true, isSmoothJoin: false);
            }
            else if (InterpolationMode == InterpolationMode.Linear)
            {
                ctx.BeginFigure(p0, isFilled: false, isClosed: false);
                ctx.LineTo(p3, isStroked: true, isSmoothJoin: false);
            }
            else
            {
                EasingDefinition def = EasingDefinition.Custom(X1, Y1, X2, Y2);
                (double T, double Value)[] samples = AnimationEvaluator.SampleBezierCurve(def, CurveSamples);
                ctx.BeginFigure(ToPixel(plot, samples[0].T, samples[0].Value), isFilled: false, isClosed: false);
                for (int i = 1; i < samples.Length; i++)
                {
                    ctx.LineTo(ToPixel(plot, samples[i].T, samples[i].Value), isStroked: true, isSmoothJoin: true);
                }
            }
        }

        geom.Freeze();
        return geom;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        if (IsReadOnly || InterpolationMode != InterpolationMode.CubicBezier)
        {
            return;
        }

        Point pos = e.GetPosition(this);
        int hit = HitTestHandle(pos);
        if (hit == 0)
        {
            return;
        }

        _draggingHandle = hit;
        CaptureMouse();
        UpdateHandleFromPoint(pos);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        Point pos = e.GetPosition(this);
        if (_draggingHandle != 0)
        {
            UpdateHandleFromPoint(pos);
            e.Handled = true;
            return;
        }

        if (IsReadOnly || InterpolationMode != InterpolationMode.CubicBezier)
        {
            if (_hoveredHandle != 0)
            {
                _hoveredHandle = 0;
                Cursor = Cursors.Arrow;
                InvalidateVisual();
            }

            return;
        }

        int hit = HitTestHandle(pos);
        if (hit != _hoveredHandle)
        {
            _hoveredHandle = hit;
            Cursor = hit != 0 ? Cursors.Hand : Cursors.Arrow;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        if (_draggingHandle == 0)
        {
            return;
        }

        _draggingHandle = 0;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        InvalidateVisual();
        RaiseEvent(new RoutedEventArgs(CurveCommittedEvent, this));
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);

        if (_draggingHandle == 0 && _hoveredHandle != 0)
        {
            _hoveredHandle = 0;
            Cursor = Cursors.Arrow;
            InvalidateVisual();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_draggingHandle != 0)
        {
            _draggingHandle = 0;
            InvalidateVisual();
        }
    }

    private void UpdateHandleFromPoint(Point pt)
    {
        Rect plot = GetPlotRect(ActualWidth, ActualHeight);
        if (plot.Width <= 1 || plot.Height <= 1)
        {
            return;
        }

        double rawX = Math.Clamp((pt.X - plot.Left) / plot.Width, 0.0, 1.0);
        double rawY = Math.Clamp(1.0 - (pt.Y - plot.Top) / plot.Height, -2.0, 3.0);

        double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 0.05 : 0.01;
        double snappedX = Math.Clamp(Math.Round(rawX / step) * step, 0.0, 1.0);
        double snappedY = Math.Clamp(Math.Round(rawY / step) * step, -2.0, 3.0);

        if (_draggingHandle == 1)
        {
            SetCurrentValue(X1Property, snappedX);
            SetCurrentValue(Y1Property, snappedY);
        }
        else if (_draggingHandle == 2)
        {
            SetCurrentValue(X2Property, snappedX);
            SetCurrentValue(Y2Property, snappedY);
        }

        InvalidateVisual();
    }

    private int HitTestHandle(Point pt)
    {
        Rect plot = GetPlotRect(ActualWidth, ActualHeight);
        Point p1 = ToPixel(plot, X1, Y1);
        Point p2 = ToPixel(plot, X2, Y2);

        double d1 = (pt - p1).Length;
        double d2 = (pt - p2).Length;

        if (d1 <= HandleHitRadius && d1 <= d2)
        {
            return 1;
        }

        if (d2 <= HandleHitRadius)
        {
            return 2;
        }

        return 0;
    }

    private static Rect GetPlotRect(double width, double height)
    {
        double w = Math.Max(1.0, width - 2.0 * PadX);
        double h = Math.Max(1.0, height - 2.0 * PadY);
        return new Rect(PadX, PadY, w, h);
    }

    private static Point ToPixel(Rect plot, double normX, double normY) => new(
        plot.Left + normX * plot.Width,
        plot.Top + (1.0 - normY) * plot.Height);

    private static void DrawHandle(
        DrawingContext dc,
        Point center,
        Brush coreWhiteBrush,
        Brush ringBrush,
        Brush glowBrush,
        bool highlighted)
    {
        double r = highlighted ? HandleRadius + 1.1 : HandleRadius;

        // Soft outer luminous halo
        Brush halo = WithAlpha(glowBrush, highlighted ? 0.45 : 0.30);
        dc.DrawEllipse(halo, null, center, r + (highlighted ? 4.4 : 3.2), r + (highlighted ? 4.4 : 3.2));

        // Crisp white-core, purple-ring handle
        Pen ringPen = new(ringBrush, highlighted ? 2.2 : 1.8);
        ringPen.Freeze();
        dc.DrawEllipse(coreWhiteBrush, ringPen, center, r, r);
    }

    private static Pen CreateCurvePen(Brush brush, double thickness)
    {
        Pen pen = new(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    private static Brush WithAlpha(Brush source, double opacity)
    {
        if (source is SolidColorBrush scb)
        {
            Color c = scb.Color;
            byte a = (byte)Math.Clamp(Math.Round(c.A * opacity), 0, 255);
            SolidColorBrush b = new(Color.FromArgb(a, c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        Brush clone = source.Clone();
        clone.Opacity = Math.Clamp(opacity, 0.0, 1.0);
        if (clone.CanFreeze)
        {
            clone.Freeze();
        }

        return clone;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }

    private Brush ResolveBrush(string key, Brush fallback) =>
        TryFindResource(key) as Brush ?? fallback;

    private static object CoerceX(DependencyObject d, object baseValue) =>
        baseValue is double v && double.IsFinite(v) ? Math.Clamp(v, 0.0, 1.0) : 0.0;

    private static object CoerceY(DependencyObject d, object baseValue) =>
        baseValue is double v && double.IsFinite(v) ? Math.Clamp(v, -2.0, 3.0) : 0.0;
}
