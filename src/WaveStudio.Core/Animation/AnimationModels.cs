using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Animation;

public enum PropertyValueType
{
    Float,
    Vector2,
    Color,
    Bool,
    Enum
}

public enum InterpolationMode
{
    Linear,
    CubicBezier,
    Hold
}

public enum EasingPreset
{
    Linear,
    EaseIn,
    EaseOut,
    EaseInOut,
    CustomBezier,
    Hold
}

public enum ExtrapolationMode
{
    Hold,
    Loop,
    PingPong
}

public sealed class EasingDefinition : IEquatable<EasingDefinition>
{
    private double _x1 = 0.42;
    private double _y1 = 0.0;
    private double _x2 = 0.58;
    private double _y2 = 1.0;

    public EasingPreset Preset { get; set; } = EasingPreset.EaseInOut;

    public double X1
    {
        get => _x1;
        set => _x1 = ClampX(value, 0.0);
    }

    public double Y1
    {
        get => _y1;
        set => _y1 = ClampY(value, 0.0);
    }

    public double X2
    {
        get => _x2;
        set => _x2 = ClampX(value, 1.0);
    }

    public double Y2
    {
        get => _y2;
        set => _y2 = ClampY(value, 1.0);
    }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public static EasingDefinition Linear => FromPreset(EasingPreset.Linear);
    public static EasingDefinition EaseIn => FromPreset(EasingPreset.EaseIn);
    public static EasingDefinition EaseOut => FromPreset(EasingPreset.EaseOut);
    public static EasingDefinition EaseInOut => FromPreset(EasingPreset.EaseInOut);
    public static EasingDefinition Hold => FromPreset(EasingPreset.Hold);

    public static EasingDefinition FromPreset(EasingPreset preset) => preset switch
    {
        EasingPreset.Linear => new EasingDefinition { Preset = EasingPreset.Linear, X1 = 0.0, Y1 = 0.0, X2 = 1.0, Y2 = 1.0 },
        EasingPreset.EaseIn => new EasingDefinition { Preset = EasingPreset.EaseIn, X1 = 0.42, Y1 = 0.0, X2 = 1.0, Y2 = 1.0 },
        EasingPreset.EaseOut => new EasingDefinition { Preset = EasingPreset.EaseOut, X1 = 0.0, Y1 = 0.0, X2 = 0.58, Y2 = 1.0 },
        EasingPreset.EaseInOut => new EasingDefinition { Preset = EasingPreset.EaseInOut, X1 = 0.42, Y1 = 0.0, X2 = 0.58, Y2 = 1.0 },
        EasingPreset.Hold => new EasingDefinition { Preset = EasingPreset.Hold, X1 = 0.0, Y1 = 0.0, X2 = 1.0, Y2 = 1.0 },
        _ => new EasingDefinition { Preset = EasingPreset.CustomBezier, X1 = 0.42, Y1 = 0.0, X2 = 0.58, Y2 = 1.0 }
    };

    public static EasingDefinition Custom(double x1, double y1, double x2, double y2) => new()
    {
        Preset = EasingPreset.CustomBezier,
        X1 = x1,
        Y1 = y1,
        X2 = x2,
        Y2 = y2
    };

    public static EasingDefinition FromLegacyEasing(EasingKind kind) => kind switch
    {
        EasingKind.Linear => Linear,
        EasingKind.EaseIn => EaseIn,
        EasingKind.EaseOut => EaseOut,
        _ => EaseInOut
    };

    public EasingDefinition Clone() => new()
    {
        Preset = Preset,
        X1 = X1,
        Y1 = Y1,
        X2 = X2,
        Y2 = Y2,
        ExtensionData = CloneExtensionData(ExtensionData)
    };

    public bool Equals(EasingDefinition? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Preset == other.Preset
            && X1.Equals(other.X1)
            && Y1.Equals(other.Y1)
            && X2.Equals(other.X2)
            && Y2.Equals(other.Y2);
    }

    public override bool Equals(object? obj) => obj is EasingDefinition other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Preset, X1, Y1, X2, Y2);

    internal static double ClampX(double value, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : fallback;

    internal static double ClampY(double value, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, -2.0, 3.0) : fallback;

    internal static Dictionary<string, JsonElement>? CloneExtensionData(Dictionary<string, JsonElement>? source)
    {
        if (source is null || source.Count == 0)
        {
            return null;
        }

        var copy = new Dictionary<string, JsonElement>(source.Count, StringComparer.Ordinal);
        foreach ((string key, JsonElement value) in source)
        {
            copy[key] = value.Clone();
        }

        return copy;
    }
}

public sealed class AnimationValue : IEquatable<AnimationValue>
{
    public PropertyValueType Type { get; set; }
    public double? FloatValue { get; set; }
    public double? X { get; set; }
    public double? Y { get; set; }
    public string? ColorHex { get; set; }
    public bool? BoolValue { get; set; }
    public string? EnumValue { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public static AnimationValue FromFloat(double value) => new()
    {
        Type = PropertyValueType.Float,
        FloatValue = double.IsFinite(value) ? value : 0.0
    };

    public static AnimationValue FromVector2(double x, double y) => new()
    {
        Type = PropertyValueType.Vector2,
        X = double.IsFinite(x) ? x : 0.0,
        Y = double.IsFinite(y) ? y : 0.0
    };

    public static AnimationValue FromColor(string colorHex) => new()
    {
        Type = PropertyValueType.Color,
        ColorHex = NormalizeColorHex(colorHex)
    };

    public static AnimationValue FromBool(bool value) => new()
    {
        Type = PropertyValueType.Bool,
        BoolValue = value
    };

    public static AnimationValue FromEnum(string value) => new()
    {
        Type = PropertyValueType.Enum,
        EnumValue = value ?? string.Empty
    };

    public AnimationValue Clone() => new()
    {
        Type = Type,
        FloatValue = FloatValue,
        X = X,
        Y = Y,
        ColorHex = ColorHex,
        BoolValue = BoolValue,
        EnumValue = EnumValue,
        ExtensionData = EasingDefinition.CloneExtensionData(ExtensionData)
    };

    public bool Equals(AnimationValue? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (Type != other.Type)
        {
            return false;
        }

        return Type switch
        {
            PropertyValueType.Float => Nullable.Equals(FloatValue, other.FloatValue),
            PropertyValueType.Vector2 => Nullable.Equals(X, other.X) && Nullable.Equals(Y, other.Y),
            PropertyValueType.Color => string.Equals(ColorHex, other.ColorHex, StringComparison.OrdinalIgnoreCase),
            PropertyValueType.Bool => Nullable.Equals(BoolValue, other.BoolValue),
            PropertyValueType.Enum => string.Equals(EnumValue, other.EnumValue, StringComparison.Ordinal),
            _ => false
        };
    }

    public override bool Equals(object? obj) => obj is AnimationValue other && Equals(other);

    public override int GetHashCode() => Type switch
    {
        PropertyValueType.Float => HashCode.Combine(Type, FloatValue),
        PropertyValueType.Vector2 => HashCode.Combine(Type, X, Y),
        PropertyValueType.Color => HashCode.Combine(Type, ColorHex is null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(ColorHex)),
        PropertyValueType.Bool => HashCode.Combine(Type, BoolValue),
        PropertyValueType.Enum => HashCode.Combine(Type, EnumValue is null ? 0 : StringComparer.Ordinal.GetHashCode(EnumValue)),
        _ => (int)Type
    };

    public static bool operator ==(AnimationValue? left, AnimationValue? right) =>
        ReferenceEquals(left, right) || (left is not null && left.Equals(right));

    public static bool operator !=(AnimationValue? left, AnimationValue? right) => !(left == right);

    public static bool TryParseColorHex(
        string? hex,
        out byte r,
        out byte g,
        out byte b,
        out byte a,
        out bool hasExplicitAlpha)
    {
        r = g = b = 255;
        a = 255;
        hasExplicitAlpha = false;

        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        ReadOnlySpan<char> span = hex.AsSpan().Trim();
        if (span.Length > 0 && span[0] == '#')
        {
            span = span[1..];
        }

        if (span.Length == 6)
        {
            if (byte.TryParse(span[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r) &&
                byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g) &&
                byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b))
            {
                a = 255;
                hasExplicitAlpha = false;
                return true;
            }

            return false;
        }

        if (span.Length == 8)
        {
            if (byte.TryParse(span[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r) &&
                byte.TryParse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g) &&
                byte.TryParse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b) &&
                byte.TryParse(span[6..8], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a))
            {
                hasExplicitAlpha = true;
                return true;
            }

            return false;
        }

        if (span.Length == 3 || span.Length == 4)
        {
            if (TryParseHexNibble(span[0], out byte rn) &&
                TryParseHexNibble(span[1], out byte gn) &&
                TryParseHexNibble(span[2], out byte bn))
            {
                r = (byte)((rn << 4) | rn);
                g = (byte)((gn << 4) | gn);
                b = (byte)((bn << 4) | bn);
                if (span.Length == 4)
                {
                    if (!TryParseHexNibble(span[3], out byte an))
                    {
                        return false;
                    }

                    a = (byte)((an << 4) | an);
                    hasExplicitAlpha = true;
                }
                else
                {
                    a = 255;
                    hasExplicitAlpha = false;
                }

                return true;
            }
        }

        return false;
    }

    public static string FormatColorHex(byte r, byte g, byte b, byte a, bool forceIncludeAlpha = false) =>
        (forceIncludeAlpha || a < 255)
            ? $"#{r:X2}{g:X2}{b:X2}{a:X2}"
            : $"#{r:X2}{g:X2}{b:X2}";

    public static string NormalizeColorHex(string? hex, string fallback = "#FFFFFF")
    {
        if (TryParseColorHex(hex, out byte r, out byte g, out byte b, out byte a, out bool hasExplicitAlpha))
        {
            return FormatColorHex(r, g, b, a, hasExplicitAlpha);
        }

        return fallback;
    }

    private static bool TryParseHexNibble(char c, out byte value)
    {
        if (c is >= '0' and <= '9')
        {
            value = (byte)(c - '0');
            return true;
        }

        if (c is >= 'a' and <= 'f')
        {
            value = (byte)(c - 'a' + 10);
            return true;
        }

        if (c is >= 'A' and <= 'F')
        {
            value = (byte)(c - 'A' + 10);
            return true;
        }

        value = 0;
        return false;
    }
}

public sealed class Keyframe
{
    private string _id = CreateId();
    private long _timeUs;

    public string Id
    {
        get => _id;
        set => _id = string.IsNullOrWhiteSpace(value) ? CreateId() : value.Trim();
    }

    public long TimeUs
    {
        get => _timeUs;
        set => _timeUs = Math.Max(0L, value);
    }

    public AnimationValue Value { get; set; } = AnimationValue.FromFloat(0.0);
    public InterpolationMode Interpolation { get; set; } = InterpolationMode.CubicBezier;
    public EasingDefinition Easing { get; set; } = EasingDefinition.EaseInOut;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public static string CreateId() => "kf_" + Guid.NewGuid().ToString("N")[..12];

    public Keyframe Clone(bool regenerateId = false) => new()
    {
        Id = regenerateId ? CreateId() : Id,
        TimeUs = TimeUs,
        Value = Value.Clone(),
        Interpolation = Interpolation,
        Easing = Easing.Clone(),
        ExtensionData = EasingDefinition.CloneExtensionData(ExtensionData)
    };
}

public sealed class AnimationTrack
{
    private string _id = CreateId();

    public string Id
    {
        get => _id;
        set => _id = string.IsNullOrWhiteSpace(value) ? CreateId() : value.Trim();
    }

    public string PropertyId { get; set; } = string.Empty;
    public PropertyValueType ValueType { get; set; }
    public ExtrapolationMode ExtrapolationBefore { get; set; } = ExtrapolationMode.Hold;
    public ExtrapolationMode ExtrapolationAfter { get; set; } = ExtrapolationMode.Hold;
    public List<Keyframe> Keyframes { get; set; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public static string CreateId() => "trk_" + Guid.NewGuid().ToString("N")[..12];

    public Keyframe UpsertKeyframe(
        long timeUs,
        AnimationValue value,
        InterpolationMode? interpolation = null,
        EasingDefinition? easing = null)
    {
        ArgumentNullException.ThrowIfNull(value);

        long clampedTimeUs = Math.Max(0L, timeUs);
        bool forceHold = ValueType is PropertyValueType.Bool or PropertyValueType.Enum;

        Keyframe? existing = FindAtTime(clampedTimeUs, toleranceUs: 0);
        if (existing is not null)
        {
            existing.Value = value.Clone();
            if (forceHold)
            {
                existing.Interpolation = InterpolationMode.Hold;
                existing.Easing = EasingDefinition.Hold;
            }
            else
            {
                if (interpolation.HasValue)
                {
                    existing.Interpolation = interpolation.Value;
                }

                if (easing is not null)
                {
                    existing.Easing = easing.Clone();
                }
                else if (interpolation == InterpolationMode.Linear)
                {
                    existing.Easing = EasingDefinition.Linear;
                }
                else if (interpolation == InterpolationMode.Hold)
                {
                    existing.Easing = EasingDefinition.Hold;
                }
            }

            SortKeyframes();
            return existing;
        }

        InterpolationMode resolvedInterp = forceHold
            ? InterpolationMode.Hold
            : interpolation ?? InterpolationMode.CubicBezier;
        EasingDefinition resolvedEasing = forceHold || resolvedInterp == InterpolationMode.Hold
            ? EasingDefinition.Hold
            : easing is not null
                ? easing.Clone()
                : resolvedInterp == InterpolationMode.Linear
                    ? EasingDefinition.Linear
                    : EasingDefinition.EaseInOut;

        var added = new Keyframe
        {
            Id = Keyframe.CreateId(),
            TimeUs = clampedTimeUs,
            Value = value.Clone(),
            Interpolation = resolvedInterp,
            Easing = resolvedEasing
        };

        Keyframes.Add(added);
        SortKeyframes();
        return added;
    }

    public bool RemoveKeyframeById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        int idx = Keyframes.FindIndex(k => string.Equals(k.Id, id, StringComparison.Ordinal));
        if (idx < 0)
        {
            return false;
        }

        Keyframes.RemoveAt(idx);
        return true;
    }

    public bool RemoveKeyframeAt(long timeUs, long toleranceUs = 0)
    {
        Keyframe? match = FindAtTime(timeUs, toleranceUs);
        if (match is null)
        {
            return false;
        }

        return Keyframes.Remove(match);
    }

    public Keyframe? FindAtTime(long timeUs, long toleranceUs = 0)
    {
        long clamped = Math.Max(0L, timeUs);
        long tol = Math.Max(0L, toleranceUs);
        Keyframe? best = null;
        long bestDist = long.MaxValue;

        for (int i = 0; i < Keyframes.Count; i++)
        {
            Keyframe kf = Keyframes[i];
            long dist = Math.Abs(kf.TimeUs - clamped);
            if (dist <= tol && dist < bestDist)
            {
                best = kf;
                bestDist = dist;
                if (dist == 0)
                {
                    break;
                }
            }
        }

        return best;
    }

    public Keyframe? FindPrevious(long timeUs)
    {
        Keyframe? prev = null;
        for (int i = 0; i < Keyframes.Count; i++)
        {
            Keyframe kf = Keyframes[i];
            if (kf.TimeUs < timeUs && (prev is null || kf.TimeUs > prev.TimeUs))
            {
                prev = kf;
            }
        }

        return prev;
    }

    public Keyframe? FindNext(long timeUs)
    {
        Keyframe? next = null;
        for (int i = 0; i < Keyframes.Count; i++)
        {
            Keyframe kf = Keyframes[i];
            if (kf.TimeUs > timeUs && (next is null || kf.TimeUs < next.TimeUs))
            {
                next = kf;
            }
        }

        return next;
    }

    public void SortKeyframes()
    {
        if (Keyframes.Count > 1)
        {
            Keyframes.Sort(static (a, b) => a.TimeUs.CompareTo(b.TimeUs));
        }
    }

    public AnimationTrack Clone() => new()
    {
        Id = Id,
        PropertyId = PropertyId,
        ValueType = ValueType,
        ExtrapolationBefore = ExtrapolationBefore,
        ExtrapolationAfter = ExtrapolationAfter,
        Keyframes = Keyframes.Select(k => k.Clone()).ToList(),
        ExtensionData = EasingDefinition.CloneExtensionData(ExtensionData)
    };
}

public sealed class ClipAnimation
{
    public List<AnimationTrack> Tracks { get; set; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    [JsonIgnore]
    public bool HasAnyKeyframes
    {
        get
        {
            for (int i = 0; i < Tracks.Count; i++)
            {
                if (Tracks[i].Keyframes.Count > 0)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public AnimationTrack? GetTrack(string propertyId)
    {
        if (string.IsNullOrWhiteSpace(propertyId))
        {
            return null;
        }

        for (int i = 0; i < Tracks.Count; i++)
        {
            if (string.Equals(Tracks[i].PropertyId, propertyId, StringComparison.Ordinal))
            {
                return Tracks[i];
            }
        }

        return null;
    }

    public AnimationTrack GetOrCreateTrack(PropertyDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        AnimationTrack? existing = GetTrack(definition.PropertyId);
        if (existing is not null)
        {
            return existing;
        }

        var created = new AnimationTrack
        {
            Id = AnimationTrack.CreateId(),
            PropertyId = definition.PropertyId,
            ValueType = definition.ValueType
        };
        Tracks.Add(created);
        return created;
    }

    public bool RemoveTrack(string propertyId)
    {
        if (string.IsNullOrWhiteSpace(propertyId))
        {
            return false;
        }

        int idx = Tracks.FindIndex(t => string.Equals(t.PropertyId, propertyId, StringComparison.Ordinal));
        if (idx < 0)
        {
            return false;
        }

        Tracks.RemoveAt(idx);
        return true;
    }

    public ClipAnimation Clone() => new()
    {
        Tracks = Tracks.Select(t => t.Clone()).ToList(),
        ExtensionData = EasingDefinition.CloneExtensionData(ExtensionData)
    };
}

public readonly record struct AnimationEvaluationContext(
    long GlobalTimeUs,
    long ClipStartUs,
    long ClipDurationUs,
    double Bass = 0.0,
    double Mid = 0.0,
    double Treble = 0.0,
    double BeatPulse = 0.0)
{
    public long ClipLocalUs => Math.Max(0L, GlobalTimeUs - ClipStartUs);
}
