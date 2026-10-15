using System;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

public class BufferConverterBoundaryTests
{
    [Fact]
    [Trait("Category", "Boundary")]
    public void BufferConverter_Pcm16_ClippingExtremes_DoesNotWrapAround()
    {
        float[] source = { -5.0f, -1.0f, 0.0f, 1.0f, 10.0f };
        byte[] destination = new byte[source.Length * 2];
        float[] reconstructed = new float[source.Length];

        BufferConverter.ConvertFromFloat32(source, destination, source.Length, 1, 16, AudioEncoding.Pcm);
        BufferConverter.ConvertToFloat32(destination, reconstructed, source.Length, 1, 16, AudioEncoding.Pcm);

        // Negative clipped to -1.0
        Assert.Equal(-1.0f, reconstructed[0]);
        Assert.Equal(-1.0f, reconstructed[1]);

        // Zero remains zero
        Assert.Equal(0.0f, reconstructed[2]);

        // Positive clipped to 32767 / 32768 approx 0.999969f
        Assert.InRange(reconstructed[3], 0.9999f, 1.0f);
        Assert.InRange(reconstructed[4], 0.9999f, 1.0f);
    }

    [Fact]
    [Trait("Category", "Boundary")]
    public void BufferConverter_Pcm24_ClippingExtremes_DoesNotWrapAround()
    {
        float[] source = { -100.0f, -1.0f, 0.0f, 1.0f, 50.0f };
        byte[] destination = new byte[source.Length * 3];
        float[] reconstructed = new float[source.Length];

        BufferConverter.ConvertFromFloat32(source, destination, source.Length, 1, 24, AudioEncoding.Pcm);
        BufferConverter.ConvertToFloat32(destination, reconstructed, source.Length, 1, 24, AudioEncoding.Pcm);

        // Negative clamped to -1.0
        Assert.Equal(-1.0f, reconstructed[0]);
        Assert.Equal(-1.0f, reconstructed[1]);

        // Zero remains zero
        Assert.Equal(0.0f, reconstructed[2]);

        // Positive clamped to 8388607 / 8388608 approx 0.99999988f
        Assert.InRange(reconstructed[3], 0.99999f, 1.0f);
        Assert.InRange(reconstructed[4], 0.99999f, 1.0f);
    }

    [Fact]
    [Trait("Category", "Boundary")]
    public void BufferConverter_BufferTooSmall_ThrowsArgumentException()
    {
        float[] source = new float[128];
        byte[] tooSmallByteDest = new byte[64]; // Needs 128 * 2 = 256 bytes for 16-bit

        Assert.Throws<ArgumentException>(() =>
            BufferConverter.ConvertFromFloat32(source, tooSmallByteDest, 64, 2, 16, AudioEncoding.Pcm));

        byte[] validBytes = new byte[256];
        float[] tooSmallFloatDest = new float[64]; // Needs 128 floats

        Assert.Throws<ArgumentException>(() =>
            BufferConverter.ConvertToFloat32(validBytes, tooSmallFloatDest, 64, 2, 16, AudioEncoding.Pcm));
    }

    [Fact]
    [Trait("Category", "Boundary")]
    public void BufferConverter_UnsupportedBitDepth_ThrowsNotSupportedException()
    {
        float[] source = new float[64];
        byte[] dest = new byte[64];

        Assert.Throws<NotSupportedException>(() =>
            BufferConverter.ConvertFromFloat32(source, dest, 64, 1, 8, AudioEncoding.Pcm));

        Assert.Throws<NotSupportedException>(() =>
            BufferConverter.ConvertToFloat32(dest, source, 64, 1, 48, AudioEncoding.Pcm));
    }
}
