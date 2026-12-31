using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Ai;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Import;
using WaveStudio.Core.Lyrics;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using WaveStudio.Core.Presets;
using WaveStudio.Core.Serialization;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels.Animation;
using WaveStudio.ViewModels.Dialogs;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.ViewModels;

public sealed partial class TrackRowViewModel : ObservableObject
{
    private readonly Action<Track, bool, bool, bool>? _onFlagsChanged;
    private readonly Action<TrackRowViewModel>? _onMoveUp;
    private readonly Action<TrackRowViewModel>? _onMoveDown;
    private readonly Action<TrackRowViewModel>? _onSelect;
    private readonly Action<TrackRowViewModel>? _onDelete;
    private bool _suppressCallbacks;

    public TrackRowViewModel(
        Track track,
        Action<Track, bool, bool, bool>? onFlagsChanged = null,
        Action<TrackRowViewModel>? onMoveUp = null,
        Action<TrackRowViewModel>? onMoveDown = null,
        Action<TrackRowViewModel>? onSelect = null,
        Action<TrackRowViewModel>? onDelete = null)
    {
        Track = track;
        _onFlagsChanged = onFlagsChanged;
        _onMoveUp = onMoveUp;
        _onMoveDown = onMoveDown;
        _onSelect = onSelect;
        _onDelete = onDelete;
        _suppressCallbacks = true;
        _isVisible = track.IsVisible;
        _isMuted = track.IsMuted;
        _isLocked = track.IsLocked;
        _suppressCallbacks = false;
    }

    public Track Track { get; }
    public string Id => Track.Id;
    public string Name => Track.Name;
    public TrackType Type => Track.Type;
    public int ZOrder => Track.ZOrder;
    public bool SupportsMute => Track.Type is TrackType.Audio or TrackType.Video;
    public bool IsAudioTrack => Track.Type == TrackType.Audio;
    public double LaneHeight => Track.Type == TrackType.Audio ? 64.0 : 44.0;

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
    private int _trackNumber;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isVisible;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isLocked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFxBadge))]
    private bool _isTargetedBySelectedEffect;

    public bool HasFxBadge => IsTargetedBySelectedEffect || Type == TrackType.Effect;

    partial void OnIsVisibleChanged(bool value)
    {
        if (_suppressCallbacks) return;
        if (_onFlagsChanged is not null) _onFlagsChanged(Track, value, IsMuted, IsLocked);
        else Track.IsVisible = value;
    }

    partial void OnIsMutedChanged(bool value)
    {
        if (_suppressCallbacks) return;
        if (_onFlagsChanged is not null) _onFlagsChanged(Track, IsVisible, value, IsLocked);
        else Track.IsMuted = value;
    }

    partial void OnIsLockedChanged(bool value)
    {
        if (_suppressCallbacks) return;
        if (_onFlagsChanged is not null) _onFlagsChanged(Track, IsVisible, IsMuted, value);
        else Track.IsLocked = value;
    }

    [RelayCommand]
    private void MoveUp() => _onMoveUp?.Invoke(this);

    [RelayCommand]
    private void MoveDown() => _onMoveDown?.Invoke(this);

    [RelayCommand]
    private void Select() => _onSelect?.Invoke(this);

    [RelayCommand]
    private void Delete() => _onDelete?.Invoke(this);
}

internal sealed class DefaultFallbackMediaProbeProvider : IMediaProbeProvider
{
    public Task<MediaProbeResult> ProbeAsync(string filePath, MediaAssetType? expectedType = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return Task.FromResult(new MediaProbeResult(false, false, false, null, null, null, null, null, "File not found."));
        }

        MediaAssetType? classified = MediaTypeClassifier.ClassifyExtension(filePath);
        if (classified is null)
        {
            return Task.FromResult(new MediaProbeResult(true, true, false, null, null, null, null, null, "Unsupported file extension."));
        }

        long? defaultDuration = classified is MediaAssetType.Audio or MediaAssetType.Video or MediaAssetType.Gif
            ? 30_000_000L
            : null;
        return Task.FromResult(new MediaProbeResult(true, true, true, classified, defaultDuration, null, null));
    }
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
    private readonly Func<Task>? _openSettingsAction;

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
        IEngineBridge? engineBridge = null,
        IMediaProbeProvider? mediaProbeProvider = null,
        IAssetMetadataCacheRepository? metadataCache = null,
        MediaRelinkValidator? relinkValidator = null,
        Func<Task>? openSettingsAction = null)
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
        _openSettingsAction = openSettingsAction;

        CommandHistory = new CommandHistory();
        CommandHistory.StateChanged += OnCommandHistoryStateChanged;

        Inspector = new InspectorShellViewModel();

        KeyframeTimeline = new KeyframeTimelineViewModel();
        KeyframeTimeline.BindProject(Project, CommandHistory, OnProjectMutated, SeekTo);
        KeyframeTimeline.SelectionChanged += OnKeyframeTimelineSelectionChanged;

        Timeline = new TimelineViewModel(
            Project,
            ProjectDirectory,
            CommandHistory,
            _toastService,
            OnProjectMutated,
            OnTimelineSelectionChanged,
            _engineBridge);
        Inspector.BindProject(Project, CommandHistory, OnProjectMutated, SeekTo, id => Timeline.SelectClip(id));
        Timeline.PropertyChanged += OnTimelineSyncPropertyChanged;
        Layout.PropertyChanged += OnLayoutSyncPropertyChanged;
        KeyframeTimeline.PixelsPerSecond = Timeline.PixelsPerSecond;
        KeyframeTimeline.HorizontalScrollOffset = Timeline.HorizontalScrollOffset;

        Layers = new LayersPanelViewModel(Project, CommandHistory, OnProjectMutated, t => OnTimelineSelectionChanged(t, null));

        Assets = new AssetsPanelViewModel(
            Project,
            ProjectDirectory,
            CommandHistory,
            relinkValidator ?? new MediaRelinkValidator(),
            mediaProbeProvider ?? new DefaultFallbackMediaProbeProvider(),
            metadataCache,
            _dialogService,
            _filePicker,
            _toastService,
            OnProjectMutated,
            asset => Timeline.DropAssetAt(asset, null, PlayheadUs),
            assetId => Timeline.RefreshAudioAnalysisAsync(assetId),
            ImportExternalProjectFileAsync);

        _durationUs = Math.Max(project.ComputeEntireProjectDurationUs(), 30_000_000);
        foreach (string favId in CreatorPresetLibrary.LoadFavoriteIds())
        {
            _favoritePresetIds.Add(favId);
        }

        ReloadPresets();
        SyncTracksFromProject();
        UpdateDerivedProperties();
        RefreshCapabilitiesLabel();
        PushSnapshotToEngine();

        if (!string.IsNullOrWhiteSpace(Project.PrimaryAudioAssetId))
        {
            _ = Timeline.RefreshAudioAnalysisAsync(Project.PrimaryAudioAssetId);
        }
    }

    public Project Project { get; }
    public string ProjectDirectory { get; }
    public CommandHistory CommandHistory { get; }
    public WorkspaceLayoutViewModel Layout { get; }
    public InspectorShellViewModel Inspector { get; }
    public KeyframeTimelineViewModel KeyframeTimeline { get; }
    public AssetsPanelViewModel Assets { get; }
    public LayersPanelViewModel Layers { get; }
    public TimelineViewModel Timeline { get; }

    public ObservableCollection<TrackRowViewModel> Tracks { get; } = [];
    public ObservableCollection<CreatorPreset> Presets { get; } = [];
    public ObservableCollection<PresetLibraryItemViewModel> FilteredPresets { get; } = [];

    private readonly List<PresetLibraryItemViewModel> _allPresetItems = [];
    private readonly HashSet<string> _favoritePresetIds = new(StringComparer.Ordinal);
    private string? _lastShuffledPresetId;

    public IReadOnlyList<string> PresetCategoryOptions { get; } =
    [
        "All",
        "Favorites",
        "Circle",
        "Spectrum",
        "Waveform"
    ];

    // --- Workspace Modes & Left 9-Section Navigation ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVisualizerMode))]
    [NotifyPropertyChangedFor(nameof(IsAnimationMode))]
    [NotifyPropertyChangedFor(nameof(IsExportMode))]
    private StudioWorkspaceMode _activeWorkspaceMode = StudioWorkspaceMode.Visualizer;

    public bool IsVisualizerMode => ActiveWorkspaceMode == StudioWorkspaceMode.Visualizer;
    public bool IsAnimationMode => ActiveWorkspaceMode == StudioWorkspaceMode.Animation;
    public bool IsExportMode => ActiveWorkspaceMode == StudioWorkspaceMode.Export;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProjectSection))]
    [NotifyPropertyChangedFor(nameof(IsAssetsSection))]
    [NotifyPropertyChangedFor(nameof(IsPresetsSection))]
    [NotifyPropertyChangedFor(nameof(IsVisualizersSection))]
    [NotifyPropertyChangedFor(nameof(IsEffectsSection))]
    [NotifyPropertyChangedFor(nameof(IsTextSection))]
    [NotifyPropertyChangedFor(nameof(IsElementsSection))]
    [NotifyPropertyChangedFor(nameof(IsTransitionsSection))]
    [NotifyPropertyChangedFor(nameof(IsAudioSection))]
    [NotifyPropertyChangedFor(nameof(ActiveSectionTitle))]
    private LeftNavSection _activeNavSection = LeftNavSection.Presets;

    public bool IsProjectSection => ActiveNavSection == LeftNavSection.Project;
    public bool IsAssetsSection => ActiveNavSection == LeftNavSection.Assets;
    public bool IsPresetsSection => ActiveNavSection == LeftNavSection.Presets;
    public bool IsVisualizersSection => ActiveNavSection == LeftNavSection.Visualizers;
    public bool IsEffectsSection => ActiveNavSection == LeftNavSection.Effects;
    public bool IsTextSection => ActiveNavSection == LeftNavSection.Text;
    public bool IsElementsSection => ActiveNavSection == LeftNavSection.Elements;
    public bool IsTransitionsSection => ActiveNavSection == LeftNavSection.Transitions;
    public bool IsAudioSection => ActiveNavSection == LeftNavSection.Audio;

    public string ActiveSectionTitle => ActiveNavSection switch
    {
        LeftNavSection.Project => "Project Overview",
        LeftNavSection.Assets => "Media Assets",
        LeftNavSection.Presets => "Visualizer Presets",
        LeftNavSection.Visualizers => "Visualizers",
        LeftNavSection.Effects => "Effects",
        LeftNavSection.Text => "Text & Lyrics",
        LeftNavSection.Elements => "Design Elements",
        LeftNavSection.Transitions => "Transitions",
        LeftNavSection.Audio => "Audio & Mix",
        _ => "Visualizer Presets"
    };

    [ObservableProperty]
    private string _presetSearchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPresetCategoryAll))]
    [NotifyPropertyChangedFor(nameof(IsPresetCategoryFavorites))]
    [NotifyPropertyChangedFor(nameof(IsPresetCategoryCircle))]
    [NotifyPropertyChangedFor(nameof(IsPresetCategorySpectrum))]
    [NotifyPropertyChangedFor(nameof(IsPresetCategoryWaveform))]
    private string _selectedPresetCategory = "All";

    public bool IsPresetCategoryAll => string.Equals(SelectedPresetCategory, "All", StringComparison.OrdinalIgnoreCase);
    public bool IsPresetCategoryFavorites => string.Equals(SelectedPresetCategory, "Favorites", StringComparison.OrdinalIgnoreCase);
    public bool IsPresetCategoryCircle => string.Equals(SelectedPresetCategory, "Circle", StringComparison.OrdinalIgnoreCase);
    public bool IsPresetCategorySpectrum => string.Equals(SelectedPresetCategory, "Spectrum", StringComparison.OrdinalIgnoreCase);
    public bool IsPresetCategoryWaveform => string.Equals(SelectedPresetCategory, "Waveform", StringComparison.OrdinalIgnoreCase);

    partial void OnPresetSearchQueryChanged(string value) => ApplyPresetFilters();
    partial void OnSelectedPresetCategoryChanged(string value) => ApplyPresetFilters();

    // --- Viewer Controls & Master Audio ---
    [ObservableProperty]
    private bool _showSafeArea;

    [ObservableProperty]
    private bool _isFullscreenPreview;

    public Action? ScreenshotRequested { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveMasterVolume))]
    private double _masterVolume = 1.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveMasterVolume))]
    private bool _isMasterMuted;

    public double EffectiveMasterVolume => IsMasterMuted ? 0.0 : Math.Clamp(MasterVolume, 0.0, 1.0);

    partial void OnMasterVolumeChanged(double value)
    {
        double clamped = Math.Clamp(value, 0.0, 1.0);
        if (Math.Abs(clamped - value) > 1e-6)
        {
            _masterVolume = clamped;
            OnPropertyChanged(nameof(MasterVolume));
        }

        if (clamped > 0.0 && IsMasterMuted)
        {
            IsMasterMuted = false;
            return;
        }

        SyncMasterAudioToEngineOnly();
    }

    partial void OnIsMasterMutedChanged(bool value)
    {
        SyncMasterAudioToEngineOnly();
    }

    /// <summary>
    /// Applies monitor-only volume/mute to the live preview engine snapshot without mutating
    /// Project.Tracks or clip.Volume, keeping Undo history, IsDirty, and MP4 Export unaffected.
    /// </summary>
    private void SyncMasterAudioToEngineOnly()
    {
        if (Project.Tracks.Any(t => t.Type == TrackType.Audio || t.Type == TrackType.Video))
        {
            ProjectRevision++;
            PushSnapshotToEngine();
        }
    }

    public IReadOnlyList<PreviewQualityPreset> PreviewQualityOptions { get; } =
    [
        PreviewQualityPreset.Full,
        PreviewQualityPreset.Half,
        PreviewQualityPreset.Quarter
    ];

    public IReadOnlyList<string> PreviewZoomOptions { get; } = ["Fit", "50%", "100%", "200%"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProjectTitleWithDirty))]
    [NotifyPropertyChangedFor(nameof(SaveStatusText))]
    private bool _isDirty;

    [ObservableProperty]
    private ulong _projectRevision = 1;

    [ObservableProperty]
    private PreviewQualityPreset _previewQuality = PreviewQualityPreset.Half;

    [ObservableProperty]
    private string _previewZoom = "Fit";

    [ObservableProperty]
    private bool _showPreviewGuides;

    [ObservableProperty]
    private bool _hasCopiedStyle;

    [ObservableProperty]
    private string _renderBackendLabel = "DX12 Ready";

    [ObservableProperty]
    private bool _hasNoClips = true;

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
    private double _bassLevel;

    [ObservableProperty]
    private double _bassPeakLevel;

    [ObservableProperty]
    private double _midLevel;

    [ObservableProperty]
    private double _trebleLevel;

    [ObservableProperty]
    private bool _isBeatActive;

    // --- Phase 3 Preview Overlay Selection & Hardware Info ---
    [ObservableProperty] private bool _hasOverlaySelection;
    [ObservableProperty] private string _overlaySelectionLabel = string.Empty;
    [ObservableProperty] private double _overlayX = 0.5;
    [ObservableProperty] private double _overlayY = 0.5;
    [ObservableProperty] private double _overlayScale = 1.0;
    [ObservableProperty] private double _overlayScaleY = 1.0;
    [ObservableProperty] private double _overlayRotationDeg;
    [ObservableProperty] private double _overlayBaseWidth = 0.5;
    [ObservableProperty] private double _overlayBaseHeight = 0.5;
    [ObservableProperty] private bool _isOverlayLocked;

    [ObservableProperty] private string _activeAdapterName = "Auto-Detect Adapter";
    [ObservableProperty] private string _activeAdapterDetails = "DX12 / WARP";
    [ObservableProperty] private string _selectedAdapterPreference = "Auto";
    [ObservableProperty] private string _ffmpegVersionLabel = "Not Configured";
    [ObservableProperty] private bool _isFfmpegAvailable;
    [ObservableProperty] private string _ffmpegPathLabel = "Configure FFmpeg path in Settings or WAVESTUDIO_FFMPEG_DIR.";
    [ObservableProperty] private IReadOnlyList<EncoderProbeItemDto> _probedEncoders = [];

    [ObservableProperty]
    private TrackRowViewModel? _selectedTrack;

    [ObservableProperty]
    private string _statusMessage = "Ready";

    public double TimelineZoomPercent
    {
        get => Timeline.ZoomPercent;
        set
        {
            if (Math.Abs(Timeline.ZoomPercent - value) > 0.01)
            {
                Timeline.ZoomPercent = value;
                OnPropertyChanged();
            }
        }
    }

    public bool SnapEnabled
    {
        get => Timeline.IsSnapEnabled;
        set
        {
            if (Timeline.IsSnapEnabled != value)
            {
                Timeline.IsSnapEnabled = value;
                OnPropertyChanged();
            }
        }
    }

    public string ProjectName => Project.Name;
    public string ProjectTitleWithDirty => IsDirty ? $"{Project.Name} *" : Project.Name;
    public string SaveStatusText => IsDirty ? "Unsaved" : "Saved";

    public bool IsAspect16x9 => Project.Canvas.AspectPreset == CanvasPreset.Landscape16x9;
    public bool IsAspect9x16 => Project.Canvas.AspectPreset == CanvasPreset.Portrait9x16;
    public bool IsAspect1x1 => Project.Canvas.AspectPreset == CanvasPreset.Square1x1;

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

    partial void OnPlayheadUsChanged(long value)
    {
        Timeline.PlayheadUs = value;
        KeyframeTimeline.SetPlayheadUs(value);
        Inspector.SetPlayheadUs(value);
        SyncPreviewOverlayFromSelection();
    }

    partial void OnSelectedTrackChanged(TrackRowViewModel? value)
    {
        if (value is not null)
        {
            Inspector.SelectTrack(value.Track);
            KeyframeTimeline.SelectClip(value.Track, null);
        }
        else
        {
            Inspector.ShowProjectSettings();
            KeyframeTimeline.SelectClip(null, null);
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
        CancelFastAutosave();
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
            HasMissingMedia: Assets.HasMissingMedia,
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
            OnProjectMutated();
            StatusMessage = "Undone";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    public void Redo()
    {
        if (CommandHistory.Redo())
        {
            OnProjectMutated();
            StatusMessage = "Redone";
        }
    }

    [RelayCommand]
    public void TogglePlayPause()
    {
        if (IsPlaying)
        {
            TryEngineCall(() => _engineBridge?.Pause());
            IsPlaying = false;
            StatusMessage = "Paused";
        }
        else
        {
            TryEngineCall(() =>
            {
                _engineBridge?.Seek(PlayheadUs);
                _engineBridge?.Play();
            });
            IsPlaying = true;
            StatusMessage = "Playing";
        }
    }

    [RelayCommand]
    public void StopPlayback()
    {
        TryEngineCall(() => _engineBridge?.Stop());
        IsPlaying = false;
        PlayheadUs = Project.WorkArea.StartUs;
        TryEngineCall(() => _engineBridge?.Seek(PlayheadUs));
        BassLevel = 0;
        BassPeakLevel = 0;
        MidLevel = 0;
        TrebleLevel = 0;
        IsBeatActive = false;
        StatusMessage = "Stopped";
        PreviewInvalidated?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void SetWorkspaceMode(StudioWorkspaceMode mode)
    {
        if (mode == StudioWorkspaceMode.Visualizer)
        {
            ActiveWorkspaceMode = StudioWorkspaceMode.Visualizer;
            Layout.IsKeyframeTimelineExpanded = false;
            return;
        }

        if (mode == StudioWorkspaceMode.Animation)
        {
            ActiveWorkspaceMode = StudioWorkspaceMode.Animation;
            Layout.IsKeyframeTimelineExpanded = true;
            Inspector.SelectInspectorTab(InspectorTab.Inspector);
            return;
        }

        if (mode == StudioWorkspaceMode.Export)
        {
            StudioWorkspaceMode previous = ActiveWorkspaceMode == StudioWorkspaceMode.Export
                ? StudioWorkspaceMode.Visualizer
                : ActiveWorkspaceMode;
            ActiveWorkspaceMode = StudioWorkspaceMode.Export;
            _ = RunExportFromWorkspaceModeAsync(previous);
        }
    }

    private async Task RunExportFromWorkspaceModeAsync(StudioWorkspaceMode restoreMode)
    {
        try
        {
            await OpenExportStatusAsync();
        }
        finally
        {
            if (ActiveWorkspaceMode == StudioWorkspaceMode.Export)
            {
                ActiveWorkspaceMode = restoreMode;
            }
        }
    }

    [RelayCommand]
    public void SelectNavSection(LeftNavSection section)
    {
        ActiveNavSection = section;
        Layout.LeftActiveTab = section.ToString();
        if (Layout.IsLeftCollapsed)
        {
            Layout.ToggleLeftPanel();
        }
    }

    [RelayCommand]
    public void ToggleFullscreenPreview()
    {
        IsFullscreenPreview = !IsFullscreenPreview;
    }

    [RelayCommand]
    public void CaptureScreenshot()
    {
        ScreenshotRequested?.Invoke();
        StatusMessage = "Preview screenshot requested";
    }

    [RelayCommand]
    public void StepBack()
    {
        SeekTo(Math.Max(0L, PlayheadUs - 1_000_000L));
    }

    [RelayCommand]
    public void StepForward()
    {
        long maxUs = Math.Max(DurationUs, Timeline.DurationUs);
        SeekTo(Math.Min(maxUs, PlayheadUs + 1_000_000L));
    }

    [RelayCommand]
    public void GoToEnd()
    {
        SeekTo(Math.Max(0L, Timeline.DurationUs));
        StatusMessage = $"Playhead at {TimeUs.Format(PlayheadUs)}";
    }

    [RelayCommand]
    public void ToggleMasterMute()
    {
        IsMasterMuted = !IsMasterMuted;
    }

    [RelayCommand]
    public void SetCanvasPreset(CanvasPreset preset)
    {
        if (Project.Canvas.AspectPreset == preset)
        {
            return;
        }

        Inspector.SelectedCanvasPreset = preset;
        UpdateDerivedProperties();
    }

    [RelayCommand]
    public void GoToStart()
    {
        SeekTo(0);
        StatusMessage = "Playhead at 00:00.000";
    }

    public void SeekTo(long timeUs)
    {
        long clamped = Math.Max(0, timeUs);
        PlayheadUs = clamped;
        TryEngineCall(() => _engineBridge?.Seek(clamped));
        PollPlaybackState(updatePlayheadFromEngine: false);
        PreviewInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public void PollPlaybackState(bool updatePlayheadFromEngine = true)
    {
        if (_engineBridge is null || !_engineBridge.IsInitialized)
        {
            return;
        }

        WsPlaybackState state;
        try
        {
            if (_engineBridge.GetPlaybackState(out state) != WsStatus.Ok)
            {
                return;
            }
        }
        catch (EntryPointNotFoundException)
        {
            return;
        }

        BassLevel = Math.Clamp(state.BassLevel, 0f, 1f);
        BassPeakLevel = Math.Max(BassLevel, BassPeakLevel * 0.94);
        MidLevel = Math.Clamp(state.MidLevel, 0f, 1f);
        TrebleLevel = Math.Clamp(state.TrebleLevel, 0f, 1f);
        IsBeatActive = state.BeatActive != 0;
        Inspector.UpdateLiveMeters(state.ActiveBassPulseScale, IsBeatActive);

        if (updatePlayheadFromEngine && IsPlaying)
        {
            long nextUs = Math.Max(0, state.TimeUs);
            if (LoopWorkArea && Project.WorkArea.EndUs > Project.WorkArea.StartUs && nextUs >= Project.WorkArea.EndUs)
            {
                nextUs = Project.WorkArea.StartUs;
                TryEngineCall(() => _engineBridge.Seek(nextUs));
            }

            if (nextUs != PlayheadUs)
            {
                PlayheadUs = nextUs;
                PreviewInvalidated?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private static void TryEngineCall(Action call)
    {
        try
        {
            call();
        }
        catch (EntryPointNotFoundException)
        {
            // Gracefully tolerate older Phase 1 wavestudio_engine.dll until Phase 2 FFI DLL is rebuilt.
        }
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
        TimelineZoomPercent = Math.Clamp(TimelineZoomPercent + delta, TimelineViewModel.MinZoomPercent, TimelineViewModel.MaxZoomPercent);
    }

    [RelayCommand]
    public void DeleteSelectedClip()
    {
        Timeline.DeleteSelectedClip();
    }

    [RelayCommand]
    public void DuplicateSelectedClip()
    {
        Timeline.DuplicateSelectedClip();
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
    public void ImportLyrics()
    {
        string? file = _filePicker.PickFile("Import Lyrics (.lrc, .srt)", "Lyrics Files (*.lrc;*.srt)|*.lrc;*.srt|All Files (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            return;
        }

        string content = File.ReadAllText(file);
        IReadOnlyList<LyricCue> cues = LyricsParser.Parse(file, content);
        if (cues.Count == 0)
        {
            _toastService.ShowError("Lyrics Import Failed", "No valid timed lines found in file.");
            return;
        }

        IUndoableCommand? cmd = LyricsTimelineImporter.BuildImportCommand(
            Project,
            cues,
            Path.GetFileNameWithoutExtension(file));
        if (cmd is null)
        {
            return;
        }

        CommandHistory.Execute(cmd);
        OnProjectMutated();
        _toastService.ShowSuccess("Lyrics Imported", $"Added {cues.Count} synced lyric cues.");
    }

    private static readonly IReadOnlyList<CreatorPreset> StudioExtendedBuiltInPresets =
    [
        new CreatorPreset
        {
            Id = "builtin-spectrum-pro",
            Name = "Spectrum Pro",
            Category = PresetCategory.Visualizer,
            Description = "High-density neon magenta & cyan vertical spectrum bars.",
            IsBuiltIn = true,
            TrackType = TrackType.Visualizer,
            DurationUs = 0,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.72),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(0.95)
            },
            Visualizer = new VisualizerPayload
            {
                Style = VisualizerStyle.Spectrum,
                PrimaryColor = "#A855F7",
                SecondaryColor = "#EC4899",
                Size = 0.42,
                BarCount = 64,
                BarThickness = 4.0,
                BarGap = 2.0,
                CornerRadius = 2.5,
                FrequencyBand = FrequencyBand.FullSpectrum,
                Sensitivity = ModulatedFloat.From(1.25),
                Smoothing = 0.42,
                Intensity = ModulatedFloat.From(1.15)
            }
        },
        new CreatorPreset
        {
            Id = "builtin-waveform-glow",
            Name = "Waveform Glow",
            Category = PresetCategory.Visualizer,
            Description = "Luminous center-stage audio waveform ribbon.",
            IsBuiltIn = true,
            TrackType = TrackType.Visualizer,
            DurationUs = 0,
            Transform = new Transform2D(),
            Visualizer = new VisualizerPayload
            {
                Style = VisualizerStyle.Waveform,
                PrimaryColor = "#C084FC",
                SecondaryColor = "#38BDF8",
                Size = 0.50,
                LineThickness = 3.5,
                Amplitude = 1.15,
                FrequencyBand = FrequencyBand.FullSpectrum,
                Sensitivity = ModulatedFloat.From(1.2),
                Smoothing = 0.35,
                Intensity = ModulatedFloat.From(1.2)
            }
        },
        new CreatorPreset
        {
            Id = "builtin-dual-spectrum",
            Name = "Dual Spectrum",
            Category = PresetCategory.Visualizer,
            Description = "Mirrored pink & electric-blue frequency spectrum.",
            IsBuiltIn = true,
            TrackType = TrackType.Visualizer,
            DurationUs = 0,
            Transform = new Transform2D(),
            Visualizer = new VisualizerPayload
            {
                Style = VisualizerStyle.Spectrum,
                PrimaryColor = "#EC4899",
                SecondaryColor = "#38BDF8",
                Size = 0.44,
                BarCount = 56,
                BarThickness = 4.0,
                BarGap = 2.0,
                CornerRadius = 2.0,
                Mirrored = true,
                FrequencyBand = FrequencyBand.FullSpectrum,
                Sensitivity = ModulatedFloat.From(1.2),
                Smoothing = 0.45,
                Intensity = ModulatedFloat.From(1.1)
            }
        },
        new CreatorPreset
        {
            Id = "builtin-liquid-wave",
            Name = "Liquid Wave",
            Category = PresetCategory.Visualizer,
            Description = "Smooth undulating synthwave curve with deep indigo glow.",
            IsBuiltIn = true,
            TrackType = TrackType.Visualizer,
            DurationUs = 0,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.62),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(0.95)
            },
            Visualizer = new VisualizerPayload
            {
                Style = VisualizerStyle.Waveform,
                PrimaryColor = "#6366F1",
                SecondaryColor = "#EC4899",
                Size = 0.54,
                LineThickness = 4.5,
                Amplitude = 1.3,
                FrequencyBand = FrequencyBand.Bass,
                Sensitivity = ModulatedFloat.From(1.15),
                Smoothing = 0.62,
                Intensity = ModulatedFloat.From(1.1)
            }
        }
    ];

    private void ReloadPresets()
    {
        Presets.Clear();
        _allPresetItems.Clear();

        HashSet<string> seenIds = new(StringComparer.Ordinal);
        List<CreatorPreset> loaded = CreatorPresetLibrary.LoadAll();

        void AddPresetEntry(CreatorPreset preset)
        {
            if (!seenIds.Add(preset.Id))
            {
                return;
            }

            Presets.Add(preset);
            _allPresetItems.Add(PresetLibraryItemViewModel.FromPreset(
                preset,
                isFavorite: _favoritePresetIds.Contains(preset.Id),
                onApply: item => ApplyPreset(item.Preset),
                onDelete: item => DeletePreset(item.Preset),
                onFavoriteToggled: OnPresetFavoriteToggled));
        }

        // Order visualizer cards cleanly (Neon Bass Ring, Spectrum Pro, Waveform Glow, Dual Spectrum, Starfield Particles, Liquid Wave, Minimal Bars, then Branding/Intro/Effect/Custom)
        foreach (CreatorPreset p in loaded.Where(p => p.IsBuiltIn && p.TrackType == TrackType.Visualizer))
        {
            AddPresetEntry(p);
        }

        foreach (CreatorPreset extra in StudioExtendedBuiltInPresets)
        {
            AddPresetEntry(extra);
        }

        foreach (CreatorPreset p in loaded)
        {
            AddPresetEntry(p);
        }

        ApplyPresetFilters();
    }

    private void OnPresetFavoriteToggled(PresetLibraryItemViewModel item)
    {
        if (item.IsFavorite)
        {
            _favoritePresetIds.Add(item.Id);
        }
        else
        {
            _favoritePresetIds.Remove(item.Id);
        }

        CreatorPresetLibrary.SaveFavoriteIds(_favoritePresetIds);
        if (IsPresetCategoryFavorites)
        {
            ApplyPresetFilters();
        }
    }

    private void ApplyPresetFilters()
    {
        string query = PresetSearchQuery.Trim();
        string category = string.IsNullOrWhiteSpace(SelectedPresetCategory) ? "All" : SelectedPresetCategory.Trim();

        IEnumerable<PresetLibraryItemViewModel> items = _allPresetItems;

        if (string.Equals(category, "Favorites", StringComparison.OrdinalIgnoreCase))
        {
            items = items.Where(p => p.IsFavorite);
        }
        else if (!string.Equals(category, "All", StringComparison.OrdinalIgnoreCase))
        {
            items = items.Where(p => string.Equals(p.Category, category, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            items = items.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Description.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        FilteredPresets.Clear();
        foreach (PresetLibraryItemViewModel item in items)
        {
            FilteredPresets.Add(item);
        }
    }

    [RelayCommand]
    public void SelectPresetCategory(string? category)
    {
        SelectedPresetCategory = string.IsNullOrWhiteSpace(category) ? "All" : category.Trim();
    }

    [RelayCommand]
    public void RefreshPresets()
    {
        ReloadPresets();
    }

    [RelayCommand]
    public void ApplyPresetItem(PresetLibraryItemViewModel? item)
    {
        ApplyPreset(item?.Preset);
    }

    [RelayCommand]
    public void DeletePresetItem(PresetLibraryItemViewModel? item)
    {
        DeletePreset(item?.Preset);
    }

    [RelayCommand]
    public void ShuffleApplyPreset()
    {
        List<PresetLibraryItemViewModel> candidates = _allPresetItems
            .Where(p => p.TrackType == TrackType.Visualizer)
            .ToList();
        if (candidates.Count == 0)
        {
            candidates = [.. _allPresetItems];
        }

        if (candidates.Count == 0)
        {
            return;
        }

        List<PresetLibraryItemViewModel> pool = candidates.Count > 1 && _lastShuffledPresetId is not null
            ? candidates.Where(c => !string.Equals(c.Id, _lastShuffledPresetId, StringComparison.Ordinal)).ToList()
            : candidates;

        PresetLibraryItemViewModel chosen = pool[Random.Shared.Next(pool.Count)];
        _lastShuffledPresetId = chosen.Id;
        ApplyPreset(chosen.Preset);
    }

    [RelayCommand]
    public void AddProgressBarElement()
    {
        CreatorPreset elementPreset = new()
        {
            Id = "element-progress-bar",
            Name = "Progress Bar",
            Category = PresetCategory.Visualizer,
            Description = "Bottom horizontal audio-reactive progress bar element.",
            IsBuiltIn = true,
            TrackType = TrackType.Visualizer,
            DurationUs = 0,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.94),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(0.92)
            },
            Visualizer = new VisualizerPayload
            {
                Style = VisualizerStyle.Spectrum,
                PrimaryColor = "#8B5CF6",
                SecondaryColor = "#EC4899",
                Size = 0.12,
                BarCount = 64,
                BarThickness = 5.0,
                BarGap = 1.5,
                CornerRadius = 3.0,
                FrequencyBand = FrequencyBand.FullSpectrum,
                Sensitivity = ModulatedFloat.From(0.8),
                Smoothing = 0.55,
                Intensity = ModulatedFloat.From(0.9)
            }
        };

        ApplyPreset(elementPreset);
    }

    [RelayCommand]
    public void AddRoundedFrameElement()
    {
        CreatorPreset elementPreset = new()
        {
            Id = "element-rounded-frame",
            Name = "Rounded Frame",
            Category = PresetCategory.Visualizer,
            Description = "Luminous circular framing ring element around center artwork.",
            IsBuiltIn = true,
            TrackType = TrackType.Visualizer,
            DurationUs = 0,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.5),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(0.88)
            },
            Visualizer = new VisualizerPayload
            {
                Style = VisualizerStyle.Circle,
                PrimaryColor = "#8B5CF6",
                SecondaryColor = "#38BDF8",
                Size = 0.72,
                BarCount = 96,
                BarThickness = 2.5,
                BarGap = 1.0,
                CornerRadius = 2.0,
                FrequencyBand = FrequencyBand.Bass,
                Sensitivity = ModulatedFloat.From(0.4),
                Smoothing = 0.65,
                Intensity = ModulatedFloat.From(0.65)
            }
        };

        ApplyPreset(elementPreset);
    }

    [RelayCommand]
    public void AddWatermarkElement()
    {
        CreatorPreset elementPreset = new()
        {
            Id = "element-watermark",
            Name = "Watermark",
            Category = PresetCategory.Branding,
            Description = "Corner channel watermark overlay.",
            IsBuiltIn = true,
            TrackType = TrackType.Text,
            DurationUs = 0,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.86),
                Y = ModulatedFloat.From(0.92),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(0.72)
            },
            Text = new TextPayload
            {
                Content = "WaveStudio Pro",
                FontFamily = "Segoe UI",
                FontSize = 24,
                FontWeight = TextFontWeight.SemiBold,
                Alignment = TextAlignment.Right,
                Color = "#E2E8F0",
                ShadowEnabled = true,
                ShadowColor = "#000000"
            }
        };

        ApplyPreset(elementPreset);
    }

    [RelayCommand]
    public void ApplyFadeInTransition()
    {
        ApplyOpacityFadeTransition(isFadeIn: true);
    }

    [RelayCommand]
    public void ApplyFadeOutTransition()
    {
        ApplyOpacityFadeTransition(isFadeIn: false);
    }

    private void ApplyOpacityFadeTransition(bool isFadeIn)
    {
        Clip? clip = Inspector.SelectedClip;
        Track? track = Inspector.SelectedTrack;
        if (clip is null || !PropertyRegistry.TryGet("transform.opacity", out PropertyDefinition def) || !def.IsSupportedByClip(clip))
        {
            _toastService.ShowInfo(
                isFadeIn ? "Fade In Transition" : "Fade Out Transition",
                "Select an Image, Video, Visualizer, or Text clip to apply an opacity fade.");
            return;
        }

        if (track?.IsLocked == true)
        {
            _toastService.ShowWarning("Track Locked", $"Unlock '{track.Name}' before adding transitions.");
            return;
        }

        long fadeDurationUs = Math.Min(1_000_000L, Math.Max(100_000L, clip.DurationUs / 2));
        long t0Us = isFadeIn ? 0L : Math.Max(0L, clip.DurationUs - fadeDurationUs);
        long t1Us = isFadeIn ? fadeDurationUs : Math.Max(t0Us + 50_000L, clip.DurationUs);
        double v0 = isFadeIn ? 0.0 : 1.0;
        double v1 = isFadeIn ? 1.0 : 0.0;
        string description = isFadeIn
            ? $"Apply Fade In Transition to '{clip.Name}'"
            : $"Apply Fade Out Transition to '{clip.Name}'";

        // Build chained commands safely: provisionally execute cmd1 so cmd2 captures cmd1's keyframe,
        // then roll back both and execute atomically via CommandHistory as one CompositeCommand.
        List<IUndoableCommand> ops = [];
        try
        {
            AddOrUpdateKeyframeCommand cmd1 = new(
                Project,
                clip,
                "transform.opacity",
                t0Us,
                AnimationValue.FromFloat(v0),
                InterpolationMode.CubicBezier,
                EasingDefinition.EaseInOut);
            cmd1.Execute();
            ops.Add(cmd1);

            AddOrUpdateKeyframeCommand cmd2 = new(
                Project,
                clip,
                "transform.opacity",
                t1Us,
                AnimationValue.FromFloat(v1),
                InterpolationMode.CubicBezier,
                isFadeIn ? EasingDefinition.EaseInOut : EasingDefinition.EaseOut);
            cmd2.Execute();
            ops.Add(cmd2);
        }
        finally
        {
            for (int i = ops.Count - 1; i >= 0; i--)
            {
                ops[i].Undo();
            }
        }

        CommandHistory.Execute(new CompositeCommand(description, ops));
        OnProjectMutated();
        Inspector.Animation.SelectProperty("transform.opacity");
        _toastService.ShowSuccess(
            isFadeIn ? "Fade In Applied" : "Fade Out Applied",
            $"Added opacity fade keyframes to '{clip.Name}'.");
    }

    [RelayCommand]
    public void ApplyPreset(CreatorPreset? preset)
    {
        if (preset is null)
        {
            return;
        }

        HashSet<string> beforeClipIds = Project.Tracks.SelectMany(t => t.Clips).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        IUndoableCommand cmd = CreatorPresetLibrary.BuildApplyCommand(Project, preset, PlayheadUs);
        CommandHistory.Execute(cmd);
        OnProjectMutated();

        Clip? added = Project.Tracks.SelectMany(t => t.Clips).FirstOrDefault(c => !beforeClipIds.Contains(c.Id));
        if (added is not null)
        {
            Timeline.SelectClip(added.Id);
        }

        _toastService.ShowSuccess("Preset Applied", preset.Name);
    }

    [RelayCommand]
    public void SaveSelectedClipAsPreset()
    {
        Clip? clip = Inspector.SelectedClip;
        if (clip is null || clip.Type is not (TrackType.Visualizer or TrackType.Effect or TrackType.Text))
        {
            _toastService.ShowInfo("Select a Clip", "Select a Visualizer, Effect, or Text clip to save as a reusable preset.");
            return;
        }

        CreatorPreset saved = CreatorPresetLibrary.SaveClipAsPreset(clip, $"{clip.Name} Preset");
        Presets.Add(saved);
        _allPresetItems.Add(PresetLibraryItemViewModel.FromPreset(
            saved,
            isFavorite: false,
            onApply: item => ApplyPreset(item.Preset),
            onDelete: item => DeletePreset(item.Preset),
            onFavoriteToggled: OnPresetFavoriteToggled));
        ApplyPresetFilters();
        _toastService.ShowSuccess("Preset Saved", $"Saved '{saved.Name}' to your Presets library.");
    }

    [RelayCommand]
    public void DeletePreset(CreatorPreset? preset)
    {
        if (preset is null || preset.IsBuiltIn)
        {
            return;
        }

        if (CreatorPresetLibrary.DeleteCustomPreset(preset.Id))
        {
            Presets.Remove(preset);
            _allPresetItems.RemoveAll(p => string.Equals(p.Id, preset.Id, StringComparison.Ordinal));
            if (_favoritePresetIds.Remove(preset.Id))
            {
                CreatorPresetLibrary.SaveFavoriteIds(_favoritePresetIds);
            }

            ApplyPresetFilters();
            _toastService.ShowInfo("Preset Deleted", $"Removed '{preset.Name}'.");
        }
    }

    [RelayCommand]
    public async Task OpenAiAssistantAsync()
    {
        AiAudioProfile profile = LocalAiAssistant.BuildLocalProfile(
            Project,
            Timeline.BeatTimestampsUs,
            Timeline.BassEnergy,
            Timeline.MidEnergy,
            Timeline.TrebleEnergy);
        AiAssistantDialogViewModel vm = new(Project, profile);
        bool approved = await _dialogService.ShowAiAssistantDialogAsync(vm);
        if (!approved || !vm.IsApproved || vm.SelectedProposal is null)
        {
            return;
        }

        IUndoableCommand? cmd = LocalAiAssistant.BuildApprovedCommand(Project, vm.SelectedProposal, PlayheadUs);
        if (cmd is null)
        {
            _toastService.ShowError("AI Proposal Rejected", "Schema validation failed; project was not modified.");
            return;
        }

        HashSet<string> beforeClipIds = Project.Tracks.SelectMany(t => t.Clips).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        CommandHistory.Execute(cmd);
        OnProjectMutated();

        Clip? added = Project.Tracks.OrderByDescending(t => t.ZOrder)
            .SelectMany(t => t.Clips)
            .FirstOrDefault(c => !beforeClipIds.Contains(c.Id) && c.Type is TrackType.Visualizer or TrackType.Text or TrackType.Image or TrackType.Video);
        if (added is not null)
        {
            Timeline.SelectClip(added.Id);
        }

        _toastService.ShowSuccess("AI Proposal Applied", $"{vm.SelectedProposal.Title} (Ctrl+Z to undo).");
    }

    [RelayCommand]
    public async Task OpenLyricsEditorAsync()
    {
        Track? existingLyricsTrack = Project.Tracks.FirstOrDefault(t =>
            t.Type == TrackType.Text && t.Name.Contains("Lyrics", StringComparison.OrdinalIgnoreCase));
        List<LyricCue> existingCues = existingLyricsTrack is null
            ? []
            : existingLyricsTrack.Clips
                .Where(c => c.Text is not null && !string.IsNullOrWhiteSpace(c.Text.Content))
                .OrderBy(c => c.StartUs)
                .Select(c => new LyricCue(c.StartUs, c.EndUs, c.Text!.Content))
                .ToList();

        LyricsEditorDialogViewModel vm = new(existingCues, () => PlayheadUs, _filePicker, existingLyricsTrack?.Name ?? "Lyrics");
        bool confirmed = await _dialogService.ShowLyricsEditorDialogAsync(vm);
        if (!confirmed || !vm.IsConfirmed)
        {
            return;
        }

        IReadOnlyList<LyricCue> cues = vm.BuildResultCues();
        if (cues.Count == 0)
        {
            return;
        }

        IUndoableCommand? cmd = LyricsTimelineImporter.BuildImportCommand(Project, cues, vm.TrackName);
        if (cmd is null) return;
        CommandHistory.Execute(cmd);
        OnProjectMutated();
        _toastService.ShowSuccess("Lyrics Applied", $"Applied {cues.Count} timed lyric cues.");
    }

    [RelayCommand]
    public async Task ImportExternalProjectAsync()
    {
        string? file = _filePicker.PickFile(
            "Import VIZ or After Effects (.viz, .aep, .aepx)",
            "Visualizer / AE Projects (*.viz;*.aep;*.aepx)|*.viz;*.aep;*.aepx|All Files (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            return;
        }

        await ImportExternalProjectFileAsync(file);
    }

    public async Task ImportExternalProjectFileAsync(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            return;
        }

        string extractDir = Path.Combine(ProjectDirectory, "Assets");
        ExternalConversionResult result = ExternalProjectConverter.ConvertFile(file, extractAssetsDirectory: extractDir);
        if (!result.Success)
        {
            await _dialogService.ShowMessageAsync($"Import {result.SourceFormat}", result.ErrorMessage ?? "Could not convert file.");
            return;
        }

        IUndoableCommand? mergeCmd = ExternalProjectConverter.BuildMergeTracksCommand(Project, result);
        if (mergeCmd is null)
        {
            await _dialogService.ShowMessageAsync($"Import {result.SourceFormat}", "No convertible tracks found in file.");
            return;
        }

        HashSet<string> beforeClipIds = Project.Tracks.SelectMany(t => t.Clips).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        CommandHistory.Execute(mergeCmd);
        OnProjectMutated();
        Assets.Refresh();

        Clip? added = Project.Tracks.OrderByDescending(t => t.ZOrder)
            .SelectMany(t => t.Clips)
            .FirstOrDefault(c => !beforeClipIds.Contains(c.Id) && c.Type is TrackType.Visualizer or TrackType.Text or TrackType.Image);
        if (added is not null)
        {
            Timeline.SelectClip(added.Id);
        }

        string summary = $"{result.ConvertedItems.Count} item(s) imported" +
                         (result.Warnings.Count > 0 ? $" — {result.Warnings[0]}" : string.Empty);
        _toastService.ShowSuccess($"Imported {result.SourceFormat}", summary);
    }

    [RelayCommand]
    public void RevealProjectFolder()
    {
        _filePicker.RevealInExplorer(ProjectDirectory);
    }

    [RelayCommand]
    public async Task OpenSettingsAsync()
    {
        if (_openSettingsAction is not null)
        {
            await _openSettingsAction();
            RefreshHardwareInfo();
            OnPropertyChanged(nameof(IsDarkTheme));
        }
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
        if (!IsFfmpegAvailable && ProbedEncoders.Count == 0)
        {
            RefreshHardwareInfo();
        }

        using ExportDialogViewModel exportVm = new(
            Project,
            ProjectDirectory,
            _engineBridge,
            _filePicker,
            relinkMissingAction: () => Assets.RelinkFirstMissingCommand.ExecuteAsync(null),
            isFfmpegValid: IsFfmpegAvailable,
            probedEncoders: ProbedEncoders,
            switchCanvasPresetAction: preset =>
            {
                Inspector.SelectedCanvasPreset = preset;
                OnProjectMutated();
            });

        // Ensure Export evaluates the unmodified project audio mix (never attenuated by preview monitor volume/mute).
        bool restoreMonitorGain = IsMasterMuted || Math.Abs(EffectiveMasterVolume - 1.0) > 1e-4;
        if (restoreMonitorGain)
        {
            ProjectRevision++;
            PushSnapshotToEngine(ignoreMonitorGain: true);
        }

        try
        {
            await _dialogService.ShowExportDialogAsync(exportVm);
        }
        finally
        {
            if (restoreMonitorGain)
            {
                ProjectRevision++;
                PushSnapshotToEngine();
            }
        }
    }

    private Transform2D? _liveDragOriginTransform;
    private ClipAnimation? _liveDragOriginAnimation;
    private Clip? _liveDragOriginClip;
    private string? _copiedStyleJson;

    /// <summary>
    /// Precision arrow-key nudge for the currently selected visual clip (Shift = 5x step).
    /// Evaluates v2 animation tracks so nudging never snaps back to stale static coordinates.
    /// </summary>
    public bool NudgeSelectedClip(double dx, double dy)
    {
        Clip? clip = Inspector.SelectedClip;
        Track? track = Inspector.SelectedTrack;
        if (clip is null || !Inspector.HasTransformSection || (track?.IsLocked ?? false))
        {
            return false;
        }

        AnimationEvaluationContext evalCtx = new(PlayheadUs, clip.StartUs, clip.DurationUs);
        AnimationValue posVal = AnimationEvaluator.EvaluateClipProperty(clip, "transform.position", evalCtx);
        AnimationValue scaleVal = AnimationEvaluator.EvaluateClipProperty(clip, "transform.scale", evalCtx);
        AnimationValue rotVal = AnimationEvaluator.EvaluateClipProperty(clip, "transform.rotation", evalCtx);

        double curX = posVal.X ?? 0.5;
        double curY = posVal.Y ?? 0.5;
        double curSx = scaleVal.X ?? 1.0;
        double curSy = scaleVal.Y ?? curSx;
        double curRot = rotVal.FloatValue ?? 0.0;

        Inspector.CommitPreviewOverlayTransform(
            Math.Clamp(curX + dx, -1.0, 2.0),
            Math.Clamp(curY + dy, -1.0, 2.0),
            curSx,
            curRot,
            curSy);
        SyncPreviewOverlayFromSelection();
        return true;
    }

    [RelayCommand]
    public void CopySelectedClipStyle()
    {
        Clip? clip = Inspector.SelectedClip;
        if (clip is null)
        {
            return;
        }

        _copiedStyleJson = System.Text.Json.JsonSerializer.Serialize(clip, ProjectSerializer.Options);
        HasCopiedStyle = true;
        _toastService.ShowInfo("Style Copied", $"Copied style from '{clip.Name}'.");
    }

    [RelayCommand]
    public void PasteClipStyle()
    {
        Clip? target = Inspector.SelectedClip;
        Track? track = Inspector.SelectedTrack;
        if (target is null || string.IsNullOrWhiteSpace(_copiedStyleJson) || (track?.IsLocked ?? false))
        {
            return;
        }

        Clip? source = System.Text.Json.JsonSerializer.Deserialize<Clip>(_copiedStyleJson, ProjectSerializer.Options);
        if (source is null)
        {
            return;
        }

        CommandHistory.Execute(new UpdateClipPropertiesCommand(
            Project,
            target,
            $"Paste Style to '{target.Name}'",
            c =>
            {
                if (source.Transform is not null && Inspector.HasTransformSection)
                {
                    c.Transform = source.Transform;
                }

                if (source.FitMode is not null && Inspector.HasCropSection)
                {
                    c.FitMode = source.FitMode;
                }

                if (source.Crop is not null && Inspector.HasCropSection)
                {
                    c.Crop = source.Crop;
                }

                if (source.ImageFilter is not null && Inspector.HasCropSection)
                {
                    c.ImageFilter = source.ImageFilter;
                }

                if (c.Type == TrackType.Visualizer && source.Visualizer is not null)
                {
                    c.Visualizer = source.Visualizer;
                }

                if (c.Type == TrackType.Effect && source.Effect is not null && c.Effect?.Kind == source.Effect.Kind)
                {
                    c.Effect = source.Effect;
                }

                if (c.Type == TrackType.Text && source.Text is not null)
                {
                    string keepContent = c.Text?.Content ?? source.Text.Content;
                    source.Text.Content = keepContent;
                    c.Text = source.Text;
                }
            }));

        OnProjectMutated();
        _toastService.ShowSuccess("Style Pasted", $"Applied style to '{target.Name}'.");
    }

    /// <summary>
    /// Direct click-to-select on Preview stage (evaluates v2 keyframes, ScaleX/ScaleY, and Rotation).
    /// </summary>
    public void SelectVisualClipAtNormalizedPoint(double nx, double ny)
    {
        long tUs = PlayheadUs;
        double canvasW = Math.Max(1.0, Project.Canvas.Width);
        double canvasH = Math.Max(1.0, Project.Canvas.Height);

        foreach (Track track in Project.Tracks.OrderByDescending(t => t.ZOrder))
        {
            if (!track.IsVisible || track.IsLocked) continue;
            if (track.Type is not (TrackType.Image or TrackType.Gif or TrackType.Video or TrackType.Visualizer or TrackType.Text))
                continue;

            foreach (Clip clip in track.Clips)
            {
                if (!clip.Enabled || tUs < clip.StartUs || tUs >= clip.EndUs) continue;

                AnimationEvaluationContext evalCtx = new(tUs, clip.StartUs, clip.DurationUs);
                AnimationValue posVal = AnimationEvaluator.EvaluateClipProperty(clip, "transform.position", evalCtx);
                AnimationValue scaleVal = AnimationEvaluator.EvaluateClipProperty(clip, "transform.scale", evalCtx);
                AnimationValue rotVal = AnimationEvaluator.EvaluateClipProperty(clip, "transform.rotation", evalCtx);

                double cx = posVal.X ?? 0.5;
                double cy = posVal.Y ?? 0.5;
                double scaleX = Math.Clamp(scaleVal.X ?? 1.0, 0.05, 5.0);
                double scaleY = Math.Clamp(scaleVal.Y ?? scaleX, 0.05, 5.0);
                double rotRad = (rotVal.FloatValue ?? 0.0) * (Math.PI / 180.0);

                (double bw, double bh) = clip.Type switch
                {
                    TrackType.Image or TrackType.Gif or TrackType.Video => (0.92, 0.92),
                    TrackType.Text => (0.55, 0.16),
                    _ => (0.55, 0.55)
                };

                // Transform click delta into clip-local pixel space to honor Rotation + Aspect Ratio
                double dxPx = (nx - cx) * canvasW;
                double dyPx = (ny - cy) * canvasH;
                double cos = Math.Cos(rotRad);
                double sin = Math.Sin(rotRad);
                double localXPx = (dxPx * cos) + (dyPx * sin);
                double localYPx = (-dxPx * sin) + (dyPx * cos);

                double halfWPx = Math.Max(10.0, bw * scaleX * canvasW * 0.5);
                double halfHPx = Math.Max(10.0, bh * scaleY * canvasH * 0.5);
                if (Math.Abs(localXPx) <= halfWPx && Math.Abs(localYPx) <= halfHPx)
                {
                    Timeline.SelectClip(clip.Id);
                    return;
                }
            }
        }

        Timeline.SelectClip(null);
    }

    public void PreviewTransformSlidersLive()
    {
        Clip? clip = Inspector.SelectedClip;
        if (clip is null || !Inspector.HasTransformSection) return;

        EnsureLiveDragOriginCaptured(clip);
        clip.Transform ??= new Transform2D();
        long localUs = Math.Max(0, PlayheadUs - clip.StartUs);
        double x = Math.Clamp(Inspector.PosX, -1.0, 2.0);
        double y = Math.Clamp(Inspector.PosY, -1.0, 2.0);
        double sx = Math.Clamp(Inspector.ScaleXPercent / 100.0, 0.05, 5.0);
        double sy = Inspector.LinkScaleXY ? sx : Math.Clamp(Inspector.ScaleYPercent / 100.0, 0.05, 5.0);
        double rot = Math.Clamp(Inspector.RotationDegrees, -3600.0, 3600.0);
        double o = Math.Clamp(Inspector.OpacityPercent / 100.0, 0.0, 1.0);
        double ax = Math.Clamp(Inspector.AnchorX, 0.0, 1.0);
        double ay = Math.Clamp(Inspector.AnchorY, 0.0, 1.0);
        double skX = Math.Clamp(Inspector.SkewXDegrees, -60.0, 60.0);
        double skY = Math.Clamp(Inspector.SkewYDegrees, -60.0, 60.0);

        if (clip.Transform.X.Keyframes.Count > 0) clip.Transform.X.UpsertKeyframe(localUs, x, Inspector.SelectedKeyframeEasing);
        else clip.Transform.X.Value = x;
        if (clip.Transform.Y.Keyframes.Count > 0) clip.Transform.Y.UpsertKeyframe(localUs, y, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Y.Value = y;
        if (clip.Transform.Scale.Keyframes.Count > 0) clip.Transform.Scale.UpsertKeyframe(localUs, sx, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Scale.Value = sx;
        if (Math.Abs(sx - sy) > 1e-4 || clip.Transform.ScaleY is not null)
        {
            clip.Transform.ScaleY ??= ModulatedFloat.From(sy);
            if (clip.Transform.ScaleY.Keyframes.Count > 0) clip.Transform.ScaleY.UpsertKeyframe(localUs, sy, Inspector.SelectedKeyframeEasing);
            else clip.Transform.ScaleY.Value = sy;
        }

        if (clip.Transform.Rotation.Keyframes.Count > 0) clip.Transform.Rotation.UpsertKeyframe(localUs, rot, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Rotation.Value = rot;
        if (clip.Transform.Opacity.Keyframes.Count > 0) clip.Transform.Opacity.UpsertKeyframe(localUs, o, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Opacity.Value = o;
        clip.Transform.AnchorX = ax;
        clip.Transform.AnchorY = ay;
        clip.Transform.SkewX = skX;
        clip.Transform.SkewY = skY;

        if (clip.Animation is { Tracks.Count: > 0 } anim)
        {
            if (anim.GetTrack("transform.position") is { } posTrack)
                posTrack.UpsertKeyframe(localUs, AnimationValue.FromVector2(x, y));
            if (anim.GetTrack("transform.scale") is { } scaleTrack)
                scaleTrack.UpsertKeyframe(localUs, AnimationValue.FromVector2(sx, sy));
            if (anim.GetTrack("transform.rotation") is { } rotTrack)
                rotTrack.UpsertKeyframe(localUs, AnimationValue.FromFloat(rot));
            if (anim.GetTrack("transform.opacity") is { } opTrack)
                opTrack.UpsertKeyframe(localUs, AnimationValue.FromFloat(o));
            if (anim.GetTrack("transform.anchor") is { } anchorTrack)
                anchorTrack.UpsertKeyframe(localUs, AnimationValue.FromVector2(ax, ay));
            if (anim.GetTrack("transform.skew") is { } skewTrack)
                skewTrack.UpsertKeyframe(localUs, AnimationValue.FromVector2(skX, skY));
        }

        OverlayX = x;
        OverlayY = y;
        OverlayScale = sx;
        OverlayScaleY = sy;
        OverlayRotationDeg = rot;
        ProjectRevision++;
        PushSnapshotToEngine();
    }

    public void CommitTransformFromInspector()
    {
        RestoreLiveDragOrigin();
        Inspector.CommitTransform();
        SyncPreviewOverlayFromSelection();
    }

    private void EnsureLiveDragOriginCaptured(Clip clip)
    {
        if (!ReferenceEquals(_liveDragOriginClip, clip))
        {
            _liveDragOriginClip = clip;
            clip.Transform ??= new Transform2D();
            _liveDragOriginTransform = new Transform2D
            {
                X = clip.Transform.X.Clone(),
                Y = clip.Transform.Y.Clone(),
                Scale = clip.Transform.Scale.Clone(),
                ScaleY = clip.Transform.ScaleY?.Clone(),
                Rotation = clip.Transform.Rotation.Clone(),
                Opacity = clip.Transform.Opacity.Clone(),
                AnchorX = clip.Transform.AnchorX,
                AnchorY = clip.Transform.AnchorY,
                SkewX = clip.Transform.SkewX,
                SkewY = clip.Transform.SkewY
            };
            _liveDragOriginAnimation = clip.Animation?.Clone();
        }
    }

    private void RestoreLiveDragOrigin()
    {
        if (_liveDragOriginClip is not null && _liveDragOriginTransform is not null)
        {
            _liveDragOriginClip.Transform = _liveDragOriginTransform;
            _liveDragOriginClip.Animation = _liveDragOriginAnimation;
            _liveDragOriginClip = null;
            _liveDragOriginTransform = null;
            _liveDragOriginAnimation = null;
        }
    }

    public void PreviewOverlayTransformLive(double normalizedX, double normalizedY, double normalizedScale) =>
        PreviewOverlayTransform(normalizedX, normalizedY, normalizedScale, OverlayRotationDeg, OverlayScaleY);

    public void PreviewOverlayTransform(double normalizedX, double normalizedY, double normalizedScale, double rotationDeg, double? normalizedScaleY = null)
    {
        Clip? clip = Inspector.SelectedClip;
        if (clip is null) return;

        EnsureLiveDragOriginCaptured(clip);
        clip.Transform ??= new Transform2D();
        long localUs = Math.Max(0, PlayheadUs - clip.StartUs);
        double x = Math.Clamp(normalizedX, -1.0, 2.0);
        double y = Math.Clamp(normalizedY, -1.0, 2.0);
        double sx = Math.Clamp(normalizedScale, 0.05, 5.0);
        double sy = normalizedScaleY.HasValue
            ? Math.Clamp(normalizedScaleY.Value, 0.05, 5.0)
            : (Inspector.LinkScaleXY ? sx : Math.Clamp(Inspector.ScaleYPercent / 100.0, 0.05, 5.0));
        double rot = Math.Clamp(rotationDeg, -3600.0, 3600.0);

        if (clip.Transform.X.Keyframes.Count > 0) clip.Transform.X.UpsertKeyframe(localUs, x, Inspector.SelectedKeyframeEasing);
        else clip.Transform.X.Value = x;
        if (clip.Transform.Y.Keyframes.Count > 0) clip.Transform.Y.UpsertKeyframe(localUs, y, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Y.Value = y;
        if (clip.Transform.Scale.Keyframes.Count > 0) clip.Transform.Scale.UpsertKeyframe(localUs, sx, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Scale.Value = sx;
        if (Math.Abs(sx - sy) > 1e-4 || clip.Transform.ScaleY is not null)
        {
            clip.Transform.ScaleY ??= ModulatedFloat.From(sy);
            if (clip.Transform.ScaleY.Keyframes.Count > 0) clip.Transform.ScaleY.UpsertKeyframe(localUs, sy, Inspector.SelectedKeyframeEasing);
            else clip.Transform.ScaleY.Value = sy;
        }
        if (clip.Transform.Rotation.Keyframes.Count > 0) clip.Transform.Rotation.UpsertKeyframe(localUs, rot, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Rotation.Value = rot;

        if (clip.Animation is { Tracks.Count: > 0 } anim)
        {
            if (anim.GetTrack("transform.position") is { } posTrack)
            {
                posTrack.UpsertKeyframe(localUs, AnimationValue.FromVector2(x, y));
            }

            if (anim.GetTrack("transform.scale") is { } scaleTrack)
            {
                scaleTrack.UpsertKeyframe(localUs, AnimationValue.FromVector2(sx, sy));
            }

            if (anim.GetTrack("transform.rotation") is { } rotTrack)
            {
                rotTrack.UpsertKeyframe(localUs, AnimationValue.FromFloat(rot));
            }
        }

        OverlayX = x;
        OverlayY = y;
        OverlayScale = sx;
        OverlayScaleY = sy;
        OverlayRotationDeg = rot;
        ProjectRevision++;
        PushSnapshotToEngine();
    }

    public void CommitPreviewOverlayTransform(double normalizedX, double normalizedY, double normalizedScale)
    {
        RestoreLiveDragOrigin();
        Inspector.CommitPreviewOverlayTransform(normalizedX, normalizedY, normalizedScale);
        SyncPreviewOverlayFromSelection();
    }

    public void CommitOverlayTransform(double normalizedX, double normalizedY, double normalizedScale, double rotationDeg, double? normalizedScaleY = null)
    {
        RestoreLiveDragOrigin();
        Inspector.CommitPreviewOverlayTransform(normalizedX, normalizedY, normalizedScale, rotationDeg, normalizedScaleY);
        SyncPreviewOverlayFromSelection();
    }

    partial void OnSelectedAdapterPreferenceChanged(string value)
    {
        if (_engineBridge is null || !_engineBridge.IsInitialized) return;
        WsAdapterMode mode = value switch
        {
            "DiscreteGpu" => WsAdapterMode.DiscreteGpu,
            "IntegratedGpu" => WsAdapterMode.IntegratedGpu,
            "SoftwareWarp" => WsAdapterMode.WarpSoftware,
            _ => WsAdapterMode.Auto
        };

        TryEngineCall(() => _engineBridge.SetAdapterPreference(mode));
        RefreshHardwareInfo();
        PreviewInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshHardwareInfo()
    {
        if (_engineBridge is null || !_engineBridge.IsInitialized)
        {
            return;
        }

        TryEngineCall(() =>
        {
            if (_engineBridge.ListAdapters(out IReadOnlyList<GpuAdapterDto> adapters) == WsStatus.Ok && adapters.Count > 0)
            {
                GpuAdapterDto primary = adapters[0];
                ActiveAdapterName = primary.AdapterName;
                ActiveAdapterDetails = $"{primary.DeviceType} - {primary.Backend}";
                IsGpuBackend = !primary.IsSoftwareFallback;
                RenderBackendLabel = IsGpuBackend ? $"DX12: {primary.AdapterName}" : "CPU Fallback: WARP";
            }

            if (_engineBridge.ProbeEncoders(out EncoderProbeReportDto? report) == WsStatus.Ok && report is not null)
            {
                ProbedEncoders = report.Encoders;
                IsFfmpegAvailable = !string.IsNullOrWhiteSpace(report.FfmpegVersion);
                FfmpegVersionLabel = IsFfmpegAvailable ? $"FFmpeg {report.FfmpegVersion}" : "Not Found";
            }
        });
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

    public void PushSnapshotToEngine(bool ignoreMonitorGain = false)
    {
        if (_engineBridge is null || !_engineBridge.IsInitialized)
        {
            return;
        }

        string json = BuildEngineSnapshotJson(ignoreMonitorGain);
        WsStatus status = _engineBridge.ApplyProjectSnapshot(ProjectRevision, json, ProjectDirectory);
        if (status != WsStatus.Ok)
        {
            string err = _engineBridge.GetLastError();
            StatusMessage = $"Engine snapshot error ({status}): {err}";
            _toastService.ShowError("Preview Sync Error", string.IsNullOrWhiteSpace(err) ? status.ToString() : err);
            return;
        }

        PreviewInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public string BuildEngineSnapshotJson(bool ignoreMonitorGain = false)
    {
        string json = ProjectSerializer.Serialize(Project);
        double gain = EffectiveMasterVolume;
        if (ignoreMonitorGain || (!IsMasterMuted && Math.Abs(gain - 1.0) <= 1e-4))
        {
            return json;
        }

        System.Text.Json.Nodes.JsonNode? root = System.Text.Json.Nodes.JsonNode.Parse(json);
        if (root?["tracks"] is not System.Text.Json.Nodes.JsonArray tracks)
        {
            return json;
        }

        foreach (System.Text.Json.Nodes.JsonNode? trackNode in tracks)
        {
            if (trackNode is not System.Text.Json.Nodes.JsonObject trackObj)
            {
                continue;
            }

            string? trackType = trackObj["type"]?.GetValue<string>();
            if (string.Equals(trackType, "Audio", StringComparison.OrdinalIgnoreCase))
            {
                if (IsMasterMuted)
                {
                    trackObj["isMuted"] = true;
                }
                else if (trackObj["clips"] is System.Text.Json.Nodes.JsonArray clips)
                {
                    foreach (System.Text.Json.Nodes.JsonNode? clipNode in clips)
                    {
                        if (clipNode is System.Text.Json.Nodes.JsonObject clipObj)
                        {
                            double origVol = clipObj["volume"]?.GetValue<double>() ?? 1.0;
                            clipObj["volume"] = Math.Clamp(origVol * gain, 0.0, 2.0);
                        }
                    }
                }
            }
            else if (string.Equals(trackType, "Video", StringComparison.OrdinalIgnoreCase) &&
                     trackObj["clips"] is System.Text.Json.Nodes.JsonArray videoClips)
            {
                foreach (System.Text.Json.Nodes.JsonNode? clipNode in videoClips)
                {
                    if (clipNode is System.Text.Json.Nodes.JsonObject clipObj &&
                        clipObj["videoAudio"] is System.Text.Json.Nodes.JsonObject vaObj)
                    {
                        double origVol = vaObj["volume"]?.GetValue<double>() ?? 1.0;
                        vaObj["volume"] = IsMasterMuted ? 0.0 : Math.Clamp(origVol * gain, 0.0, 2.0);
                    }
                }
            }
        }

        return root.ToJsonString(ProjectSerializer.Options);
    }

    private void OnLayoutSyncPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceLayoutViewModel.IsKeyframeTimelineExpanded)
            && ActiveWorkspaceMode != StudioWorkspaceMode.Export)
        {
            ActiveWorkspaceMode = Layout.IsKeyframeTimelineExpanded
                ? StudioWorkspaceMode.Animation
                : StudioWorkspaceMode.Visualizer;
        }
    }

    private void OnTimelineSyncPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TimelineViewModel.PixelsPerSecond) or nameof(TimelineViewModel.ZoomPercent))
        {
            KeyframeTimeline.PixelsPerSecond = Timeline.PixelsPerSecond;
        }
        else if (e.PropertyName == nameof(TimelineViewModel.HorizontalScrollOffset))
        {
            KeyframeTimeline.HorizontalScrollOffset = Timeline.HorizontalScrollOffset;
        }
    }

    private void OnKeyframeTimelineSelectionChanged(IReadOnlyList<WaveStudio.Core.Animation.KeyframeRef> keys)
    {
        Inspector.Animation.SyncSelectionFromTimeline(keys);
    }

    private void OnTimelineSelectionChanged(Track? track, Clip? clip)
    {
        Layers.UpdateEffectTargetHighlights(track, clip?.Effect);
        Layers.SyncSelectedTrackId(track?.Id);
        foreach (TrackRowViewModel row in Tracks)
        {
            row.IsSelected = track is not null && string.Equals(row.Id, track.Id, StringComparison.Ordinal);
        }

        if (track is not null && clip is not null)
        {
            Inspector.SelectClip(track, clip);
            KeyframeTimeline.SelectClip(track, clip);
        }
        else if (track is not null)
        {
            Inspector.SelectTrack(track);
            KeyframeTimeline.SelectClip(track, null);
        }
        else
        {
            Inspector.ShowProjectSettings();
            KeyframeTimeline.SelectClip(null, null);
        }

        SyncPreviewOverlayFromSelection();
    }

    private void SyncPreviewOverlayFromSelection()
    {
        Clip? clip = Inspector.SelectedClip;
        Track? track = Inspector.SelectedTrack;
        bool hasSpatialOverlay = clip is not null &&
                                 clip.Type is TrackType.Image or TrackType.Gif or TrackType.Video or TrackType.Visualizer or TrackType.Text;
        HasOverlaySelection = hasSpatialOverlay;
        if (hasSpatialOverlay && clip is not null)
        {
            WaveStudio.Core.Animation.AnimationEvaluationContext evalCtx = new(
                GlobalTimeUs: PlayheadUs,
                ClipStartUs: clip.StartUs,
                ClipDurationUs: clip.DurationUs);
            WaveStudio.Core.Animation.AnimationValue posVal = WaveStudio.Core.Animation.AnimationEvaluator.EvaluateClipProperty(clip, "transform.position", evalCtx);
            WaveStudio.Core.Animation.AnimationValue scaleVal = WaveStudio.Core.Animation.AnimationEvaluator.EvaluateClipProperty(clip, "transform.scale", evalCtx);
            WaveStudio.Core.Animation.AnimationValue rotVal = WaveStudio.Core.Animation.AnimationEvaluator.EvaluateClipProperty(clip, "transform.rotation", evalCtx);
            OverlaySelectionLabel = clip.Name;
            OverlayX = posVal.X ?? 0.5;
            OverlayY = posVal.Y ?? 0.5;
            OverlayScale = scaleVal.X ?? 1.0;
            OverlayScaleY = scaleVal.Y ?? scaleVal.X ?? 1.0;
            OverlayRotationDeg = rotVal.FloatValue ?? 0.0;
            (OverlayBaseWidth, OverlayBaseHeight) = clip.Type switch
            {
                TrackType.Image or TrackType.Gif or TrackType.Video => (0.92, 0.92),
                TrackType.Text => (0.55, 0.16),
                _ => (0.55, 0.55)
            };
            IsOverlayLocked = track?.IsLocked ?? false;
        }
        else
        {
            OverlayRotationDeg = 0.0;
        }
    }

    private CancellationTokenSource? _fastAutosaveCts;

    private void OnProjectMutated()
    {
        IsDirty = true;
        ProjectRevision++;
        HasNoClips = !Project.Tracks.Any(t => t.Clips.Count > 0);
        DurationUs = Math.Max(Project.ComputeEntireProjectDurationUs(), Math.Max(Project.WorkArea.EndUs, 30_000_000));
        SyncTracksFromProject();
        Assets.Refresh();
        Layers.Refresh();
        Timeline.SyncFromProject();
        Inspector.RefreshFromProject();
        SyncPreviewOverlayFromSelection();
        KeyframeTimeline.RefreshFromModel();
        UpdateDerivedProperties();
        PushSnapshotToEngine();
        ScheduleFastAutosave();
    }

    private void ScheduleFastAutosave()
    {
        CancelFastAutosave();
        if (string.IsNullOrWhiteSpace(ProjectDirectory) || !Directory.Exists(ProjectDirectory)) return;

        CancellationTokenSource cts = new();
        _fastAutosaveCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(3), cts.Token);
                if (!cts.IsCancellationRequested && IsDirty)
                {
                    _projectSaver.SaveAutosave(ProjectDirectory, Project);
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer edit or explicit Save.
            }
        });
    }

    private void CancelFastAutosave()
    {
        if (_fastAutosaveCts is not null)
        {
            _fastAutosaveCts.Cancel();
            _fastAutosaveCts.Dispose();
            _fastAutosaveCts = null;
        }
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
        OnPropertyChanged(nameof(SaveStatusText));
        OnPropertyChanged(nameof(CanvasBadgeText));
        OnPropertyChanged(nameof(IsAspect16x9));
        OnPropertyChanged(nameof(IsAspect9x16));
        OnPropertyChanged(nameof(IsAspect1x1));
        OnPropertyChanged(nameof(TimecodeDisplay));
    }

    private void SyncTracksFromProject()
    {
        string? selectedTrackId = Inspector.SelectedTrack?.Id ?? SelectedTrack?.Id;
        Tracks.Clear();
        int trackNumber = 1;
        foreach (Track track in Project.Tracks.OrderByDescending(t => t.ZOrder))
        {
            Tracks.Add(new TrackRowViewModel(track)
            {
                TrackNumber = trackNumber++,
                IsSelected = selectedTrackId is not null && string.Equals(track.Id, selectedTrackId, StringComparison.Ordinal)
            });
        }
    }

    private void RefreshCapabilitiesLabel()
    {
        HasNoClips = !Project.Tracks.Any(t => t.Clips.Count > 0);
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
            RenderBackendLabel = gpu ? "DX12 GPU Ready" : "Studio Preview";
        }

        TryEngineCall(() =>
        {
            if (_engineBridge.ListAdapters(out IReadOnlyList<GpuAdapterDto> adapters) == WsStatus.Ok && adapters.Count > 0)
            {
                GpuAdapterDto primary = adapters[0];
                ActiveAdapterName = primary.AdapterName;
                ActiveAdapterDetails = $"{primary.DeviceType} - {primary.Backend}";
                IsGpuBackend = !primary.IsSoftwareFallback;
                RenderBackendLabel = IsGpuBackend ? $"DX12: {primary.AdapterName}" : "CPU Fallback: WARP";
            }
        });
    }

    public void Dispose()
    {
        CancelFastAutosave();
        if (IsPlaying)
        {
            TryEngineCall(() => _engineBridge?.Stop());
            IsPlaying = false;
        }

        Timeline.PropertyChanged -= OnTimelineSyncPropertyChanged;
        Layout.PropertyChanged -= OnLayoutSyncPropertyChanged;
        KeyframeTimeline.SelectionChanged -= OnKeyframeTimelineSelectionChanged;
        CommandHistory.StateChanged -= OnCommandHistoryStateChanged;
    }
}
