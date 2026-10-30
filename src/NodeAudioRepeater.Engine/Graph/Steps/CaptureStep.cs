using System;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Pulls audio frames from an InputDeviceNode's SPSC ring buffer into an intermediate scratch buffer slot.
/// Supports rate-proportional frame consumption (when nodeSampleRate != masterSampleRate) and active XRun protection.
/// </summary>
public sealed class CaptureStep : IGraphExecutionStep
{
    private readonly LockFreeSpscRingBuffer<float> _ringBuffer;
    private readonly int _outputSlot;
    private readonly int _channels;
    private readonly int _nodeSampleRate;
    private readonly int _masterSampleRate;
    private readonly float[] _lastSamples;
    private readonly float[] _crossfadeTail;
    private double _frameRemainder;
    private bool _wasInUnderrun;

    public string StepName { get; }
    public bool EnableXrunProtection { get; set; } = true;

    public CaptureStep(
        string nodeName,
        LockFreeSpscRingBuffer<float> ringBuffer,
        int outputSlot,
        int channels,
        int nodeSampleRate = 48000,
        int masterSampleRate = 48000)
    {
        StepName = $"Capture:{nodeName}";
        _ringBuffer = ringBuffer ?? throw new ArgumentNullException(nameof(ringBuffer));
        _outputSlot = outputSlot;
        _channels = Math.Max(1, channels);
        _nodeSampleRate = nodeSampleRate > 0 ? nodeSampleRate : 48000;
        _masterSampleRate = masterSampleRate > 0 ? masterSampleRate : 48000;
        _lastSamples = new float[_channels];
        _crossfadeTail = new float[32 * _channels];
    }

    public void Execute(GraphExecutionContext context)
    {
        int frameCount;
        if (_nodeSampleRate == _masterSampleRate)
        {
            frameCount = context.FrameCount;
        }
        else
        {
            double exactFrames = context.FrameCount * ((double)_nodeSampleRate / _masterSampleRate) + _frameRemainder;
            frameCount = Math.Max(1, (int)Math.Round(exactFrames));
            _frameRemainder = exactFrames - frameCount;
        }

        int maxAllowedFrames = context.Pool.SlotCapacityFloats / _channels;
        if (frameCount > maxAllowedFrames)
        {
            frameCount = maxAllowedFrames;
        }

        context.SetSlotFrames(_outputSlot, frameCount);

        int requiredFloats = frameCount * _channels;
        Span<float> dest = context.Pool.GetSlot(_outputSlot, requiredFloats);

        bool performedBacklogTrim = false;
        int crossfadeFrames = Math.Min(32, frameCount);

        if (EnableXrunProtection)
        {
            int availableFloats = _ringBuffer.Count;
            int maxSafeBacklogFloats = Math.Max(requiredFloats * 6, 2048 * _channels);
            if (availableFloats > maxSafeBacklogFloats && availableFloats > (_ringBuffer.Capacity * 3) / 4)
            {
                int crossfadeFloats = crossfadeFrames * _channels;
                Span<float> tailSpan = _crossfadeTail.AsSpan(0, crossfadeFloats);
                int tailRead = _ringBuffer.Read(tailSpan);

                int targetKeepFloats = Math.Max(requiredFloats * 2, 1024 * _channels);
                int excessFloats = _ringBuffer.Count - targetKeepFloats;
                if (excessFloats > _channels)
                {
                    int alignedDiscard = (excessFloats / _channels) * _channels;
                    _ringBuffer.DiscardOldest(alignedDiscard);
                    performedBacklogTrim = tailRead == crossfadeFloats;
                }
            }
        }

        int readFloats = _ringBuffer.Read(dest);
        int readFrames = readFloats / _channels;

        if (performedBacklogTrim && readFrames >= crossfadeFrames)
        {
            for (int f = 0; f < crossfadeFrames; f++)
            {
                float alpha = (float)(f + 1) / (crossfadeFrames + 1);
                int baseIdx = f * _channels;
                for (int ch = 0; ch < _channels; ch++)
                {
                    dest[baseIdx + ch] = _crossfadeTail[baseIdx + ch] * (1.0f - alpha) + dest[baseIdx + ch] * alpha;
                }
            }
        }

        if (EnableXrunProtection && _wasInUnderrun && readFrames > 0)
        {
            int rampFrames = Math.Min(32, readFrames);
            for (int f = 0; f < rampFrames; f++)
            {
                float alpha = (float)(f + 1) / (rampFrames + 1);
                int baseIdx = f * _channels;
                for (int ch = 0; ch < _channels; ch++)
                {
                    dest[baseIdx + ch] = _lastSamples[ch] * (1.0f - alpha) + dest[baseIdx + ch] * alpha;
                }
            }
            _wasInUnderrun = false;
        }

        if (readFrames > 0)
        {
            int lastFrameOffset = (readFrames - 1) * _channels;
            for (int ch = 0; ch < _channels; ch++)
            {
                _lastSamples[ch] = dest[lastFrameOffset + ch];
            }
        }

        if (readFloats < requiredFloats)
        {
            _wasInUnderrun = true;
            if (EnableXrunProtection)
            {
                int missingStartFrame = readFrames;
                for (int f = missingStartFrame; f < frameCount; f++)
                {
                    int baseIdx = f * _channels;
                    for (int ch = 0; ch < _channels; ch++)
                    {
                        float decayed = _lastSamples[ch] * 0.85f;
                        if (MathF.Abs(decayed) < 1e-5f) decayed = 0f;
                        _lastSamples[ch] = decayed;
                        dest[baseIdx + ch] = decayed;
                    }
                }
            }
            else
            {
                dest.Slice(readFloats).Clear();
            }
        }
    }
}