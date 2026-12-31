using System.Xml.Linq;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Models;
using WaveStudio.ViewModels;
using Xunit;

namespace WaveStudio.Tests.ViewModels;

public sealed class UiRedesignTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static async Task<(TestHubHarness Harness, StudioWorkspaceViewModel Workspace)> CreateWorkspaceAsync(
        string name = "Redesign QA Project",
        CanvasPreset preset = CanvasPreset.Landscape16x9)
    {
        TestHubHarness harness = new();
        harness.Dialogs.NewProjectHandler = vm =>
        {
            vm.ProjectName = name;
            vm.ParentDirectory = @"C:\Projects";
            vm.SelectedPreset = preset;
            vm.SelectedFps = 60;
            return true;
        };

        await harness.MainVm.InitializeAsync();
        await harness.MainVm.Hub.NewProjectCommand.ExecuteAsync(null);
        Assert.NotNull(harness.MainVm.ActiveWorkspace);
        return (harness, harness.MainVm.ActiveWorkspace!);
    }

    [Fact]
    public async Task WorkspaceModeSwitching_SyncsKeyframeTimelineDrawerCleanly()
    {
        (_, StudioWorkspaceViewModel ws) = await CreateWorkspaceAsync();

        // Default is Visualizer mode with Keyframe Timeline collapsed.
        Assert.Equal(StudioWorkspaceMode.Visualizer, ws.ActiveWorkspaceMode);
        Assert.True(ws.IsVisualizerMode);
        Assert.False(ws.IsAnimationMode);
        Assert.False(ws.Layout.IsKeyframeTimelineExpanded);

        // Switching to Animation expands Keyframe Timeline drawer and selects Inspector tab.
        ws.Inspector.SelectInspectorTabCommand.Execute(InspectorTab.Effects);
        Assert.True(ws.Inspector.IsEffectsTab);

        ws.SetWorkspaceModeCommand.Execute(StudioWorkspaceMode.Animation);
        Assert.Equal(StudioWorkspaceMode.Animation, ws.ActiveWorkspaceMode);
        Assert.True(ws.IsAnimationMode);
        Assert.False(ws.IsVisualizerMode);
        Assert.True(ws.Layout.IsKeyframeTimelineExpanded);
        Assert.True(ws.Inspector.IsInspectorTab);

        // Switching back to Visualizer collapses Keyframe Timeline drawer cleanly.
        ws.SetWorkspaceModeCommand.Execute(StudioWorkspaceMode.Visualizer);
        Assert.Equal(StudioWorkspaceMode.Visualizer, ws.ActiveWorkspaceMode);
        Assert.True(ws.IsVisualizerMode);
        Assert.False(ws.Layout.IsKeyframeTimelineExpanded);

        // Toggling Layout.IsKeyframeTimelineExpanded directly also synchronizes ActiveWorkspaceMode.
        ws.Layout.ToggleKeyframeTimelineCommand.Execute(null);
        Assert.True(ws.Layout.IsKeyframeTimelineExpanded);
        Assert.Equal(StudioWorkspaceMode.Animation, ws.ActiveWorkspaceMode);

        ws.Layout.ToggleKeyframeTimelineCommand.Execute(null);
        Assert.False(ws.Layout.IsKeyframeTimelineExpanded);
        Assert.Equal(StudioWorkspaceMode.Visualizer, ws.ActiveWorkspaceMode);
    }

    [Fact]
    public async Task LeftNavSections_All9SectionsUpdateActiveSectionTitleAndFlags()
    {
        (_, StudioWorkspaceViewModel ws) = await CreateWorkspaceAsync();

        (LeftNavSection Section, string ExpectedTitle, Func<StudioWorkspaceViewModel, bool> Flag)[] cases =
        [
            (LeftNavSection.Project, "Project Overview", w => w.IsProjectSection),
            (LeftNavSection.Assets, "Media Assets", w => w.IsAssetsSection),
            (LeftNavSection.Presets, "Visualizer Presets", w => w.IsPresetsSection),
            (LeftNavSection.Visualizers, "Visualizers", w => w.IsVisualizersSection),
            (LeftNavSection.Effects, "Effects", w => w.IsEffectsSection),
            (LeftNavSection.Text, "Text & Lyrics", w => w.IsTextSection),
            (LeftNavSection.Elements, "Design Elements", w => w.IsElementsSection),
            (LeftNavSection.Transitions, "Transitions", w => w.IsTransitionsSection),
            (LeftNavSection.Audio, "Audio & Mix", w => w.IsAudioSection)
        ];

        // Collapse left panel first to verify SelectNavSection re-expands it.
        ws.Layout.ToggleLeftPanelCommand.Execute(null);
        Assert.True(ws.Layout.IsLeftCollapsed);

        foreach ((LeftNavSection section, string expectedTitle, Func<StudioWorkspaceViewModel, bool> flag) in cases)
        {
            ws.SelectNavSectionCommand.Execute(section);

            Assert.Equal(section, ws.ActiveNavSection);
            Assert.Equal(expectedTitle, ws.ActiveSectionTitle);
            Assert.Equal(section.ToString(), ws.Layout.LeftActiveTab);
            Assert.True(ws.Layout.IsLeftExpanded);
            Assert.True(flag(ws));

            // Exactly one section flag must be true at a time.
            int activeFlagCount = cases.Count(c => c.Flag(ws));
            Assert.Equal(1, activeFlagCount);
        }
    }

    [Fact]
    public async Task PresetBrowser_SearchCategoryFilterFavoriteShuffleElementsAndTransitionsWithUndoRedo()
    {
        (_, StudioWorkspaceViewModel ws) = await CreateWorkspaceAsync();

        Assert.NotEmpty(ws.FilteredPresets);
        Assert.True(ws.IsPresetCategoryAll);

        // Category filtering: Circle, Spectrum, Waveform, All
        ws.SelectPresetCategoryCommand.Execute("Circle");
        Assert.True(ws.IsPresetCategoryCircle);
        Assert.NotEmpty(ws.FilteredPresets);
        Assert.All(ws.FilteredPresets, item => Assert.Equal("Circle", item.Category));

        ws.SelectPresetCategoryCommand.Execute("Spectrum");
        Assert.True(ws.IsPresetCategorySpectrum);
        Assert.NotEmpty(ws.FilteredPresets);
        Assert.All(ws.FilteredPresets, item => Assert.Equal("Spectrum", item.Category));

        ws.SelectPresetCategoryCommand.Execute("Waveform");
        Assert.True(ws.IsPresetCategoryWaveform);
        Assert.NotEmpty(ws.FilteredPresets);
        Assert.All(ws.FilteredPresets, item => Assert.Equal("Waveform", item.Category));

        ws.SelectPresetCategoryCommand.Execute("All");
        Assert.True(ws.IsPresetCategoryAll);
        int allCount = ws.FilteredPresets.Count;
        Assert.True(allCount >= 6);

        // Search filtering
        ws.PresetSearchQuery = "Dual Spectrum";
        Assert.Single(ws.FilteredPresets);
        Assert.Equal("Dual Spectrum", ws.FilteredPresets[0].Name);

        // Favorite toggle persists across RefreshPresets and filters cleanly under Favorites
        PresetLibraryItemViewModel dualSpec = ws.FilteredPresets[0];
        bool initialFav = dualSpec.IsFavorite;
        if (initialFav)
        {
            dualSpec.ToggleFavoriteCommand.Execute(null);
        }

        Assert.False(dualSpec.IsFavorite);
        dualSpec.ToggleFavoriteCommand.Execute(null);
        Assert.True(dualSpec.IsFavorite);

        ws.PresetSearchQuery = string.Empty;
        ws.RefreshPresetsCommand.Execute(null);
        PresetLibraryItemViewModel? refreshedDualSpec = ws.FilteredPresets.FirstOrDefault(p => p.Id == dualSpec.Id);
        Assert.NotNull(refreshedDualSpec);
        Assert.True(refreshedDualSpec!.IsFavorite);

        ws.SelectPresetCategoryCommand.Execute("Favorites");
        Assert.True(ws.IsPresetCategoryFavorites);
        Assert.Contains(ws.FilteredPresets, p => p.Id == dualSpec.Id);

        // Clean up user favorite state so local disk stays untouched
        refreshedDualSpec.ToggleFavoriteCommand.Execute(null);
        Assert.DoesNotContain(ws.FilteredPresets, p => p.Id == dualSpec.Id);
        ws.SelectPresetCategoryCommand.Execute("All");

        // Shuffle applies a preset clip and selects it
        int clipCountBeforeShuffle = ws.Project.Tracks.Sum(t => t.Clips.Count);
        ws.ShuffleApplyPresetCommand.Execute(null);
        Assert.Equal(clipCountBeforeShuffle + 1, ws.Project.Tracks.Sum(t => t.Clips.Count));
        Assert.NotNull(ws.Inspector.SelectedClip);

        // Elements: ProgressBar, RoundedFrame, Watermark
        ws.AddProgressBarElementCommand.Execute(null);
        Assert.Equal("Progress Bar", ws.Inspector.SelectedClip?.Name);
        Assert.Equal(TrackType.Visualizer, ws.Inspector.SelectedClip?.Type);

        ws.AddRoundedFrameElementCommand.Execute(null);
        Assert.Equal("Rounded Frame", ws.Inspector.SelectedClip?.Name);
        Assert.Equal(TrackType.Visualizer, ws.Inspector.SelectedClip?.Type);

        ws.AddWatermarkElementCommand.Execute(null);
        Assert.Equal("Watermark", ws.Inspector.SelectedClip?.Name);
        Assert.Equal(TrackType.Text, ws.Inspector.SelectedClip?.Type);

        // Transitions: ApplyFadeInTransition + ApplyFadeOutTransition create real v2 transform.opacity keyframes with Undo/Redo
        Clip watermarkClip = ws.Inspector.SelectedClip!;
        Assert.Null(watermarkClip.Animation?.GetTrack("transform.opacity"));

        ws.ApplyFadeInTransitionCommand.Execute(null);
        AnimationTrack? opacityTrack = watermarkClip.Animation?.GetTrack("transform.opacity");
        Assert.NotNull(opacityTrack);
        Assert.Equal(2, opacityTrack!.Keyframes.Count);
        Assert.Equal(0L, opacityTrack.Keyframes[0].TimeUs);
        Assert.Equal(0.0, opacityTrack.Keyframes[0].Value.FloatValue ?? -1.0, 3);
        Assert.Equal(1.0, opacityTrack.Keyframes[1].Value.FloatValue ?? -1.0, 3);

        // Undo Fade In removes the keyframes cleanly
        Assert.True(ws.CanUndo);
        ws.Undo();
        AnimationTrack? afterUndoFadeIn = watermarkClip.Animation?.GetTrack("transform.opacity");
        Assert.True(afterUndoFadeIn is null || afterUndoFadeIn.Keyframes.Count == 0);

        // Redo Fade In restores them cleanly
        Assert.True(ws.CanRedo);
        ws.Redo();
        opacityTrack = watermarkClip.Animation?.GetTrack("transform.opacity");
        Assert.NotNull(opacityTrack);
        Assert.Equal(2, opacityTrack!.Keyframes.Count);

        // Apply Fade Out adds fade-out keyframes at clip tail (with Undo/Redo)
        ws.ApplyFadeOutTransitionCommand.Execute(null);
        opacityTrack = watermarkClip.Animation?.GetTrack("transform.opacity");
        Assert.NotNull(opacityTrack);
        Assert.True(opacityTrack!.Keyframes.Count >= 4);
        Assert.Equal(0.0, opacityTrack.Keyframes[^1].Value.FloatValue ?? -1.0, 3);

        ws.Undo();
        Assert.Equal(2, watermarkClip.Animation!.GetTrack("transform.opacity")!.Keyframes.Count);
        ws.Redo();
        Assert.True(watermarkClip.Animation!.GetTrack("transform.opacity")!.Keyframes.Count >= 4);
    }

    [Fact]
    public async Task RightInspector_TabsEffectsStackPixelPosKeyframesCurvePresetsAndOverlayRotationUndoRedo()
    {
        (_, StudioWorkspaceViewModel ws) = await CreateWorkspaceAsync();

        // 3-tab switching
        Assert.True(ws.Inspector.IsInspectorTab);
        ws.Inspector.SelectInspectorTabCommand.Execute(InspectorTab.Effects);
        Assert.True(ws.Inspector.IsEffectsTab);
        Assert.False(ws.Inspector.IsInspectorTab);
        Assert.False(ws.Inspector.IsAudioReactivityTab);

        ws.Inspector.SelectInspectorTabCommand.Execute(InspectorTab.AudioReactivity);
        Assert.True(ws.Inspector.IsAudioReactivityTab);
        Assert.False(ws.Inspector.IsEffectsTab);

        ws.Inspector.SelectInspectorTabCommand.Execute(InspectorTab.Inspector);
        Assert.True(ws.Inspector.IsInspectorTab);

        // CompositionEffects stack: Add BassPulse & Glow, toggle enable, reorder up/down, reset, delete
        Assert.Empty(ws.Inspector.CompositionEffects);
        Assert.False(ws.Inspector.HasCompositionEffects);

        ws.Inspector.AddEffectToCompositionCommand.Execute("BassPulse");
        ws.Inspector.AddEffectToCompositionCommand.Execute("Glow");
        Assert.True(ws.Inspector.HasCompositionEffects);
        Assert.Equal(2, ws.Inspector.CompositionEffects.Count);
        // Ordered by ZOrder descending -> Glow (added second, higher Z) is index 0, BassPulse is index 1.
        Assert.Equal(EffectKind.Glow, ws.Inspector.CompositionEffects[0].Kind);
        Assert.Equal(EffectKind.BassPulse, ws.Inspector.CompositionEffects[1].Kind);

        // Toggle enable on Glow
        EffectStackItemViewModel glowItem = ws.Inspector.CompositionEffects[0];
        Assert.True(glowItem.IsEnabled);
        glowItem.ToggleEnabledCommand.Execute(null);
        Assert.False(ws.Inspector.CompositionEffects[0].IsEnabled);

        // Reorder Glow down -> BassPulse becomes index 0, Glow becomes index 1
        ws.Inspector.CompositionEffects[0].MoveDownCommand.Execute(null);
        Assert.Equal(EffectKind.BassPulse, ws.Inspector.CompositionEffects[0].Kind);
        Assert.Equal(EffectKind.Glow, ws.Inspector.CompositionEffects[1].Kind);

        // Reorder Glow back up -> Glow is index 0 again
        ws.Inspector.CompositionEffects[1].MoveUpCommand.Execute(null);
        Assert.Equal(EffectKind.Glow, ws.Inspector.CompositionEffects[0].Kind);

        // Modify Glow parameter then Reset via stack item
        ws.Inspector.CompositionEffects[0].SelectCommand.Execute(null);
        ws.Inspector.GlowIntensity = 2.4;
        ws.Inspector.CommitEffectPropertiesCommand.Execute(null);
        Assert.Equal(2.4, ws.Inspector.SelectedClip!.Effect!.Intensity?.Value ?? 0.0, 2);

        ws.Inspector.CompositionEffects[0].ResetCommand.Execute(null);
        Assert.Equal(0.85, ws.Inspector.SelectedClip!.Effect!.Intensity?.Value ?? 0.0, 2);

        // Delete Glow from stack
        ws.Inspector.CompositionEffects[0].DeleteCommand.Execute(null);
        Assert.Single(ws.Inspector.CompositionEffects);
        Assert.Equal(EffectKind.BassPulse, ws.Inspector.CompositionEffects[0].Kind);

        // Add a Visualizer clip to test pixel-space PosXPx/PosYPx, keyframe toggles, curve presets, and overlay rotation
        ws.Timeline.AddQuickClipCommand.Execute("waveform");
        Clip vizClip = ws.Inspector.SelectedClip!;
        Assert.Equal(TrackType.Visualizer, vizClip.Type);

        // Pixel-space PosXPx / PosYPx sync on 1920x1080 canvas
        Assert.Equal(960.0, ws.Inspector.PosXPx, 1);
        Assert.Equal(540.0, ws.Inspector.PosYPx, 1);

        ws.Inspector.PosXPx = 480.0;
        ws.Inspector.PosYPx = 270.0;
        Assert.Equal(0.25, ws.Inspector.PosX, 4);
        Assert.Equal(0.25, ws.Inspector.PosY, 4);

        ws.Inspector.PosX = 0.75;
        ws.Inspector.PosY = 0.5;
        Assert.Equal(1440.0, ws.Inspector.PosXPx, 1);
        Assert.Equal(540.0, ws.Inspector.PosYPx, 1);

        // Per-property keyframe toggles
        ws.SeekTo(1_000_000L);
        Assert.False(ws.Inspector.IsPositionKeyed);
        ws.Inspector.TogglePropertyKeyframeCommand.Execute("transform.position");
        Assert.True(ws.Inspector.IsPositionKeyed);
        Assert.True(ws.Inspector.HasPositionKeyframes);

        ws.Inspector.TogglePropertyKeyframeCommand.Execute("rotation");
        Assert.True(ws.Inspector.IsRotationKeyed);
        Assert.True(ws.Inspector.HasRotationKeyframes);

        // SelectCurvePresetCommand across all 6 presets (Linear..CustomBezier)
        ws.Inspector.SelectCurvePresetCommand.Execute("Linear");
        Assert.True(ws.Inspector.IsCurveLinear);

        ws.Inspector.SelectCurvePresetCommand.Execute("EaseIn");
        Assert.True(ws.Inspector.IsCurveEaseIn);

        ws.Inspector.SelectCurvePresetCommand.Execute("EaseOut");
        Assert.True(ws.Inspector.IsCurveEaseOut);

        ws.Inspector.SelectCurvePresetCommand.Execute("EaseInOut");
        Assert.True(ws.Inspector.IsCurveEaseInOut);

        ws.Inspector.SelectCurvePresetCommand.Execute("Hold");
        Assert.True(ws.Inspector.IsCurveHold);

        ws.Inspector.SelectCurvePresetCommand.Execute("CustomBezier");
        Assert.True(ws.Inspector.IsCurveCustomBezier);

        // Toggle position & rotation keyframes off at playhead
        ws.Inspector.TogglePropertyKeyframeCommand.Execute("transform.position");
        Assert.False(ws.Inspector.IsPositionKeyed);
        ws.Inspector.TogglePropertyKeyframeCommand.Execute("rotation");
        Assert.False(ws.Inspector.IsRotationKeyed);

        // CommitOverlayTransform with real Rotation + Undo/Redo (static mode)
        ws.SeekTo(2_000_000L);
        ws.CommitOverlayTransform(0.62, 0.44, 1.35, 27.5);
        Assert.Equal(0.62, ws.OverlayX, 2);
        Assert.Equal(0.44, ws.OverlayY, 2);
        Assert.Equal(1.35, ws.OverlayScale, 2);
        Assert.Equal(27.5, ws.OverlayRotationDeg, 1);
        Assert.Equal(27.5, ws.Inspector.RotationDegrees, 1);

        ws.Undo();
        Assert.Equal(0.0, ws.OverlayRotationDeg, 1);
        Assert.Equal(0.0, ws.Inspector.RotationDegrees, 1);

        ws.Redo();
        Assert.Equal(27.5, ws.OverlayRotationDeg, 1);
        Assert.Equal(27.5, ws.Inspector.RotationDegrees, 1);

        // Also verify Auto-Key CommitOverlayTransform records a real v2 rotation keyframe with Undo/Redo
        ws.Inspector.Animation.IsAutoKeyframeEnabled = true;
        ws.SeekTo(3_000_000L);
        ws.CommitOverlayTransform(0.55, 0.46, 1.15, 45.0);
        Assert.Equal(45.0, ws.OverlayRotationDeg, 1);
        Assert.True(ws.Inspector.IsRotationKeyed);
        ws.Undo();
        Assert.Equal(27.5, ws.OverlayRotationDeg, 1);
        ws.Redo();
        Assert.Equal(45.0, ws.OverlayRotationDeg, 1);
    }

    [Fact]
    public async Task Timeline_TrackNumberIsSelectedHasFxBadgeAndCollectClipKeyframeLocalTimesUs()
    {
        (_, StudioWorkspaceViewModel ws) = await CreateWorkspaceAsync();

        // Build 3 tracks: Visualizer (bottom), Text (middle), Effect BassPulse (top)
        ws.Timeline.AddQuickClipCommand.Execute("waveform");
        string vizClipId = ws.Timeline.SelectedClipId!;
        ws.Timeline.AddQuickClipCommand.Execute("text");
        ws.Inspector.AddEffectToCompositionCommand.Execute("BassPulse");
        string effectClipId = ws.Timeline.SelectedClipId!;

        Assert.True(ws.Timeline.Tracks.Count >= 3);

        // TrackNumber is 1..N sequentially top-to-bottom (ZOrder descending)
        for (int i = 0; i < ws.Timeline.Tracks.Count; i++)
        {
            Assert.Equal(i + 1, ws.Timeline.Tracks[i].TrackNumber);
        }

        // Effect track is selected and has HasFxBadge; tracks below targeted by AllBelow also have HasFxBadge!
        TrackRowViewModel effectRow = ws.Timeline.Tracks.First(t => t.Type == TrackType.Effect);
        Assert.True(effectRow.IsSelected);
        Assert.True(effectRow.HasFxBadge);

        TrackRowViewModel vizRow = ws.Timeline.Tracks.First(t => t.Type == TrackType.Visualizer);
        Assert.False(vizRow.IsSelected);
        Assert.True(vizRow.IsTargetedBySelectedEffect);
        Assert.True(vizRow.HasFxBadge);

        // Selecting the visualizer clip switches IsSelected cleanly
        ws.Timeline.SelectClip(vizClipId);
        Assert.True(ws.Timeline.Tracks.First(t => t.Id == vizRow.Id).IsSelected);
        Assert.False(ws.Timeline.Tracks.First(t => t.Id == effectRow.Id).IsSelected);
        // Effect track itself always retains HasFxBadge even when not selected
        Assert.True(ws.Timeline.Tracks.First(t => t.Id == effectRow.Id).HasFxBadge);
        Assert.False(string.IsNullOrWhiteSpace(effectClipId));

        // CollectClipKeyframeLocalTimesUs collects BOTH v2 Clip.Animation tracks and legacy ModulatedFloat channels, deduplicated & sorted
        Clip testClip = new()
        {
            Id = "clip_kf_merge",
            Name = "Animated Clip",
            Type = TrackType.Visualizer,
            StartUs = 0,
            DurationUs = 10_000_000L,
            Transform = new Transform2D(),
            Animation = new ClipAnimation()
        };

        // Legacy keyframes at 3s and 1s (overlapping 1s with v2)
        testClip.Transform.X.UpsertKeyframe(3_000_000L, 0.7);
        testClip.Transform.Opacity.UpsertKeyframe(1_000_000L, 0.5);

        // v2 keyframes at 0s, 1s (duplicate), 5s
        Assert.True(PropertyRegistry.TryGet("transform.position", out PropertyDefinition posDef));
        AnimationTrack v2Pos = testClip.Animation.GetOrCreateTrack(posDef);
        v2Pos.UpsertKeyframe(5_000_000L, AnimationValue.FromVector2(0.8, 0.5));
        v2Pos.UpsertKeyframe(0L, AnimationValue.FromVector2(0.5, 0.5));
        v2Pos.UpsertKeyframe(1_000_000L, AnimationValue.FromVector2(0.6, 0.5));

        IReadOnlyList<long>? merged = TimelineViewModel.CollectClipKeyframeLocalTimesUs(testClip);
        Assert.NotNull(merged);
        Assert.Equal([0L, 1_000_000L, 3_000_000L, 5_000_000L], merged!);
        Assert.Null(TimelineViewModel.CollectClipKeyframeLocalTimesUs(null));
    }

    [Fact]
    public void DarkAndLightThemes_HaveFullTokenParityAndAllRedesignTokens()
    {
        string themesDir = FindThemesDirectory();
        HashSet<string> darkKeys = ExtractKeys(Path.Combine(themesDir, "Tokens.Dark.xaml"));
        HashSet<string> lightKeys = ExtractKeys(Path.Combine(themesDir, "Tokens.Light.xaml"));

        Assert.True(darkKeys.Count >= 120, $"Expected >= 120 theme tokens in Tokens.Dark.xaml, found {darkKeys.Count}.");
        Assert.True(lightKeys.Count >= 120, $"Expected >= 120 theme tokens in Tokens.Light.xaml, found {lightKeys.Count}.");

        Assert.Empty(darkKeys.Except(lightKeys, StringComparer.Ordinal));
        Assert.Empty(lightKeys.Except(darkKeys, StringComparer.Ordinal));

        string[] redesignTokens =
        [
            "Surface.NavRail",
            "Surface.Card",
            "Surface.TrackSelected",
            "Accent.Glow",
            "Keyframe.Diamond",
            "Keyframe.Selected",
            "Keyframe.Hold",
            "Keyframe.AutoKeyActive",
            "Keyframe.CurveStroke",
            "Keyframe.CurveHandle",
            "Keyframe.RowActive"
        ];

        foreach (string token in redesignTokens)
        {
            Assert.Contains(token, darkKeys);
            Assert.Contains($"Color.{token}", darkKeys);
            Assert.Contains(token, lightKeys);
            Assert.Contains($"Color.{token}", lightKeys);
        }
    }

    [Fact]
    public async Task MasterVolumeAndMute_IsolatePreviewMonitorFromProjectModelAndExportSnapshot()
    {
        (_, StudioWorkspaceViewModel ws) = await CreateWorkspaceAsync();

        Track audioTrack = new()
        {
            Id = "trk_audio_iso",
            Name = "Music",
            Type = TrackType.Audio,
            ZOrder = 0,
            IsMuted = false,
            Clips =
            [
                new Clip
                {
                    Id = "clp_audio_iso",
                    Name = "Song.mp3",
                    Type = TrackType.Audio,
                    StartUs = 0,
                    DurationUs = 60_000_000L,
                    Volume = 0.9
                }
            ]
        };
        ws.Project.Tracks.Add(audioTrack);
        ws.IsDirty = false;

        // Lower preview volume and mute monitor
        ws.MasterVolume = 0.25;
        Assert.Equal(0.9, audioTrack.Clips[0].Volume ?? -1.0, 4);
        Assert.False(audioTrack.IsMuted);
        Assert.False(ws.IsDirty);

        string previewJson = ws.BuildEngineSnapshotJson(ignoreMonitorGain: false);
        Assert.Contains("0.225", previewJson); // 0.9 * 0.25

        string exportJson = ws.BuildEngineSnapshotJson(ignoreMonitorGain: true);
        Assert.Contains("0.9", exportJson);

        ws.ToggleMasterMuteCommand.Execute(null);
        Assert.True(ws.IsMasterMuted);
        Assert.False(audioTrack.IsMuted); // Project track remains unmuted!
        Assert.Equal(0.9, audioTrack.Clips[0].Volume ?? -1.0, 4);

        string mutedPreviewJson = ws.BuildEngineSnapshotJson(ignoreMonitorGain: false);
        Assert.Contains("\"isMuted\": true", mutedPreviewJson);

        string unmutedExportJson = ws.BuildEngineSnapshotJson(ignoreMonitorGain: true);
        Assert.Contains("\"isMuted\": false", unmutedExportJson);
    }

    [Fact]
    public async Task LiveTransformScrubOverlayScaleXYAndV2HitTesting_StaySynchronized()
    {
        (_, StudioWorkspaceViewModel ws) = await CreateWorkspaceAsync();

        ws.Timeline.AddQuickClipCommand.Execute("waveform");
        Clip clip = ws.Inspector.SelectedClip!;
        Assert.NotNull(clip);

        // Animate clip position via v2 keyframes (moves from 0.2 -> 0.8 across 4s) and rotate 45 deg
        ws.SeekTo(0);
        ws.Inspector.Animation.IsAutoKeyframeEnabled = true;
        ws.CommitOverlayTransform(0.2, 0.3, 1.0, 0.0, 1.0);
        ws.SeekTo(4_000_000L);
        ws.CommitOverlayTransform(0.8, 0.7, 1.4, 45.0, 0.75);

        // Non-uniform ScaleY persisted cleanly
        Assert.Equal(1.4, ws.OverlayScale, 2);
        Assert.Equal(0.75, ws.OverlayScaleY, 2);
        Assert.Equal(140.0, ws.Inspector.ScaleXPercent, 1);
        Assert.Equal(75.0, ws.Inspector.ScaleYPercent, 1);
        Assert.False(ws.Inspector.LinkScaleXY);

        // Live scrub updates v2 animation tracks + Overlay properties before commit
        ws.Inspector.RotationDegrees = 60.0;
        ws.Inspector.AnchorX = 0.25;
        ws.Inspector.SkewXDegrees = 12.0;
        ws.PreviewTransformSlidersLive();
        Assert.Equal(60.0, ws.OverlayRotationDeg, 1);
        Assert.Equal(0.25, clip.Transform!.AnchorX, 2);
        Assert.Equal(12.0, clip.Transform!.SkewX, 1);

        ws.CommitTransformFromInspector();
        Assert.Equal(60.0, ws.OverlayRotationDeg, 1);

        // Direct click-to-select at animated v2 position (0.8, 0.7) selects the clip!
        ws.Timeline.SelectClip(null);
        Assert.Null(ws.Inspector.SelectedClip);
        ws.SelectVisualClipAtNormalizedPoint(0.8, 0.7);
        Assert.Equal(clip.Id, ws.Inspector.SelectedClip?.Id);

        // Nudge moves from animated v2 position (0.8, 0.7) rather than snapping back to static default (0.5, 0.5)
        Assert.True(ws.NudgeSelectedClip(0.05, -0.05));
        Assert.Equal(0.85, ws.OverlayX, 2);
        Assert.Equal(0.65, ws.OverlayY, 2);
        Assert.Equal(0.75, ws.OverlayScaleY, 2);

        // Off-canvas pixel coordinate entry works cleanly (e.g. -240px -> X = -0.125 on 1920px canvas)
        ws.Inspector.PosXPx = -240.0;
        Assert.Equal(-0.125, ws.Inspector.PosX, 3);
    }

    [Fact]
    public void PresetFavorites_PersistAtomicallyToDisk()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ws-fav-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string favPath = Path.Combine(tempDir, "preset-favorites.json");
            Assert.Empty(WaveStudio.Core.Presets.CreatorPresetLibrary.LoadFavoriteIds(favPath));

            WaveStudio.Core.Presets.CreatorPresetLibrary.SaveFavoriteIds(["builtin-neon-circle", "builtin-dual-spectrum"], favPath);
            HashSet<string> loaded = WaveStudio.Core.Presets.CreatorPresetLibrary.LoadFavoriteIds(favPath);
            Assert.Equal(2, loaded.Count);
            Assert.Contains("builtin-neon-circle", loaded);
            Assert.Contains("builtin-dual-spectrum", loaded);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ViewsXaml_NeverUseRawToggleOrRadioButtonWithOneWayIsChecked()
    {
        string viewsDir = Path.Combine(Directory.GetParent(FindThemesDirectory())!.FullName, "Views");
        foreach (string xamlFile in Directory.GetFiles(viewsDir, "*.xaml", SearchOption.AllDirectories))
        {
            XDocument doc = XDocument.Load(xamlFile);
            foreach (XElement el in doc.Descendants())
            {
                if (el.Name.LocalName is "ToggleButton" or "RadioButton")
                {
                    string? isCheckedAttr = el.Attribute("IsChecked")?.Value;
                    Assert.False(
                        isCheckedAttr is not null && isCheckedAttr.Contains("Mode=OneWay", StringComparison.Ordinal),
                        $"Raw <{el.Name.LocalName} IsChecked=\"{isCheckedAttr}\"> in {Path.GetFileName(xamlFile)} breaks OneWay binding on click; use CommandDrivenToggleButton or CommandDrivenRadioButton.");
                }
            }
        }
    }

    private static HashSet<string> ExtractKeys(string xamlPath)
    {
        XDocument doc = XDocument.Load(xamlPath);
        Assert.NotNull(doc.Root);
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (XElement el in doc.Root.Elements())
        {
            string? key = el.Attribute(XamlNs + "Key")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(key));
            Assert.True(keys.Add(key!));
        }

        return keys;
    }

    private static string FindThemesDirectory()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "WaveStudio.App", "Themes");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/WaveStudio.App/Themes.");
    }
}
