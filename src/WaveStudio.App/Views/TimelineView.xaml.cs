using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WaveStudio.App.Controls;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;
using WaveStudio.ViewModels;

namespace WaveStudio.App.Views;

public partial class TimelineView : UserControl
{
    private StudioWorkspaceViewModel? _workspace;

    public TimelineView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
        SizeChanged += (_, _) => UpdateScrollExtents();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_workspace is not null)
        {
            _workspace.PropertyChanged -= OnWorkspacePropertyChanged;
            _workspace.Timeline.TimelineVisualsInvalidated -= OnTimelineVisualsInvalidated;
            _workspace.Timeline.PropertyChanged -= OnTimelinePropertyChanged;
        }

        _workspace = DataContext as StudioWorkspaceViewModel;
        if (_workspace is not null)
        {
            _workspace.PropertyChanged += OnWorkspacePropertyChanged;
            _workspace.Timeline.TimelineVisualsInvalidated += OnTimelineVisualsInvalidated;
            _workspace.Timeline.PropertyChanged += OnTimelinePropertyChanged;
            UpdatePlayheadTimecodeDisplay(_workspace.PlayheadUs);
            RebuildLaneItems();
        }
        else
        {
            UpdatePlayheadTimecodeDisplay(0);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_workspace is not null)
        {
            _workspace.PropertyChanged -= OnWorkspacePropertyChanged;
            _workspace.Timeline.TimelineVisualsInvalidated -= OnTimelineVisualsInvalidated;
            _workspace.Timeline.PropertyChanged -= OnTimelinePropertyChanged;
        }
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_workspace is null)
        {
            return;
        }

        if (e.PropertyName is nameof(StudioWorkspaceViewModel.PlayheadUs))
        {
            long playheadUs = _workspace.PlayheadUs;
            if (Dispatcher.CheckAccess())
            {
                UpdatePlayheadTimecodeDisplay(playheadUs);
            }
            else
            {
                Dispatcher.InvokeAsync(() => UpdatePlayheadTimecodeDisplay(playheadUs));
            }
        }
    }

    private void OnTimelinePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_workspace is null)
        {
            return;
        }

        if (e.PropertyName is nameof(TimelineViewModel.ZoomPercent) or nameof(TimelineViewModel.DurationUs))
        {
            Dispatcher.InvokeAsync(UpdateScrollExtents);
        }
        else if (e.PropertyName is nameof(TimelineViewModel.PlayheadUs))
        {
            long playheadUs = _workspace.Timeline.PlayheadUs;
            if (Dispatcher.CheckAccess())
            {
                UpdatePlayheadTimecodeDisplay(playheadUs);
            }
            else
            {
                Dispatcher.InvokeAsync(() => UpdatePlayheadTimecodeDisplay(playheadUs));
            }
        }
    }

    private void OnTimelineVisualsInvalidated(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(RebuildLaneItems);
    }

    private bool _syncingVerticalScroll;

    private void UpdatePlayheadTimecodeDisplay(long playheadUs)
    {
        PlayheadTimecodeText.Text = TimeUs.Format(Math.Max(0L, playheadUs));
    }

    private void RebuildLaneItems()
    {
        if (_workspace is null)
        {
            return;
        }

        List<TimelineLaneRenderItem> lanes = [];
        foreach (TrackRowViewModel trackRow in _workspace.Timeline.Tracks)
        {
            List<TimelineClipRenderItem> clips = [];
            foreach (Clip clip in trackRow.Track.Clips)
            {
                bool muted = clip.Type == TrackType.Video
                    ? clip.VideoAudio is null || !clip.VideoAudio.Enabled
                    : trackRow.IsMuted;

                IReadOnlyList<long>? kfTimes = _workspace.Timeline.GetClipKeyframeLocalTimesUs(clip);

                clips.Add(new TimelineClipRenderItem(
                    ClipId: clip.Id,
                    TrackId: trackRow.Id,
                    Label: clip.Name,
                    StartUs: clip.StartUs,
                    DurationUs: clip.DurationUs,
                    IsEnabled: clip.Enabled,
                    IsMissingMedia: _workspace.Timeline.IsAssetMissing(clip.AssetId),
                    TimingBehavior: clip.TimingBehavior,
                    EndBehavior: clip.EndBehavior,
                    IsAudioMuted: muted,
                    TrackColorToken: trackRow.TrackColorToken,
                    KeyframeLocalTimesUs: kfTimes));
            }

            lanes.Add(new TimelineLaneRenderItem(
                TrackId: trackRow.Id,
                TrackType: trackRow.Type,
                LaneHeight: trackRow.LaneHeight,
                IsLocked: trackRow.IsLocked,
                IsVisible: trackRow.IsVisible,
                IsTargetedBySelectedEffect: trackRow.IsTargetedBySelectedEffect,
                TrackColorToken: trackRow.TrackColorToken,
                Clips: clips,
                IsTrackSelected: trackRow.IsSelected));
        }

        LaneHost.Lanes = lanes;
        UpdateWaveformOverlayPosition();
        UpdateScrollExtents();
    }

    private void UpdateWaveformOverlayPosition()
    {
        if (_workspace is null)
        {
            return;
        }

        double y = 0.0;
        bool foundAudio = false;
        foreach (TrackRowViewModel trackRow in _workspace.Timeline.Tracks)
        {
            if (trackRow.Type == TrackType.Audio)
            {
                foundAudio = true;
                WaveformOverlay.Height = trackRow.LaneHeight;
                WaveformOverlay.Margin = new Thickness(0, y - _workspace.Timeline.VerticalScrollOffset, 0, 0);
                break;
            }
            y += trackRow.LaneHeight;
        }

        WaveformOverlay.Visibility = foundAudio ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateScrollExtents()
    {
        if (_workspace is null)
        {
            return;
        }

        double durationSec = Math.Max(30.0, _workspace.Timeline.DurationUs / (double)TimeUs.MicrosecondsPerSecond);
        double totalWidth = durationSec * _workspace.Timeline.PixelsPerSecond + 200.0;
        double viewportW = Math.Max(100.0, LaneHost.ActualWidth);
        HorizontalScrollBar.ViewportSize = viewportW;
        HorizontalScrollBar.Maximum = Math.Max(0.0, totalWidth - viewportW);

        double totalHeight = _workspace.Timeline.Tracks.Sum(t => t.LaneHeight);
        double viewportH = Math.Max(40.0, LaneHost.ActualHeight);
        double maxV = Math.Max(0.0, totalHeight - viewportH);
        _syncingVerticalScroll = true;
        try
        {
            VerticalScrollBar.ViewportSize = viewportH;
            VerticalScrollBar.Maximum = maxV;
            VerticalScrollBar.Visibility = maxV > 1.0 ? Visibility.Visible : Visibility.Collapsed;
            double clamped = Math.Clamp(_workspace.Timeline.VerticalScrollOffset, 0.0, maxV);
            VerticalScrollBar.Value = clamped;
            if (Math.Abs(TrackHeaderScroll.VerticalOffset - clamped) > 0.5)
            {
                TrackHeaderScroll.ScrollToVerticalOffset(clamped);
            }
        }
        finally
        {
            _syncingVerticalScroll = false;
        }
    }

    private void OnAddMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (AddMenuButton.ContextMenu is not null)
        {
            AddMenuButton.ContextMenu.PlacementTarget = AddMenuButton;
            AddMenuButton.ContextMenu.Placement = PlacementMode.Bottom;
            AddMenuButton.ContextMenu.DataContext = DataContext;
            AddMenuButton.ContextMenu.IsOpen = true;
        }
    }

    private void OnFitTimelineClick(object sender, RoutedEventArgs e)
    {
        _workspace?.Timeline.FitTimeline(LaneHost.ActualWidth);
        UpdateScrollExtents();
    }

    private void OnTrackHeaderScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_workspace is not null)
        {
            _workspace.Timeline.VerticalScrollOffset = e.VerticalOffset;
            UpdateWaveformOverlayPosition();
            if (!_syncingVerticalScroll)
            {
                _syncingVerticalScroll = true;
                try
                {
                    VerticalScrollBar.Value = Math.Clamp(e.VerticalOffset, 0.0, VerticalScrollBar.Maximum);
                }
                finally
                {
                    _syncingVerticalScroll = false;
                }
            }
        }
    }

    private void OnVerticalScrollBarValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingVerticalScroll || _workspace is null)
        {
            return;
        }

        _syncingVerticalScroll = true;
        try
        {
            TrackHeaderScroll.ScrollToVerticalOffset(e.NewValue);
            _workspace.Timeline.VerticalScrollOffset = e.NewValue;
            UpdateWaveformOverlayPosition();
        }
        finally
        {
            _syncingVerticalScroll = false;
        }
    }

    private void OnLanesPreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == 0)
        {
            TrackHeaderScroll.ScrollToVerticalOffset(TrackHeaderScroll.VerticalOffset - e.Delta * 0.4);
            e.Handled = true;
        }
    }

    private void OnPlayheadScrubbed(object? sender, long timeUs)
    {
        _workspace?.SeekTo(timeUs);
    }

    private void OnWorkAreaDragCompleted(object? sender, (long StartUs, long EndUs) range)
    {
        _workspace?.Timeline.CommitWorkArea(range.StartUs, range.EndUs);
    }

    private void OnClipSelected(object? sender, string? clipId)
    {
        _workspace?.Timeline.SelectClip(clipId);
    }

    private void OnKeyframeClicked(object? sender, (string ClipId, long GlobalTimeUs) hit)
    {
        if (_workspace is null)
        {
            return;
        }

        _workspace.Timeline.SelectClip(hit.ClipId);
        _workspace.SeekTo(hit.GlobalTimeUs);
    }

    private void OnEmptySpaceClicked(object? sender, long timeUs)
    {
        _workspace?.SeekTo(timeUs);
    }

    private void OnClipDragCancelled(object? sender, EventArgs e)
    {
        _workspace?.Timeline.ClearSnapGuide();
    }

    private void OnClipMovePreview(object? sender, ClipDragEventArgs e)
    {
        _workspace?.Timeline.PreviewClipMove(e.ClipId, e.TrackId, e.ProposedStartUs);
    }

    private void OnClipMoveCommitted(object? sender, ClipDragEventArgs e)
    {
        _workspace?.Timeline.CommitClipMove(e.ClipId, e.TrackId, e.ProposedStartUs);
    }

    private void OnClipTrimStartCommitted(object? sender, ClipDragEventArgs e)
    {
        _workspace?.Timeline.CommitClipTrimStart(e.ClipId, e.TrackId, e.ProposedStartUs);
    }

    private void OnClipTrimEndCommitted(object? sender, ClipDragEventArgs e)
    {
        _workspace?.Timeline.CommitClipTrimEnd(e.ClipId, e.TrackId, e.ProposedEndUs);
    }

    private void OnZoomWheelRequested(object? sender, TimelineZoomWheelEventArgs e)
    {
        _workspace?.Timeline.ZoomAtCursor(e.WheelDelta, e.CursorViewportX);
        UpdateScrollExtents();
    }

    private void OnClipContextMenuRequested(object? sender, ClipContextMenuEventArgs e)
    {
        if (_workspace is null)
        {
            return;
        }

        ContextMenu menu = new();
        menu.Items.Add(new MenuItem { Header = "Split at Playhead", Command = _workspace.Timeline.SplitAtPlayheadCommand });
        menu.Items.Add(new MenuItem { Header = "Duplicate Clip", InputGestureText = "Ctrl+D", Command = _workspace.Timeline.DuplicateSelectedClipCommand });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Copy Style", InputGestureText = "Ctrl+Shift+C", Command = _workspace.CopySelectedClipStyleCommand });
        menu.Items.Add(new MenuItem { Header = "Paste Style", InputGestureText = "Ctrl+Shift+V", Command = _workspace.PasteClipStyleCommand, IsEnabled = _workspace.HasCopiedStyle });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Toggle Enable / Disable", Command = _workspace.Timeline.ToggleSelectedClipEnabledCommand });
        menu.Items.Add(new MenuItem { Header = "Toggle Timing (Fixed / Full-Track)", Command = _workspace.Timeline.ToggleSelectedClipTimingCommand });
        menu.Items.Add(new MenuItem { Header = "Cycle End Behavior (Loop / Hold / Stop)", Command = _workspace.Timeline.CycleSelectedClipEndBehaviorCommand });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Delete Clip", InputGestureText = "Delete", Command = _workspace.Timeline.DeleteSelectedClipCommand });
        menu.PlacementTarget = LaneHost;
        menu.IsOpen = true;
    }

    private async void OnTimelineDrop(object sender, DragEventArgs e)
    {
        if (_workspace is null)
        {
            return;
        }

        Point dropPt = e.GetPosition(LaneHost);
        long dropTimeUs = LaneHost.XToTimeUs(dropPt.X);

        if (e.Data.GetDataPresent(AssetsLayersPanelView.AssetDragDataFormat) &&
            e.Data.GetData(AssetsLayersPanelView.AssetDragDataFormat) is MediaAsset asset)
        {
            _workspace.Timeline.DropAssetAt(asset, null, dropTimeUs);
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                 e.Data.GetData(DataFormats.FileDrop) is string[] files &&
                 files.Length > 0)
        {
            IReadOnlyList<MediaAsset> imported = await _workspace.Assets.ImportFilesAsync(files);
            foreach (MediaAsset item in imported)
            {
                _workspace.Timeline.DropAssetAt(item, null, dropTimeUs);
            }

            e.Handled = true;
        }
    }
}
