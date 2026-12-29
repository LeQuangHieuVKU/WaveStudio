using WaveStudio.ViewModels.Dialogs;

namespace WaveStudio.ViewModels.Services;

public interface IDialogService
{
    bool IsModalOpen { get; }
    event EventHandler<bool>? ModalStateChanged;

    Task<bool> ShowNewProjectDialogAsync(NewProjectDialogViewModel viewModel);
    Task<bool> ShowConfirmDeleteProjectDialogAsync(ConfirmDeleteProjectViewModel viewModel);
    Task<bool> ShowSaveAsTemplateDialogAsync(SaveAsTemplateDialogViewModel viewModel);
    Task<CrashRecoveryChoice> ShowCrashRecoveryDialogAsync(CrashRecoveryDialogViewModel viewModel);
    Task<UnsavedChangesChoice> ShowUnsavedChangesDialogAsync(UnsavedChangesDialogViewModel viewModel);
    Task<bool> ShowSettingsDialogAsync(SettingsDialogViewModel viewModel);
    Task<bool> ShowRelinkMediaDialogAsync(RelinkMediaDialogViewModel viewModel);
    Task<bool> ShowReplaceAudioDialogAsync(ReplaceAudioDialogViewModel viewModel);
    Task<bool> ShowExportDialogAsync(ExportDialogViewModel viewModel);
    Task<bool> ShowAiAssistantDialogAsync(AiAssistantDialogViewModel viewModel);
    Task<bool> ShowLyricsEditorDialogAsync(LyricsEditorDialogViewModel viewModel);
    Task<string?> ShowRenameProjectDialogAsync(string currentName);
    Task ShowMessageAsync(string title, string message);
}
