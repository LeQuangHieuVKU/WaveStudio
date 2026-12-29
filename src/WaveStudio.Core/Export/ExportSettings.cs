namespace WaveStudio.Core.Export;

public enum ExportResolutionTier
{
    Hd720p,
    FullHd1080p,
    Uhd4k2160p
}

public enum ExportVideoCodec
{
    H264,
    H265
}

public enum ExportQualityMode
{
    Standard,
    High,
    CustomCrf,
    CustomBitrate
}

public enum ExportRangeMode
{
    EntireProject,
    WorkArea
}

public enum ExportEncoderChoice
{
    Auto,
    Nvenc,
    Qsv,
    Amf,
    Libx264,
    H264MfHw,
    H264MfSw,
    Libopenh264,
    HevcNvenc,
    HevcQsv,
    HevcAmf,
    Libx265
}

public sealed record ExportSettings(
    ExportResolutionTier ResolutionTier = ExportResolutionTier.FullHd1080p,
    int Fps = 60,
    ExportQualityMode QualityMode = ExportQualityMode.Standard,
    int CustomCrf = 20,
    int CustomBitrateKbps = 8000,
    int AudioBitrateKbps = 192,
    ExportRangeMode RangeMode = ExportRangeMode.EntireProject,
    ExportEncoderChoice Encoder = ExportEncoderChoice.Auto,
    string OutputPath = "",
    bool PreserveTempAudioOnHwError = true,
    string? ReuseTempAudioPath = null,
    ExportVideoCodec VideoCodec = ExportVideoCodec.H264);
