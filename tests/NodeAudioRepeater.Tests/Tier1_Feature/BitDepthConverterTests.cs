using System;
using NodeAudioRepeater.Core.Dsp;
using NodeAudioRepeater.Core.Models;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public sealed class BitDepthConverterTests
{
    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Conversion")]
    public void BitDepthConverter_Float32_To_Pcm16_RoundtripIdentity()
    {
        int frameCount = 1000;
        int channelCount = 2;
        int totalSamples = frameCount * channelCount;

        float[] original = new float[totalSamples];
        for (int i = 0; i < totalSamples; i++)
        {
            original[i] = MathF.Sin(2f * MathF.PI * i / 100f);
        }

        byte[] pcmBytes = new byte[totalSamples * 2];
        BitDepthConverter.ConvertFromFloat32(
            original, pcmBytes, frameCount, channelCount, 16, AudioEncoding.Pcm);

        float[] restored = new float[totalSamples];
        BitDepthConverter.ConvertToFloat32(
            pcmBytes, restored, frameCount, channelCount, 16, AudioEncoding.Pcm);

        float maxError = 0f;
        for (int i = 0; i < totalSamples; i++)
        {
            float error = MathF.Abs(original[i] - restored[i]);
            if (error > maxError) maxError = error;
        }

        // 16-bit quantization resolution is 1 / 32768 ~= 3.0517e-5
        Assert.True(maxError <= 1.0f / 32768.0f + 1e-7f,
            $"Max error was {maxError}, expected <= 1/32768");
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Conversion")]
    public void BitDepthConverter_Float32_To_Pcm24_RoundtripIdentity()
    {
        int frameCount = 1000;
        int channelCount = 2;
        int totalSamples = frameCount * channelCount;

        float[] original = new float[totalSamples];
        for (int i = 0; i < totalSamples; i++)
        {
            original[i] = MathF.Sin(2f * MathF.PI * i / 100f);
        }

        byte[] pcmBytes = new byte[totalSamples * 3];
        BitDepthConverter.ConvertFromFloat32(
            original, pcmBytes, frameCount, channelCount, 24, AudioEncoding.Pcm);

        float[] restored = new float[totalSamples];
        BitDepthConverter.ConvertToFloat32(
            pcmBytes, restored, frameCount, channelCount, 24, AudioEncoding.Pcm);

        float maxError = 0f;
        for (int i = 0; i < totalSamples; i++)
        {
            float error = MathF.Abs(original[i] - restored[i]);
            if (error > maxError) maxError = error;
        }

        // 24-bit quantization resolution is 1 / 8388608 ~= 1.192e-7
        Assert.True(maxError <= 1.0f / 8388608.0f + 1e-7f,
            $"Max error was {maxError}, expected <= 1/8388608");
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Conversion")]
    public void BitDepthConverter_BoundaryConditions_ClampingWithoutOverflow()
    {
        float[] boundaries = [0.0f, 1.0f, -1.0f, 1.5f, -2.0f, 100.0f, -100.0f];
        byte[] pcm16 = new byte[boundaries.Length * 2];
        byte[] pcm24 = new byte[boundaries.Length * 3];

        BitDepthConverter.ConvertFromFloat32(boundaries, pcm16, boundaries.Length, 1, 16, AudioEncoding.Pcm);
        BitDepthConverter.ConvertFromFloat32(boundaries, pcm24, boundaries.Length, 1, 24, AudioEncoding.Pcm);

        float[] restored16 = new float[boundaries.Length];
        float[] restored24 = new float[boundaries.Length];

        BitDepthConverter.ConvertToFloat32(pcm16, restored16, boundaries.Length, 1, 16, AudioEncoding.Pcm);
        BitDepthConverter.ConvertToFloat32(pcm24, restored24, boundaries.Length, 1, 24, AudioEncoding.Pcm);

        // Clamped values must not exceed [-1.0, 1.0]
        for (int i = 0; i < boundaries.Length; i++)
        {
            Assert.True(restored16[i] >= -1.0f && restored16[i] <= 1.0f);
            Assert.True(restored24[i] >= -1.0f && restored24[i] <= 1.0f);
        }

        // Value 1.5f clamped to 1.0f:
        Assert.True(MathF.Abs(restored16[3] - 1.0f) < 0.001f);
        Assert.True(MathF.Abs(restored24[3] - 1.0f) < 0.0001f);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Conversion")]
    public void BitDepthConverter_NaNAndInfinity_ProtectedDefensively()
    {
        float[] dangerous = [float.NaN, float.PositiveInfinity, float.NegativeInfinity];
        byte[] pcm16 = new byte[dangerous.Length * 2];

        // Should not throw and should handle gracefully
        BitDepthConverter.ConvertFromFloat32(dangerous, pcm16, dangerous.Length, 1, 16, AudioEncoding.Pcm);

        float[] restored = new float[dangerous.Length];
        BitDepthConverter.ConvertToFloat32(pcm16, restored, dangerous.Length, 1, 16, AudioEncoding.Pcm);

        // NaN converts to 0.0f
        Assert.Equal(0.0f, restored[0]);
        // Positive infinity clamps to 1.0f
        Assert.True(MathF.Abs(restored[1] - 1.0f) < 0.001f);
        // Negative infinity clamps to -1.0f
        Assert.True(MathF.Abs(restored[2] - (-1.0f)) < 0.001f);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Conversion")]
    public void BitDepthConverter_Packed24Bit_LittleEndianOrderVerified()
    {
        // Test sample: +0.5f in 24-bit is 0.5 * 8388608 = 4194304 = 0x00400000
        // Little endian: Byte0=0x00, Byte1=0x00, Byte2=0x40
        float[] sample = [0.5f];
        byte[] pcm24 = new byte[3];

        BitDepthConverter.ConvertFromFloat32(sample, pcm24, 1, 1, 24, AudioEncoding.Pcm);

        Assert.Equal(0x00, pcm24[0]);
        Assert.Equal(0x00, pcm24[1]);
        Assert.Equal(0x40, pcm24[2]);
    }

    [Fact]
    [Trait("Category", "Dsp")]
    [Trait("Category", "Conversion")]
    public void BitDepthConverter_ZeroAllocationInvariant_NoHeapAllocations()
    {
        float[] src = new float[256];
        byte[] dst = new byte[256 * 2];

        // Warmup
        for (int i = 0; i < 20; i++)
        {
            BitDepthConverter.ConvertFromFloat32(src, dst, 128, 2, 16, AudioEncoding.Pcm);
            BitDepthConverter.ConvertToFloat32(dst, src, 128, 2, 16, AudioEncoding.Pcm);
        }

        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            BitDepthConverter.ConvertFromFloat32(src, dst, 128, 2, 16, AudioEncoding.Pcm);
            BitDepthConverter.ConvertToFloat32(dst, src, 128, 2, 16, AudioEncoding.Pcm);
        }
        long end = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, end - start);
    }
}
