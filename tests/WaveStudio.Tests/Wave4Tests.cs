using System.IO.Compression;
using System.Text;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Import;
using WaveStudio.Core.Lyrics;
using WaveStudio.Core.Models;
using WaveStudio.ViewModels.Dialogs;
using Xunit;

namespace WaveStudio.Tests;

public sealed class Wave4Tests
{
    [Fact]
    public void UniversalAudioModulation_EvaluatesDeterministicallyWithClampsAndKeyframes()
    {
        ModulatedFloat scale = new()
        {
            Value = 1.0,
            Keyframes =
            [
                new FloatKeyframe { TimeUs = 0, Value = 1.0, Easing = EasingKind.Linear },
                new FloatKeyframe { TimeUs = 1_000_000, Value = 1.2, Easing = EasingKind.Linear }
            ],
            Modulations =
            [
                new FloatModulation
                {
                    Source = AudioModulationSource.AudioBass,
                    Amount = 0.5,
                    Min = 0.5,
                    Max = 1.5
                }
            ]
        };

        // Midpoint keyframe = 1.1; + 0.6 * 0.5 = 1.4
        Assert.Equal(1.4, scale.EvaluateModulated(500_000, bass: 0.6, mid: 0.0, treble: 0.0), precision: 4);
        // Clamp at Max = 1.5
        Assert.Equal(1.5, scale.EvaluateModulated(1_000_000, bass: 1.0, mid: 0.0, treble: 0.0), precision: 4);
    }

    [Fact]
    public void LyricsEditorDialogViewModel_AddStampAndExportSrt_WorkEndToEnd()
    {
        long playhead = 2_500_000;
        LyricsEditorDialogViewModel vm = new(
            [new LyricCue(0, 2_000_000, "Line One"), new LyricCue(2_000_000, 4_000_000, "Line Two")],
            () => playhead);

        vm.SelectedCue = vm.Cues[1];
        vm.StampPlayheadCommand.Execute(null);

        Assert.Equal(2_500_000, vm.Cues[1].StartUs);
        Assert.Equal(2_500_000, vm.Cues[0].EndUs);

        vm.AddLineCommand.Execute(null);
        Assert.Equal(3, vm.Cues.Count);

        string srt = LyricsParser.ExportToSrt(vm.BuildResultCues());
        Assert.Contains("00:00:02,500 -->", srt);
        Assert.Contains("Line Two", srt);
    }

    [Fact]
    public void ExternalProjectConverter_ConvertsVizZip_AepxXml_AndDetectsBinaryAep()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ws_conv_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. Zipped Avee Player .viz
            string vizPath = Path.Combine(tempDir, "neon.viz");
            using (ZipArchive zip = ZipFile.Open(vizPath, ZipArchiveMode.Create))
            {
                ZipArchiveEntry entry = zip.CreateEntry("preset.xml");
                using StreamWriter sw = new(entry.Open(), Encoding.UTF8);
                sw.Write("""
                    <Preset>
                        <Element t="RadialBars" color="#38BDF8" barCount="72" />
                        <Element t="Particles" color="#FDE047" />
                        <Element t="TextElement" text="WAVE STUDIO" color="#FFFFFF" />
                        <Element t="Bloom" />
                        <Element t="ImageElement" />
                    </Preset>
                    """);
            }

            ExternalConversionResult vizRes = ExternalProjectConverter.ConvertFile(vizPath);
            Assert.True(vizRes.Success);
            Assert.NotNull(vizRes.ConvertedProject);
            Assert.Equal(4, vizRes.ConvertedProject!.Tracks.Count);
            Assert.Single(vizRes.Warnings); // ImageElement relink warning

            // Merge into existing project and verify single Undo
            Project target = Project.CreateDefault("Target", CanvasPreset.Landscape16x9, 60);
            int beforeTracks = target.Tracks.Count;
            CommandHistory history = new();
            IUndoableCommand? mergeCmd = ExternalProjectConverter.BuildMergeTracksCommand(target, vizRes);
            Assert.NotNull(mergeCmd);
            history.Execute(mergeCmd!);
            Assert.Equal(beforeTracks + 4, target.Tracks.Count);
            history.Undo();
            Assert.Equal(beforeTracks, target.Tracks.Count);

            // 2. After Effects .aepx XML (Portrait 9:16)
            string aepxPath = Path.Combine(tempDir, "shorts.aepx");
            File.WriteAllText(aepxPath, """
                <AfterEffectsProject>
                    <Composition width="1080" height="1920" frameRate="60">
                        <TextLayer text="SHORTS INTRO" color="#FFFFFF" />
                        <Effect name="Audio Spectrum" />
                        <Effect name="Glow" />
                        <Effect name="CC Particle World" />
                    </Composition>
                </AfterEffectsProject>
                """);
            ExternalConversionResult aepxRes = ExternalProjectConverter.ConvertFile(aepxPath);
            Assert.True(aepxRes.Success);
            Assert.Equal(CanvasPreset.Portrait9x16, aepxRes.ConvertedProject!.Canvas.AspectPreset);
            Assert.Equal(4, aepxRes.ConvertedProject.Tracks.Count);

            // 3. Binary .aep RIFX import succeeds cleanly with starter layers + warning
            string aepPath = Path.Combine(tempDir, "binary.aep");
            File.WriteAllBytes(aepPath, Encoding.ASCII.GetBytes("RIFX\x00\x00\x00\x10Egg!"));
            ExternalConversionResult aepRes = ExternalProjectConverter.ConvertFile(aepPath);
            Assert.True(aepRes.Success);
            Assert.NotNull(aepRes.ConvertedProject);
            Assert.NotEmpty(aepRes.ConvertedProject!.Tracks);
            Assert.NotEmpty(aepRes.Warnings);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
