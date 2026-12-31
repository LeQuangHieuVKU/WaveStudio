using System.Text.Json;
using System.Text.Json.Serialization;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;
using WaveStudio.Core.Timeline;

namespace WaveStudio.Core.Presets;

public enum PresetCategory
{
    Visualizer,
    Branding,
    IntroOutro,
    Effect,
    Custom
}

public sealed class CreatorPreset
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public PresetCategory Category { get; set; }
    public string Description { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public TrackType TrackType { get; set; }
    public long DurationUs { get; set; }
    public bool PlaceAtEnd { get; set; }
    public Transform2D? Transform { get; set; }
    public VisualizerPayload? Visualizer { get; set; }
    public EffectPayload? Effect { get; set; }
    public TextPayload? Text { get; set; }
}

public static class CreatorPresetLibrary
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string DefaultUserPresetsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WaveStudio", "presets.json");

    public static string DefaultFavoritesPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WaveStudio", "preset-favorites.json");

    public static HashSet<string> LoadFavoriteIds(string? favoritesPath = null)
    {
        string path = favoritesPath ?? DefaultFavoritesPath;
        if (!File.Exists(path))
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        try
        {
            string json = File.ReadAllText(path);
            List<string>? ids = JsonSerializer.Deserialize<List<string>>(json, JsonOptions);
            return ids is not null
                ? new HashSet<string>(ids.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
        }
        catch
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    public static void SaveFavoriteIds(IEnumerable<string> favoriteIds, string? favoritesPath = null)
    {
        try
        {
            string path = favoritesPath ?? DefaultFavoritesPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            List<string> sorted = favoriteIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();

            string tmp = $"{path}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(sorted, JsonOptions));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            // Non-fatal preference persistence failure; never interrupt creative workflow.
        }
    }

    public static IReadOnlyList<CreatorPreset> BuiltIn { get; } =
    [
        new CreatorPreset
        {
            Id = "builtin-neon-circle",
            Name = "Neon Bass Ring",
            Category = PresetCategory.Visualizer,
            Description = "Full-track radial circle reactive to bass & full spectrum.",
            IsBuiltIn = true,
            TrackType = TrackType.Visualizer,
            DurationUs = 0,
            Transform = new Transform2D(),
            Visualizer = new VisualizerPayload
            {
                Style = VisualizerStyle.Circle,
                PrimaryColor = "#38BDF8",
                SecondaryColor = "#A855F7",
                Size = 0.46,
                BarCount = 72,
                BarThickness = 4.0,
                BarGap = 2.0,
                CornerRadius = 2.5,
                FrequencyBand = FrequencyBand.FullSpectrum,
                Sensitivity = ModulatedFloat.From(1.25),
                Smoothing = 0.40,
                Intensity = ModulatedFloat.From(1.15)
            }
        },
        new CreatorPreset
        {
            Id = "builtin-minimal-bars",
            Name = "Minimal Studio Bars",
            Category = PresetCategory.Visualizer,
            Description = "Clean mirrored bottom spectrum bars for chill & lo-fi mixes.",
            IsBuiltIn = true,
            TrackType = TrackType.Visualizer,
            DurationUs = 0,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.76),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(0.92)
            },
            Visualizer = new VisualizerPayload
            {
                Style = VisualizerStyle.Spectrum,
                PrimaryColor = "#F8FAFC",
                SecondaryColor = "#60A5FA",
                Size = 0.34,
                BarCount = 48,
                BarThickness = 5.0,
                BarGap = 3.0,
                CornerRadius = 3.0,
                Mirrored = true,
                FrequencyBand = FrequencyBand.FullSpectrum,
                Sensitivity = ModulatedFloat.From(1.1),
                Smoothing = 0.50,
                Intensity = ModulatedFloat.From(1.0)
            }
        },
        new CreatorPreset
        {
            Id = "builtin-starfield-particles",
            Name = "Starfield Audio Particles",
            Category = PresetCategory.Visualizer,
            Description = "Deterministic beat-reactive ambient particles across the canvas.",
            IsBuiltIn = true,
            TrackType = TrackType.Visualizer,
            DurationUs = 0,
            Transform = new Transform2D(),
            Visualizer = new VisualizerPayload
            {
                Style = VisualizerStyle.Particles,
                PrimaryColor = "#FDE047",
                SecondaryColor = "#38BDF8",
                Size = 0.55,
                BarCount = 64,
                FrequencyBand = FrequencyBand.Bass,
                Sensitivity = ModulatedFloat.From(1.3),
                Smoothing = 0.35,
                Intensity = ModulatedFloat.From(1.1)
            }
        },
        new CreatorPreset
        {
            Id = "builtin-channel-watermark",
            Name = "Channel Watermark",
            Category = PresetCategory.Branding,
            Description = "Subtle full-track corner branding text (customizable in Inspector).",
            IsBuiltIn = true,
            TrackType = TrackType.Text,
            DurationUs = 0,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.86),
                Y = ModulatedFloat.From(0.92),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(0.65)
            },
            Text = new TextPayload
            {
                Content = "@YourChannel",
                FontFamily = "Segoe UI",
                FontSize = 24,
                FontWeight = TextFontWeight.SemiBold,
                Alignment = TextAlignment.Right,
                Color = "#E2E8F0"
            }
        },
        new CreatorPreset
        {
            Id = "builtin-fade-intro",
            Name = "Fade-In Title Intro (4s)",
            Category = PresetCategory.IntroOutro,
            Description = "Centered title card at 00:00 with smooth 4s keyframed fade in/out.",
            IsBuiltIn = true,
            TrackType = TrackType.Text,
            DurationUs = 4_000_000,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.48),
                Scale = ModulatedFloat.From(1.0),
                Opacity = new ModulatedFloat
                {
                    Value = 1.0,
                    Keyframes =
                    [
                        new FloatKeyframe { TimeUs = 0, Value = 0.0, Easing = EasingKind.EaseInOut },
                        new FloatKeyframe { TimeUs = 700_000, Value = 1.0, Easing = EasingKind.EaseInOut },
                        new FloatKeyframe { TimeUs = 3_200_000, Value = 1.0, Easing = EasingKind.EaseInOut },
                        new FloatKeyframe { TimeUs = 4_000_000, Value = 0.0, Easing = EasingKind.EaseOut }
                    ]
                }
            },
            Text = new TextPayload
            {
                Content = "NOW PLAYING",
                FontFamily = "Segoe UI",
                FontSize = 56,
                FontWeight = TextFontWeight.Bold,
                Alignment = TextAlignment.Center,
                Color = "#FFFFFF"
            }
        },
        new CreatorPreset
        {
            Id = "builtin-fade-outro",
            Name = "Fade-Out Credits Outro (4s)",
            Category = PresetCategory.IntroOutro,
            Description = "End-of-track outro card aligned to song end with keyframed fade.",
            IsBuiltIn = true,
            TrackType = TrackType.Text,
            DurationUs = 4_000_000,
            PlaceAtEnd = true,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.50),
                Scale = ModulatedFloat.From(1.0),
                Opacity = new ModulatedFloat
                {
                    Value = 1.0,
                    Keyframes =
                    [
                        new FloatKeyframe { TimeUs = 0, Value = 0.0, Easing = EasingKind.EaseInOut },
                        new FloatKeyframe { TimeUs = 700_000, Value = 1.0, Easing = EasingKind.EaseInOut },
                        new FloatKeyframe { TimeUs = 3_200_000, Value = 1.0, Easing = EasingKind.EaseInOut },
                        new FloatKeyframe { TimeUs = 4_000_000, Value = 0.0, Easing = EasingKind.EaseOut }
                    ]
                }
            },
            Text = new TextPayload
            {
                Content = "THANKS FOR LISTENING",
                FontFamily = "Segoe UI",
                FontSize = 48,
                FontWeight = TextFontWeight.SemiBold,
                Alignment = TextAlignment.Center,
                Color = "#F8FAFC"
            }
        },
        new CreatorPreset
        {
            Id = "builtin-cinematic-glow",
            Name = "Cinematic Glow Finish",
            Category = PresetCategory.Effect,
            Description = "Full-track soft bloom adjustment layer over all layers below.",
            IsBuiltIn = true,
            TrackType = TrackType.Effect,
            DurationUs = 0,
            Effect = EffectPayload.CreateGlow()
        }
    ];

    public static List<CreatorPreset> LoadAll(string? customPresetsPath = null)
    {
        List<CreatorPreset> list = [.. BuiltIn];
        string path = customPresetsPath ?? DefaultUserPresetsPath;
        if (!File.Exists(path))
        {
            return list;
        }

        try
        {
            string json = File.ReadAllText(path);
            List<CreatorPreset>? custom = JsonSerializer.Deserialize<List<CreatorPreset>>(json, JsonOptions);
            if (custom is not null)
            {
                foreach (CreatorPreset p in custom)
                {
                    p.IsBuiltIn = false;
                    list.Add(p);
                }
            }
        }
        catch
        {
            // Ignore corrupt custom preset file gracefully; built-ins stay available.
        }

        return list;
    }

    public static CreatorPreset SaveClipAsPreset(Clip sourceClip, string presetName, string? customPresetsPath = null)
    {
        ArgumentNullException.ThrowIfNull(sourceClip);
        string trimmed = string.IsNullOrWhiteSpace(presetName) ? $"{sourceClip.Name} Preset" : presetName.Trim();
        CreatorPreset preset = new()
        {
            Id = $"custom-{Guid.NewGuid():N}",
            Name = trimmed,
            Category = PresetCategory.Custom,
            Description = $"Saved {sourceClip.Type} preset.",
            IsBuiltIn = false,
            TrackType = sourceClip.Type,
            DurationUs = sourceClip.TimingBehavior == TimingBehavior.FullTrack ? 0 : sourceClip.DurationUs,
            Transform = CloneJson(sourceClip.Transform),
            Visualizer = CloneJson(sourceClip.Visualizer),
            Effect = CloneJson(sourceClip.Effect),
            Text = CloneJson(sourceClip.Text)
        };

        string path = customPresetsPath ?? DefaultUserPresetsPath;
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        List<CreatorPreset> existing = LoadAll(path).Where(p => !p.IsBuiltIn).ToList();
        existing.Add(preset);
        string tmp = $"{path}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(existing, JsonOptions));
        File.Move(tmp, path, overwrite: true);
        return preset;
    }

    public static bool DeleteCustomPreset(string presetId, string? customPresetsPath = null)
    {
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return false;
        }

        string path = customPresetsPath ?? DefaultUserPresetsPath;
        if (!File.Exists(path))
        {
            return false;
        }

        List<CreatorPreset> existing = LoadAll(path).Where(p => !p.IsBuiltIn).ToList();
        int removed = existing.RemoveAll(p => string.Equals(p.Id, presetId, StringComparison.Ordinal));
        if (removed == 0)
        {
            return false;
        }

        string tmp = $"{path}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(existing, JsonOptions));
        File.Move(tmp, path, overwrite: true);
        return true;
    }

    public static IUndoableCommand BuildApplyCommand(
        Project project,
        CreatorPreset preset,
        long playheadUs,
        HashSet<string>? reservedTrackIds = null,
        int zOrderOffset = 0)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(preset);

        long projectDurationUs = Math.Max(project.ComputeEntireProjectDurationUs(), 30_000_000);
        bool isFullTrack = preset.DurationUs <= 0;
        long durationUs = isFullTrack ? projectDurationUs : Math.Min(preset.DurationUs, projectDurationUs);
        long startUs = isFullTrack
            ? 0
            : preset.PlaceAtEnd
                ? Math.Max(0, projectDurationUs - durationUs)
                : Math.Max(0, playheadUs);

        List<IUndoableCommand> ops = [];
        Track? targetTrack = project.Tracks
            .Where(t => t.Type == preset.TrackType && !t.IsLocked)
            .Where(t => reservedTrackIds is null || !reservedTrackIds.Contains(t.Id))
            .OrderByDescending(t => t.ZOrder)
            .FirstOrDefault(t => TimelineEditingRules.CanPlaceClip(t, startUs, durationUs));

        if (targetTrack is null)
        {
            int baseZ = project.Tracks.Count == 0 ? 10 : project.Tracks.Max(t => t.ZOrder) + 10;
            targetTrack = new Track
            {
                Id = $"trk_{Guid.NewGuid():N}",
                Name = preset.Name,
                Type = preset.TrackType,
                ZOrder = baseZ + zOrderOffset
            };
            ops.Add(new AddTrackCommand(project, targetTrack));
        }

        reservedTrackIds?.Add(targetTrack.Id);

        Clip clip = new()
        {
            Id = $"clp_{Guid.NewGuid():N}",
            Name = preset.Name,
            Type = preset.TrackType,
            Enabled = true,
            StartUs = startUs,
            DurationUs = durationUs,
            SourceInUs = 0,
            SourceOutUs = durationUs,
            TimingBehavior = isFullTrack ? TimingBehavior.FullTrack : TimingBehavior.FixedDuration,
            Transform = CloneJson(preset.Transform) ?? new Transform2D(),
            Visualizer = CloneJson(preset.Visualizer),
            Effect = CloneJson(preset.Effect),
            Text = CloneJson(preset.Text)
        };

        ops.Add(new AddClipCommand(project, targetTrack, clip));
        return new CompositeUndoableCommand($"Apply Preset '{preset.Name}'", ops);
    }

    private static T? CloneJson<T>(T? obj)
    {
        if (obj is null) return default;
        return JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(obj, JsonOptions), JsonOptions);
    }
}
