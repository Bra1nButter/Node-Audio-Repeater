using System;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Execution context passed across all sequential execution steps on the audio thread.
/// Pre-allocated, zero-allocation.
/// </summary>
public sealed class GraphExecutionContext
{
    public AudioScratchBufferPool Pool { get; }
    public int FrameCount { get; internal set; }
    public float DeltaTimeSeconds { get; internal set; }
    public long SampleTimeFrames { get; internal set; }

    public GraphExecutionContext(AudioScratchBufferPool pool)
    {
        Pool = pool ?? throw new ArgumentNullException(nameof(pool));
    }

    public Span<float> GetBuffer(int slotIndex, int frameCount, int channelCount)
    {
        return Pool.GetSlot(slotIndex, frameCount * channelCount);
    }
}
