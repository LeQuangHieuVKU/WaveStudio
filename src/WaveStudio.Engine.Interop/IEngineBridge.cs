using System.Text.Json;

namespace WaveStudio.Engine.Interop;

public interface IEngineBridge : IDisposable
{
    uint AbiVersion { get; }
    bool IsInitialized { get; }

    void Initialize(WsEngineConfig config, Action<int, string, string>? logSink = null);

    WsStatus ApplyProjectSnapshot(ulong revision, string projectJson, string projectDir);

    WsStatus RenderPreviewFrame(
        long timeUs,
        uint width,
        uint height,
        PreviewFramePool pool,
        out WsFrameMetadata meta,
        bool bgraSwizzle = true);

    WsStatus GetCapabilities(out string capabilitiesJson);

    string GetLastError();

    // --- Additive Phase 2 C ABI v1 Operations (default implementations preserve Phase 1 test fakes) ---

    WsStatus SetFfmpegPaths(string? ffmpegExePath, string? ffprobeExePath) => WsStatus.FfmpegNotFound;

    WsStatus ProbeEncoders(out string encodersJson)
    {
        encodersJson = string.Empty;
        return WsStatus.FfmpegNotFound;
    }

    WsStatus ProbeEncoders(out EncoderProbeReportDto? report)
    {
        WsStatus status = ProbeEncoders(out string json);
        report = status == WsStatus.Ok && !string.IsNullOrWhiteSpace(json)
            ? JsonSerializer.Deserialize<EncoderProbeReportDto>(json, InteropJson.Options)
            : null;
        return status;
    }

    WsStatus ProbeMedia(string filePath, string? expectedCategory, out string mediaProbeJson)
    {
        mediaProbeJson = string.Empty;
        return WsStatus.MediaDecode;
    }

    WsStatus ProbeMedia(string filePath, string? expectedCategory, out MediaProbeDto? probe)
    {
        WsStatus status = ProbeMedia(filePath, expectedCategory, out string json);
        probe = !string.IsNullOrWhiteSpace(json)
            ? JsonSerializer.Deserialize<MediaProbeDto>(json, InteropJson.Options)
            : null;
        return status;
    }

    WsStatus GetAudioAnalysisSummary(string assetId, int peakBucketCount, out string summaryJson)
    {
        summaryJson = string.Empty;
        return WsStatus.MediaNotFound;
    }

    WsStatus GetAudioAnalysisSummary(string assetId, int peakBucketCount, out AudioAnalysisSummaryDto? summary)
    {
        WsStatus status = GetAudioAnalysisSummary(assetId, peakBucketCount, out string json);
        summary = status == WsStatus.Ok && !string.IsNullOrWhiteSpace(json)
            ? JsonSerializer.Deserialize<AudioAnalysisSummaryDto>(json, InteropJson.Options)
            : null;
        return status;
    }

    WsStatus Play() => WsStatus.Ok;

    WsStatus Pause() => WsStatus.Ok;

    WsStatus Stop() => WsStatus.Ok;

    WsStatus Seek(long timeUs) => WsStatus.Ok;

    WsStatus GetPlaybackState(out WsPlaybackState state)
    {
        state = default;
        return WsStatus.Ok;
    }

    // --- Additive Phase 3 & 4 C ABI v1 Operations (default implementations preserve earlier test fakes) ---

    WsStatus ListAdapters(out string adaptersJson)
    {
        adaptersJson = "[]";
        return WsStatus.GpuAdapter;
    }

    WsStatus ListAdapters(out IReadOnlyList<GpuAdapterDto> adapters)
    {
        WsStatus status = ListAdapters(out string json);
        adapters = status == WsStatus.Ok && !string.IsNullOrWhiteSpace(json)
            ? (JsonSerializer.Deserialize<List<GpuAdapterDto>>(json, InteropJson.Options) ?? [])
            : [];
        return status;
    }

    WsStatus SetAdapterPreference(WsAdapterMode adapterMode, string? adapterName = null) => WsStatus.Ok;

    WsStatus StartExport(string exportConfigJson, out ExportJobSafeHandle job)
    {
        job = new ExportJobSafeHandle();
        return WsStatus.FfmpegNotFound;
    }

    WsStatus PollExportProgress(ExportJobSafeHandle job, out WsExportProgress progress)
    {
        progress = default;
        return WsStatus.InvalidHandle;
    }

    WsStatus CancelExport(ExportJobSafeHandle job) => WsStatus.InvalidHandle;

    WsStatus GetExportError(ExportJobSafeHandle job, out string errorJson)
    {
        errorJson = string.Empty;
        return WsStatus.InvalidHandle;
    }
}
