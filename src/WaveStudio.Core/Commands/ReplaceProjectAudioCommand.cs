using WaveStudio.Core.Models;
using WaveStudio.Core.Timeline;

namespace WaveStudio.Core.Commands;

/// <summary>
/// Atomic undoable command implementing Guided Replace Project Audio (Spec Section 1.6 Flow 3 &amp; 8.3 Rule 4):
/// - Option A (AutoAdjustFullTrackAndWorkArea): replaces primary audio, adjusts FullTrack clips (preserving startUs &gt; 0)
///   and Work Area to new song length, while leaving all FixedDuration clips completely untouched.
/// - Option B (KeepExistingTimings): replaces only the Project Audio source asset/clip reference without changing
///   any clip timings or Work Area.
/// </summary>
public sealed class ReplaceProjectAudioCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly ReplaceAudioPlan _plan;
    private readonly ReplaceAudioMode _mode;

    private readonly string? _oldPrimaryAudioAssetId;
    private readonly bool _assetWasAdded;
    private readonly long _oldWorkAreaStartUs;
    private readonly long _oldWorkAreaEndUs;

    private readonly List<AudioClipSnapshot> _primaryAudioClipSnapshots = [];
    private readonly List<FullTrackClipSnapshot> _fullTrackClipSnapshots = [];
    private Track? _createdAudioTrack;
    private Clip? _createdAudioClip;

    public ReplaceProjectAudioCommand(Project project, ReplaceAudioPlan plan, ReplaceAudioMode mode)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        _mode = mode;

        if (plan.NewDurationUs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "Replacement audio duration must be positive.");
        }

        _oldPrimaryAudioAssetId = project.PrimaryAudioAssetId;
        _assetWasAdded = !project.Assets.Any(a => string.Equals(a.Id, plan.NewAudioAsset.Id, StringComparison.Ordinal));
        _oldWorkAreaStartUs = project.WorkArea.StartUs;
        _oldWorkAreaEndUs = project.WorkArea.EndUs;

        // Capture primary audio clips that reference the current primary audio asset.
        foreach (Track track in project.Tracks)
        {
            if (track.Type != TrackType.Audio)
            {
                continue;
            }

            foreach (Clip clip in track.Clips)
            {
                if (!string.IsNullOrWhiteSpace(_oldPrimaryAudioAssetId) &&
                    string.Equals(clip.AssetId, _oldPrimaryAudioAssetId, StringComparison.Ordinal))
                {
                    _primaryAudioClipSnapshots.Add(new AudioClipSnapshot(
                        clip,
                        clip.AssetId,
                        clip.Name,
                        clip.DurationUs,
                        clip.SourceInUs,
                        clip.SourceOutUs));
                }
            }
        }

        // Capture FullTrack adjustments for Option A.
        if (mode == ReplaceAudioMode.AutoAdjustFullTrackAndWorkArea)
        {
            Dictionary<string, FullTrackClipAdjustment> byClipId =
                plan.FullTrackAdjustments.ToDictionary(a => a.ClipId, StringComparer.Ordinal);

            foreach (Track track in project.Tracks)
            {
                foreach (Clip clip in track.Clips)
                {
                    if (byClipId.TryGetValue(clip.Id, out FullTrackClipAdjustment? adj))
                    {
                        _fullTrackClipSnapshots.Add(new FullTrackClipSnapshot(
                            clip,
                            clip.DurationUs,
                            adj.NewDurationUs));
                    }
                }
            }
        }
    }

    public ReplaceAudioMode Mode => _mode;
    public ReplaceAudioPlan Plan => _plan;
    public string Description => $"Replace Project Audio ({_plan.NewAudioAsset.DisplayName})";

    public void Execute()
    {
        if (_assetWasAdded && !_project.Assets.Contains(_plan.NewAudioAsset))
        {
            _project.Assets.Add(_plan.NewAudioAsset);
        }

        _project.PrimaryAudioAssetId = _plan.NewAudioAsset.Id;

        if (_primaryAudioClipSnapshots.Count > 0)
        {
            foreach (AudioClipSnapshot snap in _primaryAudioClipSnapshots)
            {
                snap.Clip.AssetId = _plan.NewAudioAsset.Id;
                snap.Clip.Name = _plan.NewAudioAsset.DisplayName;
                snap.Clip.SourceInUs = 0;
                snap.Clip.SourceOutUs = _plan.NewDurationUs;
            }
        }
        else
        {
            Track? audioTrack = _project.Tracks.FirstOrDefault(t => t.Type == TrackType.Audio);
            if (audioTrack is null)
            {
                _createdAudioTrack = new Track
                {
                    Id = $"track_audio_{Guid.NewGuid():N}"[..20],
                    Name = "Project Audio",
                    Type = TrackType.Audio,
                    ZOrder = 0
                };
                _project.Tracks.Add(_createdAudioTrack);
                audioTrack = _createdAudioTrack;
            }

            _createdAudioClip = new Clip
            {
                Id = $"clip_audio_{Guid.NewGuid():N}"[..19],
                Name = _plan.NewAudioAsset.DisplayName,
                Type = TrackType.Audio,
                AssetId = _plan.NewAudioAsset.Id,
                StartUs = 0,
                DurationUs = _plan.NewDurationUs,
                SourceInUs = 0,
                SourceOutUs = _plan.NewDurationUs,
                TimingBehavior = TimingBehavior.FullTrack,
                EndBehavior = EndBehavior.StopHide,
                Volume = 1.0
            };
            audioTrack.Clips.Add(_createdAudioClip);
        }

        if (_mode == ReplaceAudioMode.AutoAdjustFullTrackAndWorkArea)
        {
            foreach (FullTrackClipSnapshot snap in _fullTrackClipSnapshots)
            {
                snap.Clip.DurationUs = snap.NewDurationUs;
            }

            _project.WorkArea.StartUs = _plan.NewWorkAreaStartUs;
            _project.WorkArea.EndUs = _plan.NewWorkAreaEndUs;
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        if (_createdAudioClip is not null)
        {
            foreach (Track track in _project.Tracks)
            {
                if (track.Clips.Remove(_createdAudioClip))
                {
                    break;
                }
            }

            _createdAudioClip = null;
        }

        if (_createdAudioTrack is not null)
        {
            _project.Tracks.Remove(_createdAudioTrack);
            _createdAudioTrack = null;
        }

        foreach (FullTrackClipSnapshot snap in _fullTrackClipSnapshots)
        {
            snap.Clip.DurationUs = snap.OldDurationUs;
        }

        foreach (AudioClipSnapshot snap in _primaryAudioClipSnapshots)
        {
            snap.Clip.AssetId = snap.OldAssetId;
            snap.Clip.Name = snap.OldName;
            snap.Clip.DurationUs = snap.OldDurationUs;
            snap.Clip.SourceInUs = snap.OldSourceInUs;
            snap.Clip.SourceOutUs = snap.OldSourceOutUs;
        }

        _project.WorkArea.StartUs = _oldWorkAreaStartUs;
        _project.WorkArea.EndUs = _oldWorkAreaEndUs;
        _project.PrimaryAudioAssetId = _oldPrimaryAudioAssetId;

        if (_assetWasAdded)
        {
            _project.Assets.Remove(_plan.NewAudioAsset);
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    private sealed record AudioClipSnapshot(
        Clip Clip,
        string? OldAssetId,
        string OldName,
        long OldDurationUs,
        long OldSourceInUs,
        long OldSourceOutUs);

    private sealed record FullTrackClipSnapshot(
        Clip Clip,
        long OldDurationUs,
        long NewDurationUs);
}
