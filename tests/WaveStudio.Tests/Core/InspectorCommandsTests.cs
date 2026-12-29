using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;
using Xunit;

namespace WaveStudio.Tests.Core;

public sealed class InspectorCommandsTests
{
    [Fact]
    public void UpdateClipTransformCommand_AppliesAndUndoesTransformFitModeAndCropAtomically()
    {
        var project = Project.CreateDefault("Transform Test");
        var clip = new Clip
        {
            Id = "c_img",
            Name = "Cover",
            Type = TrackType.Image,
            FitMode = FitMode.Cover,
            Crop = new CropRect { Top = 0, Right = 0, Bottom = 0, Left = 0 },
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.5),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(1.0)
            }
        };
        project.Tracks.Single(t => t.Type == TrackType.Image).Clips.Add(clip);

        var history = new CommandHistory();
        history.Execute(new UpdateClipTransformCommand(
            project,
            clip,
            new ClipTransformPatch(
                X: 0.35,
                Y: 0.65,
                Scale: 1.25,
                Opacity: 0.8,
                FitMode: FitMode.Contain,
                Crop: new CropRect { Top = 0.1, Right = 0.05, Bottom = 0.1, Left = 0.05 })));

        Assert.Equal(0.35, clip.Transform.X.Value);
        Assert.Equal(0.65, clip.Transform.Y.Value);
        Assert.Equal(1.25, clip.Transform.Scale.Value);
        Assert.Equal(0.8, clip.Transform.Opacity.Value);
        Assert.Equal(FitMode.Contain, clip.FitMode);
        Assert.Equal(0.1, clip.Crop.Top);

        Assert.True(history.Undo());
        Assert.Equal(0.5, clip.Transform.X.Value);
        Assert.Equal(0.5, clip.Transform.Y.Value);
        Assert.Equal(1.0, clip.Transform.Scale.Value);
        Assert.Equal(1.0, clip.Transform.Opacity.Value);
        Assert.Equal(FitMode.Cover, clip.FitMode);
        Assert.Equal(0.0, clip.Crop.Top);
    }

    [Fact]
    public void UpdateClipPropertiesCommand_PatchesVisualizerEffectTextAndVideoSettingsAndUndoes()
    {
        var project = Project.CreateDefault("Props Test");
        var vizClip = new Clip
        {
            Id = "c_viz",
            Name = "Circle",
            Type = TrackType.Visualizer,
            Visualizer = new VisualizerPayload { Style = VisualizerStyle.Circle, BarCount = 64, PrimaryColor = "#FFFFFF" }
        };
        var textClip = new Clip
        {
            Id = "c_txt",
            Name = "Title",
            Type = TrackType.Text,
            Text = new TextPayload { Content = "Original", FontSize = 42, Color = "#FFFFFF" }
        };
        project.Tracks.Single(t => t.Type == TrackType.Visualizer).Clips.Add(vizClip);

        var history = new CommandHistory();
        history.Execute(new UpdateClipPropertiesCommand(
            project,
            vizClip,
            "Change Visualizer Style",
            c =>
            {
                c.Visualizer!.Style = VisualizerStyle.Spectrum;
                c.Visualizer.BarCount = 96;
                c.Visualizer.PrimaryColor = "#3B82F6";
            }));

        Assert.Equal(VisualizerStyle.Spectrum, vizClip.Visualizer!.Style);
        Assert.Equal(96, vizClip.Visualizer.BarCount);
        Assert.Equal("#3B82F6", vizClip.Visualizer.PrimaryColor);

        history.Execute(new UpdateClipPropertiesCommand(
            project,
            textClip,
            "Edit Title Text",
            c =>
            {
                c.Text!.Content = "Updated Title";
                c.Text.FontSize = 56;
            }));
        Assert.Equal("Updated Title", textClip.Text!.Content);
        Assert.Equal(56, textClip.Text.FontSize);

        Assert.True(history.Undo());
        Assert.Equal("Original", textClip.Text.Content);
        Assert.Equal(42, textClip.Text.FontSize);

        Assert.True(history.Undo());
        Assert.Equal(VisualizerStyle.Circle, vizClip.Visualizer.Style);
        Assert.Equal(64, vizClip.Visualizer.BarCount);
        Assert.Equal("#FFFFFF", vizClip.Visualizer.PrimaryColor);
    }

    [Fact]
    public void UpdateEffectTargetingCommand_EnforcesStrictlyBelowZOrderAndRejectsAboveOrSelfOrAudio()
    {
        var project = Project.CreateDefault("Targeting Test");
        var textAbove = new Track { Id = "t_text_above", Name = "Text Above", Type = TrackType.Text, ZOrder = 50 };
        var fxTrack = new Track { Id = "t_fx", Name = "Beat Flash", Type = TrackType.Effect, ZOrder = 30 };
        var fxClip = new Clip
        {
            Id = "c_fx",
            Name = "Beat Flash",
            Type = TrackType.Effect,
            Effect = EffectPayload.CreateBeatFlash()
        };
        fxTrack.Clips.Add(fxClip);
        project.Tracks.Insert(0, textAbove);
        project.Tracks.Insert(1, fxTrack);

        // Existing starter tracks: track_viz_01 (z=20), track_image_01 (z=10), track_audio_01 (z=0, Audio).
        var cmd = new UpdateEffectTargetingCommand(
            project,
            fxTrack,
            fxClip,
            EffectTargetMode.SpecificTrack,
            proposedTargetTrackIds: ["track_viz_01", "track_image_01", "t_text_above", "t_fx", "track_audio_01"]);

        Assert.Equal(["track_viz_01", "track_image_01"], cmd.AcceptedTrackIds);
        Assert.Equal(["t_text_above", "t_fx", "track_audio_01"], cmd.RejectedTrackIds);

        var history = new CommandHistory();
        history.Execute(cmd);
        Assert.Equal(EffectTargetMode.SpecificTrack, fxClip.Effect.Targeting.Mode);
        Assert.Equal(["track_viz_01", "track_image_01"], fxClip.Effect.Targeting.TargetTrackIds);

        Assert.True(history.Undo());
        Assert.Equal(EffectTargetMode.AllBelow, fxClip.Effect.Targeting.Mode);
        Assert.Empty(fxClip.Effect.Targeting.TargetTrackIds);
    }
}
