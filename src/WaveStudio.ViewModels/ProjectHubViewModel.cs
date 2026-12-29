using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;
using WaveStudio.Core.Shortcuts;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels.Dialogs;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.ViewModels;

public enum ProjectHubTab
{
    Recent,
    All,
    Templates
}

public enum ProjectSortMode
{
    LastModified,
    Name,
    Created
}

public enum ProjectViewMode
{
    Grid,
    List
}

public sealed partial class ProjectHubViewModel : ObservableObject
{
    private readonly IProjectIndexRepository _projectIndex;
    private readonly ITemplateRepository _templateRepository;
    private readonly IPreferencesRepository _preferencesRepository;
    private readonly IAtomicProjectSaver _projectSaver;
    private readonly IProjectFolderService _folderService;
    private readonly IDialogService _dialogService;
    private readonly IFilePickerService _filePicker;
    private readonly IToastService _toastService;
    private readonly IThemeController _themeController;
    private readonly Func<ProjectOpenResult, Task> _onProjectOpened;
    private readonly IEngineBridge? _engineBridge;
    private readonly IShortcutRegistry? _shortcutRegistry;

    private readonly List<ProjectIndexEntry> _allProjects = [];
    private readonly List<TemplateEntry> _allTemplates = [];

    public ProjectHubViewModel(
        IProjectIndexRepository projectIndex,
        ITemplateRepository templateRepository,
        IPreferencesRepository preferencesRepository,
        IAtomicProjectSaver projectSaver,
        IProjectFolderService folderService,
        IDialogService dialogService,
        IFilePickerService filePicker,
        IToastService toastService,
        IThemeController themeController,
        Func<ProjectOpenResult, Task> onProjectOpened,
        IEngineBridge? engineBridge = null,
        IShortcutRegistry? shortcutRegistry = null)
    {
        _projectIndex = projectIndex;
        _templateRepository = templateRepository;
        _preferencesRepository = preferencesRepository;
        _projectSaver = projectSaver;
        _folderService = folderService;
        _dialogService = dialogService;
        _filePicker = filePicker;
        _toastService = toastService;
        _themeController = themeController;
        _onProjectOpened = onProjectOpened;
        _engineBridge = engineBridge;
        _shortcutRegistry = shortcutRegistry;
    }

    public ObservableCollection<ProjectCardViewModel> Projects { get; } = [];
    public ObservableCollection<TemplateCardViewModel> Templates { get; } = [];

    public IReadOnlyList<ProjectSortMode> SortModes { get; } =
    [
        ProjectSortMode.LastModified,
        ProjectSortMode.Name,
        ProjectSortMode.Created
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProjectsTab))]
    [NotifyPropertyChangedFor(nameof(IsTemplatesTab))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(IsSearchEmpty))]
    private ProjectHubTab _activeTab = ProjectHubTab.Recent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchQuery))]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private ProjectSortMode _sortMode = ProjectSortMode.LastModified;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGridView))]
    [NotifyPropertyChangedFor(nameof(IsListView))]
    private ProjectViewMode _viewMode = ProjectViewMode.Grid;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    [ObservableProperty]
    private string? _corruptedProjectFolder;

    public bool IsProjectsTab => ActiveTab is ProjectHubTab.Recent or ProjectHubTab.All;
    public bool IsTemplatesTab => ActiveTab == ProjectHubTab.Templates;
    public bool IsGridView => ViewMode == ProjectViewMode.Grid;
    public bool IsListView => ViewMode == ProjectViewMode.List;
    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SearchQuery);
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool IsEmpty
    {
        get
        {
            if (IsLoading)
            {
                return false;
            }

            return IsTemplatesTab
                ? _allTemplates.Count == 0
                : _allProjects.Count == 0;
        }
    }

    public bool IsSearchEmpty
    {
        get
        {
            if (IsLoading || IsEmpty || !HasSearchQuery)
            {
                return false;
            }

            return IsTemplatesTab ? Templates.Count == 0 : Projects.Count == 0;
        }
    }

    partial void OnActiveTabChanged(ProjectHubTab value) => ApplyFiltersAndSort();
    partial void OnSearchQueryChanged(string value) => ApplyFiltersAndSort();
    partial void OnSortModeChanged(ProjectSortMode value) => ApplyFiltersAndSort();

    [RelayCommand]
    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsLoading = true;
        ErrorMessage = null;
        CorruptedProjectFolder = null;

        try
        {
            IReadOnlyList<ProjectIndexEntry> projects = await _projectIndex.GetAllAsync(ct);
            IReadOnlyList<TemplateEntry> templates = await _templateRepository.GetAllAsync(ct);

            _allProjects.Clear();
            _allProjects.AddRange(projects);

            _allTemplates.Clear();
            _allTemplates.AddRange(templates);

            ApplyFiltersAndSort();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load Project Hub catalog: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(IsSearchEmpty));
        }
    }

    [RelayCommand]
    public void SelectTab(ProjectHubTab tab)
    {
        ActiveTab = tab;
    }

    [RelayCommand]
    public void SetViewMode(ProjectViewMode mode)
    {
        ViewMode = mode;
    }

    [RelayCommand]
    public void ClearSearch()
    {
        SearchQuery = string.Empty;
    }

    [RelayCommand]
    public void DismissError()
    {
        ErrorMessage = null;
        CorruptedProjectFolder = null;
    }

    [RelayCommand]
    public async Task NewProjectAsync()
    {
        string defaultRoot = await GetDefaultProjectsRootAsync();
        NewProjectDialogViewModel vm = new(defaultRoot, _filePicker);

        bool confirmed = await _dialogService.ShowNewProjectDialogAsync(vm);
        if (!confirmed)
        {
            return;
        }

        Result<ProjectOpenResult> created = await _folderService.CreateProjectAsync(
            vm.ParentDirectory.Trim(),
            vm.ProjectName.Trim(),
            vm.SelectedPreset,
            vm.SelectedFps);

        if (created.IsFailure)
        {
            ErrorMessage = created.Error?.Message ?? "Failed to create project.";
            _toastService.ShowError("Create Project Failed", ErrorMessage);
            return;
        }

        await LoadAsync();
        await _onProjectOpened(created.Value);
    }

    [RelayCommand]
    public async Task OpenFolderAsync()
    {
        string defaultRoot = await GetDefaultProjectsRootAsync();
        string? folder = _filePicker.PickFolder("Open WaveStudio Project Folder", defaultRoot);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        await OpenProjectDirectoryAsync(folder, Path.GetFileName(folder.TrimEnd('\\', '/')));
    }

    [RelayCommand]
    public async Task OpenProjectAsync(ProjectCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        await OpenProjectDirectoryAsync(card.FolderPath, card.Name);
    }

    public async Task OpenProjectDirectoryAsync(string projectDir, string displayName)
    {
        ErrorMessage = null;
        CorruptedProjectFolder = null;

        RecoveryState recovery = _folderService.DetectRecoveryState(projectDir);
        bool recoverFromAutosave = false;

        if (recovery.Status is RecoveryStatus.AutosaveAvailable or RecoveryStatus.ProjectCorrupted)
        {
            CrashRecoveryDialogViewModel recoveryVm = new(displayName, recovery);
            CrashRecoveryChoice choice = await _dialogService.ShowCrashRecoveryDialogAsync(recoveryVm);

            switch (choice)
            {
                case CrashRecoveryChoice.Cancel:
                    return;

                case CrashRecoveryChoice.RecoverAutosave:
                    recoverFromAutosave = true;
                    break;

                case CrashRecoveryChoice.OpenLastSaved:
                    recoverFromAutosave = false;
                    break;

                case CrashRecoveryChoice.SaveRecoveredAsCopy:
                {
                    Result<ProjectOpenResult> recovered = await _folderService.OpenProjectAsync(
                        projectDir,
                        recoverFromAutosave: true);

                    if (recovered.IsFailure)
                    {
                        ErrorMessage = recovered.Error?.Message ?? "Failed to read recovered autosave.";
                        _toastService.ShowError("Recovery Failed", ErrorMessage);
                        return;
                    }

                    string parentDir = Path.GetDirectoryName(projectDir.TrimEnd('\\', '/')) ?? await GetDefaultProjectsRootAsync();
                    string copyName = $"{displayName} (Recovered)";
                    Result<ProjectOpenResult> duplicated = await _folderService.DuplicateProjectAsync(
                        projectDir,
                        parentDir,
                        copyName);

                    if (duplicated.IsFailure)
                    {
                        ErrorMessage = duplicated.Error?.Message ?? "Failed to duplicate project for recovery.";
                        _toastService.ShowError("Recovery Copy Failed", ErrorMessage);
                        return;
                    }

                    Project recoveredCopy = recovered.Value.Project;
                    recoveredCopy.ProjectId = duplicated.Value.Project.ProjectId;
                    recoveredCopy.Name = copyName;
                    recoveredCopy.UpdatedAtUtc = DateTimeOffset.UtcNow;

                    Result<string> savedCopy = _projectSaver.SaveAtomic(duplicated.Value.ProjectDirectory, recoveredCopy);
                    if (savedCopy.IsFailure)
                    {
                        ErrorMessage = savedCopy.Error?.Message ?? "Failed to save recovered autosave into copy.";
                        _toastService.ShowError("Recovery Copy Failed", ErrorMessage);
                        return;
                    }

                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    await _projectIndex.UpsertAsync(new ProjectIndexEntry(
                        ProjectId: recoveredCopy.ProjectId,
                        Name: recoveredCopy.Name,
                        FolderPath: duplicated.Value.ProjectDirectory,
                        ProjectJsonPath: savedCopy.Value,
                        ThumbnailPath: Path.Combine(duplicated.Value.ProjectDirectory, "Thumbnails", "project.png"),
                        AspectPreset: recoveredCopy.Canvas.AspectPreset,
                        Fps: recoveredCopy.Canvas.Fps,
                        DurationUs: recoveredCopy.ComputeEntireProjectDurationUs(),
                        HasMissingMedia: false,
                        CreatedAtUtc: recoveredCopy.CreatedAtUtc,
                        UpdatedAtUtc: now,
                        LastOpenedAtUtc: now));

                    ProjectOpenResult openedCopy = duplicated.Value with
                    {
                        Project = recoveredCopy,
                        ProjectJsonPath = savedCopy.Value
                    };

                    await LoadAsync();
                    await _onProjectOpened(openedCopy);
                    return;
                }

                case CrashRecoveryChoice.RestoreSelectedBackup when recoveryVm.SelectedBackup is not null:
                {
                    Result<ProjectOpenResult> restored = await _folderService.RestoreFromBackupAsync(
                        projectDir,
                        recoveryVm.SelectedBackup.FilePath);

                    if (restored.IsFailure)
                    {
                        ErrorMessage = restored.Error?.Message ?? "Failed to restore backup.";
                        CorruptedProjectFolder = projectDir;
                        _toastService.ShowError("Backup Restore Failed", ErrorMessage);
                        return;
                    }

                    await LoadAsync();
                    await _onProjectOpened(restored.Value);
                    return;
                }
            }
        }

        Result<ProjectOpenResult> opened = await _folderService.OpenProjectAsync(projectDir, recoverFromAutosave);
        if (opened.IsFailure)
        {
            ErrorMessage = opened.Error?.Message ?? "Unable to open project.";
            CorruptedProjectFolder = projectDir;
            _toastService.ShowError("Open Project Failed", ErrorMessage);
            return;
        }

        await LoadAsync();
        await _onProjectOpened(opened.Value);
    }

    [RelayCommand]
    public async Task DuplicateProjectAsync(ProjectCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        string parentDir = Path.GetDirectoryName(card.FolderPath.TrimEnd('\\', '/')) ?? await GetDefaultProjectsRootAsync();
        string copyName = $"{card.Name} (Copy)";

        Result<ProjectOpenResult> result = await _folderService.DuplicateProjectAsync(
            card.FolderPath,
            parentDir,
            copyName);

        if (result.IsFailure)
        {
            _toastService.ShowError("Duplicate Failed", result.Error?.Message);
            return;
        }

        await LoadAsync();
        _toastService.ShowSuccess("Project Duplicated", result.Value.Project.Name);
    }

    [RelayCommand]
    public async Task RenameProjectAsync(ProjectCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        string? newName = await _dialogService.ShowRenameProjectDialogAsync(card.Name);
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName.Trim(), card.Name, StringComparison.Ordinal))
        {
            return;
        }

        Result<ProjectIndexEntry> result = await _folderService.RenameProjectAsync(card.FolderPath, newName.Trim());
        if (result.IsFailure)
        {
            _toastService.ShowError("Rename Failed", result.Error?.Message);
            return;
        }

        await LoadAsync();
        _toastService.ShowSuccess("Project Renamed", result.Value.Name);
    }

    [RelayCommand]
    public async Task DeleteProjectAsync(ProjectCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        ConfirmDeleteProjectViewModel vm = new(card.Name, card.FolderPath);
        bool confirmed = await _dialogService.ShowConfirmDeleteProjectDialogAsync(vm);
        if (!confirmed)
        {
            return;
        }

        Result<bool> result = await _folderService.DeleteProjectAsync(
            card.ProjectId,
            card.FolderPath,
            vm.DeleteFolderToRecycleBin);

        if (result.IsFailure)
        {
            _toastService.ShowError("Delete Failed", result.Error?.Message);
            return;
        }

        await LoadAsync();
        _toastService.ShowInfo(
            vm.DeleteFolderToRecycleBin ? "Project Moved to Recycle Bin" : "Project Removed from Hub",
            card.Name);
    }

    [RelayCommand]
    public async Task SaveAsTemplateAsync(ProjectCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        SaveAsTemplateDialogViewModel vm = new(card.Name, card.ThumbnailPath);
        bool confirmed = await _dialogService.ShowSaveAsTemplateDialogAsync(vm);
        if (!confirmed)
        {
            return;
        }

        Result<TemplateEntry> result = await _folderService.SaveAsTemplateAsync(
            card.FolderPath,
            vm.TemplateName.Trim(),
            vm.Description.Trim());

        if (result.IsFailure)
        {
            _toastService.ShowError("Save Template Failed", result.Error?.Message);
            return;
        }

        await LoadAsync();
        _toastService.ShowSuccess("Template Saved", result.Value.Name);
    }

    [RelayCommand]
    public async Task CreateFromTemplateAsync(TemplateCardViewModel? template)
    {
        if (template is null)
        {
            return;
        }

        string defaultRoot = await GetDefaultProjectsRootAsync();
        NewProjectDialogViewModel vm = new(
            defaultRoot,
            _filePicker,
            templateName: template.Name,
            initialPreset: template.Entry.AspectPreset,
            initialFps: template.Entry.Fps);

        bool confirmed = await _dialogService.ShowNewProjectDialogAsync(vm);
        if (!confirmed)
        {
            return;
        }

        Result<ProjectOpenResult> result = await _folderService.CreateFromTemplateAsync(
            template.TemplateId,
            vm.ParentDirectory.Trim(),
            vm.ProjectName.Trim());

        if (result.IsFailure)
        {
            ErrorMessage = result.Error?.Message ?? "Failed to create project from template.";
            _toastService.ShowError("Create From Template Failed", ErrorMessage);
            return;
        }

        await LoadAsync();
        await _onProjectOpened(result.Value);
    }

    [RelayCommand]
    public void RevealInExplorer(string? folderPath)
    {
        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            _filePicker.RevealInExplorer(folderPath);
        }
    }

    public Task<AppPreferences> LoadPreferencesAsync(CancellationToken ct = default) =>
        _preferencesRepository.LoadAsync(ct);

    [RelayCommand]
    public async Task OpenSettingsAsync()
    {
        AppPreferences current = await _preferencesRepository.LoadAsync();
        SettingsDialogViewModel vm = new(current, _filePicker, _themeController);

        bool confirmed = await _dialogService.ShowSettingsDialogAsync(vm);
        if (!confirmed)
        {
            return;
        }

        AppPreferences updated = vm.BuildPreferences();
        await _preferencesRepository.SaveAsync(updated);
        _themeController.ApplyTheme(updated.Theme);
        if (_shortcutRegistry is not null)
        {
            _shortcutRegistry.LoadOverridesJson(updated.ShortcutOverridesJson ?? string.Empty);
        }
        ApplyPreferencesToEngine(updated);
        _toastService.ShowSuccess("Settings Saved", $"Theme: {updated.Theme}");
    }

    private void ApplyPreferencesToEngine(AppPreferences prefs)
    {
        if (_engineBridge is null || !_engineBridge.IsInitialized) return;
        try
        {
            WsAdapterMode mode = prefs.RenderAdapterPreference switch
            {
                "DiscreteGpu" => WsAdapterMode.DiscreteGpu,
                "IntegratedGpu" => WsAdapterMode.IntegratedGpu,
                "SoftwareWarp" => WsAdapterMode.WarpSoftware,
                _ => WsAdapterMode.Auto
            };
            _engineBridge.SetAdapterPreference(mode);
            _engineBridge.SetFfmpegPaths(prefs.FfmpegPath, prefs.FfprobePath);
        }
        catch (EntryPointNotFoundException)
        {
            // Tolerate older DLL builds.
        }
    }

    private void ApplyFiltersAndSort()
    {
        string query = SearchQuery.Trim();

        IEnumerable<ProjectIndexEntry> projectQuery = _allProjects;
        if (!string.IsNullOrWhiteSpace(query))
        {
            projectQuery = projectQuery.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.FolderPath.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        projectQuery = SortMode switch
        {
            ProjectSortMode.Name => projectQuery.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            ProjectSortMode.Created => projectQuery.OrderByDescending(p => p.CreatedAtUtc),
            _ => projectQuery.OrderByDescending(p => p.LastOpenedAtUtc ?? p.UpdatedAtUtc)
        };

        if (ActiveTab == ProjectHubTab.Recent)
        {
            projectQuery = projectQuery.Take(12);
        }

        Projects.Clear();
        foreach (ProjectIndexEntry entry in projectQuery)
        {
            Projects.Add(new ProjectCardViewModel(entry));
        }

        IEnumerable<TemplateEntry> templateQuery = _allTemplates;
        if (!string.IsNullOrWhiteSpace(query))
        {
            templateQuery = templateQuery.Where(t =>
                t.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (t.Description?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        Templates.Clear();
        foreach (TemplateEntry template in templateQuery.OrderByDescending(t => t.IsBuiltIn).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
        {
            Templates.Add(new TemplateCardViewModel(template));
        }

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(IsSearchEmpty));
    }

    private async Task<string> GetDefaultProjectsRootAsync()
    {
        AppPreferences prefs = await _preferencesRepository.LoadAsync();
        if (!string.IsNullOrWhiteSpace(prefs.DefaultProjectsRoot))
        {
            return prefs.DefaultProjectsRoot;
        }

        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(docs, "WaveStudio Projects");
    }
}
