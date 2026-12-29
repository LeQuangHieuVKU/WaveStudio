using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WaveStudio.App.Controls;

/// <summary>
/// Lightweight DrawingContext studio audio/effect response meter with peak hold tick
/// and live beat pulse LED indicator (for Inspector Bass Pulse / Beat Flash & Transport).
/// </summary>
public sealed class AudioMeterControl : FrameworkElement
{
    private static readonly DependencyProperty ThemeSentinelProperty = DependencyProperty.Register(
        "ThemeSentinel", typeof(Brush), typeof(AudioMeterControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(double), typeof(AudioMeterControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PeakLevelProperty = DependencyProperty.Register(
        nameof(PeakLevel), typeof(double), typeof(AudioMeterControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsBeatActiveProperty = DependencyProperty.Register(
        nameof(IsBeatActive), typeof(bool), typeof(AudioMeterControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(AudioMeterControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ReadoutTextProperty = DependencyProperty.Register(
        nameof(ReadoutText), typeof(string), typeof(AudioMeterControl),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public AudioMeterControl()
    {
        Height = 20;
        MinWidth = 100;
        SnapsToDevicePixels = true;
        SetResourceReference(ThemeSentinelProperty, "Surface.Input");
    }

    public double Level
    {
        get => (double)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    public double PeakLevel
    {
        get => (double)GetValue(PeakLevelProperty);
        set => SetValue(PeakLevelProperty, value);
    }

    public bool IsBeatActive
    {
        get => (bool)GetValue(IsBeatActiveProperty);
        set => SetValue(IsBeatActiveProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string ReadoutText
    {
        get => (string)GetValue(ReadoutTextProperty);
        set => SetValue(ReadoutTextProperty, value);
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

        Brush trackBrush = ResolveBrush("Surface.Input");
        Brush borderBrush = ResolveBrush("Border.Subtle");
        Brush accentBrush = ResolveBrush("Accent.Primary");
        Brush warnBrush = ResolveBrush("Status.Warning");
        Brush textPrimary = ResolveBrush("Text.Primary");
        Brush textSecondary = ResolveBrush("Text.Secondary");
        Brush idleLedBrush = ResolveBrush("Border.Default");

        FontFamily monoFont = TryFindResource("Font.Mono") as FontFamily ?? new FontFamily("Cascadia Mono, Consolas");
        Typeface monoFace = new(monoFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        double leftOffset = 0;
        if (!string.IsNullOrWhiteSpace(Label))
        {
            FormattedText labelFt = new(
                Label,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                monoFace,
                10.5,
                textSecondary,
                dpi);
            dc.DrawText(labelFt, new Point(0, (height - labelFt.Height) * 0.5));
            leftOffset = labelFt.Width + 8;
        }

        double rightReserved = 14; // Beat LED
        FormattedText? readoutFt = null;
        if (!string.IsNullOrWhiteSpace(ReadoutText))
        {
            readoutFt = new FormattedText(
                ReadoutText,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                monoFace,
                10.5,
                textPrimary,
                dpi);
            rightReserved += readoutFt.Width + 8;
        }

        double barWidth = Math.Max(20, width - leftOffset - rightReserved);
        double barHeight = Math.Min(8, Math.Max(4, height - 8));
        double barTop = (height - barHeight) * 0.5;
        Rect trackRect = new(leftOffset, barTop, barWidth, barHeight);

        Pen borderPen = new(borderBrush, 1.0);
        borderPen.Freeze();
        dc.DrawRoundedRectangle(trackBrush, borderPen, trackRect, 2, 2);

        double clampedLevel = Math.Clamp(Level, 0.0, 1.0);
        if (clampedLevel > 0.005)
        {
            Brush fillBrush = clampedLevel > 0.85 ? warnBrush : accentBrush;
            dc.DrawRoundedRectangle(fillBrush, null, new Rect(leftOffset + 1, barTop + 1, Math.Max(0, (barWidth - 2) * clampedLevel), barHeight - 2), 1, 1);
        }

        double clampedPeak = Math.Clamp(PeakLevel, 0.0, 1.0);
        if (clampedPeak > 0.01)
        {
            double peakX = leftOffset + 1 + ((barWidth - 3) * clampedPeak);
            dc.DrawRectangle(textPrimary, null, new Rect(peakX, barTop + 1, 2, barHeight - 2));
        }

        // Beat LED indicator
        double ledCenterX = leftOffset + barWidth + 8;
        double ledCenterY = height * 0.5;
        dc.DrawEllipse(IsBeatActive ? warnBrush : idleLedBrush, null, new Point(ledCenterX, ledCenterY), 3.5, 3.5);

        // Optional numeric readout
        if (readoutFt is not null)
        {
            dc.DrawText(readoutFt, new Point(width - readoutFt.Width, (height - readoutFt.Height) * 0.5));
        }
    }

    private Brush ResolveBrush(string key) =>
        TryFindResource(key) as Brush ?? Brushes.Transparent;
}
