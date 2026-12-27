using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace WaveStudio.ViewModels.Dialogs;

public sealed partial class ConfirmDeleteProjectViewModel : ObservableObject
{
    public ConfirmDeleteProjectViewModel(string projectName, string folderPath)
    {
        ProjectName = projectName;
        FolderPath = folderPath;
    }

    public string ProjectName { get; }
    public string FolderPath { get; }

    [ObservableProperty]
    private bool _deleteFolderToRecycleBin;

    public bool IsConfirmed { get; private set; }

    public event EventHandler<bool>? RequestClose;

    [RelayCommand]
    private void Confirm()
    {
        IsConfirmed = true;
        RequestClose?.Invoke(this, true);
    }

    [RelayCommand]
    private void Cancel()
    {
        IsConfirmed = false;
        RequestClose?.Invoke(this, false);
    }
}
