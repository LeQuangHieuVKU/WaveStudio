using System.Security.Cryptography;
using System.Text.Json;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;
using WaveStudio.Engine.Interop;
using Xunit;

namespace WaveStudio.Tests.Interop;

public sealed class LiveEnginePhase2To4InteropTests : IDisposable
{
    private readonly string _tempDir;

    public LiveEnginePhase2To4InteropTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wavestudio-live-ffi-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void LiveEngine_ListAdaptersSetPreferenceAndGetCapabilities_ReturnRealDx12WarpMetadata()
    {
        using var bridge = new NativeEngineBridge();
        IEngineBridge iface = bridge;

        // ListAdapters returns at least one DX12 adapter (including WARP fallback).
        WsStatus listStatus = iface.ListAdapters(out IReadOnlyList<GpuAdapterDto> adapters);
        Assert.Equal(WsStatus.Ok, listStatus);
        Assert.NotEmpty(adapters);
        Assert.All(adapters, a =>
        {
            Assert.False(string.IsNullOrWhiteSpace(a.AdapterName));
            Assert.Equal("DX12", a.Backend);
            Assert.True(a.MaxTextureDimension2D >= 2048);
        });

        // Initialize with WARP mode and verify GetCapabilities JSON reports live state.
        bridge.Initialize(WsEngineConfig.CreateDefault(WsAdapterMode.WarpSoftware));
        Project project = Project.CreateDefault("Caps Test", CanvasPreset.Landscape16x9, 60);
        Assert.Equal(WsStatus.Ok, bridge.ApplyProjectSnapshot(7, ProjectSerializer.Serialize(project), _tempDir));

        Assert.Equal(WsStatus.Ok, bridge.GetCapabilities(out string capsJson));
        using JsonDocument doc = JsonDocument.Parse(capsJson);
        Assert.Equal(1, doc.RootElement.GetProperty("abiVersion").GetInt32());
        Assert.Equal(7, doc.RootElement.GetProperty("snapshotRevision").GetInt64());
        Assert.True(doc.RootElement.GetProperty("isSoftwareFallback").GetBoolean());

        // Switching preference to Auto succeeds; out-of-range enum fails cleanly.
        Assert.Equal(WsStatus.Ok, bridge.SetAdapterPreference(WsAdapterMode.Auto));
        Assert.Equal(WsStatus.InvalidArgument, bridge.SetAdapterPreference((WsAdapterMode)99));
    }

    [Fact]
    public void LiveEngine_WgpuPreviewRender_IsBitExactDeterministicAcrossForwardAndScrub()
    {
        using var bridge = new NativeEngineBridge();
        using var pool = new PreviewFramePool();

        bridge.Initialize(WsEngineConfig.CreateDefault(WsAdapterMode.WarpSoftware));

        var project = new Project
        {
            SchemaVersion = 1,
            ProjectId = "live-wgpu-determinism",
            Name = "Live WGPU Determinism",
            Canvas = CanvasSettings.Create(CanvasPreset.Landscape16x9, 60),
            WorkArea = new WorkArea { StartUs = 0, EndUs = 10_000_000 },
            Tracks =
            [
                new Track
                {
                    Id = "t_text",
                    Name = "Title",
                    Type = TrackType.Text,
                    ZOrder = 40,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "c_text",
                            Name = "Title",
                            Type = TrackType.Text,
                            StartUs = 0,
                            DurationUs = 10_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 10_000_000,
                            Transform = new Transform2D
                            {
                                X = ModulatedFloat.From(0.5),
                                Y = ModulatedFloat.From(0.82)
                            },
                            Text = new TextPayload
                            {
                                Content = "WAVESTUDIO",
                                FontFamily = "Segoe UI",
                                FontSize = 48,
                                FontWeight = TextFontWeight.Bold,
                                Alignment = TextAlignment.Center,
                                Color = "#FFFFFF"
                            }
                        }
                    ]
                },
                new Track
                {
                    Id = "t_fx_flash",
                    Name = "Beat Flash",
                    Type = TrackType.Effect,
                    ZOrder = 30,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "c_fx_flash",
                            Name = "Beat Flash",
                            Type = TrackType.Effect,
                            StartUs = 0,
                            DurationUs = 10_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 10_000_000,
                            Effect = EffectPayload.CreateBeatFlash(
                                new EffectTargeting
                                {
                                    Mode = EffectTargetMode.SpecificTrack,
                                    TargetTrackIds = ["t_viz"]
                                })
                        }
                    ]
                },
                new Track
                {
                    Id = "t_fx_bass",
                    Name = "Bass Pulse",
                    Type = TrackType.Effect,
                    ZOrder = 20,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "c_fx_bass",
                            Name = "Bass Pulse",
                            Type = TrackType.Effect,
                            StartUs = 0,
                            DurationUs = 10_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 10_000_000,
                            Effect = EffectPayload.CreateBassPulse()
                        }
                    ]
                },
                new Track
                {
                    Id = "t_viz",
                    Name = "Circle Visualizer",
                    Type = TrackType.Visualizer,
                    ZOrder = 10,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "c_viz",
                            Name = "Circle",
                            Type = TrackType.Visualizer,
                            StartUs = 0,
                            DurationUs = 10_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 10_000_000,
                            Transform = new Transform2D(),
                            Visualizer = new VisualizerPayload
                            {
                                Style = VisualizerStyle.Circle,
                                PrimaryColor = "#3B82F6",
                                SecondaryColor = "#EC4899",
                                Size = 0.45,
                                BarCount = 64
                            }
                        }
                    ]
                }
            ]
        };

        Assert.Equal(WsStatus.Ok, bridge.ApplyProjectSnapshot(1, ProjectSerializer.Serialize(project), _tempDir));

        // Render T=750ms, scrub forward to T=2500ms, then scrub back to T=750ms.
        byte[] hashFirst = RenderAndHash(bridge, pool, 750_000, out WsFrameMetadata meta1, out bool hasVisiblePixels);
        _ = RenderAndHash(bridge, pool, 2_500_000, out _, out _);
        byte[] hashScrubbed = RenderAndHash(bridge, pool, 750_000, out WsFrameMetadata meta2, out _);

        Assert.True(meta1.BackendUsed is (uint)WsBackendKind.Dx12Warp or (uint)WsBackendKind.Dx12Hardware);
        Assert.Equal(0u, meta1.Flags & (uint)WsFrameFlags.Placeholder);
        Assert.Equal((uint)WsFrameFlags.Bgra, meta1.Flags & (uint)WsFrameFlags.Bgra);
        Assert.Equal(750_000, meta2.RenderedTimeUs);
        Assert.True(hasVisiblePixels, "Live wgpu Visualizer + Text render must contain visible non-black pixels.");
        Assert.Equal(hashFirst, hashScrubbed);
    }

    [Fact]
    public void LiveEngine_PlaybackTransportAndAudioAnalysisSummary_RoundTripOnSyntheticWav()
    {
        string wavPath = Path.Combine(_tempDir, "test-song.wav");
        WriteSyntheticPcm16StereoWav(wavPath, durationSeconds: 2, sampleRate: 48_000);

        using var bridge = new NativeEngineBridge();
        IEngineBridge iface = bridge;
        bridge.Initialize(WsEngineConfig.CreateDefault(WsAdapterMode.WarpSoftware));

        var project = new Project
        {
            SchemaVersion = 1,
            ProjectId = "live-audio-transport",
            Name = "Live Audio Transport",
            Canvas = CanvasSettings.Create(CanvasPreset.Landscape16x9, 60),
            WorkArea = new WorkArea { StartUs = 0, EndUs = 2_000_000 },
            PrimaryAudioAssetId = "asset_song",
            Assets =
            [
                new MediaAsset
                {
                    Id = "asset_song",
                    Type = MediaAssetType.Audio,
                    DisplayName = "test-song.wav",
                    Path = "test-song.wav",
                    PathMode = AssetPathMode.Relative,
                    DurationUs = 2_000_000
                }
            ]
        };

        Assert.Equal(WsStatus.Ok, bridge.ApplyProjectSnapshot(1, ProjectSerializer.Serialize(project), _tempDir));

        // Fetch typed AudioAnalysisSummaryDto across C ABI v1.
        WsStatus summaryStatus = iface.GetAudioAnalysisSummary("asset_song", 64, out AudioAnalysisSummaryDto? summary);
        Assert.Equal(WsStatus.Ok, summaryStatus);
        Assert.NotNull(summary);
        Assert.Equal("asset_song", summary!.AssetId);
        Assert.True(summary.IsComplete);
        Assert.Equal(2_000_000, summary.TotalDurationUs);
        Assert.Equal(64, summary.PeakMin.Count);
        Assert.Equal(64, summary.PeakMax.Count);

        // Seek -> Play -> Pause -> Stop state transitions via 48B WsPlaybackState.
        Assert.Equal(WsStatus.Ok, bridge.Seek(1_250_000));
        Assert.Equal(WsStatus.Ok, bridge.GetPlaybackState(out WsPlaybackState sSeek));
        Assert.Equal(1_250_000, sSeek.TimeUs);
        Assert.Equal(0u, sSeek.IsPlaying);

        Assert.Equal(WsStatus.Ok, bridge.Play());
        Assert.Equal(WsStatus.Ok, bridge.GetPlaybackState(out WsPlaybackState sPlay));
        Assert.Equal(1u, sPlay.IsPlaying);

        Assert.Equal(WsStatus.Ok, bridge.Pause());
        Assert.Equal(WsStatus.Ok, bridge.GetPlaybackState(out WsPlaybackState sPause));
        Assert.Equal(0u, sPause.IsPlaying);

        Assert.Equal(WsStatus.Ok, bridge.Stop());
        Assert.Equal(WsStatus.Ok, bridge.GetPlaybackState(out WsPlaybackState sStop));
        Assert.Equal(0, sStop.TimeUs);
        Assert.Equal(0u, sStop.IsPlaying);
    }

    [Fact]
    public void LiveEngine_ProbeMediaProbeEncodersAndExportGuards_MatchAbiV1Contract()
    {
        string wavPath = Path.Combine(_tempDir, "probe.wav");
        string pngPath = Path.Combine(_tempDir, "pixel.png");
        WriteSyntheticPcm16StereoWav(wavPath, durationSeconds: 1, sampleRate: 48_000);
        WriteMinimal1x1Png(pngPath);

        using var bridge = new NativeEngineBridge();
        IEngineBridge iface = bridge;
        bridge.Initialize(WsEngineConfig.CreateDefault(WsAdapterMode.WarpSoftware));

        // 1. ProbeMedia on valid WAV & valid PNG + category mismatch check.
        Assert.Equal(WsStatus.Ok, iface.ProbeMedia(wavPath, "Audio", out MediaProbeDto? wavProbe));
        Assert.NotNull(wavProbe);
        Assert.True(wavProbe!.Exists);
        Assert.True(wavProbe.Readable);
        Assert.True(wavProbe.CategoryMatch);
        Assert.Equal("Audio", wavProbe.MediaType);
        Assert.Equal(1_000_000, wavProbe.DurationUs);

        Assert.Equal(WsStatus.Ok, iface.ProbeMedia(pngPath, "Image", out MediaProbeDto? pngProbe));
        Assert.NotNull(pngProbe);
        Assert.True(pngProbe!.CategoryMatch);
        Assert.Equal("Image", pngProbe.MediaType);
        Assert.Equal(1, pngProbe.Width);
        Assert.Equal(1, pngProbe.Height);

        WsStatus mismatchStatus = iface.ProbeMedia(pngPath, "Audio", out MediaProbeDto? mismatchProbe);
        Assert.True(mismatchStatus == WsStatus.Ok || mismatchStatus == WsStatus.MediaDecode);
        if (mismatchProbe is not null)
        {
            Assert.False(mismatchProbe.CategoryMatch);
        }

        // 2. FFmpeg path validation & encoder probe (never fabricates live FFmpeg if absent on host).
        Assert.Equal(WsStatus.Ok, bridge.SetFfmpegPaths(null, null));
        Assert.Equal(
            WsStatus.FfmpegNotFound,
            bridge.SetFfmpegPaths(@"Z:\nonexistent_wavestudio_dir\ffmpeg.exe", @"Z:\nonexistent_wavestudio_dir\ffprobe.exe"));

        WsStatus encStatus = iface.ProbeEncoders(out EncoderProbeReportDto? report);
        if (encStatus == WsStatus.Ok)
        {
            Assert.NotNull(report);
            Assert.NotEmpty(report!.Encoders);
        }
        else
        {
            Assert.Equal(WsStatus.FfmpegNotFound, encStatus);
            Assert.Null(report);
        }

        // 3. Export job guard: malformed JSON returns InvalidArgument and invalid handle disposes safely.
        WsStatus startBad = bridge.StartExport("{ broken export json", out ExportJobSafeHandle badJob);
        using (badJob)
        {
            Assert.Equal(WsStatus.InvalidArgument, startBad);
            Assert.True(badJob.IsInvalid);
            Assert.False(string.IsNullOrWhiteSpace(bridge.GetLastError()));
        }

        // Null-safe destroy & handle guards.
        NativeMethods.ExportDestroy(nint.Zero);
    }

    private static byte[] RenderAndHash(
        NativeEngineBridge bridge,
        PreviewFramePool pool,
        long timeUs,
        out WsFrameMetadata meta,
        out bool hasVisiblePixels)
    {
        WsStatus status = bridge.RenderPreviewFrame(timeUs, 320, 180, pool, out meta, bgraSwizzle: true);
        Assert.Equal(WsStatus.Ok, status);

        byte[]? hash = null;
        bool visible = false;
        Assert.True(pool.TryCopyFront((pixels, _, _, _) =>
        {
            hash = SHA256.HashData(pixels);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i] > 30 || pixels[i + 1] > 30 || pixels[i + 2] > 30)
                {
                    visible = true;
                    break;
                }
            }
        }));

        hasVisiblePixels = visible;
        return hash!;
    }

    private static void WriteSyntheticPcm16StereoWav(string path, int durationSeconds, int sampleRate)
    {
        int channels = 2;
        int bitsPerSample = 16;
        int totalFrames = durationSeconds * sampleRate;
        int dataSize = totalFrames * channels * (bitsPerSample / 8);

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataSize);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write((short)bitsPerSample);
        bw.Write("data"u8);
        bw.Write(dataSize);

        for (int i = 0; i < totalFrames; i++)
        {
            double t = i / (double)sampleRate;
            short sample = (short)(Math.Sin(2.0 * Math.PI * 110.0 * t) * 16000.0);
            bw.Write(sample);
            bw.Write(sample);
        }
    }

    private static void WriteMinimal1x1Png(string path)
    {
        // Valid 1x1 opaque blue PNG (68 bytes).
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgYPgPAAEDAQAIicLsAAAAAElFTkSuQmCC");
        File.WriteAllBytes(path, png);
    }
}
