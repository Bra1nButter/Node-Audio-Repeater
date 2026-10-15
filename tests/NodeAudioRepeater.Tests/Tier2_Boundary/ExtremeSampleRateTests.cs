using System;
using NodeAudioRepeater.Core.Models;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

public class ExtremeSampleRateTests
{
    [Theory]
    [Trait("Category", "Boundary")]
    [InlineData(8000)]
    [InlineData(11025)]
    [InlineData(22050)]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(88200)]
    [InlineData(96000)]
    [InlineData(176400)]
    [InlineData(192000)]
    [InlineData(352800)]
    [InlineData(384000)]
    public void AudioStreamConfig_SupportedSampleRates_Succeeds(int sampleRate)
    {
        var config = new AudioStreamConfig(256, exclusiveMode: false, sampleRate, 32, 2);
        Assert.Equal(sampleRate, config.TargetSampleRate);
    }

    [Theory]
    [Trait("Category", "Boundary")]
    [InlineData(0)]
    [InlineData(-48000)]
    [InlineData(7999)]
    [InlineData(384001)]
    [InlineData(768000)]
    public void AudioStreamConfig_OutOfRangeSampleRates_ThrowsArgumentOutOfRangeException(int invalidRate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AudioStreamConfig(256, exclusiveMode: false, invalidRate, 32, 2));
    }
}
