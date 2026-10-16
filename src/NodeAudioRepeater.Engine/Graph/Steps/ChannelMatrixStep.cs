using System;
using NodeAudioRepeater.Core.Dsp;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Applies multi-channel format transformation (e.g. Mono -> Stereo, 5.1 -> Stereo).
/// </summary>
public sealed class ChannelMatrixStep : IGraphExecutionStep
{
    private readonly IChannelRouter _router;
    private readonly int _inputSlot;
    private readonly int _outputSlot;

    public string StepName { get; }

    public ChannelMatrixStep(string linkName, IChannelRouter router, int inputSlot, int outputSlot)
    {
        StepName = $"Matrix:{linkName}";
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _inputSlot = inputSlot;
        _outputSlot = outputSlot;
    }

    public void Execute(GraphExecutionContext context)
    {
        Span<float> input = context.Pool.GetSlot(_inputSlot, context.FrameCount * _router.InputChannels);
        Span<float> output = context.Pool.GetSlot(_outputSlot, context.FrameCount * _router.OutputChannels);

        _router.Process(input, output, context.FrameCount);
    }
}
