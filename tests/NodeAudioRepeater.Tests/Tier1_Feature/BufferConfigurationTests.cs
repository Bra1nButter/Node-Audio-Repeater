using System;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class BufferConfigurationTests
{
    [Theory]
    [Trait("Category", "Buffer")]
    [InlineData(64, 48000, 1.3333333333333333)]
    [InlineData(128, 48000, 2.6666666666666665)]
    [InlineData(256, 48000, 5.333333333333333)]
    [InlineData(512, 48000, 10.666666666666666)]
    [InlineData(128, 44100, 2.9024943310657596)]
    [InlineData(64, 96000, 0.6666666666666666)]
    [InlineData(64, 192000, 0.3333333333333333)]
    public void AudioStreamConfig_CalculatesExpectedLatency(int frames, int sampleRate, double expectedMs)
    {
        var config = new AudioStreamConfig(frames, exclusiveMode: true, sampleRate, 32, 2);

        Assert.Equal(expectedMs, config.LatencyMilliseconds, precision: 4);
    }

    [Theory]
    [Trait("Category", "Buffer")]
    [InlineData(64, 48000, 13333L)]
    [InlineData(128, 48000, 26667L)]
    [InlineData(256, 48000, 53333L)]
    [InlineData(512, 48000, 106667L)]
    [InlineData(128, 44100, 29025L)]
    [InlineData(64, 96000, 6667L)]
    [InlineData(64, 192000, 3333L)]
    public void WasapiAudioClient_ComputeHnsDuration_CalculatesAccurateUnits(int frames, int sampleRate, long expectedHns)
    {
        long actualHns = WasapiAudioClient.ComputeHnsDuration(frames, sampleRate);
        Assert.Equal(expectedHns, actualHns);
    }

    [Fact]
    [Trait("Category", "Buffer")]
    public void AudioStreamConfig_UltraLowLatencyPreset_HasExpectedDefaults()
    {
        var config = AudioStreamConfig.UltraLowLatency(48000, 2, 64);

        Assert.Equal(64, config.BufferFrameSize);
        Assert.True(config.ExclusiveMode);
        Assert.Equal(48000, config.TargetSampleRate);
        Assert.Equal(32, config.TargetBitDepth);
        Assert.Equal(2, config.TargetChannels);
        Assert.True(config.EnableMmcss);
        Assert.True(config.AutoFallbackToShared);
        Assert.True(config.TargetFormat.IsFloat);
    }

    [Fact]
    [Trait("Category", "Buffer")]
    public void AudioStreamConfig_StandardPreset_HasExpectedDefaults()
    {
        var config = AudioStreamConfig.Standard(48000, 2, 256);

        Assert.Equal(256, config.BufferFrameSize);
        Assert.False(config.ExclusiveMode);
        Assert.Equal(48000, config.TargetSampleRate);
        Assert.Equal(32, config.TargetBitDepth);
        Assert.Equal(2, config.TargetChannels);
    }

    [Fact]
    [Trait("Category", "Buffer")]
    public void AudioStreamConfig_TargetFormat_MatchesConfiguredBitDepthAndChannels()
    {
        var pcmConfig = new AudioStreamConfig(128, false, 44100, 16, 1);
        Assert.Equal(16, pcmConfig.TargetFormat.BitDepth);
        Assert.Equal(AudioEncoding.Pcm, pcmConfig.TargetFormat.Encoding);
        Assert.Equal(1, pcmConfig.TargetFormat.Channels);
        Assert.False(pcmConfig.TargetFormat.IsFloat);
    }
}
