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

            return Path.GetFullPath(Path.Combine(projectDir, path));
        }

        return path;
    }

    public static bool Exists(MediaAsset asset, string projectDir)
    {
        string resolved = Resolve(asset, projectDir);
        return !string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved);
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
