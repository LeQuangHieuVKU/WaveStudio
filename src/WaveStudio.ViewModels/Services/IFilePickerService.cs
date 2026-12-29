namespace WaveStudio.ViewModels.Services;

public interface IFilePickerService
{
    string? PickFolder(string title, string? initialDirectory = null);
    string? PickFile(string title, string filter, string? initialDirectory = null);
    IReadOnlyList<string> PickFiles(string title, string filter, string? initialDirectory = null) =>
        PickFile(title, filter, initialDirectory) is { Length: > 0 } single ? [single] : [];
    string? PickSaveFile(string title, string filter, string? defaultFileName = null, string? initialDirectory = null);
    void RevealInExplorer(string path);
}
