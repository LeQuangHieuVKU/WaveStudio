using System.Globalization;
using WaveStudio.Proto.Interop;
using Xunit;
using Xunit.Abstractions;

// PrototypeAFfiTests measures process-wide HandleCount/PrivateMemorySize64 and installs
// the process-global native log callback; disable cross-class parallelization so DX12
// initialization in PrototypeBInteropTests never perturbs PrototypeA's process counters.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace WaveStudio.Proto.Tests;

public sealed class PrototypeBInteropTests
{
    private readonly ITestOutputHelper _output;

    public PrototypeBInteropTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void ListAdapters_ReturnsValidDx12JsonIncludingWarp()
    {
        WsStatus rawStatus = NativeMethods.ListAdapters(out string rawJson);
        Assert.Equal(WsStatus.Ok, rawStatus);
        Assert.False(string.IsNullOrWhiteSpace(rawJson));

        WsStatus dtoStatus = NativeMethods.ListAdapters(out IReadOnlyList<RendererCapabilitiesDto> adapters);
        Assert.Equal(WsStatus.Ok, dtoStatus);
        Assert.NotEmpty(adapters);

        foreach (RendererCapabilitiesDto adapter in adapters)
        {
            Assert.False(string.IsNullOrWhiteSpace(adapter.AdapterName));
            Assert.Equal("DX12", adapter.Backend);
            Assert.True(adapter.MaxTextureDimension2D >= 4096u);
            _output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Adapter: {adapter.AdapterName} | type={adapter.DeviceType} | vendor=0x{adapter.VendorId:X4} | sw={adapter.IsSoftwareFallback} | max2d={adapter.MaxTextureDimension2D}"));
        }

        Assert.Contains(adapters, a => a.IsSoftwareFallback);
    }

    [Fact]
    public void GetCapabilities_WarpAdapterInitializesAndValidatesNullHandle()
    {
        using EngineSafeHandle invalidHandle = new();
        WsStatus invalidStatus = NativeMethods.GetCapabilities(invalidHandle, out RendererCapabilitiesDto? invalidCaps);
        Assert.Equal(WsStatus.NullPointer, invalidStatus);
        Assert.Null(invalidCaps);
        Assert.False(string.IsNullOrWhiteSpace(NativeMethods.GetLastError()));

        WsEngineConfig cfg = WsEngineConfig.CreateForAdapter(WsAdapterMode.WarpSoftware);
        Assert.Equal(WsStatus.Ok, NativeMethods.CreateEngine(in cfg, out EngineSafeHandle engine));

        using (engine)
        {
            WsStatus status = NativeMethods.GetCapabilities(engine, out RendererCapabilitiesDto? caps);
            Assert.Equal(WsStatus.Ok, status);
            Assert.NotNull(caps);
            Assert.True(caps.IsSoftwareFallback);
            Assert.Equal("DX12", caps.Backend);
            Assert.True(caps.MaxTextureDimension2D >= 4096u);
            Assert.False(string.IsNullOrWhiteSpace(caps.AdapterName));

            _output.WriteLine($"WARP capabilities: {caps.AdapterName} ({caps.DeviceType}, max2d={caps.MaxTextureDimension2D})");
        }
    }

    [Fact]
    public unsafe void RenderFrameEx_WarpBgraMatchesSwizzledRgbaAndRejectsSmallBuffer()
    {
        const int width = 480;
        const int height = 270;
        const int expectedStride = width * 4;
        const long timeUs = 750_000L;

        WsEngineConfig cfg = WsEngineConfig.CreateForAdapter(WsAdapterMode.WarpSoftware);
        Assert.Equal(WsStatus.Ok, NativeMethods.CreateEngine(in cfg, out EngineSafeHandle engine));

        using (engine)
        {
            // Undersized buffer must return BufferTooSmall without touching canary bytes
            byte[] undersized = new byte[128];
            Array.Fill(undersized, (byte)0x5A);
            fixed (byte* smallPtr = undersized)
            {
                WsStatus smallStatus = NativeMethods.RenderFrameEx(
                    engine,
                    timeUs,
                    width,
                    height,
                    bgraSwizzle: true,
                    smallPtr,
                    64u,
                    out uint _,
                    out WsFrameMetadata _);
                Assert.Equal(WsStatus.BufferTooSmall, smallStatus);
            }

            foreach (byte b in undersized)
            {
                Assert.Equal((byte)0x5A, b);
            }

            byte[] rgba = new byte[expectedStride * height];
            byte[] bgra = new byte[expectedStride * height];

            fixed (byte* rgbaPtr = rgba)
            fixed (byte* bgraPtr = bgra)
            {
                WsStatus rgbaStatus = NativeMethods.RenderFrameEx(
                    engine,
                    timeUs,
                    width,
                    height,
                    bgraSwizzle: false,
                    rgbaPtr,
                    (nuint)rgba.Length,
                    out uint rgbaStride,
                    out WsFrameMetadata rgbaMeta);

                Assert.Equal(WsStatus.Ok, rgbaStatus);
                Assert.Equal((uint)expectedStride, rgbaStride);
                Assert.Equal(timeUs, rgbaMeta.RenderedTimeUs);
                Assert.Equal((uint)WsBackendKind.Dx12Warp, rgbaMeta.BackendUsed);
                Assert.Equal((uint)WsFrameFlags.None, rgbaMeta.Flags);
                Assert.True(rgbaMeta.RenderMs >= 0f);
                Assert.True(rgbaMeta.ReadbackMs >= 0f);

                WsStatus bgraStatus = NativeMethods.RenderFrameEx(
                    engine,
                    timeUs,
                    width,
                    height,
                    bgraSwizzle: true,
                    bgraPtr,
                    (nuint)bgra.Length,
                    out uint bgraStride,
                    out WsFrameMetadata bgraMeta);

                Assert.Equal(WsStatus.Ok, bgraStatus);
                Assert.Equal((uint)expectedStride, bgraStride);
                Assert.Equal(timeUs, bgraMeta.RenderedTimeUs);
                Assert.Equal((uint)WsBackendKind.Dx12Warp, bgraMeta.BackendUsed);
                Assert.Equal((uint)WsFrameFlags.Bgra, bgraMeta.Flags);
                Assert.True(bgraMeta.RenderMs >= 0f);
                Assert.True(bgraMeta.ReadbackMs >= 0f);

                _output.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"WARP 480x270 BGRA: render={bgraMeta.RenderMs:F2}ms, readback={bgraMeta.ReadbackMs:F2}ms"));
            }

            int nonBlackPixels = 0;
            for (int i = 0; i < rgba.Length; i += 4)
            {
                Assert.Equal(rgba[i + 2], bgra[i]);
                Assert.Equal(rgba[i + 1], bgra[i + 1]);
                Assert.Equal(rgba[i], bgra[i + 2]);
                Assert.Equal(rgba[i + 3], bgra[i + 3]);

                if (rgba[i] > 20 || rgba[i + 1] > 20 || rgba[i + 2] > 20)
                {
                    nonBlackPixels++;
                }
            }

            Assert.True(nonBlackPixels > 1000, $"Expected visible rendered pixels, found {nonBlackPixels}.");
        }
    }

    [Fact]
    public unsafe void RenderFrameEx_CoexistsWithTask2SentinelRender()
    {
        WsEngineConfig cfg = WsEngineConfig.CreateForAdapter(WsAdapterMode.WarpSoftware);
        Assert.Equal(WsStatus.Ok, NativeMethods.CreateEngine(in cfg, out EngineSafeHandle engine));

        using (engine)
        using (PreviewFramePool pool = new())
        {
            pool.AcquireBackBuffer(320, 180, out nint ptr, out nuint len);

            WsStatus sentinelStatus = NativeMethods.PreviewRenderFrame(
                engine,
                100_000L,
                320u,
                180u,
                (byte*)ptr,
                len,
                out uint sentinelStride,
                out WsFrameMetadata sentinelMeta);
            Assert.Equal(WsStatus.Ok, sentinelStatus);
            Assert.Equal(320u * 4u, sentinelStride);
            Assert.Equal((uint)WsBackendKind.Sentinel, sentinelMeta.BackendUsed);
            Assert.Equal((uint)WsFrameFlags.Sentinel, sentinelMeta.Flags);

            WsStatus dx12Status = NativeMethods.RenderFrameEx(
                engine,
                100_000L,
                320u,
                180u,
                bgraSwizzle: true,
                (byte*)ptr,
                len,
                out uint dx12Stride,
                out WsFrameMetadata dx12Meta);
            Assert.Equal(WsStatus.Ok, dx12Status);
            Assert.Equal(320u * 4u, dx12Stride);
            Assert.Equal((uint)WsBackendKind.Dx12Warp, dx12Meta.BackendUsed);
            Assert.Equal((uint)WsFrameFlags.Bgra, dx12Meta.Flags);
        }
    }
}
