using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;
using WaveStudio.Core.Timeline;

namespace WaveStudio.ViewModels;

public sealed partial class LayersPanelViewModel : ObservableObject
{
    private readonly Project _project;
    private readonly CommandHistory _commandHistory;
    private readonly Action _onProjectMutated;
    private readonly Action<Track>? _onTrackSelected;

    public LayersPanelViewModel(
        Project project,
        CommandHistory commandHistory,
        Action onProjectMutated,
        Action<Track>? onTrackSelected = null)
    {
        _project = project;
        _commandHistory = commandHistory;
        _onProjectMutated = onProjectMutated;
        _onTrackSelected = onTrackSelected;
        Refresh();
    }

    public ObservableCollection<TrackRowViewModel> Layers { get; } = [];

    [ObservableProperty]
    private TrackRowViewModel? _selectedLayer;

    partial void OnSelectedLayerChanged(TrackRowViewModel? value)
    {
        foreach (TrackRowViewModel row in Layers)
        {
            row.IsSelected = ReferenceEquals(row, value);
        }
    }

    public void Refresh()
    {
        string? prevSelectedId = SelectedLayer?.Id;
        Layers.Clear();
        int trackNumber = 1;
        foreach (Track track in _project.Tracks.OrderByDescending(t => t.ZOrder))
        {
            TrackRowViewModel row = new(
                track,
                onFlagsChanged: ApplyTrackFlagChange,
                onMoveUp: MoveTrackUp,
                onMoveDown: MoveTrackDown,
                onSelect: SelectLayer,
                onDelete: DeleteLayer)
            {
                TrackNumber = trackNumber++,
                IsSelected = prevSelectedId is not null && string.Equals(track.Id, prevSelectedId, StringComparison.Ordinal)
            };
            Layers.Add(row);
        }

        if (prevSelectedId is not null)
        {
            SelectedLayer = Layers.FirstOrDefault(l => string.Equals(l.Id, prevSelectedId, StringComparison.Ordinal));
        }
    }

    public void SyncSelectedTrackId(string? trackId)
    {
        SelectedLayer = string.IsNullOrWhiteSpace(trackId)
            ? null
            : Layers.FirstOrDefault(l => string.Equals(l.Id, trackId, StringComparison.Ordinal));
    }

    public void UpdateEffectTargetHighlights(Track? selectedEffectTrack, EffectPayload? effectPayload)
    {
        HashSet<string> affectedIds = new(StringComparer.Ordinal);
        if (selectedEffectTrack is not null && effectPayload is not null)
        {
            foreach (Track t in TimelineEditingRules.GetAffectedTracksForEffect(_project, selectedEffectTrack, effectPayload))
            {
                affectedIds.Add(t.Id);
            }
        }

        foreach (TrackRowViewModel row in Layers)
        {
            row.IsTargetedBySelectedEffect = affectedIds.Contains(row.Id);
        }
    }

    [RelayCommand]
    public void SelectLayer(TrackRowViewModel? row)
    {
        if (row is null) return;
        SelectedLayer = row;
        _onTrackSelected?.Invoke(row.Track);
    }

    [RelayCommand]
    public void DeleteLayer(TrackRowViewModel? row)
    {
        if (row is null || row.IsLocked) return;
        _commandHistory.Execute(new RemoveTrackCommand(_project, row.Track));
        _onProjectMutated();
        Refresh();
    }

    [RelayCommand]
    public void MoveTrackUp(TrackRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        List<string> ids = Layers.Select(l => l.Id).ToList();
        int idx = ids.IndexOf(row.Id);
        if (idx <= 0)
        {
            return;
        }

        (ids[idx - 1], ids[idx]) = (ids[idx], ids[idx - 1]);
        _commandHistory.Execute(new ReorderTracksCommand(_project, ids));
        _onProjectMutated();
        Refresh();
    }

    [RelayCommand]
    public void MoveTrackDown(TrackRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        List<string> ids = Layers.Select(l => l.Id).ToList();
        int idx = ids.IndexOf(row.Id);
        if (idx < 0 || idx >= ids.Count - 1)
        {
            return;
        }

        (ids[idx + 1], ids[idx]) = (ids[idx], ids[idx + 1]);
        _commandHistory.Execute(new ReorderTracksCommand(_project, ids));
        _onProjectMutated();
        Refresh();
    }

    private void ApplyTrackFlagChange(Track track, bool isVisible, bool isMuted, bool isLocked)
    {
        if (track.IsVisible == isVisible && track.IsMuted == isMuted && track.IsLocked == isLocked)
        {
            return;
        }

        _commandHistory.Execute(new UpdateTrackFlagsCommand(
            _project,
            track,
            isVisible: isVisible,
            isMuted: isMuted,
            isLocked: isLocked));
        _onProjectMutated();
    }
}
