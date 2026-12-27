using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace WaveStudio.ViewModels.Dialogs;

public sealed partial class SaveAsTemplateDialogViewModel : ObservableObject
{
    public SaveAsTemplateDialogViewModel(string defaultName, string? thumbnailPath = null)
    {
        _templateName = string.IsNullOrWhiteSpace(defaultName) ? "Custom Template" : $"{defaultName} Template";
        ThumbnailPath = thumbnailPath;
    }

    public string? ThumbnailPath { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string _templateName = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private string? _validationError;

    public bool IsConfirmed { get; private set; }

    public event EventHandler<bool>? RequestClose;

    public bool Validate()
    {
        if (string.IsNullOrWhiteSpace(TemplateName))
        {
            ValidationError = "Template name is required.";
            return false;
        }

        if (TemplateName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ValidationError = "Template name contains invalid characters.";
            return false;
        }

        ValidationError = null;
        return true;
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

    private bool CanConfirm() => !string.IsNullOrWhiteSpace(TemplateName);

    [RelayCommand]
    private void Cancel()
    {
        IsConfirmed = false;
        RequestClose?.Invoke(this, false);
    }
}
