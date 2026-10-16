using System;
using System.Diagnostics;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Models;
using Xunit;
using Xunit.Abstractions;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

/// <summary>
/// Adversarial empirical verification tests for Milestone 2 DSP components:
/// - DitherGenerator statistical fidelity (1M samples, mean, variance, cross-correlation)
/// - BitDepthConverter round-trip and exhaustive 24-bit full range (-8388608 to 8388607)
/// - ChannelMatrix ITU-R BS.775 energy conservation & zero allocations on dynamic M:N
/// - SoftKneePeakLimiter extreme overloads (+6dB, +20dB, +40dB) and strict output ceiling
/// </summary>
public sealed class Milestone2ChallengerTests
{
    private const float SqrtHalf = 0.7071067812f;
    private readonly ITestOutputHelper _output;

    public Milestone2ChallengerTests(ITestOutputHelper output)
    {
        _output = output;
    }

    #region 1. DitherGenerator Statistical Verification (1,000,000 Samples)

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    public void DitherGenerator_OneMillionSamples_MeanVarianceAndDecorrelation()
    {
        const int n = 1_000_000;
        var generator = new DitherGenerator(2, baseSeed: 0x9E3779B97F4A7C15UL);


        double sumL = 0.0, sumR = 0.0;
        double sumSqL = 0.0, sumSqR = 0.0;
        double sumProdLR = 0.0;

        float maxL = float.MinValue, minL = float.MaxValue;
        float maxR = float.MinValue, minR = float.MaxValue;

        for (int i = 0; i < n; i++)
        {
            float l = generator.NextDither(0, DitherType.Tpdf);
            float r = generator.NextDither(1, DitherType.Tpdf);

            if (l > maxL) maxL = l;
            if (l < minL) minL = l;
            if (r > maxR) maxR = r;
            if (r < minR) minR = r;

            sumL += l;
            sumR += r;
            sumSqL += (double)l * l;
            sumSqR += (double)r * r;
            sumProdLR += (double)l * r;
        }

        double meanL = sumL / n;
        double meanR = sumR / n;
        double varL = (sumSqL / n) - (meanL * meanL);
        double varR = (sumSqR / n) - (meanR * meanR);

        double covLR = (sumProdLR / n) - (meanL * meanR);
        double pearsonR = covLR / Math.Sqrt(varL * varR);

        _output.WriteLine($"[DitherGenerator 1M Samples]");
        _output.WriteLine($"Left  - Min: {minL:F7}, Max: {maxL:F7}, Mean: {meanL:F6}, Var: {varL:F6} (Dev from 1/6: {varL - 1.0/6.0:E4})");
        _output.WriteLine($"Right - Min: {minR:F7}, Max: {maxR:F7}, Mean: {meanR:F6}, Var: {varR:F6} (Dev from 1/6: {varR - 1.0/6.0:E4})");
        _output.WriteLine($"Pearson Correlation r(L,R): {pearsonR:F6} (Cov: {covLR:E4})");

        // 1. Support strictly within [-1.0, 1.0]
        Assert.True(minL >= -1.0f && maxL <= 1.0f, $"Left dither exceeded [-1.0, 1.0]: [{minL}, {maxL}]");
        Assert.True(minR >= -1.0f && maxR <= 1.0f, $"Right dither exceeded [-1.0, 1.0]: [{minR}, {maxR}]");

        // 2. Mean = 0.0 +- 0.005
        Assert.True(Math.Abs(meanL) <= 0.005, $"Left mean {meanL:F6} exceeded +-0.005");
        Assert.True(Math.Abs(meanR) <= 0.005, $"Right mean {meanR:F6} exceeded +-0.005");

        // 3. Variance = 0.1667 +- 0.005 (theoretical 1/6 ~= 0.166667)
        Assert.True(Math.Abs(varL - (1.0 / 6.0)) <= 0.005, $"Left variance {varL:F6} exceeded +-0.005 of 1/6");
        Assert.True(Math.Abs(varR - (1.0 / 6.0)) <= 0.005, $"Right variance {varR:F6} exceeded +-0.005 of 1/6");

        // 4. Pearson correlation |r| < 0.02
        Assert.True(Math.Abs(pearsonR) < 0.02, $"L/R Pearson correlation {pearsonR:F6} exceeded 0.02");
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    public void DitherGenerator_SurroundChannels_AllPairsDecorrelated()
    {
        const int channelCount = 6; // 5.1 surround
        const int n = 100_000;
        var gen = new DitherGenerator(channelCount, baseSeed: 0x12345678DEADBEEFUL);

        double[] sums = new double[channelCount];
        double[] sumSqs = new double[channelCount];
        double[,] sumProds = new double[channelCount, channelCount];

        for (int i = 0; i < n; i++)
        {
            float[] sample = new float[channelCount];
            for (int ch = 0; ch < channelCount; ch++)
            {
                sample[ch] = gen.NextDither(ch, DitherType.Tpdf);
                sums[ch] += sample[ch];
                sumSqs[ch] += (double)sample[ch] * sample[ch];
            }

            for (int c1 = 0; c1 < channelCount; c1++)
            {
                for (int c2 = c1 + 1; c2 < channelCount; c2++)
                {
                    sumProds[c1, c2] += (double)sample[c1] * sample[c2];
                }
            }
        }

        double[] means = new double[channelCount];
        double[] variances = new double[channelCount];
        for (int ch = 0; ch < channelCount; ch++)
        {
            means[ch] = sums[ch] / n;
            variances[ch] = (sumSqs[ch] / n) - (means[ch] * means[ch]);
            Assert.True(Math.Abs(means[ch]) < 0.01, $"Channel {ch} mean {means[ch]} failed");
            Assert.True(Math.Abs(variances[ch] - 1.0 / 6.0) < 0.01, $"Channel {ch} var {variances[ch]} failed");
        }

        for (int c1 = 0; c1 < channelCount; c1++)
        {
            for (int c2 = c1 + 1; c2 < channelCount; c2++)
            {
                double cov = (sumProds[c1, c2] / n) - (means[c1] * means[c2]);
                double r = cov / Math.Sqrt(variances[c1] * variances[c2]);
                Assert.True(Math.Abs(r) < 0.02, $"Channels ({c1}, {c2}) correlation {r:F6} >= 0.02");
            }
        }
    }

    #endregion

    #region 2. Bit-Depth Conversion: 0 LSB Distortion & Full 24-bit Range Roundtrip

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    public void BitDepthConverter_16Bit_ExhaustiveAll65536Values_ZeroLsbDistortion()
    {
        // Test all 65,536 integers in [-32768, 32767]
        const int count = 65536;
        byte[] pcmBytes = new byte[count * 2];
        float[] floats = new float[count];
        byte[] restoredBytes = new byte[count * 2];

        // Fill with all 16-bit signed shorts
        for (int i = 0; i < count; i++)
        {
            short val = (short)(i - 32768);
            pcmBytes[i * 2] = (byte)(val & 0xFF);
            pcmBytes[i * 2 + 1] = (byte)((val >> 8) & 0xFF);
        }

        // Convert to Float32
        BitDepthConverter.ConvertToFloat32(pcmBytes, floats, count, 1, 16, AudioEncoding.Pcm);

        // Convert back to PCM16 without dither
        BitDepthConverter.ConvertFromFloat32(floats, restoredBytes, count, 1, 16, AudioEncoding.Pcm, DitherType.None);

        int maxLsbError = 0;
        int errorCount = 0;

        for (int i = 0; i < count; i++)
        {
            short orig = (short)(pcmBytes[i * 2] | (pcmBytes[i * 2 + 1] << 8));
            short rest = (short)(restoredBytes[i * 2] | (restoredBytes[i * 2 + 1] << 8));
            int diff = Math.Abs(orig - rest);
            if (diff > maxLsbError) maxLsbError = diff;
            if (diff > 0) errorCount++;
        }

        Assert.Equal(0, maxLsbError);
        Assert.Equal(0, errorCount);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    public void BitDepthConverter_24Bit_FullRange16MillionValues_ZeroLsbDistortion()
    {
        // 24-bit range is [-8388608, 8388607], total 16,777,216 values.
        // Process in chunks of 65,536 frames to avoid huge memory allocation.
        const int chunkSize = 65536;
        const int totalValues = 16_777_216;
        const int minVal = -8_388_608;

        byte[] pcmBytes = new byte[chunkSize * 3];
        float[] floatBuffer = new float[chunkSize];
        byte[] restoredBytes = new byte[chunkSize * 3];

        int totalChunks = totalValues / chunkSize;
        int maxLsbError = 0;
        long totalErrors = 0;

        for (int chunk = 0; chunk < totalChunks; chunk++)
        {
            int baseVal = minVal + chunk * chunkSize;

            // Pack 24-bit values into 3 bytes each
            for (int i = 0; i < chunkSize; i++)
            {
                int val = baseVal + i;
                pcmBytes[i * 3] = (byte)(val & 0xFF);
                pcmBytes[i * 3 + 1] = (byte)((val >> 8) & 0xFF);
                pcmBytes[i * 3 + 2] = (byte)((val >> 16) & 0xFF);
            }

            // Convert to Float32
            BitDepthConverter.ConvertToFloat32(pcmBytes, floatBuffer, chunkSize, 1, 24, AudioEncoding.Pcm);

            // Convert back to PCM24 without dither
            BitDepthConverter.ConvertFromFloat32(floatBuffer, restoredBytes, chunkSize, 1, 24, AudioEncoding.Pcm, DitherType.None);

            // Verify bit-exact 0 LSB match
            for (int i = 0; i < chunkSize; i++)
            {
                int expected = baseVal + i;

                int b0 = restoredBytes[i * 3];
                int b1 = restoredBytes[i * 3 + 1];
                int b2 = (sbyte)restoredBytes[i * 3 + 2];
                int actual = b0 | (b1 << 8) | (b2 << 16);

                int error = Math.Abs(expected - actual);
                if (error > 0)
                {
                    totalErrors++;
                    if (error > maxLsbError) maxLsbError = error;
                }
            }
        }

        _output.WriteLine($"[24-Bit Full Range Roundtrip (16,777,216 Integers)]");
        _output.WriteLine($"Values Tested: {totalValues:N0} (Range: [{minVal}, {minVal + totalValues - 1}])");
        _output.WriteLine($"Max LSB Error: {maxLsbError}");
        _output.WriteLine($"Total Discrepancies: {totalErrors} (0.0000%)");

        Assert.Equal(0, maxLsbError);
        Assert.Equal(0L, totalErrors);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    public void BitDepthConverter_24Bit_BoundaryValues_ExplicitInspection()
    {
        int[] testValues = [
            -8388608, -8388607, -8388606,
            -65536, -32768, -256, -2, -1,
            0,
            1, 2, 255, 32767, 65535,
            8388605, 8388606, 8388607
        ];

        int count = testValues.Length;
        byte[] pcmBytes = new byte[count * 3];
        for (int i = 0; i < count; i++)
        {
            int v = testValues[i];
            pcmBytes[i * 3] = (byte)(v & 0xFF);
            pcmBytes[i * 3 + 1] = (byte)((v >> 8) & 0xFF);
            pcmBytes[i * 3 + 2] = (byte)((v >> 16) & 0xFF);
        }

        float[] floats = new float[count];
        BitDepthConverter.ConvertToFloat32(pcmBytes, floats, count, 1, 24, AudioEncoding.Pcm);

        // Check normalized float bounds
        for (int i = 0; i < count; i++)
        {
            Assert.True(floats[i] >= -1.0f && floats[i] <= 1.0f,
                $"Value {testValues[i]} yielded float {floats[i]} outside [-1.0, 1.0]");
        }

        // -8388608 * (1 / 8388608) == -1.0f exactly
        Assert.Equal(-1.0f, floats[0]);
        // 0 == 0.0f exactly
        Assert.Equal(0.0f, floats[8]);
        // 8388607 * (1 / 8388608) == 0.99999988f
        Assert.Equal(8388607.0f / 8388608.0f, floats[^1]);

        byte[] restored = new byte[count * 3];
        BitDepthConverter.ConvertFromFloat32(floats, restored, count, 1, 24, AudioEncoding.Pcm, DitherType.None);

        for (int i = 0; i < count; i++)
        {
            int b0 = restored[i * 3];
            int b1 = restored[i * 3 + 1];
            int b2 = (sbyte)restored[i * 3 + 2];
            int actual = b0 | (b1 << 8) | (b2 << 16);
            Assert.Equal(testValues[i], actual);
        }
    }

    #endregion

    #region 3. ChannelMatrix ITU-R BS.775 Energy Conservation & Zero Allocations

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    public void ChannelMatrix_ItuRBs775_CenterChannel_StrictEnergyConservation()
    {
        // ITU-R BS.775 5.1 -> Stereo:
        // Lt = L + 0.7071 C + 0.7071 Ls
        // Rt = R + 0.7071 C + 0.7071 Rs
        // When Center channel is active with input power P_C:
        // Lt gets 0.7071068 C, Rt gets 0.7071068 C
        // P_stereo = Lt^2 + Rt^2 = (1/sqrt(2))^2 * C^2 + (1/sqrt(2))^2 * C^2 = 0.5 * C^2 + 0.5 * C^2 = 1.0 * C^2.
        // Acoustic energy is conserved with 0.0000% error!
        var matrix = ChannelMatrix.Create5Point1ToStereo(includeLfe: false, normalize: false);

        const int frameCount = 1000;
        float[] input = new float[frameCount * 6];
        float[] output = new float[frameCount * 2];

        double inputCenterEnergy = 0.0;
        for (int f = 0; f < frameCount; f++)
        {
            float centerVal = MathF.Sin(2.0f * MathF.PI * f * 440.0f / 48000.0f);
            input[f * 6 + 2] = centerVal; // Center channel (index 2)
            inputCenterEnergy += (double)centerVal * centerVal;
        }

        matrix.Process(input, output, frameCount);

        double outputStereoEnergy = 0.0;
        for (int f = 0; f < frameCount; f++)
        {
            float lt = output[f * 2];
            float rt = output[f * 2 + 1];
            outputStereoEnergy += (double)lt * lt + (double)rt * rt;
        }

        double relativeEnergyDiff = Math.Abs(outputStereoEnergy - inputCenterEnergy) / inputCenterEnergy;
        _output.WriteLine($"[ITU-R BS.775 Center Channel Downmix Energy Conservation]");
        _output.WriteLine($"Input Center Energy: {inputCenterEnergy:F6}");
        _output.WriteLine($"Output Stereo Energy: {outputStereoEnergy:F6}");
        _output.WriteLine($"Energy Ratio (Out/In): {outputStereoEnergy / inputCenterEnergy:F8}");
        _output.WriteLine($"Relative Error: {relativeEnergyDiff:E6}");

        // In single precision float, SqrtHalf^2 * 2 = 0.7071067812^2 * 2 = 1.000000004
        Assert.True(relativeEnergyDiff < 1e-6,
            $"Center energy conservation relative error {relativeEnergyDiff:E8} exceeded 1e-6. In={inputCenterEnergy}, Out={outputStereoEnergy}");
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    public void ChannelMatrix_StereoToMono_EqualEnergy_ConservesUncorrelatedPower()
    {
        var matrix = ChannelMatrix.CreateStereoToMono(equalEnergy: true);

        const int frameCount = 10000;
        float[] input = new float[frameCount * 2];
        float[] output = new float[frameCount];

        var rng = new Random(1337);
        double inputEnergy = 0.0;

        for (int f = 0; f < frameCount; f++)
        {
            // Two uncorrelated signals (white noise)
            float l = (float)(rng.NextDouble() * 2.0 - 1.0);
            float r = (float)(rng.NextDouble() * 2.0 - 1.0);
            input[f * 2] = l;
            input[f * 2 + 1] = r;
            inputEnergy += (double)l * l + (double)r * r;
        }

        matrix.Process(input, output, frameCount);

        double outputEnergy = 0.0;
        for (int f = 0; f < frameCount; f++)
        {
            float m = output[f];
            outputEnergy += (double)m * m;
        }

        // For uncorrelated signals, E[(L/sqrt(2) + R/sqrt(2))^2] = 0.5 E[L^2] + 0.5 E[R^2] = 0.5 E[L^2 + R^2].
        // Acoustic power of the mono channel matches the total acoustic power divided by 2 (single speaker vs two speakers).
        double expectedEnergy = inputEnergy * 0.5;
        double relativeError = Math.Abs(outputEnergy - expectedEnergy) / expectedEnergy;

        Assert.True(relativeError < 0.03,
            $"Uncorrelated energy error {relativeError:F4} exceeded 3% (statistical noise). Actual={outputEnergy}, Expected={expectedEnergy}");
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    public void ChannelMatrix_DynamicMN_ZeroAllocationsAcrossAllConfigurations()
    {
        int frameCount = 256;
        float[] bufferIn = new float[frameCount * 16];
        float[] bufferOut = new float[frameCount * 16];

        // Test diverse channel topologies:
        // 1. Identity (4x4)
        // 2. Stereo to Mono (2x1)
        // 3. Mono to Stereo (1x2)
        // 4. 5.1 to Stereo (6x2)
        // 5. 7.1 to Stereo (8x2)
        // 6. 7.1 to 5.1 (8x6)
        // 7. Generic dynamic M:N (5x3)
        // 8. Generic large M:N (16x4)

        var configurations = new (string name, ChannelMatrix matrix)[]
        {
            ("Identity4x4", ChannelMatrix.CreateIdentity(4)),
            ("StereoToMono", ChannelMatrix.CreateStereoToMono()),
            ("MonoToStereo", ChannelMatrix.CreateMonoToStereo()),
            ("5.1ToStereo", ChannelMatrix.Create5Point1ToStereo()),
            ("7.1ToStereo", ChannelMatrix.Create7Point1ToStereo()),
            ("7.1To5.1", ChannelMatrix.Create7Point1To5Point1()),
            ("Generic5x3", new ChannelMatrix(5, 3, new float[15])),
            ("Generic16x4", new ChannelMatrix(16, 4, new float[64]))
        };

        foreach (var (name, matrix) in configurations)
        {
            // Warmup JIT
            for (int i = 0; i < 50; i++)
            {
                matrix.Process(bufferIn, bufferOut, frameCount);
            }

            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 5000; i++)
            {
                matrix.Process(bufferIn, bufferOut, frameCount);
            }
            long end = GC.GetAllocatedBytesForCurrentThread();

            long allocated = end - start;
            Assert.True(allocated == 0, $"Matrix topology '{name}' allocated {allocated} bytes across 5000 process calls");
        }
    }

    #endregion

    #region 4. SoftKneePeakLimiter Extreme Overload Stress & Boundary Protections

    [Theory]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    [InlineData(6.0f, 1.9952623f)]   // +6 dB
    [InlineData(20.0f, 10.0f)]       // +20 dB
    [InlineData(40.0f, 100.0f)]      // +40 dB
    [InlineData(60.0f, 1000.0f)]     // +60 dB
    [InlineData(100.0f, 100000.0f)]  // +100 dB extreme stress
    public void SoftKneePeakLimiter_ExtremeOverloads_StrictlyBoundedBelowOne(float decibels, float linearPeak)
    {
        var limiter = new SoftKneePeakLimiter(threshold: 0.8f, isStereoLinked: true);
        const int frameCount = 1000;
        float[] buffer = new float[frameCount * 2];

        // Synthesize full-scale sine overloaded by +dB
        for (int f = 0; f < frameCount; f++)
        {
            float s = linearPeak * MathF.Sin(2.0f * MathF.PI * f * 100.0f / 48000.0f);
            buffer[f * 2] = s;
            buffer[f * 2 + 1] = -s; // Inverted phase in R
        }

        limiter.Process(buffer, frameCount, 2);

        Assert.True(limiter.HasClipped, $"Expected limiter to flag clipping at +{decibels} dB");

        float maxOutputPeak = 0.0f;
        float strictLimit = float.BitDecrement(1.0f);

        for (int i = 0; i < buffer.Length; i++)
        {
            float abs = MathF.Abs(buffer[i]);
            if (abs > maxOutputPeak) maxOutputPeak = abs;

            Assert.True(abs <= strictLimit,
                $"Sample {i} amplitude {abs} exceeded float.BitDecrement(1.0f)={strictLimit} at +{decibels} dB overload");
            Assert.True(abs < 1.0f,
                $"Sample {i} amplitude {abs} reached or exceeded 1.0f at +{decibels} dB overload");
        }

        _output.WriteLine($"[SoftKneePeakLimiter Overload +{decibels:F1} dB]");
        _output.WriteLine($"Input Linear Peak: {linearPeak:F4}");
        _output.WriteLine($"Max Output Peak: {maxOutputPeak:F8} (Strict Limit: {strictLimit:F8}, Delta to 1.0: {1.0f - maxOutputPeak:E6})");

        // Output peak must be closely approaching strictLimit for huge overloads, and strictly > 0.8
        Assert.True(maxOutputPeak > 0.8f);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    public void SoftKneePeakLimiter_BelowThreshold_ZeroHarmonicDistortion()
    {
        var limiter = new SoftKneePeakLimiter(threshold: 0.8f);
        const int frameCount = 2048;
        float[] original = new float[frameCount];
        float[] processed = new float[frameCount];

        // Sine wave at 0.795f (< 0.8f threshold)
        for (int i = 0; i < frameCount; i++)
        {
            original[i] = 0.795f * MathF.Sin(2.0f * MathF.PI * i * 1000.0f / 48000.0f);
            processed[i] = original[i];
        }

        limiter.Process(processed, frameCount, 1);

        Assert.False(limiter.HasClipped);

        double sumDistortionPower = 0.0;
        double sumSignalPower = 0.0;

        for (int i = 0; i < frameCount; i++)
        {
            float diff = processed[i] - original[i];
            sumDistortionPower += (double)diff * diff;
            sumSignalPower += (double)original[i] * original[i];

            // Bit-exact identity check
            Assert.Equal(original[i], processed[i]);
        }

        double thd = Math.Sqrt(sumDistortionPower / sumSignalPower);
        _output.WriteLine($"[SoftKneePeakLimiter Harmonic Distortion Below T=0.8]");
        _output.WriteLine($"Signal Amplitude: 0.7950 (Below Threshold 0.8000)");
        _output.WriteLine($"Distortion Energy: {sumDistortionPower:E8}");
        _output.WriteLine($"Signal Energy: {sumSignalPower:F4}");
        _output.WriteLine($"Total Harmonic Distortion (THD): {thd * 100.0:F8}%");
        Assert.Equal(0.0, thd);
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    public void SoftKneePeakLimiter_StereoLink_AsymmetricOverload_PreservesInterChannelRatio()
    {
        var limiter = new SoftKneePeakLimiter(threshold: 0.8f, isStereoLinked: true);

        // Frame: Left is overloaded (+20dB = 10.0f), Right is moderate (0.5f)
        // Ratio L / R = 20.0
        float[] frame = [10.0f, 0.5f];

        limiter.Process(frame, 1, 2);

        Assert.True(limiter.HasClipped);

        float outL = frame[0];
        float outR = frame[1];

        // Left must be safely bounded < 1.0f
        Assert.True(outL <= float.BitDecrement(1.0f));
        Assert.True(outL > 0.8f);

        // Inter-channel ratio must be preserved exactly
        float measuredRatio = outL / outR;
        Assert.Equal(20.0f, measuredRatio, precision: 5);
    }

    [Theory]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    [InlineData(6.0f, 1.9952623f)]
    [InlineData(20.0f, 10.0f)]
    [InlineData(40.0f, 100.0f)]
    public void SoftKneePeakLimiter_Unlinked_ExtremeOverloads_StrictlyBoundedBelowOne(float decibels, float linearPeak)
    {
        var limiter = new SoftKneePeakLimiter(threshold: 0.8f, isStereoLinked: false);
        const int frameCount = 1000;
        float[] buffer = new float[frameCount];

        for (int f = 0; f < frameCount; f++)
        {
            buffer[f] = linearPeak * MathF.Sin(2.0f * MathF.PI * f * 100.0f / 48000.0f);
        }

        limiter.Process(buffer, frameCount, 1);
        Assert.True(limiter.HasClipped);

        float strictLimit = float.BitDecrement(1.0f);
        for (int i = 0; i < buffer.Length; i++)
        {
            float abs = MathF.Abs(buffer[i]);
            Assert.True(abs <= strictLimit,
                $"Unlinked sample {i} amplitude {abs} exceeded strictLimit {strictLimit} at +{decibels}dB");
            Assert.True(abs < 1.0f);
        }
    }

    [Fact]
    [Trait("Category", "Challenger")]
    [Trait("Category", "Dsp")]
    public void SoftKneePeakLimiter_InfinityAndNaN_EdgeCaseAdversarialProbe()
    {
        // Adversarial exploration: what happens when float.PositiveInfinity enters SoftKneePeakLimiter?
        var limiterLinked = new SoftKneePeakLimiter(threshold: 0.8f, isStereoLinked: true);
        float[] frameLinked = [float.PositiveInfinity, 0.5f];
        limiterLinked.Process(frameLinked, 1, 2);

        // In linked mode, scale = saturatedPeak / Infinity = 0.0f.
        // Left channel: Infinity * 0.0f = NaN. Right channel: 0.5 * 0.0 = 0.0.
        Assert.True(float.IsNaN(frameLinked[0]), "In linked mode, Infinity * 0 produces NaN");
        Assert.Equal(0.0f, frameLinked[1]);

        // In unlinked mode, MathF.Sign(Infinity) * saturatedPeak = 1.0f * BitDecrement(1.0f).
        var limiterUnlinked = new SoftKneePeakLimiter(threshold: 0.8f, isStereoLinked: false);
        float[] frameUnlinked = [float.PositiveInfinity];
        limiterUnlinked.Process(frameUnlinked, 1, 1);
        Assert.Equal(float.BitDecrement(1.0f), frameUnlinked[0]);
    }

    #endregion
}

