using System;
using System.Runtime.InteropServices;
using NodeAudioRepeater.Engine.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class SpscRingBufferTests
{
    [Fact]
    public void SpscRingBuffer_CapacityRoundedToPowerOfTwo()
    {
        var buffer = new LockFreeSpscRingBuffer<float>(1000);
        Assert.Equal(1024, buffer.Capacity);

        var smallBuffer = new LockFreeSpscRingBuffer<float>(7);
        Assert.Equal(16, smallBuffer.Capacity);
    }

    [Fact]
    public void SpscRingBuffer_SingleThread_WriteAndRead_MatchesData()
    {
        var ring = new LockFreeSpscRingBuffer<float>(512);
        float[] source = new float[256];
        for (int i = 0; i < source.Length; i++) source[i] = (float)i * 0.123f;

        int written = ring.Write(source);
        Assert.Equal(256, written);
        Assert.Equal(256, ring.Count);

        float[] destination = new float[256];
        int read = ring.Read(destination);

        Assert.Equal(256, read);
        Assert.Equal(0, ring.Count);

        for (int i = 0; i < source.Length; i++)
        {
            Assert.Equal(source[i], destination[i]);
        }
    }

    [Fact]
    public void SpscRingBuffer_CircularWrapAround_CorrectData()
    {
        // 64-capacity ring buffer
        var ring = new LockFreeSpscRingBuffer<float>(64);
        float[] writeChunk = new float[40];
        float[] readChunk = new float[40];

        float counter = 1.0f;

        // Perform 10 iterations of writing 40 and reading 40, constantly wrapping past index 64
        for (int iter = 0; iter < 10; iter++)
        {
            for (int i = 0; i < 40; i++)
            {
                writeChunk[i] = counter++;
            }

            int written = ring.Write(writeChunk);
            Assert.Equal(40, written);

            int read = ring.Read(readChunk);
            Assert.Equal(40, read);

            for (int i = 0; i < 40; i++)
            {
                Assert.Equal(writeChunk[i], readChunk[i]);
            }
        }
    }

    [Fact]
    public void SpscRingBuffer_OverrunAndUnderrun_CountersIncrement()
    {
        var ring = new LockFreeSpscRingBuffer<float>(64);

        // Attempt to read from empty buffer -> triggers underrun
        float[] dest = new float[10];
        int read = ring.Read(dest);
        Assert.Equal(0, read);
        Assert.True(ring.UnderrunCount > 0);

        // Fill buffer to max capacity (64)
        float[] data = new float[64];
        ring.Write(data);

        // Attempt to write beyond capacity -> triggers overrun
        float[] extra = new float[10];
        int written = ring.Write(extra);
        Assert.Equal(0, written);
        Assert.True(ring.OverrunCount > 0);
    }

    [Fact]
    public void SpscRingBuffer_CacheLineIsolation_OffsetsSeparatedBy128Bytes()
    {
        // Verify explicit struct sizes of 128 bytes guarantee cache-line isolation
        Assert.Equal(128, Marshal.SizeOf<SpscProducerState>());
        Assert.Equal(128, Marshal.SizeOf<SpscConsumerState>());
    }

    [Fact]
    public void SpscRingBuffer_Reset_ClearsPointers()
    {
        var ring = new LockFreeSpscRingBuffer<float>(64);
        float[] data = new float[32];
        ring.Write(data);
        Assert.Equal(32, ring.Count);

        ring.Reset();

        Assert.Equal(0, ring.Count);
    }
}
