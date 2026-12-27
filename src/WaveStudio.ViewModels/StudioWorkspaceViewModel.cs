using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels.Dialogs;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.ViewModels;

public sealed partial class TrackRowViewModel : ObservableObject
{
    public TrackRowViewModel(Track track)
    {
        Track = track;
        _isVisible = track.IsVisible;
        _isMuted = track.IsMuted;
        _isLocked = track.IsLocked;
    }

    public Track Track { get; }
    public string Id => Track.Id;
    public string Name => Track.Name;
    public TrackType Type => Track.Type;
    public int ZOrder => Track.ZOrder;
    public bool SupportsMute => Track.Type is TrackType.Audio or TrackType.Video;
    public bool IsAudioTrack => Track.Type == TrackType.Audio;

    public string TrackColorToken => Track.Type switch
    {
        TrackType.Audio => "Track.Audio",
        TrackType.Image => "Track.Image",
        TrackType.Gif => "Track.Gif",
        TrackType.Video => "Track.Video",
        TrackType.Visualizer => "Track.Visualizer",
        TrackType.Effect => "Track.Effect",
        TrackType.Text => "Track.Text",
        _ => "Track.Image"
    };

    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isLocked;

    partial void OnIsVisibleChanged(bool value) => Track.IsVisible = value;
    partial void OnIsMutedChanged(bool value) => Track.IsMuted = value;
    partial void OnIsLockedChanged(bool value) => Track.IsLocked = value;
}

public sealed partial class StudioWorkspaceViewModel : ObservableObject, IDisposable
{
    private readonly IAtomicProjectSaver _projectSaver;
    private readonly IProjectIndexRepository _projectIndex;
    private readonly IProjectFolderService _folderService;
    private readonly IDialogService _dialogService;
    private readonly IFilePickerService _filePicker;
    private readonly IToastService _toastService;
    private readonly IThemeController _themeController;
    private readonly IEngineBridge? _engineBridge;
    private readonly Action _navigateToHub;

    public StudioWorkspaceViewModel(
        Project project,
        string projectDirectory,
        WorkspaceLayoutViewModel layout,
        IAtomicProjectSaver projectSaver,
        IProjectIndexRepository projectIndex,
        IProjectFolderService folderService,
        IDialogService dialogService,
        IFilePickerService filePicker,
        IToastService toastService,
        IThemeController themeController,
        Action navigateToHub,
        IEngineBridge? engineBridge = null)
    {
        Project = project;
        ProjectDirectory = projectDirectory;
        Layout = layout;
        _projectSaver = projectSaver;
        _projectIndex = projectIndex;
        _folderService = folderService;
        _dialogService = dialogService;
        _filePicker = filePicker;
        _toastService = toastService;
        _themeController = themeController;
        _navigateToHub = navigateToHub;
        _engineBridge = engineBridge;

        CommandHistory = new CommandHistory();
        CommandHistory.StateChanged += OnCommandHistoryStateChanged;

        Inspector = new InspectorShellViewModel();
        Inspector.BindProject(Project, CommandHistory, OnProjectMutated);

        _durationUs = Math.Max(project.ComputeEntireProjectDurationUs(), 30_000_000);
        SyncTracksFromProject();
        UpdateDerivedProperties();
        RefreshCapabilitiesLabel();
        PushSnapshotToEngine();
    }

    public Project Project { get; }
    public string ProjectDirectory { get; }
    public CommandHistory CommandHistory { get; }
    public WorkspaceLayoutViewModel Layout { get; }
    public InspectorShellViewModel Inspector { get; }

    public ObservableCollection<TrackRowViewModel> Tracks { get; } = [];

    public IReadOnlyList<PreviewQualityPreset> PreviewQualityOptions { get; } =
    [
        PreviewQualityPreset.Full,
        PreviewQualityPreset.Half,
        PreviewQualityPreset.Quarter
    ];

    public IReadOnlyList<string> PreviewZoomOptions { get; } = ["Fit", "50%", "100%", "200%"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProjectTitleWithDirty))]
    private bool _isDirty;

    [ObservableProperty]
    private ulong _projectRevision = 1;

    [ObservableProperty]
    private PreviewQualityPreset _previewQuality = PreviewQualityPreset.Half;

    [ObservableProperty]
    private string _previewZoom = "Fit";

    [ObservableProperty]
    private string _renderBackendLabel = "DX12 Placeholder (Phase 1)";

    [ObservableProperty]
    private bool _isGpuBackend;

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private bool _loopWorkArea = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimecodeDisplay))]
    private long _playheadUs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimecodeDisplay))]
    private long _durationUs;

    [ObservableProperty]
    private double _timelineZoomPercent = 100;

    [ObservableProperty]
    private bool _snapEnabled = true;

    [ObservableProperty]
    private TrackRowViewModel? _selectedTrack;

    [ObservableProperty]
    private string _statusMessage = "Ready";

    public string ProjectName => Project.Name;
    public string ProjectTitleWithDirty => IsDirty ? $"{Project.Name} *" : Project.Name;

    public string CanvasBadgeText => Project.Canvas.AspectPreset switch
    {
        CanvasPreset.Landscape16x9 => $"16:9 - {Project.Canvas.Width}x{Project.Canvas.Height} - {Project.Canvas.Fps} FPS",
        CanvasPreset.Portrait9x16 => $"9:16 - {Project.Canvas.Width}x{Project.Canvas.Height} - {Project.Canvas.Fps} FPS",
        CanvasPreset.Square1x1 => $"1:1 - {Project.Canvas.Width}x{Project.Canvas.Height} - {Project.Canvas.Fps} FPS",
        _ => $"{Project.Canvas.Width}x{Project.Canvas.Height} - {Project.Canvas.Fps} FPS"
    };

    public string TimecodeDisplay => $"{TimeUs.Format(PlayheadUs)} / {TimeUs.Format(DurationUs)}";

    public bool CanUndo => CommandHistory.CanUndo;
    public bool CanRedo => CommandHistory.CanRedo;
    public string UndoTooltip => CommandHistory.UndoDescription is { Length: > 0 } desc
        ? $"Undo: {desc} (Ctrl+Z)"
        : "Undo (Ctrl+Z)";
    public string RedoTooltip => CommandHistory.RedoDescription is { Length: > 0 } desc
        ? $"Redo: {desc} (Ctrl+Y)"
        : "Redo (Ctrl+Y)";

    public bool IsDarkTheme => _themeController.CurrentTheme == AppTheme.Dark;

    public event EventHandler? PreviewInvalidated;
    public event EventHandler? ProjectSaved;
    public event EventHandler? FitCanvasRequested;

    partial void OnSelectedTrackChanged(TrackRowViewModel? value)
    {
        if (value is not null)
        {
            Inspector.SelectTrack(value.Track);
        }
        else
        {
            Inspector.ShowProjectSettings();
        }
    }

    partial void OnPreviewQualityChanged(PreviewQualityPreset value)
    {
        PreviewInvalidated?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ReturnToHub()
    {
        _navigateToHub();
    }

    [RelayCommand]
    public async Task<bool> SaveAsync()
    {
        Result<string> result = _projectSaver.SaveAtomic(ProjectDirectory, Project);
        if (result.IsFailure)
        {
            _toastService.ShowError("Save Failed", result.Error?.Message);
            StatusMessage = $"Save failed: {result.Error?.Message}";
            return false;
        }

        IsDirty = false;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ProjectIndexEntry entry = new(
            ProjectId: Project.ProjectId,
            Name: Project.Name,
            FolderPath: ProjectDirectory,
            ProjectJsonPath: result.Value,
            ThumbnailPath: Path.Combine(ProjectDirectory, "Thumbnails", "project.png"),
            AspectPreset: Project.Canvas.AspectPreset,
            Fps: Project.Canvas.Fps,
            DurationUs: Project.ComputeEntireProjectDurationUs(),
            HasMissingMedia: false,
            CreatedAtUtc: Project.CreatedAtUtc,
            UpdatedAtUtc: now,
            LastOpenedAtUtc: now);

        await _projectIndex.UpsertAsync(entry);
        StatusMessage = $"Saved at {DateTime.Now:HH:mm:ss}";
        _toastService.ShowSuccess("Project Saved", Project.Name);
        ProjectSaved?.Invoke(this, EventArgs.Empty);
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    public void Undo()
    {
        if (CommandHistory.Undo())
        {
            StatusMessage = "Undone";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    public void Redo()
    {
        if (CommandHistory.Redo())
        {
            StatusMessage = "Redone";
        }
    }

    [RelayCommand]
    public void TogglePlayPause()
    {
        IsPlaying = !IsPlaying;
        StatusMessage = IsPlaying ? "Playing" : "Paused";
    }

    [RelayCommand]
    public void StopPlayback()
    {
        IsPlaying = false;
        PlayheadUs = Project.WorkArea.StartUs;
        StatusMessage = "Stopped";
        PreviewInvalidated?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void GoToStart()
    {
        PlayheadUs = 0;
        StatusMessage = "Playhead at 00:00.000";
        PreviewInvalidated?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void FitPreview()
    {
        PreviewZoom = "Fit";
        FitCanvasRequested?.Invoke(this, EventArgs.Empty);
        StatusMessage = "Preview zoom reset to Fit";
    }

    [RelayCommand]
    public void AdjustTimelineZoom(double delta)
    {
        TimelineZoomPercent = Math.Clamp(TimelineZoomPercent + delta, 10, 1000);
    }

    [RelayCommand]
    public void DeleteSelectedClip()
    {
        _toastService.ShowInfo("Timeline Clip Editing", "Select a clip on the timeline to delete it (clip placement arrives in Phase 2).");
    }

    [RelayCommand]
    public void DuplicateSelectedClip()
    {
        _toastService.ShowInfo("Timeline Clip Editing", "Select a clip on the timeline to duplicate it (clip placement arrives in Phase 2).");
    }

    [RelayCommand]
    public async Task ResetLayoutAsync()
    {
        await Layout.ResetLayoutAsync();
        StatusMessage = "Workspace layout reset to defaults";
        _toastService.ShowInfo("Workspace Layout Reset", "Restored default panel dimensions.");
    }

    [RelayCommand]
    public void OpenProjectSettings()
    {
        SelectedTrack = null;
        Inspector.ShowProjectSettings();
        if (Layout.IsRightCollapsed)
        {
            Layout.ToggleRightPanel();
        }
    }

    [RelayCommand]
    public async Task SaveAsTemplateAsync()
    {
        SaveAsTemplateDialogViewModel vm = new(Project.Name);
        bool confirmed = await _dialogService.ShowSaveAsTemplateDialogAsync(vm);
        if (!confirmed)
        {
            return;
        }

        if (IsDirty)
        {
            bool saved = await SaveAsync();
            if (!saved)
            {
                return;
            }
        }

        Result<TemplateEntry> result = await _folderService.SaveAsTemplateAsync(
            ProjectDirectory,
            vm.TemplateName.Trim(),
            vm.Description.Trim());

        if (result.IsSuccess)
        {
            _toastService.ShowSuccess("Template Saved", result.Value.Name);
        }
        else
        {
            _toastService.ShowError("Save Template Failed", result.Error?.Message);
        }
    }

    [RelayCommand]
    public void RevealProjectFolder()
    {
        _filePicker.RevealInExplorer(ProjectDirectory);
    }

    [RelayCommand]
    public void ToggleTheme()
    {
        AppTheme next = _themeController.CurrentTheme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        _themeController.ApplyTheme(next);
        OnPropertyChanged(nameof(IsDarkTheme));
    }

    [RelayCommand]
    public async Task OpenExportStatusAsync()
    {
        await _dialogService.ShowMessageAsync(
            "MP4 Export (Phase 4)",
            $"Canvas configuration ({CanvasBadgeText}) is saved and ready.\n\n" +
            "Full offline MP4 (H.264 + AAC) export with hardware encoder probing (NVENC / QSV / AMF / CPU libx264) ships in Phase 4.");
    }

    public (uint Width, uint Height) GetPreviewRenderDimensions()
    {
        int factor = PreviewQuality switch
        {
            PreviewQualityPreset.Full => 1,
            PreviewQualityPreset.Half => 2,
            PreviewQualityPreset.Quarter => 4,
            _ => 2
        };

        uint w = (uint)Math.Max(64, Project.Canvas.Width / factor);
        uint h = (uint)Math.Max(64, Project.Canvas.Height / factor);
        return (w, h);
    }

    public void PushSnapshotToEngine()
    {
        if (_engineBridge is null || !_engineBridge.IsInitialized)
        {
            return;
        }

        string json = ProjectSerializer.Serialize(Project);
        _engineBridge.ApplyProjectSnapshot(ProjectRevision, json, ProjectDirectory);
        PreviewInvalidated?.Invoke(this, EventArgs.Empty);
    }

    private void OnProjectMutated()
    {
        IsDirty = true;
        ProjectRevision++;
        DurationUs = Math.Max(Project.ComputeEntireProjectDurationUs(), 30_000_000);
        UpdateDerivedProperties();
        PushSnapshotToEngine();
    }

    private void OnCommandHistoryStateChanged(object? sender, EventArgs e)
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoTooltip));
        OnPropertyChanged(nameof(RedoTooltip));
    }

    private void UpdateDerivedProperties()
    {
        OnPropertyChanged(nameof(ProjectName));
        OnPropertyChanged(nameof(ProjectTitleWithDirty));
        OnPropertyChanged(nameof(CanvasBadgeText));
        OnPropertyChanged(nameof(TimecodeDisplay));
    }

    private void SyncTracksFromProject()
    {
        Tracks.Clear();
        foreach (Track track in Project.Tracks.OrderByDescending(t => t.ZOrder))
        {
            Tracks.Add(new TrackRowViewModel(track));
        }
    }

    private void RefreshCapabilitiesLabel()
    {
        if (_engineBridge is null || !_engineBridge.IsInitialized)
        {
            IsGpuBackend = false;
            RenderBackendLabel = "Engine Standby";
            return;
        }

        WsStatus status = _engineBridge.GetCapabilities(out string json);
        if (status == WsStatus.Ok && !string.IsNullOrWhiteSpace(json))
        {
            bool gpu = json.Contains("\"dx12\"", StringComparison.OrdinalIgnoreCase) &&
                       !json.Contains("placeholder", StringComparison.OrdinalIgnoreCase);
            IsGpuBackend = gpu;
            RenderBackendLabel = gpu ? "DX12 GPU Ready" : "Studio Preview (Phase 1)";
        }
    }

    public void Dispose()
    {
        CommandHistory.StateChanged -= OnCommandHistoryStateChanged;
    }
}
