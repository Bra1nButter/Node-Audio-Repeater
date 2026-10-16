using System;
using NodeAudioRepeater.Core.Dsp;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public sealed class SoftKneePeakLimiterTests
{
    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Limiter")]
    public void SoftKneePeakLimiter_BelowThreshold_BitExactIdentity()
    {
        var limiter = new SoftKneePeakLimiter(threshold: 0.8f);
        float[] samples = [-0.79f, -0.5f, 0.0f, 0.4f, 0.79f];
        float[] copy = (float[])samples.Clone();

        limiter.Process(samples, samples.Length, 1);

        for (int i = 0; i < samples.Length; i++)
        {
            Assert.Equal(copy[i], samples[i]);
        }
        Assert.False(limiter.HasClipped);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Limiter")]
    public void SoftKneePeakLimiter_AboveThreshold_SmoothlyCompressesWithoutHardClip()
    {
        var limiter = new SoftKneePeakLimiter(threshold: 0.8f);
        float[] samples = [1.2f, 1.5f, 2.0f]; // Up to +6.02 dB

        limiter.Process(samples, samples.Length, 1);

        Assert.True(limiter.HasClipped);

        for (int i = 0; i < samples.Length; i++)
        {
            Assert.True(samples[i] > 0.8f, $"Sample {i} was {samples[i]}, expected > 0.8");
            Assert.True(samples[i] < 1.0f, $"Sample {i} was {samples[i]}, expected < 1.0");
        }

        // Output at x = 2.0 with T = 0.8:
        // u = (2.0 - 0.8) / 0.2 = 6.0
        // tanh(6.0) ~= 0.9999877
        // y = 0.8 + 0.2 * 0.9999877 = 0.9999975
        Assert.True(MathF.Abs(samples[2] - 0.9999975f) < 1e-4f);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Limiter")]
    public void SoftKneePeakLimiter_StereoLinked_PreservesSpatialImage()
    {
        var limiter = new SoftKneePeakLimiter(threshold: 0.8f, isStereoLinked: true);

        // Frame: Left = 1.6f, Right = 0.8f (ratio L/R = 2.0)
        float[] stereoFrame = [1.6f, 0.8f];

        limiter.Process(stereoFrame, 1, 2);

        Assert.True(limiter.HasClipped);

        // Both channels must have been scaled by the same factor
        float ratio = stereoFrame[0] / stereoFrame[1];
        Assert.Equal(2.0f, ratio, precision: 5);

        // Left channel must be strictly bounded < 1.0
        Assert.True(stereoFrame[0] < 1.0f);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Limiter")]
    public void SoftKneePeakLimiter_ExtremeGain_StrictOutputCeiling()
    {
        var limiter = new SoftKneePeakLimiter(threshold: 0.8f);
        float[] extreme = [5.0f, 10.0f, 50.0f, 1000.0f, -500.0f];

        limiter.Process(extreme, extreme.Length, 1);

        for (int i = 0; i < extreme.Length; i++)
        {
            Assert.True(MathF.Abs(extreme[i]) < 1.0f,
                $"Extreme sample {i} produced {extreme[i]}, must be strictly < 1.0");
        }
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Limiter")]
    public void SoftKneePeakLimiter_ResetClip_ClearsStickyFlag()
    {
        var limiter = new SoftKneePeakLimiter(threshold: 0.8f);
        float[] over = [1.5f];

        limiter.Process(over, 1, 1);
        Assert.True(limiter.HasClipped);

        limiter.ResetClip();
        Assert.False(limiter.HasClipped);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Limiter")]
    public void SoftKneePeakLimiter_ZeroAllocationInvariant_NoHeapAllocations()
    {
        var limiter = new SoftKneePeakLimiter();
        float[] buffer = [0.5f, 1.2f, 0.8f, 1.9f];

        for (int i = 0; i < 20; i++)
        {
            limiter.Process(buffer, 2, 2);
        }

        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            limiter.Process(buffer, 2, 2);
        }
        long end = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, end - start);
    }
}
