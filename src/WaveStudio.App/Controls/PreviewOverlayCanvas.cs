using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WaveStudio.App.Controls;

public sealed record PreviewTransformEventArgs(
    double NormalizedX,
    double NormalizedY,
    double NormalizedScale,
    double? NormalizedRotationDeg = null,
    double? NormalizedScaleY = null);

/// <summary>
/// Zero-airspace WPF overlay canvas layered directly above WriteableBitmapPreviewSurface.
/// Provides interactive rotated selection bounding box (1px white/violet frame), 8 crisp white
/// square handles (4 corners + 4 mid-edges), top-center rotation stem + circular handle (Shift snaps 15°),
/// body reposition drag with magnetic center snap crosshairs (X=0.5, Y=0.5),
/// 90% Action-Safe &amp; 80% Title-Safe dashed guides, Rule-of-Thirds guides,
/// missing-media warning banner with clickable Relink action, and Effect target scope badge.
/// </summary>
public sealed class PreviewOverlayCanvas : Canvas
{
    private const double HandleSizePx = 8.0;
    private const double HandleHitPaddingPx = 4.5;
    private const double RotationStemPx = 22.0;
    private const double RotationHandleRadiusPx = 4.5;
    private const double RotationHitRadiusPx = 10.0;
    private const double RotationSnapIncrementDeg = 15.0;
    private const double CenterSnapThreshold = 0.015;
    private const double MinScale = 0.05;
    private const double MaxScale = 5.0;
    private const double MinRotationDeg = -3600.0;
    private const double MaxRotationDeg = 3600.0;

    private static readonly SolidColorBrush FallbackAccentBrush = CreateFrozenBrush(Color.FromRgb(0x8B, 0x5C, 0xF6));
    private static readonly SolidColorBrush FallbackGlowBrush = CreateFrozenBrush(Color.FromRgb(0xC0, 0x84, 0xFC));
    private static readonly SolidColorBrush WhiteHandleFill = CreateFrozenBrush(Colors.White);
    private static readonly SolidColorBrush WhiteFrameBrush = CreateFrozenBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush FrameVioletHaloBrush = CreateFrozenBrush(Color.FromArgb(0x88, 0x8B, 0x5C, 0xF6));
    private static readonly SolidColorBrush HandleDropOutlineBrush = CreateFrozenBrush(Color.FromArgb(0x99, 0x0D, 0x0C, 0x12));
    private static readonly SolidColorBrush PillBackdropBrush = CreateFrozenBrush(Color.FromArgb(0xE6, 0x14, 0x12, 0x1B));
    private static readonly SolidColorBrush ActionSafeBrush = CreateFrozenBrush(Color.FromArgb(0xA8, 0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush TitleSafeBrush = CreateFrozenBrush(Color.FromArgb(0xB8, 0xE9, 0xD5, 0xFF));
    private static readonly SolidColorBrush SafeLabelBgBrush = CreateFrozenBrush(Color.FromArgb(0x99, 0x0D, 0x0C, 0x12));
    private static readonly SolidColorBrush GuideLineBrush = CreateFrozenBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF));

    private static readonly DependencyProperty ThemeSentinelProperty = DependencyProperty.Register(
        "ThemeSentinel", typeof(Brush), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HasSelectionProperty = DependencyProperty.Register(
        nameof(HasSelection), typeof(bool), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectionLabelProperty = DependencyProperty.Register(
        nameof(SelectionLabel), typeof(string), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty NormalizedXProperty = DependencyProperty.Register(
        nameof(NormalizedX), typeof(double), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty NormalizedYProperty = DependencyProperty.Register(
        nameof(NormalizedY), typeof(double), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty NormalizedScaleProperty = DependencyProperty.Register(
        nameof(NormalizedScale), typeof(double), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty NormalizedScaleYProperty = DependencyProperty.Register(
        nameof(NormalizedScaleY), typeof(double), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LinkScaleXYProperty = DependencyProperty.Register(
        nameof(LinkScaleXY), typeof(bool), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(true));

    public static readonly DependencyProperty NormalizedRotationDegProperty = DependencyProperty.Register(
        nameof(NormalizedRotationDeg), typeof(double), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(
            0.0,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender,
            null,
            CoerceRotationDeg));

    public static readonly DependencyProperty BaseNormalizedWidthProperty = DependencyProperty.Register(
        nameof(BaseNormalizedWidth), typeof(double), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BaseNormalizedHeightProperty = DependencyProperty.Register(
        nameof(BaseNormalizedHeight), typeof(double), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsSelectionLockedProperty = DependencyProperty.Register(
        nameof(IsSelectionLocked), typeof(bool), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HasMissingMediaProperty = DependencyProperty.Register(
        nameof(HasMissingMedia), typeof(bool), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(false, OnOverlayBannerPropertyChanged));

    public static readonly DependencyProperty MissingMediaMessageProperty = DependencyProperty.Register(
        nameof(MissingMediaMessage), typeof(string), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata("Missing media asset detected on timeline.", OnOverlayBannerPropertyChanged));

    public static readonly DependencyProperty RelinkCommandProperty = DependencyProperty.Register(
        nameof(RelinkCommand), typeof(ICommand), typeof(PreviewOverlayCanvas),
        new PropertyMetadata(null, OnOverlayBannerPropertyChanged));

    public static readonly DependencyProperty EffectTargetBadgeTextProperty = DependencyProperty.Register(
        nameof(EffectTargetBadgeText), typeof(string), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowGuidesProperty = DependencyProperty.Register(
        nameof(ShowGuides), typeof(bool), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowSafeAreaProperty = DependencyProperty.Register(
        nameof(ShowSafeArea), typeof(bool), typeof(PreviewOverlayCanvas),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    private enum DragHandle
    {
        None,
        Body,
        TopLeft,
        TopCenter,
        TopRight,
        MiddleRight,
        BottomRight,
        BottomCenter,
        BottomLeft,
        MiddleLeft,
        Rotate
    }

    private readonly Border _missingMediaBanner;
    private readonly TextBlock _missingMediaText;
    private readonly Button _relinkButton;

    private DragHandle _activeDrag = DragHandle.None;
    private DragHandle _hoveredHandle = DragHandle.None;
    private Point _dragStartPoint;
    private double _dragStartX;
    private double _dragStartY;
    private double _dragStartScale;
    private double _dragStartScaleY;
    private double _dragStartRotationDeg;
    private double _dragStartCenterDist;
    private double _dragStartAxisDist;
    private double _lastPointerAngleDeg;
    private double _accumulatedRotationDeltaDeg;
    private bool _snappedCenterX;
    private bool _snappedCenterY;
    private bool _isShiftSnappingRotation;

    public PreviewOverlayCanvas()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        SnapsToDevicePixels = true;
        SetResourceReference(ThemeSentinelProperty, "Surface.Panel");

        _missingMediaText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 10, 0)
        };
        _missingMediaText.SetResourceReference(StyleProperty, "Type.Label");
        _missingMediaText.SetResourceReference(TextBlock.ForegroundProperty, "Status.Warning");

        _relinkButton = new Button
        {
            Content = "Relink Media...",
            Height = 24,
            MinHeight = 24,
            Padding = new Thickness(8, 0, 8, 0)
        };
        _relinkButton.SetResourceReference(StyleProperty, "Button.Secondary");

        DockPanel bannerRow = new() { LastChildFill = true };
        DockPanel.SetDock(_relinkButton, Dock.Right);
        bannerRow.Children.Add(_relinkButton);
        bannerRow.Children.Add(_missingMediaText);

        _missingMediaBanner = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 6, 8, 6),
            Visibility = Visibility.Collapsed,
            Child = bannerRow
        };
        _missingMediaBanner.SetResourceReference(Border.BackgroundProperty, "Status.WarningSubtle");
        _missingMediaBanner.SetResourceReference(Border.BorderBrushProperty, "Status.Warning");

        SetLeft(_missingMediaBanner, 10);
        SetTop(_missingMediaBanner, 10);
        Children.Add(_missingMediaBanner);

        SizeChanged += (_, _) => UpdateBannerLayout();
        UpdateBannerVisuals();
    }

    public bool HasSelection
    {
        get => (bool)GetValue(HasSelectionProperty);
        set => SetValue(HasSelectionProperty, value);
    }

    public string SelectionLabel
    {
        get => (string)GetValue(SelectionLabelProperty);
        set => SetValue(SelectionLabelProperty, value);
    }

    public double NormalizedX
    {
        get => (double)GetValue(NormalizedXProperty);
        set => SetValue(NormalizedXProperty, value);
    }

    public double NormalizedY
    {
        get => (double)GetValue(NormalizedYProperty);
        set => SetValue(NormalizedYProperty, value);
    }

    public double NormalizedScale
    {
        get => (double)GetValue(NormalizedScaleProperty);
        set => SetValue(NormalizedScaleProperty, value);
    }

    public double NormalizedScaleY
    {
        get => (double)GetValue(NormalizedScaleYProperty);
        set => SetValue(NormalizedScaleYProperty, value);
    }

    public bool LinkScaleXY
    {
        get => (bool)GetValue(LinkScaleXYProperty);
        set => SetValue(LinkScaleXYProperty, value);
    }

    public double NormalizedRotationDeg
    {
        get => (double)GetValue(NormalizedRotationDegProperty);
        set => SetValue(NormalizedRotationDegProperty, value);
    }

    public double BaseNormalizedWidth
    {
        get => (double)GetValue(BaseNormalizedWidthProperty);
        set => SetValue(BaseNormalizedWidthProperty, value);
    }

    public double BaseNormalizedHeight
    {
        get => (double)GetValue(BaseNormalizedHeightProperty);
        set => SetValue(BaseNormalizedHeightProperty, value);
    }

    public bool IsSelectionLocked
    {
        get => (bool)GetValue(IsSelectionLockedProperty);
        set => SetValue(IsSelectionLockedProperty, value);
    }

    public bool HasMissingMedia
    {
        get => (bool)GetValue(HasMissingMediaProperty);
        set => SetValue(HasMissingMediaProperty, value);
    }

    public string MissingMediaMessage
    {
        get => (string)GetValue(MissingMediaMessageProperty);
        set => SetValue(MissingMediaMessageProperty, value);
    }

    public ICommand? RelinkCommand
    {
        get => (ICommand?)GetValue(RelinkCommandProperty);
        set => SetValue(RelinkCommandProperty, value);
    }

    public string? EffectTargetBadgeText
    {
        get => (string?)GetValue(EffectTargetBadgeTextProperty);
        set => SetValue(EffectTargetBadgeTextProperty, value);
    }

    public bool ShowGuides
    {
        get => (bool)GetValue(ShowGuidesProperty);
        set => SetValue(ShowGuidesProperty, value);
    }

    public bool ShowSafeArea
    {
        get => (bool)GetValue(ShowSafeAreaProperty);
        set => SetValue(ShowSafeAreaProperty, value);
    }

    public event EventHandler<Point>? CanvasClickRequested;
    public event EventHandler<PreviewTransformEventArgs>? TransformPreviewChanged;
    public event EventHandler<PreviewTransformEventArgs>? TransformCommitted;

    private readonly record struct SelectionGeometry(
        Point Center,
        double HalfWidth,
        double HalfHeight,
        double RotationDeg,
        double Cos,
        double Sin,
        Point TopLeft,
        Point TopCenter,
        Point TopRight,
        Point MiddleRight,
        Point BottomRight,
        Point BottomCenter,
        Point BottomLeft,
        Point MiddleLeft,
        Point RotationHandle)
    {
        public bool IsValid => HalfWidth > 0 && HalfHeight > 0;

        public Point LocalToWorld(double lx, double ly) => new(
            Center.X + (lx * Cos) - (ly * Sin),
            Center.Y + (lx * Sin) + (ly * Cos));

        public Point WorldToLocal(Point world)
        {
            double dx = world.X - Center.X;
            double dy = world.Y - Center.Y;
            return new Point(
                (dx * Cos) + (dy * Sin),
                (-dx * Sin) + (dy * Cos));
        }
    }

    private SelectionGeometry ComputeSelectionGeometry()
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0)
        {
            return default;
        }

        double scaleX = Math.Clamp(NormalizedScale, MinScale, MaxScale);
        double scaleY = Math.Clamp(NormalizedScaleY > 0 ? NormalizedScaleY : scaleX, MinScale, MaxScale);
        double boxW = Math.Max(20.0, w * Math.Clamp(BaseNormalizedWidth, 0.05, 1.0) * scaleX);
        double boxH = Math.Max(20.0, h * Math.Clamp(BaseNormalizedHeight, 0.05, 1.0) * scaleY);
        double hw = boxW * 0.5;
        double hh = boxH * 0.5;
        Point center = new(NormalizedX * w, NormalizedY * h);
        double rotDeg = double.IsFinite(NormalizedRotationDeg) ? NormalizedRotationDeg : 0.0;
        double rad = rotDeg * (Math.PI / 180.0);
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);

        Point ToWorld(double lx, double ly) => new(
            center.X + (lx * cos) - (ly * sin),
            center.Y + (lx * sin) + (ly * cos));

        Point topCenter = ToWorld(0.0, -hh);
        Point outerRotHandle = ToWorld(0.0, -(hh + RotationStemPx));
        Point rotHandle = IsInsideCanvasMargin(outerRotHandle, w, h, 6.0)
            ? outerRotHandle
            : ToWorld(0.0, -(hh - RotationStemPx));

        return new SelectionGeometry(
            Center: center,
            HalfWidth: hw,
            HalfHeight: hh,
            RotationDeg: rotDeg,
            Cos: cos,
            Sin: sin,
            TopLeft: ToWorld(-hw, -hh),
            TopCenter: topCenter,
            TopRight: ToWorld(hw, -hh),
            MiddleRight: ToWorld(hw, 0.0),
            BottomRight: ToWorld(hw, hh),
            BottomCenter: ToWorld(0.0, hh),
            BottomLeft: ToWorld(-hw, hh),
            MiddleLeft: ToWorld(-hw, 0.0),
            RotationHandle: rotHandle);
    }

    private static bool IsInsideCanvasMargin(Point p, double w, double h, double margin) =>
        p.X >= margin && p.X <= w - margin && p.Y >= margin && p.Y <= h - margin;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        Brush accentBrush = ResolveBrush("Accent.Primary", FallbackAccentBrush);
        Brush glowBrush = ResolveBrush("Accent.Glow", FallbackGlowBrush);
        Brush textPrimary = ResolveBrush("Text.Primary", WhiteHandleFill);
        Brush textOnAccent = ResolveBrush("Text.OnAccent", WhiteHandleFill);
        Brush panelElevated = ResolveBrush("Surface.PanelElevated", PillBackdropBrush);
        Brush borderDefault = ResolveBrush("Border.Default", FrameVioletHaloBrush);
        Brush effectHighlight = ResolveBrush("Timeline.EffectTargetHighlight", FallbackGlowBrush);

        FontFamily monoFont = TryFindResource("Font.Mono") as FontFamily ?? new FontFamily("Cascadia Mono, Consolas");
        Typeface monoFace = new(monoFont, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // 0a. Optional Rule-of-Thirds + Center Crosshair Guides
        if (ShowGuides)
        {
            Pen thirdsPen = new(GuideLineBrush, 1.0);
            thirdsPen.Freeze();

            double x1 = Math.Floor(width / 3.0) + 0.5;
            double x2 = Math.Floor(width * 2.0 / 3.0) + 0.5;
            double y1 = Math.Floor(height / 3.0) + 0.5;
            double y2 = Math.Floor(height * 2.0 / 3.0) + 0.5;
            dc.DrawLine(thirdsPen, new Point(x1, 0), new Point(x1, height));
            dc.DrawLine(thirdsPen, new Point(x2, 0), new Point(x2, height));
            dc.DrawLine(thirdsPen, new Point(0, y1), new Point(width, y1));
            dc.DrawLine(thirdsPen, new Point(0, y2), new Point(width, y2));

            // Center crosshair ticks
            double cx = Math.Floor(width * 0.5) + 0.5;
            double cy = Math.Floor(height * 0.5) + 0.5;
            dc.DrawLine(thirdsPen, new Point(cx - 10, cy), new Point(cx + 10, cy));
            dc.DrawLine(thirdsPen, new Point(cx, cy - 10), new Point(cx, cy + 10));
        }

        // 0b. Dedicated 90% Action-Safe & 80% Title-Safe dashed guides
        if (ShowSafeArea)
        {
            DrawSafeAreaGuides(dc, width, height, monoFace, dpi);
        }

        // 1. Center snap crosshairs (visible ONLY while actively dragging body)
        if (_activeDrag == DragHandle.Body)
        {
            Pen snapPen = new(accentBrush, 1.0) { DashStyle = DashStyles.Dash };
            snapPen.Freeze();

            if (_snappedCenterX)
            {
                double cx = Math.Floor(width * 0.5) + 0.5;
                dc.DrawLine(snapPen, new Point(cx, 0), new Point(cx, height));
            }

            if (_snappedCenterY)
            {
                double cy = Math.Floor(height * 0.5) + 0.5;
                dc.DrawLine(snapPen, new Point(0, cy), new Point(width, cy));
            }
        }

        // 2. Rotated selection bounding box + 8 white square handles + top-center rotation stem & circle
        if (HasSelection)
        {
            SelectionGeometry geom = ComputeSelectionGeometry();
            if (geom.IsValid)
            {
                DrawSelectionOverlay(dc, geom, width, height, accentBrush, glowBrush, textOnAccent, monoFace, dpi);
            }
        }

        // 3. Subtle Effect target indicator badge (when an Effect clip is selected/active)
        if (!string.IsNullOrWhiteSpace(EffectTargetBadgeText))
        {
            FormattedText fxFt = new(
                EffectTargetBadgeText,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                monoFace,
                10.5,
                textPrimary,
                dpi);
            double badgeTop = HasMissingMedia ? 52.0 : 10.0;
            Rect badgeRect = new(10, badgeTop, fxFt.Width + 20, fxFt.Height + 8);
            Pen badgeBorder = new(borderDefault, 1.0);
            badgeBorder.Freeze();
            dc.DrawRoundedRectangle(panelElevated, badgeBorder, badgeRect, 4, 4);
            dc.DrawRectangle(effectHighlight, null, new Rect(badgeRect.Left, badgeRect.Top, 3, badgeRect.Height));
            dc.DrawText(fxFt, new Point(badgeRect.Left + 10, badgeRect.Top + 4));
        }
    }

    private static void DrawSafeAreaGuides(
        DrawingContext dc,
        double width,
        double height,
        Typeface monoFace,
        double dpi)
    {
        // 90% Action-Safe (5% margin)
        double ax = Math.Floor(width * 0.05) + 0.5;
        double ay = Math.Floor(height * 0.05) + 0.5;
        double aw = Math.Max(0, Math.Floor(width * 0.90));
        double ah = Math.Max(0, Math.Floor(height * 0.90));

        Pen actionPen = new(ActionSafeBrush, 1.0) { DashStyle = new DashStyle([5, 4], 0) };
        actionPen.Freeze();
        dc.DrawRectangle(null, actionPen, new Rect(ax, ay, aw, ah));

        // 80% Title-Safe (10% margin)
        double tx = Math.Floor(width * 0.10) + 0.5;
        double ty = Math.Floor(height * 0.10) + 0.5;
        double tw = Math.Max(0, Math.Floor(width * 0.80));
        double th = Math.Max(0, Math.Floor(height * 0.80));

        Pen titlePen = new(TitleSafeBrush, 1.0) { DashStyle = new DashStyle([3, 3], 0) };
        titlePen.Freeze();
        dc.DrawRectangle(null, titlePen, new Rect(tx, ty, tw, th));

        // Subtle center reticle
        double cx = Math.Floor(width * 0.5) + 0.5;
        double cy = Math.Floor(height * 0.5) + 0.5;
        Pen reticlePen = new(TitleSafeBrush, 1.0);
        reticlePen.Freeze();
        dc.DrawLine(reticlePen, new Point(cx - 8, cy), new Point(cx + 8, cy));
        dc.DrawLine(reticlePen, new Point(cx, cy - 8), new Point(cx, cy + 8));

        if (width >= 260 && height >= 140)
        {
            DrawSafeTag(dc, "ACTION 90%", new Point(ax + 4, ay + 3), ActionSafeBrush, monoFace, dpi);
            DrawSafeTag(dc, "TITLE 80%", new Point(tx + 4, ty + 3), TitleSafeBrush, monoFace, dpi);
        }
    }

    private static void DrawSafeTag(
        DrawingContext dc,
        string text,
        Point origin,
        Brush foreground,
        Typeface monoFace,
        double dpi)
    {
        FormattedText ft = new(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            monoFace,
            8.5,
            foreground,
            dpi);
        Rect bg = new(origin.X - 2, origin.Y - 1, ft.Width + 6, ft.Height + 2);
        dc.DrawRoundedRectangle(SafeLabelBgBrush, null, bg, 2, 2);
        dc.DrawText(ft, new Point(origin.X + 1, origin.Y));
    }

    private void DrawSelectionOverlay(
        DrawingContext dc,
        SelectionGeometry geom,
        double width,
        double height,
        Brush accentBrush,
        Brush glowBrush,
        Brush textOnAccent,
        Typeface monoFace,
        double dpi)
    {
        // Build rotated rectangle path
        StreamGeometry boxGeometry = new();
        using (StreamGeometryContext ctx = boxGeometry.Open())
        {
            ctx.BeginFigure(geom.TopLeft, isFilled: false, isClosed: true);
            ctx.LineTo(geom.TopRight, isStroked: true, isSmoothJoin: false);
            ctx.LineTo(geom.BottomRight, isStroked: true, isSmoothJoin: false);
            ctx.LineTo(geom.BottomLeft, isStroked: true, isSmoothJoin: false);
        }
        boxGeometry.Freeze();

        // Subtle violet outer halo + crisp 1px white/violet bounding frame
        Pen haloPen = new(FrameVioletHaloBrush, 2.2) { LineJoin = PenLineJoin.Miter };
        haloPen.Freeze();
        Pen framePen = new(WhiteFrameBrush, 1.0) { LineJoin = PenLineJoin.Miter };
        framePen.Freeze();

        dc.DrawGeometry(null, haloPen, boxGeometry);
        dc.DrawGeometry(null, framePen, boxGeometry);

        if (!IsSelectionLocked)
        {
            // Rotation stem + circular handle above top-center
            bool rotHighlighted = _activeDrag == DragHandle.Rotate || _hoveredHandle == DragHandle.Rotate;
            Pen stemHaloPen = new(FrameVioletHaloBrush, 2.5);
            stemHaloPen.Freeze();
            Pen stemPen = new(rotHighlighted ? glowBrush : WhiteFrameBrush, 1.25);
            stemPen.Freeze();
            dc.DrawLine(stemHaloPen, geom.TopCenter, geom.RotationHandle);
            dc.DrawLine(stemPen, geom.TopCenter, geom.RotationHandle);

            double rotR = rotHighlighted ? RotationHandleRadiusPx + 1.0 : RotationHandleRadiusPx;
            if (rotHighlighted)
            {
                dc.DrawEllipse(FrameVioletHaloBrush, null, geom.RotationHandle, rotR + 3.5, rotR + 3.5);
            }

            Pen rotHandlePen = new(accentBrush, 1.5);
            rotHandlePen.Freeze();
            dc.DrawEllipse(rotHighlighted ? glowBrush : WhiteHandleFill, rotHandlePen, geom.RotationHandle, rotR, rotR);

            // 8 crisp white square handles (4 corners + 4 mid-edges), rotated with the selection frame
            Pen handleBorderPen = new(accentBrush, 1.0);
            handleBorderPen.Freeze();
            Pen handleHaloPen = new(HandleDropOutlineBrush, 2.0);
            handleHaloPen.Freeze();

            dc.PushTransform(new RotateTransform(geom.RotationDeg, geom.Center.X, geom.Center.Y));
            double cx = geom.Center.X;
            double cy = geom.Center.Y;
            double hw = geom.HalfWidth;
            double hh = geom.HalfHeight;

            DrawSquareHandle(dc, cx - hw, cy - hh, _hoveredHandle == DragHandle.TopLeft || _activeDrag == DragHandle.TopLeft, handleHaloPen, handleBorderPen, glowBrush);
            DrawSquareHandle(dc, cx, cy - hh, _hoveredHandle == DragHandle.TopCenter || _activeDrag == DragHandle.TopCenter, handleHaloPen, handleBorderPen, glowBrush);
            DrawSquareHandle(dc, cx + hw, cy - hh, _hoveredHandle == DragHandle.TopRight || _activeDrag == DragHandle.TopRight, handleHaloPen, handleBorderPen, glowBrush);
            DrawSquareHandle(dc, cx + hw, cy, _hoveredHandle == DragHandle.MiddleRight || _activeDrag == DragHandle.MiddleRight, handleHaloPen, handleBorderPen, glowBrush);
            DrawSquareHandle(dc, cx + hw, cy + hh, _hoveredHandle == DragHandle.BottomRight || _activeDrag == DragHandle.BottomRight, handleHaloPen, handleBorderPen, glowBrush);
            DrawSquareHandle(dc, cx, cy + hh, _hoveredHandle == DragHandle.BottomCenter || _activeDrag == DragHandle.BottomCenter, handleHaloPen, handleBorderPen, glowBrush);
            DrawSquareHandle(dc, cx - hw, cy + hh, _hoveredHandle == DragHandle.BottomLeft || _activeDrag == DragHandle.BottomLeft, handleHaloPen, handleBorderPen, glowBrush);
            DrawSquareHandle(dc, cx - hw, cy, _hoveredHandle == DragHandle.MiddleLeft || _activeDrag == DragHandle.MiddleLeft, handleHaloPen, handleBorderPen, glowBrush);
            dc.Pop();
        }

        // Live rotation angle readout badge while rotating
        if (_activeDrag == DragHandle.Rotate)
        {
            string angleText = _isShiftSnappingRotation
                ? $"{NormalizedRotationDeg:0.0}\u00B0  SNAP 15\u00B0"
                : $"{NormalizedRotationDeg:0.0}\u00B0";
            FormattedText angleFt = new(
                angleText,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                monoFace,
                10.5,
                textOnAccent,
                dpi);
            double pillW = angleFt.Width + 14;
            double pillH = angleFt.Height + 6;
            double pillX = Math.Clamp(geom.RotationHandle.X + 12, 6, Math.Max(6, width - pillW - 6));
            double pillY = Math.Clamp(geom.RotationHandle.Y - (pillH * 0.5), 6, Math.Max(6, height - pillH - 6));
            Rect angleRect = new(pillX, pillY, pillW, pillH);

            Pen badgePen = new(glowBrush, 1.0);
            badgePen.Freeze();
            dc.DrawRoundedRectangle(PillBackdropBrush, badgePen, angleRect, 4, 4);
            dc.DrawText(angleFt, new Point(angleRect.Left + 7, angleRect.Top + 3));

            // Faint pivot dot at rotation center
            dc.DrawEllipse(accentBrush, null, geom.Center, 3.0, 3.0);
            return;
        }

        // Compact selection coordinate pill while dragging or when SelectionLabel is set
        if (_activeDrag != DragHandle.None || !string.IsNullOrWhiteSpace(SelectionLabel))
        {
            string scaleLabel = Math.Abs(NormalizedScale - NormalizedScaleY) > 0.005
                ? $"{NormalizedScale * 100:F0}%x{NormalizedScaleY * 100:F0}%"
                : $"{NormalizedScale * 100:F0}%";
            string pillText = _activeDrag != DragHandle.None
                ? Math.Abs(NormalizedRotationDeg) > 0.05
                    ? $"X:{NormalizedX:F2} Y:{NormalizedY:F2}  {scaleLabel}  {NormalizedRotationDeg:0.0}\u00B0"
                    : $"X:{NormalizedX:F2} Y:{NormalizedY:F2}  {scaleLabel}"
                : SelectionLabel;

            FormattedText ft = new(
                pillText,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                monoFace,
                10.0,
                textOnAccent,
                dpi);

            double minY = Math.Min(Math.Min(geom.TopLeft.Y, geom.TopRight.Y), Math.Min(geom.BottomLeft.Y, geom.BottomRight.Y));
            double minX = Math.Min(Math.Min(geom.TopLeft.X, geom.TopRight.X), Math.Min(geom.BottomLeft.X, geom.BottomRight.X));
            double pillW = ft.Width + 10;
            double pillH = ft.Height + 4;
            double pillX = Math.Clamp(minX, 4, Math.Max(4, width - pillW - 4));
            double pillY = Math.Clamp(minY - pillH - 6, 4, Math.Max(4, height - pillH - 4));
            Rect pillRect = new(pillX, pillY, pillW, pillH);
            dc.DrawRoundedRectangle(accentBrush, null, pillRect, 3, 3);
            dc.DrawText(ft, new Point(pillRect.Left + 5, pillRect.Top + 2));
        }
    }

    private static void DrawSquareHandle(
        DrawingContext dc,
        double x,
        double y,
        bool highlighted,
        Pen haloPen,
        Pen borderPen,
        Brush highlightFill)
    {
        double size = highlighted ? HandleSizePx + 1.5 : HandleSizePx;
        Rect rect = new(x - (size * 0.5), y - (size * 0.5), size, size);
        dc.DrawRectangle(null, haloPen, rect);
        dc.DrawRectangle(highlighted ? highlightFill : WhiteHandleFill, borderPen, rect);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!HasSelection || IsSelectionLocked)
        {
            if (_hoveredHandle != DragHandle.None)
            {
                _hoveredHandle = DragHandle.None;
                InvalidateVisual();
            }

            Cursor = Cursors.Arrow;
            return;
        }

        Point pos = e.GetPosition(this);
        if (_activeDrag == DragHandle.None)
        {
            DragHandle hover = HitTestSelection(pos);
            if (hover != _hoveredHandle)
            {
                _hoveredHandle = hover;
                InvalidateVisual();
            }

            Cursor = ResolveCursorForHandle(hover, NormalizedRotationDeg);
            return;
        }

        double width = Math.Max(1.0, ActualWidth);
        double height = Math.Max(1.0, ActualHeight);

        if (_activeDrag == DragHandle.Body)
        {
            double nextX = Math.Clamp(_dragStartX + ((pos.X - _dragStartPoint.X) / width), -0.5, 1.5);
            double nextY = Math.Clamp(_dragStartY + ((pos.Y - _dragStartPoint.Y) / height), -0.5, 1.5);

            _snappedCenterX = Math.Abs(nextX - 0.5) <= CenterSnapThreshold;
            _snappedCenterY = Math.Abs(nextY - 0.5) <= CenterSnapThreshold;
            if (_snappedCenterX) nextX = 0.5;
            if (_snappedCenterY) nextY = 0.5;

            NormalizedX = Math.Round(nextX, 4);
            NormalizedY = Math.Round(nextY, 4);
        }
        else if (_activeDrag == DragHandle.Rotate)
        {
            Point center = new(_dragStartX * width, _dragStartY * height);
            double currentAngleDeg = Math.Atan2(pos.Y - center.Y, pos.X - center.X) * (180.0 / Math.PI);
            double stepDelta = NormalizeAngleDelta180(currentAngleDeg - _lastPointerAngleDeg);
            _lastPointerAngleDeg = currentAngleDeg;
            _accumulatedRotationDeltaDeg += stepDelta;

            double nextDeg = _dragStartRotationDeg + _accumulatedRotationDeltaDeg;
            _isShiftSnappingRotation = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (_isShiftSnappingRotation)
            {
                nextDeg = Math.Round(nextDeg / RotationSnapIncrementDeg) * RotationSnapIncrementDeg;
            }

            NormalizedRotationDeg = Math.Round(Math.Clamp(nextDeg, MinRotationDeg, MaxRotationDeg), 2);
        }
        else if (_activeDrag is DragHandle.TopCenter or DragHandle.BottomCenter)
        {
            Point center = new(_dragStartX * width, _dragStartY * height);
            double rad = _dragStartRotationDeg * (Math.PI / 180.0);
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            double dx = pos.X - center.X;
            double dy = pos.Y - center.Y;
            double localY = (-dx * sin) + (dy * cos);

            double currentAxisDist = Math.Max(4.0, Math.Abs(localY));
            double ratio = currentAxisDist / Math.Max(4.0, _dragStartAxisDist);
            NormalizedScaleY = Math.Round(Math.Clamp(_dragStartScaleY * ratio, MinScale, MaxScale), 4);
            if (LinkScaleXY)
            {
                NormalizedScale = Math.Round(Math.Clamp(_dragStartScale * ratio, MinScale, MaxScale), 4);
            }
        }
        else if (_activeDrag is DragHandle.MiddleLeft or DragHandle.MiddleRight)
        {
            Point center = new(_dragStartX * width, _dragStartY * height);
            double rad = _dragStartRotationDeg * (Math.PI / 180.0);
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            double dx = pos.X - center.X;
            double dy = pos.Y - center.Y;
            double localX = (dx * cos) + (dy * sin);

            double currentAxisDist = Math.Max(4.0, Math.Abs(localX));
            double ratio = currentAxisDist / Math.Max(4.0, _dragStartAxisDist);
            NormalizedScale = Math.Round(Math.Clamp(_dragStartScale * ratio, MinScale, MaxScale), 4);
            if (LinkScaleXY)
            {
                NormalizedScaleY = Math.Round(Math.Clamp(_dragStartScaleY * ratio, MinScale, MaxScale), 4);
            }
        }
        else
        {
            Point center = new(_dragStartX * width, _dragStartY * height);
            double currentDist = Math.Max(4.0, (pos - center).Length);
            double ratio = currentDist / Math.Max(4.0, _dragStartCenterDist);
            NormalizedScale = Math.Round(Math.Clamp(_dragStartScale * ratio, MinScale, MaxScale), 4);
            NormalizedScaleY = Math.Round(Math.Clamp(_dragStartScaleY * ratio, MinScale, MaxScale), 4);
        }

        TransformPreviewChanged?.Invoke(
            this,
            new PreviewTransformEventArgs(NormalizedX, NormalizedY, NormalizedScale, NormalizedRotationDeg, NormalizedScaleY));
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            return;
        }

        Point pos = e.GetPosition(this);
        DragHandle hit = (HasSelection && !IsSelectionLocked) ? HitTestSelection(pos) : DragHandle.None;

        if (hit == DragHandle.None)
        {
            // Direct click-to-select on Preview stage (selects topmost visible visual clip at point).
            double nx = Math.Clamp(pos.X / ActualWidth, 0.0, 1.0);
            double ny = Math.Clamp(pos.Y / ActualHeight, 0.0, 1.0);
            CanvasClickRequested?.Invoke(this, new Point(nx, ny));

            if (!HasSelection || IsSelectionLocked)
            {
                return;
            }

            hit = HitTestSelection(pos);
            if (hit == DragHandle.None)
            {
                return;
            }
        }

        _activeDrag = hit;
        _hoveredHandle = hit;
        _dragStartPoint = pos;
        _dragStartX = NormalizedX;
        _dragStartY = NormalizedY;
        _dragStartScale = NormalizedScale;
        _dragStartScaleY = NormalizedScaleY > 0 ? NormalizedScaleY : NormalizedScale;
        _dragStartRotationDeg = NormalizedRotationDeg;

        Point center = new(NormalizedX * ActualWidth, NormalizedY * ActualHeight);
        _dragStartCenterDist = Math.Max(4.0, (pos - center).Length);
        _lastPointerAngleDeg = Math.Atan2(pos.Y - center.Y, pos.X - center.X) * (180.0 / Math.PI);
        _accumulatedRotationDeltaDeg = 0.0;
        _isShiftSnappingRotation = false;

        double rad = _dragStartRotationDeg * (Math.PI / 180.0);
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        double dx = pos.X - center.X;
        double dy = pos.Y - center.Y;
        double localX = (dx * cos) + (dy * sin);
        double localY = (-dx * sin) + (dy * cos);
        _dragStartAxisDist = hit is DragHandle.TopCenter or DragHandle.BottomCenter
            ? Math.Max(4.0, Math.Abs(localY))
            : Math.Max(4.0, Math.Abs(localX));

        _snappedCenterX = false;
        _snappedCenterY = false;

        Cursor = ResolveCursorForHandle(hit, NormalizedRotationDeg);
        CaptureMouse();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_activeDrag == DragHandle.None)
        {
            return;
        }

        _activeDrag = DragHandle.None;
        _snappedCenterX = false;
        _snappedCenterY = false;
        _isShiftSnappingRotation = false;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        bool changed =
            Math.Abs(NormalizedX - _dragStartX) > 1e-4 ||
            Math.Abs(NormalizedY - _dragStartY) > 1e-4 ||
            Math.Abs(NormalizedScale - _dragStartScale) > 1e-4 ||
            Math.Abs(NormalizedScaleY - _dragStartScaleY) > 1e-4 ||
            Math.Abs(NormalizedRotationDeg - _dragStartRotationDeg) > 1e-4;

        if (changed)
        {
            TransformCommitted?.Invoke(
                this,
                new PreviewTransformEventArgs(NormalizedX, NormalizedY, NormalizedScale, NormalizedRotationDeg, NormalizedScaleY));
        }

        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_activeDrag == DragHandle.None && _hoveredHandle != DragHandle.None)
        {
            _hoveredHandle = DragHandle.None;
            Cursor = Cursors.Arrow;
            InvalidateVisual();
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_activeDrag != DragHandle.None)
        {
            _activeDrag = DragHandle.None;
            _snappedCenterX = false;
            _snappedCenterY = false;
            _isShiftSnappingRotation = false;
            Cursor = Cursors.Arrow;
            InvalidateVisual();
        }
    }

    private DragHandle HitTestSelection(Point pos)
    {
        SelectionGeometry geom = ComputeSelectionGeometry();
        if (!geom.IsValid)
        {
            return DragHandle.None;
        }

        // Priority 1: Rotation handle (circle)
        if ((pos - geom.RotationHandle).Length <= RotationHitRadiusPx)
        {
            return DragHandle.Rotate;
        }

        // Priority 2: 4 Corner handles (rotated world positions)
        double hitRadius = (HandleSizePx * 0.5) + HandleHitPaddingPx;
        if (IsNear(pos, geom.TopLeft, hitRadius)) return DragHandle.TopLeft;
        if (IsNear(pos, geom.TopRight, hitRadius)) return DragHandle.TopRight;
        if (IsNear(pos, geom.BottomLeft, hitRadius)) return DragHandle.BottomLeft;
        if (IsNear(pos, geom.BottomRight, hitRadius)) return DragHandle.BottomRight;

        // Priority 3: 4 Mid-edge handles
        if (IsNear(pos, geom.TopCenter, hitRadius)) return DragHandle.TopCenter;
        if (IsNear(pos, geom.BottomCenter, hitRadius)) return DragHandle.BottomCenter;
        if (IsNear(pos, geom.MiddleLeft, hitRadius)) return DragHandle.MiddleLeft;
        if (IsNear(pos, geom.MiddleRight, hitRadius)) return DragHandle.MiddleRight;

        // Priority 4: Interior of rotated bounding box
        Point local = geom.WorldToLocal(pos);
        if (Math.Abs(local.X) <= geom.HalfWidth && Math.Abs(local.Y) <= geom.HalfHeight)
        {
            return DragHandle.Body;
        }

        return DragHandle.None;
    }

    private static Cursor ResolveCursorForHandle(DragHandle handle, double rotationDeg)
    {
        if (handle == DragHandle.None) return Cursors.Arrow;
        if (handle == DragHandle.Body) return Cursors.SizeAll;
        if (handle == DragHandle.Rotate) return Cursors.Hand;

        double baseAngle = handle switch
        {
            DragHandle.MiddleRight or DragHandle.MiddleLeft => 0.0,
            DragHandle.BottomRight or DragHandle.TopLeft => 45.0,
            DragHandle.BottomCenter or DragHandle.TopCenter => 90.0,
            DragHandle.BottomLeft or DragHandle.TopRight => 135.0,
            _ => 0.0
        };

        double worldAngle = ((baseAngle + rotationDeg) % 180.0 + 180.0) % 180.0;
        int octant = (int)Math.Floor((worldAngle + 22.5) / 45.0) % 4;
        return octant switch
        {
            0 => Cursors.SizeWE,
            1 => Cursors.SizeNWSE,
            2 => Cursors.SizeNS,
            _ => Cursors.SizeNESW
        };
    }

    private static double NormalizeAngleDelta180(double deltaDeg)
    {
        while (deltaDeg > 180.0) deltaDeg -= 360.0;
        while (deltaDeg < -180.0) deltaDeg += 360.0;
        return deltaDeg;
    }

    private static object CoerceRotationDeg(DependencyObject d, object baseValue) =>
        baseValue is double v && double.IsFinite(v)
            ? Math.Clamp(v, MinRotationDeg, MaxRotationDeg)
            : 0.0;

    private static bool IsNear(Point p, Point target, double radius) =>
        (p - target).Length <= radius;

    private static void OnOverlayBannerPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PreviewOverlayCanvas canvas)
        {
            canvas.UpdateBannerVisuals();
            canvas.InvalidateVisual();
        }
    }

    private void UpdateBannerVisuals()
    {
        _missingMediaText.Text = MissingMediaMessage;
        _relinkButton.Command = RelinkCommand;
        _relinkButton.Visibility = RelinkCommand is not null ? Visibility.Visible : Visibility.Collapsed;
        _missingMediaBanner.Visibility = HasMissingMedia ? Visibility.Visible : Visibility.Collapsed;
        UpdateBannerLayout();
    }

    private void UpdateBannerLayout()
    {
        if (ActualWidth > 20)
        {
            _missingMediaBanner.Width = Math.Max(120, ActualWidth - 20);
        }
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
