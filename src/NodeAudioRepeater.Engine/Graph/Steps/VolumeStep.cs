using System;
using System.Threading;
using NodeAudioRepeater.Core.Dsp;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Applies anti-click volume gain smoothing [0.0, 2.0] and soft-knee peak limiting in-place.
/// Accumulates peak maxima between UI polls and applies sample-rate-accurate envelope release
/// so the UI VU meter never flickers or drops to zero between WASAPI packets.
/// </summary>
public sealed class VolumeStep : IGraphExecutionStep
{
    private readonly IVolumeController _volumeController;
    private readonly IPeakLimiter? _peakLimiter;
    private readonly int _slot;
    private readonly int _channels;
    private float _envelopePeak;
    private float _maxPeakSinceLastPoll;

    public string StepName { get; }
    public IVolumeController Controller => _volumeController;
    public float LastPeak => Volatile.Read(ref _maxPeakSinceLastPoll);

    public VolumeStep(
        string entityName,
        IVolumeController volumeController,
        IPeakLimiter? peakLimiter,
        int slot,
        int channels)
    {
        StepName = $"Volume:{entityName}";
        _volumeController = volumeController ?? throw new ArgumentNullException(nameof(volumeController));
        _peakLimiter = peakLimiter;
        _slot = slot;
        _channels = Math.Max(1, channels);
    }

    public void Execute(GraphExecutionContext context)
    {
        int frames = context.GetSlotFrames(_slot);
        int maxFrames = context.Pool.SlotCapacityFloats / _channels;
        if (frames > maxFrames) frames = maxFrames;

        int totalSamples = frames * _channels;
        Span<float> buffer = context.Pool.GetSlot(_slot, totalSamples);

        _volumeController.Process(buffer, frames, _channels);
        _peakLimiter?.Process(buffer, frames, _channels);

        float blockPeak = 0f;
        for (int i = 0; i < totalSamples; i++)
        {
            float abs = MathF.Abs(buffer[i]);
            if (abs > blockPeak) blockPeak = abs;
        }

        if (float.IsNaN(blockPeak)) blockPeak = 0f;
        else if (blockPeak > 1.5f) blockPeak = 1.5f;

        int sampleRate = Math.Max(8000, _volumeController.SampleRate);
        float decayCoeff = MathF.Exp(-frames / (sampleRate * 0.12f)); // 120ms smooth hardware envelope

        if (blockPeak >= _envelopePeak)
        {
            _envelopePeak = blockPeak;
        }
        else
        {
            _envelopePeak *= decayCoeff;
            if (_envelopePeak < 0.0001f) _envelopePeak = 0f;
        }

        float currentMax = Volatile.Read(ref _maxPeakSinceLastPoll);
        float candidate = MathF.Max(blockPeak, _envelopePeak);
        if (candidate >= currentMax)
        {
            Volatile.Write(ref _maxPeakSinceLastPoll, candidate);
        }
    }

    public float ConsumePeak()
    {
        float peak = Volatile.Read(ref _maxPeakSinceLastPoll);
        Volatile.Write(ref _maxPeakSinceLastPoll, _envelopePeak);
        return peak;
    }
}