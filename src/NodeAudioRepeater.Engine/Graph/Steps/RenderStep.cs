using System;

namespace NodeAudioRepeater.Engine.Graph.Steps;

/// <summary>
/// Pushes mixed/processed audio frames from an intermediate scratch slot into an OutputDeviceNode's SPSC ring buffer.
/// Includes active XRun overrun protection so multi-output topologies with independent hardware clocks never overflow.
/// </summary>
public sealed class RenderStep : IGraphExecutionStep
{
    private readonly LockFreeSpscRingBuffer<float> _ringBuffer;
    private readonly int _inputSlot;
    private readonly int _channels;

    public string StepName { get; }
    public bool EnableXrunProtection { get; set; } = true;

    public RenderStep(string nodeName, LockFreeSpscRingBuffer<float> ringBuffer, int inputSlot, int channels)
    {
        StepName = $"Render:{nodeName}";
        _ringBuffer = ringBuffer ?? throw new ArgumentNullException(nameof(ringBuffer));
        _inputSlot = inputSlot;
        _channels = Math.Max(1, channels);
    }

    public void Execute(GraphExecutionContext context)
    {
        int frames = context.GetSlotFrames(_inputSlot);
        int maxFrames = context.Pool.SlotCapacityFloats / _channels;
        if (frames > maxFrames) frames = maxFrames;

        int totalFloats = frames * _channels;
        Span<float> src = context.Pool.GetSlot(_inputSlot, totalFloats);

        if (EnableXrunProtection)
        {
            int freeFloats = _ringBuffer.Capacity - _ringBuffer.Count;
            int maxSafeBacklogFloats = Math.Max(totalFloats * 6, 2048 * _channels);
            if (freeFloats < totalFloats || (_ringBuffer.Count > maxSafeBacklogFloats && _ringBuffer.Count > (_ringBuffer.Capacity * 3) / 4))
            {
                int targetDrain = Math.Max(totalFloats * 2, _ringBuffer.Capacity / 4);
                int alignedDrain = (targetDrain / _channels) * _channels;
                _ringBuffer.DiscardOldest(alignedDrain);
            }
        }

        _ringBuffer.Write(src);
    }
}