using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;
using WaveStudio.Core.Timeline;
using WaveStudio.ViewModels.Animation;
using WaveStudio.ViewModels.Commands;

namespace WaveStudio.ViewModels;

public enum InspectorContextKind
{
    None,
    ProjectSettings,
    Track,
    Clip
}

public sealed partial class EffectTargetTrackOption : ObservableObject
{
    private readonly Action _onToggled;
    private bool _suppress;

    public EffectTargetTrackOption(string trackId, string trackName, TrackType trackType, bool isSelected, Action onToggled)
    {
        TrackId = trackId;
        TrackName = trackName;
        TrackType = trackType;
        _onToggled = onToggled;
        _suppress = true;
        _isSelected = isSelected;
        _suppress = false;
    }

    public string TrackId { get; }
    public string TrackName { get; }
    public TrackType TrackType { get; }

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value)
    {
        if (!_suppress)
        {
            _onToggled();
        }
    }
}

public sealed partial class InspectorShellViewModel : ObservableObject
{
    private Project? _project;
    private CommandHistory? _commandHistory;
    private Action? _onProjectMutated;
    private Action<long>? _seekPlayhead;
    private Action<string?>? _selectClipCallback;
    private bool _syncingFromModel;
    private bool _syncingScale;

    public InspectorShellViewModel()
    {
        Animation.PropertyChanged += OnAnimationPropertyChanged;
    }

    public AnimationInspectorViewModel Animation { get; } = new();

    public ObservableCollection<EffectStackItemViewModel> CompositionEffects { get; } = [];
    public bool HasCompositionEffects => CompositionEffects.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInspectorTab))]
    [NotifyPropertyChangedFor(nameof(IsEffectsTab))]
    [NotifyPropertyChangedFor(nameof(IsAudioReactivityTab))]
    private InspectorTab _activeInspectorTab = InspectorTab.Inspector;

    public bool IsInspectorTab => ActiveInspectorTab == InspectorTab.Inspector;
    public bool IsEffectsTab => ActiveInspectorTab == InspectorTab.Effects;
    public bool IsAudioReactivityTab => ActiveInspectorTab == InspectorTab.AudioReactivity;

    [RelayCommand]
    public void SelectInspectorTab(InspectorTab tab)
    {
        ActiveInspectorTab = tab;
    }

    public string SelectedAnimatedPropertyName => Animation.SelectedAnimatedPropertyName;
    public IReadOnlyList<long> SelectedPropertyKeyframeTimesUs => Animation.SelectedPropertyKeyframeTimesUs;
    public long SelectedPropertyDurationUs => Animation.SelectedPropertyDurationUs;
    public long SelectedPropertyPlayheadLocalUs => Animation.SelectedPropertyPlayheadLocalUs;
    public bool IsCurveLinear => Animation.IsCurveLinear;
    public bool IsCurveEaseIn => Animation.IsCurveEaseIn;
    public bool IsCurveEaseOut => Animation.IsCurveEaseOut;
    public bool IsCurveEaseInOut => Animation.IsCurveEaseInOut;
    public bool IsCurveHold => Animation.IsCurveHold;
    public bool IsCurveCustomBezier => Animation.IsCurveCustomBezier;

    [RelayCommand]
    public void SelectCurvePreset(string? presetName) => Animation.SelectCurvePreset(presetName);

    private void OnAnimationPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AnimationInspectorViewModel.SelectedAnimatedPropertyName)
            or nameof(AnimationInspectorViewModel.SelectedPropertyKeyframeTimesUs)
            or nameof(AnimationInspectorViewModel.SelectedPropertyDurationUs)
            or nameof(AnimationInspectorViewModel.SelectedPropertyPlayheadLocalUs)
            or nameof(AnimationInspectorViewModel.IsCurveLinear)
            or nameof(AnimationInspectorViewModel.IsCurveEaseIn)
            or nameof(AnimationInspectorViewModel.IsCurveEaseOut)
            or nameof(AnimationInspectorViewModel.IsCurveEaseInOut)
            or nameof(AnimationInspectorViewModel.IsCurveHold)
            or nameof(AnimationInspectorViewModel.IsCurveCustomBezier))
        {
            OnPropertyChanged(e.PropertyName);
        }
    }

    public IReadOnlyList<CanvasPreset> AvailableCanvasPresets { get; } =
    [
        CanvasPreset.Landscape16x9,
        CanvasPreset.Portrait9x16,
        CanvasPreset.Square1x1
    ];

    public IReadOnlyList<int> AvailableFps { get; } = [30, 60];
    public IReadOnlyList<FitMode> AvailableFitModes { get; } = [FitMode.Cover, FitMode.Contain, FitMode.Stretch, FitMode.Custom];
    public IReadOnlyList<TimingBehavior> AvailableTimingBehaviors { get; } = [TimingBehavior.FixedDuration, TimingBehavior.FullTrack];
    public IReadOnlyList<EndBehavior> AvailableEndBehaviors { get; } = [EndBehavior.Loop, EndBehavior.HoldLastFrame, EndBehavior.StopHide];
    public IReadOnlyList<VisualizerStyle> AvailableVisualizerStyles { get; } = [VisualizerStyle.Circle, VisualizerStyle.Spectrum, VisualizerStyle.Waveform, VisualizerStyle.Particles];
    public IReadOnlyList<FrequencyBand> AvailableFrequencyBands { get; } = [FrequencyBand.Bass, FrequencyBand.Mid, FrequencyBand.Treble, FrequencyBand.FullSpectrum];
    public IReadOnlyList<EffectTargetMode> AvailableEffectTargetModes { get; } = [EffectTargetMode.AllBelow, EffectTargetMode.SpecificTrack];
    public IReadOnlyList<EffectBlendMode> AvailableEffectBlendModes { get; } = [EffectBlendMode.Add, EffectBlendMode.Screen, EffectBlendMode.Normal];
    public IReadOnlyList<TextFontWeight> AvailableFontWeights { get; } = [TextFontWeight.Regular, TextFontWeight.Medium, TextFontWeight.SemiBold, TextFontWeight.Bold];
    public IReadOnlyList<TextAlignment> AvailableTextAlignments { get; } = [TextAlignment.Left, TextAlignment.Center, TextAlignment.Right];
    public IReadOnlyList<EasingKind> AvailableEasings { get; } = [EasingKind.Linear, EasingKind.EaseIn, EasingKind.EaseOut, EasingKind.EaseInOut];
    public IReadOnlyList<string> AvailableModulationTargets { get; } = ["Scale", "Opacity"];
    public IReadOnlyList<string> AvailableModulationSources { get; } = ["None", "AudioBass", "AudioMid", "AudioTreble", "FullSpectrum", "Beat"];

    [ObservableProperty] private string _audioModulationTarget = "Scale";
    [ObservableProperty] private string _audioModulationSource = "None";
    [ObservableProperty] private double _audioModulationAmount = 0.25;
    private static readonly string[] CuratedMusicFonts =
    [
        "Anton",
        "Bebas Neue",
        "Montserrat",
        "Oswald",
        "Be Vietnam Pro",
        "Chakra Petch",
        "Poppins",
        "Barlow Condensed",
        "Bangers",
        "Playfair Display",
        "Dancing Script",
        "Pacifico",
        "Impact",
        "Arial Black",
        "Segoe UI Black",
        "Bahnschrift",
        "Franklin Gothic Heavy",
        "Roboto",
        "Segoe UI",
        "Segoe UI Variable Display",
        "Calibri",
        "Candara",
        "Trebuchet MS",
        "Verdana",
        "Arial",
        "Georgia",
        "Cambria",
        "Constantia",
        "Times New Roman",
        "Gabriola",
        "Cascadia Mono",
        "Consolas"
    ];

    private static IReadOnlyList<string> s_availableFontFamilies = CuratedMusicFonts;

    public static void RegisterSystemFonts(IEnumerable<string> installedFontFamilies)
    {
        HashSet<string> installed = new(installedFontFamilies.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()), StringComparer.OrdinalIgnoreCase);
        List<string> merged = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        // Pin curated popular music-visualizer fonts that are installed first (plus standard Windows defaults)
        foreach (string font in CuratedMusicFonts)
        {
            if ((installed.Count == 0 || installed.Contains(font)) && seen.Add(font))
            {
                merged.Add(font);
            }
        }

        // Append all remaining installed Windows/Vietnamese fonts (UTM, SVN, iCiel, Google Fonts, etc.)
        foreach (string font in installed.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (seen.Add(font))
            {
                merged.Add(font);
            }
        }

        s_availableFontFamilies = merged.Count > 0 ? merged : CuratedMusicFonts;
    }

    public IReadOnlyList<string> AvailableFontFamilies => s_availableFontFamilies;

    public ObservableCollection<EffectTargetTrackOption> AvailableTargetTracks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(IsProjectSettings))]
    [NotifyPropertyChangedFor(nameof(IsTrackSelected))]
    [NotifyPropertyChangedFor(nameof(IsClipSelected))]
    [NotifyPropertyChangedFor(nameof(IsImageClip))]
    [NotifyPropertyChangedFor(nameof(IsGifClip))]
    [NotifyPropertyChangedFor(nameof(IsVideoClip))]
    [NotifyPropertyChangedFor(nameof(IsVisualizerClip))]
    [NotifyPropertyChangedFor(nameof(IsEffectClip))]
    [NotifyPropertyChangedFor(nameof(IsBassPulseClip))]
    [NotifyPropertyChangedFor(nameof(IsBeatFlashClip))]
    [NotifyPropertyChangedFor(nameof(IsGlowClip))]
    [NotifyPropertyChangedFor(nameof(IsVignetteClip))]
    [NotifyPropertyChangedFor(nameof(IsTextClip))]
    [NotifyPropertyChangedFor(nameof(IsAudioClip))]
    [NotifyPropertyChangedFor(nameof(HasTransformSection))]
    [NotifyPropertyChangedFor(nameof(HasCropSection))]
    [NotifyPropertyChangedFor(nameof(HasPlaybackSection))]
    [NotifyPropertyChangedFor(nameof(SupportsAnimation))]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    private InspectorContextKind _contextKind = InspectorContextKind.ProjectSettings;

    // --- Project Settings ---
    [ObservableProperty] private string _projectName = string.Empty;
    [ObservableProperty] private CanvasPreset _selectedCanvasPreset = CanvasPreset.Landscape16x9;
    [ObservableProperty] private int _selectedFps = 60;
    [ObservableProperty] private string _resolutionDisplay = "1920 x 1080";
    [ObservableProperty] private string _workAreaDisplay = "00:00.000 - 00:30.000";
    [ObservableProperty] private string _primaryAudioDisplay = "No primary audio assigned";

    // --- Track & Clip Selection ---
    [ObservableProperty] private Track? _selectedTrack;
    [ObservableProperty] private string _selectedTrackName = string.Empty;
    [ObservableProperty] private Clip? _selectedClip;

    // --- Clip Transform & Crop ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PosXPx))]
    private double _posX = 0.5;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PosYPx))]
    private double _posY = 0.5;

    [ObservableProperty] private bool _isPositionKeyed;
    [ObservableProperty] private bool _isScaleKeyed;
    [ObservableProperty] private bool _isRotationKeyed;
    [ObservableProperty] private bool _isOpacityKeyed;
    [ObservableProperty] private bool _isAnchorKeyed;
    [ObservableProperty] private bool _isSkewKeyed;

    [ObservableProperty] private bool _hasPositionKeyframes;
    [ObservableProperty] private bool _hasScaleKeyframes;
    [ObservableProperty] private bool _hasRotationKeyframes;
    [ObservableProperty] private bool _hasOpacityKeyframes;
    [ObservableProperty] private bool _hasAnchorKeyframes;
    [ObservableProperty] private bool _hasSkewKeyframes;

    private double CanvasWidthPx => Math.Max(1.0, _project?.Canvas.Width ?? 1920);
    private double CanvasHeightPx => Math.Max(1.0, _project?.Canvas.Height ?? 1080);

    public double PosXPx
    {
        get => Math.Round(PosX * CanvasWidthPx, 1);
        set
        {
            double normalized = Math.Clamp(value / CanvasWidthPx, -1.0, 2.0);
            if (Math.Abs(PosX - normalized) > 1e-5)
            {
                PosX = normalized;
            }

            OnPropertyChanged();
        }
    }

    public double PosYPx
    {
        get => Math.Round(PosY * CanvasHeightPx, 1);
        set
        {
            double normalized = Math.Clamp(value / CanvasHeightPx, -1.0, 2.0);
            if (Math.Abs(PosY - normalized) > 1e-5)
            {
                PosY = normalized;
            }

            OnPropertyChanged();
        }
    }

    public bool HasSelectedLayer => SelectedTrack is not null;

    public string SelectedLayerDisplayName =>
        SelectedClip?.Name
        ?? SelectedTrack?.Name
        ?? (string.IsNullOrWhiteSpace(ProjectName) ? "Project Settings" : ProjectName);

    public TrackType? SelectedLayerType => SelectedClip?.Type ?? SelectedTrack?.Type;

    public bool SelectedLayerVisibility
    {
        get => SelectedTrack?.IsVisible ?? true;
        set
        {
            if (_syncingFromModel || SelectedTrack is null || _project is null || _commandHistory is null)
            {
                return;
            }

            if (SelectedTrack.IsVisible == value)
            {
                return;
            }

            _commandHistory.Execute(new UpdateTrackFlagsCommand(_project, SelectedTrack, isVisible: value));
            OnPropertyChanged();
            _onProjectMutated?.Invoke();
        }
    }

    public bool SelectedLayerLocked
    {
        get => SelectedTrack?.IsLocked ?? false;
        set
        {
            if (_syncingFromModel || SelectedTrack is null || _project is null || _commandHistory is null)
            {
                return;
            }

            if (SelectedTrack.IsLocked == value)
            {
                return;
            }

            _commandHistory.Execute(new UpdateTrackFlagsCommand(_project, SelectedTrack, isLocked: value));
            OnPropertyChanged();
            _onProjectMutated?.Invoke();
        }
    }

    [RelayCommand]
    public void ToggleSelectedLayerVisibility()
    {
        if (SelectedTrack is not null)
        {
            SelectedLayerVisibility = !SelectedLayerVisibility;
        }
    }

    [RelayCommand]
    public void ToggleSelectedLayerLocked()
    {
        if (SelectedTrack is not null)
        {
            SelectedLayerLocked = !SelectedLayerLocked;
        }
    }
    [ObservableProperty] private double _scalePercent = 100.0;
    [ObservableProperty] private double _scaleXPercent = 100.0;
    [ObservableProperty] private double _scaleYPercent = 100.0;
    [ObservableProperty] private bool _linkScaleXY = true;
    [ObservableProperty] private double _rotationDegrees;
    [ObservableProperty] private double _opacityPercent = 100.0;
    [ObservableProperty] private double _anchorX = 0.5;
    [ObservableProperty] private double _anchorY = 0.5;
    [ObservableProperty] private double _skewXDegrees;
    [ObservableProperty] private double _skewYDegrees;
    [ObservableProperty] private EasingKind _selectedKeyframeEasing = EasingKind.EaseInOut;
    [ObservableProperty] private string _transformKeyframeSummary = "No keyframes";
    private long _currentPlayheadUs;
    [ObservableProperty] private FitMode _clipFitMode = FitMode.Cover;
    [ObservableProperty] private double _cropTop;
    [ObservableProperty] private double _cropRight;
    [ObservableProperty] private double _cropBottom;
    [ObservableProperty] private double _cropLeft;

    // --- Image Designer Filters (Image, GIF, Video) ---
    [ObservableProperty] private double _imageBlurRadiusPx;
    [ObservableProperty] private double _imageBrightnessPercent;
    [ObservableProperty] private double _imageContrastPercent = 100.0;
    [ObservableProperty] private double _imageSaturationPercent = 100.0;
    [ObservableProperty] private double _imageHueDegrees;
    [ObservableProperty] private string _imageTintColor = "#FFFFFF00";
    [ObservableProperty] private bool _imageCircularMask;

    // --- Clip Timing & Playback ---
    [ObservableProperty] private TimingBehavior _clipTimingBehavior = TimingBehavior.FixedDuration;
    [ObservableProperty] private EndBehavior _clipEndBehavior = EndBehavior.Loop;
    [ObservableProperty] private double _playbackSpeed = 1.0;
    [ObservableProperty] private bool _clipEnabled = true;
    [ObservableProperty] private string _clipTimingSummary = "00:00.000 - 00:00.000";

    // --- Video Audio ---
    [ObservableProperty] private bool _videoAudioEnabled;
    [ObservableProperty] private double _videoAudioVolumePercent = 100.0;
    [ObservableProperty] private bool _videoIncludeInAnalysisMix;

    // --- Visualizer ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCircleVisualizer))]
    [NotifyPropertyChangedFor(nameof(IsSpectrumVisualizer))]
    [NotifyPropertyChangedFor(nameof(IsWaveformVisualizer))]
    private VisualizerStyle _visualizerStyle = VisualizerStyle.Circle;

    [ObservableProperty] private double _visualizerSize = 0.42;
    [ObservableProperty] private int _visualizerBarCount = 64;
    [ObservableProperty] private double _visualizerBarThickness = 4.0;
    [ObservableProperty] private double _visualizerBarGap = 2.0;
    [ObservableProperty] private double _visualizerCornerRadius = 2.0;
    [ObservableProperty] private bool _visualizerMirrored;
    [ObservableProperty] private double _visualizerLineThickness = 2.5;
    [ObservableProperty] private double _visualizerAmplitude = 1.0;
    [ObservableProperty] private string _visualizerPrimaryColor = "#FFFFFF";
    [ObservableProperty] private string _visualizerSecondaryColor = "#3B82F6";
    [ObservableProperty] private FrequencyBand _visualizerFrequencyBand = FrequencyBand.FullSpectrum;
    [ObservableProperty] private int _visualizerFreqMinHz = 30;
    [ObservableProperty] private int _visualizerFreqMaxHz = 12000;
    [ObservableProperty] private double _visualizerSensitivity = 1.0;
    [ObservableProperty] private double _visualizerSmoothing = 0.45;
    [ObservableProperty] private double _visualizerIntensity = 1.0;

    // --- Effect Targeting ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSpecificTrackTargeting))]
    private EffectTargetMode _effectTargetMode = EffectTargetMode.AllBelow;

    [ObservableProperty] private string _affectedLayerSummary = "0 layers below";

    // --- Bass Pulse ---
    [ObservableProperty] private FrequencyBand _bassPulseBand = FrequencyBand.Bass;
    [ObservableProperty] private double _bassPulseSensitivity = 1.2;
    [ObservableProperty] private double _bassPulseIntensity = 0.85;
    [ObservableProperty] private double _bassPulseMinScale = 1.00;
    [ObservableProperty] private double _bassPulseMaxScale = 1.08;
    [ObservableProperty] private double _bassPulseAttackMs = 35.0;
    [ObservableProperty] private double _bassPulseReleaseMs = 180.0;
    [ObservableProperty] private double _bassPulseSmoothing = 0.35;
    [ObservableProperty] private double _liveBassPulseMeter;
    [ObservableProperty] private string _liveBassPulseReadout = "1.00x";

    // --- Beat Flash ---
    [ObservableProperty] private double _beatFlashSensitivity = 1.0;
    [ObservableProperty] private double _beatFlashDurationMs = 90.0;
    [ObservableProperty] private double _beatFlashIntensityPercent = 45.0;
    [ObservableProperty] private double _beatFlashFadeOutMs = 120.0;
    [ObservableProperty] private string _beatFlashColor = "#FFFFFF";
    [ObservableProperty] private EffectBlendMode _beatFlashBlendMode = EffectBlendMode.Add;
    [ObservableProperty] private bool _liveBeatFlashActive;

    // --- Glow & Vignette ---
    [ObservableProperty] private double _glowIntensity = 0.85;
    [ObservableProperty] private double _glowRadiusPx = 6.0;
    [ObservableProperty] private double _glowThreshold = 0.35;
    [ObservableProperty] private double _vignetteIntensity = 0.55;
    [ObservableProperty] private double _vignetteSoftness = 0.55;

    // --- Text & Branding ---
    [ObservableProperty] private string _textContent = string.Empty;
    [ObservableProperty] private string _textFontFamily = "Segoe UI";
    [ObservableProperty] private double _textFontSize = 42.0;
    [ObservableProperty] private TextFontWeight _textFontWeight = TextFontWeight.SemiBold;
    [ObservableProperty] private bool _textIsBold;
    [ObservableProperty] private bool _textIsItalic;
    [ObservableProperty] private bool _textUppercase;
    [ObservableProperty] private TextAlignment _textAlignment = TextAlignment.Center;
    [ObservableProperty] private string _textColor = "#FFFFFF";
    [ObservableProperty] private double _textStrokeWidthPx;
    [ObservableProperty] private string _textStrokeColor = "#000000";
    [ObservableProperty] private bool _textShadowEnabled;
    [ObservableProperty] private string _textShadowColor = "#000000";

    public bool IsEmpty => ContextKind == InspectorContextKind.None;
    public bool IsProjectSettings => ContextKind == InspectorContextKind.ProjectSettings;
    public bool IsTrackSelected => ContextKind == InspectorContextKind.Track && SelectedTrack is not null;
    public bool IsClipSelected => ContextKind == InspectorContextKind.Clip && SelectedClip is not null;

    public bool IsImageClip => IsClipSelected && SelectedClip!.Type == TrackType.Image;
    public bool IsGifClip => IsClipSelected && SelectedClip!.Type == TrackType.Gif;
    public bool IsVideoClip => IsClipSelected && SelectedClip!.Type == TrackType.Video;
    public bool IsVisualizerClip => IsClipSelected && SelectedClip!.Type == TrackType.Visualizer;
    public bool IsEffectClip => IsClipSelected && SelectedClip!.Type == TrackType.Effect && SelectedClip.Effect is not null;
    public bool IsBassPulseClip => IsEffectClip && SelectedClip!.Effect!.Kind == EffectKind.BassPulse;
    public bool IsBeatFlashClip => IsEffectClip && SelectedClip!.Effect!.Kind == EffectKind.BeatFlash;
    public bool IsGlowClip => IsEffectClip && SelectedClip!.Effect!.Kind == EffectKind.Glow;
    public bool IsVignetteClip => IsEffectClip && SelectedClip!.Effect!.Kind == EffectKind.Vignette;
    public bool IsTextClip => IsClipSelected && SelectedClip!.Type == TrackType.Text;
    public bool IsAudioClip => IsClipSelected && SelectedClip!.Type == TrackType.Audio;

    public bool HasTransformSection => IsImageClip || IsGifClip || IsVideoClip || IsVisualizerClip || IsTextClip;
    public bool HasCropSection => IsImageClip || IsGifClip || IsVideoClip;
    public bool HasPlaybackSection => IsGifClip || IsVideoClip;
    public bool SupportsAnimation => IsClipSelected && !IsAudioClip && Animation.HasAnySupportedProperties;
    public bool IsCircleVisualizer => VisualizerStyle == VisualizerStyle.Circle;
    public bool IsSpectrumVisualizer => VisualizerStyle == VisualizerStyle.Spectrum;
    public bool IsWaveformVisualizer => VisualizerStyle == VisualizerStyle.Waveform;
    public bool IsSpecificTrackTargeting => EffectTargetMode == EffectTargetMode.SpecificTrack;

    public string HeaderTitle => ContextKind switch
    {
        InspectorContextKind.ProjectSettings => "PROJECT SETTINGS",
        InspectorContextKind.Track when SelectedTrack is not null => $"TRACK - {SelectedTrack.Name.ToUpperInvariant()}",
        InspectorContextKind.Clip when SelectedClip is not null => $"{SelectedClip.Type.ToString().ToUpperInvariant()} - {SelectedClip.Name}",
        _ => "INSPECTOR"
    };

    public string AspectPreservationHint =>
        "Switching canvas aspect ratio preserves all normalized clip positions, scale, crop, and fit modes.";

    public void BindProject(
        Project project,
        CommandHistory commandHistory,
        Action onProjectMutated,
        Action<long>? seekPlayhead = null,
        Action<string?>? selectClip = null)
    {
        _project = project;
        _commandHistory = commandHistory;
        _onProjectMutated = onProjectMutated;
        _seekPlayhead = seekPlayhead;
        _selectClipCallback = selectClip;
        Animation.BindProject(project, commandHistory, () =>
        {
            RefreshFromProject();
            _onProjectMutated?.Invoke();
        }, seekPlayhead);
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
                : "No primary audio assigned";

            if (ContextKind == InspectorContextKind.Clip && SelectedClip is not null)
            {
                Animation.RefreshFromModel();
                SyncFromClip(SelectedTrack, SelectedClip);
            }
            else if (ContextKind == InspectorContextKind.Track && SelectedTrack is not null)
            {
                SelectedTrackName = SelectedTrack.Name;
                OnPropertyChanged(nameof(HeaderTitle));
            }
        }
        finally
        {
            _syncingFromModel = false;
        }

        OnPropertyChanged(nameof(PosXPx));
        OnPropertyChanged(nameof(PosYPx));
        NotifySelectedLayerHeaderProperties();
        UpdatePropertyKeyframeIndicators();
        RebuildCompositionEffects();
    }

    public void SelectClip(Track track, Clip clip)
    {
        SelectedTrack = track;
        SelectedClip = clip;
        Animation.SelectClip(clip);

        _syncingFromModel = true;
        try
        {
            SyncFromClip(track, clip, isNewSelection: true);
        }
        finally
        {
            _syncingFromModel = false;
        }

        ContextKind = InspectorContextKind.Clip;
        NotifyAllContextFlags();
        NotifySelectedLayerHeaderProperties();
        UpdatePropertyKeyframeIndicators();
        RebuildCompositionEffects();
    }

    public void UpdateLiveMeters(float activeBassPulseScale, bool isBeatActive)
    {
        double scale = Math.Max(0.5, activeBassPulseScale > 0 ? activeBassPulseScale : 1.0);
        double range = Math.Max(0.01, BassPulseMaxScale - BassPulseMinScale);
        LiveBassPulseMeter = Math.Clamp((scale - BassPulseMinScale) / range, 0.0, 1.0);
        LiveBassPulseReadout = string.Create(CultureInfo.InvariantCulture, $"{scale:F2}x");
        LiveBeatFlashActive = isBeatActive;
    }

    public void SetPlayheadUs(long globalPlayheadUs)
    {
        _currentPlayheadUs = Math.Max(0L, globalPlayheadUs);
        Animation.UpdatePlayhead(_currentPlayheadUs);

        if (ContextKind == InspectorContextKind.Clip && SelectedClip is not null)
        {
            SyncEvaluatedAnimatedFields(SelectedClip);
        }

        UpdatePropertyKeyframeIndicators();
    }

    public void UpdatePlayheadUs(long playheadUs) => SetPlayheadUs(playheadUs);

    [RelayCommand]
    public void TogglePropertyKeyframe(string? propertyId)
    {
        if (string.IsNullOrWhiteSpace(propertyId) || SelectedClip is null)
        {
            return;
        }

        string normalized = NormalizePropertyId(propertyId);
        Animation.ToggleKeyframeForProperty(normalized);
        UpdatePropertyKeyframeIndicators();
    }

    private static string NormalizePropertyId(string propertyId) => propertyId.Trim().ToLowerInvariant() switch
    {
        "position" or "pos" or "x" or "y" => "transform.position",
        "scale" => "transform.scale",
        "rotation" or "rot" => "transform.rotation",
        "opacity" => "transform.opacity",
        "anchor" => "transform.anchor",
        "skew" => "transform.skew",
        _ => propertyId.Trim()
    };

    private void UpdatePropertyKeyframeIndicators()
    {
        Clip? clip = SelectedClip;
        if (clip is null || ContextKind != InspectorContextKind.Clip)
        {
            IsPositionKeyed = false;
            IsScaleKeyed = false;
            IsRotationKeyed = false;
            IsOpacityKeyed = false;
            IsAnchorKeyed = false;
            IsSkewKeyed = false;
            HasPositionKeyframes = false;
            HasScaleKeyframes = false;
            HasRotationKeyframes = false;
            HasOpacityKeyframes = false;
            HasAnchorKeyframes = false;
            HasSkewKeyframes = false;
            return;
        }

        long localUs = Math.Max(0L, _currentPlayheadUs - clip.StartUs);
        const long tol = AnimationInspectorViewModel.KeyframeMatchToleranceUs;

        static bool HasLegacyAt(ModulatedFloat? ch, long tUs, long tolerance) =>
            ch is { Keyframes.Count: > 0 } && ch.Keyframes.Any(k => Math.Abs(k.TimeUs - tUs) <= tolerance);

        static (bool atPlayhead, bool any) Check(Clip c, string propId, long tUs, long tolerance, ModulatedFloat? legacy1 = null, ModulatedFloat? legacy2 = null)
        {
            AnimationTrack? track = c.Animation?.GetTrack(propId);
            if (track is { Keyframes.Count: > 0 })
            {
                return (track.FindAtTime(tUs, tolerance) is not null, true);
            }

            bool hasLegacy = (legacy1?.Keyframes.Count ?? 0) > 0 || (legacy2?.Keyframes.Count ?? 0) > 0;
            bool legacyAt = HasLegacyAt(legacy1, tUs, tolerance) || HasLegacyAt(legacy2, tUs, tolerance);
            return (legacyAt, hasLegacy);
        }

        Transform2D? tr = clip.Transform;
        (IsPositionKeyed, HasPositionKeyframes) = Check(clip, "transform.position", localUs, tol, tr?.X, tr?.Y);
        (IsScaleKeyed, HasScaleKeyframes) = Check(clip, "transform.scale", localUs, tol, tr?.Scale, tr?.ScaleY);
        (IsRotationKeyed, HasRotationKeyframes) = Check(clip, "transform.rotation", localUs, tol, tr?.Rotation);
        (IsOpacityKeyed, HasOpacityKeyframes) = Check(clip, "transform.opacity", localUs, tol, tr?.Opacity);
        (IsAnchorKeyed, HasAnchorKeyframes) = Check(clip, "transform.anchor", localUs, tol);
        (IsSkewKeyed, HasSkewKeyframes) = Check(clip, "transform.skew", localUs, tol);
    }

    private void NotifySelectedLayerHeaderProperties()
    {
        OnPropertyChanged(nameof(HasSelectedLayer));
        OnPropertyChanged(nameof(SelectedLayerDisplayName));
        OnPropertyChanged(nameof(SelectedLayerType));
        OnPropertyChanged(nameof(SelectedLayerVisibility));
        OnPropertyChanged(nameof(SelectedLayerLocked));
    }

    private void RebuildCompositionEffects()
    {
        CompositionEffects.Clear();
        if (_project is null)
        {
            OnPropertyChanged(nameof(HasCompositionEffects));
            return;
        }

        string? selectedClipId = SelectedClip?.Id;
        foreach (Track track in _project.Tracks.OrderByDescending(t => t.ZOrder))
        {
            if (track.Type != TrackType.Effect)
            {
                continue;
            }

            foreach (Clip clip in track.Clips)
            {
                if (clip.Effect is null)
                {
                    continue;
                }

                CompositionEffects.Add(new EffectStackItemViewModel(
                    trackId: track.Id,
                    clipId: clip.Id,
                    name: clip.Name,
                    kind: clip.Effect.Kind,
                    isEnabled: clip.Enabled,
                    isSelected: string.Equals(clip.Id, selectedClipId, StringComparison.Ordinal),
                    onSelect: SelectEffectStackItem,
                    onToggleEnabled: ToggleEffectStackItemEnabled,
                    onMoveUp: MoveEffectStackItemUp,
                    onMoveDown: MoveEffectStackItemDown,
                    onDelete: DeleteEffectStackItem,
                    onReset: ResetEffectStackItem));
            }
        }

        OnPropertyChanged(nameof(HasCompositionEffects));
    }

    [RelayCommand]
    public void AddEffectToComposition(string? effectKind)
    {
        if (_project is null || _commandHistory is null || string.IsNullOrWhiteSpace(effectKind))
        {
            return;
        }

        string normalized = effectKind.Trim()
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal);

        if (!Enum.TryParse<EffectKind>(normalized, ignoreCase: true, out EffectKind parsedKind))
        {
            return;
        }

        (string clipName, EffectPayload payload) = parsedKind switch
        {
            EffectKind.BassPulse => ("Bass Pulse", EffectPayload.CreateBassPulse()),
            EffectKind.BeatFlash => ("Beat Flash", EffectPayload.CreateBeatFlash()),
            EffectKind.Glow => ("Glow / Bloom", EffectPayload.CreateGlow()),
            EffectKind.Vignette => ("Vignette", EffectPayload.CreateVignette()),
            _ => ("Bass Pulse", EffectPayload.CreateBassPulse())
        };

        long durationUs = Math.Max(_project.ComputeEntireProjectDurationUs(), Math.Max(_project.WorkArea.EndUs, 30_000_000L));
        int nextZ = _project.Tracks.Count == 0 ? 10 : _project.Tracks.Max(t => t.ZOrder) + 10;
        Track track = new()
        {
            Id = $"track_{Guid.NewGuid():N}"[..18],
            Name = clipName,
            Type = TrackType.Effect,
            ZOrder = nextZ
        };

        Clip clip = new()
        {
            Id = $"clip_{Guid.NewGuid():N}"[..18],
            Name = clipName,
            Type = TrackType.Effect,
            Enabled = true,
            StartUs = 0,
            DurationUs = durationUs,
            SourceInUs = 0,
            SourceOutUs = durationUs,
            TimingBehavior = TimingBehavior.FullTrack,
            EndBehavior = EndBehavior.HoldLastFrame,
            Effect = payload
        };

        _commandHistory.Execute(new CompositeUndoableCommand(
            $"Add {clipName} Effect",
            [new AddTrackCommand(_project, track), new AddClipCommand(_project, track, clip)]));

        _onProjectMutated?.Invoke();
        if (_selectClipCallback is not null)
        {
            _selectClipCallback(clip.Id);
        }
        else
        {
            SelectClip(track, clip);
        }
    }

    private (Track? Track, Clip? Clip) FindEffectItem(EffectStackItemViewModel item)
    {
        if (_project is null)
        {
            return (null, null);
        }

        Track? track = _project.Tracks.FirstOrDefault(t => string.Equals(t.Id, item.TrackId, StringComparison.Ordinal));
        Clip? clip = track?.Clips.FirstOrDefault(c => string.Equals(c.Id, item.ClipId, StringComparison.Ordinal));
        return (track, clip);
    }

    private void SelectEffectStackItem(EffectStackItemViewModel item)
    {
        if (_selectClipCallback is not null)
        {
            _selectClipCallback(item.ClipId);
            return;
        }

        (Track? track, Clip? clip) = FindEffectItem(item);
        if (track is not null && clip is not null)
        {
            SelectClip(track, clip);
        }
    }

    private void ToggleEffectStackItemEnabled(EffectStackItemViewModel item, bool enabled)
    {
        if (_project is null || _commandHistory is null)
        {
            return;
        }

        (_, Clip? clip) = FindEffectItem(item);
        if (clip is null || clip.Enabled == enabled)
        {
            return;
        }

        _commandHistory.Execute(new ToggleClipEnabledCommand(_project, clip, enabled));
        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    private void MoveEffectStackItemUp(EffectStackItemViewModel item) => ReorderEffectTrack(item, -1);
    private void MoveEffectStackItemDown(EffectStackItemViewModel item) => ReorderEffectTrack(item, +1);

    private void ReorderEffectTrack(EffectStackItemViewModel item, int delta)
    {
        if (_project is null || _commandHistory is null)
        {
            return;
        }

        List<string> ids = _project.Tracks.OrderByDescending(t => t.ZOrder).Select(t => t.Id).ToList();
        int idx = ids.IndexOf(item.TrackId);
        int targetIdx = idx + delta;
        if (idx < 0 || targetIdx < 0 || targetIdx >= ids.Count)
        {
            return;
        }

        (ids[targetIdx], ids[idx]) = (ids[idx], ids[targetIdx]);
        _commandHistory.Execute(new ReorderTracksCommand(_project, ids));
        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    private void DeleteEffectStackItem(EffectStackItemViewModel item)
    {
        if (_project is null || _commandHistory is null)
        {
            return;
        }

        (Track? track, Clip? clip) = FindEffectItem(item);
        if (track is null || clip is null || track.IsLocked)
        {
            return;
        }

        bool wasSelected = string.Equals(SelectedClip?.Id, clip.Id, StringComparison.Ordinal);
        if (track.Clips.Count <= 1)
        {
            _commandHistory.Execute(new RemoveTrackCommand(_project, track));
        }
        else
        {
            _commandHistory.Execute(new DeleteClipCommand(_project, track, clip));
        }

        if (wasSelected)
        {
            if (_selectClipCallback is not null)
            {
                _selectClipCallback(null);
            }
            else
            {
                ShowProjectSettings();
            }
        }

        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    private void ResetEffectStackItem(EffectStackItemViewModel item)
    {
        if (_project is null || _commandHistory is null)
        {
            return;
        }

        (_, Clip? clip) = FindEffectItem(item);
        if (clip?.Effect is null)
        {
            return;
        }

        _commandHistory.Execute(new UpdateClipPropertiesCommand(_project, clip, $"Reset Effect '{clip.Name}'", c =>
        {
            if (c.Effect is null) return;
            EffectTargeting keepTargeting = new()
            {
                Mode = c.Effect.Targeting.Mode,
                TargetTrackIds = [.. c.Effect.Targeting.TargetTrackIds]
            };
            c.Effect = c.Effect.Kind switch
            {
                EffectKind.BassPulse => EffectPayload.CreateBassPulse(keepTargeting),
                EffectKind.BeatFlash => EffectPayload.CreateBeatFlash(keepTargeting),
                EffectKind.Glow => EffectPayload.CreateGlow(keepTargeting),
                EffectKind.Vignette => EffectPayload.CreateVignette(keepTargeting),
                _ => EffectPayload.CreateBassPulse(keepTargeting)
            };
        }));

        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void ToggleTransformKeyframe(string property)
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || !HasTransformSection)
        {
            return;
        }

        long localUs = Math.Max(0, _currentPlayheadUs - SelectedClip.StartUs);
        EasingKind easing = SelectedKeyframeEasing;
        _commandHistory.Execute(new UpdateClipPropertiesCommand(_project, SelectedClip, $"Keyframe {property} '{SelectedClip.Name}'", c =>
        {
            c.Transform ??= new Transform2D();
            (ModulatedFloat target, double currentVal) = property.Trim().ToLowerInvariant() switch
            {
                "x" => (c.Transform.X, PosX),
                "y" => (c.Transform.Y, PosY),
                "scale" => (c.Transform.Scale, Math.Clamp(ScalePercent / 100.0, 0.05, 5.0)),
                "opacity" => (c.Transform.Opacity, Math.Clamp(OpacityPercent / 100.0, 0.0, 1.0)),
                _ => (c.Transform.Scale, Math.Clamp(ScalePercent / 100.0, 0.05, 5.0))
            };
            if (!target.RemoveKeyframe(localUs))
            {
                target.UpsertKeyframe(localUs, currentVal, easing);
            }
        }));

        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void JumpToPreviousKeyframe()
    {
        if (SelectedClip?.Transform is null || _seekPlayhead is null) return;
        long localUs = Math.Max(0, _currentPlayheadUs - SelectedClip.StartUs);
        long? prev = CollectTransformKeyframeTimes(SelectedClip.Transform).Where(t => t < localUs - 10_000).DefaultIfEmpty(-1).Max();
        if (prev >= 0) _seekPlayhead(SelectedClip.StartUs + prev.Value);
    }

    [RelayCommand]
    public void JumpToNextKeyframe()
    {
        if (SelectedClip?.Transform is null || _seekPlayhead is null) return;
        long localUs = Math.Max(0, _currentPlayheadUs - SelectedClip.StartUs);
        long? next = CollectTransformKeyframeTimes(SelectedClip.Transform).Where(t => t > localUs + 10_000).DefaultIfEmpty(-1).Min();
        if (next >= 0) _seekPlayhead(SelectedClip.StartUs + next.Value);
    }

    private static IEnumerable<long> CollectTransformKeyframeTimes(Transform2D tr) =>
        tr.X.Keyframes.Select(k => k.TimeUs)
            .Concat(tr.Y.Keyframes.Select(k => k.TimeUs))
            .Concat(tr.Scale.Keyframes.Select(k => k.TimeUs))
            .Concat(tr.Opacity.Keyframes.Select(k => k.TimeUs));

    [RelayCommand]
    public void ClearTransformKeyframes()
    {
        if (_project is null || _commandHistory is null || SelectedClip?.Transform is null)
        {
            return;
        }

        _commandHistory.Execute(new UpdateClipPropertiesCommand(_project, SelectedClip, $"Clear Keyframes '{SelectedClip.Name}'", c =>
        {
            if (c.Transform is null) return;
            c.Transform.X.Keyframes.Clear();
            c.Transform.Y.Keyframes.Clear();
            c.Transform.Scale.Keyframes.Clear();
            c.Transform.Opacity.Keyframes.Clear();
        }));

        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    private void SyncEvaluatedAnimatedFields(Clip clip)
    {
        bool hasV2 = clip.Animation?.HasAnyKeyframes ?? false;
        bool hasLegacyTransform = clip.Transform is { } tr &&
            (tr.X.Keyframes.Count > 0 || tr.Y.Keyframes.Count > 0 || tr.Scale.Keyframes.Count > 0 ||
             (tr.ScaleY?.Keyframes.Count ?? 0) > 0 || tr.Rotation.Keyframes.Count > 0 || tr.Opacity.Keyframes.Count > 0);

        if (!hasV2 && !hasLegacyTransform)
        {
            return;
        }

        _syncingFromModel = true;
        _syncingScale = true;
        try
        {
            AnimationEvaluationContext ctx = CreateEvalContext(clip);

            if (HasTransformSection)
            {
                AnimationValue pos = AnimationEvaluator.EvaluateClipProperty(clip, "transform.position", ctx);
                PosX = Math.Round(pos.X ?? 0.5, 3);
                PosY = Math.Round(pos.Y ?? 0.5, 3);

                AnimationValue scale = AnimationEvaluator.EvaluateClipProperty(clip, "transform.scale", ctx);
                double sx = Math.Round((scale.X ?? 1.0) * 100.0, 1);
                double sy = Math.Round((scale.Y ?? scale.X ?? 1.0) * 100.0, 1);
                ScalePercent = sx;
                ScaleXPercent = sx;
                ScaleYPercent = sy;

                AnimationValue rot = AnimationEvaluator.EvaluateClipProperty(clip, "transform.rotation", ctx);
                RotationDegrees = Math.Round(rot.FloatValue ?? 0.0, 1);

                AnimationValue op = AnimationEvaluator.EvaluateClipProperty(clip, "transform.opacity", ctx);
                OpacityPercent = Math.Round((op.FloatValue ?? 1.0) * 100.0, 1);

                AnimationValue anchor = AnimationEvaluator.EvaluateClipProperty(clip, "transform.anchor", ctx);
                AnchorX = Math.Round(anchor.X ?? 0.5, 3);
                AnchorY = Math.Round(anchor.Y ?? 0.5, 3);

                AnimationValue skew = AnimationEvaluator.EvaluateClipProperty(clip, "transform.skew", ctx);
                SkewXDegrees = Math.Round(skew.X ?? 0.0, 1);
                SkewYDegrees = Math.Round(skew.Y ?? 0.0, 1);
            }

            if (HasCropSection)
            {
                ImageBlurRadiusPx = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "appearance.blur", ctx).FloatValue ?? 0.0, 1);
                ImageBrightnessPercent = Math.Round((AnimationEvaluator.EvaluateClipProperty(clip, "appearance.brightness", ctx).FloatValue ?? 0.0) * 100.0, 0);
                ImageContrastPercent = Math.Round((AnimationEvaluator.EvaluateClipProperty(clip, "appearance.contrast", ctx).FloatValue ?? 1.0) * 100.0, 0);
                ImageSaturationPercent = Math.Round((AnimationEvaluator.EvaluateClipProperty(clip, "appearance.saturation", ctx).FloatValue ?? 1.0) * 100.0, 0);
                ImageHueDegrees = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "appearance.hue", ctx).FloatValue ?? 0.0, 1);
                ImageTintColor = AnimationEvaluator.EvaluateClipProperty(clip, "appearance.tintColor", ctx).ColorHex ?? "#FFFFFF00";
                ImageCircularMask = AnimationEvaluator.EvaluateClipProperty(clip, "appearance.circularMask", ctx).BoolValue ?? false;
            }

            if (clip.Type == TrackType.Visualizer)
            {
                VisualizerPrimaryColor = AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.primaryColor", ctx).ColorHex ?? "#FFFFFF";
                VisualizerSecondaryColor = AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.secondaryColor", ctx).ColorHex ?? "#3B82F6";
                VisualizerSize = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.size", ctx).FloatValue ?? 0.42, 3);
                VisualizerSensitivity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.sensitivity", ctx).FloatValue ?? 1.0, 2);
                VisualizerIntensity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.intensity", ctx).FloatValue ?? 1.0, 2);
                VisualizerMirrored = AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.mirrored", ctx).BoolValue ?? false;
            }

            if (clip.Type == TrackType.Text)
            {
                TextColor = AnimationEvaluator.EvaluateClipProperty(clip, "text.color", ctx).ColorHex ?? "#FFFFFF";
                TextFontSize = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "text.fontSize", ctx).FloatValue ?? 42.0, 1);
                TextStrokeWidthPx = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "text.strokeWidth", ctx).FloatValue ?? 0.0, 1);
                TextStrokeColor = AnimationEvaluator.EvaluateClipProperty(clip, "text.strokeColor", ctx).ColorHex ?? "#000000";
                TextShadowEnabled = AnimationEvaluator.EvaluateClipProperty(clip, "text.shadowEnabled", ctx).BoolValue ?? false;
                TextShadowColor = AnimationEvaluator.EvaluateClipProperty(clip, "text.shadowColor", ctx).ColorHex ?? "#000000";
            }

            if (clip.Type == TrackType.Effect && clip.Effect is { } fx)
            {
                if (fx.Kind == EffectKind.BassPulse)
                {
                    BassPulseSensitivity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.bassPulse.sensitivity", ctx).FloatValue ?? 1.2, 2);
                    BassPulseIntensity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.bassPulse.intensity", ctx).FloatValue ?? 0.85, 2);
                    BassPulseMinScale = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.bassPulse.minScale", ctx).FloatValue ?? 1.0, 2);
                    BassPulseMaxScale = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.bassPulse.maxScale", ctx).FloatValue ?? 1.08, 2);
                }
                else if (fx.Kind == EffectKind.BeatFlash)
                {
                    BeatFlashIntensityPercent = Math.Round((AnimationEvaluator.EvaluateClipProperty(clip, "effect.beatFlash.intensity", ctx).FloatValue ?? 0.35) * 100.0, 0);
                    BeatFlashColor = AnimationEvaluator.EvaluateClipProperty(clip, "effect.beatFlash.color", ctx).ColorHex ?? "#FFFFFF";
                    string? blendStr = AnimationEvaluator.EvaluateClipProperty(clip, "effect.beatFlash.blendMode", ctx).EnumValue;
                    if (Enum.TryParse<EffectBlendMode>(blendStr, ignoreCase: true, out EffectBlendMode parsedBlend))
                    {
                        BeatFlashBlendMode = parsedBlend;
                    }
                }
                else if (fx.Kind == EffectKind.Glow)
                {
                    GlowIntensity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.glow.intensity", ctx).FloatValue ?? 0.85, 2);
                    GlowRadiusPx = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.glow.radius", ctx).FloatValue ?? 6.0, 1);
                    GlowThreshold = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.glow.threshold", ctx).FloatValue ?? 0.35, 2);
                }
                else if (fx.Kind == EffectKind.Vignette)
                {
                    VignetteIntensity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.vignette.intensity", ctx).FloatValue ?? 0.55, 2);
                    VignetteSoftness = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.vignette.softness", ctx).FloatValue ?? 0.55, 2);
                }
            }
        }
        finally
        {
            _syncingScale = false;
            _syncingFromModel = false;
        }
    }

    private AnimationEvaluationContext CreateEvalContext(Clip clip) => new(
        GlobalTimeUs: _currentPlayheadUs,
        ClipStartUs: clip.StartUs,
        ClipDurationUs: clip.DurationUs);

    private void SyncFromClip(Track? track, Clip clip, bool isNewSelection = false)
    {
        AnimationEvaluationContext ctx = CreateEvalContext(clip);
        _syncingScale = true;
        try
        {
            AnimationValue pos = AnimationEvaluator.EvaluateClipProperty(clip, "transform.position", ctx);
            PosX = Math.Round(pos.X ?? 0.5, 3);
            PosY = Math.Round(pos.Y ?? 0.5, 3);

            AnimationValue scale = AnimationEvaluator.EvaluateClipProperty(clip, "transform.scale", ctx);
            double sx = Math.Round((scale.X ?? 1.0) * 100.0, 1);
            double sy = Math.Round((scale.Y ?? scale.X ?? 1.0) * 100.0, 1);
            ScalePercent = sx;
            ScaleXPercent = sx;
            ScaleYPercent = sy;
            if (isNewSelection)
            {
                LinkScaleXY = Math.Abs(sx - sy) < 0.05;
            }
            else if (Math.Abs(sx - sy) >= 0.05)
            {
                LinkScaleXY = false;
            }

            RotationDegrees = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "transform.rotation", ctx).FloatValue ?? 0.0, 1);
            OpacityPercent = Math.Round((AnimationEvaluator.EvaluateClipProperty(clip, "transform.opacity", ctx).FloatValue ?? 1.0) * 100.0, 1);

            AnimationValue anchor = AnimationEvaluator.EvaluateClipProperty(clip, "transform.anchor", ctx);
            AnchorX = Math.Round(anchor.X ?? 0.5, 3);
            AnchorY = Math.Round(anchor.Y ?? 0.5, 3);

            AnimationValue skew = AnimationEvaluator.EvaluateClipProperty(clip, "transform.skew", ctx);
            SkewXDegrees = Math.Round(skew.X ?? 0.0, 1);
            SkewYDegrees = Math.Round(skew.Y ?? 0.0, 1);
        }
        finally
        {
            _syncingScale = false;
        }

        int legacyKfCount = (clip.Transform?.X.Keyframes.Count ?? 0)
            + (clip.Transform?.Y.Keyframes.Count ?? 0)
            + (clip.Transform?.Scale.Keyframes.Count ?? 0)
            + (clip.Transform?.Opacity.Keyframes.Count ?? 0);
        int v2KfCount = clip.Animation?.Tracks.Sum(t => t.Keyframes.Count) ?? 0;
        int kfCount = v2KfCount > 0 ? v2KfCount : legacyKfCount;
        TransformKeyframeSummary = kfCount == 0 ? "No keyframes" : $"{kfCount} keyframe(s)";
        SyncModulationFromTransform(clip.Transform);
        ClipFitMode = clip.FitMode ?? FitMode.Cover;
        CropTop = Math.Round((clip.Crop?.Top ?? 0.0) * 100.0, 1);
        CropRight = Math.Round((clip.Crop?.Right ?? 0.0) * 100.0, 1);
        CropBottom = Math.Round((clip.Crop?.Bottom ?? 0.0) * 100.0, 1);
        CropLeft = Math.Round((clip.Crop?.Left ?? 0.0) * 100.0, 1);

        ImageBlurRadiusPx = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "appearance.blur", ctx).FloatValue ?? 0.0, 1);
        ImageBrightnessPercent = Math.Round((AnimationEvaluator.EvaluateClipProperty(clip, "appearance.brightness", ctx).FloatValue ?? 0.0) * 100.0, 0);
        ImageContrastPercent = Math.Round((AnimationEvaluator.EvaluateClipProperty(clip, "appearance.contrast", ctx).FloatValue ?? 1.0) * 100.0, 0);
        ImageSaturationPercent = Math.Round((AnimationEvaluator.EvaluateClipProperty(clip, "appearance.saturation", ctx).FloatValue ?? 1.0) * 100.0, 0);
        ImageHueDegrees = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "appearance.hue", ctx).FloatValue ?? 0.0, 1);
        ImageTintColor = AnimationEvaluator.EvaluateClipProperty(clip, "appearance.tintColor", ctx).ColorHex ?? "#FFFFFF00";
        ImageCircularMask = AnimationEvaluator.EvaluateClipProperty(clip, "appearance.circularMask", ctx).BoolValue ?? false;

        ClipTimingBehavior = clip.TimingBehavior;
        ClipEndBehavior = clip.EndBehavior;
        PlaybackSpeed = clip.PlaybackSpeed ?? 1.0;
        ClipEnabled = clip.Enabled;
        ClipTimingSummary = $"{TimeUs.Format(clip.StartUs)} - {TimeUs.Format(clip.EndUs)} ({TimeUs.Format(clip.DurationUs)})";

        VideoAudioEnabled = clip.VideoAudio?.Enabled ?? false;
        VideoAudioVolumePercent = Math.Round((clip.VideoAudio?.Volume ?? 1.0) * 100.0, 0);
        VideoIncludeInAnalysisMix = VideoAudioEnabled && (clip.VideoAudio?.IncludeInAnalysisMix ?? false);

        if (clip.Visualizer is { } viz)
        {
            VisualizerStyle = viz.Style;
            VisualizerSize = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.size", ctx).FloatValue ?? viz.Size, 3);
            VisualizerBarCount = viz.BarCount;
            VisualizerBarThickness = viz.BarThickness;
            VisualizerBarGap = viz.BarGap;
            VisualizerCornerRadius = viz.CornerRadius;
            VisualizerMirrored = AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.mirrored", ctx).BoolValue ?? viz.Mirrored;
            VisualizerLineThickness = viz.LineThickness ?? 2.5;
            VisualizerAmplitude = viz.Amplitude ?? 1.0;
            VisualizerPrimaryColor = AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.primaryColor", ctx).ColorHex ?? viz.PrimaryColor;
            VisualizerSecondaryColor = AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.secondaryColor", ctx).ColorHex ?? viz.SecondaryColor;
            VisualizerFrequencyBand = viz.FrequencyBand;
            VisualizerFreqMinHz = viz.FrequencyMinHz;
            VisualizerFreqMaxHz = viz.FrequencyMaxHz;
            VisualizerSensitivity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.sensitivity", ctx).FloatValue ?? viz.Sensitivity.Value, 2);
            VisualizerSmoothing = viz.Smoothing;
            VisualizerIntensity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "visualizer.intensity", ctx).FloatValue ?? viz.Intensity.Value, 2);
        }

        if (clip.Effect is { } fx)
        {
            EffectTargetMode = fx.Targeting.Mode;
            RebuildEffectTargetTrackOptions(track, fx);

            BassPulseBand = fx.FrequencyBand ?? FrequencyBand.Bass;
            BassPulseSensitivity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.bassPulse.sensitivity", ctx).FloatValue ?? (fx.Sensitivity?.Value ?? 1.2), 2);
            BassPulseIntensity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.bassPulse.intensity", ctx).FloatValue ?? (fx.Intensity?.Value ?? 0.85), 2);
            BassPulseMinScale = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.bassPulse.minScale", ctx).FloatValue ?? (fx.MinScale?.Value ?? 1.0), 2);
            BassPulseMaxScale = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.bassPulse.maxScale", ctx).FloatValue ?? (fx.MaxScale?.Value ?? 1.08), 2);
            BassPulseAttackMs = fx.AttackMs ?? 35.0;
            BassPulseReleaseMs = fx.ReleaseMs ?? 180.0;
            BassPulseSmoothing = fx.Smoothing ?? 0.35;

            BeatFlashSensitivity = fx.BeatSensitivity ?? 1.0;
            BeatFlashDurationMs = fx.FlashDurationMs ?? 90.0;
            BeatFlashIntensityPercent = Math.Round((AnimationEvaluator.EvaluateClipProperty(clip, "effect.beatFlash.intensity", ctx).FloatValue ?? (fx.FlashIntensity?.Value ?? 0.45)) * 100.0, 0);
            BeatFlashFadeOutMs = fx.FadeOutMs ?? 120.0;
            BeatFlashColor = AnimationEvaluator.EvaluateClipProperty(clip, "effect.beatFlash.color", ctx).ColorHex ?? (fx.Color ?? "#FFFFFF");
            string? blendStr = AnimationEvaluator.EvaluateClipProperty(clip, "effect.beatFlash.blendMode", ctx).EnumValue;
            BeatFlashBlendMode = Enum.TryParse<EffectBlendMode>(blendStr, ignoreCase: true, out EffectBlendMode parsedBlend)
                ? parsedBlend
                : (fx.BlendMode ?? EffectBlendMode.Add);

            GlowIntensity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.glow.intensity", ctx).FloatValue ?? (fx.Intensity?.Value ?? 0.85), 2);
            GlowRadiusPx = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.glow.radius", ctx).FloatValue ?? (fx.RadiusPx ?? 6.0), 1);
            GlowThreshold = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.glow.threshold", ctx).FloatValue ?? (fx.Threshold ?? 0.35), 2);
            VignetteIntensity = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.vignette.intensity", ctx).FloatValue ?? (fx.Intensity?.Value ?? 0.55), 2);
            VignetteSoftness = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "effect.vignette.softness", ctx).FloatValue ?? (fx.Softness ?? 0.55), 2);
        }

        if (clip.Text is { } txt)
        {
            TextContent = txt.Content;
            TextFontFamily = txt.FontFamily;
            TextFontSize = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "text.fontSize", ctx).FloatValue ?? txt.FontSize, 1);
            TextFontWeight = txt.FontWeight;
            TextIsBold = txt.FontWeight == TextFontWeight.Bold;
            TextIsItalic = txt.IsItalic;
            TextUppercase = txt.Uppercase;
            TextAlignment = txt.Alignment;
            TextColor = AnimationEvaluator.EvaluateClipProperty(clip, "text.color", ctx).ColorHex ?? txt.Color;
            TextStrokeWidthPx = Math.Round(AnimationEvaluator.EvaluateClipProperty(clip, "text.strokeWidth", ctx).FloatValue ?? txt.StrokeWidthPx, 1);
            TextStrokeColor = AnimationEvaluator.EvaluateClipProperty(clip, "text.strokeColor", ctx).ColorHex ?? txt.StrokeColor;
            TextShadowEnabled = AnimationEvaluator.EvaluateClipProperty(clip, "text.shadowEnabled", ctx).BoolValue ?? txt.ShadowEnabled;
            TextShadowColor = AnimationEvaluator.EvaluateClipProperty(clip, "text.shadowColor", ctx).ColorHex ?? txt.ShadowColor;
        }
    }

    private void RebuildEffectTargetTrackOptions(Track? effectTrack, EffectPayload fx)
    {
        AvailableTargetTracks.Clear();
        if (_project is null || effectTrack is null)
        {
            AffectedLayerSummary = "0 layers below";
            return;
        }

        HashSet<string> selectedIds = new(fx.Targeting.TargetTrackIds, StringComparer.Ordinal);
        // Spec 10.2: ONLY visual tracks strictly below the Effect track Z-order appear in the checklist!
        List<Track> eligibleBelow = _project.Tracks
            .Where(t => t.ZOrder < effectTrack.ZOrder && t.Type != TrackType.Audio)
            .OrderByDescending(t => t.ZOrder)
            .ToList();

        foreach (Track candidate in eligibleBelow)
        {
            AvailableTargetTracks.Add(new EffectTargetTrackOption(
                candidate.Id,
                candidate.Name,
                candidate.Type,
                selectedIds.Contains(candidate.Id),
                CommitEffectTargeting));
        }

        IReadOnlyList<Track> affected = TimelineEditingRules.GetAffectedTracksForEffect(_project, effectTrack, fx);
        AffectedLayerSummary = fx.Targeting.Mode == EffectTargetMode.AllBelow
            ? $"{affected.Count} layer(s) below"
            : $"{affected.Count} specific track(s) selected";
    }

    // --- Project Settings Commits ---
    partial void OnSelectedCanvasPresetChanged(CanvasPreset value)
    {
        if (_syncingFromModel || _project is null || _commandHistory is null || _project.Canvas.AspectPreset == value)
            return;

        _commandHistory.Execute(new UpdateCanvasSettingsCommand(_project, value, _project.Canvas.Fps, () =>
        {
            RefreshFromProject();
            _onProjectMutated?.Invoke();
        }));
    }

    partial void OnSelectedFpsChanged(int value)
    {
        if (_syncingFromModel || _project is null || _commandHistory is null || value is not (30 or 60) || _project.Canvas.Fps == value)
            return;

        _commandHistory.Execute(new UpdateCanvasSettingsCommand(_project, _project.Canvas.AspectPreset, value, () =>
        {
            RefreshFromProject();
            _onProjectMutated?.Invoke();
        }));
    }

    // --- Discrete Combo/Checkbox Property Commits ---
    partial void OnClipFitModeChanged(FitMode value) { if (!_syncingFromModel) CommitTransform(); }
    partial void OnImageCircularMaskChanged(bool value) { if (!_syncingFromModel) CommitImageFilter(); }
    partial void OnAudioModulationTargetChanged(string value)
    {
        if (!_syncingFromModel && SelectedClip is not null)
        {
            _syncingFromModel = true;
            try { SyncModulationFromTransform(SelectedClip.Transform); }
            finally { _syncingFromModel = false; }
        }
    }
    partial void OnAudioModulationSourceChanged(string value) { if (!_syncingFromModel) CommitAudioModulation(); }

    private void SyncModulationFromTransform(Transform2D? tr)
    {
        ModulatedFloat? channel = AudioModulationTarget == "Opacity" ? tr?.Opacity : tr?.Scale;
        FloatModulation? mod = channel?.Modulations.FirstOrDefault();
        AudioModulationSource = mod is not null ? mod.Source.ToString() : "None";
        AudioModulationAmount = mod is not null ? Math.Round(mod.Amount, 2) : 0.25;
    }

    [RelayCommand]
    public void CommitAudioModulation()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || !HasTransformSection) return;

        string target = AudioModulationTarget;
        string source = AudioModulationSource;
        double amount = Math.Clamp(AudioModulationAmount, -2.0, 2.0);
        _commandHistory.Execute(new UpdateClipPropertiesCommand(_project, SelectedClip, $"Audio Link {target} '{SelectedClip.Name}'", c =>
        {
            c.Transform ??= new Transform2D();
            ModulatedFloat channel = target == "Opacity" ? c.Transform.Opacity : c.Transform.Scale;
            channel.Modulations.Clear();
            if (!string.Equals(source, "None", StringComparison.OrdinalIgnoreCase) &&
                Enum.TryParse<AudioModulationSource>(source, ignoreCase: true, out AudioModulationSource parsed))
            {
                channel.Modulations.Add(new FloatModulation
                {
                    Source = parsed,
                    Amount = amount,
                    Min = target == "Opacity" ? 0.0 : 0.05,
                    Max = target == "Opacity" ? 1.0 : 5.0
                });
            }
        }));

        _onProjectMutated?.Invoke();
    }
    partial void OnClipTimingBehaviorChanged(TimingBehavior value)
    {
        if (_syncingFromModel || _project is null || _commandHistory is null || SelectedClip is null) return;
        if (SelectedClip.TimingBehavior == value) return;
        _commandHistory.Execute(new SetClipTimingBehaviorCommand(_project, SelectedClip, value));
        _onProjectMutated?.Invoke();
    }

    partial void OnClipEndBehaviorChanged(EndBehavior value)
    {
        if (_syncingFromModel || _project is null || _commandHistory is null || SelectedClip is null) return;
        if (SelectedClip.EndBehavior == value) return;
        _commandHistory.Execute(new SetClipEndBehaviorCommand(_project, SelectedClip, value));
        _onProjectMutated?.Invoke();
    }

    partial void OnClipEnabledChanged(bool value)
    {
        if (_syncingFromModel || _project is null || _commandHistory is null || SelectedClip is null) return;
        if (SelectedClip.Enabled == value) return;
        _commandHistory.Execute(new ToggleClipEnabledCommand(_project, SelectedClip, value));
        _onProjectMutated?.Invoke();
    }

    partial void OnVideoAudioEnabledChanged(bool value)
    {
        if (!_syncingFromModel)
        {
            if (!value) VideoIncludeInAnalysisMix = false;
            CommitVideoAudio();
        }
    }

    partial void OnVideoIncludeInAnalysisMixChanged(bool value)
    {
        if (!_syncingFromModel) CommitVideoAudio();
    }

    partial void OnVisualizerStyleChanged(VisualizerStyle value) { if (!_syncingFromModel) CommitVisualizerProperties(); }
    partial void OnVisualizerFrequencyBandChanged(FrequencyBand value) { if (!_syncingFromModel) CommitVisualizerProperties(); }
    partial void OnVisualizerMirroredChanged(bool value) { if (!_syncingFromModel) CommitVisualizerProperties(); }
    partial void OnEffectTargetModeChanged(EffectTargetMode value) { if (!_syncingFromModel) CommitEffectTargeting(); }
    partial void OnBassPulseBandChanged(FrequencyBand value) { if (!_syncingFromModel) CommitEffectProperties(); }
    partial void OnBeatFlashBlendModeChanged(EffectBlendMode value) { if (!_syncingFromModel) CommitEffectProperties(); }
    partial void OnTextFontFamilyChanged(string value) { if (!_syncingFromModel) CommitTextProperties(); }
    partial void OnTextFontWeightChanged(TextFontWeight value)
    {
        if (!_syncingFromModel)
        {
            _syncingFromModel = true;
            TextIsBold = value == TextFontWeight.Bold;
            _syncingFromModel = false;
            CommitTextProperties();
        }
    }
    partial void OnTextIsBoldChanged(bool value)
    {
        if (!_syncingFromModel)
        {
            TextFontWeight = value ? TextFontWeight.Bold : TextFontWeight.Regular;
        }
    }
    partial void OnTextIsItalicChanged(bool value) { if (!_syncingFromModel) CommitTextProperties(); }
    partial void OnTextUppercaseChanged(bool value) { if (!_syncingFromModel) CommitTextProperties(); }
    partial void OnTextShadowEnabledChanged(bool value) { if (!_syncingFromModel) CommitTextProperties(); }
    partial void OnTextAlignmentChanged(TextAlignment value) { if (!_syncingFromModel) CommitTextProperties(); }

    // --- Scale X / Y Link Synchronization ---
    partial void OnScalePercentChanged(double value)
    {
        if (_syncingScale)
        {
            return;
        }

        _syncingScale = true;
        try
        {
            ScaleXPercent = value;
            if (LinkScaleXY && !_syncingFromModel)
            {
                ScaleYPercent = value;
            }
        }
        finally
        {
            _syncingScale = false;
        }
    }

    partial void OnScaleXPercentChanged(double value)
    {
        if (_syncingScale)
        {
            return;
        }

        _syncingScale = true;
        try
        {
            ScalePercent = value;
            if (LinkScaleXY && !_syncingFromModel)
            {
                ScaleYPercent = value;
            }
        }
        finally
        {
            _syncingScale = false;
        }
    }

    partial void OnScaleYPercentChanged(double value)
    {
        if (_syncingScale || _syncingFromModel || !LinkScaleXY)
        {
            return;
        }

        _syncingScale = true;
        try
        {
            ScaleXPercent = value;
            ScalePercent = value;
        }
        finally
        {
            _syncingScale = false;
        }
    }

    partial void OnLinkScaleXYChanged(bool value)
    {
        if (_syncingFromModel || !value)
        {
            return;
        }

        if (Math.Abs(ScaleYPercent - ScaleXPercent) >= 0.05)
        {
            _syncingScale = true;
            try
            {
                ScaleYPercent = ScaleXPercent;
            }
            finally
            {
                _syncingScale = false;
            }

            CommitTransform();
        }
    }

    // --- Explicit Commit Methods (1 Atomic Undo per Drag/Commit) ---
    public void CommitPreviewOverlayTransform(double normalizedX, double normalizedY, double normalizedScale, double? rotationDeg = null, double? normalizedScaleY = null)
    {
        if (_project is null || _commandHistory is null || SelectedClip is null) return;

        double x = Math.Clamp(normalizedX, -1.0, 2.0);
        double y = Math.Clamp(normalizedY, -1.0, 2.0);
        double sx = Math.Clamp(normalizedScale, 0.05, 5.0);
        double sy = normalizedScaleY.HasValue
            ? Math.Clamp(normalizedScaleY.Value, 0.05, 5.0)
            : (LinkScaleXY ? sx : Math.Clamp(ScaleYPercent / 100.0, 0.05, 5.0));

        bool useAnimationCommands = rotationDeg.HasValue
            || Math.Abs(sx - sy) > 1e-4
            || Animation.IsAutoKeyframeEnabled
            || SelectedClip.Animation?.GetTrack("transform.position") is not null
            || SelectedClip.Animation?.GetTrack("transform.scale") is not null
            || SelectedClip.Animation?.GetTrack("transform.rotation") is not null;

        if (useAnimationCommands)
        {
            AnimationEvaluationContext ctx = CreateEvalContext(SelectedClip);
            string desc = rotationDeg.HasValue
                ? $"Transform '{SelectedClip.Name}'"
                : $"Move/Scale '{SelectedClip.Name}'";
            ExecuteChainedAtomicCommands(desc, cmds =>
            {
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.position", AnimationValue.FromVector2(x, y), ctx);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.scale", AnimationValue.FromVector2(sx, sy), ctx);
                if (rotationDeg.HasValue)
                {
                    double clampedRot = Math.Clamp(rotationDeg.Value, -3600.0, 3600.0);
                    AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.rotation", AnimationValue.FromFloat(clampedRot), ctx);
                }
            });
            return;
        }

        long localUs = Math.Max(0, _currentPlayheadUs - SelectedClip.StartUs);
        ClipTransformPatch patch = new(
            X: x,
            Y: y,
            Scale: sx,
            KeyframeLocalTimeUs: localUs,
            KeyframeEasing: SelectedKeyframeEasing);

        _commandHistory.Execute(new UpdateClipTransformCommand(_project, SelectedClip, patch, $"Move/Scale '{SelectedClip.Name}'"));
        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void CommitTransform()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null) return;

        AnimationEvaluationContext ctx = CreateEvalContext(SelectedClip);
        double posX = Math.Clamp(PosX, -1.0, 2.0);
        double posY = Math.Clamp(PosY, -1.0, 2.0);
        double sx = Math.Clamp(ScaleXPercent / 100.0, 0.05, 5.0);
        double sy = LinkScaleXY ? sx : Math.Clamp(ScaleYPercent / 100.0, 0.05, 5.0);
        double rot = Math.Clamp(RotationDegrees, -3600.0, 3600.0);
        double op = Math.Clamp(OpacityPercent / 100.0, 0.0, 1.0);
        double ax = Math.Clamp(AnchorX, 0.0, 1.0);
        double ay = Math.Clamp(AnchorY, 0.0, 1.0);
        double skX = Math.Clamp(SkewXDegrees, -60.0, 60.0);
        double skY = Math.Clamp(SkewYDegrees, -60.0, 60.0);

        bool fitOrCropChanged = HasCropSection && (
            (SelectedClip.FitMode ?? FitMode.Cover) != ClipFitMode ||
            Math.Abs((SelectedClip.Crop?.Top ?? 0.0) - Math.Clamp(CropTop / 100.0, 0.0, 0.95)) > 1e-4 ||
            Math.Abs((SelectedClip.Crop?.Right ?? 0.0) - Math.Clamp(CropRight / 100.0, 0.0, 0.95)) > 1e-4 ||
            Math.Abs((SelectedClip.Crop?.Bottom ?? 0.0) - Math.Clamp(CropBottom / 100.0, 0.0, 0.95)) > 1e-4 ||
            Math.Abs((SelectedClip.Crop?.Left ?? 0.0) - Math.Clamp(CropLeft / 100.0, 0.0, 0.95)) > 1e-4);

        ExecuteChainedAtomicCommands($"Transform '{SelectedClip.Name}'", cmds =>
        {
            if (fitOrCropChanged)
            {
                FitMode fitMode = ClipFitMode;
                CropRect crop = new()
                {
                    Top = Math.Clamp(CropTop / 100.0, 0.0, 0.95),
                    Right = Math.Clamp(CropRight / 100.0, 0.0, 0.95),
                    Bottom = Math.Clamp(CropBottom / 100.0, 0.0, 0.95),
                    Left = Math.Clamp(CropLeft / 100.0, 0.0, 0.95)
                };
                AppendAndExecute(cmds, new UpdateClipPropertiesCommand(_project, SelectedClip, $"Crop/Fit '{SelectedClip.Name}'", c =>
                {
                    c.FitMode = fitMode;
                    c.Crop = crop;
                }));
            }

            if (HasTransformSection)
            {
                // Preserve legacy ModulatedFloat keyframe behavior when not using v2 animation tracks or Auto-Key.
                bool hasLegacyOnly = !Animation.IsAutoKeyframeEnabled
                    && (SelectedClip.Animation is null || !SelectedClip.Animation.HasAnyKeyframes)
                    && SelectedClip.Transform is { } tr
                    && (tr.X.Keyframes.Count > 0 || tr.Y.Keyframes.Count > 0 || tr.Scale.Keyframes.Count > 0 || tr.Opacity.Keyframes.Count > 0);

                if (hasLegacyOnly)
                {
                    long localUs = Math.Max(0, _currentPlayheadUs - SelectedClip.StartUs);
                    ClipTransformPatch legacyPatch = new(
                        X: posX,
                        Y: posY,
                        Scale: sx,
                        Opacity: op,
                        KeyframeLocalTimeUs: localUs,
                        KeyframeEasing: SelectedKeyframeEasing);
                    AppendAndExecute(cmds, new UpdateClipTransformCommand(_project, SelectedClip, legacyPatch));
                }
                else
                {
                    AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.position", AnimationValue.FromVector2(posX, posY), ctx);
                    AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.scale", AnimationValue.FromVector2(sx, sy), ctx);
                    AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.opacity", AnimationValue.FromFloat(op), ctx);
                }

                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.rotation", AnimationValue.FromFloat(rot), ctx);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.anchor", AnimationValue.FromVector2(ax, ay), ctx);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.skew", AnimationValue.FromVector2(skX, skY), ctx);
            }
        });
    }

    [RelayCommand]
    public void ResetTransform()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null) return;

        if (Animation.IsAutoKeyframeEnabled)
        {
            AnimationEvaluationContext ctx = CreateEvalContext(SelectedClip);
            ExecuteChainedAtomicCommands($"Reset Transform '{SelectedClip.Name}'", cmds =>
            {
                if (HasCropSection)
                {
                    AppendAndExecute(cmds, new UpdateClipPropertiesCommand(_project, SelectedClip, $"Reset Fit/Crop '{SelectedClip.Name}'", c =>
                    {
                        c.FitMode = FitMode.Cover;
                        c.Crop = new CropRect();
                    }));
                }

                if (HasTransformSection)
                {
                    AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.position", AnimationValue.FromVector2(0.5, 0.5), ctx);
                    AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.scale", AnimationValue.FromVector2(1.0, 1.0), ctx);
                    AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.rotation", AnimationValue.FromFloat(0.0), ctx);
                    AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.opacity", AnimationValue.FromFloat(1.0), ctx);
                    AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.anchor", AnimationValue.FromVector2(0.5, 0.5), ctx);
                    AppendAnimatedCommitIfChanged(cmds, SelectedClip, "transform.skew", AnimationValue.FromVector2(0.0, 0.0), ctx);
                }
            });
            return;
        }

        _commandHistory.Execute(new UpdateClipPropertiesCommand(_project, SelectedClip, $"Reset Transform '{SelectedClip.Name}'", c =>
        {
            c.Transform ??= new Transform2D();
            c.Transform.X.Value = 0.5;
            c.Transform.Y.Value = 0.5;
            c.Transform.Scale.Value = 1.0;
            c.Transform.ScaleY = null;
            c.Transform.Rotation.Value = 0.0;
            c.Transform.Opacity.Value = 1.0;
            c.Transform.AnchorX = 0.5;
            c.Transform.AnchorY = 0.5;
            c.Transform.SkewX = 0.0;
            c.Transform.SkewY = 0.0;
            if (HasCropSection)
            {
                c.FitMode = FitMode.Cover;
                c.Crop = new CropRect();
            }
        }));
        LinkScaleXY = true;
        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void CommitImageFilter()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || !HasCropSection) return;

        AnimationEvaluationContext ctx = CreateEvalContext(SelectedClip);
        double blur = Math.Clamp(ImageBlurRadiusPx, 0.0, 24.0);
        double brightness = Math.Clamp(ImageBrightnessPercent / 100.0, -1.0, 1.0);
        double contrast = Math.Clamp(ImageContrastPercent / 100.0, 0.0, 3.0);
        double saturation = Math.Clamp(ImageSaturationPercent / 100.0, 0.0, 3.0);
        double hue = Math.Clamp(ImageHueDegrees, -180.0, 180.0);
        string tint = AnimationValue.NormalizeColorHex(ImageTintColor, "#FFFFFF00");
        bool circular = ImageCircularMask;

        ExecuteChainedAtomicCommands($"Image Filter '{SelectedClip.Name}'", cmds =>
        {
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "appearance.blur", AnimationValue.FromFloat(blur), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "appearance.brightness", AnimationValue.FromFloat(brightness), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "appearance.contrast", AnimationValue.FromFloat(contrast), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "appearance.saturation", AnimationValue.FromFloat(saturation), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "appearance.hue", AnimationValue.FromFloat(hue), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "appearance.tintColor", AnimationValue.FromColor(tint), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "appearance.circularMask", AnimationValue.FromBool(circular), ctx);
        });
    }

    [RelayCommand]
    public void ResetImageFilter()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || !HasCropSection) return;
        _commandHistory.Execute(new UpdateClipPropertiesCommand(_project, SelectedClip, $"Reset Image Filter '{SelectedClip.Name}'", c =>
        {
            c.ImageFilter = null;
        }));
        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void CommitPlaybackSpeed()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null) return;
        double speed = Math.Clamp(PlaybackSpeed, 0.25, 4.0);
        _commandHistory.Execute(new UpdateClipPropertiesCommand(_project, SelectedClip, $"Set Playback Speed '{SelectedClip.Name}'", c =>
        {
            c.PlaybackSpeed = speed;
        }));
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void CommitVideoAudio()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || SelectedClip.Type != TrackType.Video) return;
        _commandHistory.Execute(new SetVideoAudioSettingsCommand(
            _project,
            SelectedClip,
            enabled: VideoAudioEnabled,
            volume: Math.Clamp(VideoAudioVolumePercent / 100.0, 0.0, 2.0),
            includeInAnalysisMix: VideoAudioEnabled && VideoIncludeInAnalysisMix));
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void CommitVisualizerProperties()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || SelectedClip.Type != TrackType.Visualizer) return;

        AnimationEvaluationContext ctx = CreateEvalContext(SelectedClip);
        VisualizerPayload? existing = SelectedClip.Visualizer;
        int clampedBarCount = Math.Clamp(VisualizerBarCount, 8, 256);
        double clampedBarThick = Math.Clamp(VisualizerBarThickness, 1.0, 32.0);
        double clampedBarGap = Math.Clamp(VisualizerBarGap, 0.0, 24.0);
        double clampedCorner = Math.Clamp(VisualizerCornerRadius, 0.0, 16.0);
        double clampedLine = Math.Clamp(VisualizerLineThickness, 1.0, 24.0);
        double clampedAmp = Math.Clamp(VisualizerAmplitude, 0.1, 4.0);
        int clampedMinHz = Math.Clamp(VisualizerFreqMinHz, 20, 20000);
        int clampedMaxHz = Math.Clamp(Math.Max(clampedMinHz + 20, VisualizerFreqMaxHz), 40, 22000);
        double clampedSmooth = Math.Clamp(VisualizerSmoothing, 0.0, 0.99);

        bool nonAnimChanged = existing is null
            || existing.Style != VisualizerStyle
            || existing.BarCount != clampedBarCount
            || Math.Abs(existing.BarThickness - clampedBarThick) > 1e-4
            || Math.Abs(existing.BarGap - clampedBarGap) > 1e-4
            || Math.Abs(existing.CornerRadius - clampedCorner) > 1e-4
            || Math.Abs((existing.LineThickness ?? 2.5) - clampedLine) > 1e-4
            || Math.Abs((existing.Amplitude ?? 1.0) - clampedAmp) > 1e-4
            || existing.FrequencyBand != VisualizerFrequencyBand
            || existing.FrequencyMinHz != clampedMinHz
            || existing.FrequencyMaxHz != clampedMaxHz
            || Math.Abs(existing.Smoothing - clampedSmooth) > 1e-4;

        ExecuteChainedAtomicCommands($"Update Visualizer '{SelectedClip.Name}'", cmds =>
        {
            if (nonAnimChanged)
            {
                AppendAndExecute(cmds, new UpdateClipPropertiesCommand(_project, SelectedClip, $"Update Visualizer '{SelectedClip.Name}'", c =>
                {
                    c.Visualizer ??= new VisualizerPayload();
                    c.Visualizer.Style = VisualizerStyle;
                    c.Visualizer.BarCount = clampedBarCount;
                    c.Visualizer.BarThickness = clampedBarThick;
                    c.Visualizer.BarGap = clampedBarGap;
                    c.Visualizer.CornerRadius = clampedCorner;
                    c.Visualizer.LineThickness = clampedLine;
                    c.Visualizer.Amplitude = clampedAmp;
                    c.Visualizer.FrequencyBand = VisualizerFrequencyBand;
                    c.Visualizer.FrequencyMinHz = clampedMinHz;
                    c.Visualizer.FrequencyMaxHz = clampedMaxHz;
                    c.Visualizer.Smoothing = clampedSmooth;
                }));
            }

            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "visualizer.size", AnimationValue.FromFloat(Math.Clamp(VisualizerSize, 0.05, 2.0)), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "visualizer.mirrored", AnimationValue.FromBool(VisualizerMirrored), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "visualizer.primaryColor", AnimationValue.FromColor(VisualizerPrimaryColor), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "visualizer.secondaryColor", AnimationValue.FromColor(VisualizerSecondaryColor), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "visualizer.sensitivity", AnimationValue.FromFloat(Math.Clamp(VisualizerSensitivity, 0.1, 5.0)), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "visualizer.intensity", AnimationValue.FromFloat(Math.Clamp(VisualizerIntensity, 0.0, 3.0)), ctx);
        });
    }

    [RelayCommand]
    public void CommitEffectTargeting()
    {
        if (_project is null || _commandHistory is null || SelectedTrack is null || SelectedClip?.Effect is null) return;

        IEnumerable<string> selectedIds = AvailableTargetTracks.Where(o => o.IsSelected).Select(o => o.TrackId);
        _commandHistory.Execute(new UpdateEffectTargetingCommand(
            _project,
            SelectedTrack,
            SelectedClip,
            EffectTargetMode,
            selectedIds));

        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void CommitEffectProperties()
    {
        if (_project is null || _commandHistory is null || SelectedClip?.Effect is null) return;

        AnimationEvaluationContext ctx = CreateEvalContext(SelectedClip);
        EffectPayload fx = SelectedClip.Effect;

        ExecuteChainedAtomicCommands($"Update Effect '{SelectedClip.Name}'", cmds =>
        {
            if (fx.Kind == EffectKind.BassPulse)
            {
                double attack = Math.Clamp(BassPulseAttackMs, 1.0, 500.0);
                double release = Math.Clamp(BassPulseReleaseMs, 10.0, 2000.0);
                double smooth = Math.Clamp(BassPulseSmoothing, 0.0, 0.99);
                bool nonAnimChanged = fx.FrequencyBand != BassPulseBand
                    || Math.Abs((fx.AttackMs ?? 35.0) - attack) > 1e-4
                    || Math.Abs((fx.ReleaseMs ?? 180.0) - release) > 1e-4
                    || Math.Abs((fx.Smoothing ?? 0.35) - smooth) > 1e-4;

                if (nonAnimChanged)
                {
                    AppendAndExecute(cmds, new UpdateClipPropertiesCommand(_project, SelectedClip, $"Update Bass Pulse '{SelectedClip.Name}'", c =>
                    {
                        if (c.Effect is null) return;
                        c.Effect.FrequencyBand = BassPulseBand;
                        c.Effect.AttackMs = attack;
                        c.Effect.ReleaseMs = release;
                        c.Effect.Smoothing = smooth;
                    }));
                }

                double minScale = Math.Clamp(BassPulseMinScale, 0.5, 2.0);
                double maxScale = Math.Clamp(Math.Max(minScale, BassPulseMaxScale), 0.5, 3.0);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.bassPulse.sensitivity", AnimationValue.FromFloat(Math.Clamp(BassPulseSensitivity, 0.1, 5.0)), ctx);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.bassPulse.intensity", AnimationValue.FromFloat(Math.Clamp(BassPulseIntensity, 0.0, 3.0)), ctx);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.bassPulse.minScale", AnimationValue.FromFloat(minScale), ctx);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.bassPulse.maxScale", AnimationValue.FromFloat(maxScale), ctx);
            }
            else if (fx.Kind == EffectKind.BeatFlash)
            {
                double sens = Math.Clamp(BeatFlashSensitivity, 0.1, 3.0);
                double dur = Math.Clamp(BeatFlashDurationMs, 10.0, 1000.0);
                double fade = Math.Clamp(BeatFlashFadeOutMs, 0.0, 1500.0);
                bool nonAnimChanged = Math.Abs((fx.BeatSensitivity ?? 1.0) - sens) > 1e-4
                    || Math.Abs((fx.FlashDurationMs ?? 90.0) - dur) > 1e-4
                    || Math.Abs((fx.FadeOutMs ?? 120.0) - fade) > 1e-4;

                if (nonAnimChanged)
                {
                    AppendAndExecute(cmds, new UpdateClipPropertiesCommand(_project, SelectedClip, $"Update Beat Flash '{SelectedClip.Name}'", c =>
                    {
                        if (c.Effect is null) return;
                        c.Effect.BeatSensitivity = sens;
                        c.Effect.FlashDurationMs = dur;
                        c.Effect.FadeOutMs = fade;
                    }));
                }

                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.beatFlash.intensity", AnimationValue.FromFloat(Math.Clamp(BeatFlashIntensityPercent / 100.0, 0.0, 1.0)), ctx);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.beatFlash.color", AnimationValue.FromColor(BeatFlashColor), ctx);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.beatFlash.blendMode", AnimationValue.FromEnum(BeatFlashBlendMode.ToString()), ctx);
            }
            else if (fx.Kind == EffectKind.Glow)
            {
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.glow.intensity", AnimationValue.FromFloat(Math.Clamp(GlowIntensity, 0.0, 3.0)), ctx);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.glow.radius", AnimationValue.FromFloat(Math.Clamp(GlowRadiusPx, 1.0, 32.0)), ctx);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.glow.threshold", AnimationValue.FromFloat(Math.Clamp(GlowThreshold, 0.0, 0.98)), ctx);
            }
            else if (fx.Kind == EffectKind.Vignette)
            {
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.vignette.intensity", AnimationValue.FromFloat(Math.Clamp(VignetteIntensity, 0.0, 1.0)), ctx);
                AppendAnimatedCommitIfChanged(cmds, SelectedClip, "effect.vignette.softness", AnimationValue.FromFloat(Math.Clamp(VignetteSoftness, 0.05, 1.0)), ctx);
            }
        });
    }

    [RelayCommand]
    public void CommitTextProperties()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || SelectedClip.Type != TrackType.Text) return;

        AnimationEvaluationContext ctx = CreateEvalContext(SelectedClip);
        TextPayload? existing = SelectedClip.Text;
        string fontFamily = string.IsNullOrWhiteSpace(TextFontFamily) ? "Segoe UI" : TextFontFamily.Trim();

        bool nonAnimChanged = existing is null
            || !string.Equals(existing.Content, TextContent, StringComparison.Ordinal)
            || !string.Equals(existing.FontFamily, fontFamily, StringComparison.Ordinal)
            || existing.FontWeight != TextFontWeight
            || existing.IsItalic != TextIsItalic
            || existing.Uppercase != TextUppercase
            || existing.Alignment != TextAlignment;

        ExecuteChainedAtomicCommands($"Update Text '{SelectedClip.Name}'", cmds =>
        {
            if (nonAnimChanged)
            {
                AppendAndExecute(cmds, new UpdateClipPropertiesCommand(_project, SelectedClip, $"Update Text '{SelectedClip.Name}'", c =>
                {
                    c.Text ??= new TextPayload();
                    c.Text.Content = TextContent;
                    c.Text.FontFamily = fontFamily;
                    c.Text.FontWeight = TextFontWeight;
                    c.Text.IsItalic = TextIsItalic;
                    c.Text.Uppercase = TextUppercase;
                    c.Text.Alignment = TextAlignment;
                }));
            }

            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "text.fontSize", AnimationValue.FromFloat(Math.Clamp(TextFontSize, 8.0, 240.0)), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "text.color", AnimationValue.FromColor(TextColor), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "text.strokeWidth", AnimationValue.FromFloat(Math.Clamp(TextStrokeWidthPx, 0.0, 10.0)), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "text.strokeColor", AnimationValue.FromColor(string.IsNullOrWhiteSpace(TextStrokeColor) ? "#000000" : TextStrokeColor), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "text.shadowEnabled", AnimationValue.FromBool(TextShadowEnabled), ctx);
            AppendAnimatedCommitIfChanged(cmds, SelectedClip, "text.shadowColor", AnimationValue.FromColor(string.IsNullOrWhiteSpace(TextShadowColor) ? "#000000" : TextShadowColor), ctx);
        });
    }

    private void AppendAndExecute(List<IUndoableCommand> commands, IUndoableCommand command)
    {
        command.Execute();
        commands.Add(command);
    }

    private void AppendAnimatedCommitIfChanged(
        List<IUndoableCommand> commands,
        Clip clip,
        string propertyId,
        AnimationValue proposed,
        AnimationEvaluationContext ctx)
    {
        if (_project is null || !PropertyRegistry.TryGet(propertyId, out PropertyDefinition def) || !def.IsSupportedByClip(clip))
        {
            return;
        }

        AnimationValue clamped = PropertyRegistry.ClampValue(def, proposed);
        AnimationValue current = AnimationEvaluator.EvaluateClipProperty(clip, propertyId, ctx);
        if (AreAnimationValuesEquivalent(current, clamped))
        {
            return;
        }

        (InterpolationMode defaultInterp, EasingDefinition defaultEasing) = def.ValueType is PropertyValueType.Bool or PropertyValueType.Enum
            ? (InterpolationMode.Hold, EasingDefinition.Hold)
            : Animation.BuildCurrentEasingSelection();

        var cmd = new SetAnimatedPropertyValueCommand(
            _project,
            clip,
            propertyId,
            clamped,
            ctx.ClipLocalUs,
            Animation.IsAutoKeyframeEnabled,
            AnimationInspectorViewModel.KeyframeMatchToleranceUs,
            defaultInterp,
            defaultEasing);

        cmd.Execute();
        commands.Add(cmd);
    }

    private void ExecuteChainedAtomicCommands(string compositeDescription, Action<List<IUndoableCommand>> buildAndApply)
    {
        if (_commandHistory is null)
        {
            return;
        }

        List<IUndoableCommand> commands = [];
        try
        {
            buildAndApply(commands);
        }
        finally
        {
            // Roll back provisional executions in reverse so CommandHistory.Execute replays cleanly in one atomic step.
            for (int i = commands.Count - 1; i >= 0; i--)
            {
                commands[i].Undo();
            }
        }

        if (commands.Count == 0)
        {
            return;
        }

        IUndoableCommand atomic = commands.Count == 1
            ? commands[0]
            : new CompositeCommand(compositeDescription, commands);

        _commandHistory.Execute(atomic);
        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    private static bool AreAnimationValuesEquivalent(AnimationValue a, AnimationValue b)
    {
        if (a.Type != b.Type)
        {
            return false;
        }

        return a.Type switch
        {
            PropertyValueType.Float => Math.Abs((a.FloatValue ?? 0.0) - (b.FloatValue ?? 0.0)) < 1e-4,
            PropertyValueType.Vector2 => Math.Abs((a.X ?? 0.0) - (b.X ?? 0.0)) < 1e-4
                && Math.Abs((a.Y ?? 0.0) - (b.Y ?? 0.0)) < 1e-4,
            PropertyValueType.Color => string.Equals(
                AnimationValue.NormalizeColorHex(a.ColorHex),
                AnimationValue.NormalizeColorHex(b.ColorHex),
                StringComparison.OrdinalIgnoreCase),
            PropertyValueType.Bool => (a.BoolValue ?? false) == (b.BoolValue ?? false),
            PropertyValueType.Enum => string.Equals(a.EnumValue, b.EnumValue, StringComparison.OrdinalIgnoreCase),
            _ => a.Equals(b)
        };
    }

    [RelayCommand]
    public void CommitProjectName()
    {
        if (_syncingFromModel || _project is null || _commandHistory is null) return;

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
        SelectedClip = null;
        Animation.SelectClip(null);
        ContextKind = InspectorContextKind.ProjectSettings;
        RefreshFromProject();
        NotifyAllContextFlags();
        NotifySelectedLayerHeaderProperties();
        UpdatePropertyKeyframeIndicators();
    }

    [RelayCommand]
    public void ClearSelection()
    {
        SelectedTrack = null;
        SelectedClip = null;
        Animation.SelectClip(null);
        ContextKind = InspectorContextKind.None;
        NotifyAllContextFlags();
        NotifySelectedLayerHeaderProperties();
        UpdatePropertyKeyframeIndicators();
        RebuildCompositionEffects();
    }

    [RelayCommand]
    public void CommitTrackName()
    {
        if (_syncingFromModel || _project is null || _commandHistory is null || SelectedTrack is null) return;

        string trimmed = SelectedTrackName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || string.Equals(trimmed, SelectedTrack.Name, StringComparison.Ordinal))
        {
            SelectedTrackName = SelectedTrack.Name;
            return;
        }

        _commandHistory.Execute(new RenameTrackCommand(_project, SelectedTrack, trimmed));
        OnPropertyChanged(nameof(HeaderTitle));
        OnPropertyChanged(nameof(SelectedLayerDisplayName));
        _onProjectMutated?.Invoke();
    }

    public void SelectTrack(Track track)
    {
        SelectedTrack = track;
        SelectedClip = null;
        Animation.SelectClip(null);
        _syncingFromModel = true;
        try
        {
            SelectedTrackName = track.Name;
        }
        finally
        {
            _syncingFromModel = false;
        }

        ContextKind = InspectorContextKind.Track;
        NotifyAllContextFlags();
        NotifySelectedLayerHeaderProperties();
        UpdatePropertyKeyframeIndicators();
        RebuildCompositionEffects();
    }

    private void NotifyAllContextFlags()
    {
        OnPropertyChanged(nameof(HeaderTitle));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsProjectSettings));
        OnPropertyChanged(nameof(IsTrackSelected));
        OnPropertyChanged(nameof(IsClipSelected));
        OnPropertyChanged(nameof(IsImageClip));
        OnPropertyChanged(nameof(IsGifClip));
        OnPropertyChanged(nameof(IsVideoClip));
        OnPropertyChanged(nameof(IsVisualizerClip));
        OnPropertyChanged(nameof(IsEffectClip));
        OnPropertyChanged(nameof(IsBassPulseClip));
        OnPropertyChanged(nameof(IsBeatFlashClip));
        OnPropertyChanged(nameof(IsGlowClip));
        OnPropertyChanged(nameof(IsVignetteClip));
        OnPropertyChanged(nameof(IsTextClip));
        OnPropertyChanged(nameof(IsAudioClip));
        OnPropertyChanged(nameof(HasTransformSection));
        OnPropertyChanged(nameof(HasCropSection));
        OnPropertyChanged(nameof(HasPlaybackSection));
        OnPropertyChanged(nameof(SupportsAnimation));
    }
}
