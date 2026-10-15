using System;
using NodeAudioRepeater.Core.Models;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

public class ExtremeBufferSizesTests
{
    [Theory]
    [Trait("Category", "Boundary")]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(256)]
    [InlineData(512)]
    [InlineData(1024)]
    [InlineData(2048)]
    [InlineData(4096)]
    [InlineData(8192)]
    public void AudioStreamConfig_ValidBufferFrameSizes_Succeeds(int validFrames)
    {
        var config = new AudioStreamConfig(validFrames, exclusiveMode: true, 48000, 32, 2);
        Assert.Equal(validFrames, config.BufferFrameSize);
    }

    [Theory]
    [Trait("Category", "Boundary")]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(15)]
    [InlineData(8193)]
    [InlineData(16384)]
    public void AudioStreamConfig_OutOfRangeBufferFrameSizes_ThrowsArgumentOutOfRangeException(int invalidFrames)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AudioStreamConfig(invalidFrames, exclusiveMode: true, 48000, 32, 2));
    }
}
