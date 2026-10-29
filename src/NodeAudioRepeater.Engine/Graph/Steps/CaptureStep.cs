using System;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Pulls audio frames from an InputDeviceNode's SPSC ring buffer into an intermediate scratch buffer slot.
/// Features active Overrun & Underrun (XRun) protection:
/// 1. Overrun / Latency-Backlog Guard: If the ring buffer accumulates excessive lag, discards stale frames
///    and applies a smooth 32-frame crossfade to prevent clicks and keep latency low.
/// 2. Underrun Packet-Loss Concealment (PLC): Smoothly decays the last valid sample per channel to zero
///    on underrun and ramps back in when samples resume, eliminating hard discontinuity clicks.
/// </summary>
public sealed class CaptureStep : IGraphExecutionStep
{
    private readonly LockFreeSpscRingBuffer<float> _ringBuffer;
    private readonly int _outputSlot;
    private readonly int _channels;
    private readonly float[] _lastSamples;
    private readonly float[] _crossfadeTail;
    private bool _wasInUnderrun;

    public string StepName { get; }
    public bool EnableXrunProtection { get; set; } = true;

    public CaptureStep(string nodeName, LockFreeSpscRingBuffer<float> ringBuffer, int outputSlot, int channels)
    {
        StepName = $"Capture:{nodeName}";
        _ringBuffer = ringBuffer ?? throw new ArgumentNullException(nameof(ringBuffer));
        _outputSlot = outputSlot;
        _channels = Math.Max(1, channels);
        _lastSamples = new float[_channels];
        _crossfadeTail = new float[32 * _channels];
    }

    public void Execute(GraphExecutionContext context)
    {
        int frameCount = context.FrameCount;
        int requiredFloats = frameCount * _channels;
        Span<float> dest = context.Pool.GetSlot(_outputSlot, requiredFloats);

        bool performedBacklogTrim = false;
        int crossfadeFrames = Math.Min(32, frameCount);

        if (EnableXrunProtection)
        {
            int availableFloats = _ringBuffer.Count;
            // Allow up to 6x the current block size (or at least 2048 frames) before trimming stale backlog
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
                    // Align discard to frame boundary
                    int alignedDiscard = (excessFloats / _channels) * _channels;
                    _ringBuffer.DiscardOldest(alignedDiscard);
                    performedBacklogTrim = tailRead == crossfadeFloats;
                }
            }
        }

        int readFloats = _ringBuffer.Read(dest);
        int readFrames = readFloats / _channels;

        // If we trimmed excess backlog, crossfade the pre-trim tail with the new head for glitch-free continuity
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

        // Smooth fade-in recovery if we were previously in an underrun state and samples just arrived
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

        // Update last valid sample history from the last read frame
        if (readFrames > 0)
        {
            int lastFrameOffset = (readFrames - 1) * _channels;
            for (int ch = 0; ch < _channels; ch++)
            {
                _lastSamples[ch] = dest[lastFrameOffset + ch];
            }
        }

        // Underrun handling: conceal missing tail frames with smooth exponential decay to zero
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