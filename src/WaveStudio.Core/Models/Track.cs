namespace WaveStudio.Core.Models;

public enum TrackType
{
    Audio,
    Image,
    Gif,
    Video,
    Visualizer,
    Effect,
    Text
}

public sealed class Track
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public TrackType Type { get; set; }
    public int ZOrder { get; set; }
    public bool IsVisible { get; set; } = true;
    public bool IsMuted { get; set; }
    public bool IsLocked { get; set; }
    public List<Clip> Clips { get; set; } = [];
}
