using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Common;
using WaveStudio.Core.Export;
using WaveStudio.Core.Models;
using WaveStudio.Engine.Interop;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.ViewModels.Dialogs;

public enum ExportDialogPhase
{
    Configure,
    Running,
    Completed,
    HardwareFallbackPrompt,
    Failed
}

public sealed partial class ExportDialogViewModel : ObservableObject, IDisposable
{
    private readonly Project _project;
    private readonly string _projectDirectory;
    private readonly IEngineBridge? _engineBridge;
    private readonly IFilePickerService? _filePicker;
    private readonly Func<Task>? _relinkMissingAction;
    private readonly Action<CanvasPreset>? _switchCanvasPresetAction;
    private readonly long? _availableDiskBytesOverride;

    private ExportJobSafeHandle? _activeJob;
    private CancellationTokenSource? _pollCts;
    private string? _preservedTempAudioPath;

    public ExportDialogViewModel(
        Project project,
        string projectDirectory,
        IEngineBridge? engineBridge = null,
        IFilePickerService? filePicker = null,
        Func<Task>? relinkMissingAction = null,
        bool isFfmpegValid = false,
        IReadOnlyList<EncoderProbeItemDto>? probedEncoders = null,
        long? availableDiskBytesOverride = null,
        Action<CanvasPreset>? switchCanvasPresetAction = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _projectDirectory = projectDirectory ?? string.Empty;
        _engineBridge = engineBridge;
        _filePicker = filePicker;
        _relinkMissingAction = relinkMissingAction;
        _switchCanvasPresetAction = switchCanvasPresetAction;
        _availableDiskBytesOverride = availableDiskBytesOverride;

        _isFfmpegValid = isFfmpegValid;
        ProbedEncoders = probedEncoders ?? [];
        _fps = project.Canvas.Fps is 30 or 60 ? project.Canvas.Fps : 60;

        string safeName = string.IsNullOrWhiteSpace(project.Name) ? "export" : project.Name.Trim();
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            safeName = safeName.Replace(c, '_');
        }

        string defaultDir = Directory.Exists(projectDirectory)
            ? projectDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        _outputPath = Path.Combine(defaultDir, $"{safeName}.mp4");

        RefreshPreflight();
    }

    public IReadOnlyList<ExportResolutionTier> ResolutionTiers { get; } = [ExportResolutionTier.Hd720p, ExportResolutionTier.FullHd1080p, ExportResolutionTier.Uhd4k2160p];
    public IReadOnlyList<string> AvailableContainers { get; } = ["MP4", "MOV", "WebM"];
    public IReadOnlyList<PlatformExportPreset> PlatformPresets => PlatformExportPresets.All;
    public IReadOnlyList<int> AvailableFps { get; } = [30, 60];
    public IReadOnlyList<ExportQualityMode> QualityModes { get; } =
    [
        ExportQualityMode.Standard,
        ExportQualityMode.High,
        ExportQualityMode.CustomCrf,
        ExportQualityMode.CustomBitrate
    ];
    public IReadOnlyList<int> AudioBitrates { get; } = [192, 320];
    public IReadOnlyList<ExportRangeMode> RangeModes { get; } = [ExportRangeMode.EntireProject, ExportRangeMode.WorkArea];
    public IReadOnlyList<ExportEncoderChoice> EncoderChoices { get; } =
    [
        ExportEncoderChoice.Auto,
        ExportEncoderChoice.Nvenc,
        ExportEncoderChoice.Qsv,
        ExportEncoderChoice.Amf,
        ExportEncoderChoice.Libx264,
        ExportEncoderChoice.H264MfHw,
        ExportEncoderChoice.H264MfSw,
        ExportEncoderChoice.Libopenh264,
        ExportEncoderChoice.HevcNvenc,
        ExportEncoderChoice.HevcQsv,
        ExportEncoderChoice.HevcAmf,
        ExportEncoderChoice.Libx265
    ];

    public IReadOnlyList<EncoderProbeItemDto> ProbedEncoders { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfigurePhase))]
    [NotifyPropertyChangedFor(nameof(IsRunningPhase))]
    [NotifyPropertyChangedFor(nameof(IsCompletedPhase))]
    [NotifyPropertyChangedFor(nameof(IsHardwareFallbackPhase))]
    [NotifyPropertyChangedFor(nameof(IsFailedPhase))]
    private ExportDialogPhase _phase = ExportDialogPhase.Configure;

    [ObservableProperty] private ExportResolutionTier _resolutionTier = ExportResolutionTier.FullHd1080p;
    [ObservableProperty] private PlatformExportPreset? _selectedPlatformPreset;

    partial void OnSelectedPlatformPresetChanged(PlatformExportPreset? value)
    {
        if (value is null)
        {
            return;
        }

        ResolutionTier = value.ResolutionTier;
        Fps = value.Fps;
        QualityMode = value.QualityMode;
        AudioBitrateKbps = value.AudioBitrateKbps;
        SelectedEncoder = value.VideoCodec == ExportVideoCodec.H265
            ? SelectBestHevcEncoder()
            : ExportEncoderChoice.Auto;
    }
    [ObservableProperty] private int _fps = 60;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomCrf))]
    [NotifyPropertyChangedFor(nameof(IsCustomBitrate))]
    private ExportQualityMode _qualityMode = ExportQualityMode.Standard;

    [ObservableProperty] private int _customCrf = 20;
    [ObservableProperty] private int _customBitrateKbps = 8000;
    [ObservableProperty] private int _audioBitrateKbps = 192;
    [ObservableProperty] private ExportRangeMode _rangeMode = ExportRangeMode.EntireProject;
    [ObservableProperty] private ExportEncoderChoice _selectedEncoder = ExportEncoderChoice.Auto;
    [ObservableProperty] private string _selectedContainer = "MP4";
    [ObservableProperty] private string _outputPath = string.Empty;
    [ObservableProperty] private bool _isFfmpegValid;

    // --- Live Preflight & Summary ---
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartExportCommand))]
    private bool _canStartExport;

    [ObservableProperty] private IReadOnlyList<AppError> _preflightErrors = [];
    [ObservableProperty] private bool _hasMissingActiveMedia;
    [ObservableProperty] private string _outputDimensionsDisplay = "1920 x 1080";
    [ObservableProperty] private string _rangeDurationDisplay = "00:30.000";
    [ObservableProperty] private string _estimatedFileSizeDisplay = "~0 MB (est.)";
    [ObservableProperty] private string _encoderBadgeText = "Auto (Hardware Preferred)";
    [ObservableProperty] private bool _hasAspectMismatch;
    [ObservableProperty] private string _aspectMismatchMessage = string.Empty;

    [RelayCommand]
    private void SwitchCanvasToPreset()
    {
        if (SelectedPlatformPreset is null) return;
        if (_switchCanvasPresetAction is not null)
        {
            _switchCanvasPresetAction(SelectedPlatformPreset.RecommendedAspect);
        }
        else
        {
            _project.SwitchCanvasPreset(SelectedPlatformPreset.RecommendedAspect);
        }

        RefreshPreflight();
    }

    // --- Live Progress ---
    [ObservableProperty] private double _renderProgressPercent;
    [ObservableProperty] private double _encodeProgressPercent;
    [ObservableProperty] private string _etaDisplay = "Calculating...";
    [ObservableProperty] private string _activeStageLabel = "Preparing export...";
    [ObservableProperty] private string _activeBackendBadge = "DX12 / H.264";
    [ObservableProperty] private string? _errorMessage;

    public string ThumbnailPath => string.IsNullOrWhiteSpace(_projectDirectory)
        ? string.Empty
        : Path.Combine(_projectDirectory, "Thumbnails", "project.png");
    public bool HasThumbnail => !string.IsNullOrWhiteSpace(ThumbnailPath) && File.Exists(ThumbnailPath);

    public bool IsConfigurePhase => Phase == ExportDialogPhase.Configure;
    public bool IsRunningPhase => Phase == ExportDialogPhase.Running;
    public bool IsCompletedPhase => Phase == ExportDialogPhase.Completed;
    public bool IsHardwareFallbackPhase => Phase == ExportDialogPhase.HardwareFallbackPrompt;
    public bool IsFailedPhase => Phase == ExportDialogPhase.Failed;
    public bool IsCustomCrf => QualityMode == ExportQualityMode.CustomCrf;
    public bool IsCustomBitrate => QualityMode == ExportQualityMode.CustomBitrate;
    private bool IsHevcSelected => SelectedEncoder is ExportEncoderChoice.HevcNvenc or ExportEncoderChoice.HevcQsv or ExportEncoderChoice.HevcAmf or ExportEncoderChoice.Libx265;

    public string CodecSummaryDisplay => SelectedContainer switch
    {
        "WebM" => $"WebM (VP9 + Opus {AudioBitrateKbps} kbps)",
        "MOV" => $"MOV ({(IsHevcSelected ? "H.265/HEVC" : "H.264")} + AAC {AudioBitrateKbps} kbps)",
        _ => $"MP4 ({(IsHevcSelected ? "H.265/HEVC" : "H.264")} + AAC {AudioBitrateKbps} kbps)"
    };

    public string EncodingStageBarLabel => $"Encoding {CodecSummaryDisplay}";

    public string CpuFallbackPromptText => IsHevcSelected
        ? "WaveStudio will NOT silently downgrade your export settings. You can retry with CPU libx265 preserving identical resolution, FPS, and quality."
        : "WaveStudio will NOT silently downgrade your export settings. You can retry with CPU libx264 preserving identical resolution, FPS, and quality.";

    public event EventHandler<bool>? RequestClose;

    partial void OnResolutionTierChanged(ExportResolutionTier value) => RefreshPreflight();
    partial void OnFpsChanged(int value) => RefreshPreflight();
    partial void OnQualityModeChanged(ExportQualityMode value) => RefreshPreflight();
    partial void OnCustomCrfChanged(int value) => RefreshPreflight();
    partial void OnCustomBitrateKbpsChanged(int value) => RefreshPreflight();
    partial void OnAudioBitrateKbpsChanged(int value)
    {
        OnPropertyChanged(nameof(CodecSummaryDisplay));
        OnPropertyChanged(nameof(EncodingStageBarLabel));
        RefreshPreflight();
    }
    partial void OnRangeModeChanged(ExportRangeMode value) => RefreshPreflight();
    partial void OnSelectedEncoderChanged(ExportEncoderChoice value)
    {
        OnPropertyChanged(nameof(CodecSummaryDisplay));
        OnPropertyChanged(nameof(EncodingStageBarLabel));
        OnPropertyChanged(nameof(CpuFallbackPromptText));
        RefreshPreflight();
    }
    partial void OnSelectedContainerChanged(string value)
    {
        string ext = value switch
        {
            "MOV" => ".mov",
            "WebM" => ".webm",
            _ => ".mp4"
        };
        if (!string.IsNullOrWhiteSpace(OutputPath))
        {
            OutputPath = Path.ChangeExtension(OutputPath, ext);
        }
        OnPropertyChanged(nameof(CodecSummaryDisplay));
        OnPropertyChanged(nameof(EncodingStageBarLabel));
        RefreshPreflight();
    }
    partial void OnOutputPathChanged(string value) => RefreshPreflight();

    public ExportSettings BuildSettings(ExportEncoderChoice? encoderOverride = null, string? reuseAudioPath = null) =>
        new(
            ResolutionTier: ResolutionTier,
            Fps: Fps,
            QualityMode: QualityMode,
            CustomCrf: CustomCrf,
            CustomBitrateKbps: CustomBitrateKbps,
            AudioBitrateKbps: AudioBitrateKbps,
            RangeMode: RangeMode,
            Encoder: encoderOverride ?? SelectedEncoder,
            OutputPath: OutputPath.Trim(),
            PreserveTempAudioOnHwError: true,
            ReuseTempAudioPath: reuseAudioPath);

    public void RefreshPreflight()
    {
        ExportSettings settings = BuildSettings();
        (int w, int h) = ExportResolutionCalculator.GetOutputDimensions(_project.Canvas.AspectPreset, ResolutionTier);
        OutputDimensionsDisplay = $"{w} x {h} ({FormatAspect(_project.Canvas.AspectPreset)})";

        HasAspectMismatch = SelectedPlatformPreset is not null &&
                            SelectedPlatformPreset.RecommendedAspect != _project.Canvas.AspectPreset;
        AspectMismatchMessage = HasAspectMismatch && SelectedPlatformPreset is not null
            ? $"Preset expects {FormatAspect(SelectedPlatformPreset.RecommendedAspect)}, but project canvas is {FormatAspect(_project.Canvas.AspectPreset)}."
            : string.Empty;

        (long startUs, long endUs) = ExportResolutionCalculator.ResolveExportRange(_project, RangeMode);
        RangeDurationDisplay = TimeUs.Format(Math.Max(0, endUs - startUs));

        bool encoderAvailable = IsEncoderChoiceAvailable(SelectedEncoder);
        EncoderBadgeText = SelectedEncoder switch
        {
            ExportEncoderChoice.Auto => encoderAvailable ? "Auto (Hardware Preferred)" : "Auto (No encoder available)",
            ExportEncoderChoice.Nvenc => "GPU: NVIDIA NVENC",
            ExportEncoderChoice.Qsv => "GPU: Intel Quick Sync",
            ExportEncoderChoice.Amf => "GPU: AMD AMF",
            ExportEncoderChoice.H264MfHw => "GPU: Media Foundation HW",
            ExportEncoderChoice.Libx264 => "CPU: libx264",
            ExportEncoderChoice.H264MfSw => "CPU: Media Foundation SW",
            ExportEncoderChoice.Libopenh264 => "CPU: OpenH264",
            ExportEncoderChoice.HevcNvenc => "GPU: NVIDIA HEVC (H.265)",
            ExportEncoderChoice.HevcQsv => "GPU: Intel QSV HEVC (H.265)",
            ExportEncoderChoice.HevcAmf => "GPU: AMD AMF HEVC (H.265)",
            ExportEncoderChoice.Libx265 => "CPU: libx265 (H.265/HEVC)",
            _ => SelectedEncoder.ToString()
        };

        ExportPreflightResult result = ExportPreflightValidator.Validate(
            _project,
            _projectDirectory,
            settings,
            IsFfmpegValid,
            encoderAvailable,
            _availableDiskBytesOverride);

        PreflightErrors = result.Errors;
        HasMissingActiveMedia = result.MissingActiveAssets.Count > 0;
        EstimatedFileSizeDisplay = ExportFileSizeEstimator.FormatEstimate(result.EstimatedBytes);
        CanStartExport = result.CanExport;
        StartExportCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void BrowseOutputPath()
    {
        if (_filePicker is null) return;
        string filter = SelectedContainer switch
        {
            "MOV" => "QuickTime Movie (*.mov)|*.mov|MP4 Video (*.mp4)|*.mp4|WebM Video (*.webm)|*.webm",
            "WebM" => "WebM Video (*.webm)|*.webm|MP4 Video (*.mp4)|*.mp4|QuickTime Movie (*.mov)|*.mov",
            _ => "MP4 Video (*.mp4)|*.mp4|QuickTime Movie (*.mov)|*.mov|WebM Video (*.webm)|*.webm"
        };
        string? picked = _filePicker.PickSaveFile(
            $"Export {SelectedContainer} Video",
            filter,
            Path.GetFileName(OutputPath),
            Path.GetDirectoryName(OutputPath));

        if (!string.IsNullOrWhiteSpace(picked))
        {
            OutputPath = picked;
        }
    }

    [RelayCommand]
    public async Task RelinkMissingMediaAsync()
    {
        if (_relinkMissingAction is not null)
        {
            await _relinkMissingAction();
            RefreshPreflight();
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartExport))]
    public async Task StartExportAsync()
    {
        await StartExportCoreAsync(SelectedEncoder, reuseAudioPath: null);
    }

    [RelayCommand]
    public async Task RetryWithCpuFallbackAsync()
    {
        // Spec 1.6 Flow 5: Explicit user-approved CPU retry preserving IDENTICAL resolution, FPS, codec family, and quality!
        ExportEncoderChoice cpuFallback = IsHevcSelected ? ExportEncoderChoice.Libx265 : ExportEncoderChoice.Libx264;
        SelectedEncoder = cpuFallback;
        await StartExportCoreAsync(cpuFallback, _preservedTempAudioPath);
    }

    private async Task StartExportCoreAsync(ExportEncoderChoice encoder, string? reuseAudioPath)
    {
        DisposeActiveJob();

        if (_engineBridge is null || !_engineBridge.IsInitialized)
        {
            ErrorMessage = "Native engine is not initialized.";
            Phase = ExportDialogPhase.Failed;
            return;
        }

        ExportSettings settings = BuildSettings(encoder, reuseAudioPath);
        (int outWidth, int outHeight) = ExportResolutionCalculator.GetOutputDimensions(_project.Canvas.AspectPreset, settings.ResolutionTier);
        var ffiPayload = new
        {
            width = outWidth,
            height = outHeight,
            fps = settings.Fps,
            rangeMode = settings.RangeMode.ToString(),
            qualityMode = settings.QualityMode.ToString(),
            customCrf = settings.CustomCrf,
            customBitrateKbps = settings.CustomBitrateKbps,
            audioBitrateKbps = settings.AudioBitrateKbps,
            encoder = settings.Encoder.ToString(),
            outputPath = settings.OutputPath,
            reuseTempM4aPath = settings.ReuseTempAudioPath
        };
        string configJson = JsonSerializer.Serialize(ffiPayload, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() }
        });

        WsStatus startStatus;
        ExportJobSafeHandle job;
        try
        {
            startStatus = _engineBridge.StartExport(configJson, out job);
        }
        catch (EntryPointNotFoundException)
        {
            ErrorMessage = "Export FFI entry point unavailable in loaded wavestudio_engine.dll.";
            Phase = ExportDialogPhase.Failed;
            return;
        }

        if (startStatus != WsStatus.Ok || job is null)
        {
            job?.Dispose();
            string detail = _engineBridge.GetLastError();
            HandleExportFailure(startStatus, string.IsNullOrWhiteSpace(detail) ? $"Export start failed ({startStatus})." : detail, encoder);
            return;
        }

        _activeJob = job;
        RenderProgressPercent = 0;
        EncodeProgressPercent = 0;
        EtaDisplay = "Calculating...";
        ActiveStageLabel = "Starting export...";
        ErrorMessage = null;
        Phase = ExportDialogPhase.Running;

        _pollCts = new CancellationTokenSource();
        await RunProgressPollLoopAsync(_pollCts.Token);
    }

    public bool PollProgressOnce()
    {
        if (_activeJob is null || _engineBridge is null)
        {
            return false;
        }

        WsStatus status = _engineBridge.PollExportProgress(_activeJob, out WsExportProgress p);
        if (status != WsStatus.Ok)
        {
            HandleExportFailure(status, _engineBridge.GetLastError(), SelectedEncoder);
            return false;
        }

        RenderProgressPercent = p.TotalFrames > 0
            ? Math.Clamp((p.FramesRendered / (double)p.TotalFrames) * 100.0, 0.0, 100.0)
            : 0.0;

        EncodeProgressPercent = p.TotalDurationUs > 0
            ? Math.Clamp((p.EncodedTimeUs / (double)p.TotalDurationUs) * 100.0, 0.0, 100.0)
            : 0.0;

        EtaDisplay = p.EtaMs >= 0 ? TimeSpan.FromMilliseconds(p.EtaMs).ToString(@"mm\:ss") : "Calculating...";
        ActiveBackendBadge = $"{(WsBackendKind)p.RenderBackend} / {(WsEncoderKind)p.EncoderUsed}";

        WsExportState state = (WsExportState)p.State;
        ActiveStageLabel = state switch
        {
            WsExportState.Prep => "Preparing export...",
            WsExportState.AudioMix => "Pass 1: Mixing audio track to AAC...",
            WsExportState.Rendering => $"Pass 2: Rendering & encoding ({p.FramesRendered}/{p.TotalFrames} frames)...",
            WsExportState.Finalizing => "Finalizing MP4 container...",
            WsExportState.Done => "Export complete",
            WsExportState.Cancelled => "Export cancelled",
            WsExportState.Failed => "Export failed",
            _ => "Exporting..."
        };

        if (state == WsExportState.Done)
        {
            RenderProgressPercent = 100;
            EncodeProgressPercent = 100;
            Phase = ExportDialogPhase.Completed;
            DisposeActiveJob();
            return false;
        }

        if (state == WsExportState.Cancelled)
        {
            Phase = ExportDialogPhase.Configure;
            DisposeActiveJob();
            return false;
        }

        if (state == WsExportState.Failed)
        {
            _engineBridge.GetExportError(_activeJob, out string errJson);
            string message = ParseErrorAndPreservedAudio(errJson, out string? preservedM4a);
            _preservedTempAudioPath = preservedM4a;
            HandleExportFailure((WsStatus)p.ErrorCode, message, SelectedEncoder);
            DisposeActiveJob();
            return false;
        }

        return true;
    }

    [RelayCommand]
    public void CancelExport()
    {
        if (_activeJob is not null && _engineBridge is not null)
        {
            _engineBridge.CancelExport(_activeJob);
        }

        _pollCts?.Cancel();
        DisposeActiveJob();
        Phase = ExportDialogPhase.Configure;
    }

    [RelayCommand]
    private void RevealOutputFile()
    {
        _filePicker?.RevealInExplorer(OutputPath);
    }

    [RelayCommand]
    private void Close()
    {
        if (IsRunningPhase)
        {
            CancelExport();
        }

        RequestClose?.Invoke(this, Phase == ExportDialogPhase.Completed);
    }

    private async Task RunProgressPollLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && PollProgressOnce())
            {
                await Task.Delay(100, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on cancel.
        }
    }

    private void HandleExportFailure(WsStatus status, string message, ExportEncoderChoice encoderAttempted)
    {
        ErrorMessage = string.IsNullOrWhiteSpace(message) ? $"Export failed ({status})." : message;
        bool isHardwareFailure = status is WsStatus.EncoderFailed or WsStatus.EncoderUnavailable &&
                                 encoderAttempted is ExportEncoderChoice.Auto
                                     or ExportEncoderChoice.Nvenc or ExportEncoderChoice.Qsv or ExportEncoderChoice.Amf or ExportEncoderChoice.H264MfHw
                                     or ExportEncoderChoice.HevcNvenc or ExportEncoderChoice.HevcQsv or ExportEncoderChoice.HevcAmf;

        Phase = isHardwareFailure
            ? ExportDialogPhase.HardwareFallbackPrompt
            : ExportDialogPhase.Failed;
    }

    private ExportEncoderChoice SelectBestHevcEncoder()
    {
        foreach (ExportEncoderChoice candidate in new[]
                 {
                     ExportEncoderChoice.HevcNvenc,
                     ExportEncoderChoice.HevcQsv,
                     ExportEncoderChoice.HevcAmf,
                     ExportEncoderChoice.Libx265
                 })
        {
            if (IsEncoderChoiceAvailable(candidate))
            {
                return candidate;
            }
        }

        return ExportEncoderChoice.Libx265;
    }

    private bool IsEncoderChoiceAvailable(ExportEncoderChoice choice)
    {
        if (ProbedEncoders.Count == 0)
        {
            return IsFfmpegValid;
        }

        if (choice == ExportEncoderChoice.Auto)
        {
            return ProbedEncoders.Any(e => e.Available && !e.Name.StartsWith("hevc", StringComparison.OrdinalIgnoreCase) && !e.Name.Equals("libx265", StringComparison.OrdinalIgnoreCase));
        }

        string? name = choice switch
        {
            ExportEncoderChoice.Nvenc => "h264_nvenc",
            ExportEncoderChoice.Qsv => "h264_qsv",
            ExportEncoderChoice.Amf => "h264_amf",
            ExportEncoderChoice.Libx264 => "libx264",
            ExportEncoderChoice.H264MfHw => "h264_mf",
            ExportEncoderChoice.H264MfSw => "h264_mf",
            ExportEncoderChoice.Libopenh264 => "libopenh264",
            ExportEncoderChoice.HevcNvenc => "hevc_nvenc",
            ExportEncoderChoice.HevcQsv => "hevc_qsv",
            ExportEncoderChoice.HevcAmf => "hevc_amf",
            ExportEncoderChoice.Libx265 => "libx265",
            _ => null
        };

        if (name is null) return false;
        if (choice == ExportEncoderChoice.H264MfHw)
        {
            return ProbedEncoders.Any(e => e.Available && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && e.IsHardware);
        }

        if (choice == ExportEncoderChoice.H264MfSw)
        {
            return ProbedEncoders.Any(e => e.Available && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && !e.IsHardware);
        }

        bool hasEntry = ProbedEncoders.Any(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return hasEntry
            ? ProbedEncoders.Any(e => e.Available && e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            : IsFfmpegValid;
    }

    private static string ParseErrorAndPreservedAudio(string errJson, out string? preservedM4a)
    {
        preservedM4a = null;
        if (string.IsNullOrWhiteSpace(errJson))
        {
            return "Export encoder failed.";
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(errJson);
            if (doc.RootElement.TryGetProperty("preservedTempM4aPath", out JsonElement m4aEl) && m4aEl.ValueKind == JsonValueKind.String)
            {
                preservedM4a = m4aEl.GetString();
            }
            else if (doc.RootElement.TryGetProperty("preservedTempAudioPath", out JsonElement legacyEl) && legacyEl.ValueKind == JsonValueKind.String)
            {
                preservedM4a = legacyEl.GetString();
            }

            if (doc.RootElement.TryGetProperty("message", out JsonElement msgEl) && msgEl.ValueKind == JsonValueKind.String)
            {
                return msgEl.GetString() ?? errJson;
            }
        }
        catch (JsonException)
        {
            // Plain text fallback.
        }

        return errJson;
    }

    private static string FormatAspect(CanvasPreset preset) => preset switch
    {
        CanvasPreset.Landscape16x9 => "16:9",
        CanvasPreset.Portrait9x16 => "9:16",
        CanvasPreset.Square1x1 => "1:1",
        _ => preset.ToString()
    };

    private void DisposeActiveJob()
    {
        _pollCts?.Cancel();
        _pollCts?.Dispose();
        _pollCts = null;

        _activeJob?.Dispose();
        _activeJob = null;
    }

    public void Dispose()
    {
        DisposeActiveJob();
    }
}
