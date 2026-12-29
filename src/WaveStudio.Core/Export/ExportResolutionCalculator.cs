using WaveStudio.Core.Models;

namespace WaveStudio.Core.Export;

public static class ExportResolutionCalculator
{
    public static (int Width, int Height) GetOutputDimensions(CanvasPreset preset, ExportResolutionTier tier) =>
        (preset, tier) switch
        {
            (CanvasPreset.Landscape16x9, ExportResolutionTier.Hd720p) => (1280, 720),
            (CanvasPreset.Landscape16x9, ExportResolutionTier.FullHd1080p) => (1920, 1080),
            (CanvasPreset.Landscape16x9, ExportResolutionTier.Uhd4k2160p) => (3840, 2160),
            (CanvasPreset.Portrait9x16, ExportResolutionTier.Hd720p) => (720, 1280),
            (CanvasPreset.Portrait9x16, ExportResolutionTier.FullHd1080p) => (1080, 1920),
            (CanvasPreset.Portrait9x16, ExportResolutionTier.Uhd4k2160p) => (2160, 3840),
            (CanvasPreset.Square1x1, ExportResolutionTier.Hd720p) => (720, 720),
            (CanvasPreset.Square1x1, ExportResolutionTier.FullHd1080p) => (1080, 1080),
            (CanvasPreset.Square1x1, ExportResolutionTier.Uhd4k2160p) => (2160, 2160),
            _ => throw new ArgumentOutOfRangeException(nameof(preset), preset, "Unsupported export resolution combination.")
        };

    public static (long StartUs, long EndUs) ResolveExportRange(Project project, ExportRangeMode rangeMode)
    {
        ArgumentNullException.ThrowIfNull(project);

        return rangeMode switch
        {
            ExportRangeMode.EntireProject => (0L, project.ComputeEntireProjectDurationUs()),
            ExportRangeMode.WorkArea => (project.WorkArea.StartUs, project.WorkArea.EndUs),
            _ => throw new ArgumentOutOfRangeException(nameof(rangeMode), rangeMode, "Unsupported export range mode.")
        };
    }

    public static long ComputeTotalFrames(long durationUs, int fps)
    {
        if (durationUs <= 0 || fps <= 0)
        {
            return 0;
        }

        return (long)(((Int128)durationUs * fps) / 1_000_000);
    }
}
