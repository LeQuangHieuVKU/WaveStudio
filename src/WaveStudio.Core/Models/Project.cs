namespace WaveStudio.Core.Models;

public sealed class Project
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string ProjectId { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "Untitled Project";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public CanvasSettings Canvas { get; set; } = new();
    public WorkArea WorkArea { get; set; } = new();
    public string? PrimaryAudioAssetId { get; set; }
    public List<MediaAsset> Assets { get; set; } = [];
    public List<Track> Tracks { get; set; } = [];

    /// <summary>
    /// Switches canvas aspect ratio preset while preserving all track/clip normalized transforms,
    /// crop rectangles, and fit modes without resetting layers.
    /// </summary>
    public void SwitchCanvasPreset(CanvasPreset preset)
    {
        Canvas.ApplyPreset(preset);
        UpdatedAtUtc = DateTimeOffset.UtcNow;
    }

    public long ComputeEntireProjectDurationUs()
    {
        long maxEnd = 0;
        foreach (Track track in Tracks)
        {
            if (!track.IsVisible || (track.Type == TrackType.Audio && track.IsMuted))
            {
                continue;
            }

            foreach (Clip clip in track.Clips)
            {
                if (clip.Enabled && clip.EndUs > maxEnd)
                {
                    maxEnd = clip.EndUs;
                }
            }
        }

        return maxEnd > 0 ? maxEnd : WorkArea.EndUs;
    }

    public static Project CreateDefault(
        string name,
        CanvasPreset preset = CanvasPreset.Landscape16x9,
        int fps = 60)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return new Project
        {
            SchemaVersion = CurrentSchemaVersion,
            ProjectId = Guid.NewGuid().ToString(),
            Name = string.IsNullOrWhiteSpace(name) ? "Untitled Project" : name.Trim(),
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            Canvas = CanvasSettings.Create(preset, fps),
            WorkArea = new WorkArea { StartUs = 0, EndUs = 30_000_000 },
            Tracks =
            [
                new Track
                {
                    Id = "track_viz_01",
                    Name = "Spectrum Visualizer",
                    Type = TrackType.Visualizer,
                    ZOrder = 20
                },
                new Track
                {
                    Id = "track_image_01",
                    Name = "Background Image",
                    Type = TrackType.Image,
                    ZOrder = 10
                },
                new Track
                {
                    Id = "track_audio_01",
                    Name = "Project Audio",
                    Type = TrackType.Audio,
                    ZOrder = 0
                }
            ]
        };
    }
}
