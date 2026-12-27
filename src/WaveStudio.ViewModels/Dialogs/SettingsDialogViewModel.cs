using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Abstractions;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.ViewModels.Dialogs;

public sealed partial class SettingsDialogViewModel : ObservableObject
{
    private readonly AppPreferences _initial;
    private readonly IFilePickerService? _filePicker;
    private readonly IThemeController? _themeController;

    public SettingsDialogViewModel(
        AppPreferences current,
        IFilePickerService? filePicker = null,
        IThemeController? themeController = null)
    {
        _initial = current;
        _filePicker = filePicker;
        _themeController = themeController;

        _selectedTheme = current.Theme;
        _ffmpegPath = current.FfmpegPath ?? string.Empty;
        _ffprobePath = current.FfprobePath ?? string.Empty;
        _renderAdapterPreference = current.RenderAdapterPreference;
        _autoCpuEncoderFallback = current.AutoCpuEncoderFallback;
        _autosaveIntervalSeconds = Math.Clamp(current.AutosaveIntervalSeconds, 10, 600);
        _previewQualityDefault = current.PreviewQualityDefault;
        _diskCacheCapGb = Math.Clamp((int)Math.Round(current.DiskCacheCapBytes / (double)(1024UL * 1024 * 1024)), 1, 64);
        _defaultProjectsRoot = current.DefaultProjectsRoot ?? string.Empty;
    }

    public IReadOnlyList<AppTheme> AvailableThemes { get; } = [AppTheme.Dark, AppTheme.Light];
    public IReadOnlyList<string> RenderAdapterOptions { get; } = ["Auto", "DiscreteGpu", "IntegratedGpu", "SoftwareWarp"];
    public IReadOnlyList<PreviewQualityPreset> PreviewQualityOptions { get; } =
    [
        PreviewQualityPreset.Full,
        PreviewQualityPreset.Half,
        PreviewQualityPreset.Quarter
    ];

    [ObservableProperty]
    private AppTheme _selectedTheme;

    [ObservableProperty]
    private string _ffmpegPath = string.Empty;

    [ObservableProperty]
    private string _ffprobePath = string.Empty;

    [ObservableProperty]
    private string _renderAdapterPreference = "Auto";

    [ObservableProperty]
    private bool _autoCpuEncoderFallback;

    [ObservableProperty]
    private int _autosaveIntervalSeconds = 30;

    [ObservableProperty]
    private PreviewQualityPreset _previewQualityDefault = PreviewQualityPreset.Half;

    [ObservableProperty]
    private int _diskCacheCapGb = 8;

    [ObservableProperty]
    private string _defaultProjectsRoot = string.Empty;

    [ObservableProperty]
    private string? _ffmpegValidationStatus;

    [ObservableProperty]
    private bool _isFfmpegValid;

    public bool IsConfirmed { get; private set; }

    public event EventHandler<bool>? RequestClose;

    partial void OnSelectedThemeChanged(AppTheme value)
    {
        // Live preview theme switch while Settings is open.
        _themeController?.ApplyTheme(value);
    }

    public AppPreferences BuildPreferences() => _initial with
    {
        Theme = SelectedTheme,
        FfmpegPath = string.IsNullOrWhiteSpace(FfmpegPath) ? null : FfmpegPath.Trim(),
        FfprobePath = string.IsNullOrWhiteSpace(FfprobePath) ? null : FfprobePath.Trim(),
        RenderAdapterPreference = string.IsNullOrWhiteSpace(RenderAdapterPreference) ? "Auto" : RenderAdapterPreference,
        AutoCpuEncoderFallback = AutoCpuEncoderFallback,
        AutosaveIntervalSeconds = Math.Clamp(AutosaveIntervalSeconds, 10, 600),
        PreviewQualityDefault = PreviewQualityDefault,
        DiskCacheCapBytes = (ulong)Math.Clamp(DiskCacheCapGb, 1, 64) * 1024UL * 1024 * 1024,
        DefaultProjectsRoot = string.IsNullOrWhiteSpace(DefaultProjectsRoot) ? null : DefaultProjectsRoot.Trim()
    };

    [RelayCommand]
    private void BrowseFfmpeg()
    {
        string? picked = _filePicker?.PickFile("Select ffmpeg.exe", "FFmpeg Executable (ffmpeg.exe)|ffmpeg.exe|All Files (*.*)|*.*");
        if (!string.IsNullOrWhiteSpace(picked))
        {
            FfmpegPath = picked;
            string siblingProbe = Path.Combine(Path.GetDirectoryName(picked) ?? string.Empty, "ffprobe.exe");
            if (string.IsNullOrWhiteSpace(FfprobePath) && File.Exists(siblingProbe))
            {
                FfprobePath = siblingProbe;
            }

            ValidateFfmpegPath();
        }
    }

    [RelayCommand]
    private void BrowseFfprobe()
    {
        string? picked = _filePicker?.PickFile("Select ffprobe.exe", "FFprobe Executable (ffprobe.exe)|ffprobe.exe|All Files (*.*)|*.*");
        if (!string.IsNullOrWhiteSpace(picked))
        {
            FfprobePath = picked;
            ValidateFfmpegPath();
        }
    }

    [RelayCommand]
    private void BrowseProjectsRoot()
    {
        string? picked = _filePicker?.PickFolder("Select Default Projects Folder", DefaultProjectsRoot);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            DefaultProjectsRoot = picked;
        }
    }

    [RelayCommand]
    private void ValidateFfmpegPath()
    {
        if (string.IsNullOrWhiteSpace(FfmpegPath))
        {
            IsFfmpegValid = false;
            FfmpegValidationStatus = "No custom path configured (will check bundled tools\\ffmpeg or WAVESTUDIO_FFMPEG_DIR).";
            return;
        }

        if (!File.Exists(FfmpegPath))
        {
            IsFfmpegValid = false;
            FfmpegValidationStatus = "ffmpeg.exe not found at the specified path.";
            return;
        }

        if (!string.IsNullOrWhiteSpace(FfprobePath) && !File.Exists(FfprobePath))
        {
            IsFfmpegValid = false;
            FfmpegValidationStatus = "ffmpeg.exe found, but ffprobe.exe was not found at the specified path.";
            return;
        }

        IsFfmpegValid = true;
        FfmpegValidationStatus = "Executable path verified on disk (runtime codec probing runs in Phase 2/4).";
    }

    [RelayCommand]
    private void Confirm()
    {
        IsConfirmed = true;
        RequestClose?.Invoke(this, true);
    }

    public void RevertThemePreview()
    {
        if (!IsConfirmed && SelectedTheme != _initial.Theme)
        {
            _themeController?.ApplyTheme(_initial.Theme);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        IsConfirmed = false;
        RevertThemePreview();
        RequestClose?.Invoke(this, false);
    }
}
