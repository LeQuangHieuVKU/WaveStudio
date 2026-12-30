using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;
using WaveStudio.Core.Timeline;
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
    private bool _syncingFromModel;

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
    [ObservableProperty] private double _posX = 0.5;
    [ObservableProperty] private double _posY = 0.5;
    [ObservableProperty] private double _scalePercent = 100.0;
    [ObservableProperty] private double _opacityPercent = 100.0;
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

    public void BindProject(Project project, CommandHistory commandHistory, Action onProjectMutated, Action<long>? seekPlayhead = null)
    {
        _project = project;
        _commandHistory = commandHistory;
        _onProjectMutated = onProjectMutated;
        _seekPlayhead = seekPlayhead;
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
    }

    public void SelectClip(Track track, Clip clip)
    {
        SelectedTrack = track;
        SelectedClip = clip;

        _syncingFromModel = true;
        try
        {
            SyncFromClip(track, clip);
        }
        finally
        {
            _syncingFromModel = false;
        }

        ContextKind = InspectorContextKind.Clip;
        NotifyAllContextFlags();
    }

    public void UpdateLiveMeters(float activeBassPulseScale, bool isBeatActive)
    {
        double scale = Math.Max(0.5, activeBassPulseScale > 0 ? activeBassPulseScale : 1.0);
        double range = Math.Max(0.01, BassPulseMaxScale - BassPulseMinScale);
        LiveBassPulseMeter = Math.Clamp((scale - BassPulseMinScale) / range, 0.0, 1.0);
        LiveBassPulseReadout = string.Create(CultureInfo.InvariantCulture, $"{scale:F2}x");
        LiveBeatFlashActive = isBeatActive;
    }

    public void UpdatePlayheadUs(long playheadUs)
    {
        _currentPlayheadUs = Math.Max(0, playheadUs);
        if (ContextKind == InspectorContextKind.Clip && SelectedClip is not null && HasTransformSection)
        {
            long localUs = Math.Max(0, _currentPlayheadUs - SelectedClip.StartUs);
            if (SelectedClip.Transform is { } tr &&
                (tr.X.Keyframes.Count > 0 || tr.Y.Keyframes.Count > 0 || tr.Scale.Keyframes.Count > 0 || tr.Opacity.Keyframes.Count > 0))
            {
                _syncingFromModel = true;
                try
                {
                    PosX = Math.Round(tr.X.EvaluateAt(localUs), 3);
                    PosY = Math.Round(tr.Y.EvaluateAt(localUs), 3);
                    ScalePercent = Math.Round(tr.Scale.EvaluateAt(localUs) * 100.0, 1);
                    OpacityPercent = Math.Round(tr.Opacity.EvaluateAt(localUs) * 100.0, 1);
                }
                finally
                {
                    _syncingFromModel = false;
                }
            }
        }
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

    private void SyncFromClip(Track? track, Clip clip)
    {
        long localUs = Math.Max(0, _currentPlayheadUs - clip.StartUs);
        PosX = clip.Transform is not null ? Math.Round(clip.Transform.X.EvaluateAt(localUs), 3) : 0.5;
        PosY = clip.Transform is not null ? Math.Round(clip.Transform.Y.EvaluateAt(localUs), 3) : 0.5;
        ScalePercent = Math.Round((clip.Transform?.Scale.EvaluateAt(localUs) ?? 1.0) * 100.0, 1);
        OpacityPercent = Math.Round((clip.Transform?.Opacity.EvaluateAt(localUs) ?? 1.0) * 100.0, 1);
        int kfCount = (clip.Transform?.X.Keyframes.Count ?? 0)
            + (clip.Transform?.Y.Keyframes.Count ?? 0)
            + (clip.Transform?.Scale.Keyframes.Count ?? 0)
            + (clip.Transform?.Opacity.Keyframes.Count ?? 0);
        TransformKeyframeSummary = kfCount == 0 ? "No keyframes" : $"{kfCount} keyframe(s)";
        SyncModulationFromTransform(clip.Transform);
        ClipFitMode = clip.FitMode ?? FitMode.Cover;
        CropTop = Math.Round((clip.Crop?.Top ?? 0.0) * 100.0, 1);
        CropRight = Math.Round((clip.Crop?.Right ?? 0.0) * 100.0, 1);
        CropBottom = Math.Round((clip.Crop?.Bottom ?? 0.0) * 100.0, 1);
        CropLeft = Math.Round((clip.Crop?.Left ?? 0.0) * 100.0, 1);

        ImageBlurRadiusPx = Math.Round(clip.ImageFilter?.BlurRadiusPx ?? 0.0, 1);
        ImageBrightnessPercent = Math.Round((clip.ImageFilter?.Brightness ?? 0.0) * 100.0, 0);
        ImageContrastPercent = Math.Round((clip.ImageFilter?.Contrast ?? 1.0) * 100.0, 0);
        ImageSaturationPercent = Math.Round((clip.ImageFilter?.Saturation ?? 1.0) * 100.0, 0);
        ImageCircularMask = clip.ImageFilter?.CircularMask ?? false;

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
            VisualizerSize = viz.Size;
            VisualizerBarCount = viz.BarCount;
            VisualizerBarThickness = viz.BarThickness;
            VisualizerBarGap = viz.BarGap;
            VisualizerCornerRadius = viz.CornerRadius;
            VisualizerMirrored = viz.Mirrored;
            VisualizerLineThickness = viz.LineThickness ?? 2.5;
            VisualizerAmplitude = viz.Amplitude ?? 1.0;
            VisualizerPrimaryColor = viz.PrimaryColor;
            VisualizerSecondaryColor = viz.SecondaryColor;
            VisualizerFrequencyBand = viz.FrequencyBand;
            VisualizerFreqMinHz = viz.FrequencyMinHz;
            VisualizerFreqMaxHz = viz.FrequencyMaxHz;
            VisualizerSensitivity = viz.Sensitivity.Value;
            VisualizerSmoothing = viz.Smoothing;
            VisualizerIntensity = viz.Intensity.Value;
        }

        if (clip.Effect is { } fx)
        {
            EffectTargetMode = fx.Targeting.Mode;
            RebuildEffectTargetTrackOptions(track, fx);

            BassPulseBand = fx.FrequencyBand ?? FrequencyBand.Bass;
            BassPulseSensitivity = fx.Sensitivity?.Value ?? 1.2;
            BassPulseIntensity = fx.Intensity?.Value ?? 0.85;
            BassPulseMinScale = fx.MinScale?.Value ?? 1.0;
            BassPulseMaxScale = fx.MaxScale?.Value ?? 1.08;
            BassPulseAttackMs = fx.AttackMs ?? 35.0;
            BassPulseReleaseMs = fx.ReleaseMs ?? 180.0;
            BassPulseSmoothing = fx.Smoothing ?? 0.35;

            BeatFlashSensitivity = fx.BeatSensitivity ?? 1.0;
            BeatFlashDurationMs = fx.FlashDurationMs ?? 90.0;
            BeatFlashIntensityPercent = Math.Round((fx.FlashIntensity?.Value ?? 0.45) * 100.0, 0);
            BeatFlashFadeOutMs = fx.FadeOutMs ?? 120.0;
            BeatFlashColor = fx.Color ?? "#FFFFFF";
            BeatFlashBlendMode = fx.BlendMode ?? EffectBlendMode.Add;

            GlowIntensity = fx.Intensity?.Value ?? 0.85;
            GlowRadiusPx = fx.RadiusPx ?? 6.0;
            GlowThreshold = fx.Threshold ?? 0.35;
            VignetteIntensity = fx.Intensity?.Value ?? 0.55;
            VignetteSoftness = fx.Softness ?? 0.55;
        }

        if (clip.Text is { } txt)
        {
            TextContent = txt.Content;
            TextFontFamily = txt.FontFamily;
            TextFontSize = txt.FontSize;
            TextFontWeight = txt.FontWeight;
            TextIsBold = txt.FontWeight == TextFontWeight.Bold;
            TextIsItalic = txt.IsItalic;
            TextUppercase = txt.Uppercase;
            TextAlignment = txt.Alignment;
            TextColor = txt.Color;
            TextStrokeWidthPx = Math.Round(txt.StrokeWidthPx, 1);
            TextStrokeColor = txt.StrokeColor;
            TextShadowEnabled = txt.ShadowEnabled;
            TextShadowColor = txt.ShadowColor;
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

    // --- Explicit Commit Methods (1 Atomic Undo per Drag/Commit) ---
    public void CommitPreviewOverlayTransform(double normalizedX, double normalizedY, double normalizedScale)
    {
        if (_project is null || _commandHistory is null || SelectedClip is null) return;

        long localUs = Math.Max(0, _currentPlayheadUs - SelectedClip.StartUs);
        ClipTransformPatch patch = new(
            X: Math.Clamp(normalizedX, 0.0, 1.0),
            Y: Math.Clamp(normalizedY, 0.0, 1.0),
            Scale: Math.Clamp(normalizedScale, 0.05, 5.0),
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

        long localUs = Math.Max(0, _currentPlayheadUs - SelectedClip.StartUs);
        ClipTransformPatch patch = new(
            X: Math.Clamp(PosX, 0.0, 1.0),
            Y: Math.Clamp(PosY, 0.0, 1.0),
            Scale: Math.Clamp(ScalePercent / 100.0, 0.05, 5.0),
            Opacity: Math.Clamp(OpacityPercent / 100.0, 0.0, 1.0),
            FitMode: HasCropSection ? ClipFitMode : SelectedClip.FitMode,
            Crop: HasCropSection
                ? new CropRect
                {
                    Top = Math.Clamp(CropTop / 100.0, 0.0, 0.95),
                    Right = Math.Clamp(CropRight / 100.0, 0.0, 0.95),
                    Bottom = Math.Clamp(CropBottom / 100.0, 0.0, 0.95),
                    Left = Math.Clamp(CropLeft / 100.0, 0.0, 0.95)
                }
                : SelectedClip.Crop,
            KeyframeLocalTimeUs: localUs,
            KeyframeEasing: SelectedKeyframeEasing);

        _commandHistory.Execute(new UpdateClipTransformCommand(_project, SelectedClip, patch));
        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void ResetTransform()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null) return;
        ClipTransformPatch reset = new(0.5, 0.5, 1.0, 1.0, FitMode.Cover, HasCropSection ? new CropRect() : null);
        _commandHistory.Execute(new UpdateClipTransformCommand(_project, SelectedClip, reset, $"Reset Transform '{SelectedClip.Name}'"));
        RefreshFromProject();
        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void CommitImageFilter()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || !HasCropSection) return;
        double blur = Math.Clamp(ImageBlurRadiusPx, 0.0, 24.0);
        double brightness = Math.Clamp(ImageBrightnessPercent / 100.0, -1.0, 1.0);
        double contrast = Math.Clamp(ImageContrastPercent / 100.0, 0.0, 3.0);
        double saturation = Math.Clamp(ImageSaturationPercent / 100.0, 0.0, 3.0);
        bool circular = ImageCircularMask;

        _commandHistory.Execute(new UpdateClipPropertiesCommand(_project, SelectedClip, $"Image Filter '{SelectedClip.Name}'", c =>
        {
            c.ImageFilter = new ImageFilterSettings
            {
                BlurRadiusPx = blur,
                Brightness = brightness,
                Contrast = contrast,
                Saturation = saturation,
                CircularMask = circular
            };
        }));

        RefreshFromProject();
        _onProjectMutated?.Invoke();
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

        _commandHistory.Execute(new UpdateClipPropertiesCommand(_project, SelectedClip, $"Update Visualizer '{SelectedClip.Name}'", c =>
        {
            c.Visualizer ??= new VisualizerPayload();
            c.Visualizer.Style = VisualizerStyle;
            c.Visualizer.Size = Math.Clamp(VisualizerSize, 0.05, 2.0);
            c.Visualizer.BarCount = Math.Clamp(VisualizerBarCount, 8, 256);
            c.Visualizer.BarThickness = Math.Clamp(VisualizerBarThickness, 1.0, 32.0);
            c.Visualizer.BarGap = Math.Clamp(VisualizerBarGap, 0.0, 24.0);
            c.Visualizer.CornerRadius = Math.Clamp(VisualizerCornerRadius, 0.0, 16.0);
            c.Visualizer.Mirrored = VisualizerMirrored;
            c.Visualizer.LineThickness = Math.Clamp(VisualizerLineThickness, 1.0, 24.0);
            c.Visualizer.Amplitude = Math.Clamp(VisualizerAmplitude, 0.1, 4.0);
            c.Visualizer.PrimaryColor = VisualizerPrimaryColor;
            c.Visualizer.SecondaryColor = VisualizerSecondaryColor;
            c.Visualizer.FrequencyBand = VisualizerFrequencyBand;
            c.Visualizer.FrequencyMinHz = Math.Clamp(VisualizerFreqMinHz, 20, 20000);
            c.Visualizer.FrequencyMaxHz = Math.Clamp(Math.Max(VisualizerFreqMinHz + 20, VisualizerFreqMaxHz), 40, 22000);
            c.Visualizer.Sensitivity = ModulatedFloat.From(Math.Clamp(VisualizerSensitivity, 0.1, 5.0));
            c.Visualizer.Smoothing = Math.Clamp(VisualizerSmoothing, 0.0, 0.99);
            c.Visualizer.Intensity = ModulatedFloat.From(Math.Clamp(VisualizerIntensity, 0.0, 3.0));
        }));

        _onProjectMutated?.Invoke();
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

        _commandHistory.Execute(new UpdateClipPropertiesCommand(_project, SelectedClip, $"Update Effect '{SelectedClip.Name}'", c =>
        {
            if (c.Effect is null) return;
            if (c.Effect.Kind == EffectKind.BassPulse)
            {
                c.Effect.FrequencyBand = BassPulseBand;
                c.Effect.Sensitivity = ModulatedFloat.From(Math.Clamp(BassPulseSensitivity, 0.1, 5.0));
                c.Effect.Intensity = ModulatedFloat.From(Math.Clamp(BassPulseIntensity, 0.0, 3.0));
                c.Effect.MinScale = ModulatedFloat.From(Math.Clamp(BassPulseMinScale, 0.5, 2.0));
                c.Effect.MaxScale = ModulatedFloat.From(Math.Clamp(Math.Max(BassPulseMinScale, BassPulseMaxScale), 0.5, 2.5));
                c.Effect.AttackMs = Math.Clamp(BassPulseAttackMs, 1.0, 500.0);
                c.Effect.ReleaseMs = Math.Clamp(BassPulseReleaseMs, 10.0, 2000.0);
                c.Effect.Smoothing = Math.Clamp(BassPulseSmoothing, 0.0, 0.99);
            }
            else if (c.Effect.Kind == EffectKind.BeatFlash)
            {
                c.Effect.BeatSensitivity = Math.Clamp(BeatFlashSensitivity, 0.1, 3.0);
                c.Effect.FlashDurationMs = Math.Clamp(BeatFlashDurationMs, 10.0, 1000.0);
                c.Effect.FlashIntensity = ModulatedFloat.From(Math.Clamp(BeatFlashIntensityPercent / 100.0, 0.0, 1.0));
                c.Effect.FadeOutMs = Math.Clamp(BeatFlashFadeOutMs, 0.0, 1500.0);
                c.Effect.Color = BeatFlashColor;
                c.Effect.BlendMode = BeatFlashBlendMode;
            }
            else if (c.Effect.Kind == EffectKind.Glow)
            {
                c.Effect.Intensity = ModulatedFloat.From(Math.Clamp(GlowIntensity, 0.0, 3.0));
                c.Effect.RadiusPx = Math.Clamp(GlowRadiusPx, 1.0, 32.0);
                c.Effect.Threshold = Math.Clamp(GlowThreshold, 0.0, 0.99);
            }
            else if (c.Effect.Kind == EffectKind.Vignette)
            {
                c.Effect.Intensity = ModulatedFloat.From(Math.Clamp(VignetteIntensity, 0.0, 1.0));
                c.Effect.Softness = Math.Clamp(VignetteSoftness, 0.05, 1.0);
            }
        }));

        _onProjectMutated?.Invoke();
    }

    [RelayCommand]
    public void CommitTextProperties()
    {
        if (_project is null || _commandHistory is null || SelectedClip is null || SelectedClip.Type != TrackType.Text) return;

        _commandHistory.Execute(new UpdateClipPropertiesCommand(_project, SelectedClip, $"Update Text '{SelectedClip.Name}'", c =>
        {
            c.Text ??= new TextPayload();
            c.Text.Content = TextContent;
            c.Text.FontFamily = string.IsNullOrWhiteSpace(TextFontFamily) ? "Segoe UI" : TextFontFamily.Trim();
            c.Text.FontSize = Math.Clamp(TextFontSize, 8.0, 240.0);
            c.Text.FontWeight = TextFontWeight;
            c.Text.IsItalic = TextIsItalic;
            c.Text.Uppercase = TextUppercase;
            c.Text.Alignment = TextAlignment;
            c.Text.Color = TextColor;
            c.Text.StrokeWidthPx = Math.Clamp(TextStrokeWidthPx, 0.0, 12.0);
            c.Text.StrokeColor = string.IsNullOrWhiteSpace(TextStrokeColor) ? "#000000" : TextStrokeColor;
            c.Text.ShadowEnabled = TextShadowEnabled;
            c.Text.ShadowColor = string.IsNullOrWhiteSpace(TextShadowColor) ? "#000000" : TextShadowColor;
        }));

        _onProjectMutated?.Invoke();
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
        ContextKind = InspectorContextKind.ProjectSettings;
        RefreshFromProject();
        NotifyAllContextFlags();
    }

    [RelayCommand]
    public void ClearSelection()
    {
        SelectedTrack = null;
        SelectedClip = null;
        ContextKind = InspectorContextKind.None;
        NotifyAllContextFlags();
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
        _onProjectMutated?.Invoke();
    }

    public void SelectTrack(Track track)
    {
        SelectedTrack = track;
        SelectedClip = null;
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
    }
}
