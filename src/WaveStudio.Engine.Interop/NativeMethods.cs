using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace WaveStudio.Engine.Interop;

public static partial class NativeMethods
{
    public const string LibraryName = "wavestudio_engine";
    public const uint AbiVersion = 1;

    [LibraryImport(LibraryName, EntryPoint = "ws_get_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint GetAbiVersion();

    [LibraryImport(LibraryName, EntryPoint = "ws_set_log_callback")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus SetLogCallback(
        delegate* unmanaged[Cdecl]<int, byte*, byte*, void> callback);

    [LibraryImport(LibraryName, EntryPoint = "ws_get_last_error")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial byte* GetLastErrorPtr();

    public static unsafe string GetLastError()
    {
        byte* ptr = GetLastErrorPtr();
        return ptr is null ? string.Empty : (Marshal.PtrToStringUTF8((nint)ptr) ?? string.Empty);
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_free_string")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial void FreeString(byte* ptr);

    public static unsafe string ConsumeOwnedUtf8String(byte* ptr)
    {
        if (ptr is null)
        {
            return string.Empty;
        }

        try
        {
            return Marshal.PtrToStringUTF8((nint)ptr) ?? string.Empty;
        }
        finally
        {
            FreeString(ptr);
        }
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_engine_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus EngineCreate(WsEngineConfig* config, out nint outEngine);

    public static unsafe WsStatus CreateEngine(in WsEngineConfig config, out EngineSafeHandle handle)
    {
        fixed (WsEngineConfig* cfgPtr = &config)
        {
            WsStatus status = EngineCreate(cfgPtr, out nint rawHandle);
            handle = new EngineSafeHandle(rawHandle);
            return status;
        }
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_engine_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void EngineDestroy(nint engine);

    [LibraryImport(LibraryName, EntryPoint = "ws_engine_apply_project_snapshot")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus EngineApplyProjectSnapshot(
        EngineSafeHandle engine,
        ulong revision,
        byte* projectJsonUtf8,
        ulong jsonLenBytes,
        byte* projectDirUtf8);

    public static unsafe WsStatus ApplyProjectSnapshot(
        EngineSafeHandle engine,
        ulong revision,
        string projectJson,
        string projectDir)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(projectJson);
        ArgumentNullException.ThrowIfNull(projectDir);

        byte[] jsonBytes = Encoding.UTF8.GetBytes(projectJson);
        byte[] jsonNullTerminated = new byte[jsonBytes.Length + 1];
        jsonBytes.CopyTo(jsonNullTerminated, 0);

        byte[] dirBytes = Encoding.UTF8.GetBytes(projectDir);
        byte[] dirNullTerminated = new byte[dirBytes.Length + 1];
        dirBytes.CopyTo(dirNullTerminated, 0);

        fixed (byte* jsonPtr = jsonNullTerminated)
        fixed (byte* dirPtr = dirNullTerminated)
        {
            return EngineApplyProjectSnapshot(
                engine,
                revision,
                jsonPtr,
                (ulong)jsonBytes.Length,
                dirPtr);
        }
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_preview_render_frame")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus PreviewRenderFrame(
        EngineSafeHandle engine,
        long timeUs,
        uint width,
        uint height,
        uint bgraSwizzle,
        byte* outPtr,
        nuint outLen,
        out uint outStrideBytes,
        out WsFrameMetadata outMeta);

    [LibraryImport(LibraryName, EntryPoint = "ws_engine_get_capabilities")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus EngineGetCapabilities(
        EngineSafeHandle engine,
        out byte* outJson);

    public static unsafe WsStatus GetCapabilities(EngineSafeHandle engine, out string json)
    {
        ArgumentNullException.ThrowIfNull(engine);

        byte* rawJson = null;
        WsStatus status = EngineGetCapabilities(engine, out rawJson);
        json = ConsumeOwnedUtf8String(rawJson);
        return status;
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_engine_set_ffmpeg_paths")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus EngineSetFfmpegPaths(
        EngineSafeHandle engine,
        byte* ffmpegExeUtf8,
        byte* ffprobeExeUtf8);

    public static unsafe WsStatus SetFfmpegPaths(
        EngineSafeHandle engine,
        string? ffmpegExePath,
        string? ffprobeExePath)
    {
        ArgumentNullException.ThrowIfNull(engine);

        byte[]? ffmpegBytes = ToNullTerminatedUtf8(ffmpegExePath);
        byte[]? ffprobeBytes = ToNullTerminatedUtf8(ffprobeExePath);

        fixed (byte* ffmpegPtr = ffmpegBytes)
        fixed (byte* ffprobePtr = ffprobeBytes)
        {
            return EngineSetFfmpegPaths(engine, ffmpegPtr, ffprobePtr);
        }
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_engine_probe_encoders")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus EngineProbeEncoders(
        EngineSafeHandle engine,
        out byte* outJson);

    public static unsafe WsStatus ProbeEncoders(EngineSafeHandle engine, out string json)
    {
        ArgumentNullException.ThrowIfNull(engine);

        byte* rawJson = null;
        WsStatus status = EngineProbeEncoders(engine, out rawJson);
        json = ConsumeOwnedUtf8String(rawJson);
        return status;
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_engine_probe_media")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus EngineProbeMedia(
        EngineSafeHandle engine,
        byte* filePathUtf8,
        byte* expectedCategoryUtf8,
        out byte* outJson);

    public static unsafe WsStatus ProbeMedia(
        EngineSafeHandle engine,
        string filePath,
        string? expectedCategory,
        out string json)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(filePath);

        byte[] pathBytes = ToNullTerminatedUtf8(filePath)!;
        byte[]? categoryBytes = ToNullTerminatedUtf8(expectedCategory);

        byte* rawJson = null;
        WsStatus status;
        fixed (byte* pathPtr = pathBytes)
        fixed (byte* catPtr = categoryBytes)
        {
            status = EngineProbeMedia(engine, pathPtr, catPtr, out rawJson);
        }

        json = ConsumeOwnedUtf8String(rawJson);
        return status;
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_engine_get_audio_analysis_summary")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus EngineGetAudioAnalysisSummary(
        EngineSafeHandle engine,
        byte* assetIdUtf8,
        int peakBucketCount,
        out byte* outJson);

    public static unsafe WsStatus GetAudioAnalysisSummary(
        EngineSafeHandle engine,
        string assetId,
        int peakBucketCount,
        out string json)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrWhiteSpace(assetId);

        byte[] assetIdBytes = ToNullTerminatedUtf8(assetId)!;
        byte* rawJson = null;
        WsStatus status;
        fixed (byte* idPtr = assetIdBytes)
        {
            status = EngineGetAudioAnalysisSummary(engine, idPtr, peakBucketCount, out rawJson);
        }

        json = ConsumeOwnedUtf8String(rawJson);
        return status;
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_playback_play")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial WsStatus PlaybackPlay(EngineSafeHandle engine);

    [LibraryImport(LibraryName, EntryPoint = "ws_playback_pause")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial WsStatus PlaybackPause(EngineSafeHandle engine);

    [LibraryImport(LibraryName, EntryPoint = "ws_playback_stop")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial WsStatus PlaybackStop(EngineSafeHandle engine);

    [LibraryImport(LibraryName, EntryPoint = "ws_playback_seek")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial WsStatus PlaybackSeek(EngineSafeHandle engine, long timeUs);

    [LibraryImport(LibraryName, EntryPoint = "ws_playback_get_state")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial WsStatus PlaybackGetState(EngineSafeHandle engine, out WsPlaybackState outState);

    [LibraryImport(LibraryName, EntryPoint = "ws_engine_list_adapters")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus EngineListAdapters(out byte* outJson);

    public static unsafe WsStatus ListAdapters(out string json)
    {
        byte* rawJson = null;
        WsStatus status = EngineListAdapters(out rawJson);
        json = ConsumeOwnedUtf8String(rawJson);
        return status;
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_engine_set_adapter_preference")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus EngineSetAdapterPreference(
        EngineSafeHandle engine,
        uint adapterMode,
        byte* adapterNameUtf8);

    public static unsafe WsStatus SetAdapterPreference(
        EngineSafeHandle engine,
        WsAdapterMode adapterMode,
        string? adapterName = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        byte[]? nameBytes = ToNullTerminatedUtf8(adapterName);
        fixed (byte* namePtr = nameBytes)
        {
            return EngineSetAdapterPreference(engine, (uint)adapterMode, namePtr);
        }
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_export_start")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus EngineExportStart(
        EngineSafeHandle engine,
        byte* exportConfigJsonUtf8,
        out nint outJob);

    public static unsafe WsStatus StartExport(
        EngineSafeHandle engine,
        string exportConfigJson,
        out ExportJobSafeHandle job)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(exportConfigJson);

        byte[] jsonBytes = ToNullTerminatedUtf8(exportConfigJson)!;
        fixed (byte* jsonPtr = jsonBytes)
        {
            WsStatus status = EngineExportStart(engine, jsonPtr, out nint rawJob);
            job = new ExportJobSafeHandle(rawJob);
            return status;
        }
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_export_poll_progress")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial WsStatus ExportPollProgress(ExportJobSafeHandle job, out WsExportProgress outProgress);

    [LibraryImport(LibraryName, EntryPoint = "ws_export_cancel")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial WsStatus ExportCancel(ExportJobSafeHandle job);

    [LibraryImport(LibraryName, EntryPoint = "ws_export_get_error")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus EngineExportGetError(ExportJobSafeHandle job, out byte* outJson);

    public static unsafe WsStatus GetExportError(ExportJobSafeHandle job, out string json)
    {
        ArgumentNullException.ThrowIfNull(job);
        byte* rawJson = null;
        WsStatus status = EngineExportGetError(job, out rawJson);
        json = ConsumeOwnedUtf8String(rawJson);
        return status;
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_export_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void ExportDestroy(nint job);

    private static byte[]? ToNullTerminatedUtf8(string? value)
    {
        if (value is null)
        {
            return null;
        }

        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        byte[] result = new byte[utf8.Length + 1];
        utf8.CopyTo(result, 0);
        return result;
    }
}
