using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.ViewModels.Animation;

public sealed record QuickAddPropertyOption(
    string PropertyId,
    string DisplayName,
    PropertyCategory Category);

public sealed partial class KeyframeTimelineRowViewModel : ObservableObject
{
    private const long PlayheadHitToleranceUs = 8_333L; // ~half a 60fps frame

    private readonly Action<string> _onAddOrToggle;
    private readonly Action<string> _onPrev;
    private readonly Action<string> _onNext;
    private readonly Action<string> _onClear;

    public KeyframeTimelineRowViewModel(
        PropertyDefinition definition,
        IReadOnlyList<Keyframe> keyframesSnapshot,
        Action<string> onAddOrToggle,
        Action<string> onPrev,
        Action<string> onNext,
        Action<string> onClear)
    {
        Definition = definition;
        PropertyId = definition.PropertyId;
        DisplayName = definition.DisplayName;
        Category = definition.Category;
        ValueType = definition.ValueType;
        Unit = definition.Unit;
        Keyframes = keyframesSnapshot;
        _onAddOrToggle = onAddOrToggle;
        _onPrev = onPrev;
        _onNext = onNext;
        _onClear = onClear;
    }

    public PropertyDefinition Definition { get; }
    public string PropertyId { get; }
    public string DisplayName { get; }
    public PropertyCategory Category { get; }
    public PropertyValueType ValueType { get; }
    public string Unit { get; }
    public double RowHeight => 28.0;

    public IReadOnlyList<Keyframe> Keyframes { get; private set; }

    [ObservableProperty]
    private bool _isKeyedAtPlayhead;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrevKeyCommand))]
    private bool _hasPrevious;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextKeyCommand))]
    private bool _hasNext;

    [ObservableProperty]
    private bool _hasSelectedKeyframes;

    [ObservableProperty]
    private string _currentValueDisplay = string.Empty;

    public void UpdateKeyframesSnapshot(IReadOnlyList<Keyframe> snapshot)
    {
        Keyframes = snapshot;
    }

    /// <summary>
    /// Fast playhead update path: updates keyed/prev/next flags without rebuilding the row or visual tree.
    /// </summary>
    public void UpdatePlayheadState(long clipLocalPlayheadUs, Clip? clip, AnimationTrack? liveTrack)
    {
        IReadOnlyList<Keyframe> list = liveTrack?.Keyframes ?? Keyframes;
        Keyframe? atPlayhead = FindAtTime(list, clipLocalPlayheadUs, PlayheadHitToleranceUs);
        IsKeyedAtPlayhead = atPlayhead is not null;

        long prevRefUs = atPlayhead?.TimeUs ?? clipLocalPlayheadUs;
        long nextRefUs = atPlayhead?.TimeUs ?? clipLocalPlayheadUs;

        bool hasPrev = false;
        bool hasNext = false;
        for (int i = 0; i < list.Count; i++)
        {
            long t = list[i].TimeUs;
            if (t < prevRefUs)
            {
                hasPrev = true;
            }
            else if (t > nextRefUs)
            {
                hasNext = true;
            }

            if (hasPrev && hasNext)
            {
                break;
            }
        }

        HasPrevious = hasPrev;
        HasNext = hasNext;

        if (clip is not null)
        {
            AnimationEvaluationContext ctx = new(
                GlobalTimeUs: clip.StartUs + clipLocalPlayheadUs,
                ClipStartUs: clip.StartUs,
                ClipDurationUs: clip.DurationUs);
            AnimationValue evaluated = AnimationEvaluator.EvaluateClipProperty(clip, PropertyId, ctx);
            CurrentValueDisplay = KeyframeTimelineViewModel.FormatAnimationValue(Definition, evaluated);
        }
        else
        {
            CurrentValueDisplay = string.Empty;
        }
    }

    [RelayCommand]
    private void AddOrToggleKey() => _onAddOrToggle(PropertyId);

    [RelayCommand(CanExecute = nameof(HasPrevious))]
    private void PrevKey() => _onPrev(PropertyId);

    [RelayCommand(CanExecute = nameof(HasNext))]
    private void NextKey() => _onNext(PropertyId);

    [RelayCommand]
    private void ClearTrack() => _onClear(PropertyId);

    internal static Keyframe? FindAtTime(IReadOnlyList<Keyframe> list, long timeUs, long toleranceUs)
    {
        long clamped = Math.Max(0L, timeUs);
        long tol = Math.Max(0L, toleranceUs);
        Keyframe? best = null;
        long bestDist = long.MaxValue;

        for (int i = 0; i < list.Count; i++)
        {
            Keyframe kf = list[i];
            long dist = Math.Abs(kf.TimeUs - clamped);
            if (dist <= tol && dist < bestDist)
            {
                best = kf;
                bestDist = dist;
                if (dist == 0)
                {
                    break;
                }
            }
        }

        return best;
    }
}

public sealed partial class KeyframeTimelineViewModel : ObservableObject
{
    public const long DefaultDuplicateOffsetUs = 250_000L; // 250ms
    private const long PlayheadHitToleranceUs = 8_333L;

    private static readonly Dictionary<string, int> PropertyOrderLookup = BuildPropertyOrderLookup();

    private Project? _project;
    private CommandHistory? _commandHistory;
    private Action? _onProjectMutated;
    private Action<long>? _seekPlayhead;
    private List<KeyframeClipboardItem> _clipboard = [];

    public ObservableCollection<KeyframeTimelineRowViewModel> Rows { get; } = [];
    public ObservableCollection<QuickAddPropertyOption> SupportedProperties { get; } = [];
    public ObservableCollection<QuickAddPropertyOption> QuickAddSuggestions { get; } = [];

    public HashSet<KeyframeRef> SelectedKeyframes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedClip))]
    [NotifyPropertyChangedFor(nameof(SelectedClipName))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyNoClip))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyNoKeyframes))]
    [NotifyPropertyChangedFor(nameof(CanQuickAddTransform))]
    [NotifyPropertyChangedFor(nameof(CanPaste))]
    [NotifyCanExecuteChangedFor(nameof(PasteAtPlayheadCommand))]
    private Clip? _selectedClip;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTrackLocked))]
    [NotifyPropertyChangedFor(nameof(CanPaste))]
    [NotifyCanExecuteChangedFor(nameof(PasteAtPlayheadCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCommand))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateSelectedCommand))]
    private Track? _selectedTrack;

    [ObservableProperty]
    private long _clipStartUs;

    [ObservableProperty]
    private long _clipDurationUs;

    [ObservableProperty]
    private long _globalPlayheadUs;

    [ObservableProperty]
    private long _clipLocalPlayheadUs;

    [ObservableProperty]
    private double _pixelsPerSecond = 50.0;

    [ObservableProperty]
    private double _horizontalScrollOffset;

    [ObservableProperty]
    private double _verticalScrollOffset;

    [ObservableProperty]
    private bool _snapToPlayhead = true;

    [ObservableProperty]
    private bool _snapToNearbyKeyframes = true;

    [ObservableProperty]
    private double _snapThresholdPx = 8.0;

    [ObservableProperty]
    private long? _activeSnapGuideUs;

    [ObservableProperty]
    private string? _activeSnapLabel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyframeCountBadge))]
    private int _totalKeyframeCount;

    public bool HasSelectedClip => SelectedClip is not null;
    public bool IsTrackLocked => SelectedTrack?.IsLocked ?? false;
    public string SelectedClipName => SelectedClip?.Name ?? "No Clip Selected";
    public bool HasAnimatedRows => Rows.Count > 0;
    public bool ShowEmptyNoClip => SelectedClip is null;
    public bool ShowEmptyNoKeyframes => SelectedClip is not null && Rows.Count == 0;
    public bool HasCustomQuickAddSuggestions => ShowEmptyNoKeyframes && !CanQuickAddTransform && QuickAddSuggestions.Count > 0;
    public string KeyframeCountBadge => TotalKeyframeCount == 1 ? "1 key" : $"{TotalKeyframeCount} keys";

    public bool CanQuickAddTransform =>
        SelectedClip is not null &&
        PropertyRegistry.TryGet("transform.position", out PropertyDefinition posDef) &&
        posDef.IsSupportedByClip(SelectedClip);

    public bool HasSelection => SelectedKeyframes.Count > 0;
    public int SelectedCount => SelectedKeyframes.Count;
    public bool HasClipboard => _clipboard.Count > 0;
    public bool CanPaste => HasSelectedClip && HasClipboard && !IsTrackLocked;

    public string SelectionSummary => SelectedCount switch
    {
        0 => "No selection",
        1 => "1 keyframe",
        _ => $"{SelectedCount} keyframes"
    };

    public long FrameDurationUs =>
        _project is not null && _project.Canvas.Fps > 0
            ? TimeUs.MicrosecondsPerSecond / _project.Canvas.Fps
            : 16_667L;

    public event Action<IReadOnlyList<KeyframeRef>>? SelectionChanged;
    public event EventHandler? VisualsInvalidated;

    public void BindProject(
        Project project,
        CommandHistory commandHistory,
        Action onProjectMutated,
        Action<long>? seekPlayhead = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _commandHistory = commandHistory ?? throw new ArgumentNullException(nameof(commandHistory));
        _onProjectMutated = onProjectMutated;
        _seekPlayhead = seekPlayhead;
        RefreshFromModel();
    }

    public void SelectClip(Track? track, Clip? clip)
    {
        bool clipChanged = !ReferenceEquals(SelectedClip, clip);
        SelectedTrack = track;
        SelectedClip = clip;

        if (clipChanged)
        {
            ClearSelectionInternal(raiseEvent: true);
            ActiveSnapGuideUs = null;
            ActiveSnapLabel = null;
        }

        ClipStartUs = clip?.StartUs ?? 0L;
        ClipDurationUs = clip?.DurationUs ?? 0L;
        ClipLocalPlayheadUs = clip is not null ? Math.Max(0L, GlobalPlayheadUs - clip.StartUs) : 0L;

        RebuildSupportedProperties();
        RefreshFromModel();
    }

    /// <summary>
    /// Fast playhead update path: updates playhead properties and per-row keyed/nav states
    /// WITHOUT rebuilding <see cref="Rows"/> or triggering visual tree rebuilds.
    /// </summary>
    public void SetPlayheadUs(long globalPlayheadUs)
    {
        long clamped = Math.Max(0L, globalPlayheadUs);
        GlobalPlayheadUs = clamped;
        Clip? clip = SelectedClip;
        long localUs = clip is not null ? Math.Max(0L, clamped - clip.StartUs) : 0L;
        ClipLocalPlayheadUs = localUs;

        if (clip is null || Rows.Count == 0)
        {
            return;
        }

        for (int i = 0; i < Rows.Count; i++)
        {
            KeyframeTimelineRowViewModel row = Rows[i];
            AnimationTrack? liveTrack = clip.Animation?.GetTrack(row.PropertyId);
            row.UpdatePlayheadState(localUs, clip, liveTrack);
        }
    }

    /// <summary>
    /// Rebuilds <see cref="Rows"/> on clip change or structural animation mutations.
    /// </summary>
    public void RefreshFromModel()
    {
        Clip? clip = SelectedClip;
        if (clip is null)
        {
            ClipStartUs = 0L;
            ClipDurationUs = 0L;
            ClipLocalPlayheadUs = 0L;
            Rows.Clear();
            TotalKeyframeCount = 0;
            ClearSelectionInternal(raiseEvent: false);
            NotifyRowStateChanged();
            VisualsInvalidated?.Invoke(this, EventArgs.Empty);
            return;
        }

        ClipStartUs = clip.StartUs;
        ClipDurationUs = clip.DurationUs;
        ClipLocalPlayheadUs = Math.Max(0L, GlobalPlayheadUs - clip.StartUs);

        List<(AnimationTrack Track, PropertyDefinition Def)> orderedTracks = [];
        if (clip.Animation is { Tracks.Count: > 0 })
        {
            foreach (AnimationTrack track in clip.Animation.Tracks)
            {
                if (track.Keyframes.Count == 0)
                {
                    continue;
                }

                if (PropertyRegistry.TryGet(track.PropertyId, out PropertyDefinition def))
                {
                    orderedTracks.Add((track, def));
                }
            }

            orderedTracks.Sort(static (a, b) =>
            {
                int oa = PropertyOrderLookup.GetValueOrDefault(a.Def.PropertyId, int.MaxValue);
                int ob = PropertyOrderLookup.GetValueOrDefault(b.Def.PropertyId, int.MaxValue);
                return oa != ob
                    ? oa.CompareTo(ob)
                    : string.Compare(a.Def.DisplayName, b.Def.DisplayName, StringComparison.Ordinal);
            });
        }

        int totalKeys = 0;
        var validRefs = new HashSet<KeyframeRef>();

        // Reuse rows in place when property list matches, or rebuild cleanly when tracks changed.
        bool sameTrackOrder = Rows.Count == orderedTracks.Count;
        if (sameTrackOrder)
        {
            for (int i = 0; i < orderedTracks.Count; i++)
            {
                if (!string.Equals(Rows[i].PropertyId, orderedTracks[i].Def.PropertyId, StringComparison.Ordinal))
                {
                    sameTrackOrder = false;
                    break;
                }
            }
        }

        if (sameTrackOrder)
        {
            for (int i = 0; i < orderedTracks.Count; i++)
            {
                (AnimationTrack track, _) = orderedTracks[i];
                List<Keyframe> snapshot = CloneSortedKeyframes(track);
                totalKeys += snapshot.Count;
                for (int k = 0; k < snapshot.Count; k++)
                {
                    validRefs.Add(new KeyframeRef(track.PropertyId, snapshot[k].Id));
                }

                Rows[i].UpdateKeyframesSnapshot(snapshot);
                Rows[i].UpdatePlayheadState(ClipLocalPlayheadUs, clip, track);
            }
        }
        else
        {
            Rows.Clear();
            for (int i = 0; i < orderedTracks.Count; i++)
            {
                (AnimationTrack track, PropertyDefinition def) = orderedTracks[i];
                List<Keyframe> snapshot = CloneSortedKeyframes(track);
                totalKeys += snapshot.Count;
                for (int k = 0; k < snapshot.Count; k++)
                {
                    validRefs.Add(new KeyframeRef(track.PropertyId, snapshot[k].Id));
                }

                var row = new KeyframeTimelineRowViewModel(
                    def,
                    snapshot,
                    AddOrToggleKeyframeOnRow,
                    JumpToPreviousOnRow,
                    JumpToNextOnRow,
                    ClearPropertyTrack);
                row.UpdatePlayheadState(ClipLocalPlayheadUs, clip, track);
                Rows.Add(row);
            }
        }

        TotalKeyframeCount = totalKeys;

        // Prune any selected keyframes that no longer exist.
        int beforeSelCount = SelectedKeyframes.Count;
        if (beforeSelCount > 0)
        {
            SelectedKeyframes.IntersectWith(validRefs);
            if (SelectedKeyframes.Count != beforeSelCount)
            {
                NotifySelectionChanged();
            }
            else
            {
                UpdateRowSelectionHighlights();
            }
        }
        else
        {
            UpdateRowSelectionHighlights();
        }

        NotifyRowStateChanged();
        VisualsInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public void SelectSingle(KeyframeRef keyframeRef)
    {
        if (SelectedKeyframes.Count == 1 && SelectedKeyframes.Contains(keyframeRef))
        {
            return;
        }

        SelectedKeyframes.Clear();
        SelectedKeyframes.Add(keyframeRef);
        NotifySelectionChanged();
        VisualsInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleSelect(KeyframeRef keyframeRef)
    {
        if (!SelectedKeyframes.Add(keyframeRef))
        {
            SelectedKeyframes.Remove(keyframeRef);
        }

        NotifySelectionChanged();
        VisualsInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public void SelectRange(IEnumerable<KeyframeRef> keyframeRefs, bool additive = false)
    {
        ArgumentNullException.ThrowIfNull(keyframeRefs);

        if (!additive)
        {
            SelectedKeyframes.Clear();
        }

        foreach (KeyframeRef item in keyframeRefs)
        {
            SelectedKeyframes.Add(item);
        }

        NotifySelectionChanged();
        VisualsInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public void ClearSelection()
    {
        if (SelectedKeyframes.Count == 0)
        {
            return;
        }

        ClearSelectionInternal(raiseEvent: true);
        VisualsInvalidated?.Invoke(this, EventArgs.Empty);
    }

    public long ComputeSnappedDelta(long rawDeltaUs, IReadOnlyCollection<KeyframeRef> movingKeys)
    {
        Clip? clip = SelectedClip;
        if (clip?.Animation is null || movingKeys.Count == 0)
        {
            ClearSnapGuide();
            return rawDeltaUs;
        }

        var movingSet = new HashSet<KeyframeRef>(movingKeys);
        var movingTimes = new List<long>(movingKeys.Count);
        long minMovingLocalUs = long.MaxValue;

        foreach (AnimationTrack track in clip.Animation.Tracks)
        {
            for (int i = 0; i < track.Keyframes.Count; i++)
            {
                Keyframe kf = track.Keyframes[i];
                var kref = new KeyframeRef(track.PropertyId, kf.Id);
                if (movingSet.Contains(kref))
                {
                    movingTimes.Add(kf.TimeUs);
                    if (kf.TimeUs < minMovingLocalUs)
                    {
                        minMovingLocalUs = kf.TimeUs;
                    }
                }
            }
        }

        if (movingTimes.Count == 0)
        {
            ClearSnapGuide();
            return rawDeltaUs;
        }

        // Group clamp so no keyframe moves below 0 clip-local microseconds.
        long clampedRawDelta = rawDeltaUs;
        if (minMovingLocalUs + clampedRawDelta < 0L)
        {
            clampedRawDelta = -minMovingLocalUs;
        }

        if (!SnapToPlayhead && !SnapToNearbyKeyframes)
        {
            ClearSnapGuide();
            return clampedRawDelta;
        }

        double pps = Math.Max(1.0, PixelsPerSecond);
        long thresholdUs = (long)Math.Round((Math.Max(1.0, SnapThresholdPx) / pps) * TimeUs.MicrosecondsPerSecond);
        if (thresholdUs <= 0L)
        {
            ClearSnapGuide();
            return clampedRawDelta;
        }

        long bestDist = long.MaxValue;
        long bestCandidateLocalUs = 0L;
        long bestDeltaCorrection = 0L;
        string? bestLabel = null;

        // Candidate 1: Playhead
        if (SnapToPlayhead)
        {
            long targetLocalUs = ClipLocalPlayheadUs;
            for (int i = 0; i < movingTimes.Count; i++)
            {
                long proposed = movingTimes[i] + clampedRawDelta;
                long diff = targetLocalUs - proposed;
                long dist = Math.Abs(diff);
                if (dist <= thresholdUs && dist < bestDist && minMovingLocalUs + clampedRawDelta + diff >= 0L)
                {
                    bestDist = dist;
                    bestCandidateLocalUs = targetLocalUs;
                    bestDeltaCorrection = diff;
                    bestLabel = "Playhead";
                }
            }
        }

        // Candidate 2: Nearby non-moving keyframes across all animated tracks on the clip
        if (SnapToNearbyKeyframes)
        {
            foreach (AnimationTrack track in clip.Animation.Tracks)
            {
                for (int k = 0; k < track.Keyframes.Count; k++)
                {
                    Keyframe stationary = track.Keyframes[k];
                    if (movingSet.Contains(new KeyframeRef(track.PropertyId, stationary.Id)))
                    {
                        continue;
                    }

                    long targetLocalUs = stationary.TimeUs;
                    for (int i = 0; i < movingTimes.Count; i++)
                    {
                        long proposed = movingTimes[i] + clampedRawDelta;
                        long diff = targetLocalUs - proposed;
                        long dist = Math.Abs(diff);
                        if (dist <= thresholdUs && dist < bestDist && minMovingLocalUs + clampedRawDelta + diff >= 0L)
                        {
                            bestDist = dist;
                            bestCandidateLocalUs = targetLocalUs;
                            bestDeltaCorrection = diff;
                            bestLabel = "Keyframe";
                        }
                    }
                }
            }
        }

        if (bestLabel is not null)
        {
            long snappedDelta = clampedRawDelta + bestDeltaCorrection;
            long guideGlobalUs = ClipStartUs + bestCandidateLocalUs;
            ActiveSnapGuideUs = guideGlobalUs;
            ActiveSnapLabel = $"{bestLabel} {TimeUs.Format(guideGlobalUs)}";
            return snappedDelta;
        }

        ClearSnapGuide();
        return clampedRawDelta;
    }

    public void ClearSnapGuide()
    {
        if (ActiveSnapGuideUs is not null || ActiveSnapLabel is not null)
        {
            ActiveSnapGuideUs = null;
            ActiveSnapLabel = null;
        }
    }

    public void CommitMoveSelected(long deltaUs)
    {
        ClearSnapGuide();
        if (_project is null || _commandHistory is null || SelectedClip is null || IsTrackLocked || SelectedKeyframes.Count == 0 || deltaUs == 0L)
        {
            return;
        }

        var cmd = new MoveKeyframesCommand(
            _project,
            SelectedClip,
            SelectedKeyframes.ToList(),
            deltaUs,
            minTimeUs: 0L);

        if (cmd.EffectiveDeltaUs == 0L)
        {
            return;
        }

        _commandHistory.Execute(cmd);
        RefreshFromModel();
        _onProjectMutated?.Invoke();
    }

    public void NudgeSelected(long deltaUs)
    {
        CommitMoveSelected(deltaUs);
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    public void CopySelected()
    {
        if (SelectedClip is null || SelectedKeyframes.Count == 0)
        {
            return;
        }

        IReadOnlyList<KeyframeClipboardItem> captured = KeyframeClipboard.Capture(SelectedClip, SelectedKeyframes);
        if (captured.Count == 0)
        {
            return;
        }

        _clipboard = captured.ToList();
        OnPropertyChanged(nameof(HasClipboard));
        OnPropertyChanged(nameof(CanPaste));
        PasteAtPlayheadCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanPaste))]
    public void PasteAtPlayhead()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || IsTrackLocked || _clipboard.Count == 0)
        {
            return;
        }

        var cmd = new PasteKeyframesCommand(_project, SelectedClip, _clipboard, ClipLocalPlayheadUs);
        if (cmd.PastedKeyframes.Count == 0)
        {
            return;
        }

        _commandHistory.Execute(cmd);
        SelectRange(cmd.PastedKeyframes, additive: false);
        RefreshFromModel();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanMutateSelection))]
    public void DuplicateSelected()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || IsTrackLocked || SelectedKeyframes.Count == 0)
        {
            return;
        }

        var cmd = new DuplicateKeyframesCommand(_project, SelectedClip, SelectedKeyframes.ToList(), DefaultDuplicateOffsetUs);
        if (cmd.CreatedKeyframes.Count == 0)
        {
            return;
        }

        _commandHistory.Execute(cmd);
        SelectRange(cmd.CreatedKeyframes, additive: false);
        RefreshFromModel();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanMutateSelection))]
    public void DeleteSelected()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || IsTrackLocked || SelectedKeyframes.Count == 0)
        {
            return;
        }

        var cmd = new DeleteKeyframesCommand(_project, SelectedClip, SelectedKeyframes.ToList());
        if (cmd.RemovedCount == 0)
        {
            return;
        }

        _commandHistory.Execute(cmd);
        ClearSelectionInternal(raiseEvent: true);
        RefreshFromModel();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void SetSelectedEasing(EasingPreset preset)
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || IsTrackLocked || SelectedKeyframes.Count == 0)
        {
            return;
        }

        (InterpolationMode mode, EasingDefinition easing) = preset switch
        {
            EasingPreset.Linear => (InterpolationMode.Linear, EasingDefinition.Linear),
            EasingPreset.Hold => (InterpolationMode.Hold, EasingDefinition.Hold),
            EasingPreset.EaseIn => (InterpolationMode.CubicBezier, EasingDefinition.EaseIn),
            EasingPreset.EaseOut => (InterpolationMode.CubicBezier, EasingDefinition.EaseOut),
            EasingPreset.EaseInOut => (InterpolationMode.CubicBezier, EasingDefinition.EaseInOut),
            _ => (InterpolationMode.CubicBezier, EasingDefinition.FromPreset(EasingPreset.CustomBezier))
        };

        var cmd = new UpdateKeyframeEasingCommand(
            _project,
            SelectedClip,
            SelectedKeyframes.ToList(),
            mode,
            easing);

        if (cmd.UpdatedCount == 0)
        {
            return;
        }

        _commandHistory.Execute(cmd);
        RefreshFromModel();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void QuickAddTrack(string? propertyId)
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || IsTrackLocked || string.IsNullOrWhiteSpace(propertyId))
        {
            return;
        }

        if (!PropertyRegistry.TryGet(propertyId, out PropertyDefinition def) || !def.IsSupportedByClip(SelectedClip))
        {
            return;
        }

        AnimationEvaluationContext ctx = new(
            GlobalTimeUs: GlobalPlayheadUs,
            ClipStartUs: SelectedClip.StartUs,
            ClipDurationUs: SelectedClip.DurationUs);
        AnimationValue currentValue = AnimationEvaluator.EvaluateClipProperty(SelectedClip, propertyId, ctx);

        var cmd = new AddOrUpdateKeyframeCommand(
            _project,
            SelectedClip,
            propertyId,
            ClipLocalPlayheadUs,
            currentValue);

        _commandHistory.Execute(cmd);
        SelectSingle(new KeyframeRef(propertyId, cmd.ResultKeyframeId));
        RefreshFromModel();
        _onProjectMutated?.Invoke();
    }

    public void ClearPropertyTrack(string propertyId)
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || IsTrackLocked || string.IsNullOrWhiteSpace(propertyId))
        {
            return;
        }

        var cmd = new ClearPropertyTrackCommand(_project, SelectedClip, propertyId);
        _commandHistory.Execute(cmd);

        int removedSel = SelectedKeyframes.RemoveWhere(k => string.Equals(k.PropertyId, propertyId, StringComparison.Ordinal));
        if (removedSel > 0)
        {
            NotifySelectionChanged();
        }

        RefreshFromModel();
        _onProjectMutated?.Invoke();
    }

    private void AddOrToggleKeyframeOnRow(string propertyId)
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || IsTrackLocked)
        {
            return;
        }

        AnimationTrack? track = SelectedClip.Animation?.GetTrack(propertyId);
        Keyframe? existing = track is not null
            ? KeyframeTimelineRowViewModel.FindAtTime(track.Keyframes, ClipLocalPlayheadUs, PlayheadHitToleranceUs)
            : null;

        if (existing is not null)
        {
            var delRef = new KeyframeRef(propertyId, existing.Id);
            var delCmd = new DeleteKeyframesCommand(_project, SelectedClip, [delRef]);
            _commandHistory.Execute(delCmd);
            if (SelectedKeyframes.Remove(delRef))
            {
                NotifySelectionChanged();
            }

            RefreshFromModel();
            _onProjectMutated?.Invoke();
        }
        else
        {
            QuickAddTrack(propertyId);
        }
    }

    private void JumpToPreviousOnRow(string propertyId)
    {
        if (SelectedClip is null || _seekPlayhead is null)
        {
            return;
        }

        AnimationTrack? track = SelectedClip.Animation?.GetTrack(propertyId);
        if (track is null || track.Keyframes.Count == 0)
        {
            return;
        }

        Keyframe? atPlayhead = KeyframeTimelineRowViewModel.FindAtTime(track.Keyframes, ClipLocalPlayheadUs, PlayheadHitToleranceUs);
        long refUs = atPlayhead?.TimeUs ?? ClipLocalPlayheadUs;
        Keyframe? prev = track.FindPrevious(refUs);
        if (prev is not null)
        {
            _seekPlayhead(SelectedClip.StartUs + prev.TimeUs);
        }
    }

    private void JumpToNextOnRow(string propertyId)
    {
        if (SelectedClip is null || _seekPlayhead is null)
        {
            return;
        }

        AnimationTrack? track = SelectedClip.Animation?.GetTrack(propertyId);
        if (track is null || track.Keyframes.Count == 0)
        {
            return;
        }

        Keyframe? atPlayhead = KeyframeTimelineRowViewModel.FindAtTime(track.Keyframes, ClipLocalPlayheadUs, PlayheadHitToleranceUs);
        long refUs = atPlayhead?.TimeUs ?? ClipLocalPlayheadUs;
        Keyframe? next = track.FindNext(refUs);
        if (next is not null)
        {
            _seekPlayhead(SelectedClip.StartUs + next.TimeUs);
        }
    }

    private bool CanMutateSelection() => HasSelection && HasSelectedClip && !IsTrackLocked;

    private void ClearSelectionInternal(bool raiseEvent)
    {
        if (SelectedKeyframes.Count == 0)
        {
            UpdateRowSelectionHighlights();
            return;
        }

        SelectedKeyframes.Clear();
        if (raiseEvent)
        {
            NotifySelectionChanged();
        }
        else
        {
            UpdateSelectionDerivedProperties();
            UpdateRowSelectionHighlights();
        }
    }

    private void NotifySelectionChanged()
    {
        UpdateSelectionDerivedProperties();
        UpdateRowSelectionHighlights();
        SelectionChanged?.Invoke(SelectedKeyframes.ToList());
    }

    private void UpdateSelectionDerivedProperties()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectionSummary));
        CopySelectedCommand.NotifyCanExecuteChanged();
        DuplicateSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
    }

    private void UpdateRowSelectionHighlights()
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            KeyframeTimelineRowViewModel row = Rows[i];
            bool any = false;
            foreach (KeyframeRef sel in SelectedKeyframes)
            {
                if (string.Equals(sel.PropertyId, row.PropertyId, StringComparison.Ordinal))
                {
                    any = true;
                    break;
                }
            }

            row.HasSelectedKeyframes = any;
        }
    }

    private void NotifyRowStateChanged()
    {
        OnPropertyChanged(nameof(HasAnimatedRows));
        OnPropertyChanged(nameof(ShowEmptyNoClip));
        OnPropertyChanged(nameof(ShowEmptyNoKeyframes));
        OnPropertyChanged(nameof(HasCustomQuickAddSuggestions));
        OnPropertyChanged(nameof(CanQuickAddTransform));
        OnPropertyChanged(nameof(KeyframeCountBadge));
    }

    private void RebuildSupportedProperties()
    {
        SupportedProperties.Clear();
        QuickAddSuggestions.Clear();

        if (SelectedClip is null)
        {
            return;
        }

        IReadOnlyList<PropertyDefinition> supported = PropertyRegistry.GetSupportedProperties(SelectedClip);
        for (int i = 0; i < supported.Count; i++)
        {
            PropertyDefinition def = supported[i];
            var opt = new QuickAddPropertyOption(def.PropertyId, def.DisplayName, def.Category);
            SupportedProperties.Add(opt);
            if (QuickAddSuggestions.Count < 3)
            {
                QuickAddSuggestions.Add(opt);
            }
        }
    }

    private static List<Keyframe> CloneSortedKeyframes(AnimationTrack track)
    {
        var snapshot = new List<Keyframe>(track.Keyframes.Count);
        for (int i = 0; i < track.Keyframes.Count; i++)
        {
            snapshot.Add(track.Keyframes[i].Clone());
        }

        if (snapshot.Count > 1)
        {
            snapshot.Sort(static (a, b) => a.TimeUs.CompareTo(b.TimeUs));
        }

        return snapshot;
    }

    private static Dictionary<string, int> BuildPropertyOrderLookup()
    {
        var map = new Dictionary<string, int>(PropertyRegistry.All.Count, StringComparer.Ordinal);
        for (int i = 0; i < PropertyRegistry.All.Count; i++)
        {
            map[PropertyRegistry.All[i].PropertyId] = i;
        }

        return map;
    }

    public static string FormatAnimationValue(PropertyDefinition? def, AnimationValue value)
    {
        string unit = def?.Unit ?? string.Empty;
        return value.Type switch
        {
            PropertyValueType.Float => string.IsNullOrEmpty(unit)
                ? string.Create(CultureInfo.InvariantCulture, $"{value.FloatValue ?? 0.0:0.##}")
                : string.Create(CultureInfo.InvariantCulture, $"{value.FloatValue ?? 0.0:0.##}{unit}"),

            PropertyValueType.Vector2 => string.IsNullOrEmpty(unit)
                ? string.Create(CultureInfo.InvariantCulture, $"({value.X ?? 0.0:0.##}, {value.Y ?? 0.0:0.##})")
                : string.Create(CultureInfo.InvariantCulture, $"({value.X ?? 0.0:0.##}, {value.Y ?? 0.0:0.##}){unit}"),

            PropertyValueType.Color => value.ColorHex ?? "#FFFFFF",
            PropertyValueType.Bool => (value.BoolValue ?? false) ? "On" : "Off",
            PropertyValueType.Enum => value.EnumValue ?? string.Empty,
            _ => string.Empty
        };
    }

    public static string FormatEasingSummary(Keyframe kf)
    {
        if (kf.Interpolation == InterpolationMode.Hold || kf.Easing.Preset == EasingPreset.Hold)
        {
            return "Hold / Step";
        }

        if (kf.Interpolation == InterpolationMode.Linear || kf.Easing.Preset == EasingPreset.Linear)
        {
            return "Linear";
        }

        return kf.Easing.Preset switch
        {
            EasingPreset.EaseIn => "Ease In",
            EasingPreset.EaseOut => "Ease Out",
            EasingPreset.EaseInOut => "Ease In Out",
            EasingPreset.CustomBezier => string.Create(
                CultureInfo.InvariantCulture,
                $"Custom Bezier ({kf.Easing.X1:0.##}, {kf.Easing.Y1:0.##}, {kf.Easing.X2:0.##}, {kf.Easing.Y2:0.##})"),
            _ => kf.Interpolation.ToString()
        };
    }
}
