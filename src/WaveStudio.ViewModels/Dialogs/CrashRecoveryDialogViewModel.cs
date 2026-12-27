using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Abstractions;

namespace WaveStudio.ViewModels.Dialogs;

public enum CrashRecoveryChoice
{
    Cancel,
    RecoverAutosave,
    OpenLastSaved,
    SaveRecoveredAsCopy,
    RestoreSelectedBackup
}

public sealed partial class CrashRecoveryDialogViewModel : ObservableObject
{
    public CrashRecoveryDialogViewModel(string projectName, RecoveryState recoveryState)
    {
        ProjectName = projectName;
        RecoveryState = recoveryState;
        SelectedBackup = recoveryState.AvailableBackups.FirstOrDefault();
    }

    public string ProjectName { get; }
    public RecoveryState RecoveryState { get; }

    public bool IsCorrupted => RecoveryState.Status == RecoveryStatus.ProjectCorrupted;
    public bool CanRecoverAutosave => RecoveryState.HasAutosave;
    public bool CanOpenLastSaved => !IsCorrupted;
    public bool HasBackups => RecoveryState.AvailableBackups.Count > 0;

    public string SummaryMessage => IsCorrupted
        ? $"'{ProjectName}' could not be loaded because project.json is unreadable or unsupported ({RecoveryState.ProjectError?.Message ?? "corrupted data"}). The original file has not been modified."
        : $"WaveStudio found unsaved autosave data for '{ProjectName}' from a previous session.";

    public string AutosaveTimestampText => RecoveryState.AutosaveUpdatedAtUtc.HasValue
        ? RecoveryState.AutosaveUpdatedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
        : "Not available";

    public string SavedTimestampText => RecoveryState.ProjectSavedAtUtc.HasValue
        ? RecoveryState.ProjectSavedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
        : "Not available";

    public IReadOnlyList<BackupEntry> AvailableBackups => RecoveryState.AvailableBackups;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreSelectedBackupCommand))]
    private BackupEntry? _selectedBackup;

    public CrashRecoveryChoice Choice { get; private set; } = CrashRecoveryChoice.Cancel;

    public event EventHandler<CrashRecoveryChoice>? RequestClose;

    [RelayCommand(CanExecute = nameof(CanRecoverAutosave))]
    private void RecoverAutosave()
    {
        Choice = CrashRecoveryChoice.RecoverAutosave;
        RequestClose?.Invoke(this, Choice);
    }

    [RelayCommand(CanExecute = nameof(CanOpenLastSaved))]
    private void OpenLastSaved()
    {
        Choice = CrashRecoveryChoice.OpenLastSaved;
        RequestClose?.Invoke(this, Choice);
    }

    [RelayCommand(CanExecute = nameof(CanRecoverAutosave))]
    private void SaveRecoveredAsCopy()
    {
        Choice = CrashRecoveryChoice.SaveRecoveredAsCopy;
        RequestClose?.Invoke(this, Choice);
    }

    [RelayCommand(CanExecute = nameof(CanRestoreSelectedBackup))]
    private void RestoreSelectedBackup()
    {
        Choice = CrashRecoveryChoice.RestoreSelectedBackup;
        RequestClose?.Invoke(this, Choice);
    }

    private bool CanRestoreSelectedBackup() => SelectedBackup is not null;

    [RelayCommand]
    private void Cancel()
    {
        Choice = CrashRecoveryChoice.Cancel;
        RequestClose?.Invoke(this, Choice);
    }
}
