using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;
using WaveStudio.Engine.Interop;
using Xunit;

namespace WaveStudio.Tests.Interop;

public sealed class EngineBridgeContractTests
{
    [Fact]
    public void NativeStructLayouts_MatchSpecAbiV1ExactSizesAndDefaults()
    {
        Assert.Equal(48, Unsafe.SizeOf<WsEngineConfig>());
        Assert.Equal(24, Unsafe.SizeOf<WsFrameMetadata>());
        Assert.Equal(48, Unsafe.SizeOf<WsPlaybackState>());

        Assert.Equal(0, Marshal.OffsetOf<WsPlaybackState>(nameof(WsPlaybackState.TimeUs)).ToInt32());
        Assert.Equal(8, Marshal.OffsetOf<WsPlaybackState>(nameof(WsPlaybackState.IsPlaying)).ToInt32());
        Assert.Equal(12, Marshal.OffsetOf<WsPlaybackState>(nameof(WsPlaybackState.BassLevel)).ToInt32());
        Assert.Equal(16, Marshal.OffsetOf<WsPlaybackState>(nameof(WsPlaybackState.MidLevel)).ToInt32());
        Assert.Equal(20, Marshal.OffsetOf<WsPlaybackState>(nameof(WsPlaybackState.TrebleLevel)).ToInt32());
        Assert.Equal(24, Marshal.OffsetOf<WsPlaybackState>(nameof(WsPlaybackState.BeatActive)).ToInt32());
        Assert.Equal(28, Marshal.OffsetOf<WsPlaybackState>(nameof(WsPlaybackState.ActiveBassPulseScale)).ToInt32());
        Assert.Equal(32, Marshal.OffsetOf<WsPlaybackState>(nameof(WsPlaybackState.ActiveBeatFlashAlpha)).ToInt32());
        Assert.Equal(36, Marshal.OffsetOf<WsPlaybackState>(nameof(WsPlaybackState.Reserved)).ToInt32());
        Assert.Equal(40, Marshal.OffsetOf<WsPlaybackState>(nameof(WsPlaybackState.AudioUnderrunCount)).ToInt32());

        Assert.Equal(64, Unsafe.SizeOf<WsExportProgress>());
        Assert.Equal(0, Marshal.OffsetOf<WsExportProgress>(nameof(WsExportProgress.State)).ToInt32());
        Assert.Equal(4, Marshal.OffsetOf<WsExportProgress>(nameof(WsExportProgress.EncoderUsed)).ToInt32());
        Assert.Equal(8, Marshal.OffsetOf<WsExportProgress>(nameof(WsExportProgress.RenderBackend)).ToInt32());
        Assert.Equal(12, Marshal.OffsetOf<WsExportProgress>(nameof(WsExportProgress.ErrorCode)).ToInt32());
        Assert.Equal(16, Marshal.OffsetOf<WsExportProgress>(nameof(WsExportProgress.FramesRendered)).ToInt32());
        Assert.Equal(24, Marshal.OffsetOf<WsExportProgress>(nameof(WsExportProgress.TotalFrames)).ToInt32());
        Assert.Equal(32, Marshal.OffsetOf<WsExportProgress>(nameof(WsExportProgress.EncodedTimeUs)).ToInt32());
        Assert.Equal(40, Marshal.OffsetOf<WsExportProgress>(nameof(WsExportProgress.TotalDurationUs)).ToInt32());
        Assert.Equal(48, Marshal.OffsetOf<WsExportProgress>(nameof(WsExportProgress.EtaMs)).ToInt32());
        Assert.Equal(56, Marshal.OffsetOf<WsExportProgress>(nameof(WsExportProgress.Reserved)).ToInt32());

        WsEngineConfig cfg = WsEngineConfig.CreateDefault();
        Assert.Equal(48u, cfg.StructSize);
        Assert.Equal(1u, cfg.AbiVersion);
        Assert.Equal(128UL * 1024 * 1024, cfg.PcmLruBytes);
        Assert.Equal(64UL * 1024 * 1024, cfg.SpectrumLruBytes);
        Assert.Equal(8UL * 1024 * 1024 * 1024, cfg.DiskCacheCapBytes);
        Assert.Equal(30u, cfg.CheckpointIntervalSec);
        Assert.Equal((uint)WsAdapterMode.Auto, cfg.PreferredAdapterMode);
    }

    [Fact]
    public void PreviewFramePool_MaintainsAlignmentGrowOnlyAndSwapSemantics()
    {
        using var pool = new PreviewFramePool();

        pool.AcquireBackBuffer(960, 540, out nint ptr1, out nuint len1);
        Assert.NotEqual(nint.Zero, ptr1);
        Assert.Equal(0L, ptr1.ToInt64() % (long)PreviewFramePool.BufferAlignment);
        Assert.Equal((nuint)(960 * 540 * 4), len1);
        Assert.Equal(1, pool.AllocationCount);

        pool.SwapBuffers(960, 540, 960 * 4, new WsFrameMetadata { RenderedTimeUs = 123_000 });
        long gen = 0;
        long observedTime = -1;
        bool copied = pool.TryCopyFrontIfNewer(ref gen, (pixels, w, h, stride, in meta) =>
        {
            Assert.Equal(960, w);
            Assert.Equal(540, h);
            Assert.Equal(960 * 4, stride);
            Assert.Equal(960 * 540 * 4, pixels.Length);
            observedTime = meta.RenderedTimeUs;
        });

        Assert.True(copied);
        Assert.Equal(123_000, observedTime);
        Assert.False(pool.TryCopyFrontIfNewer(ref gen, (_, _, _, _, in _) => { }));

        // Shrinking after acquiring 1080p must NOT reallocate (grow-only).
        pool.AcquireBackBuffer(1920, 1080, out _, out nuint len1080);
        Assert.Equal((nuint)(1920 * 1080 * 4), len1080);
        int allocsAfter1080 = pool.AllocationCount;
        pool.AcquireBackBuffer(480, 270, out _, out nuint lenReused);
        Assert.Equal(len1080, lenReused);
        Assert.Equal(allocsAfter1080, pool.AllocationCount);
    }

    [Fact]
    public unsafe void NativeEngineBridge_ContractHandshakeSnapshotRenderAndCanary()
    {
        var logs = new List<(int Level, string Target, string Message)>();
        using var bridge = new NativeEngineBridge();
        using var pool = new PreviewFramePool();

        Assert.Equal(1u, bridge.AbiVersion);
        Assert.False(bridge.IsInitialized);

        bridge.Initialize(WsEngineConfig.CreateDefault(), (level, target, msg) => logs.Add((level, target, msg)));
        Assert.True(bridge.IsInitialized);

        // Capabilities JSON round-trip.
        WsStatus capStatus = bridge.GetCapabilities(out string capsJson);
        Assert.Equal(WsStatus.Ok, capStatus);
        Assert.False(string.IsNullOrWhiteSpace(capsJson));

        // Valid project.json v1 snapshot succeeds.
        Project project = Project.CreateDefault("Interop Test", CanvasPreset.Landscape16x9, 60);
        string validJson = ProjectSerializer.Serialize(project);
        WsStatus snapOk = bridge.ApplyProjectSnapshot(1, validJson, Path.GetTempPath());
        Assert.Equal(WsStatus.Ok, snapOk);

        // Invalid JSON fails with ProjectParse and populates GetLastError().
        WsStatus snapBad = bridge.ApplyProjectSnapshot(2, "{ invalid json", Path.GetTempPath());
        Assert.Equal(WsStatus.ProjectParse, snapBad);
        Assert.False(string.IsNullOrWhiteSpace(bridge.GetLastError()));

        // Render 1920x1080 placeholder frame into PreviewFramePool.
        WsStatus renderOk = bridge.RenderPreviewFrame(1_000_000, 1920, 1080, pool, out WsFrameMetadata meta, bgraSwizzle: true);
        Assert.Equal(WsStatus.Ok, renderOk);
        Assert.Equal(1_000_000, meta.RenderedTimeUs);

        bool presented = pool.TryCopyFront((pixels, w, h, stride) =>
        {
            Assert.Equal(1920, w);
            Assert.Equal(1080, h);
            Assert.Equal(1920 * 4, stride);
            Assert.Equal(1920 * 1080 * 4, pixels.Length);
            // Center pixel must be dark studio canvas matte #0D0E11 in BGRA order (B=0x11, G=0x0E, R=0x0D, A=0xFF).
            int centerOffset = (540 * stride) + (960 * 4);
            Assert.Equal(0x11, pixels[centerOffset]);
            Assert.Equal(0x0E, pixels[centerOffset + 1]);
            Assert.Equal(0x0D, pixels[centerOffset + 2]);
            Assert.Equal(0xFF, pixels[centerOffset + 3]);
        });
        Assert.True(presented);

        // Undersized buffer returns BufferTooSmall with 128-byte 0xA5 canary untouched.
        byte[] undersized = new byte[100 + 128];
        Array.Fill(undersized, (byte)0xA5, 100, 128);
        WsEngineConfig directCfg = WsEngineConfig.CreateDefault();
        Assert.Equal(WsStatus.Ok, NativeMethods.CreateEngine(in directCfg, out EngineSafeHandle rawHandle));
        using (rawHandle)
        {
            fixed (byte* bufPtr = undersized)
            {
                WsStatus smallStatus = NativeMethods.PreviewRenderFrame(
                    rawHandle,
                    0,
                    640,
                    360,
                    1u,
                    bufPtr,
                    100,
                    out _,
                    out _);
                Assert.Equal(WsStatus.BufferTooSmall, smallStatus);
            }
        }

        for (int i = 100; i < undersized.Length; i++)
        {
            Assert.Equal((byte)0xA5, undersized[i]);
        }

        // RGBA mode (bgraSwizzle = false) returns R=0x0D, G=0x0E, B=0x11, A=0xFF.
        WsStatus rgbaOk = bridge.RenderPreviewFrame(2_000_000, 320, 180, pool, out WsFrameMetadata rgbaMeta, bgraSwizzle: false);
        Assert.Equal(WsStatus.Ok, rgbaOk);
        Assert.Equal(2_000_000, rgbaMeta.RenderedTimeUs);
        Assert.Equal(0u, rgbaMeta.Flags & (uint)WsFrameFlags.Bgra);
        Assert.True(pool.TryCopyFront((pixels, w, h, stride) =>
        {
            int centerOffset = (90 * stride) + (160 * 4);
            Assert.Equal(0x0D, pixels[centerOffset]);
            Assert.Equal(0x0E, pixels[centerOffset + 1]);
            Assert.Equal(0x11, pixels[centerOffset + 2]);
            Assert.Equal(0xFF, pixels[centerOffset + 3]);
        }));

        // Verify clean dispose & post-dispose guard.
        bridge.Dispose();
        bridge.Dispose(); // idempotent
        Assert.False(bridge.IsInitialized);
        Assert.Throws<ObjectDisposedException>(() => bridge.ApplyProjectSnapshot(3, validJson, Path.GetTempPath()));
    }

    [Fact]
    public void NativeEngineBridge_RejectsFutureSchemaVersionInSnapshot()
    {
        using var bridge = new NativeEngineBridge();
        bridge.Initialize(WsEngineConfig.CreateDefault());

        const string futureJson = """{"schemaVersion":99,"projectId":"p1","name":"Future"}""";
        WsStatus status = bridge.ApplyProjectSnapshot(1, futureJson, Path.GetTempPath());
        Assert.Equal(WsStatus.ProjectParse, status);
        Assert.False(string.IsNullOrWhiteSpace(bridge.GetLastError()));
    }
}
