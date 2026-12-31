using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WaveStudio.App.Services;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.App.Views;

public partial class StudioWorkspaceView : UserControl
{
    private const double RedesignDefaultLeftWidth = 318.0;
    private const double RedesignMinLeftWidth = 292.0;
    private const double RedesignMaxLeftWidth = 480.0;
    private const double RedesignDefaultRightWidth = 340.0;
    private const double RedesignMinRightWidth = 280.0;
    private const double RedesignMaxRightWidth = 480.0;
    private const double RedesignDefaultTimelineHeight = 270.0;

    private readonly WriteableBitmapPreviewSurface _previewSurface = new();
    private readonly DispatcherTimer _playbackPollTimer;
    private StudioWorkspaceViewModel? _boundWorkspace;
    private IEngineBridge? _engineBridge;
    private IToastService? _toastService;
    private PreviewRenderLoop? _renderLoop;
    private Window? _hostWindow;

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

    public void AttachToastService(IToastService? toastService)
    {
        _toastService = toastService;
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

    internal FrameworkElement TimelinePanelElement => TimelinePanelBorder;
    internal WriteableBitmapPreviewSurface PreviewSurface => _previewSurface;

    internal void ForceSyncLayoutAndPreview()
    {
        SyncLayoutGrid();
        ApplyPreviewZoom();
        TriggerPreviewRender();
    }

    public void UpdateWindowStateVisuals(WindowState state)
    {
        bool isMaximized = state == WindowState.Maximized;
        if (TryFindResource(isMaximized ? "Icon.Restore" : "Icon.Maximize") is Geometry glyph)
        {
            WindowMaxRestoreIcon.Data = glyph;
        }

        WindowMaxRestoreButton.ToolTip = isMaximized ? "Restore Down" : "Maximize";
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

        AttachHostWindow();
        SyncLayoutGrid();
        ApplyPreviewZoom();
        TriggerPreviewRender();
    }

    private void AttachHostWindow()
    {
        Window? win = Window.GetWindow(this);
        if (ReferenceEquals(_hostWindow, win))
        {
            if (_hostWindow is not null)
            {
                UpdateWindowStateVisuals(_hostWindow.WindowState);
            }
            return;
        }

        if (_hostWindow is not null)
        {
            _hostWindow.StateChanged -= OnHostWindowStateChanged;
        }

        _hostWindow = win;
        if (_hostWindow is not null)
        {
            _hostWindow.StateChanged += OnHostWindowStateChanged;
            UpdateWindowStateVisuals(_hostWindow.WindowState);
        }
    }

    private void OnHostWindowStateChanged(object? sender, EventArgs e)
    {
        if (_hostWindow is not null)
        {
            UpdateWindowStateVisuals(_hostWindow.WindowState);
        }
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
            if (_boundWorkspace.ScreenshotRequested == OnScreenshotRequested)
            {
                _boundWorkspace.ScreenshotRequested = null;
            }
        }

        _boundWorkspace = DataContext as StudioWorkspaceViewModel;

        if (_boundWorkspace is not null)
        {
            _boundWorkspace.Layout.PropertyChanged += OnLayoutPropertyChanged;
            _boundWorkspace.PropertyChanged += OnWorkspacePropertyChanged;
            _boundWorkspace.PreviewInvalidated += OnPreviewInvalidated;
            _boundWorkspace.ProjectSaved += OnProjectSaved;
            _boundWorkspace.FitCanvasRequested += OnFitCanvasRequested;
            _boundWorkspace.ScreenshotRequested = OnScreenshotRequested;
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

        if (_boundWorkspace.IsFullscreenPreview)
        {
            LeftPanelBorder.Visibility = Visibility.Collapsed;
            LeftSplitter.Visibility = Visibility.Collapsed;
            RightPanelBorder.Visibility = Visibility.Collapsed;
            RightSplitter.Visibility = Visibility.Collapsed;
            KeyframePanelBorder.Visibility = Visibility.Collapsed;
            KeyframeSplitter.Visibility = Visibility.Collapsed;
            TimelinePanelBorder.Visibility = Visibility.Collapsed;
            TimelineSplitter.Visibility = Visibility.Collapsed;

            LeftPanelCol.MinWidth = 0;
            LeftPanelCol.MaxWidth = 0;
            LeftPanelCol.Width = new GridLength(0);
            LeftSplitterCol.Width = new GridLength(0);

            RightPanelCol.MinWidth = 0;
            RightPanelCol.MaxWidth = 0;
            RightPanelCol.Width = new GridLength(0);
            RightSplitterCol.Width = new GridLength(0);

            KeyframeTimelineRow.MinHeight = 0;
            KeyframeTimelineRow.MaxHeight = 0;
            KeyframeTimelineRow.Height = new GridLength(0);
            KeyframeSplitterRow.Height = new GridLength(0);

            TimelineRow.MinHeight = 0;
            TimelineRow.MaxHeight = 0;
            TimelineRow.Height = new GridLength(0);
            TimelineSplitterRow.Height = new GridLength(0);
            return;
        }

        WorkspaceLayoutViewModel layout = _boundWorkspace.Layout;

        LeftPanelBorder.Visibility = Visibility.Visible;
        if (layout.IsLeftCollapsed)
        {
            LeftPanelCol.MinWidth = WorkspaceLayoutViewModel.CollapsedStripSize;
            LeftPanelCol.MaxWidth = WorkspaceLayoutViewModel.CollapsedStripSize;
            LeftPanelCol.Width = new GridLength(WorkspaceLayoutViewModel.CollapsedStripSize);
            LeftSplitterCol.Width = new GridLength(0);
            LeftSplitter.Visibility = Visibility.Collapsed;
        }
        else
        {
            double desiredLeft = Math.Abs(layout.LeftPanelWidth - WorkspaceLayoutViewModel.DefaultLeftWidth) < 0.5
                ? RedesignDefaultLeftWidth
                : layout.EffectiveLeftWidth;
            double leftWidth = Math.Clamp(desiredLeft, RedesignMinLeftWidth, RedesignMaxLeftWidth);
            if (layout.ViewportWidth > 0)
            {
                double rightFootprint = layout.IsRightCollapsed
                    ? WorkspaceLayoutViewModel.CollapsedStripSize
                    : RedesignMinRightWidth + WorkspaceLayoutViewModel.SplitterSize;
                double maxAllowedLeft = Math.Max(RedesignMinLeftWidth, layout.ViewportWidth - WorkspaceLayoutViewModel.MinPreviewWidth - rightFootprint - WorkspaceLayoutViewModel.SplitterSize);
                leftWidth = Math.Min(leftWidth, maxAllowedLeft);
            }

            LeftPanelCol.MinWidth = RedesignMinLeftWidth;
            LeftPanelCol.MaxWidth = RedesignMaxLeftWidth;
            LeftPanelCol.Width = new GridLength(leftWidth);
            LeftSplitterCol.Width = new GridLength(WorkspaceLayoutViewModel.SplitterSize);
            LeftSplitter.Visibility = Visibility.Visible;
        }

        RightPanelBorder.Visibility = Visibility.Visible;
        if (layout.IsRightCollapsed)
        {
            RightPanelCol.MinWidth = WorkspaceLayoutViewModel.CollapsedStripSize;
            RightPanelCol.MaxWidth = WorkspaceLayoutViewModel.CollapsedStripSize;
            RightPanelCol.Width = new GridLength(WorkspaceLayoutViewModel.CollapsedStripSize);
            RightSplitterCol.Width = new GridLength(0);
            RightSplitter.Visibility = Visibility.Collapsed;
        }
        else
        {
            double desiredRight = Math.Abs(layout.RightPanelWidth - WorkspaceLayoutViewModel.DefaultRightWidth) < 0.5
                ? RedesignDefaultRightWidth
                : layout.EffectiveRightWidth;
            double rightWidth = Math.Clamp(desiredRight, RedesignMinRightWidth, RedesignMaxRightWidth);
            if (layout.ViewportWidth > 0)
            {
                double leftFootprint = layout.IsLeftCollapsed
                    ? WorkspaceLayoutViewModel.CollapsedStripSize
                    : LeftPanelCol.Width.Value + WorkspaceLayoutViewModel.SplitterSize;
                double maxAllowedRight = Math.Max(RedesignMinRightWidth, layout.ViewportWidth - WorkspaceLayoutViewModel.MinPreviewWidth - leftFootprint - WorkspaceLayoutViewModel.SplitterSize);
                rightWidth = Math.Min(rightWidth, maxAllowedRight);
            }

            RightPanelCol.MinWidth = RedesignMinRightWidth;
            RightPanelCol.MaxWidth = RedesignMaxRightWidth;
            RightPanelCol.Width = new GridLength(rightWidth);
            RightSplitterCol.Width = new GridLength(WorkspaceLayoutViewModel.SplitterSize);
            RightSplitter.Visibility = Visibility.Visible;
        }

        if (layout.IsTimelineCollapsed)
        {
            TimelinePanelBorder.Visibility = Visibility.Collapsed;
            TimelineSplitter.Visibility = Visibility.Collapsed;
            TimelineRow.MinHeight = 0;
            TimelineRow.MaxHeight = 0;
            TimelineRow.Height = new GridLength(0);
            TimelineSplitterRow.Height = new GridLength(0);
        }
        else
        {
            TimelinePanelBorder.Visibility = Visibility.Visible;
            TimelineSplitter.Visibility = Visibility.Visible;
            double maxTlHeight = Math.Max(WorkspaceLayoutViewModel.MinTimelineHeight, layout.MaxTimelineHeight);
            double desiredTlHeight = Math.Abs(layout.TimelineHeight - WorkspaceLayoutViewModel.DefaultTimelineHeight) < 0.5
                ? RedesignDefaultTimelineHeight
                : layout.TimelineHeight;
            double effectiveTlHeight = Math.Clamp(desiredTlHeight, WorkspaceLayoutViewModel.MinTimelineHeight, maxTlHeight);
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
            KeyframePanelBorder.Visibility = Visibility.Collapsed;
            KeyframeSplitter.Visibility = Visibility.Collapsed;
            KeyframeTimelineRow.MinHeight = 0;
            KeyframeTimelineRow.MaxHeight = 0;
            KeyframeTimelineRow.Height = new GridLength(0);
            KeyframeSplitterRow.Height = new GridLength(0);
        }
        else
        {
            KeyframePanelBorder.Visibility = Visibility.Visible;
            KeyframeSplitter.Visibility = Visibility.Visible;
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
        if (_boundWorkspace is not null && _boundWorkspace.Layout.IsKeyframeTimelineExpanded && !_boundWorkspace.IsFullscreenPreview)
        {
            _boundWorkspace.Layout.KeyframeTimelineHeight = KeyframeTimelineRow.ActualHeight;
        }
    }

    private void OnLeftSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_boundWorkspace is not null && _boundWorkspace.Layout.IsLeftExpanded && !_boundWorkspace.IsFullscreenPreview)
        {
            _boundWorkspace.Layout.LeftPanelWidth = LeftPanelCol.ActualWidth;
        }
    }

    private void OnRightSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_boundWorkspace is not null && _boundWorkspace.Layout.IsRightExpanded && !_boundWorkspace.IsFullscreenPreview)
        {
            _boundWorkspace.Layout.RightPanelWidth = RightPanelCol.ActualWidth;
        }
    }

    private void OnTimelineSplitterDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_boundWorkspace is not null && _boundWorkspace.Layout.IsTimelineExpanded && !_boundWorkspace.IsFullscreenPreview)
        {
            _boundWorkspace.Layout.TimelineHeight = TimelineRow.ActualHeight;
        }
    }

    private void OnMinimizeWindowClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } win)
        {
            win.WindowState = WindowState.Minimized;
        }
    }

    private void OnMaxRestoreWindowClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } win)
        {
            win.WindowState = win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
    }

    private void OnCloseWindowClick(object sender, RoutedEventArgs e)
    {
        Window.GetWindow(this)?.Close();
    }

    private void OnExitMenuItemClick(object sender, RoutedEventArgs e)
    {
        Window.GetWindow(this)?.Close();
    }

    private void OnShowHardwareStatusMenuClick(object sender, RoutedEventArgs e)
    {
        _boundWorkspace?.RefreshHardwareInfo();
        SyncHardwareEncoderBadges();
        HardwareInfoToggle.IsChecked = true;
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
        if (_boundWorkspace is null)
        {
            return;
        }

        double rot = e.NormalizedRotationDeg ?? _boundWorkspace.OverlayRotationDeg;
        _boundWorkspace.PreviewOverlayTransform(e.NormalizedX, e.NormalizedY, e.NormalizedScale, rot, e.NormalizedScaleY);
    }

    private void OnPreviewOverlayTransformCommitted(object? sender, WaveStudio.App.Controls.PreviewTransformEventArgs e)
    {
        if (_boundWorkspace is null)
        {
            return;
        }

        double rot = e.NormalizedRotationDeg ?? _boundWorkspace.OverlayRotationDeg;
        _boundWorkspace.CommitOverlayTransform(e.NormalizedX, e.NormalizedY, e.NormalizedScale, rot, e.NormalizedScaleY);
    }

    private void OnHardwareInfoToggleClick(object sender, RoutedEventArgs e)
    {
        if (HardwareInfoToggle.IsChecked == true)
        {
            _boundWorkspace?.RefreshHardwareInfo();
            SyncHardwareEncoderBadges();
        }
    }

    private void OnScreenshotRequested()
    {
        if (_boundWorkspace is null)
        {
            return;
        }

        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_boundWorkspace is null)
            {
                return;
            }

            string safeBaseName = SanitizeFileName(_boundWorkspace.ProjectName);
            SaveFileDialog dialog = new()
            {
                Title = "Save Preview Screenshot",
                Filter = "PNG Image (*.png)|*.png",
                DefaultExt = ".png",
                AddExtension = true,
                FileName = $"{safeBaseName}_frame.png"
            };

            Window? owner = Window.GetWindow(this);
            bool? confirmed = owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
            if (confirmed != true || string.IsNullOrWhiteSpace(dialog.FileName))
            {
                return;
            }

            bool saved = _previewSurface.SaveSnapshotPng(dialog.FileName);
            if (!saved)
            {
                saved = SaveFallbackCanvasPng(dialog.FileName);
            }

            if (saved)
            {
                string fileName = Path.GetFileName(dialog.FileName);
                _boundWorkspace.StatusMessage = $"Saved screenshot: {fileName}";
                _toastService?.ShowSuccess("Screenshot Saved", fileName);
            }
            else
            {
                _boundWorkspace.StatusMessage = "Screenshot capture failed";
                _toastService?.ShowError("Screenshot Failed", "No preview frame is available to save.");
            }
        });
    }

    private bool SaveFallbackCanvasPng(string targetPath)
    {
        try
        {
            int width = (int)Math.Ceiling(PreviewCanvasBorder.ActualWidth);
            int height = (int)Math.Ceiling(PreviewCanvasBorder.ActualHeight);
            if (width <= 0 || height <= 0)
            {
                return false;
            }

            string? dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            RenderTargetBitmap rtb = new(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(PreviewCanvasBorder);

            string tmpPath = targetPath + ".tmp";
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using (FileStream fs = File.Create(tmpPath))
            {
                encoder.Save(fs);
            }

            File.Move(tmpPath, targetPath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string SanitizeFileName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "WaveStudio";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new(raw.Trim().Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "WaveStudio" : cleaned;
    }

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StudioWorkspaceViewModel.PreviewZoom)
            or nameof(StudioWorkspaceViewModel.CanvasBadgeText)
            or nameof(StudioWorkspaceViewModel.ProjectRevision))
        {
            Dispatcher.InvokeAsync(ApplyPreviewZoom);
        }
        else if (e.PropertyName == nameof(StudioWorkspaceViewModel.IsFullscreenPreview))
        {
            Dispatcher.InvokeAsync(() =>
            {
                SyncLayoutGrid();
                ApplyPreviewZoom();
            });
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
        if (_boundWorkspace is null)
        {
            return;
        }

        if (e.Key == Key.Escape && _boundWorkspace.IsFullscreenPreview)
        {
            _boundWorkspace.IsFullscreenPreview = false;
            e.Handled = true;
            return;
        }

        if (KeyboardShortcutService.IsTextInputControl(Keyboard.FocusedElement as DependencyObject) ||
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
        if (_hostWindow is not null)
        {
            _hostWindow.StateChanged -= OnHostWindowStateChanged;
            _hostWindow = null;
        }

        if (_boundWorkspace is not null)
        {
            _boundWorkspace.Layout.PropertyChanged -= OnLayoutPropertyChanged;
            _boundWorkspace.PropertyChanged -= OnWorkspacePropertyChanged;
            _boundWorkspace.PreviewInvalidated -= OnPreviewInvalidated;
            _boundWorkspace.ProjectSaved -= OnProjectSaved;
            _boundWorkspace.FitCanvasRequested -= OnFitCanvasRequested;
            if (_boundWorkspace.ScreenshotRequested == OnScreenshotRequested)
            {
                _boundWorkspace.ScreenshotRequested = null;
            }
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
