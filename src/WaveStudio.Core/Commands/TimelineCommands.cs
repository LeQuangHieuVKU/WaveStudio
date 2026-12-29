using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;
using WaveStudio.Core.Timeline;

namespace WaveStudio.Core.Commands;

public sealed class CompositeUndoableCommand : IUndoableCommand
{
    private readonly IReadOnlyList<IUndoableCommand> _commands;

    public CompositeUndoableCommand(string description, IReadOnlyList<IUndoableCommand> commands)
    {
        Description = description ?? throw new ArgumentNullException(nameof(description));
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
    }

    public string Description { get; }

    public void Execute()
    {
        for (int i = 0; i < _commands.Count; i++)
        {
            _commands[i].Execute();
        }
    }

    public void Undo()
    {
        for (int i = _commands.Count - 1; i >= 0; i--)
        {
            _commands[i].Undo();
        }
    }
}

public sealed class RenameTrackCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Track _track;
    private readonly string _oldName;
    private readonly string _newName;

    public RenameTrackCommand(Project project, Track track, string newName)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _track = track ?? throw new ArgumentNullException(nameof(track));
        _oldName = track.Name;
        _newName = newName?.Trim() ?? throw new ArgumentNullException(nameof(newName));
    }

    public string Description => $"Rename Track '{_oldName}' to '{_newName}'";

    public void Execute()
    {
        _track.Name = _newName;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _track.Name = _oldName;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class AddTrackCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Track _track;
    private readonly int? _insertIndex;

    public AddTrackCommand(Project project, Track track, int? insertIndex = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _track = track ?? throw new ArgumentNullException(nameof(track));
        _insertIndex = insertIndex;
    }

    public string Description => $"Add Track '{_track.Name}'";

    public void Execute()
    {
        if (_insertIndex.HasValue && _insertIndex.Value >= 0 && _insertIndex.Value <= _project.Tracks.Count)
        {
            _project.Tracks.Insert(_insertIndex.Value, _track);
        }
        else
        {
            _project.Tracks.Add(_track);
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _project.Tracks.Remove(_track);
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class RemoveTrackCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Track _track;
    private int _removedIndex = -1;

    public RemoveTrackCommand(Project project, Track track)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _track = track ?? throw new ArgumentNullException(nameof(track));
    }

    public string Description => $"Remove Track '{_track.Name}'";

    public void Execute()
    {
        _removedIndex = _project.Tracks.IndexOf(_track);
        if (_removedIndex >= 0)
        {
            _project.Tracks.RemoveAt(_removedIndex);
            _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }
    }

    public void Undo()
    {
        if (_removedIndex >= 0 && _removedIndex <= _project.Tracks.Count)
        {
            _project.Tracks.Insert(_removedIndex, _track);
        }
        else if (!_project.Tracks.Contains(_track))
        {
            _project.Tracks.Add(_track);
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class ReorderTracksCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly IReadOnlyList<string> _newTopToBottomTrackIds;
    private readonly List<(Track Track, int OldZOrder, int OldIndex)> _previousState;

    public ReorderTracksCommand(Project project, IReadOnlyList<string> newTopToBottomTrackIds)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _newTopToBottomTrackIds = newTopToBottomTrackIds?.ToArray()
            ?? throw new ArgumentNullException(nameof(newTopToBottomTrackIds));
        _previousState = _project.Tracks
            .Select((t, idx) => (t, t.ZOrder, idx))
            .ToList();
    }

    public string Description => "Reorder Tracks";

    public void Execute()
    {
        Dictionary<string, Track> byId = _project.Tracks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        List<Track> ordered = [];
        HashSet<string> seen = new(StringComparer.Ordinal);

        foreach (string id in _newTopToBottomTrackIds)
        {
            if (byId.TryGetValue(id, out Track? track) && seen.Add(id))
            {
                ordered.Add(track);
            }
        }

        foreach (Track remaining in _project.Tracks)
        {
            if (seen.Add(remaining.Id))
            {
                ordered.Add(remaining);
            }
        }

        _project.Tracks.Clear();
        int count = ordered.Count;
        for (int i = 0; i < count; i++)
        {
            Track track = ordered[i];
            track.ZOrder = (count - 1 - i) * 10;
            _project.Tracks.Add(track);
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _project.Tracks.Clear();
        foreach (var item in _previousState.OrderBy(s => s.OldIndex))
        {
            item.Track.ZOrder = item.OldZOrder;
            _project.Tracks.Add(item.Track);
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class UpdateTrackFlagsCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Track _track;
    private readonly string _oldName;
    private readonly bool _oldVisible;
    private readonly bool _oldMuted;
    private readonly bool _oldLocked;
    private readonly string _newName;
    private readonly bool _newVisible;
    private readonly bool _newMuted;
    private readonly bool _newLocked;

    public UpdateTrackFlagsCommand(
        Project project,
        Track track,
        string? name = null,
        bool? isVisible = null,
        bool? isMuted = null,
        bool? isLocked = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _track = track ?? throw new ArgumentNullException(nameof(track));
        _oldName = track.Name;
        _oldVisible = track.IsVisible;
        _oldMuted = track.IsMuted;
        _oldLocked = track.IsLocked;
        _newName = name ?? track.Name;
        _newVisible = isVisible ?? track.IsVisible;
        _newMuted = isMuted ?? track.IsMuted;
        _newLocked = isLocked ?? track.IsLocked;
    }

    public string Description => $"Update Track '{_track.Name}'";

    public void Execute()
    {
        _track.Name = _newName;
        _track.IsVisible = _newVisible;
        _track.IsMuted = _newMuted;
        _track.IsLocked = _newLocked;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _track.Name = _oldName;
        _track.IsVisible = _oldVisible;
        _track.IsMuted = _oldMuted;
        _track.IsLocked = _oldLocked;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class AddClipCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Track _track;
    private readonly Clip _clip;

    public AddClipCommand(Project project, Track track, Clip clip)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _track = track ?? throw new ArgumentNullException(nameof(track));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
    }

    public string Description => $"Add Clip '{_clip.Name}'";

    public void Execute()
    {
        if (_track.IsLocked)
        {
            throw new InvalidOperationException($"Track '{_track.Name}' is locked.");
        }

        if (!TimelineEditingRules.CanPlaceClip(_track, _clip.StartUs, _clip.DurationUs, _clip.Id))
        {
            throw new InvalidOperationException(
                $"Clip '{_clip.Name}' overlaps an existing clip on track '{_track.Name}'.");
        }

        _track.Clips.Add(_clip);
        _track.Clips.Sort((a, b) => a.StartUs.CompareTo(b.StartUs));
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _track.Clips.Remove(_clip);
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class MoveClipCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Track _track;
    private readonly Clip _clip;
    private readonly long _oldStartUs;
    private readonly long _newStartUs;

    public MoveClipCommand(Project project, Track track, Clip clip, long proposedStartUs)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _track = track ?? throw new ArgumentNullException(nameof(track));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        _oldStartUs = clip.StartUs;
        _newStartUs = TimelineEditingRules.ClampMoveStartUs(track, clip, proposedStartUs);
    }

    public long ClampedStartUs => _newStartUs;
    public string Description => $"Move Clip '{_clip.Name}'";

    public void Execute()
    {
        if (_track.IsLocked)
        {
            throw new InvalidOperationException($"Track '{_track.Name}' is locked.");
        }

        _clip.StartUs = _newStartUs;
        _track.Clips.Sort((a, b) => a.StartUs.CompareTo(b.StartUs));
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.StartUs = _oldStartUs;
        _track.Clips.Sort((a, b) => a.StartUs.CompareTo(b.StartUs));
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

/// <summary>
/// Trims clip start/end clamped against adjacent clips; automatically converts FullTrack -> FixedDuration
/// per Spec Section 8.3 Rule 4 and restores original TimingBehavior on Undo().
/// </summary>
public sealed class TrimClipCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Track _track;
    private readonly Clip _clip;
    private readonly long _oldStartUs;
    private readonly long _oldDurationUs;
    private readonly long _oldSourceInUs;
    private readonly long _oldSourceOutUs;
    private readonly TimingBehavior _oldTimingBehavior;
    private readonly long _newStartUs;
    private readonly long _newDurationUs;
    private readonly long _newSourceInUs;
    private readonly long _newSourceOutUs;

    public TrimClipCommand(
        Project project,
        Track track,
        Clip clip,
        long? proposedStartUs = null,
        long? proposedEndUs = null,
        long minDurationUs = TimelineEditingRules.DefaultMinClipDurationUs)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _track = track ?? throw new ArgumentNullException(nameof(track));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));

        _oldStartUs = clip.StartUs;
        _oldDurationUs = clip.DurationUs;
        _oldSourceInUs = clip.SourceInUs;
        _oldSourceOutUs = clip.SourceOutUs;
        _oldTimingBehavior = clip.TimingBehavior;

        long startUs = proposedStartUs.HasValue
            ? TimelineEditingRules.ClampTrimStartUs(track, clip, proposedStartUs.Value, minDurationUs)
            : clip.StartUs;
        long endUs = proposedEndUs.HasValue
            ? TimelineEditingRules.ClampTrimEndUs(track, clip, proposedEndUs.Value, minDurationUs)
            : clip.EndUs;

        if (endUs - startUs < minDurationUs)
        {
            endUs = checked(startUs + minDurationUs);
        }

        _newStartUs = startUs;
        _newDurationUs = endUs - startUs;

        long startDelta = _newStartUs - _oldStartUs;
        _newSourceInUs = Math.Max(0, _oldSourceInUs + startDelta);
        _newSourceOutUs = clip.EndBehavior == EndBehavior.Loop
            ? _oldSourceOutUs
            : Math.Max(_newSourceInUs + 1, _oldSourceInUs + startDelta + _newDurationUs);
    }

    public string Description => $"Trim Clip '{_clip.Name}'";

    public void Execute()
    {
        if (_track.IsLocked)
        {
            throw new InvalidOperationException($"Track '{_track.Name}' is locked.");
        }

        _clip.StartUs = _newStartUs;
        _clip.DurationUs = _newDurationUs;
        _clip.SourceInUs = _newSourceInUs;
        _clip.SourceOutUs = _newSourceOutUs;
        if (_clip.TimingBehavior == TimingBehavior.FullTrack)
        {
            _clip.TimingBehavior = TimingBehavior.FixedDuration;
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.StartUs = _oldStartUs;
        _clip.DurationUs = _oldDurationUs;
        _clip.SourceInUs = _oldSourceInUs;
        _clip.SourceOutUs = _oldSourceOutUs;
        _clip.TimingBehavior = _oldTimingBehavior;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

/// <summary>
/// Splits a clip contiguously at splitTimeUs into [start, split] and [split, end],
/// converting FullTrack -> FixedDuration on both halves and restoring the original clip on Undo().
/// </summary>
public sealed class SplitClipCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Track _track;
    private readonly Clip _originalClip;
    private readonly long _splitTimeUs;
    private readonly long _oldDurationUs;
    private readonly long _oldSourceOutUs;
    private readonly TimingBehavior _oldTimingBehavior;
    private readonly Clip _rightClip;

    public SplitClipCommand(
        Project project,
        Track track,
        Clip clip,
        long splitTimeUs,
        long minPieceDurationUs = TimelineEditingRules.DefaultMinClipDurationUs)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _track = track ?? throw new ArgumentNullException(nameof(track));
        _originalClip = clip ?? throw new ArgumentNullException(nameof(clip));
        _splitTimeUs = splitTimeUs;

        if (!TimelineEditingRules.CanSplitClipAt(clip, splitTimeUs, minPieceDurationUs))
        {
            throw new ArgumentOutOfRangeException(
                nameof(splitTimeUs),
                splitTimeUs,
                "Split timestamp must lie strictly inside clip bounds with at least minimum piece duration.");
        }

        _oldDurationUs = clip.DurationUs;
        _oldSourceOutUs = clip.SourceOutUs;
        _oldTimingBehavior = clip.TimingBehavior;

        long leftDurationUs = splitTimeUs - clip.StartUs;
        long rightDurationUs = clip.EndUs - splitTimeUs;

        _rightClip = CloneClip(clip);
        _rightClip.Id = $"clip_{Guid.NewGuid():N}"[..17];
        _rightClip.StartUs = splitTimeUs;
        _rightClip.DurationUs = rightDurationUs;
        _rightClip.TimingBehavior = TimingBehavior.FixedDuration;
        if (clip.EndBehavior != EndBehavior.Loop)
        {
            _rightClip.SourceInUs = clip.SourceInUs + leftDurationUs;
            _rightClip.SourceOutUs = Math.Max(_rightClip.SourceInUs + 1, clip.SourceOutUs);
        }
    }

    public Clip RightClip => _rightClip;
    public string Description => $"Split Clip '{_originalClip.Name}'";

    public void Execute()
    {
        if (_track.IsLocked)
        {
            throw new InvalidOperationException($"Track '{_track.Name}' is locked.");
        }

        long leftDurationUs = _splitTimeUs - _originalClip.StartUs;
        _originalClip.DurationUs = leftDurationUs;
        if (_originalClip.EndBehavior != EndBehavior.Loop)
        {
            _originalClip.SourceOutUs = Math.Max(_originalClip.SourceInUs + 1, _originalClip.SourceInUs + leftDurationUs);
        }

        _originalClip.TimingBehavior = TimingBehavior.FixedDuration;

        int index = _track.Clips.IndexOf(_originalClip);
        if (index >= 0)
        {
            _track.Clips.Insert(index + 1, _rightClip);
        }
        else
        {
            _track.Clips.Add(_rightClip);
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _track.Clips.Remove(_rightClip);
        _originalClip.DurationUs = _oldDurationUs;
        _originalClip.SourceOutUs = _oldSourceOutUs;
        _originalClip.TimingBehavior = _oldTimingBehavior;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    internal static Clip CloneClip(Clip source)
    {
        string json = System.Text.Json.JsonSerializer.Serialize(source, ProjectSerializer.Options);
        return System.Text.Json.JsonSerializer.Deserialize<Clip>(json, ProjectSerializer.Options)
            ?? throw new InvalidOperationException("Failed to clone clip.");
    }
}

public sealed class DuplicateClipCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Track _sourceTrack;
    private readonly Clip _duplicatedClip;
    private readonly DuplicatePlacement _placement;
    private Track? _createdTrack;
    private List<(Track Track, int OldZOrder)>? _shiftedTracks;

    public DuplicateClipCommand(Project project, Track sourceTrack, Clip sourceClip)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _sourceTrack = sourceTrack ?? throw new ArgumentNullException(nameof(sourceTrack));
        ArgumentNullException.ThrowIfNull(sourceClip);

        _placement = TimelineEditingRules.FindDuplicatePlacement(project, sourceTrack, sourceClip);
        _duplicatedClip = SplitClipCommand.CloneClip(sourceClip);
        _duplicatedClip.Id = $"clip_{Guid.NewGuid():N}"[..17];
        _duplicatedClip.Name = $"{sourceClip.Name} Copy";
        _duplicatedClip.StartUs = _placement.StartUs;
    }

    public Clip DuplicatedClip => _duplicatedClip;
    public Track? CreatedTrack => _createdTrack;
    public string Description => $"Duplicate Clip '{_duplicatedClip.Name}'";

    public void Execute()
    {
        if (!_placement.NeedsNewTrackAbove && _placement.TargetTrack is not null)
        {
            if (_placement.TargetTrack.IsLocked)
            {
                throw new InvalidOperationException($"Track '{_placement.TargetTrack.Name}' is locked.");
            }

            _placement.TargetTrack.Clips.Add(_duplicatedClip);
            _placement.TargetTrack.Clips.Sort((a, b) => a.StartUs.CompareTo(b.StartUs));
        }
        else
        {
            _shiftedTracks = [];
            foreach (Track t in _project.Tracks)
            {
                if (t.ZOrder >= _placement.NewTrackZOrder)
                {
                    _shiftedTracks.Add((t, t.ZOrder));
                    t.ZOrder += 10;
                }
            }

            _createdTrack = new Track
            {
                Id = $"track_{Guid.NewGuid():N}"[..18],
                Name = $"{_sourceTrack.Name} (Copy)",
                Type = _sourceTrack.Type,
                ZOrder = _placement.NewTrackZOrder,
                Clips = [_duplicatedClip]
            };

            int sourceIndex = _project.Tracks.IndexOf(_sourceTrack);
            if (sourceIndex >= 0)
            {
                _project.Tracks.Insert(sourceIndex, _createdTrack);
            }
            else
            {
                _project.Tracks.Insert(0, _createdTrack);
            }
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        if (_createdTrack is not null)
        {
            _project.Tracks.Remove(_createdTrack);
            if (_shiftedTracks is not null)
            {
                foreach ((Track track, int oldZ) in _shiftedTracks)
                {
                    track.ZOrder = oldZ;
                }
            }

            _createdTrack = null;
        }
        else
        {
            _sourceTrack.Clips.Remove(_duplicatedClip);
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class DeleteClipCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Track _track;
    private readonly Clip _clip;
    private int _removedIndex = -1;

    public DeleteClipCommand(Project project, Track track, Clip clip)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _track = track ?? throw new ArgumentNullException(nameof(track));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
    }

    public string Description => $"Delete Clip '{_clip.Name}'";

    public void Execute()
    {
        if (_track.IsLocked)
        {
            throw new InvalidOperationException($"Track '{_track.Name}' is locked.");
        }

        _removedIndex = _track.Clips.IndexOf(_clip);
        if (_removedIndex >= 0)
        {
            _track.Clips.RemoveAt(_removedIndex);
            _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
        }
    }

    public void Undo()
    {
        if (_removedIndex >= 0 && _removedIndex <= _track.Clips.Count)
        {
            _track.Clips.Insert(_removedIndex, _clip);
        }
        else if (!_track.Clips.Contains(_clip))
        {
            _track.Clips.Add(_clip);
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class ToggleClipEnabledCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly bool _oldEnabled;
    private readonly bool _newEnabled;

    public ToggleClipEnabledCommand(Project project, Clip clip, bool enabled)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        _oldEnabled = clip.Enabled;
        _newEnabled = enabled;
    }

    public string Description => _newEnabled ? $"Enable Clip '{_clip.Name}'" : $"Disable Clip '{_clip.Name}'";

    public void Execute()
    {
        _clip.Enabled = _newEnabled;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.Enabled = _oldEnabled;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class SetClipTimingBehaviorCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly TimingBehavior _oldBehavior;
    private readonly TimingBehavior _newBehavior;

    public SetClipTimingBehaviorCommand(Project project, Clip clip, TimingBehavior behavior)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        _oldBehavior = clip.TimingBehavior;
        _newBehavior = behavior;
    }

    public string Description => $"Set Clip Timing to {_newBehavior}";

    public void Execute()
    {
        _clip.TimingBehavior = _newBehavior;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.TimingBehavior = _oldBehavior;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class SetWorkAreaCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly long _oldStartUs;
    private readonly long _oldEndUs;
    private readonly long _newStartUs;
    private readonly long _newEndUs;

    public SetWorkAreaCommand(Project project, long newStartUs, long newEndUs)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        if (newStartUs < 0 || newEndUs <= newStartUs)
        {
            throw new ArgumentOutOfRangeException(nameof(newEndUs), "Work Area must satisfy 0 <= startUs < endUs.");
        }

        _oldStartUs = project.WorkArea.StartUs;
        _oldEndUs = project.WorkArea.EndUs;
        _newStartUs = newStartUs;
        _newEndUs = newEndUs;
    }

    public string Description => "Update Work Area";

    public void Execute()
    {
        _project.WorkArea.StartUs = _newStartUs;
        _project.WorkArea.EndUs = _newEndUs;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _project.WorkArea.StartUs = _oldStartUs;
        _project.WorkArea.EndUs = _oldEndUs;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class ImportAssetCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly MediaAsset _asset;
    private readonly bool _setAsPrimaryAudio;
    private readonly string? _oldPrimaryAudioAssetId;

    public ImportAssetCommand(Project project, MediaAsset asset, bool setAsPrimaryAudio = false)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _asset = asset ?? throw new ArgumentNullException(nameof(asset));
        _setAsPrimaryAudio = setAsPrimaryAudio;
        _oldPrimaryAudioAssetId = project.PrimaryAudioAssetId;
    }

    public string Description => $"Import Media '{_asset.DisplayName}'";

    public void Execute()
    {
        if (!_project.Assets.Any(a => string.Equals(a.Id, _asset.Id, StringComparison.Ordinal)))
        {
            _project.Assets.Add(_asset);
        }

        if (_setAsPrimaryAudio && _asset.Type == MediaAssetType.Audio)
        {
            _project.PrimaryAudioAssetId = _asset.Id;
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _project.Assets.Remove(_asset);
        _project.PrimaryAudioAssetId = _oldPrimaryAudioAssetId;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class RelinkAssetCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly MediaAsset _asset;
    private readonly string _oldPath;
    private readonly AssetPathMode _oldPathMode;
    private readonly string _oldDisplayName;
    private readonly long? _oldDurationUs;
    private readonly int? _oldWidth;
    private readonly int? _oldHeight;
    private readonly long? _oldFileSizeBytes;

    private readonly string _newPath;
    private readonly AssetPathMode _newPathMode;
    private readonly string _newDisplayName;
    private readonly long? _newDurationUs;
    private readonly int? _newWidth;
    private readonly int? _newHeight;
    private readonly long? _newFileSizeBytes;
    private readonly List<(Clip Clip, long OldSourceInUs, long NewSourceInUs, long OldSourceOutUs, long NewSourceOutUs)> _clampedClips = [];

    public RelinkAssetCommand(
        Project project,
        MediaAsset asset,
        string newPath,
        AssetPathMode newPathMode,
        long? newDurationUs,
        int? newWidth,
        int? newHeight,
        long? newFileSizeBytes,
        bool clampReferencingClipSourceOut = true)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _asset = asset ?? throw new ArgumentNullException(nameof(asset));
        ArgumentException.ThrowIfNullOrWhiteSpace(newPath);

        _oldPath = asset.Path;
        _oldPathMode = asset.PathMode;
        _oldDisplayName = asset.DisplayName;
        _oldDurationUs = asset.DurationUs;
        _oldWidth = asset.Width;
        _oldHeight = asset.Height;
        _oldFileSizeBytes = asset.FileSizeBytes;

        _newPath = newPath;
        _newPathMode = newPathMode;
        _newDisplayName = Path.GetFileName(newPath);
        _newDurationUs = newDurationUs;
        _newWidth = newWidth;
        _newHeight = newHeight;
        _newFileSizeBytes = newFileSizeBytes;

        if (clampReferencingClipSourceOut && newDurationUs is > 0)
        {
            long maxDur = newDurationUs.Value;
            foreach (Track track in project.Tracks)
            {
                foreach (Clip clip in track.Clips)
                {
                    if (!string.Equals(clip.AssetId, asset.Id, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    long newSourceOut = Math.Min(clip.SourceOutUs, maxDur);
                    long newSourceIn = clip.SourceInUs >= maxDur
                        ? Math.Max(0, maxDur - 1)
                        : clip.SourceInUs;
                    if (newSourceIn >= newSourceOut && newSourceOut > 0)
                    {
                        newSourceIn = Math.Max(0, newSourceOut - 1);
                    }

                    if (newSourceIn != clip.SourceInUs || newSourceOut != clip.SourceOutUs)
                    {
                        _clampedClips.Add((clip, clip.SourceInUs, newSourceIn, clip.SourceOutUs, newSourceOut));
                    }
                }
            }
        }
    }

    public string Description => $"Relink Media '{_asset.DisplayName}'";

    public void Execute()
    {
        _asset.Path = _newPath;
        _asset.PathMode = _newPathMode;
        _asset.DisplayName = _newDisplayName;
        _asset.DurationUs = _newDurationUs;
        _asset.Width = _newWidth;
        _asset.Height = _newHeight;
        _asset.FileSizeBytes = _newFileSizeBytes;

        foreach (var item in _clampedClips)
        {
            item.Clip.SourceInUs = item.NewSourceInUs;
            item.Clip.SourceOutUs = item.NewSourceOutUs;
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _asset.Path = _oldPath;
        _asset.PathMode = _oldPathMode;
        _asset.DisplayName = _oldDisplayName;
        _asset.DurationUs = _oldDurationUs;
        _asset.Width = _oldWidth;
        _asset.Height = _oldHeight;
        _asset.FileSizeBytes = _oldFileSizeBytes;

        foreach (var item in _clampedClips)
        {
            item.Clip.SourceInUs = item.OldSourceInUs;
            item.Clip.SourceOutUs = item.OldSourceOutUs;
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class SetVideoAudioSettingsCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly bool _hadSettings;
    private readonly bool _oldEnabled;
    private readonly double _oldVolume;
    private readonly bool _oldIncludeInAnalysis;
    private readonly bool _newEnabled;
    private readonly double _newVolume;
    private readonly bool _newIncludeInAnalysis;

    public SetVideoAudioSettingsCommand(
        Project project,
        Clip clip,
        bool enabled,
        double volume,
        bool includeInAnalysisMix)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        _hadSettings = clip.VideoAudio is not null;
        _oldEnabled = clip.VideoAudio?.Enabled ?? false;
        _oldVolume = clip.VideoAudio?.Volume ?? 1.0;
        _oldIncludeInAnalysis = clip.VideoAudio?.IncludeInAnalysisMix ?? false;

        _newEnabled = enabled;
        _newVolume = Math.Clamp(volume, 0.0, 2.0);
        // Spec 2.3 & 9.5: IncludeInAnalysisMix is always false when video audio is disabled.
        _newIncludeInAnalysis = enabled && includeInAnalysisMix;
    }

    public string Description => $"Update Video Audio '{_clip.Name}'";

    public void Execute()
    {
        _clip.VideoAudio ??= new VideoAudioSettings();
        _clip.VideoAudio.Enabled = _newEnabled;
        _clip.VideoAudio.Volume = _newVolume;
        _clip.VideoAudio.IncludeInAnalysisMix = _newIncludeInAnalysis;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        if (!_hadSettings)
        {
            _clip.VideoAudio = null;
        }
        else
        {
            _clip.VideoAudio ??= new VideoAudioSettings();
            _clip.VideoAudio.Enabled = _oldEnabled;
            _clip.VideoAudio.Volume = _oldVolume;
            _clip.VideoAudio.IncludeInAnalysisMix = _oldIncludeInAnalysis;
        }

        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}

public sealed class SetClipEndBehaviorCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly Clip _clip;
    private readonly EndBehavior _oldBehavior;
    private readonly EndBehavior _newBehavior;

    public SetClipEndBehaviorCommand(Project project, Clip clip, EndBehavior endBehavior)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _clip = clip ?? throw new ArgumentNullException(nameof(clip));
        _oldBehavior = clip.EndBehavior;
        _newBehavior = endBehavior;
    }

    public string Description => $"Set End Behavior to {_newBehavior}";

    public void Execute()
    {
        _clip.EndBehavior = _newBehavior;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public void Undo()
    {
        _clip.EndBehavior = _oldBehavior;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
    }
}
