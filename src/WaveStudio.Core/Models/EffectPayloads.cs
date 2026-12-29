namespace WaveStudio.Core.Models;

public enum EffectKind
{
    BassPulse,
    BeatFlash,
    Glow,
    Vignette
}

public enum EffectTargetMode
{
    AllBelow,
    SpecificTrack
}

public enum EffectBlendMode
{
    Add,
    Screen,
    Normal
}

public sealed class EffectTargeting
{
    public EffectTargetMode Mode { get; set; } = EffectTargetMode.AllBelow;
    public List<string> TargetTrackIds { get; set; } = [];
}

public sealed class EffectPayload
{
    public EffectKind Kind { get; set; } = EffectKind.BassPulse;
    public EffectTargeting Targeting { get; set; } = new();
    public string AudioSource { get; set; } = "ProjectAudio";

    // BassPulse parameters
    public FrequencyBand? FrequencyBand { get; set; }
    public ModulatedFloat? Sensitivity { get; set; }
    public ModulatedFloat? Intensity { get; set; }
    public ModulatedFloat? MinScale { get; set; }
    public ModulatedFloat? MaxScale { get; set; }
    public double? AttackMs { get; set; }
    public double? ReleaseMs { get; set; }
    public double? Smoothing { get; set; }

    // BeatFlash parameters
    public double? BeatSensitivity { get; set; }
    public double? FlashDurationMs { get; set; }
    public ModulatedFloat? FlashIntensity { get; set; }
    public double? FadeOutMs { get; set; }
    public EasingKind? FadeOutCurve { get; set; }
    public string? Color { get; set; }
    public EffectBlendMode? BlendMode { get; set; }

    // Glow / Vignette parameters
    public double? RadiusPx { get; set; }
    public double? Threshold { get; set; }
    public double? Softness { get; set; }

    public static EffectPayload CreateBassPulse(EffectTargeting? targeting = null) => new()
    {
        Kind = EffectKind.BassPulse,
        Targeting = targeting ?? new EffectTargeting { Mode = EffectTargetMode.AllBelow },
        AudioSource = "ProjectAudio",
        FrequencyBand = Models.FrequencyBand.Bass,
        Sensitivity = ModulatedFloat.From(1.2),
        Intensity = ModulatedFloat.From(0.85),
        MinScale = ModulatedFloat.From(1.0),
        MaxScale = ModulatedFloat.From(1.08),
        AttackMs = 20,
        ReleaseMs = 180,
        Smoothing = 0.35
    };

    public static EffectPayload CreateBeatFlash(EffectTargeting? targeting = null) => new()
    {
        Kind = EffectKind.BeatFlash,
        Targeting = targeting ?? new EffectTargeting { Mode = EffectTargetMode.AllBelow },
        AudioSource = "ProjectAudio",
        BeatSensitivity = 0.65,
        FlashDurationMs = 140,
        FlashIntensity = ModulatedFloat.From(0.35),
        FadeOutMs = 120,
        FadeOutCurve = EasingKind.EaseOut,
        Color = "#FFFFFF",
        BlendMode = EffectBlendMode.Add
    };

    public static EffectPayload CreateGlow(EffectTargeting? targeting = null) => new()
    {
        Kind = EffectKind.Glow,
        Targeting = targeting ?? new EffectTargeting { Mode = EffectTargetMode.AllBelow },
        Intensity = ModulatedFloat.From(0.85),
        RadiusPx = 6.0,
        Threshold = 0.35
    };

    public static EffectPayload CreateVignette(EffectTargeting? targeting = null) => new()
    {
        Kind = EffectKind.Vignette,
        Targeting = targeting ?? new EffectTargeting { Mode = EffectTargetMode.AllBelow },
        Intensity = ModulatedFloat.From(0.55),
        Softness = 0.55
    };
}
