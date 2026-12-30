using WaveStudio.Core.Common;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;
using Xunit;

namespace WaveStudio.Tests.Core;

public sealed class ProjectSerializationTests
{
    [Fact]
    public void ProjectJsonV1_RoundTripsAll7TrackTypesAndDefaults()
    {
        var project = new Project
        {
            SchemaVersion = Project.CurrentSchemaVersion,
            ProjectId = "8f2b9d1e-4b3a-4c11-9e12-5a7f8c2d1001",
            Name = "Midnight Echo Visualizer",
            CreatedAtUtc = DateTimeOffset.Parse("2026-12-26T08:00:00Z"),
            UpdatedAtUtc = DateTimeOffset.Parse("2026-12-26T08:45:12Z"),
            Canvas = CanvasSettings.Create(CanvasPreset.Landscape16x9, 60),
            WorkArea = new WorkArea { StartUs = 0, EndUs = 208_000_000 },
            PrimaryAudioAssetId = "asset_audio_01",
            Assets =
            [
                new MediaAsset
                {
                    Id = "asset_audio_01",
                    Type = MediaAssetType.Audio,
                    DisplayName = "midnight-echo.mp3",
                    Path = @"D:\Music\midnight-echo.mp3",
                    PathMode = AssetPathMode.Absolute,
                    DurationUs = 208_000_000,
                    FileSizeBytes = 8_412_904
                },
                new MediaAsset
                {
                    Id = "asset_img_01",
                    Type = MediaAssetType.Image,
                    DisplayName = "cover.png",
                    Path = @"Assets\cover.png",
                    PathMode = AssetPathMode.Relative,
                    Width = 1920,
                    Height = 1080,
                    FileSizeBytes = 1_200_000
                },
                new MediaAsset
                {
                    Id = "asset_gif_01",
                    Type = MediaAssetType.Gif,
                    DisplayName = "spark.gif",
                    Path = @"Assets\spark.gif",
                    PathMode = AssetPathMode.Relative,
                    DurationUs = 3_000_000,
                    Width = 512,
                    Height = 512,
                    FileSizeBytes = 420_000
                },
                new MediaAsset
                {
                    Id = "asset_video_01",
                    Type = MediaAssetType.Video,
                    DisplayName = "neon-rain-loop.mp4",
                    Path = @"Assets\neon-rain-loop.mp4",
                    PathMode = AssetPathMode.Relative,
                    DurationUs = 15_000_000,
                    Width = 1920,
                    Height = 1080,
                    FileSizeBytes = 42_110_220
                }
            ],
            Tracks =
            [
                new Track
                {
                    Id = "track_text_01",
                    Name = "Title & Artist",
                    Type = TrackType.Text,
                    ZOrder = 60,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "clip_text_01",
                            Name = "Track Title",
                            Type = TrackType.Text,
                            StartUs = 0,
                            DurationUs = 208_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 208_000_000,
                            TimingBehavior = TimingBehavior.FullTrack,
                            EndBehavior = EndBehavior.HoldLastFrame,
                            Transform = new Transform2D
                            {
                                X = ModulatedFloat.From(0.5),
                                Y = ModulatedFloat.From(0.84),
                                Scale = ModulatedFloat.From(1.0),
                                Opacity = ModulatedFloat.From(1.0)
                            },
                            Text = new TextPayload
                            {
                                Content = "MIDNIGHT ECHO\nArtist Name",
                                FontFamily = "Segoe UI",
                                FontSize = 42,
                                FontWeight = TextFontWeight.SemiBold,
                                Alignment = TextAlignment.Center,
                                Color = "#FFFFFF"
                            }
                        }
                    ]
                },
                new Track
                {
                    Id = "track_fx_02",
                    Name = "Beat Flash",
                    Type = TrackType.Effect,
                    ZOrder = 50,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "clip_fx_flash",
                            Name = "Drop Flash",
                            Type = TrackType.Effect,
                            StartUs = 30_000_000,
                            DurationUs = 60_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 60_000_000,
                            TimingBehavior = TimingBehavior.FixedDuration,
                            EndBehavior = EndBehavior.StopHide,
                            Effect = EffectPayload.CreateBeatFlash(
                                new EffectTargeting
                                {
                                    Mode = EffectTargetMode.SpecificTrack,
                                    TargetTrackIds = ["track_viz_01"]
                                })
                        }
                    ]
                },
                new Track
                {
                    Id = "track_fx_01",
                    Name = "Main Effects",
                    Type = TrackType.Effect,
                    ZOrder = 40,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "clip_fx_bass",
                            Name = "Bass Pulse",
                            Type = TrackType.Effect,
                            StartUs = 0,
                            DurationUs = 208_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 208_000_000,
                            TimingBehavior = TimingBehavior.FullTrack,
                            EndBehavior = EndBehavior.HoldLastFrame,
                            Effect = EffectPayload.CreateBassPulse()
                        }
                    ]
                },
                new Track
                {
                    Id = "track_viz_01",
                    Name = "Circle Visualizer",
                    Type = TrackType.Visualizer,
                    ZOrder = 30,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "clip_viz_01",
                            Name = "Center Circle",
                            Type = TrackType.Visualizer,
                            StartUs = 0,
                            DurationUs = 208_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 208_000_000,
                            TimingBehavior = TimingBehavior.FullTrack,
                            EndBehavior = EndBehavior.HoldLastFrame,
                            Transform = new Transform2D
                            {
                                X = ModulatedFloat.From(0.5),
                                Y = ModulatedFloat.From(0.48),
                                Scale = ModulatedFloat.From(1.0),
                                Opacity = ModulatedFloat.From(1.0)
                            },
                            Visualizer = new VisualizerPayload
                            {
                                Style = VisualizerStyle.Circle,
                                PrimaryColor = "#FFFFFF",
                                SecondaryColor = "#3B82F6",
                                Size = 0.42,
                                BarCount = 64,
                                BarThickness = 4.0,
                                BarGap = 2.0,
                                CornerRadius = 2.0,
                                Mirrored = false,
                                AudioSource = "ProjectAudio",
                                FrequencyBand = FrequencyBand.FullSpectrum,
                                FrequencyMinHz = 30,
                                FrequencyMaxHz = 12000,
                                Sensitivity = ModulatedFloat.From(1.1),
                                Smoothing = 0.45,
                                Intensity = ModulatedFloat.From(1.0)
                            }
                        }
                    ]
                },
                new Track
                {
                    Id = "track_gif_01",
                    Name = "Spark Overlay",
                    Type = TrackType.Gif,
                    ZOrder = 20,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "clip_gif_01",
                            Name = "Spark",
                            Type = TrackType.Gif,
                            AssetId = "asset_gif_01",
                            StartUs = 5_000_000,
                            DurationUs = 25_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 3_000_000,
                            TimingBehavior = TimingBehavior.FixedDuration,
                            EndBehavior = EndBehavior.Loop,
                            FitMode = FitMode.Contain,
                            PlaybackSpeed = 1.25,
                            Transform = new Transform2D()
                        }
                    ]
                },
                new Track
                {
                    Id = "track_img_01",
                    Name = "Cover Art",
                    Type = TrackType.Image,
                    ZOrder = 15,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "clip_img_01",
                            Name = "Cover",
                            Type = TrackType.Image,
                            AssetId = "asset_img_01",
                            StartUs = 0,
                            DurationUs = 208_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 208_000_000,
                            TimingBehavior = TimingBehavior.FullTrack,
                            EndBehavior = EndBehavior.HoldLastFrame,
                            FitMode = FitMode.Cover,
                            Crop = new CropRect { Top = 0.05, Right = 0.0, Bottom = 0.05, Left = 0.0 },
                            Transform = new Transform2D()
                        }
                    ]
                },
                new Track
                {
                    Id = "track_video_01",
                    Name = "Background Video",
                    Type = TrackType.Video,
                    ZOrder = 10,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "clip_vid_01",
                            Name = "Neon Rain",
                            Type = TrackType.Video,
                            AssetId = "asset_video_01",
                            StartUs = 0,
                            DurationUs = 208_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 15_000_000,
                            TimingBehavior = TimingBehavior.FullTrack,
                            EndBehavior = EndBehavior.Loop,
                            FitMode = FitMode.Cover,
                            Crop = new CropRect(),
                            PlaybackSpeed = 1.0,
                            VideoAudio = new VideoAudioSettings(),
                            Transform = new Transform2D()
                        }
                    ]
                },
                new Track
                {
                    Id = "track_audio_01",
                    Name = "Project Audio",
                    Type = TrackType.Audio,
                    ZOrder = 0,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "clip_audio_01",
                            Name = "midnight-echo.mp3",
                            Type = TrackType.Audio,
                            AssetId = "asset_audio_01",
                            StartUs = 0,
                            DurationUs = 208_000_000,
                            SourceInUs = 0,
                            SourceOutUs = 208_000_000,
                            TimingBehavior = TimingBehavior.FullTrack,
                            EndBehavior = EndBehavior.StopHide,
                            Volume = 1.0
                        }
                    ]
                }
            ]
        };

        string json = ProjectSerializer.Serialize(project);

        Assert.Contains($"\"schemaVersion\": {Project.CurrentSchemaVersion}", json);
        Assert.Contains("\"aspectPreset\": \"Landscape16x9\"", json);
        Assert.Contains("\"timingBehavior\": \"FullTrack\"", json);
        Assert.Contains("\"endBehavior\": \"Loop\"", json);
        Assert.Contains("\"modulations\": []", json);
        Assert.Contains("\"keyframes\": []", json);

        Result<Project> result = ProjectSerializer.Deserialize(json);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error!.Message : string.Empty);

        Project roundTripped = result.Value;
        Assert.Equal(Project.CurrentSchemaVersion, roundTripped.SchemaVersion);
        Assert.Equal(project.ProjectId, roundTripped.ProjectId);
        Assert.Equal(7, roundTripped.Tracks.Select(t => t.Type).Distinct().Count());
        Assert.Equal(208_000_000, roundTripped.WorkArea.EndUs);

        Clip videoClip = roundTripped.Tracks.Single(t => t.Type == TrackType.Video).Clips[0];
        Assert.Equal(TimingBehavior.FullTrack, videoClip.TimingBehavior);
        Assert.Equal(EndBehavior.Loop, videoClip.EndBehavior);
        Assert.NotNull(videoClip.VideoAudio);
        Assert.False(videoClip.VideoAudio!.Enabled);
        Assert.Equal(1.0, videoClip.VideoAudio.Volume);
        Assert.False(videoClip.VideoAudio.IncludeInAnalysisMix);

        Clip bassPulse = roundTripped.Tracks.Single(t => t.Id == "track_fx_01").Clips[0];
        Assert.NotNull(bassPulse.Effect);
        Assert.Equal(EffectKind.BassPulse, bassPulse.Effect!.Kind);
        Assert.Equal(EffectTargetMode.AllBelow, bassPulse.Effect.Targeting.Mode);
        Assert.Equal(1.0, bassPulse.Effect.MinScale!.Value);
        Assert.Equal(1.08, bassPulse.Effect.MaxScale!.Value);

        Clip beatFlash = roundTripped.Tracks.Single(t => t.Id == "track_fx_02").Clips[0];
        Assert.NotNull(beatFlash.Effect);
        Assert.Equal(EffectKind.BeatFlash, beatFlash.Effect!.Kind);
        Assert.Equal(EffectTargetMode.SpecificTrack, beatFlash.Effect.Targeting.Mode);
        Assert.Equal(["track_viz_01"], beatFlash.Effect.Targeting.TargetTrackIds);
        Assert.Equal(EffectBlendMode.Add, beatFlash.Effect.BlendMode);

        Clip textClip = roundTripped.Tracks.Single(t => t.Type == TrackType.Text).Clips[0];
        Assert.Equal(0.5, textClip.Transform!.X.Value);
        Assert.Equal(0.84, textClip.Transform.Y.Value);
        Assert.Equal("MIDNIGHT ECHO\nArtist Name", textClip.Text!.Content);
    }

    [Fact]
    public void CanvasPresetSwitch_PreservesNormalizedLayoutWithoutResettingLayers()
    {
        var project = Project.CreateDefault("Aspect Test", CanvasPreset.Landscape16x9, 60);
        var imageClip = new Clip
        {
            Id = "clip_bg",
            Name = "BG",
            Type = TrackType.Image,
            FitMode = FitMode.Cover,
            Crop = new CropRect { Top = 0.1, Right = 0.05, Bottom = 0.1, Left = 0.05 },
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.35),
                Scale = ModulatedFloat.From(1.15),
                Opacity = ModulatedFloat.From(0.9)
            }
        };
        project.Tracks.Single(t => t.Type == TrackType.Image).Clips.Add(imageClip);

        project.SwitchCanvasPreset(CanvasPreset.Portrait9x16);
        Assert.Equal(CanvasPreset.Portrait9x16, project.Canvas.AspectPreset);
        Assert.Equal(1080, project.Canvas.Width);
        Assert.Equal(1920, project.Canvas.Height);
        Assert.Equal(1.0, project.Canvas.ShortEdgeScale);

        project.SwitchCanvasPreset(CanvasPreset.Square1x1);
        Assert.Equal(CanvasPreset.Square1x1, project.Canvas.AspectPreset);
        Assert.Equal(1080, project.Canvas.Width);
        Assert.Equal(1080, project.Canvas.Height);

        Assert.Equal(FitMode.Cover, imageClip.FitMode);
        Assert.Equal(0.5, imageClip.Transform.X.Value);
        Assert.Equal(0.35, imageClip.Transform.Y.Value);
        Assert.Equal(1.15, imageClip.Transform.Scale.Value);
        Assert.Equal(0.9, imageClip.Transform.Opacity.Value);
        Assert.Equal(0.1, imageClip.Crop.Top);
        Assert.Equal(0.05, imageClip.Crop.Left);
    }

    [Fact]
    public void AssetPathResolver_ResolvesRelativeAndAbsoluteAndChecksExistence()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "wavestudio-core-test-" + Guid.NewGuid().ToString("N"));
        string assetsDir = Path.Combine(tempRoot, "Assets");
        string externalDir = Path.Combine(tempRoot, "External");
        Directory.CreateDirectory(assetsDir);
        Directory.CreateDirectory(externalDir);

        try
        {
            string relFile = Path.Combine(assetsDir, "bg.png");
            string absFile = Path.Combine(externalDir, "song.mp3");
            File.WriteAllText(relFile, "png");
            File.WriteAllText(absFile, "mp3");

            var relAsset = new MediaAsset
            {
                Id = "a1",
                Type = MediaAssetType.Image,
                DisplayName = "bg.png",
                Path = @"Assets\bg.png",
                PathMode = AssetPathMode.Relative
            };
            var absAsset = new MediaAsset
            {
                Id = "a2",
                Type = MediaAssetType.Audio,
                DisplayName = "song.mp3",
                Path = absFile,
                PathMode = AssetPathMode.Absolute
            };
            var missingAsset = new MediaAsset
            {
                Id = "a3",
                Type = MediaAssetType.Video,
                DisplayName = "missing.mp4",
                Path = @"Assets\missing.mp4",
                PathMode = AssetPathMode.Relative
            };

            Assert.Equal(Path.GetFullPath(relFile), AssetPathResolver.Resolve(relAsset, tempRoot));
            Assert.Equal(absFile, AssetPathResolver.Resolve(absAsset, tempRoot));
            Assert.True(AssetPathResolver.Exists(relAsset, tempRoot));
            Assert.True(AssetPathResolver.Exists(absAsset, tempRoot));
            Assert.False(AssetPathResolver.Exists(missingAsset, tempRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void TimeUs_FrameAndTimecodeConversionsAreDeterministic()
    {
        Assert.Equal(0L, TimeUs.FrameToUs(0, 60));
        Assert.Equal(1_000_000L, TimeUs.FrameToUs(60, 60));
        Assert.Equal(500_000L, TimeUs.FrameToUs(15, 30));
        Assert.Equal(30L, TimeUs.UsToFrame(500_000L, 60));
        Assert.Equal("01:12.450", TimeUs.Format(72_450_000L));
        Assert.Equal("01:02:03.005", TimeUs.Format(3_723_005_000L));
    }

    [Fact]
    public void ComputeEntireProjectDurationUs_IgnoresDisabledClipsAndHiddenOrMutedAudioTracks()
    {
        var project = Project.CreateDefault("Duration Test", CanvasPreset.Landscape16x9, 60);
        project.WorkArea.EndUs = 10_000_000;

        project.Tracks.Single(t => t.Type == TrackType.Audio).Clips.Add(new Clip
        {
            Id = "c_audio",
            Type = TrackType.Audio,
            StartUs = 0,
            DurationUs = 120_000_000,
            Enabled = true
        });
        project.Tracks.Single(t => t.Type == TrackType.Visualizer).Clips.Add(new Clip
        {
            Id = "c_outro",
            Type = TrackType.Visualizer,
            StartUs = 120_000_000,
            DurationUs = 15_000_000,
            Enabled = true
        });
        project.Tracks.Single(t => t.Type == TrackType.Image).Clips.Add(new Clip
        {
            Id = "c_disabled",
            Type = TrackType.Image,
            StartUs = 0,
            DurationUs = 500_000_000,
            Enabled = false
        });

        Assert.Equal(135_000_000, project.ComputeEntireProjectDurationUs());
    }
}
