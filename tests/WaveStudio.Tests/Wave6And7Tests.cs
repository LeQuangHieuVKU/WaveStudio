using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Import;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;
using WaveStudio.Core.Shortcuts;
using WaveStudio.ViewModels;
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

            // 2. Real Avee Player ZIP .viz with `compositions` graph, wrapped `{ "v": ... }` props,
            //    extensionless PNG + animated GIF assets (`local:1000067833`, `local:415`), and AudioProvider linking
            string zipViz = Path.Combine(dir, "avee_real_pkg.viz");
            using (ZipArchive zip = ZipFile.Open(zipViz, ZipArchiveMode.Create))
            {
                using (StreamWriter sw = new(zip.CreateEntry("scene.json").Open(), Encoding.UTF8))
                    sw.Write("""
                        {
                          "compositions": [
                            {
                              "elements": [
                                { "objType": "AudioProvider", "sampleProvider": { "v": "Spectrum2" }, "sampleOutCount": { "v": 84 }, "lowerHz": { "v": 25 }, "higherHz": { "v": 600 }, "mirrorSamples": { "v": 1 } },
                                { "objType": "Image", "visible": { "v": 1 }, "position": { "v": "0.280000 0.500000" }, "scale": { "v": "1.000000 0.600000" }, "customImage": { "v": "composition:1" } }
                              ]
                            },
                            {
                              "elements": [
                                { "objType": "Image", "tag": { "v": "nền" }, "visible": { "v": 1 }, "position": { "v": "0.500000 0.500000" }, "scale": { "v": "1.000000 1.000000" }, "customImage": { "v": "local:1000067833" } },
                                { "objType": "Image", "tag": { "v": "eff_gif" }, "visible": { "v": 1 }, "blendMode": { "v": "Screen" }, "position": { "v": "0.500000 0.450000" }, "scale": { "v": "1.000000 0.500000" }, "customImage": { "v": "local:415" } },
                                { "objType": "Bars", "visible": { "v": 1 }, "position": { "v": "0.500000 1.000000" }, "scale": { "v": "0.900000 0.900000" }, "audioProviderIndex": { "v": 1 }, "ShapePath": { "v": "HorizontalLine" }, "Segment1": { "v": "RoundBars", "colorFrom": { "v": -16711681 }, "colorTo": { "v": -65281 }, "barWidth": { "v": 0.7 } } },
                                { "objType": "Bars", "visible": { "v": 1 }, "position": { "v": "0.500000 1.000000" }, "scale": { "v": "0.900000 0.900000" }, "audioProviderIndex": { "v": 1 }, "ShapePath": { "v": "HorizontalLine" }, "Segment1": { "v": "RoundBars", "colorFrom": { "v": -16777216 }, "colorTo": { "v": -16777216 }, "barWidth": { "v": 0.7 } } }
                              ]
                            }
                          ]
                        }
                        """);
                using (Stream img = zip.CreateEntry("1000067833").Open())
                    img.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]); // extensionless PNG!
                using (Stream gif = zip.CreateEntry("415").Open())
                    gif.Write(Encoding.ASCII.GetBytes("GIF89a\x01\x00\x01\x00")); // extensionless GIF!
            }
            string assetsDir = Path.Combine(dir, "Assets");
            ExternalConversionResult zipRes = ExternalProjectConverter.ConvertFile(zipViz, extractAssetsDirectory: assetsDir);
            Assert.True(zipRes.Success);
            Assert.Equal(2, zipRes.ConvertedProject!.Assets.Count);
            Assert.Contains(zipRes.ConvertedProject.Assets, a => a.Type == MediaAssetType.Image && a.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && File.Exists(a.Path));
            Assert.Contains(zipRes.ConvertedProject.Assets, a => a.Type == MediaAssetType.Gif && a.Path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) && File.Exists(a.Path));
            Assert.Equal(3, zipRes.ConvertedProject.Tracks.Count); // Black-mask duplicate Bars skipped!
            Track gifTrack = zipRes.ConvertedProject.Tracks.Single(t => t.Type == TrackType.Gif);
            Assert.True(gifTrack.Clips[0].ImageFilter!.BlackKeyAlpha);
            Assert.Equal(0.30, gifTrack.Clips[0].Transform!.Scale.Value, 2); // Inherited parent 0.6 * local 0.5 = 0.30!
            Track vizTrack = zipRes.ConvertedProject.Tracks.Single(t => t.Type == TrackType.Visualizer);
            Track bgTrack = zipRes.ConvertedProject.Tracks.Single(t => t.Type == TrackType.Image);
            Assert.True(vizTrack.ZOrder > bgTrack.ZOrder);
            Assert.Equal(0.28, bgTrack.Clips[0].Transform!.X.Value, 2); // Inherited parent X=0.28!
            Assert.Equal(0.60, bgTrack.Clips[0].Transform!.Scale.Value, 2); // Inherited parent Scale=0.60!
            Clip barsClip = vizTrack.Clips[0];
            Assert.Equal(84, barsClip.Visualizer!.BarCount);
            Assert.True(barsClip.Visualizer.Mirrored);
            Assert.Equal("#00FFFF", barsClip.Visualizer.PrimaryColor);
            Assert.Equal(0.28, barsClip.Transform!.X.Value, 2);
            Assert.Equal(0.80, barsClip.Transform!.Y.Value, 2); // 0.5 + (1.0 - 0.5) * 0.6 = 0.80!

            // 2b. Avee Line Ribbon (Segment1=Line, Segment2=Line) + Black BlurEffect shadow + Left-aligned Text (matches visualizer_23.viz)
            string lineViz = Path.Combine(dir, "silk_line.viz");
            using (ZipArchive zip = ZipFile.Open(lineViz, ZipArchiveMode.Create))
            {
                using StreamWriter sw = new(zip.CreateEntry("scene.json").Open(), Encoding.UTF8);
                sw.Write("""
                    {
                      "compositions": [
                        {
                          "elements": [
                            { "objType": "AudioProvider", "sampleProvider": { "v": "Spectrum2" }, "sampleOutCount": { "v": 63 }, "lowerHz": { "v": 0.1 }, "higherHz": { "v": 350 }, "hzLinearFactor": { "v": 1 }, "outputMultiplier": { "v": 0.1 }, "smooth": { "v": 3 }, "filterRadius": { "v": 20 } },
                            { "objType": "BlurEffect", "visible": { "v": 1 }, "blendMode": { "v": "PreMulAlpha" }, "color": { "v": -16777216 }, "sourceCompositionIndex": { "v": 1 } },
                            { "objType": "Image", "visible": { "v": 1 }, "position": { "v": "0.68 0.50" }, "scale": { "v": "1.0 1.0" }, "rotation": { "v": 0 }, "customImage": { "v": "composition:2" } },
                            { "objType": "Image", "visible": { "v": 1 }, "position": { "v": "0.32 0.50" }, "scale": { "v": "1.0 1.0" }, "rotation": { "v": 180 }, "customImage": { "v": "composition:2" } },
                            { "objType": "Text", "visible": { "v": 1 }, "position": { "v": "0.015 0.92" }, "scale": { "v": "0.5 0.5" }, "text": { "v": "NHAC TET 2027" }, "fontSize": { "v": 61 }, "color": { "v": -1 } }
                          ]
                        },
                        {
                          "elements": [
                            { "objType": "Bars", "visible": { "v": 1 }, "position": { "v": "0.5 0.63" }, "scale": { "v": "2.0 2.0" }, "heightScale": { "v": 3 }, "audioProviderIndex": { "v": 1 }, "ShapePath": { "v": "HorizontalLine" }, "Segment1": { "v": "Line", "colorFrom": { "v": -1 }, "barHeightMultiplier": { "v": 1 } }, "Segment2": { "v": "Line", "colorFrom": { "v": -1 }, "barHeightMultiplier": { "v": -1 } } },
                            { "objType": "Bars", "visible": { "v": 1 }, "position": { "v": "0.6 0.63" }, "scale": { "v": "2.0 2.0" }, "heightScale": { "v": 3 }, "audioProviderIndex": { "v": 1 }, "ShapePath": { "v": "HorizontalLine" }, "Segment1": { "v": "Line", "colorFrom": { "v": -1 }, "barHeightMultiplier": { "v": 1 } }, "Segment2": { "v": "Line", "colorFrom": { "v": -1 }, "barHeightMultiplier": { "v": -1 } } }
                          ]
                        },
                        {
                          "elements": [
                            { "objType": "Bars", "visible": { "v": 1 }, "position": { "v": "0.5 0.5" }, "scale": { "v": "0.5 0.5" }, "rotation": { "v": 90 }, "audioProviderIndex": { "v": 1 }, "ShapePath": { "v": "HorizontalLine" }, "Segment1": { "v": "Bars", "colorFrom": { "v": -1 } } }
                          ]
                        }
                      ]
                    }
                    """);
            }
            ExternalConversionResult lineRes = ExternalProjectConverter.ConvertFile(lineViz);
            Assert.True(lineRes.Success);
            Assert.DoesNotContain(lineRes.ConvertedProject!.Tracks, t => t.Type == TrackType.Effect); // Black PreMulAlpha shadow does NOT blow out canvas with white Glow!
            List<Clip> vizClips = lineRes.ConvertedProject.Tracks.Where(t => t.Type == TrackType.Visualizer).Select(t => t.Clips[0]).ToList();
            Assert.Equal(4, vizClips.Count); // 2 staggered silk ribbons + 2 mirrored vertical 90°/270° twin bars!
            Assert.Contains(vizClips, c => c.Visualizer!.Style == VisualizerStyle.Waveform && c.Visualizer.LinearFrequency && c.Visualizer.Mirrored && Math.Abs(c.Transform!.X.Value - 0.5) < 0.02);
            Assert.Contains(vizClips, c => c.Visualizer!.Style == VisualizerStyle.Waveform && Math.Abs(c.Transform!.X.Value - 0.6) < 0.02);
            Assert.Contains(vizClips, c => c.Visualizer!.Style == VisualizerStyle.Spectrum && Math.Abs(c.Transform!.X.Value - 0.68) < 0.02 && Math.Abs(c.Transform.Rotation.Value - 90.0) < 0.1);
            Assert.Contains(vizClips, c => c.Visualizer!.Style == VisualizerStyle.Spectrum && Math.Abs(c.Transform!.X.Value - 0.32) < 0.02 && Math.Abs(c.Transform.Rotation.Value - 270.0) < 0.1);
            Clip title = lineRes.ConvertedProject.Tracks.Single(t => t.Type == TrackType.Text).Clips[0];
            Assert.Equal(TextAlignment.Left, title.Text!.Alignment);
            Assert.Equal(1.0, title.Transform!.Scale.Value, 2);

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

    [Fact]
    public void TextTypography_MusicFontsItalicUppercaseStrokeShadow_CommitRoundTripAndUndo()
    {
        InspectorShellViewModel.RegisterSystemFonts(["Anton", "Montserrat", "Be Vietnam Pro", "Impact", "UTM Avo", "SVN-Gilroy", "impact", "Segoe UI"]);

        Project project = Project.CreateDefault("TypographyTest");
        Track textTrack = new()
        {
            Id = "t_text",
            Name = "Title",
            Type = TrackType.Text,
            ZOrder = 10,
            Clips =
            [
                new Clip
                {
                    Id = "c_title",
                    Name = "Title",
                    Type = TrackType.Text,
                    DurationUs = 10_000_000,
                    SourceOutUs = 10_000_000,
                    Transform = new(),
                    Text = new TextPayload { Content = "Nhac Tet 2027" }
                }
            ]
        };
        project.Tracks.Add(textTrack);

        CommandHistory history = new();
        InspectorShellViewModel inspector = new();
        inspector.BindProject(project, history, () => { });
        inspector.SelectClip(textTrack, textTrack.Clips[0]);

        // Curated music fonts pinned at top, custom installed Vietnamese fonts appended & deduplicated
        Assert.Equal("Anton", inspector.AvailableFontFamilies[0]);
        Assert.Contains("Montserrat", inspector.AvailableFontFamilies);
        Assert.Contains("Be Vietnam Pro", inspector.AvailableFontFamilies);
        Assert.Contains("Impact", inspector.AvailableFontFamilies);
        Assert.Contains("UTM Avo", inspector.AvailableFontFamilies);
        Assert.Contains("SVN-Gilroy", inspector.AvailableFontFamilies);
        Assert.Equal(1, inspector.AvailableFontFamilies.Count(f => string.Equals(f, "Impact", StringComparison.OrdinalIgnoreCase)));

        inspector.TextFontFamily = "UTM Avo";
        inspector.TextFontSize = 72;
        inspector.TextIsBold = true;
        inspector.TextIsItalic = true;
        inspector.TextUppercase = true;
        inspector.TextColor = "#FFD700";
        inspector.TextStrokeWidthPx = 3.5;
        inspector.TextStrokeColor = "#111111";
        inspector.TextShadowEnabled = true;
        inspector.TextShadowColor = "#000000";

        TextPayload committed = textTrack.Clips[0].Text!;
        Assert.Equal("UTM Avo", committed.FontFamily);
        Assert.Equal(72, committed.FontSize);
        Assert.Equal(TextFontWeight.Bold, committed.FontWeight);
        Assert.True(committed.IsItalic);
        Assert.True(committed.Uppercase);
        Assert.Equal("#FFD700", committed.Color);
        Assert.Equal(3.5, committed.StrokeWidthPx);
        Assert.Equal("#111111", committed.StrokeColor);
        Assert.True(committed.ShadowEnabled);
        Assert.Equal("#000000", committed.ShadowColor);

        // JSON round-trip preserves all typography fields
        string json = ProjectSerializer.Serialize(project);
        Project roundTripped = ProjectSerializer.Deserialize(json).Value!;
        TextPayload rt = roundTripped.Tracks.Single(t => t.Id == "t_text").Clips[0].Text!;
        Assert.Equal("UTM Avo", rt.FontFamily);
        Assert.True(rt.IsItalic);
        Assert.True(rt.Uppercase);
        Assert.Equal(3.5, rt.StrokeWidthPx);
        Assert.Equal("#111111", rt.StrokeColor);
        Assert.True(rt.ShadowEnabled);

        // Undo reverts the last typography edit cleanly
        Assert.True(history.CanUndo);
        history.Undo();
        inspector.RefreshFromProject();
        Assert.Equal("#000000", textTrack.Clips[0].Text!.ShadowColor);
        Assert.False(textTrack.Clips[0].Text!.ShadowEnabled);
    }

    [Fact]
    public void ExternalProjectConverter_SngChill_PreservesHollowBarsFilledBottomWavesAdditiveGifAndMaskTitle()
    {
        string vizPath = @"d:\Documents\Telegram Desktop\S_NG_CHILLLCHILL_.viz";
        if (!File.Exists(vizPath))
        {
            return;
        }

        string tmpAssets = Path.Combine(Path.GetTempPath(), $"ws_sng_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpAssets);
        try
        {
            ExternalConversionResult res = ExternalProjectConverter.ConvertFile(vizPath, null, tmpAssets);
            Assert.True(res.Success);
            Project project = res.ConvertedProject!;

            // 1. Additive GIF `gif sao ảnh` MUST inherit GPU Add blend mode + BlackKeyAlpha so it doesn't black out left half!
            Clip gifClip = project.Tracks.Where(t => t.Type == TrackType.Gif).SelectMany(t => t.Clips).First();
            Assert.True(gifClip.ImageFilter?.BlackKeyAlpha == true);
            Assert.Equal(EffectBlendMode.Add, gifClip.ImageFilter!.BlendMode);

            // 1b. Rounded-square masked portrait (`ảnh 1.1`) gets CornerRadius > 0 & TrackPosition progress bar gets real v2 scale keyframes!
            Assert.Contains(project.Tracks, t => t.Clips.Any(c => c.ImageFilter is { CornerRadius: > 0.01 }));
            Clip progressFill = project.Tracks.SelectMany(t => t.Clips).Single(c => c.Name == "VIZ Progress Fill");
            Assert.Equal("__ws_solid_white__", progressFill.AssetId);
            Assert.NotNull(progressFill.Animation);
            Assert.Contains(progressFill.Animation!.Tracks, at => at.PropertyId == "transform.scale" && at.Keyframes.Count == 2);

            // 2. Mask-based song title `thay tbh` (1000069182) MUST be recovered!
            Assert.Contains(project.Tracks, t => t.Name.Contains("thay tbh", StringComparison.OrdinalIgnoreCase));

            // 3. Live dynamic clock tokens `{TimeCurrent}` (count-up) and `{TimeRemaining}` (countdown) MUST be preserved for Rust live rendering!
            Assert.Contains(project.Tracks, t => t.Clips.Any(c => c.Text?.Content == "{TimeCurrent}"));
            Assert.Contains(project.Tracks, t => t.Clips.Any(c => c.Text?.Content == "{TimeRemaining}"));

            // 4. Center Spectrum bars must be Hollow=true & sharp (smoothing <= 0.15)
            Clip hollowBars = project.Tracks.Where(t => t.Type == TrackType.Visualizer).SelectMany(t => t.Clips)
                .Single(c => c.Visualizer?.Style == VisualizerStyle.Spectrum);
            Assert.True(hollowBars.Visualizer!.Hollow);
            Assert.True(hollowBars.Visualizer.Smoothing <= 0.15);

            // 5. Bottom glowing mountain waves (red + white) must be Filled=true & anchored near bottom
            List<Clip> bottomWaves = project.Tracks.Where(t => t.Type == TrackType.Visualizer).SelectMany(t => t.Clips)
                .Where(c => c.Visualizer?.Style == VisualizerStyle.Waveform).ToList();
            Assert.Equal(2, bottomWaves.Count);
            Assert.All(bottomWaves, w => Assert.True(w.Visualizer!.Filled));
            Assert.Contains(bottomWaves, w => w.Visualizer!.FlipInput);
            Assert.Contains(bottomWaves, w => !w.Visualizer!.FlipInput);

            // Render a real visual inspection frame at t=12s (40% progress bar + live 0:12 - 0:18 clock!)
            string? dumpPpm = Environment.GetEnvironmentVariable("WS_DUMP_VIZ_PPM");
            if (!string.IsNullOrWhiteSpace(dumpPpm))
            {
                using WaveStudio.Engine.Interop.NativeEngineBridge bridge = new();
                using WaveStudio.Engine.Interop.PreviewFramePool pool = new();
                bridge.Initialize(WaveStudio.Engine.Interop.WsEngineConfig.CreateDefault(WaveStudio.Engine.Interop.WsAdapterMode.WarpSoftware));
                string snap = ProjectSerializer.Serialize(project);
                Assert.Equal(WaveStudio.Engine.Interop.WsStatus.Ok, bridge.ApplyProjectSnapshot(1, snap, tmpAssets));
                const int w = 960, h = 540;
                Assert.Equal(WaveStudio.Engine.Interop.WsStatus.Ok, bridge.RenderPreviewFrame(12_000_000, w, h, pool, out _, bgraSwizzle: false));
                Assert.True(pool.TryCopyFront((pixels, _, _, _) =>
                {
                    using FileStream fs = File.Create(dumpPpm);
                    byte[] hdr = Encoding.ASCII.GetBytes($"P6\n{w} {h}\n255\n");
                    fs.Write(hdr);
                    byte[] rgb = new byte[w * h * 3];
                    for (int i = 0, j = 0; i < w * h * 4; i += 4, j += 3)
                    {
                        rgb[j] = pixels[i];
                        rgb[j + 1] = pixels[i + 1];
                        rgb[j + 2] = pixels[i + 2];
                    }
                    fs.Write(rgb);
                }));
            }
        }
        finally
        {
            if (Directory.Exists(tmpAssets)) Directory.Delete(tmpAssets, recursive: true);
        }
    }
}
