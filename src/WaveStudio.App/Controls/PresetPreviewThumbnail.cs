using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WaveStudio.App.Controls;

/// <summary>
/// Procedural studio preview thumbnail renderer using native WPF DrawingContext.
/// Renders crisp DPI-independent neon visual previews for visualizer, branding, intro/outro,
/// and effect presets with zero external image assets. Dark &amp; Light theme safe.
/// </summary>
public sealed class PresetPreviewThumbnail : FrameworkElement
{
    private static readonly Color DefaultPrimary = Color.FromRgb(0x38, 0xBD, 0xF8);
    private static readonly Color DefaultSecondary = Color.FromRgb(0xA8, 0x55, 0xF7);
    private static readonly Color StageCenterColor = Color.FromRgb(0x16, 0x12, 0x24);
    private static readonly Color StageEdgeColor = Color.FromRgb(0x09, 0x08, 0x10);
    private static readonly SolidColorBrush StageBorderBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));

    private static readonly DependencyProperty ThemeSentinelProperty = DependencyProperty.Register(
        "ThemeSentinel", typeof(Brush), typeof(PresetPreviewThumbnail),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PresetKindProperty = DependencyProperty.Register(
        nameof(PresetKind), typeof(string), typeof(PresetPreviewThumbnail),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PresetNameProperty = DependencyProperty.Register(
        nameof(PresetName), typeof(string), typeof(PresetPreviewThumbnail),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PrimaryColorProperty = DependencyProperty.Register(
        nameof(PrimaryColor), typeof(string), typeof(PresetPreviewThumbnail),
        new FrameworkPropertyMetadata("#38BDF8", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryColorProperty = DependencyProperty.Register(
        nameof(SecondaryColor), typeof(string), typeof(PresetPreviewThumbnail),
        new FrameworkPropertyMetadata("#A855F7", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(double), typeof(PresetPreviewThumbnail),
        new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private enum VisualArchetype
    {
        Circle,
        Spectrum,
        Waveform,
        DualSpectrum,
        Particles,
        LiquidWave,
        Branding,
        IntroOutro,
        GlowFlare
    }

    public PresetPreviewThumbnail()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        IsHitTestVisible = false;
        SetResourceReference(ThemeSentinelProperty, "Surface.Panel");
    }

    public string PresetKind
    {
        get => (string)GetValue(PresetKindProperty);
        set => SetValue(PresetKindProperty, value);
    }

    public string PresetName
    {
        get => (string)GetValue(PresetNameProperty);
        set => SetValue(PresetNameProperty, value);
    }

    public string PrimaryColor
    {
        get => (string)GetValue(PrimaryColorProperty);
        set => SetValue(PrimaryColorProperty, value);
    }

    public string SecondaryColor
    {
        get => (string)GetValue(SecondaryColorProperty);
        set => SetValue(SecondaryColorProperty, value);
    }

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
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

        Color primary = ParseColorOrDefault(PrimaryColor, DefaultPrimary);
        Color secondary = ParseColorOrDefault(SecondaryColor, DefaultSecondary);
        VisualArchetype archetype = ResolveArchetype(PresetKind, PresetName);
        double radius = Math.Clamp(CornerRadius, 0.0, Math.Min(w, h) * 0.5);

        Rect bounds = new(0, 0, w, h);
        RectangleGeometry clipGeom = new(bounds, radius, radius);
        clipGeom.Freeze();
        dc.PushClip(clipGeom);

        // Rich obsidian studio backdrop (looks luminous in both Dark and Light themes)
        RadialGradientBrush stageBg = new(StageCenterColor, StageEdgeColor)
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.72,
            RadiusY = 0.72
        };
        stageBg.Freeze();
        dc.DrawRectangle(stageBg, null, bounds);

        // Subtle colored ambient nebula behind every preset visual
        RadialGradientBrush ambientGlow = new()
        {
            Center = new Point(0.5, 0.55),
            GradientOrigin = new Point(0.5, 0.55),
            RadiusX = 0.58,
            RadiusY = 0.58
        };
        ambientGlow.GradientStops.Add(new GradientStop(WithAlpha(secondary, 0x42), 0.0));
        ambientGlow.GradientStops.Add(new GradientStop(WithAlpha(primary, 0x1A), 0.52));
        ambientGlow.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
        ambientGlow.Freeze();
        dc.DrawRectangle(ambientGlow, null, bounds);

        switch (archetype)
        {
            case VisualArchetype.Circle:
                DrawCircleRing(dc, w, h, primary, secondary);
                break;
            case VisualArchetype.Spectrum:
                DrawSpectrumBars(dc, w, h, primary, secondary);
                break;
            case VisualArchetype.Waveform:
                DrawWaveformSilk(dc, w, h, primary, secondary);
                break;
            case VisualArchetype.DualSpectrum:
                DrawDualMirroredSpectrum(dc, w, h, primary, secondary);
                break;
            case VisualArchetype.Particles:
                DrawParticleRingBokeh(dc, w, h, primary, secondary);
                break;
            case VisualArchetype.LiquidWave:
                DrawLiquidWaveCurves(dc, w, h, primary, secondary);
                break;
            case VisualArchetype.Branding:
                DrawBrandingWatermark(dc, w, h, primary, secondary);
                break;
            case VisualArchetype.IntroOutro:
                DrawIntroOutroCard(dc, w, h, primary, secondary);
                break;
            case VisualArchetype.GlowFlare:
                DrawGlowFlare(dc, w, h, primary, secondary);
                break;
        }

        // Crisp inner hairline border for studio framing on both Dark & Light cards
        Pen borderPen = new(StageBorderBrush, 1.0);
        borderPen.Freeze();
        dc.DrawRoundedRectangle(null, borderPen, new Rect(0.5, 0.5, w - 1.0, h - 1.0), radius, radius);

        dc.Pop();
    }

    private static void DrawCircleRing(DrawingContext dc, double w, double h, Color primary, Color secondary)
    {
        Point center = new(w * 0.5, h * 0.5);
        double r = Math.Min(w, h) * 0.30;

        // Soft neon ring radial halo
        RadialGradientBrush ringBloom = new()
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.48,
            RadiusY = 0.48
        };
        ringBloom.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, primary.R, primary.G, primary.B), 0.38));
        ringBloom.GradientStops.Add(new GradientStop(WithAlpha(primary, 0x50), 0.64));
        ringBloom.GradientStops.Add(new GradientStop(WithAlpha(secondary, 0x3A), 0.78));
        ringBloom.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, secondary.R, secondary.G, secondary.B), 1.0));
        ringBloom.Freeze();
        dc.DrawEllipse(ringBloom, null, center, r * 1.65, r * 1.65);

        // Diagonal gradient ring brush
        LinearGradientBrush ringGrad = new(primary, secondary, new Point(0.15, 0.15), new Point(0.85, 0.85));
        ringGrad.Freeze();

        LinearGradientBrush softGlowGrad = new(WithAlpha(primary, 0x55), WithAlpha(secondary, 0x55), new Point(0.15, 0.15), new Point(0.85, 0.85));
        softGlowGrad.Freeze();

        Pen outerGlowPen = new(softGlowGrad, Math.Max(4.5, r * 0.34));
        outerGlowPen.Freeze();
        dc.DrawEllipse(null, outerGlowPen, center, r, r);

        Pen mainRingPen = new(ringGrad, Math.Max(2.2, r * 0.14));
        mainRingPen.Freeze();
        dc.DrawEllipse(null, mainRingPen, center, r, r);

        // Subtle luminous white-tinted inner filament
        Pen innerCorePen = new(CreateFrozenBrush(Color.FromArgb(0xB8, 0xF5, 0xF3, 0xFF)), Math.Max(0.9, r * 0.045));
        innerCorePen.Freeze();
        dc.DrawEllipse(null, innerCorePen, center, r, r);

        // Delicate radial audio ticks
        Pen tickPen = new(CreateFrozenBrush(WithAlpha(primary, 0x66)), 1.0)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        tickPen.Freeze();
        const int tickCount = 36;
        for (int i = 0; i < tickCount; i++)
        {
            double angle = (i / (double)tickCount) * Math.PI * 2.0;
            double amp = 0.25 + 0.75 * Math.Abs(Math.Sin((i * 0.85) + 0.4) * Math.Cos(i * 0.35));
            double len = 1.5 + (amp * r * 0.18);
            double cos = Math.Cos(angle);
            double sin = Math.Sin(angle);
            Point p0 = new(center.X + cos * (r + 2.5), center.Y + sin * (r + 2.5));
            Point p1 = new(center.X + cos * (r + 2.5 + len), center.Y + sin * (r + 2.5 + len));
            dc.DrawLine(tickPen, p0, p1);
        }
    }

    private static void DrawSpectrumBars(DrawingContext dc, double w, double h, Color primary, Color secondary)
    {
        double padX = w * 0.08;
        double usableW = w - (2.0 * padX);
        double baselineY = h * 0.78;
        double maxBarH = h * 0.62;
        const int barCount = 30;
        double step = usableW / barCount;
        double barW = Math.Max(1.6, step * 0.60);

        LinearGradientBrush barFill = new() { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        barFill.GradientStops.Add(new GradientStop(Color.FromRgb(0xF5, 0xE8, 0xFF), 0.0));
        barFill.GradientStops.Add(new GradientStop(primary, 0.28));
        barFill.GradientStops.Add(new GradientStop(secondary, 1.0));
        barFill.Freeze();

        LinearGradientBrush glowFill = new(WithAlpha(primary, 0x45), WithAlpha(secondary, 0x18), new Point(0, 0), new Point(0, 1));
        glowFill.Freeze();

        SolidColorBrush reflectionBrush = CreateFrozenBrush(WithAlpha(secondary, 0x35));

        for (int i = 0; i < barCount; i++)
        {
            double t = (i + 0.5) / barCount;
            double envelope = Math.Exp(-Math.Pow((t - 0.48) * 2.5, 2.0)) * 0.72
                            + Math.Exp(-Math.Pow((t - 0.26) * 5.2, 2.0)) * 0.35
                            + Math.Exp(-Math.Pow((t - 0.74) * 5.0, 2.0)) * 0.30;
            double ripple = 0.55 + 0.45 * Math.Abs(Math.Sin(i * 1.37 + 0.5));
            double barH = Math.Max(3.0, Math.Clamp(envelope * ripple, 0.08, 1.0) * maxBarH);
            double x = padX + (i * step) + ((step - barW) * 0.5);

            // Soft bloom column behind bar
            dc.DrawRoundedRectangle(glowFill, null, new Rect(x - 1.5, baselineY - barH - 2.0, barW + 3.0, barH + 3.0), 2.0, 2.0);
            // Crisp neon bar
            dc.DrawRoundedRectangle(barFill, null, new Rect(x, baselineY - barH, barW, barH), barW * 0.45, barW * 0.45);
            // Subtle floor reflection
            double refH = Math.Min(h - baselineY - 2.0, barH * 0.26);
            if (refH > 1.0)
            {
                dc.DrawRoundedRectangle(reflectionBrush, null, new Rect(x, baselineY + 1.5, barW, refH), 1.0, 1.0);
            }
        }

        // Subtle baseline glow
        Pen basePen = new(CreateFrozenBrush(WithAlpha(primary, 0x80)), 1.0);
        basePen.Freeze();
        dc.DrawLine(basePen, new Point(padX, baselineY + 0.5), new Point(w - padX, baselineY + 0.5));
    }

    private static void DrawWaveformSilk(DrawingContext dc, double w, double h, Color primary, Color secondary)
    {
        double cy = h * 0.5;
        double padX = w * 0.05;
        double spanW = w - (2.0 * padX);
        double maxAmp = h * 0.36;

        LinearGradientBrush horizGrad = new() { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        horizGrad.GradientStops.Add(new GradientStop(primary, 0.0));
        horizGrad.GradientStops.Add(new GradientStop(Blend(primary, secondary, 0.5), 0.5));
        horizGrad.GradientStops.Add(new GradientStop(secondary, 1.0));
        horizGrad.Freeze();

        LinearGradientBrush glowGrad = new(WithAlpha(primary, 0x48), WithAlpha(secondary, 0x48), new Point(0, 0.5), new Point(1, 0.5));
        glowGrad.Freeze();

        // Outer translucent silk envelope
        StreamGeometry envelopeGeom = new();
        const int envSamples = 48;
        using (StreamGeometryContext ctx = envelopeGeom.Open())
        {
            for (int i = 0; i <= envSamples; i++)
            {
                double t = i / (double)envSamples;
                double x = padX + t * spanW;
                double env = Math.Sin(t * Math.PI) * (0.45 + 0.55 * Math.Abs(Math.Sin(t * Math.PI * 3.0)));
                double y = cy - (env * maxAmp * 0.72);
                if (i == 0) ctx.BeginFigure(new Point(x, y), isFilled: true, isClosed: true);
                else ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
            }
            for (int i = envSamples; i >= 0; i--)
            {
                double t = i / (double)envSamples;
                double x = padX + t * spanW;
                double env = Math.Sin(t * Math.PI) * (0.45 + 0.55 * Math.Abs(Math.Sin(t * Math.PI * 3.0)));
                double y = cy + (env * maxAmp * 0.72);
                ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
            }
        }
        envelopeGeom.Freeze();
        dc.DrawGeometry(CreateFrozenBrush(WithAlpha(secondary, 0x26)), null, envelopeGeom);

        // High-frequency glowing audio pulse spikes
        const int spikeCount = 56;
        StreamGeometry waveGeom = new();
        using (StreamGeometryContext ctx = waveGeom.Open())
        {
            for (int i = 0; i <= spikeCount; i++)
            {
                double t = i / (double)spikeCount;
                double x = padX + (t * spanW);
                double bell = Math.Exp(-Math.Pow((t - 0.5) * 2.4, 2.0));
                double sidePeaks = 0.4 * Math.Exp(-Math.Pow((t - 0.24) * 5.0, 2.0))
                                 + 0.45 * Math.Exp(-Math.Pow((t - 0.76) * 5.0, 2.0));
                double mod = Math.Clamp(bell + sidePeaks, 0.08, 1.0);
                double osc = ((i % 2 == 0) ? 1.0 : -1.0) * (0.35 + 0.65 * Math.Abs(Math.Sin(i * 1.15)));
                double y = cy + (osc * mod * maxAmp);
                if (i == 0) ctx.BeginFigure(new Point(x, cy), isFilled: false, isClosed: false);
                else ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
            }
        }
        waveGeom.Freeze();

        Pen outerGlow = new(glowGrad, 4.5) { LineJoin = PenLineJoin.Round };
        outerGlow.Freeze();
        Pen mainWave = new(horizGrad, 1.7) { LineJoin = PenLineJoin.Round };
        mainWave.Freeze();
        Pen coreLine = new(CreateFrozenBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)), 0.85);
        coreLine.Freeze();

        dc.DrawGeometry(null, outerGlow, waveGeom);
        dc.DrawGeometry(null, mainWave, waveGeom);
        dc.DrawLine(coreLine, new Point(padX, cy), new Point(w - padX, cy));
    }

    private static void DrawDualMirroredSpectrum(DrawingContext dc, double w, double h, Color primary, Color secondary)
    {
        double cy = h * 0.5;
        double padX = w * 0.06;
        double usableW = w - (2.0 * padX);
        double maxHalfH = h * 0.34;
        const int barCount = 34;
        double step = usableW / barCount;
        double barW = Math.Max(1.4, step * 0.58);

        LinearGradientBrush topGrad = new() { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        topGrad.GradientStops.Add(new GradientStop(primary, 0.0));
        topGrad.GradientStops.Add(new GradientStop(Color.FromRgb(0xF8, 0xFA, 0xFC), 1.0));
        topGrad.Freeze();

        LinearGradientBrush bottomGrad = new() { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        bottomGrad.GradientStops.Add(new GradientStop(Color.FromRgb(0xF8, 0xFA, 0xFC), 0.0));
        bottomGrad.GradientStops.Add(new GradientStop(secondary, 1.0));
        bottomGrad.Freeze();

        SolidColorBrush bloomBrush = CreateFrozenBrush(WithAlpha(secondary, 0x3A));

        for (int i = 0; i < barCount; i++)
        {
            double t = (i + 0.5) / barCount;
            double peaks = 0.78 * Math.Exp(-Math.Pow((t - 0.30) * 4.4, 2.0))
                         + 0.92 * Math.Exp(-Math.Pow((t - 0.70) * 4.2, 2.0))
                         + 0.45 * Math.Exp(-Math.Pow((t - 0.50) * 5.0, 2.0));
            double detail = 0.48 + 0.52 * Math.Abs(Math.Sin(i * 1.9 + 0.3));
            double halfH = Math.Max(2.0, Math.Clamp(peaks * detail, 0.10, 1.0) * maxHalfH);
            double x = padX + (i * step) + ((step - barW) * 0.5);

            dc.DrawRoundedRectangle(bloomBrush, null, new Rect(x - 1.2, cy - halfH - 1.5, barW + 2.4, (halfH * 2.0) + 3.0), 2, 2);
            dc.DrawRoundedRectangle(topGrad, null, new Rect(x, cy - halfH, barW, halfH), barW * 0.4, barW * 0.4);
            dc.DrawRoundedRectangle(bottomGrad, null, new Rect(x, cy, barW, halfH), barW * 0.4, barW * 0.4);
        }

        // Luminous horizontal mirror axis
        Pen axisGlow = new(CreateFrozenBrush(WithAlpha(primary, 0x70)), 3.0);
        axisGlow.Freeze();
        Pen axisCore = new(CreateFrozenBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)), 1.0);
        axisCore.Freeze();
        dc.DrawLine(axisGlow, new Point(padX, cy), new Point(w - padX, cy));
        dc.DrawLine(axisCore, new Point(padX, cy), new Point(w - padX, cy));
    }

    private static void DrawParticleRingBokeh(DrawingContext dc, double w, double h, Color primary, Color secondary)
    {
        Point center = new(w * 0.5, h * 0.5);
        double ringR = Math.Min(w, h) * 0.28;

        // Warm/colored bokeh ring haze
        Pen hazePen = new(CreateFrozenBrush(WithAlpha(primary, 0x30)), Math.Max(6.0, ringR * 0.45));
        hazePen.Freeze();
        dc.DrawEllipse(null, hazePen, center, ringR, ringR);

        // Deterministic ring bokeh orbs + ambient micro-sparks
        const int orbCount = 46;
        for (int i = 0; i < orbCount; i++)
        {
            double u1 = Hash01(i * 17 + 3);
            double u2 = Hash01(i * 31 + 11);
            double u3 = Hash01(i * 53 + 7);

            double angle = (i / (double)orbCount) * Math.PI * 2.0 + ((u1 - 0.5) * 0.22);
            double radialJitter = (u2 - 0.5) * ringR * 0.55;
            double dist = ringR + radialJitter;
            Point pt = new(center.X + Math.Cos(angle) * dist, center.Y + Math.Sin(angle) * dist);

            Color orbColor = Blend(primary, secondary, u3);
            double coreR = 0.8 + (u1 * 1.9);
            double haloR = coreR * 2.6;

            dc.DrawEllipse(CreateFrozenBrush(WithAlpha(orbColor, 0x48)), null, pt, haloR, haloR);
            dc.DrawEllipse(CreateFrozenBrush(WithAlpha(Blend(orbColor, Colors.White, 0.45), 0xE8)), null, pt, coreR, coreR);
        }

        // Subtle drifting outer starfield specks
        const int sparkCount = 18;
        for (int i = 0; i < sparkCount; i++)
        {
            double sx = w * (0.08 + 0.84 * Hash01(i * 71 + 19));
            double sy = h * (0.08 + 0.84 * Hash01(i * 97 + 29));
            double sr = 0.65 + 0.8 * Hash01(i * 43 + 5);
            Color c = (i % 2 == 0) ? primary : secondary;
            dc.DrawEllipse(CreateFrozenBrush(WithAlpha(c, 0x88)), null, new Point(sx, sy), sr, sr);
        }
    }

    private static void DrawLiquidWaveCurves(DrawingContext dc, double w, double h, Color primary, Color secondary)
    {
        DrawRibbonWave(dc, w, h, phase: 0.2, freq: 1.55, ampScale: 0.27, yOffset: 0.54, strokeColor: secondary, fillAlpha: 0x36);
        DrawRibbonWave(dc, w, h, phase: 1.35, freq: 1.35, ampScale: 0.24, yOffset: 0.50, strokeColor: Blend(primary, secondary, 0.5), fillAlpha: 0x38);
        DrawRibbonWave(dc, w, h, phase: 2.35, freq: 1.75, ampScale: 0.22, yOffset: 0.56, strokeColor: primary, fillAlpha: 0x40);
    }

    private static void DrawRibbonWave(
        DrawingContext dc,
        double w,
        double h,
        double phase,
        double freq,
        double ampScale,
        double yOffset,
        Color strokeColor,
        byte fillAlpha)
    {
        const int samples = 36;
        double baseY = h * yOffset;
        double amp = h * ampScale;

        StreamGeometry fillGeom = new();
        StreamGeometry strokeGeom = new();

        using (StreamGeometryContext fctx = fillGeom.Open())
        using (StreamGeometryContext sctx = strokeGeom.Open())
        {
            for (int i = 0; i <= samples; i++)
            {
                double t = i / (double)samples;
                double x = t * w;
                double y = baseY - (Math.Sin((t * Math.PI * 2.0 * freq) + phase) * amp * (0.65 + 0.35 * Math.Sin(t * Math.PI)));
                Point pt = new(x, y);
                if (i == 0)
                {
                    fctx.BeginFigure(new Point(0, h), isFilled: true, isClosed: true);
                    fctx.LineTo(pt, isStroked: false, isSmoothJoin: false);
                    sctx.BeginFigure(pt, isFilled: false, isClosed: false);
                }
                else
                {
                    fctx.LineTo(pt, isStroked: false, isSmoothJoin: true);
                    sctx.LineTo(pt, isStroked: true, isSmoothJoin: true);
                }
            }

            fctx.LineTo(new Point(w, h), isStroked: false, isSmoothJoin: false);
        }

        fillGeom.Freeze();
        strokeGeom.Freeze();

        LinearGradientBrush ribbonFill = new(WithAlpha(strokeColor, fillAlpha), Color.FromArgb(0x04, strokeColor.R, strokeColor.G, strokeColor.B), new Point(0.5, 0), new Point(0.5, 1));
        ribbonFill.Freeze();
        dc.DrawGeometry(ribbonFill, null, fillGeom);

        Pen glowPen = new(CreateFrozenBrush(WithAlpha(strokeColor, 0x58)), 4.2) { LineJoin = PenLineJoin.Round };
        glowPen.Freeze();
        Pen crispPen = new(CreateFrozenBrush(Blend(strokeColor, Colors.White, 0.32)), 1.4) { LineJoin = PenLineJoin.Round };
        crispPen.Freeze();

        dc.DrawGeometry(null, glowPen, strokeGeom);
        dc.DrawGeometry(null, crispPen, strokeGeom);
    }

    private void DrawBrandingWatermark(DrawingContext dc, double w, double h, Color primary, Color secondary)
    {
        // Subtle corner framing lines
        Pen guidePen = new(CreateFrozenBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)), 1.0);
        guidePen.Freeze();
        double m = Math.Min(w, h) * 0.14;
        dc.DrawRectangle(null, guidePen, new Rect(m, m, w - (2 * m), h - (2 * m)));

        // Frosted watermark pill badge centered cleanly inside frame
        double pillW = Math.Clamp(w * 0.78, 54.0, w - 12.0);
        double pillH = Math.Min(h * 0.36, 22.0);
        Rect pill = new((w - pillW) * 0.5, (h - pillH) * 0.5, pillW, pillH);

        LinearGradientBrush pillBg = new(WithAlpha(secondary, 0x40), WithAlpha(primary, 0x26), new Point(0, 0), new Point(1, 1));
        pillBg.Freeze();
        Pen pillBorder = new(CreateFrozenBrush(WithAlpha(primary, 0xA8)), 1.0);
        pillBorder.Freeze();
        dc.DrawRoundedRectangle(pillBg, pillBorder, pill, pillH * 0.5, pillH * 0.5);

        // Stylized @STUDIO text + mini equalizer emblem centered inside pill without right-edge clipping
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        Typeface face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        FormattedText ft = new(
            "@STUDIO",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            face,
            Math.Clamp(pill.Height * 0.38, 7.0, 9.0),
            CreateFrozenBrush(Color.FromRgb(0xF1, 0xF5, 0xF9)),
            dpi);
        double emblemW = 10.0;
        double totalContentW = emblemW + 4.0 + ft.Width;
        double gx = pill.Left + Math.Max(6.0, (pill.Width - totalContentW) * 0.5);
        double gy = pill.Top + (pill.Height * 0.5);
        SolidColorBrush emblemBrush = CreateFrozenBrush(primary);
        double[] heights = [4.0, 8.0, 5.5];
        for (int i = 0; i < heights.Length; i++)
        {
            double bh = Math.Min(pill.Height - 8.0, heights[i]);
            dc.DrawRoundedRectangle(emblemBrush, null, new Rect(gx + (i * 3.0), gy - (bh * 0.5), 1.8, bh), 0.9, 0.9);
        }

        dc.DrawText(ft, new Point(gx + emblemW + 4.0, gy - (ft.Height * 0.5)));
    }

    private void DrawIntroOutroCard(DrawingContext dc, double w, double h, Color primary, Color secondary)
    {
        // Cinematic top & bottom letterbox strips
        double barH = h * 0.14;
        SolidColorBrush letterbox = CreateFrozenBrush(Color.FromArgb(0xB8, 0x05, 0x04, 0x08));
        dc.DrawRectangle(letterbox, null, new Rect(0, 0, w, barH));
        dc.DrawRectangle(letterbox, null, new Rect(0, h - barH, w, barH));

        string label = PresetName.Contains("outro", StringComparison.OrdinalIgnoreCase) ||
                       PresetName.Contains("credit", StringComparison.OrdinalIgnoreCase)
            ? "OUTRO"
            : PresetName.Contains("intro", StringComparison.OrdinalIgnoreCase)
                ? "INTRO"
                : "TITLE";

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        Typeface face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        FormattedText ft = new(
            label,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            face,
            Math.Clamp(h * 0.22, 10.0, 16.0),
            CreateFrozenBrush(Color.FromRgb(0xF8, 0xFA, 0xFC)),
            dpi);
        dc.DrawText(ft, new Point((w - ft.Width) * 0.5, (h * 0.42) - (ft.Height * 0.5)));

        // Glowing accent divider + mini keyframe fade line
        double lineY = h * 0.64;
        double linePad = w * 0.22;
        LinearGradientBrush ruleBrush = new(primary, secondary, new Point(0, 0.5), new Point(1, 0.5));
        ruleBrush.Freeze();
        Pen rulePen = new(ruleBrush, 1.5);
        rulePen.Freeze();
        dc.DrawLine(rulePen, new Point(linePad, lineY), new Point(w - linePad, lineY));

        // Mini start/end fade diamonds
        DrawMiniDiamond(dc, new Point(linePad, lineY), 3.0, primary);
        DrawMiniDiamond(dc, new Point(w - linePad, lineY), 3.0, secondary);
    }

    private static void DrawGlowFlare(DrawingContext dc, double w, double h, Color primary, Color secondary)
    {
        Point center = new(w * 0.5, h * 0.5);
        double maxR = Math.Min(w, h) * 0.46;

        // Multi-stop bloom aura
        RadialGradientBrush bloom = new()
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        bloom.GradientStops.Add(new GradientStop(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF), 0.0));
        bloom.GradientStops.Add(new GradientStop(WithAlpha(primary, 0xB8), 0.22));
        bloom.GradientStops.Add(new GradientStop(WithAlpha(secondary, 0x55), 0.55));
        bloom.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
        bloom.Freeze();
        dc.DrawEllipse(bloom, null, center, maxR, maxR);

        // Anamorphic horizontal light streak
        LinearGradientBrush streakGrad = new() { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        streakGrad.GradientStops.Add(new GradientStop(Color.FromArgb(0, primary.R, primary.G, primary.B), 0.0));
        streakGrad.GradientStops.Add(new GradientStop(WithAlpha(primary, 0xAA), 0.35));
        streakGrad.GradientStops.Add(new GradientStop(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF), 0.5));
        streakGrad.GradientStops.Add(new GradientStop(WithAlpha(secondary, 0xAA), 0.65));
        streakGrad.GradientStops.Add(new GradientStop(Color.FromArgb(0, secondary.R, secondary.G, secondary.B), 1.0));
        streakGrad.Freeze();

        dc.DrawRoundedRectangle(streakGrad, null, new Rect(w * 0.06, center.Y - 2.0, w * 0.88, 4.0), 2.0, 2.0);

        // Subtle diagonal flare cross
        Pen rayPen = new(CreateFrozenBrush(WithAlpha(primary, 0x60)), 1.0);
        rayPen.Freeze();
        double rayLen = maxR * 0.68;
        dc.DrawLine(rayPen, new Point(center.X - rayLen, center.Y - rayLen * 0.55), new Point(center.X + rayLen, center.Y + rayLen * 0.55));
        dc.DrawLine(rayPen, new Point(center.X - rayLen, center.Y + rayLen * 0.55), new Point(center.X + rayLen, center.Y - rayLen * 0.55));
    }

    private static void DrawMiniDiamond(DrawingContext dc, Point c, double r, Color fill)
    {
        StreamGeometry g = new();
        using (StreamGeometryContext ctx = g.Open())
        {
            ctx.BeginFigure(new Point(c.X, c.Y - r), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(c.X + r, c.Y), isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(c.X, c.Y + r), isStroked: false, isSmoothJoin: false);
            ctx.LineTo(new Point(c.X - r, c.Y), isStroked: false, isSmoothJoin: false);
        }
        g.Freeze();
        dc.DrawGeometry(CreateFrozenBrush(fill), null, g);
    }

    private static VisualArchetype ResolveArchetype(string? presetKind, string? presetName)
    {
        if (TryMatchArchetype(presetKind, out VisualArchetype fromKind))
        {
            return fromKind;
        }

        if (TryMatchArchetype(presetName, out VisualArchetype fromName))
        {
            return fromName;
        }

        string combined = $"{presetKind} {presetName}".Trim();
        if (TryMatchArchetype(combined, out VisualArchetype fromCombined))
        {
            return fromCombined;
        }

        return VisualArchetype.Spectrum;
    }

    private static bool TryMatchArchetype(string? text, out VisualArchetype archetype)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            archetype = default;
            return false;
        }

        if (ContainsAny(text, "dual", "mirror")) { archetype = VisualArchetype.DualSpectrum; return true; }
        if (ContainsAny(text, "liquid", "ribbon")) { archetype = VisualArchetype.LiquidWave; return true; }
        if (ContainsAny(text, "particle", "starfield", "bokeh", "spark")) { archetype = VisualArchetype.Particles; return true; }
        if (ContainsAny(text, "circle", "ring", "radial")) { archetype = VisualArchetype.Circle; return true; }
        if (ContainsAny(text, "waveform", "wave", "silk")) { archetype = VisualArchetype.Waveform; return true; }
        if (ContainsAny(text, "spectrum", "bar", "eq")) { archetype = VisualArchetype.Spectrum; return true; }
        if (ContainsAny(text, "brand", "watermark", "logo", "channel")) { archetype = VisualArchetype.Branding; return true; }
        if (ContainsAny(text, "intro", "outro", "title", "credit")) { archetype = VisualArchetype.IntroOutro; return true; }
        if (ContainsAny(text, "glow", "flash", "beat", "effect", "bloom", "flare", "vignette")) { archetype = VisualArchetype.GlowFlare; return true; }

        archetype = default;
        return false;
    }

    private static bool ContainsAny(string source, params string[] terms)
    {
        foreach (string term in terms)
        {
            if (source.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static Color ParseColorOrDefault(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        try
        {
            object? converted = ColorConverter.ConvertFromString(hex.Trim());
            if (converted is Color color)
            {
                return color;
            }
        }
        catch
        {
            // Ignore malformed color text; fall back cleanly.
        }

        return fallback;
    }

    private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    private static Color Blend(Color a, Color b, double t)
    {
        double clamped = Math.Clamp(t, 0.0, 1.0);
        return Color.FromArgb(
            (byte)Math.Round(a.A + (b.A - a.A) * clamped),
            (byte)Math.Round(a.R + (b.R - a.R) * clamped),
            (byte)Math.Round(a.G + (b.G - a.G) * clamped),
            (byte)Math.Round(a.B + (b.B - a.B) * clamped));
    }

    private static double Hash01(int seed)
    {
        unchecked
        {
            uint x = (uint)seed;
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return (x & 0x00FFFFFFu) / (double)0x01000000u;
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        SolidColorBrush brush = new(color);
        brush.Freeze();
        return brush;
    }
}
