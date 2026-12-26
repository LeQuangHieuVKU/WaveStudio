using WaveStudio.Core.Abstractions;

namespace WaveStudio.Storage.Persistence;

public sealed class BackupRotator
{
    public const string BackupsFolderName = "Backups";

    public string? CreateBackup(
        string projectDir,
        string sourceFilePath,
        int maxBackups = 10,
        string prefix = "project")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBackups);

        if (!File.Exists(sourceFilePath))
        {
            return null;
        }

        string backupsDir = Path.Combine(projectDir, BackupsFolderName);
        Directory.CreateDirectory(backupsDir);

        string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        string candidate = Path.Combine(backupsDir, $"{prefix}-{stamp}.json");
        int suffix = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(backupsDir, $"{prefix}-{stamp}-{suffix:D3}.json");
            suffix++;
        }

        File.Copy(sourceFilePath, candidate, overwrite: false);

        if (string.Equals(prefix, "project", StringComparison.OrdinalIgnoreCase))
        {
            PruneOldBackups(backupsDir, maxBackups);
        }

        return candidate;
    }

    public string SaveRawBackup(string projectDir, string rawContent, string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

        string backupsDir = Path.Combine(projectDir, BackupsFolderName);
        Directory.CreateDirectory(backupsDir);

        string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        string candidate = Path.Combine(backupsDir, $"{prefix}-{stamp}.json");
        int suffix = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(backupsDir, $"{prefix}-{stamp}-{suffix:D3}.json");
            suffix++;
        }

        File.WriteAllText(candidate, rawContent, new System.Text.UTF8Encoding(false));
        return candidate;
    }

    public IReadOnlyList<BackupEntry> ListBackups(string projectDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDir);
        string backupsDir = Path.Combine(projectDir, BackupsFolderName);
        if (!Directory.Exists(backupsDir))
        {
            return [];
        }

        return Directory.EnumerateFiles(backupsDir, "*.json", SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path))
            .OrderByDescending(fi => fi.Name, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(fi => fi.LastWriteTimeUtc)
            .Select(fi => new BackupEntry(
                FilePath: fi.FullName,
                FileName: fi.Name,
                CreatedAtUtc: new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero),
                FileSizeBytes: fi.Length))
            .ToArray();
    }

    private static void PruneOldBackups(string backupsDir, int maxBackups)
    {
        List<FileInfo> projectBackups = Directory
            .EnumerateFiles(backupsDir, "project-*.json", SearchOption.TopDirectoryOnly)
            .Select(p => new FileInfo(p))
            .OrderByDescending(fi => fi.Name, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(fi => fi.LastWriteTimeUtc)
            .ToList();

        for (int i = maxBackups; i < projectBackups.Count; i++)
        {
            try
            {
                projectBackups[i].Delete();
            }
            catch (IOException)
            {
                // Ignore transient file locks during pruning.
            }
        }
    }
}
