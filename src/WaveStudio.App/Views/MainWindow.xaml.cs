using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using WaveStudio.App.Services;
using WaveStudio.Core.Abstractions;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.App.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly IThemeService _themeService;
    private readonly IToastService _toastService;
    private readonly KeyboardShortcutService _shortcutService;
    private readonly IEngineBridge? _engineBridge;
    private readonly ObservableCollection<ToastMessage> _activeToasts = [];
    private bool _allowClose;
    private bool _isClosingAsync;

    public MainWindow(
        MainWindowViewModel viewModel,
        IThemeService themeService,
        IToastService toastService,
        KeyboardShortcutService shortcutService,
        IEngineBridge? engineBridge = null)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _themeService = themeService;
        _toastService = toastService;
        _shortcutService = shortcutService;
        _engineBridge = engineBridge;

        DataContext = _viewModel;
        ToastHost.ItemsSource = _activeToasts;
        StudioWorkspaceHost.AttachToastService(_toastService);

        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
        StateChanged += OnStateChanged;
        Closing += OnClosing;
        Closed += OnClosed;

        _toastService.ToastPublished += OnToastPublished;
        _shortcutService.Attach(this);
        DwmTitleBarHelper.ApplyTitleBarTheme(this, _themeService.CurrentTheme == AppTheme.Dark);
    }

    internal StudioWorkspaceView WorkspaceHost => StudioWorkspaceHost;
    internal FrameworkElement RootVisualElement => WindowFrameBorder;
    internal FrameworkElement WorkspaceCaptureTarget => WindowRootGrid;
    internal void ForceAllowClose() => _allowClose = true;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateWindowChromeState();
        _viewModel.Layout.ApplyViewportSize(ActualWidth, ActualHeight);
        await _viewModel.InitializeAsync();
        StudioWorkspaceHost.AttachEngineBridge(_engineBridge);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _viewModel.Layout.ApplyViewportSize(e.NewSize.Width, e.NewSize.Height);
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        UpdateWindowChromeState();
    }

    private void UpdateWindowChromeState()
    {
        bool isMaximized = WindowState == WindowState.Maximized;
        if (isMaximized)
        {
            // Compensate for the off-screen non-client resize overhang Windows applies to maximized WindowChrome windows.
            Thickness resize = SystemParameters.WindowResizeBorderThickness;
            double padX = Math.Max(6.0, Math.Ceiling(resize.Left + SystemParameters.FixedFrameVerticalBorderWidth));
            double padY = Math.Max(6.0, Math.Ceiling(resize.Top + SystemParameters.FixedFrameHorizontalBorderHeight));
            WindowRootGrid.Margin = new Thickness(padX, padY, padX, padY);
            WindowFrameBorder.BorderThickness = new Thickness(0);
        }
        else
        {
            WindowRootGrid.Margin = new Thickness(0);
            WindowFrameBorder.BorderThickness = new Thickness(1);
        }

        if (TryFindResource(isMaximized ? "Icon.Restore" : "Icon.Maximize") is Geometry glyph)
        {
            HubMaxRestoreIcon.Data = glyph;
        }

        HubMaxRestoreButton.ToolTip = isMaximized ? "Restore Down" : "Maximize";
        StudioWorkspaceHost.UpdateWindowStateVisuals(WindowState);
    }

    private void OnMinimizeWindowClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaxRestoreWindowClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnCloseWindowClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            return;
        }

        e.Cancel = true;
        if (_isClosingAsync)
        {
            return;
        }

        _isClosingAsync = true;
        try
        {
            if (_viewModel.ActiveWorkspace is { IsDirty: true })
            {
                bool canClose = await _viewModel.ConfirmCloseOrSwitchActiveProjectAsync("closing WaveStudio");
                if (!canClose)
                {
                    return;
                }
            }

            double? windowLeft = double.IsFinite(RestoreBounds.Left) ? RestoreBounds.Left : (double.IsFinite(Left) ? Left : null);
            double? windowTop = double.IsFinite(RestoreBounds.Top) ? RestoreBounds.Top : (double.IsFinite(Top) ? Top : null);

            await _viewModel.Layout.FlushSaveAsync(
                windowWidth: RestoreBounds.Width > 0 && double.IsFinite(RestoreBounds.Width) ? RestoreBounds.Width : ActualWidth,
                windowHeight: RestoreBounds.Height > 0 && double.IsFinite(RestoreBounds.Height) ? RestoreBounds.Height : ActualHeight,
                windowLeft: windowLeft,
                windowTop: windowTop,
                isMaximized: WindowState == WindowState.Maximized);

            _allowClose = true;
            _ = Dispatcher.BeginInvoke(Close);
        }
        finally
        {
            _isClosingAsync = false;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        StateChanged -= OnStateChanged;
        _toastService.ToastPublished -= OnToastPublished;
        _shortcutService.Detach(this);
        StudioWorkspaceHost.StopAndDisposeRenderLoop();
        _viewModel.Dispose();
    }

    private void OnToastPublished(object? sender, ToastMessage toast)
    {
        _ = Dispatcher.InvokeAsync(async () =>
        {
            _activeToasts.Add(toast);
            while (_activeToasts.Count > 4)
            {
                _activeToasts.RemoveAt(0);
            }

            await Task.Delay(TimeSpan.FromSeconds(4));
            _activeToasts.Remove(toast);
        });
    }
}
