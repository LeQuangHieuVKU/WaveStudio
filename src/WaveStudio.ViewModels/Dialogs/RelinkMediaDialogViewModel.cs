using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Common;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.ViewModels.Dialogs;

public sealed partial class RelinkMediaDialogViewModel : ObservableObject
{
    private readonly Project _project;
    private readonly MediaRelinkValidator _validator;
    private readonly IMediaProbeProvider _probeProvider;
    private readonly IFilePickerService? _filePicker;

    public RelinkMediaDialogViewModel(
        Project project,
        MediaAsset missingAsset,
        MediaRelinkValidator validator,
        IMediaProbeProvider probeProvider,
        IFilePickerService? filePicker = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        MissingAsset = missingAsset ?? throw new ArgumentNullException(nameof(missingAsset));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _probeProvider = probeProvider ?? throw new ArgumentNullException(nameof(probeProvider));
        _filePicker = filePicker;
    }

    public MediaAsset MissingAsset { get; }
    public string AssetDisplayName => MissingAsset.DisplayName;
    public string AssetTypeLabel => MissingAsset.Type.ToString();
    public string OriginalPath => MissingAsset.Path;

    public string ExpectedExtensionsLabel =>
        string.Join(", ", MediaTypeClassifier.GetSupportedExtensions(MissingAsset.Type));

    [ObservableProperty]
    private string _candidatePath = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private bool _isValidating;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private bool _isValid;

    [ObservableProperty]
    private string? _validationError;

    [ObservableProperty]
    private string? _validationSuccessSummary;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private bool _hasDurationMismatchWarning;

    [ObservableProperty]
    private string? _durationWarningMessage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private bool _acknowledgeDurationWarning;

    public RelinkValidationResult? ValidationResult { get; private set; }
    public bool IsConfirmed { get; private set; }

    public event EventHandler<bool>? RequestClose;

    [RelayCommand]
    public async Task BrowseCandidateAsync()
    {
        if (_filePicker is null)
        {
            return;
        }

        IReadOnlyList<string> exts = MediaTypeClassifier.GetSupportedExtensions(MissingAsset.Type);
        string pattern = string.Join(";", exts.Select(e => $"*{e}"));
        string filter = $"{MissingAsset.Type} Files ({pattern})|{pattern}|All Files (*.*)|*.*";

        string? initialDir = Path.GetDirectoryName(MissingAsset.Path);
        string? picked = _filePicker.PickFile($"Relink {MissingAsset.DisplayName}", filter, initialDir);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            CandidatePath = picked;
            await ValidateCandidateAsync();
        }
    }

    [RelayCommand]
    public async Task ValidateCandidateAsync()
    {
        IsValidating = true;
        IsValid = false;
        ValidationError = null;
        ValidationSuccessSummary = null;
        HasDurationMismatchWarning = false;
        DurationWarningMessage = null;
        AcknowledgeDurationWarning = false;
        ValidationResult = null;

        try
        {
            RelinkValidationResult result = await _validator.ValidateAsync(
                _project,
                MissingAsset,
                CandidatePath.Trim(),
                _probeProvider);

            ValidationResult = result;
            if (!result.IsValid)
            {
                IsValid = false;
                ValidationError = result.Error?.Message ?? "Selected replacement file is not valid.";
                return;
            }

            IsValid = true;
            HasDurationMismatchWarning = result.HasDurationMismatchWarning;
            DurationWarningMessage = result.WarningMessage;

            List<string> details = [result.DetectedType?.ToString() ?? MissingAsset.Type.ToString()];
            if (result.Width is > 0 && result.Height is > 0)
            {
                details.Add($"{result.Width}x{result.Height}");
            }

            if (result.DurationUs is > 0)
            {
                details.Add(TimeUs.Format(result.DurationUs.Value));
            }

            ValidationSuccessSummary = $"Validated replacement: {string.Join(" - ", details)}";
        }
        finally
        {
            IsValidating = false;
            ConfirmCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (!CanConfirm())
        {
            return;
        }

        IsConfirmed = true;
        RequestClose?.Invoke(this, true);
    }

    private bool CanConfirm() =>
        !IsValidating &&
        IsValid &&
        ValidationResult is { IsValid: true } &&
        (!HasDurationMismatchWarning || AcknowledgeDurationWarning);

    [RelayCommand]
    private void Cancel()
    {
        IsConfirmed = false;
        RequestClose?.Invoke(this, false);
    }
}
