using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace NodeAudioRepeater.Engine.Graph;

[StructLayout(LayoutKind.Explicit, Size = 128)]
public struct SpscProducerState
{
    [FieldOffset(0)] public long WriteIndex;
    [FieldOffset(8)] public long CachedReadIndex;
    [FieldOffset(16)] public long OverrunCount;
}

[StructLayout(LayoutKind.Explicit, Size = 128)]
public struct SpscConsumerState
{
    [FieldOffset(0)] public long ReadIndex;
    [FieldOffset(8)] public long CachedWriteIndex;
    [FieldOffset(16)] public long UnderrunCount;
}

/// <summary>
/// Ultra-high-performance lock-free Single-Producer Single-Consumer (SPSC) circular ring buffer.
/// Features:
/// 1. 128-byte cache-line padding between producer and consumer fields ([StructLayout(LayoutKind.Explicit, Size = 128)])
///    to completely eliminate false sharing and prefetcher contention across CPU cores.
/// 2. Power-of-two capacity with single-cycle bitwise masking (zero integer division).
/// 3. Monotonic 64-bit indices to prevent wrap-around bugs.
/// 4. Store-Release and Load-Acquire memory barriers via Volatile operations.
/// 5. Zero-allocation batch Read and Write operations using Span&lt;T&gt;.
/// </summary>
public sealed class LockFreeSpscRingBuffer<T> where T : struct
{
    private readonly T[] _buffer;
    private readonly int _mask;
    private readonly int _capacity;

    private SpscProducerState _producer;
    private SpscConsumerState _consumer;

    public int Capacity => _capacity;

    /// <summary>
    /// Current number of unread items available in the buffer.
    /// Thread-safe for external diagnostic monitoring (e.g. watermark controller).
    /// </summary>
    public int Count
    {
        get
        {
            long write = Volatile.Read(ref _producer.WriteIndex);
            long read = Volatile.Read(ref _consumer.ReadIndex);
            long count = write - read;
            if (count < 0) return 0;
            if (count > _capacity) return _capacity;
            return (int)count;
        }
    }

    /// <summary>
    /// Normalized buffer fill ratio [0.0, 1.0].
    /// </summary>
    public float FillRatio => (float)Count / _capacity;

    /// <summary>
    /// Cumulative count of read operations where insufficient samples were available.
    /// </summary>
    public long UnderrunCount => Volatile.Read(ref _consumer.UnderrunCount);

    /// <summary>
    /// Cumulative count of write operations where insufficient space was available.
    /// </summary>
    public long OverrunCount => Volatile.Read(ref _producer.OverrunCount);

    public LockFreeSpscRingBuffer(int minimumCapacity)
    {
        if (minimumCapacity <= 0 || minimumCapacity > (1 << 30))
            throw new ArgumentOutOfRangeException(nameof(minimumCapacity), minimumCapacity, "Capacity must be positive and not exceed 2^30.");

        // Enforce power-of-two sizing for bitwise wrap-around
        _capacity = (int)BitOperations.RoundUpToPowerOf2((uint)minimumCapacity);
        if (_capacity < 16) _capacity = 16;
        _mask = _capacity - 1;

        _buffer = new T[_capacity];
        _producer = default;
        _consumer = default;
    }

    /// <summary>
    /// Writes as many elements as possible from source into the ring buffer without blocking.
    /// Zero heap allocations, zero locks.
    /// </summary>
    /// <param name="source">Input elements span.</param>
    /// <returns>Number of elements actually written.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Write(ReadOnlySpan<T> source)
    {
        if (source.IsEmpty) return 0;

        long currentWrite = _producer.WriteIndex;
        long currentCachedRead = _producer.CachedReadIndex;
        int freeSpace = (int)(_capacity - (currentWrite - currentCachedRead));

        if (freeSpace < source.Length)
        {
            // Refresh cached read index with Load-Acquire semantics
            currentCachedRead = Volatile.Read(ref _consumer.ReadIndex);
            _producer.CachedReadIndex = currentCachedRead;
            freeSpace = (int)(_capacity - (currentWrite - currentCachedRead));
        }

        int toWrite = Math.Min(source.Length, freeSpace);
        if (toWrite <= 0)
        {
            _producer.OverrunCount++;
            return 0;
        }

        int writeOffset = (int)(currentWrite & _mask);
        int firstChunk = Math.Min(toWrite, _capacity - writeOffset);

        // Copy first chunk up to end of circular array
        source.Slice(0, firstChunk).CopyTo(_buffer.AsSpan(writeOffset, firstChunk));

        // Copy remaining wrap-around chunk from start of array
        int secondChunk = toWrite - firstChunk;
        if (secondChunk > 0)
        {
            source.Slice(firstChunk, secondChunk).CopyTo(_buffer.AsSpan(0, secondChunk));
        }

        // Publish updated write pointer with Store-Release semantics
        Volatile.Write(ref _producer.WriteIndex, currentWrite + toWrite);

        if (toWrite < source.Length)
        {
            _producer.OverrunCount++;
        }

        return toWrite;
    }

    /// <summary>
    /// Reads as many elements as possible from the ring buffer into destination without blocking.
    /// Zero heap allocations, zero locks.
    /// </summary>
    /// <param name="destination">Output destination span.</param>
    /// <returns>Number of elements actually read.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Read(Span<T> destination)
    {
        if (destination.IsEmpty) return 0;

        long currentRead = _consumer.ReadIndex;
        long currentCachedWrite = _consumer.CachedWriteIndex;
        int available = (int)(currentCachedWrite - currentRead);

        if (available < destination.Length)
        {
            // Refresh cached write index with Load-Acquire semantics
            currentCachedWrite = Volatile.Read(ref _producer.WriteIndex);
            _consumer.CachedWriteIndex = currentCachedWrite;
            available = (int)(currentCachedWrite - currentRead);
        }

        int toRead = Math.Min(destination.Length, available);
        if (toRead <= 0)
        {
            _consumer.UnderrunCount++;
            return 0;
        }

        int readOffset = (int)(currentRead & _mask);
        int firstChunk = Math.Min(toRead, _capacity - readOffset);

        // Copy first chunk
        _buffer.AsSpan(readOffset, firstChunk).CopyTo(destination.Slice(0, firstChunk));

        // Copy second chunk
        int secondChunk = toRead - firstChunk;
        if (secondChunk > 0)
        {
            _buffer.AsSpan(0, secondChunk).CopyTo(destination.Slice(firstChunk, secondChunk));
        }

        // Publish updated read pointer with Store-Release semantics
        Volatile.Write(ref _consumer.ReadIndex, currentRead + toRead);

        if (toRead < destination.Length)
        {
            _consumer.UnderrunCount++;
        }

        return toRead;
    }

    /// <summary>
    /// Clears the ring buffer by resetting read and write indices.
    /// Should only be called when streams are paused or synchronized.
    /// </summary>
    public void Reset()
    {
        long currentWrite = Volatile.Read(ref _producer.WriteIndex);
        Volatile.Write(ref _consumer.ReadIndex, currentWrite);
        _producer.CachedReadIndex = currentWrite;
        _consumer.CachedWriteIndex = currentWrite;
    }
}
