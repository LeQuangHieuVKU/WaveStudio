namespace WaveStudio.Engine.Interop;

public interface IEngineBridge : IDisposable
{
    uint AbiVersion { get; }
    bool IsInitialized { get; }

    void Initialize(WsEngineConfig config, Action<int, string, string>? logSink = null);

    WsStatus ApplyProjectSnapshot(ulong revision, string projectJson, string projectDir);

    WsStatus RenderPreviewFrame(
        long timeUs,
        uint width,
        uint height,
        PreviewFramePool pool,
        out WsFrameMetadata meta,
        bool bgraSwizzle = true);

    WsStatus GetCapabilities(out string capabilitiesJson);

    string GetLastError();
}
