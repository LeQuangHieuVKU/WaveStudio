using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WaveStudio.Engine.Interop;

namespace WaveStudio.App.Services;

/// <summary>
/// WPF WriteableBitmap implementation of IPreviewSurface.
/// Enforces Prototype B mandatory RenderOptions.BitmapScalingMode="Linear"
/// to avoid WPF's ~10-13 ms CPU Fant resampler stall at 1080p.
/// </summary>
public sealed class WriteableBitmapPreviewSurface : IPreviewSurface
{
    private readonly Image _image;
    private WriteableBitmap? _bitmap;
    private long _lastGeneration;
    private bool _disposed;

    public WriteableBitmapPreviewSurface()
    {
        _image = new Image
        {
            Stretch = Stretch.Uniform,
            SnapsToDevicePixels = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        // Mandatory Prototype B optimization: GPU bilinear scaling.
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.Linear);
    }

    public FrameworkElement VisualElement => _image;
    public int PixelWidth => _bitmap?.PixelWidth ?? 0;
    public int PixelHeight => _bitmap?.PixelHeight ?? 0;

    public unsafe void PresentFrame(PreviewFramePool pool)
    {
        if (_disposed)
        {
            return;
        }

        pool.TryCopyFrontIfNewer(ref _lastGeneration, (ReadOnlySpan<byte> pixels, int width, int height, int strideBytes, in WsFrameMetadata _) =>
        {
            if (width <= 0 || height <= 0)
            {
                return;
            }

            if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
            {
                _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
                _image.Source = _bitmap;
            }

            _bitmap.Lock();
            try
            {
                int destStride = _bitmap.BackBufferStride;
                int rowCopyBytes = Math.Min(strideBytes, destStride);
                byte* destBase = (byte*)_bitmap.BackBuffer;

                fixed (byte* srcBase = pixels)
                {
                    if (strideBytes == destStride)
                    {
                        long totalBytes = (long)strideBytes * height;
                        Buffer.MemoryCopy(srcBase, destBase, totalBytes, totalBytes);
                    }
                    else
                    {
                        for (int y = 0; y < height; y++)
                        {
                            Buffer.MemoryCopy(
                                srcBase + ((long)y * strideBytes),
                                destBase + ((long)y * destStride),
                                destStride,
                                rowCopyBytes);
                        }
                    }
                }

                _bitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
            }
            finally
            {
                _bitmap.Unlock();
            }
        });
    }

    public bool SaveSnapshotPng(string targetPath)
    {
        if (_disposed || _bitmap is null || _bitmap.PixelWidth <= 0 || _bitmap.PixelHeight <= 0 || string.IsNullOrWhiteSpace(targetPath))
        {
            return false;
        }

        try
        {
            string? dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmpPath = targetPath + ".tmp";
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(_bitmap));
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

    public void Clear()
    {
        _bitmap = null;
        _lastGeneration = 0;
        _image.Source = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Clear();
    }
}

/// <summary>
/// Dedicated single-thread preview render worker that strictly enforces Prototype A/B
/// lifecycle invariant: Stop -> Join() -> Dispose(PreviewFramePool).
/// </summary>
public sealed class PreviewRenderLoop : IDisposable
{
    private readonly IEngineBridge _engineBridge;
    private readonly IPreviewSurface _surface;
    private readonly Dispatcher _dispatcher;
    private readonly PreviewFramePool _framePool = new();
    private readonly AutoResetEvent _renderSignal = new(false);
    private readonly Lock _requestLock = new();

    private Thread? _workerThread;
    private volatile bool _stopRequested;
    private int _presentPending;
    private long _requestedTimeUs;
    private uint _requestedWidth = 960;
    private uint _requestedHeight = 540;
    private bool _disposed;

    public PreviewRenderLoop(IEngineBridge engineBridge, IPreviewSurface surface, Dispatcher dispatcher)
    {
        _engineBridge = engineBridge;
        _surface = surface;
        _dispatcher = dispatcher;
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_workerThread is not null)
        {
            return;
        }

        _stopRequested = false;
        _workerThread = new Thread(WorkerMain)
        {
            Name = "WaveStudio.PreviewRenderWorker",
            IsBackground = true
        };
        _workerThread.Start();
    }

    public void RequestRender(long timeUs, uint width, uint height)
    {
        if (_disposed || _stopRequested)
        {
            return;
        }

        lock (_requestLock)
        {
            _requestedTimeUs = timeUs;
            _requestedWidth = Math.Max(64u, width);
            _requestedHeight = Math.Max(64u, height);
        }

        _renderSignal.Set();
    }

    public void Stop()
    {
        _stopRequested = true;
        _renderSignal.Set();

        Thread? thread = _workerThread;
        if (thread is not null && thread.IsAlive)
        {
            thread.Join(TimeSpan.FromSeconds(3));
        }

        _workerThread = null;
    }

    private void WorkerMain()
    {
        while (!_stopRequested)
        {
            _renderSignal.WaitOne(100);
            if (_stopRequested)
            {
                break;
            }

            if (!_engineBridge.IsInitialized)
            {
                continue;
            }

            long timeUs;
            uint width;
            uint height;
            lock (_requestLock)
            {
                timeUs = _requestedTimeUs;
                width = _requestedWidth;
                height = _requestedHeight;
            }

            WsStatus status = _engineBridge.RenderPreviewFrame(
                timeUs,
                width,
                height,
                _framePool,
                out _,
                bgraSwizzle: true);

            if (status == WsStatus.Ok && Interlocked.Exchange(ref _presentPending, 1) == 0)
            {
                _ = _dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
                {
                    try
                    {
                        if (!_disposed && !_stopRequested)
                        {
                            _surface.PresentFrame(_framePool);
                        }
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _presentPending, 0);
                    }
                });
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // Strict Prototype A/B shutdown order: Stop -> Join() -> Dispose(PreviewFramePool).
        Stop();
        _disposed = true;
        _framePool.Dispose();
        _renderSignal.Dispose();
    }
}
