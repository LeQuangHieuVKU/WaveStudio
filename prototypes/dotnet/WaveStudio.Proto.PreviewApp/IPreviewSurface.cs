namespace WaveStudio.Proto.PreviewApp;

public interface IPreviewSurface
{
    void Present(ReadOnlySpan<byte> bgraPixels, int width, int height, int strideBytes);

    void Clear();
}
