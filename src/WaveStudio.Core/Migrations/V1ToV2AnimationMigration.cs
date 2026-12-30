using System.Text.Json;
using System.Text.Json.Nodes;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;

namespace WaveStudio.Core.Migrations;

/// <summary>
/// Migrates schema v1 project JSON into v2 by translating any legacy <see cref="ModulatedFloat.Keyframes"/>
/// into unified <c>clip.animation.tracks</c> losslessly while preserving all existing fields and modulations.
/// </summary>
public sealed class V1ToV2AnimationMigration : IProjectMigration
{
    public int FromVersion => 1;
    public int ToVersion => 2;

    public Result<JsonObject> Migrate(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (document["tracks"] is JsonArray tracks)
        {
            foreach (JsonNode? trackNode in tracks)
            {
                if (trackNode is not JsonObject trackObj || trackObj["clips"] is not JsonArray clips)
                {
                    continue;
                }

                foreach (JsonNode? clipNode in clips)
                {
                    if (clipNode is JsonObject clipObj)
                    {
                        MigrateClip(clipObj);
                    }
                }
            }
        }

        document["schemaVersion"] = ToVersion;
        return Result<JsonObject>.Ok(document);
    }

    private static void MigrateClip(JsonObject clipObj)
    {
        var migratedTracks = new List<AnimationTrack>();

        if (clipObj["transform"] is JsonObject tr)
        {
            ModulatedFloat? x = TryDeserializeModulated(tr["x"]);
            ModulatedFloat? y = TryDeserializeModulated(tr["y"]);
            if (HasKeyframes(x) || HasKeyframes(y))
            {
                migratedTracks.Add(BuildVector2Track(
                    "transform.position",
                    x ?? ModulatedFloat.From(0.5),
                    y ?? ModulatedFloat.From(0.5)));
            }

            ModulatedFloat? scale = TryDeserializeModulated(tr["scale"]);
            ModulatedFloat? scaleY = TryDeserializeModulated(tr["scaleY"]);
            if (HasKeyframes(scale) || HasKeyframes(scaleY))
            {
                ModulatedFloat sx = scale ?? ModulatedFloat.From(1.0);
                ModulatedFloat sy = scaleY ?? sx;
                migratedTracks.Add(BuildVector2Track("transform.scale", sx, sy));
            }

            ModulatedFloat? rotation = TryDeserializeModulated(tr["rotation"]);
            if (HasKeyframes(rotation))
            {
                migratedTracks.Add(BuildFloatTrack("transform.rotation", rotation!));
            }

            ModulatedFloat? opacity = TryDeserializeModulated(tr["opacity"]);
            if (HasKeyframes(opacity))
            {
                migratedTracks.Add(BuildFloatTrack("transform.opacity", opacity!));
            }
        }

        if (clipObj["visualizer"] is JsonObject viz)
        {
            TryAddFloatTrack(migratedTracks, "visualizer.sensitivity", viz["sensitivity"]);
            TryAddFloatTrack(migratedTracks, "visualizer.intensity", viz["intensity"]);
        }

        if (clipObj["effect"] is JsonObject fx)
        {
            string? kind = fx["kind"]?.GetValue<string>();
            if (string.Equals(kind, nameof(EffectKind.BassPulse), StringComparison.OrdinalIgnoreCase))
            {
                TryAddFloatTrack(migratedTracks, "effect.bassPulse.sensitivity", fx["sensitivity"]);
                TryAddFloatTrack(migratedTracks, "effect.bassPulse.intensity", fx["intensity"]);
                TryAddFloatTrack(migratedTracks, "effect.bassPulse.minScale", fx["minScale"]);
                TryAddFloatTrack(migratedTracks, "effect.bassPulse.maxScale", fx["maxScale"]);
            }
            else if (string.Equals(kind, nameof(EffectKind.BeatFlash), StringComparison.OrdinalIgnoreCase))
            {
                TryAddFloatTrack(migratedTracks, "effect.beatFlash.intensity", fx["flashIntensity"]);
            }
            else if (string.Equals(kind, nameof(EffectKind.Glow), StringComparison.OrdinalIgnoreCase))
            {
                TryAddFloatTrack(migratedTracks, "effect.glow.intensity", fx["intensity"]);
            }
            else if (string.Equals(kind, nameof(EffectKind.Vignette), StringComparison.OrdinalIgnoreCase))
            {
                TryAddFloatTrack(migratedTracks, "effect.vignette.intensity", fx["intensity"]);
            }
        }

        if (migratedTracks.Count == 0)
        {
            return;
        }

        JsonObject animationObj = clipObj["animation"] as JsonObject ?? new JsonObject();
        clipObj["animation"] = animationObj;

        JsonArray tracksArr = animationObj["tracks"] as JsonArray ?? new JsonArray();
        animationObj["tracks"] = tracksArr;

        var existingPropertyIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? existing in tracksArr)
        {
            string? propId = existing?["propertyId"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(propId))
            {
                existingPropertyIds.Add(propId);
            }
        }

        foreach (AnimationTrack track in migratedTracks)
        {
            if (existingPropertyIds.Add(track.PropertyId))
            {
                JsonNode? serialized = JsonSerializer.SerializeToNode(track, ProjectSerializer.Options);
                if (serialized is not null)
                {
                    tracksArr.Add(serialized);
                }
            }
        }
    }

    private static void TryAddFloatTrack(List<AnimationTrack> output, string propertyId, JsonNode? node)
    {
        ModulatedFloat? mod = TryDeserializeModulated(node);
        if (HasKeyframes(mod))
        {
            output.Add(BuildFloatTrack(propertyId, mod!));
        }
    }

    private static bool HasKeyframes(ModulatedFloat? mod) => mod is not null && mod.Keyframes.Count > 0;

    private static ModulatedFloat? TryDeserializeModulated(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        try
        {
            return node.Deserialize<ModulatedFloat>(ProjectSerializer.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static AnimationTrack BuildFloatTrack(string propertyId, ModulatedFloat mod)
    {
        List<FloatKeyframe> sorted = mod.Keyframes
            .OrderBy(k => k.TimeUs)
            .ToList();

        // Deduplicate exact timestamps (last wins, matching legacy behavior).
        var dedup = new List<FloatKeyframe>(sorted.Count);
        foreach (FloatKeyframe kf in sorted)
        {
            long t = Math.Max(0L, kf.TimeUs);
            if (dedup.Count > 0 && dedup[^1].TimeUs == t)
            {
                dedup[^1] = new FloatKeyframe { TimeUs = t, Value = kf.Value, Easing = kf.Easing };
            }
            else
            {
                dedup.Add(new FloatKeyframe { TimeUs = t, Value = kf.Value, Easing = kf.Easing });
            }
        }

        var track = new AnimationTrack
        {
            Id = AnimationTrack.CreateId(),
            PropertyId = propertyId,
            ValueType = PropertyValueType.Float
        };

        for (int i = 0; i < dedup.Count; i++)
        {
            FloatKeyframe curr = dedup[i];
            // Legacy ModulatedFloat stored segment [i -> i+1] easing on keyframe i+1.
            EasingKind outgoingKind = i + 1 < dedup.Count ? dedup[i + 1].Easing : curr.Easing;
            (InterpolationMode interp, EasingDefinition easing) = ConvertLegacyEasing(outgoingKind);

            track.Keyframes.Add(new Keyframe
            {
                Id = Keyframe.CreateId(),
                TimeUs = curr.TimeUs,
                Value = AnimationValue.FromFloat(curr.Value),
                Interpolation = interp,
                Easing = easing
            });
        }

        return track;
    }

    private static AnimationTrack BuildVector2Track(string propertyId, ModulatedFloat xMod, ModulatedFloat yMod)
    {
        var allTimes = new SortedSet<long>();
        foreach (FloatKeyframe kf in xMod.Keyframes)
        {
            allTimes.Add(Math.Max(0L, kf.TimeUs));
        }

        foreach (FloatKeyframe kf in yMod.Keyframes)
        {
            allTimes.Add(Math.Max(0L, kf.TimeUs));
        }

        List<long> times = allTimes.ToList();
        var track = new AnimationTrack
        {
            Id = AnimationTrack.CreateId(),
            PropertyId = propertyId,
            ValueType = PropertyValueType.Vector2
        };

        for (int i = 0; i < times.Count; i++)
        {
            long t = times[i];
            double vx = xMod.EvaluateAt(t);
            double vy = yMod.EvaluateAt(t);

            EasingKind outgoingKind = EasingKind.EaseInOut;
            if (i + 1 < times.Count)
            {
                long nextT = times[i + 1];
                FloatKeyframe? nextX = xMod.Keyframes.FirstOrDefault(k => Math.Max(0L, k.TimeUs) == nextT);
                FloatKeyframe? nextY = yMod.Keyframes.FirstOrDefault(k => Math.Max(0L, k.TimeUs) == nextT);
                outgoingKind = nextX?.Easing ?? nextY?.Easing ?? EasingKind.EaseInOut;
            }
            else
            {
                FloatKeyframe? currX = xMod.Keyframes.FirstOrDefault(k => Math.Max(0L, k.TimeUs) == t);
                FloatKeyframe? currY = yMod.Keyframes.FirstOrDefault(k => Math.Max(0L, k.TimeUs) == t);
                outgoingKind = currX?.Easing ?? currY?.Easing ?? EasingKind.EaseInOut;
            }

            (InterpolationMode interp, EasingDefinition easing) = ConvertLegacyEasing(outgoingKind);
            track.Keyframes.Add(new Keyframe
            {
                Id = Keyframe.CreateId(),
                TimeUs = t,
                Value = AnimationValue.FromVector2(vx, vy),
                Interpolation = interp,
                Easing = easing
            });
        }

        return track;
    }

    private static (InterpolationMode Interpolation, EasingDefinition Easing) ConvertLegacyEasing(EasingKind kind) =>
        kind == EasingKind.Linear
            ? (InterpolationMode.Linear, EasingDefinition.Linear)
            : (InterpolationMode.CubicBezier, EasingDefinition.FromLegacyEasing(kind));
}
