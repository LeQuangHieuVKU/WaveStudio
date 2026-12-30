using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Ai;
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
    private bool _isVisible;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private bool _isLocked;

    [ObservableProperty]
    private bool _isTargetedBySelectedEffect;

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
        Inspector.BindProject(Project, CommandHistory, OnProjectMutated, SeekTo);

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
        Timeline.PropertyChanged += OnTimelineSyncPropertyChanged;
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

    private void ReloadPresets()
    {
        Presets.Clear();
        foreach (CreatorPreset p in CreatorPresetLibrary.LoadAll())
        {
            Presets.Add(p);
        }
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

        await _dialogService.ShowExportDialogAsync(exportVm);
    }

    private Transform2D? _liveDragOriginTransform;
    private Clip? _liveDragOriginClip;
    private string? _copiedStyleJson;

    /// <summary>
    /// Precision arrow-key nudge for the currently selected visual clip (Shift = 5x step).
    /// </summary>
    public bool NudgeSelectedClip(double dx, double dy)
    {
        Clip? clip = Inspector.SelectedClip;
        Track? track = Inspector.SelectedTrack;
        if (clip is null || !Inspector.HasTransformSection || (track?.IsLocked ?? false))
        {
            return false;
        }

        long localUs = Math.Max(0, PlayheadUs - clip.StartUs);
        double curX = clip.Transform?.X.EvaluateAt(localUs) ?? 0.5;
        double curY = clip.Transform?.Y.EvaluateAt(localUs) ?? 0.5;
        double curScale = clip.Transform?.Scale.EvaluateAt(localUs) ?? 1.0;

        Inspector.CommitPreviewOverlayTransform(
            Math.Clamp(curX + dx, 0.0, 1.0),
            Math.Clamp(curY + dy, 0.0, 1.0),
            curScale);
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
    /// Live 60 FPS GPU preview while dragging/resizing a layer on PreviewOverlayCanvas,
    /// preserving exact pre-drag Transform so Commit records a clean single Undo step.
    /// </summary>
    public void SelectVisualClipAtNormalizedPoint(double nx, double ny)
    {
        long tUs = PlayheadUs;
        foreach (Track track in Project.Tracks.OrderByDescending(t => t.ZOrder))
        {
            if (!track.IsVisible || track.IsLocked) continue;
            if (track.Type is not (TrackType.Image or TrackType.Gif or TrackType.Video or TrackType.Visualizer or TrackType.Text))
                continue;

            foreach (Clip clip in track.Clips)
            {
                if (!clip.Enabled || tUs < clip.StartUs || tUs >= clip.EndUs) continue;
                long localUs = Math.Max(0, tUs - clip.StartUs);
                double cx = clip.Transform?.X.EvaluateAt(localUs) ?? 0.5;
                double cy = clip.Transform?.Y.EvaluateAt(localUs) ?? 0.5;
                double scale = Math.Clamp(clip.Transform?.Scale.EvaluateAt(localUs) ?? 1.0, 0.05, 5.0);
                (double bw, double bh) = clip.Type switch
                {
                    TrackType.Image or TrackType.Gif or TrackType.Video => (0.92, 0.92),
                    TrackType.Text => (0.55, 0.16),
                    _ => (0.55, 0.55)
                };
                double halfW = Math.Max(0.04, bw * scale * 0.5);
                double halfH = Math.Max(0.04, bh * scale * 0.5);
                if (Math.Abs(nx - cx) <= halfW && Math.Abs(ny - cy) <= halfH)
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
        double x = Math.Clamp(Inspector.PosX, 0.0, 1.0);
        double y = Math.Clamp(Inspector.PosY, 0.0, 1.0);
        double s = Math.Clamp(Inspector.ScalePercent / 100.0, 0.05, 5.0);
        double o = Math.Clamp(Inspector.OpacityPercent / 100.0, 0.0, 1.0);

        if (clip.Transform.X.Keyframes.Count > 0) clip.Transform.X.UpsertKeyframe(localUs, x, Inspector.SelectedKeyframeEasing);
        else clip.Transform.X.Value = x;
        if (clip.Transform.Y.Keyframes.Count > 0) clip.Transform.Y.UpsertKeyframe(localUs, y, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Y.Value = y;
        if (clip.Transform.Scale.Keyframes.Count > 0) clip.Transform.Scale.UpsertKeyframe(localUs, s, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Scale.Value = s;
        if (clip.Transform.Opacity.Keyframes.Count > 0) clip.Transform.Opacity.UpsertKeyframe(localUs, o, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Opacity.Value = o;

        OverlayX = x;
        OverlayY = y;
        OverlayScale = s;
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
                Opacity = clip.Transform.Opacity.Clone()
            };
        }
    }

    private void RestoreLiveDragOrigin()
    {
        if (_liveDragOriginClip is not null && _liveDragOriginTransform is not null)
        {
            _liveDragOriginClip.Transform = _liveDragOriginTransform;
            _liveDragOriginClip = null;
            _liveDragOriginTransform = null;
        }
    }

    public void PreviewOverlayTransformLive(double normalizedX, double normalizedY, double normalizedScale)
    {
        Clip? clip = Inspector.SelectedClip;
        if (clip is null) return;

        EnsureLiveDragOriginCaptured(clip);
        clip.Transform ??= new Transform2D();
        long localUs = Math.Max(0, PlayheadUs - clip.StartUs);
        double x = Math.Clamp(normalizedX, 0.0, 1.0);
        double y = Math.Clamp(normalizedY, 0.0, 1.0);
        double s = Math.Clamp(normalizedScale, 0.05, 5.0);

        if (clip.Transform.X.Keyframes.Count > 0) clip.Transform.X.UpsertKeyframe(localUs, x, Inspector.SelectedKeyframeEasing);
        else clip.Transform.X.Value = x;
        if (clip.Transform.Y.Keyframes.Count > 0) clip.Transform.Y.UpsertKeyframe(localUs, y, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Y.Value = y;
        if (clip.Transform.Scale.Keyframes.Count > 0) clip.Transform.Scale.UpsertKeyframe(localUs, s, Inspector.SelectedKeyframeEasing);
        else clip.Transform.Scale.Value = s;

        ProjectRevision++;
        PushSnapshotToEngine();
    }

    public void CommitPreviewOverlayTransform(double normalizedX, double normalizedY, double normalizedScale)
    {
        RestoreLiveDragOrigin();
        Inspector.CommitPreviewOverlayTransform(normalizedX, normalizedY, normalizedScale);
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

    public void PushSnapshotToEngine()
    {
        if (_engineBridge is null || !_engineBridge.IsInitialized)
        {
            return;
        }

        string json = ProjectSerializer.Serialize(Project);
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
            OverlaySelectionLabel = clip.Name;
            OverlayX = posVal.X ?? 0.5;
            OverlayY = posVal.Y ?? 0.5;
            OverlayScale = scaleVal.X ?? 1.0;
            (OverlayBaseWidth, OverlayBaseHeight) = clip.Type switch
            {
                TrackType.Image or TrackType.Gif or TrackType.Video => (0.92, 0.92),
                TrackType.Text => (0.55, 0.16),
                _ => (0.55, 0.55)
            };
            IsOverlayLocked = track?.IsLocked ?? false;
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
        KeyframeTimeline.SelectionChanged -= OnKeyframeTimelineSelectionChanged;
        CommandHistory.StateChanged -= OnCommandHistoryStateChanged;
    }
}
