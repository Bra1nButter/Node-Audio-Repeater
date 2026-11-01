using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// High-fidelity polyphase Kaiser-windowed sinc resampler with AVX2/SIMD acceleration,
/// DC unity gain normalization per phase row, and zero allocations during streaming.
/// </summary>
public sealed class SincResampler : ISincResampler
{
    private const int DefaultStagingCapacity = 16384;
    private readonly ResamplerConfig _config;
    private readonly float[] _filterTable; // Length: (Phases + 1) * TapsPerPhase
    private readonly float[][] _staging;     // [Channels][Capacity]
    private int _stagingCount;
    private double _phaseFraction;          // [0.0, 1.0)
    private double _currentRatio;
    private bool _disposed;

    public int SourceSampleRate => _config.SourceSampleRate;
    public int TargetSampleRate => _config.TargetSampleRate;
    public int Channels => _config.Channels;
    public double NominalRatio => (double)_config.SourceSampleRate / _config.TargetSampleRate;

    public double CurrentRatio
    {
        get => _currentRatio;
        set
        {
            if (value <= 0.0 || double.IsNaN(value) || double.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value), "Resampler ratio must be positive and finite.");
            _currentRatio = value;
        }
    }

    public SincResampler(ResamplerConfig config)
    {
        if (config.SourceSampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(config.SourceSampleRate), "Source sample rate must be positive.");
        if (config.TargetSampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(config.TargetSampleRate), "Target sample rate must be positive.");
        if (config.Channels <= 0)
            throw new ArgumentOutOfRangeException(nameof(config.Channels), "Channel count must be positive.");
        if (config.Phases <= 0)
            throw new ArgumentOutOfRangeException(nameof(config.Phases), "Phases must be positive.");
        if (config.TapsPerPhase <= 0 || (config.TapsPerPhase % 8 != 0))
            throw new ArgumentOutOfRangeException(nameof(config.TapsPerPhase), "Taps per phase must be a multiple of 8.");

        _config = config;
        _currentRatio = NominalRatio;
        _filterTable = GenerateKaiserPolyphaseFilter(config);

        _staging = new float[config.Channels][];
        for (int c = 0; c < config.Channels; c++)
        {
            _staging[c] = new float[DefaultStagingCapacity];
        }

        Reset();
    }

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

        // (m + 1) rows allows row p and row p + 1 without modular wrapping branches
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

            // DC Unity Gain Normalization per phase row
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

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void ProcessInterleaved(
        ReadOnlySpan<float> input,
        Span<float> output,
        out int framesConsumed,
        out int framesProduced)
    {
        int channels = _config.Channels;
        int inputFrames = input.Length / channels;
        int outputCapacity = output.Length / channels;

        if (inputFrames <= 0 || outputCapacity <= 0)
        {
            framesConsumed = 0;
            framesProduced = 0;
            return;
        }

        EnsureStagingCapacity(_stagingCount + inputFrames);

        // Deinterleave input frames into staging buffers
        int inSampleIdx = 0;
        int stagingTarget = _stagingCount;
        for (int f = 0; f < inputFrames; f++)
        {
            for (int c = 0; c < channels; c++)
            {
                _staging[c][stagingTarget + f] = input[inSampleIdx++];
            }
        }
        _stagingCount += inputFrames;

        int n = _config.TapsPerPhase;
        int m = _config.Phases;
        double pos = _phaseFraction;
        int outFrames = 0;
        bool interpolate = _config.EnableInterPhaseInterpolation;

        while (outFrames < outputCapacity && (int)pos + n <= _stagingCount)
        {
            int baseOffset = (int)pos;
            double frac = pos - baseOffset;
            double phaseExact = frac * m;
            int p = (int)phaseExact;
            if (p >= m) p = m - 1;
            float alpha = (float)(phaseExact - p);

            int row0Offset = p * n;
            int row1Offset = (p + 1) * n;

            int outSampleIdx = outFrames * channels;
            for (int c = 0; c < channels; c++)
            {
                ReadOnlySpan<float> samples = _staging[c].AsSpan(baseOffset, n);
                float val0 = DotProductVariable(_filterTable.AsSpan(row0Offset, n), samples, n);

                float outSample;
                if (interpolate)
                {
                    float val1 = DotProductVariable(_filterTable.AsSpan(row1Offset, n), samples, n);
                    outSample = val0 + alpha * (val1 - val0);
                }
                else
                {
                    outSample = val0;
                }

                output[outSampleIdx + c] = outSample;
            }

            outFrames++;
            pos += _currentRatio;
        }

        // Shift remaining unconsumed samples to the start of staging
        int consumed = (int)pos;
        int remaining = _stagingCount - consumed;
        if (remaining > 0 && consumed > 0)
        {
            for (int c = 0; c < channels; c++)
            {
                Array.Copy(_staging[c], consumed, _staging[c], 0, remaining);
            }
        }
        _stagingCount = remaining;
        _phaseFraction = pos - consumed;

        framesProduced = outFrames;
        framesConsumed = inputFrames;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void ProcessPlanar(
        float[][] inputChannels,
        int inputOffset,
        int inputFrames,
        float[][] outputChannels,
        int outputOffset,
        int outputCapacity,
        out int framesConsumed,
        out int framesProduced)
    {
        int channels = _config.Channels;
        if (inputFrames <= 0 || outputCapacity <= 0)
        {
            framesConsumed = 0;
            framesProduced = 0;
            return;
        }

        EnsureStagingCapacity(_stagingCount + inputFrames);

        // Copy input frames into staging buffers
        for (int c = 0; c < channels; c++)
        {
            Array.Copy(inputChannels[c], inputOffset, _staging[c], _stagingCount, inputFrames);
        }
        _stagingCount += inputFrames;

        int n = _config.TapsPerPhase;
        int m = _config.Phases;
        double pos = _phaseFraction;
        int outFrames = 0;
        bool interpolate = _config.EnableInterPhaseInterpolation;

        while (outFrames < outputCapacity && (int)pos + n <= _stagingCount)
        {
            int baseOffset = (int)pos;
            double frac = pos - baseOffset;
            double phaseExact = frac * m;
            int p = (int)phaseExact;
            if (p >= m) p = m - 1;
            float alpha = (float)(phaseExact - p);

            int row0Offset = p * n;
            int row1Offset = (p + 1) * n;

            for (int c = 0; c < channels; c++)
            {
                ReadOnlySpan<float> samples = _staging[c].AsSpan(baseOffset, n);
                float val0 = DotProductVariable(_filterTable.AsSpan(row0Offset, n), samples, n);

                float outSample;
                if (interpolate)
                {
                    float val1 = DotProductVariable(_filterTable.AsSpan(row1Offset, n), samples, n);
                    outSample = val0 + alpha * (val1 - val0);
                }
                else
                {
                    outSample = val0;
                }

                outputChannels[c][outputOffset + outFrames] = outSample;
            }

            outFrames++;
            pos += _currentRatio;
        }

        int consumed = (int)pos;
        int remaining = _stagingCount - consumed;
        if (remaining > 0 && consumed > 0)
        {
            for (int c = 0; c < channels; c++)
            {
                Array.Copy(_staging[c], consumed, _staging[c], 0, remaining);
            }
        }
        _stagingCount = remaining;
        _phaseFraction = pos - consumed;

        framesProduced = outFrames;
        framesConsumed = inputFrames;
    }

    private void EnsureStagingCapacity(int required)
    {
        if (required <= _staging[0].Length) return;
        int newCapacity = Math.Max(required + 1024, _staging[0].Length * 2);
        for (int c = 0; c < _config.Channels; c++)
        {
            Array.Resize(ref _staging[c], newCapacity);
        }
    }

    public void Reset()
    {
        int initialHistory = _config.TapsPerPhase / 2 - 1;
        _stagingCount = initialHistory;
        _phaseFraction = 0.0;
        for (int c = 0; c < _config.Channels; c++)
        {
            Array.Clear(_staging[c], 0, _staging[c].Length);
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
        }
    }
}