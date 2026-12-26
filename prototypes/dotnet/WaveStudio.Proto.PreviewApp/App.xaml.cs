using System.Windows;

namespace WaveStudio.Proto.PreviewApp;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string? benchmarkOutputPath = null;
        string? screenshotOutputPath = null;

        for (int i = 0; i < e.Args.Length; i++)
        {
            string arg = e.Args[i];
            if (string.Equals(arg, "--benchmark", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                benchmarkOutputPath = e.Args[++i];
            }
            else if (string.Equals(arg, "--screenshot", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                screenshotOutputPath = e.Args[++i];
            }
        }

        if (!string.IsNullOrWhiteSpace(benchmarkOutputPath))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            MainWindow window = new(startInteractiveWorker: false);
            MainWindow = window;
            window.Show();

            int exitCode = 0;
            try
            {
                exitCode = await BenchmarkRunner.RunAsync(window, benchmarkOutputPath, screenshotOutputPath);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Benchmark runner failed: {ex}");
                exitCode = 1;
            }
            finally
            {
                window.Close();
                Shutdown(exitCode);
            }

            return;
        }

        if (!string.IsNullOrWhiteSpace(screenshotOutputPath))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            MainWindow window = new(startInteractiveWorker: false);
            MainWindow = window;
            window.Show();

            int exitCode = 0;
            try
            {
                exitCode = await BenchmarkRunner.CaptureStandaloneScreenshotAsync(window, screenshotOutputPath);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Screenshot capture failed: {ex}");
                exitCode = 1;
            }
            finally
            {
                window.Close();
                Shutdown(exitCode);
            }

            return;
        }

        MainWindow interactiveWindow = new(startInteractiveWorker: true);
        MainWindow = interactiveWindow;
        interactiveWindow.Show();
    }
}
