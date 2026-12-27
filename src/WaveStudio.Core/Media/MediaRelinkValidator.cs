using System.Globalization;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Media;

public sealed record MediaProbeResult(
    bool Exists,
    bool Readable,
    bool IsDecodable,
    MediaAssetType? DetectedType,
    long? DurationUs,
    int? Width,
    int? Height,
    string? CodecSummary = null,
    string? ErrorMessage = null);

public interface IMediaProbeProvider
{
    Task<MediaProbeResult> ProbeAsync(
        string filePath,
        MediaAssetType? expectedType = null,
        CancellationToken ct = default);
}

public sealed record RelinkValidationResult(
    bool IsValid,
    MediaAssetType? DetectedType,
    long? DurationUs,
    int? Width,
    int? Height,
    long FileSizeBytes,
    bool HasDurationMismatchWarning,
    long MaxReferencedSourceOutUs,
    string? WarningMessage,
    AppError? Error);

/// <summary>
/// Implements Spec Section 13.3 5-step Missing Media Relink validation:
/// 1) Exists &amp; readable, 2) Media category match, 3) Clean header decode via probe,
/// 4) Shorter-duration warning vs max(clip.SourceOutUs), 5) Safe payload for undoable RelinkAssetCommand.
/// </summary>
public sealed class MediaRelinkValidator
{
    public async Task<RelinkValidationResult> ValidateAsync(
        Project project,
        MediaAsset missingAsset,
        string candidatePath,
        IMediaProbeProvider probeProvider,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(missingAsset);
        ArgumentNullException.ThrowIfNull(probeProvider);

        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            return Invalid(AppError.UserRecoverable(
                "RELINK_PATH_EMPTY",
                "Select a replacement file to relink this asset."));
        }

        // Step 1: Exists & readable.
        if (!File.Exists(candidatePath))
        {
            return Invalid(AppError.MediaMissing(
                "RELINK_FILE_NOT_FOUND",
                $"Selected file does not exist: '{candidatePath}'."));
        }

        long fileSizeBytes;
        try
        {
            using FileStream fs = new(candidatePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fileSizeBytes = fs.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Invalid(AppError.UserRecoverable(
                "RELINK_FILE_UNREADABLE",
                $"Cannot read selected file: {ex.Message}"));
        }

        // Step 2: Extension / category match.
        MediaAssetType? extCategory = MediaTypeClassifier.ClassifyExtension(candidatePath);
        if (extCategory is null || extCategory.Value != missingAsset.Type)
        {
            string expectedExts = string.Join(", ", MediaTypeClassifier.GetSupportedExtensions(missingAsset.Type));
            return Invalid(AppError.UserRecoverable(
                "RELINK_CATEGORY_MISMATCH",
                $"Selected file type ({extCategory?.ToString() ?? "Unsupported"}) does not match original {missingAsset.Type} asset.",
                remediation: $"Choose a valid {missingAsset.Type} file ({expectedExts})."));
        }

        // Step 3: Header decodability check via native/injected probe.
        MediaProbeResult probe = await probeProvider.ProbeAsync(candidatePath, missingAsset.Type, ct).ConfigureAwait(false);
        if (!probe.Exists || !probe.Readable)
        {
            return Invalid(AppError.MediaMissing(
                "RELINK_FILE_UNREADABLE",
                probe.ErrorMessage ?? "Selected file could not be read during validation."));
        }

        if (!probe.IsDecodable)
        {
            return Invalid(AppError.UserRecoverable(
                "RELINK_DECODE_FAILED",
                probe.ErrorMessage ?? $"Selected file failed {missingAsset.Type} header decode validation.",
                remediation: "Choose a valid, uncorrupted media file of the matching type."));
        }

        if (probe.DetectedType.HasValue && probe.DetectedType.Value != missingAsset.Type)
        {
            return Invalid(AppError.UserRecoverable(
                "RELINK_CATEGORY_MISMATCH",
                $"Decoded media category ({probe.DetectedType.Value}) does not match original {missingAsset.Type} asset."));
        }

        // Step 4: Check max(clip.SourceOutUs) referencing this asset for shorter-duration warning.
        long maxSourceOutUs = 0;
        foreach (Track track in project.Tracks)
        {
            foreach (Clip clip in track.Clips)
            {
                if (string.Equals(clip.AssetId, missingAsset.Id, StringComparison.Ordinal) &&
                    clip.SourceOutUs > maxSourceOutUs)
                {
                    maxSourceOutUs = clip.SourceOutUs;
                }
            }
        }

        bool hasDurationWarning = false;
        string? warningMessage = null;
        if (probe.DurationUs.HasValue && maxSourceOutUs > 0 && probe.DurationUs.Value < maxSourceOutUs)
        {
            hasDurationWarning = true;
            double newSec = probe.DurationUs.Value / (double)TimeUs.MicrosecondsPerSecond;
            double oldSec = maxSourceOutUs / (double)TimeUs.MicrosecondsPerSecond;
            warningMessage = string.Create(
                CultureInfo.InvariantCulture,
                $"New {missingAsset.Type.ToString().ToLowerInvariant()} is {newSec:F1}s; clip references 0–{oldSec:F1}s and will clamp/loop.");
        }

        return new RelinkValidationResult(
            IsValid: true,
            DetectedType: probe.DetectedType ?? missingAsset.Type,
            DurationUs: probe.DurationUs,
            Width: probe.Width,
            Height: probe.Height,
            FileSizeBytes: fileSizeBytes,
            HasDurationMismatchWarning: hasDurationWarning,
            MaxReferencedSourceOutUs: maxSourceOutUs,
            WarningMessage: warningMessage,
            Error: null);
    }

    private static RelinkValidationResult Invalid(AppError error) =>
        new(
            IsValid: false,
            DetectedType: null,
            DurationUs: null,
            Width: null,
            Height: null,
            FileSizeBytes: 0,
            HasDurationMismatchWarning: false,
            MaxReferencedSourceOutUs: 0,
            WarningMessage: null,
            Error: error);
}
