using System;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Execution context passed across all sequential execution steps on the audio thread.
/// Tracks per-slot frame counts to support multi-rate graphs without buffer starvation or truncation.
/// Pre-allocated, zero-allocation.
/// </summary>
public sealed class GraphExecutionContext
{
    private readonly int[] _slotFrameCounts;

    public AudioScratchBufferPool Pool { get; }
    public int FrameCount { get; internal set; }
    public float DeltaTimeSeconds { get; internal set; }
    public long SampleTimeFrames { get; internal set; }

    public GraphExecutionContext(AudioScratchBufferPool pool)
    {
        Pool = pool ?? throw new ArgumentNullException(nameof(pool));
        _slotFrameCounts = new int[pool.SlotCount];
    }

    public Span<float> GetBuffer(int slotIndex, int frameCount, int channelCount)
    {
        return Pool.GetSlot(slotIndex, frameCount * channelCount);
    }

    public int GetSlotFrames(int slotIndex)
    {
        if ((uint)slotIndex < (uint)_slotFrameCounts.Length)
        {
            int frames = _slotFrameCounts[slotIndex];
            if (frames > 0) return frames;
        }
        return FrameCount;
    }

    public void SetSlotFrames(int slotIndex, int frameCount)
    {
        if ((uint)slotIndex < (uint)_slotFrameCounts.Length)
        {
            _slotFrameCounts[slotIndex] = frameCount;
        }
    }

    public void ResetSlotFrames()
    {
        Array.Clear(_slotFrameCounts, 0, _slotFrameCounts.Length);
    }
}