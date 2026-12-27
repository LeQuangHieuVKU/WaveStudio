using WaveStudio.Core.Shortcuts;
using WaveStudio.ViewModels;
using Xunit;

namespace WaveStudio.Tests.ViewModels;

public sealed class KeyboardShortcutGuardTests
{
    [Fact]
    public async Task FocusGuard_BlocksSingleKeyShortcutsInTextBoxAndAllEditorShortcutsInModal()
    {
        TestHubHarness harness = new();
        harness.Dialogs.NewProjectHandler = vm =>
        {
            vm.ProjectName = "Shortcut Test";
            vm.ParentDirectory = @"C:\Projects";
            return true;
        };

        await harness.MainVm.InitializeAsync();
        await harness.MainVm.Hub.NewProjectCommand.ExecuteAsync(null);

        MainWindowViewModel mainVm = harness.MainVm;
        StudioWorkspaceViewModel ws = mainVm.ActiveWorkspace!;

        // 1. All 12 MVP shortcuts work in normal Editor context (not typing, no modal).
        Assert.True(mainVm.TryDispatchShortcut(new ShortcutGesture("Space"), ShortcutScope.Editor, isTextInputFocused: false));
        Assert.True(ws.IsPlaying);

        ws.PlayheadUs = 5_000_000;
        Assert.True(mainVm.TryDispatchShortcut(new ShortcutGesture("Home"), ShortcutScope.Editor, isTextInputFocused: false));
        Assert.Equal(0, ws.PlayheadUs);

        ws.PreviewZoom = "200%";
        Assert.True(mainVm.TryDispatchShortcut(new ShortcutGesture("F"), ShortcutScope.Preview, isTextInputFocused: false));
        Assert.Equal("Fit", ws.PreviewZoom);

        Assert.True(mainVm.TryDispatchShortcut(new ShortcutGesture("Delete"), ShortcutScope.Timeline, isTextInputFocused: false));
        Assert.True(mainVm.TryDispatchShortcut(new ShortcutGesture("D", KeyModifiers.Control), ShortcutScope.Timeline, isTextInputFocused: false));

        double beforeZoom = ws.TimelineZoomPercent;
        Assert.True(mainVm.TryDispatchShortcut(new ShortcutGesture("MouseWheel", KeyModifiers.Control), ShortcutScope.Timeline, isTextInputFocused: false, wheelDelta: 120));
        Assert.True(ws.TimelineZoomPercent > beforeZoom);

        ws.Inspector.SelectedFps = 30;
        Assert.True(mainVm.TryDispatchShortcut(new ShortcutGesture("Z", KeyModifiers.Control), ShortcutScope.Editor, isTextInputFocused: false));
        Assert.Equal(60, ws.Project.Canvas.Fps);
        Assert.True(mainVm.TryDispatchShortcut(new ShortcutGesture("Y", KeyModifiers.Control), ShortcutScope.Editor, isTextInputFocused: false));
        Assert.Equal(30, ws.Project.Canvas.Fps);

        Assert.True(mainVm.TryDispatchShortcut(new ShortcutGesture("R", KeyModifiers.Control | KeyModifiers.Shift), ShortcutScope.Editor, isTextInputFocused: false));
        Assert.True(mainVm.TryDispatchShortcut(new ShortcutGesture("N", KeyModifiers.Control), ShortcutScope.Global, isTextInputFocused: false));
        Assert.True(mainVm.TryDispatchShortcut(new ShortcutGesture("O", KeyModifiers.Control), ShortcutScope.Global, isTextInputFocused: false));

        // 2. While a TextBox is focused: single-key shortcuts + Ctrl+Z/Y MUST be suppressed (routed to native TextBox).
        Assert.False(mainVm.TryDispatchShortcut(new ShortcutGesture("Space"), ShortcutScope.Editor, isTextInputFocused: true));
        Assert.False(mainVm.TryDispatchShortcut(new ShortcutGesture("Delete"), ShortcutScope.Timeline, isTextInputFocused: true));
        Assert.False(mainVm.TryDispatchShortcut(new ShortcutGesture("Home"), ShortcutScope.Editor, isTextInputFocused: true));
        Assert.False(mainVm.TryDispatchShortcut(new ShortcutGesture("F"), ShortcutScope.Preview, isTextInputFocused: true));
        Assert.False(mainVm.TryDispatchShortcut(new ShortcutGesture("Z", KeyModifiers.Control), ShortcutScope.Editor, isTextInputFocused: true));
        Assert.False(mainVm.TryDispatchShortcut(new ShortcutGesture("Y", KeyModifiers.Control), ShortcutScope.Editor, isTextInputFocused: true));

        // 3. Ctrl+S inside a TextBox MUST commit the focused field FIRST and then save!
        bool committed = false;
        Assert.True(mainVm.TryDispatchShortcut(
            new ShortcutGesture("S", KeyModifiers.Control),
            ShortcutScope.Editor,
            isTextInputFocused: true,
            commitFocusedField: () => committed = true));
        Assert.True(committed);

        // 4. When a modal dialog is open: ALL 12 shortcuts MUST be blocked!
        harness.Dialogs.SetModalOpen(true);
        foreach (ShortcutBinding binding in mainVm.ShortcutRegistry.GetAllBindings())
        {
            Assert.False(
                mainVm.TryDispatchShortcut(binding.Gesture, binding.Scope, isTextInputFocused: false),
                $"Shortcut {binding.ActionId} ({binding.Gesture}) must be blocked while a modal dialog is open.");
        }
    }
}
