using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WaveStudio.Engine.Interop;

public sealed unsafe class NativeEngineBridge : IEngineBridge
{
    private static readonly Lock LogSinkLock = new();
    private static Action<int, string, string>? _activeLogSink;

    private EngineSafeHandle? _engine;
    private Action<int, string, string>? _ownedLogSink;
    private bool _disposed;

    public uint AbiVersion => NativeMethods.GetAbiVersion();

    public bool IsInitialized => !_disposed && _engine is not null && !_engine.IsInvalid && !_engine.IsClosed;

    public void Initialize(WsEngineConfig config, Action<int, string, string>? logSink = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (IsInitialized)
        {
            throw new InvalidOperationException("NativeEngineBridge is already initialized.");
        }

        uint nativeAbi = NativeMethods.GetAbiVersion();
        if (nativeAbi != NativeMethods.AbiVersion)
        {
            throw new InvalidOperationException(
                $"Native engine ABI version mismatch: expected {NativeMethods.AbiVersion}, got {nativeAbi}.");
        }

        if (logSink is not null)
        {
            lock (LogSinkLock)
            {
                _activeLogSink = logSink;
                _ownedLogSink = logSink;
                NativeMethods.SetLogCallback(&OnNativeLog);
            }
        }

        WsStatus status = NativeMethods.CreateEngine(in config, out EngineSafeHandle handle);
        if (status != WsStatus.Ok)
        {
            handle.Dispose();
            ClearOwnedLogSink();
            string lastError = NativeMethods.GetLastError();
            throw new InvalidOperationException(
                $"Failed to initialize wavestudio_engine (status={status}): {lastError}");
        }

        _engine = handle;
    }

    public WsStatus ApplyProjectSnapshot(ulong revision, string projectJson, string projectDir)
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.ApplyProjectSnapshot(engine, revision, projectJson, projectDir);
    }

    public WsStatus RenderPreviewFrame(
        long timeUs,
        uint width,
        uint height,
        PreviewFramePool pool,
        out WsFrameMetadata meta,
        bool bgraSwizzle = true)
    {
        ArgumentNullException.ThrowIfNull(pool);
        EngineSafeHandle engine = RequireInitializedEngine();

        pool.AcquireBackBuffer(checked((int)width), checked((int)height), out nint ptr, out nuint len);
        WsStatus status = NativeMethods.PreviewRenderFrame(
            engine,
            timeUs,
            width,
            height,
            bgraSwizzle ? 1u : 0u,
            (byte*)ptr,
            len,
            out uint strideBytes,
            out meta);

        if (status == WsStatus.Ok)
        {
            pool.SwapBuffers(checked((int)width), checked((int)height), checked((int)strideBytes), in meta);
        }

        return status;
    }

    public WsStatus GetCapabilities(out string capabilitiesJson)
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.GetCapabilities(engine, out capabilitiesJson);
    }

    public WsStatus SetFfmpegPaths(string? ffmpegExePath, string? ffprobeExePath)
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.SetFfmpegPaths(engine, ffmpegExePath, ffprobeExePath);
    }

    public WsStatus ProbeEncoders(out string encodersJson)
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.ProbeEncoders(engine, out encodersJson);
    }

    public WsStatus ProbeMedia(string filePath, string? expectedCategory, out string mediaProbeJson)
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.ProbeMedia(engine, filePath, expectedCategory, out mediaProbeJson);
    }

    public WsStatus GetAudioAnalysisSummary(string assetId, int peakBucketCount, out string summaryJson)
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.GetAudioAnalysisSummary(engine, assetId, peakBucketCount, out summaryJson);
    }

    public WsStatus Play()
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.PlaybackPlay(engine);
    }

    public WsStatus Pause()
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.PlaybackPause(engine);
    }

    public WsStatus Stop()
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.PlaybackStop(engine);
    }

    public WsStatus Seek(long timeUs)
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.PlaybackSeek(engine, timeUs);
    }

    public WsStatus GetPlaybackState(out WsPlaybackState state)
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.PlaybackGetState(engine, out state);
    }

    public WsStatus ListAdapters(out string adaptersJson) => NativeMethods.ListAdapters(out adaptersJson);

    public WsStatus SetAdapterPreference(WsAdapterMode adapterMode, string? adapterName = null)
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.SetAdapterPreference(engine, adapterMode, adapterName);
    }

    public WsStatus StartExport(string exportConfigJson, out ExportJobSafeHandle job)
    {
        EngineSafeHandle engine = RequireInitializedEngine();
        return NativeMethods.StartExport(engine, exportConfigJson, out job);
    }

    public WsStatus PollExportProgress(ExportJobSafeHandle job, out WsExportProgress progress)
    {
        ArgumentNullException.ThrowIfNull(job);
        return NativeMethods.ExportPollProgress(job, out progress);
    }

    public WsStatus CancelExport(ExportJobSafeHandle job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return NativeMethods.ExportCancel(job);
    }

    public WsStatus GetExportError(ExportJobSafeHandle job, out string errorJson)
    {
        ArgumentNullException.ThrowIfNull(job);
        return NativeMethods.GetExportError(job, out errorJson);
    }

    public string GetLastError() => NativeMethods.GetLastError();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _engine?.Dispose();
        _engine = null;
        ClearOwnedLogSink();
    }

    private EngineSafeHandle RequireInitializedEngine()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_engine is null || _engine.IsInvalid || _engine.IsClosed)
        {
            throw new InvalidOperationException("NativeEngineBridge must be initialized before use.");
        }

        return _engine;
    }

    private void ClearOwnedLogSink()
    {
        if (_ownedLogSink is null)
        {
            return;
        }

        lock (LogSinkLock)
        {
            if (ReferenceEquals(_activeLogSink, _ownedLogSink))
            {
                NativeMethods.SetLogCallback(null);
                _activeLogSink = null;
            }

            _ownedLogSink = null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnNativeLog(int level, byte* targetPtr, byte* messagePtr)
    {
        try
        {
            Action<int, string, string>? sink;
            lock (LogSinkLock)
            {
                sink = _activeLogSink;
            }

            if (sink is null)
            {
                return;
            }

            string target = targetPtr is null ? string.Empty : (Marshal.PtrToStringUTF8((nint)targetPtr) ?? string.Empty);
            string message = messagePtr is null ? string.Empty : (Marshal.PtrToStringUTF8((nint)messagePtr) ?? string.Empty);
            sink(level, target, message);
        }
        catch
        {
            // Never let managed exceptions cross back into native Rust FFI.
        }
    }
}
