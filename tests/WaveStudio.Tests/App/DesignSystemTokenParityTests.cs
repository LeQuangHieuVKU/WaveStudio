using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace WaveStudio.Tests.App;

public sealed class DesignSystemTokenParityTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly string[] MandatorySpecSection31Tokens =
    [
        "Surface.Window",
        "Surface.Panel",
        "Surface.PanelElevated",
        "Surface.CanvasStage",
        "Surface.TimelineLane",
        "Surface.TimelineLaneAlt",
        "Surface.Input",
        "Surface.OverlayScrim",
        "Border.Subtle",
        "Border.Default",
        "Border.Focus",
        "Border.Splitter",
        "Text.Primary",
        "Text.Secondary",
        "Text.Muted",
        "Text.OnAccent",
        "Accent.Primary",
        "Accent.Hover",
        "Accent.Pressed",
        "Accent.SubtleFill",
        "Status.Success",
        "Status.Warning",
        "Status.Error",
        "Status.Info",
        "Track.Audio",
        "Track.Image",
        "Track.Gif",
        "Track.Video",
        "Track.Visualizer",
        "Track.Effect",
        "Track.Text",
        "Timeline.WaveformFill",
        "Timeline.BeatMarker",
        "Timeline.Playhead",
        "Timeline.WorkArea",
        "Timeline.ClipSelectedBorder",
        "Timeline.EffectTargetHighlight"
    ];

    [Fact]
    public void DarkAndLightTokenDictionaries_HaveExactKeyForKeyParity_AndAll37SpecTokens()
    {
        string themesDir = FindThemesDirectory();
        string darkPath = Path.Combine(themesDir, "Tokens.Dark.xaml");
        string lightPath = Path.Combine(themesDir, "Tokens.Light.xaml");

        HashSet<string> darkKeys = ExtractKeys(darkPath);
        HashSet<string> lightKeys = ExtractKeys(lightPath);

        string[] missingInLight = darkKeys.Except(lightKeys, StringComparer.Ordinal).Order().ToArray();
        string[] missingInDark = lightKeys.Except(darkKeys, StringComparer.Ordinal).Order().ToArray();

        Assert.Empty(missingInLight);
        Assert.Empty(missingInDark);

        foreach (string token in MandatorySpecSection31Tokens)
        {
            Assert.Contains(token, darkKeys);
            Assert.Contains($"Color.{token}", darkKeys);
            Assert.Contains(token, lightKeys);
            Assert.Contains($"Color.{token}", lightKeys);
        }
    }

    [Fact]
    public void IconsAndControlsXaml_ContainZeroEmojis_AndControlsHasZeroHardcodedHexColors()
    {
        string themesDir = FindThemesDirectory();
        Regex emojiRegex = new(@"[\u2600-\u27BF\uD800-\uDFFF]", RegexOptions.Compiled);
        Regex hexColorRegex = new(@"#[0-9A-Fa-f]{6,8}", RegexOptions.Compiled);

        string iconsContent = File.ReadAllText(Path.Combine(themesDir, "Icons.xaml"));
        string controlsContent = File.ReadAllText(Path.Combine(themesDir, "Controls.xaml"));

        Assert.DoesNotMatch(emojiRegex, iconsContent);
        Assert.DoesNotMatch(emojiRegex, controlsContent);
        Assert.DoesNotMatch(hexColorRegex, controlsContent);
    }

    private static HashSet<string> ExtractKeys(string xamlPath)
    {
        XDocument doc = XDocument.Load(xamlPath);
        Assert.NotNull(doc.Root);

        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (XElement element in doc.Root.Elements())
        {
            string? key = element.Attribute(XamlNs + "Key")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(key), $"Element <{element.Name.LocalName}> in {Path.GetFileName(xamlPath)} is missing x:Key.");
            Assert.True(keys.Add(key!), $"Duplicate x:Key '{key}' in {Path.GetFileName(xamlPath)}.");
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

        throw new DirectoryNotFoundException("Could not locate src/WaveStudio.App/Themes from test output directory.");
    }
}
