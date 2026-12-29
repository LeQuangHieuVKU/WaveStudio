using System.Text.RegularExpressions;
using System.Xml.Linq;
using WaveStudio.Core.Models;
using WaveStudio.Core.Serialization;
using WaveStudio.Engine.Interop;
using Xunit;

namespace WaveStudio.Tests;

public sealed class XamlAndEngineIntegrityTests
{
    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WaveStudio.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate WaveStudio.sln above test output directory.");
    }

    [Fact]
    public void AllAppXamlFiles_HaveZeroMissingResourceKeys_AndZeroDataContextVisibilityTraps()
    {
        string appDir = Path.Combine(FindRepoRoot(), "src", "WaveStudio.App");
        string[] xamlFiles = Directory.GetFiles(appDir, "*.xaml", SearchOption.AllDirectories);
        Assert.NotEmpty(xamlFiles);

        HashSet<string> definedKeys = new(StringComparer.Ordinal);
        Regex keyRegex = new(@"x:Key=""([^""]+)""");
        foreach (string file in xamlFiles)
        {
            foreach (Match m in keyRegex.Matches(File.ReadAllText(file)))
            {
                definedKeys.Add(m.Groups[1].Value);
            }
        }

        Regex refRegex = new(@"\{(DynamicResource|StaticResource)\s+([A-Za-z0-9_.]+)\}");
        List<string> missingRefs = [];
        List<string> dataContextTraps = [];

        foreach (string file in xamlFiles)
        {
            string rel = Path.GetRelativePath(appDir, file);
            string raw = File.ReadAllText(file);
            foreach (Match m in refRegex.Matches(raw))
            {
                string key = m.Groups[2].Value;
                if (!definedKeys.Contains(key))
                {
                    missingRefs.Add($"{rel} -> {key}");
                }
            }

            XDocument doc = XDocument.Parse(raw);
            foreach (XElement el in doc.Descendants())
            {
                string? dc = (string?)el.Attribute("DataContext");
                string? vis = (string?)el.Attribute("Visibility");
                if (dc is not null && dc.Contains("{Binding", StringComparison.Ordinal) &&
                    dc != "{Binding}" &&
                    vis is not null && vis.Contains("{Binding", StringComparison.Ordinal) &&
                    !vis.Contains("RelativeSource", StringComparison.Ordinal))
                {
                    dataContextTraps.Add($"{rel} <{el.Name.LocalName}> has DataContext='{dc}' alongside Visibility='{vis}'");
                }
            }
        }

        Assert.Empty(missingRefs);
        Assert.Empty(dataContextTraps);
    }

    [Fact]
    public void NativeEngine_AcceptsDefaultCSharpProjectJsonAndRendersNonEmptyFrame()
    {
        Project project = Project.CreateDefault("IntegrityCheck", CanvasPreset.Landscape16x9, 60);
        string json = ProjectSerializer.Serialize(project);

        using NativeEngineBridge bridge = new();
        WsEngineConfig cfg = WsEngineConfig.CreateDefault();
        cfg.PreferredAdapterMode = (uint)WsAdapterMode.WarpSoftware;
        bridge.Initialize(cfg);

        WsStatus snapStatus = bridge.ApplyProjectSnapshot(1, json, Path.GetTempPath());
        Assert.Equal(WsStatus.Ok, snapStatus);

        using PreviewFramePool pool = new();
        WsStatus renderStatus = bridge.RenderPreviewFrame(0, 320, 180, pool, out WsFrameMetadata meta, bgraSwizzle: true);
        Assert.Equal(WsStatus.Ok, renderStatus);

        long gen = 0;
        int renderedW = 0, renderedH = 0;
        bool copied = pool.TryCopyFrontIfNewer(ref gen, (ReadOnlySpan<byte> _, int w, int h, int _, in WsFrameMetadata _) =>
        {
            renderedW = w;
            renderedH = h;
        });
        Assert.True(copied);
        Assert.Equal(320, renderedW);
        Assert.Equal(180, renderedH);
    }
}
