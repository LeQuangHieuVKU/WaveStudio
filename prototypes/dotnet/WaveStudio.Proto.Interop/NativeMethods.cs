using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace WaveStudio.Proto.Interop;

public static partial class NativeMethods
{
    public const string LibraryName = "proto_engine";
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

    public static WsStatus ListAdapters(out IReadOnlyList<RendererCapabilitiesDto> adapters)
    {
        WsStatus status = ListAdapters(out string json);
        if (status != WsStatus.Ok || string.IsNullOrWhiteSpace(json))
        {
            adapters = [];
            return status;
        }

        adapters = JsonSerializer.Deserialize<List<RendererCapabilitiesDto>>(json) ?? [];
        return status;
    }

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

    public static WsStatus GetCapabilities(
        EngineSafeHandle engine,
        out RendererCapabilitiesDto? capabilities)
    {
        WsStatus status = GetCapabilities(engine, out string json);
        if (status != WsStatus.Ok || string.IsNullOrWhiteSpace(json))
        {
            capabilities = null;
            return status;
        }

        capabilities = JsonSerializer.Deserialize<RendererCapabilitiesDto>(json);
        return status;
    }

    [LibraryImport(LibraryName, EntryPoint = "ws_preview_render_frame")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus PreviewRenderFrame(
        EngineSafeHandle engine,
        long timeUs,
        uint width,
        uint height,
        byte* outRgbaPtr,
        nuint outRgbaLen,
        out uint outStrideBytes,
        out WsFrameMetadata outMeta);

    [LibraryImport(LibraryName, EntryPoint = "ws_preview_render_frame_ex")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe partial WsStatus PreviewRenderFrameEx(
        EngineSafeHandle engine,
        long timeUs,
        uint width,
        uint height,
        uint bgraSwizzle,
        byte* outPtr,
        nuint outLen,
        out uint outStrideBytes,
        out WsFrameMetadata outMeta);

    public static unsafe WsStatus RenderFrameEx(
        EngineSafeHandle engine,
        long timeUs,
        uint width,
        uint height,
        bool bgraSwizzle,
        byte* outPtr,
        nuint outLen,
        out uint outStrideBytes,
        out WsFrameMetadata outMeta) =>
        PreviewRenderFrameEx(
            engine,
            timeUs,
            width,
            height,
            bgraSwizzle ? 1u : 0u,
            outPtr,
            outLen,
            out outStrideBytes,
            out outMeta);

    [LibraryImport(LibraryName, EntryPoint = "ws_debug_trigger_panic")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial WsStatus DebugTriggerPanic(EngineSafeHandle engine);
}
