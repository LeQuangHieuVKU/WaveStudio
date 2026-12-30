using System.Diagnostics;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;
using WaveStudio.Storage.Sqlite;
using WaveStudio.ViewModels;
using WaveStudio.ViewModels.Animation;
using Xunit;
using Xunit.Abstractions;

namespace WaveStudio.Tests.Animation;

public sealed class AnimationUiAndPerformanceTests : IDisposable
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] RequiredKeyframeTokens =
    [
        "Keyframe.Diamond",
        "Keyframe.Selected",
        "Keyframe.Hold",
        "Keyframe.AutoKeyActive",
        "Keyframe.CurveStroke",
        "Keyframe.CurveHandle",
        "Keyframe.RowActive"
    ];

    private readonly ITestOutputHelper _output;
    private readonly string _tempDir;

    public AnimationUiAndPerformanceTests(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), "wavestudio-anim-ui-perf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void DarkAndLightThemes_ContainAll7KeyframeTokensWithExactParity()
    {
        string themesDir = FindThemesDirectory();
        Dictionary<string, string> darkEntries = ExtractKeyValues(Path.Combine(themesDir, "Tokens.Dark.xaml"));
        Dictionary<string, string> lightEntries = ExtractKeyValues(Path.Combine(themesDir, "Tokens.Light.xaml"));

        Assert.Equal(7, RequiredKeyframeTokens.Length);
        foreach (string token in RequiredKeyframeTokens)
        {
            string colorKey = $"Color.{token}";
            Assert.True(darkEntries.ContainsKey(token), $"Dark theme missing brush token '{token}'.");
            Assert.True(darkEntries.ContainsKey(colorKey), $"Dark theme missing color token '{colorKey}'.");
            Assert.True(lightEntries.ContainsKey(token), $"Light theme missing brush token '{token}'.");
            Assert.True(lightEntries.ContainsKey(colorKey), $"Light theme missing color token '{colorKey}'.");

            Assert.StartsWith("#", darkEntries[colorKey]);
            Assert.StartsWith("#", lightEntries[colorKey]);
        }
    }

    [Fact]
    public async Task WorkspaceLayout_KeyframeDrawerClampingSqliteRoundTripAndResponsiveResizing()
    {
        string dbPath = Path.Combine(_tempDir, "wavestudio-layout-test.db");
        string templatesDir = Path.Combine(_tempDir, "Templates");
        var db = new SqliteDatabase(dbPath);
        var bootstrapper = new SchemaBootstrapper(db, templatesDir);
        await bootstrapper.InitializeAsync();
        var repo = new WorkspaceLayoutRepository(db);

        using var layout = new WorkspaceLayoutViewModel(repo, TimeSpan.FromMilliseconds(20));

        // Defaults: collapsed, 200px height
        Assert.False(layout.IsKeyframeTimelineExpanded);
        Assert.Equal(WorkspaceLayoutViewModel.DefaultKeyframeTimelineHeight, layout.KeyframeTimelineHeight);

        // Toggle & height clamping [120..420]
        layout.ToggleKeyframeTimeline();
        Assert.True(layout.IsKeyframeTimelineExpanded);

        layout.KeyframeTimelineHeight = 50.0;
        Assert.Equal(WorkspaceLayoutViewModel.MinKeyframeTimelineHeight, layout.KeyframeTimelineHeight);

        layout.KeyframeTimelineHeight = 900.0;
        Assert.Equal(WorkspaceLayoutViewModel.MaxKeyframeTimelineHeight, layout.KeyframeTimelineHeight);

        layout.KeyframeTimelineHeight = 310.0;
        Assert.Equal(310.0, layout.KeyframeTimelineHeight);

        // Responsive resizing at 1280x720 and 1920x1080
        layout.ApplyViewportSize(1280, 720);
        Assert.True(layout.IsLeftExpanded);
        Assert.True(layout.IsRightExpanded);
        Assert.True(layout.IsKeyframeTimelineExpanded);
        Assert.True(layout.EstimatedPreviewWidth >= WorkspaceLayoutViewModel.MinPreviewWidth);
        Assert.Equal(310.0, layout.KeyframeTimelineHeight);

        layout.ApplyViewportSize(1920, 1080);
        Assert.True(layout.IsLeftExpanded);
        Assert.True(layout.IsRightExpanded);
        Assert.False(layout.IsCompactTopBar);
        Assert.True(layout.EstimatedPreviewWidth >= WorkspaceLayoutViewModel.MinPreviewWidth);

        // Persist to SQLite and reload in a fresh ViewModel
        await layout.FlushSaveAsync(windowWidth: 1920, windowHeight: 1080);

        using var reloaded = new WorkspaceLayoutViewModel(repo, TimeSpan.FromMilliseconds(20));
        await reloaded.LoadAsync();
        Assert.True(reloaded.IsKeyframeTimelineExpanded);
        Assert.Equal(310.0, reloaded.KeyframeTimelineHeight);

        // Reset restores defaults and persists to SQLite
        await reloaded.ResetLayoutAsync();
        Assert.False(reloaded.IsKeyframeTimelineExpanded);
        Assert.Equal(200.0, reloaded.KeyframeTimelineHeight);

        using var afterReset = new WorkspaceLayoutViewModel(repo, TimeSpan.FromMilliseconds(20));
        await afterReset.LoadAsync();
        Assert.False(afterReset.IsKeyframeTimelineExpanded);
        Assert.Equal(200.0, afterReset.KeyframeTimelineHeight);
    }

    [Fact]
    public void KeyframeTimeline_HandlesEmptyStatesQuickAddAndSelectedKeyframeState()
    {
        Project project = Project.CreateDefault("Empty States Test", CanvasPreset.Landscape16x9, 60);
        Track imgTrack = project.Tracks.Single(t => t.Type == TrackType.Image);
        var imgClip = new Clip
        {
            Id = "c_empty",
            Name = "Cover Art",
            Type = TrackType.Image,
            StartUs = 0,
            DurationUs = 5_000_000,
            Transform = new Transform2D()
        };
        imgTrack.Clips.Add(imgClip);

        var history = new CommandHistory();
        var timeline = new KeyframeTimelineViewModel();
        timeline.BindProject(project, history, () => { });

        // 1. No clip selected
        Assert.True(timeline.ShowEmptyNoClip);
        Assert.False(timeline.ShowEmptyNoKeyframes);
        Assert.False(timeline.HasAnimatedRows);
        Assert.False(timeline.HasSelection);

        // 2. Clip selected with zero keyframes
        timeline.SelectClip(imgTrack, imgClip);
        Assert.False(timeline.ShowEmptyNoClip);
        Assert.True(timeline.ShowEmptyNoKeyframes);
        Assert.True(timeline.CanQuickAddTransform);
        Assert.False(timeline.HasAnimatedRows);

        // 3. QuickAddTrackCommand populates row & selects created keyframe
        timeline.SetPlayheadUs(1_000_000);
        timeline.QuickAddTrackCommand.Execute("transform.opacity");

        Assert.False(timeline.ShowEmptyNoKeyframes);
        Assert.True(timeline.HasAnimatedRows);
        Assert.Single(timeline.Rows);
        Assert.Equal("transform.opacity", timeline.Rows[0].PropertyId);
        Assert.True(timeline.HasSelection);
        Assert.Equal(1, timeline.SelectedCount);
        Assert.Equal("1 keyframe", timeline.SelectionSummary);
        Assert.Equal("1 key", timeline.KeyframeCountBadge);
        Assert.True(timeline.Rows[0].HasSelectedKeyframes);
        Assert.True(timeline.Rows[0].IsKeyedAtPlayhead);
    }

    [Fact]
    public void PerformanceBenchmark_50TracksBy200KeyframesAcross1000Frames_EvaluatesFastWithBoundedAllocations()
    {
        const int trackCount = 50;
        const int keyframesPerTrack = 200;
        const int frameCount = 1_000;
        const long durationUs = 20_000_000L; // 20 seconds
        const long keySpacingUs = durationUs / (keyframesPerTrack - 1);

        var tracks = new AnimationTrack[trackCount];
        var fallbacks = new AnimationValue[trackCount];

        for (int t = 0; t < trackCount; t++)
        {
            PropertyValueType valueType = (t % 3) switch
            {
                0 => PropertyValueType.Float,
                1 => PropertyValueType.Vector2,
                _ => PropertyValueType.Color
            };

            var track = new AnimationTrack
            {
                Id = $"bench_trk_{t}",
                PropertyId = $"bench.prop.{t}",
                ValueType = valueType
            };

            for (int k = 0; k < keyframesPerTrack; k++)
            {
                long timeUs = k * keySpacingUs;
                double frac = k / (double)(keyframesPerTrack - 1);

                AnimationValue val = valueType switch
                {
                    PropertyValueType.Float => AnimationValue.FromFloat(frac * 360.0),
                    PropertyValueType.Vector2 => AnimationValue.FromVector2(frac, 1.0 - frac),
                    _ => AnimationValue.FromColor(k % 2 == 0 ? "#FF3366" : "#33CCFF")
                };

                InterpolationMode interp = (k % 4) switch
                {
                    0 => InterpolationMode.CubicBezier,
                    1 => InterpolationMode.Linear,
                    2 => InterpolationMode.CubicBezier,
                    _ => InterpolationMode.Hold
                };

                EasingDefinition easing = (k % 4) switch
                {
                    0 => EasingDefinition.EaseInOut,
                    1 => EasingDefinition.Linear,
                    2 => EasingDefinition.Custom(0.2, 0.0, 0.4, 1.25),
                    _ => EasingDefinition.Hold
                };

                track.Keyframes.Add(new Keyframe
                {
                    Id = $"kf_{t}_{k}",
                    TimeUs = timeUs,
                    Value = val,
                    Interpolation = interp,
                    Easing = easing
                });
            }

            tracks[t] = track;
            fallbacks[t] = track.Keyframes[0].Value;
        }

        // Warmup JIT
        double sink = 0.0;
        for (int f = 0; f < 50; f++)
        {
            long timeUs = (f * durationUs) / 50;
            for (int t = 0; t < trackCount; t++)
            {
                AnimationValue v = AnimationEvaluator.EvaluateTrack(tracks[t], timeUs, fallbacks[t]);
                sink += v.FloatValue ?? v.X ?? (v.ColorHex?.Length ?? 0);
            }
        }

        // Measure 1: 1,000 interpolated frames x 50 tracks (= 50,000 track evaluations over 10,000 keyframes)
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();

        for (int f = 0; f < frameCount; f++)
        {
            long timeUs = (f * durationUs) / frameCount + 7_777; // non-keyframe-aligned hot path
            for (int t = 0; t < trackCount; t++)
            {
                AnimationValue v = AnimationEvaluator.EvaluateTrack(tracks[t], timeUs, fallbacks[t]);
                sink += v.FloatValue ?? v.X ?? (v.ColorHex?.Length ?? 0);
            }
        }

        sw.Stop();
        long allocDeltaBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;

        // Measure 2: Exact-keyframe / boundary evaluation hot path (0 bytes allocated!)
        long exactAllocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 0; f < frameCount; f++)
        {
            long exactTimeUs = (f % keyframesPerTrack) * keySpacingUs;
            for (int t = 0; t < trackCount; t++)
            {
                AnimationValue v = AnimationEvaluator.EvaluateTrack(tracks[t], exactTimeUs, fallbacks[t]);
                sink += v.FloatValue ?? v.X ?? (v.ColorHex?.Length ?? 0);
            }
        }

        long exactAllocDeltaBytes = GC.GetAllocatedBytesForCurrentThread() - exactAllocBefore;

        double totalMs = sw.Elapsed.TotalMilliseconds;
        double avgUsPerFrame = (totalMs * 1000.0) / frameCount;
        double avgNsPerEval = (totalMs * 1_000_000.0) / (frameCount * trackCount);
        double bytesPerEval = allocDeltaBytes / (double)(frameCount * trackCount);

        _output.WriteLine($"[AnimationBenchmark] 50 tracks x 200 keyframes = 10,000 keyframes | 1,000 frames (50,000 evals)");
        _output.WriteLine($"  Total Wall-Clock:     {totalMs:F2} ms");
        _output.WriteLine($"  Avg / Frame (50 trk): {avgUsPerFrame:F2} us/frame");
        _output.WriteLine($"  Avg / Track Eval:     {avgNsPerEval:F1} ns/eval");
        _output.WriteLine($"  GC Alloc (interp):    {allocDeltaBytes:N0} bytes ({bytesPerEval:F1} B/eval)");
        _output.WriteLine($"  GC Alloc (key/bound): {exactAllocDeltaBytes:N0} bytes (0 B/eval on exact keyframe hits)");
        _output.WriteLine($"  Checksum sink:        {sink:F2}");

        Assert.True(sink > 0);
        Assert.True(totalMs < 500.0, $"Expected 50,000 evaluations in < 500 ms, took {totalMs:F2} ms.");
        Assert.True(bytesPerEval < 256.0, $"Expected bounded allocation < 256 B/eval, got {bytesPerEval:F1} B/eval.");
        Assert.Equal(0L, exactAllocDeltaBytes);
    }

    private static Dictionary<string, string> ExtractKeyValues(string xamlPath)
    {
        XDocument doc = XDocument.Load(xamlPath);
        Assert.NotNull(doc.Root);

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement element in doc.Root.Elements())
        {
            string? key = element.Attribute(XamlNs + "Key")?.Value;
            if (!string.IsNullOrWhiteSpace(key))
            {
                map[key] = element.Value.Trim();
            }
        }

        return map;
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

        throw new DirectoryNotFoundException("Could not locate src/WaveStudio.App/Themes from test output directory.");
    }
}
