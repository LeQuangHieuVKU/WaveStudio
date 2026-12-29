using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;
using WaveStudio.Core.Presets;

namespace WaveStudio.Core.Ai;

/// <summary>
/// Local-only audio profile extracted from the project's on-device audio analysis.
/// Never uploaded to any external or cloud service (Spec Section 7).
/// </summary>
public sealed record AiAudioProfile(
    long DurationUs,
    int BeatCount,
    double AverageBass,
    double AverageMid,
    double AverageTreble,
    double EstimatedBpm);

public enum AiProposalActionKind
{
    AddVisualizer,
    AddEffect,
    AddBrandingOrIntro
}

public sealed record AiProposalAction(
    AiProposalActionKind Kind,
    string Summary,
    CreatorPreset Preset);

public sealed record AiProposal(
    string Id,
    string Title,
    string Rationale,
    IReadOnlyList<AiProposalAction> Actions,
    bool IsLocalOnly = true);

public sealed record AiProposalValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors);

/// <summary>
/// Schema and safety gate enforced before any AI proposal can be approved or executed:
/// AI proposal -> Schema validation -> User approval -> Action execution -> Undo history.
/// </summary>
public static class AiProposalValidator
{
    public static AiProposalValidationResult Validate(AiProposal? proposal, Project? project)
    {
        List<string> errors = [];
        if (proposal is null)
        {
            return new AiProposalValidationResult(false, ["Proposal is null."]);
        }

        if (project is null)
        {
            return new AiProposalValidationResult(false, ["Target project is null."]);
        }

        if (!proposal.IsLocalOnly)
        {
            errors.Add("Cloud asset upload proposals are blocked by WaveStudio privacy policy.");
        }

        if (string.IsNullOrWhiteSpace(proposal.Title))
        {
            errors.Add("Proposal title is required.");
        }

        if (proposal.Actions is null || proposal.Actions.Count == 0)
        {
            errors.Add("Proposal must contain at least one action.");
            return new AiProposalValidationResult(false, errors);
        }

        for (int i = 0; i < proposal.Actions.Count; i++)
        {
            AiProposalAction action = proposal.Actions[i];
            CreatorPreset? p = action.Preset;
            if (p is null)
            {
                errors.Add($"Action #{i + 1}: preset payload is missing.");
                continue;
            }

            if (p.DurationUs < 0)
            {
                errors.Add($"Action #{i + 1}: negative duration ({p.DurationUs}) is invalid.");
            }

            if (p.Transform is not null)
            {
                ValidateRange(p.Transform.X.Value, 0.0, 1.0, $"Action #{i + 1} X", errors);
                ValidateRange(p.Transform.Y.Value, 0.0, 1.0, $"Action #{i + 1} Y", errors);
                ValidateRange(p.Transform.Scale.Value, 0.05, 5.0, $"Action #{i + 1} Scale", errors);
                ValidateRange(p.Transform.Opacity.Value, 0.0, 1.0, $"Action #{i + 1} Opacity", errors);
            }

            if (p.TrackType == TrackType.Visualizer && p.Visualizer is null)
            {
                errors.Add($"Action #{i + 1}: Visualizer clip requires VisualizerPayload.");
            }

            if (p.TrackType == TrackType.Effect && p.Effect is null)
            {
                errors.Add($"Action #{i + 1}: Effect clip requires EffectPayload.");
            }

            if (p.TrackType == TrackType.Text && p.Text is null)
            {
                errors.Add($"Action #{i + 1}: Text clip requires TextPayload.");
            }
        }

        return new AiProposalValidationResult(errors.Count == 0, errors);
    }

    private static void ValidateRange(double val, double min, double max, string label, List<string> errors)
    {
        if (double.IsNaN(val) || double.IsInfinity(val) || val < min || val > max)
        {
            errors.Add($"{label} ({val:F2}) out of valid range [{min}..{max}].");
        }
    }
}

/// <summary>
/// Local audio-reactive AI assistant v1: inspects local project tracks and audio energy/BPM
/// to propose validated, non-destructive, single-Undo creative compositions.
/// </summary>
public static class LocalAiAssistant
{
    public static AiAudioProfile BuildLocalProfile(
        Project project,
        IReadOnlyList<long>? beatTimestampsUs = null,
        IReadOnlyList<float>? bassEnergy = null,
        IReadOnlyList<float>? midEnergy = null,
        IReadOnlyList<float>? trebleEnergy = null)
    {
        long durationUs = Math.Max(project.ComputeEntireProjectDurationUs(), 30_000_000);
        int beats = beatTimestampsUs?.Count ?? 0;
        double avgBass = bassEnergy is { Count: > 0 } ? bassEnergy.Average(x => (double)x) : 0.45;
        double avgMid = midEnergy is { Count: > 0 } ? midEnergy.Average(x => (double)x) : 0.40;
        double avgTreble = trebleEnergy is { Count: > 0 } ? trebleEnergy.Average(x => (double)x) : 0.35;
        double minutes = Math.Max(durationUs / 60_000_000.0, 0.05);
        double bpm = beats > 4 ? Math.Clamp(beats / minutes, 60.0, 200.0) : 120.0;

        return new AiAudioProfile(durationUs, beats, avgBass, avgMid, avgTreble, Math.Round(bpm, 1));
    }

    public static IReadOnlyList<AiProposal> GenerateProposals(Project project, AiAudioProfile profile)
    {
        ArgumentNullException.ThrowIfNull(project);
        List<AiProposal> proposals = [];

        bool highEnergy = profile.AverageBass >= 0.45 || profile.EstimatedBpm >= 118.0;
        double pulseMaxScale = highEnergy ? 1.10 : 1.05;
        double sensitivity = highEnergy ? 1.30 : 1.10;

        // 1. Auto Beat-Reactive Visualizer + Bass Pulse
        CreatorPreset visPreset = new()
        {
            Id = "ai-vis-stage",
            Name = highEnergy ? "AI Neon Bass Circle" : "AI Chill Studio Spectrum",
            Category = PresetCategory.Visualizer,
            TrackType = TrackType.Visualizer,
            DurationUs = 0,
            Transform = new Transform2D
            {
                X = ModulatedFloat.From(0.5),
                Y = ModulatedFloat.From(highEnergy ? 0.5 : 0.72),
                Scale = ModulatedFloat.From(1.0),
                Opacity = ModulatedFloat.From(0.95)
            },
            Visualizer = new VisualizerPayload
            {
                Style = highEnergy ? VisualizerStyle.Circle : VisualizerStyle.Spectrum,
                PrimaryColor = highEnergy ? "#38BDF8" : "#F8FAFC",
                SecondaryColor = highEnergy ? "#A855F7" : "#60A5FA",
                Size = highEnergy ? 0.46 : 0.35,
                BarCount = highEnergy ? 72 : 48,
                BarThickness = 4.5,
                BarGap = 2.5,
                CornerRadius = 2.5,
                Mirrored = !highEnergy,
                FrequencyBand = FrequencyBand.FullSpectrum,
                Sensitivity = ModulatedFloat.From(sensitivity),
                Smoothing = highEnergy ? 0.35 : 0.52,
                Intensity = ModulatedFloat.From(highEnergy ? 1.15 : 0.95)
            }
        };

        CreatorPreset bassPulsePreset = new()
        {
            Id = "ai-bass-pulse",
            Name = "AI Tuned Bass Pulse",
            Category = PresetCategory.Effect,
            TrackType = TrackType.Effect,
            DurationUs = 0,
            Effect = new EffectPayload
            {
                Kind = EffectKind.BassPulse,
                Targeting = new EffectTargeting { Mode = EffectTargetMode.AllBelow },
                AudioSource = "ProjectAudio",
                FrequencyBand = FrequencyBand.Bass,
                Sensitivity = ModulatedFloat.From(sensitivity),
                Intensity = ModulatedFloat.From(highEnergy ? 0.90 : 0.65),
                MinScale = ModulatedFloat.From(1.0),
                MaxScale = ModulatedFloat.From(pulseMaxScale),
                AttackMs = highEnergy ? 16 : 28,
                ReleaseMs = highEnergy ? 160 : 220,
                Smoothing = highEnergy ? 0.30 : 0.45
            }
        };

        proposals.Add(new AiProposal(
            "ai-stage",
            highEnergy ? "High-Energy Beat Stage (Circle + Bass Pulse)" : "Chill Studio Stage (Mirrored Spectrum + Soft Pulse)",
            $"Tuned locally for ~{profile.EstimatedBpm:F0} BPM (avg bass {profile.AverageBass:P0}, {profile.BeatCount} beats detected).",
            [
                new AiProposalAction(AiProposalActionKind.AddVisualizer, $"Add '{visPreset.Name}' full-track visualizer", visPreset),
                new AiProposalAction(AiProposalActionKind.AddEffect, $"Add '{bassPulsePreset.Name}' (max scale {pulseMaxScale:F2}x)", bassPulsePreset)
            ]));

        // 2. Cinematic Post-FX Finish (Particles + Glow + Vignette)
        CreatorPreset particles = CreatorPresetLibrary.BuiltIn.First(p => p.Id == "builtin-starfield-particles");
        CreatorPreset glow = new()
        {
            Id = "ai-glow",
            Name = "AI Subtle Bloom",
            Category = PresetCategory.Effect,
            TrackType = TrackType.Effect,
            DurationUs = 0,
            Effect = EffectPayload.CreateGlow()
        };
        CreatorPreset vignette = new()
        {
            Id = "ai-vignette",
            Name = "AI Studio Vignette",
            Category = PresetCategory.Effect,
            TrackType = TrackType.Effect,
            DurationUs = 0,
            Effect = EffectPayload.CreateVignette()
        };

        proposals.Add(new AiProposal(
            "ai-cinematic-fx",
            "Cinematic Finish (Particles + Glow + Vignette)",
            "Adds depth with beat-reactive starfield particles and balanced post-processing bloom/vignette.",
            [
                new AiProposalAction(AiProposalActionKind.AddVisualizer, "Add Starfield Audio Particles layer", particles),
                new AiProposalAction(AiProposalActionKind.AddEffect, "Add Soft Glow adjustment layer (All Below)", glow),
                new AiProposalAction(AiProposalActionKind.AddEffect, "Add Studio Vignette adjustment layer (All Below)", vignette)
            ]));

        // 3. Beat Flash Accent Layer
        CreatorPreset beatFlash = new()
        {
            Id = "ai-beat-flash",
            Name = "AI Beat Flash Drops",
            Category = PresetCategory.Effect,
            TrackType = TrackType.Effect,
            DurationUs = 0,
            Effect = new EffectPayload
            {
                Kind = EffectKind.BeatFlash,
                Targeting = new EffectTargeting { Mode = EffectTargetMode.AllBelow },
                AudioSource = "ProjectAudio",
                BeatSensitivity = highEnergy ? 0.72 : 0.58,
                FlashDurationMs = highEnergy ? 120 : 160,
                FlashIntensity = ModulatedFloat.From(highEnergy ? 0.34 : 0.22),
                FadeOutMs = 110,
                FadeOutCurve = EasingKind.EaseOut,
                Color = "#FFFFFF",
                BlendMode = EffectBlendMode.Add
            }
        };

        proposals.Add(new AiProposal(
            "ai-beat-flash",
            "Beat-Synced Flash Accents",
            $"Adds beat-triggered flash layer calibrated to local tempo (~{profile.EstimatedBpm:F0} BPM).",
            [
                new AiProposalAction(AiProposalActionKind.AddEffect, "Add Beat Flash adjustment layer (Add blend)", beatFlash)
            ]));

        // 4. Intro, Outro & Channel Watermark Kit
        CreatorPreset intro = CreatorPresetLibrary.BuiltIn.First(p => p.Id == "builtin-fade-intro");
        CreatorPreset outro = CreatorPresetLibrary.BuiltIn.First(p => p.Id == "builtin-fade-outro");
        CreatorPreset watermark = CreatorPresetLibrary.BuiltIn.First(p => p.Id == "builtin-channel-watermark");
        proposals.Add(new AiProposal(
            "ai-branding-kit",
            "Creator Branding Kit (Intro + Watermark + Outro)",
            "Adds 4s keyframed title intro, subtle corner watermark, and 4s end-aligned outro.",
            [
                new AiProposalAction(AiProposalActionKind.AddBrandingOrIntro, "Add 4s Fade-In Title Intro at 00:00", intro),
                new AiProposalAction(AiProposalActionKind.AddBrandingOrIntro, "Add full-track Channel Watermark", watermark),
                new AiProposalAction(AiProposalActionKind.AddBrandingOrIntro, "Add 4s Fade-Out Credits Outro at song end", outro)
            ]));

        return proposals;
    }

    /// <summary>
    /// Validates and compiles a user-approved proposal into a single atomic undoable command.
    /// Returns null if schema validation fails (never mutates project directly).
    /// </summary>
    public static IUndoableCommand? BuildApprovedCommand(Project project, AiProposal proposal, long playheadUs = 0)
    {
        AiProposalValidationResult validation = AiProposalValidator.Validate(proposal, project);
        if (!validation.IsValid)
        {
            return null;
        }

        List<IUndoableCommand> steps = [];
        HashSet<string> reservedTrackIds = new(StringComparer.Ordinal);
        int zOffset = 0;
        foreach (AiProposalAction action in proposal.Actions)
        {
            steps.Add(CreatorPresetLibrary.BuildApplyCommand(project, action.Preset, playheadUs, reservedTrackIds, zOffset));
            zOffset += 10;
        }

        return new CompositeUndoableCommand($"AI Apply: {proposal.Title}", steps);
    }
}
