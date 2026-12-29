using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WaveStudio.Engine.Interop;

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
    InternalPanic = 99
}

public enum WsAdapterMode : uint
{
    Auto = 0,
    DiscreteGpu = 1,
    IntegratedGpu = 2,
    WarpSoftware = 3
}

public enum WsBackendKind : uint
{
    PlaceholderSoftware = 0,
    Dx12Hardware = 1,
    Dx12Warp = 2
}

[Flags]
public enum WsFrameFlags : uint
{
    None = 0,
    Placeholder = 1,
    Bgra = 2,
    MissingMedia = 4
}

public enum WsExportState : uint
{
    Prep = 0,
    AudioMix = 1,
    Rendering = 2,
    Finalizing = 3,
    Done = 4,
    Cancelled = 5,
    Failed = 6
}

public enum WsEncoderKind : uint
{
    Unknown = 0,
    Nvenc = 1,
    Qsv = 2,
    Amf = 3,
    Libx264 = 4,
    H264MfHw = 5,
    H264MfSw = 6,
    Libopenh264 = 7
}

[StructLayout(LayoutKind.Sequential)]
public struct WsEngineConfig
{
    public const ulong DefaultPcmLruBytes = 128UL * 1024 * 1024;
    public const ulong DefaultSpectrumLruBytes = 64UL * 1024 * 1024;
    public const ulong DefaultDiskCacheCapBytes = 8UL * 1024 * 1024 * 1024;
    public const uint DefaultCheckpointIntervalSec = 30u;

    public uint StructSize;
    public uint AbiVersion;
    public ulong PcmLruBytes;
    public ulong SpectrumLruBytes;
    public ulong DiskCacheCapBytes;
    public uint CheckpointIntervalSec;
    public uint PreferredAdapterMode;
    public uint Reserved;

    public static WsEngineConfig CreateDefault(
        WsAdapterMode preferredAdapterMode = WsAdapterMode.Auto,
        ulong pcmLruBytes = DefaultPcmLruBytes,
        ulong spectrumLruBytes = DefaultSpectrumLruBytes,
        ulong diskCacheCapBytes = DefaultDiskCacheCapBytes,
        uint checkpointIntervalSec = DefaultCheckpointIntervalSec) => new()
    {
        StructSize = (uint)Unsafe.SizeOf<WsEngineConfig>(),
        AbiVersion = NativeMethods.AbiVersion,
        PcmLruBytes = pcmLruBytes,
        SpectrumLruBytes = spectrumLruBytes,
        DiskCacheCapBytes = diskCacheCapBytes,
        CheckpointIntervalSec = checkpointIntervalSec,
        PreferredAdapterMode = (uint)preferredAdapterMode,
        Reserved = 0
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

/// <summary>
/// Live playback &amp; deterministic audio-reactivity telemetry (exact 48 bytes, zero implicit padding).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct WsPlaybackState
{
    public long TimeUs;
    public uint IsPlaying;
    public float BassLevel;
    public float MidLevel;
    public float TrebleLevel;
    public uint BeatActive;
    public float ActiveBassPulseScale;
    public float ActiveBeatFlashAlpha;
    public uint Reserved;
    public ulong AudioUnderrunCount;
}

/// <summary>
/// Async export progress snapshot (exact 64 bytes, zero implicit padding).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct WsExportProgress
{
    public uint State;
    public uint EncoderUsed;
    public uint RenderBackend;
    public int ErrorCode;
    public ulong FramesRendered;
    public ulong TotalFrames;
    public long EncodedTimeUs;
    public long TotalDurationUs;
    public long EtaMs;
    public ulong Reserved;
}
