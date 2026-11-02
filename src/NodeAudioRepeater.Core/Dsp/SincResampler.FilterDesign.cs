using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace NodeAudioRepeater.Core.Dsp;

public sealed partial class SincResampler
{
    /// <summary>
    /// Generates polyphase Kaiser-windowed sinc coefficients normalized to DC unity gain per row.
    /// Stores (Phases + 1) rows for seamless inter-phase linear interpolation.
    /// </summary>
    public static float[] GenerateKaiserPolyphaseFilter(ResamplerConfig config)
    {
        int m = config.Phases;
        int n = config.TapsPerPhase;
        float beta = config.KaiserBeta;
        double ratio = (double)config.TargetSampleRate / config.SourceSampleRate;
        double fc = Math.Min(0.5, 0.5 * ratio) * config.CutoffRatio;
        double tw = n * 0.5;

        float[] table = new float[(m + 1) * n];
        double i0Beta = BesselI0(beta);

        for (int p = 0; p <= m; p++)
        {
            double phi = (double)p / m;
            double rowSum = 0.0;
            int rowOffset = p * n;

            for (int k = 0; k < n; k++)
            {
                double t = (k - (n / 2 - 1)) - phi;
                double sinc = Sinc(2.0 * fc * t);
                double window = 0.0;
                double r = Math.Abs(t) / tw;
                if (r <= 1.0)
                {
                    window = BesselI0(beta * Math.Sqrt(1.0 - r * r)) / i0Beta;
                }
                double coeff = 2.0 * fc * sinc * window;
                table[rowOffset + k] = (float)coeff;
                rowSum += coeff;
            }

            if (Math.Abs(rowSum) > 1e-12)
            {
                float invSum = (float)(1.0 / rowSum);
                for (int k = 0; k < n; k++)
                {
                    table[rowOffset + k] *= invSum;
                }
            }
        }

        return table;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Sinc(double x)
    {
        if (Math.Abs(x) < 1e-9) return 1.0;
        double px = Math.PI * x;
        return Math.Sin(px) / px;
    }

    private static double BesselI0(double x)
    {
        double sum = 1.0;
        double term = 1.0;
        double xHalf = x * 0.5;
        for (int k = 1; k <= 25; k++)
        {
            term *= (xHalf / k) * (xHalf / k);
            sum += term;
            if (term < 1e-16 * sum) break;
        }
        return sum;
    }

    /// <summary>
    /// AVX2 / SIMD optimized dot product for 32 float taps.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static float DotProduct32(ReadOnlySpan<float> coeffs, ReadOnlySpan<float> samples)
    {
        if (coeffs.Length < 32 || samples.Length < 32)
        {
            return DotProductVariable(coeffs, samples, Math.Min(coeffs.Length, samples.Length));
        }

        ref float cRef = ref MemoryMarshal.GetReference(coeffs);
        ref float sRef = ref MemoryMarshal.GetReference(samples);

        if (Vector256.IsHardwareAccelerated && Vector256<float>.Count == 8)
        {
            Vector256<float> c0 = Vector256.LoadUnsafe(ref cRef, 0);
            Vector256<float> s0 = Vector256.LoadUnsafe(ref sRef, 0);
            Vector256<float> acc = Vector256.Multiply(c0, s0);

            Vector256<float> c1 = Vector256.LoadUnsafe(ref cRef, 8);
            Vector256<float> s1 = Vector256.LoadUnsafe(ref sRef, 8);
            Vector256<float> c2 = Vector256.LoadUnsafe(ref cRef, 16);
            Vector256<float> s2 = Vector256.LoadUnsafe(ref sRef, 16);
            Vector256<float> c3 = Vector256.LoadUnsafe(ref cRef, 24);
            Vector256<float> s3 = Vector256.LoadUnsafe(ref sRef, 24);

            if (System.Runtime.Intrinsics.X86.Fma.IsSupported)
            {
                acc = System.Runtime.Intrinsics.X86.Fma.MultiplyAdd(c1, s1, acc);
                acc = System.Runtime.Intrinsics.X86.Fma.MultiplyAdd(c2, s2, acc);
                acc = System.Runtime.Intrinsics.X86.Fma.MultiplyAdd(c3, s3, acc);
            }
            else
            {
                acc = Vector256.Add(acc, Vector256.Multiply(c1, s1));
                acc = Vector256.Add(acc, Vector256.Multiply(c2, s2));
                acc = Vector256.Add(acc, Vector256.Multiply(c3, s3));
            }

            return Vector256.Sum(acc);
        }
        else if (Vector128.IsHardwareAccelerated && Vector128<float>.Count == 4)
        {
            Vector128<float> acc = Vector128<float>.Zero;
            for (int i = 0; i < 32; i += 4)
            {
                Vector128<float> c = Vector128.LoadUnsafe(ref cRef, (uint)i);
                Vector128<float> s = Vector128.LoadUnsafe(ref sRef, (uint)i);
                acc = Vector128.Add(acc, Vector128.Multiply(c, s));
            }
            return Vector128.Sum(acc);
        }
        else
        {
            float sum = 0f;
            for (int i = 0; i < 32; i++)
            {
                sum += Unsafe.Add(ref cRef, i) * Unsafe.Add(ref sRef, i);
            }
            return sum;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static float DotProductVariable(ReadOnlySpan<float> coeffs, ReadOnlySpan<float> samples, int length)
    {
        if (length == 32 && coeffs.Length >= 32 && samples.Length >= 32)
            return DotProduct32(coeffs, samples);

        ref float cRef = ref MemoryMarshal.GetReference(coeffs);
        ref float sRef = ref MemoryMarshal.GetReference(samples);
        int i = 0;
        float sum = 0f;

        if (Vector256.IsHardwareAccelerated && length >= 8)
        {
            Vector256<float> acc = Vector256<float>.Zero;
            for (; i <= length - 8; i += 8)
            {
                Vector256<float> c = Vector256.LoadUnsafe(ref cRef, (uint)i);
                Vector256<float> s = Vector256.LoadUnsafe(ref sRef, (uint)i);
                acc = Vector256.Add(acc, Vector256.Multiply(c, s));
            }
            sum += Vector256.Sum(acc);
        }

        for (; i < length; i++)
        {
            sum += Unsafe.Add(ref cRef, i) * Unsafe.Add(ref sRef, i);
        }
        return sum;
    }
}