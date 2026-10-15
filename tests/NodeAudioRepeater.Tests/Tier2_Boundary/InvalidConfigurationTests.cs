using System;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

public class InvalidConfigurationTests
{
    [Theory]
    [Trait("Category", "Boundary")]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(20)]
    [InlineData(64)]
    public void AudioStreamConfig_UnsupportedBitDepths_ThrowsArgumentOutOfRangeException(int bitDepth)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AudioStreamConfig(256, false, 48000, bitDepth, 2));
    }

    [Theory]
    [Trait("Category", "Boundary")]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(33)]
    [InlineData(128)]
    public void AudioStreamConfig_InvalidChannelCounts_ThrowsArgumentOutOfRangeException(int channels)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AudioStreamConfig(256, false, 48000, 32, channels));
    }

    [Theory]
    [Trait("Category", "Boundary")]
    [InlineData(0, 16, 2)]
    [InlineData(48000, 15, 2)]
    [InlineData(48000, 16, 0)]
    public void AudioFormat_InvalidParameters_ThrowsArgumentOutOfRangeException(int sampleRate, int bitDepth, int channels)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AudioFormat(sampleRate, bitDepth, channels));
    }

    [Fact]
    [Trait("Category", "Boundary")]
    public void MockAudioStreamClient_NullArguments_ThrowsArgumentNullException()
    {
        var validDev = new AudioDeviceInfo("id", "name", AudioDeviceFlow.Capture, AudioFormat.Canonical(), true);
        var validConfig = AudioStreamConfig.Standard();

        Assert.Throws<ArgumentNullException>(() => new MockAudioStreamClient(null!, validConfig));
        Assert.Throws<ArgumentNullException>(() => new MockAudioStreamClient(validDev, null!));
    }

    [Fact]
    [Trait("Category", "Boundary")]
    public void BufferConverter_NullPointer_ThrowsArgumentNullException()
    {
        float[] dst = new float[128];
        Assert.Throws<ArgumentNullException>(() =>
            BufferConverter.ConvertToFloat32(IntPtr.Zero, dst, 64, 2, 32, AudioEncoding.IeeeFloat));

        float[] src = new float[128];
        Assert.Throws<ArgumentNullException>(() =>
            BufferConverter.ConvertFromFloat32(src, IntPtr.Zero, 64, 2, 32, AudioEncoding.IeeeFloat));
    }
}
