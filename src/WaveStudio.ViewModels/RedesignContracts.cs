using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Models;
using WaveStudio.Core.Presets;

namespace WaveStudio.ViewModels;

public enum StudioWorkspaceMode
{
    Visualizer,
    Animation,
    Export
}

public enum LeftNavSection
{
    Project,
    Assets,
    Presets,
    Visualizers,
    Effects,
    Text,
    Elements,
    Transitions,
    Audio
}

public enum InspectorTab
{
    Inspector,
    Effects,
    AudioReactivity
}

public sealed partial class PresetLibraryItemViewModel : ObservableObject
{
    private readonly Action<PresetLibraryItemViewModel>? _onApply;
    private readonly Action<PresetLibraryItemViewModel>? _onDelete;
    private readonly Action<PresetLibraryItemViewModel>? _onFavoriteToggled;

    public PresetLibraryItemViewModel(
        CreatorPreset preset,
        string category,
        string previewKind,
        string primaryHex,
        string secondaryHex,
        bool isFavorite = false,
        Action<PresetLibraryItemViewModel>? onApply = null,
        Action<PresetLibraryItemViewModel>? onDelete = null,
        Action<PresetLibraryItemViewModel>? onFavoriteToggled = null)
    {
        Preset = preset ?? throw new ArgumentNullException(nameof(preset));
        Category = category;
        PreviewKind = previewKind;
        PrimaryHex = primaryHex;
        SecondaryHex = secondaryHex;
        _isFavorite = isFavorite;
        _onApply = onApply;
        _onDelete = onDelete;
        _onFavoriteToggled = onFavoriteToggled;
    }

    public CreatorPreset Preset { get; }
    public string Id => Preset.Id;
    public string Name => Preset.Name;
    public string Description => Preset.Description;
    public bool IsBuiltIn => Preset.IsBuiltIn;
    public TrackType TrackType => Preset.TrackType;
    public string Category { get; }
    public string PreviewKind { get; }
    public string PrimaryHex { get; }
    public string SecondaryHex { get; }

    [ObservableProperty]
    private bool _isFavorite;

    [RelayCommand]
    private void ToggleFavorite()
    {
        IsFavorite = !IsFavorite;
        _onFavoriteToggled?.Invoke(this);
    }

    [RelayCommand]
    private void Apply() => _onApply?.Invoke(this);

    [RelayCommand]
    private void Delete() => _onDelete?.Invoke(this);

    public static PresetLibraryItemViewModel FromPreset(
        CreatorPreset preset,
        bool isFavorite = false,
        Action<PresetLibraryItemViewModel>? onApply = null,
        Action<PresetLibraryItemViewModel>? onDelete = null,
        Action<PresetLibraryItemViewModel>? onFavoriteToggled = null)
    {
        ArgumentNullException.ThrowIfNull(preset);

        string category;
        string previewKind;
        string primaryHex;
        string secondaryHex;

        if (preset.Visualizer is { } viz)
        {
            category = viz.Style switch
            {
                VisualizerStyle.Circle => "Circle",
                VisualizerStyle.Spectrum => "Spectrum",
                VisualizerStyle.Waveform => "Waveform",
                VisualizerStyle.Particles => "Particles",
                _ => "Circle"
            };

            if (string.Equals(preset.Id, "builtin-dual-spectrum", StringComparison.OrdinalIgnoreCase) ||
                (viz.Style == VisualizerStyle.Spectrum && viz.Mirrored))
            {
                previewKind = "DualSpectrum";
            }
            else if (string.Equals(preset.Id, "builtin-liquid-wave", StringComparison.OrdinalIgnoreCase))
            {
                previewKind = "LiquidWave";
            }
            else if (viz.Style == VisualizerStyle.Particles ||
                     string.Equals(preset.Id, "builtin-particle-circle", StringComparison.OrdinalIgnoreCase))
            {
                previewKind = "ParticleCircle";
            }
            else
            {
                previewKind = category;
            }

            primaryHex = string.IsNullOrWhiteSpace(viz.PrimaryColor) ? "#38BDF8" : viz.PrimaryColor;
            secondaryHex = string.IsNullOrWhiteSpace(viz.SecondaryColor) ? "#A855F7" : viz.SecondaryColor;
        }
        else if (preset.Category == PresetCategory.Effect || preset.TrackType == TrackType.Effect)
        {
            category = "Effect";
            previewKind = preset.Effect?.Kind.ToString() ?? "Effect";
            primaryHex = string.IsNullOrWhiteSpace(preset.Effect?.Color) ? "#A855F7" : preset.Effect.Color;
            secondaryHex = "#EC4899";
        }
        else if (preset.Category == PresetCategory.Branding)
        {
            category = "Branding";
            previewKind = "Branding";
            primaryHex = string.IsNullOrWhiteSpace(preset.Text?.Color) ? "#E2E8F0" : preset.Text.Color;
            secondaryHex = "#6366F1";
        }
        else if (preset.Category == PresetCategory.IntroOutro)
        {
            category = "IntroOutro";
            previewKind = "IntroOutro";
            primaryHex = string.IsNullOrWhiteSpace(preset.Text?.Color) ? "#FFFFFF" : preset.Text.Color;
            secondaryHex = "#A855F7";
        }
        else
        {
            category = preset.TrackType == TrackType.Text ? "Branding" : "Effect";
            previewKind = category;
            primaryHex = "#8B5CF6";
            secondaryHex = "#38BDF8";
        }

        return new PresetLibraryItemViewModel(
            preset,
            category,
            previewKind,
            primaryHex,
            secondaryHex,
            isFavorite,
            onApply,
            onDelete,
            onFavoriteToggled);
    }
}

public sealed partial class EffectStackItemViewModel : ObservableObject
{
    private readonly Action<EffectStackItemViewModel>? _onSelect;
    private readonly Action<EffectStackItemViewModel, bool>? _onToggleEnabled;
    private readonly Action<EffectStackItemViewModel>? _onMoveUp;
    private readonly Action<EffectStackItemViewModel>? _onMoveDown;
    private readonly Action<EffectStackItemViewModel>? _onDelete;
    private readonly Action<EffectStackItemViewModel>? _onReset;
    private bool _suppressCallbacks;

    public EffectStackItemViewModel(
        string trackId,
        string clipId,
        string name,
        EffectKind kind,
        bool isEnabled,
        bool isSelected,
        Action<EffectStackItemViewModel>? onSelect = null,
        Action<EffectStackItemViewModel, bool>? onToggleEnabled = null,
        Action<EffectStackItemViewModel>? onMoveUp = null,
        Action<EffectStackItemViewModel>? onMoveDown = null,
        Action<EffectStackItemViewModel>? onDelete = null,
        Action<EffectStackItemViewModel>? onReset = null)
    {
        TrackId = trackId;
        ClipId = clipId;
        Name = name;
        Kind = kind;
        _onSelect = onSelect;
        _onToggleEnabled = onToggleEnabled;
        _onMoveUp = onMoveUp;
        _onMoveDown = onMoveDown;
        _onDelete = onDelete;
        _onReset = onReset;

        _suppressCallbacks = true;
        _isEnabled = isEnabled;
        _isSelected = isSelected;
        _suppressCallbacks = false;
    }

    public string TrackId { get; }
    public string ClipId { get; }
    public string Name { get; }
    public EffectKind Kind { get; }

    public string KindLabel => Kind switch
    {
        EffectKind.BassPulse => "Bass Pulse",
        EffectKind.BeatFlash => "Beat Flash",
        EffectKind.Glow => "Glow / Bloom",
        EffectKind.Vignette => "Vignette",
        _ => Kind.ToString()
    };

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsEnabledChanged(bool value)
    {
        if (_suppressCallbacks)
        {
            return;
        }

        _onToggleEnabled?.Invoke(this, value);
    }

    [RelayCommand]
    private void Select() => _onSelect?.Invoke(this);

    [RelayCommand]
    private void ToggleEnabled() => IsEnabled = !IsEnabled;

    [RelayCommand]
    private void MoveUp() => _onMoveUp?.Invoke(this);

    [RelayCommand]
    private void MoveDown() => _onMoveDown?.Invoke(this);

    [RelayCommand]
    private void Delete() => _onDelete?.Invoke(this);

    [RelayCommand]
    private void Reset() => _onReset?.Invoke(this);
}
