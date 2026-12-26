using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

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

    [LibraryImport(LibraryName, EntryPoint = "ws_debug_trigger_panic")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial WsStatus DebugTriggerPanic(EngineSafeHandle engine);
}
