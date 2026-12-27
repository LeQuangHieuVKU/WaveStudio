using CommunityToolkit.Mvvm.ComponentModel;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.ViewModels;

public sealed partial class ProjectCardViewModel : ObservableObject
{
    public ProjectCardViewModel(ProjectIndexEntry entry)
    {
        Entry = entry;
    }

    public ProjectIndexEntry Entry { get; }

    public string ProjectId => Entry.ProjectId;
    public string Name => Entry.Name;
    public string FolderPath => Entry.FolderPath;
    public string? ThumbnailPath => Entry.ThumbnailPath;
    public bool HasThumbnail => !string.IsNullOrWhiteSpace(Entry.ThumbnailPath) && File.Exists(Entry.ThumbnailPath);
    public bool HasMissingMedia => Entry.HasMissingMedia;
    public DateTimeOffset CreatedAtUtc => Entry.CreatedAtUtc;
    public DateTimeOffset UpdatedAtUtc => Entry.UpdatedAtUtc;
    public DateTimeOffset LastActivityUtc => Entry.LastOpenedAtUtc ?? Entry.UpdatedAtUtc;

    public string CanvasBadge => Entry.AspectPreset switch
    {
        CanvasPreset.Landscape16x9 => $"16:9 - {Entry.Fps}fps",
        CanvasPreset.Portrait9x16 => $"9:16 - {Entry.Fps}fps",
        CanvasPreset.Square1x1 => $"1:1 - {Entry.Fps}fps",
        _ => $"{Entry.AspectPreset} - {Entry.Fps}fps"
    };

    public string DurationDisplay => TimeUs.Format(Entry.DurationUs);

    public string LastModifiedAbsolute => Entry.UpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public string LastModifiedRelative => FormatRelativeTime(Entry.UpdatedAtUtc);

    public static string FormatRelativeTime(DateTimeOffset timestampUtc)
    {
        TimeSpan delta = DateTimeOffset.UtcNow - timestampUtc;
        if (delta.TotalSeconds < 60)
        {
            return "Just now";
        }

        if (delta.TotalMinutes < 60)
        {
            int mins = (int)delta.TotalMinutes;
            return mins == 1 ? "1 min ago" : $"{mins} mins ago";
        }

        if (delta.TotalHours < 24)
        {
            int hours = (int)delta.TotalHours;
            return hours == 1 ? "1 hr ago" : $"{hours} hrs ago";
        }

        if (delta.TotalDays < 30)
        {
            int days = (int)delta.TotalDays;
            return days == 1 ? "Yesterday" : $"{days} days ago";
        }

        return timestampUtc.ToLocalTime().ToString("MMM dd, yyyy");
    }
}
