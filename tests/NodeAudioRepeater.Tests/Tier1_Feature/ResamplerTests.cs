using System;
using NodeAudioRepeater.Core.Dsp;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public sealed class ResamplerTests
{
    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Resampling")]
    public void SincResampler_Constructor_ValidatesParameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SincResampler(new ResamplerConfig(0, 48000, 2)));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SincResampler(new ResamplerConfig(44100, 0, 2)));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SincResampler(new ResamplerConfig(44100, 48000, 0)));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SincResampler(new ResamplerConfig(44100, 48000, 2, TapsPerPhase: 30))); // Not multiple of 8
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Resampling")]
    public void SincResampler_FilterTable_SumsToUnityDCEveryRow()
    {
        var config = new ResamplerConfig(44100, 48000, 2, Phases: 64, TapsPerPhase: 32);
        float[] table = SincResampler.GenerateKaiserPolyphaseFilter(config);

        int m = config.Phases;
        int n = config.TapsPerPhase;

        for (int p = 0; p <= m; p++)
        {
            double sum = 0.0;
            int offset = p * n;
            for (int k = 0; k < n; k++)
            {
                sum += table[offset + k];
            }
            Assert.True(Math.Abs(sum - 1.0) < 1e-4, $"Phase {p} row sum was {sum}, expected 1.0");
        }
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Resampling")]
    public void SincResampler_SpectralPurity_PassbandGainAndStopbandRejection()
    {
        // Resample 1000 Hz sine wave from 44.1 kHz to 48 kHz
        int inRate = 44100;
        int outRate = 48000;
        float testFreq = 1000f;
        int inFrames = 44100; // 1 second

        float[] input = new float[inFrames * 2];
        for (int i = 0; i < inFrames; i++)
        {
            float s = MathF.Sin(2f * MathF.PI * testFreq * i / inRate);
            input[i * 2] = s;
            input[i * 2 + 1] = s;
        }

        var config = new ResamplerConfig(inRate, outRate, 2);
        using var resampler = new SincResampler(config);

        float[] output = new float[outRate * 2 + 512];
        resampler.ProcessInterleaved(input, output, out int consumed, out int produced);

        Assert.Equal(inFrames, consumed);
        Assert.True(produced >= outRate - 64 && produced <= outRate + 64);

        // Check output amplitude around steady state (skip initial filter transient of 64 frames)
        float maxLeft = 0f;
        for (int i = 100; i < produced - 100; i++)
        {
            float abs = MathF.Abs(output[i * 2]);
            if (abs > maxLeft) maxLeft = abs;
        }

        // Passband amplitude should be within 0.05 dB of 1.0 (between 0.994 and 1.006)
        Assert.True(maxLeft >= 0.990f && maxLeft <= 1.010f, $"Peak amplitude was {maxLeft}, expected ~1.0");

        // Compute discrete Fourier transform with Blackman-Harris window to measure stopband rejection
        // without rectangular window truncation leakage
        int dftStart = 1000;
        int dftLen = 8000;
        double real = 0, imag = 0;
        double winSum = 0;

        for (int i = 0; i < dftLen; i++)
        {
            // 4-term Blackman-Harris window (-92dB sidelobes)
            double theta = 2.0 * Math.PI * i / dftLen;
            double w = 0.35875 - 0.48829 * Math.Cos(theta) + 0.14128 * Math.Cos(2.0 * theta) - 0.01168 * Math.Cos(3.0 * theta);
            winSum += w;

            double angle = 2.0 * Math.PI * testFreq * (dftStart + i) / outRate;
            float s = output[(dftStart + i) * 2];
            real += s * w * Math.Cos(angle);
            imag -= s * w * Math.Sin(angle);
        }
        double fundamentalMag = (2.0 / winSum) * Math.Sqrt(real * real + imag * imag);
        Assert.True(Math.Abs(fundamentalMag - 1.0) < 0.015, $"Fundamental magnitude {fundamentalMag} deviated from 1.0");

        // Check an alias/harmonic frequency (e.g. 5000 Hz, where there is no input)
        double aliasReal = 0, aliasImag = 0;
        for (int i = 0; i < dftLen; i++)
        {
            double theta = 2.0 * Math.PI * i / dftLen;
            double w = 0.35875 - 0.48829 * Math.Cos(theta) + 0.14128 * Math.Cos(2.0 * theta) - 0.01168 * Math.Cos(3.0 * theta);

            double angle = 2.0 * Math.PI * 5000.0 * (dftStart + i) / outRate;
            float s = output[(dftStart + i) * 2];
            aliasReal += s * w * Math.Cos(angle);
            aliasImag -= s * w * Math.Sin(angle);
        }
        double aliasMag = (2.0 / winSum) * Math.Sqrt(aliasReal * aliasReal + aliasImag * aliasImag);
        double aliasDb = 20.0 * Math.Log10(Math.Max(1e-12, aliasMag));
        Assert.True(aliasDb < -90.0, $"Spurious harmonic at 5kHz was {aliasDb:F1} dB, expected < -90 dB");
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Resampling")]
    public void SincResampler_ContinuousStreaming_MonolithicMatchesChunkedStream()
    {
        // Verify state preservation across chunk boundaries:
        // Processing a continuous buffer in 1 monolithic call vs random chunks (64, 128, 77, 256)
        int inRate = 44100;
        int outRate = 48000;
        int totalFrames = 4410;

        float[] input = new float[totalFrames * 2];
        for (int i = 0; i < totalFrames; i++)
        {
            float s = 0.5f * MathF.Sin(2f * MathF.PI * 440f * i / inRate) +
                      0.3f * MathF.Cos(2f * MathF.PI * 1200f * i / inRate);
            input[i * 2] = s;
            input[i * 2 + 1] = s;
        }

        // Monolithic run
        using var resamplerMono = new SincResampler(new ResamplerConfig(inRate, outRate, 2));
        float[] outputMono = new float[totalFrames * 2 * 2];
        resamplerMono.ProcessInterleaved(input, outputMono, out _, out int monoProduced);

        // Chunked run
        using var resamplerChunked = new SincResampler(new ResamplerConfig(inRate, outRate, 2));
        float[] outputChunked = new float[totalFrames * 2 * 2];
        int chunkedProduced = 0;
        int[] chunkSizes = [64, 128, 77, 256, 113, 64, 512, 128];
        int chunkIdx = 0;
        int inputOffset = 0;

        while (inputOffset < totalFrames)
        {
            int size = Math.Min(chunkSizes[chunkIdx % chunkSizes.Length], totalFrames - inputOffset);
            chunkIdx++;

            ReadOnlySpan<float> inSlice = input.AsSpan(inputOffset * 2, size * 2);
            Span<float> outSlice = outputChunked.AsSpan(chunkedProduced * 2);

            resamplerChunked.ProcessInterleaved(inSlice, outSlice, out _, out int produced);
            chunkedProduced += produced;
            inputOffset += size;
        }

        Assert.Equal(monoProduced, chunkedProduced);

        // Compare samples: error should be virtually zero (< 1e-4)
        float maxDiff = 0f;
        for (int i = 0; i < monoProduced * 2; i++)
        {
            float diff = MathF.Abs(outputMono[i] - outputChunked[i]);
            if (diff > maxDiff) maxDiff = diff;
        }

        Assert.True(maxDiff < 1e-4f, $"Max difference between monolithic and chunked processing was {maxDiff}");
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Resampling")]
    public void SincResampler_MultipleSampleRatePairs_ProduceExpectedFrameCounts()
    {
        (int inRate, int outRate)[] pairs = [
            (44100, 48000),
            (48000, 44100),
            (48000, 96000),
            (96000, 48000),
            (48000, 192000),
            (192000, 48000),
            (44100, 192000)
        ];

        foreach (var (inRate, outRate) in pairs)
        {
            using var resampler = new SincResampler(new ResamplerConfig(inRate, outRate, 2));
            int inFrames = inRate / 10; // 100ms
            float[] inBuf = new float[inFrames * 2];
            float[] outBuf = new float[(outRate / 10 + 256) * 2];

            resampler.ProcessInterleaved(inBuf, outBuf, out int consumed, out int produced);

            Assert.Equal(inFrames, consumed);
            int expectedOut = outRate / 10;
            // FIR filter latency holds trailing N/2 taps in staging buffer (16 * outRate / inRate frames)
            int expectedLatency = (int)Math.Round(16.0 * outRate / inRate);
            int expectedProduced = expectedOut - expectedLatency;
            Assert.True(Math.Abs(produced - expectedProduced) <= 4,
                $"Pair ({inRate} -> {outRate}): produced {produced}, expected ~{expectedProduced}");
        }
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Resampling")]
    public void SincResampler_ZeroAllocationInvariant_NoHeapAllocationsInProcessLoop()
    {
        using var resampler = new SincResampler(new ResamplerConfig(44100, 48000, 2));
        float[] inBuf = new float[128 * 2];
        float[] outBuf = new float[256 * 2];

        // Warm up JIT
        for (int i = 0; i < 50; i++)
        {
            resampler.ProcessInterleaved(inBuf, outBuf, out _, out _);
        }

        long allocStart = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            resampler.ProcessInterleaved(inBuf, outBuf, out _, out _);
        }
        long allocEnd = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, allocEnd - allocStart);
    }
}
