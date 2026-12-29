using System.Globalization;

namespace WaveStudio.Core.Export;

public static class ExportFileSizeEstimator
{
    private const double StandardBitsPerPixel = 0.08;
    private const double HighBitsPerPixel = 0.15;

    public static long EstimateBytes(
        int width,
        int height,
        int fps,
        long durationUs,
        ExportQualityMode qualityMode,
        int customCrf = 20,
        int customBitrateKbps = 8000,
        int audioBitrateKbps = 192)
    {
        if (width <= 0 || height <= 0 || fps <= 0 || durationUs <= 0)
        {
            return 0;
        }

        double durationSec = durationUs / 1_000_000.0;
        double videoKbps = qualityMode switch
        {
            ExportQualityMode.CustomBitrate => Math.Max(100, customBitrateKbps),
            ExportQualityMode.Standard => width * (double)height * fps * StandardBitsPerPixel / 1000.0,
            ExportQualityMode.High => width * (double)height * fps * HighBitsPerPixel / 1000.0,
            ExportQualityMode.CustomCrf => EstimateCrfVideoKbps(width, height, fps, customCrf),
            _ => width * (double)height * fps * StandardBitsPerPixel / 1000.0
        };

        double totalKbps = videoKbps + Math.Max(64, audioBitrateKbps);
        // Spec 11.3: (video_kbps + audio_kbps) * 1000 / 8 * duration_sec
        return (long)Math.Round(totalKbps * 125.0 * durationSec, MidpointRounding.AwayFromZero);
    }

    public static string FormatEstimate(long bytes)
    {
        if (bytes <= 0)
        {
            return "~0 MB (est.)";
        }

        const double megabyte = 1024.0 * 1024.0;
        const double gigabyte = 1024.0 * megabyte;

        if (bytes >= gigabyte)
        {
            return string.Create(CultureInfo.InvariantCulture, $"~{bytes / gigabyte:F2} GB (est.)");
        }

        return string.Create(CultureInfo.InvariantCulture, $"~{bytes / megabyte:F1} MB (est.)");
    }

    private static double EstimateCrfVideoKbps(int width, int height, int fps, int crf)
    {
        int clamped = Math.Clamp(crf, 10, 35);
        // CRF 23 ~= Standard (0.08 bpp), every -5 CRF roughly doubles bitrate (~2^((23-crf)/6)).
        double factor = Math.Pow(2.0, (23.0 - clamped) / 6.0);
        return width * (double)height * fps * StandardBitsPerPixel * factor / 1000.0;
    }
}
