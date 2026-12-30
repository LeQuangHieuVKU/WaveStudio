using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WaveStudio.App.Controls;
using WaveStudio.ViewModels;
using WaveStudio.ViewModels.Animation;

namespace WaveStudio.App.Views;

public partial class KeyframeTimelineView : UserControl
{
    public KeyframeTimelineView()
    {
        InitializeComponent();
    }

    private StudioWorkspaceViewModel? Workspace => DataContext as StudioWorkspaceViewModel;

    private void OnPropertyRowScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (Workspace is { } ws)
        {
            ws.KeyframeTimeline.VerticalScrollOffset = e.VerticalOffset;
        }
    }

    private void OnCanvasPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            PropertyRowScroll.ScrollToVerticalOffset(PropertyRowScroll.VerticalOffset - (e.Delta * 0.4));
            e.Handled = true;
        }
    }

    private void OnPlayheadScrubbed(object? sender, long timeUs)
    {
        Workspace?.SeekTo(timeUs);
    }

    private void OnWorkAreaDragCompleted(object? sender, (long StartUs, long EndUs) range)
    {
        Workspace?.Timeline.CommitWorkArea(range.StartUs, range.EndUs);
    }

    private void OnCanvasEmptySpaceClicked(object? sender, long timeUs)
    {
        Workspace?.SeekTo(timeUs);
    }

    private void OnZoomWheelRequested(object? sender, TimelineZoomWheelEventArgs e)
    {
        Workspace?.Timeline.ZoomAtCursor(e.WheelDelta, e.CursorViewportX);
    }

    private void OnZoomOutClick(object sender, RoutedEventArgs e)
    {
        Workspace?.Timeline.ZoomAtCursor(-120, Math.Max(0, KeyframeCanvas.ActualWidth * 0.5));
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e)
    {
        Workspace?.Timeline.ZoomAtCursor(120, Math.Max(0, KeyframeCanvas.ActualWidth * 0.5));
    }

    private void OnFitClick(object sender, RoutedEventArgs e)
    {
        Workspace?.Timeline.FitTimeline(KeyframeCanvas.ActualWidth);
    }

    private void OnAddPropertyButtonClick(object sender, RoutedEventArgs e)
    {
        StudioWorkspaceViewModel? ws = Workspace;
        if (ws is null || ws.KeyframeTimeline.SupportedProperties.Count == 0)
        {
            return;
        }

        ContextMenu menu = new();
        foreach (QuickAddPropertyOption option in ws.KeyframeTimeline.SupportedProperties)
        {
            MenuItem item = new()
            {
                Header = $"{option.DisplayName} ({option.Category})",
                Command = ws.KeyframeTimeline.QuickAddTrackCommand,
                CommandParameter = option.PropertyId
            };
            menu.Items.Add(item);
        }

        menu.PlacementTarget = AddPropertyButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }
}
