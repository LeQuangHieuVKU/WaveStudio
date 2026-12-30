using System.Text.Json;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;

namespace WaveStudio.Core.Commands;

public sealed record ClipTransformPatch(
    double? X = null,
    double? Y = null,
    double? Scale = null,
    double? Opacity = null,
    FitMode? FitMode = null,
    CropRect? Crop = null,
    long? KeyframeLocalTimeUs = null,
    EasingKind KeyframeEasing = EasingKind.EaseInOut);

/// <summary>
/// Atomic undoable command updating a clip's normalized Transform (X, Y, Scale, Opacity), FitMode, and Crop.
/// When a channel already has keyframes and KeyframeLocalTimeUs is supplied, upserts the keyframe at that timestamp
/// so slider/overlay edits on keyframed clips (including Lyrics) take immediate effect and undo cleanly.
/// </summary>
public sealed class UpdateClipTransformCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly Transform2D? _beforeTransform;
    private readonly FitMode? _oldFitMode;
    private readonly CropRect? _oldCrop;

    private readonly Transform2D _afterTransform;
    private readonly FitMode? _newFitMode;
    private readonly CropRect? _newCrop;

    public UpdateClipTransformCommand(
        Project project,
        Clip clip,
        ClipTransformPatch patch,
        string? description = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        ArgumentNullException.ThrowIfNull(patch);

        Description = string.IsNullOrWhiteSpace(description) ? $"Transform '{clip.Name}'" : description;

        _beforeTransform = CloneTransform(clip.Transform);
        _oldFitMode = clip.FitMode;
        _oldCrop = CloneCrop(clip.Crop);

        _afterTransform = CloneTransform(clip.Transform) ?? new Transform2D();
        ApplyChannel(_afterTransform.X, patch.X, patch.KeyframeLocalTimeUs, patch.KeyframeEasing);
        ApplyChannel(_afterTransform.Y, patch.Y, patch.KeyframeLocalTimeUs, patch.KeyframeEasing);
        ApplyChannel(_afterTransform.Scale, patch.Scale is double s ? Math.Max(0.01, s) : null, patch.KeyframeLocalTimeUs, patch.KeyframeEasing);
        ApplyChannel(_afterTransform.Opacity, patch.Opacity is double o ? Math.Clamp(o, 0.0, 1.0) : null, patch.KeyframeLocalTimeUs, patch.KeyframeEasing);

        _newFitMode = patch.FitMode ?? _oldFitMode;
        _newCrop = patch.Crop is not null ? CloneCrop(patch.Crop) : CloneCrop(_oldCrop);
    }

    public string Description { get; }

    public void Execute()
    {
        _clip.Transform = CloneTransform(_afterTransform);
        _clip.FitMode = _newFitMode;
        _clip.Crop = CloneCrop(_newCrop);
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.Transform = CloneTransform(_beforeTransform);
        _clip.FitMode = _oldFitMode;
        _clip.Crop = CloneCrop(_oldCrop);
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    private static void ApplyChannel(ModulatedFloat channel, double? newValue, long? keyframeLocalUs, EasingKind easing)
    {
        if (!newValue.HasValue)
        {
            return;
        }

        channel.Value = newValue.Value;
        if (channel.Keyframes.Count > 0 && keyframeLocalUs.HasValue)
        {
            channel.UpsertKeyframe(keyframeLocalUs.Value, newValue.Value, easing);
        }
    }

    private static Transform2D? CloneTransform(Transform2D? tr) => tr is null
        ? null
        : new Transform2D
        {
            X = tr.X.Clone(),
            Y = tr.Y.Clone(),
            Scale = tr.Scale.Clone(),
            ScaleY = tr.ScaleY?.Clone(),
            Rotation = tr.Rotation.Clone(),
            Opacity = tr.Opacity.Clone(),
            AnchorX = tr.AnchorX,
            AnchorY = tr.AnchorY,
            SkewX = tr.SkewX,
            SkewY = tr.SkewY
        };

    private static CropRect? CloneCrop(CropRect? crop) => crop is null
        ? null
        : new CropRect
        {
            Top = Math.Clamp(crop.Top, 0.0, 0.95),
            Right = Math.Clamp(crop.Right, 0.0, 0.95),
            Bottom = Math.Clamp(crop.Bottom, 0.0, 0.95),
            Left = Math.Clamp(crop.Left, 0.0, 0.95)
        };
}

/// <summary>
/// Reusable snapshot-based undoable property patch command for Visualizer, BassPulse, BeatFlash,
/// Text, and Video playback settings (one atomic undo step per Inspector commit).
/// </summary>
public sealed class UpdateClipPropertiesCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly string _beforeJson;
    private readonly string _afterJson;

    public UpdateClipPropertiesCommand(
        Project project,
        Clip clip,
        string description,
        Action<Clip> applyPatch)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(applyPatch);

        Description = description;
        _beforeJson = JsonSerializer.Serialize(clip, ProjectSerializer.Options);

        Clip scratch = JsonSerializer.Deserialize<Clip>(_beforeJson, ProjectSerializer.Options)
            ?? throw new InvalidOperationException("Failed to clone clip for property patch.");
        applyPatch(scratch);
        _afterJson = JsonSerializer.Serialize(scratch, ProjectSerializer.Options);
    }

    public string Description { get; }

    public void Execute()
    {
        ApplySnapshot(_afterJson);
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        ApplySnapshot(_beforeJson);
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    private void ApplySnapshot(string json)
    {
        Clip snapshot = JsonSerializer.Deserialize<Clip>(json, ProjectSerializer.Options)
            ?? throw new InvalidOperationException("Failed to deserialize clip property snapshot.");

        _clip.Name = snapshot.Name;
        _clip.Enabled = snapshot.Enabled;
        _clip.StartUs = snapshot.StartUs;
        _clip.DurationUs = snapshot.DurationUs;
        _clip.SourceInUs = snapshot.SourceInUs;
        _clip.SourceOutUs = snapshot.SourceOutUs;
        _clip.FitMode = snapshot.FitMode;
        _clip.Crop = snapshot.Crop;
        _clip.ImageFilter = snapshot.ImageFilter;
        _clip.PlaybackSpeed = snapshot.PlaybackSpeed;
        _clip.Volume = snapshot.Volume;
        _clip.EndBehavior = snapshot.EndBehavior;
        _clip.TimingBehavior = snapshot.TimingBehavior;
        _clip.VideoAudio = snapshot.VideoAudio;
        _clip.Transform = snapshot.Transform;
        _clip.Visualizer = snapshot.Visualizer;
        _clip.Effect = snapshot.Effect;
        _clip.Text = snapshot.Text;
        _clip.Animation = snapshot.Animation;
    }
}

/// <summary>
/// Updates an Effect clip's targeting mode and target tracks while strictly enforcing Spec Section 10.2:
/// SpecificTrack ONLY permits visual tracks strictly BELOW the Effect track's Z-order.
/// </summary>
public sealed class UpdateEffectTargetingCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _effectClip;
    private readonly EffectTargetMode _oldMode;
    private readonly List<string> _oldTargetTrackIds;
    private readonly EffectTargetMode _newMode;
    private readonly List<string> _newTargetTrackIds;

    public UpdateEffectTargetingCommand(
        Project project,
        Track effectTrack,
        Clip effectClip,
        EffectTargetMode newMode,
        IEnumerable<string>? proposedTargetTrackIds = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        ArgumentNullException.ThrowIfNull(effectTrack);
        _effectClip = effectClip ?? throw new ArgumentNullException(nameof(effectClip));

        if (effectClip.Effect is null)
        {
            throw new InvalidOperationException($"Clip '{effectClip.Id}' does not carry an Effect payload.");
        }

        _oldMode = effectClip.Effect.Targeting.Mode;
        _oldTargetTrackIds = [.. effectClip.Effect.Targeting.TargetTrackIds];
        _newMode = newMode;

        // Enforce strict below-Z-order invariant (Spec 10.2): reject any track at or above effectTrack.ZOrder or Audio.
        HashSet<string> allowedBelowIds = project.Tracks
            .Where(t => t.ZOrder < effectTrack.ZOrder && t.Type != TrackType.Audio)
            .Select(t => t.Id)
            .ToHashSet(StringComparer.Ordinal);

        List<string> accepted = [];
        List<string> rejected = [];
        if (newMode == EffectTargetMode.SpecificTrack && proposedTargetTrackIds is not null)
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (string id in proposedTargetTrackIds)
            {
                if (!seen.Add(id))
                {
                    continue;
                }

                if (allowedBelowIds.Contains(id))
                {
                    accepted.Add(id);
                }
                else
                {
                    rejected.Add(id);
                }
            }
        }

        _newTargetTrackIds = accepted;
        RejectedTrackIds = rejected;
    }

    public IReadOnlyList<string> RejectedTrackIds { get; }
    public IReadOnlyList<string> AcceptedTrackIds => _newTargetTrackIds;
    public string Description => $"Update Effect Targeting '{_effectClip.Name}'";

    public void Execute()
    {
        _effectClip.Effect!.Targeting.Mode = _newMode;
        _effectClip.Effect.Targeting.TargetTrackIds = [.. _newTargetTrackIds];
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _effectClip.Effect!.Targeting.Mode = _oldMode;
        _effectClip.Effect.Targeting.TargetTrackIds = [.. _oldTargetTrackIds];
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}
