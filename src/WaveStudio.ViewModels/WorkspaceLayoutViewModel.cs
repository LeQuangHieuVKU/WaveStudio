using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Abstractions;

namespace WaveStudio.ViewModels;

public sealed partial class WorkspaceLayoutViewModel : ObservableObject, IDisposable
{
    public const double DefaultLeftWidth = 280;
    public const double MinLeftWidth = 220;
    public const double MaxLeftWidth = 440;

    public const double DefaultRightWidth = 320;
    public const double MinRightWidth = 260;
    public const double MaxRightWidth = 480;

    public const double DefaultTimelineHeight = 280;
    public const double MinTimelineHeight = 180;
    public const double MaxTimelineHeightRatio = 0.55;

    public const double DefaultKeyframeTimelineHeight = 200.0;
    public const double MinKeyframeTimelineHeight = 120.0;
    public const double MaxKeyframeTimelineHeight = 420.0;

    public const double MinPreviewWidth = 420;
    public const double SplitterSize = 4;
    public const double CollapsedStripSize = 24;

    public const double DesktopBreakpointWidth = 1600;
    public const double RestoreWideBreakpointWidth = 1280;
    public const double CompactAutoCollapseWidth = 1180;

    private readonly IWorkspaceLayoutRepository? _repository;
    private readonly TimeSpan _saveDebounce;
    private CancellationTokenSource? _saveDebounceCts;
    private bool _suppressPersistence;
    private bool _disposed;

    public WorkspaceLayoutViewModel(
        IWorkspaceLayoutRepository? repository = null,
        TimeSpan? saveDebounce = null)
    {
        _repository = repository;
        _saveDebounce = saveDebounce ?? TimeSpan.FromMilliseconds(500);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveLeftWidth))]
    [NotifyPropertyChangedFor(nameof(EstimatedPreviewWidth))]
    private double _leftPanelWidth = DefaultLeftWidth;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveRightWidth))]
    [NotifyPropertyChangedFor(nameof(EstimatedPreviewWidth))]
    private double _rightPanelWidth = DefaultRightWidth;

    [ObservableProperty]
    private double _timelineHeight = DefaultTimelineHeight;

    [ObservableProperty]
    private double _maxTimelineHeight = 420;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLeftCollapsed))]
    [NotifyPropertyChangedFor(nameof(IsLeftExpanded))]
    [NotifyPropertyChangedFor(nameof(EffectiveLeftWidth))]
    [NotifyPropertyChangedFor(nameof(EstimatedPreviewWidth))]
    private bool _isUserLeftCollapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLeftCollapsed))]
    [NotifyPropertyChangedFor(nameof(IsLeftExpanded))]
    [NotifyPropertyChangedFor(nameof(EffectiveLeftWidth))]
    [NotifyPropertyChangedFor(nameof(EstimatedPreviewWidth))]
    private bool _isLeftAutoCollapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRightCollapsed))]
    [NotifyPropertyChangedFor(nameof(IsRightExpanded))]
    [NotifyPropertyChangedFor(nameof(EffectiveRightWidth))]
    [NotifyPropertyChangedFor(nameof(EstimatedPreviewWidth))]
    private bool _isUserRightCollapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRightCollapsed))]
    [NotifyPropertyChangedFor(nameof(IsRightExpanded))]
    [NotifyPropertyChangedFor(nameof(EffectiveRightWidth))]
    [NotifyPropertyChangedFor(nameof(EstimatedPreviewWidth))]
    private bool _isRightAutoCollapsed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTimelineExpanded))]
    private bool _isTimelineCollapsed;

    [ObservableProperty]
    private bool _isKeyframeTimelineExpanded;

    [ObservableProperty]
    private double _keyframeTimelineHeight = DefaultKeyframeTimelineHeight;

    [ObservableProperty]
    private string _leftActiveTab = "Assets";

    [ObservableProperty]
    private bool _isCompactTopBar;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveLeftWidth))]
    [NotifyPropertyChangedFor(nameof(EffectiveRightWidth))]
    [NotifyPropertyChangedFor(nameof(EstimatedPreviewWidth))]
    private double _viewportWidth = 1920;

    [ObservableProperty]
    private double _viewportHeight = 1080;

    public bool IsLeftCollapsed => IsUserLeftCollapsed || IsLeftAutoCollapsed;
    public bool IsLeftExpanded => !IsLeftCollapsed;

    public bool IsRightCollapsed => IsUserRightCollapsed || IsRightAutoCollapsed;
    public bool IsRightExpanded => !IsRightCollapsed;

    public bool IsTimelineExpanded => !IsTimelineCollapsed;

    public double EffectiveLeftWidth
    {
        get
        {
            if (IsLeftCollapsed)
            {
                return 0;
            }

            double rightFootprint = IsRightCollapsed ? CollapsedStripSize : Math.Clamp(RightPanelWidth, MinRightWidth, MaxRightWidth) + SplitterSize;
            double maxAllowed = Math.Max(MinLeftWidth, ViewportWidth - MinPreviewWidth - rightFootprint - SplitterSize);
            return Math.Clamp(LeftPanelWidth, MinLeftWidth, Math.Min(MaxLeftWidth, maxAllowed));
        }
    }

    public double EffectiveRightWidth
    {
        get
        {
            if (IsRightCollapsed)
            {
                return 0;
            }

            double leftFootprint = IsLeftCollapsed ? CollapsedStripSize : EffectiveLeftWidth + SplitterSize;
            double maxAllowed = Math.Max(MinRightWidth, ViewportWidth - MinPreviewWidth - leftFootprint - SplitterSize);
            return Math.Clamp(RightPanelWidth, MinRightWidth, Math.Min(MaxRightWidth, maxAllowed));
        }
    }

    public double EstimatedPreviewWidth
    {
        get
        {
            double leftFootprint = IsLeftCollapsed ? CollapsedStripSize : EffectiveLeftWidth + SplitterSize;
            double rightFootprint = IsRightCollapsed ? CollapsedStripSize : EffectiveRightWidth + SplitterSize;
            return Math.Max(0, ViewportWidth - leftFootprint - rightFootprint);
        }
    }

    partial void OnLeftPanelWidthChanged(double value)
    {
        double clamped = Math.Clamp(value, MinLeftWidth, MaxLeftWidth);
        if (Math.Abs(clamped - value) > 0.01)
        {
            _leftPanelWidth = clamped;
        }

        ScheduleDebouncedSave();
    }

    partial void OnRightPanelWidthChanged(double value)
    {
        double clamped = Math.Clamp(value, MinRightWidth, MaxRightWidth);
        if (Math.Abs(clamped - value) > 0.01)
        {
            _rightPanelWidth = clamped;
        }

        ScheduleDebouncedSave();
    }

    partial void OnTimelineHeightChanged(double value)
    {
        double clamped = Math.Clamp(value, MinTimelineHeight, Math.Max(MinTimelineHeight, MaxTimelineHeight));
        if (Math.Abs(clamped - value) > 0.01)
        {
            _timelineHeight = clamped;
        }

        ScheduleDebouncedSave();
    }

    partial void OnIsUserLeftCollapsedChanged(bool value) => ScheduleDebouncedSave();
    partial void OnIsUserRightCollapsedChanged(bool value) => ScheduleDebouncedSave();
    partial void OnIsTimelineCollapsedChanged(bool value) => ScheduleDebouncedSave();
    partial void OnIsKeyframeTimelineExpandedChanged(bool value) => ScheduleDebouncedSave();
    partial void OnLeftActiveTabChanged(string value) => ScheduleDebouncedSave();

    partial void OnKeyframeTimelineHeightChanged(double value)
    {
        double clamped = Math.Clamp(value, MinKeyframeTimelineHeight, MaxKeyframeTimelineHeight);
        if (Math.Abs(clamped - value) > 0.01)
        {
            _keyframeTimelineHeight = clamped;
        }

        ScheduleDebouncedSave();
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (_repository is null)
        {
            return;
        }

        WorkspaceLayoutState saved = await _repository.LoadAsync("default", ct);
        ApplySavedState(saved);
    }

    public void ApplySavedState(WorkspaceLayoutState state)
    {
        _suppressPersistence = true;
        try
        {
            LeftPanelWidth = Math.Clamp(state.LeftPanelWidth, MinLeftWidth, MaxLeftWidth);
            RightPanelWidth = Math.Clamp(state.RightPanelWidth, MinRightWidth, MaxRightWidth);
            TimelineHeight = Math.Clamp(state.TimelineHeight, MinTimelineHeight, Math.Max(MinTimelineHeight, MaxTimelineHeight));
            IsUserLeftCollapsed = state.LeftPanelCollapsed;
            IsUserRightCollapsed = state.RightPanelCollapsed;
            IsTimelineCollapsed = state.TimelineCollapsed;
            IsKeyframeTimelineExpanded = state.IsKeyframeTimelineExpanded;
            KeyframeTimelineHeight = Math.Clamp(state.KeyframeTimelineHeight, MinKeyframeTimelineHeight, MaxKeyframeTimelineHeight);
            LeftActiveTab = string.Equals(state.LeftActiveTab, "Layers", StringComparison.OrdinalIgnoreCase)
                ? "Layers"
                : "Assets";

            if (state.WindowWidth is > 0 && state.WindowHeight is > 0)
            {
                ApplyViewportSize(state.WindowWidth.Value, state.WindowHeight.Value);
            }
        }
        finally
        {
            _suppressPersistence = false;
        }
    }

    public void ApplyViewportSize(double windowWidth, double windowHeight)
    {
        if (windowWidth <= 0 || windowHeight <= 0 || double.IsNaN(windowWidth) || double.IsNaN(windowHeight))
        {
            return;
        }

        _suppressPersistence = true;
        try
        {
            ViewportWidth = windowWidth;
            ViewportHeight = windowHeight;
            IsCompactTopBar = windowWidth < DesktopBreakpointWidth;

            MaxTimelineHeight = Math.Max(MinTimelineHeight, Math.Floor(windowHeight * MaxTimelineHeightRatio));
            if (TimelineHeight > MaxTimelineHeight)
            {
                TimelineHeight = MaxTimelineHeight;
            }

            if (windowWidth < CompactAutoCollapseWidth)
            {
                // Spec Section 4.1: auto-collapse Assets below 1180px while remembering manual state.
                if (!IsUserLeftCollapsed && !IsRightCollapsed)
                {
                    IsLeftAutoCollapsed = true;
                }

                // Guarantee Preview >= 420px even on minimum 1024px windows.
                if (EstimatedPreviewWidth < MinPreviewWidth && !IsLeftCollapsed)
                {
                    IsLeftAutoCollapsed = true;
                }

                if (EstimatedPreviewWidth < MinPreviewWidth && !IsRightCollapsed)
                {
                    IsRightAutoCollapsed = true;
                }
            }
            else if (windowWidth >= RestoreWideBreakpointWidth)
            {
                // Spec Section 4.1: restoring above 1280px reopens ONLY auto-collapsed panels;
                // panels collapsed manually by the user remain collapsed.
                IsLeftAutoCollapsed = false;
                IsRightAutoCollapsed = false;
            }
        }
        finally
        {
            _suppressPersistence = false;
        }

        OnPropertyChanged(nameof(EffectiveLeftWidth));
        OnPropertyChanged(nameof(EffectiveRightWidth));
        OnPropertyChanged(nameof(EstimatedPreviewWidth));
    }

    [RelayCommand]
    public void ToggleLeftPanel()
    {
        if (IsLeftCollapsed)
        {
            IsUserLeftCollapsed = false;
            IsLeftAutoCollapsed = false;

            // Below 1180px, opening Assets automatically collapses Inspector so Preview >= 420px.
            if (ViewportWidth < CompactAutoCollapseWidth && !IsRightCollapsed)
            {
                IsRightAutoCollapsed = true;
            }
        }
        else
        {
            IsUserLeftCollapsed = true;
            IsLeftAutoCollapsed = false;
        }

        OnPropertyChanged(nameof(EffectiveLeftWidth));
        OnPropertyChanged(nameof(EffectiveRightWidth));
        OnPropertyChanged(nameof(EstimatedPreviewWidth));
    }

    [RelayCommand]
    public void ToggleRightPanel()
    {
        if (IsRightCollapsed)
        {
            IsUserRightCollapsed = false;
            IsRightAutoCollapsed = false;

            // Below 1180px, opening Inspector automatically collapses Assets so Preview >= 420px.
            if (ViewportWidth < CompactAutoCollapseWidth && !IsLeftCollapsed)
            {
                IsLeftAutoCollapsed = true;
            }
        }
        else
        {
            IsUserRightCollapsed = true;
            IsRightAutoCollapsed = false;
        }

        OnPropertyChanged(nameof(EffectiveLeftWidth));
        OnPropertyChanged(nameof(EffectiveRightWidth));
        OnPropertyChanged(nameof(EstimatedPreviewWidth));
    }

    [RelayCommand]
    public void ToggleTimelinePanel()
    {
        IsTimelineCollapsed = !IsTimelineCollapsed;
    }

    [RelayCommand]
    public void ToggleKeyframeTimeline()
    {
        IsKeyframeTimelineExpanded = !IsKeyframeTimelineExpanded;
    }

    public void ResetToDefaults()
    {
        CancelPendingSave();

        _suppressPersistence = true;
        try
        {
            LeftPanelWidth = DefaultLeftWidth;
            RightPanelWidth = DefaultRightWidth;
            TimelineHeight = Math.Min(DefaultTimelineHeight, Math.Max(MinTimelineHeight, MaxTimelineHeight));
            IsUserLeftCollapsed = false;
            IsUserRightCollapsed = false;
            IsLeftAutoCollapsed = false;
            IsRightAutoCollapsed = false;
            IsTimelineCollapsed = false;
            IsKeyframeTimelineExpanded = false;
            KeyframeTimelineHeight = DefaultKeyframeTimelineHeight;
            LeftActiveTab = "Assets";
            ApplyViewportSize(ViewportWidth, ViewportHeight);
        }
        finally
        {
            _suppressPersistence = false;
        }
    }

    [RelayCommand]
    public async Task ResetLayoutAsync()
    {
        ResetToDefaults();

        if (_repository is not null)
        {
            await _repository.ResetAsync("default");
        }
    }

    public WorkspaceLayoutState CaptureState(
        double? windowWidth = null,
        double? windowHeight = null,
        double? windowLeft = null,
        double? windowTop = null,
        bool isMaximized = false) =>
        new(
            LayoutId: "default",
            LeftPanelWidth: LeftPanelWidth,
            RightPanelWidth: RightPanelWidth,
            TimelineHeight: TimelineHeight,
            LeftPanelCollapsed: IsUserLeftCollapsed,
            RightPanelCollapsed: IsUserRightCollapsed,
            TimelineCollapsed: IsTimelineCollapsed,
            LeftActiveTab: LeftActiveTab,
            WindowWidth: windowWidth ?? ViewportWidth,
            WindowHeight: windowHeight ?? ViewportHeight,
            WindowLeft: windowLeft,
            WindowTop: windowTop,
            IsMaximized: isMaximized,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            IsKeyframeTimelineExpanded: IsKeyframeTimelineExpanded,
            KeyframeTimelineHeight: KeyframeTimelineHeight);

    public async Task FlushSaveAsync(
        double? windowWidth = null,
        double? windowHeight = null,
        double? windowLeft = null,
        double? windowTop = null,
        bool isMaximized = false,
        CancellationToken ct = default)
    {
        CancelPendingSave();
        if (_repository is null)
        {
            return;
        }

        await _repository.SaveAsync(
            CaptureState(windowWidth, windowHeight, windowLeft, windowTop, isMaximized),
            ct);
    }

    private void ScheduleDebouncedSave()
    {
        if (_suppressPersistence || _repository is null || _disposed)
        {
            return;
        }

        CancelPendingSave();
        CancellationTokenSource cts = new();
        _saveDebounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_saveDebounce, cts.Token);
                if (!cts.IsCancellationRequested)
                {
                    await _repository.SaveAsync(CaptureState(), cts.Token);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected when superseded by a newer layout edit.
            }
        });
    }

    private void CancelPendingSave()
    {
        if (_saveDebounceCts is not null)
        {
            _saveDebounceCts.Cancel();
            _saveDebounceCts.Dispose();
            _saveDebounceCts = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingSave();
    }
}
