using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

public class Milestone1ChallengerStressTests
{
    #region 1. BufferConverter Extreme Buffer Lengths & Formats

    [Theory]
    [Trait("Category", "Challenger")]
    [InlineData(1, 1, 16)]
    [InlineData(1, 2, 24)]
    [InlineData(1, 8, 32)]
    [InlineData(65, 1, 16)]
    [InlineData(65, 2, 24)]
    [InlineData(127, 2, 16)]
    [InlineData(127, 6, 24)]
    [InlineData(255, 2, 32)]
    [InlineData(255, 8, 16)]
    [InlineData(1000, 2, 16)]
    [InlineData(1000, 2, 24)]
    [InlineData(1000, 2, 32)]
    [InlineData(8192, 2, 16)]
    [InlineData(8192, 2, 24)]
    [InlineData(8192, 2, 32)]
    [InlineData(65536, 2, 16)]
    [InlineData(65536, 2, 32)]
    public void BufferConverter_ExtremeBufferLengths_RoundTripIntegrity(int frameCount, int channelCount, int bitDepth)
    {
        int totalSamples = frameCount * channelCount;
        int bytesPerSample = bitDepth / 8;
        int totalBytes = totalSamples * bytesPerSample;

        float[] source = new float[totalSamples];
        var rng = new Random(42 + frameCount + bitDepth);
        for (int i = 0; i < totalSamples; i++)
        {
            source[i] = (float)(rng.NextDouble() * 2.0 - 1.0); // [-1.0, 1.0]
        }

        byte[] rawBytes = new byte[totalBytes];
        float[] destination = new float[totalSamples];

        var encoding = bitDepth == 32 ? AudioEncoding.IeeeFloat : AudioEncoding.Pcm;

        BufferConverter.ConvertFromFloat32(source, rawBytes, frameCount, channelCount, bitDepth, encoding);
        BufferConverter.ConvertToFloat32(rawBytes, destination, frameCount, channelCount, bitDepth, encoding);

        if (bitDepth == 32)
        {
            for (int i = 0; i < totalSamples; i++)
            {
                Assert.Equal(source[i], destination[i]);
            }
        }
        else if (bitDepth == 16)
        {
            for (int i = 0; i < totalSamples; i++)
            {
                // Max quantization error for 16-bit PCM is 1 / 32768 approx 0.000031f
                Assert.InRange(Math.Abs(source[i] - destination[i]), 0.0f, 0.0001f);
            }
        }
        else if (bitDepth == 24)
        {
            for (int i = 0; i < totalSamples; i++)
            {
                // Max quantization error for 24-bit PCM is 1 / 8388608 approx 1.2e-7
                Assert.InRange(Math.Abs(source[i] - destination[i]), 0.0f, 0.000002f);
            }
        }
    }

    [Fact]
    [Trait("Category", "Challenger")]
    public void BufferConverter_ZeroFrames_ThrowsArgumentNullExceptionWhenSpanIsEmpty()
    {
        // When frameCount is 0, destination byte span is empty.
        // In C#, fixed(byte* p = emptySpan) yields IntPtr.Zero.
        // BufferConverter validates destinationPointer != IntPtr.Zero, thus throwing ArgumentNullException.
        float[] source = Array.Empty<float>();
        byte[] emptyBytes = Array.Empty<byte>();

        Assert.Throws<ArgumentNullException>(() =>
            BufferConverter.ConvertFromFloat32(source, emptyBytes, 0, 2, 16, AudioEncoding.Pcm));

        Assert.Throws<ArgumentNullException>(() =>
            BufferConverter.ConvertToFloat32(emptyBytes, source, 0, 2, 16, AudioEncoding.Pcm));
    }

    [Fact]
    [Trait("Category", "Challenger")]
    public void BufferConverter_Pcm16_ExhaustiveAll65536ValuesBijective()
    {
        // Empirically verify that every 16-bit integer rounds trip perfectly without any off-by-one or distortion
        int totalValues = 65536;
        short[] originalShorts = new short[totalValues];
        for (int i = 0; i < totalValues; i++)
        {
            originalShorts[i] = (short)(i - 32768);
        }

        float[] floatBuffer = new float[totalValues];
        short[] reconstructedShorts = new short[totalValues];

        unsafe
        {
            fixed (short* pOrig = originalShorts)
            fixed (float* pFloat = floatBuffer)
            fixed (short* pRecon = reconstructedShorts)
            {
                BufferConverter.ConvertToFloat32((IntPtr)pOrig, new Span<float>(pFloat, totalValues), totalValues, 1, 16, AudioEncoding.Pcm);
                BufferConverter.ConvertFromFloat32(new ReadOnlySpan<float>(pFloat, totalValues), (IntPtr)pRecon, totalValues, 1, 16, AudioEncoding.Pcm);
            }
        }

        for (int i = 0; i < totalValues; i++)
        {
            Assert.Equal(originalShorts[i], reconstructedShorts[i]);
        }
    }

    #endregion

    #region 2. BufferConverter Boundary Amplitudes, Saturation & Clipping

    [Fact]
    [Trait("Category", "Challenger")]
    public void BufferConverter_NegativeAndExtremeAmplitudes_Pcm16_ClampsSymmetrically()
    {
        float[] testAmplitudes =
        {
            -1000.0f, -50.0f, -2.0f, -1.5f, -1.0001f, -1.0f,
            -0.99999f, -0.5f, 0.0f, 0.5f, 0.99999f, 1.0f,
            1.0001f, 1.5f, 2.0f, 50.0f, 1000.0f,
            float.MinValue, float.MaxValue
        };

        byte[] raw = new byte[testAmplitudes.Length * 2];
        float[] reconstructed = new float[testAmplitudes.Length];

        BufferConverter.ConvertFromFloat32(testAmplitudes, raw, testAmplitudes.Length, 1, 16, AudioEncoding.Pcm);
        BufferConverter.ConvertToFloat32(raw, reconstructed, testAmplitudes.Length, 1, 16, AudioEncoding.Pcm);

        // Clamping checks:
        // All values <= -1.0f must clamp to exactly -1.0f (-32768)
        for (int i = 0; i <= 5; i++)
        {
            Assert.Equal(-1.0f, reconstructed[i]);
        }

        // Zero remains zero
        Assert.Equal(0.0f, reconstructed[8]);

        // All values >= 1.0f must clamp to 32767 / 32768 (~0.9999695f)
        for (int i = 11; i < testAmplitudes.Length - 2; i++)
        {
            Assert.InRange(reconstructed[i], 0.99996f, 0.99997f);
        }

        // float.MinValue must clamp to -1.0f
        Assert.Equal(-1.0f, reconstructed[^2]);

        // float.MaxValue must clamp to max positive
        Assert.InRange(reconstructed[^1], 0.99996f, 0.99997f);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    public void BufferConverter_NegativeAndExtremeAmplitudes_Pcm24_ClampsSymmetrically()
    {
        float[] testAmplitudes =
        {
            -1000.0f, -50.0f, -2.0f, -1.000001f, -1.0f,
            0.0f, 1.0f, 1.000001f, 2.0f, 50.0f, 1000.0f,
            float.MinValue, float.MaxValue
        };

        byte[] raw = new byte[testAmplitudes.Length * 3];
        float[] reconstructed = new float[testAmplitudes.Length];

        BufferConverter.ConvertFromFloat32(testAmplitudes, raw, testAmplitudes.Length, 1, 24, AudioEncoding.Pcm);
        BufferConverter.ConvertToFloat32(raw, reconstructed, testAmplitudes.Length, 1, 24, AudioEncoding.Pcm);

        // Values <= -1.0f clamp to -1.0f (-8388608)
        for (int i = 0; i <= 4; i++)
        {
            Assert.Equal(-1.0f, reconstructed[i]);
        }

        Assert.Equal(0.0f, reconstructed[5]);

        // Values >= 1.0f clamp to 8388607 / 8388608 (~0.99999988f)
        for (int i = 6; i < testAmplitudes.Length - 2; i++)
        {
            Assert.InRange(reconstructed[i], 0.999999f, 1.0f);
        }

        Assert.Equal(-1.0f, reconstructed[^2]);
        Assert.InRange(reconstructed[^1], 0.999999f, 1.0f);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    public void BufferConverter_Pcm24_ExhaustiveSignBitTest()
    {
        // Test key 24-bit boundaries across all sign bits (0x00, 0x7F, 0x80, 0xFF)
        int[] testInts =
        {
            -8388608, // 0x800000 (Min 24-bit)
            -8388607, // 0x800001
            -4194304, // 0xC00000
            -65536,   // 0xFF0000
            -256,     // 0xFFFF00
            -2,       // 0xFFFFFE
            -1,       // 0xFFFFFF (-1)
            0,        // 0x000000 (Zero)
            1,        // 0x000001
            255,      // 0x0000FF
            65535,    // 0x00FFFF
            4194304,  // 0x400000
            8388606,  // 0x7FFFFE
            8388607   // 0x7FFFFF (Max 24-bit)
        };

        byte[] raw = new byte[testInts.Length * 3];
        for (int i = 0; i < testInts.Length; i++)
        {
            int val = testInts[i];
            raw[i * 3 + 0] = (byte)(val & 0xFF);
            raw[i * 3 + 1] = (byte)((val >> 8) & 0xFF);
            raw[i * 3 + 2] = (byte)((val >> 16) & 0xFF);
        }

        float[] floats = new float[testInts.Length];
        byte[] encodedBack = new byte[raw.Length];

        BufferConverter.ConvertToFloat32(raw, floats, testInts.Length, 1, 24, AudioEncoding.Pcm);
        BufferConverter.ConvertFromFloat32(floats, encodedBack, testInts.Length, 1, 24, AudioEncoding.Pcm);

        for (int i = 0; i < testInts.Length; i++)
        {
            int b0 = encodedBack[i * 3 + 0];
            int b1 = encodedBack[i * 3 + 1];
            int b2 = (sbyte)encodedBack[i * 3 + 2];
            int reconstructedInt = b0 | (b1 << 8) | (b2 << 16);

            Assert.Equal(testInts[i], reconstructedInt);
        }
    }

    [Fact]
    [Trait("Category", "Challenger")]
    public void BufferConverter_NaNAndInfinities_DoNotThrowOrCorruptMemory()
    {
        float[] specialFloats = { float.NaN, float.PositiveInfinity, float.NegativeInfinity };
        byte[] pcm16Bytes = new byte[specialFloats.Length * 2];
        byte[] pcm24Bytes = new byte[specialFloats.Length * 3];

        // Should not throw or crash
        BufferConverter.ConvertFromFloat32(specialFloats, pcm16Bytes, specialFloats.Length, 1, 16, AudioEncoding.Pcm);
        BufferConverter.ConvertFromFloat32(specialFloats, pcm24Bytes, specialFloats.Length, 1, 24, AudioEncoding.Pcm);

        float[] recon16 = new float[specialFloats.Length];
        float[] recon24 = new float[specialFloats.Length];

        BufferConverter.ConvertToFloat32(pcm16Bytes, recon16, specialFloats.Length, 1, 16, AudioEncoding.Pcm);
        BufferConverter.ConvertToFloat32(pcm24Bytes, recon24, specialFloats.Length, 1, 24, AudioEncoding.Pcm);

        // Clamped results must be within valid normalized audio range [-1.0f, +1.0f]
        foreach (var val in recon16)
        {
            Assert.False(float.IsNaN(val));
            Assert.InRange(val, -1.0f, 1.0f);
        }
        foreach (var val in recon24)
        {
            Assert.False(float.IsNaN(val));
            Assert.InRange(val, -1.0f, 1.0f);
        }
    }

    #endregion

    #region 3. WasapiAudioClient Buffer Alignment Math

    [Theory]
    [Trait("Category", "Challenger")]
    [InlineData(65, 44100)]
    [InlineData(65, 48000)]
    [InlineData(65, 96000)]
    [InlineData(65, 192000)]
    [InlineData(127, 44100)]
    [InlineData(127, 48000)]
    [InlineData(127, 96000)]
    [InlineData(127, 192000)]
    [InlineData(255, 44100)]
    [InlineData(255, 48000)]
    [InlineData(255, 96000)]
    [InlineData(255, 192000)]
    [InlineData(1000, 44100)]
    [InlineData(1000, 48000)]
    [InlineData(1000, 96000)]
    [InlineData(1000, 192000)]
    public void WasapiAudioClient_BufferAlignmentMath_UnusualFrameSizesAndSampleRates(int frameCount, int sampleRate)
    {
        // 1. Calculate HNS (100ns units)
        long hns = WasapiAudioClient.ComputeHnsDuration(frameCount, sampleRate);

        Assert.True(hns > 0, $"Computed HNS duration must be strictly positive for {frameCount} frames at {sampleRate} Hz");

        // 2. Expected duration in seconds = frameCount / sampleRate
        double expectedSeconds = (double)frameCount / sampleRate;
        double actualSeconds = (double)hns / 10_000_000.0;

        // Maximum discrepancy must be <= 0.5 HNS = 50 nanoseconds (allowing for IEEE 754 precision)
        double maxAllowedDiffSeconds = 50.0000001e-9;
        Assert.InRange(Math.Abs(expectedSeconds - actualSeconds), 0.0, maxAllowedDiffSeconds);

        // 3. Exact frame reconstruction: round-tripping HNS back to frames must match exactly
        int reconstructedFrames = WasapiAudioClient.ComputeFrameCountFromHns(hns, sampleRate);
        Assert.Equal(frameCount, reconstructedFrames);

        // 4. Strict monotonicity across frame sizes
        long hnsPlusOne = WasapiAudioClient.ComputeHnsDuration(frameCount + 1, sampleRate);
        Assert.True(hnsPlusOne > hns, $"HNS({frameCount + 1}) must be strictly greater than HNS({frameCount})");
    }

    [Theory]
    [Trait("Category", "Challenger")]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-48000)]
    public void WasapiAudioClient_ComputeHnsDuration_InvalidSampleRate_ThrowsArgumentOutOfRangeException(int invalidSampleRate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WasapiAudioClient.ComputeHnsDuration(128, invalidSampleRate));
    }

    #endregion

    #region 4. MockAudioStreamClient Concurrency & Rapid Start/Stop Cycles

    [Fact]
    [Trait("Category", "Challenger")]
    public void MockAudioStreamClient_SequentialRapidStartStopCycles_ZeroDeadlocksOrExceptions()
    {
        var device = new AudioDeviceInfo("mock-dev-stress", "Mock Stress", AudioDeviceFlow.Capture, AudioFormat.Canonical(), true);
        var config = AudioStreamConfig.UltraLowLatency(48000, 2, 64);
        using var client = new MockAudioStreamClient(device, config);

        const int iterations = 5000;
        int callbackCount = 0;

        var sw = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
        {
            client.Start((span, frames, channels) =>
            {
                callbackCount++;
            });

            Assert.True(client.IsRunning);
            client.SimulateBufferCycle();
            client.Stop();
            Assert.False(client.IsRunning);
        }
        sw.Stop();

        Assert.Equal(iterations, callbackCount);
        Assert.Equal(iterations, client.CallbackCount);
        Assert.Equal(iterations * 64, client.TotalFramesProcessed);
        Assert.False(client.IsRunning);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    public void MockAudioStreamClient_ParallelLifecycleStress_IndependentClients()
    {
        const int taskCount = 10;
        const int iterationsPerTask = 500;
        var exceptions = new ConcurrentBag<Exception>();

        Parallel.For(0, taskCount, taskId =>
        {
            try
            {
                var device = new AudioDeviceInfo($"mock-{taskId}", $"Mock Dev {taskId}", AudioDeviceFlow.Capture, AudioFormat.Canonical(), true);
                var config = AudioStreamConfig.UltraLowLatency(48000, 2, 64);
                using var client = new MockAudioStreamClient(device, config);

                for (int i = 0; i < iterationsPerTask; i++)
                {
                    int calls = 0;
                    client.Start((_, _, _) => calls++);
                    client.SimulateBufferCycle();
                    client.Stop();
                    Assert.Equal(1, calls);
                }
            }
            catch (Exception ex)
            {
                exceptions.Add(ex);
            }
        });

        Assert.Empty(exceptions);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    public async Task MockAudioStreamClient_ConcurrentStartStop_ZeroDeadlocks()
    {
        var device = new AudioDeviceInfo("mock-dev-race", "Mock Race", AudioDeviceFlow.Capture, AudioFormat.Canonical(), true);
        var config = AudioStreamConfig.UltraLowLatency(48000, 2, 64);
        using var client = new MockAudioStreamClient(device, config);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var nonExpectedExceptions = new ConcurrentBag<Exception>();
        int successfulStarts = 0;

        Task[] tasks = new Task[4];
        for (int t = 0; t < 4; t++)
        {
            tasks[t] = Task.Run(() =>
            {
                while (!cts.Token.IsCancellationRequested)
                {
                    try
                    {
                        client.Start((_, _, _) => { });
                        Interlocked.Increment(ref successfulStarts);
                        Thread.SpinWait(20);
                        client.Stop();
                    }
                    catch (InvalidOperationException)
                    {
                        // Expected when Start is called while already running
                    }
                    catch (Exception ex)
                    {
                        nonExpectedExceptions.Add(ex);
                    }
                }
            });
        }

        await Task.WhenAll(tasks);

        client.Stop();
        Assert.False(client.IsRunning);

        // Zero deadlocks and zero unexpected exceptions across 4 concurrent threads
        Assert.Empty(nonExpectedExceptions);
        Assert.True(successfulStarts > 0, $"Expected successful starts, got {successfulStarts}");
    }

    [Fact]
    [Trait("Category", "Challenger")]
    public async Task MockAudioStreamClient_SimulateBufferCycle_RaceWithStop_CapturesNullReferenceVulnerability()
    {
        // Empirical observation of race condition:
        // In MockAudioStreamClient.cs line 70, _callback is checked for null, but on line 99 _callback.Invoke is called without snapshot or ?.
        // If Stop() is called concurrently, _callback is set to null, precipitating NullReferenceException.
        var device = new AudioDeviceInfo("mock-dev-race-vuln", "Mock Race Vuln", AudioDeviceFlow.Capture, AudioFormat.Canonical(), true);
        var config = AudioStreamConfig.UltraLowLatency(48000, 2, 64);
        using var client = new MockAudioStreamClient(device, config);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var capturedNullRefs = new ConcurrentBag<NullReferenceException>();

        var startStopTask = Task.Run(() =>
        {
            while (!cts.Token.IsCancellationRequested)
            {
                try
                {
                    client.Start((_, _, _) => { });
                    Thread.SpinWait(30);
                    client.Stop();
                }
                catch (InvalidOperationException) { }
            }
        });

        var pumpTask = Task.Run(() =>
        {
            while (!cts.Token.IsCancellationRequested)
            {
                try
                {
                    client.SimulateBufferCycle();
                }
                catch (InvalidOperationException) { }
                catch (NullReferenceException nre)
                {
                    capturedNullRefs.Add(nre);
                }
            }
        });

        await Task.WhenAll(startStopTask, pumpTask);
        client.Stop();

        // Verification assertion: Exactly 0 NullReferenceExceptions allowed under concurrent Stop/SimulateBufferCycle
        Assert.Empty(capturedNullRefs);
        Assert.False(client.IsRunning);
    }

    #endregion
}
