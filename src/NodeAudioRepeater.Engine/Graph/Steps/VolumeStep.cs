using System;
using NodeAudioRepeater.Core.Dsp;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Applies anti-click volume gain smoothing [0.0, 2.0] and soft-knee peak limiting in-place.
/// </summary>
public sealed class VolumeStep : IGraphExecutionStep
{
    private readonly IVolumeController _volumeController;
    private readonly IPeakLimiter? _peakLimiter;
    private readonly int _slot;
    private readonly int _channels;

    public string StepName { get; }
    public IVolumeController Controller => _volumeController;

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
        _channels = channels;
    }

    public void Execute(GraphExecutionContext context)
    {
        Span<float> buffer = context.Pool.GetSlot(_slot, context.FrameCount * _channels);

        _volumeController.Process(buffer, context.FrameCount, _channels);

        _peakLimiter?.Process(buffer, context.FrameCount, _channels);
    }
}
