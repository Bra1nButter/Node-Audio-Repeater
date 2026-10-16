using System;
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Pre-allocated contiguous float memory arena for intermediate execution steps.
/// Guarantees strictly ZERO heap allocations and L1/L2 cache locality during real-time graph execution.
/// </summary>
public sealed class AudioScratchBufferPool
{
    private readonly float[] _arena;
    private readonly int _slotCapacityFloats;
    private readonly int _slotCount;

    public int SlotCapacityFloats => _slotCapacityFloats;
    public int SlotCount => _slotCount;

    public AudioScratchBufferPool(int slotCount, int maxFramesPerBuffer, int maxChannelsPerSlot = 8)
    {
        if (slotCount <= 0) throw new ArgumentOutOfRangeException(nameof(slotCount));
        if (maxFramesPerBuffer <= 0) throw new ArgumentOutOfRangeException(nameof(maxFramesPerBuffer));

        _slotCount = slotCount;
        _slotCapacityFloats = maxFramesPerBuffer * maxChannelsPerSlot;
        _arena = new float[_slotCount * _slotCapacityFloats];
    }

    /// <summary>
    /// Gets a pre-allocated zero-allocation scratch buffer slice.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<float> GetSlot(int slotIndex, int requiredLength)
    {
        if ((uint)slotIndex >= (uint)_slotCount)
            throw new ArgumentOutOfRangeException(nameof(slotIndex));
        if (requiredLength > _slotCapacityFloats)
            throw new ArgumentOutOfRangeException(nameof(requiredLength), requiredLength, $"Required length exceeds slot capacity {_slotCapacityFloats}.");

        return _arena.AsSpan(slotIndex * _slotCapacityFloats, requiredLength);
    }

    /// <summary>
    /// Clears a slot's memory to silence.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ClearSlot(int slotIndex, int length)
    {
        GetSlot(slotIndex, length).Clear();
    }
}
