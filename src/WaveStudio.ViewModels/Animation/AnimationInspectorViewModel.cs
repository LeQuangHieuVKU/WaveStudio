using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.ViewModels.Animation;

public sealed partial class AnimatedPropertyRowViewModel : ObservableObject
{
    private readonly AnimationInspectorViewModel _owner;
    private readonly PropertyDefinition _definition;

    public AnimatedPropertyRowViewModel(AnimationInspectorViewModel owner, PropertyDefinition definition)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
    }

    public PropertyDefinition Definition => _definition;
    public string PropertyId => _definition.PropertyId;
    public string DisplayName => _definition.DisplayName;
    public PropertyCategory Category => _definition.Category;
    public PropertyValueType ValueType => _definition.ValueType;
    public string Unit => _definition.Unit;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyframeCountBadge))]
    private bool _hasKeyframes;

    [ObservableProperty]
    private bool _isKeyedAtPlayhead;

    [ObservableProperty]
    private bool _hasPreviousKeyframe;

    [ObservableProperty]
    private bool _hasNextKeyframe;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyframeCountBadge))]
    private int _keyframeCount;

    [ObservableProperty]
    private string _currentValueDisplay = string.Empty;

    [ObservableProperty]
    private bool _isSelected;

    public string KeyframeCountBadge => KeyframeCount > 0 ? KeyframeCount.ToString(CultureInfo.InvariantCulture) : string.Empty;

    public void RefreshState(Clip clip, AnimationEvaluationContext ctx, bool isSelected, long toleranceUs)
    {
        long localUs = ctx.ClipLocalUs;
        AnimationValue evaluated = AnimationEvaluator.EvaluateClipProperty(clip, PropertyId, ctx);
        CurrentValueDisplay = FormatValue(evaluated, _definition);

        AnimationTrack? track = clip.Animation?.GetTrack(PropertyId);
        if (track is not null && track.Keyframes.Count > 0)
        {
            KeyframeCount = track.Keyframes.Count;
            HasKeyframes = true;
            IsKeyedAtPlayhead = track.FindAtTime(localUs, toleranceUs) is not null;
            HasPreviousKeyframe = track.FindPrevious(Math.Max(0L, localUs - toleranceUs)) is not null;
            HasNextKeyframe = track.FindNext(localUs + toleranceUs) is not null;
        }
        else
        {
            KeyframeCount = 0;
            HasKeyframes = false;
            IsKeyedAtPlayhead = false;
            HasPreviousKeyframe = false;
            HasNextKeyframe = false;
        }

        IsSelected = isSelected;
    }

    [RelayCommand]
    private void ToggleKeyframe() => _owner.ToggleKeyframeForProperty(PropertyId);

    [RelayCommand]
    private void PrevKeyframe() => _owner.JumpToPreviousKeyframe(PropertyId);

    [RelayCommand]
    private void NextKeyframe() => _owner.JumpToNextKeyframe(PropertyId);

    [RelayCommand]
    private void ClearTrack() => _owner.ClearPropertyTrack(PropertyId);

    [RelayCommand]
    private void SelectProperty() => _owner.SelectProperty(PropertyId);

    internal static string FormatValue(AnimationValue value, PropertyDefinition def) => value.Type switch
    {
        PropertyValueType.Float => FormatFloat(value.FloatValue ?? 0.0, def),
        PropertyValueType.Vector2 => FormatVector2(value.X ?? 0.0, value.Y ?? 0.0, def),
        PropertyValueType.Color => value.ColorHex ?? "#FFFFFF",
        PropertyValueType.Bool => (value.BoolValue ?? false) ? "On" : "Off",
        PropertyValueType.Enum => value.EnumValue ?? string.Empty,
        _ => string.Empty
    };

    private static string FormatFloat(double v, PropertyDefinition def)
    {
        if (string.Equals(def.PropertyId, "transform.opacity", StringComparison.Ordinal) ||
            string.Equals(def.PropertyId, "effect.beatFlash.intensity", StringComparison.Ordinal))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{v * 100.0:F0}%");
        }

        if (string.Equals(def.Unit, "deg", StringComparison.OrdinalIgnoreCase))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{v:F1}°");
        }

        if (string.Equals(def.Unit, "px", StringComparison.OrdinalIgnoreCase))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{v:F1}px");
        }

        if (string.Equals(def.Unit, "pt", StringComparison.OrdinalIgnoreCase))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{v:F0}pt");
        }

        if (!string.IsNullOrEmpty(def.Unit))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{v:F2}{def.Unit}");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{v:F2}");
    }

    private static string FormatVector2(double x, double y, PropertyDefinition def)
    {
        if (string.Equals(def.PropertyId, "transform.scale", StringComparison.Ordinal))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{x * 100.0:F0}%, {y * 100.0:F0}%");
        }

        if (string.Equals(def.Unit, "deg", StringComparison.OrdinalIgnoreCase))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{x:F1}°, {y:F1}°");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{x:F2}, {y:F2}");
    }
}

public sealed partial class AnimationInspectorViewModel : ObservableObject
{
    public const long KeyframeMatchToleranceUs = 10_000;

    private Project? _project;
    private Clip? _selectedClip;
    private CommandHistory? _commandHistory;
    private Action? _onProjectMutated;
    private Action<long>? _seekPlayhead;

    private readonly List<KeyframeRef> _selectedKeyframes = [];
    private readonly Dictionary<string, AnimatedPropertyRowViewModel> _rowsById = new(StringComparer.Ordinal);
    private string? _lastPopulatedClipSignature;
    private bool _syncingEasing;

    public event Action<string>? PropertyFocused;

    public IReadOnlyList<InterpolationMode> AvailableInterpolationModes { get; } =
    [
        InterpolationMode.Linear,
        InterpolationMode.CubicBezier,
        InterpolationMode.Hold
    ];

    public IReadOnlyList<EasingPreset> AvailableEasingPresets { get; } =
    [
        EasingPreset.Linear,
        EasingPreset.EaseIn,
        EasingPreset.EaseOut,
        EasingPreset.EaseInOut,
        EasingPreset.CustomBezier,
        EasingPreset.Hold
    ];

    public ObservableCollection<AnimatedPropertyRowViewModel> TransformProperties { get; } = [];
    public ObservableCollection<AnimatedPropertyRowViewModel> AppearanceProperties { get; } = [];
    public ObservableCollection<AnimatedPropertyRowViewModel> EffectProperties { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClipLocalTimeUs))]
    [NotifyPropertyChangedFor(nameof(PlayheadTimeDisplay))]
    private long _globalPlayheadUs;

    public long ClipLocalTimeUs => _selectedClip is null ? 0L : Math.Max(0L, GlobalPlayheadUs - _selectedClip.StartUs);

    public string PlayheadTimeDisplay => TimeUs.Format(GlobalPlayheadUs);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutoKeyModeLabel))]
    [NotifyPropertyChangedFor(nameof(AutoKeyBehaviorHint))]
    private bool _isAutoKeyframeEnabled;

    public string AutoKeyModeLabel => IsAutoKeyframeEnabled ? "AUTO-KEY ON" : "STATIC MODE";

    public string AutoKeyBehaviorHint => IsAutoKeyframeEnabled
        ? "Edits record/update keyframes at playhead"
        : "Edits update base value (or existing key at playhead)";

    public bool HasTransformProperties => TransformProperties.Count > 0;
    public bool HasAppearanceProperties => AppearanceProperties.Count > 0;
    public bool HasEffectProperties => EffectProperties.Count > 0;
    public bool HasAnySupportedProperties => HasTransformProperties || HasAppearanceProperties || HasEffectProperties;

    [ObservableProperty]
    private int _totalKeyframeCount;

    [ObservableProperty]
    private bool _hasAnyKeyframes;

    [ObservableProperty]
    private string? _selectedPropertyId;

    [ObservableProperty]
    private string _selectedAnimatedPropertyName = "Position";

    [ObservableProperty]
    private IReadOnlyList<long> _selectedPropertyKeyframeTimesUs = [];

    [ObservableProperty]
    private long _selectedPropertyDurationUs = 1_000_000L;

    [ObservableProperty]
    private long _selectedPropertyPlayheadLocalUs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCurveEditable))]
    [NotifyPropertyChangedFor(nameof(IsCurveReadOnly))]
    private bool _hasSelectedKeyframe;

    [ObservableProperty]
    private int _selectedKeyframeCount;

    [ObservableProperty]
    private string _selectedKeyframeSummary = "Select a keyframe to edit easing";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCurveEditable))]
    [NotifyPropertyChangedFor(nameof(IsCurveReadOnly))]
    private InterpolationMode _selectedInterpolationMode = InterpolationMode.CubicBezier;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCurveEditable))]
    [NotifyPropertyChangedFor(nameof(IsCurveReadOnly))]
    [NotifyPropertyChangedFor(nameof(IsCurveLinear))]
    [NotifyPropertyChangedFor(nameof(IsCurveEaseIn))]
    [NotifyPropertyChangedFor(nameof(IsCurveEaseOut))]
    [NotifyPropertyChangedFor(nameof(IsCurveEaseInOut))]
    [NotifyPropertyChangedFor(nameof(IsCurveHold))]
    [NotifyPropertyChangedFor(nameof(IsCurveCustomBezier))]
    private EasingPreset _selectedEasingPreset = EasingPreset.EaseInOut;

    public bool IsCurveLinear => SelectedEasingPreset == EasingPreset.Linear;
    public bool IsCurveEaseIn => SelectedEasingPreset == EasingPreset.EaseIn;
    public bool IsCurveEaseOut => SelectedEasingPreset == EasingPreset.EaseOut;
    public bool IsCurveEaseInOut => SelectedEasingPreset == EasingPreset.EaseInOut;
    public bool IsCurveHold => SelectedEasingPreset == EasingPreset.Hold;
    public bool IsCurveCustomBezier => SelectedEasingPreset == EasingPreset.CustomBezier;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BezierPointsReadout))]
    private double _bezierX1 = 0.42;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BezierPointsReadout))]
    private double _bezierY1 = 0.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BezierPointsReadout))]
    private double _bezierX2 = 0.58;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BezierPointsReadout))]
    private double _bezierY2 = 1.0;

    public bool IsCurveReadOnly =>
        !HasSelectedKeyframe ||
        SelectedInterpolationMode is InterpolationMode.Hold or InterpolationMode.Linear ||
        SelectedEasingPreset is EasingPreset.Hold or EasingPreset.Linear;

    public bool IsCurveEditable => !IsCurveReadOnly;

    public string BezierPointsReadout =>
        string.Create(CultureInfo.InvariantCulture, $"P1({BezierX1:F2}, {BezierY1:F2})  P2({BezierX2:F2}, {BezierY2:F2})");

    public IReadOnlyList<KeyframeRef> SelectedKeyframes => _selectedKeyframes;

    public void BindProject(
        Project project,
        CommandHistory commandHistory,
        Action onProjectMutated,
        Action<long>? seekPlayhead = null)
    {
        _project = project;
        _commandHistory = commandHistory;
        _onProjectMutated = onProjectMutated;
        _seekPlayhead = seekPlayhead;
        RefreshFromModel();
    }

    public void SelectClip(Clip? clip)
    {
        bool clipChanged = !ReferenceEquals(_selectedClip, clip);
        _selectedClip = clip;

        if (clipChanged)
        {
            _selectedKeyframes.Clear();
            SelectedPropertyId = null;
        }

        RebuildPropertyRowsIfNeeded(force: clipChanged);
        OnPropertyChanged(nameof(ClipLocalTimeUs));
        RefreshRowStates();
        SyncEasingEditorFromCurrentSelection();
        RefreshSelectedPropertyMiniStrip();
    }

    public void UpdatePlayhead(long globalPlayheadUs)
    {
        long clamped = Math.Max(0L, globalPlayheadUs);
        if (GlobalPlayheadUs != clamped)
        {
            GlobalPlayheadUs = clamped;
        }

        // Fast path: update row values & key indicators without rebuilding ObservableCollections.
        RefreshRowStates();
        RefreshSelectedPropertyMiniStrip();
    }

    public void RefreshFromModel()
    {
        RebuildPropertyRowsIfNeeded(force: false);
        RefreshRowStates();
        RevalidateSelectionAndSyncEasing();
        RefreshSelectedPropertyMiniStrip();
    }

    public void SyncSelectionFromTimeline(IReadOnlyList<KeyframeRef> selectedKeys)
    {
        _selectedKeyframes.Clear();

        if (_selectedClip?.Animation is not null && selectedKeys is not null)
        {
            var seen = new HashSet<(string, string)>();
            for (int i = 0; i < selectedKeys.Count; i++)
            {
                KeyframeRef key = selectedKeys[i];
                if (!seen.Add((key.PropertyId, key.KeyframeId)))
                {
                    continue;
                }

                AnimationTrack? track = _selectedClip.Animation.GetTrack(key.PropertyId);
                if (track?.Keyframes.Any(k => string.Equals(k.Id, key.KeyframeId, StringComparison.Ordinal)) == true)
                {
                    _selectedKeyframes.Add(key);
                }
            }
        }

        if (_selectedKeyframes.Count > 0)
        {
            SelectedPropertyId = _selectedKeyframes[0].PropertyId;
        }

        SyncEasingEditorFromCurrentSelection();
        UpdateRowSelectionFlags();
        RefreshSelectedPropertyMiniStrip();
    }

    public bool RecordOrSetProperty(string propertyId, AnimationValue value, string? description = null)
    {
        if (_project is null || _commandHistory is null || _selectedClip is null)
        {
            return false;
        }

        if (!PropertyRegistry.TryGet(propertyId, out PropertyDefinition def) || !def.IsSupportedByClip(_selectedClip))
        {
            return false;
        }

        (InterpolationMode defaultInterp, EasingDefinition defaultEasing) = ResolveDefaultInterpolationForNewKey(def);

        var cmd = new SetAnimatedPropertyValueCommand(
            _project,
            _selectedClip,
            propertyId,
            value,
            ClipLocalTimeUs,
            IsAutoKeyframeEnabled,
            KeyframeMatchToleranceUs,
            defaultInterp,
            defaultEasing,
            description);

        _commandHistory.Execute(cmd);

        if (cmd.DidWriteKeyframe && !string.IsNullOrEmpty(cmd.WrittenKeyframeId))
        {
            SelectSingleKeyframeInternal(new KeyframeRef(propertyId, cmd.WrittenKeyframeId));
        }

        RefreshFromModel();
        _onProjectMutated?.Invoke();
        return true;
    }

    [RelayCommand]
    public void ToggleKeyframeForProperty(string propertyId)
    {
        if (_project is null || _commandHistory is null || _selectedClip is null)
        {
            return;
        }

        if (!PropertyRegistry.TryGet(propertyId, out PropertyDefinition def) || !def.IsSupportedByClip(_selectedClip))
        {
            return;
        }

        long localUs = ClipLocalTimeUs;
        AnimationTrack? existingTrack = _selectedClip.Animation?.GetTrack(propertyId);
        Keyframe? existing = existingTrack?.FindAtTime(localUs, KeyframeMatchToleranceUs);

        if (existing is not null)
        {
            var deleteCmd = new DeleteKeyframesCommand(
                _project,
                _selectedClip,
                [new KeyframeRef(propertyId, existing.Id)],
                $"Remove {def.DisplayName} Keyframe on '{_selectedClip.Name}'");
            _commandHistory.Execute(deleteCmd);
        }
        else
        {
            AnimationEvaluationContext ctx = CreateEvaluationContext(_selectedClip);
            AnimationValue currentVal = AnimationEvaluator.EvaluateClipProperty(_selectedClip, propertyId, ctx);
            (InterpolationMode interp, EasingDefinition easing) = ResolveDefaultInterpolationForNewKey(def);

            var addCmd = new AddOrUpdateKeyframeCommand(
                _project,
                _selectedClip,
                propertyId,
                localUs,
                currentVal,
                interp,
                easing,
                $"Add {def.DisplayName} Keyframe on '{_selectedClip.Name}'");
            _commandHistory.Execute(addCmd);
            SelectSingleKeyframeInternal(new KeyframeRef(propertyId, addCmd.ResultKeyframeId));
        }

        SelectedPropertyId = propertyId;
        RefreshFromModel();
        _onProjectMutated?.Invoke();
    }

    public void JumpToPreviousKeyframe(string propertyId)
    {
        if (_selectedClip is null || _seekPlayhead is null)
        {
            return;
        }

        AnimationTrack? track = _selectedClip.Animation?.GetTrack(propertyId);
        if (track is null || track.Keyframes.Count == 0)
        {
            return;
        }

        long searchBeforeUs = Math.Max(0L, ClipLocalTimeUs - KeyframeMatchToleranceUs);
        Keyframe? prev = track.FindPrevious(searchBeforeUs);
        if (prev is not null)
        {
            _seekPlayhead(_selectedClip.StartUs + prev.TimeUs);
            SelectSingleKeyframeInternal(new KeyframeRef(propertyId, prev.Id));
            SyncEasingEditorFromCurrentSelection();
            UpdateRowSelectionFlags();
        }
    }

    public void JumpToNextKeyframe(string propertyId)
    {
        if (_selectedClip is null || _seekPlayhead is null)
        {
            return;
        }

        AnimationTrack? track = _selectedClip.Animation?.GetTrack(propertyId);
        if (track is null || track.Keyframes.Count == 0)
        {
            return;
        }

        long searchAfterUs = ClipLocalTimeUs + KeyframeMatchToleranceUs;
        Keyframe? next = track.FindNext(searchAfterUs);
        if (next is not null)
        {
            _seekPlayhead(_selectedClip.StartUs + next.TimeUs);
            SelectSingleKeyframeInternal(new KeyframeRef(propertyId, next.Id));
            SyncEasingEditorFromCurrentSelection();
            UpdateRowSelectionFlags();
        }
    }

    public void ClearPropertyTrack(string propertyId)
    {
        if (_project is null || _commandHistory is null || _selectedClip is null)
        {
            return;
        }

        _commandHistory.Execute(new ClearPropertyTrackCommand(_project, _selectedClip, propertyId));
        _selectedKeyframes.RemoveAll(k => string.Equals(k.PropertyId, propertyId, StringComparison.Ordinal));
        RefreshFromModel();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void ClearAllKeyframes()
    {
        if (_project is null || _commandHistory is null || _selectedClip is null)
        {
            return;
        }

        _commandHistory.Execute(new ClearClipAnimationCommand(_project, _selectedClip));
        _selectedKeyframes.Clear();
        RefreshFromModel();
        _onProjectMutated?.Invoke();
    }

    public void SelectProperty(string propertyId)
    {
        if (string.IsNullOrWhiteSpace(propertyId))
        {
            return;
        }

        SelectedPropertyId = propertyId;
        PropertyFocused?.Invoke(propertyId);

        if (_selectedClip?.Animation?.GetTrack(propertyId) is { Keyframes.Count: > 0 } track)
        {
            long localUs = ClipLocalTimeUs;
            Keyframe? target = track.FindAtTime(localUs, KeyframeMatchToleranceUs)
                ?? track.FindPrevious(localUs)
                ?? track.Keyframes[0];

            SelectSingleKeyframeInternal(new KeyframeRef(propertyId, target.Id));
        }
        else
        {
            _selectedKeyframes.Clear();
        }

        SyncEasingEditorFromCurrentSelection();
        UpdateRowSelectionFlags();
        RefreshSelectedPropertyMiniStrip();
    }

    [RelayCommand]
    public void SelectCurvePreset(string? presetName)
    {
        if (string.IsNullOrWhiteSpace(presetName))
        {
            return;
        }

        string normalized = presetName.Trim().Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal);

        EasingPreset preset;
        if (string.Equals(normalized, "custom", StringComparison.OrdinalIgnoreCase))
        {
            preset = EasingPreset.CustomBezier;
        }
        else if (!Enum.TryParse(normalized, ignoreCase: true, out preset))
        {
            return;
        }

        SelectedEasingPreset = preset;
    }

    [RelayCommand]
    public void ToggleSelectedPropertyKeyframe()
    {
        string? propId = ResolveEffectiveSelectedPropertyId();
        if (!string.IsNullOrWhiteSpace(propId))
        {
            ToggleKeyframeForProperty(propId);
        }
    }

    [RelayCommand]
    public void JumpToSelectedPropertyPrevKeyframe()
    {
        string? propId = ResolveEffectiveSelectedPropertyId();
        if (!string.IsNullOrWhiteSpace(propId))
        {
            JumpToPreviousKeyframe(propId);
        }
    }

    [RelayCommand]
    public void JumpToSelectedPropertyNextKeyframe()
    {
        string? propId = ResolveEffectiveSelectedPropertyId();
        if (!string.IsNullOrWhiteSpace(propId))
        {
            JumpToNextKeyframe(propId);
        }
    }

    [RelayCommand]
    public void ClearSelectedPropertyTrack()
    {
        string? propId = ResolveEffectiveSelectedPropertyId();
        if (!string.IsNullOrWhiteSpace(propId))
        {
            ClearPropertyTrack(propId);
        }
    }

    [RelayCommand]
    public void CommitEasing()
    {
        if (_project is null || _commandHistory is null || _selectedClip is null || _selectedKeyframes.Count == 0)
        {
            return;
        }

        (InterpolationMode interp, EasingDefinition easing) = BuildCurrentEasingSelection();

        // Skip no-op commits to keep Undo stack clean.
        if (!WouldEasingChangeAnySelectedKeyframe(interp, easing))
        {
            return;
        }

        _commandHistory.Execute(new UpdateKeyframeEasingCommand(
            _project,
            _selectedClip,
            _selectedKeyframes,
            interp,
            easing));

        RefreshFromModel();
        _onProjectMutated?.Invoke();
    }

    public AnimationEvaluationContext CreateEvaluationContext(Clip clip) => new(
        GlobalTimeUs: GlobalPlayheadUs,
        ClipStartUs: clip.StartUs,
        ClipDurationUs: clip.DurationUs);

    public (InterpolationMode Interpolation, EasingDefinition Easing) BuildCurrentEasingSelection()
    {
        if (SelectedEasingPreset == EasingPreset.Hold || SelectedInterpolationMode == InterpolationMode.Hold)
        {
            return (InterpolationMode.Hold, EasingDefinition.Hold);
        }

        if (SelectedEasingPreset == EasingPreset.Linear || SelectedInterpolationMode == InterpolationMode.Linear)
        {
            return (InterpolationMode.Linear, EasingDefinition.Linear);
        }

        EasingDefinition easing = SelectedEasingPreset == EasingPreset.CustomBezier
            ? EasingDefinition.Custom(BezierX1, BezierY1, BezierX2, BezierY2)
            : new EasingDefinition
            {
                Preset = SelectedEasingPreset,
                X1 = BezierX1,
                Y1 = BezierY1,
                X2 = BezierX2,
                Y2 = BezierY2
            };

        return (InterpolationMode.CubicBezier, easing);
    }

    partial void OnSelectedEasingPresetChanged(EasingPreset value)
    {
        if (_syncingEasing)
        {
            return;
        }

        _syncingEasing = true;
        try
        {
            SelectedInterpolationMode = value switch
            {
                EasingPreset.Hold => InterpolationMode.Hold,
                EasingPreset.Linear => InterpolationMode.Linear,
                _ => InterpolationMode.CubicBezier
            };

            if (value != EasingPreset.CustomBezier)
            {
                EasingDefinition preset = EasingDefinition.FromPreset(value);
                BezierX1 = preset.X1;
                BezierY1 = preset.Y1;
                BezierX2 = preset.X2;
                BezierY2 = preset.Y2;
            }
        }
        finally
        {
            _syncingEasing = false;
        }

        if (HasSelectedKeyframe)
        {
            CommitEasing();
        }
    }

    partial void OnSelectedInterpolationModeChanged(InterpolationMode value)
    {
        if (_syncingEasing)
        {
            return;
        }

        _syncingEasing = true;
        try
        {
            switch (value)
            {
                case InterpolationMode.Hold:
                    SelectedEasingPreset = EasingPreset.Hold;
                    break;
                case InterpolationMode.Linear:
                    SelectedEasingPreset = EasingPreset.Linear;
                    BezierX1 = 0.0;
                    BezierY1 = 0.0;
                    BezierX2 = 1.0;
                    BezierY2 = 1.0;
                    break;
                case InterpolationMode.CubicBezier:
                    if (SelectedEasingPreset is EasingPreset.Hold or EasingPreset.Linear)
                    {
                        SelectedEasingPreset = EasingPreset.EaseInOut;
                        EasingDefinition def = EasingDefinition.EaseInOut;
                        BezierX1 = def.X1;
                        BezierY1 = def.Y1;
                        BezierX2 = def.X2;
                        BezierY2 = def.Y2;
                    }
                    break;
            }
        }
        finally
        {
            _syncingEasing = false;
        }

        if (HasSelectedKeyframe)
        {
            CommitEasing();
        }
    }

    partial void OnBezierX1Changed(double value)
    {
        double clamped = double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.0;
        if (Math.Abs(clamped - value) > 1e-9)
        {
            _bezierX1 = clamped;
            OnPropertyChanged(nameof(BezierX1));
        }

        PromoteToCustomBezierOnUserEdit();
    }

    partial void OnBezierY1Changed(double value)
    {
        double clamped = double.IsFinite(value) ? Math.Clamp(value, -2.0, 3.0) : 0.0;
        if (Math.Abs(clamped - value) > 1e-9)
        {
            _bezierY1 = clamped;
            OnPropertyChanged(nameof(BezierY1));
        }

        PromoteToCustomBezierOnUserEdit();
    }

    partial void OnBezierX2Changed(double value)
    {
        double clamped = double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 1.0;
        if (Math.Abs(clamped - value) > 1e-9)
        {
            _bezierX2 = clamped;
            OnPropertyChanged(nameof(BezierX2));
        }

        PromoteToCustomBezierOnUserEdit();
    }

    partial void OnBezierY2Changed(double value)
    {
        double clamped = double.IsFinite(value) ? Math.Clamp(value, -2.0, 3.0) : 1.0;
        if (Math.Abs(clamped - value) > 1e-9)
        {
            _bezierY2 = clamped;
            OnPropertyChanged(nameof(BezierY2));
        }

        PromoteToCustomBezierOnUserEdit();
    }

    private void PromoteToCustomBezierOnUserEdit()
    {
        if (_syncingEasing)
        {
            return;
        }

        _syncingEasing = true;
        try
        {
            SelectedInterpolationMode = InterpolationMode.CubicBezier;
            SelectedEasingPreset = EasingPreset.CustomBezier;
        }
        finally
        {
            _syncingEasing = false;
        }
    }

    private void SelectSingleKeyframeInternal(KeyframeRef keyRef)
    {
        _selectedKeyframes.Clear();
        _selectedKeyframes.Add(keyRef);
        SelectedPropertyId = keyRef.PropertyId;
    }

    private (InterpolationMode Interpolation, EasingDefinition Easing) ResolveDefaultInterpolationForNewKey(PropertyDefinition def)
    {
        if (def.ValueType is PropertyValueType.Bool or PropertyValueType.Enum ||
            !def.AllowedInterpolations.Contains(InterpolationMode.CubicBezier))
        {
            return (InterpolationMode.Hold, EasingDefinition.Hold);
        }

        return BuildCurrentEasingSelection();
    }

    private void RebuildPropertyRowsIfNeeded(bool force)
    {
        string? signature = _selectedClip is null
            ? null
            : $"{_selectedClip.Id}|{_selectedClip.Type}|{_selectedClip.Effect?.Kind}";

        if (!force && string.Equals(signature, _lastPopulatedClipSignature, StringComparison.Ordinal))
        {
            return;
        }

        _lastPopulatedClipSignature = signature;
        TransformProperties.Clear();
        AppearanceProperties.Clear();
        EffectProperties.Clear();
        _rowsById.Clear();

        if (_selectedClip is not null)
        {
            IReadOnlyList<PropertyDefinition> supported = PropertyRegistry.GetSupportedProperties(_selectedClip);
            for (int i = 0; i < supported.Count; i++)
            {
                PropertyDefinition def = supported[i];
                var row = new AnimatedPropertyRowViewModel(this, def);
                _rowsById[def.PropertyId] = row;

                switch (def.Category)
                {
                    case PropertyCategory.Transform:
                        TransformProperties.Add(row);
                        break;
                    case PropertyCategory.Appearance:
                        AppearanceProperties.Add(row);
                        break;
                    case PropertyCategory.Effects:
                        EffectProperties.Add(row);
                        break;
                }
            }
        }

        OnPropertyChanged(nameof(HasTransformProperties));
        OnPropertyChanged(nameof(HasAppearanceProperties));
        OnPropertyChanged(nameof(HasEffectProperties));
        OnPropertyChanged(nameof(HasAnySupportedProperties));
    }

    private void RefreshRowStates()
    {
        if (_selectedClip is null)
        {
            TotalKeyframeCount = 0;
            HasAnyKeyframes = false;
            return;
        }

        AnimationEvaluationContext ctx = CreateEvaluationContext(_selectedClip);
        int total = 0;

        foreach (AnimatedPropertyRowViewModel row in _rowsById.Values)
        {
            bool selected = string.Equals(row.PropertyId, SelectedPropertyId, StringComparison.Ordinal);
            row.RefreshState(_selectedClip, ctx, selected, KeyframeMatchToleranceUs);
            total += row.KeyframeCount;
        }

        TotalKeyframeCount = total;
        HasAnyKeyframes = total > 0;
    }

    private void UpdateRowSelectionFlags()
    {
        foreach (AnimatedPropertyRowViewModel row in _rowsById.Values)
        {
            row.IsSelected = string.Equals(row.PropertyId, SelectedPropertyId, StringComparison.Ordinal);
        }
    }

    private void RevalidateSelectionAndSyncEasing()
    {
        if (_selectedClip?.Animation is null)
        {
            _selectedKeyframes.Clear();
        }
        else
        {
            _selectedKeyframes.RemoveAll(k =>
            {
                AnimationTrack? track = _selectedClip.Animation.GetTrack(k.PropertyId);
                return track?.Keyframes.Any(kf => string.Equals(kf.Id, k.KeyframeId, StringComparison.Ordinal)) != true;
            });
        }

        SyncEasingEditorFromCurrentSelection();
        UpdateRowSelectionFlags();
        RefreshSelectedPropertyMiniStrip();
    }

    private void SyncEasingEditorFromCurrentSelection()
    {
        SelectedKeyframeCount = _selectedKeyframes.Count;
        HasSelectedKeyframe = _selectedKeyframes.Count > 0;

        if (_selectedClip?.Animation is null || _selectedKeyframes.Count == 0)
        {
            SelectedKeyframeSummary = "Select a keyframe to edit easing";
            return;
        }

        KeyframeRef primaryRef = _selectedKeyframes[0];
        AnimationTrack? track = _selectedClip.Animation.GetTrack(primaryRef.PropertyId);
        Keyframe? primary = track?.Keyframes.FirstOrDefault(k => string.Equals(k.Id, primaryRef.KeyframeId, StringComparison.Ordinal));
        if (primary is null)
        {
            HasSelectedKeyframe = false;
            SelectedKeyframeCount = 0;
            SelectedKeyframeSummary = "Select a keyframe to edit easing";
            return;
        }

        string propLabel = PropertyRegistry.TryGet(primaryRef.PropertyId, out PropertyDefinition def)
            ? def.DisplayName
            : primaryRef.PropertyId;

        SelectedKeyframeSummary = _selectedKeyframes.Count == 1
            ? $"{propLabel} @ {TimeUs.Format(_selectedClip.StartUs + primary.TimeUs)}"
            : $"{_selectedKeyframes.Count} keyframes selected";

        _syncingEasing = true;
        try
        {
            SelectedInterpolationMode = primary.Interpolation;
            SelectedEasingPreset = primary.Interpolation switch
            {
                InterpolationMode.Hold => EasingPreset.Hold,
                InterpolationMode.Linear => EasingPreset.Linear,
                _ => primary.Easing?.Preset ?? EasingPreset.EaseInOut
            };

            EasingDefinition easing = primary.Easing ?? EasingDefinition.EaseInOut;
            BezierX1 = easing.X1;
            BezierY1 = easing.Y1;
            BezierX2 = easing.X2;
            BezierY2 = easing.Y2;
        }
        finally
        {
            _syncingEasing = false;
        }
    }

    private string? ResolveEffectiveSelectedPropertyId()
    {
        if (!string.IsNullOrWhiteSpace(SelectedPropertyId) && _rowsById.ContainsKey(SelectedPropertyId))
        {
            return SelectedPropertyId;
        }

        return TransformProperties.FirstOrDefault()?.PropertyId
            ?? AppearanceProperties.FirstOrDefault()?.PropertyId
            ?? EffectProperties.FirstOrDefault()?.PropertyId;
    }

    private void RefreshSelectedPropertyMiniStrip()
    {
        SelectedPropertyPlayheadLocalUs = ClipLocalTimeUs;
        SelectedPropertyDurationUs = Math.Max(1L, _selectedClip?.DurationUs ?? 1_000_000L);

        string? propId = ResolveEffectiveSelectedPropertyId();
        if (string.IsNullOrWhiteSpace(propId) || _selectedClip is null)
        {
            SelectedAnimatedPropertyName = "Position";
            if (SelectedPropertyKeyframeTimesUs.Count > 0)
            {
                SelectedPropertyKeyframeTimesUs = [];
            }

            return;
        }

        SelectedAnimatedPropertyName = PropertyRegistry.TryGet(propId, out PropertyDefinition def)
            ? def.DisplayName
            : propId;

        List<long> times = CollectPropertyKeyframeTimes(_selectedClip, propId);
        if (!AreKeyframeTimeListsEqual(SelectedPropertyKeyframeTimesUs, times))
        {
            SelectedPropertyKeyframeTimesUs = times;
        }
    }

    private static List<long> CollectPropertyKeyframeTimes(Clip clip, string propertyId)
    {
        AnimationTrack? track = clip.Animation?.GetTrack(propertyId);
        if (track is { Keyframes.Count: > 0 })
        {
            HashSet<long> set = [];
            for (int i = 0; i < track.Keyframes.Count; i++)
            {
                set.Add(track.Keyframes[i].TimeUs);
            }

            List<long> result = [.. set];
            result.Sort();
            return result;
        }

        if (clip.Transform is { } tr)
        {
            HashSet<long>? legacy = null;
            static void AddChannel(ref HashSet<long>? target, ModulatedFloat? ch)
            {
                if (ch is null || ch.Keyframes.Count == 0) return;
                target ??= [];
                for (int i = 0; i < ch.Keyframes.Count; i++)
                {
                    target.Add(ch.Keyframes[i].TimeUs);
                }
            }

            switch (propertyId)
            {
                case "transform.position":
                    AddChannel(ref legacy, tr.X);
                    AddChannel(ref legacy, tr.Y);
                    break;
                case "transform.scale":
                    AddChannel(ref legacy, tr.Scale);
                    AddChannel(ref legacy, tr.ScaleY);
                    break;
                case "transform.rotation":
                    AddChannel(ref legacy, tr.Rotation);
                    break;
                case "transform.opacity":
                    AddChannel(ref legacy, tr.Opacity);
                    break;
            }

            if (legacy is { Count: > 0 })
            {
                List<long> result = [.. legacy];
                result.Sort();
                return result;
            }
        }

        return [];
    }

    private static bool AreKeyframeTimeListsEqual(IReadOnlyList<long> a, IReadOnlyList<long> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        return true;
    }

    private bool WouldEasingChangeAnySelectedKeyframe(InterpolationMode interp, EasingDefinition easing)
    {
        if (_selectedClip?.Animation is null)
        {
            return false;
        }

        foreach (KeyframeRef target in _selectedKeyframes)
        {
            AnimationTrack? track = _selectedClip.Animation.GetTrack(target.PropertyId);
            Keyframe? kf = track?.Keyframes.FirstOrDefault(k => string.Equals(k.Id, target.KeyframeId, StringComparison.Ordinal));
            if (track is null || kf is null)
            {
                continue;
            }

            bool forceHold = track.ValueType is PropertyValueType.Bool or PropertyValueType.Enum;
            InterpolationMode effectiveInterp = forceHold ? InterpolationMode.Hold : interp;
            EasingDefinition effectiveEasing = effectiveInterp switch
            {
                InterpolationMode.Hold => EasingDefinition.Hold,
                InterpolationMode.Linear => EasingDefinition.Linear,
                _ => easing
            };

            if (kf.Interpolation != effectiveInterp || !kf.Easing.Equals(effectiveEasing))
            {
                return true;
            }
        }

        return false;
    }
}
