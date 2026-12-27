using WaveStudio.Core.Models;

namespace WaveStudio.Core.Media;

public static class AssetPathResolver
{
    public static string Resolve(MediaAsset asset, string projectDir)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return Resolve(asset.Path, asset.PathMode, projectDir);
    }

    public static string Resolve(string path, AssetPathMode pathMode, string projectDir)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        if (pathMode == AssetPathMode.Relative)
        {
            if (string.IsNullOrWhiteSpace(projectDir))
            {
                throw new ArgumentException("Project directory is required to resolve relative asset paths.", nameof(projectDir));
            }

            if (!TryResolveSafeRelative(path, projectDir, out string resolved))
            {
                throw new InvalidOperationException(
                    $"Relative asset path '{path}' escapes project directory '{projectDir}'.");
            }

            return resolved;
        }

        return path;
    }

    /// <summary>
    /// Resolves a relative asset path strictly inside <paramref name="projectDir"/>,
    /// rejecting rooted paths and any '..' traversal that escapes outside the project root.
    /// </summary>
    public static bool TryResolveSafeRelative(string relativePath, string projectDir, out string resolvedFullPath)
    {
        resolvedFullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrWhiteSpace(projectDir))
        {
            return false;
        }

        if (Path.IsPathRooted(relativePath))
        {
            return false;
        }

        string normalizedRoot = Path.GetFullPath(projectDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string rootWithSeparator = normalizedRoot + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(Path.Combine(normalizedRoot, relativePath));

        if (!candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        resolvedFullPath = candidate;
        return true;
    }

    public static bool Exists(MediaAsset asset, string projectDir)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (asset.PathMode == AssetPathMode.Relative)
        {
            return TryResolveSafeRelative(asset.Path, projectDir, out string resolved) && File.Exists(resolved);
        }

        return !string.IsNullOrWhiteSpace(asset.Path) && File.Exists(asset.Path);
    }

    public static IReadOnlyList<MediaAsset> GetMissingAssets(Project project, string projectDir)
    {
        ArgumentNullException.ThrowIfNull(project);

        List<MediaAsset> missing = [];
        foreach (MediaAsset asset in project.Assets)
        {
            if (!Exists(asset, projectDir))
            {
                missing.Add(asset);
            }
        }

        return missing;
    }

    public static bool IsInsideProjectAssets(string fullPath, string projectDir)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(projectDir))
        {
            return false;
        }

        string assetsRoot = Path.GetFullPath(Path.Combine(projectDir, "Assets"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string normalized = Path.GetFullPath(fullPath);

        return normalized.StartsWith(assetsRoot, StringComparison.OrdinalIgnoreCase);
    }
}
