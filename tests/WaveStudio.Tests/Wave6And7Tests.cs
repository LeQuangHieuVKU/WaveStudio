using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Models;
using WaveStudio.Core.Shortcuts;
using WaveStudio.ViewModels.Dialogs;
using Xunit;

namespace WaveStudio.Tests.ViewModels;

public sealed class Wave6And7Tests
{
    [Fact]
    public void ExportDialog_ContainerSelection_SwitchesExtensionAndCodecSummary()
    {
        Project project = Project.CreateDefault("MultiFormat");
        using ExportDialogViewModel vm = new(project, Path.GetTempPath(), isFfmpegValid: true);

        Assert.EndsWith(".mp4", vm.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MP4", vm.CodecSummaryDisplay);

        vm.SelectedContainer = "MOV";
        Assert.EndsWith(".mov", vm.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MOV", vm.CodecSummaryDisplay);

        vm.SelectedContainer = "WebM";
        Assert.EndsWith(".webm", vm.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("VP9 + Opus", vm.CodecSummaryDisplay);
    }

    [Fact]
    public void SettingsDialog_CustomKeyboardShortcuts_ValidateSerializeAndReset()
    {
        SettingsDialogViewModel vm = new(AppPreferences.Default);
        Assert.NotEmpty(vm.Shortcuts);

        ShortcutRowViewModel playRow = vm.Shortcuts.Single(r => r.ActionId == ShortcutActionIds.TransportPlayPause);
        Assert.Equal("Space", playRow.GestureText);

        // Invalid empty shortcut blocks Confirm
        playRow.GestureText = "   ";
        vm.ConfirmCommand.Execute(null);
        Assert.False(vm.IsConfirmed);
        Assert.False(string.IsNullOrWhiteSpace(vm.ShortcutValidationError));

        // Valid custom shortcut succeeds and persists to AppPreferences
        playRow.GestureText = "Ctrl+P";
        vm.ConfirmCommand.Execute(null);
        Assert.True(vm.IsConfirmed);
        Assert.Null(vm.ShortcutValidationError);

        AppPreferences saved = vm.BuildPreferences();
        Assert.False(string.IsNullOrWhiteSpace(saved.ShortcutOverridesJson));

        DefaultShortcutRegistry reg = new();
        Assert.True(reg.LoadOverridesJson(saved.ShortcutOverridesJson!).IsSuccess);
        Assert.Equal("Ctrl+P", reg.GetBinding(ShortcutActionIds.TransportPlayPause)!.Gesture.ToString());

        // Reset restores defaults cleanly
        vm.ResetShortcutsCommand.Execute(null);
        Assert.Equal("Space", playRow.GestureText);
        Assert.Null(vm.BuildPreferences().ShortcutOverridesJson);
    }
}
