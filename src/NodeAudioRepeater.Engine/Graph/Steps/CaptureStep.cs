using System;
using System.Threading;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Pulls audio frames from an InputDeviceNode's SPSC ring buffer into an intermediate scratch buffer slot.
/// Supports bidirectional zero-click jitter cushion adaptation (Tier A escalation & automatic relaxation)
/// and critically-damped time-scaled PI micro-ASRC.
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
    private int _hardwarePeriodFrames;
    private int _extraJitterMarginFrames;
    private int _isLiveHardwareStream;
    private int _continuousBlocks;
    private int _primeElapsedFrames;

    private double _frameRemainder;
    private bool _isStartupPriming;
    private bool _hasDeliveredAudio;
    private bool _wasInUnderrun;

    public string StepName { get; }
    public bool EnableXrunProtection { get; set; } = true;
    public bool EnableDriftCompensation { get; set; } = true;
    public double CurrentDriftRatio => _currentDriftRatio;
    public int EffectivePeriodFrames => Math.Max(Volatile.Read(ref _hardwarePeriodFrames), Volatile.Read(ref _observedCapturePacketFrames));
    public int ExtraJitterMarginFrames => Volatile.Read(ref _extraJitterMarginFrames);
    public int SampleRate => _nodeSampleRate;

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

    public void SetHardwarePeriodFrames(int periodFrames)
    {
        if (periodFrames > 0)
        {
            Volatile.Write(ref _hardwarePeriodFrames, periodFrames);
            Volatile.Write(ref _isLiveHardwareStream, 1);
            if (!_hasDeliveredAudio)
            {
                _isStartupPriming = true;
            }
        }
    }

    /// <summary>
    /// Bidirectional zero-click Tier A cushion adjustment (supports both escalation and automatic relaxation).
    /// Smoothly shifts target fill via micro-ASRC with zero clicks and zero stream restarts.
    /// </summary>
    public bool TrySetExtraJitterMarginMs(int extraMs)
    {
        int clampedMs = Math.Clamp(extraMs, 0, 20);
        int targetFrames = clampedMs == 0 ? 0 : (int)Math.Ceiling(_nodeSampleRate * (clampedMs / 1000.0));
        int maxAllowed = (_ringBuffer.Capacity / _channels) / 4;
        targetFrames = Math.Min(targetFrames, maxAllowed);

        int prev = Volatile.Read(ref _extraJitterMarginFrames);
        if (targetFrames == prev) return false;
        Volatile.Write(ref _extraJitterMarginFrames, targetFrames);
        return true;
    }

    public void ResetExtraJitterMargin() => Volatile.Write(ref _extraJitterMarginFrames, 0);

    public void NotifyCapturePacket(int packetFrames)
    {
        if (packetFrames <= 0) return;

        int maxReasonable = Math.Max(256, _nodeSampleRate / 40);
        int clamped = Math.Min(packetFrames, maxReasonable);
        int current = Volatile.Read(ref _observedCapturePacketFrames);

        if (current == 0)
        {
            Volatile.Write(ref _observedCapturePacketFrames, clamped);
        }
        else if (clamped >= current)
        {
            int next = (int)Math.Ceiling((current * 0.5) + (clamped * 0.5));
            Volatile.Write(ref _observedCapturePacketFrames, next);
        }
        else
        {
            int next = Math.Max(clamped, (int)((current * 0.995) + (clamped * 0.005)));
            Volatile.Write(ref _observedCapturePacketFrames, next);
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
            _frameRemainder = Math.Clamp(exactFrames - frameCount, -1.0, 1.0);
        }

        int maxAllowedFrames = context.Pool.SlotCapacityFloats / _channels;
        if (frameCount > maxAllowedFrames)
        {
            frameCount = maxAllowedFrames;
        }

        context.SetSlotFrames(_outputSlot, frameCount);

        int requiredFloats = frameCount * _channels;
        Span<float> dest = context.Pool.GetSlot(_outputSlot, requiredFloats);

        int maxRingFrames = _ringBuffer.Capacity / _channels;
        bool isLive = Volatile.Read(ref _isLiveHardwareStream) != 0;
        int observedPkt = Volatile.Read(ref _observedCapturePacketFrames);
        int effectivePkt = Math.Max(EffectivePeriodFrames, frameCount);
        int extraJitter = Volatile.Read(ref _extraJitterMarginFrames);
        int jitterFrames = Math.Max(64, (int)Math.Ceiling(_nodeSampleRate * 0.002)) + extraJitter;

        if (EnableXrunProtection && _isStartupPriming && isLive)
        {
            int primeCushion = Math.Min(maxRingFrames / 3, Math.Max(effectivePkt, jitterFrames));
            int requiredToStartFloats = (frameCount + primeCushion) * _channels;
            int maxStartupWaitFrames = Math.Max(effectivePkt * 4, _nodeSampleRate / 12);

            if (_ringBuffer.Count < requiredToStartFloats && _primeElapsedFrames < maxStartupWaitFrames)
            {
                _primeElapsedFrames += frameCount;
                dest.Clear();
                return;
            }

            _isStartupPriming = false;
            _primeElapsedFrames = 0;

            if (_ringBuffer.Count < requiredFloats && observedPkt == 0)
            {
                dest.Clear();
                return;
            }

            _wasInUnderrun = true;
        }

        if (EnableXrunProtection && _wasInUnderrun && _hasDeliveredAudio)
        {
            int primeCushion = (isLive || observedPkt > 0)
                ? Math.Min(maxRingFrames / 3, Math.Max(effectivePkt, jitterFrames))
                : 0;
            int requiredToResumeFloats = (frameCount + primeCushion) * _channels;
            int maxResumeWaitFrames = Math.Max(effectivePkt * 3, _nodeSampleRate / 18);

            if (_ringBuffer.Count < requiredToResumeFloats)
            {
                if (primeCushion > 0 && _primeElapsedFrames < maxResumeWaitFrames)
                {
                    _primeElapsedFrames += frameCount;
                    FillPlcDecay(dest, 0, frameCount);
                    return;
                }

                if (isLive && _ringBuffer.Count < requiredFloats)
                {
                    FillPlcDecay(dest, 0, frameCount);
                    return;
                }
            }
        }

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

                int targetKeepFrames = (int)Math.Ceiling(ComputeTargetFillFrames(frameCount, effectivePkt, maxRingFrames)) + frameCount;
                int targetKeepFloats = Math.Clamp(targetKeepFrames * _channels, requiredFloats * 2, (_ringBuffer.Capacity * 2) / 5);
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

        UpdateAdaptiveDriftController(frameCount, effectivePkt, maxRingFrames);

        bool wantsAsrc = EnableXrunProtection &&
                         EnableDriftCompensation &&
                         (Math.Abs(_currentDriftRatio - 1.0) >= 1e-6 || _driftPhase >= 1e-6 || _asrcBufferedFrames > 4 || extraJitter > 0);

        bool useAsrcPath = wantsAsrc &&
                           (_asrcBufferedFrames > 4 || _ringBuffer.Count >= (frameCount + 4) * _channels);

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
            _primeElapsedFrames = 0;
        }

        if (readFrames > 0)
        {
            _hasDeliveredAudio = true;
            int lastFrameOffset = (readFrames - 1) * _channels;
            for (int ch = 0; ch < _channels; ch++)
            {
                _lastSamples[ch] = dest[lastFrameOffset + ch];
            }
        }

        if (readFrames < frameCount)
        {
            _wasInUnderrun = true;
            _primeElapsedFrames = 0;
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
            _primeElapsedFrames = 0;
        }
    }

    private double ComputeTargetFillFrames(int frameCount, int effectivePkt, int maxRingFrames)
    {
        double jitterFrames = Math.Max(64.0, _nodeSampleRate * 0.002) + Volatile.Read(ref _extraJitterMarginFrames);
        double rawTarget = effectivePkt + (frameCount * 0.75) + jitterFrames;
        return Math.Clamp(rawTarget, Math.Max(frameCount, 128.0), maxRingFrames * 0.45);
    }

    private void UpdateAdaptiveDriftController(int frameCount, int effectivePkt, int maxRingFrames)
    {
        if (!EnableXrunProtection || !EnableDriftCompensation)
        {
            _currentDriftRatio = 1.0;
            return;
        }

        bool isLive = Volatile.Read(ref _isLiveHardwareStream) != 0;
        int observedPkt = Volatile.Read(ref _observedCapturePacketFrames);
        if ((!isLive && observedPkt <= 0) || _continuousBlocks < 4)
        {
            return;
        }

        int availFramesBefore = _ringBuffer.Count / _channels;
        int postReadFill = Math.Max(0, availFramesBefore - frameCount);
        double dt = (double)frameCount / _nodeSampleRate;

        double alphaFill = dt / (0.25 + dt);
        if (_filteredFillFrames < 0.0)
        {
            _filteredFillFrames = postReadFill;
        }
        else
        {
            _filteredFillFrames += alphaFill * (postReadFill - _filteredFillFrames);
        }

        double targetFill = ComputeTargetFillFrames(frameCount, effectivePkt, maxRingFrames);
        double errorSeconds = (_filteredFillFrames - targetFill) / _nodeSampleRate;

        const double kp = 0.90;
        const double ki = 0.20;
        const double maxDrift = 0.0025;

        double pTerm = kp * errorSeconds;
        double candidateIntegrator = _driftIntegrator + (ki * errorSeconds * dt);
        double candidateOutput = pTerm + candidateIntegrator;

        bool satHigh = candidateOutput >= maxDrift;
        bool satLow = candidateOutput <= -maxDrift;

        if ((!satHigh && !satLow) ||
            (satHigh && errorSeconds < 0.0) ||
            (satLow && errorSeconds > 0.0))
        {
            _driftIntegrator = Math.Clamp(candidateIntegrator, -maxDrift, maxDrift);
        }

        double control = Math.Clamp(pTerm + _driftIntegrator, -maxDrift, maxDrift);

        if (Math.Abs(control) < 2e-6 &&
            Math.Abs(_driftIntegrator) < 2e-6 &&
            Math.Abs(_currentDriftRatio - 1.0) < 2e-6 &&
            _asrcBufferedFrames <= 4 &&
            _driftPhase < 1e-6)
        {
            _currentDriftRatio = 1.0;
        }
        else
        {
            double targetRatio = 1.0 + control;
            double alphaRatio = dt / (0.05 + dt);
            _currentDriftRatio += alphaRatio * (targetRatio - _currentDriftRatio);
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