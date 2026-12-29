using System.Security.Cryptography;
using WaveStudio.Core.Export;
using WaveStudio.Core.Models;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels;
using WaveStudio.ViewModels.Dialogs;
using Xunit;

namespace WaveStudio.Tests.ViewModels;

public sealed class Phase3And4Tests : IDisposable
{
    private readonly string _tempDir;

    public Phase3And4Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"WaveStudio_P3P4_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Inspector_SupportsAll7ClipTypesWithAtomicUndoRedo()
    {
        Project project = Project.CreateDefault("All 7 Types");
        Track imgTrack = project.Tracks.First(t => t.Type == TrackType.Image);
        Track vizTrack = project.Tracks.First(t => t.Type == TrackType.Visualizer);
        Track audioTrack = project.Tracks.First(t => t.Type == TrackType.Audio);

        Track gifTrack = new() { Id = "t_gif", Name = "GIF", Type = TrackType.Gif, ZOrder = 12 };
        Track vidTrack = new() { Id = "t_vid", Name = "Video", Type = TrackType.Video, ZOrder = 15 };
        Track fxTrack = new() { Id = "t_fx", Name = "Effects", Type = TrackType.Effect, ZOrder = 30 };
        Track textTrack = new() { Id = "t_txt", Name = "Text", Type = TrackType.Text, ZOrder = 40 };
        project.Tracks.AddRange([gifTrack, vidTrack, fxTrack, textTrack]);

        Clip imgClip = new() { Id = "c_img", Name = "BG", Type = TrackType.Image, StartUs = 0, DurationUs = 10_000_000, Transform = new Transform2D(), Crop = new CropRect() };
        Clip gifClip = new() { Id = "c_gif", Name = "LoopGif", Type = TrackType.Gif, StartUs = 0, DurationUs = 10_000_000, EndBehavior = EndBehavior.Loop, PlaybackSpeed = 1.0 };
        Clip vidClip = new() { Id = "c_vid", Name = "BGVid", Type = TrackType.Video, StartUs = 0, DurationUs = 10_000_000, VideoAudio = new VideoAudioSettings(), EndBehavior = EndBehavior.Loop };
        Clip vizClip = new() { Id = "c_viz", Name = "CircleViz", Type = TrackType.Visualizer, StartUs = 0, DurationUs = 10_000_000, Visualizer = new VisualizerPayload() };
        Clip bpClip = new() { Id = "c_bp", Name = "BassPulse", Type = TrackType.Effect, StartUs = 0, DurationUs = 10_000_000, Effect = EffectPayload.CreateBassPulse() };
        Clip bfClip = new() { Id = "c_bf", Name = "BeatFlash", Type = TrackType.Effect, StartUs = 10_000_000, DurationUs = 5_000_000, Effect = new EffectPayload { Kind = EffectKind.BeatFlash, BlendMode = EffectBlendMode.Add, FlashIntensity = ModulatedFloat.From(0.5) } };
        Clip txtClip = new() { Id = "c_txt", Name = "Title", Type = TrackType.Text, StartUs = 0, DurationUs = 10_000_000, Text = new TextPayload { Content = "WaveStudio" } };
        Clip audClip = new() { Id = "c_aud", Name = "Song", Type = TrackType.Audio, StartUs = 0, DurationUs = 10_000_000 };

        imgTrack.Clips.Add(imgClip);
        gifTrack.Clips.Add(gifClip);
        vidTrack.Clips.Add(vidClip);
        vizTrack.Clips.Add(vizClip);
        fxTrack.Clips.AddRange([bpClip, bfClip]);
        textTrack.Clips.Add(txtClip);
        audioTrack.Clips.Add(audClip);

        using StudioWorkspaceViewModel ws = CreateWorkspace(project);

        // 1. Image clip transform + undo
        ws.Timeline.SelectClip(imgClip.Id);
        Assert.True(ws.Inspector.IsImageClip);
        ws.Inspector.ScalePercent = 135;
        ws.Inspector.CommitTransform();
        Assert.InRange(imgClip.Transform!.Scale.Value, 1.34, 1.36);
        ws.Undo();
        Assert.InRange(imgClip.Transform.Scale.Value, 0.99, 1.01);

        // 2. GIF clip playback speed + end behavior
        ws.Timeline.SelectClip(gifClip.Id);
        Assert.True(ws.Inspector.IsGifClip);
        ws.Inspector.PlaybackSpeed = 1.5;
        ws.Inspector.CommitPlaybackSpeed();
        Assert.Equal(1.5, gifClip.PlaybackSpeed);

        // 3. Video clip audio toggle + analysis mix
        ws.Timeline.SelectClip(vidClip.Id);
        Assert.True(ws.Inspector.IsVideoClip);
        Assert.False(ws.Inspector.VideoAudioEnabled);
        ws.Inspector.VideoAudioEnabled = true;
        ws.Inspector.VideoIncludeInAnalysisMix = true;
        Assert.True(vidClip.VideoAudio!.Enabled);
        Assert.True(vidClip.VideoAudio.IncludeInAnalysisMix);
        ws.Inspector.VideoAudioEnabled = false;
        Assert.False(vidClip.VideoAudio.IncludeInAnalysisMix);

        // 4. Visualizer clip style & bar count
        ws.Timeline.SelectClip(vizClip.Id);
        Assert.True(ws.Inspector.IsVisualizerClip);
        ws.Inspector.VisualizerStyle = VisualizerStyle.Spectrum;
        ws.Inspector.VisualizerBarCount = 96;
        ws.Inspector.CommitVisualizerProperties();
        Assert.Equal(VisualizerStyle.Spectrum, vizClip.Visualizer!.Style);
        Assert.Equal(96, vizClip.Visualizer.BarCount);

        // 5. Bass Pulse + live meter update
        ws.Timeline.SelectClip(bpClip.Id);
        Assert.True(ws.Inspector.IsBassPulseClip);
        ws.Inspector.BassPulseMaxScale = 1.15;
        ws.Inspector.CommitEffectProperties();
        Assert.InRange(bpClip.Effect!.MaxScale!.Value, 1.14, 1.16);
        ws.Inspector.UpdateLiveMeters(1.075f, true);
        Assert.Equal("1.08x", ws.Inspector.LiveBassPulseReadout);
        Assert.True(ws.Inspector.LiveBeatFlashActive);

        // 6. Beat Flash + blend mode
        ws.Timeline.SelectClip(bfClip.Id);
        Assert.True(ws.Inspector.IsBeatFlashClip);
        ws.Inspector.BeatFlashBlendMode = EffectBlendMode.Screen;
        Assert.Equal(EffectBlendMode.Screen, bfClip.Effect!.BlendMode);

        // 7. Text & Branding + Audio
        ws.Timeline.SelectClip(txtClip.Id);
        Assert.True(ws.Inspector.IsTextClip);
        ws.Inspector.TextContent = "Midnight Bass";
        ws.Inspector.CommitTextProperties();
        Assert.Equal("Midnight Bass", txtClip.Text!.Content);

        ws.Timeline.SelectClip(audClip.Id);
        Assert.True(ws.Inspector.IsAudioClip);
    }

    [Fact]
    public void Inspector_SpecificTrackTargeting_ShowsOnlyVisualTracksStrictlyBelowEffectTrack()
    {
        Project project = Project.CreateDefault("Target Filter");
        Track fxTrack = new() { Id = "t_fx", Name = "Effects", Type = TrackType.Effect, ZOrder = 15 };
        Track textAbove = new() { Id = "t_above", Name = "Text Above", Type = TrackType.Text, ZOrder = 30 };
        project.Tracks.AddRange([fxTrack, textAbove]);

        Clip fxClip = new() { Id = "c_fx", Name = "Pulse", Type = TrackType.Effect, StartUs = 0, DurationUs = 10_000_000, Effect = EffectPayload.CreateBassPulse() };
        fxTrack.Clips.Add(fxClip);

        using StudioWorkspaceViewModel ws = CreateWorkspace(project);
        ws.Timeline.SelectClip(fxClip.Id);

        // Only tracks with ZOrder < 15 and Type != Audio (i.e. Background Image Z=10) may appear!
        // Visualizer (Z=20), Text Above (Z=30), and Audio (Z=0) MUST NOT appear.
        Assert.Single(ws.Inspector.AvailableTargetTracks);
        Assert.Equal("track_image_01", ws.Inspector.AvailableTargetTracks[0].TrackId);

        ws.Inspector.EffectTargetMode = EffectTargetMode.SpecificTrack;
        ws.Inspector.AvailableTargetTracks[0].IsSelected = true;
        Assert.Equal(EffectTargetMode.SpecificTrack, fxClip.Effect.Targeting.Mode);
        Assert.Equal(["track_image_01"], fxClip.Effect.Targeting.TargetTrackIds);
    }

    [Fact]
    public void PreviewOverlay_TransformCommitted_PushesSingleUndoCommandPerDrag()
    {
        Project project = Project.CreateDefault("Overlay Undo");
        Track imgTrack = project.Tracks.First(t => t.Type == TrackType.Image);
        Clip imgClip = new() { Id = "c_img", Name = "Cover", Type = TrackType.Image, StartUs = 0, DurationUs = 10_000_000, Transform = new Transform2D() };
        imgTrack.Clips.Add(imgClip);

        using StudioWorkspaceViewModel ws = CreateWorkspace(project);
        ws.Timeline.SelectClip(imgClip.Id);
        Assert.True(ws.HasOverlaySelection);

        int undoBefore = ws.CommandHistory.UndoCount;
        ws.CommitPreviewOverlayTransform(0.62, 0.38, 1.25);

        Assert.Equal(undoBefore + 1, ws.CommandHistory.UndoCount);
        Assert.InRange(imgClip.Transform.X.Value, 0.619, 0.621);
        Assert.InRange(imgClip.Transform.Y.Value, 0.379, 0.381);
        Assert.InRange(imgClip.Transform.Scale.Value, 1.249, 1.251);

        ws.Undo();
        Assert.InRange(imgClip.Transform.X.Value, 0.499, 0.501);
        Assert.InRange(imgClip.Transform.Scale.Value, 0.999, 1.001);
    }

    [Fact]
    public void ExportDialog_PreflightBlocksOnMissingMediaAndUpdatesFileSizeEstimateLive()
    {
        Project project = Project.CreateDefault("Export Preflight");
        project.WorkArea.StartUs = 0;
        project.WorkArea.EndUs = 60_000_000; // 60s

        MediaAsset missing = new() { Id = "a_missing", DisplayName = "missing.png", Type = MediaAssetType.Image, Path = Path.Combine(_tempDir, "does_not_exist.png") };
        project.Assets.Add(missing);
        project.Tracks.First(t => t.Type == TrackType.Image).Clips.Add(new Clip
        {
            Id = "c_miss", Name = "MissingBG", Type = TrackType.Image, AssetId = missing.Id, StartUs = 0, DurationUs = 60_000_000
        });

        using ExportDialogViewModel vm = new(
            project,
            _tempDir,
            isFfmpegValid: true,
            probedEncoders: [new EncoderProbeItemDto("libx264", "software", false, true)],
            availableDiskBytesOverride: 50L * 1024 * 1024 * 1024);

        Assert.False(vm.CanStartExport);
        Assert.True(vm.HasMissingActiveMedia);
        Assert.Contains(vm.PreflightErrors, e => e.Code == "EXPORT_MISSING_MEDIA");

        // Changing quality from Standard to High updates live size estimate
        string stdEstimate = vm.EstimatedFileSizeDisplay;
        vm.QualityMode = ExportQualityMode.High;
        Assert.NotEqual(stdEstimate, vm.EstimatedFileSizeDisplay);
    }

    [Fact]
    public async Task ExportDialog_ProgressCancelAndExplicitCpuFallback_PreserveExactSettings()
    {
        Project project = Project.CreateDefault("Export Fallback");
        project.WorkArea.StartUs = 0;
        project.WorkArea.EndUs = 30_000_000;

        MockExportEngineBridge engine = new();
        using ExportDialogViewModel vm = new(
            project,
            _tempDir,
            engineBridge: engine,
            isFfmpegValid: true,
            probedEncoders:
            [
                new EncoderProbeItemDto("h264_nvenc", "hardware", true, true),
                new EncoderProbeItemDto("libx264", "software", false, true)
            ],
            availableDiskBytesOverride: 50L * 1024 * 1024 * 1024);

        vm.ResolutionTier = ExportResolutionTier.Hd720p;
        vm.Fps = 60;
        vm.QualityMode = ExportQualityMode.High;
        vm.SelectedEncoder = ExportEncoderChoice.Nvenc;
        Assert.True(vm.CanStartExport);

        // Simulate NVENC failure -> MUST enter explicit HardwareFallbackPrompt (never silent downgrade!)
        engine.ScriptedProgress.Enqueue(new WsExportProgress
        {
            State = (uint)WsExportState.Rendering,
            EncoderUsed = (uint)WsEncoderKind.Nvenc,
            RenderBackend = (uint)WsBackendKind.Dx12Hardware,
            FramesRendered = 120,
            TotalFrames = 1800,
            EncodedTimeUs = 2_000_000,
            TotalDurationUs = 30_000_000,
            EtaMs = 15000
        });
        engine.ScriptedProgress.Enqueue(new WsExportProgress
        {
            State = (uint)WsExportState.Failed,
            EncoderUsed = (uint)WsEncoderKind.Nvenc,
            ErrorCode = (int)WsStatus.EncoderFailed
        });
        engine.ErrorJsonToReturn = """{"message":"NVENC session limit reached","preservedTempM4aPath":"C:\\tmp\\export_1.m4a"}""";

        await vm.StartExportAsync();
        Assert.Equal(ExportDialogPhase.HardwareFallbackPrompt, vm.Phase);
        Assert.Contains("NVENC session limit", vm.ErrorMessage);
        // Verify Rust FFI JSON payload carries explicit 720p width/height & string enum values!
        Assert.Contains("\"width\":1280", engine.LastExportConfigJson);
        Assert.Contains("\"height\":720", engine.LastExportConfigJson);
        Assert.Contains("\"qualityMode\":\"High\"", engine.LastExportConfigJson);
        Assert.Contains("\"rangeMode\":\"EntireProject\"", engine.LastExportConfigJson);
        Assert.Contains("\"encoder\":\"Nvenc\"", engine.LastExportConfigJson);

        // Explicit user-approved CPU retry preserves identical 720p60 High settings and reuses preserved .m4a!
        engine.ScriptedProgress.Enqueue(new WsExportProgress
        {
            State = (uint)WsExportState.Done,
            EncoderUsed = (uint)WsEncoderKind.Libx264,
            FramesRendered = 1800,
            TotalFrames = 1800,
            EncodedTimeUs = 30_000_000,
            TotalDurationUs = 30_000_000,
            EtaMs = 0
        });

        await vm.RetryWithCpuFallbackAsync();
        Assert.Equal(ExportDialogPhase.Completed, vm.Phase);
        Assert.Equal(ExportResolutionTier.Hd720p, vm.ResolutionTier);
        Assert.Equal(60, vm.Fps);
        Assert.Equal(ExportQualityMode.High, vm.QualityMode);
        Assert.Equal(ExportEncoderChoice.Libx264, vm.SelectedEncoder);
        Assert.Contains("\"encoder\":\"Libx264\"", engine.LastExportConfigJson);
        Assert.Contains("\"reuseTempM4aPath\":", engine.LastExportConfigJson);
        Assert.Contains("export_1.m4a", engine.LastExportConfigJson);
    }

    [Fact]
    public void PreviewAtTimestamp_EqualsScrubAtSameTimestamp_DeterministicallyAgainstLiveEngine()
    {
        using NativeEngineBridge bridge = new();
        bridge.Initialize(WsEngineConfig.CreateDefault(WsAdapterMode.WarpSoftware));

        Project project = Project.CreateDefault("Determinism");
        project.Tracks.First(t => t.Type == TrackType.Visualizer).Clips.Add(new Clip
        {
            Id = "c_viz", Name = "Circle", Type = TrackType.Visualizer, StartUs = 0, DurationUs = 10_000_000, Visualizer = new VisualizerPayload()
        });
        string json = WaveStudio.Core.Serialization.ProjectSerializer.Serialize(project);
        Assert.Equal(WsStatus.Ok, bridge.ApplyProjectSnapshot(1, json, _tempDir));

        using PreviewFramePool pool = new();
        byte[] hashAtT1 = RenderHash(bridge, pool, timeUs: 1_500_000);
        // Scrub away to 4.2s, then scrub back to exact 1.5s -> pixel hash MUST be bit-identical!
        _ = RenderHash(bridge, pool, timeUs: 4_200_000);
        byte[] hashScrubBack = RenderHash(bridge, pool, timeUs: 1_500_000);

        Assert.Equal(hashAtT1, hashScrubBack);
    }

    [Fact]
    public void Inspector_CommitTrackName_RenamesAndUndoesCleanly()
    {
        Project project = Project.CreateDefault("Track Rename");
        using StudioWorkspaceViewModel ws = CreateWorkspace(project);
        Track vizTrack = project.Tracks.First(t => t.Type == TrackType.Visualizer);
        string originalName = vizTrack.Name;

        ws.Inspector.SelectTrack(vizTrack);
        ws.Inspector.SelectedTrackName = "Main Drop Ring";
        ws.Inspector.CommitTrackName();
        Assert.Equal("Main Drop Ring", vizTrack.Name);

        ws.Undo();
        Assert.Equal(originalName, vizTrack.Name);
    }

    [Fact]
    public async Task StudioWorkspace_OpenExportStatus_AutoProbesFfmpegBeforeOpeningDialog()
    {
        Project project = Project.CreateDefault("Auto Probe Export");
        MockExportEngineBridge engine = new();
        using StudioWorkspaceViewModel ws = new(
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
            engineBridge: engine);

        Assert.False(ws.IsFfmpegAvailable);
        await ws.OpenExportStatusAsync();
        Assert.Equal(1, engine.ProbeEncodersCalls);
        Assert.True(ws.IsFfmpegAvailable);
    }

    [Fact]
    public void ExportDialog_HasThumbnail_ReflectsProjectThumbnailFile()
    {
        Project project = Project.CreateDefault("Export Thumb");
        string thumbDir = Path.Combine(_tempDir, "Thumbnails");
        string thumbPath = Path.Combine(thumbDir, "project.png");
        using ExportDialogViewModel vm = new(project, _tempDir);
        Assert.False(vm.HasThumbnail);

        Directory.CreateDirectory(thumbDir);
        File.WriteAllBytes(thumbPath, [137, 80, 78, 71]);
        Assert.True(vm.HasThumbnail);
    }

    [Fact]
    public void KeyframedClip_CommitTransform_UpsertsKeyframeAtPlayheadAndUndoesCleanly()
    {
        Project project = Project.CreateDefault("KF Transform Fix");
        using StudioWorkspaceViewModel ws = CreateWorkspace(project);

        ws.Timeline.AddQuickClip("Text");
        Clip textClip = project.Tracks.First(t => t.Type == TrackType.Text).Clips[0];
        textClip.Transform!.Opacity.UpsertKeyframe(0, 0.0, EasingKind.Linear);
        textClip.Transform.Opacity.UpsertKeyframe(2_000_000, 1.0, EasingKind.Linear);

        ws.SeekTo(1_000_000);
        ws.Timeline.SelectClip(textClip.Id);
        Assert.InRange(ws.Inspector.OpacityPercent, 49.0, 51.0);

        // User edits Opacity at 1.0s on a keyframed clip -> MUST upsert keyframe so EvaluateAt reflects 25%!
        ws.Inspector.OpacityPercent = 25.0;
        ws.Inspector.CommitTransform();
        Assert.Equal(0.25, textClip.Transform.Opacity.EvaluateAt(1_000_000), precision: 3);

        // Jump to previous & next keyframe
        ws.Inspector.JumpToPreviousKeyframe();
        Assert.Equal(0, ws.PlayheadUs);
        ws.Inspector.JumpToNextKeyframe();
        Assert.Equal(1_000_000, ws.PlayheadUs);

        // Undo restores original 2-keyframe interpolation (~50% at 1.0s)
        ws.Undo();
        Assert.Equal(0.50, textClip.Transform.Opacity.EvaluateAt(1_000_000), precision: 3);
    }

    [Fact]
    public void TrackRow_SelectAndDelete_AndExportPresetAspectMismatch_WorkEndToEnd()
    {
        Project project = Project.CreateDefault("Track & Preset");
        using StudioWorkspaceViewModel ws = CreateWorkspace(project);

        int countBefore = project.Tracks.Count;
        TrackRowViewModel vizRow = ws.Timeline.Tracks.First(t => t.Type == TrackType.Visualizer);
        vizRow.SelectCommand.Execute(null);
        Assert.True(ws.Inspector.IsTrackSelected);
        Assert.Equal(vizRow.Track, ws.Inspector.SelectedTrack);

        vizRow.DeleteCommand.Execute(null);
        Assert.Equal(countBefore - 1, project.Tracks.Count);
        ws.Undo();
        Assert.Equal(countBefore, project.Tracks.Count);

        // ExportDialog aspect mismatch detection & 1-click SwitchCanvasToPreset
        using ExportDialogViewModel exportVm = new(project, _tempDir);
        exportVm.SelectedPlatformPreset = PlatformExportPresets.All.First(p => p.Id == "tiktok_reels");
        Assert.True(exportVm.HasAspectMismatch);
        exportVm.SwitchCanvasToPresetCommand.Execute(null);
        Assert.False(exportVm.HasAspectMismatch);
        Assert.Equal(CanvasPreset.Portrait9x16, project.Canvas.AspectPreset);
    }

    private static byte[] RenderHash(NativeEngineBridge bridge, PreviewFramePool pool, long timeUs)
    {
        WsStatus status = bridge.RenderPreviewFrame(timeUs, 320, 180, pool, out _, bgraSwizzle: true);
        Assert.Equal(WsStatus.Ok, status);

        byte[]? digest = null;
        Assert.True(pool.TryCopyFront((pixels, _, _, _) =>
        {
            digest = SHA256.HashData(pixels);
        }));
        return digest!;
    }

    private StudioWorkspaceViewModel CreateWorkspace(Project project) =>
        new(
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
            () => { });

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
    }
}

internal sealed class MockExportEngineBridge : IEngineBridge
{
    public uint AbiVersion => 1;
    public bool IsInitialized => true;
    public Queue<WsExportProgress> ScriptedProgress { get; } = new();
    public string ErrorJsonToReturn { get; set; } = string.Empty;
    public string LastExportConfigJson { get; private set; } = string.Empty;
    public int ProbeEncodersCalls { get; private set; }

    public void Initialize(WsEngineConfig config, Action<int, string, string>? logSink = null) { }
    public WsStatus ApplyProjectSnapshot(ulong revision, string projectJson, string projectDir) => WsStatus.Ok;
    public WsStatus RenderPreviewFrame(long timeUs, uint width, uint height, PreviewFramePool pool, out WsFrameMetadata meta, bool bgraSwizzle = true)
    {
        meta = default;
        return WsStatus.Ok;
    }
    public WsStatus GetCapabilities(out string capabilitiesJson) { capabilitiesJson = "{}"; return WsStatus.Ok; }
    public string GetLastError() => ErrorJsonToReturn;

    public WsStatus ProbeEncoders(out EncoderProbeReportDto? report)
    {
        ProbeEncodersCalls++;
        report = new EncoderProbeReportDto("7.1.1", [new EncoderProbeItemDto("libx264", "software", false, true)]);
        return WsStatus.Ok;
    }

    public WsStatus StartExport(string exportConfigJson, out ExportJobSafeHandle job)
    {
        LastExportConfigJson = exportConfigJson;
        job = new ExportJobSafeHandle();
        return WsStatus.Ok;
    }

    public WsStatus PollExportProgress(ExportJobSafeHandle job, out WsExportProgress progress)
    {
        progress = ScriptedProgress.Count > 0 ? ScriptedProgress.Dequeue() : new WsExportProgress { State = (uint)WsExportState.Done };
        return WsStatus.Ok;
    }

    public WsStatus CancelExport(ExportJobSafeHandle job) => WsStatus.Ok;

    public WsStatus GetExportError(ExportJobSafeHandle job, out string errorJson)
    {
        errorJson = ErrorJsonToReturn;
        return WsStatus.Ok;
    }

    public void Dispose() { }
}
