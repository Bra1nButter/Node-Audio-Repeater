using System;
using System.Diagnostics;
using System.Threading;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;
using Xunit.Abstractions;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class AudioFidelityAndLatencyVerificationTests
{
    private readonly ITestOutputHelper _output;

    public AudioFidelityAndLatencyVerificationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    [Trait("Category", "FidelityVerification")]
    public void Verify_Pcm16_Roundtrip_0_Lsb_Exhaustive()
    {
        const int totalSamples = 65536;
        short[] sourceSamples = new short[totalSamples];
        byte[] sourceBytes = new byte[totalSamples * 2];

        for (int i = 0; i < totalSamples; i++)
        {
            short val = (short)(i - 32768);
            sourceSamples[i] = val;
            sourceBytes[i * 2] = (byte)(val & 0xFF);
            sourceBytes[i * 2 + 1] = (byte)((val >> 8) & 0xFF);
        }

        float[] floatBuffer = new float[totalSamples];
        byte[] reconstructedBytes = new byte[totalSamples * 2];

        // Hardware buffer -> Float32
        BufferConverter.ConvertToFloat32(sourceBytes, floatBuffer, totalSamples, 1, 16, AudioEncoding.Pcm);

        // Float32 -> Hardware buffer
        BufferConverter.ConvertFromFloat32(floatBuffer, reconstructedBytes, totalSamples, 1, 16, AudioEncoding.Pcm);

        int maxErrorLsb = 0;
        long totalErrorLsb = 0;
        int errorCount = 0;

        for (int i = 0; i < totalSamples; i++)
        {
            short reconstructed = (short)(reconstructedBytes[i * 2] | (reconstructedBytes[i * 2 + 1] << 8));
            int error = Math.Abs(reconstructed - sourceSamples[i]);
            if (error > 0)
            {
                errorCount++;
                if (error > maxErrorLsb) maxErrorLsb = error;
                totalErrorLsb += error;
            }
        }

        _output.WriteLine($"[PCM16 Exhaustive] Samples Tested: {totalSamples}");
        _output.WriteLine($"[PCM16 Exhaustive] Error Count: {errorCount}");
        _output.WriteLine($"[PCM16 Exhaustive] Max LSB Error: {maxErrorLsb}");
        _output.WriteLine($"[PCM16 Exhaustive] Mean LSB Error: {(double)totalErrorLsb / totalSamples:F6}");

        Assert.Equal(0, errorCount);
        Assert.Equal(0, maxErrorLsb);
    }

    [Fact]
    [Trait("Category", "FidelityVerification")]
    public void Verify_Pcm24_Roundtrip_0_Lsb_Exhaustive()
    {
        // 24-bit spans 16,777,216 distinct values (-8,388,608 to +8,388,607)
        const int totalValues = 16777216;
        const int blockSize = 65536;
        int numBlocks = totalValues / blockSize;

        byte[] sourceBytes = new byte[blockSize * 3];
        byte[] reconstructedBytes = new byte[blockSize * 3];
        float[] floatBuffer = new float[blockSize];
        int[] originalValues = new int[blockSize];

        int maxErrorLsb = 0;
        long totalErrorLsb = 0;
        long errorCount = 0;

        var stopwatch = Stopwatch.StartNew();

        for (int block = 0; block < numBlocks; block++)
        {
            int baseVal = -8388608 + (block * blockSize);

            for (int i = 0; i < blockSize; i++)
            {
                int val = baseVal + i;
                originalValues[i] = val;
                sourceBytes[i * 3] = (byte)(val & 0xFF);
                sourceBytes[i * 3 + 1] = (byte)((val >> 8) & 0xFF);
                sourceBytes[i * 3 + 2] = (byte)((val >> 16) & 0xFF);
            }

            // Convert to Float32
            BufferConverter.ConvertToFloat32(sourceBytes, floatBuffer, blockSize, 1, 24, AudioEncoding.Pcm);

            // Convert back to PCM24 bytes
            BufferConverter.ConvertFromFloat32(floatBuffer, reconstructedBytes, blockSize, 1, 24, AudioEncoding.Pcm);

            for (int i = 0; i < blockSize; i++)
            {
                int b0 = reconstructedBytes[i * 3];
                int b1 = reconstructedBytes[i * 3 + 1];
                int b2 = (sbyte)reconstructedBytes[i * 3 + 2];
                int reconstructed = b0 | (b1 << 8) | (b2 << 16);

                int error = Math.Abs(reconstructed - originalValues[i]);
                if (error > 0)
                {
                    errorCount++;
                    if (error > maxErrorLsb) maxErrorLsb = error;
                    totalErrorLsb += error;
                }
            }
        }

        stopwatch.Stop();

        _output.WriteLine($"[PCM24 Exhaustive] Samples Tested: {totalValues}");
        _output.WriteLine($"[PCM24 Exhaustive] Elapsed: {stopwatch.ElapsedMilliseconds} ms");
        _output.WriteLine($"[PCM24 Exhaustive] Error Count: {errorCount}");
        _output.WriteLine($"[PCM24 Exhaustive] Max LSB Error: {maxErrorLsb}");
        _output.WriteLine($"[PCM24 Exhaustive] Mean LSB Error: {(double)totalErrorLsb / totalValues:F9}");

        Assert.Equal(0, errorCount);
        Assert.Equal(0, maxErrorLsb);
    }

    [Theory]
    [Trait("Category", "FidelityVerification")]
    [InlineData(48000, 16, 97.5, 98.5)]
    [InlineData(96000, 16, 97.5, 98.5)]
    [InlineData(44100, 16, 97.5, 98.5)]
    [InlineData(192000, 16, 97.5, 98.5)]
    [InlineData(48000, 24, 144.0, 152.0)]
    [InlineData(96000, 24, 144.0, 152.0)]
    public void Verify_SignalToNoiseRatio_FullScaleSine(int sampleRate, int bitDepth, double minExpectedSnrDb, double maxExpectedSnrDb)
    {
        // Generate 1 second of 997 Hz full-scale sine (0 dBFS, peak 1.0)
        int sampleCount = sampleRate;
        float[] originalSignal = new float[sampleCount];
        float[] reconstructedSignal = new float[sampleCount];
        byte[] pcmBytes = new byte[sampleCount * (bitDepth / 8)];

        const double testFrequency = 997.0; // Prime audio test frequency
        for (int i = 0; i < sampleCount; i++)
        {
            originalSignal[i] = (float)Math.Sin(2.0 * Math.PI * testFrequency * i / sampleRate);
        }

        // Float32 -> PCM
        BufferConverter.ConvertFromFloat32(originalSignal, pcmBytes, sampleCount, 1, bitDepth, AudioEncoding.Pcm);

        // PCM -> Float32
        BufferConverter.ConvertToFloat32(pcmBytes, reconstructedSignal, sampleCount, 1, bitDepth, AudioEncoding.Pcm);

        double signalPower = 0.0;
        double noisePower = 0.0;
        float peakError = 0.0f;

        for (int i = 0; i < sampleCount; i++)
        {
            double orig = originalSignal[i];
            double diff = orig - reconstructedSignal[i];

            signalPower += orig * orig;
            noisePower += diff * diff;

            float absDiff = (float)Math.Abs(diff);
            if (absDiff > peakError) peakError = absDiff;
        }

        signalPower /= sampleCount;
        noisePower /= sampleCount;

        double snrDb = 10.0 * Math.Log10(signalPower / noisePower);

        _output.WriteLine($"[SNR] SampleRate={sampleRate}Hz, BitDepth={bitDepth}bit:");
        _output.WriteLine($"      Signal Power: {signalPower:F6}, Noise Power: {noisePower:E6}");
        _output.WriteLine($"      Measured SNR: {snrDb:F2} dB");
        _output.WriteLine($"      Peak Quantization Error: {peakError:E6}");

        Assert.InRange(snrDb, minExpectedSnrDb, maxExpectedSnrDb);
    }

    [Fact]
    [Trait("Category", "FidelityVerification")]
    public void Verify_PcmDiscreteSignal_Roundtrip_InfiniteSnr_ZeroError()
    {
        // Starting with PCM16 and PCM24 discrete integer grid samples,
        // converting to Float32 and back must have exactly 0 error across all frames (infinite SNR / zero noise power)
        const int sampleCount = 48000;
        short[] pcm16Input = new short[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            pcm16Input[i] = (short)Math.Round(32000.0 * Math.Sin(2.0 * Math.PI * 440.0 * i / sampleCount));
        }

        byte[] pcm16Bytes = new byte[sampleCount * 2];
        for (int i = 0; i < sampleCount; i++)
        {
            pcm16Bytes[i * 2] = (byte)(pcm16Input[i] & 0xFF);
            pcm16Bytes[i * 2 + 1] = (byte)((pcm16Input[i] >> 8) & 0xFF);
        }

        float[] floatBuffer = new float[sampleCount];
        byte[] pcm16ReconstructedBytes = new byte[sampleCount * 2];

        BufferConverter.ConvertToFloat32(pcm16Bytes, floatBuffer, sampleCount, 1, 16, AudioEncoding.Pcm);
        BufferConverter.ConvertFromFloat32(floatBuffer, pcm16ReconstructedBytes, sampleCount, 1, 16, AudioEncoding.Pcm);

        double totalSquaredError = 0.0;
        for (int i = 0; i < sampleCount; i++)
        {
            short reconstructed = (short)(pcm16ReconstructedBytes[i * 2] | (pcm16ReconstructedBytes[i * 2 + 1] << 8));
            int diff = reconstructed - pcm16Input[i];
            totalSquaredError += diff * diff;
        }

        _output.WriteLine($"[PCM16 Discrete Roundtrip] Total Squared Error: {totalSquaredError}");
        Assert.Equal(0.0, totalSquaredError);
    }

    [Theory]
    [Trait("Category", "LatencyVerification")]
    [InlineData(64, 48000, 1.3333333333333333, 13333L)]
    [InlineData(128, 48000, 2.6666666666666665, 26667L)]
    [InlineData(256, 48000, 5.333333333333333, 53333L)]
    [InlineData(512, 48000, 10.666666666666666, 106667L)]
    [InlineData(64, 44100, 1.4512471655328798, 14512L)]
    [InlineData(128, 44100, 2.9024943310657596, 29025L)]
    [InlineData(256, 44100, 5.804988662131519, 58050L)]
    [InlineData(512, 44100, 11.609977324263038, 116100L)]
    [InlineData(64, 96000, 0.6666666666666666, 6667L)]
    [InlineData(128, 96000, 1.3333333333333333, 13333L)]
    [InlineData(256, 96000, 2.6666666666666665, 26667L)]
    [InlineData(512, 96000, 5.333333333333333, 53333L)]
    [InlineData(64, 192000, 0.3333333333333333, 3333L)]
    [InlineData(128, 192000, 0.6666666666666666, 6667L)]
    [InlineData(256, 192000, 1.3333333333333333, 13333L)]
    [InlineData(512, 192000, 2.6666666666666665, 26667L)]
    public void Verify_BufferLatency_MatchesReferenceTable(int frames, int sampleRate, double expectedMs, long expectedHns)
    {
        var config = new AudioStreamConfig(frames, exclusiveMode: true, sampleRate, 32, 2);
        long actualHns = WasapiAudioClient.ComputeHnsDuration(frames, sampleRate);

        _output.WriteLine($"[Latency] Frames={frames}, Rate={sampleRate}Hz -> Calculated: {config.LatencyMilliseconds:F4} ms ({actualHns} hns)");

        Assert.Equal(expectedMs, config.LatencyMilliseconds, precision: 6);
        Assert.Equal(expectedHns, actualHns);

        // Specific sub-5ms acceptance criteria checks
        if (frames == 64 && sampleRate == 48000)
        {
            Assert.InRange(config.LatencyMilliseconds, 1.33, 1.34);
        }
        else if (frames == 128 && sampleRate == 48000)
        {
            Assert.InRange(config.LatencyMilliseconds, 2.66, 2.67);
        }
    }

    [Fact]
    [Trait("Category", "StreamingFidelity")]
    public void Verify_Streaming_ZeroDcBias_And_SilenceIntegrity()
    {
        // Test that idle streaming in Render flow produces strictly zero DC bias and zero silence corruption
        var device = new AudioDeviceInfo("dev-test-render", "Mock Render Device", AudioDeviceFlow.Render, AudioFormat.Canonical(48000, 2), true);
        var config = AudioStreamConfig.UltraLowLatency(48000, 2, 64);
        using var client = new MockAudioStreamClient(device, config);

        float sum = 0.0f;
        int sampleCount = 0;
        bool nonZeroDetected = false;

        client.Start((span, frames, channels) =>
        {
            // Verify all incoming samples are strictly 0.0f
            for (int i = 0; i < span.Length; i++)
            {
                if (span[i] != 0.0f)
                {
                    nonZeroDetected = true;
                }
                sum += span[i];
                sampleCount++;
            }
        });

        // Test silence render mode simulation
        for (int cycle = 0; cycle < 100; cycle++)
        {
            // Simulate render buffer cycle (mock initializes render buffer with zeroes)
            client.SimulateBufferCycle();
        }

        client.Stop();

        double meanDcBias = (double)sum / sampleCount;
        _output.WriteLine($"[DC Bias Check] Samples: {sampleCount}, Mean DC: {meanDcBias:E9}, NonZero: {nonZeroDetected}");

        Assert.False(nonZeroDetected, "Silence buffer contained non-zero data.");
        Assert.Equal(0.0, meanDcBias);
    }

    [Fact]
    [Trait("Category", "StreamingFidelity")]
    public void Verify_Streaming_AcSignal_PreservesZeroDcBias()
    {
        // When streaming an AC signal over an integer number of full cycles, the mean DC offset must be within float precision limit (< 1e-6)
        const int frameSize = 128;
        const int channels = 2;
        const int cycles = 100;

        var device = new AudioDeviceInfo("dev-cap", "Mock Capture", AudioDeviceFlow.Capture, AudioFormat.Canonical(48000, channels), true);
        var config = AudioStreamConfig.UltraLowLatency(48000, channels, frameSize);
        using var client = new MockAudioStreamClient(device, config);

        double sampleSum = 0.0;
        long totalSamples = 0;

        // Use 1500 Hz at 48000 Hz: exactly 1500/48000 = 1/32 cycles per sample, exactly 4 cycles per 128-frame buffer
        client.Start((span, frames, ch) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                sampleSum += span[i];
                totalSamples++;
            }
        });

        for (int c = 0; c < cycles; c++)
        {
            client.SimulateBufferCycle(1500.0f);
        }

        client.Stop();

        double meanDc = sampleSum / totalSamples;
        _output.WriteLine($"[AC Signal DC Bias Check] Total Samples: {totalSamples}, Mean DC: {meanDc:E9}");

        Assert.InRange(Math.Abs(meanDc), 0.0, 1e-6);
    }

    [Fact]
    [Trait("Category", "StreamingFidelity")]
    public void Verify_BufferConverter_Silence_ProducesPureZeroFloat()
    {
        // Test that zeroed PCM16, PCM24, and Float32 buffers decode to exact 0.0f
        const int count = 256;
        byte[] zeroBytes16 = new byte[count * 2];
        byte[] zeroBytes24 = new byte[count * 3];
        byte[] zeroBytes32 = new byte[count * 4];

        float[] out16 = new float[count];
        float[] out24 = new float[count];
        float[] out32 = new float[count];

        BufferConverter.ConvertToFloat32(zeroBytes16, out16, count, 1, 16, AudioEncoding.Pcm);
        BufferConverter.ConvertToFloat32(zeroBytes24, out24, count, 1, 24, AudioEncoding.Pcm);
        BufferConverter.ConvertToFloat32(zeroBytes32, out32, count, 1, 32, AudioEncoding.IeeeFloat);

        for (int i = 0; i < count; i++)
        {
            Assert.Equal(0.0f, out16[i]);
            Assert.Equal(0.0f, out24[i]);
            Assert.Equal(0.0f, out32[i]);
        }

        // Test encoding zero float back to PCM
        byte[] encoded16 = new byte[count * 2];
        byte[] encoded24 = new byte[count * 3];

        BufferConverter.ConvertFromFloat32(out16, encoded16, count, 1, 16, AudioEncoding.Pcm);
        BufferConverter.ConvertFromFloat32(out24, encoded24, count, 1, 24, AudioEncoding.Pcm);

        for (int i = 0; i < encoded16.Length; i++) Assert.Equal(0, encoded16[i]);
        for (int i = 0; i < encoded24.Length; i++) Assert.Equal(0, encoded24[i]);
    }

    [Fact]
    [Trait("Category", "StreamingFidelity")]
    public void Verify_Streaming_SampleLoss_And_FrameContinuity()
    {
        // Stream a continuous sine tone through 100 consecutive buffer cycles
        // Verify every single sample is sequentially received with zero loss, zero repeat, zero drop
        const int frameSize = 128;
        const int channels = 2;
        const int cycles = 100;
        const int totalExpectedFrames = frameSize * cycles;

        var device = new AudioDeviceInfo("dev-cap", "Mock Capture", AudioDeviceFlow.Capture, AudioFormat.Canonical(48000, channels), true);
        var config = AudioStreamConfig.UltraLowLatency(48000, channels, frameSize);
        using var client = new MockAudioStreamClient(device, config);

        long framesReceived = 0;
        int callbackCalls = 0;
        double maxPhaseJump = 0.0;
        double lastSample = double.NaN;

        client.Start((span, frames, ch) =>
        {
            callbackCalls++;
            framesReceived += frames;

            Assert.Equal(frameSize, frames);
            Assert.Equal(channels, ch);
            Assert.Equal(frameSize * channels, span.Length);

            // In stereo, verify channel synchronization (left == right for synthesized test tone)
            for (int f = 0; f < frames; f++)
            {
                float left = span[f * channels];
                float right = span[f * channels + 1];
                Assert.Equal(left, right);

                if (!double.IsNaN(lastSample))
                {
                    double diff = Math.Abs(left - lastSample);
                    if (diff > maxPhaseJump) maxPhaseJump = diff;
                }
                lastSample = left;
            }
        });

        for (int c = 0; c < cycles; c++)
        {
            client.SimulateBufferCycle(1000.0f); // 1 kHz sine
        }

        client.Stop();

        _output.WriteLine($"[Continuity Check] Total Expected Frames: {totalExpectedFrames}");
        _output.WriteLine($"[Continuity Check] Total Received Frames: {framesReceived}");
        _output.WriteLine($"[Continuity Check] Callback Invocations: {callbackCalls}");
        _output.WriteLine($"[Continuity Check] Max Delta Between Consecutive Samples: {maxPhaseJump:F6}");

        Assert.Equal(cycles, callbackCalls);
        Assert.Equal(totalExpectedFrames, framesReceived);
        Assert.Equal(totalExpectedFrames, client.TotalFramesProcessed);
        // At 1000 Hz / 48000 Hz, sample-to-sample phase delta is 2*pi*(1000/48000) ~ 0.13 rad.
        // Max sample-to-sample difference is bounded by ~0.14.
        Assert.True(maxPhaseJump < 0.25, $"Excessive phase jump observed: {maxPhaseJump}");
    }

    [Fact]
    [Trait("Category", "StreamingFidelity")]
    public void Verify_WasapiStreamClient_RenderBuffer_PreventsSilenceCorruption_OnHost()
    {
        using var enumerator = new DeviceEnumerator();
        var defaultRender = enumerator.GetDefaultDevice(capture: false);
        if (defaultRender == null)
        {
            _output.WriteLine("No physical/virtual render device available on host. Skipping host test.");
            return;
        }

        var mmDevice = enumerator.GetMMDevice(defaultRender.Id);
        var config = new AudioStreamConfig(
            bufferFrameSize: 128,
            exclusiveMode: false,
            targetSampleRate: defaultRender.DefaultFormat.SampleRate,
            targetBitDepth: defaultRender.DefaultFormat.BitDepth,
            targetChannels: defaultRender.DefaultFormat.Channels,
            enableMmcss: true,
            autoFallbackToShared: true);

        using var client = new WasapiStreamClient(mmDevice, defaultRender, config);

        int callbacks = 0;
        long totalRenderFrames = 0;
        double dcSum = 0.0;
        long dcSampleCount = 0;
        using var completionSignal = new ManualResetEventSlim(false);

        client.Start((span, frames, channels) =>
        {
            callbacks++;
            totalRenderFrames += frames;

            // In every callback, span is guaranteed to be cleared by WasapiStreamClient before callback invocation.
            // Check that the span is clean 0.0f upon entry
            for (int i = 0; i < span.Length; i++)
            {
                dcSum += span[i];
                dcSampleCount++;
            }

            // Fill with pure silence
            span.Clear();

            if (callbacks >= 10)
            {
                completionSignal.Set();
            }
        });

        bool completed = completionSignal.Wait(TimeSpan.FromSeconds(3));
        client.Stop();

        _output.WriteLine($"[Host WASAPI Test] Device: {defaultRender.Name}");
        _output.WriteLine($"[Host WASAPI Test] Callbacks: {callbacks}");
        _output.WriteLine($"[Host WASAPI Test] Total Frames Rendered: {totalRenderFrames}");
        _output.WriteLine($"[Host WASAPI Test] Actual Buffer Frames: {client.ActualBufferFrameSize}");
        _output.WriteLine($"[Host WASAPI Test] Actual Latency: {client.ActualLatencyMilliseconds:F3} ms");
        _output.WriteLine($"[Host WASAPI Test] DC Bias on Entry: {(double)dcSum / dcSampleCount:E9}");

        Assert.True(completed, $"Timed out waiting for WASAPI callbacks from device '{defaultRender.Name}'.");
        Assert.True(callbacks >= 10);
        Assert.Equal(0.0, (double)dcSum / dcSampleCount);
        Assert.True(client.ActualBufferFrameSize > 0);
        Assert.True(client.ActualLatencyMilliseconds > 0);
    }
}
