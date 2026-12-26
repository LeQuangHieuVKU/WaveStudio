using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using WaveStudio.Proto.Interop;
using Xunit;
using Xunit.Abstractions;

namespace WaveStudio.Proto.Tests;

public sealed class PrototypeAFfiTests
{
    private const uint FrameFlagSentinel = 1;

    private static volatile ILogger? s_nativeSerilog;

    private readonly ITestOutputHelper _output;

    public PrototypeAFfiTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void AbiHandshakeAndMismatch_BehaveAsSpecified()
    {
        Assert.Equal(1u, NativeMethods.GetAbiVersion());
        Assert.Equal(48, Unsafe.SizeOf<WsEngineConfig>());
        Assert.Equal(24, Unsafe.SizeOf<WsFrameMetadata>());
        Assert.Equal((nint)0, Marshal.OffsetOf<WsEngineConfig>(nameof(WsEngineConfig.StructSize)));
        Assert.Equal((nint)4, Marshal.OffsetOf<WsEngineConfig>(nameof(WsEngineConfig.AbiVersion)));
        Assert.Equal((nint)8, Marshal.OffsetOf<WsEngineConfig>(nameof(WsEngineConfig.PcmLruBytes)));
        Assert.Equal((nint)16, Marshal.OffsetOf<WsEngineConfig>(nameof(WsEngineConfig.SpectrumLruBytes)));
        Assert.Equal((nint)24, Marshal.OffsetOf<WsEngineConfig>(nameof(WsEngineConfig.DiskCacheCapBytes)));
        Assert.Equal((nint)32, Marshal.OffsetOf<WsEngineConfig>(nameof(WsEngineConfig.CheckpointIntervalSec)));
        Assert.Equal((nint)36, Marshal.OffsetOf<WsEngineConfig>(nameof(WsEngineConfig.PreferredAdapterMode)));
        Assert.Equal((nint)40, Marshal.OffsetOf<WsEngineConfig>(nameof(WsEngineConfig.Reserved)));
        Assert.Equal((nint)0, Marshal.OffsetOf<WsFrameMetadata>(nameof(WsFrameMetadata.RenderedTimeUs)));
        Assert.Equal((nint)8, Marshal.OffsetOf<WsFrameMetadata>(nameof(WsFrameMetadata.BackendUsed)));
        Assert.Equal((nint)12, Marshal.OffsetOf<WsFrameMetadata>(nameof(WsFrameMetadata.RenderMs)));
        Assert.Equal((nint)16, Marshal.OffsetOf<WsFrameMetadata>(nameof(WsFrameMetadata.ReadbackMs)));
        Assert.Equal((nint)20, Marshal.OffsetOf<WsFrameMetadata>(nameof(WsFrameMetadata.Flags)));

        WsEngineConfig badAbi = WsEngineConfig.CreateDefault();
        badAbi.AbiVersion = 99;
        WsStatus badAbiStatus = NativeMethods.CreateEngine(in badAbi, out EngineSafeHandle badAbiHandle);
        using (badAbiHandle)
        {
            Assert.Equal(WsStatus.AbiMismatch, badAbiStatus);
            Assert.True(badAbiHandle.IsInvalid);
        }
        Assert.False(string.IsNullOrWhiteSpace(NativeMethods.GetLastError()));

        WsEngineConfig badSize = WsEngineConfig.CreateDefault();
        badSize.StructSize = (uint)(Unsafe.SizeOf<WsEngineConfig>() - 4);
        WsStatus badSizeStatus = NativeMethods.CreateEngine(in badSize, out EngineSafeHandle badSizeHandle);
        using (badSizeHandle)
        {
            Assert.Equal(WsStatus.InvalidArgument, badSizeStatus);
            Assert.True(badSizeHandle.IsInvalid);
        }
        Assert.False(string.IsNullOrWhiteSpace(NativeMethods.GetLastError()));

        WsEngineConfig valid = WsEngineConfig.CreateDefault();
        WsStatus okStatus = NativeMethods.CreateEngine(in valid, out EngineSafeHandle validHandle);
        using (validHandle)
        {
            Assert.Equal(WsStatus.Ok, okStatus);
            Assert.False(validHandle.IsInvalid);
        }
    }

    [Fact]
    public void CreateDestroy1000x_NoHandleOrMemoryLeak()
    {
        WsEngineConfig cfg = WsEngineConfig.CreateDefault();

        // 50 warmup iterations to stabilize JIT and allocator pools
        for (int i = 0; i < 50; i++)
        {
            WsStatus warmupStatus = NativeMethods.CreateEngine(in cfg, out EngineSafeHandle warmupHandle);
            Assert.Equal(WsStatus.Ok, warmupStatus);
            Assert.False(warmupHandle.IsInvalid);
            warmupHandle.Dispose();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        using Process currentProcess = Process.GetCurrentProcess();
        currentProcess.Refresh();
        int handlesBefore = currentProcess.HandleCount;
        long privateBytesBefore = currentProcess.PrivateMemorySize64;

        for (int i = 0; i < 1000; i++)
        {
            WsStatus status = NativeMethods.CreateEngine(in cfg, out EngineSafeHandle handle);
            Assert.Equal(WsStatus.Ok, status);
            Assert.False(handle.IsInvalid);
            handle.Dispose();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        currentProcess.Refresh();
        int handlesAfter = currentProcess.HandleCount;
        long privateBytesAfter = currentProcess.PrivateMemorySize64;

        int handleDelta = handlesAfter - handlesBefore;
        long privateBytesDelta = privateBytesAfter - privateBytesBefore;

        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"CreateDestroy1000x: HandleCount {handlesBefore} -> {handlesAfter} (delta={handleDelta}), " +
            $"PrivateMemorySize64 {privateBytesBefore:N0} -> {privateBytesAfter:N0} (delta={privateBytesDelta:N0} bytes / {privateBytesDelta / (1024.0 * 1024.0):F3} MB)"));

        const long maxPrivateBytesDelta = 5L * 1024 * 1024;
        Assert.True(
            handleDelta <= 5,
            $"Expected HandleCount delta <= 5, got {handleDelta} ({handlesBefore} -> {handlesAfter}).");
        Assert.True(
            privateBytesDelta < maxPrivateBytesDelta,
            $"Expected PrivateMemorySize64 delta < 5 MB, got {privateBytesDelta:N0} bytes ({privateBytesBefore:N0} -> {privateBytesAfter:N0}).");
    }

    [Fact]
    public unsafe void DoubleBuffer1080p_Concurrent60Sec_ZeroTornFrames()
    {
        int stressSeconds = 60;
        string? envDuration = Environment.GetEnvironmentVariable("WAVESTUDIO_PROTO_STRESS_SEC");
        if (!string.IsNullOrWhiteSpace(envDuration) && int.TryParse(envDuration, out int parsedSec) && parsedSec > 0)
        {
            stressSeconds = parsedSec;
        }

        const int width = 1920;
        const int height = 1080;
        const int expectedStride = width * 4;

        WsEngineConfig cfg = WsEngineConfig.CreateDefault();
        Assert.Equal(WsStatus.Ok, NativeMethods.CreateEngine(in cfg, out EngineSafeHandle engine));

        using (engine)
        using (PreviewFramePool pool = new())
        {
            bool stop = false;
            long renderedFrames = 0;
            long verifiedFrames = 0;
            long tornFrames = 0;
            Exception? writerError = null;
            Exception? readerError = null;

            Thread writerThread = new(() =>
            {
                try
                {
                    long frameIndex = 0;
                    while (!Volatile.Read(ref stop))
                    {
                        pool.AcquireBackBuffer(width, height, out nint ptr, out nuint len);
                        if (((nuint)ptr & 15u) != 0)
                        {
                            throw new InvalidOperationException($"Back buffer pointer 0x{ptr:X} is not 16-byte aligned.");
                        }

                        long timeUs = frameIndex * 16_667L;
                        WsStatus status = NativeMethods.PreviewRenderFrame(
                            engine,
                            timeUs,
                            (uint)width,
                            (uint)height,
                            (byte*)ptr,
                            len,
                            out uint stride,
                            out WsFrameMetadata meta);

                        if (status != WsStatus.Ok)
                        {
                            throw new InvalidOperationException($"PreviewRenderFrame failed: {status} ({NativeMethods.GetLastError()})");
                        }

                        if (stride != expectedStride || meta.RenderedTimeUs != timeUs || meta.Flags != FrameFlagSentinel)
                        {
                            throw new InvalidOperationException(
                                $"Unexpected metadata: stride={stride}, timeUs={meta.RenderedTimeUs} (expected {timeUs}), flags={meta.Flags}.");
                        }

                        pool.SwapBuffers(width, height, (int)stride, in meta);
                        Interlocked.Increment(ref renderedFrames);
                        frameIndex++;
                    }
                }
                catch (Exception ex)
                {
                    writerError = ex;
                    Volatile.Write(ref stop, true);
                }
            })
            {
                IsBackground = true,
                Name = "ProtoA-1080p-Writer",
            };

            long lastSeenGeneration = 0;
            Thread readerThread = new(() =>
            {
                try
                {
                    while (!Volatile.Read(ref stop))
                    {
                        bool read = pool.TryCopyFrontIfNewer(ref lastSeenGeneration, (pixels, w, h, stride, in meta) =>
                        {
                            if (w != width ||
                                h != height ||
                                stride != expectedStride ||
                                meta.Flags != FrameFlagSentinel ||
                                !VerifySentinelFrame(pixels, w, h, stride, meta.RenderedTimeUs))
                            {
                                Interlocked.Increment(ref tornFrames);
                            }
                            else
                            {
                                Interlocked.Increment(ref verifiedFrames);
                            }
                        });

                        if (!read)
                        {
                            Thread.Yield();
                        }
                    }
                }
                catch (Exception ex)
                {
                    readerError = ex;
                    Volatile.Write(ref stop, true);
                }
            })
            {
                IsBackground = true,
                Name = "ProtoA-1080p-Reader",
            };

            Stopwatch sw = Stopwatch.StartNew();
            writerThread.Start();
            readerThread.Start();

            TimeSpan targetDuration = TimeSpan.FromSeconds(stressSeconds);
            while (sw.Elapsed < targetDuration && !Volatile.Read(ref stop))
            {
                TimeSpan remaining = targetDuration - sw.Elapsed;
                int sleepMs = (int)Math.Min(100, Math.Max(1, remaining.TotalMilliseconds));
                Thread.Sleep(sleepMs);
            }

            Volatile.Write(ref stop, true);
            writerThread.Join();
            readerThread.Join();
            sw.Stop();

            // Verify the final front frame if it was swapped right before reader exited
            pool.TryCopyFrontIfNewer(ref lastSeenGeneration, (pixels, w, h, stride, in meta) =>
            {
                if (w != width ||
                    h != height ||
                    stride != expectedStride ||
                    meta.Flags != FrameFlagSentinel ||
                    !VerifySentinelFrame(pixels, w, h, stride, meta.RenderedTimeUs))
                {
                    Interlocked.Increment(ref tornFrames);
                }
                else
                {
                    Interlocked.Increment(ref verifiedFrames);
                }
            });

            double elapsedSec = sw.Elapsed.TotalSeconds;
            _output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"DoubleBuffer1080p ({stressSeconds}s target, {elapsedSec:F2}s actual): " +
                $"renderedFrames={renderedFrames:N0} ({renderedFrames / elapsedSec:F1} fps), " +
                $"verifiedFrames={verifiedFrames:N0} ({verifiedFrames / elapsedSec:F1} fps), " +
                $"tornFrames={tornFrames}, poolAllocations={pool.AllocationCount}"));

            Assert.Null(writerError);
            Assert.Null(readerError);
            Assert.Equal(0, tornFrames);
            Assert.True(renderedFrames > 0, "Writer must render at least one frame.");
            Assert.True(verifiedFrames > 0, "Reader must verify at least one frame.");
            Assert.Equal(2, pool.AllocationCount);
        }
    }

    [Fact]
    public unsafe void ResizeMidStreamAndUndersizedBuffer_ReturnBufferTooSmall()
    {
        WsEngineConfig cfg = WsEngineConfig.CreateDefault();
        Assert.Equal(WsStatus.Ok, NativeMethods.CreateEngine(in cfg, out EngineSafeHandle engine));

        using (engine)
        {
            // Part 1: Undersized buffer (len = 100) must return BufferTooSmall and write zero bytes out-of-bounds
            byte[] undersizedWithCanary = new byte[128];
            Array.Fill(undersizedWithCanary, (byte)0xA5);

            fixed (byte* ptr = undersizedWithCanary)
            {
                WsStatus smallStatus = NativeMethods.PreviewRenderFrame(
                    engine,
                    987_654L,
                    1920u,
                    1080u,
                    ptr,
                    100u,
                    out uint _,
                    out WsFrameMetadata _);

                Assert.Equal(WsStatus.BufferTooSmall, smallStatus);
                Assert.False(string.IsNullOrWhiteSpace(NativeMethods.GetLastError()));
            }

            for (int i = 0; i < undersizedWithCanary.Length; i++)
            {
                Assert.Equal((byte)0xA5, undersizedWithCanary[i]);
            }

            // Part 2: Concurrent dynamic resize 960x540 <-> 1920x1080 across concurrent swaps
            using PreviewFramePool pool = new();
            Assert.False(pool.TryCopyFront((_, _, _, _) => { }));
            bool stop = false;
            long rendered540p = 0;
            long rendered1080p = 0;
            long verified540p = 0;
            long verified1080p = 0;
            long tornFrames = 0;
            Exception? writerError = null;
            Exception? readerError = null;

            Thread writerThread = new(() =>
            {
                try
                {
                    long frameIndex = 0;
                    // Run enough cycles to exercise grow (0 -> 540p -> 1080p), shrink (1080p -> 540p), and regrow (540p -> 1080p)
                    while (!Volatile.Read(ref stop))
                    {
                        bool use1080p = ((frameIndex / 6) % 2) == 1;
                        int w = use1080p ? 1920 : 960;
                        int h = use1080p ? 1080 : 540;

                        pool.AcquireBackBuffer(w, h, out nint ptr, out nuint len);
                        if (((nuint)ptr & 15u) != 0)
                        {
                            throw new InvalidOperationException($"Back buffer pointer 0x{ptr:X} is not 16-byte aligned.");
                        }

                        long timeUs = frameIndex * 33_333L;
                        WsStatus status = NativeMethods.PreviewRenderFrame(
                            engine,
                            timeUs,
                            (uint)w,
                            (uint)h,
                            (byte*)ptr,
                            len,
                            out uint stride,
                            out WsFrameMetadata meta);

                        if (status != WsStatus.Ok)
                        {
                            throw new InvalidOperationException($"PreviewRenderFrame({w}x{h}) failed: {status} ({NativeMethods.GetLastError()})");
                        }

                        pool.SwapBuffers(w, h, (int)stride, in meta);

                        if (use1080p)
                        {
                            Interlocked.Increment(ref rendered1080p);
                        }
                        else
                        {
                            Interlocked.Increment(ref rendered540p);
                        }

                        frameIndex++;
                    }
                }
                catch (Exception ex)
                {
                    writerError = ex;
                    Volatile.Write(ref stop, true);
                }
            })
            {
                IsBackground = true,
                Name = "ProtoA-Resize-Writer",
            };

            long lastSeenGeneration = 0;
            Thread readerThread = new(() =>
            {
                try
                {
                    while (!Volatile.Read(ref stop))
                    {
                        bool read = pool.TryCopyFrontIfNewer(ref lastSeenGeneration, (pixels, w, h, stride, in meta) =>
                        {
                            bool validDims = (w == 960 && h == 540) || (w == 1920 && h == 1080);
                            if (!validDims ||
                                stride != w * 4 ||
                                meta.Flags != FrameFlagSentinel ||
                                !VerifySentinelFrame(pixels, w, h, stride, meta.RenderedTimeUs))
                            {
                                Interlocked.Increment(ref tornFrames);
                            }
                            else if (w == 960)
                            {
                                Interlocked.Increment(ref verified540p);
                            }
                            else
                            {
                                Interlocked.Increment(ref verified1080p);
                            }
                        });

                        if (!read)
                        {
                            Thread.Yield();
                        }
                    }
                }
                catch (Exception ex)
                {
                    readerError = ex;
                    Volatile.Write(ref stop, true);
                }
            })
            {
                IsBackground = true,
                Name = "ProtoA-Resize-Reader",
            };

            Stopwatch sw = Stopwatch.StartNew();
            writerThread.Start();
            readerThread.Start();

            // Run at least 2 seconds and until both resolutions are verified multiple times (with 10s safety cap)
            while (sw.Elapsed < TimeSpan.FromSeconds(10) && !Volatile.Read(ref stop))
            {
                if (sw.Elapsed >= TimeSpan.FromSeconds(2) &&
                    Volatile.Read(ref verified540p) >= 10 &&
                    Volatile.Read(ref verified1080p) >= 10)
                {
                    break;
                }

                Thread.Sleep(25);
            }

            Volatile.Write(ref stop, true);
            writerThread.Join();
            readerThread.Join();

            _output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"ResizeMidStream: rendered(540p={rendered540p}, 1080p={rendered1080p}), " +
                $"verified(540p={verified540p}, 1080p={verified1080p}), tornFrames={tornFrames}, " +
                $"allocations={pool.AllocationCount}, frontCap={pool.FrontCapacityBytes:N0}, backCap={pool.BackCapacityBytes:N0}"));

            // Also verify the simple FramePresenter overload returns the last valid frame cleanly
            bool presentedFinal = pool.TryCopyFront((pixels, w, h, stride) =>
            {
                Assert.True((w == 960 && h == 540) || (w == 1920 && h == 1080));
                Assert.Equal(w * 4, stride);
                Assert.Equal(stride * h, pixels.Length);
            });
            Assert.True(presentedFinal);

            Assert.Null(writerError);
            Assert.Null(readerError);
            Assert.Equal(0, tornFrames);
            Assert.True(verified540p > 0, "Reader must verify at least one 960x540 frame.");
            Assert.True(verified1080p > 0, "Reader must verify at least one 1920x1080 frame.");
            // Grow-only policy: 2 initial allocations at 540p + 2 grow allocations at 1080p = at most 4 total allocations
            Assert.InRange(pool.AllocationCount, 2, 4);
            Assert.Equal((nuint)(1920 * 1080 * 4), pool.FrontCapacityBytes);
            Assert.Equal((nuint)(1920 * 1080 * 4), pool.BackCapacityBytes);
        }
    }

    [Fact]
    public unsafe void NullPointerAndRustPanic_PropagateToSerilogWithoutCrash()
    {
        // Null cfg pointer must return NullPointer without crashing
        WsStatus nullCfgStatus = NativeMethods.EngineCreate(null, out nint rawNullHandle);
        Assert.Equal(WsStatus.NullPointer, nullCfgStatus);
        Assert.Equal(nint.Zero, rawNullHandle);
        Assert.False(string.IsNullOrWhiteSpace(NativeMethods.GetLastError()));

        string tempLogPath = Path.Combine(
            Path.GetTempPath(),
            $"wavestudio-proto-a-panic-{Guid.NewGuid():N}.log");
        CollectingLogEventSink memorySink = new();

        Logger serilog = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Sink(memorySink)
            .WriteTo.File(tempLogPath)
            .CreateLogger();

        WsStatus clearCallbackStatus = WsStatus.InvalidArgument;

        try
        {
            s_nativeSerilog = serilog;
            Assert.Equal(WsStatus.Ok, NativeMethods.SetLogCallback(&ForwardNativeLogToSerilog));

            WsEngineConfig cfg = WsEngineConfig.CreateDefault();
            Assert.Equal(WsStatus.Ok, NativeMethods.CreateEngine(in cfg, out EngineSafeHandle engine));

            using (engine)
            {
                WsStatus panicStatus = NativeMethods.DebugTriggerPanic(engine);
                Assert.Equal(WsStatus.InternalPanic, panicStatus);

                string lastError = NativeMethods.GetLastError();
                Assert.Contains("prototype panic test", lastError, StringComparison.Ordinal);

                // CLR and native DLL must remain healthy after caught Rust panic
                Assert.Equal(1u, NativeMethods.GetAbiVersion());
            }
        }
        finally
        {
            clearCallbackStatus = NativeMethods.SetLogCallback(null);
            s_nativeSerilog = null;
            serilog.Dispose();
        }

        // After clearing the callback with null, subsequent native errors must not crash or invoke the cleared callback
        Assert.Equal(WsStatus.NullPointer, NativeMethods.EngineCreate(null, out nint postClearHandle));
        Assert.Equal(nint.Zero, postClearHandle);

        try
        {
            Assert.Equal(WsStatus.Ok, clearCallbackStatus);

            Assert.Contains(
                memorySink.Events,
                e => e.Level == LogEventLevel.Error &&
                     e.RenderMessage().Contains("prototype panic test", StringComparison.Ordinal));

            Assert.True(File.Exists(tempLogPath), $"Expected Serilog file sink output at {tempLogPath}");
            string fileLogText = File.ReadAllText(tempLogPath);
            Assert.Contains("prototype panic test", fileLogText, StringComparison.Ordinal);

            _output.WriteLine($"Captured panic in Serilog memory + file sink ({tempLogPath}).");
        }
        finally
        {
            if (File.Exists(tempLogPath))
            {
                File.Delete(tempLogPath);
            }
        }
    }

    private static unsafe bool VerifySentinelFrame(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int stride,
        long timeUs)
    {
        if (width <= 0 || height <= 0 || stride < width * 4 || stride < 4)
        {
            return false;
        }

        int expectedBytes = checked(stride * height);
        if (pixels.Length < expectedBytes)
        {
            return false;
        }

        int payloadLen = stride - 4;
        uint timeSeed = unchecked((uint)timeUs ^ (uint)(timeUs >> 32));

        fixed (byte* basePtr = pixels)
        {
            for (uint row = 0; row < (uint)height; row++)
            {
                byte* rowPtr = basePtr + (nint)(row * (uint)stride);
                uint hash = 0x811C_9DC5u ^ row ^ timeSeed;

                unchecked
                {
                    for (int i = 0; i < payloadLen; i++)
                    {
                        hash ^= rowPtr[i];
                        hash *= 0x0100_0193u;
                    }
                }

                uint stored = BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(rowPtr + payloadLen, 4));
                if (stored != hash)
                {
                    return false;
                }
            }
        }

        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void ForwardNativeLogToSerilog(int level, byte* targetPtr, byte* messagePtr)
    {
        try
        {
            ILogger? logger = s_nativeSerilog;
            if (logger is null)
            {
                return;
            }

            string target = targetPtr is null
                ? string.Empty
                : (Marshal.PtrToStringUTF8((nint)targetPtr) ?? string.Empty);
            string message = messagePtr is null
                ? string.Empty
                : (Marshal.PtrToStringUTF8((nint)messagePtr) ?? string.Empty);

            LogEventLevel serilogLevel = level switch
            {
                <= 1 => LogEventLevel.Debug,
                2 => LogEventLevel.Information,
                3 => LogEventLevel.Warning,
                _ => LogEventLevel.Error,
            };

            logger.Write(serilogLevel, "[Source=RustEngine] [{Target}] {Message}", target, message);
        }
        catch
        {
            // Never allow managed exceptions to cross an UnmanagedCallersOnly boundary.
        }
    }

    private sealed class CollectingLogEventSink : ILogEventSink
    {
        public ConcurrentQueue<LogEvent> Events { get; } = new();

        public void Emit(LogEvent logEvent)
        {
            Events.Enqueue(logEvent);
        }
    }
}
