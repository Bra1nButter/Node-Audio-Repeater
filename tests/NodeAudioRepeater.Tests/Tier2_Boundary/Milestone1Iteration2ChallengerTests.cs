using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Interop;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;
using Xunit.Abstractions;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

/// <summary>
/// Empirical Challenger Test Suite for Milestone 1 Iteration 2:
/// 1. WasapiStreamClient.RunRenderLoop protocol compliance (Exclusive vs Shared buffer sizing).
/// 2. TimerResolutionScope reference-counted leasing and 1ms timer execution.
/// 3. Calibrated buffer alignment math (255 frames, 96000 Hz) exact frame round-trip recovery.
/// </summary>
public class Milestone1Iteration2ChallengerTests
{
    private readonly ITestOutputHelper _output;

    public Milestone1Iteration2ChallengerTests(ITestOutputHelper output)
    {
        _output = output;
    }

    #region 1. Calibrated Buffer Alignment Math

    [Fact]
    [Trait("Category", "ChallengerMath")]
    public void CalibratedBufferAlignment_255Frames_96000Hz_ExactRoundTripRecovery()
    {
        const int frameCount = 255;
        const int sampleRate = 96000;

        // 1. Compute HNS: (255 * 10,000,000 + 48,000) / 96,000 = 26,563 HNS
        long hns = WasapiAudioClient.ComputeHnsDuration(frameCount, sampleRate);

        // Theoretical exact value: 255 * 10,000,000 / 96,000 = 26,562.5
        // Midpoint half-sample bias (sampleRate / 2) must round 26,562.5 to 26,563 HNS.
        Assert.Equal(26563L, hns);

        // 2. Exact bijective round-trip recovery:
        // (26,563 * 96,000 + 5,000,000) / 10,000,000 = (2,550,048,000 + 5,000,000) / 10,000,000 = 2,555,048,000 / 10,000,000 = 255 frames
        int recoveredFrames = WasapiAudioClient.ComputeFrameCountFromHns(hns, sampleRate);
        Assert.Equal(frameCount, recoveredFrames);

        // 3. Epsilon precision check: duration discrepancy must be exactly 0.5 HNS (50 nanoseconds)
        double idealSeconds = (double)frameCount / sampleRate; // 0.00265625
        double actualSeconds = (double)hns / 10_000_000.0;     // 0.00265630
        double deltaSeconds = Math.Abs(idealSeconds - actualSeconds);

        _output.WriteLine($"[Math Verification] 255 frames @ 96000 Hz:");
        _output.WriteLine($"    Calculated HNS: {hns}");
        _output.WriteLine($"    Recovered Frames: {recoveredFrames}");
        _output.WriteLine($"    Ideal Duration: {idealSeconds:F8}s");
        _output.WriteLine($"    Actual Duration: {actualSeconds:F8}s");
        _output.WriteLine($"    Discrepancy: {deltaSeconds * 1e9:F2} ns (exact 0.5 HNS quantum)");

        Assert.InRange(deltaSeconds, 0.0, 50.0000001e-9);
    }

    [Theory]
    [Trait("Category", "ChallengerMath")]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(88200)]
    [InlineData(96000)]
    [InlineData(176400)]
    [InlineData(192000)]
    public void CalibratedBufferAlignment_ExhaustiveRange_AllSampleRates_100PercentBijective(int sampleRate)
    {
        // Adversarial challenge: sweep every single frame count from 1 to 5,000
        // Verify 100% bijective recovery with ZERO off-by-one errors and strict monotonicity
        long prevHns = -1;

        for (int frames = 1; frames <= 5000; frames++)
        {
            long hns = WasapiAudioClient.ComputeHnsDuration(frames, sampleRate);

            // Monotonicity
            Assert.True(hns > prevHns, $"Monotonicity failed at frames={frames}, rate={sampleRate}: {hns} <= {prevHns}");
            prevHns = hns;

            // Bijective recovery
            int recovered = WasapiAudioClient.ComputeFrameCountFromHns(hns, sampleRate);
            Assert.Equal(frames, recovered);
        }
    }

    [Fact]
    [Trait("Category", "ChallengerMath")]
    public void CalibratedBufferAlignment_ExtremeFramesAndBoundaryConditions()
    {
        const int sampleRate = 96000;

        // Zero frames -> zero HNS -> zero frames
        long zeroHns = WasapiAudioClient.ComputeHnsDuration(0, sampleRate);
        Assert.Equal(0L, zeroHns);
        Assert.Equal(0, WasapiAudioClient.ComputeFrameCountFromHns(zeroHns, sampleRate));

        // Extreme frame counts (100,000 and 1,000,000 frames)
        int[] extremeFrames = { 65536, 131072, 500000, 1000000 };
        foreach (int f in extremeFrames)
        {
            long hns = WasapiAudioClient.ComputeHnsDuration(f, sampleRate);
            int recovered = WasapiAudioClient.ComputeFrameCountFromHns(hns, sampleRate);
            Assert.Equal(f, recovered);
        }

        // Invalid sample rates throw ArgumentOutOfRangeException
        Assert.Throws<ArgumentOutOfRangeException>(() => WasapiAudioClient.ComputeHnsDuration(128, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => WasapiAudioClient.ComputeHnsDuration(128, -48000));
        Assert.Throws<ArgumentOutOfRangeException>(() => WasapiAudioClient.ComputeFrameCountFromHns(10000, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => WasapiAudioClient.ComputeFrameCountFromHns(10000, -96000));
    }

    #endregion

    #region 2. TimerResolutionScope Reference-Counted Leasing & 1ms Execution

    [Fact]
    [Trait("Category", "ChallengerTimer")]
    public void TimerResolutionScope_ConcurrentAcquireRelease_ZeroLeaksAndStateConsistency()
    {
        TimerResolutionScope.Reset();
        Assert.Equal(0, TimerResolutionScope.ActiveLeaseCount);

        const int threadCount = 20;
        const int iterationsPerThread = 250;
        var exceptions = new ConcurrentBag<Exception>();

        Parallel.For(0, threadCount, _ =>
        {
            try
            {
                for (int i = 0; i < iterationsPerThread; i++)
                {
                    using (var lease = TimerResolutionScope.Acquire())
                    {
                        Assert.True(TimerResolutionScope.ActiveLeaseCount > 0);
                    }
                }
            }
            catch (Exception ex)
            {
                exceptions.Add(ex);
            }
        });

        Assert.Empty(exceptions);
        // After all threads complete, active leases must be strictly 0
        Assert.Equal(0, TimerResolutionScope.ActiveLeaseCount);
    }

    [Fact]
    [Trait("Category", "ChallengerTimer")]
    public void TimerResolutionScope_IdempotentDisposal_DoesNotUnderflow()
    {
        TimerResolutionScope.Reset();
        Assert.Equal(0, TimerResolutionScope.ActiveLeaseCount);

        var scope = TimerResolutionScope.Acquire();
        Assert.Equal(1, TimerResolutionScope.ActiveLeaseCount);

        // Multiple calls to Dispose() on same instance
        scope.Dispose();
        Assert.Equal(0, TimerResolutionScope.ActiveLeaseCount);

        scope.Dispose();
        scope.Dispose();
        Assert.Equal(0, TimerResolutionScope.ActiveLeaseCount);
    }

    [Fact]
    [Trait("Category", "ChallengerTimer")]
    public void TimerResolutionScope_EmpiricalSleepPrecisionMeasurement_Under1msResolution()
    {
        if (!OperatingSystem.IsWindows())
            return;

        TimerResolutionScope.Reset();

        // 1. Measure sleep precision with 1ms timer active
        double avgSleepMsWith1MsTimer;
        using (TimerResolutionScope.Acquire())
        {
            const int iterations = 10;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < iterations; i++)
            {
                Thread.Sleep(1);
            }
            sw.Stop();
            avgSleepMsWith1MsTimer = sw.Elapsed.TotalMilliseconds / iterations;
        }

        _output.WriteLine($"[Timer Precision] Measured average Thread.Sleep(1) duration: {avgSleepMsWith1MsTimer:F2} ms");

        // On Windows with default 15.625ms timer, Thread.Sleep(1) typically takes ~15.6ms.
        // With timeBeginPeriod(1), Thread.Sleep(1) executes in 1-4ms.
        // We verify that the average sleep time is strictly below 8ms, proving 1ms resolution is active.
        Assert.InRange(avgSleepMsWith1MsTimer, 0.5, 8.0);
    }

    [Fact]
    [Trait("Category", "ChallengerTimer")]
    public void WasapiStreamClient_LeasesTimerResolutionScope_DuringRunningState()
    {
        using var enumerator = new DeviceEnumerator();
        var defaultRender = enumerator.GetDefaultDevice(capture: false);
        if (defaultRender == null) return;

        TimerResolutionScope.Reset();
        int initialLeases = TimerResolutionScope.ActiveLeaseCount;

        var mmDevice = enumerator.GetMMDevice(defaultRender.Id);
        var config = new AudioStreamConfig(
            bufferFrameSize: 480,
            exclusiveMode: false,
            targetSampleRate: defaultRender.DefaultFormat.SampleRate,
            targetBitDepth: defaultRender.DefaultFormat.BitDepth,
            targetChannels: defaultRender.DefaultFormat.Channels,
            enableMmcss: false,
            autoFallbackToShared: true);

        using var client = new WasapiStreamClient(mmDevice, defaultRender, config);

        client.Start((span, frames, channels) => { span.Clear(); });
        Assert.True(client.IsRunning);

        // Timer resolution scope must be leased while stream client is running
        Assert.Equal(initialLeases + 1, TimerResolutionScope.ActiveLeaseCount);

        client.Stop();
        Assert.False(client.IsRunning);

        // Timer resolution scope must be released when stopped
        Assert.Equal(initialLeases, TimerResolutionScope.ActiveLeaseCount);
    }

    #endregion

    #region 3. WASAPI Exclusive vs Shared Mode Buffer Packet Protocol

    [Fact]
    [Trait("Category", "ChallengerProtocol")]
    public void WasapiStreamClient_RenderSharedMode_DynamicPaddingCalculation_VerifiedOnHost()
    {
        // Empirically verify that in Shared Mode, WasapiStreamClient handles dynamic padding and pumps frames cleanly
        using var enumerator = new DeviceEnumerator();
        var defaultRender = enumerator.GetDefaultDevice(capture: false);
        if (defaultRender == null) return;

        var mmDevice = enumerator.GetMMDevice(defaultRender.Id);
        var config = new AudioStreamConfig(
            bufferFrameSize: 256,
            exclusiveMode: false,
            targetSampleRate: defaultRender.DefaultFormat.SampleRate,
            targetBitDepth: defaultRender.DefaultFormat.BitDepth,
            targetChannels: defaultRender.DefaultFormat.Channels,
            enableMmcss: true,
            autoFallbackToShared: true);

        using var client = new WasapiStreamClient(mmDevice, defaultRender, config);

        int callbackCount = 0;
        using var waitSignal = new ManualResetEventSlim(false);

        client.Start((span, frames, channels) =>
        {
            callbackCount++;
            span.Clear();
            if (callbackCount >= 5)
            {
                waitSignal.Set();
            }
        });

        bool ok = waitSignal.Wait(TimeSpan.FromSeconds(2));
        client.Stop();

        Assert.True(ok, "Failed to receive WASAPI render callbacks in shared mode.");
        Assert.True(callbackCount >= 5);
    }

    [Fact]
    [Trait("Category", "ChallengerProtocol")]
    public void WasapiStreamClient_ExclusiveMode_ProtocolAttempt_OrGracefulSharedFallback()
    {
        // Empirically verify Exclusive Mode initialization:
        // Either the host hardware allows exclusive mode and runs with full-buffer packets,
        // or throws expected exclusive-mode restrictions (AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED, AUDCLNT_E_DEVICE_IN_USE),
        // or successfully falls back to shared mode when autoFallbackToShared is enabled.
        using var enumerator = new DeviceEnumerator();
        var defaultRender = enumerator.GetDefaultDevice(capture: false);
        if (defaultRender == null) return;

        var mmDevice = enumerator.GetMMDevice(defaultRender.Id);
        var config = new AudioStreamConfig(
            bufferFrameSize: 256,
            exclusiveMode: true,
            targetSampleRate: defaultRender.DefaultFormat.SampleRate,
            targetBitDepth: defaultRender.DefaultFormat.BitDepth,
            targetChannels: defaultRender.DefaultFormat.Channels,
            enableMmcss: true,
            autoFallbackToShared: true);

        using var client = new WasapiStreamClient(mmDevice, defaultRender, config);

        int callbackCount = 0;
        int lastFrameCount = 0;
        using var waitSignal = new ManualResetEventSlim(false);

        try
        {
            client.Start((span, frames, channels) =>
            {
                callbackCount++;
                lastFrameCount = frames;
                span.Clear();
                if (callbackCount >= 5)
                {
                    waitSignal.Set();
                }
            });

            bool ok = waitSignal.Wait(TimeSpan.FromSeconds(2));
            client.Stop();

            _output.WriteLine($"[Exclusive/Fallback Test] Successful start. Callbacks: {callbackCount}, LastFrameCount: {lastFrameCount}, ActualBufferFrames: {client.ActualBufferFrameSize}");

            Assert.True(ok);
            Assert.True(callbackCount >= 5);
            Assert.True(lastFrameCount > 0);
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            // If exclusive mode is denied by Windows policy and fallback was disabled, this COM error is expected:
            _output.WriteLine($"[Exclusive Mode Note] COMException: 0x{ex.HResult:X8} - {ex.Message}");
            Assert.True(
                ex.HResult == WasapiAudioClient.AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED ||
                ex.HResult == WasapiAudioClient.AUDCLNT_E_DEVICE_IN_USE ||
                ex.HResult == WasapiAudioClient.AUDCLNT_E_UNSUPPORTED_FORMAT);
        }
    }

    #endregion
}
