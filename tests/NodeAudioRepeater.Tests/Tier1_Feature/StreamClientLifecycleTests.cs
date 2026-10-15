using System;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class StreamClientLifecycleTests
{
    [Fact]
    [Trait("Category", "Streaming")]
    public void MockStreamClient_StartAndStop_TransitionsStateCleanly()
    {
        var device = new AudioDeviceInfo("dev-1", "Test Dev", AudioDeviceFlow.Capture, AudioFormat.Canonical(), true);
        var config = AudioStreamConfig.UltraLowLatency(48000, 2, 64);
        using var client = new MockAudioStreamClient(device, config);

        Assert.False(client.IsRunning);

        int callbackCalls = 0;
        client.Start((span, frames, channels) =>
        {
            callbackCalls++;
            Assert.Equal(64, frames);
            Assert.Equal(2, channels);
            Assert.Equal(128, span.Length);
        });

        Assert.True(client.IsRunning);

        client.SimulateBufferCycle();
        client.SimulateBufferCycle();

        Assert.Equal(2, callbackCalls);
        Assert.Equal(128, client.TotalFramesProcessed);
        Assert.Equal(2, client.CallbackCount);

        client.Stop();
        Assert.False(client.IsRunning);
    }

    [Fact]
    [Trait("Category", "Streaming")]
    public void MockStreamClient_StartWhileRunning_ThrowsInvalidOperationException()
    {
        var device = new AudioDeviceInfo("dev-1", "Test Dev", AudioDeviceFlow.Capture, AudioFormat.Canonical(), true);
        var config = AudioStreamConfig.UltraLowLatency();
        using var client = new MockAudioStreamClient(device, config);

        client.Start((_, _, _) => { });

        Assert.Throws<InvalidOperationException>(() => client.Start((_, _, _) => { }));
    }

    [Fact]
    [Trait("Category", "Streaming")]
    public void MockStreamClient_SimulateInvalidation_TriggersEventAndStops()
    {
        var device = new AudioDeviceInfo("dev-1", "Test Dev", AudioDeviceFlow.Render, AudioFormat.Canonical(), true);
        var config = AudioStreamConfig.Standard();
        using var client = new MockAudioStreamClient(device, config);

        bool invalidatedFired = false;
        client.DeviceInvalidated += (_, _) => invalidatedFired = true;

        client.Start((_, _, _) => { });
        client.SimulateDeviceInvalidation();

        Assert.True(invalidatedFired);
        Assert.False(client.IsRunning);
    }

    [Fact]
    [Trait("Category", "Streaming")]
    public void MockStreamClient_SimulateStreamError_TriggersEventAndStops()
    {
        var device = new AudioDeviceInfo("dev-1", "Test Dev", AudioDeviceFlow.Render, AudioFormat.Canonical(), true);
        var config = AudioStreamConfig.Standard();
        using var client = new MockAudioStreamClient(device, config);

        Exception? capturedError = null;
        client.StreamErrorOccurred += (_, ex) => capturedError = ex;

        client.Start((_, _, _) => { });
        var testException = new InvalidOperationException("Test hardware glitch");
        client.SimulateStreamError(testException);

        Assert.NotNull(capturedError);
        Assert.Same(testException, capturedError);
        Assert.False(client.IsRunning);
    }

    [Fact]
    [Trait("Category", "Streaming")]
    public void MockStreamClient_GeneratesNonZeroAudioSignalOnCapture()
    {
        var device = new AudioDeviceInfo("dev-1", "Test Dev", AudioDeviceFlow.Capture, AudioFormat.Canonical(), true);
        var config = AudioStreamConfig.UltraLowLatency(48000, 2, 64);
        using var client = new MockAudioStreamClient(device, config);

        bool hasNonZeroSample = false;
        client.Start((span, frames, channels) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                if (Math.Abs(span[i]) > 0.0001f)
                {
                    hasNonZeroSample = true;
                    break;
                }
            }
        });

        client.SimulateBufferCycle(440.0f);
        Assert.True(hasNonZeroSample);
    }
}
