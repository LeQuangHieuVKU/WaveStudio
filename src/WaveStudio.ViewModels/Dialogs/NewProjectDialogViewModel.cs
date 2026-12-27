using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Models;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.ViewModels.Dialogs;

public sealed partial class NewProjectDialogViewModel : ObservableObject
{
    private readonly IFilePickerService? _filePicker;

    public NewProjectDialogViewModel(
        string defaultParentDirectory,
        IFilePickerService? filePicker = null,
        string? templateName = null,
        CanvasPreset initialPreset = CanvasPreset.Landscape16x9,
        int initialFps = 60)
    {
        _filePicker = filePicker;
        _parentDirectory = defaultParentDirectory;
        _selectedPreset = initialPreset;
        _selectedFps = initialFps is 30 or 60 ? initialFps : 60;
        TemplateName = templateName;
        DialogTitle = string.IsNullOrWhiteSpace(templateName)
            ? "New Project"
            : $"New Project from Template";
        _projectName = string.IsNullOrWhiteSpace(templateName)
            ? "Untitled Project"
            : $"{templateName} Project";
    }

    public string DialogTitle { get; }
    public string? TemplateName { get; }
    public bool IsFromTemplate => !string.IsNullOrWhiteSpace(TemplateName);

    public IReadOnlyList<CanvasPresetOption> CanvasPresets { get; } =
    [
        new(CanvasPreset.Landscape16x9, "16:9 Landscape", "1920 x 1080 (YouTube / Desktop)"),
        new(CanvasPreset.Portrait9x16, "9:16 Portrait", "1080 x 1920 (TikTok / Shorts / Reels)"),
        new(CanvasPreset.Square1x1, "1:1 Square", "1080 x 1080 (Instagram / Social)")
    ];

    public IReadOnlyList<int> AvailableFps { get; } = [30, 60];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResolvedFolderPreview))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string _projectName = "Untitled Project";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResolvedFolderPreview))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string _parentDirectory = string.Empty;

    [ObservableProperty]
    private CanvasPreset _selectedPreset = CanvasPreset.Landscape16x9;

    [ObservableProperty]
    private int _selectedFps = 60;

    [ObservableProperty]
    private string? _validationError;

    public string ResolvedFolderPreview
    {
        get
        {
            string safeName = SanitizeFolderName(ProjectName);
            return string.IsNullOrWhiteSpace(ParentDirectory)
                ? safeName
                : Path.Combine(ParentDirectory, safeName);
        }
    }

    public bool IsConfirmed { get; private set; }

    public event EventHandler<bool>? RequestClose;

    public bool Validate()
    {
        if (string.IsNullOrWhiteSpace(ProjectName))
        {
            ValidationError = "Project name is required.";
            return false;
        }

        if (ProjectName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ValidationError = "Project name contains invalid filename characters.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(ParentDirectory))
        {
            ValidationError = "Storage location is required.";
            return false;
        }

        if (SelectedFps is not (30 or 60))
        {
            ValidationError = "Frame rate must be 30 or 60 FPS.";
            return false;
        }

        ValidationError = null;
        return true;
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (_filePicker is null)
        {
            return;
        }

        string? picked = _filePicker.PickFolder("Choose Project Storage Location", ParentDirectory);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            ParentDirectory = picked;
            ValidationError = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (!Validate())
        {
            return;
        }

        IsConfirmed = true;
        RequestClose?.Invoke(this, true);
    }

    private bool CanConfirm() =>
        !string.IsNullOrWhiteSpace(ProjectName) &&
        !string.IsNullOrWhiteSpace(ParentDirectory);

    [RelayCommand]
    private void Cancel()
    {
        IsConfirmed = false;
        RequestClose?.Invoke(this, false);
    }

    private static string SanitizeFolderName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Untitled Project";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(raw.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "Untitled Project" : cleaned;
    }
}

public sealed record CanvasPresetOption(CanvasPreset Preset, string Label, string Description);
