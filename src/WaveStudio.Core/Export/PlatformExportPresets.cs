using WaveStudio.Core.Models;

namespace WaveStudio.Core.Export;

public sealed record PlatformExportPreset(
    string Id,
    string DisplayName,
    CanvasPreset RecommendedAspect,
    ExportResolutionTier ResolutionTier,
    int Fps,
    ExportVideoCodec VideoCodec,
    ExportQualityMode QualityMode,
    int AudioBitrateKbps);

public static class PlatformExportPresets
{
    public static IReadOnlyList<PlatformExportPreset> All { get; } =
    [
        new("youtube_1080p60", "YouTube 1080p 60fps (H.264)", CanvasPreset.Landscape16x9, ExportResolutionTier.FullHd1080p, 60, ExportVideoCodec.H264, ExportQualityMode.High, 320),
        new("youtube_4k60", "YouTube 4K 60fps (H.265/HEVC)", CanvasPreset.Landscape16x9, ExportResolutionTier.Uhd4k2160p, 60, ExportVideoCodec.H265, ExportQualityMode.High, 320),
        new("tiktok_reels", "TikTok / Reels 9:16 1080p60", CanvasPreset.Portrait9x16, ExportResolutionTier.FullHd1080p, 60, ExportVideoCodec.H264, ExportQualityMode.High, 192),
        new("instagram_square", "Instagram Square 1:1 1080p30", CanvasPreset.Square1x1, ExportResolutionTier.FullHd1080p, 30, ExportVideoCodec.H264, ExportQualityMode.Standard, 192),
        new("facebook_1080p30", "Facebook 1080p 30fps (Standard)", CanvasPreset.Landscape16x9, ExportResolutionTier.FullHd1080p, 30, ExportVideoCodec.H264, ExportQualityMode.Standard, 192)
    ];
}
