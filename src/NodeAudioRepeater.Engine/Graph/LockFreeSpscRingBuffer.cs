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
/// Includes atomic overrun/underrun accounting, multi-channel frame alignment, CAS-protected backlog discard,
/// and zero-allocation hot-page pre-touching after background Working Set trimming.
/// </summary>
public sealed class LockFreeSpscRingBuffer<T> where T : struct
{
    private readonly T[] _buffer;
    private readonly int _mask;
    private readonly int _capacity;
    private readonly int _alignment;

    private SpscProducerState _producer;
    private SpscConsumerState _consumer;
    private volatile int _pageTouchSink;

    public int Capacity => _capacity;
    public int Alignment => _alignment;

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

    public float FillRatio => (float)Count / _capacity;

    public long UnderrunCount => Volatile.Read(ref _consumer.UnderrunCount);

    public long OverrunCount => Volatile.Read(ref _producer.OverrunCount);

    public LockFreeSpscRingBuffer(int minimumCapacity, int elementAlignment = 1)
    {
        if (minimumCapacity <= 0 || minimumCapacity > (1 << 30))
            throw new ArgumentOutOfRangeException(nameof(minimumCapacity), minimumCapacity, "Capacity must be positive and not exceed 2^30.");

        _alignment = Math.Max(1, elementAlignment);
        _capacity = (int)BitOperations.RoundUpToPowerOf2((uint)minimumCapacity);
        if (_capacity < 16) _capacity = 16;
        _mask = _capacity - 1;

        _buffer = new T[_capacity];
        _producer = default;
        _consumer = default;
    }

    /// <summary>
    /// Reads one byte per 4 KB OS page across the backing buffer on a background thread so hot audio pages
    /// remain resident in the physical Working Set without causing page faults on real-time WASAPI threads.
    /// </summary>
    public int TouchHotPages()
    {
        var buf = _buffer;
        int elemSize = Math.Max(1, Unsafe.SizeOf<T>());
        int stride = Math.Max(1, 4096 / elemSize);
        int acc = 0;

        for (int i = 0; i < buf.Length; i += stride)
        {
            acc ^= Unsafe.As<T, byte>(ref buf[i]);
        }

        acc ^= (int)Volatile.Read(ref _producer.WriteIndex);
        acc ^= (int)Volatile.Read(ref _consumer.ReadIndex);
        _pageTouchSink = acc;
        return buf.Length;
    }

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
        if (_alignment > 1 && toWrite < source.Length)
        {
            toWrite = (toWrite / _alignment) * _alignment;
        }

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
            if (_alignment > 1 && toRead < destination.Length)
            {
                toRead = (toRead / _alignment) * _alignment;
            }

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

            if (_alignment > 1)
            {
                toDiscard = (toDiscard / _alignment) * _alignment;
            }

            if (toDiscard <= 0) return 0;

            if (Interlocked.CompareExchange(ref _consumer.ReadIndex, currentRead + toDiscard, currentRead) == currentRead)
            {
                _consumer.CachedWriteIndex = currentWrite;
                return toDiscard;
            }
        }
    }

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