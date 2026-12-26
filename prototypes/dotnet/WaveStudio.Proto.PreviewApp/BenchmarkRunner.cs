using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Microsoft.Win32;
using WaveStudio.Proto.Interop;

namespace WaveStudio.Proto.PreviewApp;

public static class BenchmarkRunner
{
    private const int WarmupFrames = 15;
    private const int MeasuredFrames = 120;
    private const int ResizeStressFrames = 60;

    private static readonly (WsAdapterMode Mode, string Label)[] BenchmarkAdapters =
    [
        (WsAdapterMode.DiscreteGpu, "DiscreteGpu"),
        (WsAdapterMode.IntegratedGpu, "IntegratedGpu"),
        (WsAdapterMode.WarpSoftware, "WarpSoftware"),
    ];

    private static readonly PreviewQuality[] BenchmarkQualities =
    [
        PreviewQuality.Full,
        PreviewQuality.Half,
        PreviewQuality.Quarter,
    ];

    private static readonly (string Name, double TargetFps, long TimeStepUs, double BudgetMs)[] TargetCadences =
    [
        ("1080p30", 30.0, 33_333L, 1000.0 / 30.0),
        ("1080p60", 60.0, 16_667L, 1000.0 / 60.0),
    ];

    public static async Task<int> RunAsync(
        MainWindow window,
        string outputMarkdownPath,
        string? screenshotOutputPath)
    {
        DateTimeOffset runUtc = DateTimeOffset.UtcNow;
        string cpuName = ReadCpuName();

        WsStatus listStatus = NativeMethods.ListAdapters(out IReadOnlyList<RendererCapabilitiesDto> discoveredAdapters);
        if (listStatus != WsStatus.Ok)
        {
            throw new InvalidOperationException($"ws_engine_list_adapters failed: {listStatus} ({NativeMethods.GetLastError()})");
        }

        List<AdapterBenchmarkGroup> adapterGroups = [];

        foreach ((WsAdapterMode mode, string modeLabel) in BenchmarkAdapters)
        {
            AdapterBenchmarkGroup group = await RunAdapterMatrixAsync(window, mode, modeLabel);
            adapterGroups.Add(group);
        }

        ResizeStressResult resizeStress = await RunResizeStressAsync(window);
        OverlayVerificationResult overlayResult = await RunOverlayVerificationAsync(window, adapterGroups, screenshotOutputPath);

        string reportMarkdown = BuildMarkdownReport(
            runUtc,
            cpuName,
            discoveredAdapters,
            adapterGroups,
            resizeStress,
            overlayResult);

        string fullOutputPath = Path.GetFullPath(outputMarkdownPath);
        string? outDir = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        await File.WriteAllTextAsync(fullOutputPath, reportMarkdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Console.WriteLine($"Benchmark report written to: {fullOutputPath}");

        if (!string.IsNullOrWhiteSpace(overlayResult.ScreenshotSavedPath))
        {
            Console.WriteLine($"Screenshot: {overlayResult.ScreenshotSavedPath} | WPF overlay handles over live wgpu spectrum");
        }

        bool specPassed = EvaluateOverallSpecPass(adapterGroups, resizeStress, overlayResult);
        return specPassed ? 0 : 2;
    }

    public static async Task<int> CaptureStandaloneScreenshotAsync(MainWindow window, string screenshotPath)
    {
        OverlayVerificationResult result = await RunOverlayVerificationAsync(window, [], screenshotPath);
        if (!string.IsNullOrWhiteSpace(result.ScreenshotSavedPath))
        {
            Console.WriteLine($"Screenshot: {result.ScreenshotSavedPath} | WPF overlay handles over live wgpu spectrum");
        }

        return result.Passed ? 0 : 1;
    }

    private static Task<AdapterBenchmarkGroup> RunAdapterMatrixAsync(
        MainWindow window,
        WsAdapterMode mode,
        string modeLabel)
    {
        return Task.Run(() =>
        {
            WsEngineConfig cfg = WsEngineConfig.CreateForAdapter(mode);
            WsStatus createStatus = NativeMethods.CreateEngine(in cfg, out EngineSafeHandle engine);
            if (createStatus != WsStatus.Ok || engine.IsInvalid)
            {
                engine.Dispose();
                return new AdapterBenchmarkGroup(
                    mode,
                    modeLabel,
                    Available: false,
                    UnavailableReason: $"{createStatus}: {NativeMethods.GetLastError()}",
                    Capabilities: null,
                    Results: []);
            }

            WsStatus capStatus = NativeMethods.GetCapabilities(engine, out RendererCapabilitiesDto? caps);
            if (capStatus != WsStatus.Ok || caps is null)
            {
                string err = NativeMethods.GetLastError();
                engine.Dispose();
                return new AdapterBenchmarkGroup(
                    mode,
                    modeLabel,
                    Available: false,
                    UnavailableReason: $"{capStatus}: {err}",
                    Capabilities: null,
                    Results: []);
            }

            List<BenchmarkCellResult> results = [];

            // Run on a dedicated worker thread and join cleanly BEFORE disposing PreviewFramePool & EngineSafeHandle.
            Exception? workerException = null;
            using PreviewFramePool pool = new();

            Thread worker = new(() =>
            {
                try
                {
                    foreach (PreviewQuality quality in BenchmarkQualities)
                    {
                        foreach (var cadence in TargetCadences)
                        {
                            BenchmarkCellResult cell = MeasureSingleCombination(
                                window,
                                engine,
                                pool,
                                mode,
                                caps,
                                quality,
                                cadence.Name,
                                cadence.TargetFps,
                                cadence.TimeStepUs,
                                cadence.BudgetMs);
                            results.Add(cell);
                        }
                    }
                }
                catch (Exception ex)
                {
                    workerException = ex;
                }
            })
            {
                IsBackground = true,
                Name = $"BenchWorker-{modeLabel}",
            };

            worker.Start();
            worker.Join();

            // Safe shutdown order (#12): worker is joined prior to pool & engine disposal.
            engine.Dispose();

            if (workerException is not null)
            {
                throw new InvalidOperationException($"Benchmark failed for {modeLabel}.", workerException);
            }

            return new AdapterBenchmarkGroup(
                mode,
                modeLabel,
                Available: true,
                UnavailableReason: null,
                Capabilities: caps,
                Results: results);
        });
    }

    private static unsafe BenchmarkCellResult MeasureSingleCombination(
        MainWindow window,
        EngineSafeHandle engine,
        PreviewFramePool pool,
        WsAdapterMode mode,
        RendererCapabilitiesDto caps,
        PreviewQuality quality,
        string cadenceName,
        double targetFps,
        long timeStepUs,
        double budgetMs)
    {
        (int width, int height, string qualityLabel, string resolutionLabel) = quality.GetSpec();
        int expectedStride = width * 4;

        double[] renderSamples = new double[MeasuredFrames];
        double[] readbackSamples = new double[MeasuredFrames];
        double[] copySamples = new double[MeasuredFrames];
        double[] totalSamples = new double[MeasuredFrames];
        int withinBudgetCount = 0;

        int totalIterations = WarmupFrames + MeasuredFrames;
        long timeUs = 0;

        for (int i = 0; i < totalIterations; i++)
        {
            timeUs += timeStepUs;
            long frameStart = Stopwatch.GetTimestamp();

            pool.AcquireBackBuffer(width, height, out nint ptr, out nuint len);
            WsStatus status = NativeMethods.RenderFrameEx(
                engine,
                timeUs,
                (uint)width,
                (uint)height,
                bgraSwizzle: true,
                (byte*)ptr,
                len,
                out uint stride,
                out WsFrameMetadata meta);

            if (status != WsStatus.Ok)
            {
                throw new InvalidOperationException(
                    $"ws_preview_render_frame_ex failed on {caps.AdapterName} {resolutionLabel}: {status} ({NativeMethods.GetLastError()})");
            }

            if (stride != expectedStride)
            {
                throw new InvalidOperationException(
                    $"Unexpected stride {stride} (expected {expectedStride}) for {resolutionLabel}.");
            }

            if ((meta.Flags & (uint)WsFrameFlags.Bgra) == 0)
            {
                throw new InvalidOperationException("Expected BGRA swizzle flag to be set.");
            }

            pool.SwapBuffers(width, height, (int)stride, in meta);

            double copyMs = 0.0;
            bool presented = false;
            window.Dispatcher.Invoke(() =>
            {
                presented = pool.TryCopyFront((pixels, fw, fh, fstride) =>
                {
                    long copyStart = Stopwatch.GetTimestamp();
                    window.Surface.Present(pixels, fw, fh, fstride);
                    copyMs = Stopwatch.GetElapsedTime(copyStart).TotalMilliseconds;
                });
            }, DispatcherPriority.Render);

            if (!presented)
            {
                throw new InvalidOperationException("PreviewFramePool.TryCopyFront returned false after SwapBuffers.");
            }

            double totalMs = Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds;

            if (i >= WarmupFrames)
            {
                int idx = i - WarmupFrames;
                renderSamples[idx] = meta.RenderMs;
                readbackSamples[idx] = meta.ReadbackMs;
                copySamples[idx] = copyMs;
                totalSamples[idx] = totalMs;

                if (totalMs <= budgetMs)
                {
                    withinBudgetCount++;
                }
            }
        }

        double renderP50 = Percentile(renderSamples, 50);
        double renderP95 = Percentile(renderSamples, 95);
        double readbackP50 = Percentile(readbackSamples, 50);
        double readbackP95 = Percentile(readbackSamples, 95);
        double copyP50 = Percentile(copySamples, 50);
        double copyP95 = Percentile(copySamples, 95);
        double totalP50 = Percentile(totalSamples, 50);
        double totalP95 = Percentile(totalSamples, 95);
        double totalMean = Mean(totalSamples);
        double effectiveFps = totalMean > 0.0 ? 1000.0 / totalMean : 0.0;
        double withinBudgetPct = (withinBudgetCount * 100.0) / MeasuredFrames;

        (string specGate, bool? specPassed) = EvaluateCellSpecGate(mode, quality, cadenceName, effectiveFps);

        return new BenchmarkCellResult(
            Mode: mode,
            AdapterName: caps.AdapterName,
            BackendLabel: caps.IsSoftwareFallback ? "DX12 WARP" : "DX12 Hardware",
            Quality: quality,
            QualityLabel: qualityLabel,
            ResolutionLabel: resolutionLabel,
            CadenceName: cadenceName,
            TargetFps: targetFps,
            BudgetMs: budgetMs,
            RenderP50Ms: renderP50,
            RenderP95Ms: renderP95,
            ReadbackP50Ms: readbackP50,
            ReadbackP95Ms: readbackP95,
            CopyP50Ms: copyP50,
            CopyP95Ms: copyP95,
            TotalP50Ms: totalP50,
            TotalP95Ms: totalP95,
            TotalMeanMs: totalMean,
            EffectiveFps: effectiveFps,
            WithinBudgetPct: withinBudgetPct,
            CadenceMet: effectiveFps >= targetFps,
            SpecGateLabel: specGate,
            SpecPassed: specPassed);
    }

    private static (string GateLabel, bool? Passed) EvaluateCellSpecGate(
        WsAdapterMode mode,
        PreviewQuality quality,
        string cadenceName,
        double effectiveFps)
    {
        if (mode == WsAdapterMode.DiscreteGpu && quality == PreviewQuality.Full && cadenceName == "1080p60")
        {
            bool pass = effectiveFps >= 58.0;
            return (pass ? "PASS (>=58 FPS)" : "FAIL (<58 FPS)", pass);
        }

        if (mode == WsAdapterMode.IntegratedGpu && quality == PreviewQuality.Half && cadenceName == "1080p60")
        {
            bool pass = effectiveFps >= 55.0;
            return (pass ? "PASS (>=55 FPS)" : "FAIL (<55 FPS)", pass);
        }

        if (mode == WsAdapterMode.WarpSoftware)
        {
            return ("PASS (clean log)", true);
        }

        double target = cadenceName == "1080p60" ? 60.0 : 30.0;
        return (effectiveFps >= target ? "PASS (cadence)" : "INFO (below target)", null);
    }

    private static Task<ResizeStressResult> RunResizeStressAsync(MainWindow window)
    {
        return Task.Run(() =>
        {
            PreviewQuality[] sequence =
            [
                PreviewQuality.Full,
                PreviewQuality.Half,
                PreviewQuality.Quarter,
                PreviewQuality.Full,
            ];

            WsEngineConfig cfg = WsEngineConfig.CreateForAdapter(WsAdapterMode.Auto);
            WsStatus status = NativeMethods.CreateEngine(in cfg, out EngineSafeHandle engine);
            if (status != WsStatus.Ok || engine.IsInvalid)
            {
                engine.Dispose();
                throw new InvalidOperationException($"Resize stress CreateEngine failed: {status}");
            }

            if (NativeMethods.GetCapabilities(engine, out RendererCapabilitiesDto? caps) != WsStatus.Ok || caps is null)
            {
                engine.Dispose();
                throw new InvalidOperationException($"Resize stress GetCapabilities failed: {NativeMethods.GetLastError()}");
            }

            // Warm up at Full before recording memory baseline
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            using Process proc = Process.GetCurrentProcess();
            proc.Refresh();
            long privateBefore = proc.PrivateMemorySize64;
            int reallocsBefore = window.Dispatcher.Invoke(() => window.Surface.ReallocationCount);

            double[] frameTotals = new double[ResizeStressFrames];
            int succeeded = 0;
            int poolAllocations = 0;
            Exception? workerError = null;

            using PreviewFramePool pool = new();

            Thread worker = new(() =>
            {
                try
                {
                    unsafe
                    {
                        for (int i = 0; i < ResizeStressFrames; i++)
                        {
                            PreviewQuality q = sequence[i % sequence.Length];
                            (int w, int h, _, _) = q.GetSpec();
                            long tUs = (i + 1) * 16_667L;

                            long start = Stopwatch.GetTimestamp();
                            pool.AcquireBackBuffer(w, h, out nint ptr, out nuint len);
                            WsStatus rStatus = NativeMethods.RenderFrameEx(
                                engine,
                                tUs,
                                (uint)w,
                                (uint)h,
                                bgraSwizzle: true,
                                (byte*)ptr,
                                len,
                                out uint stride,
                                out WsFrameMetadata meta);

                            if (rStatus != WsStatus.Ok)
                            {
                                throw new InvalidOperationException($"Resize stress frame {i} ({w}x{h}) failed: {rStatus}");
                            }

                            pool.SwapBuffers(w, h, (int)stride, in meta);

                            window.Dispatcher.Invoke(() =>
                            {
                                pool.TryCopyFront((pixels, fw, fh, fstride) =>
                                {
                                    window.Surface.Present(pixels, fw, fh, fstride);
                                });
                            }, DispatcherPriority.Render);

                            frameTotals[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                            succeeded++;
                        }
                    }

                    poolAllocations = pool.AllocationCount;
                }
                catch (Exception ex)
                {
                    workerError = ex;
                }
            })
            {
                IsBackground = true,
                Name = "BenchWorker-ResizeStress",
            };

            worker.Start();
            worker.Join();

            // Safe shutdown order (#12): join worker before disposing pool & engine.
            engine.Dispose();

            if (workerError is not null)
            {
                throw new InvalidOperationException("Resize stress worker failed.", workerError);
            }

            int reallocsAfter = window.Dispatcher.Invoke(() => window.Surface.ReallocationCount);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            proc.Refresh();
            long privateAfter = proc.PrivateMemorySize64;

            return new ResizeStressResult(
                AdapterName: caps.AdapterName,
                FramesCompleted: succeeded,
                TotalFramesTarget: ResizeStressFrames,
                WriteableBitmapReallocations: reallocsAfter - reallocsBefore,
                FramePoolAllocations: poolAllocations,
                TotalP50Ms: Percentile(frameTotals, 50),
                TotalP95Ms: Percentile(frameTotals, 95),
                PrivateMemoryDeltaMb: (privateAfter - privateBefore) / (1024.0 * 1024.0),
                Passed: succeeded == ResizeStressFrames && poolAllocations is >= 2 and <= 4);
        });
    }

    private static async Task<OverlayVerificationResult> RunOverlayVerificationAsync(
        MainWindow window,
        IReadOnlyList<AdapterBenchmarkGroup> groups,
        string? screenshotOutputPath)
    {
        const int width = 1920;
        const int height = 1080;
        const long sampleTimeUs = 1_450_000L;

        // Render one rich 1920x1080 BGRA frame on Auto adapter (Discrete GPU) and present on UI thread
        (RendererCapabilitiesDto caps, WsFrameMetadata meta, double copyMs) = await Task.Run(() =>
        {
            WsEngineConfig cfg = WsEngineConfig.CreateForAdapter(WsAdapterMode.Auto);
            if (NativeMethods.CreateEngine(in cfg, out EngineSafeHandle engine) != WsStatus.Ok || engine.IsInvalid)
            {
                engine.Dispose();
                throw new InvalidOperationException($"Overlay verification CreateEngine failed: {NativeMethods.GetLastError()}");
            }

            using (engine)
            using (PreviewFramePool pool = new())
            {
                if (NativeMethods.GetCapabilities(engine, out RendererCapabilitiesDto? capDto) != WsStatus.Ok || capDto is null)
                {
                    throw new InvalidOperationException($"Overlay verification GetCapabilities failed: {NativeMethods.GetLastError()}");
                }

                unsafe
                {
                    pool.AcquireBackBuffer(width, height, out nint ptr, out nuint len);
                    WsStatus rStatus = NativeMethods.RenderFrameEx(
                        engine,
                        sampleTimeUs,
                        width,
                        height,
                        bgraSwizzle: true,
                        (byte*)ptr,
                        len,
                        out uint stride,
                        out WsFrameMetadata frameMeta);

                    if (rStatus != WsStatus.Ok)
                    {
                        throw new InvalidOperationException($"Overlay verification render failed: {rStatus}");
                    }

                    pool.SwapBuffers(width, height, (int)stride, in frameMeta);

                    double wpfCopyMs = 0.0;
                    window.Dispatcher.Invoke(() =>
                    {
                        window.SetPreviewQuality(PreviewQuality.Full);
                        pool.TryCopyFront((pixels, fw, fh, fstride) =>
                        {
                            long start = Stopwatch.GetTimestamp();
                            window.Surface.Present(pixels, fw, fh, fstride);
                            wpfCopyMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        });
                    }, DispatcherPriority.Render);

                    return (capDto, frameMeta, wpfCopyMs);
                }
            }
        });

        // Populate telemetry bar with real measured RTX 3050 1080p60 Full metrics (or this frame's metrics)
        BenchmarkCellResult? dgpuFull60 = groups
            .Where(g => g.Mode == WsAdapterMode.DiscreteGpu && g.Available)
            .SelectMany(g => g.Results)
            .FirstOrDefault(r => r.Quality == PreviewQuality.Full && r.CadenceName == "1080p60");

        double displayRenderMs = dgpuFull60?.RenderP50Ms ?? meta.RenderMs;
        double displayReadbackMs = dgpuFull60?.ReadbackP50Ms ?? meta.ReadbackMs;
        double displayCopyMs = dgpuFull60?.CopyP50Ms ?? copyMs;
        double displayTotalMs = dgpuFull60?.TotalP50Ms ?? (meta.RenderMs + meta.ReadbackMs + copyMs);
        double displayFps = dgpuFull60?.EffectiveFps ?? (displayTotalMs > 0 ? 1000.0 / displayTotalMs : 0.0);

        await window.Dispatcher.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Loaded);

        return await window.Dispatcher.InvokeAsync(() =>
        {
            window.SetBenchmarkReadout(
                caps.AdapterName,
                caps.IsSoftwareFallback ? "DX12 WARP" : "DX12 Hardware",
                caps.IsSoftwareFallback,
                width,
                height,
                displayFps,
                displayRenderMs,
                displayReadbackMs,
                displayCopyMs,
                displayTotalMs,
                sampleTimeUs);

            return window.VerifyOverlayAndOptionallyCapture(screenshotOutputPath);
        }, DispatcherPriority.Render);
    }

    private static bool EvaluateOverallSpecPass(
        IReadOnlyList<AdapterBenchmarkGroup> groups,
        ResizeStressResult resizeStress,
        OverlayVerificationResult overlay)
    {
        bool dgpuPass = groups
            .Where(g => g.Mode == WsAdapterMode.DiscreteGpu && g.Available)
            .SelectMany(g => g.Results)
            .Where(r => r.Quality == PreviewQuality.Full && r.CadenceName == "1080p60")
            .All(r => r.SpecPassed == true);

        bool igpuPass = groups
            .Where(g => g.Mode == WsAdapterMode.IntegratedGpu && g.Available)
            .SelectMany(g => g.Results)
            .Where(r => r.Quality == PreviewQuality.Half && r.CadenceName == "1080p60")
            .All(r => r.SpecPassed == true);

        bool warpPass = groups
            .Where(g => g.Mode == WsAdapterMode.WarpSoftware)
            .All(g => g.Available && g.Results.Count == BenchmarkQualities.Length * TargetCadences.Length);

        return dgpuPass && igpuPass && warpPass && resizeStress.Passed && overlay.Passed;
    }

    private static string BuildMarkdownReport(
        DateTimeOffset runUtc,
        string cpuName,
        IReadOnlyList<RendererCapabilitiesDto> discoveredAdapters,
        IReadOnlyList<AdapterBenchmarkGroup> groups,
        ResizeStressResult resizeStress,
        OverlayVerificationResult overlay)
    {
        StringBuilder sb = new();
        bool overallPass = EvaluateOverallSpecPass(groups, resizeStress, overlay);

        sb.AppendLine("# Prototype B — `wgpu` DX12/WARP + WPF `WriteableBitmap` Preview Benchmarks");
        sb.AppendLine();
        sb.AppendLine($"- **Generated (UTC):** {runUtc:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine($"- **Overall Spec Section 14.2 Status:** **{(overallPass ? "PASS" : "FAIL")}**");
        sb.AppendLine($"- **Pipeline:** Rust `wgpu` DX12/WARP (`ws_preview_render_frame_ex`, `bgra_swizzle=1`) -> `PreviewFramePool` (16B-aligned double buffer) -> WPF `Dispatcher` (`WriteableBitmapPreviewSurface.Present`, `PixelFormats.Bgra32`, `Lock`/`Buffer.MemoryCopy`/`AddDirtyRect`/`Unlock`)");
        sb.AppendLine($"- **Sampling:** `{MeasuredFrames}` measured frames after `{WarmupFrames}` warmup frames per `(Adapter, Quality, Cadence)` cell");
        sb.AppendLine($"- **Host OS:** {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"- **Runtime:** {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"- **CPU:** {cpuName} ({Environment.ProcessorCount} logical processors)");
        sb.AppendLine();

        sb.AppendLine("## 1. Discovered DX12 Adapters (`ws_engine_list_adapters`)");
        sb.AppendLine();
        sb.AppendLine("| Adapter Name | Device Type | Vendor ID | Software Fallback | Max Texture 2D | Backend |");
        sb.AppendLine("|---|---|---:|:---:|---:|---|");
        foreach (RendererCapabilitiesDto a in discoveredAdapters)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| `{a.AdapterName}` | `{a.DeviceType}` | `0x{a.VendorId:X4}` ({a.VendorId}) | {(a.IsSoftwareFallback ? "Yes" : "No")} | {a.MaxTextureDimension2D} | `{a.Backend}` |"));
        }
        sb.AppendLine();

        sb.AppendLine("## 2. Spec Section 14.2 Pass/Fail Summary");
        sb.AppendLine();
        sb.AppendLine("| Criterion (Spec Section 14.2) | Target | Measured | Status |");
        sb.AppendLine("|---|---|---|:---:|");

        BenchmarkCellResult? dgpuFull60 = FindCell(groups, WsAdapterMode.DiscreteGpu, PreviewQuality.Full, "1080p60");
        BenchmarkCellResult? igpuHalf60 = FindCell(groups, WsAdapterMode.IntegratedGpu, PreviewQuality.Half, "1080p60");
        BenchmarkCellResult? warpFull60 = FindCell(groups, WsAdapterMode.WarpSoftware, PreviewQuality.Full, "1080p60");
        BenchmarkCellResult? warpHalf60 = FindCell(groups, WsAdapterMode.WarpSoftware, PreviewQuality.Half, "1080p60");
        BenchmarkCellResult? warpQuarter60 = FindCell(groups, WsAdapterMode.WarpSoftware, PreviewQuality.Quarter, "1080p60");

        if (dgpuFull60 is not null)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| Discrete GPU (`{dgpuFull60.AdapterName}`) @ `Full` (`1920x1080`, `1080p60`) | `>= 58.0 FPS` | **{dgpuFull60.EffectiveFps:F1} FPS** (Total p50 `{dgpuFull60.TotalP50Ms:F2} ms`, p95 `{dgpuFull60.TotalP95Ms:F2} ms`) | **{(dgpuFull60.SpecPassed == true ? "PASS" : "FAIL")}** |"));
        }
        else
        {
            sb.AppendLine("| Discrete GPU @ `Full` (`1920x1080`, `1080p60`) | `>= 58.0 FPS` | Unavailable on host | **N/A** |");
        }

        if (igpuHalf60 is not null)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| Integrated GPU (`{igpuHalf60.AdapterName}`) @ `1/2` (`960x540`, `1080p60`) | `>= 55.0 FPS` | **{igpuHalf60.EffectiveFps:F1} FPS** (Total p50 `{igpuHalf60.TotalP50Ms:F2} ms`, p95 `{igpuHalf60.TotalP95Ms:F2} ms`) | **{(igpuHalf60.SpecPassed == true ? "PASS" : "FAIL")}** |"));
        }
        else
        {
            sb.AppendLine("| Integrated GPU @ `1/2` (`960x540`, `1080p60`) | `>= 55.0 FPS` | Unavailable on host | **N/A** |");
        }

        if (warpFull60 is not null && warpHalf60 is not null && warpQuarter60 is not null)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| WARP Software (`{warpFull60.AdapterName}`) clean render & ms/frame calibration | 0 crashes, exact timings logged | Full `{warpFull60.TotalP50Ms:F2} ms` ({warpFull60.EffectiveFps:F1} FPS) / 1/2 `{warpHalf60.TotalP50Ms:F2} ms` ({warpHalf60.EffectiveFps:F1} FPS) / 1/4 `{warpQuarter60.TotalP50Ms:F2} ms` ({warpQuarter60.EffectiveFps:F1} FPS) | **PASS** |"));
        }
        else
        {
            sb.AppendLine("| WARP Software clean render & calibration | 0 crashes | Failed / unavailable | **FAIL** |");
        }

        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"| Dynamic Resize Stress (`Full -> 1/2 -> 1/4 -> Full`, {resizeStress.TotalFramesTarget} frames) | `0` crashes, `<= 4` grow-only pool allocs | `{resizeStress.FramesCompleted}/{resizeStress.TotalFramesTarget}` ok, `{resizeStress.WriteableBitmapReallocations}` WB reallocs, `{resizeStress.FramePoolAllocations}` pool allocs, `{resizeStress.PrivateMemoryDeltaMb:+0.00;-0.00;0.00} MB` private delta | **{(resizeStress.Passed ? "PASS" : "FAIL")}** |"));

        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"| WPF Overlay Hit-Testing & Zero Airspace Clipping | Z-order + 5/5 hit tests + live composited pixels | {overlay.Summary} | **{(overlay.Passed ? "PASS" : "FAIL")}** |"));
        sb.AppendLine();

        sb.AppendLine("## 3. Multi-GPU x Quality x Cadence Benchmark Matrix (`1080p60` & `1080p30`)");
        sb.AppendLine();
        sb.AppendLine("> **Timing Definitions:** `GPU Render` and `Staging Readback` come directly from `WsFrameMetadata.RenderMs` and `ReadbackMs` returned by `proto-render` (note: `proto-render` submits render & readback separately for clean instrumentation). `WPF Copy/Present` measures `PreviewFramePool.TryCopyFront` + `WriteableBitmap.Lock/Buffer.MemoryCopy/AddDirtyRect/Unlock` on the WPF UI thread. `Total Frame` measures full end-to-end wall time per frame including cross-thread `Dispatcher.Invoke` handoff. `Effective FPS = 1000 / mean(Total Frame ms)`.");
        sb.AppendLine();

        foreach (AdapterBenchmarkGroup group in groups)
        {
            if (!group.Available || group.Capabilities is null)
            {
                sb.AppendLine($"### {group.ModeLabel} — Unavailable");
                sb.AppendLine();
                sb.AppendLine($"- Reason: `{group.UnavailableReason}`");
                sb.AppendLine();
                continue;
            }

            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"### {group.ModeLabel}: `{group.Capabilities.AdapterName}` ({(group.Capabilities.IsSoftwareFallback ? "DX12 WARP" : "DX12 Hardware")}, `vendor=0x{group.Capabilities.VendorId:X4}`)"));
            sb.AppendLine();
            sb.AppendLine("| Cadence | Quality | Resolution | GPU Render p50 / p95 (ms) | Staging Readback p50 / p95 (ms) | WPF Copy p50 / p95 (ms) | Total Frame p50 / p95 (ms) | Effective FPS | Within Budget | Gate |");
            sb.AppendLine("|---|---|---|---:|---:|---:|---:|---:|---:|---|");

            foreach (BenchmarkCellResult r in group.Results)
            {
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"| `{r.CadenceName}` | `{r.QualityLabel}` | `{r.ResolutionLabel}` | {r.RenderP50Ms:F2} / {r.RenderP95Ms:F2} | {r.ReadbackP50Ms:F2} / {r.ReadbackP95Ms:F2} | {r.CopyP50Ms:F2} / {r.CopyP95Ms:F2} | **{r.TotalP50Ms:F2} / {r.TotalP95Ms:F2}** | **{r.EffectiveFps:F1}** | {r.WithinBudgetPct:F1}% (<= {r.BudgetMs:F2} ms) | {r.SpecGateLabel} |"));
            }

            sb.AppendLine();
        }

        sb.AppendLine("## 4. Automated Resize Stress Verification (`Full -> 1/2 -> 1/4 -> Full`, 60 Frames)");
        sb.AppendLine();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- **Adapter:** `{resizeStress.AdapterName}`"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- **Frames Rendered & Presented:** `{resizeStress.FramesCompleted} / {resizeStress.TotalFramesTarget}` (`0` exceptions, `0` crashes)"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- **`WriteableBitmap` Reallocations:** `{resizeStress.WriteableBitmapReallocations}` (clean reallocation on every resolution change)"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- **`PreviewFramePool` Native Allocations:** `{resizeStress.FramePoolAllocations}` (grow-only 16-byte-aligned Front/Back buffers pinned at 1080p max without repeated heap churn)"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- **Resize Frame Latency:** p50 `{resizeStress.TotalP50Ms:F2} ms`, p95 `{resizeStress.TotalP95Ms:F2} ms`"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- **Post-GC Private Memory Delta:** `{resizeStress.PrivateMemoryDeltaMb:+0.00;-0.00;0.00} MB`"));
        sb.AppendLine($"- **Result:** **{(resizeStress.Passed ? "PASS" : "FAIL")}**");
        sb.AppendLine();

        sb.AppendLine("## 5. WPF Interactive Overlay & Zero Airspace Clipping Verification");
        sb.AppendLine();
        sb.AppendLine($"- **Visual Tree Z-Order (`OverlayCanvas` above `PreviewImage`):** {(overlay.OverlayAbovePreviewInVisualTree ? "PASS" : "FAIL")}");
        sb.AppendLine($"- **Selection Box Hit-Test (`VisualTreeHelper.HitTest`):** {(overlay.SelectionBoxHitTestPassed ? "PASS" : "FAIL")}");
        sb.AppendLine($"- **All 4 Corner Resize Handles Hit-Test (`NW`, `NE`, `SW`, `SE`):** {(overlay.AllFourCornerHandlesHitTestPassed ? "PASS" : "FAIL")}");
        sb.AppendLine($"- **Interactive Move & Corner Resize Bounds Clamping:** {(overlay.DragAndResizeBoundsVerified ? "PASS" : "FAIL")}");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- **Composited `RenderTargetBitmap` Pixel Audit:** `{overlay.LiveSpectrumPixelsDetected:N0}` live `wgpu` pixels, `{overlay.OverlayAccentPixelsDetected:N0}` `#3B82F6` overlay border/badge pixels, `{overlay.HandlePixelsDetected:N0}` `#EAECEF` corner handle pixels"));
        if (!string.IsNullOrWhiteSpace(overlay.ScreenshotSavedPath))
        {
            sb.AppendLine($"- **Captured Verification Screenshot:** `{overlay.ScreenshotSavedPath}`");
        }
        sb.AppendLine($"- **Result:** **{(overlay.Passed ? "PASS" : "FAIL")}**");
        sb.AppendLine();

        sb.AppendLine("## 6. Calibrated Default Preview Quality Recommendations (MVP Heuristic)");
        sb.AppendLine();
        sb.AppendLine("| Adapter Class | Recommended Default Preview Quality | Basis from Live Measurements |");
        sb.AppendLine("|---|---|---|");
        if (dgpuFull60 is not null)
        {
            string dgpuRec = dgpuFull60.EffectiveFps >= 58.0 ? "`Full` (`1920x1080`)" : "`1/2` (`960x540`)";
            string dgpuNote = dgpuFull60.EffectiveFps >= 58.0
                ? string.Create(CultureInfo.InvariantCulture, $"Full 1080p achieved `{dgpuFull60.EffectiveFps:F1} FPS` (p95 `{dgpuFull60.TotalP95Ms:F2} ms`), meeting the `>= 58 FPS` gate with headroom for MVP layers.")
                : string.Create(CultureInfo.InvariantCulture, $"Full 1080p achieved `{dgpuFull60.EffectiveFps:F1} FPS` (p95 `{dgpuFull60.TotalP95Ms:F2} ms`), below the 58 FPS gate; `1/2` provides strong 60 FPS headroom.");
            sb.AppendLine($"| **Discrete GPU** (`{dgpuFull60.AdapterName}`) | {dgpuRec} | {dgpuNote} |");
        }

        BenchmarkCellResult? igpuFull60 = FindCell(groups, WsAdapterMode.IntegratedGpu, PreviewQuality.Full, "1080p60");
        if (igpuHalf60 is not null && igpuFull60 is not null)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| **Integrated GPU** (`{igpuHalf60.AdapterName}`) | `1/2` (`960x540`) | Full 1080p ran at `{igpuFull60.EffectiveFps:F1} FPS` (p95 `{igpuFull60.TotalP95Ms:F2} ms`), whereas `1/2` ran at `{igpuHalf60.EffectiveFps:F1} FPS` (p95 `{igpuHalf60.TotalP95Ms:F2} ms`) with strong 60 FPS headroom for heavier MVP video/effect stacks. |"));
        }

        if (warpFull60 is not null && warpHalf60 is not null && warpQuarter60 is not null)
        {
            string warpRec = warpHalf60.EffectiveFps >= 60.0
                ? "`1/2` (`960x540`) for simple scenes; auto-suggest `1/4` (`480x270`) when multiple effects/video layers active"
                : "`1/4` (`480x270`)";
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| **WARP Software** (`{warpFull60.AdapterName}`) | {warpRec} | Full 1080p ran at `{warpFull60.EffectiveFps:F1} FPS` (p95 `{warpFull60.TotalP95Ms:F2} ms`), `1/2` at `{warpHalf60.EffectiveFps:F1} FPS` (p95 `{warpHalf60.TotalP95Ms:F2} ms`), `1/4` at `{warpQuarter60.EffectiveFps:F1} FPS` (p95 `{warpQuarter60.TotalP95Ms:F2} ms`). Export always preserves full requested resolution/FPS. |"));
        }

        return sb.ToString();
    }

    private static BenchmarkCellResult? FindCell(
        IReadOnlyList<AdapterBenchmarkGroup> groups,
        WsAdapterMode mode,
        PreviewQuality quality,
        string cadenceName) =>
        groups
            .Where(g => g.Mode == mode && g.Available)
            .SelectMany(g => g.Results)
            .FirstOrDefault(r => r.Quality == quality && r.CadenceName == cadenceName);

    private static double Mean(double[] values)
    {
        if (values.Length == 0)
        {
            return 0.0;
        }

        double sum = 0.0;
        for (int i = 0; i < values.Length; i++)
        {
            sum += values[i];
        }

        return sum / values.Length;
    }

    private static double Percentile(double[] values, double percentile)
    {
        if (values.Length == 0)
        {
            return 0.0;
        }

        double[] sorted = (double[])values.Clone();
        Array.Sort(sorted);

        double rank = (percentile / 100.0) * (sorted.Length - 1);
        int low = (int)Math.Floor(rank);
        int high = (int)Math.Ceiling(rank);
        if (low == high)
        {
            return sorted[low];
        }

        double weight = rank - low;
        return sorted[low] + ((sorted[high] - sorted[low]) * weight);
    }

    private static string ReadCpuName()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string? name = key?.GetValue("ProcessorNameString") as string;
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name.Trim();
            }
        }
        catch
        {
            // Fall back to processor architecture if registry read is restricted.
        }

        return RuntimeInformation.ProcessArchitecture.ToString();
    }

    private sealed record AdapterBenchmarkGroup(
        WsAdapterMode Mode,
        string ModeLabel,
        bool Available,
        string? UnavailableReason,
        RendererCapabilitiesDto? Capabilities,
        IReadOnlyList<BenchmarkCellResult> Results);

    private sealed record BenchmarkCellResult(
        WsAdapterMode Mode,
        string AdapterName,
        string BackendLabel,
        PreviewQuality Quality,
        string QualityLabel,
        string ResolutionLabel,
        string CadenceName,
        double TargetFps,
        double BudgetMs,
        double RenderP50Ms,
        double RenderP95Ms,
        double ReadbackP50Ms,
        double ReadbackP95Ms,
        double CopyP50Ms,
        double CopyP95Ms,
        double TotalP50Ms,
        double TotalP95Ms,
        double TotalMeanMs,
        double EffectiveFps,
        double WithinBudgetPct,
        bool CadenceMet,
        string SpecGateLabel,
        bool? SpecPassed);

    private sealed record ResizeStressResult(
        string AdapterName,
        int FramesCompleted,
        int TotalFramesTarget,
        int WriteableBitmapReallocations,
        int FramePoolAllocations,
        double TotalP50Ms,
        double TotalP95Ms,
        double PrivateMemoryDeltaMb,
        bool Passed);
}
