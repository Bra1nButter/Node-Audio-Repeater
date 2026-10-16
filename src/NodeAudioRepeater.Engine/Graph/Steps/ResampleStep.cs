using System;
using NodeAudioRepeater.Core.Dsp;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Resamples audio frames from source sample rate to destination sample rate via ISincResampler,
/// with closed-loop PI watermark regulation to prevent clock drift.
/// </summary>
public sealed class ResampleStep : IGraphExecutionStep
{
    private readonly ISincResampler _resampler;
    private readonly IWatermarkController? _watermarkController;
    private readonly int _inputSlot;
    private readonly int _outputSlot;
    private readonly int _channels;

    public string StepName { get; }

    public ResampleStep(
        string linkName,
        ISincResampler resampler,
        IWatermarkController? watermarkController,
        int inputSlot,
        int outputSlot,
        int channels)
    {
        StepName = $"Resample:{linkName}";
        _resampler = resampler ?? throw new ArgumentNullException(nameof(resampler));
        _watermarkController = watermarkController;
        _inputSlot = inputSlot;
        _outputSlot = outputSlot;
        _channels = channels;
    }

    public void Execute(GraphExecutionContext context)
    {
        Span<float> input = context.Pool.GetSlot(_inputSlot, context.FrameCount * _channels);
        Span<float> output = context.Pool.GetSlot(_outputSlot, context.FrameCount * _channels);

        if (_watermarkController != null)
        {
            // Micro-tune resampler ratio based on observed buffer fill level
            _resampler.CurrentRatio = _watermarkController.EffectiveRatio;
        }

        _resampler.ProcessInterleaved(input, output, out _, out int producedFrames);

        // Zero-fill any unwritten tail
        int producedFloats = producedFrames * _channels;
        int expectedFloats = context.FrameCount * _channels;
        if (producedFloats < expectedFloats)
        {
            output.Slice(producedFloats).Clear();
        }
    }
}
