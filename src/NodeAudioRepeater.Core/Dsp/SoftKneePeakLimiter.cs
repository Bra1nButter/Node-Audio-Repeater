using System;
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// Real-time zero-latency soft-knee peak saturator and digital protection limiter.
/// Operates with 0.0% THD below threshold T, smoothly saturating peaks up to +6dB and beyond.
/// </summary>
public sealed class SoftKneePeakLimiter : IPeakLimiter
{
    private float _threshold = 0.8f; // -1.9382 dB
    private float _invOneMinusThreshold = 1.0f / (1.0f - 0.8f);
    private bool _isStereoLinked = true;
    private volatile bool _hasClipped;

    public SoftKneePeakLimiter(float threshold = 0.8f, bool isStereoLinked = true)
    {
        Threshold = threshold;
        IsStereoLinked = isStereoLinked;
    }

    public float Threshold
    {
        get => _threshold;
        set
        {
            float clamped = Math.Clamp(value, 0.1f, 0.99f);
            _threshold = clamped;
            _invOneMinusThreshold = 1.0f / (1.0f - clamped);
        }
    }

    public float ThresholdDecibels
    {
        get => 20.0f * MathF.Log10(_threshold);
        set => Threshold = MathF.Pow(10.0f, Math.Clamp(value, -20.0f, 0.0f) / 20.0f);
    }

    public bool IsStereoLinked
    {
        get => _isStereoLinked;
        set => _isStereoLinked = value;
    }

    public bool HasClipped => _hasClipped;

    public void ResetClip() => _hasClipped = false;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Process(Span<float> buffer, int frameCount, int channelCount)
    {
        if (frameCount <= 0 || channelCount <= 0)
            return;

        int totalSamples = frameCount * channelCount;
        if (buffer.Length < totalSamples)
            throw new ArgumentException("Buffer span is smaller than requested frame and channel count.", nameof(buffer));

        float t = _threshold;
        float invOneMinusT = _invOneMinusThreshold;
        float oneMinusT = 1.0f - t;

        if (_isStereoLinked)
        {
            for (int frame = 0; frame < frameCount; frame++)
            {
                int baseIndex = frame * channelCount;
                float peak = 0.0f;

                for (int ch = 0; ch < channelCount; ch++)
                {
                    float sample = buffer[baseIndex + ch];
                    if (float.IsNaN(sample))
                    {
                        buffer[baseIndex + ch] = 0.0f;
                        continue;
                    }
                    float abs = MathF.Abs(sample);
                    if (abs > peak)
                        peak = abs;
                }

                if (peak > t)
                {
                    _hasClipped = true;
                    float u = (peak - t) * invOneMinusT;
                    float saturatedPeak = Math.Min(t + oneMinusT * MathF.Tanh(u), float.BitDecrement(1.0f));
                    float scale = saturatedPeak / peak;

                    for (int ch = 0; ch < channelCount; ch++)
                    {
                        float val = buffer[baseIndex + ch] * scale;
                        if (MathF.Abs(val) >= 1.0f)
                            val = MathF.Sign(val) * float.BitDecrement(1.0f);
                        buffer[baseIndex + ch] = val;
                    }
                }
            }
        }
        else
        {
            for (int i = 0; i < totalSamples; i++)
            {
                float s = buffer[i];
                if (float.IsNaN(s))
                {
                    buffer[i] = 0.0f;
                    continue;
                }
                float abs = MathF.Abs(s);

                if (abs > t)
                {
                    _hasClipped = true;
                    float u = (abs - t) * invOneMinusT;
                    float saturated = Math.Min(t + oneMinusT * MathF.Tanh(u), float.BitDecrement(1.0f));
                    buffer[i] = MathF.Sign(s) * saturated;
                }
            }
        }
    }
}