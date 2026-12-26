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
}
