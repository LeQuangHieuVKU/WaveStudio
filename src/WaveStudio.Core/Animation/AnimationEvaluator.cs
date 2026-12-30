using WaveStudio.Core.Models;

namespace WaveStudio.Core.Animation;

public static class AnimationEvaluator
{
    private const double BezierEpsilon = 1e-7;
    private const int NewtonIterations = 8;
    private const int BisectionIterations = 64;

    /// <summary>
    /// Evaluates an <see cref="AnimationTrack"/> at <paramref name="clipLocalUs"/>.
    /// Zero heap allocations on the sorted hot path when returning an existing keyframe value.
    /// </summary>
    public static AnimationValue EvaluateTrack(AnimationTrack track, long clipLocalUs, AnimationValue fallback)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(fallback);

        List<Keyframe> keyframes = track.Keyframes;
        int count = keyframes.Count;
        if (count == 0)
        {
            return fallback;
        }

        if (count == 1)
        {
            return keyframes[0].Value;
        }

        // Fast O(n) sorted check avoids any allocation on the hot path.
        if (IsSortedAscending(keyframes))
        {
            return EvaluateSorted(keyframes, track.ValueType, track.ExtrapolationBefore, track.ExtrapolationAfter, clipLocalUs);
        }

        // Fallback for hand-edited unsorted JSON.
        var sorted = new List<Keyframe>(keyframes);
        sorted.Sort(static (a, b) => a.TimeUs.CompareTo(b.TimeUs));
        return EvaluateSorted(sorted, track.ValueType, track.ExtrapolationBefore, track.ExtrapolationAfter, clipLocalUs);
    }

    /// <summary>
    /// Evaluates a clip's property deterministically using the canonical composition order:
    /// Static Base -&gt; Keyframe (v2 Clip.Animation track, falling back to legacy ModulatedFloat.Keyframes) -&gt; Audio Modulation.
    /// </summary>
    public static AnimationValue EvaluateClipProperty(Clip clip, string propertyId, AnimationEvaluationContext ctx)
    {
        ArgumentNullException.ThrowIfNull(clip);

        if (!PropertyRegistry.TryGet(propertyId, out PropertyDefinition def))
        {
            return AnimationValue.FromFloat(0.0);
        }

        if (!def.IsSupportedByClip(clip))
        {
            return def.DefaultValue;
        }

        AnimationValue staticBase = def.ReadStaticValue(clip);
        long localUs = ctx.ClipLocalUs;

        AnimationValue keyframed;
        AnimationTrack? track = clip.Animation?.GetTrack(propertyId);
        if (track is not null && track.Keyframes.Count > 0)
        {
            keyframed = EvaluateTrack(track, localUs, staticBase);
        }
        else
        {
            keyframed = EvaluateLegacyKeyframesOrStatic(clip, propertyId, localUs, staticBase);
        }

        return ApplyAudioModulation(clip, propertyId, keyframed, ctx);
    }

    /// <summary>
    /// Solves the 1D cubic Bezier easing function y(t) for x(u) = t with P0=(0,0), P1=(x1,y1), P2=(x2,y2), P3=(1,1).
    /// Uses 8-iteration Newton-Raphson with bisection fallback to &lt; 1e-7 accuracy.
    /// </summary>
    public static double SolveCubicBezier(double t, double x1, double y1, double x2, double y2)
    {
        if (t <= 0.0)
        {
            return 0.0;
        }

        if (t >= 1.0)
        {
            return 1.0;
        }

        x1 = EasingDefinition.ClampX(x1, 0.0);
        x2 = EasingDefinition.ClampX(x2, 1.0);
        y1 = EasingDefinition.ClampY(y1, 0.0);
        y2 = EasingDefinition.ClampY(y2, 1.0);

        if (Math.Abs(x1 - y1) < 1e-12 && Math.Abs(x2 - y2) < 1e-12)
        {
            return t;
        }

        double cx = 3.0 * x1;
        double bx = 3.0 * (x2 - x1) - cx;
        double ax = 1.0 - cx - bx;

        double cy = 3.0 * y1;
        double by = 3.0 * (y2 - y1) - cy;
        double ay = 1.0 - cy - by;

        double u = t;
        bool converged = false;

        for (int i = 0; i < NewtonIterations; i++)
        {
            double x = ((ax * u + bx) * u + cx) * u;
            double err = x - t;
            if (Math.Abs(err) < BezierEpsilon)
            {
                converged = true;
                break;
            }

            double dx = (3.0 * ax * u + 2.0 * bx) * u + cx;
            if (Math.Abs(dx) < 1e-9)
            {
                break;
            }

            double next = u - err / dx;
            if (next < 0.0 || next > 1.0)
            {
                break;
            }

            u = next;
        }

        if (!converged)
        {
            double lo = 0.0;
            double hi = 1.0;
            u = t;

            for (int i = 0; i < BisectionIterations; i++)
            {
                double x = ((ax * u + bx) * u + cx) * u;
                double err = x - t;
                if (Math.Abs(err) < BezierEpsilon || (hi - lo) < BezierEpsilon)
                {
                    break;
                }

                if (err < 0.0)
                {
                    lo = u;
                }
                else
                {
                    hi = u;
                }

                u = 0.5 * (lo + hi);
            }
        }

        return ((ay * u + by) * u + cy) * u;
    }

    public static double EvaluateEasing(double t, InterpolationMode interpolation, EasingDefinition? easing)
    {
        double clampedT = Math.Clamp(t, 0.0, 1.0);
        if (interpolation == InterpolationMode.Hold || easing?.Preset == EasingPreset.Hold)
        {
            return clampedT >= 1.0 ? 1.0 : 0.0;
        }

        if (interpolation == InterpolationMode.Linear || easing is null || easing.Preset == EasingPreset.Linear)
        {
            return clampedT;
        }

        return SolveCubicBezier(clampedT, easing.X1, easing.Y1, easing.X2, easing.Y2);
    }

    /// <summary>
    /// Samples an easing curve into (T, Value) points in [0, 1] for UI curve editor rendering.
    /// </summary>
    public static (double T, double Value)[] SampleBezierCurve(EasingDefinition easing, int steps = 32)
    {
        ArgumentNullException.ThrowIfNull(easing);
        int clampedSteps = Math.Clamp(steps, 2, 512);
        var points = new (double T, double Value)[clampedSteps + 1];

        InterpolationMode mode = easing.Preset switch
        {
            EasingPreset.Hold => InterpolationMode.Hold,
            EasingPreset.Linear => InterpolationMode.Linear,
            _ => InterpolationMode.CubicBezier
        };

        for (int i = 0; i <= clampedSteps; i++)
        {
            double t = (double)i / clampedSteps;
            double v = EvaluateEasing(t, mode, easing);
            points[i] = (t, v);
        }

        return points;
    }

    /// <summary>
    /// Interpolates two hex colors in linear-light RGB space (IEC 61966-2-1 sRGB transfer) with linear alpha.
    /// Preserves 8-digit #RRGGBBAA when alpha &lt; 255 or either endpoint explicitly carries alpha.
    /// </summary>
    public static string InterpolateColorHex(string? colorA, string? colorB, double t)
    {
        AnimationValue.TryParseColorHex(colorA, out byte r1, out byte g1, out byte b1, out byte a1, out bool hasAlpha1);
        AnimationValue.TryParseColorHex(colorB, out byte r2, out byte g2, out byte b2, out byte a2, out bool hasAlpha2);

        double r1Lin = SrgbToLinear(r1 / 255.0);
        double g1Lin = SrgbToLinear(g1 / 255.0);
        double b1Lin = SrgbToLinear(b1 / 255.0);

        double r2Lin = SrgbToLinear(r2 / 255.0);
        double g2Lin = SrgbToLinear(g2 / 255.0);
        double b2Lin = SrgbToLinear(b2 / 255.0);

        double rLin = Math.Clamp(r1Lin + (r2Lin - r1Lin) * t, 0.0, 1.0);
        double gLin = Math.Clamp(g1Lin + (g2Lin - g1Lin) * t, 0.0, 1.0);
        double bLin = Math.Clamp(b1Lin + (b2Lin - b1Lin) * t, 0.0, 1.0);

        double a1Norm = a1 / 255.0;
        double a2Norm = a2 / 255.0;
        double aNorm = Math.Clamp(a1Norm + (a2Norm - a1Norm) * t, 0.0, 1.0);

        byte r = QuantizeByte(LinearToSrgb(rLin));
        byte g = QuantizeByte(LinearToSrgb(gLin));
        byte b = QuantizeByte(LinearToSrgb(bLin));
        byte a = QuantizeByte(aNorm);

        return AnimationValue.FormatColorHex(r, g, b, a, forceIncludeAlpha: hasAlpha1 || hasAlpha2);
    }

    private static AnimationValue EvaluateSorted(
        List<Keyframe> keyframes,
        PropertyValueType valueType,
        ExtrapolationMode beforeMode,
        ExtrapolationMode afterMode,
        long clipLocalUs)
    {
        int count = keyframes.Count;
        Keyframe first = keyframes[0];
        Keyframe last = keyframes[count - 1];
        long firstTime = first.TimeUs;
        long lastTime = last.TimeUs;
        long span = lastTime - firstTime;

        if (span <= 0)
        {
            return clipLocalUs >= lastTime ? last.Value : first.Value;
        }

        long mappedUs = clipLocalUs;
        if (clipLocalUs < firstTime)
        {
            if (beforeMode == ExtrapolationMode.Hold)
            {
                return first.Value;
            }

            mappedUs = MapExtrapolatedTime(clipLocalUs, firstTime, lastTime, span, beforeMode);
        }
        else if (clipLocalUs > lastTime)
        {
            if (afterMode == ExtrapolationMode.Hold)
            {
                return last.Value;
            }

            mappedUs = MapExtrapolatedTime(clipLocalUs, firstTime, lastTime, span, afterMode);
        }

        if (mappedUs <= firstTime)
        {
            return first.Value;
        }

        if (mappedUs >= lastTime)
        {
            return last.Value;
        }

        // Binary search for first index with TimeUs > mappedUs.
        int lo = 0;
        int hi = count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (keyframes[mid].TimeUs <= mappedUs)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        int rightIdx = lo;
        int leftIdx = rightIdx - 1;
        Keyframe a = keyframes[leftIdx];
        Keyframe b = keyframes[rightIdx];

        if (mappedUs == a.TimeUs)
        {
            return a.Value;
        }

        if (mappedUs == b.TimeUs)
        {
            return b.Value;
        }

        if (valueType is PropertyValueType.Bool or PropertyValueType.Enum ||
            a.Interpolation == InterpolationMode.Hold ||
            a.Easing.Preset == EasingPreset.Hold)
        {
            return a.Value;
        }

        double segSpan = b.TimeUs - a.TimeUs;
        if (segSpan <= 0.0)
        {
            return b.Value;
        }

        double t = (mappedUs - a.TimeUs) / segSpan;
        double eased = EvaluateEasing(t, a.Interpolation, a.Easing);

        return InterpolateValues(valueType, a.Value, b.Value, eased);
    }

    private static long MapExtrapolatedTime(
        long timeUs,
        long firstTime,
        long lastTime,
        long span,
        ExtrapolationMode mode)
    {
        if (mode == ExtrapolationMode.Loop)
        {
            long delta = timeUs - firstTime;
            long rem = delta % span;
            if (rem < 0)
            {
                rem += span;
            }

            return firstTime + rem;
        }

        // PingPong
        long period = span * 2L;
        if (period <= 0)
        {
            // Overflow guard for extreme spans.
            return timeUs < firstTime ? firstTime : lastTime;
        }

        long deltaPp = timeUs - firstTime;
        long cycle = deltaPp % period;
        if (cycle < 0)
        {
            cycle += period;
        }

        return cycle <= span ? firstTime + cycle : lastTime - (cycle - span);
    }

    private static AnimationValue InterpolateValues(
        PropertyValueType valueType,
        AnimationValue a,
        AnimationValue b,
        double eased) => valueType switch
    {
        PropertyValueType.Float => AnimationValue.FromFloat(
            (a.FloatValue ?? 0.0) + ((b.FloatValue ?? 0.0) - (a.FloatValue ?? 0.0)) * eased),

        PropertyValueType.Vector2 => AnimationValue.FromVector2(
            (a.X ?? 0.0) + ((b.X ?? 0.0) - (a.X ?? 0.0)) * eased,
            (a.Y ?? 0.0) + ((b.Y ?? 0.0) - (a.Y ?? 0.0)) * eased),

        PropertyValueType.Color => AnimationValue.FromColor(
            InterpolateColorHex(a.ColorHex, b.ColorHex, eased)),

        PropertyValueType.Bool => a,
        PropertyValueType.Enum => a,
        _ => a
    };

    private static AnimationValue EvaluateLegacyKeyframesOrStatic(
        Clip clip,
        string propertyId,
        long clipLocalUs,
        AnimationValue staticBase)
    {
        switch (propertyId)
        {
            case "transform.position":
                if (clip.Transform is { } trPos && (trPos.X.Keyframes.Count > 0 || trPos.Y.Keyframes.Count > 0))
                {
                    return AnimationValue.FromVector2(
                        trPos.X.EvaluateAt(clipLocalUs),
                        trPos.Y.EvaluateAt(clipLocalUs));
                }

                return staticBase;

            case "transform.scale":
                if (clip.Transform is { } trScale &&
                    (trScale.Scale.Keyframes.Count > 0 || (trScale.ScaleY?.Keyframes.Count ?? 0) > 0))
                {
                    double sx = trScale.Scale.EvaluateAt(clipLocalUs);
                    double sy = trScale.ScaleY is not null ? trScale.ScaleY.EvaluateAt(clipLocalUs) : sx;
                    return AnimationValue.FromVector2(sx, sy);
                }

                return staticBase;

            default:
                ModulatedFloat? mod = ResolveModulatedFloat(clip, propertyId);
                if (mod is not null && mod.Keyframes.Count > 0)
                {
                    return AnimationValue.FromFloat(mod.EvaluateAt(clipLocalUs));
                }

                return staticBase;
        }
    }

    private static AnimationValue ApplyAudioModulation(
        Clip clip,
        string propertyId,
        AnimationValue value,
        AnimationEvaluationContext ctx)
    {
        switch (propertyId)
        {
            case "transform.position":
                if (clip.Transform is { } trPos && (trPos.X.Modulations.Count > 0 || trPos.Y.Modulations.Count > 0))
                {
                    double x = ApplyModulations(value.X ?? 0.5, trPos.X.Modulations, ctx);
                    double y = ApplyModulations(value.Y ?? 0.5, trPos.Y.Modulations, ctx);
                    return AnimationValue.FromVector2(x, y);
                }

                return value;

            case "transform.scale":
                if (clip.Transform is { } trScale &&
                    (trScale.Scale.Modulations.Count > 0 || (trScale.ScaleY?.Modulations.Count ?? 0) > 0))
                {
                    double sx = ApplyModulations(value.X ?? 1.0, trScale.Scale.Modulations, ctx);
                    List<FloatModulation> yMods = trScale.ScaleY is not null ? trScale.ScaleY.Modulations : trScale.Scale.Modulations;
                    double sy = ApplyModulations(value.Y ?? sx, yMods, ctx);
                    return AnimationValue.FromVector2(sx, sy);
                }

                return value;

            default:
                ModulatedFloat? mod = ResolveModulatedFloat(clip, propertyId);
                if (mod is not null && mod.Modulations.Count > 0)
                {
                    double modulated = ApplyModulations(value.FloatValue ?? 0.0, mod.Modulations, ctx);
                    return AnimationValue.FromFloat(modulated);
                }

                return value;
        }
    }

    private static double ApplyModulations(double baseValue, List<FloatModulation> modulations, AnimationEvaluationContext ctx)
    {
        double result = baseValue;
        for (int i = 0; i < modulations.Count; i++)
        {
            FloatModulation m = modulations[i];
            double sig = m.Source switch
            {
                AudioModulationSource.AudioBass => ctx.Bass,
                AudioModulationSource.AudioMid => ctx.Mid,
                AudioModulationSource.AudioTreble => ctx.Treble,
                AudioModulationSource.FullSpectrum => (ctx.Bass + ctx.Mid + ctx.Treble) / 3.0,
                AudioModulationSource.Beat => ctx.BeatPulse,
                _ => 0.0
            };

            result += sig * m.Amount;
            if (m.Min <= m.Max && (m.Min != 0.0 || m.Max != 0.0))
            {
                result = Math.Clamp(result, m.Min, m.Max);
            }
        }

        return result;
    }

    internal static ModulatedFloat? ResolveModulatedFloat(Clip clip, string propertyId) => propertyId switch
    {
        "transform.rotation" => clip.Transform?.Rotation,
        "transform.opacity" => clip.Transform?.Opacity,
        "visualizer.sensitivity" => clip.Visualizer?.Sensitivity,
        "visualizer.intensity" => clip.Visualizer?.Intensity,
        "effect.bassPulse.sensitivity" => clip.Effect?.Kind == EffectKind.BassPulse ? clip.Effect.Sensitivity : null,
        "effect.bassPulse.intensity" => clip.Effect?.Kind == EffectKind.BassPulse ? clip.Effect.Intensity : null,
        "effect.bassPulse.minScale" => clip.Effect?.Kind == EffectKind.BassPulse ? clip.Effect.MinScale : null,
        "effect.bassPulse.maxScale" => clip.Effect?.Kind == EffectKind.BassPulse ? clip.Effect.MaxScale : null,
        "effect.beatFlash.intensity" => clip.Effect?.Kind == EffectKind.BeatFlash ? clip.Effect.FlashIntensity : null,
        "effect.glow.intensity" => clip.Effect?.Kind == EffectKind.Glow ? clip.Effect.Intensity : null,
        "effect.vignette.intensity" => clip.Effect?.Kind == EffectKind.Vignette ? clip.Effect.Intensity : null,
        _ => null
    };

    private static bool IsSortedAscending(List<Keyframe> keyframes)
    {
        for (int i = 1; i < keyframes.Count; i++)
        {
            if (keyframes[i].TimeUs < keyframes[i - 1].TimeUs)
            {
                return false;
            }
        }

        return true;
    }

    private static double SrgbToLinear(double c) =>
        c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    private static double LinearToSrgb(double c) =>
        c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1.0 / 2.4) - 0.055;

    private static byte QuantizeByte(double normalized) =>
        (byte)Math.Clamp((int)Math.Round(normalized * 255.0, MidpointRounding.AwayFromZero), 0, 255);
}
