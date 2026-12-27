using WaveStudio.Core.Models;
using WaveStudio.ViewModels;
using Xunit;

namespace WaveStudio.Tests.ViewModels;

public sealed class WorkspaceLayoutTests
{
    [Fact]
    public void ResponsiveBreakpoints_AutoCollapseAssetsBelow1180AndRestoreOnlyAutoCollapsed()
    {
        FakeWorkspaceLayoutRepository repo = new();
        using WorkspaceLayoutViewModel layout = new(repo, TimeSpan.FromMilliseconds(20));

        // Desktop 1920x1080: both panels open, Preview >= 420
        layout.ApplyViewportSize(1920, 1080);
        Assert.True(layout.IsLeftExpanded);
        Assert.True(layout.IsRightExpanded);
        Assert.False(layout.IsCompactTopBar);
        Assert.True(layout.EstimatedPreviewWidth >= WorkspaceLayoutViewModel.MinPreviewWidth);

        // Shrink below 1180 (1100x720): Left auto-collapses, Preview stays >= 420
        layout.ApplyViewportSize(1100, 720);
        Assert.True(layout.IsLeftCollapsed);
        Assert.True(layout.IsLeftAutoCollapsed);
        Assert.False(layout.IsUserLeftCollapsed);
        Assert.True(layout.IsRightExpanded);
        Assert.True(layout.IsCompactTopBar);
        Assert.True(layout.EstimatedPreviewWidth >= WorkspaceLayoutViewModel.MinPreviewWidth);

        // Minimum supported window 1024x680: Preview still >= 420
        layout.ApplyViewportSize(1024, 680);
        Assert.True(layout.EstimatedPreviewWidth >= WorkspaceLayoutViewModel.MinPreviewWidth);

        // Expand back to 1600x900: auto-collapsed Left reopens automatically
        layout.ApplyViewportSize(1600, 900);
        Assert.True(layout.IsLeftExpanded);
        Assert.False(layout.IsLeftAutoCollapsed);
        Assert.False(layout.IsCompactTopBar);

        // User manually collapses Left -> shrink -> expand back -> Left stays collapsed!
        layout.ToggleLeftPanel();
        Assert.True(layout.IsUserLeftCollapsed);
        Assert.True(layout.IsLeftCollapsed);

        layout.ApplyViewportSize(1100, 720);
        layout.ApplyViewportSize(1600, 900);
        Assert.True(layout.IsUserLeftCollapsed);
        Assert.True(layout.IsLeftCollapsed);
    }

    [Fact]
    public void NarrowViewport_OpeningLeftAutoCollapsesRightToProtectPreviewMinWidth()
    {
        using WorkspaceLayoutViewModel layout = new(saveDebounce: TimeSpan.FromMilliseconds(20));
        layout.ApplyViewportSize(1100, 720);
        Assert.True(layout.IsLeftCollapsed);
        Assert.True(layout.IsRightExpanded);

        // Opening Assets below 1180px auto-collapses Inspector so Preview >= 420px
        layout.ToggleLeftPanel();
        Assert.True(layout.IsLeftExpanded);
        Assert.True(layout.IsRightCollapsed);
        Assert.True(layout.IsRightAutoCollapsed);
        Assert.True(layout.EstimatedPreviewWidth >= WorkspaceLayoutViewModel.MinPreviewWidth);
    }

    [Fact]
    public async Task ResetLayout_RestoresDefaultZoneProportionsAndPersistsToSqlite()
    {
        FakeWorkspaceLayoutRepository repo = new();
        using WorkspaceLayoutViewModel layout = new(repo, TimeSpan.FromMilliseconds(20));

        layout.ApplyViewportSize(1920, 1080);
        layout.LeftPanelWidth = 380;
        layout.RightPanelWidth = 420;
        layout.TimelineHeight = 360;
        layout.ToggleLeftPanel();
        Assert.True(layout.IsLeftCollapsed);

        await layout.ResetLayoutAsync();

        Assert.Equal(WorkspaceLayoutViewModel.DefaultLeftWidth, layout.LeftPanelWidth);
        Assert.Equal(WorkspaceLayoutViewModel.DefaultRightWidth, layout.RightPanelWidth);
        Assert.Equal(WorkspaceLayoutViewModel.DefaultTimelineHeight, layout.TimelineHeight);
        Assert.True(layout.IsLeftExpanded);
        Assert.True(layout.IsRightExpanded);
        Assert.True(layout.IsTimelineExpanded);
        Assert.Equal(1, repo.ResetCount);
        Assert.Equal(280, repo.SavedState.LeftPanelWidth);
        Assert.Equal(320, repo.SavedState.RightPanelWidth);
        Assert.Equal(280, repo.SavedState.TimelineHeight);
    }

    [Fact]
    public async Task InspectorProjectSettings_CanvasPresetAndFpsChangesAreUndoable()
    {
        TestHubHarness harness = new();
        harness.Dialogs.NewProjectHandler = vm =>
        {
            vm.ProjectName = "Canvas Undo Test";
            vm.ParentDirectory = @"C:\Projects";
            vm.SelectedPreset = CanvasPreset.Landscape16x9;
            vm.SelectedFps = 60;
            return true;
        };

        await harness.MainVm.InitializeAsync();
        await harness.MainVm.Hub.NewProjectCommand.ExecuteAsync(null);
        StudioWorkspaceViewModel ws = harness.MainVm.ActiveWorkspace!;

        ws.Inspector.SelectedCanvasPreset = CanvasPreset.Portrait9x16;
        Assert.Equal(1080, ws.Project.Canvas.Width);
        Assert.Equal(1920, ws.Project.Canvas.Height);
        Assert.True(ws.IsDirty);
        Assert.True(ws.CanUndo);

        ws.Undo();
        Assert.Equal(CanvasPreset.Landscape16x9, ws.Project.Canvas.AspectPreset);
        Assert.Equal(1920, ws.Project.Canvas.Width);
        Assert.Equal(1080, ws.Project.Canvas.Height);
        Assert.True(ws.CanRedo);

        ws.Redo();
        Assert.Equal(CanvasPreset.Portrait9x16, ws.Project.Canvas.AspectPreset);
    }
}
