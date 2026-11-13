using System;
using System.Numerics;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Sums audio from a source buffer slot into a destination mixer slot using SIMD vector instructions.
/// Safely reconciles frame count differences when multiple inputs converge into a single node.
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
        int srcFrames = context.GetSlotFrames(_sourceSlot);
        int maxFrames = context.Pool.SlotCapacityFloats / _channels;
        if (srcFrames > maxFrames) srcFrames = maxFrames;

        int srcFloats = srcFrames * _channels;
        Span<float> src = context.Pool.GetSlot(_sourceSlot, srcFloats);

        if (_clearDestinationFirst)
        {
            Span<float> dst = context.Pool.GetSlot(_destinationSlot, srcFloats);
            src.CopyTo(dst);
            context.SetSlotFrames(_destinationSlot, srcFrames);
            return;
        }

        int existingDstFrames = context.GetSlotFrames(_destinationSlot);
        if (existingDstFrames > maxFrames) existingDstFrames = maxFrames;

        int targetFrames = Math.Max(srcFrames, existingDstFrames);
        Span<float> fullDst = context.Pool.GetSlot(_destinationSlot, targetFrames * _channels);

        if (srcFrames > existingDstFrames)
        {
            int clearOffset = existingDstFrames * _channels;
            fullDst.Slice(clearOffset, (srcFrames - existingDstFrames) * _channels).Clear();
            context.SetSlotFrames(_destinationSlot, srcFrames);
        }

        int vectorSpanLength = Vector<float>.Count;
        int i = 0;

        for (; i <= srcFloats - vectorSpanLength; i += vectorSpanLength)
        {
            var vSrc = new Vector<float>(src.Slice(i));
            var vDst = new Vector<float>(fullDst.Slice(i));
            (vDst + vSrc).CopyTo(fullDst.Slice(i));
        }

        for (; i < srcFloats; i++)
        {
            fullDst[i] += src[i];
        }
    }
}