using WaveStudio.Core.Commands;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using WaveStudio.Core.Presets;
using WaveStudio.Core.Serialization;
using WaveStudio.ViewModels;
using Xunit;

namespace WaveStudio.Tests.ViewModels;

public sealed class Wave5Tests : IDisposable
{
    private readonly string _tempDir;

    public Wave5Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WaveStudio_Wave5_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void WorkspaceLayout_RespectsUserDraggedPanelWidthsOnLaptopViewports()
    {
        using WorkspaceLayoutViewModel layout = new(saveDebounce: TimeSpan.FromMilliseconds(20));
        layout.ApplyViewportSize(1440, 900);

        layout.LeftPanelWidth = 360;
        layout.RightPanelWidth = 380;

        Assert.Equal(360, layout.EffectiveLeftWidth);
        Assert.Equal(380, layout.EffectiveRightWidth);
        Assert.True(layout.EstimatedPreviewWidth >= WorkspaceLayoutViewModel.MinPreviewWidth);
    }

    [Fact]
    public async Task PrimaryAudioImport_AutoExtendsExistingFullTrackClipsAndWorkArea_Undoably()
    {
        string songPath = Path.Combine(_tempDir, "long_track.mp3");
        File.WriteAllBytes(songPath, new byte[64]);

        StubProbeProvider probe = new();
        probe.SetResult(songPath, new MediaProbeResult(true, true, true, MediaAssetType.Audio, 81_031_000, null, null, "MP3"));

        StudioWorkspaceViewModel ws = CreateWorkspace(probe);

        // Apply a FullTrack visualizer preset while project is still at default 30s
        CreatorPreset ring = CreatorPresetLibrary.BuiltIn.First(p => p.Id == "builtin-neon-circle");
        ws.ApplyPreset(ring);
        Clip vizClip = ws.Project.Tracks.SelectMany(t => t.Clips).Single(c => c.Name == ring.Name);
        Assert.Equal(TimingBehavior.FullTrack, vizClip.TimingBehavior);
        Assert.Equal(30_000_000, vizClip.DurationUs);

        // Import 81s primary audio -> FullTrack clips & WorkArea must auto-extend to 81.031s
        await ws.Assets.ImportFilesAsync([songPath], addToTimeline: true);
        Assert.Equal(81_031_000, ws.Project.WorkArea.EndUs);
        Assert.Equal(81_031_000, vizClip.DurationUs);

        // Undo timeline clip drop, then undo Primary Audio import + FullTrack extension
        ws.Undo();
        ws.Undo();
        Assert.Equal(30_000_000, vizClip.DurationUs);
    }

    [Fact]
    public void ImageDesignerFilter_CommitsResetsUndoesAndRoundTripsJson()
    {
        StudioWorkspaceViewModel ws = CreateWorkspace();
        Track imgTrack = new() { Name = "Album Art", Type = TrackType.Image, ZOrder = 10 };
        Clip imgClip = new()
        {
            Name = "Cover.png",
            Type = TrackType.Image,
            StartUs = 0,
            DurationUs = 10_000_000,
            SourceOutUs = 10_000_000,
            Transform = new Transform2D()
        };
        imgTrack.Clips.Add(imgClip);
        ws.Project.Tracks.Add(imgTrack);

        ws.Inspector.SelectClip(imgTrack, imgClip);
        ws.Inspector.ImageBlurRadiusPx = 6.5;
        ws.Inspector.ImageBrightnessPercent = 20;
        ws.Inspector.ImageContrastPercent = 135;
        ws.Inspector.ImageSaturationPercent = 80;
        ws.Inspector.ImageCircularMask = true;
        ws.Inspector.CommitImageFilter();

        Assert.NotNull(imgClip.ImageFilter);
        Assert.Equal(6.5, imgClip.ImageFilter!.BlurRadiusPx, 2);
        Assert.Equal(0.20, imgClip.ImageFilter.Brightness, 2);
        Assert.Equal(1.35, imgClip.ImageFilter.Contrast, 2);
        Assert.Equal(0.80, imgClip.ImageFilter.Saturation, 2);
        Assert.True(imgClip.ImageFilter.CircularMask);

        string json = ProjectSerializer.Serialize(ws.Project);
        Project roundTripped = ProjectSerializer.Deserialize(json).Value!;
        Clip rtClip = roundTripped.Tracks.SelectMany(t => t.Clips).Single(c => c.Id == imgClip.Id);
        Assert.True(rtClip.ImageFilter!.CircularMask);
        Assert.Equal(6.5, rtClip.ImageFilter.BlurRadiusPx, 2);

        ws.Inspector.ResetImageFilter();
        Assert.Null(imgClip.ImageFilter);

        ws.Undo();
        Assert.NotNull(imgClip.ImageFilter);
        Assert.True(imgClip.ImageFilter!.CircularMask);
    }

    [Fact]
    public void NudgeAndCopyPasteStyle_WorkUndoablyAndPreserveTextContent()
    {
        StudioWorkspaceViewModel ws = CreateWorkspace();
        Track t1 = new() { Name = "Text A", Type = TrackType.Text, ZOrder = 20 };
        Clip c1 = new()
        {
            Name = "Title A",
            Type = TrackType.Text,
            StartUs = 0,
            DurationUs = 10_000_000,
            SourceOutUs = 10_000_000,
            Transform = new Transform2D { X = ModulatedFloat.From(0.5), Y = ModulatedFloat.From(0.5), Scale = ModulatedFloat.From(1.2) },
            Text = new TextPayload { Content = "SONG TITLE", FontFamily = "Impact", FontSize = 64, Color = "#F43F5E" }
        };
        Track t2 = new() { Name = "Text B", Type = TrackType.Text, ZOrder = 30 };
        Clip c2 = new()
        {
            Name = "Artist B",
            Type = TrackType.Text,
            StartUs = 0,
            DurationUs = 10_000_000,
            SourceOutUs = 10_000_000,
            Transform = new Transform2D { X = ModulatedFloat.From(0.2), Y = ModulatedFloat.From(0.2), Scale = ModulatedFloat.From(0.8) },
            Text = new TextPayload { Content = "ARTIST NAME", FontFamily = "Segoe UI", FontSize = 24, Color = "#FFFFFF" }
        };
        t1.Clips.Add(c1);
        t2.Clips.Add(c2);
        ws.Project.Tracks.Add(t1);
        ws.Project.Tracks.Add(t2);

        // Nudge c1 by (+0.025, -0.005)
        ws.Inspector.SelectClip(t1, c1);
        Assert.True(ws.NudgeSelectedClip(0.025, -0.005));
        Assert.Equal(0.525, c1.Transform!.X.Value, 3);
        Assert.Equal(0.495, c1.Transform.Y.Value, 3);

        // Copy style from c1 -> Paste onto c2 (preserves c2's "ARTIST NAME" text!)
        ws.CopySelectedClipStyle();
        Assert.True(ws.HasCopiedStyle);

        ws.Inspector.SelectClip(t2, c2);
        ws.PasteClipStyle();

        Assert.Equal("ARTIST NAME", c2.Text!.Content);
        Assert.Equal("Impact", c2.Text.FontFamily);
        Assert.Equal(64, c2.Text.FontSize);
        Assert.Equal("#F43F5E", c2.Text.Color);
        Assert.Equal(1.2, c2.Transform!.Scale.Value, 2);

        // Undo restores c2's original style
        ws.Undo();
        Assert.Equal("Segoe UI", c2.Text!.FontFamily);
        Assert.Equal(24, c2.Text.FontSize);
    }

    private StudioWorkspaceViewModel CreateWorkspace(IMediaProbeProvider? probe = null)
    {
        Project project = Project.CreateDefault("Wave 5 Test");
        return new StudioWorkspaceViewModel(
            project,
            _tempDir,
            new WorkspaceLayoutViewModel(),
            new FakeAtomicProjectSaver(),
            new FakeProjectIndexRepository(),
            new FakeProjectFolderService(new FakeProjectIndexRepository(), new FakeTemplateRepository()),
            new FakeDialogService(),
            new FakeFilePickerService(),
            new FakeToastService(),
            new FakeThemeController(),
            () => { },
            engineBridge: null,
            mediaProbeProvider: probe,
            metadataCache: null,
            relinkValidator: new MediaRelinkValidator());
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException) { }
    }
}
