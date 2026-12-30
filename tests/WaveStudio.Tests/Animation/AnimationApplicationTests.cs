using System.Collections.Specialized;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;
using WaveStudio.ViewModels.Animation;
using Xunit;

namespace WaveStudio.Tests.Animation;

public sealed class AnimationApplicationTests
{
    [Fact]
    public void AutoKeyframeOnVsOff_BehavesExplicitlyAndUpdatesPreEditHint()
    {
        (Project project, _, Clip clip) = CreateImageClipFixture();
        var history = new CommandHistory();
        var inspector = new AnimationInspectorViewModel();
        inspector.BindProject(project, history, () => { });
        inspector.SelectClip(clip);
        inspector.UpdatePlayhead(500_000);

        // Default: Auto-Keyframe OFF -> clear explicit hint
        Assert.False(inspector.IsAutoKeyframeEnabled);
        Assert.Equal("STATIC MODE", inspector.AutoKeyModeLabel);
        string staticHint = inspector.AutoKeyBehaviorHint;
        Assert.Contains("base value", staticHint, StringComparison.OrdinalIgnoreCase);

        // Edit in STATIC mode with no keyframes -> updates static base without creating keyframe
        Assert.True(inspector.RecordOrSetProperty("transform.rotation", AnimationValue.FromFloat(30.0)));
        Assert.Null(clip.Animation?.GetTrack("transform.rotation"));
        Assert.Equal(30.0, clip.Transform!.Rotation.Value, 6);

        // Toggle Auto-Keyframe ON -> hint clearly changes before edit
        inspector.IsAutoKeyframeEnabled = true;
        Assert.Equal("AUTO-KEY ON", inspector.AutoKeyModeLabel);
        string autoKeyHint = inspector.AutoKeyBehaviorHint;
        Assert.NotEqual(staticHint, autoKeyHint);
        Assert.Contains("record", autoKeyHint, StringComparison.OrdinalIgnoreCase);

        // Edit with Auto-Key ON at 500ms -> records keyframe at 500ms
        Assert.True(inspector.RecordOrSetProperty("transform.rotation", AnimationValue.FromFloat(45.0)));
        AnimationTrack rotTrack = clip.Animation!.GetTrack("transform.rotation")!;
        Assert.Single(rotTrack.Keyframes);
        Assert.Equal(500_000L, rotTrack.Keyframes[0].TimeUs);
        Assert.Equal(45.0, rotTrack.Keyframes[0].Value.FloatValue!.Value, 6);

        // Move playhead to 1.5s and edit with Auto-Key ON -> adds second keyframe
        inspector.UpdatePlayhead(1_500_000);
        Assert.True(inspector.RecordOrSetProperty("transform.rotation", AnimationValue.FromFloat(90.0)));
        rotTrack = clip.Animation!.GetTrack("transform.rotation")!;
        Assert.Equal(2, rotTrack.Keyframes.Count);
        Assert.Equal(90.0, rotTrack.Keyframes[1].Value.FloatValue!.Value, 6);

        // Switch Auto-Key OFF:
        // (a) Edit right AT existing keyframe (1.5s) -> updates existing keyframe in place!
        inspector.IsAutoKeyframeEnabled = false;
        Assert.True(inspector.RecordOrSetProperty("transform.rotation", AnimationValue.FromFloat(120.0)));
        rotTrack = clip.Animation!.GetTrack("transform.rotation")!;
        Assert.Equal(2, rotTrack.Keyframes.Count);
        Assert.Equal(120.0, rotTrack.Keyframes[1].Value.FloatValue!.Value, 6);

        // (b) Move playhead AWAY from keyframes (1.0s) and edit with Auto-Key OFF -> updates static base only, does NOT add 3rd keyframe!
        inspector.UpdatePlayhead(1_000_000);
        Assert.True(inspector.RecordOrSetProperty("transform.rotation", AnimationValue.FromFloat(15.0)));
        rotTrack = clip.Animation!.GetTrack("transform.rotation")!;
        Assert.Equal(2, rotTrack.Keyframes.Count);
        Assert.Equal(15.0, clip.Transform!.Rotation.Value, 6);
    }

    [Fact]
    public void UndoRedo_CoversAllSingleKeyframeAndTrackCommands()
    {
        (Project project, _, Clip clip) = CreateImageClipFixture();
        var history = new CommandHistory();

        // 1. Add
        var add1 = new AddOrUpdateKeyframeCommand(project, clip, "transform.rotation", 0, AnimationValue.FromFloat(0.0), InterpolationMode.Linear);
        history.Execute(add1);
        Assert.Single(clip.Animation!.GetTrack("transform.rotation")!.Keyframes);

        // 2. Update at same TimeUs
        var update1 = new AddOrUpdateKeyframeCommand(project, clip, "transform.rotation", 0, AnimationValue.FromFloat(25.0), InterpolationMode.CubicBezier, EasingDefinition.EaseIn);
        history.Execute(update1);
        Assert.Equal(25.0, clip.Animation!.GetTrack("transform.rotation")!.Keyframes[0].Value.FloatValue!.Value, 6);
        history.Undo();
        Assert.Equal(0.0, clip.Animation!.GetTrack("transform.rotation")!.Keyframes[0].Value.FloatValue!.Value, 6);
        history.Redo();
        Assert.Equal(25.0, clip.Animation!.GetTrack("transform.rotation")!.Keyframes[0].Value.FloatValue!.Value, 6);

        // 3. Move
        KeyframeRef k1Ref = new("transform.rotation", clip.Animation!.GetTrack("transform.rotation")!.Keyframes[0].Id);
        history.Execute(new MoveKeyframesCommand(project, clip, [k1Ref], deltaUs: 500_000));
        Assert.Equal(500_000L, clip.Animation!.GetTrack("transform.rotation")!.Keyframes[0].TimeUs);
        history.Undo();
        Assert.Equal(0L, clip.Animation!.GetTrack("transform.rotation")!.Keyframes[0].TimeUs);
        history.Redo();
        Assert.Equal(500_000L, clip.Animation!.GetTrack("transform.rotation")!.Keyframes[0].TimeUs);

        // 4. Duplicate
        var dupCmd = new DuplicateKeyframesCommand(project, clip, [k1Ref], timeOffsetUs: 500_000);
        history.Execute(dupCmd);
        Assert.Equal(2, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);
        history.Undo();
        Assert.Single(clip.Animation!.GetTrack("transform.rotation")!.Keyframes);
        history.Redo();
        Assert.Equal(2, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);

        // 5. Copy & Paste
        IReadOnlyList<KeyframeClipboardItem> copied = KeyframeClipboard.Capture(clip, [k1Ref]);
        Assert.Single(copied);
        history.Execute(new PasteKeyframesCommand(project, clip, copied, targetTimeUs: 2_000_000));
        Assert.Equal(3, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);
        history.Undo();
        Assert.Equal(2, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);
        history.Redo();
        Assert.Equal(3, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);

        // 6. UpdateEasing
        history.Execute(new UpdateKeyframeEasingCommand(project, clip, [k1Ref], InterpolationMode.Hold, EasingDefinition.Hold));
        Assert.Equal(InterpolationMode.Hold, clip.Animation!.GetTrack("transform.rotation")!.Keyframes[0].Interpolation);
        history.Undo();
        Assert.Equal(InterpolationMode.CubicBezier, clip.Animation!.GetTrack("transform.rotation")!.Keyframes[0].Interpolation);
        history.Redo();
        Assert.Equal(InterpolationMode.Hold, clip.Animation!.GetTrack("transform.rotation")!.Keyframes[0].Interpolation);

        // 7. Delete single keyframe
        history.Execute(new DeleteKeyframesCommand(project, clip, [k1Ref]));
        Assert.Equal(2, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);
        history.Undo();
        Assert.Equal(3, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);

        // 8. ClearPropertyTrack (add opacity track too so animation stays non-null)
        history.Execute(new AddOrUpdateKeyframeCommand(project, clip, "transform.opacity", 0, AnimationValue.FromFloat(0.5)));
        history.Execute(new ClearPropertyTrackCommand(project, clip, "transform.rotation"));
        Assert.Null(clip.Animation!.GetTrack("transform.rotation"));
        Assert.NotNull(clip.Animation.GetTrack("transform.opacity"));
        history.Undo();
        Assert.Equal(3, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);

        // 9. ClearClipAnimation
        history.Execute(new ClearClipAnimationCommand(project, clip));
        Assert.Null(clip.Animation);
        history.Undo();
        Assert.Equal(2, clip.Animation!.Tracks.Count);
        history.Redo();
        Assert.Null(clip.Animation);
    }

    [Fact]
    public void BatchMultiKeyframeOperations_ProduceSingleCoherentUndoCommand()
    {
        (Project project, _, Clip clip) = CreateImageClipFixture();
        var history = new CommandHistory();

        var c1 = new AddOrUpdateKeyframeCommand(project, clip, "transform.rotation", 500_000, AnimationValue.FromFloat(10.0), InterpolationMode.Linear);
        history.Execute(c1);
        var c2 = new AddOrUpdateKeyframeCommand(project, clip, "transform.rotation", 1_000_000, AnimationValue.FromFloat(90.0), InterpolationMode.Linear);
        history.Execute(c2);
        var c3 = new AddOrUpdateKeyframeCommand(project, clip, "transform.opacity", 750_000, AnimationValue.FromFloat(0.5), InterpolationMode.Linear);
        history.Execute(c3);

        List<KeyframeRef> batch =
        [
            new("transform.rotation", c1.ResultKeyframeId),
            new("transform.rotation", c2.ResultKeyframeId),
            new("transform.opacity", c3.ResultKeyframeId)
        ];

        // 1. Batch Move -> ONE Undo step reverts all 3 keyframes
        int undoBefore = history.UndoCount;
        history.Execute(new MoveKeyframesCommand(project, clip, batch, deltaUs: 250_000));
        Assert.Equal(undoBefore + 1, history.UndoCount);
        Assert.Equal([750_000L, 1_250_000L], clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Select(k => k.TimeUs).ToArray());
        Assert.Equal([1_000_000L], clip.Animation.GetTrack("transform.opacity")!.Keyframes.Select(k => k.TimeUs).ToArray());

        history.Undo();
        Assert.Equal([500_000L, 1_000_000L], clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Select(k => k.TimeUs).ToArray());
        Assert.Equal([750_000L], clip.Animation.GetTrack("transform.opacity")!.Keyframes.Select(k => k.TimeUs).ToArray());

        // 2. Batch Easing -> ONE Undo step reverts all 3
        undoBefore = history.UndoCount;
        history.Execute(new UpdateKeyframeEasingCommand(project, clip, batch, InterpolationMode.CubicBezier, EasingDefinition.EaseOut));
        Assert.Equal(undoBefore + 1, history.UndoCount);
        Assert.All(clip.Animation!.Tracks.SelectMany(t => t.Keyframes), kf => Assert.Equal(EasingPreset.EaseOut, kf.Easing.Preset));
        history.Undo();
        Assert.All(clip.Animation!.Tracks.SelectMany(t => t.Keyframes), kf => Assert.Equal(InterpolationMode.Linear, kf.Interpolation));

        // 3. Batch Duplicate -> ONE Undo step reverts all 3 duplicates
        undoBefore = history.UndoCount;
        history.Execute(new DuplicateKeyframesCommand(project, clip, batch, timeOffsetUs: 1_500_000));
        Assert.Equal(undoBefore + 1, history.UndoCount);
        Assert.Equal(4, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);
        Assert.Equal(2, clip.Animation.GetTrack("transform.opacity")!.Keyframes.Count);
        history.Undo();
        Assert.Equal(2, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);
        Assert.Single(clip.Animation.GetTrack("transform.opacity")!.Keyframes);

        // 4. Batch Copy/Paste -> ONE Undo step reverts all 3 pasted keys
        IReadOnlyList<KeyframeClipboardItem> clipItems = KeyframeClipboard.Capture(clip, batch);
        Assert.Equal(3, clipItems.Count);
        undoBefore = history.UndoCount;
        history.Execute(new PasteKeyframesCommand(project, clip, clipItems, targetTimeUs: 2_500_000));
        Assert.Equal(undoBefore + 1, history.UndoCount);
        Assert.Equal(4, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);
        Assert.Equal(2, clip.Animation.GetTrack("transform.opacity")!.Keyframes.Count);
        history.Undo();
        Assert.Equal(2, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);
        Assert.Single(clip.Animation.GetTrack("transform.opacity")!.Keyframes);

        // 5. Batch Delete -> ONE Undo step restores all 3 keys across both tracks
        undoBefore = history.UndoCount;
        history.Execute(new DeleteKeyframesCommand(project, clip, batch));
        Assert.Equal(undoBefore + 1, history.UndoCount);
        Assert.Null(clip.Animation);
        history.Undo();
        Assert.Equal(2, clip.Animation!.GetTrack("transform.rotation")!.Keyframes.Count);
        Assert.Single(clip.Animation.GetTrack("transform.opacity")!.Keyframes);
    }

    [Fact]
    public void ComputeSnappedDelta_SnapsToPlayheadAndNearbyKeyframesInIntegerMicroseconds()
    {
        (Project project, Track track, Clip clip) = CreateImageClipFixture();
        clip.StartUs = 1_000_000; // Clip starts at 1.0s global
        var history = new CommandHistory();

        var kMove = new AddOrUpdateKeyframeCommand(project, clip, "transform.rotation", 500_000, AnimationValue.FromFloat(0.0));
        history.Execute(kMove);
        var kStationary = new AddOrUpdateKeyframeCommand(project, clip, "transform.opacity", 2_000_000, AnimationValue.FromFloat(0.5));
        history.Execute(kStationary);

        var timeline = new KeyframeTimelineViewModel();
        timeline.BindProject(project, history, () => { });
        timeline.SelectClip(track, clip);
        timeline.PixelsPerSecond = 100.0; // 100 px/s -> 8 px threshold = 80,000 us
        timeline.SnapThresholdPx = 8.0;
        timeline.SetPlayheadUs(2_200_000); // Global 2.2s -> ClipLocal 1_200_000 us

        KeyframeRef movingRef = new("transform.rotation", kMove.ResultKeyframeId);

        // 1. Snap to Playhead: moving from 500_000 by +660_000 -> 1_160_000 (40_000 us away from 1_200_000 <= 80_000 threshold)
        long snappedPlayhead = timeline.ComputeSnappedDelta(660_000, [movingRef]);
        Assert.Equal(700_000L, snappedPlayhead); // lands exactly at 1_200_000 local!
        Assert.Equal(2_200_000L, timeline.ActiveSnapGuideUs);
        Assert.StartsWith("Playhead", timeline.ActiveSnapLabel);

        // 2. Snap to nearby stationary keyframe on another track (2_000_000 local): raw delta +1_450_000 -> 1_950_000 (50_000 away <= 80_000)
        long snappedKey = timeline.ComputeSnappedDelta(1_450_000, [movingRef]);
        Assert.Equal(1_500_000L, snappedKey); // lands exactly at 2_000_000 local!
        Assert.Equal(3_000_000L, timeline.ActiveSnapGuideUs);
        Assert.StartsWith("Keyframe", timeline.ActiveSnapLabel);

        // 3. Disabling both snap flags returns raw delta with no snap guide
        timeline.SnapToPlayhead = false;
        timeline.SnapToNearbyKeyframes = false;
        long unsnapped = timeline.ComputeSnappedDelta(660_000, [movingRef]);
        Assert.Equal(660_000L, unsnapped);
        Assert.Null(timeline.ActiveSnapGuideUs);

        // 4. Negative delta past 0 clamps cleanly to -500_000 (so key lands at 0 us)
        long clamped = timeline.ComputeSnappedDelta(-900_000, [movingRef]);
        Assert.Equal(-500_000L, clamped);
    }

    [Fact]
    public void InspectorAndKeyframeTimeline_StaySynchronizedAndPlayheadTickDoesNotRebuildRows()
    {
        (Project project, Track track, Clip clip) = CreateImageClipFixture();
        var history = new CommandHistory();

        var inspector = new AnimationInspectorViewModel();
        var timeline = new KeyframeTimelineViewModel();

        void OnMutated()
        {
            inspector.RefreshFromModel();
            timeline.RefreshFromModel();
        }

        inspector.BindProject(project, history, OnMutated);
        timeline.BindProject(project, history, OnMutated);
        timeline.SelectionChanged += inspector.SyncSelectionFromTimeline;

        var addCmd = new AddOrUpdateKeyframeCommand(
            project,
            clip,
            "transform.rotation",
            500_000,
            AnimationValue.FromFloat(45.0),
            InterpolationMode.CubicBezier,
            EasingDefinition.EaseIn);
        history.Execute(addCmd);
        history.Execute(new AddOrUpdateKeyframeCommand(
            project,
            clip,
            "transform.rotation",
            1_500_000,
            AnimationValue.FromFloat(180.0),
            InterpolationMode.Linear));

        inspector.SelectClip(clip);
        timeline.SelectClip(track, clip);

        // Selecting keyframe in KeyframeTimeline updates AnimationInspector easing & Bezier points
        KeyframeRef kfRef = new("transform.rotation", addCmd.ResultKeyframeId);
        timeline.SelectSingle(kfRef);

        Assert.True(inspector.HasSelectedKeyframe);
        Assert.Equal(1, inspector.SelectedKeyframeCount);
        Assert.Equal(EasingPreset.EaseIn, inspector.SelectedEasingPreset);
        Assert.Equal(0.42, inspector.BezierX1, 6);
        Assert.Equal(1.0, inspector.BezierX2, 6);

        // Editing Bezier handles in Inspector promotes to CustomBezier and CommitEasing updates model + timeline
        inspector.BezierX1 = 0.25;
        inspector.BezierY1 = 0.10;
        inspector.BezierX2 = 0.35;
        inspector.BezierY2 = 1.45;
        Assert.Equal(EasingPreset.CustomBezier, inspector.SelectedEasingPreset);

        inspector.CommitEasing();

        Keyframe modelKf = clip.Animation!.GetTrack("transform.rotation")!.Keyframes[0];
        Assert.Equal(EasingPreset.CustomBezier, modelKf.Easing.Preset);
        Assert.Equal(1.45, modelKf.Easing.Y2, 6);
        Assert.Equal(1.45, timeline.Rows[0].Keyframes[0].Easing.Y2, 6);

        // Fast playhead update path must NOT rebuild Rows (0 CollectionChanged events & identical row reference)
        KeyframeTimelineRowViewModel originalRow = timeline.Rows[0];
        int collectionChanges = 0;
        ((INotifyCollectionChanged)timeline.Rows).CollectionChanged += (_, _) => collectionChanges++;

        for (long t = 0; t <= 1_500_000; t += 100_000)
        {
            timeline.SetPlayheadUs(t);
            inspector.UpdatePlayhead(t);
        }

        Assert.Equal(0, collectionChanges);
        Assert.Same(originalRow, timeline.Rows[0]);
        Assert.True(timeline.Rows[0].IsKeyedAtPlayhead); // playhead ended right at 1_500_000
        Assert.True(timeline.Rows[0].HasPrevious);
        Assert.False(timeline.Rows[0].HasNext);
    }

    private static (Project Project, Track Track, Clip Clip) CreateImageClipFixture()
    {
        Project project = Project.CreateDefault("Anim App Test", CanvasPreset.Landscape16x9, 60);
        Track imgTrack = project.Tracks.Single(t => t.Type == TrackType.Image);
        var clip = new Clip
        {
            Id = "clip_hero",
            Name = "Hero Cover",
            Type = TrackType.Image,
            StartUs = 0,
            DurationUs = 5_000_000,
            SourceOutUs = 5_000_000,
            Transform = new Transform2D(),
            ImageFilter = new ImageFilterSettings()
        };
        imgTrack.Clips.Add(clip);
        return (project, imgTrack, clip);
    }
}
