namespace WaveStudio.Core.Models;

public enum AudioModulationSource
{
    AudioBass,
    AudioMid,
    AudioTreble,
    FullSpectrum,
    Beat
}

public enum EasingKind
{
    Linear,
    EaseIn,
    EaseOut,
    EaseInOut
}

public sealed class FloatModulation
{
    public AudioModulationSource Source { get; set; } = AudioModulationSource.AudioBass;
    public double Amount { get; set; }
    public double Min { get; set; }
    public double Max { get; set; } = 1.0;
    public double Smoothing { get; set; } = 0.3;
}

public sealed class FloatKeyframe
{
    public long TimeUs { get; set; }
    public double Value { get; set; }
    public EasingKind Easing { get; set; } = EasingKind.EaseInOut;
}

public sealed class ModulatedFloat
{
    public double Value { get; set; }
    public List<FloatModulation> Modulations { get; set; } = [];
    public List<FloatKeyframe> Keyframes { get; set; } = [];

    public static ModulatedFloat From(double value) => new() { Value = value };

    public double EvaluateAt(long clipLocalUs)
    {
        if (Keyframes.Count == 0)
        {
            return Value;
        }

        if (Keyframes.Count == 1)
        {
            return Keyframes[0].Value;
        }

        List<FloatKeyframe> sorted = Keyframes.OrderBy(k => k.TimeUs).ToList();
        if (clipLocalUs <= sorted[0].TimeUs)
        {
            return sorted[0].Value;
        }

        FloatKeyframe last = sorted[^1];
        if (clipLocalUs >= last.TimeUs)
        {
            return last.Value;
        }

        int hi = 1;
        while (hi < sorted.Count && sorted[hi].TimeUs <= clipLocalUs)
        {
            hi++;
        }

        FloatKeyframe a = sorted[hi - 1];
        FloatKeyframe b = sorted[hi];
        double span = b.TimeUs - a.TimeUs;
        if (span <= 0.0)
        {
            return b.Value;
        }

        double t = Math.Clamp((clipLocalUs - a.TimeUs) / span, 0.0, 1.0);
        double eased = ApplyEasing(t, b.Easing);
        return a.Value + (b.Value - a.Value) * eased;
    }

    public double EvaluateModulated(long clipLocalUs, double bass, double mid, double treble, double beatPulse = 0.0)
    {
        double result = EvaluateAt(clipLocalUs);
        foreach (FloatModulation m in Modulations)
        {
            double sig = m.Source switch
            {
                AudioModulationSource.AudioBass => bass,
                AudioModulationSource.AudioMid => mid,
                AudioModulationSource.AudioTreble => treble,
                AudioModulationSource.FullSpectrum => (bass + mid + treble) / 3.0,
                AudioModulationSource.Beat => beatPulse,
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

    public void UpsertKeyframe(long timeUs, double value, EasingKind easing = EasingKind.EaseInOut)
    {
        long clamped = Math.Max(0, timeUs);
        FloatKeyframe? existing = Keyframes.FirstOrDefault(k => Math.Abs(k.TimeUs - clamped) <= 10_000);
        if (existing is not null)
        {
            existing.TimeUs = clamped;
            existing.Value = value;
            existing.Easing = easing;
        }
        else
        {
            Keyframes.Add(new FloatKeyframe { TimeUs = clamped, Value = value, Easing = easing });
        }

        Keyframes.Sort((a, b) => a.TimeUs.CompareTo(b.TimeUs));
    }

    public bool RemoveKeyframe(long timeUs)
    {
        int idx = Keyframes.FindIndex(k => Math.Abs(k.TimeUs - timeUs) <= 10_000);
        if (idx < 0)
        {
            return false;
        }

        Keyframes.RemoveAt(idx);
        return true;
    }

    public static double ApplyEasing(double t, EasingKind easing) => easing switch
    {
        EasingKind.Linear => t,
        EasingKind.EaseIn => t * t * t,
        EasingKind.EaseOut => 1.0 - Math.Pow(1.0 - t, 3.0),
        _ => t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0
    };

    public ModulatedFloat Clone() => new()
    {
        Value = Value,
        Modulations = Modulations.Select(m => new FloatModulation
        {
            Source = m.Source,
            Amount = m.Amount,
            Min = m.Min,
            Max = m.Max,
            Smoothing = m.Smoothing
        }).ToList(),
        Keyframes = Keyframes.Select(k => new FloatKeyframe
        {
            TimeUs = k.TimeUs,
            Value = k.Value,
            Easing = k.Easing
        }).ToList()
    };
}
