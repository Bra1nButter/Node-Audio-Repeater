using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Ultra-fast 64-bit uniform PRNG based on the XorShift128+ algorithm (period 2^128 - 1).
/// </summary>
public struct XorShift128Plus
{
    private ulong _s0;
    private ulong _s1;

    public XorShift128Plus(ulong seed0, ulong seed1)
    {
        _s0 = seed0;
        _s1 = seed1;
        if (_s0 == 0 && _s1 == 0)
        {
            _s0 = 0x8a5cd789635d2dffUL;
            _s1 = 0x121fd2155c472f96UL;
        }
    }

    /// <summary>
    /// Creates and initializes a PRNG instance from a single 64-bit seed using SplitMix64.
    /// </summary>
    public static XorShift128Plus Create(ulong seed)
    {
        ulong s0 = SplitMix64Next(ref seed);
        ulong s1 = SplitMix64Next(ref seed);
        return new XorShift128Plus(s0, s1);
    }

    /// <summary>
    /// Generates 64 pseudorandom uniform bits.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong NextUInt64()
    {
        ulong x = _s0;
        ulong y = _s1;
        _s0 = y;
        x ^= x << 23;
        _s1 = x ^ y ^ (x >> 17) ^ (y >> 26);
        return _s1 + y;
    }

    /// <summary>
    /// Generates a Triangular Probability Density Function (TPDF) random value in the range (-1.0f, 1.0f).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float NextTpdf()
    {
        ulong bits = NextUInt64();
        uint u1 = (uint)bits;
        uint u2 = (uint)(bits >> 32);
        // Difference of two independent uniform random variables
        return ((float)(int)u1 - (float)(int)u2) * 2.3283064365386963e-10f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong SplitMix64Next(ref ulong state)
    {
        ulong z = (state += 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
