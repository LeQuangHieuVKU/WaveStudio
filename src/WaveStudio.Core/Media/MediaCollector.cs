using System.Security.Cryptography;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Media;

public sealed record MediaCollectionReport(
    int CopiedCount,
    int DeduplicatedCount,
    int SkippedCount,
    int FailedCount,
    IReadOnlyList<string> Failures,
    IUndoableCommand? PathUpdateCommand = null);

/// <summary>
/// Copies externally linked media assets into &lt;projectDir&gt;/Assets/, deduplicating identical
/// files by SHA-256 hash, preserving originals, and returning an undoable command to rewrite
/// asset references to Relative paths (or applying directly when applyImmediately is true).
/// </summary>
public static class MediaCollector
{
    public static MediaCollectionReport CollectIntoProject(
        Project project,
        string projectDir,
        bool applyImmediately = true)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrWhiteSpace(projectDir))
        {
            throw new ArgumentException("Project directory is required.", nameof(projectDir));
        }

        string assetsDir = Path.Combine(projectDir, "Assets");
        Directory.CreateDirectory(assetsDir);

        Dictionary<string, string> existingHashes = IndexExistingAssetHashes(assetsDir);
        int copied = 0;
        int deduplicated = 0;
        int skipped = 0;
        int failed = 0;
        List<string> failures = [];
        List<IUndoableCommand> pathUpdates = [];

        foreach (MediaAsset asset in project.Assets)
        {
            string resolved = AssetPathResolver.Resolve(asset, projectDir);
            if (asset.PathMode == AssetPathMode.Relative && File.Exists(resolved))
            {
                skipped++;
                continue;
            }

            if (!File.Exists(resolved))
            {
                failed++;
                failures.Add($"{asset.DisplayName}: source file missing ({resolved})");
                continue;
            }

            try
            {
                string hash = ComputeSha256(resolved);
                string targetFullPath;
                if (existingHashes.TryGetValue(hash, out string? existingFile) && File.Exists(existingFile))
                {
                    targetFullPath = existingFile;
                    deduplicated++;
                }
                else
                {
                    targetFullPath = AllocateUniqueTargetPath(assetsDir, Path.GetFileName(resolved));
                    File.Copy(resolved, targetFullPath, overwrite: false);
                    existingHashes[hash] = targetFullPath;
                    copied++;
                }

                string rel = Path.GetRelativePath(projectDir, targetFullPath).Replace('\\', '/');
                pathUpdates.Add(new RelinkAssetCommand(
                    project,
                    asset,
                    rel,
                    AssetPathMode.Relative,
                    asset.DurationUs,
                    asset.Width,
                    asset.Height,
                    asset.FileSizeBytes));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
                failures.Add($"{asset.DisplayName}: {ex.Message}");
            }
        }

        IUndoableCommand? undoable = pathUpdates.Count switch
        {
            0 => null,
            1 => pathUpdates[0],
            _ => new CompositeUndoableCommand($"Collect {pathUpdates.Count} Media Asset(s) into Assets/", pathUpdates)
        };

        if (applyImmediately && undoable is not null)
        {
            undoable.Execute();
        }

        return new MediaCollectionReport(copied, deduplicated, skipped, failed, failures, undoable);
    }

    private static Dictionary<string, string> IndexExistingAssetHashes(string assetsDir)
    {
        Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(assetsDir))
        {
            return map;
        }

        foreach (string file in Directory.EnumerateFiles(assetsDir))
        {
            try
            {
                string hash = ComputeSha256(file);
                map.TryAdd(hash, file);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return map;
    }

    private static string AllocateUniqueTargetPath(string assetsDir, string fileName)
    {
        string safeName = string.IsNullOrWhiteSpace(fileName) ? "asset.bin" : fileName;
        string candidate = Path.Combine(assetsDir, safeName);
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        string stem = Path.GetFileNameWithoutExtension(safeName);
        string ext = Path.GetExtension(safeName);
        for (int i = 2; i < 10000; i++)
        {
            candidate = Path.Combine(assetsDir, $"{stem}_{i}{ext}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(assetsDir, $"{stem}_{Guid.NewGuid():N}"[..32] + ext);
    }

    private static string ComputeSha256(string filePath)
    {
        using FileStream fs = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash);
    }
}
