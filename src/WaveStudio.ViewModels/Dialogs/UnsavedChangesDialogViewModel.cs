using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace WaveStudio.ViewModels.Dialogs;

public enum UnsavedChangesChoice
{
    Cancel,
    Save,
    DontSave
}

public sealed partial class UnsavedChangesDialogViewModel : ObservableObject
{
    public UnsavedChangesDialogViewModel(string projectName, string actionContext = "closing")
    {
        ProjectName = projectName;
        Message = $"'{projectName}' has unsaved changes. Save before {actionContext}?";
    }

    public string ProjectName { get; }
    public string Message { get; }

    public UnsavedChangesChoice Choice { get; private set; } = UnsavedChangesChoice.Cancel;

    public event EventHandler<UnsavedChangesChoice>? RequestClose;

    [RelayCommand]
    private void Save()
    {
        Choice = UnsavedChangesChoice.Save;
        RequestClose?.Invoke(this, Choice);
    }

    [RelayCommand]
    private void DontSave()
    {
        Choice = UnsavedChangesChoice.DontSave;
        RequestClose?.Invoke(this, Choice);
    }

    [RelayCommand]
    private void Cancel()
    {
        Choice = UnsavedChangesChoice.Cancel;
        RequestClose?.Invoke(this, Choice);
    }
}
