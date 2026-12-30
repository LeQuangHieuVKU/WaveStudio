using WaveStudio.Core.Models;

namespace WaveStudio.Core.Animation;

public enum PropertyCategory
{
    Transform,
    Appearance,
    Effects
}

public sealed record PropertyDefinition(
    string PropertyId,
    string DisplayName,
    PropertyCategory Category,
    PropertyValueType ValueType,
    AnimationValue DefaultValue,
    double Min,
    double Max,
    double Step,
    string Unit,
    IReadOnlyList<InterpolationMode> AllowedInterpolations,
    bool SupportsAutoKeyframe,
    bool SupportsKeyframes,
    IReadOnlyList<string>? EnumValues,
    Func<Clip, bool> IsSupportedByClip,
    Func<Clip, AnimationValue> ReadStaticValue,
    Action<Clip, AnimationValue> WriteStaticValue);

public static class PropertyRegistry
{
    private static readonly IReadOnlyList<InterpolationMode> ContinuousInterpolations =
        [InterpolationMode.Linear, InterpolationMode.CubicBezier, InterpolationMode.Hold];

    private static readonly IReadOnlyList<InterpolationMode> DiscreteInterpolations =
        [InterpolationMode.Hold];

    private static readonly IReadOnlyList<string> EffectBlendModeNames =
        [nameof(EffectBlendMode.Add), nameof(EffectBlendMode.Screen), nameof(EffectBlendMode.Normal)];

    private static readonly IReadOnlyList<PropertyDefinition> Definitions = BuildDefinitions();
    private static readonly Dictionary<string, PropertyDefinition> ById =
        Definitions.ToDictionary(d => d.PropertyId, StringComparer.Ordinal);

    public static IReadOnlyList<PropertyDefinition> All => Definitions;

    public static bool TryGet(string propertyId, out PropertyDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(propertyId))
        {
            definition = null!;
            return false;
        }

        return ById.TryGetValue(propertyId, out definition!);
    }

    public static IReadOnlyList<PropertyDefinition> GetSupportedProperties(Clip clip)
    {
        ArgumentNullException.ThrowIfNull(clip);

        var supported = new List<PropertyDefinition>(16);
        for (int i = 0; i < Definitions.Count; i++)
        {
            PropertyDefinition def = Definitions[i];
            if (def.IsSupportedByClip(clip))
            {
                supported.Add(def);
            }
        }

        return supported;
    }

    public static AnimationValue ClampValue(PropertyDefinition def, AnimationValue value)
    {
        ArgumentNullException.ThrowIfNull(def);
        ArgumentNullException.ThrowIfNull(value);

        return def.ValueType switch
        {
            PropertyValueType.Float => AnimationValue.FromFloat(
                ClampFinite(value.FloatValue ?? def.DefaultValue.FloatValue ?? 0.0, def.Min, def.Max, def.DefaultValue.FloatValue ?? 0.0)),

            PropertyValueType.Vector2 => AnimationValue.FromVector2(
                ClampFinite(value.X ?? def.DefaultValue.X ?? 0.0, def.Min, def.Max, def.DefaultValue.X ?? 0.0),
                ClampFinite(value.Y ?? def.DefaultValue.Y ?? 0.0, def.Min, def.Max, def.DefaultValue.Y ?? 0.0)),

            PropertyValueType.Color => AnimationValue.FromColor(
                AnimationValue.NormalizeColorHex(value.ColorHex, def.DefaultValue.ColorHex ?? "#FFFFFF")),

            PropertyValueType.Bool => AnimationValue.FromBool(
                value.BoolValue ?? def.DefaultValue.BoolValue ?? false),

            PropertyValueType.Enum => AnimationValue.FromEnum(
                ResolveEnumValue(def, value.EnumValue)),

            _ => def.DefaultValue.Clone()
        };
    }

    public static Keyframe ValidateKeyframe(PropertyDefinition def, Keyframe keyframe)
    {
        ArgumentNullException.ThrowIfNull(def);
        ArgumentNullException.ThrowIfNull(keyframe);

        InterpolationMode interp = keyframe.Interpolation;
        if (!ContainsInterpolation(def.AllowedInterpolations, interp))
        {
            interp = def.AllowedInterpolations.Count > 0
                ? def.AllowedInterpolations[0]
                : InterpolationMode.Hold;
        }

        EasingDefinition easing = interp switch
        {
            InterpolationMode.Hold => EasingDefinition.Hold,
            InterpolationMode.Linear => EasingDefinition.Linear,
            _ => keyframe.Easing is not null ? keyframe.Easing.Clone() : EasingDefinition.EaseInOut
        };

        return new Keyframe
        {
            Id = string.IsNullOrWhiteSpace(keyframe.Id) ? Keyframe.CreateId() : keyframe.Id,
            TimeUs = Math.Max(0L, keyframe.TimeUs),
            Value = ClampValue(def, keyframe.Value ?? def.DefaultValue),
            Interpolation = interp,
            Easing = easing,
            ExtensionData = EasingDefinition.CloneExtensionData(keyframe.ExtensionData)
        };
    }

    private static bool IsVisualLayer(Clip clip) =>
        clip.Type is TrackType.Image or TrackType.Gif or TrackType.Video or TrackType.Visualizer or TrackType.Text;

    private static bool IsMediaVisualLayer(Clip clip) =>
        clip.Type is TrackType.Image or TrackType.Gif or TrackType.Video;

    private static bool IsEffectOfKind(Clip clip, EffectKind kind) =>
        clip.Type == TrackType.Effect && clip.Effect?.Kind == kind;

    private static Transform2D EnsureTransform(Clip clip) => clip.Transform ??= new Transform2D();
    private static ImageFilterSettings EnsureImageFilter(Clip clip) => clip.ImageFilter ??= new ImageFilterSettings();
    private static TextPayload EnsureText(Clip clip) => clip.Text ??= new TextPayload();
    private static VisualizerPayload EnsureVisualizer(Clip clip) => clip.Visualizer ??= new VisualizerPayload();

    private static EffectPayload EnsureEffect(Clip clip, EffectKind kind)
    {
        if (clip.Effect is not null && clip.Effect.Kind == kind)
        {
            return clip.Effect;
        }

        clip.Effect = kind switch
        {
            EffectKind.BassPulse => EffectPayload.CreateBassPulse(),
            EffectKind.BeatFlash => EffectPayload.CreateBeatFlash(),
            EffectKind.Glow => EffectPayload.CreateGlow(),
            EffectKind.Vignette => EffectPayload.CreateVignette(),
            _ => EffectPayload.CreateBassPulse()
        };
        return clip.Effect;
    }

    private static double ClampFinite(double v, double min, double max, double fallback)
    {
        double candidate = double.IsFinite(v) ? v : fallback;
        return Math.Clamp(candidate, min, max);
    }

    private static string ResolveEnumValue(PropertyDefinition def, string? candidate)
    {
        if (def.EnumValues is not null && !string.IsNullOrWhiteSpace(candidate))
        {
            for (int i = 0; i < def.EnumValues.Count; i++)
            {
                if (string.Equals(def.EnumValues[i], candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return def.EnumValues[i];
                }
            }
        }

        return def.DefaultValue.EnumValue ?? (def.EnumValues is { Count: > 0 } ? def.EnumValues[0] : string.Empty);
    }

    private static bool ContainsInterpolation(IReadOnlyList<InterpolationMode> allowed, InterpolationMode mode)
    {
        for (int i = 0; i < allowed.Count; i++)
        {
            if (allowed[i] == mode)
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<PropertyDefinition> BuildDefinitions() =>
    [
        // ==================== TRANSFORM ====================
        new PropertyDefinition(
            PropertyId: "transform.position",
            DisplayName: "Position",
            Category: PropertyCategory.Transform,
            ValueType: PropertyValueType.Vector2,
            DefaultValue: AnimationValue.FromVector2(0.5, 0.5),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsVisualLayer,
            ReadStaticValue: c => AnimationValue.FromVector2(
                c.Transform?.X.Value ?? 0.5,
                c.Transform?.Y.Value ?? 0.5),
            WriteStaticValue: (c, v) =>
            {
                Transform2D tr = EnsureTransform(c);
                tr.X.Value = v.X ?? 0.5;
                tr.Y.Value = v.Y ?? 0.5;
            }),

        new PropertyDefinition(
            PropertyId: "transform.scale",
            DisplayName: "Scale",
            Category: PropertyCategory.Transform,
            ValueType: PropertyValueType.Vector2,
            DefaultValue: AnimationValue.FromVector2(1.0, 1.0),
            Min: 0.05,
            Max: 5.0,
            Step: 0.01,
            Unit: "x",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsVisualLayer,
            ReadStaticValue: c =>
            {
                double sx = c.Transform?.Scale.Value ?? 1.0;
                double sy = c.Transform?.ScaleY?.Value ?? sx;
                return AnimationValue.FromVector2(sx, sy);
            },
            WriteStaticValue: (c, v) =>
            {
                Transform2D tr = EnsureTransform(c);
                double sx = v.X ?? 1.0;
                double sy = v.Y ?? sx;
                tr.Scale.Value = sx;
                if (tr.ScaleY is not null)
                {
                    tr.ScaleY.Value = sy;
                }
                else if (Math.Abs(sy - sx) > 1e-9)
                {
                    tr.ScaleY = ModulatedFloat.From(sy);
                }
            }),

        new PropertyDefinition(
            PropertyId: "transform.rotation",
            DisplayName: "Rotation",
            Category: PropertyCategory.Transform,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.0),
            Min: -3600.0,
            Max: 3600.0,
            Step: 1.0,
            Unit: "deg",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsVisualLayer,
            ReadStaticValue: c => AnimationValue.FromFloat(c.Transform?.Rotation.Value ?? 0.0),
            WriteStaticValue: (c, v) => EnsureTransform(c).Rotation.Value = v.FloatValue ?? 0.0),

        new PropertyDefinition(
            PropertyId: "transform.opacity",
            DisplayName: "Opacity",
            Category: PropertyCategory.Transform,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(1.0),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsVisualLayer,
            ReadStaticValue: c => AnimationValue.FromFloat(c.Transform?.Opacity.Value ?? 1.0),
            WriteStaticValue: (c, v) => EnsureTransform(c).Opacity.Value = v.FloatValue ?? 1.0),

        new PropertyDefinition(
            PropertyId: "transform.anchor",
            DisplayName: "Anchor",
            Category: PropertyCategory.Transform,
            ValueType: PropertyValueType.Vector2,
            DefaultValue: AnimationValue.FromVector2(0.5, 0.5),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsVisualLayer,
            ReadStaticValue: c => AnimationValue.FromVector2(
                c.Transform?.AnchorX ?? 0.5,
                c.Transform?.AnchorY ?? 0.5),
            WriteStaticValue: (c, v) =>
            {
                Transform2D tr = EnsureTransform(c);
                tr.AnchorX = v.X ?? 0.5;
                tr.AnchorY = v.Y ?? 0.5;
            }),

        new PropertyDefinition(
            PropertyId: "transform.skew",
            DisplayName: "Skew",
            Category: PropertyCategory.Transform,
            ValueType: PropertyValueType.Vector2,
            DefaultValue: AnimationValue.FromVector2(0.0, 0.0),
            Min: -60.0,
            Max: 60.0,
            Step: 0.5,
            Unit: "deg",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsVisualLayer,
            ReadStaticValue: c => AnimationValue.FromVector2(
                c.Transform?.SkewX ?? 0.0,
                c.Transform?.SkewY ?? 0.0),
            WriteStaticValue: (c, v) =>
            {
                Transform2D tr = EnsureTransform(c);
                tr.SkewX = v.X ?? 0.0;
                tr.SkewY = v.Y ?? 0.0;
            }),

        // ==================== APPEARANCE (IMAGE / GIF / VIDEO) ====================
        new PropertyDefinition(
            PropertyId: "appearance.blur",
            DisplayName: "Blur",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.0),
            Min: 0.0,
            Max: 24.0,
            Step: 0.5,
            Unit: "px",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsMediaVisualLayer,
            ReadStaticValue: c => AnimationValue.FromFloat(c.ImageFilter?.BlurRadiusPx ?? 0.0),
            WriteStaticValue: (c, v) => EnsureImageFilter(c).BlurRadiusPx = v.FloatValue ?? 0.0),

        new PropertyDefinition(
            PropertyId: "appearance.brightness",
            DisplayName: "Brightness",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.0),
            Min: -1.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsMediaVisualLayer,
            ReadStaticValue: c => AnimationValue.FromFloat(c.ImageFilter?.Brightness ?? 0.0),
            WriteStaticValue: (c, v) => EnsureImageFilter(c).Brightness = v.FloatValue ?? 0.0),

        new PropertyDefinition(
            PropertyId: "appearance.contrast",
            DisplayName: "Contrast",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(1.0),
            Min: 0.0,
            Max: 3.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsMediaVisualLayer,
            ReadStaticValue: c => AnimationValue.FromFloat(c.ImageFilter?.Contrast ?? 1.0),
            WriteStaticValue: (c, v) => EnsureImageFilter(c).Contrast = v.FloatValue ?? 1.0),

        new PropertyDefinition(
            PropertyId: "appearance.saturation",
            DisplayName: "Saturation",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(1.0),
            Min: 0.0,
            Max: 3.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsMediaVisualLayer,
            ReadStaticValue: c => AnimationValue.FromFloat(c.ImageFilter?.Saturation ?? 1.0),
            WriteStaticValue: (c, v) => EnsureImageFilter(c).Saturation = v.FloatValue ?? 1.0),

        new PropertyDefinition(
            PropertyId: "appearance.hue",
            DisplayName: "Hue",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.0),
            Min: -180.0,
            Max: 180.0,
            Step: 1.0,
            Unit: "deg",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsMediaVisualLayer,
            ReadStaticValue: c => AnimationValue.FromFloat(c.ImageFilter?.HueDegrees ?? 0.0),
            WriteStaticValue: (c, v) => EnsureImageFilter(c).HueDegrees = v.FloatValue ?? 0.0),

        new PropertyDefinition(
            PropertyId: "appearance.tintColor",
            DisplayName: "Tint Color",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Color,
            DefaultValue: AnimationValue.FromColor("#FFFFFF00"),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsMediaVisualLayer,
            ReadStaticValue: c => AnimationValue.FromColor(c.ImageFilter?.TintColor ?? "#FFFFFF00"),
            WriteStaticValue: (c, v) => EnsureImageFilter(c).TintColor = AnimationValue.NormalizeColorHex(v.ColorHex, "#FFFFFF00")),

        new PropertyDefinition(
            PropertyId: "appearance.circularMask",
            DisplayName: "Circular Mask",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Bool,
            DefaultValue: AnimationValue.FromBool(false),
            Min: 0.0,
            Max: 1.0,
            Step: 1.0,
            Unit: "",
            AllowedInterpolations: DiscreteInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: IsMediaVisualLayer,
            ReadStaticValue: c => AnimationValue.FromBool(c.ImageFilter?.CircularMask ?? false),
            WriteStaticValue: (c, v) => EnsureImageFilter(c).CircularMask = v.BoolValue ?? false),

        // ==================== APPEARANCE (TEXT) ====================
        new PropertyDefinition(
            PropertyId: "text.color",
            DisplayName: "Text Color",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Color,
            DefaultValue: AnimationValue.FromColor("#FFFFFF"),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Text,
            ReadStaticValue: c => AnimationValue.FromColor(c.Text?.Color ?? "#FFFFFF"),
            WriteStaticValue: (c, v) => EnsureText(c).Color = AnimationValue.NormalizeColorHex(v.ColorHex, "#FFFFFF")),

        new PropertyDefinition(
            PropertyId: "text.fontSize",
            DisplayName: "Font Size",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(42.0),
            Min: 8.0,
            Max: 240.0,
            Step: 1.0,
            Unit: "pt",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Text,
            ReadStaticValue: c => AnimationValue.FromFloat(c.Text?.FontSize ?? 42.0),
            WriteStaticValue: (c, v) => EnsureText(c).FontSize = v.FloatValue ?? 42.0),

        new PropertyDefinition(
            PropertyId: "text.strokeWidth",
            DisplayName: "Stroke Width",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.0),
            Min: 0.0,
            Max: 10.0,
            Step: 0.5,
            Unit: "px",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Text,
            ReadStaticValue: c => AnimationValue.FromFloat(c.Text?.StrokeWidthPx ?? 0.0),
            WriteStaticValue: (c, v) => EnsureText(c).StrokeWidthPx = v.FloatValue ?? 0.0),

        new PropertyDefinition(
            PropertyId: "text.strokeColor",
            DisplayName: "Stroke Color",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Color,
            DefaultValue: AnimationValue.FromColor("#000000"),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Text,
            ReadStaticValue: c => AnimationValue.FromColor(c.Text?.StrokeColor ?? "#000000"),
            WriteStaticValue: (c, v) => EnsureText(c).StrokeColor = AnimationValue.NormalizeColorHex(v.ColorHex, "#000000")),

        new PropertyDefinition(
            PropertyId: "text.shadowEnabled",
            DisplayName: "Shadow Enabled",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Bool,
            DefaultValue: AnimationValue.FromBool(false),
            Min: 0.0,
            Max: 1.0,
            Step: 1.0,
            Unit: "",
            AllowedInterpolations: DiscreteInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Text,
            ReadStaticValue: c => AnimationValue.FromBool(c.Text?.ShadowEnabled ?? false),
            WriteStaticValue: (c, v) => EnsureText(c).ShadowEnabled = v.BoolValue ?? false),

        new PropertyDefinition(
            PropertyId: "text.shadowColor",
            DisplayName: "Shadow Color",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Color,
            DefaultValue: AnimationValue.FromColor("#000000"),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Text,
            ReadStaticValue: c => AnimationValue.FromColor(c.Text?.ShadowColor ?? "#000000"),
            WriteStaticValue: (c, v) => EnsureText(c).ShadowColor = AnimationValue.NormalizeColorHex(v.ColorHex, "#000000")),

        // ==================== APPEARANCE (VISUALIZER) ====================
        new PropertyDefinition(
            PropertyId: "visualizer.primaryColor",
            DisplayName: "Primary Color",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Color,
            DefaultValue: AnimationValue.FromColor("#FFFFFF"),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Visualizer,
            ReadStaticValue: c => AnimationValue.FromColor(c.Visualizer?.PrimaryColor ?? "#FFFFFF"),
            WriteStaticValue: (c, v) => EnsureVisualizer(c).PrimaryColor = AnimationValue.NormalizeColorHex(v.ColorHex, "#FFFFFF")),

        new PropertyDefinition(
            PropertyId: "visualizer.secondaryColor",
            DisplayName: "Secondary Color",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Color,
            DefaultValue: AnimationValue.FromColor("#3B82F6"),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Visualizer,
            ReadStaticValue: c => AnimationValue.FromColor(c.Visualizer?.SecondaryColor ?? "#3B82F6"),
            WriteStaticValue: (c, v) => EnsureVisualizer(c).SecondaryColor = AnimationValue.NormalizeColorHex(v.ColorHex, "#3B82F6")),

        new PropertyDefinition(
            PropertyId: "visualizer.size",
            DisplayName: "Size",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.42),
            Min: 0.05,
            Max: 2.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Visualizer,
            ReadStaticValue: c => AnimationValue.FromFloat(c.Visualizer?.Size ?? 0.42),
            WriteStaticValue: (c, v) => EnsureVisualizer(c).Size = v.FloatValue ?? 0.42),

        new PropertyDefinition(
            PropertyId: "visualizer.sensitivity",
            DisplayName: "Sensitivity",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(1.0),
            Min: 0.1,
            Max: 5.0,
            Step: 0.05,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Visualizer,
            ReadStaticValue: c => AnimationValue.FromFloat(c.Visualizer?.Sensitivity.Value ?? 1.0),
            WriteStaticValue: (c, v) => EnsureVisualizer(c).Sensitivity.Value = v.FloatValue ?? 1.0),

        new PropertyDefinition(
            PropertyId: "visualizer.intensity",
            DisplayName: "Intensity",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(1.0),
            Min: 0.0,
            Max: 3.0,
            Step: 0.05,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Visualizer,
            ReadStaticValue: c => AnimationValue.FromFloat(c.Visualizer?.Intensity.Value ?? 1.0),
            WriteStaticValue: (c, v) => EnsureVisualizer(c).Intensity.Value = v.FloatValue ?? 1.0),

        new PropertyDefinition(
            PropertyId: "visualizer.mirrored",
            DisplayName: "Mirrored",
            Category: PropertyCategory.Appearance,
            ValueType: PropertyValueType.Bool,
            DefaultValue: AnimationValue.FromBool(false),
            Min: 0.0,
            Max: 1.0,
            Step: 1.0,
            Unit: "",
            AllowedInterpolations: DiscreteInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => c.Type == TrackType.Visualizer,
            ReadStaticValue: c => AnimationValue.FromBool(c.Visualizer?.Mirrored ?? false),
            WriteStaticValue: (c, v) => EnsureVisualizer(c).Mirrored = v.BoolValue ?? false),

        // ==================== EFFECTS (BASS PULSE) ====================
        new PropertyDefinition(
            PropertyId: "effect.bassPulse.sensitivity",
            DisplayName: "Bass Sensitivity",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(1.2),
            Min: 0.1,
            Max: 5.0,
            Step: 0.05,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.BassPulse),
            ReadStaticValue: c => AnimationValue.FromFloat(c.Effect?.Sensitivity?.Value ?? 1.2),
            WriteStaticValue: (c, v) =>
            {
                EffectPayload fx = EnsureEffect(c, EffectKind.BassPulse);
                fx.Sensitivity ??= ModulatedFloat.From(1.2);
                fx.Sensitivity.Value = v.FloatValue ?? 1.2;
            }),

        new PropertyDefinition(
            PropertyId: "effect.bassPulse.intensity",
            DisplayName: "Bass Intensity",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.85),
            Min: 0.0,
            Max: 3.0,
            Step: 0.05,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.BassPulse),
            ReadStaticValue: c => AnimationValue.FromFloat(c.Effect?.Intensity?.Value ?? 0.85),
            WriteStaticValue: (c, v) =>
            {
                EffectPayload fx = EnsureEffect(c, EffectKind.BassPulse);
                fx.Intensity ??= ModulatedFloat.From(0.85);
                fx.Intensity.Value = v.FloatValue ?? 0.85;
            }),

        new PropertyDefinition(
            PropertyId: "effect.bassPulse.minScale",
            DisplayName: "Min Scale",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(1.0),
            Min: 0.5,
            Max: 2.0,
            Step: 0.01,
            Unit: "x",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.BassPulse),
            ReadStaticValue: c => AnimationValue.FromFloat(c.Effect?.MinScale?.Value ?? 1.0),
            WriteStaticValue: (c, v) =>
            {
                EffectPayload fx = EnsureEffect(c, EffectKind.BassPulse);
                fx.MinScale ??= ModulatedFloat.From(1.0);
                fx.MinScale.Value = v.FloatValue ?? 1.0;
            }),

        new PropertyDefinition(
            PropertyId: "effect.bassPulse.maxScale",
            DisplayName: "Max Scale",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(1.08),
            Min: 0.5,
            Max: 3.0,
            Step: 0.01,
            Unit: "x",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.BassPulse),
            ReadStaticValue: c => AnimationValue.FromFloat(c.Effect?.MaxScale?.Value ?? 1.08),
            WriteStaticValue: (c, v) =>
            {
                EffectPayload fx = EnsureEffect(c, EffectKind.BassPulse);
                fx.MaxScale ??= ModulatedFloat.From(1.08);
                fx.MaxScale.Value = v.FloatValue ?? 1.08;
            }),

        // ==================== EFFECTS (BEAT FLASH) ====================
        new PropertyDefinition(
            PropertyId: "effect.beatFlash.intensity",
            DisplayName: "Flash Intensity",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.35),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.BeatFlash),
            ReadStaticValue: c => AnimationValue.FromFloat(c.Effect?.FlashIntensity?.Value ?? 0.35),
            WriteStaticValue: (c, v) =>
            {
                EffectPayload fx = EnsureEffect(c, EffectKind.BeatFlash);
                fx.FlashIntensity ??= ModulatedFloat.From(0.35);
                fx.FlashIntensity.Value = v.FloatValue ?? 0.35;
            }),

        new PropertyDefinition(
            PropertyId: "effect.beatFlash.color",
            DisplayName: "Flash Color",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Color,
            DefaultValue: AnimationValue.FromColor("#FFFFFF"),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.BeatFlash),
            ReadStaticValue: c => AnimationValue.FromColor(c.Effect?.Color ?? "#FFFFFF"),
            WriteStaticValue: (c, v) => EnsureEffect(c, EffectKind.BeatFlash).Color = AnimationValue.NormalizeColorHex(v.ColorHex, "#FFFFFF")),

        new PropertyDefinition(
            PropertyId: "effect.beatFlash.blendMode",
            DisplayName: "Blend Mode",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Enum,
            DefaultValue: AnimationValue.FromEnum(nameof(EffectBlendMode.Add)),
            Min: 0.0,
            Max: 2.0,
            Step: 1.0,
            Unit: "",
            AllowedInterpolations: DiscreteInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: EffectBlendModeNames,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.BeatFlash),
            ReadStaticValue: c => AnimationValue.FromEnum((c.Effect?.BlendMode ?? EffectBlendMode.Add).ToString()),
            WriteStaticValue: (c, v) =>
            {
                EffectPayload fx = EnsureEffect(c, EffectKind.BeatFlash);
                fx.BlendMode = Enum.TryParse<EffectBlendMode>(v.EnumValue, ignoreCase: true, out EffectBlendMode parsed)
                    ? parsed
                    : EffectBlendMode.Add;
            }),

        // ==================== EFFECTS (GLOW) ====================
        new PropertyDefinition(
            PropertyId: "effect.glow.intensity",
            DisplayName: "Glow Intensity",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.85),
            Min: 0.0,
            Max: 3.0,
            Step: 0.05,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.Glow),
            ReadStaticValue: c => AnimationValue.FromFloat(c.Effect?.Intensity?.Value ?? 0.85),
            WriteStaticValue: (c, v) =>
            {
                EffectPayload fx = EnsureEffect(c, EffectKind.Glow);
                fx.Intensity ??= ModulatedFloat.From(0.85);
                fx.Intensity.Value = v.FloatValue ?? 0.85;
            }),

        new PropertyDefinition(
            PropertyId: "effect.glow.radius",
            DisplayName: "Glow Radius",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(6.0),
            Min: 1.0,
            Max: 32.0,
            Step: 0.5,
            Unit: "px",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.Glow),
            ReadStaticValue: c => AnimationValue.FromFloat(c.Effect?.RadiusPx ?? 6.0),
            WriteStaticValue: (c, v) => EnsureEffect(c, EffectKind.Glow).RadiusPx = v.FloatValue ?? 6.0),

        new PropertyDefinition(
            PropertyId: "effect.glow.threshold",
            DisplayName: "Glow Threshold",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.35),
            Min: 0.0,
            Max: 0.98,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.Glow),
            ReadStaticValue: c => AnimationValue.FromFloat(c.Effect?.Threshold ?? 0.35),
            WriteStaticValue: (c, v) => EnsureEffect(c, EffectKind.Glow).Threshold = v.FloatValue ?? 0.35),

        // ==================== EFFECTS (VIGNETTE) ====================
        new PropertyDefinition(
            PropertyId: "effect.vignette.intensity",
            DisplayName: "Vignette Intensity",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.55),
            Min: 0.0,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.Vignette),
            ReadStaticValue: c => AnimationValue.FromFloat(c.Effect?.Intensity?.Value ?? 0.55),
            WriteStaticValue: (c, v) =>
            {
                EffectPayload fx = EnsureEffect(c, EffectKind.Vignette);
                fx.Intensity ??= ModulatedFloat.From(0.55);
                fx.Intensity.Value = v.FloatValue ?? 0.55;
            }),

        new PropertyDefinition(
            PropertyId: "effect.vignette.softness",
            DisplayName: "Vignette Softness",
            Category: PropertyCategory.Effects,
            ValueType: PropertyValueType.Float,
            DefaultValue: AnimationValue.FromFloat(0.55),
            Min: 0.05,
            Max: 1.0,
            Step: 0.01,
            Unit: "",
            AllowedInterpolations: ContinuousInterpolations,
            SupportsAutoKeyframe: true,
            SupportsKeyframes: true,
            EnumValues: null,
            IsSupportedByClip: c => IsEffectOfKind(c, EffectKind.Vignette),
            ReadStaticValue: c => AnimationValue.FromFloat(c.Effect?.Softness ?? 0.55),
            WriteStaticValue: (c, v) => EnsureEffect(c, EffectKind.Vignette).Softness = v.FloatValue ?? 0.55)
    ];
}
