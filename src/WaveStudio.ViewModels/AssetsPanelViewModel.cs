using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Commands;
using WaveStudio.Core.Common;
using WaveStudio.Core.Import;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using WaveStudio.Core.Timeline;
using WaveStudio.ViewModels.Dialogs;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.ViewModels;

public enum AssetFilterCategory
{
    All,
    Audio,
    Image,
    Gif,
    Video
}

public sealed partial class AssetRowViewModel : ObservableObject
{
    public AssetRowViewModel(
        MediaAsset asset,
        string resolvedPath,
        bool isMissing,
        int usageCount,
        bool isPrimaryAudio)
    {
        Asset = asset;
        ResolvedPath = resolvedPath;
        IsMissing = isMissing;
        UsageCount = usageCount;
        IsPrimaryAudio = isPrimaryAudio;
    }

    public MediaAsset Asset { get; }
    public string Id => Asset.Id;
    public string DisplayName => Asset.DisplayName;
    public MediaAssetType Type => Asset.Type;
    public string TypeLabel => Asset.Type.ToString().ToUpperInvariant();
    public string ResolvedPath { get; }
    public bool IsMissing { get; }
    public int UsageCount { get; }
    public bool IsUnused => UsageCount == 0 && !IsPrimaryAudio;
    public bool IsPrimaryAudio { get; }
    public bool IsAudio => Asset.Type == MediaAssetType.Audio;

    public string MetadataSummary
    {
        get
        {
            List<string> parts = [];
            if (Asset.Width is > 0 && Asset.Height is > 0)
            {
                parts.Add($"{Asset.Width}x{Asset.Height}");
            }

            if (Asset.DurationUs is > 0)
            {
                parts.Add(TimeUs.Format(Asset.DurationUs.Value));
            }

            if (UsageCount > 0)
            {
                parts.Add(UsageCount == 1 ? "1 clip" : $"{UsageCount} clips");
            }
            else if (IsPrimaryAudio)
            {
                parts.Add("Primary Audio");
            }
            else
            {
                parts.Add("Unused");
            }

            return string.Join(" - ", parts);
        }
    }
}

public sealed partial class AssetsPanelViewModel : ObservableObject
{
    private readonly Project _project;
    private readonly string _projectDir;
    private readonly CommandHistory _commandHistory;
    private readonly MediaRelinkValidator _relinkValidator;
    private readonly IMediaProbeProvider _probeProvider;
    private readonly IAssetMetadataCacheRepository? _metadataCache;
    private readonly IDialogService _dialogService;
    private readonly IFilePickerService _filePicker;
    private readonly IToastService _toastService;
    private readonly Action _onProjectMutated;
    private readonly Action<MediaAsset> _onAddAssetToTimeline;
    private readonly Func<string?, Task> _onAudioAssetUpdated;
    private readonly Func<string, Task>? _onImportExternalProject;

    private readonly List<AssetRowViewModel> _allRows = [];

    public AssetsPanelViewModel(
        Project project,
        string projectDir,
        CommandHistory commandHistory,
        MediaRelinkValidator relinkValidator,
        IMediaProbeProvider probeProvider,
        IAssetMetadataCacheRepository? metadataCache,
        IDialogService dialogService,
        IFilePickerService filePicker,
        IToastService toastService,
        Action onProjectMutated,
        Action<MediaAsset> onAddAssetToTimeline,
        Func<string?, Task> onAudioAssetUpdated,
        Func<string, Task>? onImportExternalProject = null)
    {
        _project = project;
        _projectDir = projectDir;
        _commandHistory = commandHistory;
        _relinkValidator = relinkValidator;
        _probeProvider = probeProvider;
        _metadataCache = metadataCache;
        _dialogService = dialogService;
        _filePicker = filePicker;
        _toastService = toastService;
        _onProjectMutated = onProjectMutated;
        _onAddAssetToTimeline = onAddAssetToTimeline;
        _onAudioAssetUpdated = onAudioAssetUpdated;
        _onImportExternalProject = onImportExternalProject;

        Refresh();
    }

    public ObservableCollection<AssetRowViewModel> FilteredAssets { get; } = [];

    [ObservableProperty]
    private AssetFilterCategory _activeFilter = AssetFilterCategory.All;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private AssetRowViewModel? _selectedAsset;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissingMedia))]
    [NotifyPropertyChangedFor(nameof(MissingMediaBannerText))]
    private int _missingAssetCount;

    public bool HasMissingMedia => MissingAssetCount > 0;
    public bool HasNoAssets => _allRows.Count == 0;

    public string MissingMediaBannerText => MissingAssetCount == 1
        ? "1 missing media asset detected. Click Relink to restore."
        : $"{MissingAssetCount} missing media assets detected. Click Relink to restore.";

    partial void OnActiveFilterChanged(AssetFilterCategory value) => ApplyFilters();
    partial void OnSearchQueryChanged(string value) => ApplyFilters();

    public void Refresh()
    {
        Dictionary<string, int> usageCounts = new(StringComparer.Ordinal);
        foreach (Track track in _project.Tracks)
        {
            foreach (Clip clip in track.Clips)
            {
                if (!string.IsNullOrWhiteSpace(clip.AssetId))
                {
                    usageCounts[clip.AssetId] = usageCounts.GetValueOrDefault(clip.AssetId) + 1;
                }
            }
        }

        _allRows.Clear();
        int missingCount = 0;

        foreach (MediaAsset asset in _project.Assets)
        {
            string resolved = AssetPathResolver.Resolve(asset, _projectDir);
            bool exists = AssetPathResolver.Exists(asset, _projectDir);
            if (!exists)
            {
                missingCount++;
            }

            int usage = usageCounts.GetValueOrDefault(asset.Id);
            bool isPrimary = string.Equals(asset.Id, _project.PrimaryAudioAssetId, StringComparison.Ordinal);
            _allRows.Add(new AssetRowViewModel(asset, resolved, !exists, usage, isPrimary));
        }

        MissingAssetCount = missingCount;
        OnPropertyChanged(nameof(HasNoAssets));
        ApplyFilters();
    }

    [RelayCommand]
    public void SetFilter(AssetFilterCategory filter)
    {
        ActiveFilter = filter;
    }

    [RelayCommand]
    public async Task ImportMediaAsync()
    {
        const string filter =
            "All Supported Files|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.mp4;*.mov;*.mkv;*.webm;*.viz;*.aep;*.aepx|" +
            "Audio|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac|" +
            "Images & GIF|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif|" +
            "Video|*.mp4;*.mov;*.mkv;*.webm|" +
            "Visualizer / AE Templates (*.viz, *.aep, *.aepx)|*.viz;*.aep;*.aepx";

        IReadOnlyList<string> picked = _filePicker.PickFiles("Import Media Assets", filter);
        if (picked.Count > 0)
        {
            await ImportFilesAsync(picked, addToTimeline: true);
        }
    }

    public async Task<IReadOnlyList<MediaAsset>> ImportFilesAsync(
        IReadOnlyList<string> filePaths,
        bool addToTimeline = false,
        CancellationToken ct = default)
    {
        List<MediaAsset> imported = [];

        foreach (string rawPath in filePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string fullPath = Path.GetFullPath(rawPath.Trim());
            if (ExternalProjectConverter.IsExternalProjectFile(fullPath) && _onImportExternalProject is not null)
            {
                await _onImportExternalProject(fullPath);
                continue;
            }

            MediaAssetType? classified = MediaTypeClassifier.ClassifyExtension(fullPath);
            if (classified is null)
            {
                _toastService.ShowWarning("Unsupported File", $"'{Path.GetFileName(fullPath)}' is not a supported MVP media format.");
                continue;
            }

            if (!File.Exists(fullPath))
            {
                _toastService.ShowError("File Not Found", fullPath);
                continue;
            }

            FileInfo fi = new(fullPath);
            long? durationUs = null;
            int? width = null;
            int? height = null;
            string? codecSummary = null;

            AssetMetadataCacheEntry? cached = _metadataCache is not null
                ? await _metadataCache.GetValidAsync(fullPath, fi.Length, fi.LastWriteTimeUtc, ct)
                : null;

            if (cached is not null)
            {
                durationUs = cached.DurationUs;
                width = cached.Width;
                height = cached.Height;
                codecSummary = cached.CodecSummary;
            }
            else
            {
                MediaProbeResult probe = await _probeProvider.ProbeAsync(fullPath, classified, ct);
                if (!probe.Exists || !probe.Readable || !probe.IsDecodable)
                {
                    _toastService.ShowError(
                        "Media Import Failed",
                        probe.ErrorMessage ?? $"Could not decode '{Path.GetFileName(fullPath)}'.");
                    continue;
                }

                durationUs = probe.DurationUs;
                width = probe.Width;
                height = probe.Height;
                codecSummary = probe.CodecSummary;

                if (_metadataCache is not null)
                {
                    await _metadataCache.UpsertAsync(new AssetMetadataCacheEntry(
                        PathHash: IAssetMetadataCacheRepository.ComputePathHash(fullPath),
                        FullPath: fullPath,
                        FileSizeBytes: fi.Length,
                        LastWriteUtc: fi.LastWriteTimeUtc,
                        MediaType: classified.Value,
                        DurationUs: durationUs,
                        Width: width,
                        Height: height,
                        CodecSummary: codecSummary,
                        CachedAtUtc: DateTimeOffset.UtcNow), ct);
                }
            }

            // Use Relative path mode if the file already resides inside ProjectDir/Assets/.
            string assetsDir = Path.Combine(_projectDir, "Assets");
            bool isInsideAssets = fullPath.StartsWith(assetsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            AssetPathMode pathMode = isInsideAssets ? AssetPathMode.Relative : AssetPathMode.Absolute;
            string storedPath = isInsideAssets ? Path.GetRelativePath(_projectDir, fullPath) : fullPath;

            MediaAsset asset = new()
            {
                Id = $"asset_{Guid.NewGuid():N}"[..18],
                DisplayName = Path.GetFileName(fullPath),
                Type = classified.Value,
                PathMode = pathMode,
                Path = storedPath,
                DurationUs = durationUs,
                Width = width,
                Height = height,
                FileSizeBytes = fi.Length
            };

            bool setAsPrimaryAudio = asset.Type == MediaAssetType.Audio && string.IsNullOrWhiteSpace(_project.PrimaryAudioAssetId);

            List<IUndoableCommand> cmds = [new ImportAssetCommand(_project, asset, setAsPrimaryAudio)];
            if (setAsPrimaryAudio && durationUs is > 0)
            {
                long newDurationUs = durationUs.Value;
                cmds.Add(new SetWorkAreaCommand(_project, 0, newDurationUs));
                // Auto-extend existing FullTrack visualizers/effects/watermarks to match the imported song length!
                foreach (Track track in _project.Tracks)
                {
                    foreach (Clip existing in track.Clips)
                    {
                        if (existing.TimingBehavior == TimingBehavior.FullTrack && existing.DurationUs != newDurationUs)
                        {
                            cmds.Add(new UpdateClipPropertiesCommand(_project, existing, $"Match Full-Track '{existing.Name}'", c =>
                            {
                                c.StartUs = 0;
                                c.DurationUs = newDurationUs;
                                if (c.Type is TrackType.Visualizer or TrackType.Effect or TrackType.Text or TrackType.Image)
                                {
                                    c.SourceOutUs = newDurationUs;
                                }
                            }));
                        }
                    }
                }
            }

            IUndoableCommand command = cmds.Count == 1
                ? cmds[0]
                : new CompositeCommand($"Import Primary Audio '{asset.DisplayName}'", cmds);

            _commandHistory.Execute(command);
            imported.Add(asset);
            _onProjectMutated();

            if (addToTimeline)
            {
                _onAddAssetToTimeline(asset);
            }

            if (asset.Type == MediaAssetType.Audio)
            {
                await _onAudioAssetUpdated(asset.Id);
            }
        }

        Refresh();
        if (imported.Count > 0)
        {
            _toastService.ShowSuccess(
                imported.Count == 1 ? "Media Imported" : $"{imported.Count} Media Files Imported",
                imported[0].DisplayName);
        }

        return imported;
    }

    [RelayCommand]
    public async Task RelinkFirstMissingAsync()
    {
        AssetRowViewModel? firstMissing = _allRows.FirstOrDefault(r => r.IsMissing);
        if (firstMissing is not null)
        {
            await RelinkAssetAsync(firstMissing);
        }
    }

    [RelayCommand]
    public async Task BatchRelinkFromFolderAsync()
    {
        if (!HasMissingMedia)
        {
            _toastService.ShowInfo("Batch Relink", "All project media assets are already linked.");
            return;
        }

        string? folder = _filePicker.PickFolder("Select Folder Containing Missing Media");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        BatchRelinkPlan plan = await BatchRelinkPlanner.ScanFolderAsync(
            _project,
            _projectDir,
            folder,
            _relinkValidator,
            _probeProvider);

        IUndoableCommand? cmd = BatchRelinkPlanner.BuildUndoableCommand(_project, _projectDir, plan);
        if (cmd is null)
        {
            _toastService.ShowError("Batch Relink", $"No matching media found in '{folder}'.");
            return;
        }

        _commandHistory.Execute(cmd);
        _onProjectMutated();
        Refresh();

        foreach (BatchRelinkMatch m in plan.Matches)
        {
            if (m.Asset.Type == MediaAssetType.Audio)
            {
                await _onAudioAssetUpdated(m.Asset.Id);
            }
        }

        string summary = plan.Unmatched.Count == 0
            ? $"Relinked all {plan.Matches.Count} missing asset(s)."
            : $"Relinked {plan.Matches.Count} asset(s); {plan.Unmatched.Count} still missing.";
        _toastService.ShowSuccess("Batch Relink Complete", summary);
    }

    [RelayCommand]
    public void CollectMediaIntoProject()
    {
        MediaCollectionReport report = MediaCollector.CollectIntoProject(_project, _projectDir, applyImmediately: false);
        if (report.PathUpdateCommand is not null)
        {
            _commandHistory.Execute(report.PathUpdateCommand);
            _onProjectMutated();
            Refresh();
        }

        string detail = $"Copied {report.CopiedCount}, deduplicated {report.DeduplicatedCount}, skipped {report.SkippedCount}, failed {report.FailedCount}.";
        if (report.FailedCount > 0)
        {
            _toastService.ShowError("Collect Media Finished with Errors", detail);
        }
        else
        {
            _toastService.ShowSuccess("Media Collected into Assets/", detail);
        }
    }

    [RelayCommand]
    public async Task RelinkAssetAsync(AssetRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        RelinkMediaDialogViewModel vm = new(_project, row.Asset, _relinkValidator, _probeProvider, _filePicker);
        bool confirmed = await _dialogService.ShowRelinkMediaDialogAsync(vm);
        if (!confirmed || vm.ValidationResult is not { IsValid: true } validated)
        {
            return;
        }

        string candidatePath = Path.GetFullPath(vm.CandidatePath.Trim());
        string assetsDir = Path.Combine(_projectDir, "Assets");
        bool isInsideAssets = candidatePath.StartsWith(assetsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        AssetPathMode pathMode = isInsideAssets ? AssetPathMode.Relative : AssetPathMode.Absolute;
        string storedPath = isInsideAssets ? Path.GetRelativePath(_projectDir, candidatePath) : candidatePath;

        RelinkAssetCommand cmd = new(
            _project,
            row.Asset,
            storedPath,
            pathMode,
            validated.DurationUs,
            validated.Width,
            validated.Height,
            validated.FileSizeBytes,
            clampReferencingClipSourceOut: true);

        _commandHistory.Execute(cmd);
        _onProjectMutated();
        Refresh();

        if (row.Asset.Type == MediaAssetType.Audio)
        {
            await _onAudioAssetUpdated(row.Asset.Id);
        }

        _toastService.ShowSuccess("Media Relinked", row.Asset.DisplayName);
    }

    [RelayCommand]
    public async Task ReplaceProjectAudioAsync()
    {
        const string audioFilter = "Audio Files (*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac)|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac";
        string? picked = _filePicker.PickFile("Replace Project Audio", audioFilter);
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        await ReplaceProjectAudioWithFileAsync(picked);
    }

    public async Task<bool> ReplaceProjectAudioWithFileAsync(string audioFilePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(audioFilePath))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(audioFilePath.Trim());
        if (MediaTypeClassifier.ClassifyExtension(fullPath) != MediaAssetType.Audio)
        {
            _toastService.ShowError("Invalid Audio File", "Select a supported audio file (MP3, WAV, FLAC, OGG, M4A, AAC).");
            return false;
        }

        // Validate & decode BEFORE mutating anything (Spec 1.6 Flow 3 / Review Focus #4).
        MediaProbeResult probe = await _probeProvider.ProbeAsync(fullPath, MediaAssetType.Audio, ct);
        if (!probe.Exists || !probe.Readable || !probe.IsDecodable || probe.DurationUs is not > 0)
        {
            _toastService.ShowError(
                "Replace Audio Failed",
                probe.ErrorMessage ?? "Replacement audio file could not be decoded. Original project audio remains intact.");
            return false;
        }

        FileInfo fi = new(fullPath);
        MediaAsset replacementAsset = new()
        {
            Id = $"asset_audio_{Guid.NewGuid():N}"[..20],
            DisplayName = Path.GetFileName(fullPath),
            Type = MediaAssetType.Audio,
            PathMode = AssetPathMode.Absolute,
            Path = fullPath,
            DurationUs = probe.DurationUs.Value,
            FileSizeBytes = fi.Length
        };

        ReplaceAudioPlan plan = ReplaceProjectAudioPlanner.BuildPlan(_project, replacementAsset, probe.DurationUs.Value);

        ReplaceAudioMode chosenMode = ReplaceAudioMode.AutoAdjustFullTrackAndWorkArea;
        if (plan.DurationChanged || plan.FullTrackAdjustments.Count > 0)
        {
            ReplaceAudioDialogViewModel vm = new(plan);
            bool confirmed = await _dialogService.ShowReplaceAudioDialogAsync(vm);
            if (!confirmed)
            {
                return false;
            }

            chosenMode = vm.SelectedMode;
        }

        ReplaceProjectAudioCommand cmd = new(_project, plan, chosenMode);
        _commandHistory.Execute(cmd);
        _onProjectMutated();
        Refresh();
        await _onAudioAssetUpdated(replacementAsset.Id);

        _toastService.ShowSuccess(
            "Project Audio Replaced",
            $"{replacementAsset.DisplayName} ({TimeUs.Format(plan.NewDurationUs)})");
        return true;
    }

    [RelayCommand]
    public void AddToTimeline(AssetRowViewModel? row)
    {
        if (row is not null)
        {
            _onAddAssetToTimeline(row.Asset);
            Refresh();
        }
    }

    [RelayCommand]
    public void RevealInExplorer(AssetRowViewModel? row)
    {
        if (row is not null)
        {
            _filePicker.RevealInExplorer(row.ResolvedPath);
        }
    }

    [RelayCommand]
    public void RemoveUnusedAsset(AssetRowViewModel? row)
    {
        if (row is null || !row.IsUnused)
        {
            return;
        }

        _project.Assets.Remove(row.Asset);
        _onProjectMutated();
        Refresh();
    }

    private void ApplyFilters()
    {
        string query = SearchQuery.Trim();
        IEnumerable<AssetRowViewModel> items = _allRows;

        if (ActiveFilter != AssetFilterCategory.All)
        {
            MediaAssetType targetType = ActiveFilter switch
            {
                AssetFilterCategory.Audio => MediaAssetType.Audio,
                AssetFilterCategory.Image => MediaAssetType.Image,
                AssetFilterCategory.Gif => MediaAssetType.Gif,
                AssetFilterCategory.Video => MediaAssetType.Video,
                _ => MediaAssetType.Audio
            };
            items = items.Where(r => r.Type == targetType);
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            items = items.Where(r =>
                r.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.ResolvedPath.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        FilteredAssets.Clear();
        foreach (AssetRowViewModel row in items)
        {
            FilteredAssets.Add(row);
        }
    }
}
