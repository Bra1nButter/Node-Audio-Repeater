using System;
using NodeAudioRepeater.Core.Dsp;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Applies anti-click volume gain smoothing [0.0, 2.0] and soft-knee peak limiting in-place.
/// Respects the slot's active frame count and tracks instantaneous post-fader peak amplitude.
/// </summary>
public sealed class VolumeStep : IGraphExecutionStep
{
    private readonly IVolumeController _volumeController;
    private readonly IPeakLimiter? _peakLimiter;
    private readonly int _slot;
    private readonly int _channels;
    private volatile float _lastPeak;

    public string StepName { get; }
    public IVolumeController Controller => _volumeController;
    public float LastPeak => _lastPeak;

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

        float peak = 0f;
        int step = totalSamples > 64 ? totalSamples / 32 : 1;
        for (int i = 0; i < totalSamples; i += step)
        {
            float abs = MathF.Abs(buffer[i]);
            if (abs > peak) peak = abs;
        }
        _lastPeak = float.IsNaN(peak) ? 0f : Math.Clamp(peak, 0f, 1.5f);
    }
}