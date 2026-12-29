using System.Buffers.Binary;
using System.Text;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Media;
using WaveStudio.Core.Models;
using WaveStudio.Core.Shortcuts;
using WaveStudio.Engine.Interop;
using WaveStudio.Storage.Persistence;
using WaveStudio.Storage.Sqlite;
using WaveStudio.Tests.ViewModels;
using WaveStudio.ViewModels;
using Xunit;

namespace WaveStudio.Tests.Integration;

public sealed class Phase2EndToEndTests : IDisposable
{
    private readonly string _tempRoot;

    public Phase2EndToEndTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WaveStudio_P2E2E_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task Phase2Workflow_ImportCacheRelinkTimelineEditReplaceAudioAndPersistAgainstRealStorageAndEngine()
    {
        string dbPath = Path.Combine(_tempRoot, "wavestudio.db");
        string templatesRoot = Path.Combine(_tempRoot, "Templates");
        string projectsRoot = Path.Combine(_tempRoot, "Projects");
        string mediaDir = Path.Combine(_tempRoot, "Media");
        Directory.CreateDirectory(projectsRoot);
        Directory.CreateDirectory(mediaDir);

        string wav1 = WriteSyntheticWav(Path.Combine(mediaDir, "track_a.wav"), durationSec: 4);
        string wav2 = WriteSyntheticWav(Path.Combine(mediaDir, "track_b.wav"), durationSec: 2);
        string png1 = WriteMinimalPng(Path.Combine(mediaDir, "bg_a.png"), 1920, 1080);
        string pngRelink = WriteMinimalPng(Path.Combine(mediaDir, "bg_relinked.png"), 1920, 1080);

        SqliteDatabase db = new(dbPath);
        await new SchemaBootstrapper(db, templatesRoot).InitializeAsync();

        ProjectIndexRepository projectIndex = new(db);
        TemplateRepository templateRepo = new(db);
        PreferencesRepository prefsRepo = new(db);
        WorkspaceLayoutRepository layoutRepo = new(db);
        AssetMetadataCacheRepository metadataCache = new(db);
        AtomicProjectSaver saver = new();
        LockFileGuard lockGuard = new();
        ProjectFolderService folderService = new(
            projectIndex, templateRepo, saver, lockGuard, new TempFolderDeletion(), templatesRoot);

        using NativeEngineBridge engineBridge = new();
        engineBridge.Initialize(WsEngineConfig.CreateDefault());

        StubProbeProvider probe = new();
        probe.SetResult(wav1, new MediaProbeResult(true, true, true, MediaAssetType.Audio, 4_000_000, null, null, "WAV PCM"));
        probe.SetResult(wav2, new MediaProbeResult(true, true, true, MediaAssetType.Audio, 2_000_000, null, null, "WAV PCM"));
        probe.SetResult(png1, new MediaProbeResult(true, true, true, MediaAssetType.Image, null, 1920, 1080, "PNG"));
        probe.SetResult(pngRelink, new MediaProbeResult(true, true, true, MediaAssetType.Image, null, 1920, 1080, "PNG"));

        FakeDialogService dialogs = new()
        {
            NewProjectHandler = vm =>
            {
                vm.ProjectName = "Phase 2 E2E Studio";
                vm.ParentDirectory = projectsRoot;
                return true;
            },
            RelinkMediaHandler = async vm =>
            {
                vm.CandidatePath = pngRelink;
                await vm.ValidateCandidateAsync();
                vm.ConfirmCommand.Execute(null);
                return vm.IsConfirmed;
            },
            ReplaceAudioHandler = vm =>
            {
                vm.IsOptionASelected = true;
                vm.ConfirmCommand.Execute(null);
                return true;
            }
        };

        using MainWindowViewModel mainVm = new(
            projectIndex, templateRepo, prefsRepo, layoutRepo,
            saver, folderService, lockGuard, dialogs,
            new FakeFilePickerService(), new FakeToastService(), new FakeThemeController(),
            new DefaultShortcutRegistry(), engineBridge, probe, metadataCache, new MediaRelinkValidator());

        await mainVm.InitializeAsync();
        await mainVm.Hub.NewProjectCommand.ExecuteAsync(null);
        StudioWorkspaceViewModel ws = mainVm.ActiveWorkspace!;

        // 1. Import audio & image -> verify SQLite asset_metadata_cache populated
        await ws.Assets.ImportFilesAsync([wav1, png1], addToTimeline: true);
        FileInfo wavInfo = new(wav1);
        AssetMetadataCacheEntry? cachedWav = await metadataCache.GetValidAsync(wav1, wavInfo.Length, wavInfo.LastWriteTimeUtc);
        Assert.NotNull(cachedWav);
        Assert.Equal(4_000_000, cachedWav!.DurationUs);
        Assert.Equal(4_000_000, ws.Project.WorkArea.EndUs);

        // 2. Delete PNG to trigger missing media, then relink to pngRelink
        File.Delete(png1);
        ws.Assets.Refresh();
        Assert.True(ws.Assets.HasMissingMedia);

        await ws.Assets.RelinkFirstMissingCommand.ExecuteAsync(null);
        Assert.False(ws.Assets.HasMissingMedia);

        // 3. Guided Replace Project Audio Option A (4s -> 2s), verify FullTrack bg adjusted, then single Undo -> back to 4s
        bool replaced = await ws.Assets.ReplaceProjectAudioWithFileAsync(wav2);
        Assert.True(replaced);
        Assert.Equal(2_000_000, ws.Project.WorkArea.EndUs);
        Clip bgClip = ws.Project.Tracks.First(t => t.Type == TrackType.Image).Clips[0];
        Assert.Equal(2_000_000, bgClip.DurationUs);

        ws.Undo();
        Assert.Equal(4_000_000, ws.Project.WorkArea.EndUs);
        Assert.Equal(4_000_000, bgClip.DurationUs);

        // 4. Atomic save & reopen from SQLite + disk
        Assert.True(await ws.SaveAsync());
        string projectDir = ws.ProjectDirectory;
        mainVm.ReleaseActiveWorkspace();

        Result<ProjectOpenResult> reopened = await folderService.OpenProjectAsync(projectDir);
        Assert.True(reopened.IsSuccess);
        Assert.Equal(2, reopened.Value.Project.Assets.Count);
        Assert.Contains(reopened.Value.Project.Assets, a => a.Path == pngRelink);
    }

    private static string WriteSyntheticWav(string path, int durationSec)
    {
        const int sampleRate = 48000;
        const short channels = 2;
        const short bitsPerSample = 16;
        int dataBytes = durationSec * sampleRate * channels * (bitsPerSample / 8);

        using FileStream fs = File.Create(path);
        using BinaryWriter bw = new(fs, Encoding.ASCII);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1);
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * (bitsPerSample / 8));
        bw.Write((short)(channels * (bitsPerSample / 8)));
        bw.Write(bitsPerSample);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        bw.Write(new byte[dataBytes]);
        return path;
    }

    private static string WriteMinimalPng(string path, int width, int height)
    {
        byte[] bytes = new byte[24];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];
        sig.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException) { }
    }

    private sealed class TempFolderDeletion : IFolderDeletionService
    {
        public Result<bool> DeleteDirectory(string directoryPath, bool sendToRecycleBin)
        {
            if (Directory.Exists(directoryPath)) Directory.Delete(directoryPath, recursive: true);
            return Result<bool>.Ok(true);
        }
    }
}
