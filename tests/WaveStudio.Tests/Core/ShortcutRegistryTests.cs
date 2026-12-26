using WaveStudio.Core.Shortcuts;
using Xunit;

namespace WaveStudio.Tests.Core;

public sealed class ShortcutRegistryTests
{
    [Fact]
    public void ShortcutRegistry_ContainsAll12MvpShortcutsAndRespectsTextInputAndModalGuards()
    {
        var registry = new DefaultShortcutRegistry();
        IReadOnlyList<ShortcutBinding> all = registry.GetAllBindings();

        Assert.Equal(12, all.Count);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.ProjectNew);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.ProjectOpen);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.ProjectSave);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.EditUndo);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.EditRedo);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.TransportPlayPause);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.TimelineDeleteClip);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.TimelineDuplicateClip);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.TimelineZoom);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.TransportGoToStart);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.PreviewFitCanvas);
        Assert.Contains(all, b => b.ActionId == ShortcutActionIds.WorkspaceResetLayout);

        // Normal editor context resolves single-key shortcuts.
        Assert.True(registry.TryResolve(new ShortcutGesture("Space"), ShortcutScope.Editor, false, false, out var play));
        Assert.Equal(ShortcutActionIds.TransportPlayPause, play!.Binding.ActionId);

        Assert.True(registry.TryResolve(new ShortcutGesture("Delete"), ShortcutScope.Timeline, false, false, out var del));
        Assert.Equal(ShortcutActionIds.TimelineDeleteClip, del!.Binding.ActionId);

        Assert.True(registry.TryResolve(new ShortcutGesture("Home"), ShortcutScope.Editor, false, false, out var home));
        Assert.Equal(ShortcutActionIds.TransportGoToStart, home!.Binding.ActionId);

        Assert.True(registry.TryResolve(new ShortcutGesture("F"), ShortcutScope.Preview, false, false, out var fit));
        Assert.Equal(ShortcutActionIds.PreviewFitCanvas, fit!.Binding.ActionId);

        Assert.True(registry.TryResolve(new ShortcutGesture("R", KeyModifiers.Control | KeyModifiers.Shift), ShortcutScope.Editor, false, false, out var reset));
        Assert.Equal(ShortcutActionIds.WorkspaceResetLayout, reset!.Binding.ActionId);

        Assert.True(registry.TryResolve(new ShortcutGesture("MouseWheel", KeyModifiers.Control), ShortcutScope.Timeline, false, false, out var zoom));
        Assert.Equal(ShortcutActionIds.TimelineZoom, zoom!.Binding.ActionId);

        // Text-input focus guard suppresses Space, Delete, Home, F, Ctrl+D, Ctrl+Z, Ctrl+Y.
        Assert.False(registry.TryResolve(new ShortcutGesture("Space"), ShortcutScope.Editor, isTextInputFocused: true, isModalOpen: false, out _));
        Assert.False(registry.TryResolve(new ShortcutGesture("Delete"), ShortcutScope.Timeline, isTextInputFocused: true, isModalOpen: false, out _));
        Assert.False(registry.TryResolve(new ShortcutGesture("Home"), ShortcutScope.Editor, isTextInputFocused: true, isModalOpen: false, out _));
        Assert.False(registry.TryResolve(new ShortcutGesture("F"), ShortcutScope.Preview, isTextInputFocused: true, isModalOpen: false, out _));
        Assert.False(registry.TryResolve(new ShortcutGesture("D", KeyModifiers.Control), ShortcutScope.Timeline, isTextInputFocused: true, isModalOpen: false, out _));
        Assert.False(registry.TryResolve(new ShortcutGesture("Z", KeyModifiers.Control), ShortcutScope.Editor, isTextInputFocused: true, isModalOpen: false, out _));
        Assert.False(registry.TryResolve(new ShortcutGesture("Y", KeyModifiers.Control), ShortcutScope.Editor, isTextInputFocused: true, isModalOpen: false, out _));

        // Ctrl+S is allowed in text input and explicitly flags commit-focused-field!
        Assert.True(registry.TryResolve(new ShortcutGesture("S", KeyModifiers.Control), ShortcutScope.Editor, isTextInputFocused: true, isModalOpen: false, out var save));
        Assert.Equal(ShortcutActionIds.ProjectSave, save!.Binding.ActionId);
        Assert.True(save.ShouldCommitFocusedField);

        // Modal dialog blocks ALL editor shortcuts.
        Assert.False(registry.TryResolve(new ShortcutGesture("Space"), ShortcutScope.Editor, isTextInputFocused: false, isModalOpen: true, out _));
        Assert.False(registry.TryResolve(new ShortcutGesture("S", KeyModifiers.Control), ShortcutScope.Global, isTextInputFocused: false, isModalOpen: true, out _));
        Assert.False(registry.TryResolve(new ShortcutGesture("Z", KeyModifiers.Control), ShortcutScope.Editor, isTextInputFocused: false, isModalOpen: true, out _));
    }

    [Fact]
    public void ShortcutRegistry_OverridesRoundTripViaJson()
    {
        var registry = new DefaultShortcutRegistry();
        string overrideJson = """
        {
          "Preview.FitCanvas": "Ctrl+0",
          "Edit.Redo": "Ctrl+Shift+Z"
        }
        """;

        var loadResult = registry.LoadOverridesJson(overrideJson);
        Assert.True(loadResult.IsSuccess);
        Assert.Equal(2, loadResult.Value);

        Assert.False(registry.TryResolve(new ShortcutGesture("F"), ShortcutScope.Preview, false, false, out _));
        Assert.True(registry.TryResolve(new ShortcutGesture("0", KeyModifiers.Control), ShortcutScope.Preview, false, false, out var fit));
        Assert.Equal(ShortcutActionIds.PreviewFitCanvas, fit!.Binding.ActionId);

        Assert.True(registry.TryResolve(new ShortcutGesture("Z", KeyModifiers.Control | KeyModifiers.Shift), ShortcutScope.Editor, false, false, out var redo));
        Assert.Equal(ShortcutActionIds.EditRedo, redo!.Binding.ActionId);

        string exported = registry.ExportOverridesJson();
        var reloaded = new DefaultShortcutRegistry();
        var reloadResult = reloaded.LoadOverridesJson(exported);
        Assert.True(reloadResult.IsSuccess);
        Assert.Equal(2, reloadResult.Value);
        Assert.Equal(
            new ShortcutGesture("0", KeyModifiers.Control),
            reloaded.GetBinding(ShortcutActionIds.PreviewFitCanvas)!.Gesture);
    }
}
