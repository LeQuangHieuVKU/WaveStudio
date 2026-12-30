using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using WaveStudio.Core.Animation;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Media;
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
/// Ground-truth pure stdlib importer/converter for:
/// 1. Avee Player (.viz): ZIP packages with scene.json + extensionless PNG/JPG/GIF/WEBP assets
///    (detected by magic bytes), composition graph flattening (`compositions[0]` -> `composition:N`),
///    wrapped `{ "v": ... }` property extraction (position, scale, colorFrom/colorTo ARGB, barWidth,
///    AudioProvider linking, beat modulation, ColorCorrection, Particles, Text), plus GZIP/plain JSON &amp; XML.
/// 2. Adobe After Effects (.aep binary RIFX &amp; .aepx Adobe XML): structured RIFX tree walker skipping
///    internal camera/marker stubs (`SLay`/`CLay`/`SecL`), parsing `LIST:Item` (`cdta`, `Pin /Als2/alas` footage),
///    `LIST:Layr` (`ADBE Effect Parade`, `btdk` text), and Adobe `.aepx` XML.
/// </summary>
public static class ExternalProjectConverter
{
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

            // 2. Unwrap ZIP or GZIP container (Avee Player .viz packages — magic-byte asset extraction)
            Dictionary<string, ExtractedVizAsset> extractedAssets = new(StringComparer.OrdinalIgnoreCase);
            string payloadText = ExtractTextPayload(bytes, baseName, extractAssetsDirectory, extractedAssets);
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

            // 3. Avee Player JSON (.viz modern format: ZIP->scene.json, GZIP JSON, or plain JSON)
            if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            {
                return ConvertVizJson(trimmed, baseName, extractedAssets);
            }

            // 4. XML payload (.aepx Adobe XML or Avee Player XML)
            if (trimmed.StartsWith('<'))
            {
                bool isAepx = ext == ".aepx"
                    || trimmed.Contains("AfterEffectsProject", StringComparison.OrdinalIgnoreCase)
                    || trimmed.Contains("adobe.com/products/aftereffects", StringComparison.OrdinalIgnoreCase);

                return isAepx
                    ? ConvertAepxXml(trimmed, baseName)
                    : ConvertVizXml(trimmed, baseName, extractedAssets);
            }

            // 5. Fallback scan if binary prefix precedes JSON/XML
            int jsonIdx = payloadText.IndexOf('{');
            int xmlIdx = payloadText.IndexOf('<');
            if (jsonIdx >= 0 && (xmlIdx < 0 || jsonIdx < xmlIdx))
            {
                return ConvertVizJson(payloadText[jsonIdx..], baseName, extractedAssets);
            }
            if (xmlIdx >= 0)
            {
                string xmlSlice = payloadText[xmlIdx..];
                return ext == ".aepx" || xmlSlice.Contains("AfterEffectsProject", StringComparison.OrdinalIgnoreCase)
                    ? ConvertAepxXml(xmlSlice, baseName)
                    : ConvertVizXml(xmlSlice, baseName, extractedAssets);
            }

            return new ExternalConversionResult(false, ext, null, [], [], "Unrecognized file structure (expected .viz JSON/XML/ZIP/GZIP or .aep/.aepx).");
        }
        catch (Exception ex)
        {
            return new ExternalConversionResult(false, ext, null, [], [], $"Conversion failed: {ex.Message}");
        }
    }

    // =========================================================================
    // 1. AVEE PLAYER (.viz) FULL COMPOSITION GRAPH + PROPERTY JSON PARSER
    // =========================================================================
    private sealed record ExtractedVizAsset(string ZipEntryName, string ExtractedPath, MediaAssetType MediaType);

    private sealed record AveeAudioProviderSpec(
        bool IsWaveform,
        int SampleOutCount,
        int LowerHz,
        int HigherHz,
        bool Mirrored,
        double Smooth,
        int FilterRadius,
        double OutputMultiplier,
        bool LinearFrequency);

    private readonly record struct AveeParentTransform(double CenterX, double CenterY, double BoxW, double BoxH, double RotationDeg)
    {
        public static AveeParentTransform Identity => new(0.5, 0.5, 1.0, 1.0, 0.0);

        public AveeParentTransform Compose(double localX, double localY, double localSx, double localSy, double localRotDeg = 0.0)
        {
            // Avee uses 0.0 on one axis to mean "aspect-locked square box" on a 16:9 canvas (9/16 = 0.5625)
            double childW = localSx <= 0.001 && localSy > 0.001 ? localSy * 0.5625 : (localSx <= 0.001 ? 1.0 : Math.Abs(localSx));
            double childH = localSy <= 0.001 && localSx > 0.001 ? localSx : (localSy <= 0.001 ? 1.0 : Math.Abs(localSy));

            double dx = (localX - 0.5) * BoxW;
            double dy = (localY - 0.5) * BoxH;
            if (Math.Abs(RotationDeg) > 0.01)
            {
                double rad = RotationDeg * Math.PI / 180.0;
                double c = Math.Cos(rad);
                double s = Math.Sin(rad);
                double rx = dx * c - dy * s;
                double ry = dx * s + dy * c;
                dx = rx;
                dy = ry;
            }
            double wx = CenterX + dx;
            double wy = CenterY + dy;
            double rot = ((RotationDeg + localRotDeg) % 360.0 + 360.0) % 360.0;
            return new AveeParentTransform(wx, wy, BoxW * childW, BoxH * childH, rot);
        }

        public double EffectiveUniformScale => Math.Clamp(Math.Min(BoxW, BoxH), 0.05, 3.0);
    }

    public static ExternalConversionResult ConvertVizJson(string jsonContent, string projectName) =>
        ConvertVizJson(jsonContent, projectName, null);

    private static ExternalConversionResult ConvertVizJson(
        string jsonContent,
        string projectName,
        Dictionary<string, ExtractedVizAsset>? extractedAssets)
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
        long durationUs = 30_000_000;
        int z = 0;

        Dictionary<string, MediaAsset> createdAssetsByEntry = new(StringComparer.OrdinalIgnoreCase);
        bool addedGlow = false;
        bool addedBassPulse = false;

        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("compositions", out JsonElement compsEl) &&
            compsEl.ValueKind == JsonValueKind.Array &&
            compsEl.GetArrayLength() > 0)
        {
            List<JsonElement> compositions = [];
            foreach (JsonElement c in compsEl.EnumerateArray())
            {
                compositions.Add(c);
            }

            // 1. Collect AudioProvider configs (usually in compositions[0], 1-based indexed by Bars.audioProviderIndex)
            List<AveeAudioProviderSpec> audioProviders = CollectAveeAudioProviders(compositions);

            // 2. Flatten composition graph starting from compositions[0] (master output) in exact bottom-to-top Z-order
            HashSet<int> visitedComps = [];
            HashSet<(int Comp, int X, int Y, int W, int H, int Rot)> expandedComps = [];
            FlattenAveeComposition(
                compositions,
                compIndex: 0,
                visitedComps,
                expandedComps,
                audioProviders,
                extractedAssets,
                createdAssetsByEntry,
                project,
                ref z,
                durationUs,
                projectName,
                converted,
                warnings,
                ref addedGlow,
                ref addedBassPulse,
                parentTransform: AveeParentTransform.Identity,
                parentFilter: null,
                parentAdditive: false,
                parentTintColor: null);

            // 3. Only recover unreferenced compositions if comp[0] yielded zero visual tracks
            //    (avoids importing unused draft/scratchpad comps like Avee's orphan Particles or black intro mats!)
            if (project.Tracks.Count == 0)
            {
                for (int ci = 1; ci < compositions.Count; ci++)
                {
                    if (expandedComps.Any(k => k.Comp == ci)) continue;
                    FlattenAveeComposition(
                        compositions,
                        ci,
                        visitedComps,
                        expandedComps,
                        audioProviders,
                        extractedAssets,
                        createdAssetsByEntry,
                        project,
                        ref z,
                        durationUs,
                        projectName,
                        converted,
                        warnings,
                        ref addedGlow,
                        ref addedBassPulse,
                        parentTransform: AveeParentTransform.Identity,
                        parentFilter: null,
                        parentAdditive: false,
                        parentTintColor: null);
                }
            }
        }
        else
        {
            // Flat / simplified Avee JSON format (e.g. { "elements": [ ... ] })
            List<AveeAudioProviderSpec> defaultProviders = [];
            WalkGenericVizJson(
                doc.RootElement,
                defaultProviders,
                extractedAssets,
                createdAssetsByEntry,
                project,
                ref z,
                durationUs,
                projectName,
                converted,
                warnings,
                ref addedGlow,
                ref addedBassPulse);
        }

        // Keep any unreferenced/hidden ZIP images in the project's Assets bin (do NOT dump them full-screen in the center!)
        if (extractedAssets is not null)
        {
            foreach (ExtractedVizAsset ea in extractedAssets.Values)
            {
                if (!createdAssetsByEntry.ContainsKey(ea.ZipEntryName))
                {
                    GetOrCreateVizAsset(project, createdAssetsByEntry, ea);
                }
            }
        }

        if (project.Tracks.Count == 0)
        {
            AddTrackWithClip(project, ref z, TrackType.Visualizer, "VIZ Spectrum", CreateVizClip("VIZ Spectrum", VisualizerStyle.Spectrum, "#38BDF8", "#FFFFFF", 64, durationUs));
            converted.Add("Fallback -> Spectrum Visualizer");
            warnings.Add("No visual elements found; added default Spectrum visualizer.");
        }

        NormalizeVizTrackZOrder(project);
        return new ExternalConversionResult(true, "Avee Player (.viz)", project, converted, warnings);
    }

    private static List<AveeAudioProviderSpec> CollectAveeAudioProviders(List<JsonElement> compositions)
    {
        List<AveeAudioProviderSpec> list = [];
        foreach (JsonElement comp in compositions)
        {
            if (!comp.TryGetProperty("elements", out JsonElement elems) || elems.ValueKind != JsonValueKind.Array)
                continue;
            foreach (JsonElement el in elems.EnumerateArray())
            {
                string? ot = ReadAveeString(el, "objType") ?? ReadAveeString(el, "v");
                if (!string.Equals(ot, "AudioProvider", StringComparison.OrdinalIgnoreCase)) continue;
                string sp = ReadAveeString(el, "sampleProvider") ?? "Spectrum2";
                bool isWave = sp.Contains("Waveform", StringComparison.OrdinalIgnoreCase);
                int count = Math.Clamp(ReadAveeInt(el, "sampleOutCount", 64), 8, 256);
                int low = Math.Clamp((int)Math.Floor(ReadAveeDouble(el, "lowerHz", 30.0)), 0, 10000);
                int high = Math.Clamp((int)Math.Round(ReadAveeDouble(el, "higherHz", 12000.0)), Math.Max(low + 20, 100), 22000);
                bool mirror = ReadAveeInt(el, "mirrorSamples", 0) != 0;
                int filterRadius = ReadAveeInt(el, "filterRadius", 2);
                // Separate spatial smoothing (filterRadius: 0..2 = sharp individual bars; 10..20 = silky ribbon)
                // from temporal smooth so sharp Avee bar spectrums aren't blurred into a mushy ramp!
                double spatialSmooth = filterRadius <= 1
                    ? 0.08
                    : filterRadius <= 3
                        ? 0.25
                        : Math.Clamp(0.45 + (filterRadius / 20.0) * 0.45, 0.45, 0.92);
                double outMult = Math.Clamp(ReadAveeDouble(el, "outputMultiplier", 0.25), 0.05, 3.0);
                bool linearHz = ReadAveeDouble(el, "hzLinearFactor", 0.0) >= 0.5;
                list.Add(new AveeAudioProviderSpec(isWave, count, low, high, mirror, spatialSmooth, filterRadius, outMult, linearHz));
            }
        }
        return list;
    }

    private static bool CompositionHasRealVisualContent(List<JsonElement> compositions, int compIndex, int depth = 0)
    {
        if (depth > 4 || compIndex < 0 || compIndex >= compositions.Count) return false;
        JsonElement comp = compositions[compIndex];
        if (!comp.TryGetProperty("elements", out JsonElement elems) || elems.ValueKind != JsonValueKind.Array) return false;
        foreach (JsonElement el in elems.EnumerateArray())
        {
            if (ReadAveeInt(el, "visible", 1) == 0) continue;
            string ot = ReadAveeString(el, "objType") ?? ReadAveeString(el, "type") ?? string.Empty;
            if (ot.Contains("Bars", StringComparison.OrdinalIgnoreCase) ||
                ot.Contains("Text", StringComparison.OrdinalIgnoreCase) ||
                ot.Contains("Particle", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            string? ci = ReadAveeString(el, "customImage");
            if (!string.IsNullOrWhiteSpace(ci))
            {
                if (ci.StartsWith("local:", StringComparison.OrdinalIgnoreCase)) return true;
                if (ParseCompositionRef(ci) is int sub && CompositionHasRealVisualContent(compositions, sub, depth + 1)) return true;
            }
        }
        return false;
    }

    private static bool IsAdditiveBlendMode(string? bm) =>
        !string.IsNullOrWhiteSpace(bm) && (
            bm.Equals("Add", StringComparison.OrdinalIgnoreCase) ||
            bm.Equals("Screen", StringComparison.OrdinalIgnoreCase) ||
            bm.Equals("AddAlpha", StringComparison.OrdinalIgnoreCase));

    private static void FlattenAveeComposition(
        List<JsonElement> compositions,
        int compIndex,
        HashSet<int> activeStack,
        HashSet<(int Comp, int X, int Y, int W, int H, int Rot)> expandedComps,
        List<AveeAudioProviderSpec> audioProviders,
        Dictionary<string, ExtractedVizAsset>? extractedAssets,
        Dictionary<string, MediaAsset> createdAssetsByEntry,
        Project project,
        ref int z,
        long durationUs,
        string projectName,
        List<string> converted,
        List<string> warnings,
        ref bool addedGlow,
        ref bool addedBassPulse,
        AveeParentTransform parentTransform,
        ImageFilterSettings? parentFilter,
        bool parentAdditive,
        string? parentTintColor)
    {
        // Deduplicate by (compIndex, quantized world transform): skips duplicate BlurEffect passes at the
        // same transform while preserving mirrored twin placements (e.g. left x=0.32 rot=180 + right x=0.68 rot=0)!
        var placementKey = (
            compIndex,
            (int)Math.Round(parentTransform.CenterX * 50.0),
            (int)Math.Round(parentTransform.CenterY * 50.0),
            (int)Math.Round(parentTransform.BoxW * 20.0),
            (int)Math.Round(parentTransform.BoxH * 20.0),
            ((int)Math.Round(parentTransform.RotationDeg) % 360 + 360) % 360);
        if (compIndex < 0 || compIndex >= compositions.Count || activeStack.Contains(compIndex) || !expandedComps.Add(placementKey))
        {
            return;
        }
        activeStack.Add(compIndex);

        try
        {
            JsonElement comp = compositions[compIndex];
            if (!comp.TryGetProperty("elements", out JsonElement elems) || elems.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            // Pre-scan pure-black narrower cutout Bars in this comp (Avee hollow-outline bar trick: white outer + black inner!)
            HashSet<(int X, int Y, int Rot)> hollowBarKeys = [];
            foreach (JsonElement el in elems.EnumerateArray())
            {
                if (ReadAveeInt(el, "visible", 1) == 0) continue;
                string otScan = ReadAveeString(el, "objType") ?? ReadAveeString(el, "type") ?? string.Empty;
                if (!otScan.Contains("Bars", StringComparison.OrdinalIgnoreCase)) continue;
                string? c1 = ReadAveeNestedColor(el, "Segment1", "colorFrom") ?? ReadAveeColor(el, "colorFrom", "color");
                if (string.Equals(c1, "#000000", StringComparison.OrdinalIgnoreCase))
                {
                    (double bx, double by) = ReadAveeVec2(el, "position", 0.5, 0.5);
                    int brot = ((int)Math.Round(ReadAveeDouble(el, "rotation", 0.0)) % 360 + 360) % 360;
                    hollowBarKeys.Add(((int)Math.Round(bx * 100), (int)Math.Round(by * 100), brot));
                }
            }

            foreach (JsonElement el in elems.EnumerateArray())
            {
                string ot = ReadAveeString(el, "objType") ?? ReadAveeString(el, "type") ?? ReadAveeString(el, "v") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(ot) || ot.Equals("AudioProvider", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool visible = ReadAveeInt(el, "visible", 1) != 0;
                if (!visible)
                {
                    continue;
                }

                string tag = CleanLabel(ReadAveeString(el, "tag"));
                string elemName = !string.IsNullOrWhiteSpace(tag) ? tag : CleanLabel(ReadAveeString(el, "_name"));

                (double lx, double ly) = ReadAveeVec2(el, "position", 0.5, 0.5);
                (double lsx, double lsy) = ReadAveeVec2(el, "scale", 1.0, 1.0);
                double lrot = ReadAveeDouble(el, "rotation", 0.0);
                AveeParentTransform composed = parentTransform.Compose(lx, ly, lsx, lsy, lrot);

                // Propagate additive blend (e.g. BlurEffect bm=Add -> gif sao ảnh black background becomes transparent!)
                string? elBm = ReadAveeString(el, "blendMode");
                bool childAdditive = parentAdditive || IsAdditiveBlendMode(elBm);
                string? elColor = ReadAveeColor(el, "color");
                string? childTint = (!string.IsNullOrWhiteSpace(elColor)
                    && !elColor.Equals("#000000", StringComparison.OrdinalIgnoreCase)
                    && !elColor.Equals("#FFFFFF", StringComparison.OrdinalIgnoreCase))
                    ? elColor
                    : parentTintColor;

                // Check if this element references a child pre-composition (`composition:N` or `sourceCompositionIndex`)
                string? customImage = ReadAveeString(el, "customImage");
                string? targetImage = ReadAveeString(el, "TargetImage");
                string? maskImage = ReadAveeString(el, "maskImage");
                int? refCompIdx = ParseCompositionRef(customImage) ?? ParseCompositionRef(targetImage);
                if (refCompIdx is null && el.TryGetProperty("sourceCompositionIndex", out _))
                {
                    int idx = ReadAveeInt(el, "sourceCompositionIndex", -1);
                    if (idx > 0 && idx < compositions.Count) refCompIdx = idx;
                }

                // Extract ColorCorrection filter or rounded-corner MaskImage hint to apply to child composition
                ImageFilterSettings? nextFilter = parentFilter;
                if (ot.Equals("ColorCorrection", StringComparison.OrdinalIgnoreCase))
                {
                    nextFilter = ExtractAveeColorCorrection(el);
                }
                else if (refCompIdx is int maskedTargetIdx &&
                         ParseCompositionRef(maskImage) is int maskCompIdx &&
                         CompositionHasRealVisualContent(compositions, maskedTargetIdx) &&
                         maskCompIdx != compIndex)
                {
                    nextFilter = new ImageFilterSettings
                    {
                        Brightness = parentFilter?.Brightness ?? 0.0,
                        Contrast = parentFilter?.Contrast ?? 1.0,
                        Saturation = parentFilter?.Saturation ?? 1.0,
                        BlurRadiusPx = parentFilter?.BlurRadiusPx ?? 0.0,
                        CircularMask = parentFilter?.CircularMask ?? false,
                        CornerRadius = Math.Max(parentFilter?.CornerRadius ?? 0.0, 0.055),
                        BlackKeyAlpha = parentFilter?.BlackKeyAlpha ?? false,
                        BlendMode = parentFilter?.BlendMode ?? EffectBlendMode.Normal,
                        HueDegrees = parentFilter?.HueDegrees ?? 0.0,
                        TintColor = parentFilter?.TintColor ?? "#FFFFFF00"
                    };
                }

                if (refCompIdx is int childIdx && childIdx != compIndex)
                {
                    FlattenAveeComposition(
                        compositions,
                        childIdx,
                        activeStack,
                        expandedComps,
                        audioProviders,
                        extractedAssets,
                        createdAssetsByEntry,
                        project,
                        ref z,
                        durationUs,
                        projectName,
                        converted,
                        warnings,
                        ref addedGlow,
                        ref addedBassPulse,
                        parentTransform: composed,
                        parentFilter: nextFilter,
                        parentAdditive: childAdditive,
                        parentTintColor: childTint);

                    // If customImage comp only had procedural `internalres:*` color gradient (e.g. colored title fill)
                    // and `maskImage` references a real composition (e.g. transparent PNG song title `thay tbh`), expand the mask!
                    if (ParseCompositionRef(maskImage) is int maskIdx &&
                        maskIdx != compIndex &&
                        !CompositionHasRealVisualContent(compositions, childIdx) &&
                        CompositionHasRealVisualContent(compositions, maskIdx))
                    {
                        FlattenAveeComposition(
                            compositions,
                            maskIdx,
                            activeStack,
                            expandedComps,
                            audioProviders,
                            extractedAssets,
                            createdAssetsByEntry,
                            project,
                            ref z,
                            durationUs,
                            projectName,
                            converted,
                            warnings,
                            ref addedGlow,
                            ref addedBassPulse,
                            parentTransform: composed,
                            parentFilter: nextFilter,
                            parentAdditive: false,
                            parentTintColor: childTint);
                    }
                }

                bool isHollowBar = hollowBarKeys.Contains(((int)Math.Round(lx * 100), (int)Math.Round(ly * 100), ((int)Math.Round(lrot) % 360 + 360) % 360));
                EmitAveeElement(
                    el,
                    ot,
                    elemName,
                    customImage,
                    audioProviders,
                    extractedAssets,
                    createdAssetsByEntry,
                    project,
                    ref z,
                    durationUs,
                    projectName,
                    converted,
                    warnings,
                    ref addedGlow,
                    ref addedBassPulse,
                    parentTransform,
                    parentFilter,
                    parentAdditive,
                    parentTintColor,
                    isHollowBar);
            }
        }
        finally
        {
            activeStack.Remove(compIndex);
        }
    }

    private static void WalkGenericVizJson(
        JsonElement node,
        List<AveeAudioProviderSpec> audioProviders,
        Dictionary<string, ExtractedVizAsset>? extractedAssets,
        Dictionary<string, MediaAsset> createdAssetsByEntry,
        Project project,
        ref int z,
        long durationUs,
        string projectName,
        List<string> converted,
        List<string> warnings,
        ref bool addedGlow,
        ref bool addedBassPulse)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in node.EnumerateArray())
            {
                WalkGenericVizJson(item, audioProviders, extractedAssets, createdAssetsByEntry, project, ref z, durationUs, projectName, converted, warnings, ref addedGlow, ref addedBassPulse);
            }
            return;
        }

        if (node.ValueKind != JsonValueKind.Object) return;

        string? ot = ReadAveeString(node, "objType") ?? ReadAveeString(node, "type") ?? ReadAveeString(node, "Type") ?? ReadAveeString(node, "t");
        if (!string.IsNullOrWhiteSpace(ot) && !ot.Equals("AppDesign", StringComparison.OrdinalIgnoreCase) && !ot.Equals("AudioProvider", StringComparison.OrdinalIgnoreCase))
        {
            string tag = CleanLabel(ReadAveeString(node, "tag"));
            string name = !string.IsNullOrWhiteSpace(tag) ? tag : CleanLabel(ReadAveeString(node, "_name"));
            string? customImage = ReadAveeString(node, "customImage");
            EmitAveeElement(node, ot, name, customImage, audioProviders, extractedAssets, createdAssetsByEntry, project, ref z, durationUs, projectName, converted, warnings, ref addedGlow, ref addedBassPulse, AveeParentTransform.Identity, null, false, null, false);
        }

        foreach (JsonProperty prop in node.EnumerateObject())
        {
            if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array &&
                !prop.Name.Equals("Segment1", StringComparison.OrdinalIgnoreCase) &&
                !prop.Name.Equals("Segment2", StringComparison.OrdinalIgnoreCase) &&
                !prop.Name.Equals("ShapePath", StringComparison.OrdinalIgnoreCase))
            {
                WalkGenericVizJson(prop.Value, audioProviders, extractedAssets, createdAssetsByEntry, project, ref z, durationUs, projectName, converted, warnings, ref addedGlow, ref addedBassPulse);
            }
        }
    }

    private static void EmitAveeElement(
        JsonElement el,
        string ot,
        string elemName,
        string? customImage,
        List<AveeAudioProviderSpec> audioProviders,
        Dictionary<string, ExtractedVizAsset>? extractedAssets,
        Dictionary<string, MediaAsset> createdAssetsByEntry,
        Project project,
        ref int z,
        long durationUs,
        string projectName,
        List<string> converted,
        List<string> warnings,
        ref bool addedGlow,
        ref bool addedBassPulse,
        AveeParentTransform parentTransform,
        ImageFilterSettings? inheritedFilter,
        bool parentAdditive,
        string? parentTintColor,
        bool isHollowBar)
    {
        (double localPx, double localPy) = ReadAveeVec2(el, "position", 0.5, 0.5);
        (double localSx, double localSy) = ReadAveeVec2(el, "scale", 1.0, 1.0);
        (double alignX, double alignY) = ReadAveeVec2(el, "alignmentPosition", 0.5, 0.5);
        double localRot = ReadAveeDouble(el, "rotation", 0.0);
        AveeParentTransform world = parentTransform.Compose(localPx, localPy, localSx, localSy, localRot);
        double px = Math.Clamp(world.CenterX, 0.02, 0.98);
        double py = Math.Clamp(world.CenterY, 0.02, 0.98);
        double normScale = world.EffectiveUniformScale;
        double worldRotDeg = world.RotationDeg;
        bool hasBeatScale = HasAveeBeatMeasure(el, "measureScale");
        bool hasBeatShake = HasAveeBeatMeasure(el, "MeasurePos") || HasAveeMeasureKind(el, "MeasurePos", "ConstantShake");
        string? mScaleWhat = ReadAveeMeasureWhat(el, "measureScale");
        string? mPosWhat = ReadAveeMeasureWhat(el, "MeasurePos");
        string? mRotWhat = ReadAveeMeasureWhat(el, "measureRot");

        if (ot.Equals("Image", StringComparison.OrdinalIgnoreCase) || ot.Equals("ImageElement", StringComparison.OrdinalIgnoreCase))
        {
            // Avee internal vignette texture -> real WaveStudio Vignette effect
            if (string.Equals(customImage, "internalres:vignette80", StringComparison.OrdinalIgnoreCase))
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
                converted.Add("internalres:vignette80 -> Vignette Effect");
                return;
            }

            // Avee background dimmer (`internalres:black` full-screen with alpha 0.2..0.8): darken preceding background clip!
            if (string.Equals(customImage, "internalres:black", StringComparison.OrdinalIgnoreCase) &&
                world.BoxW >= 0.90 && world.BoxH >= 0.90)
            {
                double dimAlpha = ReadAveeHslaAlpha(el, 0.0);
                if (dimAlpha is > 0.05 and < 0.95)
                {
                    Clip? bgClip = project.Tracks
                        .LastOrDefault(t => t.Type is TrackType.Image or TrackType.Gif)
                        ?.Clips.FirstOrDefault();
                    if (bgClip is not null)
                    {
                        bgClip.ImageFilter ??= new ImageFilterSettings();
                        bgClip.ImageFilter.Brightness = Math.Clamp(bgClip.ImageFilter.Brightness - dimAlpha * 0.55, -0.65, 0.5);
                    }
                }
                return;
            }

            // Avee procedural UI solids (`internalres:white` / `internalres:black`): progress bar frame, hollow hole,
            // live `TrackPosition` progress fill, and `1:15 - 2:08` dash!
            if ((string.Equals(customImage, "internalres:white", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(customImage, "internalres:black", StringComparison.OrdinalIgnoreCase)) &&
                world.BoxH <= 0.15 &&
                (world.BoxW <= 0.85 || string.Equals(mScaleWhat, "TrackPosition", StringComparison.OrdinalIgnoreCase)))
            {
                bool isBlackSolid = string.Equals(customImage, "internalres:black", StringComparison.OrdinalIgnoreCase);
                bool isTrackProgress = string.Equals(mScaleWhat, "TrackPosition", StringComparison.OrdinalIgnoreCase);
                double targetW = isTrackProgress
                    ? Math.Clamp(ReadAveeNestedDouble(el, "measureScale", "A", 0.42) * parentTransform.BoxW, 0.02, 1.0)
                    : Math.Clamp(localSx * parentTransform.BoxW, 0.004, 1.0);
                double targetH = Math.Clamp(localSy * parentTransform.BoxH, 0.003, 0.15);

                Transform2D solidTr = new()
                {
                    X = ModulatedFloat.From(px),
                    Y = ModulatedFloat.From(py),
                    Scale = ModulatedFloat.From(isTrackProgress ? 0.002 : targetW),
                    ScaleY = ModulatedFloat.From(targetH),
                    Rotation = ModulatedFloat.From(worldRotDeg),
                    AnchorX = Math.Clamp(alignX, 0.0, 1.0),
                    AnchorY = Math.Clamp(alignY, 0.0, 1.0),
                    Opacity = ModulatedFloat.From(1.0)
                };

                ClipAnimation? solidAnim = null;
                if (isTrackProgress)
                {
                    solidAnim = new ClipAnimation
                    {
                        Tracks =
                        [
                            new AnimationTrack
                            {
                                Id = $"anim_{Guid.NewGuid():N}",
                                PropertyId = "transform.scale",
                                ValueType = PropertyValueType.Vector2,
                                Keyframes =
                                [
                                    new Keyframe { Id = $"kf_{Guid.NewGuid():N}", TimeUs = 0, Value = AnimationValue.FromVector2(0.002, targetH), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                                    new Keyframe { Id = $"kf_{Guid.NewGuid():N}", TimeUs = durationUs, Value = AnimationValue.FromVector2(targetW, targetH), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                                ]
                            }
                        ]
                    };
                }

                string solidLabel = isTrackProgress
                    ? "VIZ Progress Fill"
                    : !string.IsNullOrWhiteSpace(elemName) && !elemName.Equals("Image", StringComparison.OrdinalIgnoreCase)
                        ? elemName
                        : isBlackSolid ? "VIZ Progress Inner" : (targetW <= 0.03 ? "VIZ Time Dash" : "VIZ Progress Frame");

                AddTrackWithClip(project, ref z, TrackType.Image, solidLabel, new Clip
                {
                    Id = $"clp_{Guid.NewGuid():N}",
                    Name = solidLabel,
                    Type = TrackType.Image,
                    AssetId = isBlackSolid ? "__ws_solid_black__" : "__ws_solid_white__",
                    DurationUs = durationUs,
                    SourceOutUs = durationUs,
                    TimingBehavior = TimingBehavior.FullTrack,
                    EndBehavior = EndBehavior.HoldLastFrame,
                    FitMode = FitMode.Stretch,
                    Transform = solidTr,
                    ImageFilter = new ImageFilterSettings { TintColor = isBlackSolid ? "#000000FF" : "#FFFFFF00" },
                    Animation = solidAnim
                });
                converted.Add($"{customImage} -> {solidLabel}");
                return;
            }

            if (string.IsNullOrWhiteSpace(customImage) ||
                customImage.StartsWith("composition:", StringComparison.OrdinalIgnoreCase) ||
                customImage.StartsWith("internalres:", StringComparison.OrdinalIgnoreCase))
            {
                // Pre-comp already expanded, or unsupported internal Avee placeholder texture — skip noise
                return;
            }

            string localKey = customImage.StartsWith("local:", StringComparison.OrdinalIgnoreCase)
                ? customImage["local:".Length..].Trim()
                : customImage.Trim();

            if (extractedAssets is not null && extractedAssets.TryGetValue(localKey, out ExtractedVizAsset? found))
            {
                MediaAsset asset = GetOrCreateVizAsset(project, createdAssetsByEntry, found);
                TrackType trackType = found.MediaType == MediaAssetType.Gif ? TrackType.Gif : TrackType.Image;
                string trackLabel = !string.IsNullOrWhiteSpace(elemName) ? elemName : asset.DisplayName;

                bool cropToFit = ReadAveeInt(el, "keepAspectRatioAndCropToFit", 0) != 0;
                bool isFullScreenBg = Math.Abs(px - 0.5) < 0.04 && Math.Abs(py - 0.5) < 0.04 && world.BoxW >= 0.95 && world.BoxH >= 0.95;
                FitMode fit = (cropToFit || isFullScreenBg) ? FitMode.Cover : FitMode.Contain;

                string blendMode = ReadAveeString(el, "blendMode") ?? string.Empty;
                bool isScreen = blendMode.Equals("Screen", StringComparison.OrdinalIgnoreCase);
                bool isAdditiveOverlay = parentAdditive || IsAdditiveBlendMode(blendMode);
                EffectBlendMode gpuBlend = isScreen
                    ? EffectBlendMode.Screen
                    : isAdditiveOverlay
                        ? EffectBlendMode.Add
                        : (inheritedFilter?.BlendMode ?? EffectBlendMode.Normal);

                // Read Avee HSLA color `h s l a`: e.g. `lưới` has lightness 0.24 (subtle grid!), `nền` has lightness 0.72,
                // and rounded portrait backing (`1000046204`) has `(0,0,0,1)` black tint!
                double hslaL = ReadAveeHslaLightness(el, 1.0);
                double hslaA = ReadAveeHslaAlpha(el, 1.0);
                bool isBlackTintedShape = !isAdditiveOverlay && hslaL <= 0.05 && hslaA >= 0.5;
                double imgOpacity = isAdditiveOverlay && hslaL < 0.85
                    ? Math.Clamp(hslaL * 1.15, 0.14, 1.0)
                    : 1.0;

                double cornerRadius = isFullScreenBg ? 0.0 : (inheritedFilter?.CornerRadius ?? 0.0);
                ImageFilterSettings? imgFilter = inheritedFilter;
                if (isAdditiveOverlay || isBlackTintedShape || cornerRadius > 0.001 || (isFullScreenBg && hslaL < 0.90))
                {
                    imgFilter = new ImageFilterSettings
                    {
                        Brightness = Math.Clamp((inheritedFilter?.Brightness ?? 0.0) - (isFullScreenBg && hslaL < 0.90 ? (1.0 - hslaL) * 0.45 : 0.0), -0.65, 0.5),
                        Contrast = inheritedFilter?.Contrast ?? 1.0,
                        Saturation = inheritedFilter?.Saturation ?? 1.0,
                        BlurRadiusPx = inheritedFilter?.BlurRadiusPx ?? 0.0,
                        CircularMask = inheritedFilter?.CircularMask ?? false,
                        CornerRadius = cornerRadius,
                        BlackKeyAlpha = isAdditiveOverlay,
                        BlendMode = gpuBlend,
                        TintColor = isBlackTintedShape ? "#000000FF" : (inheritedFilter?.TintColor ?? "#FFFFFF00")
                    };
                }

                Transform2D tr = BuildTransform(px, py, normScale, hasBeatScale, hasBeatShake);
                tr.Rotation = ModulatedFloat.From(worldRotDeg);
                tr.Opacity = ModulatedFloat.From(imgOpacity);
                ClipAnimation? imgAnim = BuildAveeMotionAnimation(el, mRotWhat, mPosWhat, px, py, worldRotDeg, durationUs);
                AddTrackWithClip(project, ref z, trackType, trackLabel, new Clip
                {
                    Id = $"clp_{Guid.NewGuid():N}",
                    Name = trackLabel,
                    Type = trackType,
                    AssetId = asset.Id,
                    DurationUs = durationUs,
                    SourceOutUs = durationUs,
                    TimingBehavior = TimingBehavior.FullTrack,
                    EndBehavior = trackType == TrackType.Gif ? EndBehavior.Loop : EndBehavior.HoldLastFrame,
                    FitMode = fit,
                    Transform = tr,
                    ImageFilter = imgFilter,
                    Animation = imgAnim
                });
                converted.Add($"{trackType} '{trackLabel}' ({Path.GetFileName(found.ExtractedPath)})");
            }
            return;
        }

        if (ot.Contains("Bars", StringComparison.OrdinalIgnoreCase) ||
            ot.Contains("Spectrum", StringComparison.OrdinalIgnoreCase) ||
            ot.Contains("Wave", StringComparison.OrdinalIgnoreCase))
        {
            string shapePath = ReadAveeString(el, "ShapePath") ?? ReadAveeString(el, "shape") ?? "HorizontalLine";
            string seg1Type = ReadAveeString(el, "Segment1") ?? "Bars";
            string seg2Type = ReadAveeString(el, "Segment2") ?? "None";

            int apIdx = ReadAveeInt(el, "audioProviderIndex", 1) - 1;
            AveeAudioProviderSpec? ap = apIdx >= 0 && apIdx < audioProviders.Count
                ? audioProviders[apIdx]
                : audioProviders.FirstOrDefault();

            bool isCircle = shapePath.Contains("Circle", StringComparison.OrdinalIgnoreCase) ||
                            shapePath.Contains("Radial", StringComparison.OrdinalIgnoreCase) ||
                            ot.Contains("Radial", StringComparison.OrdinalIgnoreCase) ||
                            ot.Contains("Circle", StringComparison.OrdinalIgnoreCase);
            // Avee Segment1="Line" draws a glowing connected silk ribbon curve (mirrored when Segment2="Line"!),
            // rendered via our upgraded GPU silk-ribbon Waveform shader fed by smoothed spectrum bins!
            bool isLineRibbon = !isCircle && (
                seg1Type.Equals("Line", StringComparison.OrdinalIgnoreCase) ||
                ot.Contains("Wave", StringComparison.OrdinalIgnoreCase) ||
                (ap?.IsWaveform ?? false));
            bool hasDualMirroredRibbon = isLineRibbon && (
                seg2Type.Equals("Line", StringComparison.OrdinalIgnoreCase) ||
                (ap?.Mirrored ?? false));

            VisualizerStyle style = isCircle
                ? VisualizerStyle.Circle
                : isLineRibbon
                    ? VisualizerStyle.Waveform
                    : VisualizerStyle.Spectrum;

            // Colors live inside Segment1 { colorFrom: { v: -1 }, colorTo: { v: -1 } } or on the element itself
            string primary = ReadAveeNestedColor(el, "Segment1", "colorFrom")
                ?? ReadAveeNestedColor(el, "Segment1", "color")
                ?? ReadAveeColor(el, "colorFrom", "color", "primaryColor")
                ?? "#FFFFFF";
            string secondary = ReadAveeNestedColor(el, "Segment1", "colorTo")
                ?? ReadAveeColor(el, "colorTo", "secondaryColor")
                ?? primary;

            // Skip Avee's pure-black hollow-cutout duplicate Bars (#000000 stacked over white Bars)
            if (primary.Equals("#000000", StringComparison.OrdinalIgnoreCase) &&
                secondary.Equals("#000000", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            int barCount = ReadAveeInt(el, "barCount", ap?.SampleOutCount ?? 64);
            double barWidthNorm = ReadAveeNestedDouble(el, "Segment1", "barWidth", 0.65);
            double barThickness = Math.Clamp(barWidthNorm * 7.0, 3.0, 14.0);
            double barGap = isHollowBar
                ? Math.Clamp((1.0 - Math.Clamp(barWidthNorm, 0.15, 0.92)) * 5.0, 1.8, 4.5)
                : Math.Clamp((1.0 - Math.Clamp(barWidthNorm, 0.15, 0.98)) * 5.0, 0.8, 4.5);
            double heightScale = ReadAveeDouble(el, "heightScale", 1.2);
            double barHeightMult = ReadAveeNestedDouble(el, "Segment1", "barHeightMultiplier", 1.0);
            double fixedHeight = Math.Abs(ReadAveeNestedDouble(el, "Segment1", "fixedHeight", 0.0));
            double effectiveSignedHeight = heightScale * barHeightMult;
            bool flipInput = ReadAveeInt(el, "flipInput", 0) != 0;

            // Avee Segment1=Line with Segment2=None & fixedHeight==0 renders a filled glowing mountain wave
            // (whereas Segment1=Line + Segment2=Line with fixedHeight>0 renders twin hollow silk ribbons!).
            bool isFilledAreaWave = isLineRibbon && !hasDualMirroredRibbon && fixedHeight <= 0.002;

            // Calibrate Avee gain using `heightScale * barHeightMultiplier * AudioProvider.outputMultiplier`
            double rawGain = Math.Abs(effectiveSignedHeight) * (ap?.OutputMultiplier ?? 0.25);
            double intensity = isFilledAreaWave
                ? Math.Clamp(0.28 + Math.Sqrt(rawGain) * 0.80, 0.35, 1.05)
                : isLineRibbon
                    ? Math.Clamp(0.24 + Math.Sqrt(rawGain) * 0.95, 0.30, 1.15)
                    : Math.Clamp(0.32 + Math.Sqrt(rawGain) * 0.92, 0.35, 1.25);
            double smoothing = isFilledAreaWave
                ? Math.Clamp(Math.Max(ap?.Smooth ?? 0.82, 0.82), 0.78, 0.94)
                : isLineRibbon
                    ? Math.Clamp(ap?.Smooth ?? 0.86, 0.74, 0.94)
                    : Math.Clamp(ap?.Smooth ?? 0.12, 0.05, 0.92);

            // Exact Avee orientation: preserve rotation (90° vertical bars, 180° inverted mirror waves).
            // A negative single-segment height grows downward == 180° rotation + flipInput toggle!
            double finalRotDeg = worldRotDeg;
            if (!hasDualMirroredRibbon && effectiveSignedHeight < -0.001)
            {
                finalRotDeg = (finalRotDeg + 180.0) % 360.0;
                flipInput = !flipInput;
            }
            if (Math.Abs(finalRotDeg) < 0.01 || Math.Abs(finalRotDeg - 360.0) < 0.01)
            {
                finalRotDeg = 0.0;
            }

            // Preserve Avee dual-offset silk ribbon X (e.g. 0.50 & 0.60 in visualizer_23.viz) & flush bottom edge for filled waves!
            double vizX = px;
            double transformScale = style switch
            {
                VisualizerStyle.Waveform => isFilledAreaWave ? 1.05 : Math.Clamp(world.BoxW * 0.60, 0.35, 1.25),
                VisualizerStyle.Spectrum => Math.Clamp(world.BoxW * 0.85, 0.28, 1.15),
                _ => 1.0
            };
            double vizSize = style switch
            {
                VisualizerStyle.Circle => Math.Clamp(normScale * 0.72, 0.26, 0.72),
                VisualizerStyle.Waveform => isFilledAreaWave ? 0.14 : 0.24,
                _ => Math.Clamp(0.38 * Math.Clamp(world.BoxH / Math.Max(world.BoxW, 0.2), 0.5, 1.5), 0.20, 0.52)
            };
            double clampedY = isFilledAreaWave && py >= 0.92 && Math.Abs(finalRotDeg) < 1.0
                ? 1.0 - vizSize * 0.5 // Anchor filled bottom wave flush to bottom edge (y = 1.00)!
                : style == VisualizerStyle.Spectrum && !hasDualMirroredRibbon && effectiveSignedHeight < -0.001 && Math.Abs(finalRotDeg - 180.0) < 1.0
                    ? Math.Clamp(py + vizSize * transformScale * 0.5, 0.02, 0.96) // Align downward-hanging bars' TOP baseline to py!
                    : Math.Clamp(py, 0.02, 0.98);

            string label = !string.IsNullOrWhiteSpace(elemName) && !elemName.Equals("Bars/Segments", StringComparison.OrdinalIgnoreCase)
                ? elemName
                : style switch
                {
                    VisualizerStyle.Circle => "VIZ Circle",
                    VisualizerStyle.Waveform => isFilledAreaWave ? "VIZ Glow Wave" : "VIZ Silk Wave",
                    _ => isHollowBar ? "VIZ Hollow Bars" : "VIZ Spectrum"
                };

            Transform2D vizTr = BuildTransform(vizX, clampedY, transformScale, hasBeatScale);
            vizTr.Rotation = ModulatedFloat.From(finalRotDeg);

            Clip clip = new()
            {
                Id = $"clp_{Guid.NewGuid():N}",
                Name = label,
                Type = TrackType.Visualizer,
                DurationUs = durationUs,
                SourceOutUs = durationUs,
                TimingBehavior = TimingBehavior.FullTrack,
                Transform = vizTr,
                Visualizer = new VisualizerPayload
                {
                    Style = style,
                    PrimaryColor = primary,
                    SecondaryColor = secondary,
                    Size = vizSize,
                    BarCount = Math.Clamp(barCount, 16, 128),
                    BarThickness = barThickness,
                    BarGap = barGap,
                    LineThickness = 2.2,
                    Amplitude = 0.9,
                    CornerRadius = seg1Type.Contains("Round", StringComparison.OrdinalIgnoreCase) ? 6.0 : 0.5,
                    Mirrored = hasDualMirroredRibbon || (ap?.Mirrored ?? false),
                    FlipInput = flipInput,
                    LinearFrequency = ap?.LinearFrequency ?? false,
                    Hollow = isHollowBar,
                    Filled = isFilledAreaWave,
                    FrequencyMinHz = ap?.LowerHz ?? 30,
                    FrequencyMaxHz = ap?.HigherHz ?? 12000,
                    Smoothing = smoothing,
                    Intensity = ModulatedFloat.From(intensity),
                    Sensitivity = ModulatedFloat.From(1.15)
                }
            };

            AddTrackWithClip(project, ref z, TrackType.Visualizer, label, clip);
            converted.Add($"Bars ({shapePath}/{seg1Type}) -> {style} Visualizer");
            return;
        }

        if (ot.Contains("Particle", StringComparison.OrdinalIgnoreCase))
        {
            string color = parentTintColor ?? ReadAveeColor(el, "color", "colorFrom") ?? "#FDE047";
            string label = !string.IsNullOrWhiteSpace(elemName) ? elemName : "VIZ Particles";
            double pScale = ReadAveeDouble(el, "particleScale", 1.0);
            Clip clip = CreateVizClip(label, VisualizerStyle.Particles, color, "#FFFFFF", 42, durationUs);
            clip.Visualizer!.BarThickness = Math.Clamp(pScale * 0.45, 1.4, 2.8); // Delicate starlight embers, never oversized snowballs
            clip.Transform = BuildTransform(px, Math.Clamp(py, 0.05, 0.95), Math.Clamp(normScale, 0.6, 1.6), hasBeatScale);
            clip.Transform.Opacity = ModulatedFloat.From(0.58);
            AddTrackWithClip(project, ref z, TrackType.Visualizer, label, clip);
            converted.Add($"Particles -> '{label}'");
            return;
        }

        if (ot.Equals("Text", StringComparison.OrdinalIgnoreCase) || ot.Equals("TextElement", StringComparison.OrdinalIgnoreCase))
        {
            string rawText = ReadAveeString(el, "text") ?? ReadAveeString(el, "customText") ?? string.Empty;
            string cleanText = ResolveAveeTextPlaceholders(rawText, projectName);
            string color = ReadAveeColor(el, "color") ?? "#FFFFFF";
            double fontSize = Math.Clamp(ReadAveeDouble(el, "fontSize", 46.0), 18.0, 120.0);
            TextAlignment align = px < 0.28
                ? TextAlignment.Left
                : px > 0.72
                    ? TextAlignment.Right
                    : TextAlignment.Center;
            double textX = align == TextAlignment.Left ? Math.Max(px, 0.025) : align == TextAlignment.Right ? Math.Min(px, 0.975) : px;
            bool isClockToken = cleanText.Contains("{TimeCurrent}", StringComparison.OrdinalIgnoreCase)
                || cleanText.Contains("{TimeRemaining}", StringComparison.OrdinalIgnoreCase)
                || cleanText.Contains("{TimeLength}", StringComparison.OrdinalIgnoreCase);
            double textY = isClockToken ? Math.Clamp(py - 0.032, 0.04, 0.96) : Math.Clamp(py, 0.05, 0.96);
            string label = !string.IsNullOrWhiteSpace(elemName) && !elemName.Equals("Text", StringComparison.OrdinalIgnoreCase)
                ? elemName
                : (cleanText.Length > 24 ? cleanText[..24] : cleanText);

            Transform2D textTr = BuildTransform(textX, textY, 1.0, hasBeatScale);
            AddTrackWithClip(project, ref z, TrackType.Text, label, new Clip
            {
                Id = $"clp_{Guid.NewGuid():N}",
                Name = label,
                Type = TrackType.Text,
                DurationUs = durationUs,
                SourceOutUs = durationUs,
                TimingBehavior = TimingBehavior.FullTrack,
                // Avee fontSize is already final display height; keep Scale=1.0 so text isn't shrunk in half!
                Transform = textTr,
                Text = new TextPayload
                {
                    Content = cleanText,
                    FontSize = fontSize,
                    FontWeight = TextFontWeight.Bold,
                    Alignment = align,
                    Color = color,
                    ShadowEnabled = true,
                    ShadowColor = "#000000"
                }
            });
            converted.Add($"Text -> '{cleanText}'");
            return;
        }

        // Only emit subtle Glow for genuinely additive/screen luminous BlurEffects (SKIP black drop-shadow PreMulAlpha blurs!)
        if (!addedGlow && (
            ot.Contains("Bloom", StringComparison.OrdinalIgnoreCase) ||
            ot.Contains("BlurEffect", StringComparison.OrdinalIgnoreCase) ||
            ot.Contains("MotionBlur", StringComparison.OrdinalIgnoreCase) ||
            ot.Contains("Glow", StringComparison.OrdinalIgnoreCase)))
        {
            string bm = ReadAveeString(el, "blendMode") ?? string.Empty;
            string blurColor = ReadAveeColor(el, "color") ?? "#FFFFFF";
            bool isBlackShadow = blurColor.Equals("#000000", StringComparison.OrdinalIgnoreCase)
                || bm.Equals("PreMulAlpha", StringComparison.OrdinalIgnoreCase);
            if (isBlackShadow)
            {
                return;
            }

            addedGlow = true;
            EffectPayload glow = EffectPayload.CreateGlow();
            glow.RadiusPx = Math.Clamp(ReadAveeDouble(el, "blurRadius", 4.0) * 1.5, 2.0, 10.0);
            glow.Intensity = ModulatedFloat.From(0.32);
            glow.Threshold = 0.68; // High threshold: glow bright highlights/waves only, never blow out portraits!
            AddTrackWithClip(project, ref z, TrackType.Effect, "VIZ Glow", new Clip
            {
                Id = $"clp_{Guid.NewGuid():N}",
                Name = "VIZ Glow",
                Type = TrackType.Effect,
                DurationUs = durationUs,
                SourceOutUs = durationUs,
                TimingBehavior = TimingBehavior.FullTrack,
                Effect = glow
            });
            converted.Add($"{ot} -> Glow Effect");
            return;
        }

        if (!addedBassPulse && (hasBeatShake || ot.Contains("Shake", StringComparison.OrdinalIgnoreCase) || ot.Contains("BassPulse", StringComparison.OrdinalIgnoreCase)))
        {
            addedBassPulse = true;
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
            converted.Add($"{ot} -> Bass Pulse Effect");
        }
        else if (ot.Contains("Vignette", StringComparison.OrdinalIgnoreCase))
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
            converted.Add($"{ot} -> Vignette Effect");
        }
        else if (ot is "LiquifyEffect" or "MirrorEffect" or "BulgePinchEffect" or "CurveEffect")
        {
            string msg = $"Avee-specific shader '{ot}' is not natively emulated (base layers preserved).";
            if (!warnings.Contains(msg)) warnings.Add(msg);
        }
    }

    // =========================================================================
    // 2. AVEE PLAYER (.viz) LEGACY XML PARSER
    // =========================================================================
    public static ExternalConversionResult ConvertVizXml(string xmlContent, string projectName) =>
        ConvertVizXml(xmlContent, projectName, null);

    private static ExternalConversionResult ConvertVizXml(
        string xmlContent,
        string projectName,
        Dictionary<string, ExtractedVizAsset>? extractedAssets)
    {
        XDocument doc = XDocument.Parse(xmlContent);
        Project project = Project.CreateDefault(projectName, CanvasPreset.Landscape16x9, 60);
        project.Tracks.Clear();

        List<string> converted = [];
        List<string> warnings = [];
        long durationUs = 30_000_000;
        int z = 0;

        Dictionary<string, MediaAsset> createdAssetsByEntry = new(StringComparer.OrdinalIgnoreCase);
        if (extractedAssets is not null)
        {
            foreach (ExtractedVizAsset ea in extractedAssets.Values)
            {
                MediaAsset asset = GetOrCreateVizAsset(project, createdAssetsByEntry, ea);
                TrackType tt = ea.MediaType == MediaAssetType.Gif ? TrackType.Gif : TrackType.Image;
                AddTrackWithClip(project, ref z, tt, $"VIZ {asset.DisplayName}", new Clip
                {
                    Id = $"clp_{Guid.NewGuid():N}",
                    Name = asset.DisplayName,
                    Type = tt,
                    AssetId = asset.Id,
                    DurationUs = durationUs,
                    SourceOutUs = durationUs,
                    TimingBehavior = TimingBehavior.FullTrack,
                    EndBehavior = tt == TrackType.Gif ? EndBehavior.Loop : EndBehavior.HoldLastFrame,
                    FitMode = FitMode.Cover,
                    Transform = new Transform2D()
                });
                converted.Add($"Embedded {tt} -> '{asset.DisplayName}'");
            }
        }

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

            if (typeAttr.Contains("Bars", StringComparison.OrdinalIgnoreCase) ||
                typeAttr.Contains("Spectrum", StringComparison.OrdinalIgnoreCase) ||
                typeAttr.Contains("Wave", StringComparison.OrdinalIgnoreCase))
            {
                bool isWave = typeAttr.Contains("Wave", StringComparison.OrdinalIgnoreCase);
                bool radial = !isWave && (
                    typeAttr.Contains("Radial", StringComparison.OrdinalIgnoreCase) ||
                    typeAttr.Contains("Circle", StringComparison.OrdinalIgnoreCase) ||
                    (shape?.Contains("Circle", StringComparison.OrdinalIgnoreCase) ?? false));
                VisualizerStyle style = isWave ? VisualizerStyle.Waveform : radial ? VisualizerStyle.Circle : VisualizerStyle.Spectrum;
                string label = style == VisualizerStyle.Circle ? "VIZ Circle" : style == VisualizerStyle.Waveform ? "VIZ Waveform" : "VIZ Spectrum";
                AddTrackWithClip(project, ref z, TrackType.Visualizer, label, CreateVizClip(label, style, color, color, barCount, durationUs));
                converted.Add($"{typeAttr} -> {style} Visualizer");
            }
            else if (typeAttr.Contains("Particle", StringComparison.OrdinalIgnoreCase))
            {
                AddTrackWithClip(project, ref z, TrackType.Visualizer, "VIZ Particles", CreateVizClip("VIZ Particles", VisualizerStyle.Particles, color == "#38BDF8" ? "#FDE047" : color, "#FDE047", 64, durationUs));
                converted.Add($"{typeAttr} -> Particles Visualizer");
            }
            else if (typeAttr.Equals("TextElement", StringComparison.OrdinalIgnoreCase) || typeAttr.Equals("Text", StringComparison.OrdinalIgnoreCase))
            {
                string text = string.IsNullOrWhiteSpace(textVal) ? projectName : textVal.Trim();
                AddTrackWithClip(project, ref z, TrackType.Text, "VIZ Text", new Clip
                {
                    Id = $"clp_{Guid.NewGuid():N}",
                    Name = text.Length > 24 ? text[..24] : text,
                    Type = TrackType.Text,
                    DurationUs = durationUs,
                    SourceOutUs = durationUs,
                    TimingBehavior = TimingBehavior.FullTrack,
                    Transform = new Transform2D(),
                    Text = new TextPayload { Content = text, Color = color == "#38BDF8" ? "#FFFFFF" : color }
                });
                converted.Add($"TextElement -> Text '{text}'");
            }
            else if (typeAttr.Contains("Bloom", StringComparison.OrdinalIgnoreCase) || typeAttr.Contains("BlurEffect", StringComparison.OrdinalIgnoreCase) || typeAttr.Contains("Glow", StringComparison.OrdinalIgnoreCase))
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
            else if (typeAttr.Contains("Shake", StringComparison.OrdinalIgnoreCase) || typeAttr.Contains("BassPulse", StringComparison.OrdinalIgnoreCase))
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
            else if (typeAttr.Equals("ImageElement", StringComparison.OrdinalIgnoreCase) && (extractedAssets?.Count ?? 0) == 0)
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

    // =========================================================================
    // 3. ADOBE AFTER EFFECTS BINARY (.aep RIFX) STRUCTURED TREE PARSER
    // =========================================================================
    private sealed record RifxNode(string FourCc, string? ListType, int PayloadStart, int PayloadLength, List<RifxNode>? Children);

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

        List<string> compNames = [];
        List<string> footagePaths = [];
        HashSet<string> effectMatchNames = new(StringComparer.OrdinalIgnoreCase);
        List<string> textLayers = [];

        if (bytes.Length >= 12)
        {
            List<RifxNode> root = ParseRifxTree(bytes, 12, bytes.Length);
            WalkAepItems(root, bytes, ref width, ref height, ref fps, ref foundCompDims, compNames, footagePaths, effectMatchNames, textLayers);
        }

        // Also scan for explicit AE audio/visualizer match-names in case stored inside expression/plugin blocks
        ScanAeEffectTokens(bytes, effectMatchNames);

        return BuildAeConvertedProject(
            "After Effects (.aep)",
            projectName,
            width,
            height,
            fps,
            compNames,
            footagePaths,
            effectMatchNames,
            textLayers,
            isBinaryAep: true);
    }

    private static List<RifxNode> ParseRifxTree(byte[] data, int start, int end, int depth = 0)
    {
        List<RifxNode> nodes = [];
        if (depth > 18) return nodes;
        int pos = start;
        while (pos + 8 <= end)
        {
            string fcc = Encoding.ASCII.GetString(data, pos, 4);
            uint szU32 = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 4, 4));
            if (szU32 > (uint)(end - pos - 8)) break;
            int sz = (int)szU32;
            int pStart = pos + 8;

            if ((fcc == "LIST" || fcc == "RIFX") && sz >= 4)
            {
                string ltype = Encoding.ASCII.GetString(data, pStart, 4);
                List<RifxNode> children = ParseRifxTree(data, pStart + 4, pStart + sz, depth + 1);
                nodes.Add(new RifxNode(fcc, ltype, pStart + 4, sz - 4, children));
            }
            else
            {
                nodes.Add(new RifxNode(fcc, null, pStart, sz, null));
            }

            pos = pStart + sz + (sz & 1);
        }
        return nodes;
    }

    private static void WalkAepItems(
        List<RifxNode> nodes,
        byte[] bytes,
        ref int width,
        ref int height,
        ref int fps,
        ref bool foundCompDims,
        List<string> compNames,
        List<string> footagePaths,
        HashSet<string> effectMatchNames,
        List<string> textLayers)
    {
        foreach (RifxNode node in nodes)
        {
            if (node.ListType == "Item" && node.Children is not null)
            {
                string itemName = GetDirectUtf8(node.Children, bytes);
                RifxNode? cdta = node.Children.FirstOrDefault(c => c.FourCc == "cdta");
                if (cdta is not null)
                {
                    if (!string.IsNullOrWhiteSpace(itemName)) compNames.Add(itemName);
                    if (!foundCompDims && TryParseAeCdta(bytes.AsSpan(cdta.PayloadStart, cdta.PayloadLength), out int w, out int h, out int f))
                    {
                        width = w;
                        height = h;
                        fps = f;
                        foundCompDims = true;
                    }
                }

                // Footage reference: LIST:Pin -> LIST:Als2 -> alas (JSON with "fullpath")
                RifxNode? pin = node.Children.FirstOrDefault(c => c.ListType == "Pin ");
                if (pin?.Children is not null)
                {
                    string? fpath = ExtractAeFootageFullPath(pin.Children, bytes);
                    if (!string.IsNullOrWhiteSpace(fpath) && !footagePaths.Any(p => p.Equals(fpath, StringComparison.OrdinalIgnoreCase)))
                    {
                        footagePaths.Add(fpath);
                    }
                }

                // ONLY inspect real timeline layers (`LIST:Layr`), explicitly IGNORING AE internal camera/marker lists (`SLay`, `CLay`, `DLay`, `SecL`)!
                foreach (RifxNode layr in node.Children.Where(c => c.ListType == "Layr" && c.Children is not null))
                {
                    InspectAepLayer(layr.Children!, bytes, effectMatchNames, textLayers, inEffectParade: false);
                }

                WalkAepItems(node.Children, bytes, ref width, ref height, ref fps, ref foundCompDims, compNames, footagePaths, effectMatchNames, textLayers);
            }
            else if (node.Children is not null && node.ListType is not ("SLay" or "CLay" or "DLay" or "SecL"))
            {
                WalkAepItems(node.Children, bytes, ref width, ref height, ref fps, ref foundCompDims, compNames, footagePaths, effectMatchNames, textLayers);
            }
            else if (node.FourCc == "cdta" && !foundCompDims && TryParseAeCdta(bytes.AsSpan(node.PayloadStart, node.PayloadLength), out int rw, out int rh, out int rf))
            {
                width = rw;
                height = rh;
                fps = rf;
                foundCompDims = true;
            }
            else if (node.FourCc == "btdk")
            {
                string? txt = ExtractTextFromAeBtdk(bytes.AsSpan(node.PayloadStart, node.PayloadLength));
                if (!string.IsNullOrWhiteSpace(txt) && !textLayers.Any(t => t.Equals(txt, StringComparison.OrdinalIgnoreCase)))
                {
                    textLayers.Add(txt);
                }
            }
        }
    }

    private static void InspectAepLayer(
        List<RifxNode> nodes,
        byte[] bytes,
        HashSet<string> effectMatchNames,
        List<string> textLayers,
        bool inEffectParade)
    {
        bool paradeActive = inEffectParade;
        foreach (RifxNode n in nodes)
        {
            if (n.FourCc == "tdmn")
            {
                string mn = CleanAsciiOrUtf8(bytes.AsSpan(n.PayloadStart, n.PayloadLength));
                if (mn == "ADBE Effect Parade")
                {
                    paradeActive = true;
                }
                else if (mn == "ADBE Group End")
                {
                    paradeActive = inEffectParade;
                }
                else if (paradeActive && !string.IsNullOrWhiteSpace(mn) && !IsAeSchemaStubMatchName(mn))
                {
                    effectMatchNames.Add(mn);
                }
            }
            else if (n.FourCc == "btdk")
            {
                string? txt = ExtractTextFromAeBtdk(bytes.AsSpan(n.PayloadStart, n.PayloadLength));
                if (!string.IsNullOrWhiteSpace(txt) && !textLayers.Any(t => t.Equals(txt, StringComparison.OrdinalIgnoreCase)))
                {
                    textLayers.Add(txt);
                }
            }
            else if (n.Children is not null)
            {
                bool childIsParade = paradeActive || (n.ListType == "tdgp" && n.Children.Any(c =>
                    c.FourCc == "tdmn" && CleanAsciiOrUtf8(bytes.AsSpan(c.PayloadStart, c.PayloadLength)) == "ADBE Effect Parade"));
                InspectAepLayer(n.Children, bytes, effectMatchNames, textLayers, childIsParade);
            }
        }
    }

    private static string? ExtractAeFootageFullPath(List<RifxNode> pinChildren, byte[] bytes)
    {
        foreach (RifxNode child in pinChildren)
        {
            if (child.FourCc == "alas")
            {
                string raw = CleanAsciiOrUtf8(bytes.AsSpan(child.PayloadStart, child.PayloadLength));
                if (raw.StartsWith('{'))
                {
                    try
                    {
                        using JsonDocument jd = JsonDocument.Parse(raw);
                        if (jd.RootElement.TryGetProperty("fullpath", out JsonElement fp) && fp.ValueKind == JsonValueKind.String)
                        {
                            return fp.GetString();
                        }
                    }
                    catch (JsonException) { }
                }
            }
            else if (child.Children is not null)
            {
                string? nested = ExtractAeFootageFullPath(child.Children, bytes);
                if (!string.IsNullOrWhiteSpace(nested)) return nested;
            }
        }
        return null;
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
        List<string> footagePaths = [];

        foreach (XElement el in doc.Descendants())
        {
            string local = el.Name.LocalName;
            if (local.Equals("TextLayer", StringComparison.OrdinalIgnoreCase) ||
                local.Equals("text", StringComparison.OrdinalIgnoreCase))
            {
                string text = (string?)el.Attribute("text") ?? (string?)el.Attribute("name") ?? el.Value.Trim();
                if (!string.IsNullOrWhiteSpace(text) && !textLayers.Any(t => t.Equals(text, StringComparison.OrdinalIgnoreCase)))
                {
                    textLayers.Add(text);
                }
            }
            else if (local.Equals("Effect", StringComparison.OrdinalIgnoreCase))
            {
                string fxName = (string?)el.Attribute("name") ?? el.Value.Trim();
                if (!string.IsNullOrWhiteSpace(fxName)) matchNames.Add(fxName);
            }
            else if (local.Equals("tdmn", StringComparison.OrdinalIgnoreCase))
            {
                string val = el.Value.Trim();
                if (!string.IsNullOrWhiteSpace(val) && !IsAeSchemaStubMatchName(val)) matchNames.Add(val);
            }
            else if (local.Equals("btdk", StringComparison.OrdinalIgnoreCase))
            {
                string? bdata = (string?)el.Attribute("bdata");
                if (!string.IsNullOrWhiteSpace(bdata) && TryParseHexBytes(bdata, out byte[] raw))
                {
                    string? extracted = ExtractTextFromAeBtdk(raw);
                    if (!string.IsNullOrWhiteSpace(extracted) && !textLayers.Any(t => t.Equals(extracted, StringComparison.OrdinalIgnoreCase)))
                    {
                        textLayers.Add(extracted);
                    }
                }
            }
            else if (local.Equals("fileReference", StringComparison.OrdinalIgnoreCase))
            {
                string? fp = (string?)el.Attribute("fullpath");
                if (!string.IsNullOrWhiteSpace(fp) && !footagePaths.Any(p => p.Equals(fp, StringComparison.OrdinalIgnoreCase)))
                {
                    footagePaths.Add(fp);
                }
            }
        }

        return BuildAeConvertedProject(
            "After Effects XML (.aepx)",
            projectName,
            width,
            height,
            fps,
            [],
            footagePaths,
            matchNames,
            textLayers,
            isBinaryAep: false);
    }

    private static ExternalConversionResult BuildAeConvertedProject(
        string sourceFormat,
        string projectName,
        int width,
        int height,
        int fps,
        List<string> compNames,
        List<string> footagePaths,
        HashSet<string> matchNames,
        List<string> textLayers,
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
        HashSet<string> seenEffects = new(StringComparer.OrdinalIgnoreCase);
        long durationUs = 30_000_000;
        int z = 0;

        if (compNames.Count > 0)
        {
            converted.Add($"Compositions detected: {string.Join(", ", compNames.Take(6))}");
        }

        // 1. Linked footage from AE project (`alas` fullpath or `<fileReference>`) — supports 1-click Relink if moved PC!
        foreach (string fp in footagePaths.Take(5))
        {
            MediaAssetType? classified = MediaTypeClassifier.ClassifyExtension(fp);
            if (classified is null) continue;
            string displayName = Path.GetFileName(fp);
            MediaAsset asset = new()
            {
                Id = $"asset_{Guid.NewGuid():N}"[..18],
                DisplayName = displayName,
                Type = classified.Value,
                PathMode = AssetPathMode.Absolute,
                Path = fp
            };
            project.Assets.Add(asset);

            TrackType trackType = classified.Value switch
            {
                MediaAssetType.Audio => TrackType.Audio,
                MediaAssetType.Video => TrackType.Video,
                MediaAssetType.Gif => TrackType.Gif,
                _ => TrackType.Image
            };
            AddTrackWithClip(project, ref z, trackType, $"AE {displayName}", new Clip
            {
                Id = $"clp_{Guid.NewGuid():N}",
                Name = displayName,
                Type = trackType,
                AssetId = asset.Id,
                DurationUs = durationUs,
                SourceOutUs = durationUs,
                TimingBehavior = TimingBehavior.FullTrack,
                EndBehavior = trackType is TrackType.Video or TrackType.Gif ? EndBehavior.Loop : EndBehavior.HoldLastFrame,
                FitMode = trackType is TrackType.Image or TrackType.Gif or TrackType.Video ? FitMode.Cover : null,
                VideoAudio = trackType == TrackType.Video ? new VideoAudioSettings { Enabled = false, Volume = 1.0, IncludeInAnalysisMix = false } : null,
                Transform = trackType == TrackType.Audio ? null : new Transform2D()
            });
            converted.Add($"AE Footage -> '{displayName}'");
            if (!File.Exists(fp))
            {
                warnings.Add($"AE footage '{displayName}' not found at '{fp}' — use Relink Media in Assets.");
            }
        }

        // 2. Real AE effects
        foreach (string fx in matchNames)
        {
            if (fx.Contains("AudSpect", StringComparison.OrdinalIgnoreCase) || fx.Contains("Audio Spectrum", StringComparison.OrdinalIgnoreCase))
            {
                if (seenEffects.Add("spectrum"))
                {
                    AddTrackWithClip(project, ref z, TrackType.Visualizer, "AE Spectrum", CreateVizClip("AE Spectrum", VisualizerStyle.Spectrum, "#38BDF8", "#FFFFFF", 64, durationUs));
                    converted.Add($"Effect '{fx}' -> Spectrum Visualizer");
                }
            }
            else if (fx.Contains("AudWave", StringComparison.OrdinalIgnoreCase) || fx.Contains("Audio Waveform", StringComparison.OrdinalIgnoreCase))
            {
                if (seenEffects.Add("waveform"))
                {
                    AddTrackWithClip(project, ref z, TrackType.Visualizer, "AE Waveform", CreateVizClip("AE Waveform", VisualizerStyle.Waveform, "#38BDF8", "#FFFFFF", 64, durationUs));
                    converted.Add($"Effect '{fx}' -> Waveform Visualizer");
                }
            }
            else if (fx.Contains("Particle", StringComparison.OrdinalIgnoreCase) || fx.Contains("Particular", StringComparison.OrdinalIgnoreCase))
            {
                if (seenEffects.Add("particles"))
                {
                    AddTrackWithClip(project, ref z, TrackType.Visualizer, "AE Particles", CreateVizClip("AE Particles", VisualizerStyle.Particles, "#FDE047", "#FDE047", 64, durationUs));
                    converted.Add($"Effect '{fx}' -> Particles Visualizer");
                }
            }
            else if (fx.Contains("ADBE Glo2", StringComparison.OrdinalIgnoreCase) || fx.Contains("Glow", StringComparison.OrdinalIgnoreCase))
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
            else if (fx.Contains("Wiggle", StringComparison.OrdinalIgnoreCase) || fx.Contains("Shake", StringComparison.OrdinalIgnoreCase) || fx.Contains("Twitch", StringComparison.OrdinalIgnoreCase))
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

        // 3. Real AE Text layers (from btdk or TextLayer)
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

        // 4. If AE project only had empty comps or unsupported 3rd-party plugins, add clean starter visualizer so timeline is immediately usable
        if (!project.Tracks.Any(t => t.Type == TrackType.Visualizer) && (project.Tracks.Count == 0 || compNames.Any(n => n.Contains("sóng", StringComparison.OrdinalIgnoreCase))))
        {
            AddTrackWithClip(project, ref z, TrackType.Visualizer, "AE Spectrum", CreateVizClip("AE Spectrum", VisualizerStyle.Spectrum, "#38BDF8", "#FFFFFF", 64, durationUs));
            converted.Add("Starter Spectrum Visualizer for AE Composition");
            if (isBinaryAep && matchNames.Count == 0)
            {
                warnings.Add("AE project contains no built-in Audio Spectrum/Waveform effects (may use pre-rendered footage or 3rd-party AE plugins).");
            }
        }

        return new ExternalConversionResult(true, sourceFormat, project, converted, warnings);
    }

    /// <summary>
    /// Builds a single undoable command that merges converted tracks and extracted/linked assets into an active project.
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
    // HELPERS: Magic-Byte Asset Extraction, Avee { "v": ... } Readers, RIFX Helpers
    // =========================================================================
    private static MediaAsset GetOrCreateVizAsset(
        Project project,
        Dictionary<string, MediaAsset> map,
        ExtractedVizAsset ea)
    {
        if (map.TryGetValue(ea.ZipEntryName, out MediaAsset? existing))
        {
            return existing;
        }

        MediaAsset asset = new()
        {
            Id = $"asset_{Guid.NewGuid():N}"[..18],
            DisplayName = Path.GetFileName(ea.ExtractedPath),
            Type = ea.MediaType,
            PathMode = AssetPathMode.Absolute,
            Path = ea.ExtractedPath
        };
        project.Assets.Add(asset);
        map[ea.ZipEntryName] = asset;
        return asset;
    }

    private static string ExtractTextPayload(
        byte[] bytes,
        string baseName,
        string? extractAssetsDirectory,
        Dictionary<string, ExtractedVizAsset> extractedAssets)
    {
        // A. GZIP header (0x1F 0x8B)
        if (bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
        {
            using MemoryStream ms = new(bytes);
            using GZipStream gz = new(ms, CompressionMode.Decompress);
            using StreamReader sr = new(gz, Encoding.UTF8);
            return sr.ReadToEnd().TrimStart('\uFEFF');
        }

        // B. ZIP header ('PK\x03\x04') — ALL modern Avee Player .viz packages!
        if (bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B)
        {
            using MemoryStream ms = new(bytes);
            using ZipArchive archive = new(ms, ZipArchiveMode.Read);

            string? targetDir = null;
            if (!string.IsNullOrWhiteSpace(extractAssetsDirectory))
            {
                string safeFolder = string.Join("_", baseName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
                targetDir = Path.Combine(extractAssetsDirectory, $"ImportedViz_{(string.IsNullOrWhiteSpace(safeFolder) ? "pkg" : safeFolder)}");
            }

            ZipArchiveEntry? sceneEntry = null;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (entry.Length == 0) continue;

                // Prioritize `scene.json` explicitly (some Avee packages also include secondary `visualizer_v318.json`)
                if (entry.Name.Equals("scene.json", StringComparison.OrdinalIgnoreCase))
                {
                    sceneEntry = entry;
                    continue;
                }

                // Read entry bytes to detect magic header (Avee stores PNG/JPG/GIF/WEBP WITHOUT file extensions!)
                using MemoryStream ems = new();
                using (Stream es = entry.Open()) es.CopyTo(ems);
                byte[] eb = ems.ToArray();

                if (TryDetectImageMagic(eb, out string imgExt, out MediaAssetType mediaType))
                {
                    if (targetDir is not null)
                    {
                        Directory.CreateDirectory(targetDir);
                        string safeBase = string.Join("_", Path.GetFileNameWithoutExtension(entry.Name)
                            .Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries)).Trim();
                        if (string.IsNullOrWhiteSpace(safeBase)) safeBase = $"asset_{extractedAssets.Count + 1}";
                        string outPath = Path.Combine(targetDir, safeBase + imgExt);
                        File.WriteAllBytes(outPath, eb);
                        extractedAssets[entry.Name] = new ExtractedVizAsset(entry.Name, outPath, mediaType);
                    }
                }
                else if (sceneEntry is null && (
                    entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.EndsWith(".viz", StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
                {
                    sceneEntry = entry;
                }
            }

            if (sceneEntry is null) return string.Empty;

            using MemoryStream entryMs = new();
            using (Stream s = sceneEntry.Open()) s.CopyTo(entryMs);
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

    private static bool TryDetectImageMagic(byte[] b, out string ext, out MediaAssetType mediaType)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
        {
            ext = ".png";
            mediaType = MediaAssetType.Image;
            return true;
        }
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        {
            ext = ".jpg";
            mediaType = MediaAssetType.Image;
            return true;
        }
        if (b.Length >= 6 && b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38)
        {
            ext = ".gif";
            mediaType = MediaAssetType.Gif;
            return true;
        }
        if (b.Length >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 &&
            b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50)
        {
            ext = ".webp";
            mediaType = MediaAssetType.Image;
            return true;
        }
        ext = string.Empty;
        mediaType = MediaAssetType.Image;
        return false;
    }

    private static Clip CreateVizClip(string name, VisualizerStyle style, string primary, string secondary, int barCount, long durationUs) => new()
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
            PrimaryColor = primary,
            SecondaryColor = secondary,
            BarCount = Math.Clamp(barCount, 8, 256),
            Smoothing = 0.68
        }
    };

    private static Transform2D BuildTransform(double x, double y, double scale, bool beatModulateScale, bool beatShakePos = false)
    {
        ModulatedFloat xProp = ModulatedFloat.From(Math.Clamp(x, 0.0, 1.0));
        ModulatedFloat yProp = ModulatedFloat.From(Math.Clamp(y, 0.0, 1.0));
        if (beatShakePos)
        {
            xProp.Modulations.Add(new FloatModulation { Source = AudioModulationSource.Beat, Amount = 0.006, Min = 0.0, Max = 1.0 });
            yProp.Modulations.Add(new FloatModulation { Source = AudioModulationSource.Beat, Amount = -0.004, Min = 0.0, Max = 1.0 });
        }
        ModulatedFloat scaleProp = ModulatedFloat.From(Math.Clamp(scale, 0.05, 4.0));
        if (beatModulateScale)
        {
            scaleProp.Modulations.Add(new FloatModulation
            {
                Source = AudioModulationSource.Beat,
                Amount = 0.08,
                Min = 0.05,
                Max = 4.0
            });
        }
        return new Transform2D
        {
            X = xProp,
            Y = yProp,
            Scale = scaleProp,
            Opacity = ModulatedFloat.From(1.0)
        };
    }

    private static string? ReadAveeMeasureWhat(JsonElement obj, string propName)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(propName, out JsonElement m) && m.ValueKind == JsonValueKind.Object)
        {
            return ReadAveeString(m, "measureWhat");
        }
        return null;
    }

    private static bool HasAveeMeasureKind(JsonElement obj, string propName, string substring)
    {
        string? what = ReadAveeMeasureWhat(obj, propName);
        return !string.IsNullOrWhiteSpace(what) && what.Contains(substring, StringComparison.OrdinalIgnoreCase);
    }

    private static ClipAnimation? BuildAveeMotionAnimation(
        JsonElement el,
        string? mRotWhat,
        string? mPosWhat,
        double startX,
        double startY,
        double startRotDeg,
        long durationUs)
    {
        List<AnimationTrack> tracks = [];
        double durSec = Math.Max(1.0, durationUs / 1_000_000.0);

        if (!string.IsNullOrWhiteSpace(mRotWhat) &&
            (mRotWhat.Contains("TotalTime", StringComparison.OrdinalIgnoreCase)))
        {
            bool backward = mRotWhat.Contains("Backward", StringComparison.OrdinalIgnoreCase);
            double speed = Math.Clamp(ReadAveeNestedDouble(el, "measureRot", "A", 0.15), 0.02, 2.0);
            double endRot = startRotDeg + (backward ? -1.0 : 1.0) * speed * 180.0 * durSec;
            tracks.Add(new AnimationTrack
            {
                Id = $"anim_{Guid.NewGuid():N}",
                PropertyId = "transform.rotation",
                ValueType = PropertyValueType.Float,
                Keyframes =
                [
                    new Keyframe { Id = $"kf_{Guid.NewGuid():N}", TimeUs = 0, Value = AnimationValue.FromFloat(startRotDeg), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                    new Keyframe { Id = $"kf_{Guid.NewGuid():N}", TimeUs = durationUs, Value = AnimationValue.FromFloat(endRot), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                ]
            });
        }

        if (string.Equals(mPosWhat, "TrackPosition", StringComparison.OrdinalIgnoreCase))
        {
            double dx = ReadAveeNestedDouble(el, "MeasurePos", "A", 0.40);
            double dy = ReadAveeNestedDouble(el, "MeasurePos", "B", 0.0);
            tracks.Add(new AnimationTrack
            {
                Id = $"anim_{Guid.NewGuid():N}",
                PropertyId = "transform.position",
                ValueType = PropertyValueType.Vector2,
                Keyframes =
                [
                    new Keyframe { Id = $"kf_{Guid.NewGuid():N}", TimeUs = 0, Value = AnimationValue.FromVector2(startX, startY), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear },
                    new Keyframe { Id = $"kf_{Guid.NewGuid():N}", TimeUs = durationUs, Value = AnimationValue.FromVector2(Math.Clamp(startX + dx, 0.0, 1.0), Math.Clamp(startY + dy, 0.0, 1.0)), Interpolation = InterpolationMode.Linear, Easing = EasingDefinition.Linear }
                ]
            });
        }

        return tracks.Count > 0 ? new ClipAnimation { Tracks = tracks } : null;
    }

    private static void NormalizeVizTrackZOrder(Project project)
    {
        // Keep opaque JPG/GIF backgrounds below Visualizers so music bars are never buried underneath opaque photos,
        // while keeping UI progress bars, transparent PNG branding/text overlays, Text, and Effects cleanly on top.
        static int Bucket(Track t)
        {
            if (t.Type == TrackType.Effect) return 4;
            if (t.Type == TrackType.Text) return 3;
            if (t.Type == TrackType.Visualizer) return 2;
            if (t.Type is TrackType.Image or TrackType.Gif)
            {
                Clip? c = t.Clips.FirstOrDefault();
                if (c?.AssetId is "__ws_solid_white__" or "__ws_solid_black__") return 3; // UI progress bar & dash on top!
                double s = c?.Transform?.Scale.Value ?? 1.0;
                if (c?.FitMode == FitMode.Cover && s >= 0.90) return 0; // Full-screen backgrounds at very bottom
                if (c?.ImageFilter?.BlackKeyAlpha == true || c?.ImageFilter?.BlendMode is EffectBlendMode.Add or EffectBlendMode.Screen) return 1;
                if (s <= 0.36) return 3;                                 // Tiny corner logos/stickers above Visualizers
                return 1;                                                // Medium album-art/frame layers below Visualizers
            }
            return 0;
        }

        List<Track> ordered = project.Tracks
            .Select((t, idx) => (Track: t, Bucket: Bucket(t), OriginalIndex: idx))
            .OrderBy(x => x.Bucket)
            .ThenBy(x => x.OriginalIndex)
            .Select(x => x.Track)
            .ToList();

        project.Tracks.Clear();
        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i].ZOrder = i;
            project.Tracks.Add(ordered[i]);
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

    // Avee wraps almost every field in `{ "v": <value>, "t": "...", "o": ... }` and mixes casing (`Color`/`color`, `MaskImage`/`maskImage`)!
    private static bool TryGetAveeValue(JsonElement obj, string propName, out JsonElement val)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            if (obj.TryGetProperty(propName, out JsonElement raw))
            {
                val = raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty("v", out JsonElement inner)
                    ? inner
                    : raw;
                return true;
            }
            foreach (JsonProperty p in obj.EnumerateObject())
            {
                if (p.Name.Equals(propName, StringComparison.OrdinalIgnoreCase))
                {
                    val = p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("v", out JsonElement inner)
                        ? inner
                        : p.Value;
                    return true;
                }
            }
        }
        val = default;
        return false;
    }

    private static string? ReadAveeString(JsonElement obj, string propName)
    {
        if (TryGetAveeValue(obj, propName, out JsonElement v) && v.ValueKind == JsonValueKind.String)
        {
            return v.GetString();
        }
        return null;
    }

    private static int ReadAveeInt(JsonElement obj, string propName, int fallback)
    {
        if (!TryGetAveeValue(obj, propName, out JsonElement v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i)) return i;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)) return (int)Math.Round(d);
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int si)) return si;
        return fallback;
    }

    private static double ReadAveeDouble(JsonElement obj, string propName, double fallback)
    {
        if (!TryGetAveeValue(obj, propName, out JsonElement v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)) return d;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sd)) return sd;
        return fallback;
    }

    private static double ReadAveeNestedDouble(JsonElement obj, string parentProp, string childProp, double fallback)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(parentProp, out JsonElement parent) && parent.ValueKind == JsonValueKind.Object)
        {
            return ReadAveeDouble(parent, childProp, fallback);
        }
        return fallback;
    }

    private static string? ReadAveeNestedColor(JsonElement obj, string parentProp, string childProp)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(parentProp, out JsonElement parent) && parent.ValueKind == JsonValueKind.Object)
        {
            return ReadAveeColor(parent, childProp);
        }
        return null;
    }

    private static string? ReadAveeColor(JsonElement obj, params string[] names)
    {
        foreach (string key in names)
        {
            if (!TryGetAveeValue(obj, key, out JsonElement v)) continue;
            if (v.ValueKind == JsonValueKind.String)
            {
                string? norm = NormalizeColorString(v.GetString());
                if (norm is not null) return norm;
            }
            else if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long argb))
            {
                uint u = unchecked((uint)argb);
                return $"#{(u >> 16) & 0xFF:X2}{(u >> 8) & 0xFF:X2}{u & 0xFF:X2}";
            }
        }
        return null;
    }

    private static (double X, double Y) ReadAveeVec2(JsonElement obj, string propName, double defX, double defY)
    {
        string? raw = ReadAveeString(obj, propName);
        if (string.IsNullOrWhiteSpace(raw)) return (defX, defY);
        string[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y))
        {
            return (x, y);
        }
        return (defX, defY);
    }

    private static bool HasAveeBeatMeasure(JsonElement obj, string propName)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(propName, out JsonElement m) && m.ValueKind == JsonValueKind.Object)
        {
            string? what = ReadAveeString(m, "measureWhat");
            return !string.IsNullOrWhiteSpace(what) && what.Contains("Beat", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static ImageFilterSettings ExtractAveeColorCorrection(JsonElement el)
    {
        // Avee stores e.g. "Constant 1.1 1.0"
        double ParseConst(string prop, double def)
        {
            string? s = ReadAveeString(el, prop);
            if (string.IsNullOrWhiteSpace(s)) return def;
            string[] parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : def;
        }
        double bright = Math.Clamp(ParseConst("brightness", 1.0) - 1.0, -1.0, 1.0);
        double contrast = Math.Clamp(ParseConst("contrast", 1.0), 0.0, 3.0);
        double sat = Math.Clamp(ParseConst("saturation", 1.0), 0.0, 3.0);
        return new ImageFilterSettings { Brightness = bright, Contrast = contrast, Saturation = sat };
    }

    private static int? ParseCompositionRef(string? val)
    {
        if (string.IsNullOrWhiteSpace(val) || !val.StartsWith("composition:", StringComparison.OrdinalIgnoreCase))
            return null;
        return int.TryParse(val["composition:".Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
            ? idx
            : null;
    }

    private static double ReadAveeHslaLightness(JsonElement obj, double fallback)
    {
        string? raw = ReadAveeString(obj, "color");
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double l))
            return Math.Clamp(l, 0.0, 1.0);
        return fallback;
    }

    private static double ReadAveeHslaAlpha(JsonElement obj, double fallback)
    {
        string? raw = ReadAveeString(obj, "color");
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 4 && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double a))
            return Math.Clamp(a, 0.0, 1.0);
        return fallback;
    }

    private static string ResolveAveeTextPlaceholders(string raw, string projectName)
    {
        if (string.IsNullOrWhiteSpace(raw)) return projectName;
        // Preserve live dynamic clock tokens ({TimeCurrent}, {TimeRemaining}, {TimeLength}, {TimeTotal}, {Duration})
        // so Rust UnifiedCompositor counts up/down live on every frame in both Preview and Export!
        string s = raw
            .Replace("{Title}", projectName, StringComparison.OrdinalIgnoreCase)
            .Replace("{TrackTitle}", projectName, StringComparison.OrdinalIgnoreCase)
            .Replace("{ArtistOrTitle}", projectName, StringComparison.OrdinalIgnoreCase)
            .Replace("{Artist}", "WaveStudio", StringComparison.OrdinalIgnoreCase)
            .Replace("{Album}", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim();
        return string.IsNullOrWhiteSpace(s) ? projectName : s;
    }

    private static string CleanLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string trimmed = raw.Trim();
        return trimmed.Length > 36 ? trimmed[..36].Trim() : trimmed;
    }

    private static string GetDirectUtf8(List<RifxNode> children, byte[] bytes)
    {
        foreach (RifxNode c in children)
        {
            if (c.FourCc is "Utf8" or "utf8")
            {
                return CleanAsciiOrUtf8(bytes.AsSpan(c.PayloadStart, c.PayloadLength));
            }
        }
        return string.Empty;
    }

    private static bool IsAeSchemaStubMatchName(string mn) =>
        mn.EndsWith("/enabled", StringComparison.OrdinalIgnoreCase) ||
        mn.StartsWith("ADBE Transform", StringComparison.Ordinal) ||
        mn.StartsWith("ADBE Mask", StringComparison.Ordinal) ||
        mn.StartsWith("ADBE Layer", StringComparison.Ordinal) ||
        mn.StartsWith("ADBE Extrsn", StringComparison.Ordinal) ||
        mn.StartsWith("ADBE Material", StringComparison.Ordinal) ||
        mn.StartsWith("ADBE Audio Group", StringComparison.Ordinal) ||
        mn.StartsWith("ADBE Glossiness", StringComparison.Ordinal) ||
        mn.StartsWith("ADBE Scale", StringComparison.Ordinal) ||
        mn.StartsWith("ADBE Position", StringComparison.Ordinal) ||
        mn.StartsWith("ADBE Opacity", StringComparison.Ordinal) ||
        mn.StartsWith("ADBE Rotate", StringComparison.Ordinal) ||
        mn.StartsWith("ADBE Anchor", StringComparison.Ordinal) ||
        mn.Equals("ADBE Group End", StringComparison.Ordinal);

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
