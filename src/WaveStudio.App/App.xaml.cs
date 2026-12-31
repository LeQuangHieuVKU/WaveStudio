using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Events;
using WaveStudio.App.Services;
using WaveStudio.App.Views;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Media;
using WaveStudio.Core.Migrations;
using WaveStudio.Core.Shortcuts;
using WaveStudio.Engine.Interop;
using WaveStudio.Storage.Persistence;
using WaveStudio.Storage.Sqlite;
using WaveStudio.ViewModels;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.App;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;
    private AutosaveCoordinator? _autosaveCoordinator;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ConfigureLogging();
        Log.Information("WaveStudio starting up (PID={ProcessId}).", Environment.ProcessId);

        // Register bundled OFL music-video fonts + all installed Windows/Vietnamese fonts for the Text Inspector
        List<string> discoveredFonts = [];
        string bundledFontsDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
        if (Directory.Exists(bundledFontsDir))
        {
            foreach (System.Windows.Media.FontFamily family in System.Windows.Media.Fonts.GetFontFamilies(bundledFontsDir))
            {
                foreach (string name in family.FamilyNames.Values)
                {
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        discoveredFonts.Add(name);
                    }
                }
            }
        }
        discoveredFonts.AddRange(System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source));
        InspectorShellViewModel.RegisterSystemFonts(discoveredFonts);

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error(args.Exception, "Unhandled WPF dispatcher exception.");
        };

        try
        {
            ServiceCollection services = new();
            ConfigureServices(services);
            _serviceProvider = services.BuildServiceProvider();

            // 1. Bootstrap SQLite catalog & built-in templates.
            SchemaBootstrapper bootstrapper = _serviceProvider.GetRequiredService<SchemaBootstrapper>();
            await bootstrapper.InitializeAsync();

            // 2. Load preferences & apply theme/shortcuts before displaying UI.
            IPreferencesRepository preferencesRepo = _serviceProvider.GetRequiredService<IPreferencesRepository>();
            AppPreferences prefs = await preferencesRepo.LoadAsync();

            IThemeService themeService = _serviceProvider.GetRequiredService<IThemeService>();
            themeService.ApplyTheme(prefs.Theme);

            if (!string.IsNullOrWhiteSpace(prefs.ShortcutOverridesJson))
            {
                IShortcutRegistry registry = _serviceProvider.GetRequiredService<IShortcutRegistry>();
                registry.LoadOverridesJson(prefs.ShortcutOverridesJson);
            }

            // 3. Initialize Rust native engine with Serilog log bridge.
            InitializeNativeEngine(_serviceProvider.GetRequiredService<IEngineBridge>(), prefs);

            // 4. Start dirty-only autosave coordinator.
            MainWindowViewModel mainVm = _serviceProvider.GetRequiredService<MainWindowViewModel>();
            _autosaveCoordinator = new AutosaveCoordinator(
                _serviceProvider.GetRequiredService<IAtomicProjectSaver>(),
                isDirtyProvider: () => mainVm.ActiveWorkspace?.IsDirty == true,
                activeProjectProvider: () =>
                {
                    StudioWorkspaceViewModel? ws = mainVm.ActiveWorkspace;
                    return ws is null ? null : (ws.ProjectDirectory, ws.Project);
                },
                interval: TimeSpan.FromSeconds(Math.Clamp(prefs.AutosaveIntervalSeconds, 10, 600)));
            _autosaveCoordinator.Start();

            // 5. Show MainWindow (or run optional --qa-screenshots visual QA capture mode).
            string? qaScreenshotsDir = TryParseQaScreenshotsArg(e.Args);
            MainWindow mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.Show();

            if (!string.IsNullOrWhiteSpace(qaScreenshotsDir))
            {
                int exitCode = await QaScreenshotRunner.RunAsync(
                    mainWindow,
                    mainVm,
                    themeService,
                    _serviceProvider.GetRequiredService<IEngineBridge>(),
                    qaScreenshotsDir);
                Shutdown(exitCode);
            }
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "WaveStudio failed to start.");
            MessageBox.Show(
                $"WaveStudio failed to initialize:\n\n{ex.Message}",
                "WaveStudio Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Information("WaveStudio shutting down (ExitCode={ExitCode}).", e.ApplicationExitCode);

        try
        {
            _autosaveCoordinator?.Stop();
            _autosaveCoordinator?.Dispose();
            _autosaveCoordinator = null;

            if (_serviceProvider is not null)
            {
                // MainWindow.OnClosed already stopped/joined/disposed PreviewRenderLoop & PreviewFramePool.
                // Now cleanly tear down native engine (clears ws_set_log_callback(null) before destroy).
                IEngineBridge? bridge = _serviceProvider.GetService<IEngineBridge>();
                bridge?.Dispose();

                _serviceProvider.Dispose();
                _serviceProvider = null;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error during WaveStudio shutdown.");
        }
        finally
        {
            Log.CloseAndFlush();
            base.OnExit(e);
        }
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Storage & SQLite
        services.AddSingleton(_ => new SqliteDatabase());
        services.AddSingleton<SchemaBootstrapper>();
        services.AddSingleton<IProjectIndexRepository, ProjectIndexRepository>();
        services.AddSingleton<ITemplateRepository, TemplateRepository>();
        services.AddSingleton<IPreferencesRepository, PreferencesRepository>();
        services.AddSingleton<IWorkspaceLayoutRepository, WorkspaceLayoutRepository>();
        services.AddSingleton<IAssetMetadataCacheRepository, AssetMetadataCacheRepository>();

        // Persistence
        services.AddSingleton<BackupRotator>();
        services.AddSingleton<ProjectMigrator>();
        services.AddSingleton<IAtomicProjectSaver, AtomicProjectSaver>();
        services.AddSingleton<ILockFileGuard, LockFileGuard>();
        services.AddSingleton<IFolderDeletionService, WindowsFolderDeletionService>();
        services.AddSingleton<IProjectFolderService, ProjectFolderService>();

        // Core & Native Engine
        services.AddSingleton<IShortcutRegistry, DefaultShortcutRegistry>();
        services.AddSingleton<IEngineBridge, NativeEngineBridge>();
        services.AddSingleton<MediaRelinkValidator>();
        services.AddSingleton<IMediaProbeProvider, EngineMediaProbeProvider>();

        // WPF Services
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IThemeController>(sp => sp.GetRequiredService<IThemeService>());
        services.AddSingleton<IToastService, ToastService>();
        services.AddSingleton<IFilePickerService, FilePickerService>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<KeyboardShortcutService>();

        // ViewModels & MainWindow
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();
    }

    private static void ConfigureLogging()
    {
        string logsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WaveStudio",
            "Logs");
        Directory.CreateDirectory(logsDir);

        string logPattern = Path.Combine(logsDir, "wavestudio-.log");
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                logPattern,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    private static void InitializeNativeEngine(IEngineBridge engineBridge, AppPreferences prefs)
    {
        try
        {
            WsEngineConfig config = WsEngineConfig.CreateDefault();
            config.PcmLruBytes = prefs.PcmLruBytes;
            config.SpectrumLruBytes = prefs.SpectrumLruBytes;
            config.DiskCacheCapBytes = prefs.DiskCacheCapBytes;
            config.CheckpointIntervalSec = prefs.CheckpointIntervalSeconds;

            engineBridge.Initialize(config, ForwardRustEngineLog);
            if (!string.IsNullOrWhiteSpace(prefs.FfmpegPath))
            {
                engineBridge.SetFfmpegPaths(prefs.FfmpegPath, prefs.FfprobePath);
            }
            WsAdapterMode startupMode = prefs.RenderAdapterPreference switch
            {
                "DiscreteGpu" => WsAdapterMode.DiscreteGpu,
                "IntegratedGpu" => WsAdapterMode.IntegratedGpu,
                "SoftwareWarp" => WsAdapterMode.WarpSoftware,
                _ => WsAdapterMode.Auto
            };
            if (startupMode != WsAdapterMode.Auto)
            {
                engineBridge.SetAdapterPreference(startupMode);
            }
            Log.Information("Native wavestudio_engine initialized (ABI v{AbiVersion}).", engineBridge.AbiVersion);
        }
        catch (Exception ex)
        {
            // Keep app launchable even if native DLL is missing in dev environments; surface in logs.
            Log.Warning(ex, "Native wavestudio_engine initialization failed; running in UI standby mode.");
        }
    }

    private static string? TryParseQaScreenshotsArg(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--qa-screenshots", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    return args[i + 1];
                }

                return Path.Combine("docs", "ui", "screenshots");
            }
        }

        return null;
    }

    internal static void ForwardRustEngineLog(int level, string target, string message)
    {
        // Matches wavestudio-ffi logging.rs: 0=Trace, 1=Debug, 2=Info, 3=Warn, 4=Error.
        LogEventLevel serilogLevel = level switch
        {
            >= 4 => LogEventLevel.Error,
            3 => LogEventLevel.Warning,
            2 => LogEventLevel.Information,
            1 => LogEventLevel.Debug,
            _ => LogEventLevel.Verbose
        };

        Log.Write(serilogLevel, "[Source=RustEngine] [{Target}] {Message}", target, message);
    }
}
