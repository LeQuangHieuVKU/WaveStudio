using System.Windows;
using WaveStudio.Engine.Interop;

namespace WaveStudio.App.Services;

public interface IPreviewSurface : IDisposable
{
    FrameworkElement VisualElement { get; }
    int PixelWidth { get; }
    int PixelHeight { get; }

    void PresentFrame(PreviewFramePool pool);
    void Clear();
}
