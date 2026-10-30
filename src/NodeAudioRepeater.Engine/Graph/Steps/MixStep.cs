using System;
using System.Numerics;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Sums audio from a source buffer slot into a destination mixer slot using SIMD vector instructions.
/// Propagates the active slot frame count.
/// </summary>
public sealed class MixStep : IGraphExecutionStep
{
    private readonly int _sourceSlot;
    private readonly int _destinationSlot;
    private readonly int _channels;
    private readonly bool _clearDestinationFirst;

    public string StepName { get; }

    public MixStep(
        string description,
        int sourceSlot,
        int destinationSlot,
        int channels,
        bool clearDestinationFirst = false)
    {
        StepName = $"Mix:{description}";
        _sourceSlot = sourceSlot;
        _destinationSlot = destinationSlot;
        _channels = Math.Max(1, channels);
        _clearDestinationFirst = clearDestinationFirst;
    }

    public void Execute(GraphExecutionContext context)
    {
        int frames = context.GetSlotFrames(_sourceSlot);
        int maxFrames = context.Pool.SlotCapacityFloats / _channels;
        if (frames > maxFrames) frames = maxFrames;

        int totalFloats = frames * _channels;
        Span<float> src = context.Pool.GetSlot(_sourceSlot, totalFloats);
        Span<float> dst = context.Pool.GetSlot(_destinationSlot, totalFloats);

        context.SetSlotFrames(_destinationSlot, frames);

        if (_clearDestinationFirst)
        {
            src.CopyTo(dst);
            return;
        }

        int vectorSpanLength = Vector<float>.Count;
        int i = 0;

        for (; i <= totalFloats - vectorSpanLength; i += vectorSpanLength)
        {
            var vSrc = new Vector<float>(src.Slice(i));
            var vDst = new Vector<float>(dst.Slice(i));
            (vDst + vSrc).CopyTo(dst.Slice(i));
        }

        for (; i < totalFloats; i++)
        {
            dst[i] += src[i];
        }
    }
}