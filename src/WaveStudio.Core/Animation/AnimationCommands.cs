using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Animation;

public sealed record KeyframeRef(string PropertyId, string KeyframeId);

public sealed record KeyframeClipboardItem(
    string PropertyId,
    long RelativeTimeUs,
    AnimationValue Value,
    InterpolationMode Interpolation,
    EasingDefinition Easing);

public static class KeyframeClipboard
{
    public static IReadOnlyList<KeyframeClipboardItem> Capture(Clip clip, IEnumerable<KeyframeRef> selection)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentNullException.ThrowIfNull(selection);

        if (clip.Animation is null)
        {
            return [];
        }

        var matched = new List<(string PropertyId, Keyframe Keyframe)>();
        var seen = new HashSet<(string, string)>();

        foreach (KeyframeRef item in selection)
        {
            if (!seen.Add((item.PropertyId, item.KeyframeId)))
            {
                continue;
            }

            AnimationTrack? track = clip.Animation.GetTrack(item.PropertyId);
            Keyframe? kf = track?.Keyframes.FirstOrDefault(k => string.Equals(k.Id, item.KeyframeId, StringComparison.Ordinal));
            if (kf is not null)
            {
                matched.Add((item.PropertyId, kf));
            }
        }

        if (matched.Count == 0)
        {
            return [];
        }

        long minTimeUs = matched.Min(m => m.Keyframe.TimeUs);
        var items = new List<KeyframeClipboardItem>(matched.Count);
        foreach ((string propertyId, Keyframe kf) in matched)
        {
            items.Add(new KeyframeClipboardItem(
                PropertyId: propertyId,
                RelativeTimeUs: Math.Max(0L, kf.TimeUs - minTimeUs),
                Value: kf.Value.Clone(),
                Interpolation: kf.Interpolation,
                Easing: kf.Easing.Clone()));
        }

        return items;
    }
}

public sealed class AddOrUpdateKeyframeCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly ClipAnimation? _beforeAnimation;
    private readonly ClipAnimation _afterAnimation;

    public AddOrUpdateKeyframeCommand(
        Project project,
        Clip clip,
        string propertyId,
        long timeUs,
        AnimationValue value,
        InterpolationMode? interpolation = null,
        EasingDefinition? easing = null,
        string? description = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
        ArgumentNullException.ThrowIfNull(value);

        if (!PropertyRegistry.TryGet(propertyId, out PropertyDefinition def))
        {
            throw new ArgumentException($"Unknown animation property '{propertyId}'.", nameof(propertyId));
        }

        if (!def.IsSupportedByClip(clip))
        {
            throw new InvalidOperationException($"Property '{propertyId}' is not supported by clip '{clip.Id}' ({clip.Type}).");
        }

        Description = string.IsNullOrWhiteSpace(description)
            ? $"Keyframe {def.DisplayName} on '{clip.Name}'"
            : description;

        _beforeAnimation = clip.Animation?.Clone();
        _afterAnimation = clip.Animation?.Clone() ?? new ClipAnimation();

        AnimationTrack track = _afterAnimation.GetOrCreateTrack(def);
        AnimationValue clampedValue = PropertyRegistry.ClampValue(def, value);

        InterpolationMode? validatedInterp = interpolation;
        if (validatedInterp.HasValue && !def.AllowedInterpolations.Contains(validatedInterp.Value))
        {
            validatedInterp = def.AllowedInterpolations[0];
        }

        Keyframe upserted = track.UpsertKeyframe(timeUs, clampedValue, validatedInterp, easing);
        Keyframe validated = PropertyRegistry.ValidateKeyframe(def, upserted);
        upserted.Value = validated.Value;
        upserted.Interpolation = validated.Interpolation;
        upserted.Easing = validated.Easing;

        ResultKeyframeId = upserted.Id;
        ResultTimeUs = upserted.TimeUs;
    }

    public string ResultKeyframeId { get; }
    public long ResultTimeUs { get; }
    public string Description { get; }

    public void Execute()
    {
        _clip.Animation = _afterAnimation.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.Animation = _beforeAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class DeleteKeyframesCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly ClipAnimation? _beforeAnimation;
    private readonly ClipAnimation? _afterAnimation;

    public DeleteKeyframesCommand(
        Project project,
        Clip clip,
        IEnumerable<KeyframeRef> targets,
        string? description = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        ArgumentNullException.ThrowIfNull(targets);

        List<KeyframeRef> targetList = targets.ToList();
        Description = string.IsNullOrWhiteSpace(description)
            ? (targetList.Count == 1 ? $"Delete Keyframe on '{clip.Name}'" : $"Delete {targetList.Count} Keyframes on '{clip.Name}'")
            : description;

        _beforeAnimation = clip.Animation?.Clone();
        if (_beforeAnimation is null)
        {
            _afterAnimation = null;
            return;
        }

        ClipAnimation next = _beforeAnimation.Clone();
        int removed = 0;

        foreach (KeyframeRef target in targetList)
        {
            AnimationTrack? track = next.GetTrack(target.PropertyId);
            if (track is not null && track.RemoveKeyframeById(target.KeyframeId))
            {
                removed++;
                if (track.Keyframes.Count == 0)
                {
                    next.RemoveTrack(track.PropertyId);
                }
            }
        }

        RemovedCount = removed;
        _afterAnimation = next.Tracks.Count > 0 ? next : null;
    }

    public DeleteKeyframesCommand(
        Project project,
        Clip clip,
        IEnumerable<string> keyframeIds,
        string? description = null)
        : this(project, clip, ResolveRefs(clip, keyframeIds), description)
    {
    }

    public int RemovedCount { get; }
    public string Description { get; }

    public void Execute()
    {
        _clip.Animation = _afterAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.Animation = _beforeAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    private static IEnumerable<KeyframeRef> ResolveRefs(Clip clip, IEnumerable<string> keyframeIds)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentNullException.ThrowIfNull(keyframeIds);

        if (clip.Animation is null)
        {
            yield break;
        }

        var idSet = new HashSet<string>(keyframeIds, StringComparer.Ordinal);
        foreach (AnimationTrack track in clip.Animation.Tracks)
        {
            foreach (Keyframe kf in track.Keyframes)
            {
                if (idSet.Contains(kf.Id))
                {
                    yield return new KeyframeRef(track.PropertyId, kf.Id);
                }
            }
        }
    }
}

public sealed class MoveKeyframesCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly ClipAnimation? _beforeAnimation;
    private readonly ClipAnimation? _afterAnimation;

    public MoveKeyframesCommand(
        Project project,
        Clip clip,
        IEnumerable<KeyframeRef> targets,
        long deltaUs,
        long minTimeUs = 0,
        long? maxTimeUs = null,
        string? description = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        ArgumentNullException.ThrowIfNull(targets);

        List<KeyframeRef> targetList = targets.ToList();
        Description = string.IsNullOrWhiteSpace(description)
            ? (targetList.Count == 1 ? $"Move Keyframe on '{clip.Name}'" : $"Move {targetList.Count} Keyframes on '{clip.Name}'")
            : description;

        _beforeAnimation = clip.Animation?.Clone();
        if (_beforeAnimation is null || targetList.Count == 0 || deltaUs == 0)
        {
            _afterAnimation = _beforeAnimation?.Clone();
            EffectiveDeltaUs = 0;
            return;
        }

        ClipAnimation next = _beforeAnimation.Clone();
        var byTrack = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (KeyframeRef target in targetList)
        {
            if (!byTrack.TryGetValue(target.PropertyId, out HashSet<string>? ids))
            {
                ids = new HashSet<string>(StringComparer.Ordinal);
                byTrack[target.PropertyId] = ids;
            }

            ids.Add(target.KeyframeId);
        }

        // Compute group-clamped delta so moving a selection against 0 (or maxTimeUs) preserves relative spacing.
        long minSelected = long.MaxValue;
        long maxSelected = long.MinValue;
        foreach ((string propId, HashSet<string> ids) in byTrack)
        {
            AnimationTrack? track = next.GetTrack(propId);
            if (track is null)
            {
                continue;
            }

            foreach (Keyframe kf in track.Keyframes)
            {
                if (ids.Contains(kf.Id))
                {
                    if (kf.TimeUs < minSelected) minSelected = kf.TimeUs;
                    if (kf.TimeUs > maxSelected) maxSelected = kf.TimeUs;
                }
            }
        }

        if (minSelected == long.MaxValue)
        {
            _afterAnimation = next;
            EffectiveDeltaUs = 0;
            return;
        }

        long lowerBound = Math.Max(0L, minTimeUs);
        long effectiveDelta = deltaUs;
        if (minSelected + effectiveDelta < lowerBound)
        {
            effectiveDelta = lowerBound - minSelected;
        }

        if (maxTimeUs.HasValue && maxTimeUs.Value >= lowerBound)
        {
            long span = maxSelected - minSelected;
            if (span <= maxTimeUs.Value - lowerBound && maxSelected + effectiveDelta > maxTimeUs.Value)
            {
                effectiveDelta = maxTimeUs.Value - maxSelected;
            }
        }

        EffectiveDeltaUs = effectiveDelta;

        foreach ((string propId, HashSet<string> ids) in byTrack)
        {
            AnimationTrack? track = next.GetTrack(propId);
            if (track is null)
            {
                continue;
            }

            var moved = new List<Keyframe>();
            var remaining = new List<Keyframe>(track.Keyframes.Count);

            foreach (Keyframe kf in track.Keyframes)
            {
                if (ids.Contains(kf.Id))
                {
                    long newTime = Math.Max(lowerBound, kf.TimeUs + effectiveDelta);
                    if (maxTimeUs.HasValue)
                    {
                        newTime = Math.Min(maxTimeUs.Value, newTime);
                    }

                    kf.TimeUs = newTime;
                    moved.Add(kf);
                }
                else
                {
                    remaining.Add(kf);
                }
            }

            // Conflict resolution: moved keyframes overwrite any stationary keyframe at the exact destination timeUs.
            var occupiedTimes = new HashSet<long>(moved.Select(m => m.TimeUs));
            track.Keyframes.Clear();
            foreach (Keyframe stationary in remaining)
            {
                if (!occupiedTimes.Contains(stationary.TimeUs))
                {
                    track.Keyframes.Add(stationary);
                }
            }

            // Also deduplicate moved keyframes if clamped individually to the same boundary.
            var dedupMoved = new Dictionary<long, Keyframe>();
            foreach (Keyframe m in moved)
            {
                dedupMoved[m.TimeUs] = m;
            }

            track.Keyframes.AddRange(dedupMoved.Values);
            track.SortKeyframes();
        }

        _afterAnimation = next;
    }

    public long EffectiveDeltaUs { get; }
    public string Description { get; }

    public void Execute()
    {
        _clip.Animation = _afterAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.Animation = _beforeAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class DuplicateKeyframesCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly ClipAnimation? _beforeAnimation;
    private readonly ClipAnimation? _afterAnimation;

    public DuplicateKeyframesCommand(
        Project project,
        Clip clip,
        IEnumerable<KeyframeRef> targets,
        long timeOffsetUs,
        string? description = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        ArgumentNullException.ThrowIfNull(targets);

        List<KeyframeRef> targetList = targets.ToList();
        Description = string.IsNullOrWhiteSpace(description)
            ? $"Duplicate {targetList.Count} Keyframe(s) on '{clip.Name}'"
            : description;

        _beforeAnimation = clip.Animation?.Clone();
        var created = new List<KeyframeRef>();

        if (_beforeAnimation is null || targetList.Count == 0)
        {
            _afterAnimation = _beforeAnimation?.Clone();
            CreatedKeyframes = created;
            return;
        }

        ClipAnimation next = _beforeAnimation.Clone();
        var seen = new HashSet<(string, string)>();

        foreach (KeyframeRef target in targetList)
        {
            if (!seen.Add((target.PropertyId, target.KeyframeId)))
            {
                continue;
            }

            AnimationTrack? track = next.GetTrack(target.PropertyId);
            Keyframe? source = track?.Keyframes.FirstOrDefault(k => string.Equals(k.Id, target.KeyframeId, StringComparison.Ordinal));
            if (track is null || source is null)
            {
                continue;
            }

            long destTimeUs = Math.Max(0L, source.TimeUs + timeOffsetUs);
            Keyframe copy = source.Clone(regenerateId: true);
            copy.TimeUs = destTimeUs;

            track.RemoveKeyframeAt(destTimeUs, toleranceUs: 0);
            track.Keyframes.Add(copy);
            track.SortKeyframes();
            created.Add(new KeyframeRef(track.PropertyId, copy.Id));
        }

        _afterAnimation = next;
        CreatedKeyframes = created;
    }

    public IReadOnlyList<KeyframeRef> CreatedKeyframes { get; }
    public string Description { get; }

    public void Execute()
    {
        _clip.Animation = _afterAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.Animation = _beforeAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class PasteKeyframesCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly ClipAnimation? _beforeAnimation;
    private readonly ClipAnimation? _afterAnimation;

    public PasteKeyframesCommand(
        Project project,
        Clip clip,
        IEnumerable<KeyframeClipboardItem> clipboardItems,
        long targetTimeUs,
        string? description = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        ArgumentNullException.ThrowIfNull(clipboardItems);

        List<KeyframeClipboardItem> items = clipboardItems.ToList();
        Description = string.IsNullOrWhiteSpace(description)
            ? $"Paste {items.Count} Keyframe(s) on '{clip.Name}'"
            : description;

        _beforeAnimation = clip.Animation?.Clone();
        var pasted = new List<KeyframeRef>();

        if (items.Count == 0)
        {
            _afterAnimation = _beforeAnimation?.Clone();
            PastedKeyframes = pasted;
            return;
        }

        ClipAnimation next = _beforeAnimation?.Clone() ?? new ClipAnimation();
        long baseTime = Math.Max(0L, targetTimeUs);

        foreach (KeyframeClipboardItem item in items)
        {
            if (!PropertyRegistry.TryGet(item.PropertyId, out PropertyDefinition def) || !def.IsSupportedByClip(clip))
            {
                continue;
            }

            AnimationTrack track = next.GetOrCreateTrack(def);
            long destTimeUs = Math.Max(0L, baseTime + Math.Max(0L, item.RelativeTimeUs));
            Keyframe candidate = PropertyRegistry.ValidateKeyframe(def, new Keyframe
            {
                Id = Keyframe.CreateId(),
                TimeUs = destTimeUs,
                Value = item.Value.Clone(),
                Interpolation = item.Interpolation,
                Easing = item.Easing.Clone()
            });

            track.RemoveKeyframeAt(destTimeUs, toleranceUs: 0);
            track.Keyframes.Add(candidate);
            track.SortKeyframes();
            pasted.Add(new KeyframeRef(track.PropertyId, candidate.Id));
        }

        _afterAnimation = next.Tracks.Count > 0 ? next : null;
        PastedKeyframes = pasted;
    }

    public IReadOnlyList<KeyframeRef> PastedKeyframes { get; }
    public string Description { get; }

    public void Execute()
    {
        _clip.Animation = _afterAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.Animation = _beforeAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class UpdateKeyframeEasingCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly ClipAnimation? _beforeAnimation;
    private readonly ClipAnimation? _afterAnimation;

    public UpdateKeyframeEasingCommand(
        Project project,
        Clip clip,
        IEnumerable<KeyframeRef> targets,
        InterpolationMode interpolation,
        EasingDefinition? easing = null,
        string? description = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        ArgumentNullException.ThrowIfNull(targets);

        List<KeyframeRef> targetList = targets.ToList();
        Description = string.IsNullOrWhiteSpace(description)
            ? $"Update Keyframe Easing on '{clip.Name}'"
            : description;

        _beforeAnimation = clip.Animation?.Clone();
        if (_beforeAnimation is null || targetList.Count == 0)
        {
            _afterAnimation = _beforeAnimation?.Clone();
            return;
        }

        ClipAnimation next = _beforeAnimation.Clone();
        int updated = 0;

        foreach (KeyframeRef target in targetList)
        {
            AnimationTrack? track = next.GetTrack(target.PropertyId);
            Keyframe? kf = track?.Keyframes.FirstOrDefault(k => string.Equals(k.Id, target.KeyframeId, StringComparison.Ordinal));
            if (track is null || kf is null)
            {
                continue;
            }

            bool forceHold = track.ValueType is PropertyValueType.Bool or PropertyValueType.Enum;
            InterpolationMode effectiveInterp = forceHold ? InterpolationMode.Hold : interpolation;
            EasingDefinition effectiveEasing = effectiveInterp switch
            {
                InterpolationMode.Hold => EasingDefinition.Hold,
                InterpolationMode.Linear => EasingDefinition.Linear,
                _ => easing is not null ? easing.Clone() : EasingDefinition.EaseInOut
            };

            kf.Interpolation = effectiveInterp;
            kf.Easing = effectiveEasing;
            updated++;
        }

        UpdatedCount = updated;
        _afterAnimation = next;
    }

    public int UpdatedCount { get; }
    public string Description { get; }

    public void Execute()
    {
        _clip.Animation = _afterAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.Animation = _beforeAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class ClearPropertyTrackCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly string _propertyId;
    private readonly ClipAnimation? _beforeAnimation;
    private readonly ClipAnimation? _afterAnimation;
    private readonly List<FloatKeyframe>? _beforeLegacyPrimary;
    private readonly List<FloatKeyframe>? _beforeLegacySecondary;

    public ClearPropertyTrackCommand(
        Project project,
        Clip clip,
        string propertyId,
        string? description = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
        _propertyId = propertyId;

        string label = PropertyRegistry.TryGet(propertyId, out PropertyDefinition def) ? def.DisplayName : propertyId;
        Description = string.IsNullOrWhiteSpace(description)
            ? $"Clear {label} Keyframes on '{clip.Name}'"
            : description;

        _beforeAnimation = clip.Animation?.Clone();
        if (_beforeAnimation is not null)
        {
            ClipAnimation next = _beforeAnimation.Clone();
            next.RemoveTrack(propertyId);
            _afterAnimation = next.Tracks.Count > 0 ? next : null;
        }

        (_beforeLegacyPrimary, _beforeLegacySecondary) = CaptureLegacyKeyframes(clip, propertyId);
    }

    public string Description { get; }

    public void Execute()
    {
        _clip.Animation = _afterAnimation?.Clone();
        ClearLegacyKeyframes(_clip, _propertyId);
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.Animation = _beforeAnimation?.Clone();
        RestoreLegacyKeyframes(_clip, _propertyId, _beforeLegacyPrimary, _beforeLegacySecondary);
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    internal static (List<FloatKeyframe>? Primary, List<FloatKeyframe>? Secondary) CaptureLegacyKeyframes(Clip clip, string propertyId)
    {
        switch (propertyId)
        {
            case "transform.position":
                return (CloneLegacyList(clip.Transform?.X.Keyframes), CloneLegacyList(clip.Transform?.Y.Keyframes));
            case "transform.scale":
                return (CloneLegacyList(clip.Transform?.Scale.Keyframes), CloneLegacyList(clip.Transform?.ScaleY?.Keyframes));
            default:
                ModulatedFloat? mod = AnimationEvaluator.ResolveModulatedFloat(clip, propertyId);
                return (CloneLegacyList(mod?.Keyframes), null);
        }
    }

    internal static void ClearLegacyKeyframes(Clip clip, string propertyId)
    {
        switch (propertyId)
        {
            case "transform.position":
                clip.Transform?.X.Keyframes.Clear();
                clip.Transform?.Y.Keyframes.Clear();
                break;
            case "transform.scale":
                clip.Transform?.Scale.Keyframes.Clear();
                clip.Transform?.ScaleY?.Keyframes.Clear();
                break;
            default:
                AnimationEvaluator.ResolveModulatedFloat(clip, propertyId)?.Keyframes.Clear();
                break;
        }
    }

    internal static void RestoreLegacyKeyframes(
        Clip clip,
        string propertyId,
        List<FloatKeyframe>? primary,
        List<FloatKeyframe>? secondary)
    {
        switch (propertyId)
        {
            case "transform.position":
                if (clip.Transform is not null)
                {
                    ReplaceLegacyList(clip.Transform.X.Keyframes, primary);
                    ReplaceLegacyList(clip.Transform.Y.Keyframes, secondary);
                }

                break;
            case "transform.scale":
                if (clip.Transform is not null)
                {
                    ReplaceLegacyList(clip.Transform.Scale.Keyframes, primary);
                    if (clip.Transform.ScaleY is not null)
                    {
                        ReplaceLegacyList(clip.Transform.ScaleY.Keyframes, secondary);
                    }
                }

                break;
            default:
                ModulatedFloat? mod = AnimationEvaluator.ResolveModulatedFloat(clip, propertyId);
                if (mod is not null)
                {
                    ReplaceLegacyList(mod.Keyframes, primary);
                }

                break;
        }
    }

    private static List<FloatKeyframe>? CloneLegacyList(List<FloatKeyframe>? source) =>
        source is null || source.Count == 0
            ? null
            : source.Select(k => new FloatKeyframe { TimeUs = k.TimeUs, Value = k.Value, Easing = k.Easing }).ToList();

    private static void ReplaceLegacyList(List<FloatKeyframe> target, List<FloatKeyframe>? snapshot)
    {
        target.Clear();
        if (snapshot is not null)
        {
            target.AddRange(snapshot.Select(k => new FloatKeyframe { TimeUs = k.TimeUs, Value = k.Value, Easing = k.Easing }));
        }
    }
}

public sealed class ClearClipAnimationCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly ClipAnimation? _beforeAnimation;
    private readonly Dictionary<string, (List<FloatKeyframe>? Primary, List<FloatKeyframe>? Secondary)> _beforeLegacy = new(StringComparer.Ordinal);

    private static readonly string[] LegacyBackedProperties =
    [
        "transform.position",
        "transform.scale",
        "transform.rotation",
        "transform.opacity",
        "visualizer.sensitivity",
        "visualizer.intensity",
        "effect.bassPulse.sensitivity",
        "effect.bassPulse.intensity",
        "effect.bassPulse.minScale",
        "effect.bassPulse.maxScale",
        "effect.beatFlash.intensity",
        "effect.glow.intensity",
        "effect.vignette.intensity"
    ];

    public ClearClipAnimationCommand(Project project, Clip clip, string? description = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));

        Description = string.IsNullOrWhiteSpace(description)
            ? $"Clear All Keyframes on '{clip.Name}'"
            : description;

        _beforeAnimation = clip.Animation?.Clone();
        foreach (string propId in LegacyBackedProperties)
        {
            (List<FloatKeyframe>? p, List<FloatKeyframe>? s) = ClearPropertyTrackCommand.CaptureLegacyKeyframes(clip, propId);
            if (p is not null || s is not null)
            {
                _beforeLegacy[propId] = (p, s);
            }
        }
    }

    public string Description { get; }

    public void Execute()
    {
        _clip.Animation = null;
        foreach (string propId in _beforeLegacy.Keys)
        {
            ClearPropertyTrackCommand.ClearLegacyKeyframes(_clip, propId);
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.Animation = _beforeAnimation?.Clone();
        foreach ((string propId, (List<FloatKeyframe>? p, List<FloatKeyframe>? s)) in _beforeLegacy)
        {
            ClearPropertyTrackCommand.RestoreLegacyKeyframes(_clip, propId, p, s);
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class SetAnimatedPropertyValueCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly PropertyDefinition _definition;
    private readonly AnimationValue _beforeStaticValue;
    private readonly AnimationValue _afterStaticValue;
    private readonly ClipAnimation? _beforeAnimation;
    private readonly ClipAnimation? _afterAnimation;
    private readonly bool _updatesStatic;

    public SetAnimatedPropertyValueCommand(
        Project project,
        Clip clip,
        string propertyId,
        AnimationValue newValue,
        long clipLocalTimeUs,
        bool autoKeyframeEnabled,
        long keyframeMatchToleranceUs = 10_000,
        InterpolationMode? defaultInterpolation = null,
        EasingDefinition? defaultEasing = null,
        string? description = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyId);
        ArgumentNullException.ThrowIfNull(newValue);

        if (!PropertyRegistry.TryGet(propertyId, out PropertyDefinition def))
        {
            throw new ArgumentException($"Unknown animation property '{propertyId}'.", nameof(propertyId));
        }

        if (!def.IsSupportedByClip(clip))
        {
            throw new InvalidOperationException($"Property '{propertyId}' is not supported by clip '{clip.Id}' ({clip.Type}).");
        }

        _definition = def;
        Description = string.IsNullOrWhiteSpace(description)
            ? $"Set {def.DisplayName} on '{clip.Name}'"
            : description;

        AnimationValue clamped = PropertyRegistry.ClampValue(def, newValue);
        _beforeStaticValue = def.ReadStaticValue(clip).Clone();
        _beforeAnimation = clip.Animation?.Clone();

        long clampedTimeUs = Math.Max(0L, clipLocalTimeUs);
        long tol = Math.Max(0L, keyframeMatchToleranceUs);

        AnimationTrack? existingTrack = _beforeAnimation?.GetTrack(propertyId);
        Keyframe? existingAtPlayhead = existingTrack?.FindAtTime(clampedTimeUs, tol);

        if (autoKeyframeEnabled)
        {
            ClipAnimation next = _beforeAnimation?.Clone() ?? new ClipAnimation();
            AnimationTrack track = next.GetOrCreateTrack(def);
            Keyframe? target = track.FindAtTime(clampedTimeUs, tol);

            if (target is not null)
            {
                target.Value = clamped.Clone();
                WrittenKeyframeId = target.Id;
            }
            else
            {
                Keyframe created = track.UpsertKeyframe(clampedTimeUs, clamped, defaultInterpolation, defaultEasing);
                Keyframe validated = PropertyRegistry.ValidateKeyframe(def, created);
                created.Value = validated.Value;
                created.Interpolation = validated.Interpolation;
                created.Easing = validated.Easing;
                WrittenKeyframeId = created.Id;
            }

            DidWriteKeyframe = true;
            _afterAnimation = next;
            // Also keep static base synced when the track only has 1 keyframe (initial auto-keyframe).
            _updatesStatic = track.Keyframes.Count == 1;
            _afterStaticValue = _updatesStatic ? clamped.Clone() : _beforeStaticValue.Clone();
        }
        else if (existingAtPlayhead is not null)
        {
            ClipAnimation next = _beforeAnimation!.Clone();
            AnimationTrack track = next.GetTrack(propertyId)!;
            Keyframe target = track.FindAtTime(clampedTimeUs, tol)!;
            target.Value = clamped.Clone();

            DidWriteKeyframe = true;
            WrittenKeyframeId = target.Id;
            _afterAnimation = next;
            _updatesStatic = false;
            _afterStaticValue = _beforeStaticValue.Clone();
        }
        else
        {
            DidWriteKeyframe = false;
            WrittenKeyframeId = null;
            _afterAnimation = _beforeAnimation?.Clone();
            _updatesStatic = true;
            _afterStaticValue = clamped.Clone();
        }
    }

    public bool DidWriteKeyframe { get; }
    public string? WrittenKeyframeId { get; }
    public string Description { get; }

    public void Execute()
    {
        if (_updatesStatic)
        {
            _definition.WriteStaticValue(_clip, _afterStaticValue.Clone());
        }

        _clip.Animation = _afterAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        if (_updatesStatic)
        {
            _definition.WriteStaticValue(_clip, _beforeStaticValue.Clone());
        }

        _clip.Animation = _beforeAnimation?.Clone();
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}
