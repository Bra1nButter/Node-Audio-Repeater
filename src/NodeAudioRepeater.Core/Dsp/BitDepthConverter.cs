using System;
using System.Runtime.CompilerServices;
using NodeAudioRepeater.Core.Models;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// High-speed zero-allocation bit-depth converter with defensive bounds protection,
/// TPDF dithering, and highpass noise shaping.
/// </summary>
public static unsafe class BitDepthConverter
{
    private const float Inv32768 = 1.0f / 32768.0f;
    private const float Inv8388608 = 1.0f / 8388608.0f;
    private const double Inv2147483648 = 1.0 / 2147483648.0;
    private const float Scale16 = 32768.0f;
    private const float Scale24 = 8388608.0f;
    private const double Scale32 = 2147483647.0;

    /// <summary>
    /// Decodes hardware PCM / Float bytes into a canonical Float32 destination span.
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
        if (frameCount < 0)
            throw new ArgumentOutOfRangeException(nameof(frameCount));
        if (channelCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(channelCount));

        int totalSamples = frameCount * channelCount;
        int bytesRequired = totalSamples * (bitDepth / 8);
        if (sourceBytes.Length < bytesRequired)
            throw new ArgumentException("Source byte span is too small for the specified frame and channel count.", nameof(sourceBytes));
        if (destination.Length < totalSamples)
            throw new ArgumentException("Destination float span is too small.", nameof(destination));

        if (totalSamples == 0)
            return;

        fixed (byte* pSrc = sourceBytes)
        {
            if (encoding == AudioEncoding.IeeeFloat || (bitDepth == 32 && encoding != AudioEncoding.Pcm))
            {
                new ReadOnlySpan<float>((void*)pSrc, totalSamples).CopyTo(destination);
                return;
            }

            if (bitDepth == 16)
            {
                short* pShort = (short*)pSrc;
                for (int i = 0; i < totalSamples; i++)
                {
                    destination[i] = pShort[i] * Inv32768;
                }
                return;
            }

            if (bitDepth == 24)
            {
                byte* p = pSrc;
                for (int i = 0; i < totalSamples; i++)
                {
                    int b0 = p[0];
                    int b1 = p[1];
                    int b2 = (sbyte)p[2];
                    int raw24 = b0 | (b1 << 8) | (b2 << 16);
                    destination[i] = raw24 * Inv8388608;
                    p += 3;
                }
                return;
            }

            if (bitDepth == 32 && encoding == AudioEncoding.Pcm)
            {
                int* pInt = (int*)pSrc;
                for (int i = 0; i < totalSamples; i++)
                {
                    destination[i] = (float)(pInt[i] * Inv2147483648);
                }
                return;
            }

            throw new NotSupportedException($"Unsupported bit depth: {bitDepth}");
        }
    }

    /// <summary>
    /// Encodes a canonical Float32 span into hardware PCM / Float bytes with optional dithering.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ConvertFromFloat32(
        ReadOnlySpan<float> source,
        Span<byte> destinationBytes,
        int frameCount,
        int channelCount,
        int bitDepth,
        AudioEncoding encoding,
        DitherType ditherType = DitherType.None,
        DitherGenerator? ditherGen = null)
    {
        if (frameCount < 0)
            throw new ArgumentOutOfRangeException(nameof(frameCount));
        if (channelCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(channelCount));

        int totalSamples = frameCount * channelCount;
        int bytesRequired = totalSamples * (bitDepth / 8);
        if (source.Length < totalSamples)
            throw new ArgumentException("Source span contains fewer samples than frameCount * channelCount.", nameof(source));
        if (destinationBytes.Length < bytesRequired)
            throw new ArgumentException("Destination span is too small for the output bit depth.", nameof(destinationBytes));

        if (totalSamples == 0)
            return;

        fixed (byte* pDst = destinationBytes)
        {
            if (encoding == AudioEncoding.IeeeFloat || (bitDepth == 32 && encoding != AudioEncoding.Pcm))
            {
                source.Slice(0, totalSamples).CopyTo(new Span<float>((void*)pDst, totalSamples));
                return;
            }

            if (bitDepth == 16)
            {
                short* pShort = (short*)pDst;
                bool applyDither = ditherType != DitherType.None && ditherGen != null;

                int sampleIdx = 0;
                for (int f = 0; f < frameCount; f++)
                {
                    for (int ch = 0; ch < channelCount; ch++)
                    {
                        float s = source[sampleIdx];
                        if (float.IsNaN(s)) s = 0.0f;
                        else if (s > 1.0f) s = 1.0f;
                        else if (s < -1.0f) s = -1.0f;

                        float scaled = s * Scale16;
                        if (applyDither)
                        {
                            float ditherLsb = ditherGen!.NextDither(ch, ditherType);
                            float dithered = scaled + ditherLsb;
                            int quantized = (int)MathF.Floor(dithered + 0.5f);
                            int clamped = Math.Clamp(quantized, -32768, 32767);
                            pShort[sampleIdx] = (short)clamped;

                            if (ditherType == DitherType.NoiseShaped)
                            {
                                float error = clamped - scaled;
                                ditherGen.RecordQuantizationError(ch, error);
                            }
                        }
                        else
                        {
                            int quantized = (int)MathF.Round(scaled);
                            pShort[sampleIdx] = (short)Math.Clamp(quantized, -32768, 32767);
                        }

                        sampleIdx++;
                    }
                }
                return;
            }

            if (bitDepth == 24)
            {
                byte* p = pDst;
                bool applyDither = ditherType != DitherType.None && ditherGen != null;

                int sampleIdx = 0;
                for (int f = 0; f < frameCount; f++)
                {
                    for (int ch = 0; ch < channelCount; ch++)
                    {
                        float s = source[sampleIdx];
                        if (float.IsNaN(s)) s = 0.0f;
                        else if (s > 1.0f) s = 1.0f;
                        else if (s < -1.0f) s = -1.0f;

                        float scaled = s * Scale24;
                        int clamped;

                        if (applyDither)
                        {
                            float ditherLsb = ditherGen!.NextDither(ch, ditherType);
                            float dithered = scaled + ditherLsb;
                            int quantized = (int)MathF.Floor(dithered + 0.5f);
                            clamped = Math.Clamp(quantized, -8388608, 8388607);

                            if (ditherType == DitherType.NoiseShaped)
                            {
                                float error = clamped - scaled;
                                ditherGen.RecordQuantizationError(ch, error);
                            }
                        }
                        else
                        {
                            int quantized = (int)MathF.Round(scaled);
                            clamped = Math.Clamp(quantized, -8388608, 8388607);
                        }

                        p[0] = (byte)(clamped & 0xFF);
                        p[1] = (byte)((clamped >> 8) & 0xFF);
                        p[2] = (byte)((clamped >> 16) & 0xFF);
                        p += 3;
                        sampleIdx++;
                    }
                }
                return;
            }

            if (bitDepth == 32 && encoding == AudioEncoding.Pcm)
            {
                int* pInt = (int*)pDst;
                for (int i = 0; i < totalSamples; i++)
                {
                    float s = source[i];
                    if (float.IsNaN(s)) s = 0.0f;
                    else if (s > 1.0f) s = 1.0f;
                    else if (s < -1.0f) s = -1.0f;

                    pInt[i] = (int)Math.Clamp((long)Math.Round(s * Scale32), -2147483648L, 2147483647L);
                }
                return;
            }

            throw new NotSupportedException($"Unsupported bit depth: {bitDepth}");
        }
    }
}