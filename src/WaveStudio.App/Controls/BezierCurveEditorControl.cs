using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WaveStudio.Core.Animation;

namespace WaveStudio.App.Controls;

/// <summary>
/// Native WPF Cubic Bezier easing curve editor with draggable P1/P2 control handles.
/// Zero third-party dependencies; supports runtime Dark/Light theme switching via DynamicResource tokens.
/// </summary>
public sealed class BezierCurveEditorControl : FrameworkElement
{
    private const double PadX = 12.0;
    private const double PadY = 16.0;
    private const double HandleRadius = 4.5;
    private const double HandleHitRadius = 11.0;
    private const int CurveSamples = 48;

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

    public static readonly RoutedEvent CurveCommittedEvent = EventManager.RegisterRoutedEvent(
        nameof(CurveCommitted),
        RoutingStrategy.Bubble,
        typeof(RoutedEventHandler),
        typeof(BezierCurveEditorControl));

    public BezierCurveEditorControl()
    {
        SnapsToDevicePixels = true;
        ClipToBounds = true;
        MinHeight = 76;

        SetResourceReference(SurfaceBrushProperty, "Surface.Input");
        SetResourceReference(BorderBrushProperty, "Border.Subtle");
        SetResourceReference(CurveBrushProperty, "Keyframe.CurveStroke");
        SetResourceReference(HandleBrushProperty, "Keyframe.CurveHandle");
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
        Brush gridBrush = ResolveBrush("Border.Default", Brushes.Gray);
        Brush textMutedBrush = ResolveBrush("Text.Muted", Brushes.Gray);
        Brush curveBrush = ResolveBrush("Keyframe.CurveStroke", Brushes.DeepSkyBlue);
        Brush handleBrush = ResolveBrush("Keyframe.CurveHandle", Brushes.Orange);
        Brush holdBrush = ResolveBrush("Keyframe.Hold", Brushes.MediumPurple);
        Brush onAccentBrush = ResolveBrush("Text.OnAccent", Brushes.White);

        // Background card
        var cardPen = new Pen(borderBrush, 1.0);
        dc.DrawRoundedRectangle(bgBrush, cardPen, new Rect(0.5, 0.5, w - 1.0, h - 1.0), 4.0, 4.0);

        Rect plot = GetPlotRect(w, h);
        if (plot.Width <= 2 || plot.Height <= 2)
        {
            return;
        }

        // Subtle 4x4 grid inside [0,1]x[0,1]
        var gridPen = new Pen(borderBrush, 1.0);
        for (int i = 0; i <= 4; i++)
        {
            double frac = i / 4.0;
            double gx = Math.Round(plot.Left + frac * plot.Width) + 0.5;
            double gy = Math.Round(plot.Top + frac * plot.Height) + 0.5;
            dc.DrawLine(gridPen, new Point(gx, plot.Top), new Point(gx, plot.Bottom));
            dc.DrawLine(gridPen, new Point(plot.Left, gy), new Point(plot.Right, gy));
        }

        // Diagonal linear reference line (0,0) -> (1,1)
        Point p0 = ToPixel(plot, 0.0, 0.0);
        Point p3 = ToPixel(plot, 1.0, 1.0);
        var diagPen = new Pen(gridBrush, 1.0) { DashStyle = DashStyles.Dash };
        dc.DrawLine(diagPen, p0, p3);

        // Curve rendering
        Brush activeCurveBrush = InterpolationMode == InterpolationMode.Hold ? holdBrush : curveBrush;
        if (IsReadOnly && InterpolationMode == InterpolationMode.CubicBezier)
        {
            activeCurveBrush = textMutedBrush;
        }

        var curvePen = new Pen(activeCurveBrush, 2.0)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };

        if (InterpolationMode == InterpolationMode.Hold)
        {
            var holdGeom = new StreamGeometry();
            using (StreamGeometryContext ctx = holdGeom.Open())
            {
                Point corner = ToPixel(plot, 1.0, 0.0);
                ctx.BeginFigure(p0, isFilled: false, isClosed: false);
                ctx.LineTo(corner, isStroked: true, isSmoothJoin: false);
                ctx.LineTo(p3, isStroked: true, isSmoothJoin: false);
            }
            holdGeom.Freeze();
            dc.DrawGeometry(null, curvePen, holdGeom);
        }
        else if (InterpolationMode == InterpolationMode.Linear)
        {
            dc.DrawLine(curvePen, p0, p3);
        }
        else
        {
            EasingDefinition def = EasingDefinition.Custom(X1, Y1, X2, Y2);
            (double T, double Value)[] samples = AnimationEvaluator.SampleBezierCurve(def, CurveSamples);

            var curveGeom = new StreamGeometry();
            using (StreamGeometryContext ctx = curveGeom.Open())
            {
                ctx.BeginFigure(ToPixel(plot, samples[0].T, samples[0].Value), isFilled: false, isClosed: false);
                for (int i = 1; i < samples.Length; i++)
                {
                    ctx.LineTo(ToPixel(plot, samples[i].T, samples[i].Value), isStroked: true, isSmoothJoin: true);
                }
            }
            curveGeom.Freeze();
            dc.DrawGeometry(null, curvePen, curveGeom);
        }

        // Fixed endpoints P0 & P3
        dc.DrawEllipse(textMutedBrush, null, p0, 2.5, 2.5);
        dc.DrawEllipse(textMutedBrush, null, p3, 2.5, 2.5);

        // Draggable tangent handles P1 & P2 (only when editable CubicBezier)
        if (!IsReadOnly && InterpolationMode == InterpolationMode.CubicBezier)
        {
            Point p1 = ToPixel(plot, X1, Y1);
            Point p2 = ToPixel(plot, X2, Y2);

            var tangentPen = new Pen(handleBrush, 1.0) { DashStyle = new DashStyle([3, 2], 0) };
            dc.DrawLine(tangentPen, p0, p1);
            dc.DrawLine(tangentPen, p3, p2);

            DrawHandle(dc, p1, handleBrush, onAccentBrush, _draggingHandle == 1 || _hoveredHandle == 1);
            DrawHandle(dc, p2, handleBrush, onAccentBrush, _draggingHandle == 2 || _hoveredHandle == 2);
        }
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

    private static void DrawHandle(DrawingContext dc, Point center, Brush fill, Brush stroke, bool highlighted)
    {
        double r = highlighted ? HandleRadius + 1.2 : HandleRadius;
        var pen = new Pen(stroke, highlighted ? 1.5 : 1.0);
        dc.DrawEllipse(fill, pen, center, r, r);
    }

    private Brush ResolveBrush(string key, Brush fallback) =>
        TryFindResource(key) as Brush ?? fallback;

    private static object CoerceX(DependencyObject d, object baseValue) =>
        baseValue is double v && double.IsFinite(v) ? Math.Clamp(v, 0.0, 1.0) : 0.0;

    private static object CoerceY(DependencyObject d, object baseValue) =>
        baseValue is double v && double.IsFinite(v) ? Math.Clamp(v, -2.0, 3.0) : 0.0;
}
