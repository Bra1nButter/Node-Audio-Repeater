using System;
using NodeAudioRepeater.Core.Dsp;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public sealed class DitherTests
{
    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Dither")]
    public void XorShift128Plus_Tpdf_MatchesTheoreticalMoments()
    {
        var prng = XorShift128Plus.Create(0x123456789ABCDEF0UL);
        int n = 100000;
        double sum = 0.0;
        double sumSq = 0.0;

        for (int i = 0; i < n; i++)
        {
            float d = prng.NextTpdf();
            Assert.True(d >= -1.0f && d <= 1.0f, $"TPDF value {d} was outside [-1.0, 1.0]");
            sum += d;
            sumSq += d * d;
        }

        double mean = sum / n;
        double variance = (sumSq / n) - (mean * mean);

        // Theoretical mean = 0.0
        Assert.True(Math.Abs(mean) < 0.01, $"Mean was {mean}, expected near 0.0");

        // Theoretical variance = 1/6 ~= 0.166667
        Assert.True(variance >= 0.155 && variance <= 0.175,
            $"Variance was {variance}, expected ~0.16667");
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Dither")]
    public void DitherGenerator_ChannelsAreDecorrelated_LowPearsonCorrelation()
    {
        var generator = new DitherGenerator(2, baseSeed: 0xDEADBEEFCAFEUL);
        int n = 50000;

        double sumL = 0, sumR = 0;
        double sumL2 = 0, sumR2 = 0;
        double sumLR = 0;

        for (int i = 0; i < n; i++)
        {
            float l = generator.NextDither(0, DitherType.Tpdf);
            float r = generator.NextDither(1, DitherType.Tpdf);

            sumL += l;
            sumR += r;
            sumL2 += l * l;
            sumR2 += r * r;
            sumLR += l * r;
        }

        double meanL = sumL / n;
        double meanR = sumR / n;
        double varL = (sumL2 / n) - (meanL * meanL);
        double varR = (sumR2 / n) - (meanR * meanR);
        double cov = (sumLR / n) - (meanL * meanR);

        double pearsonR = cov / Math.Sqrt(varL * varR);

        // Pearson correlation between independent audio channels must be near 0 (|r| < 0.02)
        Assert.True(Math.Abs(pearsonR) < 0.02,
            $"Cross-channel correlation was {pearsonR}, expected < 0.02");
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Dither")]
    public void DitherGenerator_NoiseShaped_HighpassProfileReducesLowFrequencies()
    {
        var gen = new DitherGenerator(1, baseSeed: 0xABCDEF123456UL);
        int n = 10000;

        // In 1st order noise shaping H(z) = 1 - z^-1, DC frequency response is 0 (|H(1)| = 0)
        // If we sum noise-shaped dither over a long window, the DC average converges much faster to 0
        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            float d = gen.NextDither(0, DitherType.NoiseShaped);
            gen.RecordQuantizationError(0, d * 0.5f);
            sum += d;
        }

        double dcMagnitude = Math.Abs(sum / n);
        Assert.True(dcMagnitude < 0.005, $"DC magnitude of shaped dither was {dcMagnitude}");
    }
}
