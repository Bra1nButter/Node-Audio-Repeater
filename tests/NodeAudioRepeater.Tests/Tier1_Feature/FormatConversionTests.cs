using System;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class FormatConversionTests
{
    [Fact]
    [Trait("Category", "Conversion")]
    public void AudioFormat_CanonicalFactory_CreatesExpectedFormat()
    {
        var format = AudioFormat.Canonical(48000, 2);

        Assert.Equal(48000, format.SampleRate);
        Assert.Equal(32, format.BitDepth);
        Assert.Equal(2, format.Channels);
        Assert.Equal(AudioEncoding.IeeeFloat, format.Encoding);
        Assert.True(format.IsFloat);
        Assert.Equal(4, format.BytesPerSample);
        Assert.Equal(8, format.BytesPerFrame);
        Assert.Equal(384000, format.AverageBytesPerSecond);
    }

    [Fact]
    [Trait("Category", "Conversion")]
    public void AudioFormat_Pcm16And24Factories_CreateExpectedFormats()
    {
        var pcm16 = AudioFormat.Pcm16(44100, 2);
        Assert.Equal(44100, pcm16.SampleRate);
        Assert.Equal(16, pcm16.BitDepth);
        Assert.False(pcm16.IsFloat);
        Assert.Equal(2, pcm16.BytesPerSample);
        Assert.Equal(4, pcm16.BytesPerFrame);
        Assert.Equal(176400, pcm16.AverageBytesPerSecond);

        var pcm24 = AudioFormat.Pcm24(96000, 6);
        Assert.Equal(96000, pcm24.SampleRate);
        Assert.Equal(24, pcm24.BitDepth);
        Assert.Equal(6, pcm24.Channels);
        Assert.False(pcm24.IsFloat);
        Assert.Equal(3, pcm24.BytesPerSample);
        Assert.Equal(18, pcm24.BytesPerFrame);
        Assert.Equal(1728000, pcm24.AverageBytesPerSecond);
    }

    [Fact]
    [Trait("Category", "Conversion")]
    public void BufferConverter_Float32_RoundtripIdentity()
    {
        int frameCount = 128;
        int channels = 2;
        int totalSamples = frameCount * channels;

        float[] source = new float[totalSamples];
        for (int i = 0; i < totalSamples; i++)
        {
            source[i] = (float)Math.Sin(i * 0.1);
        }

        byte[] byteBuffer = new byte[totalSamples * 4];
        float[] destination = new float[totalSamples];

        BufferConverter.ConvertFromFloat32(source, byteBuffer, frameCount, channels, 32, AudioEncoding.IeeeFloat);
        BufferConverter.ConvertToFloat32(byteBuffer, destination, frameCount, channels, 32, AudioEncoding.IeeeFloat);

        for (int i = 0; i < totalSamples; i++)
        {
            Assert.Equal(source[i], destination[i]);
        }
    }

    [Fact]
    [Trait("Category", "Conversion")]
    public void BufferConverter_Pcm16_RoundtripAccuracy()
    {
        int frameCount = 256;
        int channels = 2;
        int totalSamples = frameCount * channels;

        float[] source = new float[totalSamples];
        for (int i = 0; i < totalSamples; i++)
        {
            source[i] = (float)Math.Sin(2.0 * Math.PI * 440.0 * i / (48000.0 * channels));
        }

        byte[] byteBuffer = new byte[totalSamples * 2];
        float[] reconstructed = new float[totalSamples];

        BufferConverter.ConvertFromFloat32(source, byteBuffer, frameCount, channels, 16, AudioEncoding.Pcm);
        BufferConverter.ConvertToFloat32(byteBuffer, reconstructed, frameCount, channels, 16, AudioEncoding.Pcm);

        // Max error for 16-bit integer quantization is 1/32768 approx 3.05e-5
        for (int i = 0; i < totalSamples; i++)
        {
            Assert.InRange(Math.Abs(source[i] - reconstructed[i]), 0.0f, 0.0001f);
        }
    }

    [Fact]
    [Trait("Category", "Conversion")]
    public void BufferConverter_Pcm24_RoundtripAccuracy()
    {
        int frameCount = 256;
        int channels = 2;
        int totalSamples = frameCount * channels;

        float[] source = new float[totalSamples];
        for (int i = 0; i < totalSamples; i++)
        {
            source[i] = (float)(0.75 * Math.Cos(2.0 * Math.PI * 1000.0 * i / (96000.0 * channels)));
        }

        byte[] byteBuffer = new byte[totalSamples * 3];
        float[] reconstructed = new float[totalSamples];

        BufferConverter.ConvertFromFloat32(source, byteBuffer, frameCount, channels, 24, AudioEncoding.Pcm);
        BufferConverter.ConvertToFloat32(byteBuffer, reconstructed, frameCount, channels, 24, AudioEncoding.Pcm);

        // Max error for 24-bit integer quantization is 1/8388608 approx 1.19e-7
        for (int i = 0; i < totalSamples; i++)
        {
            Assert.InRange(Math.Abs(source[i] - reconstructed[i]), 0.0f, 0.000001f);
        }
    }
}
