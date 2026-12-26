using System.Runtime.InteropServices;

namespace WaveStudio.Engine.Interop;

public delegate void FramePresenter(ReadOnlySpan<byte> pixels, int width, int height, int strideBytes);

public delegate void FrameWithMetadataPresenter(
    ReadOnlySpan<byte> pixels,
    int width,
    int height,
    int strideBytes,
    in WsFrameMetadata metadata);

/// <summary>
/// C#-owned 16-byte aligned grow-only double-buffered RGBA8/BGRA8 frame pool.
/// Lifecycle invariant: any render worker thread writing to the acquired back buffer
/// MUST stop and Join() before calling Dispose().
/// </summary>
public sealed unsafe class PreviewFramePool : IDisposable
{
    public const nuint BufferAlignment = 16;

    private readonly Lock _swapLock = new();
    private BufferSlot _front;
    private BufferSlot _back;
    private int _frontWidth;
    private int _frontHeight;
    private int _frontStride;
    private WsFrameMetadata _frontMetadata;
    private long _frontGeneration;
    private bool _frontHasFrame;
    private int _allocationCount;
    private bool _disposed;

    public int AllocationCount
    {
        get
        {
            lock (_swapLock)
            {
                return _allocationCount;
            }
        }
    }

    public nuint FrontCapacityBytes
    {
        get
        {
            lock (_swapLock)
            {
                return _front.Capacity;
            }
        }
    }

    public nuint BackCapacityBytes
    {
        get
        {
            lock (_swapLock)
            {
                return _back.Capacity;
            }
        }
    }

    public long FrontGeneration
    {
        get
        {
            lock (_swapLock)
            {
                return _frontGeneration;
            }
        }
    }

    public void AcquireBackBuffer(int width, int height, out nint ptr, out nuint len)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        nuint requiredBytes = checked((nuint)width * (nuint)height * 4u);

        lock (_swapLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_back.Ptr is null || _back.Capacity < requiredBytes)
            {
                void* allocated = NativeMemory.AlignedAlloc(requiredBytes, BufferAlignment);
                if (_back.Ptr is not null)
                {
                    NativeMemory.AlignedFree(_back.Ptr);
                }

                _back = new BufferSlot((byte*)allocated, requiredBytes);
                _allocationCount++;
            }

            ptr = (nint)_back.Ptr;
            len = _back.Capacity;
        }
    }

    public void SwapBuffers(int width, int height, int strideBytes) =>
        SwapBuffers(width, height, strideBytes, default);

    public void SwapBuffers(int width, int height, int strideBytes, in WsFrameMetadata metadata)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        int minStride = checked(width * 4);
        if (strideBytes < minStride)
        {
            throw new ArgumentOutOfRangeException(
                nameof(strideBytes),
                strideBytes,
                $"Stride must be at least {minStride} bytes for width {width}.");
        }

        nuint requiredBytes = checked((nuint)strideBytes * (nuint)height);

        lock (_swapLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_back.Ptr is null || requiredBytes > _back.Capacity)
            {
                throw new InvalidOperationException(
                    $"Back buffer capacity ({_back.Capacity} bytes) is insufficient for {width}x{height} (stride {strideBytes}, need {requiredBytes} bytes).");
            }

            (_front, _back) = (_back, _front);
            _frontWidth = width;
            _frontHeight = height;
            _frontStride = strideBytes;
            _frontMetadata = metadata;
            _frontHasFrame = true;
            _frontGeneration++;
        }
    }

    public bool TryCopyFront(FramePresenter presenter)
    {
        ArgumentNullException.ThrowIfNull(presenter);

        lock (_swapLock)
        {
            if (_disposed || !_frontHasFrame || _front.Ptr is null)
            {
                return false;
            }

            int byteLength = checked(_frontStride * _frontHeight);
            ReadOnlySpan<byte> span = new(_front.Ptr, byteLength);
            presenter(span, _frontWidth, _frontHeight, _frontStride);
            return true;
        }
    }

    public bool TryCopyFront(FrameWithMetadataPresenter presenter)
    {
        ArgumentNullException.ThrowIfNull(presenter);

        lock (_swapLock)
        {
            if (_disposed || !_frontHasFrame || _front.Ptr is null)
            {
                return false;
            }

            int byteLength = checked(_frontStride * _frontHeight);
            ReadOnlySpan<byte> span = new(_front.Ptr, byteLength);
            presenter(span, _frontWidth, _frontHeight, _frontStride, in _frontMetadata);
            return true;
        }
    }

    public bool TryCopyFrontIfNewer(ref long lastGeneration, FrameWithMetadataPresenter presenter)
    {
        ArgumentNullException.ThrowIfNull(presenter);

        lock (_swapLock)
        {
            if (_disposed || !_frontHasFrame || _front.Ptr is null || _frontGeneration == lastGeneration)
            {
                return false;
            }

            lastGeneration = _frontGeneration;
            int byteLength = checked(_frontStride * _frontHeight);
            ReadOnlySpan<byte> span = new(_front.Ptr, byteLength);
            presenter(span, _frontWidth, _frontHeight, _frontStride, in _frontMetadata);
            return true;
        }
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    ~PreviewFramePool()
    {
        Dispose(disposing: false);
    }

    private void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_swapLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                FreeSlotsUnlocked();
            }
        }
        else
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            FreeSlotsUnlocked();
        }
    }

    private void FreeSlotsUnlocked()
    {
        if (_front.Ptr is not null)
        {
            NativeMemory.AlignedFree(_front.Ptr);
            _front = default;
        }

        if (_back.Ptr is not null)
        {
            NativeMemory.AlignedFree(_back.Ptr);
            _back = default;
        }

        _frontHasFrame = false;
        _frontWidth = 0;
        _frontHeight = 0;
        _frontStride = 0;
        _frontMetadata = default;
    }

    private readonly struct BufferSlot(byte* ptr, nuint capacity)
    {
        public byte* Ptr { get; } = ptr;
        public nuint Capacity { get; } = capacity;
    }
}
