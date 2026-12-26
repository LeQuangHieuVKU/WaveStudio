using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WaveStudio.Proto.PreviewApp;

public sealed unsafe class WriteableBitmapPreviewSurface : IPreviewSurface, INotifyPropertyChanged
{
    private WriteableBitmap? _bitmap;
    private int _pixelWidth;
    private int _pixelHeight;
    private int _reallocationCount;

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler<WriteableBitmap?>? BitmapChanged;

    public WriteableBitmap? Bitmap => _bitmap;

    public int PixelWidth => _pixelWidth;

    public int PixelHeight => _pixelHeight;

    public int ReallocationCount => _reallocationCount;

    public void Present(ReadOnlySpan<byte> bgraPixels, int width, int height, int strideBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        int rowBytes = checked(width * 4);
        if (strideBytes < rowBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(strideBytes),
                strideBytes,
                $"Stride ({strideBytes}) must be at least width * 4 ({rowBytes}).");
        }

        int requiredSourceBytes = checked(strideBytes * height);
        if (bgraPixels.Length < requiredSourceBytes)
        {
            throw new ArgumentException(
                $"Pixel span length ({bgraPixels.Length}) is smaller than required ({requiredSourceBytes}).",
                nameof(bgraPixels));
        }

        bool reallocated = false;
        if (_bitmap is null || _bitmap.PixelWidth != width || _bitmap.PixelHeight != height)
        {
            _bitmap = new WriteableBitmap(
                width,
                height,
                dpiX: 96.0,
                dpiY: 96.0,
                PixelFormats.Bgra32,
                palette: null);
            _pixelWidth = width;
            _pixelHeight = height;
            _reallocationCount++;
            reallocated = true;
        }

        _bitmap.Lock();
        try
        {
            byte* dstBase = (byte*)_bitmap.BackBuffer;
            int dstStride = _bitmap.BackBufferStride;
            long dstTotalBytes = (long)dstStride * height;

            fixed (byte* srcBase = bgraPixels)
            {
                if (strideBytes == dstStride)
                {
                    Buffer.MemoryCopy(srcBase, dstBase, dstTotalBytes, requiredSourceBytes);
                }
                else
                {
                    for (int y = 0; y < height; y++)
                    {
                        byte* srcRow = srcBase + (nint)y * strideBytes;
                        byte* dstRow = dstBase + (nint)y * dstStride;
                        Buffer.MemoryCopy(srcRow, dstRow, dstStride, rowBytes);
                    }
                }
            }

            _bitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
        }
        finally
        {
            _bitmap.Unlock();
        }

        if (reallocated)
        {
            OnPropertyChanged(nameof(Bitmap));
            OnPropertyChanged(nameof(PixelWidth));
            OnPropertyChanged(nameof(PixelHeight));
            OnPropertyChanged(nameof(ReallocationCount));
            BitmapChanged?.Invoke(this, _bitmap);
        }
    }

    public void Clear()
    {
        if (_bitmap is null)
        {
            return;
        }

        _bitmap.Lock();
        try
        {
            nuint totalBytes = checked((nuint)_bitmap.BackBufferStride * (nuint)_bitmap.PixelHeight);
            NativeMemory.Clear((void*)_bitmap.BackBuffer, totalBytes);
            _bitmap.AddDirtyRect(new Int32Rect(0, 0, _bitmap.PixelWidth, _bitmap.PixelHeight));
        }
        finally
        {
            _bitmap.Unlock();
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
