using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WaveStudio.Proto.Interop;

namespace WaveStudio.Proto.PreviewApp;

public sealed record AdapterOption(WsAdapterMode Mode, string DisplayLabel)
{
    public override string ToString() => DisplayLabel;
}

public sealed record OverlayVerificationResult(
    bool OverlayAbovePreviewInVisualTree,
    bool SelectionBoxHitTestPassed,
    bool AllFourCornerHandlesHitTestPassed,
    bool DragAndResizeBoundsVerified,
    int LiveSpectrumPixelsDetected,
    int OverlayAccentPixelsDetected,
    int HandlePixelsDetected,
    string? ScreenshotSavedPath,
    string Summary)
{
    public bool Passed =>
        OverlayAbovePreviewInVisualTree &&
        SelectionBoxHitTestPassed &&
        AllFourCornerHandlesHitTestPassed &&
        DragAndResizeBoundsVerified &&
        LiveSpectrumPixelsDetected > 1000 &&
        OverlayAccentPixelsDetected > 50 &&
        HandlePixelsDetected > 50;
}

public partial class MainWindow : Window
{
    private const double TargetAspect = 16.0 / 9.0;
    private const double MinOverlayWidth = 80.0;
    private const double MinOverlayHeight = 54.0;
    private const double HandleSize = 10.0;
    private const int DwmwaUseImmutableDarkMode = 20;

    private static readonly Geometry PlayGlyphGeometry = Geometry.Parse("M 1 0 L 9 5 L 1 10 Z");
    private static readonly Geometry PauseGlyphGeometry = Geometry.Parse("M 0 0 H 3 V 10 H 0 Z M 6 0 H 9 V 10 H 6 Z");

    private readonly WriteableBitmapPreviewSurface _surface = new();
    private readonly bool _startInteractiveWorker;
    private readonly ManualResetEventSlim _playGate = new(initialState: true);

    private EngineSafeHandle? _engine;
    private PreviewFramePool? _framePool;
    private Thread? _renderThread;
    private RendererCapabilitiesDto? _activeCapabilities;

    private bool _workerStop;
    private volatile bool _isShuttingDown;
    private volatile bool _isPlaying = true;
    private int _targetWidth = 1920;
    private int _targetHeight = 1080;
    private int _presentPending;
    private long _lastPresentedGeneration;
    private double _smoothedFps;
    private long _lastPresentTick;
    private long _currentTimeUs;

    private bool _suppressAdapterSelection;
    private PreviewQuality _currentQuality = PreviewQuality.Full;

    // Normalized selection box bounds [0..1] inside StageFrameGrid so window resize keeps framing
    private double _normX = 0.18;
    private double _normY = 0.22;
    private double _normW = 0.64;
    private double _normH = 0.56;

    private OverlayDragMode _dragMode = OverlayDragMode.None;
    private Point _dragStartPoint;
    private Rect _dragStartRect;
    private UIElement? _capturedElement;

    public MainWindow()
        : this(startInteractiveWorker: true)
    {
    }

    public MainWindow(bool startInteractiveWorker)
    {
        _startInteractiveWorker = startInteractiveWorker;
        InitializeComponent();

        _surface.BitmapChanged += (_, bmp) => PreviewImage.Source = bmp;
        PopulateAdapterOptions();

        Loaded += MainWindow_Loaded;
    }

    public WriteableBitmapPreviewSurface Surface => _surface;

    public PreviewQuality CurrentQuality => _currentQuality;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        TryEnableDarkTitleBar();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateStageFrameSize();
        ApplyNormalizedOverlayRect();

        if (_startInteractiveWorker)
        {
            WsAdapterMode initialMode = AdapterComboBox.SelectedItem is AdapterOption opt
                ? opt.Mode
                : WsAdapterMode.Auto;
            StartRenderSession(initialMode);
        }
    }

    private void PopulateAdapterOptions()
    {
        List<AdapterOption> options =
        [
            new(WsAdapterMode.Auto, "Auto (Prefer Discrete DX12)"),
        ];

        WsStatus status = NativeMethods.ListAdapters(out IReadOnlyList<RendererCapabilitiesDto> discovered);
        if (status == WsStatus.Ok)
        {
            RendererCapabilitiesDto? discrete = discovered.FirstOrDefault(
                a => string.Equals(a.DeviceType, "DiscreteGpu", StringComparison.OrdinalIgnoreCase));
            if (discrete is not null)
            {
                options.Add(new AdapterOption(WsAdapterMode.DiscreteGpu, discrete.AdapterName));
            }

            RendererCapabilitiesDto? integrated = discovered.FirstOrDefault(
                a => string.Equals(a.DeviceType, "IntegratedGpu", StringComparison.OrdinalIgnoreCase));
            if (integrated is not null)
            {
                options.Add(new AdapterOption(WsAdapterMode.IntegratedGpu, integrated.AdapterName));
            }

            RendererCapabilitiesDto? warp = discovered.FirstOrDefault(a => a.IsSoftwareFallback);
            string warpLabel = warp is not null
                ? $"WARP ({warp.AdapterName})"
                : "WARP (Software DX12)";
            options.Add(new AdapterOption(WsAdapterMode.WarpSoftware, warpLabel));
        }
        else
        {
            options.Add(new AdapterOption(WsAdapterMode.DiscreteGpu, "Discrete GPU"));
            options.Add(new AdapterOption(WsAdapterMode.IntegratedGpu, "Integrated GPU"));
            options.Add(new AdapterOption(WsAdapterMode.WarpSoftware, "WARP (Software DX12)"));
        }

        _suppressAdapterSelection = true;
        AdapterComboBox.ItemsSource = options;
        AdapterComboBox.SelectedIndex = 0;
        _suppressAdapterSelection = false;
    }

    private unsafe void StartRenderSession(WsAdapterMode mode)
    {
        StopWorkerAndDisposeEngine();

        WsEngineConfig cfg = WsEngineConfig.CreateForAdapter(mode);
        WsStatus createStatus = NativeMethods.CreateEngine(in cfg, out EngineSafeHandle handle);
        if (createStatus != WsStatus.Ok || handle.IsInvalid)
        {
            handle.Dispose();
            ReadoutAdapter.Text = $"Engine error: {createStatus} ({NativeMethods.GetLastError()})";
            return;
        }

        WsStatus capStatus = NativeMethods.GetCapabilities(handle, out RendererCapabilitiesDto? caps);
        if (capStatus != WsStatus.Ok || caps is null)
        {
            string err = NativeMethods.GetLastError();
            handle.Dispose();
            ReadoutAdapter.Text = $"Adapter unavailable: {err}";
            return;
        }

        _engine = handle;
        _activeCapabilities = caps;
        _framePool = new PreviewFramePool();
        _lastPresentedGeneration = 0;
        _lastPresentTick = 0;
        _smoothedFps = 0;
        Volatile.Write(ref _workerStop, false);
        Interlocked.Exchange(ref _presentPending, 0);

        UpdateAdapterStatusUi(caps);

        EngineSafeHandle engineRef = _engine;
        PreviewFramePool poolRef = _framePool;

        _renderThread = new Thread(() => RenderWorkerLoop(engineRef, poolRef))
        {
            IsBackground = true,
            Name = "WaveStudio-ProtoB-RenderWorker",
        };
        _renderThread.Start();
    }

    private unsafe void RenderWorkerLoop(EngineSafeHandle engine, PreviewFramePool pool)
    {
        const double targetFrameMs = 1000.0 / 60.0;
        Stopwatch frameSw = new();

        while (!Volatile.Read(ref _workerStop))
        {
            if (!_isPlaying)
            {
                _playGate.Wait(50);
                continue;
            }

            frameSw.Restart();

            int width = Volatile.Read(ref _targetWidth);
            int height = Volatile.Read(ref _targetHeight);
            long timeUs = Interlocked.Add(ref _currentTimeUs, 16_667L);

            try
            {
                pool.AcquireBackBuffer(width, height, out nint ptr, out nuint len);
                WsStatus status = NativeMethods.RenderFrameEx(
                    engine,
                    timeUs,
                    (uint)width,
                    (uint)height,
                    bgraSwizzle: true,
                    (byte*)ptr,
                    len,
                    out uint stride,
                    out WsFrameMetadata meta);

                if (status != WsStatus.Ok)
                {
                    Thread.Sleep(16);
                    continue;
                }

                pool.SwapBuffers(width, height, (int)stride, in meta);

                if (!Volatile.Read(ref _workerStop) &&
                    Interlocked.CompareExchange(ref _presentPending, 1, 0) == 0)
                {
                    Dispatcher.BeginInvoke(PresentLatestFrameOnUiThread, DispatcherPriority.Render);
                }
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            double elapsedMs = frameSw.Elapsed.TotalMilliseconds;
            int remainingMs = (int)Math.Floor(targetFrameMs - elapsedMs);
            if (remainingMs > 1 && !Volatile.Read(ref _workerStop))
            {
                Thread.Sleep(remainingMs);
            }
        }
    }

    private void PresentLatestFrameOnUiThread()
    {
        Interlocked.Exchange(ref _presentPending, 0);

        if (_isShuttingDown || _framePool is null)
        {
            return;
        }

        double copyMs = 0.0;
        WsFrameMetadata latestMeta = default;
        int presentedW = 0;
        int presentedH = 0;

        bool presented = _framePool.TryCopyFrontIfNewer(
            ref _lastPresentedGeneration,
            (pixels, width, height, stride, in meta) =>
            {
                long copyStart = Stopwatch.GetTimestamp();
                _surface.Present(pixels, width, height, stride);
                copyMs = Stopwatch.GetElapsedTime(copyStart).TotalMilliseconds;
                latestMeta = meta;
                presentedW = width;
                presentedH = height;
            });

        if (!presented)
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (_lastPresentTick != 0)
        {
            double dtSec = Stopwatch.GetElapsedTime(_lastPresentTick, now).TotalSeconds;
            if (dtSec > 0.0001)
            {
                double instFps = 1.0 / dtSec;
                _smoothedFps = _smoothedFps <= 0.1 ? instFps : (_smoothedFps * 0.85) + (instFps * 0.15);
            }
        }
        _lastPresentTick = now;

        double totalMs = latestMeta.RenderMs + latestMeta.ReadbackMs + copyMs;
        string backendName = latestMeta.BackendUsed == (uint)WsBackendKind.Dx12Warp
            ? "DX12 WARP"
            : "DX12 Hardware";

        UpdateTelemetryReadouts(
            _activeCapabilities?.AdapterName ?? "Unknown",
            backendName,
            latestMeta.BackendUsed == (uint)WsBackendKind.Dx12Warp,
            presentedW,
            presentedH,
            _smoothedFps,
            latestMeta.RenderMs,
            latestMeta.ReadbackMs,
            copyMs,
            totalMs,
            latestMeta.RenderedTimeUs);
    }

    /// <summary>
    /// Enforces safe shutdown ordering: stop and join the render worker thread BEFORE
    /// disposing PreviewFramePool and EngineSafeHandle.
    /// </summary>
    public void StopWorkerAndDisposeEngine()
    {
        Volatile.Write(ref _workerStop, true);
        _playGate.Set();

        Thread? worker = _renderThread;
        _renderThread = null;
        if (worker is not null && worker.IsAlive)
        {
            worker.Join();
        }

        _framePool?.Dispose();
        _framePool = null;

        _engine?.Dispose();
        _engine = null;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _isShuttingDown = true;
        StopWorkerAndDisposeEngine();
        _playGate.Dispose();
        base.OnClosing(e);
    }

    private void UpdateAdapterStatusUi(RendererCapabilitiesDto caps)
    {
        bool isWarp = caps.IsSoftwareFallback;
        BackendStatusDot.Fill = (Brush)FindResource(isWarp ? "Status.Warning" : "Status.Success");
        BackendStatusPillText.Text = isWarp ? "DX12 WARP" : "DX12 GPU";
        ReadoutAdapter.Text = caps.AdapterName;
        ReadoutBackend.Text = isWarp ? "DX12 WARP" : "DX12 Hardware";
    }

    public void SetBenchmarkReadout(
        string adapterName,
        string backendLabel,
        bool isSoftwareFallback,
        int width,
        int height,
        double fps,
        double renderMs,
        double readbackMs,
        double copyMs,
        double totalMs,
        long timeUs)
    {
        UpdateTelemetryReadouts(
            adapterName,
            backendLabel,
            isSoftwareFallback,
            width,
            height,
            fps,
            renderMs,
            readbackMs,
            copyMs,
            totalMs,
            timeUs);
    }

    private void UpdateTelemetryReadouts(
        string adapterName,
        string backendLabel,
        bool isSoftwareFallback,
        int width,
        int height,
        double fps,
        double renderMs,
        double readbackMs,
        double copyMs,
        double totalMs,
        long timeUs)
    {
        BackendStatusDot.Fill = (Brush)FindResource(isSoftwareFallback ? "Status.Warning" : "Status.Success");
        BackendStatusPillText.Text = isSoftwareFallback ? "DX12 WARP" : "DX12 GPU";
        ReadoutAdapter.Text = adapterName;
        ReadoutBackend.Text = backendLabel;
        ReadoutResolution.Text = string.Create(CultureInfo.InvariantCulture, $"{width}x{height}");
        ReadoutFps.Text = string.Create(CultureInfo.InvariantCulture, $"{fps:F1}");
        ReadoutRenderMs.Text = string.Create(CultureInfo.InvariantCulture, $"{renderMs:F2} ms");
        ReadoutReadbackMs.Text = string.Create(CultureInfo.InvariantCulture, $"{readbackMs:F2} ms");
        ReadoutCopyMs.Text = string.Create(CultureInfo.InvariantCulture, $"{copyMs:F2} ms");
        ReadoutTotalMs.Text = string.Create(CultureInfo.InvariantCulture, $"{totalMs:F2} ms");

        TimeSpan ts = TimeSpan.FromMicroseconds(Math.Max(0, timeUs));
        ReadoutTimecode.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)ts.TotalMinutes:D2}:{ts.Seconds:D2}.{ts.Milliseconds:D3}");
    }

    private void AdapterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAdapterSelection || !_startInteractiveWorker || _isShuttingDown)
        {
            return;
        }

        if (AdapterComboBox.SelectedItem is AdapterOption selected)
        {
            StartRenderSession(selected.Mode);
        }
    }

    private void QualityButton_Click(object sender, RoutedEventArgs e)
    {
        PreviewQuality selected = sender == QualityFullButton
            ? PreviewQuality.Full
            : sender == QualityHalfButton
                ? PreviewQuality.Half
                : PreviewQuality.Quarter;

        SetPreviewQuality(selected);
    }

    public void SetPreviewQuality(PreviewQuality quality)
    {
        _currentQuality = quality;
        (int w, int h, _, string resLabel) = quality.GetSpec();
        Volatile.Write(ref _targetWidth, w);
        Volatile.Write(ref _targetHeight, h);

        QualityFullButton.Tag = quality == PreviewQuality.Full ? "Active" : null;
        QualityHalfButton.Tag = quality == PreviewQuality.Half ? "Active" : null;
        QualityQuarterButton.Tag = quality == PreviewQuality.Quarter ? "Active" : null;
        ReadoutResolution.Text = resLabel;
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) => TogglePlayPause();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && !_isShuttingDown)
        {
            TogglePlayPause();
            e.Handled = true;
        }
    }

    private void TogglePlayPause()
    {
        _isPlaying = !_isPlaying;
        if (_isPlaying)
        {
            _playGate.Set();
            PlayPauseLabel.Text = "Pause";
            PlayPauseGlyph.Data = PauseGlyphGeometry;
        }
        else
        {
            _playGate.Reset();
            PlayPauseLabel.Text = "Play";
            PlayPauseGlyph.Data = PlayGlyphGeometry;
        }
    }

    private void StageViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateStageFrameSize();
        ApplyNormalizedOverlayRect();
    }

    private void UpdateStageFrameSize()
    {
        double availW = Math.Max(320.0, StageViewport.ActualWidth - 40.0);
        double availH = Math.Max(180.0, StageViewport.ActualHeight - 40.0);

        double stageW;
        double stageH;
        if (availW / availH > TargetAspect)
        {
            stageH = availH;
            stageW = stageH * TargetAspect;
        }
        else
        {
            stageW = availW;
            stageH = stageW / TargetAspect;
        }

        stageW = Math.Floor(stageW);
        stageH = Math.Floor(stageH);

        StageFrameGrid.Width = stageW;
        StageFrameGrid.Height = stageH;
        OverlayCanvas.Width = stageW;
        OverlayCanvas.Height = stageH;

        GuideVertical.X1 = stageW * 0.5;
        GuideVertical.X2 = stageW * 0.5;
        GuideVertical.Y1 = 0;
        GuideVertical.Y2 = stageH;

        GuideHorizontal.X1 = 0;
        GuideHorizontal.X2 = stageW;
        GuideHorizontal.Y1 = stageH * 0.5;
        GuideHorizontal.Y2 = stageH * 0.5;
    }

    private void ApplyNormalizedOverlayRect()
    {
        double stageW = StageFrameGrid.Width;
        double stageH = StageFrameGrid.Height;
        if (double.IsNaN(stageW) || double.IsNaN(stageH) || stageW <= 0 || stageH <= 0)
        {
            return;
        }

        double x = _normX * stageW;
        double y = _normY * stageH;
        double w = _normW * stageW;
        double h = _normH * stageH;
        ApplyOverlayPixelRect(ClampRect(new Rect(x, y, w, h), stageW, stageH));
    }

    private void ApplyOverlayPixelRect(Rect rect)
    {
        double stageW = StageFrameGrid.Width;
        double stageH = StageFrameGrid.Height;
        if (double.IsNaN(stageW) || double.IsNaN(stageH) || stageW <= 0 || stageH <= 0)
        {
            return;
        }

        Rect clamped = ClampRect(rect, stageW, stageH);

        Canvas.SetLeft(SelectionBoxBorder, clamped.X);
        Canvas.SetTop(SelectionBoxBorder, clamped.Y);
        SelectionBoxBorder.Width = clamped.Width;
        SelectionBoxBorder.Height = clamped.Height;

        double half = HandleSize * 0.5;
        Canvas.SetLeft(HandleNW, clamped.Left - half);
        Canvas.SetTop(HandleNW, clamped.Top - half);

        Canvas.SetLeft(HandleNE, clamped.Right - half);
        Canvas.SetTop(HandleNE, clamped.Top - half);

        Canvas.SetLeft(HandleSW, clamped.Left - half);
        Canvas.SetTop(HandleSW, clamped.Bottom - half);

        Canvas.SetLeft(HandleSE, clamped.Right - half);
        Canvas.SetTop(HandleSE, clamped.Bottom - half);

        _normX = clamped.X / stageW;
        _normY = clamped.Y / stageH;
        _normW = clamped.Width / stageW;
        _normH = clamped.Height / stageH;

        ReadoutOverlayRect.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"OVERLAY X:{(int)Math.Round(clamped.X)} Y:{(int)Math.Round(clamped.Y)}  W:{(int)Math.Round(clamped.Width)} H:{(int)Math.Round(clamped.Height)}");
    }

    private Rect GetCurrentOverlayRect() => new(
        Canvas.GetLeft(SelectionBoxBorder),
        Canvas.GetTop(SelectionBoxBorder),
        SelectionBoxBorder.Width,
        SelectionBoxBorder.Height);

    private static Rect ClampRect(Rect rect, double stageW, double stageH)
    {
        double w = Math.Clamp(rect.Width, MinOverlayWidth, stageW);
        double h = Math.Clamp(rect.Height, MinOverlayHeight, stageH);
        double x = Math.Clamp(rect.X, 0.0, Math.Max(0.0, stageW - w));
        double y = Math.Clamp(rect.Y, 0.0, Math.Max(0.0, stageH - h));
        return new Rect(Math.Round(x), Math.Round(y), Math.Round(w), Math.Round(h));
    }

    private void SelectionBox_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        BeginOverlayDrag(SelectionBoxBorder, OverlayDragMode.Move, e);
    }

    private void Handle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        OverlayDragMode mode = sender == HandleNW ? OverlayDragMode.ResizeNW
            : sender == HandleNE ? OverlayDragMode.ResizeNE
            : sender == HandleSW ? OverlayDragMode.ResizeSW
            : OverlayDragMode.ResizeSE;

        BeginOverlayDrag((UIElement)sender, mode, e);
    }

    private void BeginOverlayDrag(UIElement element, OverlayDragMode mode, MouseButtonEventArgs e)
    {
        _dragMode = mode;
        _dragStartPoint = e.GetPosition(OverlayCanvas);
        _dragStartRect = GetCurrentOverlayRect();
        _capturedElement = element;
        element.CaptureMouse();

        GuideVertical.Visibility = Visibility.Visible;
        GuideHorizontal.Visibility = Visibility.Visible;
        e.Handled = true;
    }

    private void OverlayElement_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragMode == OverlayDragMode.None)
        {
            return;
        }

        Point current = e.GetPosition(OverlayCanvas);
        double dx = current.X - _dragStartPoint.X;
        double dy = current.Y - _dragStartPoint.Y;
        ApplyDragOffset(_dragStartRect, _dragMode, dx, dy);
    }

    private void OverlayElement_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndOverlayDrag();
        e.Handled = true;
    }

    private void OverlayElement_LostMouseCapture(object sender, MouseEventArgs e)
    {
        EndOverlayDrag();
    }

    private void EndOverlayDrag()
    {
        if (_capturedElement is not null && _capturedElement.IsMouseCaptured)
        {
            _capturedElement.ReleaseMouseCapture();
        }

        _capturedElement = null;
        _dragMode = OverlayDragMode.None;
        GuideVertical.Visibility = Visibility.Collapsed;
        GuideHorizontal.Visibility = Visibility.Collapsed;
    }

    private void ApplyDragOffset(Rect startRect, OverlayDragMode mode, double dx, double dy)
    {
        double stageW = StageFrameGrid.Width;
        double stageH = StageFrameGrid.Height;
        if (stageW <= 0 || stageH <= 0)
        {
            return;
        }

        double left = startRect.Left;
        double top = startRect.Top;
        double right = startRect.Right;
        double bottom = startRect.Bottom;

        switch (mode)
        {
            case OverlayDragMode.Move:
                double nx = Math.Clamp(left + dx, 0.0, Math.Max(0.0, stageW - startRect.Width));
                double ny = Math.Clamp(top + dy, 0.0, Math.Max(0.0, stageH - startRect.Height));
                ApplyOverlayPixelRect(new Rect(nx, ny, startRect.Width, startRect.Height));
                return;

            case OverlayDragMode.ResizeNW:
                left = Math.Clamp(left + dx, 0.0, right - MinOverlayWidth);
                top = Math.Clamp(top + dy, 0.0, bottom - MinOverlayHeight);
                break;

            case OverlayDragMode.ResizeNE:
                right = Math.Clamp(right + dx, left + MinOverlayWidth, stageW);
                top = Math.Clamp(top + dy, 0.0, bottom - MinOverlayHeight);
                break;

            case OverlayDragMode.ResizeSW:
                left = Math.Clamp(left + dx, 0.0, right - MinOverlayWidth);
                bottom = Math.Clamp(bottom + dy, top + MinOverlayHeight, stageH);
                break;

            case OverlayDragMode.ResizeSE:
                right = Math.Clamp(right + dx, left + MinOverlayWidth, stageW);
                bottom = Math.Clamp(bottom + dy, top + MinOverlayHeight, stageH);
                break;
        }

        ApplyOverlayPixelRect(new Rect(left, top, right - left, bottom - top));
    }

    public OverlayVerificationResult VerifyOverlayAndOptionallyCapture(string? screenshotPath)
    {
        UpdateStageFrameSize();
        _normX = 0.18;
        _normY = 0.20;
        _normW = 0.64;
        _normH = 0.60;
        ApplyNormalizedOverlayRect();
        UpdateLayout();

        // 1. Visual tree Z-order check: OverlayCanvas strictly above PreviewImage
        int previewIdx = StageFrameGrid.Children.IndexOf(PreviewImage);
        int overlayIdx = StageFrameGrid.Children.IndexOf(OverlayCanvas);
        bool zOrderOk = overlayIdx > previewIdx &&
                        Panel.GetZIndex(OverlayCanvas) > Panel.GetZIndex(PreviewImage);

        // 2. Hit-testing check: SelectionBox & all 4 corner handles receive WPF hits above PreviewImage
        Rect boxRect = GetCurrentOverlayRect();
        Point boxCenter = new(boxRect.X + boxRect.Width * 0.5, boxRect.Y + boxRect.Height * 0.5);
        bool boxHit = IsHitOnOrInside(StageFrameGrid, boxCenter, SelectionBoxBorder);

        bool nwHit = IsHitOnOrInside(StageFrameGrid, new Point(boxRect.Left, boxRect.Top), HandleNW);
        bool neHit = IsHitOnOrInside(StageFrameGrid, new Point(boxRect.Right, boxRect.Top), HandleNE);
        bool swHit = IsHitOnOrInside(StageFrameGrid, new Point(boxRect.Left, boxRect.Bottom), HandleSW);
        bool seHit = IsHitOnOrInside(StageFrameGrid, new Point(boxRect.Right, boxRect.Bottom), HandleSE);
        bool allHandlesHit = nwHit && neHit && swHit && seHit;

        // 3. Programmatic move + corner resize bounds verification
        ApplyDragOffset(boxRect, OverlayDragMode.Move, 24.0, 16.0);
        Rect movedRect = GetCurrentOverlayRect();
        bool moveOk = Math.Abs(movedRect.X - (boxRect.X + 24.0)) <= 1.5 &&
                      Math.Abs(movedRect.Y - (boxRect.Y + 16.0)) <= 1.5;

        ApplyDragOffset(movedRect, OverlayDragMode.ResizeSE, 32.0, 20.0);
        Rect resizedRect = GetCurrentOverlayRect();
        bool resizeOk = Math.Abs(resizedRect.Width - (movedRect.Width + 32.0)) <= 1.5 &&
                        Math.Abs(resizedRect.Height - (movedRect.Height + 20.0)) <= 1.5;

        // Restore balanced framing over live spectrum for visual verification & optional screenshot
        ApplyOverlayPixelRect(boxRect);
        UpdateLayout();

        // 4. Composite render check via RenderTargetBitmap (verifies live wgpu + WPF overlay pixels together)
        int captureW = Math.Max(1, (int)Math.Round(RootLayoutGrid.ActualWidth));
        int captureH = Math.Max(1, (int)Math.Round(RootLayoutGrid.ActualHeight));
        RenderTargetBitmap rtb = new(captureW, captureH, 96.0, 96.0, PixelFormats.Pbgra32);
        rtb.Render(RootLayoutGrid);

        int stride = captureW * 4;
        byte[] pixels = new byte[stride * captureH];
        rtb.CopyPixels(pixels, stride, 0);

        Point stageOrigin = StageFrameGrid.TransformToAncestor(RootLayoutGrid).Transform(new Point(0, 0));
        int stageLeft = Math.Clamp((int)Math.Floor(stageOrigin.X), 0, captureW - 1);
        int stageTop = Math.Clamp((int)Math.Floor(stageOrigin.Y), 0, captureH - 1);
        int stageRight = Math.Clamp((int)Math.Ceiling(stageOrigin.X + StageFrameGrid.ActualWidth), stageLeft + 1, captureW);
        int stageBottom = Math.Clamp((int)Math.Ceiling(stageOrigin.Y + StageFrameGrid.ActualHeight), stageTop + 1, captureH);

        int liveSpectrumPixels = 0;
        int accentOverlayPixels = 0;
        int handlePixels = 0;

        for (int y = stageTop; y < stageBottom; y++)
        {
            int rowOffset = y * stride;
            for (int x = stageLeft; x < stageRight; x++)
            {
                int idx = rowOffset + (x * 4);
                byte b = pixels[idx];
                byte g = pixels[idx + 1];
                byte r = pixels[idx + 2];

                // Accent #3B82F6 (R=59, G=130, B=246) border & label badge pixels
                if (b >= 200 && g >= 100 && g <= 165 && r >= 35 && r <= 90)
                {
                    accentOverlayPixels++;
                }

                // Bright corner handle interior #EAECEF (R~234, G~236, B~239)
                if (r >= 220 && g >= 222 && b >= 225)
                {
                    handlePixels++;
                }

                // Non-black live wgpu spectrum / text / bass pulse pixels inside preview frame
                if (r > 35 || g > 35 || b > 35)
                {
                    liveSpectrumPixels++;
                }
            }
        }

        string? savedPath = null;
        if (!string.IsNullOrWhiteSpace(screenshotPath))
        {
            string fullPath = Path.GetFullPath(screenshotPath);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using FileStream fs = File.Create(fullPath);
            encoder.Save(fs);
            savedPath = fullPath;
        }

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"ZOrder={zOrderOk}, BoxHit={boxHit}, HandlesHit(NW={nwHit},NE={neHit},SW={swHit},SE={seHit}), " +
            $"MoveResize={moveOk && resizeOk}, LivePixels={liveSpectrumPixels:N0}, AccentPixels={accentOverlayPixels:N0}, HandlePixels={handlePixels:N0}");

        return new OverlayVerificationResult(
            OverlayAbovePreviewInVisualTree: zOrderOk,
            SelectionBoxHitTestPassed: boxHit,
            AllFourCornerHandlesHitTestPassed: allHandlesHit,
            DragAndResizeBoundsVerified: moveOk && resizeOk,
            LiveSpectrumPixelsDetected: liveSpectrumPixels,
            OverlayAccentPixelsDetected: accentOverlayPixels,
            HandlePixelsDetected: handlePixels,
            ScreenshotSavedPath: savedPath,
            Summary: summary);
    }

    private static bool IsHitOnOrInside(Visual referenceVisual, Point pt, DependencyObject expectedAncestor)
    {
        HitTestResult? hit = VisualTreeHelper.HitTest(referenceVisual, pt);
        DependencyObject? current = hit?.VisualHit;
        while (current is not null)
        {
            if (ReferenceEquals(current, expectedAncestor))
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void TryEnableDarkTitleBar()
    {
        try
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != nint.Zero)
            {
                int enabled = 1;
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmutableDarkMode, ref enabled, sizeof(int));
            }
        }
        catch
        {
            // Older Windows builds ignore DWMWA_USE_IMMUTABLE_DARK_MODE cleanly.
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int attrValue, int attrSize);

    private enum OverlayDragMode
    {
        None,
        Move,
        ResizeNW,
        ResizeNE,
        ResizeSW,
        ResizeSE,
    }
}
