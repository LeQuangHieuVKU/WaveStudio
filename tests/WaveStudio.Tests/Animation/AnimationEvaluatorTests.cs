using System.Security.Cryptography;
using System.Text.Json;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;
using WaveStudio.Engine.Interop;
using Xunit;

namespace WaveStudio.Tests.Animation;

public sealed class AnimationEvaluatorTests : IDisposable
{
    private readonly string _tempDir;

    public AnimationEvaluatorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wavestudio-anim-eval-" + Guid.NewGuid().ToString("N"));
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
    public void EvaluatesLinearEasePresetsCustomBezierOvershootAndHold()
    {
        // Linear
        var linearTrack = MakeFloatTrack(0.0, 100.0, InterpolationMode.Linear, EasingDefinition.Linear);
        Assert.Equal(0.0, AnimationEvaluator.EvaluateTrack(linearTrack, 0, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
        Assert.Equal(25.0, AnimationEvaluator.EvaluateTrack(linearTrack, 250_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
        Assert.Equal(50.0, AnimationEvaluator.EvaluateTrack(linearTrack, 500_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
        Assert.Equal(100.0, AnimationEvaluator.EvaluateTrack(linearTrack, 1_000_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);

        // EaseIn (0.42, 0.0, 1.0, 1.0): slower start -> < 50 at t=0.5 (~31.54)
        var easeInTrack = MakeFloatTrack(0.0, 100.0, InterpolationMode.CubicBezier, EasingDefinition.EaseIn);
        double midEaseIn = AnimationEvaluator.EvaluateTrack(easeInTrack, 500_000, AnimationValue.FromFloat(0)).FloatValue!.Value;
        Assert.InRange(midEaseIn, 30.0, 33.5);

        // EaseOut (0.0, 0.0, 0.58, 1.0): faster start -> > 50 at t=0.5 (~68.46)
        var easeOutTrack = MakeFloatTrack(0.0, 100.0, InterpolationMode.CubicBezier, EasingDefinition.EaseOut);
        double midEaseOut = AnimationEvaluator.EvaluateTrack(easeOutTrack, 500_000, AnimationValue.FromFloat(0)).FloatValue!.Value;
        Assert.InRange(midEaseOut, 66.5, 70.0);

        // EaseInOut (0.42, 0.0, 0.58, 1.0): symmetric 50.0 at t=0.5
        var easeInOutTrack = MakeFloatTrack(0.0, 100.0, InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);
        double midEaseInOut = AnimationEvaluator.EvaluateTrack(easeInOutTrack, 500_000, AnimationValue.FromFloat(0)).FloatValue!.Value;
        Assert.Equal(50.0, midEaseInOut, 4);

        // Custom CubicBezier with overshoot Y2 > 1.0 (e.g. 1.8) -> exceeds target 100 in mid-flight
        var overshootTrack = MakeFloatTrack(0.0, 100.0, InterpolationMode.CubicBezier, EasingDefinition.Custom(0.2, 0.0, 0.4, 1.8));
        double midOvershoot = AnimationEvaluator.EvaluateTrack(overshootTrack, 650_000, AnimationValue.FromFloat(0)).FloatValue!.Value;
        Assert.True(midOvershoot > 100.0, $"Expected overshoot > 100, got {midOvershoot}");

        // Degenerate zero-slope endpoint forces bisection fallback cleanly
        double steep = AnimationEvaluator.SolveCubicBezier(0.5, 0.0, 0.0, 0.0, 1.0);
        Assert.True(double.IsFinite(steep) && steep > 0.5 && steep < 1.0);

        // Hold/Step stays at first value until exact next timestamp
        var holdTrack = MakeFloatTrack(15.0, 85.0, InterpolationMode.Hold, EasingDefinition.Hold);
        Assert.Equal(15.0, AnimationEvaluator.EvaluateTrack(holdTrack, 0, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
        Assert.Equal(15.0, AnimationEvaluator.EvaluateTrack(holdTrack, 999_999, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
        Assert.Equal(85.0, AnimationEvaluator.EvaluateTrack(holdTrack, 1_000_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
    }

    [Fact]
    public void EvaluatesVector2ComponentWiseForPositionAndScale()
    {
        var posTrack = new AnimationTrack
        {
            PropertyId = "transform.position",
            ValueType = PropertyValueType.Vector2,
            Keyframes =
            [
                new Keyframe { TimeUs = 0, Value = AnimationValue.FromVector2(0.1, 0.9), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                new Keyframe { TimeUs = 2_000_000, Value = AnimationValue.FromVector2(0.9, 0.1), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
            ]
        };

        AnimationValue midPos = AnimationEvaluator.EvaluateTrack(posTrack, 500_000, AnimationValue.FromVector2(0.5, 0.5));
        Assert.Equal(0.3, midPos.X!.Value, 6);
        Assert.Equal(0.7, midPos.Y!.Value, 6);

        var scaleTrack = new AnimationTrack
        {
            PropertyId = "transform.scale",
            ValueType = PropertyValueType.Vector2,
            Keyframes =
            [
                new Keyframe { TimeUs = 0, Value = AnimationValue.FromVector2(0.5, 1.5), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromVector2(2.5, 0.5), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
            ]
        };

        AnimationValue midScale = AnimationEvaluator.EvaluateTrack(scaleTrack, 500_000, AnimationValue.FromVector2(1.0, 1.0));
        Assert.Equal(1.5, midScale.X!.Value, 6);
        Assert.Equal(1.0, midScale.Y!.Value, 6);
    }

    [Fact]
    public void EvaluatesColorInLinearLightRgbAndPreservesExplicitAlpha()
    {
        // #FF0000 -> #00FF00 at t=0.5 in linear-light RGB: linear(0.5, 0.5, 0) -> sRGB ~0.7353 -> 0xBC (much brighter than naive sRGB 0x808000!)
        string midRedGreen = AnimationEvaluator.InterpolateColorHex("#FF0000", "#00FF00", 0.5);
        Assert.True(AnimationValue.TryParseColorHex(midRedGreen, out byte r, out byte g, out byte b, out byte a, out bool hasAlpha));
        Assert.Equal(0xBC, r);
        Assert.Equal(0xBC, g);
        Assert.Equal(0x00, b);
        Assert.Equal(0xFF, a);
        Assert.False(hasAlpha);
        Assert.True(r > 0x80 && g > 0x80, $"Linear-light RGB midpoint ({midRedGreen}) must be brighter than naive sRGB #808000.");

        // Alpha preservation: #FFFFFF00 -> #FF0000FF at t=0.5 preserves 8-digit #RRGGBBAA with alpha 0x80
        string midAlpha = AnimationEvaluator.InterpolateColorHex("#FFFFFF00", "#FF0000FF", 0.5);
        Assert.True(AnimationValue.TryParseColorHex(midAlpha, out byte ra, out byte ga, out byte ba, out byte aa, out bool hasExplicitAlpha));
        Assert.True(hasExplicitAlpha);
        Assert.Equal(8, midAlpha.TrimStart('#').Length);
        Assert.Equal(0xFF, ra);
        Assert.Equal(0xBC, ga);
        Assert.Equal(0xBC, ba);
        Assert.Equal(0x80, aa);
    }

    [Fact]
    public void EvaluatesBoolAndEnumAsForcedHoldEvenIfLinearOrCubicBezierSpecified()
    {
        var boolTrack = new AnimationTrack
        {
            PropertyId = "appearance.circularMask",
            ValueType = PropertyValueType.Bool,
            Keyframes =
            [
                new Keyframe { TimeUs = 0, Value = AnimationValue.FromBool(false), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromBool(true), Interpolation = InterpolationMode.CubicBezier, Easing = EasingDefinition.EaseInOut }
            ]
        };

        Assert.Equal(false, AnimationEvaluator.EvaluateTrack(boolTrack, 0, AnimationValue.FromBool(false)).BoolValue);
        Assert.Equal(false, AnimationEvaluator.EvaluateTrack(boolTrack, 750_000, AnimationValue.FromBool(false)).BoolValue);
        Assert.Equal(false, AnimationEvaluator.EvaluateTrack(boolTrack, 999_999, AnimationValue.FromBool(false)).BoolValue);
        Assert.Equal(true, AnimationEvaluator.EvaluateTrack(boolTrack, 1_000_000, AnimationValue.FromBool(false)).BoolValue);

        var enumTrack = new AnimationTrack
        {
            PropertyId = "effect.beatFlash.blendMode",
            ValueType = PropertyValueType.Enum,
            Keyframes =
            [
                new Keyframe { TimeUs = 0, Value = AnimationValue.FromEnum("Add"), Interpolation = InterpolationMode.CubicBezier, Easing = EasingDefinition.EaseInOut },
                new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromEnum("Screen"), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
            ]
        };

        Assert.Equal("Add", AnimationEvaluator.EvaluateTrack(enumTrack, 500_000, AnimationValue.FromEnum("Normal")).EnumValue);
        Assert.Equal("Screen", AnimationEvaluator.EvaluateTrack(enumTrack, 1_000_000, AnimationValue.FromEnum("Normal")).EnumValue);
    }

    [Fact]
    public void EvaluatesBoundaryAndExtrapolationModesHoldLoopPingPong()
    {
        // Segment from t=1s (val=10) to t=2s (val=20) -> span = 1s
        AnimationTrack MakeTrack(ExtrapolationMode before, ExtrapolationMode after) => new()
        {
            PropertyId = "transform.rotation",
            ValueType = PropertyValueType.Float,
            ExtrapolationBefore = before,
            ExtrapolationAfter = after,
            Keyframes =
            [
                new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromFloat(10.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                new Keyframe { TimeUs = 2_000_000, Value = AnimationValue.FromFloat(20.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
            ]
        };

        // Hold before first & after last
        AnimationTrack hold = MakeTrack(ExtrapolationMode.Hold, ExtrapolationMode.Hold);
        Assert.Equal(10.0, AnimationEvaluator.EvaluateTrack(hold, 0, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
        Assert.Equal(10.0, AnimationEvaluator.EvaluateTrack(hold, 500_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
        Assert.Equal(20.0, AnimationEvaluator.EvaluateTrack(hold, 3_500_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);

        // Loop before & after
        AnimationTrack loop = MakeTrack(ExtrapolationMode.Loop, ExtrapolationMode.Loop);
        // t=0.25s -> delta=-0.75s mod 1s = +0.25s -> mapped 1.25s -> val 12.5
        Assert.Equal(12.5, AnimationEvaluator.EvaluateTrack(loop, 250_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
        // t=2.75s -> delta=+1.75s mod 1s = +0.75s -> mapped 1.75s -> val 17.5
        Assert.Equal(17.5, AnimationEvaluator.EvaluateTrack(loop, 2_750_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);

        // PingPong before & after
        AnimationTrack pp = MakeTrack(ExtrapolationMode.PingPong, ExtrapolationMode.PingPong);
        // t=2.25s -> cycle pos 1.25s (> span 1s) -> 2s - 0.25s = 1.75s -> val 17.5
        Assert.Equal(17.5, AnimationEvaluator.EvaluateTrack(pp, 2_250_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
        // t=3.25s -> cycle pos 0.25s -> 1.25s -> val 12.5
        Assert.Equal(12.5, AnimationEvaluator.EvaluateTrack(pp, 3_250_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
        // t=0.75s (0.25s before first) -> delta=-0.25s mod 2s = 1.75s -> 2s - 0.75s = 1.25s -> val 12.5
        Assert.Equal(12.5, AnimationEvaluator.EvaluateTrack(pp, 750_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
    }

    [Fact]
    public void EvaluatesArbitraryNonFrameAlignedTimestampsAndStaysStableOnMoveAndDelete()
    {
        var track = new AnimationTrack
        {
            PropertyId = "transform.opacity",
            ValueType = PropertyValueType.Float,
            Keyframes =
            [
                new Keyframe { Id = "k1", TimeUs = 123_456, Value = AnimationValue.FromFloat(0.2), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                new Keyframe { Id = "k2", TimeUs = 623_456, Value = AnimationValue.FromFloat(0.8), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                new Keyframe { Id = "k3", TimeUs = 1_123_456, Value = AnimationValue.FromFloat(0.4), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
            ]
        };

        // Arbitrary non-60fps-aligned timestamp: 373_456 is exact midpoint of [123_456, 623_456]
        Assert.Equal(0.5, AnimationEvaluator.EvaluateTrack(track, 373_456, AnimationValue.FromFloat(1.0)).FloatValue!.Value, 6);

        // Move k2 past k3 (out-of-order list) -> evaluator still resolves deterministically
        track.Keyframes[1].TimeUs = 1_623_456;
        // Now sorted order is k1(123_456: 0.2) -> k3(1_123_456: 0.4) -> k2(1_623_456: 0.8)
        Assert.Equal(0.3, AnimationEvaluator.EvaluateTrack(track, 623_456, AnimationValue.FromFloat(1.0)).FloatValue!.Value, 6);

        // Delete k3 -> single span k1(123_456: 0.2) -> k2(1_623_456: 0.8)
        track.RemoveKeyframeById("k3");
        Assert.Equal(0.5, AnimationEvaluator.EvaluateTrack(track, 873_456, AnimationValue.FromFloat(1.0)).FloatValue!.Value, 6);

        // Delete all remaining -> returns static fallback safely
        track.RemoveKeyframeById("k1");
        track.RemoveKeyframeById("k2");
        Assert.Equal(0.95, AnimationEvaluator.EvaluateTrack(track, 873_456, AnimationValue.FromFloat(0.95)).FloatValue!.Value, 6);
    }

    [Fact]
    public void CompositionOrder_AppliesStaticThenKeyframeThenAudioModulation()
    {
        var clip = new Clip
        {
            Id = "c_comp",
            Name = "Modulated Animated Clip",
            Type = TrackType.Image,
            StartUs = 1_000_000,
            DurationUs = 4_000_000,
            Transform = new Transform2D
            {
                Scale = new ModulatedFloat
                {
                    Value = 0.5, // static base
                    Modulations =
                    [
                        new FloatModulation { Source = AudioModulationSource.AudioBass, Amount = 0.4, Min = 0.1, Max = 3.0 },
                        new FloatModulation { Source = AudioModulationSource.Beat, Amount = 0.2, Min = 0.1, Max = 3.0 }
                    ]
                }
            }
        };

        var ctxWithAudio = new AnimationEvaluationContext(
            GlobalTimeUs: 1_500_000, // ClipLocalUs = 500_000
            ClipStartUs: clip.StartUs,
            ClipDurationUs: clip.DurationUs,
            Bass: 0.5,      // +0.20
            BeatPulse: 1.0  // +0.20
        );

        // 1. Without keyframes: Static (0.5) + Bass (0.5*0.4=0.2) + Beat (1.0*0.2=0.2) = 0.9
        AnimationValue staticMod = AnimationEvaluator.EvaluateClipProperty(clip, "transform.scale", ctxWithAudio);
        Assert.Equal(0.9, staticMod.X!.Value, 6);
        Assert.Equal(0.9, staticMod.Y!.Value, 6);

        // 2. With keyframe track: Keyframe overrides static (1.0 -> 2.0, at 500ms = 1.5), then Audio Modulation adds +0.4 -> 1.9!
        clip.Animation = new ClipAnimation
        {
            Tracks =
            [
                new AnimationTrack
                {
                    PropertyId = "transform.scale",
                    ValueType = PropertyValueType.Vector2,
                    Keyframes =
                    [
                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromVector2(1.0, 1.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromVector2(2.0, 2.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                    ]
                }
            ]
        };

        AnimationValue silentAnim = AnimationEvaluator.EvaluateClipProperty(
            clip,
            "transform.scale",
            new AnimationEvaluationContext(1_500_000, clip.StartUs, clip.DurationUs));
        Assert.Equal(1.5, silentAnim.X!.Value, 6);

        AnimationValue fullComposed = AnimationEvaluator.EvaluateClipProperty(clip, "transform.scale", ctxWithAudio);
        Assert.Equal(1.9, fullComposed.X!.Value, 6);
        Assert.Equal(1.9, fullComposed.Y!.Value, 6);
    }

    [Fact]
    public void LiveNativeEngine_AnimatedTransformAppearanceAndEffects_HasDeterministicHashParityAndExportsCleanly()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "Assets"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "Cache"));

        string wavPath = Path.Combine(_tempDir, "Assets", "beat.wav");
        string pngPath = Path.Combine(_tempDir, "Assets", "red.png");
        WriteSyntheticBeatWav(wavPath, durationSeconds: 2, sampleRate: 48_000);
        WriteSolid1x1RedPng(pngPath);

        Project project = BuildFullAnimatedNativeProject();
        string projectJson = ProjectSerializer.Serialize(project);

        using var previewBridge = new NativeEngineBridge();
        using var exportParityBridge = new NativeEngineBridge();
        using var poolA = new PreviewFramePool();
        using var poolB = new PreviewFramePool();

        previewBridge.Initialize(WsEngineConfig.CreateDefault(WsAdapterMode.WarpSoftware));
        exportParityBridge.Initialize(WsEngineConfig.CreateDefault(WsAdapterMode.WarpSoftware));

        Assert.Equal(WsStatus.Ok, previewBridge.ApplyProjectSnapshot(1, projectJson, _tempDir));
        Assert.Equal(WsStatus.Ok, exportParityBridge.ApplyProjectSnapshot(1, projectJson, _tempDir));

        // Render T=0, T=500ms, T=1000ms, then scrub back to T=500ms
        byte[] hashT0 = RenderAndHash(previewBridge, poolA, 0, out WsFrameMetadata meta0, out bool vis0);
        byte[] hashT500 = RenderAndHash(previewBridge, poolA, 500_000, out WsFrameMetadata meta500, out bool vis500);
        byte[] hashT1000 = RenderAndHash(previewBridge, poolA, 1_000_000, out _, out bool vis1000);
        byte[] hashT500Scrubbed = RenderAndHash(previewBridge, poolA, 500_000, out _, out _);

        // Second independent engine instance renders the exact same v2 snapshot at T=500ms and T=1000ms
        byte[] hashT500SecondEngine = RenderAndHash(exportParityBridge, poolB, 500_000, out _, out _);
        byte[] hashT1000SecondEngine = RenderAndHash(exportParityBridge, poolB, 1_000_000, out _, out _);

        Assert.True(meta0.BackendUsed is (uint)WsBackendKind.Dx12Warp or (uint)WsBackendKind.Dx12Hardware);
        Assert.Equal(0u, meta500.Flags & (uint)WsFrameFlags.Placeholder);
        Assert.True(vis0 && vis500 && vis1000, "Animated native frames must render visible non-black pixels.");

        // Animation visibly transforms the frame across timestamps
        Assert.NotEqual(hashT0, hashT500);
        Assert.NotEqual(hashT500, hashT1000);

        // Bit-exact scrub parity & cross-session snapshot parity
        Assert.Equal(hashT500, hashT500Scrubbed);
        Assert.Equal(hashT500, hashT500SecondEngine);
        Assert.Equal(hashT1000, hashT1000SecondEngine);

        // When bundled FFmpeg 7.1.1 is present, run live Export through the exact same animated v2 snapshot
        string bundledFfmpeg = Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "ffmpeg.exe");
        string bundledFfprobe = Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg", "ffprobe.exe");
        if (File.Exists(bundledFfmpeg) && File.Exists(bundledFfprobe))
        {
            string outMp4 = Path.Combine(_tempDir, "animated-e2e-export.mp4");
            string exportPayload = JsonSerializer.Serialize(new
            {
                width = 320,
                height = 180,
                fps = 30,
                qualityMode = "Standard",
                audioBitrateKbps = 192,
                rangeMode = "WorkArea",
                encoder = "libx264",
                outputPath = outMp4
            });

            Assert.Equal(WsStatus.Ok, exportParityBridge.StartExport(exportPayload, out ExportJobSafeHandle job));
            WsExportProgress progress = default;
            using (job)
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(60);
                while (DateTime.UtcNow < deadline)
                {
                    Assert.Equal(WsStatus.Ok, exportParityBridge.PollExportProgress(job, out progress));
                    if (progress.State is (uint)WsExportState.Done
                        or (uint)WsExportState.Failed
                        or (uint)WsExportState.Cancelled)
                    {
                        break;
                    }

                    Thread.Sleep(40);
                }

                if (progress.State == (uint)WsExportState.Failed)
                {
                    exportParityBridge.GetExportError(job, out string errJson);
                    Assert.Fail($"Animated E2E export failed: {errJson}");
                }
            }

            Assert.Equal((uint)WsExportState.Done, progress.State);
            Assert.Equal(0, progress.ErrorCode);
            Assert.True(progress.TotalFrames >= 45);
            Assert.Equal(progress.TotalFrames, progress.FramesRendered);
            Assert.True(File.Exists(outMp4));

            IEngineBridge iface = exportParityBridge;
            Assert.Equal(WsStatus.Ok, iface.ProbeMedia(outMp4, "Video", out MediaProbeDto? probe));
            Assert.NotNull(probe);
            Assert.True(probe!.CategoryMatch);
            Assert.Equal(320, probe.Width);
            Assert.Equal(180, probe.Height);
        }
    }

    private static AnimationTrack MakeFloatTrack(
        double startValue,
        double endValue,
        InterpolationMode interp,
        EasingDefinition easing) => new()
    {
        PropertyId = "transform.rotation",
        ValueType = PropertyValueType.Float,
        Keyframes =
        [
            new Keyframe { TimeUs = 0, Value = AnimationValue.FromFloat(startValue), Interpolation = interp, Easing = easing },
            new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromFloat(endValue), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
        ]
    };

    private static Project BuildFullAnimatedNativeProject() => new()
    {
        SchemaVersion = Project.CurrentSchemaVersion,
        ProjectId = "anim-native-e2e-v2",
        Name = "Animated Native E2E",
        Canvas = CanvasSettings.Create(CanvasPreset.Landscape16x9, 30),
        WorkArea = new WorkArea { StartUs = 0, EndUs = 1_500_000 },
        PrimaryAudioAssetId = "asset_beat",
        Assets =
        [
            new MediaAsset
            {
                Id = "asset_beat",
                Type = MediaAssetType.Audio,
                DisplayName = "beat.wav",
                Path = @"Assets\beat.wav",
                PathMode = AssetPathMode.Relative,
                DurationUs = 2_000_000
            },
            new MediaAsset
            {
                Id = "asset_red",
                Type = MediaAssetType.Image,
                DisplayName = "red.png",
                Path = @"Assets\red.png",
                PathMode = AssetPathMode.Relative,
                Width = 1,
                Height = 1
            }
        ],
        Tracks =
        [
            new Track
            {
                Id = "t_flash",
                Name = "Animated BeatFlash",
                Type = TrackType.Effect,
                ZOrder = 40,
                Clips =
                [
                    new Clip
                    {
                        Id = "c_flash",
                        Name = "BeatFlash",
                        Type = TrackType.Effect,
                        StartUs = 0,
                        DurationUs = 2_000_000,
                        SourceOutUs = 2_000_000,
                        Effect = EffectPayload.CreateBeatFlash(),
                        Animation = new ClipAnimation
                        {
                            Tracks =
                            [
                                new AnimationTrack
                                {
                                    PropertyId = "effect.beatFlash.color",
                                    ValueType = PropertyValueType.Color,
                                    Keyframes =
                                    [
                                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromColor("#FF0000"), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromColor("#00FFFF"), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                    ]
                                },
                                new AnimationTrack
                                {
                                    PropertyId = "effect.beatFlash.intensity",
                                    ValueType = PropertyValueType.Float,
                                    Keyframes =
                                    [
                                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromFloat(0.15), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromFloat(0.65), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                    ]
                                }
                            ]
                        }
                    }
                ]
            },
            new Track
            {
                Id = "t_glow",
                Name = "Animated Glow",
                Type = TrackType.Effect,
                ZOrder = 30,
                Clips =
                [
                    new Clip
                    {
                        Id = "c_glow",
                        Name = "Glow",
                        Type = TrackType.Effect,
                        StartUs = 0,
                        DurationUs = 2_000_000,
                        SourceOutUs = 2_000_000,
                        Effect = EffectPayload.CreateGlow(),
                        Animation = new ClipAnimation
                        {
                            Tracks =
                            [
                                new AnimationTrack
                                {
                                    PropertyId = "effect.glow.intensity",
                                    ValueType = PropertyValueType.Float,
                                    Keyframes =
                                    [
                                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromFloat(0.1), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromFloat(1.8), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                    ]
                                },
                                new AnimationTrack
                                {
                                    PropertyId = "effect.glow.radius",
                                    ValueType = PropertyValueType.Float,
                                    Keyframes =
                                    [
                                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromFloat(2.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromFloat(12.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                    ]
                                }
                            ]
                        }
                    }
                ]
            },
            new Track
            {
                Id = "t_img",
                Name = "Animated Image",
                Type = TrackType.Image,
                ZOrder = 10,
                Clips =
                [
                    new Clip
                    {
                        Id = "c_img",
                        Name = "Hero Image",
                        Type = TrackType.Image,
                        AssetId = "asset_red",
                        StartUs = 0,
                        DurationUs = 2_000_000,
                        SourceOutUs = 2_000_000,
                        FitMode = FitMode.Contain,
                        Transform = new Transform2D(),
                        ImageFilter = new ImageFilterSettings(),
                        Animation = new ClipAnimation
                        {
                            Tracks =
                            [
                                new AnimationTrack
                                {
                                    PropertyId = "transform.position",
                                    ValueType = PropertyValueType.Vector2,
                                    Keyframes =
                                    [
                                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromVector2(0.35, 0.45), Interpolation = InterpolationMode.CubicBezier, Easing = EasingDefinition.EaseInOut },
                                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromVector2(0.65, 0.55), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                    ]
                                },
                                new AnimationTrack
                                {
                                    PropertyId = "transform.scale",
                                    ValueType = PropertyValueType.Vector2,
                                    Keyframes =
                                    [
                                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromVector2(0.6, 0.6), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromVector2(0.95, 0.5), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                    ]
                                },
                                new AnimationTrack
                                {
                                    PropertyId = "transform.rotation",
                                    ValueType = PropertyValueType.Float,
                                    Keyframes =
                                    [
                                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromFloat(0.0), Interpolation = InterpolationMode.CubicBezier, Easing = EasingDefinition.EaseOut },
                                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromFloat(45.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                    ]
                                },
                                new AnimationTrack
                                {
                                    PropertyId = "transform.skew",
                                    ValueType = PropertyValueType.Vector2,
                                    Keyframes =
                                    [
                                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromVector2(0.0, 0.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromVector2(15.0, -8.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                    ]
                                },
                                new AnimationTrack
                                {
                                    PropertyId = "appearance.hue",
                                    ValueType = PropertyValueType.Float,
                                    Keyframes =
                                    [
                                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromFloat(0.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromFloat(120.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                    ]
                                },
                                new AnimationTrack
                                {
                                    PropertyId = "appearance.tintColor",
                                    ValueType = PropertyValueType.Color,
                                    Keyframes =
                                    [
                                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromColor("#0000FF00"), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromColor("#0000FF88"), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                    ]
                                },
                                new AnimationTrack
                                {
                                    PropertyId = "appearance.blur",
                                    ValueType = PropertyValueType.Float,
                                    Keyframes =
                                    [
                                        new Keyframe { TimeUs = 0, Value = AnimationValue.FromFloat(0.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                                        new Keyframe { TimeUs = 1_000_000, Value = AnimationValue.FromFloat(6.0), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                    ]
                                }
                            ]
                        }
                    }
                ]
            },
            new Track
            {
                Id = "t_audio",
                Name = "Audio",
                Type = TrackType.Audio,
                ZOrder = 0,
                Clips =
                [
                    new Clip
                    {
                        Id = "c_audio",
                        Name = "beat.wav",
                        Type = TrackType.Audio,
                        AssetId = "asset_beat",
                        StartUs = 0,
                        DurationUs = 2_000_000,
                        SourceOutUs = 2_000_000,
                        Volume = 1.0
                    }
                ]
            }
        ]
    };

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
                if (pixels[i] > 25 || pixels[i + 1] > 25 || pixels[i + 2] > 25)
                {
                    visible = true;
                    break;
                }
            }
        }));

        hasVisiblePixels = visible;
        return hash!;
    }

    private static void WriteSyntheticBeatWav(string path, int durationSeconds, int sampleRate)
    {
        int totalFrames = durationSeconds * sampleRate;
        int dataSize = totalFrames * 4;
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataSize);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)2);
        bw.Write(sampleRate);
        bw.Write(sampleRate * 4);
        bw.Write((short)4);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataSize);

        for (int i = 0; i < totalFrames; i++)
        {
            double t = i / (double)sampleRate;
            short sample = (short)(Math.Sin(2.0 * Math.PI * 90.0 * t) * 18000.0);
            bw.Write(sample);
            bw.Write(sample);
        }
    }

    private static void WriteSolid1x1RedPng(string path)
    {
        // Valid 1x1 opaque RGB(255, 0, 0) PNG
        byte[] png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC");
        File.WriteAllBytes(path, png);
    }
}
