using System;
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Manages independent, uncorrelated PRNG states and noise-shaping history per channel.
/// </summary>
public sealed class DitherGenerator
{
    private readonly XorShift128Plus[] _prngs;
    private readonly float[] _lastError;
    private readonly int _channelCount;

    public int ChannelCount => _channelCount;

    public DitherGenerator(int channelCount, ulong baseSeed = 0x4d595df4d0f33173UL)
    {
        if (channelCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(channelCount), channelCount, "Channel count must be positive.");

        _channelCount = channelCount;
        _prngs = new XorShift128Plus[channelCount];
        _lastError = new float[channelCount];

        for (int ch = 0; ch < channelCount; ch++)
        {
            // Ensure uncorrelated streams across channels using distinct prime strides
            _prngs[ch] = XorShift128Plus.Create(baseSeed + (ulong)(ch * 104729 + 1));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float NextDither(int channel, DitherType ditherType)
    {
        if (ditherType == DitherType.None)
            return 0.0f;

        float d = _prngs[channel].NextTpdf();

        if (ditherType == DitherType.NoiseShaped)
        {
            // First-order highpass noise shaping: H(z) = 1 - z^-1
            float shaped = d - _lastError[channel];
            return shaped;
        }

        return d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RecordQuantizationError(int channel, float error)
    {
        _lastError[channel] = error;
    }

    public void Reset()
    {
        Array.Clear(_lastError);
    }
}
