using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Media;
using WaveStudio.Core.Shortcuts;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels.Dialogs;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.ViewModels;

public enum ActiveShellKind
{
    ProjectHub,
    StudioWorkspace
}

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly IAtomicProjectSaver _projectSaver;
    private readonly IProjectIndexRepository _projectIndex;
    private readonly IProjectFolderService _folderService;
    private readonly ILockFileGuard _lockFileGuard;
    private readonly IDialogService _dialogService;
    private readonly IFilePickerService _filePicker;
    private readonly IToastService _toastService;
    private readonly IThemeController _themeController;
    private readonly IShortcutRegistry _shortcutRegistry;
    private readonly IEngineBridge? _engineBridge;
    private readonly IMediaProbeProvider? _mediaProbeProvider;
    private readonly IAssetMetadataCacheRepository? _metadataCache;
    private readonly MediaRelinkValidator? _relinkValidator;

    public MainWindowViewModel(
        IProjectIndexRepository projectIndex,
        ITemplateRepository templateRepository,
        IPreferencesRepository preferencesRepository,
        IWorkspaceLayoutRepository layoutRepository,
        IAtomicProjectSaver projectSaver,
        IProjectFolderService folderService,
        ILockFileGuard lockFileGuard,
        IDialogService dialogService,
        IFilePickerService filePicker,
        IToastService toastService,
        IThemeController themeController,
        IShortcutRegistry shortcutRegistry,
        IEngineBridge? engineBridge = null,
        IMediaProbeProvider? mediaProbeProvider = null,
        IAssetMetadataCacheRepository? metadataCache = null,
        MediaRelinkValidator? relinkValidator = null)
    {
        _projectSaver = projectSaver;
        _projectIndex = projectIndex;
        _folderService = folderService;
        _lockFileGuard = lockFileGuard;
        _dialogService = dialogService;
        _filePicker = filePicker;
        _toastService = toastService;
        _themeController = themeController;
        _shortcutRegistry = shortcutRegistry;
        _engineBridge = engineBridge;
        _mediaProbeProvider = mediaProbeProvider;
        _metadataCache = metadataCache;
        _relinkValidator = relinkValidator;

        Layout = new WorkspaceLayoutViewModel(layoutRepository);
        Hub = new ProjectHubViewModel(
            projectIndex,
            templateRepository,
            preferencesRepository,
            projectSaver,
            folderService,
            dialogService,
            filePicker,
            toastService,
            themeController,
            OpenIntoWorkspaceAsync,
            engineBridge,
            shortcutRegistry);
    }

    public ProjectHubViewModel Hub { get; }
    public WorkspaceLayoutViewModel Layout { get; }
    public IShortcutRegistry ShortcutRegistry => _shortcutRegistry;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHubActive))]
    [NotifyPropertyChangedFor(nameof(IsEditorActive))]
    [NotifyPropertyChangedFor(nameof(ShowActiveProjectResumeBar))]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private ActiveShellKind _activeShell = ActiveShellKind.ProjectHub;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveProject))]
    [NotifyPropertyChangedFor(nameof(ShowActiveProjectResumeBar))]
    [NotifyPropertyChangedFor(nameof(ActiveProjectName))]
    [NotifyPropertyChangedFor(nameof(ActiveProjectIsDirty))]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private StudioWorkspaceViewModel? _activeWorkspace;

    public bool IsHubActive => ActiveShell == ActiveShellKind.ProjectHub;
    public bool IsEditorActive => ActiveShell == ActiveShellKind.StudioWorkspace;
    public bool HasActiveProject => ActiveWorkspace is not null;
    public bool ShowActiveProjectResumeBar => IsHubActive && HasActiveProject;
    public string ActiveProjectName => ActiveWorkspace?.ProjectName ?? string.Empty;
    public bool ActiveProjectIsDirty => ActiveWorkspace?.IsDirty ?? false;

    public string WindowTitle => IsEditorActive && ActiveWorkspace is not null
        ? $"{ActiveWorkspace.ProjectTitleWithDirty} - WaveStudio"
        : "WaveStudio - Project Hub";

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await Layout.LoadAsync(ct);
        await Hub.LoadAsync(ct);
        AppPreferences prefs = await Hub.LoadPreferencesAsync(ct);
        if (!string.IsNullOrWhiteSpace(prefs.ShortcutOverridesJson))
        {
            _shortcutRegistry.LoadOverridesJson(prefs.ShortcutOverridesJson);
        }
    }

    [RelayCommand]
    public void NavigateToHub()
    {
        // Spec Section 2.1: Keep active project live in memory (no close/discard).
        ActiveShell = ActiveShellKind.ProjectHub;
        _ = Hub.LoadAsync();
    }

    [RelayCommand]
    public void ReturnToEditor()
    {
        if (ActiveWorkspace is not null)
        {
            ActiveShell = ActiveShellKind.StudioWorkspace;
        }
    }

    public async Task<bool> ConfirmCloseOrSwitchActiveProjectAsync(string actionContext = "opening another project")
    {
        if (ActiveWorkspace is null || !ActiveWorkspace.IsDirty)
        {
            return true;
        }

        UnsavedChangesDialogViewModel vm = new(ActiveWorkspace.ProjectName, actionContext);
        UnsavedChangesChoice choice = await _dialogService.ShowUnsavedChangesDialogAsync(vm);

        return choice switch
        {
            UnsavedChangesChoice.Save => await ActiveWorkspace.SaveAsync(),
            UnsavedChangesChoice.DontSave => true,
            _ => false
        };
    }

    public async Task OpenIntoWorkspaceAsync(ProjectOpenResult opened)
    {
        // If user clicks the already-active project, resume it without discarding unsaved edits.
        if (ActiveWorkspace is not null &&
            string.Equals(ActiveWorkspace.ProjectDirectory, opened.ProjectDirectory, StringComparison.OrdinalIgnoreCase))
        {
            ActiveShell = ActiveShellKind.StudioWorkspace;
            return;
        }

        bool canProceed = await ConfirmCloseOrSwitchActiveProjectAsync("opening another project");
        if (!canProceed)
        {
            return;
        }

        ReleaseActiveWorkspace();

        _lockFileGuard.AcquireLock(opened.ProjectDirectory);

        StudioWorkspaceViewModel workspace = new(
            opened.Project,
            opened.ProjectDirectory,
            Layout,
            _projectSaver,
            _projectIndex,
            _folderService,
            _dialogService,
            _filePicker,
            _toastService,
            _themeController,
            NavigateToHub,
            _engineBridge,
            _mediaProbeProvider,
            _metadataCache,
            _relinkValidator,
            Hub.OpenSettingsAsync);

        workspace.PropertyChanged += OnActiveWorkspacePropertyChanged;
        ActiveWorkspace = workspace;
        ActiveShell = ActiveShellKind.StudioWorkspace;
    }

    /// <summary>
    /// Central keyboard shortcut dispatcher honoring Spec Section 4.2 & 4.3 focus/modal guards.
    /// Returns true if the shortcut was resolved and handled.
    /// </summary>
    public bool TryDispatchShortcut(
        ShortcutGesture gesture,
        ShortcutScope scope,
        bool isTextInputFocused,
        Action? commitFocusedField = null,
        double wheelDelta = 0)
    {
        ShortcutScope effectiveScope = IsHubActive ? ShortcutScope.Global : scope;
        if (!_shortcutRegistry.TryResolve(
                gesture,
                effectiveScope,
                isTextInputFocused,
                _dialogService.IsModalOpen,
                out ShortcutResolution? resolution) ||
            resolution is null)
        {
            return false;
        }

        if (resolution.ShouldCommitFocusedField)
        {
            commitFocusedField?.Invoke();
        }

        switch (resolution.Binding.ActionId)
        {
            case ShortcutActionIds.ProjectNew:
                _ = Hub.NewProjectAsync();
                return true;

            case ShortcutActionIds.ProjectOpen:
                _ = Hub.OpenFolderAsync();
                return true;

            case ShortcutActionIds.ProjectSave:
                if (ActiveWorkspace is not null)
                {
                    _ = ActiveWorkspace.SaveAsync();
                    return true;
                }
                return false;

            case ShortcutActionIds.EditUndo:
                if (IsEditorActive && ActiveWorkspace is not null)
                {
                    ActiveWorkspace.Undo();
                    return true;
                }
                return false;

            case ShortcutActionIds.EditRedo:
                if (IsEditorActive && ActiveWorkspace is not null)
                {
                    ActiveWorkspace.Redo();
                    return true;
                }
                return false;

            case ShortcutActionIds.TransportPlayPause:
                if (IsEditorActive && ActiveWorkspace is not null)
                {
                    ActiveWorkspace.TogglePlayPause();
                    return true;
                }
                return false;

            case ShortcutActionIds.TimelineDeleteClip:
                if (IsEditorActive && ActiveWorkspace is not null)
                {
                    ActiveWorkspace.DeleteSelectedClip();
                    return true;
                }
                return false;

            case ShortcutActionIds.TimelineDuplicateClip:
                if (IsEditorActive && ActiveWorkspace is not null)
                {
                    ActiveWorkspace.DuplicateSelectedClip();
                    return true;
                }
                return false;

            case ShortcutActionIds.TimelineZoom:
                if (IsEditorActive && ActiveWorkspace is not null)
                {
                    ActiveWorkspace.AdjustTimelineZoom(wheelDelta >= 0 ? 15 : -15);
                    return true;
                }
                return false;

            case ShortcutActionIds.TransportGoToStart:
                if (IsEditorActive && ActiveWorkspace is not null)
                {
                    ActiveWorkspace.GoToStart();
                    return true;
                }
                return false;

            case ShortcutActionIds.PreviewFitCanvas:
                if (IsEditorActive && ActiveWorkspace is not null)
                {
                    ActiveWorkspace.FitPreview();
                    return true;
                }
                return false;

            case ShortcutActionIds.WorkspaceResetLayout:
                if (IsEditorActive && ActiveWorkspace is not null)
                {
                    _ = ActiveWorkspace.ResetLayoutAsync();
                    return true;
                }
                return false;

            default:
                return false;
        }
    }

    private void OnActiveWorkspacePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StudioWorkspaceViewModel.IsDirty) or
            nameof(StudioWorkspaceViewModel.ProjectName) or
            nameof(StudioWorkspaceViewModel.ProjectTitleWithDirty))
        {
            OnPropertyChanged(nameof(ActiveProjectName));
            OnPropertyChanged(nameof(ActiveProjectIsDirty));
            OnPropertyChanged(nameof(WindowTitle));
        }
    }

    public void ReleaseActiveWorkspace()
    {
        if (ActiveWorkspace is null)
        {
            return;
        }

        ActiveWorkspace.PropertyChanged -= OnActiveWorkspacePropertyChanged;
        _lockFileGuard.ReleaseLock(ActiveWorkspace.ProjectDirectory);
        ActiveWorkspace.Dispose();
        ActiveWorkspace = null;
    }

    public void Dispose()
    {
        ReleaseActiveWorkspace();
        Layout.Dispose();
    }
}
