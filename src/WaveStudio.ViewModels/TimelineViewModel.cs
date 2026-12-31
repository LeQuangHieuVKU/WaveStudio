using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using WaveStudio.Core.Timeline;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.ViewModels;

public sealed partial class TimelineViewModel : ObservableObject
{
    public const double BasePixelsPerSecond = 50.0;
    public const double MinZoomPercent = 10.0;
    public const double MaxZoomPercent = 1000.0;
    public const double DefaultSnapPixels = 10.0;

    private readonly Project _project;
    private readonly string _projectDir;
    private readonly CommandHistory _commandHistory;
    private readonly IToastService _toastService;
    private readonly IEngineBridge? _engineBridge;
    private readonly Action _onProjectMutated;
    private readonly Action<Track?, Clip?> _onSelectionChanged;

    public TimelineViewModel(
        Project project,
        string projectDir,
        CommandHistory commandHistory,
        IToastService toastService,
        Action onProjectMutated,
        Action<Track?, Clip?> onSelectionChanged,
        IEngineBridge? engineBridge = null)
    {
        _project = project;
        _projectDir = projectDir;
        _commandHistory = commandHistory;
        _toastService = toastService;
        _onProjectMutated = onProjectMutated;
        _onSelectionChanged = onSelectionChanged;
        _engineBridge = engineBridge;

        SyncFromProject();
    }

    public ObservableCollection<TrackRowViewModel> Tracks { get; } = [];

    public IReadOnlyList<TrackType> AddableTrackTypes { get; } =
    [
        TrackType.Audio,
        TrackType.Image,
        TrackType.Gif,
        TrackType.Video,
        TrackType.Visualizer,
        TrackType.Effect,
        TrackType.Text
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PixelsPerSecond))]
    private double _zoomPercent = 100.0;

    [ObservableProperty]
    private double _horizontalScrollOffset;

    [ObservableProperty]
    private double _verticalScrollOffset;

    [ObservableProperty]
    private long _playheadUs;

    [ObservableProperty]
    private long _workAreaStartUs;

    [ObservableProperty]
    private long _workAreaEndUs = 30_000_000;

    [ObservableProperty]
    private long _durationUs = 30_000_000;

    [ObservableProperty]
    private bool _isSnapEnabled = true;

    [ObservableProperty]
    private bool _snapToPlayhead = true;

    [ObservableProperty]
    private bool _snapToClipEdges = true;

    [ObservableProperty]
    private bool _snapToBeats = true;

    [ObservableProperty]
    private bool _showBeatMarkers = true;

    [ObservableProperty]
    private bool _showFrequencyEnergyStrip;

    [ObservableProperty]
    private long? _activeSnapGuideUs;

    [ObservableProperty]
    private string? _activeSnapLabel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedClip))]
    private string? _selectedClipId;

    [ObservableProperty]
    private string? _selectedTrackId;

    [ObservableProperty]
    private string? _selectedEffectTargetSummary;

    [ObservableProperty]
    private IReadOnlyList<float> _peakMin = [];

    [ObservableProperty]
    private IReadOnlyList<float> _peakMax = [];

    [ObservableProperty]
    private IReadOnlyList<long> _beatTimestampsUs = [];

    [ObservableProperty]
    private IReadOnlyList<float>? _bassEnergy;

    [ObservableProperty]
    private IReadOnlyList<float>? _midEnergy;

    [ObservableProperty]
    private IReadOnlyList<float>? _trebleEnergy;

    [ObservableProperty]
    private long _audioStartUs;

    [ObservableProperty]
    private long _audioDurationUs;

    public double PixelsPerSecond => BasePixelsPerSecond * (Math.Clamp(ZoomPercent, MinZoomPercent, MaxZoomPercent) / 100.0);
    public bool HasSelectedClip => !string.IsNullOrWhiteSpace(SelectedClipId) && FindClip(SelectedClipId).Clip is not null;

    public event EventHandler? TimelineVisualsInvalidated;

    public void SyncFromProject()
    {
        WorkAreaStartUs = _project.WorkArea.StartUs;
        WorkAreaEndUs = _project.WorkArea.EndUs;
        DurationUs = Math.Max(_project.ComputeEntireProjectDurationUs(), Math.Max(WorkAreaEndUs, 30_000_000));

        Tracks.Clear();
        (Track? selectedClipTrack, _) = FindClip(SelectedClipId);
        string? activeTrackId = selectedClipTrack?.Id ?? SelectedTrackId;
        int trackNumber = 1;
        foreach (Track track in _project.Tracks.OrderByDescending(t => t.ZOrder))
        {
            Tracks.Add(new TrackRowViewModel(
                track,
                onFlagsChanged: ApplyTrackFlagChange,
                onMoveUp: MoveTrackUp,
                onMoveDown: MoveTrackDown,
                onSelect: SelectTrackRow,
                onDelete: DeleteTrackRow)
            {
                TrackNumber = trackNumber++,
                IsSelected = activeTrackId is not null && string.Equals(track.Id, activeTrackId, StringComparison.Ordinal)
            });
        }

        // Sync primary audio clip timing for waveform alignment.
        Clip? primaryAudioClip = FindPrimaryAudioClip();
        if (primaryAudioClip is not null)
        {
            AudioStartUs = primaryAudioClip.StartUs;
            AudioDurationUs = primaryAudioClip.DurationUs;
        }

        UpdateEffectTargets();
        TimelineVisualsInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public (Track? Track, Clip? Clip) FindClip(string? clipId)
    {
        if (string.IsNullOrWhiteSpace(clipId))
        {
            return (null, null);
        }

        foreach (Track track in _project.Tracks)
        {
            foreach (Clip clip in track.Clips)
            {
                if (string.Equals(clip.Id, clipId, StringComparison.Ordinal))
                {
                    return (track, clip);
                }
            }
        }

        return (null, null);
    }

    public bool IsAssetMissing(string? assetId)
    {
        if (string.IsNullOrWhiteSpace(assetId))
        {
            return false;
        }

        MediaAsset? asset = _project.Assets.FirstOrDefault(a => string.Equals(a.Id, assetId, StringComparison.Ordinal));
        return asset is not null && !AssetPathResolver.Exists(asset, _projectDir);
    }

    public IReadOnlyList<long>? GetClipKeyframeLocalTimesUs(Clip? clip) => CollectClipKeyframeLocalTimesUs(clip);

    /// <summary>
    /// Collects sorted, deduplicated clip-local keyframe timestamps from BOTH v2 Clip.Animation tracks
    /// and legacy ModulatedFloat channels so ClipLaneHost renders inline diamond markers for every animated clip.
    /// </summary>
    public static IReadOnlyList<long>? CollectClipKeyframeLocalTimesUs(Clip? clip)
    {
        if (clip is null)
        {
            return null;
        }

        HashSet<long>? unique = null;

        static void AddFromChannel(ref HashSet<long>? target, ModulatedFloat? channel)
        {
            if (channel is null || channel.Keyframes.Count == 0)
            {
                return;
            }

            target ??= [];
            for (int i = 0; i < channel.Keyframes.Count; i++)
            {
                target.Add(channel.Keyframes[i].TimeUs);
            }
        }

        if (clip.Animation is { Tracks.Count: > 0 } anim)
        {
            for (int i = 0; i < anim.Tracks.Count; i++)
            {
                AnimationTrack track = anim.Tracks[i];
                if (track.Keyframes.Count == 0)
                {
                    continue;
                }

                unique ??= [];
                for (int k = 0; k < track.Keyframes.Count; k++)
                {
                    unique.Add(track.Keyframes[k].TimeUs);
                }
            }
        }

        if (clip.Transform is { } tr)
        {
            AddFromChannel(ref unique, tr.X);
            AddFromChannel(ref unique, tr.Y);
            AddFromChannel(ref unique, tr.Scale);
            AddFromChannel(ref unique, tr.ScaleY);
            AddFromChannel(ref unique, tr.Rotation);
            AddFromChannel(ref unique, tr.Opacity);
        }

        if (clip.Visualizer is { } viz)
        {
            AddFromChannel(ref unique, viz.Sensitivity);
            AddFromChannel(ref unique, viz.Intensity);
        }

        if (clip.Effect is { } fx)
        {
            AddFromChannel(ref unique, fx.Sensitivity);
            AddFromChannel(ref unique, fx.Intensity);
            AddFromChannel(ref unique, fx.MinScale);
            AddFromChannel(ref unique, fx.MaxScale);
            AddFromChannel(ref unique, fx.FlashIntensity);
        }

        if (unique is null || unique.Count == 0)
        {
            return null;
        }

        List<long> sorted = [.. unique];
        sorted.Sort();
        return sorted;
    }

    public void SelectClip(string? clipId)
    {
        SelectedClipId = clipId;
        (Track? track, Clip? clip) = FindClip(clipId);
        SelectedTrackId = track?.Id;
        UpdateTrackSelectionFlags(SelectedTrackId);
        UpdateEffectTargets();
        _onSelectionChanged(track, clip);
        TimelineVisualsInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public void SelectTrackRow(TrackRowViewModel? row)
    {
        if (row is null) return;
        SelectedClipId = null;
        SelectedTrackId = row.Id;
        UpdateTrackSelectionFlags(SelectedTrackId);
        UpdateEffectTargets();
        _onSelectionChanged(row.Track, null);
        TimelineVisualsInvalidated?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateTrackSelectionFlags(string? selectedTrackId)
    {
        foreach (TrackRowViewModel row in Tracks)
        {
            row.IsSelected = selectedTrackId is not null && string.Equals(row.Id, selectedTrackId, StringComparison.Ordinal);
        }
    }

    public void DeleteTrackRow(TrackRowViewModel? row)
    {
        if (row is null) return;
        if (row.IsLocked)
        {
            _toastService.ShowInfo("Track Locked", $"Unlock '{row.Name}' before deleting it.");
            return;
        }

        if (SelectedClipId is not null && row.Track.Clips.Any(c => string.Equals(c.Id, SelectedClipId, StringComparison.Ordinal)))
        {
            SelectedClipId = null;
            _onSelectionChanged(null, null);
        }

        _commandHistory.Execute(new RemoveTrackCommand(_project, row.Track));
        _onProjectMutated();
        SyncFromProject();
    }

    [RelayCommand]
    public void AddTrack(TrackType trackType)
    {
        int nextZ = _project.Tracks.Count == 0
            ? 10
            : _project.Tracks.Max(t => t.ZOrder) + 10;

        int existingCount = _project.Tracks.Count(t => t.Type == trackType) + 1;
        string displayName = trackType switch
        {
            TrackType.Audio => $"Audio {existingCount}",
            TrackType.Image => $"Image {existingCount}",
            TrackType.Gif => $"GIF {existingCount}",
            TrackType.Video => $"Video {existingCount}",
            TrackType.Visualizer => $"Visualizer {existingCount}",
            TrackType.Effect => $"Effect {existingCount}",
            TrackType.Text => $"Text {existingCount}",
            _ => $"{trackType} {existingCount}"
        };

        Track track = new()
        {
            Id = $"track_{Guid.NewGuid():N}"[..18],
            Name = displayName,
            Type = trackType,
            ZOrder = nextZ
        };

        _commandHistory.Execute(new AddTrackCommand(_project, track));
        _onProjectMutated();
        SyncFromProject();
    }

    [RelayCommand]
    public void AddQuickClip(string preset)
    {
        if (string.IsNullOrWhiteSpace(preset))
        {
            return;
        }

        TrackType trackType;
        string clipName;
        VisualizerPayload? visualizer = null;
        EffectPayload? effect = null;
        TextPayload? text = null;
        Transform2D? transform = new();

        switch (preset.Trim().ToLowerInvariant())
        {
            case "circle":
                trackType = TrackType.Visualizer;
                clipName = "Circle Visualizer";
                visualizer = new VisualizerPayload { Style = VisualizerStyle.Circle };
                break;
            case "spectrum":
                trackType = TrackType.Visualizer;
                clipName = "Spectrum Visualizer";
                visualizer = new VisualizerPayload { Style = VisualizerStyle.Spectrum, BarCount = 48 };
                break;
            case "waveform":
                trackType = TrackType.Visualizer;
                clipName = "Waveform Visualizer";
                visualizer = new VisualizerPayload { Style = VisualizerStyle.Waveform, LineThickness = 3.0, Amplitude = 0.85 };
                break;
            case "particles":
                trackType = TrackType.Visualizer;
                clipName = "Particle Field";
                visualizer = new VisualizerPayload { Style = VisualizerStyle.Particles, BarCount = 48, Size = 0.65 };
                break;
            case "basspulse":
                trackType = TrackType.Effect;
                clipName = "Bass Pulse";
                effect = EffectPayload.CreateBassPulse();
                transform = null;
                break;
            case "beatflash":
                trackType = TrackType.Effect;
                clipName = "Beat Flash";
                effect = EffectPayload.CreateBeatFlash();
                transform = null;
                break;
            case "glow":
                trackType = TrackType.Effect;
                clipName = "Glow / Bloom";
                effect = EffectPayload.CreateGlow();
                transform = null;
                break;
            case "vignette":
                trackType = TrackType.Effect;
                clipName = "Vignette";
                effect = EffectPayload.CreateVignette();
                transform = null;
                break;
            case "text":
                trackType = TrackType.Text;
                clipName = "Text";
                text = new TextPayload { Content = "WaveStudio", FontSize = 64, Color = "#F3F4F6" };
                break;
            default:
                return;
        }

        long startUs = Math.Max(0, PlayheadUs);
        long rangeEndUs = WorkAreaEndUs > startUs ? WorkAreaEndUs : DurationUs;
        long durationUs = trackType == TrackType.Effect
            ? Math.Min(10_000_000, Math.Max(2_000_000, rangeEndUs - startUs))
            : Math.Max(5_000_000, rangeEndUs - startUs);

        Track? targetTrack = _project.Tracks
            .Where(t => t.Type == trackType && !t.IsLocked)
            .OrderByDescending(t => t.ZOrder)
            .FirstOrDefault(t => TimelineEditingRules.CanPlaceClip(t, startUs, durationUs));

        Track? createdTrack = null;
        if (targetTrack is null)
        {
            int nextZ = _project.Tracks.Count == 0
                ? 10
                : _project.Tracks.Max(t => t.ZOrder) + 10;
            int existingCount = _project.Tracks.Count(t => t.Type == trackType) + 1;
            createdTrack = new Track
            {
                Id = $"track_{Guid.NewGuid():N}"[..18],
                Name = $"{trackType} {existingCount}",
                Type = trackType,
                ZOrder = nextZ
            };
            targetTrack = createdTrack;
        }

        Clip clip = new()
        {
            Id = $"clip_{Guid.NewGuid():N}"[..18],
            Name = clipName,
            Type = trackType,
            StartUs = startUs,
            DurationUs = durationUs,
            SourceInUs = 0,
            SourceOutUs = durationUs,
            TimingBehavior = TimingBehavior.FixedDuration,
            EndBehavior = EndBehavior.HoldLastFrame,
            Transform = transform,
            Visualizer = visualizer,
            Effect = effect,
            Text = text
        };

        if (createdTrack is not null)
        {
            _commandHistory.Execute(new CompositeUndoableCommand(
                $"Add {clipName}",
                [new AddTrackCommand(_project, createdTrack), new AddClipCommand(_project, createdTrack, clip)]));
        }
        else
        {
            _commandHistory.Execute(new AddClipCommand(_project, targetTrack, clip));
        }

        _onProjectMutated();
        SyncFromProject();
        SelectClip(clip.Id);
    }

    public Clip? DropAssetAt(MediaAsset asset, string? targetTrackId, long dropTimeUs)
    {
        ArgumentNullException.ThrowIfNull(asset);
        TrackType requiredTrackType = MediaTypeClassifier.ToTrackType(asset.Type);
        long startUs = Math.Max(0, dropTimeUs);

        long workDurationUs = _project.WorkArea.DurationUs > 0 ? _project.WorkArea.DurationUs : 10_000_000;
        long clipDurationUs = asset.Type switch
        {
            MediaAssetType.Audio => asset.DurationUs is > 0 ? asset.DurationUs.Value : workDurationUs,
            MediaAssetType.Image => workDurationUs,
            MediaAssetType.Gif => asset.DurationUs is > 0 ? Math.Max(asset.DurationUs.Value, workDurationUs) : workDurationUs,
            MediaAssetType.Video => asset.DurationUs is > 0 ? asset.DurationUs.Value : workDurationUs,
            _ => 10_000_000
        };
        if (clipDurationUs <= 0)
        {
            clipDurationUs = 10_000_000;
        }

        // Spec 8.3 & 1.6 Flow 2: Video background defaults muted, excluded from analysis, and Loop end behavior.
        Clip clip = new()
        {
            Id = $"clip_{Guid.NewGuid():N}"[..17],
            Name = asset.DisplayName,
            Type = requiredTrackType,
            AssetId = asset.Id,
            StartUs = startUs,
            DurationUs = clipDurationUs,
            SourceInUs = 0,
            SourceOutUs = asset.DurationUs is > 0 ? asset.DurationUs.Value : clipDurationUs,
            TimingBehavior = asset.Type is MediaAssetType.Audio or MediaAssetType.Image
                ? TimingBehavior.FullTrack
                : TimingBehavior.FixedDuration,
            EndBehavior = asset.Type is MediaAssetType.Video or MediaAssetType.Gif
                ? EndBehavior.Loop
                : EndBehavior.StopHide,
            Transform = asset.Type is MediaAssetType.Image or MediaAssetType.Gif or MediaAssetType.Video
                ? new Transform2D()
                : null,
            Crop = asset.Type is MediaAssetType.Image or MediaAssetType.Gif or MediaAssetType.Video
                ? new CropRect()
                : null,
            VideoAudio = asset.Type == MediaAssetType.Video
                ? new VideoAudioSettings
                {
                    Enabled = false,
                    Volume = 1.0,
                    IncludeInAnalysisMix = false
                }
                : null,
            Volume = asset.Type == MediaAssetType.Audio ? 1.0 : null
        };

        Track? targetTrack = !string.IsNullOrWhiteSpace(targetTrackId)
            ? _project.Tracks.FirstOrDefault(t => string.Equals(t.Id, targetTrackId, StringComparison.Ordinal))
            : _project.Tracks.FirstOrDefault(t =>
                t.Type == requiredTrackType &&
                !t.IsLocked &&
                TimelineEditingRules.CanPlaceClip(t, startUs, clipDurationUs));

        if (targetTrack is not null &&
            (!MediaTypeClassifier.IsCompatibleTrack(asset.Type, targetTrack.Type) ||
             targetTrack.IsLocked ||
             !TimelineEditingRules.CanPlaceClip(targetTrack, startUs, clipDurationUs)))
        {
            targetTrack = null;
        }

        if (targetTrack is null)
        {
            int nextZ = _project.Tracks.Count == 0 ? 10 : _project.Tracks.Max(t => t.ZOrder) + 10;
            Track createdTrack = new()
            {
                Id = $"track_{Guid.NewGuid():N}"[..18],
                Name = $"{requiredTrackType} {_project.Tracks.Count(t => t.Type == requiredTrackType) + 1}",
                Type = requiredTrackType,
                ZOrder = nextZ
            };

            CompositeCommand composite = new(
                $"Drop '{asset.DisplayName}' onto New Track",
                [
                    new AddTrackCommand(_project, createdTrack),
                    new AddClipCommand(_project, createdTrack, clip)
                ]);
            _commandHistory.Execute(composite);
        }
        else
        {
            _commandHistory.Execute(new AddClipCommand(_project, targetTrack, clip));
        }

        _onProjectMutated();
        SyncFromProject();
        SelectClip(clip.Id);
        return clip;
    }

    public long PreviewClipMove(string clipId, string trackId, long proposedStartUs)
    {
        (Track? track, Clip? clip) = FindClip(clipId);
        if (track is null || clip is null || track.IsLocked)
        {
            ClearSnapGuide();
            return proposedStartUs;
        }

        SnapResult snapped = ResolveSnap(proposedStartUs, clip.Id);
        long clamped = TimelineEditingRules.ClampMoveStartUs(track, clip, snapped.SnappedTimeUs);

        if (snapped.DidSnap && clamped == snapped.SnappedTimeUs)
        {
            ActiveSnapGuideUs = snapped.SnappedTimeUs;
            ActiveSnapLabel = snapped.ReadoutLabel;
        }
        else
        {
            ClearSnapGuide();
        }

        return clamped;
    }

    public void CommitClipMove(string clipId, string trackId, long proposedStartUs)
    {
        ClearSnapGuide();
        (Track? track, Clip? clip) = FindClip(clipId);
        if (track is null || clip is null || track.IsLocked)
        {
            return;
        }

        SnapResult snapped = ResolveSnap(proposedStartUs, clip.Id);
        MoveClipCommand cmd = new(_project, track, clip, snapped.SnappedTimeUs);
        if (cmd.ClampedStartUs == clip.StartUs)
        {
            return;
        }

        _commandHistory.Execute(cmd);
        _onProjectMutated();
        SyncFromProject();
    }

    public void CommitClipTrimStart(string clipId, string trackId, long proposedStartUs)
    {
        ClearSnapGuide();
        (Track? track, Clip? clip) = FindClip(clipId);
        if (track is null || clip is null || track.IsLocked)
        {
            return;
        }

        SnapResult snapped = ResolveSnap(proposedStartUs, clip.Id);
        _commandHistory.Execute(new TrimClipCommand(_project, track, clip, proposedStartUs: snapped.SnappedTimeUs));
        _onProjectMutated();
        SyncFromProject();
    }

    public void CommitClipTrimEnd(string clipId, string trackId, long proposedEndUs)
    {
        ClearSnapGuide();
        (Track? track, Clip? clip) = FindClip(clipId);
        if (track is null || clip is null || track.IsLocked)
        {
            return;
        }

        SnapResult snapped = ResolveSnap(proposedEndUs, clip.Id);
        _commandHistory.Execute(new TrimClipCommand(_project, track, clip, proposedEndUs: snapped.SnappedTimeUs));
        _onProjectMutated();
        SyncFromProject();
    }

    [RelayCommand]
    public void SplitAtPlayhead()
    {
        (Track? track, Clip? clip) = FindClip(SelectedClipId);
        if (track is null || clip is null)
        {
            _toastService.ShowInfo("Split Clip", "Select a clip overlapping the playhead to split.");
            return;
        }

        if (track.IsLocked)
        {
            _toastService.ShowWarning("Track Locked", $"Unlock '{track.Name}' before splitting clips.");
            return;
        }

        if (!TimelineEditingRules.CanSplitClipAt(clip, PlayheadUs))
        {
            _toastService.ShowInfo("Split Clip", "Move the playhead inside the selected clip to split it.");
            return;
        }

        SplitClipCommand cmd = new(_project, track, clip, PlayheadUs);
        _commandHistory.Execute(cmd);
        _onProjectMutated();
        SyncFromProject();
        SelectClip(cmd.RightClip.Id);
    }

    [RelayCommand]
    public void DuplicateSelectedClip()
    {
        (Track? track, Clip? clip) = FindClip(SelectedClipId);
        if (track is null || clip is null)
        {
            return;
        }

        if (track.IsLocked)
        {
            _toastService.ShowWarning("Track Locked", $"Unlock '{track.Name}' before duplicating clips.");
            return;
        }

        DuplicateClipCommand cmd = new(_project, track, clip);
        _commandHistory.Execute(cmd);
        _onProjectMutated();
        SyncFromProject();
        SelectClip(cmd.DuplicatedClip.Id);
    }

    [RelayCommand]
    public void DeleteSelectedClip()
    {
        (Track? track, Clip? clip) = FindClip(SelectedClipId);
        if (track is null || clip is null)
        {
            return;
        }

        if (track.IsLocked)
        {
            _toastService.ShowWarning("Track Locked", $"Unlock '{track.Name}' before deleting clips.");
            return;
        }

        _commandHistory.Execute(new DeleteClipCommand(_project, track, clip));
        SelectedClipId = null;
        _onProjectMutated();
        SyncFromProject();
        _onSelectionChanged(null, null);
    }

    [RelayCommand]
    public void ToggleSelectedClipEnabled()
    {
        (Track? track, Clip? clip) = FindClip(SelectedClipId);
        if (track is null || clip is null || track.IsLocked)
        {
            return;
        }

        _commandHistory.Execute(new ToggleClipEnabledCommand(_project, clip, !clip.Enabled));
        _onProjectMutated();
        SyncFromProject();
    }

    [RelayCommand]
    public void ToggleSelectedClipTiming()
    {
        (Track? track, Clip? clip) = FindClip(SelectedClipId);
        if (track is null || clip is null || track.IsLocked)
        {
            return;
        }

        TimingBehavior next = clip.TimingBehavior == TimingBehavior.FullTrack
            ? TimingBehavior.FixedDuration
            : TimingBehavior.FullTrack;
        _commandHistory.Execute(new SetClipTimingBehaviorCommand(_project, clip, next));
        _onProjectMutated();
        SyncFromProject();
    }

    [RelayCommand]
    public void CycleSelectedClipEndBehavior()
    {
        (Track? track, Clip? clip) = FindClip(SelectedClipId);
        if (track is null || clip is null || track.IsLocked)
        {
            return;
        }

        EndBehavior next = clip.EndBehavior switch
        {
            EndBehavior.Loop => EndBehavior.HoldLastFrame,
            EndBehavior.HoldLastFrame => EndBehavior.StopHide,
            _ => EndBehavior.Loop
        };
        _commandHistory.Execute(new SetClipEndBehaviorCommand(_project, clip, next));
        _onProjectMutated();
        SyncFromProject();
    }

    public void CommitWorkArea(long startUs, long endUs)
    {
        if (startUs < 0 || endUs <= startUs)
        {
            return;
        }

        if (startUs == _project.WorkArea.StartUs && endUs == _project.WorkArea.EndUs)
        {
            return;
        }

        _commandHistory.Execute(new SetWorkAreaCommand(_project, startUs, endUs));
        _onProjectMutated();
        SyncFromProject();
    }

    [RelayCommand]
    public void SetWorkAreaIn()
    {
        long target = Math.Clamp(PlayheadUs, 0, Math.Max(0, WorkAreaEndUs - 100_000));
        CommitWorkArea(target, WorkAreaEndUs);
    }

    [RelayCommand]
    public void SetWorkAreaOut()
    {
        long target = Math.Max(WorkAreaStartUs + 100_000, PlayheadUs);
        CommitWorkArea(WorkAreaStartUs, target);
    }

    /// <summary>
    /// Spec Section 4.2 / Review Focus #5: cursor-anchored horizontal zoom keeping
    /// the exact timeline timestamp under the mouse pointer visually pinned.
    /// </summary>
    public void ZoomAtCursor(int wheelDelta, double cursorViewportX)
    {
        double oldPps = PixelsPerSecond;
        double timeUnderCursorSec = (HorizontalScrollOffset + Math.Max(0, cursorViewportX)) / Math.Max(1.0, oldPps);

        double factor = wheelDelta >= 0 ? 1.18 : (1.0 / 1.18);
        ZoomPercent = Math.Clamp(Math.Round(ZoomPercent * factor, 1), MinZoomPercent, MaxZoomPercent);

        double newPps = PixelsPerSecond;
        HorizontalScrollOffset = Math.Max(0.0, (timeUnderCursorSec * newPps) - Math.Max(0, cursorViewportX));
    }

    public void FitTimeline(double viewportWidthPx)
    {
        if (viewportWidthPx <= 40 || DurationUs <= 0)
        {
            ZoomPercent = 100.0;
            HorizontalScrollOffset = 0;
            return;
        }

        double durationSec = Math.Max(1.0, DurationUs / (double)TimeUs.MicrosecondsPerSecond);
        double desiredPps = (viewportWidthPx - 24.0) / durationSec;
        ZoomPercent = Math.Clamp((desiredPps / BasePixelsPerSecond) * 100.0, MinZoomPercent, MaxZoomPercent);
        HorizontalScrollOffset = 0;
    }

    public async Task RefreshAudioAnalysisAsync(string? assetId, CancellationToken ct = default)
    {
        if (_engineBridge is null || !_engineBridge.IsInitialized || string.IsNullOrWhiteSpace(assetId))
        {
            return;
        }

        AudioAnalysisSummaryDto? summary = await Task.Run(() =>
        {
            try
            {
                WsStatus status = _engineBridge.GetAudioAnalysisSummary(assetId, 1024, out AudioAnalysisSummaryDto? dto);
                return status == WsStatus.Ok ? dto : null;
            }
            catch (EntryPointNotFoundException)
            {
                return null;
            }
        }, ct);

        if (summary is null)
        {
            return;
        }

        PeakMin = summary.PeakMin;
        PeakMax = summary.PeakMax;
        BeatTimestampsUs = summary.BeatTimestampsUs;
        BassEnergy = summary.BassEnergy;
        MidEnergy = summary.MidEnergy;
        TrebleEnergy = summary.TrebleEnergy;
        if (summary.TotalDurationUs > 0)
        {
            AudioDurationUs = summary.TotalDurationUs;
        }

        TimelineVisualsInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public SnapResult ResolveSnap(long proposedUs, string? ignoreClipId = null)
    {
        SnapOptions options = SnapOptions.FromPixels(
            DefaultSnapPixels,
            PixelsPerSecond,
            isEnabled: IsSnapEnabled,
            snapToPlayhead: SnapToPlayhead,
            snapToClipEdges: SnapToClipEdges,
            snapToBeats: SnapToBeats);

        List<long> clipEdges = [];
        if (SnapToClipEdges)
        {
            foreach (Track track in _project.Tracks)
            {
                if (track.IsLocked)
                {
                    continue;
                }

                foreach (Clip c in track.Clips)
                {
                    if (ignoreClipId is not null && string.Equals(c.Id, ignoreClipId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    clipEdges.Add(c.StartUs);
                    clipEdges.Add(c.EndUs);
                }
            }
        }

        return SnapResolver.Resolve(proposedUs, PlayheadUs, clipEdges, BeatTimestampsUs, options);
    }

    public void ClearSnapGuide()
    {
        ActiveSnapGuideUs = null;
        ActiveSnapLabel = null;
    }

    private void UpdateEffectTargets()
    {
        (Track? track, Clip? clip) = FindClip(SelectedClipId);
        HashSet<string> affected = new(StringComparer.Ordinal);
        string? summary = null;

        if (track is not null && clip?.Effect is not null)
        {
            IReadOnlyList<Track> targets = TimelineEditingRules.GetAffectedTracksForEffect(_project, track, clip.Effect);
            foreach (Track t in targets)
            {
                affected.Add(t.Id);
            }

            string effectLabel = clip.Effect.Kind switch
            {
                EffectKind.BassPulse => "Bass Pulse",
                EffectKind.BeatFlash => "Beat Flash",
                EffectKind.Glow => "Glow / Bloom",
                EffectKind.Vignette => "Vignette",
                _ => clip.Effect.Kind.ToString()
            };
            summary = clip.Effect.Targeting.Mode == EffectTargetMode.AllBelow
                ? $"{effectLabel} -> {targets.Count} layer(s) below"
                : $"{effectLabel} -> {targets.Count} specific track(s)";
        }

        SelectedEffectTargetSummary = summary;
        foreach (TrackRowViewModel row in Tracks)
        {
            row.IsTargetedBySelectedEffect = affected.Contains(row.Id);
        }
    }

    private Clip? FindPrimaryAudioClip()
    {
        if (string.IsNullOrWhiteSpace(_project.PrimaryAudioAssetId))
        {
            return null;
        }

        foreach (Track track in _project.Tracks)
        {
            if (track.Type != TrackType.Audio)
            {
                continue;
            }

            Clip? match = track.Clips.FirstOrDefault(
                c => string.Equals(c.AssetId, _project.PrimaryAudioAssetId, StringComparison.Ordinal));
            if (match is not null)
            {
                return match;
            }
        }

        return null;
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

    private void MoveTrackUp(TrackRowViewModel? row)
    {
        if (row is null) return;
        List<string> ids = Tracks.Select(t => t.Id).ToList();
        int idx = ids.IndexOf(row.Id);
        if (idx <= 0) return;
        (ids[idx - 1], ids[idx]) = (ids[idx], ids[idx - 1]);
        _commandHistory.Execute(new ReorderTracksCommand(_project, ids));
        _onProjectMutated();
        SyncFromProject();
    }

    private void MoveTrackDown(TrackRowViewModel? row)
    {
        if (row is null) return;
        List<string> ids = Tracks.Select(t => t.Id).ToList();
        int idx = ids.IndexOf(row.Id);
        if (idx < 0 || idx >= ids.Count - 1) return;
        (ids[idx + 1], ids[idx]) = (ids[idx], ids[idx + 1]);
        _commandHistory.Execute(new ReorderTracksCommand(_project, ids));
        _onProjectMutated();
        SyncFromProject();
    }
}
