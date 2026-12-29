using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WaveStudio.App.Controls;

public sealed record EncoderAvailabilityBadge(
    string Name,
    bool IsAvailable,
    string Details);

public partial class HardwareInfoPopupContent : UserControl
{
    public static readonly DependencyProperty ActiveBackendLabelProperty = DependencyProperty.Register(
        nameof(ActiveBackendLabel), typeof(string), typeof(HardwareInfoPopupContent), new PropertyMetadata("DX12 GPU"));

    public static readonly DependencyProperty IsGpuBackendProperty = DependencyProperty.Register(
        nameof(IsGpuBackend), typeof(bool), typeof(HardwareInfoPopupContent), new PropertyMetadata(true, OnStatusChanged));

    public static readonly DependencyProperty AdapterNameProperty = DependencyProperty.Register(
        nameof(AdapterName), typeof(string), typeof(HardwareInfoPopupContent), new PropertyMetadata("Auto-Detect Adapter"));

    public static readonly DependencyProperty AdapterDetailsProperty = DependencyProperty.Register(
        nameof(AdapterDetails), typeof(string), typeof(HardwareInfoPopupContent), new PropertyMetadata("VRAM: Pending probe"));

    public static readonly DependencyProperty SelectedAdapterPreferenceProperty = DependencyProperty.Register(
        nameof(SelectedAdapterPreference), typeof(string), typeof(HardwareInfoPopupContent),
        new FrameworkPropertyMetadata("Auto", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty FfmpegVersionLabelProperty = DependencyProperty.Register(
        nameof(FfmpegVersionLabel), typeof(string), typeof(HardwareInfoPopupContent), new PropertyMetadata("Not Configured"));

    public static readonly DependencyProperty IsFfmpegAvailableProperty = DependencyProperty.Register(
        nameof(IsFfmpegAvailable), typeof(bool), typeof(HardwareInfoPopupContent), new PropertyMetadata(false, OnStatusChanged));

    public static readonly DependencyProperty FfmpegPathLabelProperty = DependencyProperty.Register(
        nameof(FfmpegPathLabel), typeof(string), typeof(HardwareInfoPopupContent),
        new PropertyMetadata("Set custom path in Settings or WAVESTUDIO_FFMPEG_DIR."));

    public static readonly DependencyProperty EncoderBadgesProperty = DependencyProperty.Register(
        nameof(EncoderBadges), typeof(IReadOnlyList<EncoderAvailabilityBadge>), typeof(HardwareInfoPopupContent),
        new PropertyMetadata(CreateDefaultBadges()));

    public static readonly DependencyProperty OpenSettingsCommandProperty = DependencyProperty.Register(
        nameof(OpenSettingsCommand), typeof(ICommand), typeof(HardwareInfoPopupContent), new PropertyMetadata(null));

    public static readonly DependencyProperty StatusDotBrushProperty = DependencyProperty.Register(
        nameof(StatusDotBrush), typeof(Brush), typeof(HardwareInfoPopupContent), new PropertyMetadata(null));

    public static readonly DependencyProperty FfmpegStatusBrushProperty = DependencyProperty.Register(
        nameof(FfmpegStatusBrush), typeof(Brush), typeof(HardwareInfoPopupContent), new PropertyMetadata(null));

    public HardwareInfoPopupContent()
    {
        InitializeComponent();
        UpdateStatusBrushes();
    }

    public IReadOnlyList<string> AdapterPreferenceOptions { get; } =
    [
        "Auto",
        "DiscreteGpu",
        "IntegratedGpu",
        "SoftwareWarp"
    ];

    public string ActiveBackendLabel
    {
        get => (string)GetValue(ActiveBackendLabelProperty);
        set => SetValue(ActiveBackendLabelProperty, value);
    }

    public bool IsGpuBackend
    {
        get => (bool)GetValue(IsGpuBackendProperty);
        set => SetValue(IsGpuBackendProperty, value);
    }

    public string AdapterName
    {
        get => (string)GetValue(AdapterNameProperty);
        set => SetValue(AdapterNameProperty, value);
    }

    public string AdapterDetails
    {
        get => (string)GetValue(AdapterDetailsProperty);
        set => SetValue(AdapterDetailsProperty, value);
    }

    public string SelectedAdapterPreference
    {
        get => (string)GetValue(SelectedAdapterPreferenceProperty);
        set => SetValue(SelectedAdapterPreferenceProperty, value);
    }

    public string FfmpegVersionLabel
    {
        get => (string)GetValue(FfmpegVersionLabelProperty);
        set => SetValue(FfmpegVersionLabelProperty, value);
    }

    public bool IsFfmpegAvailable
    {
        get => (bool)GetValue(IsFfmpegAvailableProperty);
        set => SetValue(IsFfmpegAvailableProperty, value);
    }

    public string FfmpegPathLabel
    {
        get => (string)GetValue(FfmpegPathLabelProperty);
        set => SetValue(FfmpegPathLabelProperty, value);
    }

    public IReadOnlyList<EncoderAvailabilityBadge> EncoderBadges
    {
        get => (IReadOnlyList<EncoderAvailabilityBadge>)GetValue(EncoderBadgesProperty);
        set => SetValue(EncoderBadgesProperty, value);
    }

    public ICommand? OpenSettingsCommand
    {
        get => (ICommand?)GetValue(OpenSettingsCommandProperty);
        set => SetValue(OpenSettingsCommandProperty, value);
    }

    public Brush? StatusDotBrush
    {
        get => (Brush?)GetValue(StatusDotBrushProperty);
        private set => SetValue(StatusDotBrushProperty, value);
    }

    public Brush? FfmpegStatusBrush
    {
        get => (Brush?)GetValue(FfmpegStatusBrushProperty);
        private set => SetValue(FfmpegStatusBrushProperty, value);
    }

    private static void OnStatusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HardwareInfoPopupContent popup)
        {
            popup.UpdateStatusBrushes();
        }
    }

    private void UpdateStatusBrushes()
    {
        SetResourceReference(StatusDotBrushProperty, IsGpuBackend ? "Status.Success" : "Status.Warning");
        SetResourceReference(FfmpegStatusBrushProperty, IsFfmpegAvailable ? "Status.Success" : "Status.Warning");
    }

    private static IReadOnlyList<EncoderAvailabilityBadge> CreateDefaultBadges() =>
    [
        new("NVENC", false, "NVIDIA hardware H.264 encoder (not probed yet)"),
        new("QSV", false, "Intel Quick Sync H.264 encoder (not probed yet)"),
        new("AMF", false, "AMD AMF H.264 encoder (not probed yet)"),
        new("libx264", false, "CPU software H.264 encoder (not probed yet)"),
        new("h264_mf", false, "Windows Media Foundation H.264 (not probed yet)"),
        new("libopenh264", false, "OpenH264 CPU fallback (not probed yet)")
    ];
}
