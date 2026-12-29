using System.Text.Json;
using System.Text.Json.Serialization;

namespace WaveStudio.Engine.Interop;

public sealed record AudioAnalysisSummaryDto(
    [property: JsonPropertyName("assetId")] string AssetId,
    [property: JsonPropertyName("isComplete")] bool IsComplete,
    [property: JsonPropertyName("analyzedUs")] long AnalyzedUs,
    [property: JsonPropertyName("totalDurationUs")] long TotalDurationUs,
    [property: JsonPropertyName("peakMin")] IReadOnlyList<float> PeakMin,
    [property: JsonPropertyName("peakMax")] IReadOnlyList<float> PeakMax,
    [property: JsonPropertyName("beatTimestampsUs")] IReadOnlyList<long> BeatTimestampsUs,
    [property: JsonPropertyName("bassEnergy")] IReadOnlyList<float>? BassEnergy = null,
    [property: JsonPropertyName("midEnergy")] IReadOnlyList<float>? MidEnergy = null,
    [property: JsonPropertyName("trebleEnergy")] IReadOnlyList<float>? TrebleEnergy = null);

public sealed record MediaProbeDto(
    [property: JsonPropertyName("exists")] bool Exists,
    [property: JsonPropertyName("readable")] bool Readable,
    [property: JsonPropertyName("categoryMatch")] bool CategoryMatch,
    [property: JsonPropertyName("mediaType")] string? MediaType,
    [property: JsonPropertyName("durationUs")] long? DurationUs,
    [property: JsonPropertyName("width")] int? Width,
    [property: JsonPropertyName("height")] int? Height,
    [property: JsonPropertyName("codecSummary")] string? CodecSummary,
    [property: JsonPropertyName("errorMessage")] string? ErrorMessage = null);

public sealed record EncoderProbeItemDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("isHardware")] bool IsHardware,
    [property: JsonPropertyName("available")] bool Available,
    [property: JsonPropertyName("reason")] string? Reason = null);

public sealed record EncoderProbeReportDto(
    [property: JsonPropertyName("ffmpegVersion")] string? FfmpegVersion,
    [property: JsonPropertyName("encoders")] IReadOnlyList<EncoderProbeItemDto> Encoders);

public sealed record GpuAdapterDto(
    [property: JsonPropertyName("adapter_name")] string AdapterName,
    [property: JsonPropertyName("vendor_id")] uint VendorId,
    [property: JsonPropertyName("device_type")] string DeviceType,
    [property: JsonPropertyName("is_software_fallback")] bool IsSoftwareFallback,
    [property: JsonPropertyName("max_texture_dimension_2d")] uint MaxTextureDimension2D,
    [property: JsonPropertyName("backend")] string Backend,
    [property: JsonPropertyName("dedicated_video_memory_bytes")] ulong DedicatedVideoMemoryBytes = 0);

internal static class InteropJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true
    };
}
