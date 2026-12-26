using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace WaveStudio.Proto.Interop;

public enum WsStatus : int
{
    Ok = 0,
    InvalidArgument = 1,
    NullPointer = 2,
    AbiMismatch = 3,
    InvalidHandle = 4,
    ProjectParse = 5,
    MediaNotFound = 6,
    MediaDecode = 7,
    AudioDevice = 8,
    GpuAdapter = 9,
    FfmpegNotFound = 10,
    FfmpegInvalid = 11,
    EncoderUnavailable = 12,
    EncoderFailed = 13,
    BufferTooSmall = 14,
    Cancelled = 15,
    InternalPanic = 99,
}

public enum WsAdapterMode : uint
{
    Auto = 0,
    DiscreteGpu = 1,
    IntegratedGpu = 2,
    WarpSoftware = 3,
}

public enum WsBackendKind : uint
{
    Sentinel = 0,
    Dx12Hardware = 1,
    Dx12Warp = 2,
}

[Flags]
public enum WsFrameFlags : uint
{
    None = 0,
    Sentinel = 1,
    Bgra = 2,
}

[StructLayout(LayoutKind.Sequential)]
public struct WsEngineConfig
{
    public uint StructSize;
    public uint AbiVersion;
    public ulong PcmLruBytes;
    public ulong SpectrumLruBytes;
    public ulong DiskCacheCapBytes;
    public uint CheckpointIntervalSec;
    public uint PreferredAdapterMode;
    public uint Reserved;

    public static WsEngineConfig CreateDefault(uint preferredAdapterMode = 0) => new()
    {
        StructSize = (uint)Unsafe.SizeOf<WsEngineConfig>(),
        AbiVersion = NativeMethods.AbiVersion,
        PcmLruBytes = 0,
        SpectrumLruBytes = 0,
        DiskCacheCapBytes = 0,
        CheckpointIntervalSec = 0,
        PreferredAdapterMode = preferredAdapterMode,
        Reserved = 0,
    };

    public static WsEngineConfig CreateForAdapter(WsAdapterMode preferredAdapterMode) =>
        CreateDefault((uint)preferredAdapterMode);
}

[StructLayout(LayoutKind.Sequential)]
public struct WsFrameMetadata
{
    public long RenderedTimeUs;
    public uint BackendUsed;
    public float RenderMs;
    public float ReadbackMs;
    public uint Flags;
}

public sealed record RendererCapabilitiesDto(
    [property: JsonPropertyName("adapter_name")] string AdapterName,
    [property: JsonPropertyName("vendor_id")] uint VendorId,
    [property: JsonPropertyName("device_type")] string DeviceType,
    [property: JsonPropertyName("is_software_fallback")] bool IsSoftwareFallback,
    [property: JsonPropertyName("max_texture_dimension_2d")] uint MaxTextureDimension2D,
    [property: JsonPropertyName("backend")] string Backend);
