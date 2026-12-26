namespace WaveStudio.Proto.PreviewApp;

public enum PreviewQuality
{
    Full = 0,
    Half = 1,
    Quarter = 2,
}

public static class PreviewQualityExtensions
{
    public static (int Width, int Height, string ShortLabel, string ResolutionLabel) GetSpec(this PreviewQuality quality) =>
        quality switch
        {
            PreviewQuality.Full => (1920, 1080, "Full", "1920x1080"),
            PreviewQuality.Half => (960, 540, "1/2", "960x540"),
            PreviewQuality.Quarter => (480, 270, "1/4", "480x270"),
            _ => throw new ArgumentOutOfRangeException(nameof(quality), quality, "Unsupported preview quality."),
        };
}
