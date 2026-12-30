using System.Text.Json;
using System.Text.Json.Nodes;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Common;
using WaveStudio.Core.Migrations;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;
using Xunit;

namespace WaveStudio.Tests.Animation;

public sealed class AnimationDomainAndSerializationTests
{
    [Fact]
    public void KeyframeTrack_EnforcesIntegerTimeUsIdentityDuplicatePreventionAndAscendingOrder()
    {
        var track = new AnimationTrack
        {
            PropertyId = "transform.rotation",
            ValueType = PropertyValueType.Float
        };

        // Insert out-of-order and negative time (must clamp to 0)
        Keyframe kLate = track.UpsertKeyframe(2_000_000, AnimationValue.FromFloat(90.0), InterpolationMode.Linear);
        Keyframe kNeg = track.UpsertKeyframe(-500_000, AnimationValue.FromFloat(0.0), InterpolationMode.CubicBezier, EasingDefinition.EaseIn);
        Keyframe kMid = track.UpsertKeyframe(1_000_000, AnimationValue.FromFloat(45.0), InterpolationMode.CubicBezier, EasingDefinition.EaseOut);

        Assert.Equal(0L, kNeg.TimeUs);
        Assert.False(string.IsNullOrWhiteSpace(kNeg.Id));
        Assert.Equal(3, track.Keyframes.Count);
        Assert.Equal([0L, 1_000_000L, 2_000_000L], track.Keyframes.Select(k => k.TimeUs).ToArray());

        // Duplicate prevention at exact same (PropertyId, TimeUs): updates in place without adding a 4th key
        string originalMidId = kMid.Id;
        Keyframe kMidUpdated = track.UpsertKeyframe(1_000_000, AnimationValue.FromFloat(60.0), InterpolationMode.Hold);

        Assert.Equal(3, track.Keyframes.Count);
        Assert.Same(kMid, kMidUpdated);
        Assert.Equal(originalMidId, kMidUpdated.Id);
        Assert.Equal(60.0, kMidUpdated.Value.FloatValue);
        Assert.Equal(InterpolationMode.Hold, kMidUpdated.Interpolation);
        Assert.Equal(EasingPreset.Hold, kMidUpdated.Easing.Preset);
        Assert.Equal([0L, 1_000_000L, 2_000_000L], track.Keyframes.Select(k => k.TimeUs).ToArray());

        // Navigation helpers use integer microsecond comparisons
        Assert.Equal(kNeg.Id, track.FindPrevious(1_000_000)?.Id);
        Assert.Equal(kLate.Id, track.FindNext(1_000_000)?.Id);
        Assert.Null(track.FindPrevious(0));
        Assert.Null(track.FindNext(2_000_000));
    }

    [Fact]
    public void PropertyRegistry_HasExact37PropertiesWithValidTypesRangesAndClipEligibility()
    {
        Assert.Equal(37, PropertyRegistry.All.Count);
        Assert.Equal(37, PropertyRegistry.All.Select(d => d.PropertyId).Distinct(StringComparer.Ordinal).Count());

        foreach (PropertyDefinition def in PropertyRegistry.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(def.PropertyId));
            Assert.False(string.IsNullOrWhiteSpace(def.DisplayName));
            Assert.True(def.Min <= def.Max, $"Range invalid on {def.PropertyId}");
            Assert.True(def.Step > 0, $"Step invalid on {def.PropertyId}");
            Assert.Equal(def.ValueType, def.DefaultValue.Type);
            Assert.NotEmpty(def.AllowedInterpolations);

            if (def.ValueType is PropertyValueType.Bool or PropertyValueType.Enum)
            {
                Assert.Single(def.AllowedInterpolations);
                Assert.Equal(InterpolationMode.Hold, def.AllowedInterpolations[0]);
            }
            else
            {
                Assert.Contains(InterpolationMode.Linear, def.AllowedInterpolations);
                Assert.Contains(InterpolationMode.CubicBezier, def.AllowedInterpolations);
                Assert.Contains(InterpolationMode.Hold, def.AllowedInterpolations);
            }
        }

        // Audio clips expose ZERO unsupported properties
        var audioClip = new Clip { Id = "c_audio", Type = TrackType.Audio };
        Assert.Empty(PropertyRegistry.GetSupportedProperties(audioClip));

        // Image / Gif / Video clips: 6 Transform + 7 Media Appearance = 13 properties
        foreach (TrackType mediaType in new[] { TrackType.Image, TrackType.Gif, TrackType.Video })
        {
            var mediaClip = new Clip { Id = "c_media", Type = mediaType };
            IReadOnlyList<PropertyDefinition> props = PropertyRegistry.GetSupportedProperties(mediaClip);
            Assert.Equal(13, props.Count);
            Assert.Equal(6, props.Count(p => p.Category == PropertyCategory.Transform));
            Assert.Equal(7, props.Count(p => p.Category == PropertyCategory.Appearance));
            Assert.DoesNotContain(props, p => p.Category == PropertyCategory.Effects);
            Assert.DoesNotContain(props, p => p.PropertyId.StartsWith("text.", StringComparison.Ordinal));
            Assert.DoesNotContain(props, p => p.PropertyId.StartsWith("visualizer.", StringComparison.Ordinal));
        }

        // Text clips: 6 Transform + 6 Text Appearance = 12 properties
        var textClip = new Clip { Id = "c_text", Type = TrackType.Text, Text = new TextPayload() };
        IReadOnlyList<PropertyDefinition> textProps = PropertyRegistry.GetSupportedProperties(textClip);
        Assert.Equal(12, textProps.Count);
        Assert.Equal(6, textProps.Count(p => p.Category == PropertyCategory.Transform));
        Assert.Equal(6, textProps.Count(p => p.PropertyId.StartsWith("text.", StringComparison.Ordinal)));
        Assert.DoesNotContain(textProps, p => p.PropertyId.StartsWith("appearance.", StringComparison.Ordinal));

        // Visualizer clips: 6 Transform + 6 Visualizer Appearance = 12 properties
        var vizClip = new Clip { Id = "c_viz", Type = TrackType.Visualizer, Visualizer = new VisualizerPayload() };
        IReadOnlyList<PropertyDefinition> vizProps = PropertyRegistry.GetSupportedProperties(vizClip);
        Assert.Equal(12, vizProps.Count);
        Assert.Equal(6, vizProps.Count(p => p.Category == PropertyCategory.Transform));
        Assert.Equal(6, vizProps.Count(p => p.PropertyId.StartsWith("visualizer.", StringComparison.Ordinal)));

        // Effect clips expose ONLY properties matching their exact EffectKind
        var bassClip = new Clip { Id = "c_bass", Type = TrackType.Effect, Effect = EffectPayload.CreateBassPulse() };
        IReadOnlyList<PropertyDefinition> bassProps = PropertyRegistry.GetSupportedProperties(bassClip);
        Assert.Equal(4, bassProps.Count);
        Assert.All(bassProps, p => Assert.StartsWith("effect.bassPulse.", p.PropertyId));

        var flashClip = new Clip { Id = "c_flash", Type = TrackType.Effect, Effect = EffectPayload.CreateBeatFlash() };
        IReadOnlyList<PropertyDefinition> flashProps = PropertyRegistry.GetSupportedProperties(flashClip);
        Assert.Equal(3, flashProps.Count);
        Assert.All(flashProps, p => Assert.StartsWith("effect.beatFlash.", p.PropertyId));

        var glowClip = new Clip { Id = "c_glow", Type = TrackType.Effect, Effect = EffectPayload.CreateGlow() };
        IReadOnlyList<PropertyDefinition> glowProps = PropertyRegistry.GetSupportedProperties(glowClip);
        Assert.Equal(3, glowProps.Count);
        Assert.All(glowProps, p => Assert.StartsWith("effect.glow.", p.PropertyId));

        var vignetteClip = new Clip { Id = "c_vig", Type = TrackType.Effect, Effect = EffectPayload.CreateVignette() };
        IReadOnlyList<PropertyDefinition> vigProps = PropertyRegistry.GetSupportedProperties(vignetteClip);
        Assert.Equal(2, vigProps.Count);
        Assert.All(vigProps, p => Assert.StartsWith("effect.vignette.", p.PropertyId));
    }

    [Fact]
    public void Validation_ClampsBezierHandlesAndForcesDiscretePropertiesToHold()
    {
        // EasingDefinition clamps X1/X2 to [0, 1], Y1/Y2 to [-2, 3], and sanitizes non-finite inputs
        EasingDefinition clamped = EasingDefinition.Custom(-0.5, -5.0, 2.5, 9.9);
        Assert.Equal(0.0, clamped.X1);
        Assert.Equal(-2.0, clamped.Y1);
        Assert.Equal(1.0, clamped.X2);
        Assert.Equal(3.0, clamped.Y2);

        EasingDefinition nonFinite = EasingDefinition.Custom(double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.NaN);
        Assert.Equal(0.0, nonFinite.X1);
        Assert.Equal(0.0, nonFinite.Y1);
        Assert.Equal(1.0, nonFinite.X2);
        Assert.Equal(1.0, nonFinite.Y2);

        // Numeric and color clamping via PropertyRegistry.ClampValue
        Assert.True(PropertyRegistry.TryGet("transform.opacity", out PropertyDefinition opacityDef));
        Assert.Equal(0.0, PropertyRegistry.ClampValue(opacityDef, AnimationValue.FromFloat(-2.0)).FloatValue);
        Assert.Equal(1.0, PropertyRegistry.ClampValue(opacityDef, AnimationValue.FromFloat(4.5)).FloatValue);

        Assert.True(PropertyRegistry.TryGet("transform.scale", out PropertyDefinition scaleDef));
        AnimationValue clampedScale = PropertyRegistry.ClampValue(scaleDef, AnimationValue.FromVector2(0.001, 99.0));
        Assert.Equal(0.05, clampedScale.X);
        Assert.Equal(5.0, clampedScale.Y);

        // Bool property forced to Hold even when CubicBezier requested
        Assert.True(PropertyRegistry.TryGet("appearance.circularMask", out PropertyDefinition boolDef));
        Keyframe validatedBool = PropertyRegistry.ValidateKeyframe(boolDef, new Keyframe
        {
            TimeUs = -100,
            Value = AnimationValue.FromBool(true),
            Interpolation = InterpolationMode.CubicBezier,
            Easing = EasingDefinition.EaseInOut
        });
        Assert.Equal(0L, validatedBool.TimeUs);
        Assert.Equal(InterpolationMode.Hold, validatedBool.Interpolation);
        Assert.Equal(EasingPreset.Hold, validatedBool.Easing.Preset);

        // Enum property forced to Hold + invalid enum falls back to default
        Assert.True(PropertyRegistry.TryGet("effect.beatFlash.blendMode", out PropertyDefinition enumDef));
        Keyframe validatedEnum = PropertyRegistry.ValidateKeyframe(enumDef, new Keyframe
        {
            TimeUs = 500_000,
            Value = AnimationValue.FromEnum("InvalidMode"),
            Interpolation = InterpolationMode.Linear,
            Easing = EasingDefinition.Linear
        });
        Assert.Equal(InterpolationMode.Hold, validatedEnum.Interpolation);
        Assert.Equal(EasingPreset.Hold, validatedEnum.Easing.Preset);
        Assert.Equal(nameof(EffectBlendMode.Add), validatedEnum.Value.EnumValue);

        // Track-level upsert also forces Hold for Bool and Enum tracks
        var boolTrack = new AnimationTrack { PropertyId = boolDef.PropertyId, ValueType = PropertyValueType.Bool };
        Keyframe bk = boolTrack.UpsertKeyframe(250_000, AnimationValue.FromBool(true), InterpolationMode.CubicBezier, EasingDefinition.EaseOut);
        Assert.Equal(InterpolationMode.Hold, bk.Interpolation);
        Assert.Equal(EasingPreset.Hold, bk.Easing.Preset);
    }

    [Fact]
    public void ProjectV2_DeterministicSerializationRoundTripIsByteIdentical()
    {
        Project project = Project.CreateDefault("Determinism V2", CanvasPreset.Landscape16x9, 60);
        project.ProjectId = "v2-determinism-id";
        project.CreatedAtUtc = DateTimeOffset.Parse("2026-12-30T00:00:00Z");
        project.UpdatedAtUtc = DateTimeOffset.Parse("2026-12-30T00:00:00Z");

        var imgClip = new Clip
        {
            Id = "clip_v2_img",
            Name = "Hero Cover",
            Type = TrackType.Image,
            StartUs = 0,
            DurationUs = 10_000_000,
            Transform = new Transform2D(),
            ImageFilter = new ImageFilterSettings(),
            Animation = new ClipAnimation
            {
                Tracks =
                [
                    new AnimationTrack
                    {
                        Id = "trk_pos",
                        PropertyId = "transform.position",
                        ValueType = PropertyValueType.Vector2,
                        ExtrapolationBefore = ExtrapolationMode.Hold,
                        ExtrapolationAfter = ExtrapolationMode.PingPong,
                        Keyframes =
                        [
                            new Keyframe
                            {
                                Id = "kf_pos_0",
                                TimeUs = 0,
                                Value = AnimationValue.FromVector2(0.25, 0.75),
                                Interpolation = InterpolationMode.CubicBezier,
                                Easing = EasingDefinition.Custom(0.15, 0.0, 0.35, 1.4)
                            },
                            new Keyframe
                            {
                                Id = "kf_pos_1",
                                TimeUs = 1_500_000,
                                Value = AnimationValue.FromVector2(0.75, 0.25),
                                Interpolation = InterpolationMode.Linear,
                                Easing = EasingDefinition.Linear
                            }
                        ]
                    },
                    new AnimationTrack
                    {
                        Id = "trk_tint",
                        PropertyId = "appearance.tintColor",
                        ValueType = PropertyValueType.Color,
                        ExtrapolationBefore = ExtrapolationMode.Hold,
                        ExtrapolationAfter = ExtrapolationMode.Loop,
                        Keyframes =
                        [
                            new Keyframe
                            {
                                Id = "kf_tint_0",
                                TimeUs = 0,
                                Value = AnimationValue.FromColor("#FFFFFF00"),
                                Interpolation = InterpolationMode.Linear,
                                Easing = EasingDefinition.Linear
                            },
                            new Keyframe
                            {
                                Id = "kf_tint_1",
                                TimeUs = 2_000_000,
                                Value = AnimationValue.FromColor("#FF00AA80"),
                                Interpolation = InterpolationMode.Linear,
                                Easing = EasingDefinition.Linear
                            }
                        ]
                    },
                    new AnimationTrack
                    {
                        Id = "trk_mask",
                        PropertyId = "appearance.circularMask",
                        ValueType = PropertyValueType.Bool,
                        Keyframes =
                        [
                            new Keyframe
                            {
                                Id = "kf_mask_0",
                                TimeUs = 0,
                                Value = AnimationValue.FromBool(false),
                                Interpolation = InterpolationMode.Hold,
                                Easing = EasingDefinition.Hold
                            },
                            new Keyframe
                            {
                                Id = "kf_mask_1",
                                TimeUs = 1_000_000,
                                Value = AnimationValue.FromBool(true),
                                Interpolation = InterpolationMode.Hold,
                                Easing = EasingDefinition.Hold
                            }
                        ]
                    }
                ]
            }
        };
        project.Tracks.Single(t => t.Type == TrackType.Image).Clips.Add(imgClip);

        string json1 = ProjectSerializer.Serialize(project);
        Result<Project> deserialized = ProjectSerializer.Deserialize(json1);
        Assert.True(deserialized.IsSuccess, deserialized.IsFailure ? deserialized.Error!.Message : string.Empty);

        string json2 = ProjectSerializer.Serialize(deserialized.Value);
        Assert.Equal(json1, json2);

        Clip roundClip = deserialized.Value.Tracks.Single(t => t.Type == TrackType.Image).Clips[0];
        Assert.NotNull(roundClip.Animation);
        Assert.Equal(3, roundClip.Animation!.Tracks.Count);
        Assert.Equal(ExtrapolationMode.PingPong, roundClip.Animation.GetTrack("transform.position")!.ExtrapolationAfter);
        Assert.Equal(1.4, roundClip.Animation.GetTrack("transform.position")!.Keyframes[0].Easing.Y2);
        Assert.Equal("#FF00AA80", roundClip.Animation.GetTrack("appearance.tintColor")!.Keyframes[1].Value.ColorHex);
        Assert.Equal(true, roundClip.Animation.GetTrack("appearance.circularMask")!.Keyframes[1].Value.BoolValue);
    }

    [Fact]
    public void V1ToV2AnimationMigration_LosslesslyMigratesModulatedFloatKeyframesAcrossAllClipTypes()
    {
        var v1Project = new Project
        {
            SchemaVersion = 1,
            ProjectId = "mig-v1-full",
            Name = "V1 Full Keyframe Migration",
            Tracks =
            [
                new Track
                {
                    Id = "t_img",
                    Name = "Image",
                    Type = TrackType.Image,
                    ZOrder = 10,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "c_img",
                            Name = "Cover",
                            Type = TrackType.Image,
                            StartUs = 0,
                            DurationUs = 4_000_000,
                            Transform = new Transform2D
                            {
                                X = new ModulatedFloat
                                {
                                    Value = 0.5,
                                    Keyframes =
                                    [
                                        new FloatKeyframe { TimeUs = 0, Value = 0.2, Easing = EasingKind.Linear },
                                        new FloatKeyframe { TimeUs = 2_000_000, Value = 0.8, Easing = EasingKind.Linear }
                                    ]
                                },
                                Y = new ModulatedFloat
                                {
                                    Value = 0.5,
                                    Keyframes =
                                    [
                                        new FloatKeyframe { TimeUs = 1_000_000, Value = 0.3, Easing = EasingKind.EaseOut },
                                        new FloatKeyframe { TimeUs = 2_000_000, Value = 0.7, Easing = EasingKind.EaseOut }
                                    ]
                                },
                                Scale = new ModulatedFloat
                                {
                                    Value = 1.0,
                                    Modulations = [new FloatModulation { Source = AudioModulationSource.AudioBass, Amount = 0.25, Min = 0.5, Max = 2.0 }],
                                    Keyframes =
                                    [
                                        new FloatKeyframe { TimeUs = 0, Value = 0.8, Easing = EasingKind.Linear },
                                        new FloatKeyframe { TimeUs = 2_000_000, Value = 1.4, Easing = EasingKind.EaseIn }
                                    ]
                                },
                                Rotation = new ModulatedFloat
                                {
                                    Value = 0.0,
                                    Keyframes =
                                    [
                                        new FloatKeyframe { TimeUs = 0, Value = 0.0, Easing = EasingKind.Linear },
                                        new FloatKeyframe { TimeUs = 1_000_000, Value = 90.0, Easing = EasingKind.Linear }
                                    ]
                                },
                                Opacity = new ModulatedFloat
                                {
                                    Value = 1.0,
                                    Keyframes =
                                    [
                                        new FloatKeyframe { TimeUs = 0, Value = 0.0, Easing = EasingKind.Linear },
                                        new FloatKeyframe { TimeUs = 1_000_000, Value = 1.0, Easing = EasingKind.EaseInOut }
                                    ]
                                }
                            }
                        }
                    ]
                },
                new Track
                {
                    Id = "t_viz",
                    Name = "Viz",
                    Type = TrackType.Visualizer,
                    ZOrder = 20,
                    Clips =
                    [
                        new Clip
                        {
                            Id = "c_viz",
                            Name = "Circle",
                            Type = TrackType.Visualizer,
                            StartUs = 0,
                            DurationUs = 4_000_000,
                            Visualizer = new VisualizerPayload
                            {
                                Sensitivity = new ModulatedFloat
                                {
                                    Value = 1.0,
                                    Keyframes =
                                    [
                                        new FloatKeyframe { TimeUs = 0, Value = 0.8, Easing = EasingKind.Linear },
                                        new FloatKeyframe { TimeUs = 2_000_000, Value = 2.4, Easing = EasingKind.Linear }
                                    ]
                                }
                            }
                        }
                    ]
                },
                new Track
                {
                    Id = "t_fx",
                    Name = "Effects",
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
                            DurationUs = 4_000_000,
                            Effect = new EffectPayload
                            {
                                Kind = EffectKind.Glow,
                                Intensity = new ModulatedFloat
                                {
                                    Value = 0.5,
                                    Keyframes =
                                    [
                                        new FloatKeyframe { TimeUs = 0, Value = 0.2, Easing = EasingKind.Linear },
                                        new FloatKeyframe { TimeUs = 1_000_000, Value = 1.8, Easing = EasingKind.EaseOut }
                                    ]
                                }
                            }
                        }
                    ]
                }
            ]
        };

        string v1Json = ProjectSerializer.Serialize(v1Project);
        var migrator = new ProjectMigrator();
        Result<MigrationOutcome> outcome = migrator.MigrateToCurrent(v1Json);

        Assert.True(outcome.IsSuccess, outcome.IsFailure ? outcome.Error!.Message : string.Empty);
        Assert.True(outcome.Value.WasMigrated);
        Assert.Equal(2, outcome.Value.Project.SchemaVersion);

        Clip imgClip = outcome.Value.Project.Tracks.Single(t => t.Id == "t_img").Clips[0];
        Assert.NotNull(imgClip.Animation);

        // Staggered X (0, 2s) + Y (1s, 2s) merged losslessly into 3 Vector2 keyframes at 0, 1s, 2s
        AnimationTrack posTrack = imgClip.Animation!.GetTrack("transform.position")!;
        Assert.Equal(PropertyValueType.Vector2, posTrack.ValueType);
        Assert.Equal([0L, 1_000_000L, 2_000_000L], posTrack.Keyframes.Select(k => k.TimeUs).ToArray());
        Assert.Equal(0.2, posTrack.Keyframes[0].Value.X!.Value, 6);
        Assert.Equal(0.5, posTrack.Keyframes[1].Value.X!.Value, 6); // linear mid of X at 1s
        Assert.Equal(0.3, posTrack.Keyframes[1].Value.Y!.Value, 6);
        Assert.Equal(0.8, posTrack.Keyframes[2].Value.X!.Value, 6);
        Assert.Equal(0.7, posTrack.Keyframes[2].Value.Y!.Value, 6);

        // Scale track migrated & audio modulation on Scale preserved intact
        AnimationTrack scaleTrack = imgClip.Animation.GetTrack("transform.scale")!;
        Assert.Equal(PropertyValueType.Vector2, scaleTrack.ValueType);
        Assert.Equal(0.8, scaleTrack.Keyframes[0].Value.X!.Value, 6);
        Assert.Equal(1.4, scaleTrack.Keyframes[1].Value.Y!.Value, 6);
        Assert.Equal(EasingPreset.EaseIn, scaleTrack.Keyframes[0].Easing.Preset);
        Assert.Single(imgClip.Transform!.Scale.Modulations);
        Assert.Equal(AudioModulationSource.AudioBass, imgClip.Transform.Scale.Modulations[0].Source);

        // Rotation & Opacity tracks migrated
        Assert.Equal(45.0, AnimationEvaluator.EvaluateTrack(imgClip.Animation.GetTrack("transform.rotation")!, 500_000, AnimationValue.FromFloat(0)).FloatValue!.Value, 6);
        Assert.Equal(EasingPreset.EaseInOut, imgClip.Animation.GetTrack("transform.opacity")!.Keyframes[0].Easing.Preset);

        // Visualizer and Glow tracks migrated
        Clip vizClip = outcome.Value.Project.Tracks.Single(t => t.Id == "t_viz").Clips[0];
        Assert.Equal(1.6, AnimationEvaluator.EvaluateTrack(vizClip.Animation!.GetTrack("visualizer.sensitivity")!, 1_000_000, AnimationValue.FromFloat(1)).FloatValue!.Value, 6);

        Clip glowClip = outcome.Value.Project.Tracks.Single(t => t.Id == "t_fx").Clips[0];
        AnimationTrack glowTrack = glowClip.Animation!.GetTrack("effect.glow.intensity")!;
        Assert.Equal(2, glowTrack.Keyframes.Count);
        Assert.Equal(EasingPreset.EaseOut, glowTrack.Keyframes[0].Easing.Preset);
    }

    [Fact]
    public void ForwardCompatibility_PreservesUnknownFutureFieldsAcrossAll5AnimationModels()
    {
        const string jsonWithFutureFields = """
        {
          "schemaVersion": 2,
          "projectId": "forward-compat-v2",
          "name": "Forward Compat Test",
          "tracks": [
            {
              "id": "track_img_1",
              "name": "BG",
              "type": "Image",
              "zOrder": 10,
              "clips": [
                {
                  "id": "clip_img_1",
                  "name": "Cover",
                  "type": "Image",
                  "startUs": 0,
                  "durationUs": 5000000,
                  "animation": {
                    "futureAnimGroupId": "grp-99",
                    "tracks": [
                      {
                        "id": "trk_1",
                        "propertyId": "transform.rotation",
                        "valueType": "Float",
                        "extrapolationBefore": "Hold",
                        "extrapolationAfter": "Hold",
                        "futureTrackColor": "#FF00FF",
                        "keyframes": [
                          {
                            "id": "kf_1",
                            "timeUs": 500000,
                            "futureKeyframeTag": "drop-hit",
                            "value": {
                              "type": "Float",
                              "floatValue": 45.0,
                              "futureValueSpace": "degrees-cw"
                            },
                            "interpolation": "CubicBezier",
                            "easing": {
                              "preset": "CustomBezier",
                              "x1": 0.2,
                              "y1": 0.0,
                              "x2": 0.8,
                              "y2": 1.2,
                              "futureSpringDamping": 0.72
                            }
                          }
                        ]
                      }
                    ]
                  }
                }
              ]
            }
          ]
        }
        """;

        Result<Project> loaded = ProjectSerializer.Deserialize(jsonWithFutureFields);
        Assert.True(loaded.IsSuccess, loaded.IsFailure ? loaded.Error!.Message : string.Empty);

        // Clone should also preserve ExtensionData across undo snapshots
        Clip clip = loaded.Value.Tracks[0].Clips[0];
        clip.Animation = clip.Animation!.Clone();

        string roundTrippedJson = ProjectSerializer.Serialize(loaded.Value);
        JsonObject root = JsonNode.Parse(roundTrippedJson)!.AsObject();
        JsonObject animObj = root["tracks"]![0]!["clips"]![0]!["animation"]!.AsObject();
        JsonObject trackObj = animObj["tracks"]![0]!.AsObject();
        JsonObject kfObj = trackObj["keyframes"]![0]!.AsObject();
        JsonObject valObj = kfObj["value"]!.AsObject();
        JsonObject easingObj = kfObj["easing"]!.AsObject();

        Assert.Equal("grp-99", animObj["futureAnimGroupId"]?.GetValue<string>());
        Assert.Equal("#FF00FF", trackObj["futureTrackColor"]?.GetValue<string>());
        Assert.Equal("drop-hit", kfObj["futureKeyframeTag"]?.GetValue<string>());
        Assert.Equal("degrees-cw", valObj["futureValueSpace"]?.GetValue<string>());
        Assert.Equal(0.72, easingObj["futureSpringDamping"]!.GetValue<double>(), 6);
    }
}
