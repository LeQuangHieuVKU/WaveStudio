using WaveStudio.Core.Common;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Export;

public sealed record ExportPreflightResult(
    bool CanExport,
    IReadOnlyList<AppError> Errors,
    IReadOnlyList<MediaAsset> MissingActiveAssets,
    long EstimatedBytes,
    long RequiredDiskBytes);

public static class ExportPreflightValidator
{
    public const long MinFreeDiskFloorBytes = 512L * 1024 * 1024; // 512 MiB safety floor (Spec 9.4 & 11.2)

    public static ExportPreflightResult Validate(
        Project project,
        string projectDir,
        ExportSettings settings,
        bool isFfmpegValid,
        bool isSelectedEncoderAvailable,
        long? availableFreeDiskBytes = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(settings);

        List<AppError> errors = [];
        List<MediaAsset> missingActiveAssets = [];

        if (!isFfmpegValid)
        {
            errors.Add(AppError.ExternalToolError(
                "FFMPEG_MISSING_OR_INVALID",
                "FFmpeg (>= 6.0) is not configured or failed validation.",
                remediation: "Open Settings to locate ffmpeg.exe and ffprobe.exe."));
        }

        if (isFfmpegValid && !isSelectedEncoderAvailable)
        {
            errors.Add(AppError.HardwareUnavailable(
                "ENCODER_UNAVAILABLE",
                $"Selected encoder '{settings.Encoder}' is not available on this system.",
                remediation: "Choose an available hardware encoder or CPU H.264 encoder."));
        }

        if (settings.Fps is not (30 or 60))
        {
            errors.Add(AppError.UserRecoverable(
                "EXPORT_FPS_INVALID",
                $"Unsupported export FPS ({settings.Fps}). MVP supports 30 or 60 FPS."));
        }

        if (settings.AudioBitrateKbps is not (192 or 320))
        {
            errors.Add(AppError.UserRecoverable(
                "EXPORT_AUDIO_BITRATE_INVALID",
                $"Unsupported AAC audio bitrate ({settings.AudioBitrateKbps} kbps). Choose 192 or 320 kbps."));
        }

        if (settings.QualityMode == ExportQualityMode.CustomCrf && (settings.CustomCrf < 10 || settings.CustomCrf > 35))
        {
            errors.Add(AppError.UserRecoverable(
                "EXPORT_CRF_INVALID",
                $"Custom CRF ({settings.CustomCrf}) must be between 10 and 35."));
        }

        if (settings.QualityMode == ExportQualityMode.CustomBitrate && settings.CustomBitrateKbps < 500)
        {
            errors.Add(AppError.UserRecoverable(
                "EXPORT_BITRATE_INVALID",
                $"Custom bitrate ({settings.CustomBitrateKbps} kbps) must be at least 500 kbps."));
        }

        (long rangeStartUs, long rangeEndUs) = ExportResolutionCalculator.ResolveExportRange(project, settings.RangeMode);
        long durationUs = rangeEndUs - rangeStartUs;
        if (durationUs <= 0)
        {
            errors.Add(AppError.UserRecoverable(
                "EXPORT_RANGE_EMPTY",
                "Export range duration is zero. Add clips or set a valid Work Area (End > Start)."));
        }

        if (string.IsNullOrWhiteSpace(settings.OutputPath))
        {
            errors.Add(AppError.UserRecoverable(
                "EXPORT_OUTPUT_PATH_EMPTY",
                "Choose an output .mp4 file path before exporting."));
        }
        else
        {
            string? parentDir = Path.GetDirectoryName(settings.OutputPath);
            if (!string.IsNullOrWhiteSpace(parentDir) && !Directory.Exists(parentDir))
            {
                errors.Add(AppError.UserRecoverable(
                    "EXPORT_OUTPUT_DIR_MISSING",
                    $"Output directory does not exist: '{parentDir}'."));
            }
        }

        // Check active clips overlapping the export range for missing assets (Spec 1.6 Flow 5 & 13.1).
        HashSet<string> activeAssetIds = new(StringComparer.Ordinal);
        foreach (Track track in project.Tracks)
        {
            if (!track.IsVisible || (track.Type == TrackType.Audio && track.IsMuted))
            {
                continue;
            }

            foreach (Clip clip in track.Clips)
            {
                if (!clip.Enabled || string.IsNullOrWhiteSpace(clip.AssetId))
                {
                    continue;
                }

                bool overlapsRange = durationUs <= 0 || (clip.StartUs < rangeEndUs && clip.EndUs > rangeStartUs);
                if (overlapsRange)
                {
                    activeAssetIds.Add(clip.AssetId);
                }
            }
        }

        foreach (MediaAsset asset in project.Assets)
        {
            if (activeAssetIds.Contains(asset.Id) && !AssetPathResolver.Exists(asset, projectDir))
            {
                missingActiveAssets.Add(asset);
            }
        }

        if (missingActiveAssets.Count > 0)
        {
            string names = string.Join(", ", missingActiveAssets.Select(a => a.DisplayName));
            errors.Add(AppError.MediaMissing(
                "EXPORT_MISSING_MEDIA",
                $"Cannot export while {missingActiveAssets.Count} active media asset(s) are missing: {names}.",
                remediation: "Relink all missing assets before starting export."));
        }

        (int width, int height) = ExportResolutionCalculator.GetOutputDimensions(project.Canvas.AspectPreset, settings.ResolutionTier);
        long estimatedBytes = ExportFileSizeEstimator.EstimateBytes(
            width,
            height,
            settings.Fps > 0 ? settings.Fps : 60,
            Math.Max(0, durationUs),
            settings.QualityMode,
            settings.CustomCrf,
            settings.CustomBitrateKbps,
            settings.AudioBitrateKbps);
        long requiredDiskBytes = (long)Math.Ceiling(estimatedBytes * 1.25) + MinFreeDiskFloorBytes;

        if (availableFreeDiskBytes.HasValue && availableFreeDiskBytes.Value < requiredDiskBytes)
        {
            errors.Add(AppError.UserRecoverable(
                "DISK_SPACE_LOW",
                $"Insufficient free disk space for export ({ExportFileSizeEstimator.FormatEstimate(requiredDiskBytes)} required including safety margin).",
                remediation: "Free disk space or choose another output drive."));
        }

        return new ExportPreflightResult(
            CanExport: errors.Count == 0,
            Errors: errors,
            MissingActiveAssets: missingActiveAssets,
            EstimatedBytes: estimatedBytes,
            RequiredDiskBytes: requiredDiskBytes);
    }
}
