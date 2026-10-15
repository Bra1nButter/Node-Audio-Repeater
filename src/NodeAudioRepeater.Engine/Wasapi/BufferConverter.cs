using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Engine.Wasapi;

/// <summary>
/// High-performance format converter transforming hardware audio buffers (PCM16, PCM24, Float32)
/// to and from canonical IEEE Float32 spans without heap allocations.
/// </summary>
public static unsafe class BufferConverter
{
    private const float Inv32768 = 1.0f / 32768.0f;
    private const float Inv8388608 = 1.0f / 8388608.0f;

    /// <summary>
    /// Decodes hardware buffer memory to a canonical Float32 destination span.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ConvertToFloat32(
        IntPtr sourcePointer,
        Span<float> destination,
        int frameCount,
        int channelCount,
        int bitDepth,
        AudioEncoding encoding)
    {
        if (sourcePointer == IntPtr.Zero)
            throw new ArgumentNullException(nameof(sourcePointer));

        if (bitDepth != 16 && bitDepth != 24 && bitDepth != 32)
            throw new NotSupportedException($"Unsupported hardware bit depth: {bitDepth} bits.");

        int totalSamples = frameCount * channelCount;
        if (destination.Length < totalSamples)
            throw new ArgumentException("Destination span is too small for the requested samples.", nameof(destination));

        if (encoding == AudioEncoding.IeeeFloat || bitDepth == 32)
        {
            new ReadOnlySpan<float>((void*)sourcePointer, totalSamples).CopyTo(destination);
            return;
        }

        if (bitDepth == 16)
        {
            short* pSrc = (short*)sourcePointer;
            for (int i = 0; i < totalSamples; i++)
            {
                destination[i] = pSrc[i] * Inv32768;
            }
            return;
        }

        if (bitDepth == 24)
        {
            byte* pSrc = (byte*)sourcePointer;
            for (int i = 0; i < totalSamples; i++)
            {
                int b0 = pSrc[0];
                int b1 = pSrc[1];
                int b2 = (sbyte)pSrc[2]; // Sign-extend 24-bit integer
                int raw24 = b0 | (b1 << 8) | (b2 << 16);
                destination[i] = raw24 * Inv8388608;
                pSrc += 3;
            }
            return;
        }
    }

    /// <summary>
    /// Decodes hardware buffer bytes from a managed span to a canonical Float32 destination span.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ConvertToFloat32(
        ReadOnlySpan<byte> sourceBytes,
        Span<float> destination,
        int frameCount,
        int channelCount,
        int bitDepth,
        AudioEncoding encoding)
    {
        if (bitDepth != 16 && bitDepth != 24 && bitDepth != 32)
            throw new NotSupportedException($"Unsupported hardware bit depth: {bitDepth} bits.");

        int bytesRequired = frameCount * channelCount * (bitDepth / 8);
        if (sourceBytes.Length < bytesRequired)
            throw new ArgumentException("Source byte span is too small for the requested frames and bit depth.", nameof(sourceBytes));

        fixed (byte* pSource = sourceBytes)
        {
            ConvertToFloat32((IntPtr)pSource, destination, frameCount, channelCount, bitDepth, encoding);
        }
    }

    /// <summary>
    /// Encodes a canonical Float32 source span to hardware buffer memory.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ConvertFromFloat32(
        ReadOnlySpan<float> source,
        IntPtr destinationPointer,
        int frameCount,
        int channelCount,
        int bitDepth,
        AudioEncoding encoding)
    {
        if (destinationPointer == IntPtr.Zero)
            throw new ArgumentNullException(nameof(destinationPointer));

        if (bitDepth != 16 && bitDepth != 24 && bitDepth != 32)
            throw new NotSupportedException($"Unsupported hardware bit depth: {bitDepth} bits.");

        int totalSamples = frameCount * channelCount;
        if (source.Length < totalSamples)
            throw new ArgumentException("Source span does not contain enough samples.", nameof(source));

        if (encoding == AudioEncoding.IeeeFloat || bitDepth == 32)
        {
            source.Slice(0, totalSamples).CopyTo(new Span<float>((void*)destinationPointer, totalSamples));
            return;
        }

        if (bitDepth == 16)
        {
            short* pDst = (short*)destinationPointer;
            for (int i = 0; i < totalSamples; i++)
            {
                float s = Math.Clamp(source[i], -1.0f, 1.0f);
                int pcm = (int)Math.Round(s * 32768.0f);
                pDst[i] = (short)Math.Clamp(pcm, -32768, 32767);
            }
            return;
        }

        if (bitDepth == 24)
        {
            byte* pDst = (byte*)destinationPointer;
            for (int i = 0; i < totalSamples; i++)
            {
                float s = Math.Clamp(source[i], -1.0f, 1.0f);
                int val24 = (int)Math.Round(s * 8388608.0f);
                val24 = Math.Clamp(val24, -8388608, 8388607);

                pDst[0] = (byte)(val24 & 0xFF);
                pDst[1] = (byte)((val24 >> 8) & 0xFF);
                pDst[2] = (byte)((val24 >> 16) & 0xFF);
                pDst += 3;
            }
            return;
        }
    }

    /// <summary>
    /// Encodes a canonical Float32 source span to a managed destination byte span.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ConvertFromFloat32(
        ReadOnlySpan<float> source,
        Span<byte> destinationBytes,
        int frameCount,
        int channelCount,
        int bitDepth,
        AudioEncoding encoding)
    {
        if (bitDepth != 16 && bitDepth != 24 && bitDepth != 32)
            throw new NotSupportedException($"Unsupported hardware bit depth: {bitDepth} bits.");

        int bytesRequired = frameCount * channelCount * (bitDepth / 8);
        if (destinationBytes.Length < bytesRequired)
            throw new ArgumentException("Destination byte span is too small for the requested frames and bit depth.", nameof(destinationBytes));

        fixed (byte* pDest = destinationBytes)
        {
            ConvertFromFloat32(source, (IntPtr)pDest, frameCount, channelCount, bitDepth, encoding);
        }
    }
}
