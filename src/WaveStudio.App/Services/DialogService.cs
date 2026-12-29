using System.Windows;
using System.Windows.Controls;
using WaveStudio.App.Views.Dialogs;
using WaveStudio.Core.Abstractions;
using WaveStudio.ViewModels.Dialogs;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.App.Services;

public sealed class DialogService : IDialogService
{
    private readonly IThemeService _themeService;
    private int _modalDepth;

    public DialogService(IThemeService themeService)
    {
        _themeService = themeService;
    }

    public bool IsModalOpen => _modalDepth > 0;
    public event EventHandler<bool>? ModalStateChanged;

    public Task<bool> ShowNewProjectDialogAsync(NewProjectDialogViewModel viewModel)
    {
        NewProjectDialog dialog = new() { DataContext = viewModel };
        viewModel.RequestClose += (_, confirmed) =>
        {
            dialog.DialogResult = confirmed;
            dialog.Close();
        };

        bool result = ShowOwnedModal(dialog) == true;
        return Task.FromResult(result);
    }

    public Task<bool> ShowConfirmDeleteProjectDialogAsync(ConfirmDeleteProjectViewModel viewModel)
    {
        ConfirmDeleteProjectDialog dialog = new() { DataContext = viewModel };
        viewModel.RequestClose += (_, confirmed) =>
        {
            dialog.DialogResult = confirmed;
            dialog.Close();
        };

        bool result = ShowOwnedModal(dialog) == true;
        return Task.FromResult(result);
    }

    public Task<bool> ShowSaveAsTemplateDialogAsync(SaveAsTemplateDialogViewModel viewModel)
    {
        SaveAsTemplateDialog dialog = new() { DataContext = viewModel };
        viewModel.RequestClose += (_, confirmed) =>
        {
            dialog.DialogResult = confirmed;
            dialog.Close();
        };

        bool result = ShowOwnedModal(dialog) == true;
        return Task.FromResult(result);
    }

    public Task<CrashRecoveryChoice> ShowCrashRecoveryDialogAsync(CrashRecoveryDialogViewModel viewModel)
    {
        CrashRecoveryDialog dialog = new() { DataContext = viewModel };
        viewModel.RequestClose += (_, _) => dialog.Close();
        _ = ShowOwnedModal(dialog);
        return Task.FromResult(viewModel.Choice);
    }

    public Task<UnsavedChangesChoice> ShowUnsavedChangesDialogAsync(UnsavedChangesDialogViewModel viewModel)
    {
        UnsavedChangesDialog dialog = new() { DataContext = viewModel };
        viewModel.RequestClose += (_, _) => dialog.Close();
        _ = ShowOwnedModal(dialog);
        return Task.FromResult(viewModel.Choice);
    }

    public Task<bool> ShowSettingsDialogAsync(SettingsDialogViewModel viewModel)
    {
        SettingsDialog dialog = new() { DataContext = viewModel };
        viewModel.RequestClose += (_, confirmed) =>
        {
            dialog.DialogResult = confirmed;
            dialog.Close();
        };

        bool result = ShowOwnedModal(dialog) == true;
        if (!result || !viewModel.IsConfirmed)
        {
            viewModel.RevertThemePreview();
        }

        return Task.FromResult(result);
    }

    public Task<bool> ShowRelinkMediaDialogAsync(RelinkMediaDialogViewModel viewModel)
    {
        RelinkMediaDialog dialog = new() { DataContext = viewModel };
        viewModel.RequestClose += (_, confirmed) =>
        {
            dialog.DialogResult = confirmed;
            dialog.Close();
        };

        bool result = ShowOwnedModal(dialog) == true;
        return Task.FromResult(result);
    }

    public Task<bool> ShowReplaceAudioDialogAsync(ReplaceAudioDialogViewModel viewModel)
    {
        ReplaceAudioDialog dialog = new() { DataContext = viewModel };
        viewModel.RequestClose += (_, confirmed) =>
        {
            dialog.DialogResult = confirmed;
            dialog.Close();
        };

        bool result = ShowOwnedModal(dialog) == true;
        return Task.FromResult(result);
    }

    public Task<bool> ShowExportDialogAsync(ExportDialogViewModel viewModel)
    {
        ExportDialog dialog = new() { DataContext = viewModel };
        viewModel.RequestClose += (_, confirmed) =>
        {
            dialog.DialogResult = confirmed;
            dialog.Close();
        };

        bool result = ShowOwnedModal(dialog) == true;
        return Task.FromResult(result);
    }

    public Task<bool> ShowAiAssistantDialogAsync(AiAssistantDialogViewModel viewModel)
    {
        AiAssistantDialog dialog = new() { DataContext = viewModel };
        viewModel.RequestClose += (_, confirmed) =>
        {
            dialog.DialogResult = confirmed;
            dialog.Close();
        };

        bool result = ShowOwnedModal(dialog) == true;
        return Task.FromResult(result);
    }

    public Task<bool> ShowLyricsEditorDialogAsync(LyricsEditorDialogViewModel viewModel)
    {
        LyricsEditorDialog dialog = new() { DataContext = viewModel };
        viewModel.RequestClose += (_, confirmed) =>
        {
            dialog.DialogResult = confirmed;
            dialog.Close();
        };

        bool result = ShowOwnedModal(dialog) == true;
        return Task.FromResult(result);
    }

    public Task<string?> ShowRenameProjectDialogAsync(string currentName)
    {
        TextBox input = new()
        {
            Text = currentName,
            Margin = new Thickness(0, 8, 0, 16)
        };

        string? resultName = null;
        Window dialog = CreateStudioPromptWindow("Rename Project", 420);

        Button cancelBtn = new()
        {
            Content = "Cancel",
            IsCancel = true,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Button confirmBtn = new()
        {
            Content = "Rename",
            IsDefault = true
        };

        if (Application.Current?.TryFindResource("Button.Primary") is Style primaryStyle)
        {
            confirmBtn.Style = primaryStyle;
        }

        confirmBtn.Click += (_, _) =>
        {
            resultName = input.Text.Trim();
            dialog.DialogResult = true;
            dialog.Close();
        };

        StackPanel buttonRow = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttonRow.Children.Add(cancelBtn);
        buttonRow.Children.Add(confirmBtn);

        StackPanel root = new() { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock
        {
            Text = "Project Name",
            FontSize = 12
        });
        root.Children.Add(input);
        root.Children.Add(buttonRow);
        dialog.Content = root;
        dialog.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };

        bool? ok = ShowOwnedModal(dialog);
        return Task.FromResult(ok == true ? resultName : null);
    }

    public Task ShowMessageAsync(string title, string message)
    {
        Window dialog = CreateStudioPromptWindow(title, 440);

        TextBlock body = new()
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16)
        };
        body.SetResourceReference(TextBlock.ForegroundProperty, "Text.Primary");

        Button okBtn = new()
        {
            Content = "OK",
            IsDefault = true,
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 80
        };
        if (Application.Current?.TryFindResource("Button.Primary") is Style primaryStyle)
        {
            okBtn.Style = primaryStyle;
        }

        StackPanel root = new() { Margin = new Thickness(16) };
        root.Children.Add(body);
        root.Children.Add(okBtn);
        dialog.Content = root;

        _ = ShowOwnedModal(dialog);
        return Task.CompletedTask;
    }

    private Window CreateStudioPromptWindow(string title, double width)
    {
        Window dialog = new()
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        dialog.SetResourceReference(Control.BackgroundProperty, "Surface.PanelElevated");
        dialog.SetResourceReference(Control.ForegroundProperty, "Text.Primary");
        return dialog;
    }

    private bool? ShowOwnedModal(Window dialog)
    {
        Window? owner = Application.Current?.MainWindow;
        if (owner is not null && owner.IsLoaded && owner != dialog)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        DwmTitleBarHelper.ApplyTitleBarTheme(dialog, _themeService.CurrentTheme == AppTheme.Dark);

        _modalDepth++;
        if (_modalDepth == 1)
        {
            ModalStateChanged?.Invoke(this, true);
        }

        try
        {
            return dialog.ShowDialog();
        }
        finally
        {
            _modalDepth = Math.Max(0, _modalDepth - 1);
            if (_modalDepth == 0)
            {
                ModalStateChanged?.Invoke(this, false);
            }
        }
    }
}
