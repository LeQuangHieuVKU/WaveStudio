using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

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
