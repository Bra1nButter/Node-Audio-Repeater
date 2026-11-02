using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// High-fidelity polyphase Kaiser-windowed sinc resampler with AVX2/SIMD acceleration,
/// cached filter tables, compact staging buffers, and zero allocations during streaming.
/// </summary>
public sealed partial class SincResampler : ISincResampler
{
    private const int DefaultStagingCapacity = 2048;

    private static readonly ConcurrentDictionary<(int Phases, int Taps, int BetaScaled, int CutoffScaled), float[]> FilterCache = new();

    private readonly ResamplerConfig _config;
    private readonly float[] _filterTable;
    private readonly float[][] _staging;
    private int _stagingCount;
    private double _phaseFraction;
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
        ArgumentNullException.ThrowIfNull(config);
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

        double ratio = Math.Min(1.0, (double)config.TargetSampleRate / config.SourceSampleRate);
        var cacheKey = (
            config.Phases,
            config.TapsPerPhase,
            (int)Math.Round(config.KaiserBeta * 1000),
            (int)Math.Round(ratio * config.CutoffRatio * 100000));

        if (FilterCache.Count > 32)
        {
            FilterCache.Clear();
        }
        _filterTable = FilterCache.GetOrAdd(cacheKey, _ => GenerateKaiserPolyphaseFilter(config));

        _staging = new float[config.Channels][];
        for (int c = 0; c < config.Channels; c++)
        {
            _staging[c] = new float[DefaultStagingCapacity];
        }

        Reset();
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

        int consumed = (int)pos;
        int remaining = _stagingCount - consumed;
        if (remaining > 0 && consumed > 0)
        {
            for (int c = 0; c < channels; c++)
            {
                Array.Copy(_staging[c], consumed, _staging[c], 0, remaining);
            }
        }
        _stagingCount = Math.Max(0, remaining);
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
        _stagingCount = Math.Max(0, remaining);
        _phaseFraction = pos - consumed;

        framesProduced = outFrames;
        framesConsumed = inputFrames;
    }

    private void EnsureStagingCapacity(int required)
    {
        if (required <= _staging[0].Length) return;
        int newCapacity = Math.Max(required + 512, _staging[0].Length * 2);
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