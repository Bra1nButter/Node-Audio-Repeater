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
/// Includes atomic overrun/underrun accounting and CAS-protected backlog discard operations.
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
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Write(ReadOnlySpan<T> source)
    {
        if (source.IsEmpty) return 0;

        long currentWrite = Volatile.Read(ref _producer.WriteIndex);
        long currentCachedRead = _producer.CachedReadIndex;
        int freeSpace = (int)(_capacity - (currentWrite - currentCachedRead));

        if (freeSpace < source.Length)
        {
            currentCachedRead = Volatile.Read(ref _consumer.ReadIndex);
            _producer.CachedReadIndex = currentCachedRead;
            freeSpace = (int)(_capacity - (currentWrite - currentCachedRead));
        }

        int toWrite = Math.Min(source.Length, freeSpace);
        if (toWrite <= 0)
        {
            Interlocked.Increment(ref _producer.OverrunCount);
            return 0;
        }

        int writeOffset = (int)(currentWrite & _mask);
        int firstChunk = Math.Min(toWrite, _capacity - writeOffset);

        source.Slice(0, firstChunk).CopyTo(_buffer.AsSpan(writeOffset, firstChunk));

        int secondChunk = toWrite - firstChunk;
        if (secondChunk > 0)
        {
            source.Slice(firstChunk, secondChunk).CopyTo(_buffer.AsSpan(0, secondChunk));
        }

        Volatile.Write(ref _producer.WriteIndex, currentWrite + toWrite);

        if (toWrite < source.Length)
        {
            Interlocked.Increment(ref _producer.OverrunCount);
        }

        return toWrite;
    }

    /// <summary>
    /// Reads as many elements as possible from the ring buffer into destination without blocking.
    /// Zero heap allocations, zero locks.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Read(Span<T> destination)
    {
        if (destination.IsEmpty) return 0;

        while (true)
        {
            long currentRead = Volatile.Read(ref _consumer.ReadIndex);
            long currentCachedWrite = _consumer.CachedWriteIndex;
            int available = (int)(currentCachedWrite - currentRead);

            if (available < destination.Length)
            {
                currentCachedWrite = Volatile.Read(ref _producer.WriteIndex);
                _consumer.CachedWriteIndex = currentCachedWrite;
                available = (int)(currentCachedWrite - currentRead);
            }

            int toRead = Math.Min(destination.Length, available);
            if (toRead <= 0)
            {
                Interlocked.Increment(ref _consumer.UnderrunCount);
                return 0;
            }

            int readOffset = (int)(currentRead & _mask);
            int firstChunk = Math.Min(toRead, _capacity - readOffset);

            _buffer.AsSpan(readOffset, firstChunk).CopyTo(destination.Slice(0, firstChunk));

            int secondChunk = toRead - firstChunk;
            if (secondChunk > 0)
            {
                _buffer.AsSpan(0, secondChunk).CopyTo(destination.Slice(firstChunk, secondChunk));
            }

            if (Interlocked.CompareExchange(ref _consumer.ReadIndex, currentRead + toRead, currentRead) == currentRead)
            {
                if (toRead < destination.Length)
                {
                    Interlocked.Increment(ref _consumer.UnderrunCount);
                }
                return toRead;
            }
        }
    }

    /// <summary>
    /// Atomically advances the consumer read pointer to discard stale backlog elements and bound latency.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int DiscardOldest(int maxElementsToDiscard)
    {
        if (maxElementsToDiscard <= 0) return 0;

        while (true)
        {
            long currentRead = Volatile.Read(ref _consumer.ReadIndex);
            long currentWrite = Volatile.Read(ref _producer.WriteIndex);
            int available = (int)Math.Clamp(currentWrite - currentRead, 0, _capacity);
            int toDiscard = Math.Min(maxElementsToDiscard, available);

            if (toDiscard <= 0) return 0;

            if (Interlocked.CompareExchange(ref _consumer.ReadIndex, currentRead + toDiscard, currentRead) == currentRead)
            {
                _consumer.CachedWriteIndex = currentWrite;
                return toDiscard;
            }
        }
    }

    /// <summary>
    /// Clears the ring buffer by resetting read and write indices.
    /// </summary>
    public void Reset()
    {
        long currentWrite = Volatile.Read(ref _producer.WriteIndex);
        Volatile.Write(ref _consumer.ReadIndex, currentWrite);
        _producer.CachedReadIndex = currentWrite;
        _consumer.CachedWriteIndex = currentWrite;
    }

    public void ResetCounters()
    {
        Interlocked.Exchange(ref _producer.OverrunCount, 0);
        Interlocked.Exchange(ref _consumer.UnderrunCount, 0);
    }
}