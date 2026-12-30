namespace WaveStudio.Core.Models;

public enum VisualizerStyle
{
    Circle,
    Spectrum,
    Waveform,
    Particles
}

public enum FrequencyBand
{
    Bass,
    Mid,
    Treble,
    FullSpectrum
}

public sealed class VisualizerPayload
{
    public VisualizerStyle Style { get; set; } = VisualizerStyle.Circle;
    public string PrimaryColor { get; set; } = "#FFFFFF";
    public string SecondaryColor { get; set; } = "#3B82F6";
    public double Size { get; set; } = 0.42;
    public int BarCount { get; set; } = 64;
    public double BarThickness { get; set; } = 4.0;
    public double BarGap { get; set; } = 2.0;
    public double CornerRadius { get; set; } = 2.0;
    public bool Mirrored { get; set; }
    public bool FlipInput { get; set; }
    public bool LinearFrequency { get; set; }
    public bool Hollow { get; set; }
    public bool Filled { get; set; }
    public double? LineThickness { get; set; }
    public double? Amplitude { get; set; }
    public string AudioSource { get; set; } = "ProjectAudio";
    public FrequencyBand FrequencyBand { get; set; } = FrequencyBand.FullSpectrum;
    public int FrequencyMinHz { get; set; } = 30;
    public int FrequencyMaxHz { get; set; } = 12000;
    public ModulatedFloat Sensitivity { get; set; } = ModulatedFloat.From(1.0);
    public double Smoothing { get; set; } = 0.45;
    public ModulatedFloat Intensity { get; set; } = ModulatedFloat.From(1.0);
}
