using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.Core.Abstractions;

public enum AppTheme
{
    Dark,
    Light
}

public enum PreviewQualityPreset
{
    Full,
    Half,
    Quarter
}

public enum RecoveryStatus
{
    Clean,
    StaleLockOnly,
    AutosaveAvailable,
    ProjectCorrupted
}

public sealed record ProjectIndexEntry(
    string ProjectId,
    string Name,
    string FolderPath,
    string ProjectJsonPath,
    string? ThumbnailPath,
    CanvasPreset AspectPreset,
    int Fps,
    long DurationUs,
    bool HasMissingMedia,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? LastOpenedAtUtc);

public sealed record TemplateEntry(
    string TemplateId,
    string Name,
    string? Description,
    bool IsBuiltIn,
    string FolderPath,
    string? ThumbnailPath,
    CanvasPreset AspectPreset,
    int Fps,
    DateTimeOffset CreatedAtUtc);

public sealed record WorkspaceLayoutState(
    string LayoutId = "default",
    double LeftPanelWidth = 280,
    double RightPanelWidth = 320,
    double TimelineHeight = 280,
    bool LeftPanelCollapsed = false,
    bool RightPanelCollapsed = false,
    bool TimelineCollapsed = false,
    string LeftActiveTab = "Assets",
    double? WindowWidth = null,
    double? WindowHeight = null,
    double? WindowLeft = null,
    double? WindowTop = null,
    bool IsMaximized = false,
    DateTimeOffset UpdatedAtUtc = default,
    bool IsKeyframeTimelineExpanded = false,
    double KeyframeTimelineHeight = 200.0)
{
    public static WorkspaceLayoutState CreateDefault(string layoutId = "default") =>
        new(
            LayoutId: layoutId,
            LeftPanelWidth: 280,
            RightPanelWidth: 320,
            TimelineHeight: 280,
            LeftPanelCollapsed: false,
            RightPanelCollapsed: false,
            TimelineCollapsed: false,
            LeftActiveTab: "Assets",
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            IsKeyframeTimelineExpanded: false,
            KeyframeTimelineHeight: 200.0);
}

public sealed record AppPreferences(
    AppTheme Theme = AppTheme.Dark,
    string? FfmpegPath = null,
    string? FfprobePath = null,
    string RenderAdapterPreference = "Auto",
    bool AutoCpuEncoderFallback = false,
    int AutosaveIntervalSeconds = 30,
    PreviewQualityPreset PreviewQualityDefault = PreviewQualityPreset.Half,
    ulong PcmLruBytes = 128UL * 1024 * 1024,
    ulong SpectrumLruBytes = 64UL * 1024 * 1024,
    ulong DiskCacheCapBytes = 8UL * 1024 * 1024 * 1024,
    uint CheckpointIntervalSeconds = 30,
    string? ShortcutOverridesJson = null,
    string? DefaultProjectsRoot = null)
{
    public static AppPreferences Default { get; } = new();
}

public sealed record LockFileInfo(
    int ProcessId,
    DateTimeOffset StartedAtUtc,
    string AppVersion);

public sealed record BackupEntry(
    string FilePath,
    string FileName,
    DateTimeOffset CreatedAtUtc,
    long FileSizeBytes);

public sealed record RecoveryState(
    RecoveryStatus Status,
    string ProjectDirectory,
    bool HasStaleLock,
    LockFileInfo? LockInfo,
    bool HasAutosave,
    string? AutosavePath,
    DateTimeOffset? AutosaveUpdatedAtUtc,
    DateTimeOffset? ProjectSavedAtUtc,
    IReadOnlyList<BackupEntry> AvailableBackups,
    AppError? ProjectError = null);

public sealed record ProjectOpenResult(
    Project Project,
    string ProjectDirectory,
    string ProjectJsonPath,
    bool WasMigrated,
    int SourceSchemaVersion,
    string? PreMigrationBackupPath);
