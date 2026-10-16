using System;
using System.Threading;
using System.Threading.Tasks;
using NodeAudioRepeater.Engine.Graph;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

public class SpscMultiThreadedStressTests
{
    [Fact]
    public async Task SpscRingBuffer_MultiThreadedStress_MillionSamples_ZeroLoss()
    {
        const int TotalSamples = 1_000_000;
        const int ChunkSize = 256;
        var ring = new LockFreeSpscRingBuffer<float>(1024);

        int samplesProduced = 0;
        int samplesConsumed = 0;
        bool producerDone = false;
        Exception? threadException = null;

        // Producer Thread
        var producerTask = Task.Run(() =>
        {
            try
            {
                float[] buffer = new float[ChunkSize];
                float sampleValue = 1.0f;

                while (samplesProduced < TotalSamples)
                {
                    int toSend = Math.Min(ChunkSize, TotalSamples - samplesProduced);
                    for (int i = 0; i < toSend; i++)
                    {
                        buffer[i] = sampleValue + i;
                    }

                    int written = ring.Write(buffer.AsSpan(0, toSend));
                    if (written > 0)
                    {
                        samplesProduced += written;
                        sampleValue += written;
                    }
                    else
                    {
                        // Buffer full, yield briefly to consumer
                        Thread.Yield();
                    }
                }
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
            finally
            {
                Volatile.Write(ref producerDone, true);
            }
        });

        // Consumer Thread
        var consumerTask = Task.Run(() =>
        {
            try
            {
                float[] buffer = new float[ChunkSize];
                float expectedValue = 1.0f;

                while (!Volatile.Read(ref producerDone) || samplesConsumed < TotalSamples)
                {
                    int read = ring.Read(buffer);
                    if (read > 0)
                    {
                        for (int i = 0; i < read; i++)
                        {
                            if (buffer[i] != expectedValue)
                            {
                                throw new InvalidOperationException($"Data corruption! Expected {expectedValue}, got {buffer[i]} at index {samplesConsumed + i}");
                            }
                            expectedValue++;
                        }
                        samplesConsumed += read;
                    }
                    else
                    {
                        // Buffer empty, yield briefly to producer
                        Thread.Yield();
                    }
                }
            }
            catch (Exception ex)
            {
                threadException = ex;
            }
        });

        var allTasks = Task.WhenAll(producerTask, consumerTask);
        var timeoutTask = Task.Delay(TimeSpan.FromSeconds(30));

        var completedTask = await Task.WhenAny(allTasks, timeoutTask);
        Assert.Same(allTasks, completedTask);

        await allTasks; // propagate any exceptions

        Assert.Null(threadException);
        Assert.Equal(TotalSamples, samplesProduced);
        Assert.Equal(TotalSamples, samplesConsumed);
    }
}
