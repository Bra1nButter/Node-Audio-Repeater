using System;
using System.Threading;
using NodeAudioRepeater.Core.Models;
using NodeAudioRepeater.Engine.Wasapi;
using Xunit;

namespace NodeAudioRepeater.Tests.Tier1_Feature;

public class WasapiStreamClientRealDeviceTests
{
    [Fact]
    [Trait("Category", "WasapiRealHardware")]
    public void WasapiStreamClient_RenderSharedMode_RunsRealBufferPumpOnHost()
    {
        using var enumerator = new DeviceEnumerator();
        var defaultRender = enumerator.GetDefaultDevice(capture: false);

        if (defaultRender == null)
        {
            // Headless environment without physical/virtual sound endpoints
            return;
        }

        var mmDevice = enumerator.GetMMDevice(defaultRender.Id);
        var config = new AudioStreamConfig(
            bufferFrameSize: 480,
            exclusiveMode: false,
            targetSampleRate: defaultRender.DefaultFormat.SampleRate,
            targetBitDepth: defaultRender.DefaultFormat.BitDepth,
            targetChannels: defaultRender.DefaultFormat.Channels,
            enableMmcss: true,
            autoFallbackToShared: true);

        using var client = new WasapiStreamClient(mmDevice, defaultRender, config);

        int callbacksReceived = 0;
        using var signal = new ManualResetEventSlim(false);

        client.Start((span, frameCount, channelCount) =>
        {
            callbacksReceived++;
            // Zero-fill render buffer so silence is played cleanly
            span.Clear();

            if (callbacksReceived >= 3)
            {
                signal.Set();
            }
        });

        Assert.True(client.IsRunning);

        // Wait up to 2 seconds for real hardware audio clock events
        bool received = signal.Wait(TimeSpan.FromSeconds(2));

        client.Stop();
        Assert.False(client.IsRunning);

        Assert.True(received, $"Expected at least 3 WASAPI callbacks from device '{defaultRender.Name}', received: {callbacksReceived}");
        Assert.True(client.ActualBufferFrameSize > 0);
        Assert.True(client.ActualLatencyMilliseconds > 0);
    }

    [Fact]
    [Trait("Category", "WasapiRealHardware")]
    public void WasapiStreamClient_WorkerThread_HasMtaApartmentState()
    {
        using var enumerator = new DeviceEnumerator();
        var defaultRender = enumerator.GetDefaultDevice(capture: false);
        if (defaultRender == null) return;

        var mmDevice = enumerator.GetMMDevice(defaultRender.Id);
        var config = new AudioStreamConfig(
            bufferFrameSize: 480,
            exclusiveMode: false,
            targetSampleRate: defaultRender.DefaultFormat.SampleRate,
            targetBitDepth: defaultRender.DefaultFormat.BitDepth,
            targetChannels: defaultRender.DefaultFormat.Channels,
            enableMmcss: false,
            autoFallbackToShared: true);

        using var client = new WasapiStreamClient(mmDevice, defaultRender, config);
        ApartmentState observedApartment = ApartmentState.Unknown;
        using var signal = new ManualResetEventSlim(false);

        client.Start((span, frameCount, channelCount) =>
        {
            observedApartment = Thread.CurrentThread.GetApartmentState();
            signal.Set();
        });

        bool received = signal.Wait(TimeSpan.FromSeconds(2));
        client.Stop();

        Assert.True(received);
        Assert.Equal(ApartmentState.MTA, observedApartment);
    }
}
