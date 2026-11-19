using System;
using System.Threading;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Pulls audio frames from an InputDeviceNode's SPSC ring buffer into an intermediate scratch buffer slot.
/// Features:
/// - Rate-proportional consumption when nodeSampleRate != masterSampleRate;
/// - Bit-exact 1:1 zero-overhead fast path when clocks are synchronized;
/// - Jitter-cushion priming after startup/underrun to absorb Shared Mode capture/render phase beats (e.g. 480 vs 512);
/// - Phase-continuous 4-point Cubic Catmull-Rom micro-ASRC (+-2500 ppm) with PI watermark tracking
///   to eliminate periodic crystal clock drift glitches between independent Capture & Render devices at <= 512 frames;
/// - Smooth PLC decay and clean post-underrun ramp-in.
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

    private float[] _asrcBuffer;
    private int _asrcBufferedFrames;
    private double _driftPhase;
    private double _currentDriftRatio = 1.0;
    private double _driftIntegrator;
    private double _filteredFillFrames = -1.0;
    private int _observedCapturePacketFrames;
    private int _continuousBlocks;
    private int _underrunPrimeWaits;

    private double _frameRemainder;
    private bool _wasInUnderrun;

    public string StepName { get; }
    public bool EnableXrunProtection { get; set; } = true;
    public bool EnableDriftCompensation { get; set; } = true;
    public double CurrentDriftRatio => _currentDriftRatio;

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
        _asrcBuffer = new float[2048 * _channels];
    }

    public void NotifyCapturePacket(int packetFrames)
    {
        if (packetFrames > 0)
        {
            int current = Volatile.Read(ref _observedCapturePacketFrames);
            if (current == 0 || packetFrames > current)
            {
                Volatile.Write(ref _observedCapturePacketFrames, packetFrames);
            }
        }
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

        // Clean post-underrun recovery with jitter-cushion priming on live WASAPI streams
        // so phase beats between capture (e.g. 480f) and render (e.g. 512f/256f/128f) never starve the ring buffer.
        if (EnableXrunProtection && _wasInUnderrun)
        {
            int observedPkt = Volatile.Read(ref _observedCapturePacketFrames);
            int maxRingFrames = _ringBuffer.Capacity / _channels;
            int primeCushionFrames = (observedPkt > 0 && _underrunPrimeWaits < 3)
                ? Math.Min(maxRingFrames / 4, Math.Max(observedPkt, frameCount))
                : 0;
            int requiredToResumeFloats = (frameCount + primeCushionFrames) * _channels;

            if (_ringBuffer.Count < requiredToResumeFloats)
            {
                if (observedPkt > 0)
                {
                    _underrunPrimeWaits++;
                }
                FillPlcDecay(dest, 0, frameCount);
                return;
            }
        }

        bool performedBacklogTrim = false;
        int crossfadeFrames = Math.Min(32, frameCount);

        // Emergency hard backlog trim (e.g. after system sleep/wake or extreme stall > 75% capacity)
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
                    ResetDriftState(preserveIntegrator: true);
                }
            }
        }

        // Update PI adaptive clock-drift compensator during steady-state hardware streaming
        UpdateAdaptiveDriftController(frameCount);

        bool useAsrcPath = EnableXrunProtection &&
                           EnableDriftCompensation &&
                           (Math.Abs(_currentDriftRatio - 1.0) >= 1e-6 || _driftPhase >= 1e-6 || _asrcBufferedFrames > 4);

        int readFrames;
        if (!useAsrcPath)
        {
            int readFloats = _ringBuffer.Read(dest);
            readFrames = readFloats / _channels;
            UpdateAsrcHistoryFromFastPath(dest, readFrames);
        }
        else
        {
            readFrames = ExecuteAsrcRead(dest, frameCount);
        }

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
            _underrunPrimeWaits = 0;
        }

        if (readFrames > 0)
        {
            int lastFrameOffset = (readFrames - 1) * _channels;
            for (int ch = 0; ch < _channels; ch++)
            {
                _lastSamples[ch] = dest[lastFrameOffset + ch];
            }
        }

        if (readFrames < frameCount)
        {
            _wasInUnderrun = true;
            _underrunPrimeWaits = 0;
            _continuousBlocks = 0;
            ResetDriftState(preserveIntegrator: true);

            if (EnableXrunProtection)
            {
                FillPlcDecay(dest, readFrames, frameCount);
            }
            else
            {
                dest.Slice(readFrames * _channels).Clear();
            }
        }
        else
        {
            _continuousBlocks++;
            _underrunPrimeWaits = 0;
        }
    }

    private void UpdateAdaptiveDriftController(int frameCount)
    {
        if (!EnableXrunProtection || !EnableDriftCompensation)
        {
            _currentDriftRatio = 1.0;
            return;
        }

        int observedPkt = Volatile.Read(ref _observedCapturePacketFrames);
        if (observedPkt <= 0 || _continuousBlocks < 4)
        {
            return;
        }

        int availFramesBefore = _ringBuffer.Count / _channels;
        int postReadFill = Math.Max(0, availFramesBefore - frameCount);

        if (_filteredFillFrames < 0.0)
        {
            _filteredFillFrames = postReadFill;
        }
        else
        {
            _filteredFillFrames = (_filteredFillFrames * 0.94) + (postReadFill * 0.06);
        }

        int maxRingFrames = _ringBuffer.Capacity / _channels;
        double targetFill = Math.Min(maxRingFrames * 0.35, Math.Max(Math.Max(frameCount, observedPkt) * 1.15, 192.0));
        double lowThreshold = targetFill * 0.65;
        double highThreshold = targetFill * 1.85;

        if (_filteredFillFrames < lowThreshold || _filteredFillFrames > highThreshold)
        {
            double error = (_filteredFillFrames - targetFill) / targetFill;
            _driftIntegrator = Math.Clamp(_driftIntegrator + (error * 0.000025), -0.0015, 0.0015);
            double targetRatio = Math.Clamp(1.0 + (error * 0.0015) + _driftIntegrator, 0.9975, 1.0025);
            _currentDriftRatio = (_currentDriftRatio * 0.88) + (targetRatio * 0.12);
        }
        else
        {
            double steadyRatio = Math.Clamp(1.0 + _driftIntegrator, 0.9985, 1.0015);
            _currentDriftRatio = (_currentDriftRatio * 0.94) + (steadyRatio * 0.06);
            if (Math.Abs(_driftIntegrator) < 1e-6 && Math.Abs(_currentDriftRatio - 1.0) < 1e-6)
            {
                _currentDriftRatio = 1.0;
            }
        }
    }

    private int ExecuteAsrcRead(Span<float> dest, int frameCount)
    {
        if (_asrcBufferedFrames < 4)
        {
            Array.Clear(_asrcBuffer, 0, 4 * _channels);
            _asrcBufferedFrames = 4;
        }

        double ratio = _currentDriftRatio;
        double finalPos = 3.0 + _driftPhase + (frameCount * ratio);
        int maxIndexNeeded = (int)Math.Floor(finalPos) + 2;
        int framesToPull = Math.Max(0, (maxIndexNeeded + 1) - _asrcBufferedFrames);

        int requiredBufFloats = (_asrcBufferedFrames + framesToPull + 8) * _channels;
        if (_asrcBuffer.Length < requiredBufFloats)
        {
            Array.Resize(ref _asrcBuffer, requiredBufFloats * 2);
        }

        if (framesToPull > 0)
        {
            Span<float> pullSpan = _asrcBuffer.AsSpan(_asrcBufferedFrames * _channels, framesToPull * _channels);
            int pulledFloats = _ringBuffer.Read(pullSpan);
            int pulledFrames = pulledFloats / _channels;
            _asrcBufferedFrames += pulledFrames;
        }

        int producedFrames = 0;
        double pos = 3.0 + _driftPhase;

        for (int f = 0; f < frameCount; f++)
        {
            double nextPos = pos + ratio;
            int idx = (int)Math.Floor(nextPos);
            if (idx + 2 >= _asrcBufferedFrames)
            {
                break;
            }

            pos = nextPos;
            float frac = (float)(pos - idx);
            int baseOut = f * _channels;

            int i0 = (idx - 1) * _channels;
            int i1 = idx * _channels;
            int i2 = (idx + 1) * _channels;
            int i3 = (idx + 2) * _channels;

            for (int ch = 0; ch < _channels; ch++)
            {
                float y0 = _asrcBuffer[i0 + ch];
                float y1 = _asrcBuffer[i1 + ch];
                float y2 = _asrcBuffer[i2 + ch];
                float y3 = _asrcBuffer[i3 + ch];

                float c1 = 0.5f * (y2 - y0);
                float c2 = y0 - (2.5f * y1) + (2.0f * y2) - (0.5f * y3);
                float c3 = (0.5f * (y3 - y0)) + (1.5f * (y1 - y2));
                dest[baseOut + ch] = (((c3 * frac) + c2) * frac + c1) * frac + y1;
            }

            producedFrames++;
        }

        int consumed = (int)Math.Floor(pos) - 3;
        if (consumed > 0)
        {
            int remaining = _asrcBufferedFrames - consumed;
            if (remaining > 0)
            {
                Array.Copy(_asrcBuffer, consumed * _channels, _asrcBuffer, 0, remaining * _channels);
                _asrcBufferedFrames = remaining;
            }
            else
            {
                _asrcBufferedFrames = 0;
            }
        }

        _driftPhase = pos - Math.Floor(pos);
        return producedFrames;
    }

    private void UpdateAsrcHistoryFromFastPath(ReadOnlySpan<float> dest, int readFrames)
    {
        if (readFrames <= 0) return;

        if (readFrames >= 4)
        {
            dest.Slice((readFrames - 4) * _channels, 4 * _channels).CopyTo(_asrcBuffer.AsSpan(0, 4 * _channels));
            _asrcBufferedFrames = 4;
        }
        else
        {
            int keep = Math.Min(_asrcBufferedFrames, 4 - readFrames);
            if (keep > 0)
            {
                Array.Copy(_asrcBuffer, (_asrcBufferedFrames - keep) * _channels, _asrcBuffer, (4 - readFrames - keep) * _channels, keep * _channels);
            }
            if (4 - readFrames - keep > 0)
            {
                Array.Clear(_asrcBuffer, 0, (4 - readFrames - keep) * _channels);
            }
            dest.Slice(0, readFrames * _channels).CopyTo(_asrcBuffer.AsSpan((4 - readFrames) * _channels, readFrames * _channels));
            _asrcBufferedFrames = 4;
        }
        _driftPhase = 0.0;
    }

    private void ResetDriftState(bool preserveIntegrator)
    {
        _asrcBufferedFrames = 0;
        _driftPhase = 0.0;
        _filteredFillFrames = -1.0;
        if (!preserveIntegrator)
        {
            _driftIntegrator = 0.0;
            _currentDriftRatio = 1.0;
        }
    }

    private void FillPlcDecay(Span<float> dest, int startFrame, int endFrame)
    {
        for (int f = startFrame; f < endFrame; f++)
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
}