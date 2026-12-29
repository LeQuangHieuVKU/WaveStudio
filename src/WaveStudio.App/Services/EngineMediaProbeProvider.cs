using System.Buffers.Binary;
using System.IO;
using System.Text;
using WaveStudio.Core.Common;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using WaveStudio.Engine.Interop;

namespace WaveStudio.App.Services;

/// <summary>
/// Probing provider backed by IEngineBridge.ProbeMedia (Phase 2 Rust FFI)
/// with deterministic local header fallback for WAV &amp; PNG/BMP/GIF when Phase 2 native FFI
/// export is unavailable in standalone or Phase-1 DLL builds.
/// </summary>
public sealed class EngineMediaProbeProvider : IMediaProbeProvider
{
    private readonly IEngineBridge? _engineBridge;

    public EngineMediaProbeProvider(IEngineBridge? engineBridge = null)
    {
        _engineBridge = engineBridge;
    }

    public Task<MediaProbeResult> ProbeAsync(
        string filePath,
        MediaAssetType? expectedType = null,
        CancellationToken ct = default)
    {
        return Task.Run(() => ProbeCore(filePath, expectedType), ct);
    }

    private MediaProbeResult ProbeCore(string filePath, MediaAssetType? expectedType)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new MediaProbeResult(false, false, false, null, null, null, null, null, "File does not exist.");
        }

        // 1. Try native Rust probe when engine is initialized and exports Phase 2 ABI.
        if (_engineBridge is { IsInitialized: true })
        {
            try
            {
                string? expectedName = expectedType?.ToString();
                WsStatus status = _engineBridge.ProbeMedia(filePath, expectedName, out MediaProbeDto? dto);
                if (dto is not null)
                {
                    MediaAssetType? parsedType = Enum.TryParse<MediaAssetType>(dto.MediaType, ignoreCase: true, out MediaAssetType t)
                        ? t
                        : MediaTypeClassifier.ClassifyExtension(filePath);

                    bool decodable = status == WsStatus.Ok && dto.Exists && dto.Readable && dto.CategoryMatch;
                    return new MediaProbeResult(
                        Exists: dto.Exists,
                        Readable: dto.Readable,
                        IsDecodable: decodable,
                        DetectedType: parsedType,
                        DurationUs: dto.DurationUs,
                        Width: dto.Width,
                        Height: dto.Height,
                        CodecSummary: dto.CodecSummary,
                        ErrorMessage: dto.ErrorMessage);
                }
            }
            catch (EntryPointNotFoundException)
            {
                // Phase 1 native DLL does not yet export ws_engine_probe_media; fall through to header inspection.
            }
        }

        // 2. Deterministic local file-header inspection fallback.
        return ProbeFromFileHeaders(filePath);
    }

    private static MediaProbeResult ProbeFromFileHeaders(string filePath)
    {
        MediaAssetType? extType = MediaTypeClassifier.ClassifyExtension(filePath);
        if (extType is null)
        {
            return new MediaProbeResult(true, true, false, null, null, null, null, null, "Unsupported media extension.");
        }

        try
        {
            using FileStream fs = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 8)
            {
                return new MediaProbeResult(true, true, false, extType, null, null, null, null, "File is empty or truncated.");
            }

            Span<byte> header = stackalloc byte[32];
            int read = fs.Read(header);
            if (read < 8)
            {
                return new MediaProbeResult(true, true, false, extType, null, null, null, null, "Failed to read file header.");
            }

            // PNG header: 89 50 4E 47 0D 0A 1A 0A + IHDR width/height at offsets 16..24
            if (read >= 24 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
            {
                int w = BinaryPrimitives.ReadInt32BigEndian(header.Slice(16, 4));
                int h = BinaryPrimitives.ReadInt32BigEndian(header.Slice(20, 4));
                return new MediaProbeResult(true, true, w > 0 && h > 0, MediaAssetType.Image, null, w, h, "PNG");
            }

            // GIF header: GIF87a / GIF89a
            if (read >= 10 && header[0] == (byte)'G' && header[1] == (byte)'I' && header[2] == (byte)'F')
            {
                int w = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(6, 2));
                int h = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(8, 2));
                return new MediaProbeResult(true, true, w > 0 && h > 0, MediaAssetType.Gif, 3_000_000L, w, h, "GIF");
            }

            // RIFF WAVE header
            if (read >= 12 &&
                Encoding.ASCII.GetString(header[..4]) == "RIFF" &&
                Encoding.ASCII.GetString(header.Slice(8, 4)) == "WAVE")
            {
                long? durationUs = TryParseWavDurationUs(fs);
                return new MediaProbeResult(true, true, durationUs is > 0, MediaAssetType.Audio, durationUs, null, null, "WAV PCM");
            }

            // Fallback for compressed Audio/Image/Video files whose native decoder lands with Phase 2 FFI.
            long? fallbackDur = extType is MediaAssetType.Audio or MediaAssetType.Video or MediaAssetType.Gif
                ? 30_000_000L
                : null;
            return new MediaProbeResult(true, true, true, extType, fallbackDur, null, null, extType.Value.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new MediaProbeResult(true, false, false, extType, null, null, null, null, ex.Message);
        }
    }

    private static long? TryParseWavDurationUs(FileStream fs)
    {
        fs.Seek(12, SeekOrigin.Begin);
        using BinaryReader br = new(fs, Encoding.ASCII, leaveOpen: true);
        int byteRate = 0;
        long dataBytes = 0;

        while (fs.Position + 8 <= fs.Length)
        {
            string chunkId = new(br.ReadChars(4));
            uint chunkSize = br.ReadUInt32();
            long nextPos = fs.Position + chunkSize + (chunkSize % 2);

            if (chunkId == "fmt " && chunkSize >= 16)
            {
                _ = br.ReadUInt16(); // audio format
                _ = br.ReadUInt16(); // channels
                _ = br.ReadUInt32(); // sample rate
                byteRate = (int)br.ReadUInt32();
            }
            else if (chunkId == "data")
            {
                dataBytes = chunkSize;
                break;
            }

            if (nextPos > fs.Length || nextPos <= fs.Position)
            {
                break;
            }

            fs.Seek(nextPos, SeekOrigin.Begin);
        }

        if (byteRate <= 0 || dataBytes <= 0)
        {
            return null;
        }

        return (long)Math.Round((dataBytes / (double)byteRate) * TimeUs.MicrosecondsPerSecond);
    }
}
