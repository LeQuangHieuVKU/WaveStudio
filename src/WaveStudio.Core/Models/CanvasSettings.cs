using System.Text.Json.Serialization;

namespace WaveStudio.Core.Models;

public enum CanvasPreset
{
    Landscape16x9,
    Portrait9x16,
    Square1x1
}

public sealed class CanvasSettings
{
    public CanvasPreset AspectPreset { get; set; } = CanvasPreset.Landscape16x9;
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public int Fps { get; set; } = 60;

    [JsonIgnore]
    public double ShortEdgeScale => Math.Min(Width, Height) / 1080.0;

    public static (int Width, int Height) GetDimensions(CanvasPreset preset) => preset switch
    {
        CanvasPreset.Landscape16x9 => (1920, 1080),
        CanvasPreset.Portrait9x16 => (1080, 1920),
        CanvasPreset.Square1x1 => (1080, 1080),
        _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unsupported canvas preset.")
    };

    public static CanvasSettings Create(CanvasPreset preset, int fps = 60)
    {
        if (fps is not (30 or 60))
        {
            throw new ArgumentOutOfRangeException(nameof(fps), fps, "MVP canvas FPS must be 30 or 60.");
        }

        (int width, int height) = GetDimensions(preset);
        return new CanvasSettings
        {
            AspectPreset = preset,
            Width = width,
            Height = height,
            Fps = fps
        };
    }

    public void ApplyPreset(CanvasPreset preset)
    {
        (int width, int height) = GetDimensions(preset);
        AspectPreset = preset;
        Width = width;
        Height = height;
    }
}

public sealed class WorkArea
{
    public long StartUs { get; set; }
    public long EndUs { get; set; }

    [JsonIgnore]
    public long DurationUs => Math.Max(0, EndUs - StartUs);
}
