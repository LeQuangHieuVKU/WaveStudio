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
    CropRect? Crop = null);

/// <summary>
/// Atomic undoable command updating a clip's normalized Transform (X, Y, Scale, Opacity), FitMode, and Crop.
/// </summary>
public sealed class UpdateClipTransformCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly bool _hadTransform;
    private readonly double _oldX;
    private readonly double _oldY;
    private readonly double _oldScale;
    private readonly double _oldOpacity;
    private readonly FitMode? _oldFitMode;
    private readonly CropRect? _oldCrop;

    private readonly double _newX;
    private readonly double _newY;
    private readonly double _newScale;
    private readonly double _newOpacity;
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

        _hadTransform = clip.Transform is not null;
        _oldX = clip.Transform?.X.Value ?? 0.5;
        _oldY = clip.Transform?.Y.Value ?? 0.5;
        _oldScale = clip.Transform?.Scale.Value ?? 1.0;
        _oldOpacity = clip.Transform?.Opacity.Value ?? 1.0;
        _oldFitMode = clip.FitMode;
        _oldCrop = CloneCrop(clip.Crop);

        _newX = patch.X ?? _oldX;
        _newY = patch.Y ?? _oldY;
        _newScale = Math.Max(0.01, patch.Scale ?? _oldScale);
        _newOpacity = Math.Clamp(patch.Opacity ?? _oldOpacity, 0.0, 1.0);
        _newFitMode = patch.FitMode ?? _oldFitMode;
        _newCrop = patch.Crop is not null ? CloneCrop(patch.Crop) : CloneCrop(_oldCrop);
    }

    public string Description { get; }

    public void Execute()
    {
        _clip.Transform ??= new Transform2D();
        _clip.Transform.X.Value = _newX;
        _clip.Transform.Y.Value = _newY;
        _clip.Transform.Scale.Value = _newScale;
        _clip.Transform.Opacity.Value = _newOpacity;
        _clip.FitMode = _newFitMode;
        _clip.Crop = CloneCrop(_newCrop);
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        if (!_hadTransform)
        {
            _clip.Transform = null;
        }
        else
        {
            _clip.Transform ??= new Transform2D();
            _clip.Transform.X.Value = _oldX;
            _clip.Transform.Y.Value = _oldY;
            _clip.Transform.Scale.Value = _oldScale;
            _clip.Transform.Opacity.Value = _oldOpacity;
        }

        _clip.FitMode = _oldFitMode;
        _clip.Crop = CloneCrop(_oldCrop);
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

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
        _clip.FitMode = snapshot.FitMode;
        _clip.Crop = snapshot.Crop;
        _clip.PlaybackSpeed = snapshot.PlaybackSpeed;
        _clip.Volume = snapshot.Volume;
        _clip.EndBehavior = snapshot.EndBehavior;
        _clip.TimingBehavior = snapshot.TimingBehavior;
        _clip.VideoAudio = snapshot.VideoAudio;
        _clip.Transform = snapshot.Transform;
        _clip.Visualizer = snapshot.Visualizer;
        _clip.Effect = snapshot.Effect;
        _clip.Text = snapshot.Text;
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
