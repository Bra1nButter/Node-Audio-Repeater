using System;
using System.Collections.Generic;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Models;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public sealed class QualityModeResolverTests
{
    private readonly QualityModeResolver _resolver = new();

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "QualityMode")]
    public void QualityModeResolver_Manual_ReturnsConfiguredFormat()
    {
        var manualFormat = new AudioFormat(88200, 24, 4, AudioEncoding.Pcm);
        var sources = new List<AudioFormat>
        {
            AudioFormat.Canonical(48000, 2),
            new(96000, 32, 6, AudioEncoding.IeeeFloat)
        };

        var resolved = _resolver.Resolve(QualityMode.Manual, sources, manualFormat);

        Assert.Equal(88200, resolved.SampleRate);
        Assert.Equal(24, resolved.BitDepth);
        Assert.Equal(4, resolved.Channels);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "QualityMode")]
    public void QualityModeResolver_AutoWorstSource_ResolvesLowestCommonDenominator()
    {
        var sources = new List<AudioFormat>
        {
            new(44100, 16, 2, AudioEncoding.Pcm),
            new(96000, 24, 6, AudioEncoding.Pcm),
            new(48000, 32, 1, AudioEncoding.IeeeFloat)
        };

        var resolved = _resolver.Resolve(QualityMode.AutoWorstSource, sources);

        // Min SampleRate: 44100, Min BitDepth: 16, Min Channels: 1
        Assert.Equal(44100, resolved.SampleRate);
        Assert.Equal(16, resolved.BitDepth);
        Assert.Equal(1, resolved.Channels);
        Assert.Equal(AudioEncoding.Pcm, resolved.Encoding);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "QualityMode")]
    public void QualityModeResolver_AutoBestSource_ResolvesHighestFidelity()
    {
        var sources = new List<AudioFormat>
        {
            new(44100, 16, 2, AudioEncoding.Pcm),
            new(96000, 24, 6, AudioEncoding.Pcm),
            new(48000, 32, 1, AudioEncoding.IeeeFloat)
        };

        var resolved = _resolver.Resolve(QualityMode.AutoBestSource, sources);

        // Max SampleRate: 96000, Max BitDepth: 32, Max Channels: 6
        Assert.Equal(96000, resolved.SampleRate);
        Assert.Equal(32, resolved.BitDepth);
        Assert.Equal(6, resolved.Channels);
        Assert.Equal(AudioEncoding.IeeeFloat, resolved.Encoding);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "QualityMode")]
    public void QualityModeResolver_EmptySources_ReturnsDefaultFallback()
    {
        var resolved = _resolver.Resolve(QualityMode.AutoWorstSource, []);

        Assert.Equal(48000, resolved.SampleRate);
        Assert.Equal(32, resolved.BitDepth);
        Assert.Equal(2, resolved.Channels);
        Assert.Equal(AudioEncoding.IeeeFloat, resolved.Encoding);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "QualityMode")]
    public void QualityModeResolver_SingleSource_PreservesFormat()
    {
        var single = new AudioFormat(88200, 24, 4, AudioEncoding.Pcm);
        var sources = new List<AudioFormat> { single };

        var resolvedWorst = _resolver.Resolve(QualityMode.AutoWorstSource, sources);
        var resolvedBest = _resolver.Resolve(QualityMode.AutoBestSource, sources);

        Assert.Equal(88200, resolvedWorst.SampleRate);
        Assert.Equal(24, resolvedWorst.BitDepth);
        Assert.Equal(4, resolvedWorst.Channels);

        Assert.Equal(88200, resolvedBest.SampleRate);
        Assert.Equal(24, resolvedBest.BitDepth);
        Assert.Equal(4, resolvedBest.Channels);
    }
}
