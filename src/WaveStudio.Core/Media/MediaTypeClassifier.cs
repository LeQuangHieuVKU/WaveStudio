using WaveStudio.Core.Models;

namespace WaveStudio.Core.Media;

public static class MediaTypeClassifier
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".ogg", ".m4a", ".aac"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp"
    };

    private static readonly HashSet<string> GifExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gif"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mkv", ".webm"
    };

    public static MediaAssetType? ClassifyExtension(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        string ext = Path.GetExtension(filePath);
        if (string.IsNullOrEmpty(ext))
        {
            return null;
        }

        if (AudioExtensions.Contains(ext))
        {
            return MediaAssetType.Audio;
        }

        if (ImageExtensions.Contains(ext))
        {
            return MediaAssetType.Image;
        }

        if (GifExtensions.Contains(ext))
        {
            return MediaAssetType.Gif;
        }

        if (VideoExtensions.Contains(ext))
        {
            return MediaAssetType.Video;
        }

        return null;
    }

    public static bool IsCompatibleTrack(MediaAssetType assetType, TrackType trackType) => (assetType, trackType) switch
    {
        (MediaAssetType.Audio, TrackType.Audio) => true,
        (MediaAssetType.Image, TrackType.Image) => true,
        (MediaAssetType.Gif, TrackType.Gif) => true,
        (MediaAssetType.Video, TrackType.Video) => true,
        _ => false
    };

    public static TrackType ToTrackType(MediaAssetType assetType) => assetType switch
    {
        MediaAssetType.Audio => TrackType.Audio,
        MediaAssetType.Image => TrackType.Image,
        MediaAssetType.Gif => TrackType.Gif,
        MediaAssetType.Video => TrackType.Video,
        _ => throw new ArgumentOutOfRangeException(nameof(assetType), assetType, "Unsupported media asset type.")
    };

    public static IReadOnlyList<string> GetSupportedExtensions(MediaAssetType assetType) => assetType switch
    {
        MediaAssetType.Audio => [".mp3", ".wav", ".flac", ".ogg", ".m4a", ".aac"],
        MediaAssetType.Image => [".png", ".jpg", ".jpeg", ".webp", ".bmp"],
        MediaAssetType.Gif => [".gif"],
        MediaAssetType.Video => [".mp4", ".mov", ".mkv", ".webm"],
        _ => []
    };
}
