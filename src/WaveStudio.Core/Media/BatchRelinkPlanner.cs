using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Media;

public sealed record BatchRelinkMatch(
    MediaAsset Asset,
    string ReplacementPath,
    RelinkValidationResult Validation);

public sealed record BatchRelinkPlan(
    IReadOnlyList<BatchRelinkMatch> Matches,
    IReadOnlyList<MediaAsset> Unmatched);

/// <summary>
/// Matches all missing project assets against files in a user-selected directory (recursively)
/// and validates every candidate through the 5-step MediaRelinkValidator.
/// </summary>
public static class BatchRelinkPlanner
{
    public static async Task<BatchRelinkPlan> ScanFolderAsync(
        Project project,
        string projectDir,
        string searchFolder,
        MediaRelinkValidator validator,
        IMediaProbeProvider probeProvider,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(probeProvider);

        List<MediaAsset> missingAssets = project.Assets
            .Where(a => !AssetPathResolver.Exists(a, projectDir))
            .ToList();

        if (missingAssets.Count == 0 || string.IsNullOrWhiteSpace(searchFolder) || !Directory.Exists(searchFolder))
        {
            return new BatchRelinkPlan([], missingAssets);
        }

        // Index files in searchFolder by filename (first match wins for deterministic resolution).
        Dictionary<string, List<string>> filesByName = new(StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.EnumerateFiles(searchFolder, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (!filesByName.TryGetValue(name, out List<string>? list))
            {
                list = [];
                filesByName[name] = list;
            }
            list.Add(file);
        }

        List<BatchRelinkMatch> matches = [];
        List<MediaAsset> unmatched = [];

        foreach (MediaAsset asset in missingAssets)
        {
            ct.ThrowIfCancellationRequested();
            string targetFileName = !string.IsNullOrWhiteSpace(asset.Path)
                ? Path.GetFileName(asset.Path)
                : asset.DisplayName;

            if (string.IsNullOrWhiteSpace(targetFileName) || !filesByName.TryGetValue(targetFileName, out List<string>? candidates))
            {
                unmatched.Add(asset);
                continue;
            }

            BatchRelinkMatch? validated = null;
            foreach (string candidate in candidates)
            {
                RelinkValidationResult check = await validator.ValidateAsync(project, asset, candidate, probeProvider, ct);
                if (check.IsValid)
                {
                    validated = new BatchRelinkMatch(asset, candidate, check);
                    break;
                }
            }

            if (validated is not null)
            {
                matches.Add(validated);
            }
            else
            {
                unmatched.Add(asset);
            }
        }

        return new BatchRelinkPlan(matches, unmatched);
    }

    public static IUndoableCommand? BuildUndoableCommand(Project project, string projectDir, BatchRelinkPlan plan)
    {
        if (plan.Matches.Count == 0)
        {
            return null;
        }

        string assetsDir = Path.Combine(projectDir, "Assets");
        List<IUndoableCommand> cmds = [];
        foreach (BatchRelinkMatch m in plan.Matches)
        {
            string full = Path.GetFullPath(m.ReplacementPath);
            bool insideAssets = full.StartsWith(assetsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            AssetPathMode mode = insideAssets ? AssetPathMode.Relative : AssetPathMode.Absolute;
            string stored = insideAssets ? Path.GetRelativePath(projectDir, full).Replace('\\', '/') : full;
            cmds.Add(new RelinkAssetCommand(
                project,
                m.Asset,
                stored,
                mode,
                m.Validation.DurationUs,
                m.Validation.Width,
                m.Validation.Height,
                m.Validation.FileSizeBytes));
        }

        return cmds.Count == 1
            ? cmds[0]
            : new CompositeUndoableCommand($"Batch Relink {cmds.Count} Assets", cmds);
    }
}
