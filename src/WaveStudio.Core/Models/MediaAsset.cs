namespace WaveStudio.Core.Models;

public enum MediaAssetType
{
    Audio,
    Image,
    Gif,
    Video
}

public enum AssetPathMode
{
    Absolute,
    Relative
}

public sealed class MediaAsset
{
    public string Id { get; set; } = string.Empty;
    public MediaAssetType Type { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public AssetPathMode PathMode { get; set; } = AssetPathMode.Absolute;
    public long? DurationUs { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public long? FileSizeBytes { get; set; }
}
