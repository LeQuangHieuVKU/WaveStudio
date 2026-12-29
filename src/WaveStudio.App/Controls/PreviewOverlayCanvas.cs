using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WaveStudio.App.Controls;

public sealed record PreviewTransformEventArgs(
    double NormalizedX,
    double NormalizedY,
    double NormalizedScale);

/// <summary>
/// Zero-airspace WPF overlay canvas layered directly above WriteableBitmapPreviewSurface.
/// Provides interactive selection bounding box (1px Accent.Primary), 4 corner 8x8 scale handles,
/// body reposition drag with magnetic center snap crosshairs (X=0.5, Y=0.5),
/// missing-media warning banner with clickable Relink action, and Effect target scope badge.
/// </summary>
public sealed class PreviewOverlayCanvas : Canvas
{
    private const double HandleSizePx = 8.0;
    private const double HandleHitPaddingPx = 4.0;
    private const double CenterSnapThreshold = 0.015;
    private const double MinScale = 0.05;
    private const double MaxScale = 5.0;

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

    private enum DragHandle
    {
        None,
        Body,
        TopLeft,
        TopRight,
        BottomLeft,
        BottomRight
    }

    private readonly Border _missingMediaBanner;
    private readonly TextBlock _missingMediaText;
    private readonly Button _relinkButton;

    private DragHandle _activeDrag = DragHandle.None;
    private Point _dragStartPoint;
    private double _dragStartX;
    private double _dragStartY;
    private double _dragStartScale;
    private double _dragStartCenterDist;
    private bool _snappedCenterX;
    private bool _snappedCenterY;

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

    public event EventHandler<Point>? CanvasClickRequested;
    public event EventHandler<PreviewTransformEventArgs>? TransformPreviewChanged;
    public event EventHandler<PreviewTransformEventArgs>? TransformCommitted;

    private Rect ComputeSelectionRect()
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 0 || h <= 0)
        {
            return Rect.Empty;
        }

        double scale = Math.Clamp(NormalizedScale, MinScale, MaxScale);
        double boxW = Math.Max(20.0, w * Math.Clamp(BaseNormalizedWidth, 0.05, 1.0) * scale);
        double boxH = Math.Max(20.0, h * Math.Clamp(BaseNormalizedHeight, 0.05, 1.0) * scale);
        double cx = NormalizedX * w;
        double cy = NormalizedY * h;
        return new Rect(cx - (boxW * 0.5), cy - (boxH * 0.5), boxW, boxH);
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

        Brush accentBrush = ResolveBrush("Accent.Primary");
        Brush textPrimary = ResolveBrush("Text.Primary");
        Brush textOnAccent = ResolveBrush("Text.OnAccent");
        Brush panelElevated = ResolveBrush("Surface.PanelElevated");
        Brush borderDefault = ResolveBrush("Border.Default");
        Brush effectHighlight = ResolveBrush("Timeline.EffectTargetHighlight");

        FontFamily monoFont = TryFindResource("Font.Mono") as FontFamily ?? new FontFamily("Cascadia Mono, Consolas");
        Typeface monoFace = new(monoFont, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // 0. Optional Rule-of-Thirds + Center Crosshair + 90% Title-Safe Guides
        if (ShowGuides)
        {
            Pen thirdsPen = new(new SolidColorBrush(Color.FromArgb(72, 255, 255, 255)), 1.0);
            thirdsPen.Freeze();
            Pen safePen = new(new SolidColorBrush(Color.FromArgb(90, 59, 130, 246)), 1.0) { DashStyle = DashStyles.Dash };
            safePen.Freeze();

            double x1 = Math.Floor(width / 3.0) + 0.5;
            double x2 = Math.Floor(width * 2.0 / 3.0) + 0.5;
            double y1 = Math.Floor(height / 3.0) + 0.5;
            double y2 = Math.Floor(height * 2.0 / 3.0) + 0.5;
            dc.DrawLine(thirdsPen, new Point(x1, 0), new Point(x1, height));
            dc.DrawLine(thirdsPen, new Point(x2, 0), new Point(x2, height));
            dc.DrawLine(thirdsPen, new Point(0, y1), new Point(width, y1));
            dc.DrawLine(thirdsPen, new Point(0, y2), new Point(width, y2));

            // 90% Title-Safe Margin
            double mx = Math.Floor(width * 0.05) + 0.5;
            double my = Math.Floor(height * 0.05) + 0.5;
            dc.DrawRectangle(null, safePen, new Rect(mx, my, Math.Max(0, width - 2 * mx), Math.Max(0, height - 2 * my)));

            // Center crosshair ticks
            double cx = Math.Floor(width * 0.5) + 0.5;
            double cy = Math.Floor(height * 0.5) + 0.5;
            dc.DrawLine(thirdsPen, new Point(cx - 10, cy), new Point(cx + 10, cy));
            dc.DrawLine(thirdsPen, new Point(cx, cy - 10), new Point(cx, cy + 10));
        }

        // 1. Center snap crosshairs (visible ONLY while actively dragging)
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

        // 2. Selection bounding box + 4 corner 8x8 scale handles
        if (HasSelection)
        {
            Rect box = ComputeSelectionRect();
            if (!box.IsEmpty)
            {
                Pen boxPen = new(accentBrush, 1.0);
                boxPen.Freeze();
                dc.DrawRectangle(null, boxPen, box);

                // 4 corner 8x8 scale handles
                if (!IsSelectionLocked)
                {
                    foreach (Point corner in GetCorners(box))
                    {
                        Rect handleRect = new(
                            corner.X - (HandleSizePx * 0.5),
                            corner.Y - (HandleSizePx * 0.5),
                            HandleSizePx,
                            HandleSizePx);
                        dc.DrawRectangle(textPrimary, boxPen, handleRect);
                    }
                }

                // Compact selection coordinate pill while dragging
                if (_activeDrag != DragHandle.None || !string.IsNullOrWhiteSpace(SelectionLabel))
                {
                    string pillText = _activeDrag != DragHandle.None
                        ? $"X:{NormalizedX:F2} Y:{NormalizedY:F2}  {NormalizedScale * 100:F0}%"
                        : SelectionLabel;

                    FormattedText ft = new(
                        pillText,
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        monoFace,
                        10.0,
                        textOnAccent,
                        dpi);
                    double pillY = Math.Max(4, box.Top - ft.Height - 8);
                    Rect pillRect = new(Math.Max(4, box.Left), pillY, ft.Width + 10, ft.Height + 4);
                    dc.DrawRoundedRectangle(accentBrush, null, pillRect, 2, 2);
                    dc.DrawText(ft, new Point(pillRect.Left + 5, pillRect.Top + 2));
                }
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
            dc.DrawRoundedRectangle(panelElevated, badgeBorder, badgeRect, 2, 2);
            dc.DrawRectangle(effectHighlight, null, new Rect(badgeRect.Left, badgeRect.Top, 3, badgeRect.Height));
            dc.DrawText(fxFt, new Point(badgeRect.Left + 10, badgeRect.Top + 4));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!HasSelection || IsSelectionLocked)
        {
            Cursor = Cursors.Arrow;
            return;
        }

        Point pos = e.GetPosition(this);
        if (_activeDrag == DragHandle.None)
        {
            DragHandle hover = HitTestSelection(pos);
            Cursor = hover switch
            {
                DragHandle.TopLeft or DragHandle.BottomRight => Cursors.SizeNWSE,
                DragHandle.TopRight or DragHandle.BottomLeft => Cursors.SizeNESW,
                DragHandle.Body => Cursors.SizeAll,
                _ => Cursors.Arrow
            };
            return;
        }

        double width = Math.Max(1.0, ActualWidth);
        double height = Math.Max(1.0, ActualHeight);

        if (_activeDrag == DragHandle.Body)
        {
            double nextX = Math.Clamp(_dragStartX + ((pos.X - _dragStartPoint.X) / width), 0.0, 1.0);
            double nextY = Math.Clamp(_dragStartY + ((pos.Y - _dragStartPoint.Y) / height), 0.0, 1.0);

            _snappedCenterX = Math.Abs(nextX - 0.5) <= CenterSnapThreshold;
            _snappedCenterY = Math.Abs(nextY - 0.5) <= CenterSnapThreshold;
            if (_snappedCenterX) nextX = 0.5;
            if (_snappedCenterY) nextY = 0.5;

            NormalizedX = Math.Round(nextX, 4);
            NormalizedY = Math.Round(nextY, 4);
        }
        else
        {
            Point center = new(_dragStartX * width, _dragStartY * height);
            double currentDist = Math.Max(4.0, (pos - center).Length);
            double ratio = currentDist / Math.Max(4.0, _dragStartCenterDist);
            NormalizedScale = Math.Round(Math.Clamp(_dragStartScale * ratio, MinScale, MaxScale), 4);
        }

        TransformPreviewChanged?.Invoke(this, new PreviewTransformEventArgs(NormalizedX, NormalizedY, NormalizedScale));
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
        _dragStartPoint = pos;
        _dragStartX = NormalizedX;
        _dragStartY = NormalizedY;
        _dragStartScale = NormalizedScale;
        Point center = new(NormalizedX * ActualWidth, NormalizedY * ActualHeight);
        _dragStartCenterDist = Math.Max(4.0, (pos - center).Length);
        _snappedCenterX = false;
        _snappedCenterY = false;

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
        ReleaseMouseCapture();

        bool changed =
            Math.Abs(NormalizedX - _dragStartX) > 1e-4 ||
            Math.Abs(NormalizedY - _dragStartY) > 1e-4 ||
            Math.Abs(NormalizedScale - _dragStartScale) > 1e-4;

        if (changed)
        {
            TransformCommitted?.Invoke(this, new PreviewTransformEventArgs(NormalizedX, NormalizedY, NormalizedScale));
        }

        InvalidateVisual();
        e.Handled = true;
    }

    private DragHandle HitTestSelection(Point pos)
    {
        Rect box = ComputeSelectionRect();
        if (box.IsEmpty)
        {
            return DragHandle.None;
        }

        double hitRadius = (HandleSizePx * 0.5) + HandleHitPaddingPx;
        if (IsNear(pos, box.TopLeft, hitRadius)) return DragHandle.TopLeft;
        if (IsNear(pos, box.TopRight, hitRadius)) return DragHandle.TopRight;
        if (IsNear(pos, box.BottomLeft, hitRadius)) return DragHandle.BottomLeft;
        if (IsNear(pos, box.BottomRight, hitRadius)) return DragHandle.BottomRight;
        if (box.Contains(pos)) return DragHandle.Body;
        return DragHandle.None;
    }

    private static bool IsNear(Point p, Point target, double radius) =>
        Math.Abs(p.X - target.X) <= radius && Math.Abs(p.Y - target.Y) <= radius;

    private static Point[] GetCorners(Rect r) =>
        [r.TopLeft, r.TopRight, r.BottomLeft, r.BottomRight];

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

    private Brush ResolveBrush(string key) =>
        TryFindResource(key) as Brush ?? Brushes.Transparent;
}
