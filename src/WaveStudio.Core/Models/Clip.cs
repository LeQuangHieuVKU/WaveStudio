using System.Text.Json.Serialization;
using WaveStudio.Core.Animation;

namespace WaveStudio.Core.Models;

public enum TimingBehavior
{
    FixedDuration,
    FullTrack
}

public enum EndBehavior
{
    Loop,
    HoldLastFrame,
    StopHide
}

public enum FitMode
{
    Cover,
    Contain,
    Stretch,
    Custom
}

public sealed class CropRect
{
    public double Top { get; set; }
    public double Right { get; set; }
    public double Bottom { get; set; }
    public double Left { get; set; }
}

public sealed class Transform2D
{
    public ModulatedFloat X { get; set; } = ModulatedFloat.From(0.5);
    public ModulatedFloat Y { get; set; } = ModulatedFloat.From(0.5);
    public ModulatedFloat Scale { get; set; } = ModulatedFloat.From(1.0);
    public ModulatedFloat? ScaleY { get; set; }
    public ModulatedFloat Rotation { get; set; } = ModulatedFloat.From(0.0);
    public ModulatedFloat Opacity { get; set; } = ModulatedFloat.From(1.0);
    public double AnchorX { get; set; } = 0.5;
    public double AnchorY { get; set; } = 0.5;
    public double SkewX { get; set; } = 0.0;
    public double SkewY { get; set; } = 0.0;
}

public sealed class VideoAudioSettings
{
    public bool Enabled { get; set; } = false;
    public double Volume { get; set; } = 1.0;
    public bool IncludeInAnalysisMix { get; set; } = false;
}

public sealed class ImageFilterSettings
{
    public double Brightness { get; set; } = 0.0;
    public double Contrast { get; set; } = 1.0;
    public double Saturation { get; set; } = 1.0;
    public double BlurRadiusPx { get; set; } = 0.0;
    public double HueDegrees { get; set; } = 0.0;
    public string TintColor { get; set; } = "#FFFFFF00";
    public bool CircularMask { get; set; } = false;
    public double CornerRadius { get; set; } = 0.0;
    public bool BlackKeyAlpha { get; set; } = false;
    public EffectBlendMode BlendMode { get; set; } = EffectBlendMode.Normal;
}

public sealed class Clip
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public TrackType Type { get; set; }
    public string? AssetId { get; set; }
    public bool Enabled { get; set; } = true;
    public long StartUs { get; set; }
    public long DurationUs { get; set; }
    public long SourceInUs { get; set; }
    public long SourceOutUs { get; set; }
    public TimingBehavior TimingBehavior { get; set; } = TimingBehavior.FixedDuration;
    public EndBehavior EndBehavior { get; set; } = EndBehavior.Loop;
    public FitMode? FitMode { get; set; }
    public CropRect? Crop { get; set; }
    public double? PlaybackSpeed { get; set; }
    public double? Volume { get; set; }
    public VideoAudioSettings? VideoAudio { get; set; }
    public Transform2D? Transform { get; set; }
    public VisualizerPayload? Visualizer { get; set; }
    public EffectPayload? Effect { get; set; }
    public TextPayload? Text { get; set; }
    public ImageFilterSettings? ImageFilter { get; set; }
    public ClipAnimation? Animation { get; set; }

    [JsonIgnore]
    public long EndUs => StartUs + DurationUs;
}
