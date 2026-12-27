using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;
using WaveStudio.ViewModels.Commands;

namespace WaveStudio.ViewModels;

public enum InspectorContextKind
{
    None,
    ProjectSettings,
    Track
}

public sealed partial class InspectorShellViewModel : ObservableObject
{
    private Project? _project;
    private CommandHistory? _commandHistory;
    private Action? _onProjectMutated;
    private bool _syncingFromModel;

    public IReadOnlyList<CanvasPreset> AvailableCanvasPresets { get; } =
    [
        CanvasPreset.Landscape16x9,
        CanvasPreset.Portrait9x16,
        CanvasPreset.Square1x1
    ];

    public IReadOnlyList<int> AvailableFps { get; } = [30, 60];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(IsProjectSettings))]
    [NotifyPropertyChangedFor(nameof(IsTrackSelected))]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    private InspectorContextKind _contextKind = InspectorContextKind.ProjectSettings;

    [ObservableProperty]
    private string _projectName = string.Empty;

    [ObservableProperty]
    private CanvasPreset _selectedCanvasPreset = CanvasPreset.Landscape16x9;

    [ObservableProperty]
    private int _selectedFps = 60;

    [ObservableProperty]
    private string _resolutionDisplay = "1920 x 1080";

    [ObservableProperty]
    private string _workAreaDisplay = "00:00.000 - 00:30.000";

    [ObservableProperty]
    private string _primaryAudioDisplay = "No primary audio assigned";

    [ObservableProperty]
    private Track? _selectedTrack;

    public bool IsEmpty => ContextKind == InspectorContextKind.None;
    public bool IsProjectSettings => ContextKind == InspectorContextKind.ProjectSettings;
    public bool IsTrackSelected => ContextKind == InspectorContextKind.Track && SelectedTrack is not null;

    public string HeaderTitle => ContextKind switch
    {
        InspectorContextKind.ProjectSettings => "Project Settings",
        InspectorContextKind.Track when SelectedTrack is not null => $"Track - {SelectedTrack.Name}",
        _ => "Inspector"
    };

    public string AspectPreservationHint =>
        "Switching canvas aspect ratio preserves all normalized clip positions, scale, crop, and fit modes.";

    public void BindProject(Project project, CommandHistory commandHistory, Action onProjectMutated)
    {
        _project = project;
        _commandHistory = commandHistory;
        _onProjectMutated = onProjectMutated;
        RefreshFromProject();
    }

    public void RefreshFromProject()
    {
        if (_project is null)
        {
            return;
        }

        _syncingFromModel = true;
        try
        {
            ProjectName = _project.Name;
            SelectedCanvasPreset = _project.Canvas.AspectPreset;
            SelectedFps = _project.Canvas.Fps;
            ResolutionDisplay = $"{_project.Canvas.Width} x {_project.Canvas.Height}";
            WorkAreaDisplay = $"{TimeUs.Format(_project.WorkArea.StartUs)} - {TimeUs.Format(_project.WorkArea.EndUs)}";

            MediaAsset? primaryAudio = string.IsNullOrWhiteSpace(_project.PrimaryAudioAssetId)
                ? null
                : _project.Assets.FirstOrDefault(a => a.Id == _project.PrimaryAudioAssetId);

            PrimaryAudioDisplay = primaryAudio is not null
                ? primaryAudio.DisplayName
                : "No primary audio assigned (Phase 2 audio import)";
        }
        finally
        {
            _syncingFromModel = false;
        }
    }

    partial void OnSelectedCanvasPresetChanged(CanvasPreset value)
    {
        if (_syncingFromModel || _project is null || _commandHistory is null)
        {
            return;
        }

        if (_project.Canvas.AspectPreset == value)
        {
            return;
        }

        _commandHistory.Execute(new UpdateCanvasSettingsCommand(_project, value, _project.Canvas.Fps, () =>
        {
            RefreshFromProject();
            _onProjectMutated?.Invoke();
        }));
    }

    partial void OnSelectedFpsChanged(int value)
    {
        if (_syncingFromModel || _project is null || _commandHistory is null)
        {
            return;
        }

        if (value is not (30 or 60) || _project.Canvas.Fps == value)
        {
            return;
        }

        _commandHistory.Execute(new UpdateCanvasSettingsCommand(_project, _project.Canvas.AspectPreset, value, () =>
        {
            RefreshFromProject();
            _onProjectMutated?.Invoke();
        }));
    }

    [RelayCommand]
    public void CommitProjectName()
    {
        if (_syncingFromModel || _project is null || _commandHistory is null)
        {
            return;
        }

        string trimmed = ProjectName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || string.Equals(trimmed, _project.Name, StringComparison.Ordinal))
        {
            RefreshFromProject();
            return;
        }

        _commandHistory.Execute(new RenameProjectCommand(_project, trimmed, () =>
        {
            RefreshFromProject();
            _onProjectMutated?.Invoke();
        }));
    }

    [RelayCommand]
    public void ShowProjectSettings()
    {
        SelectedTrack = null;
        ContextKind = InspectorContextKind.ProjectSettings;
        RefreshFromProject();
    }

    [RelayCommand]
    public void ClearSelection()
    {
        SelectedTrack = null;
        ContextKind = InspectorContextKind.None;
    }

    public void SelectTrack(Track track)
    {
        SelectedTrack = track;
        ContextKind = InspectorContextKind.Track;
        OnPropertyChanged(nameof(HeaderTitle));
    }
}
