using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using WaveStudio.App.Services;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels;

namespace WaveStudio.App.Views;

public partial class StudioWorkspaceView : UserControl
{
    private readonly WriteableBitmapPreviewSurface _previewSurface = new();
    private readonly DispatcherTimer _playbackPollTimer;
    private StudioWorkspaceViewModel? _boundWorkspace;
    private IEngineBridge? _engineBridge;
    private PreviewRenderLoop? _renderLoop;

    public StudioWorkspaceView()
    {
        InitializeComponent();
        PreviewSurfaceHost.Content = _previewSurface.VisualElement;
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PreviewKeyDown += OnStudioPreviewKeyDown;
        PreviewScrollViewer.SizeChanged += (_, _) => ApplyPreviewZoom();

        _playbackPollTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _playbackPollTimer.Tick += (_, _) =>
        {
            if (_boundWorkspace is { IsPlaying: true })
            {
                _boundWorkspace.PollPlaybackState();
            }
        };
        _playbackPollTimer.Start();
    }

    public void AttachEngineBridge(IEngineBridge? engineBridge)
    {
        _engineBridge = engineBridge;
        StopAndDisposeRenderLoop();

        if (engineBridge is not null)
        {
            _renderLoop = new PreviewRenderLoop(engineBridge, _previewSurface, Dispatcher);
            _renderLoop.Start();
            TriggerPreviewRender();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_playbackPollTimer.IsEnabled)
        {
            _playbackPollTimer.Start();
        }

        if (_renderLoop is null && _engineBridge is not null)
        {
            AttachEngineBridge(_engineBridge);
        }

        ApplyPreviewZoom();
        TriggerPreviewRender();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundWorkspace is not null)
        {
            _boundWorkspace.Layout.PropertyChanged -= OnLayoutPropertyChanged;
            _boundWorkspace.PropertyChanged -= OnWorkspacePropertyChanged;
            _boundWorkspace.PreviewInvalidated -= OnPreviewInvalidated;
            _boundWorkspace.ProjectSaved -= OnProjectSaved;
            _boundWorkspace.FitCanvasRequested -= OnFitCanvasRequested;
        }

        _boundWorkspace = DataContext as StudioWorkspaceViewModel;

        if (_boundWorkspace is not null)
        {
            _boundWorkspace.Layout.PropertyChanged += OnLayoutPropertyChanged;
            _boundWorkspace.PropertyChanged += OnWorkspacePropertyChanged;
            _boundWorkspace.PreviewInvalidated += OnPreviewInvalidated;
            _boundWorkspace.ProjectSaved += OnProjectSaved;
            _boundWorkspace.FitCanvasRequested += OnFitCanvasRequested;
            SyncLayoutGrid();
            ApplyPreviewZoom();
            SyncHardwareEncoderBadges();
            TriggerPreviewRender();
        }
    }

    private void OnLayoutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        Dispatcher.InvokeAsync(SyncLayoutGrid);
    }

    private void OnPreviewInvalidated(object? sender, EventArgs e)
    {
        TriggerPreviewRender();
    }

    private void TriggerPreviewRender()
    {
        if (_boundWorkspace is null || _renderLoop is null)
        {
            return;
        }

        (uint width, uint height) = _boundWorkspace.GetPreviewRenderDimensions();
        _renderLoop.RequestRender(_boundWorkspace.PlayheadUs, width, height);
    }

    private void SyncLayoutGrid()
    {
        if (_boundWorkspace is null)
        {
            return;
        }

        WorkspaceLayoutViewModel layout = _boundWorkspace.Layout;

        if (layout.IsLeftCollapsed)
        {
            LeftPanelCol.MinWidth = WorkspaceLayoutViewModel.CollapsedStripSize;
            LeftPanelCol.MaxWidth = WorkspaceLayoutViewModel.CollapsedStripSize;
            LeftPanelCol.Width = new GridLength(WorkspaceLayoutViewModel.CollapsedStripSize);
            LeftSplitterCol.Width = new GridLength(0);
        }
        else
        {
            LeftPanelCol.MinWidth = WorkspaceLayoutViewModel.MinLeftWidth;
            LeftPanelCol.MaxWidth = WorkspaceLayoutViewModel.MaxLeftWidth;
            LeftPanelCol.Width = new GridLength(layout.EffectiveLeftWidth);
            LeftSplitterCol.Width = new GridLength(WorkspaceLayoutViewModel.SplitterSize);
        }

        if (layout.IsRightCollapsed)
        {
            RightPanelCol.MinWidth = WorkspaceLayoutViewModel.CollapsedStripSize;
            RightPanelCol.MaxWidth = WorkspaceLayoutViewModel.CollapsedStripSize;
            RightPanelCol.Width = new GridLength(WorkspaceLayoutViewModel.CollapsedStripSize);
            RightSplitterCol.Width = new GridLength(0);
        }
        else
        {
            RightPanelCol.MinWidth = WorkspaceLayoutViewModel.MinRightWidth;
            RightPanelCol.MaxWidth = WorkspaceLayoutViewModel.MaxRightWidth;
            RightPanelCol.Width = new GridLength(layout.EffectiveRightWidth);
            RightSplitterCol.Width = new GridLength(WorkspaceLayoutViewModel.SplitterSize);
        }

        if (layout.IsTimelineCollapsed)
        {
            TimelineRow.MinHeight = 0;
            TimelineRow.MaxHeight = 0;
            TimelineRow.Height = new GridLength(0);
            TimelineSplitterRow.Height = new GridLength(0);
        }
        else
        {
            double maxTlHeight = Math.Max(WorkspaceLayoutViewModel.MinTimelineHeight, layout.MaxTimelineHeight);
            double effectiveTlHeight = Math.Clamp(layout.TimelineHeight, WorkspaceLayoutViewModel.MinTimelineHeight, maxTlHeight);
            if (layout.IsKeyframeTimelineExpanded && layout.ViewportHeight > 0)
            {
                // Ensure responsive fit at 1280x720 when both drawers are expanded simultaneously.
                double maxCombined = Math.Max(
                    WorkspaceLayoutViewModel.MinTimelineHeight + WorkspaceLayoutViewModel.MinKeyframeTimelineHeight,
                    layout.ViewportHeight - 280.0);
                if (effectiveTlHeight + layout.KeyframeTimelineHeight > maxCombined)
                {
                    effectiveTlHeight = Math.Max(
                        WorkspaceLayoutViewModel.MinTimelineHeight,
                        Math.Min(effectiveTlHeight, maxCombined - WorkspaceLayoutViewModel.MinKeyframeTimelineHeight));
                }
            }

            TimelineRow.MinHeight = WorkspaceLayoutViewModel.MinTimelineHeight;
            TimelineRow.MaxHeight = maxTlHeight;
            TimelineRow.Height = new GridLength(effectiveTlHeight);
            TimelineSplitterRow.Height = new GridLength(WorkspaceLayoutViewModel.SplitterSize);
        }

        if (!layout.IsKeyframeTimelineExpanded)
        {
            KeyframeTimelineRow.MinHeight = 0;
            KeyframeTimelineRow.MaxHeight = 0;
            KeyframeTimelineRow.Height = new GridLength(0);
            KeyframeSplitterRow.Height = new GridLength(0);
        }
        else
        {
            double maxKfHeight = WorkspaceLayoutViewModel.MaxKeyframeTimelineHeight;
            if (layout.ViewportHeight > 0)
            {
                double timelineFootprint = layout.IsTimelineCollapsed ? 0.0 : TimelineRow.Height.Value + WorkspaceLayoutViewModel.SplitterSize;
                double availForKf = layout.ViewportHeight - 280.0 - timelineFootprint;
                maxKfHeight = Math.Clamp(availForKf, WorkspaceLayoutViewModel.MinKeyframeTimelineHeight, WorkspaceLayoutViewModel.MaxKeyframeTimelineHeight);
            }

            double clampedKfHeight = Math.Clamp(layout.KeyframeTimelineHeight, WorkspaceLayoutViewModel.MinKeyframeTimelineHeight, maxKfHeight);
            KeyframeTimelineRow.MinHeight = WorkspaceLayoutViewModel.MinKeyframeTimelineHeight;
            KeyframeTimelineRow.MaxHeight = maxKfHeight;
            KeyframeTimelineRow.Height = new GridLength(clampedKfHeight);
            KeyframeSplitterRow.Height = new GridLength(WorkspaceLayoutViewModel.SplitterSize);
        }
    }

    private void OnKeyframeSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_boundWorkspace is not null && _boundWorkspace.Layout.IsKeyframeTimelineExpanded)
        {
            _boundWorkspace.Layout.KeyframeTimelineHeight = KeyframeTimelineRow.ActualHeight;
        }
    }

    private void OnLeftSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_boundWorkspace is not null && _boundWorkspace.Layout.IsLeftExpanded)
        {
            _boundWorkspace.Layout.LeftPanelWidth = LeftPanelCol.ActualWidth;
        }
    }

    private void OnRightSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_boundWorkspace is not null && _boundWorkspace.Layout.IsRightExpanded)
        {
            _boundWorkspace.Layout.RightPanelWidth = RightPanelCol.ActualWidth;
        }
    }

    private void OnTimelineSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_boundWorkspace is not null && _boundWorkspace.Layout.IsTimelineExpanded)
        {
            _boundWorkspace.Layout.TimelineHeight = TimelineRow.ActualHeight;
        }
    }

    private void OnFileMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (FileMenuButton.ContextMenu is not null)
        {
            FileMenuButton.ContextMenu.PlacementTarget = FileMenuButton;
            FileMenuButton.ContextMenu.Placement = PlacementMode.Bottom;
            FileMenuButton.ContextMenu.DataContext = DataContext;
            FileMenuButton.ContextMenu.IsOpen = true;
        }
    }

    private void OnInspectorProjectNameLostFocus(object sender, RoutedEventArgs e)
    {
        _boundWorkspace?.Inspector.CommitProjectName();
    }

    private void OnPreviewCanvasClickRequested(object? sender, Point normalizedPoint)
    {
        _boundWorkspace?.SelectVisualClipAtNormalizedPoint(normalizedPoint.X, normalizedPoint.Y);
    }

    private void OnPreviewOverlayTransformPreviewChanged(object? sender, WaveStudio.App.Controls.PreviewTransformEventArgs e)
    {
        _boundWorkspace?.PreviewOverlayTransformLive(e.NormalizedX, e.NormalizedY, e.NormalizedScale);
    }

    private void OnPreviewOverlayTransformCommitted(object? sender, WaveStudio.App.Controls.PreviewTransformEventArgs e)
    {
        _boundWorkspace?.CommitPreviewOverlayTransform(e.NormalizedX, e.NormalizedY, e.NormalizedScale);
    }

    private void OnHardwareInfoToggleClick(object sender, RoutedEventArgs e)
    {
        if (HardwareInfoToggle.IsChecked == true)
        {
            _boundWorkspace?.RefreshHardwareInfo();
            SyncHardwareEncoderBadges();
        }
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StudioWorkspaceViewModel.PreviewZoom)
            or nameof(StudioWorkspaceViewModel.CanvasBadgeText)
            or nameof(StudioWorkspaceViewModel.ProjectRevision))
        {
            Dispatcher.InvokeAsync(ApplyPreviewZoom);
        }
        else if (e.PropertyName == nameof(StudioWorkspaceViewModel.ProbedEncoders))
        {
            Dispatcher.InvokeAsync(SyncHardwareEncoderBadges);
        }
    }

    private void OnFitCanvasRequested(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            ApplyPreviewZoom();
            PreviewScrollViewer.ScrollToHorizontalOffset(0);
            PreviewScrollViewer.ScrollToVerticalOffset(0);
        });
    }

    private void ApplyPreviewZoom()
    {
        if (_boundWorkspace is null)
        {
            return;
        }

        double? scale = _boundWorkspace.PreviewZoom switch
        {
            "50%" => 0.5,
            "100%" => 1.0,
            "200%" => 2.0,
            _ => null
        };

        if (scale is null)
        {
            PreviewScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            PreviewScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;

            double availW = PreviewScrollViewer.ActualWidth;
            double availH = PreviewScrollViewer.ActualHeight;
            double cw = Math.Max(1.0, _boundWorkspace.Project.Canvas.Width);
            double ch = Math.Max(1.0, _boundWorkspace.Project.Canvas.Height);

            if (availW > 20 && availH > 20)
            {
                double fitScale = Math.Min(availW / cw, availH / ch);
                PreviewCanvasBorder.Width = Math.Max(64.0, Math.Floor(cw * fitScale));
                PreviewCanvasBorder.Height = Math.Max(64.0, Math.Floor(ch * fitScale));
            }
            else
            {
                PreviewCanvasBorder.Width = double.NaN;
                PreviewCanvasBorder.Height = double.NaN;
            }
        }
        else
        {
            PreviewScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            PreviewScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            PreviewCanvasBorder.Width = _boundWorkspace.Project.Canvas.Width * scale.Value;
            PreviewCanvasBorder.Height = _boundWorkspace.Project.Canvas.Height * scale.Value;
        }
    }

    private void SyncHardwareEncoderBadges()
    {
        if (_boundWorkspace is null || _boundWorkspace.ProbedEncoders.Count == 0)
        {
            return;
        }

        HardwarePopup.EncoderBadges = _boundWorkspace.ProbedEncoders
            .Select(e => new WaveStudio.App.Controls.EncoderAvailabilityBadge(
                e.Name,
                e.Available,
                e.Available ? e.Mode : (e.Reason ?? "Unavailable")))
            .ToList();
    }

    private void OnProjectSaved(object? sender, EventArgs e)
    {
        if (_boundWorkspace is null)
        {
            return;
        }

        string thumbPath = Path.Combine(_boundWorkspace.ProjectDirectory, "Thumbnails", "project.png");
        Dispatcher.InvokeAsync(() => _previewSurface.SaveSnapshotPng(thumbPath));
    }

    private void OnStudioPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_boundWorkspace is null ||
            KeyboardShortcutService.IsTextInputControl(Keyboard.FocusedElement as DependencyObject) ||
            Keyboard.FocusedElement is WaveStudio.App.Controls.KeyframeTimelineCanvas)
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            if (e.Key == Key.C)
            {
                _boundWorkspace.CopySelectedClipStyle();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.V && _boundWorkspace.HasCopiedStyle)
            {
                _boundWorkspace.PasteClipStyle();
                e.Handled = true;
                return;
            }
        }

        if ((mods & ~ModifierKeys.Shift) == ModifierKeys.None)
        {
            if (Keyboard.FocusedElement is Slider or ComboBox or ComboBoxItem or ListBoxItem)
            {
                return;
            }

            double step = mods.HasFlag(ModifierKeys.Shift) ? 0.025 : 0.005;
            (double dx, double dy) = e.Key switch
            {
                Key.Left => (-step, 0.0),
                Key.Right => (step, 0.0),
                Key.Up => (0.0, -step),
                Key.Down => (0.0, step),
                _ => (0.0, 0.0)
            };

            if ((dx != 0.0 || dy != 0.0) && _boundWorkspace.NudgeSelectedClip(dx, dy))
            {
                e.Handled = true;
            }
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_boundWorkspace is not null)
        {
            _boundWorkspace.Layout.PropertyChanged -= OnLayoutPropertyChanged;
            _boundWorkspace.PropertyChanged -= OnWorkspacePropertyChanged;
            _boundWorkspace.PreviewInvalidated -= OnPreviewInvalidated;
            _boundWorkspace.ProjectSaved -= OnProjectSaved;
            _boundWorkspace.FitCanvasRequested -= OnFitCanvasRequested;
        }

        _playbackPollTimer.Stop();
        StopAndDisposeRenderLoop();
    }

    public void StopAndDisposeRenderLoop()
    {
        if (_renderLoop is not null)
        {
            _renderLoop.Dispose();
            _renderLoop = null;
        }
    }
}
