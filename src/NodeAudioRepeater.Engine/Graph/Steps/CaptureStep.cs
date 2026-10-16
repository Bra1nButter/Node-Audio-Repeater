using System;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Pulls audio frames from an InputDeviceNode's SPSC ring buffer into an intermediate scratch buffer slot.
/// Zero-fills on underrun to guarantee clean silence.
/// </summary>
public sealed class CaptureStep : IGraphExecutionStep
{
    private readonly LockFreeSpscRingBuffer<float> _ringBuffer;
    private readonly int _outputSlot;
    private readonly int _channels;

    public string StepName { get; }

    public CaptureStep(string nodeName, LockFreeSpscRingBuffer<float> ringBuffer, int outputSlot, int channels)
    {
        StepName = $"Capture:{nodeName}";
        _ringBuffer = ringBuffer ?? throw new ArgumentNullException(nameof(ringBuffer));
        _outputSlot = outputSlot;
        _channels = channels;
    }

    public void Execute(GraphExecutionContext context)
    {
        int requiredFloats = context.FrameCount * _channels;
        Span<float> dest = context.Pool.GetSlot(_outputSlot, requiredFloats);

        int readFloats = _ringBuffer.Read(dest);

        // Underrun protection: pad remaining slice with silence
        if (readFloats < requiredFloats)
        {
            dest.Slice(readFloats).Clear();
        }
    }
}
