namespace WaveStudio.ViewModels.Services;

public interface IFilePickerService
{
    string? PickFolder(string title, string? initialDirectory = null);
    string? PickFile(string title, string filter, string? initialDirectory = null);
    void RevealInExplorer(string path);
}
