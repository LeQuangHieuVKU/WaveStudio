using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Serilog;
using WaveStudio.App.Views;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Models;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels;

namespace WaveStudio.App.Services;

/// <summary>
/// Headless-friendly live WPF visual QA screenshot harness triggered ONLY via `--qa-screenshots &lt;outDir&gt;`.
/// Opens a rich sample WaveStudio Pro composition and renders all 7 required visual QA states via RenderTargetBitmap.
/// </summary>
internal static class QaScreenshotRunner
{
    public static async Task<int> RunAsync(
        MainWindow mainWindow,
        MainWindowViewModel mainVm,
        IThemeService themeService,
        IEngineBridge engineBridge,
        string outputDir)
    {
        string fullOutDir = Path.GetFullPath(outputDir);
        Directory.CreateDirectory(fullOutDir);

        string tempProjectDir = Path.Combine(Path.GetTempPath(), $"wavestudio_qa_{Guid.NewGuid():N}");
        string assetsDir = Path.Combine(tempProjectDir, "Assets");
        Directory.CreateDirectory(assetsDir);

        try
        {
            // Wait for MainWindow.OnLoaded + initial hub initialization.
            await PumpUiAsync(mainWindow.Dispatcher, 350);

            // Generate rich procedural background artwork PNG so the live Rust engine renders a vivid studio scene.
            string bgPath = Path.Combine(assetsDir, "Background.png");
            GenerateFestiveStudioBackdropPng(bgPath, 1920, 1080);

            string audioPath = Path.Combine(assetsDir, "AudioMix.wav");
            GenerateSyntheticMusicWav(audioPath, durationSeconds: 6);

            (Project project, string waveformClipId) = BuildSampleProject(bgPath, audioPath);

            ProjectOpenResult opened = new(
                Project: project,
                ProjectDirectory: tempProjectDir,
                ProjectJsonPath: Path.Combine(tempProjectDir, "project.json"),
                WasMigrated: false,
                SourceSchemaVersion: Project.CurrentSchemaVersion,
                PreMigrationBackupPath: null);

            await mainVm.OpenIntoWorkspaceAsync(opened);
            StudioWorkspaceViewModel ws = mainVm.ActiveWorkspace
                ?? throw new InvalidOperationException("ActiveWorkspace failed to open for QA capture.");

            // Ensure engine bridge is attached and active.
            mainWindow.WorkspaceHost.AttachEngineBridge(engineBridge);

            // Populate lush 6:29 emerald stereo waveform + beat markers for Timeline track 8.
            PopulateSyntheticAudioWaveform(ws.Timeline, totalDurationUs: 389_000_000L);

            // Configure studio state matching the WaveStudio Pro reference layout.
            ws.PreviewQuality = PreviewQualityPreset.Full;
            ws.SelectNavSectionCommand.Execute(LeftNavSection.Presets);
            ws.SelectPresetCategoryCommand.Execute("All");
            ws.SetWorkspaceModeCommand.Execute(StudioWorkspaceMode.Visualizer);
            ws.Inspector.SelectInspectorTabCommand.Execute(InspectorTab.Inspector);

            // Select Visualizer - Waveform clip, seek to 00:02:35.12, focus Position keyframe with EaseInOut curve.
            ws.Timeline.SelectClip(waveformClipId);
            ws.SeekTo(155_120_000L);
            ws.Inspector.Animation.SelectProperty("transform.position");
            ws.Inspector.SelectCurvePresetCommand.Execute("EaseInOut");

            // Populate live audio reactivity telemetry for Screenshot 4.
            ws.BassLevel = 0.78;
            ws.BassPeakLevel = 0.89;
            ws.MidLevel = 0.56;
            ws.TrebleLevel = 0.42;
            ws.IsBeatActive = true;
            ws.Inspector.UpdateLiveMeters(1.06f, true);

            // Clear dirty state so top bar displays crisp green Saved indicator.
            ws.IsDirty = false;
            ws.PushSnapshotToEngine();

            // Wait for Rust preview render loop to present a real frame AND let background audio analysis settle.
            await WaitForPreviewFrameAsync(mainWindow, ws, maxWaitMs: 2500);
            await PumpUiAsync(mainWindow.Dispatcher, 350);

            // Re-apply lush full 6:29 emerald stereo waveform + beat markers so Timeline Track 8 spans the full track cleanly.
            PopulateSyntheticAudioWaveform(ws.Timeline, totalDurationUs: 389_000_000L);

            // --- 1. 01-visualizer-workspace.png (1920x1080 Dark Theme, Visualizer mode) ---
            themeService.ApplyTheme(AppTheme.Dark);
            ws.SetWorkspaceModeCommand.Execute(StudioWorkspaceMode.Visualizer);
            ws.Inspector.SelectInspectorTabCommand.Execute(InspectorTab.Inspector);
            ws.Layout.LeftPanelWidth = 318;
            ws.Layout.RightPanelWidth = 352;
            ws.Layout.TimelineHeight = 310;
            ws.Timeline.FitTimeline(1560);
            await PrepareWindowLayoutAsync(mainWindow, mainVm, ws, 1920, 1080);
            CaptureElementToPng(mainWindow.WorkspaceCaptureTarget, 1920, 1080, Path.Combine(fullOutDir, "01-visualizer-workspace.png"));

            // --- 2. 02-animation-workspace.png (1920x1080 Dark Theme, Animation mode + Keyframe Drawer) ---
            ws.SetWorkspaceModeCommand.Execute(StudioWorkspaceMode.Animation);
            ws.Layout.KeyframeTimelineHeight = 220;
            ws.Layout.TimelineHeight = 250;
            await PrepareWindowLayoutAsync(mainWindow, mainVm, ws, 1920, 1080);
            CaptureElementToPng(mainWindow.WorkspaceCaptureTarget, 1920, 1080, Path.Combine(fullOutDir, "02-animation-workspace.png"));

            // --- 3. 03-effects-inspector.png (1920x1080 Dark Theme, Effects Inspector tab active) ---
            ws.SetWorkspaceModeCommand.Execute(StudioWorkspaceMode.Visualizer);
            ws.Layout.TimelineHeight = 280;
            ws.Inspector.SelectInspectorTabCommand.Execute(InspectorTab.Effects);
            if (ws.Inspector.CompositionEffects.Count > 0)
            {
                ws.Inspector.CompositionEffects[0].SelectCommand.Execute(null);
            }
            ws.IsDirty = false;
            await PrepareWindowLayoutAsync(mainWindow, mainVm, ws, 1920, 1080);
            CaptureElementToPng(mainWindow.WorkspaceCaptureTarget, 1920, 1080, Path.Combine(fullOutDir, "03-effects-inspector.png"));

            // --- 4. 04-audio-reactivity-inspector.png (1920x1080 Dark Theme, Audio Reactivity tab active) ---
            ws.Timeline.SelectClip(waveformClipId);
            ws.Inspector.SelectInspectorTabCommand.Execute(InspectorTab.AudioReactivity);
            ws.BassLevel = 0.82;
            ws.BassPeakLevel = 0.91;
            ws.MidLevel = 0.61;
            ws.TrebleLevel = 0.45;
            ws.IsBeatActive = true;
            ws.Inspector.UpdateLiveMeters(1.07f, true);
            ws.IsDirty = false;
            await PrepareWindowLayoutAsync(mainWindow, mainVm, ws, 1920, 1080);
            CaptureElementToPng(mainWindow.WorkspaceCaptureTarget, 1920, 1080, Path.Combine(fullOutDir, "04-audio-reactivity-inspector.png"));

            // --- 5. 05-full-timeline.png (Focused full bottom Timeline with tracks 1..8, purple playhead, diamonds, emerald waveform) ---
            ws.Inspector.SelectInspectorTabCommand.Execute(InspectorTab.Inspector);
            ws.Layout.TimelineHeight = 460;
            PopulateSyntheticAudioWaveform(ws.Timeline, totalDurationUs: 389_000_000L);
            ws.Timeline.FitTimeline(1560);
            await PrepareWindowLayoutAsync(mainWindow, mainVm, ws, 1920, 1080);
            FrameworkElement timelineEl = mainWindow.WorkspaceHost.TimelinePanelElement;
            int tlHeight = Math.Max(380, (int)Math.Ceiling(timelineEl.ActualHeight));
            CaptureElementToPng(timelineEl, 1920, tlHeight, Path.Combine(fullOutDir, "05-full-timeline.png"));

            // --- 6. 06-light-theme.png (1920x1080 Light Theme full workspace) ---
            themeService.ApplyTheme(AppTheme.Light);
            ws.Layout.TimelineHeight = 300;
            ws.Inspector.SelectInspectorTabCommand.Execute(InspectorTab.Inspector);
            ws.Inspector.Animation.SelectProperty("transform.position");
            await PrepareWindowLayoutAsync(mainWindow, mainVm, ws, 1920, 1080);
            CaptureElementToPng(mainWindow.WorkspaceCaptureTarget, 1920, 1080, Path.Combine(fullOutDir, "06-light-theme.png"));

            // --- 7. 07-compact-1280x720.png (1280x720 Dark Theme compact responsive window layout) ---
            themeService.ApplyTheme(AppTheme.Dark);
            ws.Layout.LeftPanelWidth = 286;
            ws.Layout.RightPanelWidth = 300;
            ws.Layout.TimelineHeight = 220;
            ws.Timeline.FitTimeline(940);
            await PrepareWindowLayoutAsync(mainWindow, mainVm, ws, 1280, 720);
            CaptureElementToPng(mainWindow.WorkspaceCaptureTarget, 1280, 720, Path.Combine(fullOutDir, "07-compact-1280x720.png"));

            Log.Information("QA visual screenshots captured successfully to {OutputDir}.", fullOutDir);

            // Cleanly close without prompting unsaved dialog.
            ws.IsDirty = false;
            mainWindow.ForceAllowClose();
            mainWindow.Close();
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "QA visual screenshot capture failed.");
            Console.Error.WriteLine($"QA screenshot capture failed: {ex}");
            mainWindow.ForceAllowClose();
            mainWindow.Close();
            return 1;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempProjectDir))
                {
                    Directory.Delete(tempProjectDir, recursive: true);
                }
            }
            catch
            {
                // Ignore temp cleanup contention on exit.
            }
        }
    }

    private static async Task WaitForPreviewFrameAsync(MainWindow mainWindow, StudioWorkspaceViewModel ws, int maxWaitMs)
    {
        int waited = 0;
        while (waited < maxWaitMs)
        {
            ws.PushSnapshotToEngine();
            mainWindow.WorkspaceHost.ForceSyncLayoutAndPreview();
            await PumpUiAsync(mainWindow.Dispatcher, 180);
            waited += 180;

            if (mainWindow.WorkspaceHost.PreviewSurface.PixelWidth > 0)
            {
                await PumpUiAsync(mainWindow.Dispatcher, 150);
                return;
            }
        }
    }

    private static async Task PrepareWindowLayoutAsync(
        MainWindow mainWindow,
        MainWindowViewModel mainVm,
        StudioWorkspaceViewModel ws,
        int width,
        int height)
    {
        mainWindow.WindowState = WindowState.Normal;
        mainWindow.Width = width;
        mainWindow.Height = height;

        // Explicitly size RootVisualElement + WorkspaceCaptureTarget so WindowRootGrid has NO parent LayoutClip at 125%+ DPI.
        mainWindow.RootVisualElement.Width = width;
        mainWindow.RootVisualElement.Height = height;
        mainWindow.WorkspaceCaptureTarget.Width = width;
        mainWindow.WorkspaceCaptureTarget.Height = height;

        mainVm.Layout.ApplyViewportSize(width, height);
        mainWindow.WorkspaceHost.ForceSyncLayoutAndPreview();

        await PumpUiAsync(mainWindow.Dispatcher, 180);

        mainWindow.WorkspaceCaptureTarget.Measure(new Size(width, height));
        mainWindow.WorkspaceCaptureTarget.Arrange(new Rect(0, 0, width, height));
        mainWindow.WorkspaceCaptureTarget.UpdateLayout();

        // Trigger a second pass after PreviewScrollViewer has its final arranged size so Fit zoom matches exact bounds.
        mainWindow.WorkspaceHost.ForceSyncLayoutAndPreview();
        await PumpUiAsync(mainWindow.Dispatcher, 220);

        mainWindow.WorkspaceCaptureTarget.Measure(new Size(width, height));
        mainWindow.WorkspaceCaptureTarget.Arrange(new Rect(0, 0, width, height));
        mainWindow.WorkspaceCaptureTarget.UpdateLayout();

        // Re-apply layout tick for Timeline/Bezier visuals.
        await PumpUiAsync(mainWindow.Dispatcher, 120);
    }

    private static void CaptureElementToPng(FrameworkElement element, int width, int height, string outputPath)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();

        RenderTargetBitmap rtb = new(width, height, 96.0, 96.0, PixelFormats.Pbgra32);
        rtb.Render(element);

        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using FileStream fs = File.Create(outputPath);
        encoder.Save(fs);
    }

    private static async Task PumpUiAsync(Dispatcher dispatcher, int delayMs)
    {
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Task.Delay(delayMs);
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
    }

    private static (Project Project, string WaveformClipId) BuildSampleProject(string bgPath, string audioPath)
    {
        const long totalUs = 389_000_000L; // 06:29.00 matching reference screenshot
        Project project = Project.CreateDefault("Nhạc Tết 2027 Remix", CanvasPreset.Landscape16x9, 60);
        project.Tracks.Clear();
        project.WorkArea.StartUs = 0;
        project.WorkArea.EndUs = totalUs;

        MediaAsset bgAsset = new()
        {
            Id = "asset_bg_qa",
            DisplayName = "Background.jpg",
            Type = MediaAssetType.Image,
            Path = Path.Combine("Assets", Path.GetFileName(bgPath)),
            PathMode = AssetPathMode.Relative,
            Width = 1920,
            Height = 1080
        };

        MediaAsset audioAsset = new()
        {
            Id = "asset_audio_qa",
            DisplayName = "Audio - Nhạc Tết 2027.mp3",
            Type = MediaAssetType.Audio,
            Path = Path.Combine("Assets", Path.GetFileName(audioPath)),
            PathMode = AssetPathMode.Relative,
            DurationUs = totalUs
        };

        project.Assets.Add(bgAsset);
        project.Assets.Add(audioAsset);
        project.PrimaryAudioAssetId = audioAsset.Id;

        // Z-order determines both compositor layering (higher renders on top) and Timeline row order (descending Z).
        // Put Glow/Bloom & Bass Pulse effects, Text, Visualizers above Background, and Audio at bottom (Track 8).
        Track glowTrack = new() { Id = "trk_glow", Name = "Glow / Bloom", Type = TrackType.Effect, ZOrder = 80 };
        glowTrack.Clips.Add(new Clip
        {
            Id = "clip_glow",
            Name = "Glow / Bloom",
            Type = TrackType.Effect,
            StartUs = 35_000_000L,
            DurationUs = 345_000_000L,
            SourceOutUs = 345_000_000L,
            TimingBehavior = TimingBehavior.FixedDuration,
            Effect = EffectPayload.CreateGlow()
        });

        Track titleTrack = new() { Id = "trk_title", Name = "Text - Title", Type = TrackType.Text, ZOrder = 70 };
        titleTrack.Clips.Add(new Clip
        {
            Id = "clip_title",
            Name = "Text - Title",
            Type = TrackType.Text,
            StartUs = 40_000_000L,
            DurationUs = 250_000_000L,
            SourceOutUs = 250_000_000L,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.32),
                Y = ModulatedFloat.From(0.84),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(1.0)
            },
            Text = new TextPayload
            {
                Content = "NHẠC TẾT 2027 REMIX",
                FontFamily = "Montserrat",
                FontSize = 54,
                FontWeight = TextFontWeight.Bold,
                Alignment = WaveStudio.Core.Models.TextAlignment.Left,
                Color = "#FFFFFF",
                ShadowEnabled = true,
                ShadowColor = "#000000"
            }
        });

        Track artistTrack = new() { Id = "trk_artist", Name = "Text - Artist", Type = TrackType.Text, ZOrder = 60 };
        artistTrack.Clips.Add(new Clip
        {
            Id = "clip_artist",
            Name = "Text - Artist",
            Type = TrackType.Text,
            StartUs = 40_000_000L,
            DurationUs = 250_000_000L,
            SourceOutUs = 250_000_000L,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.24),
                Y = ModulatedFloat.From(0.91),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(0.9)
            },
            Text = new TextPayload
            {
                Content = "QUOC VIET",
                FontFamily = "Montserrat",
                FontSize = 26,
                FontWeight = TextFontWeight.SemiBold,
                Alignment = WaveStudio.Core.Models.TextAlignment.Left,
                Color = "#E2D9F3",
                ShadowEnabled = true,
                ShadowColor = "#000000"
            }
        });

        const string waveformClipId = "clip_viz_wave";
        Clip waveformClip = new()
        {
            Id = waveformClipId,
            Name = "Visualizer - Waveform",
            Type = TrackType.Visualizer,
            StartUs = 18_000_000L,
            DurationUs = 356_000_000L,
            SourceOutUs = 356_000_000L,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.5),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(1.0)
            },
            Visualizer = new VisualizerPayload
            {
                Style = VisualizerStyle.Waveform,
                PrimaryColor = "#FFFFFF",
                SecondaryColor = "#C084FC",
                Size = 0.56,
                LineThickness = 4.0,
                Amplitude = 1.35,
                FrequencyBand = FrequencyBand.FullSpectrum,
                Sensitivity = ModulatedFloat.From(1.3),
                Smoothing = 0.35,
                Intensity = ModulatedFloat.From(1.25)
            },
            Animation = new ClipAnimation()
        };

        AnimationTrack posTrack = GetOrCreateTrack(waveformClip.Animation, "transform.position");
        posTrack.UpsertKeyframe(12_000_000L, AnimationValue.FromVector2(0.50, 0.50), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);
        posTrack.UpsertKeyframe(65_000_000L, AnimationValue.FromVector2(0.50, 0.52), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);
        posTrack.UpsertKeyframe(137_120_000L, AnimationValue.FromVector2(0.50, 0.50), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);
        posTrack.UpsertKeyframe(215_000_000L, AnimationValue.FromVector2(0.50, 0.48), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);
        posTrack.UpsertKeyframe(325_000_000L, AnimationValue.FromVector2(0.50, 0.50), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);

        AnimationTrack scaleTrack = GetOrCreateTrack(waveformClip.Animation, "transform.scale");
        scaleTrack.UpsertKeyframe(12_000_000L, AnimationValue.FromVector2(0.95, 0.95), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);
        scaleTrack.UpsertKeyframe(137_120_000L, AnimationValue.FromVector2(1.0, 1.0), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);
        scaleTrack.UpsertKeyframe(325_000_000L, AnimationValue.FromVector2(1.05, 1.05), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);

        AnimationTrack opacityTrack = GetOrCreateTrack(waveformClip.Animation, "transform.opacity");
        opacityTrack.UpsertKeyframe(0L, AnimationValue.FromFloat(0.0), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);
        opacityTrack.UpsertKeyframe(12_000_000L, AnimationValue.FromFloat(1.0), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);

        Track waveTrack = new() { Id = "trk_wave", Name = "Visualizer - Waveform", Type = TrackType.Visualizer, ZOrder = 50 };
        waveTrack.Clips.Add(waveformClip);

        Clip specClip = new()
        {
            Id = "clip_viz_spec",
            Name = "Visualizer - Spectrum",
            Type = TrackType.Visualizer,
            StartUs = 25_000_000L,
            DurationUs = 328_000_000L,
            SourceOutUs = 328_000_000L,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(0.68),
                Scale = ModulatedFloat.From(0.9),
                Opacity = ModulatedFloat.From(0.85)
            },
            Visualizer = new VisualizerPayload
            {
                Style = VisualizerStyle.Spectrum,
                PrimaryColor = "#A855F7",
                SecondaryColor = "#38BDF8",
                Size = 0.38,
                BarCount = 64,
                Mirrored = true
            },
            Animation = new ClipAnimation()
        };
        AnimationTrack specPos = GetOrCreateTrack(specClip.Animation, "transform.position");
        specPos.UpsertKeyframe(10_000_000L, AnimationValue.FromVector2(0.5, 0.70), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);
        specPos.UpsertKeyframe(130_000_000L, AnimationValue.FromVector2(0.5, 0.68), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);
        specPos.UpsertKeyframe(210_000_000L, AnimationValue.FromVector2(0.5, 0.66), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);
        specPos.UpsertKeyframe(315_000_000L, AnimationValue.FromVector2(0.5, 0.68), InterpolationMode.CubicBezier, EasingDefinition.EaseInOut);

        Track specTrack = new() { Id = "trk_spec", Name = "Visualizer - Spectrum", Type = TrackType.Visualizer, ZOrder = 40 };
        specTrack.Clips.Add(specClip);

        Track bassTrack = new() { Id = "trk_bass", Name = "Bass Pulse", Type = TrackType.Effect, ZOrder = 30 };
        bassTrack.Clips.Add(new Clip
        {
            Id = "clip_bass",
            Name = "Bass Pulse",
            Type = TrackType.Effect,
            StartUs = 15_000_000L,
            DurationUs = 335_000_000L,
            SourceOutUs = 335_000_000L,
            TimingBehavior = TimingBehavior.FixedDuration,
            Effect = EffectPayload.CreateBassPulse()
        });

        Track bgTrack = new() { Id = "trk_bg", Name = "Background.jpg", Type = TrackType.Image, ZOrder = 20 };
        bgTrack.Clips.Add(new Clip
        {
            Id = "clip_bg",
            Name = "Background.jpg",
            Type = TrackType.Image,
            AssetId = bgAsset.Id,
            StartUs = 0L,
            DurationUs = totalUs,
            SourceOutUs = totalUs,
            TimingBehavior = TimingBehavior.FullTrack,
            FitMode = FitMode.Cover,
            Transform = new Transform2D(),
            Crop = new CropRect()
        });

        Track audioTrack = new() { Id = "trk_audio", Name = "Audio - Nhạc Tết 2027.mp3", Type = TrackType.Audio, ZOrder = 10 };
        audioTrack.Clips.Add(new Clip
        {
            Id = "clip_audio",
            Name = "Audio - Nhạc Tết 2027.mp3",
            Type = TrackType.Audio,
            AssetId = audioAsset.Id,
            StartUs = 0L,
            DurationUs = totalUs,
            SourceOutUs = totalUs,
            TimingBehavior = TimingBehavior.FullTrack,
            Volume = 0.85
        });

        project.Tracks.Add(glowTrack);
        project.Tracks.Add(titleTrack);
        project.Tracks.Add(artistTrack);
        project.Tracks.Add(waveTrack);
        project.Tracks.Add(specTrack);
        project.Tracks.Add(bassTrack);
        project.Tracks.Add(bgTrack);
        project.Tracks.Add(audioTrack);

        return (project, waveformClipId);
    }

    private static AnimationTrack GetOrCreateTrack(ClipAnimation animation, string propertyId)
    {
        if (!PropertyRegistry.TryGet(propertyId, out PropertyDefinition def))
        {
            throw new InvalidOperationException($"Unknown animation property '{propertyId}'.");
        }

        return animation.GetOrCreateTrack(def);
    }

    private static void PopulateSyntheticAudioWaveform(TimelineViewModel timeline, long totalDurationUs)
    {
        const int buckets = 1024;
        float[] min = new float[buckets];
        float[] max = new float[buckets];
        float[] bass = new float[buckets];
        float[] mid = new float[buckets];
        float[] treble = new float[buckets];

        for (int i = 0; i < buckets; i++)
        {
            double t = i / (double)buckets;
            double sectionEnv = 0.35 + 0.55 * Math.Pow(Math.Sin(t * Math.PI), 0.45);
            double groove = 0.65 + 0.35 * Math.Sin(i * 0.47) * Math.Cos(i * 0.19);
            double transient = (i % 14 == 0) ? 1.0 : 0.72 + 0.28 * Math.Abs(Math.Sin(i * 1.31));
            double amp = Math.Clamp(sectionEnv * groove * transient, 0.08, 0.96);

            max[i] = (float)amp;
            min[i] = (float)(-amp * (0.85 + 0.15 * Math.Cos(i * 0.73)));
            bass[i] = (float)Math.Clamp(amp * 0.9, 0.05, 1.0);
            mid[i] = (float)Math.Clamp(amp * 0.65, 0.05, 1.0);
            treble[i] = (float)Math.Clamp(amp * 0.45, 0.05, 1.0);
        }

        List<long> beats = [];
        for (long tUs = 2_000_000L; tUs < totalDurationUs; tUs += 4_000_000L)
        {
            beats.Add(tUs);
        }

        timeline.AudioStartUs = 0;
        timeline.AudioDurationUs = totalDurationUs;
        timeline.PeakMin = min;
        timeline.PeakMax = max;
        timeline.BassEnergy = bass;
        timeline.MidEnergy = mid;
        timeline.TrebleEnergy = treble;
        timeline.BeatTimestampsUs = beats;
    }

    private static void GenerateFestiveStudioBackdropPng(string path, int width, int height)
    {
        DrawingVisual visual = new();
        using (DrawingContext dc = visual.RenderOpen())
        {
            // Deep crimson-obsidian radial stage backdrop inspired by festive remix visuals.
            RadialGradientBrush bgBrush = new(
                Color.FromRgb(185, 28, 44),
                Color.FromRgb(28, 7, 26))
            {
                Center = new Point(0.5, 0.46),
                GradientOrigin = new Point(0.5, 0.42),
                RadiusX = 0.72,
                RadiusY = 0.78
            };
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, width, height));

            // Warm golden-magenta aurora spotlight in center.
            RadialGradientBrush glowBrush = new(
                Color.FromArgb(145, 255, 165, 72),
                Color.FromArgb(0, 168, 85, 247))
            {
                Center = new Point(0.5, 0.48),
                GradientOrigin = new Point(0.5, 0.48),
                RadiusX = 0.42,
                RadiusY = 0.45
            };
            dc.DrawEllipse(glowBrush, null, new Point(width * 0.5, height * 0.48), width * 0.42, height * 0.45);

            // Decorative glowing lanterns & bokeh orbs across upper frame.
            (double x, double y, double r, Color c)[] orbs =
            [
                (0.18, 0.24, 58, Color.FromArgb(160, 255, 195, 92)),
                (0.36, 0.16, 48, Color.FromArgb(150, 255, 120, 70)),
                (0.66, 0.18, 44, Color.FromArgb(145, 255, 180, 90)),
                (0.84, 0.26, 56, Color.FromArgb(155, 255, 145, 85)),
                (0.12, 0.65, 70, Color.FromArgb(75, 192, 132, 252)),
                (0.88, 0.62, 74, Color.FromArgb(80, 192, 132, 252))
            ];

            foreach ((double x, double y, double r, Color c) in orbs)
            {
                RadialGradientBrush orb = new(c, Color.FromArgb(0, c.R, c.G, c.B));
                dc.DrawEllipse(orb, null, new Point(width * x, height * y), r * 2.1, r * 2.1);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(200, 255, 232, 175)), null, new Point(width * x, height * y), r * 0.35, r * 0.48);
            }

            // Luminous center audio-wave ribbon graphic.
            Pen outerWavePen = new(new SolidColorBrush(Color.FromArgb(110, 255, 210, 245)), 8.0);
            Pen coreWavePen = new(new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)), 2.8);
            StreamGeometry waveGeo = new();
            using (StreamGeometryContext ctx = waveGeo.Open())
            {
                const int steps = 160;
                for (int i = 0; i <= steps; i++)
                {
                    double nx = i / (double)steps;
                    double env = Math.Sin(nx * Math.PI);
                    double amp = Math.Sin(nx * 28.0) * Math.Cos(nx * 7.5) * env * height * 0.14;
                    Point pt = new(nx * width, height * 0.56 + amp);
                    if (i == 0) ctx.BeginFigure(pt, false, false);
                    else ctx.LineTo(pt, true, true);
                }
            }
            dc.DrawGeometry(null, outerWavePen, waveGeo);
            dc.DrawGeometry(null, coreWavePen, waveGeo);

            // Subtle bottom vignette for crisp real Rust-composited title readability.
            LinearGradientBrush bottomFade = new(
                Color.FromArgb(0, 10, 8, 16),
                Color.FromArgb(185, 10, 8, 16),
                new Point(0.5, 0.65),
                new Point(0.5, 1.0));
            dc.DrawRectangle(bottomFade, null, new Rect(0, height * 0.62, width, height * 0.38));
        }

        RenderTargetBitmap rtb = new(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using FileStream fs = File.Create(path);
        encoder.Save(fs);
    }

    private static void GenerateSyntheticMusicWav(string path, int durationSeconds)
    {
        const int sampleRate = 44100;
        const short channels = 2;
        const short bitsPerSample = 16;
        int totalSamples = sampleRate * durationSeconds;
        int dataBytes = totalSamples * channels * (bitsPerSample / 8);

        using FileStream fs = File.Create(path);
        using BinaryWriter bw = new(fs);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write(bitsPerSample);
        bw.Write("data"u8);
        bw.Write(dataBytes);

        for (int i = 0; i < totalSamples; i++)
        {
            double t = i / (double)sampleRate;
            double kickEnv = Math.Exp(-((t % 0.5) * 14.0));
            double bass = Math.Sin(2.0 * Math.PI * 65.0 * t) * kickEnv * 0.5;
            double pad = (Math.Sin(2.0 * Math.PI * 220.0 * t) + Math.Sin(2.0 * Math.PI * 330.0 * t)) * 0.15;
            short sample = (short)(Math.Clamp(bass + pad, -0.95, 0.95) * short.MaxValue);
            bw.Write(sample);
            bw.Write(sample);
        }
    }
}
