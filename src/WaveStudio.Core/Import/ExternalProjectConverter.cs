using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Import;

public sealed record ExternalConversionResult(
    bool Success,
    string SourceFormat,
    Project? ConvertedProject,
    IReadOnlyList<string> ConvertedItems,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage = null);

/// <summary>
/// Pure stdlib importer/converter for Avee Player (.viz XML/ZIP) and Adobe After Effects (.aepx XML),
/// with honest binary RIFX header detection for proprietary .aep files.
/// </summary>
public static class ExternalProjectConverter
{
    public static ExternalConversionResult ConvertFile(string filePath, string? projectNameOverride = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new ExternalConversionResult(false, "Unknown", null, [], [], "File not found.");
        }

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string baseName = string.IsNullOrWhiteSpace(projectNameOverride)
            ? Path.GetFileNameWithoutExtension(filePath)
            : projectNameOverride.Trim();

        try
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            if (bytes.Length >= 4 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFX")
            {
                return new ExternalConversionResult(
                    false,
                    "After Effects Binary (.aep)",
                    null,
                    [],
                    ["Binary .aep uses Adobe's proprietary RIFX container."],
                    "Binary .aep detected (RIFX). In After Effects, choose 'File -> Save As -> Save a Copy as XML (.aepx)' and import the .aepx file into WaveStudio.");
            }

            string xmlText = ExtractXmlText(bytes);
            if (string.IsNullOrWhiteSpace(xmlText))
            {
                return new ExternalConversionResult(false, ext, null, [], [], "No valid XML scene content found inside file.");
            }

            return ext == ".aepx" || xmlText.Contains("AfterEffectsProject", StringComparison.OrdinalIgnoreCase)
                ? ConvertAepxXml(xmlText, baseName)
                : ConvertVizXml(xmlText, baseName);
        }
        catch (Exception ex)
        {
            return new ExternalConversionResult(false, ext, null, [], [], $"Conversion failed: {ex.Message}");
        }
    }

    public static ExternalConversionResult ConvertVizXml(string xmlContent, string projectName)
    {
        XDocument doc = XDocument.Parse(xmlContent);
        Project project = Project.CreateDefault(projectName, CanvasPreset.Landscape16x9, 60);
        project.Tracks.Clear();

        List<string> converted = [];
        List<string> warnings = [];
        long durationUs = 30_000_000;
        int z = 0;

        foreach (XElement el in doc.Descendants())
        {
            string local = el.Name.LocalName;
            string typeAttr = (string?)el.Attribute("t")
                ?? (string?)el.Attribute("type")
                ?? (string?)el.Attribute("Type")
                ?? local;

            if (typeAttr.Contains("Bars", StringComparison.OrdinalIgnoreCase) ||
                typeAttr.Contains("Spectrum", StringComparison.OrdinalIgnoreCase))
            {
                bool radial = typeAttr.Contains("Radial", StringComparison.OrdinalIgnoreCase)
                    || typeAttr.Contains("Circle", StringComparison.OrdinalIgnoreCase);
                string color = ReadHexAttr(el, "#38BDF8");
                AddTrackWithClip(project, ref z, TrackType.Visualizer, radial ? "VIZ Circle" : "VIZ Spectrum", new Clip
                {
                    Id = $"clp_{Guid.NewGuid():N}",
                    Name = radial ? "VIZ Circle" : "VIZ Spectrum",
                    Type = TrackType.Visualizer,
                    DurationUs = durationUs,
                    SourceOutUs = durationUs,
                    TimingBehavior = TimingBehavior.FullTrack,
                    Transform = new Transform2D(),
                    Visualizer = new VisualizerPayload
                    {
                        Style = radial ? VisualizerStyle.Circle : VisualizerStyle.Spectrum,
                        PrimaryColor = color,
                        BarCount = ReadIntAttr(el, "barCount", 64)
                    }
                });
                converted.Add($"{typeAttr} -> {(radial ? "Circle" : "Spectrum")} Visualizer");
            }
            else if (typeAttr.Contains("Particle", StringComparison.OrdinalIgnoreCase))
            {
                AddTrackWithClip(project, ref z, TrackType.Visualizer, "VIZ Particles", new Clip
                {
                    Id = $"clp_{Guid.NewGuid():N}",
                    Name = "VIZ Particles",
                    Type = TrackType.Visualizer,
                    DurationUs = durationUs,
                    SourceOutUs = durationUs,
                    TimingBehavior = TimingBehavior.FullTrack,
                    Transform = new Transform2D(),
                    Visualizer = new VisualizerPayload
                    {
                        Style = VisualizerStyle.Particles,
                        PrimaryColor = ReadHexAttr(el, "#FDE047")
                    }
                });
                converted.Add($"{typeAttr} -> Particles Visualizer");
            }
            else if (typeAttr.Equals("TextElement", StringComparison.OrdinalIgnoreCase) ||
                     typeAttr.Equals("Text", StringComparison.OrdinalIgnoreCase))
            {
                string text = (string?)el.Attribute("text") ?? el.Value.Trim();
                if (string.IsNullOrWhiteSpace(text)) text = projectName;
                AddTrackWithClip(project, ref z, TrackType.Text, "VIZ Text", new Clip
                {
                    Id = $"clp_{Guid.NewGuid():N}",
                    Name = text.Length > 24 ? text[..24] : text,
                    Type = TrackType.Text,
                    DurationUs = durationUs,
                    SourceOutUs = durationUs,
                    TimingBehavior = TimingBehavior.FullTrack,
                    Transform = new Transform2D(),
                    Text = new TextPayload { Content = text, Color = ReadHexAttr(el, "#FFFFFF") }
                });
                converted.Add($"TextElement -> Text '{text}'");
            }
            else if (typeAttr.Contains("Bloom", StringComparison.OrdinalIgnoreCase) ||
                     typeAttr.Contains("BlurEffect", StringComparison.OrdinalIgnoreCase) ||
                     typeAttr.Contains("Glow", StringComparison.OrdinalIgnoreCase))
            {
                AddTrackWithClip(project, ref z, TrackType.Effect, "VIZ Glow", new Clip
                {
                    Id = $"clp_{Guid.NewGuid():N}",
                    Name = "VIZ Glow",
                    Type = TrackType.Effect,
                    DurationUs = durationUs,
                    SourceOutUs = durationUs,
                    TimingBehavior = TimingBehavior.FullTrack,
                    Effect = EffectPayload.CreateGlow()
                });
                converted.Add($"{typeAttr} -> Glow Effect");
            }
            else if (typeAttr.Contains("Vignette", StringComparison.OrdinalIgnoreCase))
            {
                AddTrackWithClip(project, ref z, TrackType.Effect, "VIZ Vignette", new Clip
                {
                    Id = $"clp_{Guid.NewGuid():N}",
                    Name = "VIZ Vignette",
                    Type = TrackType.Effect,
                    DurationUs = durationUs,
                    SourceOutUs = durationUs,
                    TimingBehavior = TimingBehavior.FullTrack,
                    Effect = EffectPayload.CreateVignette()
                });
                converted.Add($"{typeAttr} -> Vignette Effect");
            }
            else if (typeAttr.Contains("Shake", StringComparison.OrdinalIgnoreCase) ||
                     typeAttr.Contains("BassPulse", StringComparison.OrdinalIgnoreCase))
            {
                AddTrackWithClip(project, ref z, TrackType.Effect, "VIZ Bass Pulse", new Clip
                {
                    Id = $"clp_{Guid.NewGuid():N}",
                    Name = "VIZ Bass Pulse",
                    Type = TrackType.Effect,
                    DurationUs = durationUs,
                    SourceOutUs = durationUs,
                    TimingBehavior = TimingBehavior.FullTrack,
                    Effect = EffectPayload.CreateBassPulse()
                });
                converted.Add($"{typeAttr} -> Bass Pulse Effect");
            }
            else if (typeAttr.Equals("ImageElement", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("ImageElement detected: relink or drop your background image onto the Image track.");
            }
        }

        if (converted.Count == 0)
        {
            return new ExternalConversionResult(false, "Avee Player (.viz)", null, [], warnings, "No recognizable visualizer, text, or effect elements found in .viz XML.");
        }

        return new ExternalConversionResult(true, "Avee Player (.viz)", project, converted, warnings);
    }

    public static ExternalConversionResult ConvertAepxXml(string xmlContent, string projectName)
    {
        XDocument doc = XDocument.Parse(xmlContent);
        int width = ReadFirstInt(doc, ["width", "Width"], 1920);
        int height = ReadFirstInt(doc, ["height", "Height"], 1080);
        int fps = ReadFirstInt(doc, ["fps", "frameRate", "FrameRate"], 60) >= 45 ? 60 : 30;

        CanvasPreset preset = width == height
            ? CanvasPreset.Square1x1
            : height > width
                ? CanvasPreset.Portrait9x16
                : CanvasPreset.Landscape16x9;

        Project project = Project.CreateDefault(projectName, preset, fps);
        project.Tracks.Clear();

        List<string> converted = [$"Composition canvas -> {preset} @ {fps} FPS"];
        List<string> warnings = [];
        long durationUs = 30_000_000;
        int z = 0;

        foreach (XElement el in doc.Descendants())
        {
            string local = el.Name.LocalName;
            if (local.Equals("TextLayer", StringComparison.OrdinalIgnoreCase) ||
                local.Equals("text", StringComparison.OrdinalIgnoreCase))
            {
                string text = (string?)el.Attribute("text") ?? (string?)el.Attribute("name") ?? el.Value.Trim();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    AddTrackWithClip(project, ref z, TrackType.Text, "AEPX Text", new Clip
                    {
                        Id = $"clp_{Guid.NewGuid():N}",
                        Name = text.Length > 24 ? text[..24] : text,
                        Type = TrackType.Text,
                        DurationUs = durationUs,
                        SourceOutUs = durationUs,
                        TimingBehavior = TimingBehavior.FullTrack,
                        Transform = new Transform2D(),
                        Text = new TextPayload { Content = text, Color = ReadHexAttr(el, "#FFFFFF") }
                    });
                    converted.Add($"TextLayer -> '{text}'");
                }
            }
            else if (local.Equals("Effect", StringComparison.OrdinalIgnoreCase))
            {
                string fxName = (string?)el.Attribute("name") ?? el.Value.Trim();
                if (fxName.Contains("Audio Spectrum", StringComparison.OrdinalIgnoreCase))
                {
                    AddTrackWithClip(project, ref z, TrackType.Visualizer, "AEPX Spectrum", new Clip
                    {
                        Id = $"clp_{Guid.NewGuid():N}",
                        Name = "AEPX Spectrum",
                        Type = TrackType.Visualizer,
                        DurationUs = durationUs,
                        SourceOutUs = durationUs,
                        TimingBehavior = TimingBehavior.FullTrack,
                        Transform = new Transform2D(),
                        Visualizer = new VisualizerPayload { Style = VisualizerStyle.Spectrum }
                    });
                    converted.Add("Effect 'Audio Spectrum' -> Spectrum Visualizer");
                }
                else if (fxName.Contains("Audio Waveform", StringComparison.OrdinalIgnoreCase))
                {
                    AddTrackWithClip(project, ref z, TrackType.Visualizer, "AEPX Waveform", new Clip
                    {
                        Id = $"clp_{Guid.NewGuid():N}",
                        Name = "AEPX Waveform",
                        Type = TrackType.Visualizer,
                        DurationUs = durationUs,
                        SourceOutUs = durationUs,
                        TimingBehavior = TimingBehavior.FullTrack,
                        Transform = new Transform2D(),
                        Visualizer = new VisualizerPayload { Style = VisualizerStyle.Waveform }
                    });
                    converted.Add("Effect 'Audio Waveform' -> Waveform Visualizer");
                }
                else if (fxName.Contains("Glow", StringComparison.OrdinalIgnoreCase))
                {
                    AddTrackWithClip(project, ref z, TrackType.Effect, "AEPX Glow", new Clip
                    {
                        Id = $"clp_{Guid.NewGuid():N}",
                        Name = "AEPX Glow",
                        Type = TrackType.Effect,
                        DurationUs = durationUs,
                        SourceOutUs = durationUs,
                        TimingBehavior = TimingBehavior.FullTrack,
                        Effect = EffectPayload.CreateGlow()
                    });
                    converted.Add("Effect 'Glow' -> Glow Effect");
                }
                else if (!string.IsNullOrWhiteSpace(fxName))
                {
                    warnings.Add($"Unsupported AE effect skipped: '{fxName}'.");
                }
            }
        }

        return new ExternalConversionResult(true, "After Effects XML (.aepx)", project, converted, warnings);
    }

    /// <summary>
    /// Builds a single undoable command that merges converted tracks from a .viz / .aepx result into an active project.
    /// </summary>
    public static IUndoableCommand? BuildMergeTracksCommand(Project targetProject, ExternalConversionResult conversion)
    {
        if (!conversion.Success || conversion.ConvertedProject is null || conversion.ConvertedProject.Tracks.Count == 0)
        {
            return null;
        }

        long targetDuration = Math.Max(targetProject.ComputeEntireProjectDurationUs(), 30_000_000);
        int nextZ = targetProject.Tracks.Count == 0 ? 0 : targetProject.Tracks.Max(t => t.ZOrder) + 1;
        List<IUndoableCommand> ops = [];

        foreach (Track srcTrack in conversion.ConvertedProject.Tracks.OrderBy(t => t.ZOrder))
        {
            Track cloned = new()
            {
                Id = $"trk_{Guid.NewGuid():N}",
                Name = srcTrack.Name,
                Type = srcTrack.Type,
                ZOrder = nextZ++
            };
            ops.Add(new AddTrackCommand(targetProject, cloned));
            foreach (Clip c in srcTrack.Clips)
            {
                if (c.TimingBehavior == TimingBehavior.FullTrack)
                {
                    c.DurationUs = targetDuration;
                    c.SourceOutUs = targetDuration;
                }
                ops.Add(new AddClipCommand(targetProject, cloned, c));
            }
        }

        return new CompositeUndoableCommand($"Import {conversion.SourceFormat}", ops);
    }

    private static void AddTrackWithClip(Project project, ref int z, TrackType type, string name, Clip clip)
    {
        Track track = new()
        {
            Id = $"trk_{Guid.NewGuid():N}",
            Name = name,
            Type = type,
            ZOrder = z++
        };
        track.Clips.Add(clip);
        project.Tracks.Add(track);
    }

    private static string ExtractXmlText(byte[] bytes)
    {
        // ZIP signature 'PK\x03\x04' (common for Avee Player .viz packages)
        if (bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B)
        {
            using MemoryStream ms = new(bytes);
            using ZipArchive archive = new(ms, ZipArchiveMode.Read);
            ZipArchiveEntry? xmlEntry = archive.Entries.FirstOrDefault(e =>
                e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                e.Name.EndsWith(".viz", StringComparison.OrdinalIgnoreCase));
            if (xmlEntry is null) return string.Empty;
            using StreamReader sr = new(xmlEntry.Open(), Encoding.UTF8);
            return sr.ReadToEnd();
        }

        return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    }

    private static string ReadHexAttr(XElement el, string fallback)
    {
        string? raw = (string?)el.Attribute("color") ?? (string?)el.Attribute("primaryColor") ?? (string?)el.Attribute("Color");
        if (!string.IsNullOrWhiteSpace(raw) && raw.StartsWith('#') && raw.Length is 7 or 9)
        {
            return raw.Length == 9 ? "#" + raw[3..] : raw;
        }
        return fallback;
    }

    private static int ReadIntAttr(XElement el, string name, int fallback) =>
        int.TryParse((string?)el.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0
            ? Math.Clamp(v, 8, 256)
            : fallback;

    private static int ReadFirstInt(XDocument doc, string[] attrNames, int fallback)
    {
        foreach (XElement el in doc.Descendants())
        {
            foreach (string name in attrNames)
            {
                if (int.TryParse((string?)el.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0)
                {
                    return v;
                }
            }
        }
        return fallback;
    }
}
