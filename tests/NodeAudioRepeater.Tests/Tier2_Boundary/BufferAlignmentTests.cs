using System;
using NodeAudioRepeater.Core.Mocks;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier2_Boundary;

public class BufferAlignmentTests
{
    [Fact]
    [Trait("Category", "Boundary")]
    public void BufferAlignment_CalculationsAreStrictlyMonotonic()
    {
        int sampleRate = 48000;
        int[] frameSizes = { 64, 96, 128, 192, 256, 384, 512, 1024 };
        long lastHns = 0;

        foreach (int frames in frameSizes)
        {
            long hns = WasapiAudioClient.ComputeHnsDuration(frames, sampleRate);
            Assert.True(hns > lastHns, $"HNS {hns} for {frames} frames should be greater than previous {lastHns}");
            lastHns = hns;
        }
    }

    [Fact]
    [Trait("Category", "Boundary")]
    public void BufferAlignment_DeviceInvalidatedErrorCheck_CorrectlyClassifiesHResults()
    {
        // 0x88890004 AUDCLNT_E_DEVICE_INVALIDATED
        Assert.True(WasapiAudioClient.IsDeviceInvalidated(unchecked((int)0x88890004)));

        // 0x88890026 AUDCLNT_E_RESOURCES_INVALIDATED
        Assert.True(WasapiAudioClient.IsDeviceInvalidated(unchecked((int)0x88890026)));

        // 0x88890019 AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED is NOT an invalidation error (it is retryable)
        Assert.False(WasapiAudioClient.IsDeviceInvalidated(unchecked((int)0x88890019)));

        // 0x00000000 S_OK
        Assert.False(WasapiAudioClient.IsDeviceInvalidated(0));

        // 0x80004005 E_FAIL
        Assert.False(WasapiAudioClient.IsDeviceInvalidated(unchecked((int)0x80004005)));
    }

    [Fact]
    [Trait("Category", "Boundary")]
    public void BufferAlignment_SimulatedHardwareAlignment_AdjustsActualBufferSizeAndLatency()
    {
        var device = new AudioDeviceInfo("dev-aligned", "Aligned Dev", AudioDeviceFlow.Render, AudioFormat.Canonical(), true);
        var requestedConfig = new AudioStreamConfig(100, true, 48000, 32, 2);

        // Simulate hardware aligning 100 frames to 128 frames
        using var client = new MockAudioStreamClient(device, requestedConfig, simulatedAlignedBufferSize: 128);

        Assert.Equal(100, client.Config.BufferFrameSize);
        Assert.Equal(128, client.ActualBufferFrameSize);
        Assert.Equal((double)128 / 48000.0 * 1000.0, client.ActualLatencyMilliseconds, precision: 4);
    }
}
