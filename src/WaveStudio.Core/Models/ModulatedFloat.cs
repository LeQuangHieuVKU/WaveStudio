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
