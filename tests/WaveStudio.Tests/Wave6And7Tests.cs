using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Import;
using WaveStudio.Core.Models;
using WaveStudio.Core.Shortcuts;
using WaveStudio.ViewModels.Dialogs;
using Xunit;

namespace WaveStudio.Tests.ViewModels;

public sealed class Wave6And7Tests
{
    [Fact]
    public void ExternalProjectConverter_ImportsRealWorldGzipViz_ZipJsonWithImage_BinaryRifxAep_AndAdobeAepx()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ws_ext_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            // 1. Real Avee Player GZIP-compressed JSON .viz
            string gzViz = Path.Combine(dir, "avee_modern.viz");
            string aveeJson = """
                {
                  "objType": "AppDesign",
                  "elements": [
                    { "type": "Bars", "shape": "Circle", "colorFrom": "ff38bdf8", "barCount": 96 },
                    { "type": "Particles", "color": -256 },
                    { "type": "BlurEffect" },
                    { "type": "Text", "customText": "LOFI NIGHTS" }
                  ]
                }
                """;
            using (FileStream fs = File.Create(gzViz))
            using (GZipStream gz = new(fs, CompressionLevel.Fastest))
            using (StreamWriter sw = new(gz, Encoding.UTF8))
                sw.Write(aveeJson);

            ExternalConversionResult gzRes = ExternalProjectConverter.ConvertFile(gzViz);
            Assert.True(gzRes.Success);
            Assert.Equal(4, gzRes.ConvertedProject!.Tracks.Count);
            Assert.Contains(gzRes.ConvertedProject.Tracks, t => t.Clips[0].Visualizer is { Style: VisualizerStyle.Circle, BarCount: 96 });
            Assert.Contains(gzRes.ConvertedProject.Tracks, t => t.Clips[0].Text?.Content == "LOFI NIGHTS");

            // 2. ZIP .viz containing scene.json + embedded cover.png
            string zipViz = Path.Combine(dir, "avee_pkg.viz");
            using (ZipArchive zip = ZipFile.Open(zipViz, ZipArchiveMode.Create))
            {
                using (StreamWriter sw = new(zip.CreateEntry("scene.json").Open(), Encoding.UTF8))
                    sw.Write("""{"elements":[{"type":"Spectrum","barCount":48}]}""");
                using (Stream img = zip.CreateEntry("cover.png").Open())
                    img.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            }
            string assetsDir = Path.Combine(dir, "Assets");
            ExternalConversionResult zipRes = ExternalProjectConverter.ConvertFile(zipViz, extractAssetsDirectory: assetsDir);
            Assert.True(zipRes.Success);
            Assert.Single(zipRes.ConvertedProject!.Assets);
            Assert.True(File.Exists(zipRes.ConvertedProject.Assets[0].Path));
            Assert.Equal(2, zipRes.ConvertedProject.Tracks.Count); // Image + Spectrum

            // 3. Binary After Effects .aep (RIFX with real cdta 1080x1920@60 + tdmn ADBE AudSpect + btdk text)
            string aepPath = Path.Combine(dir, "ae_shorts.aep");
            byte[] cdta = new byte[148];
            BinaryPrimitives.WriteUInt16BigEndian(cdta.AsSpan(12, 2), 60);
            BinaryPrimitives.WriteUInt16BigEndian(cdta.AsSpan(140, 2), 1080);
            BinaryPrimitives.WriteUInt16BigEndian(cdta.AsSpan(142, 2), 1920);
            byte[] tdmn = Encoding.ASCII.GetBytes("ADBE AudSpect\0");
            byte[] btdk = Encoding.ASCII.GetBytes("/Text (NIGHT DRIVE)\0");

            using (MemoryStream ms = new())
            {
                void WriteChunk(string id, byte[] payload)
                {
                    ms.Write(Encoding.ASCII.GetBytes(id));
                    byte[] len = new byte[4];
                    BinaryPrimitives.WriteUInt32BigEndian(len, (uint)payload.Length);
                    ms.Write(len);
                    ms.Write(payload);
                    if ((payload.Length & 1) == 1) ms.WriteByte(0);
                }
                ms.Write(Encoding.ASCII.GetBytes("RIFX"));
                ms.Write(new byte[4]); // placeholder total size
                ms.Write(Encoding.ASCII.GetBytes("Egg!"));
                WriteChunk("cdta", cdta);
                WriteChunk("tdmn", tdmn);
                WriteChunk("btdk", btdk);
                byte[] all = ms.ToArray();
                BinaryPrimitives.WriteUInt32BigEndian(all.AsSpan(4, 4), (uint)(all.Length - 8));
                File.WriteAllBytes(aepPath, all);
            }

            ExternalConversionResult aepRes = ExternalProjectConverter.ConvertFile(aepPath);
            Assert.True(aepRes.Success);
            Assert.Equal(CanvasPreset.Portrait9x16, aepRes.ConvertedProject!.Canvas.AspectPreset);
            Assert.Contains(aepRes.ConvertedProject.Tracks, t => t.Clips[0].Visualizer?.Style == VisualizerStyle.Spectrum);
            Assert.Contains(aepRes.ConvertedProject.Tracks, t => t.Clips[0].Text?.Content == "NIGHT DRIVE");

            // 4. Real Adobe .aepx XML with namespace + <tdmn> + <cdta bdata>
            string aepxPath = Path.Combine(dir, "real_adobe.aepx");
            string cdtaHex = Convert.ToHexString(cdta);
            File.WriteAllText(aepxPath, $"""
                <?xml version="1.0" encoding="utf-8"?>
                <AfterEffectsProject xmlns="http://www.adobe.com/products/aftereffects">
                    <Item>
                        <cdta bdata="{cdtaHex}" />
                        <tdmn><string>ADBE AudWave</string></tdmn>
                        <tdmn><string>ADBE Glo2</string></tdmn>
                    </Item>
                </AfterEffectsProject>
                """);
            ExternalConversionResult aepxRes = ExternalProjectConverter.ConvertFile(aepxPath);
            Assert.True(aepxRes.Success);
            Assert.Equal(CanvasPreset.Portrait9x16, aepxRes.ConvertedProject!.Canvas.AspectPreset);
            Assert.Contains(aepxRes.ConvertedProject.Tracks, t => t.Clips[0].Visualizer?.Style == VisualizerStyle.Waveform);
            Assert.Contains(aepxRes.ConvertedProject.Tracks, t => t.Clips[0].Effect?.Kind == EffectKind.Glow);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ExportDialog_ContainerSelection_SwitchesExtensionAndCodecSummary()
    {
        Project project = Project.CreateDefault("MultiFormat");
        using ExportDialogViewModel vm = new(project, Path.GetTempPath(), isFfmpegValid: true);

        Assert.EndsWith(".mp4", vm.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MP4", vm.CodecSummaryDisplay);

        vm.SelectedContainer = "MOV";
        Assert.EndsWith(".mov", vm.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MOV", vm.CodecSummaryDisplay);

        vm.SelectedContainer = "WebM";
        Assert.EndsWith(".webm", vm.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("VP9 + Opus", vm.CodecSummaryDisplay);
    }

    [Fact]
    public void SettingsDialog_CustomKeyboardShortcuts_ValidateSerializeAndReset()
    {
        SettingsDialogViewModel vm = new(AppPreferences.Default);
        Assert.NotEmpty(vm.Shortcuts);

        ShortcutRowViewModel playRow = vm.Shortcuts.Single(r => r.ActionId == ShortcutActionIds.TransportPlayPause);
        Assert.Equal("Space", playRow.GestureText);

        // Invalid empty shortcut blocks Confirm
        playRow.GestureText = "   ";
        vm.ConfirmCommand.Execute(null);
        Assert.False(vm.IsConfirmed);
        Assert.False(string.IsNullOrWhiteSpace(vm.ShortcutValidationError));

        // Valid custom shortcut succeeds and persists to AppPreferences
        playRow.GestureText = "Ctrl+P";
        vm.ConfirmCommand.Execute(null);
        Assert.True(vm.IsConfirmed);
        Assert.Null(vm.ShortcutValidationError);

        AppPreferences saved = vm.BuildPreferences();
        Assert.False(string.IsNullOrWhiteSpace(saved.ShortcutOverridesJson));

        DefaultShortcutRegistry reg = new();
        Assert.True(reg.LoadOverridesJson(saved.ShortcutOverridesJson!).IsSuccess);
        Assert.Equal("Ctrl+P", reg.GetBinding(ShortcutActionIds.TransportPlayPause)!.Gesture.ToString());

        // Reset restores defaults cleanly
        vm.ResetShortcutsCommand.Execute(null);
        Assert.Equal("Space", playRow.GestureText);
        Assert.Null(vm.BuildPreferences().ShortcutOverridesJson);
    }
}
