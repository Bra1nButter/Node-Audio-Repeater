using System;
using System.Buffers;
using System.Runtime.CompilerServices;

namespace NodeAudioRepeater.Engine.Graph;

/// <summary>
/// Pooled contiguous float memory arena for intermediate execution steps.
/// Rents memory from ArrayPool&lt;float&gt;.Shared and returns it upon plan reclamation.
/// </summary>
public sealed class AudioScratchBufferPool : IDisposable
{
    private float[]? _arena;
    private readonly int _slotCapacityFloats;
    private readonly int _slotCount;
    private readonly int _totalLength;
    private volatile float _pageTouchSink;
    private bool _disposed;

    public int SlotCapacityFloats => _slotCapacityFloats;
    public int SlotCount => _slotCount;

    public AudioScratchBufferPool(int slotCount, int maxFramesPerBuffer, int maxChannelsPerSlot = 8)
    {
        if (slotCount <= 0) throw new ArgumentOutOfRangeException(nameof(slotCount));
        if (maxFramesPerBuffer <= 0) throw new ArgumentOutOfRangeException(nameof(maxFramesPerBuffer));
        if (maxChannelsPerSlot <= 0) throw new ArgumentOutOfRangeException(nameof(maxChannelsPerSlot));

        _slotCount = slotCount;
        _slotCapacityFloats = maxFramesPerBuffer * maxChannelsPerSlot;
        _totalLength = _slotCount * _slotCapacityFloats;
        _arena = ArrayPool<float>.Shared.Rent(_totalLength);
        Array.Clear(_arena, 0, _totalLength);
    }

    public void TouchHotPages()
    {
        var arena = _arena;
        if (_disposed || arena == null) return;

        float acc = 0f;
        int len = Math.Min(_totalLength, arena.Length);
        for (int i = 0; i < len; i += 1024) // 1024 floats = 4096 bytes (1 OS page)
        {
            acc += arena[i];
        }
        _pageTouchSink = acc;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<float> GetSlot(int slotIndex, int requiredLength)
    {
        var arena = _arena ?? throw new ObjectDisposedException(nameof(AudioScratchBufferPool));
        if ((uint)slotIndex >= (uint)_slotCount)
            throw new ArgumentOutOfRangeException(nameof(slotIndex));
        if (requiredLength > _slotCapacityFloats)
            throw new ArgumentOutOfRangeException(nameof(requiredLength), requiredLength, $"Required length exceeds slot capacity {_slotCapacityFloats}.");

        return arena.AsSpan(slotIndex * _slotCapacityFloats, requiredLength);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ClearSlot(int slotIndex, int length)
    {
        GetSlot(slotIndex, length).Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        var arena = _arena;
        _arena = null;
        if (arena != null)
        {
            ArrayPool<float>.Shared.Return(arena, clearArray: false);
        }
    }
}