using Xunit;
using WaveStudio.Core.Ai;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Export;
using WaveStudio.Core.Models;
using WaveStudio.Core.Presets;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels.Dialogs;

namespace WaveStudio.Tests;

public sealed class Wave2And3Tests
{
    [Fact]
    public void CreatorPresetLibrary_ApplyIntroOutroAndSaveCustomPreset_AreUndoableAndRoundTrip()
    {
        Project project = Project.CreateDefault("PresetTest", CanvasPreset.Landscape16x9, 60);
        project.WorkArea.EndUs = 60_000_000;
        CommandHistory history = new();

        CreatorPreset outro = CreatorPresetLibrary.BuiltIn.First(p => p.Id == "builtin-fade-outro");
        IUndoableCommand cmd = CreatorPresetLibrary.BuildApplyCommand(project, outro, playheadUs: 5_000_000);
        history.Execute(cmd);

        Clip addedOutro = project.Tracks.SelectMany(t => t.Clips).Single(c => c.Name == outro.Name);
        Assert.Equal(56_000_000, addedOutro.StartUs);
        Assert.Equal(4_000_000, addedOutro.DurationUs);
        Assert.Equal(4, addedOutro.Transform!.Opacity.Keyframes.Count);

        // Save as custom preset to an isolated temp path & reload
        string tempPresets = Path.Combine(Path.GetTempPath(), $"ws_presets_{Guid.NewGuid():N}.json");
        try
        {
            CreatorPreset saved = CreatorPresetLibrary.SaveClipAsPreset(addedOutro, "My Custom Outro", tempPresets);
            Assert.False(saved.IsBuiltIn);
            Assert.Equal(PresetCategory.Custom, saved.Category);

            List<CreatorPreset> reloaded = CreatorPresetLibrary.LoadAll(tempPresets);
            Assert.Contains(reloaded, p => p.Id == saved.Id && p.Name == "My Custom Outro" && p.Transform!.Opacity.Keyframes.Count == 4);

            Assert.True(CreatorPresetLibrary.DeleteCustomPreset(saved.Id, tempPresets));
            Assert.DoesNotContain(CreatorPresetLibrary.LoadAll(tempPresets), p => p.Id == saved.Id);
            Assert.False(CreatorPresetLibrary.DeleteCustomPreset("builtin-neon-circle", tempPresets));
        }
        finally
        {
            if (File.Exists(tempPresets)) File.Delete(tempPresets);
        }

        // Single undo restores original project cleanly
        history.Undo();
        Assert.DoesNotContain(project.Tracks.SelectMany(t => t.Clips), c => c.Name == outro.Name);

        // Regression test: applying two full-track visualizer presets back-to-back must create a new track instead of throwing overlap!
        CreatorPreset ring = CreatorPresetLibrary.BuiltIn.First(p => p.Id == "builtin-neon-circle");
        CreatorPreset bars = CreatorPresetLibrary.BuiltIn.First(p => p.Id == "builtin-minimal-bars");
        history.Execute(CreatorPresetLibrary.BuildApplyCommand(project, ring, 0));
        history.Execute(CreatorPresetLibrary.BuildApplyCommand(project, bars, 0));
        Assert.Equal(2, project.Tracks.Count(t => t.Type == TrackType.Visualizer && t.Clips.Count == 1));
    }

    [Fact]
    public void LocalAiAssistant_ValidatesSchema_BlocksUnsafeProposals_AndAppliesWithSingleUndo()
    {
        Project project = Project.CreateDefault("AiTest", CanvasPreset.Landscape16x9, 60);
        AiAudioProfile profile = LocalAiAssistant.BuildLocalProfile(
            project,
            beatTimestampsUs: Enumerable.Range(0, 130).Select(i => i * 460_000L).ToList(),
            bassEnergy: [0.65f, 0.72f, 0.58f]);

        IReadOnlyList<AiProposal> proposals = LocalAiAssistant.GenerateProposals(project, profile);
        Assert.True(proposals.Count >= 4);
        Assert.All(proposals, p =>
        {
            Assert.True(p.IsLocalOnly);
            Assert.True(AiProposalValidator.Validate(p, project).IsValid);
        });

        // Validator must reject cloud upload or out-of-bounds transform
        AiProposal unsafeCloud = proposals[0] with { IsLocalOnly = false };
        Assert.False(AiProposalValidator.Validate(unsafeCloud, project).IsValid);
        Assert.Null(LocalAiAssistant.BuildApprovedCommand(project, unsafeCloud));

        CreatorPreset badPreset = new()
        {
            Id = "bad",
            Name = "Out of Bounds",
            TrackType = TrackType.Text,
            Transform = new Transform2D { X = ModulatedFloat.From(2.5) },
            Text = new TextPayload { Content = "Hi" }
        };
        AiProposal badBounds = new("bad-id", "Bad", "Bad", [new AiProposalAction(AiProposalActionKind.AddBrandingOrIntro, "Bad", badPreset)]);
        Assert.False(AiProposalValidator.Validate(badBounds, project).IsValid);

        // Execute ALL generated AI proposals (including multi-effect Glow+Vignette & Branding Kit) and verify 1-step Undo removes all added clips
        CommandHistory history = new();
        foreach (AiProposal proposal in proposals)
        {
            int beforeClips = project.Tracks.SelectMany(t => t.Clips).Count();
            IUndoableCommand? approvedCmd = LocalAiAssistant.BuildApprovedCommand(project, proposal);
            Assert.NotNull(approvedCmd);
            history.Execute(approvedCmd!);
            Assert.True(project.Tracks.SelectMany(t => t.Clips).Count() >= beforeClips + proposal.Actions.Count);

            history.Undo();
            Assert.Equal(beforeClips, project.Tracks.SelectMany(t => t.Clips).Count());
        }
    }

    [Fact]
    public void ExportDialogViewModel_UsesProbedHevcHardwareEncoder_AndRejectsUnavailableHevc()
    {
        Project project = Project.CreateDefault("HevcTest", CanvasPreset.Landscape16x9, 60);
        List<EncoderProbeItemDto> probed =
        [
            new("h264_qsv", "Hardware", true, true, null),
            new("libx264", "Software", false, true, null),
            new("hevc_nvenc", "Hardware", true, false, "Driver too old"),
            new("hevc_qsv", "Hardware", true, true, null),
            new("libx265", "Software", false, true, null)
        ];

        using ExportDialogViewModel vm = new(
            project,
            Path.GetTempPath(),
            isFfmpegValid: true,
            probedEncoders: probed);

        // Applying YouTube 4K H.265 preset auto-picks probed HW HevcQsv over Libx265
        PlatformExportPreset yt4k = PlatformExportPresets.All.First(p => p.VideoCodec == ExportVideoCodec.H265);
        vm.SelectedPlatformPreset = yt4k;

        Assert.Equal(ExportEncoderChoice.HevcQsv, vm.SelectedEncoder);
        Assert.Contains("H.265/HEVC", vm.CodecSummaryDisplay);
        Assert.Contains("H.265/HEVC", vm.EncodingStageBarLabel);
        Assert.Contains("libx265", vm.CpuFallbackPromptText);
        Assert.True(vm.CanStartExport);

        // Switching to probed-unavailable hevc_nvenc must block export
        vm.SelectedEncoder = ExportEncoderChoice.HevcNvenc;
        Assert.False(vm.CanStartExport);
    }
}
