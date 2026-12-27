using CommunityToolkit.Mvvm.ComponentModel;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Models;

namespace WaveStudio.ViewModels;

public sealed partial class TemplateCardViewModel : ObservableObject
{
    public TemplateCardViewModel(TemplateEntry entry)
    {
        Entry = entry;
    }

    public TemplateEntry Entry { get; }

    public string TemplateId => Entry.TemplateId;
    public string Name => Entry.Name;
    public string Description => string.IsNullOrWhiteSpace(Entry.Description)
        ? "Starter visualizer workspace configuration."
        : Entry.Description;
    public bool IsBuiltIn => Entry.IsBuiltIn;
    public string SourceBadge => Entry.IsBuiltIn ? "Built-In" : "Custom";
    public string FolderPath => Entry.FolderPath;
    public string? ThumbnailPath => Entry.ThumbnailPath;
    public bool HasThumbnail => !string.IsNullOrWhiteSpace(Entry.ThumbnailPath) && File.Exists(Entry.ThumbnailPath);

    public string CanvasBadge => Entry.AspectPreset switch
    {
        CanvasPreset.Landscape16x9 => $"16:9 - {Entry.Fps}fps",
        CanvasPreset.Portrait9x16 => $"9:16 - {Entry.Fps}fps",
        CanvasPreset.Square1x1 => $"1:1 - {Entry.Fps}fps",
        _ => $"{Entry.AspectPreset} - {Entry.Fps}fps"
    };
}
