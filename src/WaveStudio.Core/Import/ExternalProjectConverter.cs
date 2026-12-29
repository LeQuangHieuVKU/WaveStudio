using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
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
/// Pure stdlib importer/converter for:
/// - Avee Player (.viz): GZIP-compressed JSON, plain UTF-8 JSON, ZIP packages (JSON/XML + embedded images), and legacy XML.
/// - Adobe After Effects (.aep binary RIFX container AND .aepx real Adobe XML / simplified XML).
/// </summary>
public static class ExternalProjectConverter
{
    private static readonly string[] SupportedImageExtensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    public static bool IsExternalProjectFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext is ".viz" or ".aep" or ".aepx";
    }

    public static ExternalConversionResult ConvertFile(
        string filePath,
        string? projectNameOverride = null,
        string? extractAssetsDirectory = null)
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
            if (bytes.Length == 0)
            {
                return new ExternalConversionResult(false, ext, null, [], [], "File is empty.");
            }

            // 1. Adobe After Effects binary RIFX (.aep)
            if (bytes.Length >= 4 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFX")
            {
                return ConvertAepBinaryRifx(bytes, baseName);
            }

            // 2. Unwrap ZIP or GZIP container (Avee Player .viz packages)
            List<string> extractedImages = [];
            string payloadText = ExtractTextPayload(bytes, baseName, extractAssetsDirectory, extractedImages);
            if (string.IsNullOrWhiteSpace(payloadText))
            {
                return new ExternalConversionResult(
                    false,
                    ext == ".viz" ? "Avee Player (.viz)" : ext,
                    null,
                    [],
                    [],
                    "Could not find readable JSON or XML scene data inside the file.");
            }

            string trimmed = payloadText.TrimStart();

            // 3. Avee Player JSON (.viz modern format: GZIP JSON, plain JSON, or ZIP->JSON)
            if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            {
                return ConvertVizJson(trimmed, baseName, extractedImages);
            }

            // 4. XML payload (.aepx Adobe XML or Avee Player XML)
            if (trimmed.StartsWith('<'))
            {
                bool isAepx = ext == ".aepx"
                    || trimmed.Contains("AfterEffectsProject", StringComparison.OrdinalIgnoreCase)
                    || trimmed.Contains("adobe.com/products/aftereffects", StringComparison.OrdinalIgnoreCase);

                return isAepx
                    ? ConvertAepxXml(trimmed, baseName)
                    : ConvertVizXml(trimmed, baseName, extractedImages);
            }

            // 5. Try to locate embedded XML or JSON if file had a binary prefix header
            int jsonIdx = payloadText.IndexOf('{');
            int xmlIdx = payloadText.IndexOf('<');
            if (jsonIdx >= 0 && (xmlIdx < 0 || jsonIdx < xmlIdx))
            {
                return ConvertVizJson(payloadText[jsonIdx..], baseName, extractedImages);
            }
            if (xmlIdx >= 0)
            {
                string xmlSlice = payloadText[xmlIdx..];
                return ext == ".aepx" || xmlSlice.Contains("AfterEffectsProject", StringComparison.OrdinalIgnoreCase)
                    ? ConvertAepxXml(xmlSlice, baseName)
                    : ConvertVizXml(xmlSlice, baseName, extractedImages);
            }

            return new ExternalConversionResult(false, ext, null, [], [], "Unrecognized file structure (expected .viz JSON/XML/ZIP/GZIP or .aep/.aepx).");
        }
        catch (Exception ex)
        {
            return new ExternalConversionResult(false, ext, null, [], [], $"Conversion failed: {ex.Message}");
        }
    }

    // =========================================================================
    // 1. AVEE PLAYER (.viz) JSON PARSER (GZIP / Plain JSON / ZIP->JSON)
    // =========================================================================
    public static ExternalConversionResult ConvertVizJson(
        string jsonContent,
        string projectName,
        IReadOnlyList<string>? extractedImages = null)
    {
        using JsonDocument doc = JsonDocument.Parse(jsonContent, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });

        Project project = Project.CreateDefault(projectName, CanvasPreset.Landscape16x9, 60);
        project.Tracks.Clear();

        List<string> converted = [];
        List<string> warnings = [];
        int z = 0;
        long durationUs = 30_000_000;

        AttachExtractedImages(project, ref z, durationUs, extractedImages, converted);
        WalkVizJsonElement(doc.RootElement, project, ref z, durationUs, projectName, converted, warnings, hasExtractedImages: (extractedImages?.Count ?? 0) > 0);

        if (converted.Count == 0)
        {
            // Even a minimal valid Avee JSON without explicit Bars/Text gets a starter visualizer rather than failing hard
            AddTrackWithClip(project, ref z, TrackType.Visualizer, "VIZ Spectrum", CreateVizClip("VIZ Spectrum", VisualizerStyle.Spectrum, "#38BDF8", 64, durationUs));
            converted.Add("Fallback -> Spectrum Visualizer");
            warnings.Add("No standard Avee Bars/Particles/Text nodes were found; added a default Spectrum visualizer.");
        }

        return new ExternalConversionResult(true, "Avee Player (.viz JSON)", project, converted, warnings);
    }

    private static void WalkVizJsonElement(
        JsonElement el,
        Project project,
        ref int z,
        long durationUs,
        string projectName,
        List<string> converted,
        List<string> warnings,
        bool hasExtractedImages)
    {
        if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in el.EnumerateArray())
            {
                WalkVizJsonElement(item, project, ref z, durationUs, projectName, converted, warnings, hasExtractedImages);
            }
            return;
        }

        if (el.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string? typeName = ReadJsonString(el, "type", "Type", "t", "objType", "elementType", "class", "name");
        if (!string.IsNullOrWhiteSpace(typeName))
        {
            string color = ReadJsonColor(el, "#38BDF8");
            int barCount = ReadJsonInt(el, ["barCount", "barsCount", "numBars", "count", "BarCount"], 64);
            string? shape = ReadJsonString(el, "shape", "Shape", "shapePath", "pathType");
            string? textVal = ReadJsonString(el, "text", "Text", "customText", "title");

            MapVizElement(
                typeName,
                shape,
                color,
                barCount,
                textVal,
                project,
                ref z,
                durationUs,
                projectName,
                converted,
                warnings,
                hasExtractedImages);
        }

        foreach (JsonProperty prop in el.EnumerateObject())
        {
            if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                WalkVizJsonElement(prop.Value, project, ref z, durationUs, projectName, converted, warnings, hasExtractedImages);
            }
        }
    }

    // =========================================================================
    // 2. AVEE PLAYER (.viz) XML PARSER
    // =========================================================================
    public static ExternalConversionResult ConvertVizXml(
        string xmlContent,
        string projectName,
        IReadOnlyList<string>? extractedImages = null)
    {
        XDocument doc = XDocument.Parse(xmlContent);
        Project project = Project.CreateDefault(projectName, CanvasPreset.Landscape16x9, 60);
        project.Tracks.Clear();

        List<string> converted = [];
        List<string> warnings = [];
        long durationUs = 30_000_000;
        int z = 0;

        AttachExtractedImages(project, ref z, durationUs, extractedImages, converted);

        foreach (XElement el in doc.Descendants())
        {
            string local = el.Name.LocalName;
            string typeAttr = (string?)el.Attribute("t")
                ?? (string?)el.Attribute("type")
                ?? (string?)el.Attribute("Type")
                ?? (string?)el.Attribute("objType")
                ?? local;

            string? shape = (string?)el.Attribute("shape") ?? (string?)el.Attribute("shapePath");
            string color = ReadHexAttr(el, "#38BDF8");
            int barCount = ReadIntAttr(el, "barCount", ReadIntAttr(el, "barsCount", 64));
            string? textVal = (string?)el.Attribute("text") ?? (string?)el.Attribute("customText");
            if (string.IsNullOrWhiteSpace(textVal) && !el.HasElements)
            {
                textVal = el.Value.Trim();
            }

            MapVizElement(
                typeAttr,
                shape,
                color,
                barCount,
                textVal,
                project,
                ref z,
                durationUs,
                projectName,
                converted,
                warnings,
                hasExtractedImages: (extractedImages?.Count ?? 0) > 0);
        }

        if (converted.Count == 0)
        {
            return new ExternalConversionResult(false, "Avee Player (.viz)", null, [], warnings, "No recognizable visualizer, text, or effect elements found in .viz XML.");
        }

        return new ExternalConversionResult(true, "Avee Player (.viz)", project, converted, warnings);
    }

    private static void MapVizElement(
        string typeAttr,
        string? shape,
        string color,
        int barCount,
        string? textVal,
        Project project,
        ref int z,
        long durationUs,
        string projectName,
        List<string> converted,
        List<string> warnings,
        bool hasExtractedImages)
    {
        if (typeAttr.Contains("Bars", StringComparison.OrdinalIgnoreCase) ||
            typeAttr.Contains("Spectrum", StringComparison.OrdinalIgnoreCase) ||
            typeAttr.Contains("Wave", StringComparison.OrdinalIgnoreCase))
        {
            bool isWaveform = typeAttr.Contains("Wave", StringComparison.OrdinalIgnoreCase);
            bool radial = !isWaveform && (
                typeAttr.Contains("Radial", StringComparison.OrdinalIgnoreCase) ||
                typeAttr.Contains("Circle", StringComparison.OrdinalIgnoreCase) ||
                (shape?.Contains("Circle", StringComparison.OrdinalIgnoreCase) ?? false) ||
                (shape?.Contains("Radial", StringComparison.OrdinalIgnoreCase) ?? false));

            VisualizerStyle style = isWaveform
                ? VisualizerStyle.Waveform
                : radial
                    ? VisualizerStyle.Circle
                    : VisualizerStyle.Spectrum;

            string label = style switch
            {
                VisualizerStyle.Circle => "VIZ Circle",
                VisualizerStyle.Waveform => "VIZ Waveform",
                _ => "VIZ Spectrum"
            };
            AddTrackWithClip(project, ref z, TrackType.Visualizer, label, CreateVizClip(label, style, color, barCount, durationUs));
            converted.Add($"{typeAttr} -> {style} Visualizer");
        }
        else if (typeAttr.Contains("Particle", StringComparison.OrdinalIgnoreCase))
        {
            string pColor = color == "#38BDF8" ? "#FDE047" : color;
            AddTrackWithClip(project, ref z, TrackType.Visualizer, "VIZ Particles", CreateVizClip("VIZ Particles", VisualizerStyle.Particles, pColor, 64, durationUs));
            converted.Add($"{typeAttr} -> Particles Visualizer");
        }
        else if (typeAttr.Equals("TextElement", StringComparison.OrdinalIgnoreCase) ||
                 typeAttr.Equals("Text", StringComparison.OrdinalIgnoreCase))
        {
            string text = string.IsNullOrWhiteSpace(textVal) ? projectName : textVal.Trim();
            string tColor = color == "#38BDF8" ? "#FFFFFF" : color;
            AddTrackWithClip(project, ref z, TrackType.Text, "VIZ Text", new Clip
            {
                Id = $"clp_{Guid.NewGuid():N}",
                Name = text.Length > 24 ? text[..24] : text,
                Type = TrackType.Text,
                DurationUs = durationUs,
                SourceOutUs = durationUs,
                TimingBehavior = TimingBehavior.FullTrack,
                Transform = new Transform2D(),
                Text = new TextPayload { Content = text, Color = tColor }
            });
            converted.Add($"TextElement -> Text '{text}'");
        }
        else if (typeAttr.Contains("Bloom", StringComparison.OrdinalIgnoreCase) ||
                 typeAttr.Contains("BlurEffect", StringComparison.OrdinalIgnoreCase) ||
                 typeAttr.Contains("MotionBlur", StringComparison.OrdinalIgnoreCase) ||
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
                 typeAttr.Contains("BassPulse", StringComparison.OrdinalIgnoreCase) ||
                 typeAttr.Contains("BeatFlash", StringComparison.OrdinalIgnoreCase))
        {
            bool isFlash = typeAttr.Contains("Flash", StringComparison.OrdinalIgnoreCase);
            AddTrackWithClip(project, ref z, TrackType.Effect, isFlash ? "VIZ Beat Flash" : "VIZ Bass Pulse", new Clip
            {
                Id = $"clp_{Guid.NewGuid():N}",
                Name = isFlash ? "VIZ Beat Flash" : "VIZ Bass Pulse",
                Type = TrackType.Effect,
                DurationUs = durationUs,
                SourceOutUs = durationUs,
                TimingBehavior = TimingBehavior.FullTrack,
                Effect = isFlash ? EffectPayload.CreateBeatFlash() : EffectPayload.CreateBassPulse()
            });
            converted.Add($"{typeAttr} -> {(isFlash ? "Beat Flash" : "Bass Pulse")} Effect");
        }
        else if (typeAttr.Equals("ImageElement", StringComparison.OrdinalIgnoreCase) ||
                 typeAttr.Equals("Image", StringComparison.OrdinalIgnoreCase))
        {
            if (!hasExtractedImages)
            {
                warnings.Add("ImageElement detected: drop or relink your background image onto the Image track.");
            }
        }
    }

    // =========================================================================
    // 3. ADOBE AFTER EFFECTS BINARY (.aep RIFX) PARSER
    // =========================================================================
    public static ExternalConversionResult ConvertAepBinaryRifx(byte[] bytes, string projectName)
    {
        if (bytes.Length < 4 || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFX")
        {
            return new ExternalConversionResult(false, "After Effects (.aep)", null, [], [], "Invalid RIFX header.");
        }

        int width = 1920;
        int height = 1080;
        int fps = 60;
        bool foundCompDims = false;

        HashSet<string> matchNames = new(StringComparer.OrdinalIgnoreCase);
        List<string> textCandidates = [];
        HashSet<string> seenEffects = new(StringComparer.OrdinalIgnoreCase);

        if (bytes.Length >= 12)
        {
            WalkRifxChunks(bytes, 12, bytes.Length, (fourCc, start, len) =>
        {
            if (fourCc == "cdta" && !foundCompDims && TryParseAeCdta(bytes.AsSpan(start, len), out int w, out int h, out int f))
            {
                width = w;
                height = h;
                fps = f;
                foundCompDims = true;
            }
            else if (fourCc is "tdmn" or "tdsn" or "Utf8" or "utf8" or "fnam")
            {
                string s = CleanAsciiOrUtf8(bytes.AsSpan(start, len));
                if (!string.IsNullOrWhiteSpace(s))
                {
                    if (fourCc == "tdmn" || s.StartsWith("ADBE ", StringComparison.Ordinal) || s.StartsWith("CC ", StringComparison.Ordinal))
                    {
                        matchNames.Add(s);
                    }
                    else if (IsUsefulAeLayerName(s) && textCandidates.Count < 6 && !textCandidates.Contains(s, StringComparer.OrdinalIgnoreCase))
                    {
                        textCandidates.Add(s);
                    }
                }
            }
            else if (fourCc == "btdk")
            {
                string? extracted = ExtractTextFromAeBtdk(bytes.AsSpan(start, len));
                if (!string.IsNullOrWhiteSpace(extracted) && !textCandidates.Contains(extracted, StringComparer.OrdinalIgnoreCase))
                {
                    textCandidates.Insert(0, extracted);
                }
            }
            });
        }

        // Also scan ASCII strings for well-known AE effect signatures in case they live inside nested custom chunks
        ScanAeEffectTokens(bytes, matchNames);

        return BuildAeConvertedProject(
            "After Effects (.aep)",
            projectName,
            width,
            height,
            fps,
            matchNames,
            textCandidates,
            seenEffects,
            isBinaryAep: true);
    }

    // =========================================================================
    // 4. ADOBE AFTER EFFECTS XML (.aepx) PARSER (Real Adobe XML + Simplified XML)
    // =========================================================================
    public static ExternalConversionResult ConvertAepxXml(string xmlContent, string projectName)
    {
        XDocument doc = XDocument.Parse(xmlContent);
        int width = ReadFirstInt(doc, ["width", "Width"], 1920);
        int height = ReadFirstInt(doc, ["height", "Height"], 1080);
        int fps = ReadFirstInt(doc, ["fps", "frameRate", "FrameRate"], 60) >= 45 ? 60 : 30;

        // Parse real Adobe AE <cdta bdata="..."/> hex composition header if present
        foreach (XElement cdta in doc.Descendants().Where(e => e.Name.LocalName.Equals("cdta", StringComparison.OrdinalIgnoreCase)))
        {
            string? bdata = (string?)cdta.Attribute("bdata");
            if (!string.IsNullOrWhiteSpace(bdata) && TryParseHexBytes(bdata, out byte[] raw) &&
                TryParseAeCdta(raw, out int w, out int h, out int f))
            {
                width = w;
                height = h;
                fps = f;
                break;
            }
        }

        HashSet<string> matchNames = new(StringComparer.OrdinalIgnoreCase);
        List<string> textLayers = [];
        HashSet<string> seenEffects = new(StringComparer.OrdinalIgnoreCase);

        foreach (XElement el in doc.Descendants())
        {
            string local = el.Name.LocalName;
            if (local.Equals("TextLayer", StringComparison.OrdinalIgnoreCase) ||
                local.Equals("text", StringComparison.OrdinalIgnoreCase))
            {
                string text = (string?)el.Attribute("text") ?? (string?)el.Attribute("name") ?? el.Value.Trim();
                if (!string.IsNullOrWhiteSpace(text) && !textLayers.Contains(text, StringComparer.OrdinalIgnoreCase))
                {
                    textLayers.Add(text);
                }
            }
            else if (local.Equals("Effect", StringComparison.OrdinalIgnoreCase))
            {
                string fxName = (string?)el.Attribute("name") ?? el.Value.Trim();
                if (!string.IsNullOrWhiteSpace(fxName))
                {
                    matchNames.Add(fxName);
                }
            }
            else if (local.Equals("tdmn", StringComparison.OrdinalIgnoreCase))
            {
                string val = el.Value.Trim();
                if (!string.IsNullOrWhiteSpace(val)) matchNames.Add(val);
            }
            else if (local.Equals("tdsn", StringComparison.OrdinalIgnoreCase))
            {
                string val = el.Value.Trim();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    if (val.Contains("Spectrum", StringComparison.OrdinalIgnoreCase) ||
                        val.Contains("Waveform", StringComparison.OrdinalIgnoreCase) ||
                        val.Contains("Glow", StringComparison.OrdinalIgnoreCase) ||
                        val.Contains("Particle", StringComparison.OrdinalIgnoreCase) ||
                        val.Contains("Vignette", StringComparison.OrdinalIgnoreCase))
                    {
                        matchNames.Add(val);
                    }
                    else if (IsUsefulAeLayerName(val) && textLayers.Count < 4 && !textLayers.Contains(val, StringComparer.OrdinalIgnoreCase))
                    {
                        textLayers.Add(val);
                    }
                }
            }
            else if (local.Equals("btdk", StringComparison.OrdinalIgnoreCase))
            {
                string? bdata = (string?)el.Attribute("bdata");
                if (!string.IsNullOrWhiteSpace(bdata) && TryParseHexBytes(bdata, out byte[] raw))
                {
                    string? extracted = ExtractTextFromAeBtdk(raw);
                    if (!string.IsNullOrWhiteSpace(extracted) && !textLayers.Contains(extracted, StringComparer.OrdinalIgnoreCase))
                    {
                        textLayers.Insert(0, extracted);
                    }
                }
            }
        }

        return BuildAeConvertedProject(
            "After Effects XML (.aepx)",
            projectName,
            width,
            height,
            fps,
            matchNames,
            textLayers,
            seenEffects,
            isBinaryAep: false);
    }

    private static ExternalConversionResult BuildAeConvertedProject(
        string sourceFormat,
        string projectName,
        int width,
        int height,
        int fps,
        HashSet<string> matchNames,
        List<string> textLayers,
        HashSet<string> seenEffects,
        bool isBinaryAep)
    {
        CanvasPreset preset = width == height
            ? CanvasPreset.Square1x1
            : height > width
                ? CanvasPreset.Portrait9x16
                : CanvasPreset.Landscape16x9;
        int normalizedFps = fps >= 45 ? 60 : 30;

        Project project = Project.CreateDefault(projectName, preset, normalizedFps);
        project.Tracks.Clear();

        List<string> converted = [$"Composition canvas -> {preset} ({width}x{height}) @ {normalizedFps} FPS"];
        List<string> warnings = [];
        long durationUs = 30_000_000;
        int z = 0;

        foreach (string fx in matchNames)
        {
            if (fx.Contains("AudSpect", StringComparison.OrdinalIgnoreCase) ||
                fx.Contains("Audio Spectrum", StringComparison.OrdinalIgnoreCase))
            {
                if (seenEffects.Add("spectrum"))
                {
                    AddTrackWithClip(project, ref z, TrackType.Visualizer, "AE Spectrum", CreateVizClip("AE Spectrum", VisualizerStyle.Spectrum, "#38BDF8", 64, durationUs));
                    converted.Add($"Effect '{fx}' -> Spectrum Visualizer");
                }
            }
            else if (fx.Contains("AudWave", StringComparison.OrdinalIgnoreCase) ||
                     fx.Contains("Audio Waveform", StringComparison.OrdinalIgnoreCase))
            {
                if (seenEffects.Add("waveform"))
                {
                    AddTrackWithClip(project, ref z, TrackType.Visualizer, "AE Waveform", CreateVizClip("AE Waveform", VisualizerStyle.Waveform, "#38BDF8", 64, durationUs));
                    converted.Add($"Effect '{fx}' -> Waveform Visualizer");
                }
            }
            else if (fx.Contains("Particle", StringComparison.OrdinalIgnoreCase) ||
                     fx.Contains("Particular", StringComparison.OrdinalIgnoreCase))
            {
                if (seenEffects.Add("particles"))
                {
                    AddTrackWithClip(project, ref z, TrackType.Visualizer, "AE Particles", CreateVizClip("AE Particles", VisualizerStyle.Particles, "#FDE047", 64, durationUs));
                    converted.Add($"Effect '{fx}' -> Particles Visualizer");
                }
            }
            else if (fx.Contains("ADBE Glo2", StringComparison.OrdinalIgnoreCase) ||
                     fx.Contains("Glow", StringComparison.OrdinalIgnoreCase) ||
                     fx.Contains("Optical Glow", StringComparison.OrdinalIgnoreCase))
            {
                if (seenEffects.Add("glow"))
                {
                    AddTrackWithClip(project, ref z, TrackType.Effect, "AE Glow", new Clip
                    {
                        Id = $"clp_{Guid.NewGuid():N}",
                        Name = "AE Glow",
                        Type = TrackType.Effect,
                        DurationUs = durationUs,
                        SourceOutUs = durationUs,
                        TimingBehavior = TimingBehavior.FullTrack,
                        Effect = EffectPayload.CreateGlow()
                    });
                    converted.Add($"Effect '{fx}' -> Glow Effect");
                }
            }
            else if (fx.Contains("Vignette", StringComparison.OrdinalIgnoreCase))
            {
                if (seenEffects.Add("vignette"))
                {
                    AddTrackWithClip(project, ref z, TrackType.Effect, "AE Vignette", new Clip
                    {
                        Id = $"clp_{Guid.NewGuid():N}",
                        Name = "AE Vignette",
                        Type = TrackType.Effect,
                        DurationUs = durationUs,
                        SourceOutUs = durationUs,
                        TimingBehavior = TimingBehavior.FullTrack,
                        Effect = EffectPayload.CreateVignette()
                    });
                    converted.Add($"Effect '{fx}' -> Vignette Effect");
                }
            }
            else if (fx.Contains("Wiggle", StringComparison.OrdinalIgnoreCase) ||
                     fx.Contains("Shake", StringComparison.OrdinalIgnoreCase) ||
                     fx.Contains("Twitch", StringComparison.OrdinalIgnoreCase))
            {
                if (seenEffects.Add("pulse"))
                {
                    AddTrackWithClip(project, ref z, TrackType.Effect, "AE Bass Pulse", new Clip
                    {
                        Id = $"clp_{Guid.NewGuid():N}",
                        Name = "AE Bass Pulse",
                        Type = TrackType.Effect,
                        DurationUs = durationUs,
                        SourceOutUs = durationUs,
                        TimingBehavior = TimingBehavior.FullTrack,
                        Effect = EffectPayload.CreateBassPulse()
                    });
                    converted.Add($"Effect '{fx}' -> Bass Pulse Effect");
                }
            }
            else if (!fx.StartsWith("ADBE ", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(fx))
            {
                warnings.Add($"AE-specific effect skipped: '{fx}'.");
            }
        }

        foreach (string txt in textLayers.Take(5))
        {
            AddTrackWithClip(project, ref z, TrackType.Text, "AE Text", new Clip
            {
                Id = $"clp_{Guid.NewGuid():N}",
                Name = txt.Length > 24 ? txt[..24] : txt,
                Type = TrackType.Text,
                DurationUs = durationUs,
                SourceOutUs = durationUs,
                TimingBehavior = TimingBehavior.FullTrack,
                Transform = new Transform2D(),
                Text = new TextPayload { Content = txt, Color = "#FFFFFF" }
            });
            converted.Add($"Text -> '{txt}'");
        }

        // If the AE project had no directly mappable AE audio/text effects (e.g. custom 3rd-party plugins),
        // still import a usable template title + visualizer so the user is never blocked with a dead error!
        if (project.Tracks.Count == 0)
        {
            AddTrackWithClip(project, ref z, TrackType.Visualizer, "AE Spectrum", CreateVizClip("AE Spectrum", VisualizerStyle.Spectrum, "#38BDF8", 64, durationUs));
            AddTrackWithClip(project, ref z, TrackType.Text, "AE Title", new Clip
            {
                Id = $"clp_{Guid.NewGuid():N}",
                Name = projectName,
                Type = TrackType.Text,
                DurationUs = durationUs,
                SourceOutUs = durationUs,
                TimingBehavior = TimingBehavior.FullTrack,
                Transform = new Transform2D { Y = ModulatedFloat.From(0.82) },
                Text = new TextPayload { Content = projectName, Color = "#FFFFFF" }
            });
            converted.Add("Starter Visualizer + Title from AE Composition");
            warnings.Add(isBinaryAep
                ? "Binary .aep uses proprietary AE plugins/expressions; imported composition dimensions and starter layers."
                : "No built-in AE Audio Spectrum/Waveform/Text effects matched; imported composition dimensions and starter layers.");
        }

        return new ExternalConversionResult(true, sourceFormat, project, converted, warnings);
    }

    /// <summary>
    /// Builds a single undoable command that merges converted tracks (and any extracted .viz image assets) into an active project.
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

        foreach (MediaAsset asset in conversion.ConvertedProject.Assets)
        {
            ops.Add(new ImportAssetCommand(targetProject, asset, setAsPrimaryAudio: false));
        }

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

    // =========================================================================
    // HELPERS: Container Unwrapping, RIFX Walker, JSON/XML Extraction
    // =========================================================================
    private static Clip CreateVizClip(string name, VisualizerStyle style, string color, int barCount, long durationUs) => new()
    {
        Id = $"clp_{Guid.NewGuid():N}",
        Name = name,
        Type = TrackType.Visualizer,
        DurationUs = durationUs,
        SourceOutUs = durationUs,
        TimingBehavior = TimingBehavior.FullTrack,
        Transform = new Transform2D(),
        Visualizer = new VisualizerPayload
        {
            Style = style,
            PrimaryColor = color,
            BarCount = Math.Clamp(barCount, 8, 256)
        }
    };

    private static void AttachExtractedImages(
        Project project,
        ref int z,
        long durationUs,
        IReadOnlyList<string>? extractedImages,
        List<string> converted)
    {
        if (extractedImages is null || extractedImages.Count == 0) return;
        foreach (string imgPath in extractedImages.Take(3))
        {
            MediaAsset asset = new()
            {
                Id = $"asset_{Guid.NewGuid():N}"[..18],
                DisplayName = Path.GetFileName(imgPath),
                Type = MediaAssetType.Image,
                PathMode = AssetPathMode.Absolute,
                Path = imgPath
            };
            project.Assets.Add(asset);
            AddTrackWithClip(project, ref z, TrackType.Image, $"VIZ {asset.DisplayName}", new Clip
            {
                Id = $"clp_{Guid.NewGuid():N}",
                Name = asset.DisplayName,
                Type = TrackType.Image,
                AssetId = asset.Id,
                DurationUs = durationUs,
                SourceOutUs = durationUs,
                TimingBehavior = TimingBehavior.FullTrack,
                EndBehavior = EndBehavior.HoldLastFrame,
                FitMode = FitMode.Cover,
                Transform = new Transform2D()
            });
            converted.Add($"Embedded Image -> '{asset.DisplayName}'");
        }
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

    private static string ExtractTextPayload(
        byte[] bytes,
        string baseName,
        string? extractAssetsDirectory,
        List<string> extractedImages)
    {
        // A. GZIP header (0x1F 0x8B) — standard modern Avee Player .viz format!
        if (bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
        {
            using MemoryStream ms = new(bytes);
            using GZipStream gz = new(ms, CompressionMode.Decompress);
            using StreamReader sr = new(gz, Encoding.UTF8);
            return sr.ReadToEnd().TrimStart('\uFEFF');
        }

        // B. ZIP header ('PK\x03\x04') — packaged .viz with JSON/XML + embedded PNG/JPG
        if (bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B)
        {
            using MemoryStream ms = new(bytes);
            using ZipArchive archive = new(ms, ZipArchiveMode.Read);

            if (!string.IsNullOrWhiteSpace(extractAssetsDirectory))
            {
                string safeFolder = string.Join("_", baseName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
                string targetDir = Path.Combine(extractAssetsDirectory, $"ImportedViz_{(string.IsNullOrWhiteSpace(safeFolder) ? "pkg" : safeFolder)}");
                foreach (ZipArchiveEntry imgEntry in archive.Entries)
                {
                    string ext = Path.GetExtension(imgEntry.Name).ToLowerInvariant();
                    if (imgEntry.Length > 0 && SupportedImageExtensions.Contains(ext))
                    {
                        Directory.CreateDirectory(targetDir);
                        string outPath = Path.Combine(targetDir, Path.GetFileName(imgEntry.Name));
                        imgEntry.ExtractToFile(outPath, overwrite: true);
                        extractedImages.Add(outPath);
                    }
                }
            }

            // Prefer .json / .xml / .viz / .txt; fall back to first non-image text entry
            ZipArchiveEntry? dataEntry = archive.Entries.FirstOrDefault(e =>
                    e.Length > 0 && (
                        e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.EndsWith(".viz", StringComparison.OrdinalIgnoreCase) ||
                        e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
                ?? archive.Entries.FirstOrDefault(e =>
                    e.Length > 0 && !SupportedImageExtensions.Contains(Path.GetExtension(e.Name).ToLowerInvariant()));

            if (dataEntry is null) return string.Empty;

            using MemoryStream entryMs = new();
            using (Stream s = dataEntry.Open()) s.CopyTo(entryMs);
            byte[] inner = entryMs.ToArray();
            if (inner.Length >= 2 && inner[0] == 0x1F && inner[1] == 0x8B)
            {
                using MemoryStream gzMs = new(inner);
                using GZipStream gz = new(gzMs, CompressionMode.Decompress);
                using StreamReader sr = new(gz, Encoding.UTF8);
                return sr.ReadToEnd().TrimStart('\uFEFF');
            }
            return Encoding.UTF8.GetString(inner).TrimStart('\uFEFF');
        }

        return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    }

    private static void WalkRifxChunks(byte[] data, int start, int end, Action<string, int, int> onChunk, int depth = 0)
    {
        if (depth > 16) return;
        int pos = start;
        while (pos + 8 <= end)
        {
            string fourCc = Encoding.ASCII.GetString(data, pos, 4);
            uint sizeU32 = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 4, 4));
            if (sizeU32 > (uint)(end - pos - 8))
            {
                break;
            }
            int size = (int)sizeU32;
            int payloadStart = pos + 8;

            if ((fourCc == "LIST" || fourCc == "RIFX") && size >= 4)
            {
                WalkRifxChunks(data, payloadStart + 4, payloadStart + size, onChunk, depth + 1);
            }
            else
            {
                onChunk(fourCc, payloadStart, size);
            }

            int padded = size + (size & 1);
            pos = payloadStart + padded;
        }
    }

    private static bool TryParseAeCdta(ReadOnlySpan<byte> span, out int width, out int height, out int fps)
    {
        width = 1920;
        height = 1080;
        fps = 60;
        if (span.Length < 144) return false;

        int w = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(140, 2));
        int h = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(142, 2));
        if (w is < 128 or > 8192 || h is < 128 or > 8192)
        {
            return false;
        }

        int f = span.Length >= 14 ? BinaryPrimitives.ReadUInt16BigEndian(span.Slice(12, 2)) : 60;
        width = w;
        height = h;
        fps = f is >= 15 and <= 120 ? f : 60;
        return true;
    }

    private static void ScanAeEffectTokens(byte[] bytes, HashSet<string> matchNames)
    {
        string latin1 = Encoding.Latin1.GetString(bytes);
        (string Token, string MappedName)[] known =
        [
            ("ADBE AudSpect", "ADBE AudSpect"),
            ("Audio Spectrum", "Audio Spectrum"),
            ("ADBE AudWave", "ADBE AudWave"),
            ("Audio Waveform", "Audio Waveform"),
            ("ADBE Glo2", "ADBE Glo2"),
            ("CC Particle", "CC Particle"),
            ("Particular", "Particular"),
            ("CC Vignette", "CC Vignette")
        ];

        foreach ((string token, string mapped) in known)
        {
            if (latin1.Contains(token, StringComparison.Ordinal))
            {
                matchNames.Add(mapped);
            }
        }
    }

    private static string? ExtractTextFromAeBtdk(ReadOnlySpan<byte> span)
    {
        string latin1 = Encoding.Latin1.GetString(span);
        int idx = latin1.IndexOf("/0 (", StringComparison.Ordinal);
        if (idx < 0) idx = latin1.IndexOf("/Text (", StringComparison.Ordinal);
        if (idx < 0) return null;

        int parenStart = latin1.IndexOf('(', idx);
        if (parenStart < 0 || parenStart + 1 >= span.Length) return null;
        int parenEnd = latin1.IndexOf(')', parenStart + 1);
        if (parenEnd <= parenStart + 1) return null;

        ReadOnlySpan<byte> slice = span.Slice(parenStart + 1, parenEnd - parenStart - 1);
        string decoded = slice.Length >= 2 && slice[0] == 0xFE && slice[1] == 0xFF
            ? Encoding.BigEndianUnicode.GetString(slice[2..])
            : Encoding.UTF8.GetString(slice);

        decoded = decoded.Replace("\r", " ").Replace("\n", " ").Trim();
        return decoded.Length is >= 1 and <= 120 ? decoded : null;
    }

    private static string CleanAsciiOrUtf8(ReadOnlySpan<byte> span)
    {
        int end = span.IndexOf((byte)0);
        ReadOnlySpan<byte> trimmed = end >= 0 ? span[..end] : span;
        string s = Encoding.UTF8.GetString(trimmed).Trim();
        return s.Length > 0 && s.All(ch => !char.IsControl(ch)) ? s : string.Empty;
    }

    private static bool IsUsefulAeLayerName(string s) =>
        s.Length is >= 2 and <= 64 &&
        !s.StartsWith("ADBE", StringComparison.OrdinalIgnoreCase) &&
        !s.StartsWith("(-", StringComparison.Ordinal) &&
        !s.Equals("Root", StringComparison.OrdinalIgnoreCase) &&
        !s.Equals("Solids", StringComparison.OrdinalIgnoreCase) &&
        !s.Equals("Effects", StringComparison.OrdinalIgnoreCase) &&
        !s.Equals("Transform", StringComparison.OrdinalIgnoreCase) &&
        !s.Equals("Source Text", StringComparison.OrdinalIgnoreCase);

    private static bool TryParseHexBytes(string hex, out byte[] bytes)
    {
        string clean = new(hex.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (clean.Length < 2 || (clean.Length & 1) != 0)
        {
            bytes = [];
            return false;
        }
        try
        {
            bytes = Convert.FromHexString(clean);
            return true;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }

    private static string? ReadJsonString(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.String)
            {
                string? val = prop.GetString();
                if (!string.IsNullOrWhiteSpace(val)) return val;
            }
        }
        return null;
    }

    private static int ReadJsonInt(JsonElement obj, string[] names, int fallback)
    {
        foreach (string name in names)
        {
            if (obj.TryGetProperty(name, out JsonElement prop))
            {
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int v) && v > 0)
                    return Math.Clamp(v, 8, 256);
                if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int sv) && sv > 0)
                    return Math.Clamp(sv, 8, 256);
            }
        }
        return fallback;
    }

    private static string ReadJsonColor(JsonElement obj, string fallback)
    {
        foreach (string key in new[] { "color", "colorFrom", "color1", "primaryColor", "Color" })
        {
            if (!obj.TryGetProperty(key, out JsonElement prop)) continue;
            if (prop.ValueKind == JsonValueKind.String)
            {
                string? normalized = NormalizeColorString(prop.GetString());
                if (normalized is not null) return normalized;
            }
            else if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out long argb))
            {
                uint u = unchecked((uint)argb);
                return $"#{(u >> 16) & 0xFF:X2}{(u >> 8) & 0xFF:X2}{u & 0xFF:X2}";
            }
        }
        return fallback;
    }

    private static string? NormalizeColorString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = "#" + s[2..];
        if (!s.StartsWith('#') && (s.Length is 6 or 8) && s.All(Uri.IsHexDigit)) s = "#" + s;
        if (s.StartsWith('#') && s.Length == 7) return s;
        if (s.StartsWith('#') && s.Length == 9) return "#" + s[3..];
        return null;
    }

    private static string ReadHexAttr(XElement el, string fallback)
    {
        string? raw = (string?)el.Attribute("color")
            ?? (string?)el.Attribute("colorFrom")
            ?? (string?)el.Attribute("primaryColor")
            ?? (string?)el.Attribute("Color");
        return NormalizeColorString(raw) ?? fallback;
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
