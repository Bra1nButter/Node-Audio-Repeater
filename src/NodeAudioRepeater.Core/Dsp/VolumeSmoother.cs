using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace NodeAudioRepeater.Core.Dsp;

/// <summary>
/// High-performance zero-allocation volume fader with frame-by-frame linear interpolation
/// and a 5ms raised-cosine mute/unmute transition envelope.
/// Supports configurable maximum gain (2.0f / 200% for devices, 4.0f / 400% for repeaters).
/// </summary>
public sealed class VolumeSmoother : IVolumeController
{
    private const float MinDecibels = -96.0f;
    private const float DefaultMaxGainLinear = 2.0f; // +6.0206 dB
    private const float MinGainLinear = 0.0f;

    private float _maxGainLinear = DefaultMaxGainLinear;
    private float _currentGain = 1.0f;
    private float _targetGain = 1.0f;
    private bool _isMuted;
    private float _mutePhase; // 0 = unmuted, MathF.PI = fully muted
    private int _sampleRate = 48000;
    private float _muteDurationMs = 5.0f;

    public VolumeSmoother(
        float initialGain = 1.0f,
        bool muted = false,
        int sampleRate = 48000,
        float muteDurationMs = 5.0f,
        float maxGain = DefaultMaxGainLinear)
    {
        _maxGainLinear = maxGain > 0.0f ? maxGain : DefaultMaxGainLinear;
        _sampleRate = sampleRate > 0 ? sampleRate : 48000;
        _muteDurationMs = muteDurationMs > 0.0f ? muteDurationMs : 5.0f;
        Reset(initialGain, muted);
    }

    public float MaxGain
    {
        get => _maxGainLinear;
        set
        {
            _maxGainLinear = value > 0.0f ? value : DefaultMaxGainLinear;
            if (_targetGain > _maxGainLinear) _targetGain = _maxGainLinear;
            if (_currentGain > _maxGainLinear) _currentGain = _maxGainLinear;
        }
    }

    public float Gain
    {
        get => _targetGain;
        set
        {
            float safe = float.IsNaN(value) ? 0.0f : value;
            _targetGain = Math.Clamp(safe, MinGainLinear, _maxGainLinear);
        }
    }

    public float GainDecibels
    {
        get => _targetGain <= 0.0000158489f ? MinDecibels : 20.0f * MathF.Log10(_targetGain);
        set
        {
            if (float.IsNaN(value) || value <= MinDecibels)
                _targetGain = 0.0f;
            else
                _targetGain = Math.Clamp(MathF.Pow(10.0f, value / 20.0f), MinGainLinear, _maxGainLinear);
        }
    }

    public float CurrentGain => _currentGain;

    public bool IsMuted
    {
        get => _isMuted;
        set => _isMuted = value;
    }

    public bool IsFullyMuted => _isMuted && _mutePhase >= MathF.PI - 1e-4f;

    public int SampleRate
    {
        get => _sampleRate;
        set => _sampleRate = value > 0 ? value : 48000;
    }

    public float MuteEnvelopeDurationMs
    {
        get => _muteDurationMs;
        set => _muteDurationMs = value > 0.0f ? value : 5.0f;
    }

    public void Reset(float initialGain = 1.0f, bool muted = false)
    {
        float safe = float.IsNaN(initialGain) ? 0.0f : initialGain;
        _targetGain = Math.Clamp(safe, MinGainLinear, _maxGainLinear);
        _currentGain = _targetGain;
        _isMuted = muted;
        _mutePhase = muted ? MathF.PI : 0.0f;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Process(Span<float> buffer, int frameCount, int channelCount)
    {
        if (frameCount <= 0 || channelCount <= 0)
            return;

        int totalSamples = frameCount * channelCount;
        if (buffer.Length < totalSamples)
            throw new ArgumentException("Buffer span is smaller than requested frame and channel count.", nameof(buffer));

        if (_isMuted && _mutePhase >= MathF.PI)
        {
            buffer.Slice(0, totalSamples).Clear();
            _currentGain = _targetGain;
            return;
        }

        if (!_isMuted && _mutePhase <= 0.0f && _currentGain == 1.0f && _targetGain == 1.0f)
        {
            return;
        }

        if (!_isMuted && _mutePhase <= 0.0f && _currentGain == _targetGain)
        {
            if (_currentGain == 0.0f)
            {
                buffer.Slice(0, totalSamples).Clear();
            }
            else
            {
                MultiplyBuffer(buffer.Slice(0, totalSamples), _currentGain);
            }
            return;
        }

        int muteFrames = Math.Max(1, (int)MathF.Round(_sampleRate * (_muteDurationMs / 1000.0f)));
        float deltaPhase = MathF.PI / muteFrames;

        float startGain = _currentGain;
        float targetGain = _targetGain;
        float gainStep = (targetGain - startGain) / frameCount;

        float phase = _mutePhase;
        bool isMuted = _isMuted;

        for (int frame = 0; frame < frameCount; frame++)
        {
            float faderGain = startGain + (frame + 1) * gainStep;

            if (isMuted)
            {
                if (phase < MathF.PI)
                {
                    phase += deltaPhase;
                    if (phase > MathF.PI) phase = MathF.PI;
                }
            }
            else
            {
                if (phase > 0.0f)
                {
                    phase -= deltaPhase;
                    if (phase < 0.0f) phase = 0.0f;
                }
            }

            float muteGain = 0.5f * (1.0f + MathF.Cos(phase));
            float combinedGain = faderGain * muteGain;

            int sampleOffset = frame * channelCount;
            for (int ch = 0; ch < channelCount; ch++)
            {
                buffer[sampleOffset + ch] *= combinedGain;
            }
        }

        _currentGain = targetGain;
        _mutePhase = phase;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static void MultiplyBuffer(Span<float> buffer, float scalar)
    {
        ref float bRef = ref MemoryMarshal.GetReference(buffer);
        int total = buffer.Length;
        int i = 0;

        if (Vector256.IsHardwareAccelerated && total >= Vector256<float>.Count)
        {
            Vector256<float> vScalar = Vector256.Create(scalar);
            int step = Vector256<float>.Count;
            int limit = total - step;
            while (i <= limit)
            {
                Vector256<float> v = Vector256.LoadUnsafe(ref bRef, (uint)i);
                Vector256.StoreUnsafe(Vector256.Multiply(v, vScalar), ref bRef, (uint)i);
                i += step;
            }
        }
        else if (Vector128.IsHardwareAccelerated && total >= Vector128<float>.Count)
        {
            Vector128<float> vScalar = Vector128.Create(scalar);
            int step = Vector128<float>.Count;
            int limit = total - step;
            while (i <= limit)
            {
                Vector128<float> v = Vector128.LoadUnsafe(ref bRef, (uint)i);
                Vector128.StoreUnsafe(Vector128.Multiply(v, vScalar), ref bRef, (uint)i);
                i += step;
            }
        }

        while (i < total)
        {
            Unsafe.Add(ref bRef, i) *= scalar;
            i++;
        }
    }
}