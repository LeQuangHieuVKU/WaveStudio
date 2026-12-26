namespace WaveStudio.Core.Abstractions;

public interface IProjectIndexRepository
{
    Task<IReadOnlyList<ProjectIndexEntry>> GetAllAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ProjectIndexEntry>> GetRecentAsync(int limit = 20, CancellationToken ct = default);
    Task<ProjectIndexEntry?> GetByIdAsync(string projectId, CancellationToken ct = default);
    Task<ProjectIndexEntry?> GetByFolderPathAsync(string folderPath, CancellationToken ct = default);
    Task UpsertAsync(ProjectIndexEntry entry, CancellationToken ct = default);
    Task UpdateLastOpenedAsync(string projectId, DateTimeOffset openedAtUtc, CancellationToken ct = default);
    Task DeleteAsync(string projectId, CancellationToken ct = default);
}

public interface ITemplateRepository
{
    Task<IReadOnlyList<TemplateEntry>> GetAllAsync(CancellationToken ct = default);
    Task<TemplateEntry?> GetByIdAsync(string templateId, CancellationToken ct = default);
    Task UpsertAsync(TemplateEntry entry, CancellationToken ct = default);
    Task DeleteAsync(string templateId, CancellationToken ct = default);
}

public interface IPreferencesRepository
{
    Task<AppPreferences> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppPreferences preferences, CancellationToken ct = default);
    Task<string?> GetRawAsync(string key, CancellationToken ct = default);
    Task SetRawAsync(string key, string valueJson, CancellationToken ct = default);
}

public interface IWorkspaceLayoutRepository
{
    Task<WorkspaceLayoutState> LoadAsync(string layoutId = "default", CancellationToken ct = default);
    Task SaveAsync(WorkspaceLayoutState state, CancellationToken ct = default);
    Task<WorkspaceLayoutState> ResetAsync(string layoutId = "default", CancellationToken ct = default);
}
